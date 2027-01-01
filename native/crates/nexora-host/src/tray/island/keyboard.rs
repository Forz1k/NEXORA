//! Keyboard ownership is explicit (the Island context menu). These are existing
//! Home routes, not system switches. Neither hover nor a paint acquires focus.
use super::route_cycle::step;
use super::*;

#[link(name = "user32")]
unsafe extern "system" {
    fn GetFocus() -> Raw;
    fn GetKeyState(key: i32) -> i16;
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub(super) struct Receipt {
    target: Target,
    epoch: u64,
    area: Rect,
    size: (i32, i32),
    dpi: u32,
}
#[derive(Default)]
pub(super) struct KeyboardRoutes {
    explicit: Cell<bool>,
    current: Cell<Option<Target>>,
    painted: Cell<Option<Receipt>>,
    epoch: Cell<u64>,
    #[cfg(test)]
    observed: RefCell<Option<Vec<Target>>>,
}

impl KeyboardRoutes {
    pub(super) fn current(&self) -> Option<Target> {
        self.current.get()
    }
    fn invalidate(&self) {
        self.epoch.set(self.epoch.get().wrapping_add(1));
        self.painted.set(None);
    }
    pub(super) fn finish_paint(&self, before: Option<Receipt>, after: Option<Receipt>) {
        self.painted.set(before.filter(|b| Some(*b) == after));
    }
    pub(super) fn clear(&self) -> bool {
        self.invalidate();
        self.current.take().is_some()
    }
}

fn order() -> impl DoubleEndedIterator<Item = Target> {
    scene::SettingsLink::ROW
        .iter()
        .map(|(link, _, _)| link.map_or(Target::Tab(Page::Volume), Target::Settings))
}
impl Data {
    pub(super) fn has_window_keys(&self, w: Raw) -> bool {
        self.keyboard.explicit.get()
            && self.focus_pointer_available(w)
            && unsafe { GetForegroundWindow() == w && GetFocus() == w }
    }
    pub(super) fn enter_route_keyboard(&self, w: Raw) -> bool {
        let owns = unsafe { GetForegroundWindow() == w && GetFocus() == w };
        self.keyboard.explicit.set(owns);
        owns
    }
    pub(super) fn leave_route_keyboard(&self, w: Raw, release: bool) {
        let active = self.keyboard.explicit.replace(false);
        if self.keyboard.clear() {
            self.redraw();
        }
        // Yield only our own input queue. A foreign/stale HWND is never
        // reactivated. Windows and the user decide which other app gets focus.
        if active
            && release
            && !w.is_null()
            && unsafe { GetFocus() == w && GetForegroundWindow() == w }
        {
            unsafe { SetFocus(null_mut()) };
        }
    }
    fn route_client(&self, w: Raw) -> Option<(i32, i32)> {
        let mut client = Rect::default();
        if self.page.get() != Page::Home
            || self.suspended.get()
            || !self.has_window_keys(w)
            || unsafe { GetClientRect(w, &mut client) == 0 }
            || !self.can_paint_controls(w, client)
        {
            return None;
        }
        Some((self.logical(client.r), self.logical(client.b)))
    }
    pub(super) fn key_receipt(&self, w: Raw) -> Option<Receipt> {
        // No Win32 calls, no allocation, no receipt on the normal passive path.
        let target = self.keyboard.current()?;
        let size = self.route_client(w)?;
        let button = scene::buttons(self, size.0).into_iter().find(|b| {
            b.target == target
                && scene::is_home_tile(Page::Home, target)
                && b.fits(size.0, self.original_y(size.1))
        })?;
        Some(Receipt {
            target,
            epoch: self.keyboard.epoch.get(),
            area: button.area,
            size,
            dpi: self.dpi(),
        })
    }
    fn available_key_routes(&self, w: Raw) -> Vec<Target> {
        let Some((width, height)) = self.route_client(w) else {
            return vec![];
        };
        if self.drawn.get() != Some((Page::Home, width, height)) {
            return vec![];
        }
        let buttons = scene::buttons(self, width);
        order()
            .filter(|target| {
                buttons
                    .iter()
                    .any(|b| b.target == *target && b.fits(width, self.original_y(height)))
            })
            .collect()
    }
    pub(super) fn route_key_down(&self, w: Raw, key: usize, repeat: bool) -> bool {
        if !self.keyboard.explicit.get() || !matches!(key, 9 | 13 | 32) {
            return false;
        }
        if key != 9 && self.keyboard.current().is_none() {
            return false;
        }
        if repeat {
            return true;
        }
        let available = self.available_key_routes(w);
        if key == 9 {
            if available.is_empty() {
                if self.keyboard.clear() {
                    self.redraw();
                }
                return true;
            }
            let shift = unsafe { GetKeyState(0x10) } < 0;
            let next = step(self.keyboard.current(), shift, &available);
            self.keyboard.invalidate();
            self.keyboard.current.set(next);
            self.cancel_auto_leave();
            self.pinned.set(true);
            self.hover.set(false);
            self.redraw();
            unsafe { UpdateWindow(w) }; // normal WM_PAINT, not WM_PRINT/diagnostic
        } else if let Some(target) = self.keyboard.current()
            && self
                .key_receipt(w)
                .is_some_and(|r| self.keyboard.painted.get() == Some(r))
            && available.contains(&target)
        {
            self.activate_home_route(target);
        }
        true
    }
    // Both input paths use this immutable route allowlist. The Windows test
    // sink intercepts before ShellExecute or the real endpoint; production
    // has no injection/override switch.
    pub(super) fn activate_home_route(&self, target: Target) {
        if !order().any(|allowed| allowed == target) {
            return;
        }
        self.cancel_auto_leave();
        self.pinned.set(true);
        self.hover.set(false);
        #[cfg(test)]
        if let Some(observed) = self.keyboard.observed.borrow_mut().as_mut() {
            observed.push(target);
            return;
        }
        match target {
            Target::Tab(Page::Volume) => self.to_page(Page::Volume),
            Target::Settings(link) => load::open_settings(link),
            _ => {}
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn six_routes_order_wrap_and_absence() {
        let all: Vec<_> = order().collect();
        use scene::SettingsLink::*;
        assert_eq!(
            all,
            [
                Target::Settings(Wifi),
                Target::Settings(Bluetooth),
                Target::Settings(Security),
                Target::Settings(Quiet),
                Target::Settings(Display),
                Target::Tab(Page::Volume)
            ]
        );
        let mut current = None;
        for &t in &all {
            current = step(current, false, &all);
            assert_eq!(current, Some(t));
        }
        assert_eq!(step(current, false, &all), Some(all[0]));
        current = None;
        for &t in all.iter().rev() {
            current = step(current, true, &all);
            assert_eq!(current, Some(t));
        }
        assert_eq!(step(current, true, &all), Some(all[5]));
        let window = &all[1..4];
        assert_eq!(step(Some(all[0]), false, window), Some(all[1]));
        assert_eq!(step(current, true, &[]), None);
    }
    #[test]
    #[ignore = "explicit hosted owned Island; synthetic route sink; never opens Settings"]
    fn owned_keyboard_routes() {
        assert!(matches!(
            std::env::var("GITHUB_REF").as_deref(),
            Ok("refs/heads/design/island-3-1-6-final-readiness"
                | "refs/heads/design/island-3-1-7-visual-perfection"
                | "refs/heads/design/island-3-1-8-visual-performance")
        ));
        for (key, value) in [
            ("GITHUB_ACTIONS", "true"),
            ("RUNNER_ENVIRONMENT", "github-hosted"),
            ("RUNNER_OS", "Windows"),
            ("GITHUB_REPOSITORY", "Forz1k/NEXORA"),
            ("GITHUB_EVENT_NAME", "push"),
            ("NEXORA_ISLAND_HOSTED_HWND", "1"),
        ] {
            assert_eq!(std::env::var(key).as_deref(), Ok(value));
        }
        let island = Island::open(false).expect("owned HWND");
        let d = &island.data;
        let w = d.window.get();
        d.reference_clock.set(Some([2026, 12, 3, 31, 12, 0, 0, 0]));
        d.no_motion.set(true);
        d.keyboard.observed.replace(Some(vec![]));
        d.pinned.set(true);
        d.target();
        d.paint_layout(true);
        unsafe { UpdateWindow(w) };
        let key = |v: usize| unsafe {
            SendMessageW(w, 0x100, v, 0);
        };
        key(9);
        assert_eq!(d.keyboard.current(), None);
        if !d.focus_keyboard(w) {
            println!(
                "NX316_ROUTE_KEYS=PARTIAL;OS_DENIED_EXPLICIT_ACTIVATION;no_foreground_override;UIA=NOT_RUN"
            );
            return;
        }
        assert_eq!(d.available_key_routes(w), order().collect::<Vec<_>>());
        let expected: Vec<_> = order().collect();
        #[cfg(feature = "gsmtc-media")]
        let dir = {
            let p = std::path::PathBuf::from(std::env::var_os("RUNNER_TEMP").unwrap())
                .join("nx316-keyboard-frames");
            std::fs::create_dir(&p).unwrap();
            p
        };
        for (i, &route) in expected.iter().enumerate() {
            key(9);
            assert_eq!(d.keyboard.current(), Some(route));
            assert_eq!(d.keyboard.painted.get().map(|r| r.target), Some(route));
            #[cfg(feature = "gsmtc-media")]
            super::super::liquid_qa::capture_art(d, &dir, &format!("route-{}", i + 1));
            key(if i % 2 == 0 { 13 } else { 32 });
        }
        assert_eq!(d.keyboard.observed.borrow().as_ref().unwrap(), &expected);
        unsafe {
            SendMessageW(w, 0x100, 13, 1 << 30);
        };
        assert_eq!(d.keyboard.observed.borrow().as_ref().unwrap().len(), 6);
        let copy = |shift: u8| {
            let mut state = [0u8; 256];
            assert_ne!(unsafe { GetKeyboardState(state.as_mut_ptr()) }, 0);
            let original = state;
            state[16] = shift;
            assert_ne!(unsafe { SetKeyboardState(state.as_ptr()) }, 0);
            original
        };
        #[link(name = "user32")]
        unsafe extern "system" {
            fn SendMessageW(w: Raw, m: u32, a: usize, b: isize) -> isize;
            fn GetKeyboardState(s: *mut u8) -> i32;
            fn SetKeyboardState(s: *const u8) -> i32;
        }
        struct Restore([u8; 256]);
        impl Drop for Restore {
            fn drop(&mut self) {
                unsafe {
                    SetKeyboardState(self.0.as_ptr());
                }
            }
        }
        {
            let _restore = Restore(copy(0x80));
            for t in expected[..5].iter().rev() {
                key(9);
                assert_eq!(d.keyboard.current(), Some(*t));
            }
        }
        // The real resizing path invalidates the published scene. Pressing Enter
        // before an intervening successful WM_PAINT must not dispatch the old tile.
        d.qa_width.set(Some(340));
        d.paint_layout(true);
        assert!(d.drawn.get().is_none());
        key(32);
        assert_eq!(d.keyboard.observed.borrow().as_ref().unwrap().len(), 6);
        unsafe { UpdateWindow(w) };
        assert_eq!(d.available_key_routes(w).len(), 6);
        // Actual WM_KILLFOCUS through Windows, not an injected boolean.
        unsafe { SetFocus(null_mut()) };
        assert!(!d.keyboard.explicit.get());
        assert_eq!(d.keyboard.current(), None);
        key(9);
        key(13);
        assert_eq!(d.keyboard.observed.borrow().as_ref().unwrap().len(), 6);
        assert!(d.focus_keyboard(w));
        key(9);
        assert_eq!(d.keyboard.current(), Some(expected[0]));
        key(27);
        assert!(!d.keyboard.explicit.get());
        assert_eq!(d.keyboard.current(), None);
        assert_ne!(unsafe { GetFocus() }, w);
        assert_eq!(d.curve.get().to, 0.);
        key(9);
        key(32);
        assert_eq!(d.curve.get().to, 0.);
        assert_eq!(d.keyboard.observed.borrow().as_ref().unwrap().len(), 6);
        println!(
            "NX316_ROUTE_KEYS=PASS;actual_WM_KEYDOWN;forward=6;reverse=5;actions=6;repeat_resize_blur_close=DENIED;os_changes=0;UIA=NOT_RUN;physical=NOT_RUN"
        );
    }
}
