//! Explicit default-No owner consent. No session, preference or name is saved.
use super::{Data, KillTimer, Page, Raw, SetTimer, privacy, session_notice, wide};
use std::{
    cell::{Cell, RefCell},
    ptr::null_mut,
};
#[link(name = "user32")]
unsafe extern "system" {
    fn MessageBoxW(w: Raw, text: *const u16, title: *const u16, flags: u32) -> i32;
}
#[derive(Default)]
pub(super) struct State {
    client: RefCell<Option<privacy::Client>>,
    last: RefCell<privacy::View>,
    registered: Cell<bool>,
    epoch: Cell<u64>,
    failed: Cell<bool>,
    offset: Cell<usize>,
}
impl State {
    #[cfg(test)]
    pub(super) fn inject_fixture(&self, v: privacy::View) {
        self.client.replace(Some(privacy::Client::fixture(
            v,
            std::time::Instant::now() + privacy::LEASE,
        )));
    }
    pub fn enabled(&self) -> bool {
        self.client.borrow().is_some()
    }
    pub fn view(&self) -> privacy::View {
        self.client.borrow().as_ref().map_or_else(
            || {
                if self.failed.get() {
                    privacy::View::Unavailable
                } else {
                    privacy::View::Off
                }
            },
            privacy::Client::read,
        )
    }
    pub fn offset(&self, total: usize) -> usize {
        self.offset.get().min(total.saturating_sub(1) / 2 * 2)
    }
    pub fn forward(&self) {
        let n = self.view().count();
        self.offset.set(if n > 2 {
            (self.offset(n) + 2) % n.next_multiple_of(2)
        } else {
            0
        });
    }
    pub fn stop(&self, w: Raw) {
        self.offset.set(0);
        self.epoch.set(self.epoch.get().wrapping_add(1));
        self.client.borrow_mut().take();
        self.last.replace(privacy::View::Off);
        self.failed.set(false);
        if self.registered.replace(false) {
            unsafe { KillTimer(w, privacy::TICK) };
            session_notice::release(w);
        }
    }
    pub fn toggle(&self, d: &Data, w: Raw) {
        if self.enabled() {
            self.stop(w);
            d.paint_layout(true);
            d.redraw();
            return;
        }
        if self.registered.get()
            || d.reference_scene()
            || !d.focus_pointer_available(w)
            || d.page.get() != Page::Privacy
            || !d.pinned.get()
        {
            return;
        }
        self.failed.set(false);
        if !session_notice::acquire(w) {
            self.failed.set(true);
            d.redraw();
            return;
        }
        let epoch = self.epoch.get();
        self.registered.set(true);
        let yes = unsafe {
            MessageBoxW(w,wide("До 10 минут показывать имена процессов с наблюдаемыми активными сессиями микрофона? Звук не записывается и никуда не передаётся. Отключение, блокировка, сон или скрытие острова прекращают доступ.").as_ptr(),wide("NEXORA · Метаданные микрофона").as_ptr(),0x4|0x100|0x20)
        } == 6;
        if self.epoch.get() != epoch {
            return;
        }
        if !yes || !d.focus_pointer_available(w) || !d.pinned.get() || d.page.get() != Page::Privacy
        {
            self.stop(w);
            d.redraw();
            return;
        }
        let c = privacy::Client::open();
        if c.is_none() || unsafe { SetTimer(w, privacy::TICK, 400, null_mut()) } == 0 {
            drop(c);
            self.stop(w);
            self.failed.set(true);
        } else {
            self.client.replace(c);
        }
        d.prepared.borrow_mut().take();
        d.invalidate_border_cache();
        d.paint_layout(true);
        d.redraw();
    }
    pub fn tick(&self, d: &Data, w: Raw) {
        if !self.enabled() {
            return;
        }
        if !d.focus_pointer_available(w)
            || self.client.borrow().as_ref().is_some_and(|c| c.expired())
        {
            self.stop(w);
            d.paint_layout(true);
            d.redraw();
            return;
        }
        let v = self.view();
        if *self.last.borrow() != v {
            self.last.replace(v);
            d.paint_layout(true);
            d.redraw();
        }
    }
}

#[cfg(test)]
mod tests {
    use super::super::*;
    #[test]
    #[ignore = "Hosted owned HWND + injected synthetic session metadata, never opens capture devices"]
    fn owned_metadata_ui() {
        assert!(matches!(
            std::env::var("GITHUB_REF").as_deref(),
            Ok("refs/heads/design/island-3-1-liquid-motion"
                | "refs/heads/design/island-3-1-1-physical-polish"
                | "refs/heads/design/island-3-1-2-living-glass"
                | "refs/heads/design/island-3-1-3-art-qa"
                | "refs/heads/design/island-3-1-4-premium-motion-living-glass"
                | "refs/heads/design/island-3-1-5-motion-composition-final-art"
                | "refs/heads/design/island-3-1-6-final-readiness"
                | "refs/heads/design/island-3-1-7-visual-perfection"
                | "refs/heads/design/island-3-1-8-visual-performance")
        ));
        for (k, v) in [
            ("GITHUB_ACTIONS", "true"),
            ("RUNNER_ENVIRONMENT", "github-hosted"),
            ("RUNNER_OS", "Windows"),
            ("GITHUB_REPOSITORY", "Forz1k/NEXORA"),
            ("GITHUB_EVENT_NAME", "push"),
            ("NEXORA_ISLAND_HOSTED_HWND", "1"),
        ] {
            assert_eq!(std::env::var(k).as_deref(), Ok(v));
        }
        let dir = std::path::PathBuf::from(std::env::var_os("RUNNER_TEMP").unwrap())
            .join("nx31-privacy-qa");
        assert!(dir.is_dir() && dir.read_dir().unwrap().next().is_none());
        let island = Island::open(false).expect("exclusive synthetic window");
        let d = &island.data;
        let w = d.window.get();
        d.reference_clock.set(Some([2026, 12, 3, 30, 22, 48, 0, 0]));
        d.no_motion.set(true);
        d.pinned.set(true);
        d.target();
        d.to_page(Page::Privacy);
        d.light_since.set(None);
        assert!(d.focus_pointer_available(w));
        assert!(!d.privacy.enabled());
        assert!(matches!(d.privacy.view(), privacy::View::Off));
        let cap = |name| {
            d.paint_layout(true);
            d.redraw();
            unsafe {
                UpdateWindow(w);
            }
            assert_eq!(
                d.drawn.get(),
                Some((
                    d.page.get(),
                    d.logical(d.size.get().0),
                    d.logical(d.size.get().1)
                )),
                "An actual WM_PAINT, not WM_PRINTCLIENT, must authorize controls"
            );
            reference_qa::capture(&island, &dir, name);
        };
        cap("off.bmp");
        assert_eq!(
            scene::SettingsLink::MicrophonePrivacy.uri(),
            "ms-settings:privacy-microphone"
        );
        assert!(
            scene::buttons(d, d.logical(d.size.get().0))
                .iter()
                .any(|b| b.target == Target::Settings(scene::SettingsLink::MicrophonePrivacy))
        );
        let inject = |v| d.privacy.inject_fixture(v);
        inject(privacy::View::Unavailable);
        cap("unavailable.bmp");
        assert!(d.has_privacy_pill());
        inject(privacy::View::Observed);
        cap("observed.bmp");
        assert!(!d.has_privacy_pill());
        inject(privacy::View::Active(
            vec![
                "ExampleA.exe".into(),
                "ExampleB.exe".into(),
                "ExampleC.exe".into(),
            ],
            true,
        ));
        assert!(d.has_privacy_pill());
        assert!(!d.border_cache_safe_scene());
        cap("active.bmp");
        unsafe {
            SendMessageW(w, 0x202, 0, d.test_point(Target::PrivacyMore));
        }
        assert_eq!(d.privacy.offset(3), 2);
        cap("more.bmp");
        // A message to our HWND, not a workstation lock. All metadata is synthetic.
        #[link(name = "user32")]
        unsafe extern "system" {
            fn SendMessageW(w: Raw, msg: u32, a: usize, b: isize) -> isize;
            fn UpdateWindow(w: Raw) -> i32;
        }
        unsafe {
            SendMessageW(w, 0x02b1, 7, 0);
        }
        assert!(!d.privacy.enabled() && !d.has_privacy_pill());
        assert!(matches!(d.privacy.view(), privacy::View::Off));
        cap("revoked.bmp");
        assert!(
            std::fs::read(dir.join("off.bmp")).unwrap()
                == std::fs::read(dir.join("revoked.bmp")).unwrap(),
            "Off and revoked must have identical visual output"
        );
        for (a, b) in [
            ("off", "unavailable"),
            ("observed", "unavailable"),
            ("active", "more"),
        ] {
            assert!(
                std::fs::read(dir.join(format!("{a}.bmp"))).unwrap()
                    != std::fs::read(dir.join(format!("{b}.bmp"))).unwrap(),
                "States {a} and {b} must differ"
            );
        }
        // Exercise both real click regions in a split compact pill, not just the
        // model widths or the (different) branded visual design fixture.
        d.dismiss_expansion();
        d.focus
            .set(Focus::Paused(std::time::Duration::from_secs(300)));
        let compact = |name| {
            d.paint_layout(true);
            d.redraw();
            unsafe {
                UpdateWindow(w);
            }
            assert!(d.frame.get().unwrap().compact());
            reference_qa::capture(&island, &dir, name);
            d.compact_layout(d.logical(d.size.get().0))
                .activity
                .expect("right capsule")
        };
        inject(privacy::View::Unavailable);
        compact("compact-unavailable.bmp");
        inject(privacy::View::Active(vec!["ExampleA.exe".into()], false));
        let r = compact("compact-split.bmp");
        assert!(r.r - r.l >= 175);
        // A synthetic named track with no art intentionally uses the real fallback.
        // No media worker is created and no system media information is requested.
        d.media_enabled.set(true);
        d.media_view.borrow_mut().title = "Орбита".into();
        assert_eq!(d.compact_activity_widths(), (200, 200));
        compact("mixed-active.bmp");
        inject(privacy::View::Unavailable);
        assert_eq!(d.compact_activity_widths(), (200, 200));
        compact("mixed-unknown.bmp");
        d.privacy.stop(w);
        assert_eq!(d.compact_activity_widths(), (200, 86));
        compact("mixed-off.bmp");
        d.media_enabled.set(false);
        d.media_view.borrow_mut().title.clear();
        inject(privacy::View::Active(vec!["ExampleA.exe".into()], false));
        d.paint_layout(true);
        let hit = |x: i32| unsafe {
            let l = ((d.dip(18) as isize) << 16) | d.dip(x) as isize;
            SendMessageW(w, 0x201, 1, l);
            SendMessageW(w, 0x202, 0, l);
        };
        let xy = |x: i32| ((d.dip(18) as isize) << 16) | d.dip(x) as isize;
        unsafe {
            SendMessageW(w, 0x201, 1, xy(r.l + 15));
            SendMessageW(w, 0x202, 0, xy(r.r - 28));
        }
        assert_eq!(
            d.curve.get().to,
            0.,
            "cross-segment release cannot open the timer"
        );
        unsafe {
            SendMessageW(w, 0x202, 0, xy(r.r - 28));
        }
        assert_eq!(
            d.curve.get().to,
            0.,
            "unpaired compact release must not act"
        );
        hit(r.r - 28);
        assert_eq!(d.page.get(), Page::Timer);
        assert_eq!(d.curve.get().to, 1.);
        // A real owned Timer page must retain the privacy observation, even while
        // the independent timer owns the expanded panel. Sample the known marker
        // centre in the synthetic offscreen fixture; this is no desktop capture.
        let active_pixel = |name: &'static str| {
            cap(name);
            let bmp = std::fs::read(dir.join(name)).unwrap();
            let width = i32::from_le_bytes(bmp[18..22].try_into().unwrap());
            let x = d.logical(width) - 50;
            let y = d.fit_y(20);
            let at = 54 + 4 * (d.dip(y) * width + d.dip(x)) as usize;
            [bmp[at], bmp[at + 1], bmp[at + 2]]
        };
        assert_eq!(active_pixel("timer-active.bmp"), [0x4d, 0x9a, 0xff]);
        let neutral = d.look.get().tint(0xb3b1c3).to_le_bytes();
        let neutral = [neutral[0], neutral[1], neutral[2]];
        inject(privacy::View::Unavailable);
        assert_eq!(active_pixel("timer-unknown.bmp"), neutral);
        d.privacy.stop(w);
        let off = active_pixel("timer-off.bmp");
        assert_ne!(off, [0x4d, 0x9a, 0xff]);
        assert_ne!(off, neutral);
        inject(privacy::View::Active(vec!["ExampleA.exe".into()], false));
        println!(
            "NX311_EXPANDED_PRIVACY active=ORANGE unavailable=NEUTRAL revoked=ABSENT desktop=NOT_CAPTURED"
        );
        d.dismiss_expansion();
        d.paint_layout(true);
        let r = d
            .compact_layout(d.logical(d.size.get().0))
            .activity
            .unwrap();
        hit(r.l + 15);
        assert_eq!(d.page.get(), Page::Privacy);
        assert_eq!(d.curve.get().to, 1.);
        assert!(
            matches!(d.focus.get(), Focus::Paused(_)),
            "opening either side must not modify the timer"
        );
        if !high_contrast() {
            let old_living = d.living.get();
            d.set_living(behavior::Living {
                ambient: 0,
                cursor: 0,
                ..old_living
            });
            d.system_reduced.set(false);
            d.no_motion.set(false);
            d.light_since.set(None);
            d.set_behavior(behavior::Behavior {
                border: 1,
                ..Default::default()
            });
            d.light_since.set(None);
            d.redraw();
            unsafe {
                UpdateWindow(w);
            }
            assert!(
                d.border_timer.get()
                    && !d.border_cache_eligible()
                    && d.border_cache.borrow().is_none()
            );
            #[link(name = "user32")]
            unsafe extern "system" {
                fn GetUpdateRect(w: Raw, r: *mut Rect, erase: i32) -> i32;
            }
            assert_eq!(
                unsafe { GetUpdateRect(w, null_mut(), 0) },
                0,
                "initial owned paint drained"
            );
            let phase = d.border_phase(Instant::now());
            std::thread::sleep(std::time::Duration::from_millis(100));
            unsafe {
                SendMessageW(w, 0x113, BORDER_TICK, 0);
            }
            assert_ne!(
                unsafe { GetUpdateRect(w, null_mut(), 0) },
                0,
                "private decorated WM_PAINT requested"
            );
            unsafe {
                UpdateWindow(w);
            }
            assert_ne!(phase, d.border_phase(Instant::now()));
            assert!(d.border_cache.borrow().is_none());
            d.no_motion.set(true);
            d.set_behavior(behavior::Behavior::default());
            d.set_living(old_living);
            println!(
                "NX312_PRIVATE_FLOW timer=ON cache=NONE actual_invalidation=PASS synthetic_metadata_only"
            );
        }
        d.privacy.client.replace(Some(privacy::Client::fixture(
            privacy::View::Observed,
            Instant::now(),
        )));
        d.privacy.tick(d, w);
        assert!(!d.privacy.enabled());
        // Default/off Clipboard page with synthetic clock, no clipboard registration.
        // Its production message boundary does NOT depend on reveal or on a test clock.
        d.to_page(Page::Clipboard);
        unsafe {
            UpdateWindow(w);
        }
        reference_qa::verify_clipboard_print_denied(&island);
        println!(
            "NX311_CLIPBOARD_PRINT denied=WM_PRINT_CLIENT|WM_PRINT_OTHER|WM_PRINTCLIENT own_window=YES desktop=NOT_CAPTURED"
        );
        // Same synthetic two-capsule HWND; no SendInput, system setting, capture or foreign app.
        // Fail the clear-before-morph, then the restore-before-flat path. Both must hide.
        d.dismiss_expansion();
        d.paint_layout(true);
        assert!(!d.loose.get());
        d.force_bad_region.set(true);
        assert!(!d.enter_loose(w));
        assert!(d.region_failed.get() && unsafe { IsWindowVisible(w) } == 0);
        d.force_bad_region.set(false);
        d.paint_layout(true);
        assert!(d.enter_loose(w));
        d.force_bad_region.set(true);
        assert!(!d.enter_flat(w));
        assert!(d.region_failed.get() && unsafe { IsWindowVisible(w) } == 0);
        d.force_bad_region.set(false);
        d.paint_layout(true);
        assert!(d.enter_loose(w));
        assert!(d.enter_flat(w));
        assert!(!d.loose.get() && d.flat.get());
        #[link(name = "user32")]
        unsafe extern "system" {
            fn GetWindowRgn(w: Raw, r: Raw) -> i32;
        }
        #[link(name = "gdi32")]
        unsafe extern "system" {
            fn PtInRegion(r: Raw, x: i32, y: i32) -> i32;
        }
        let row = d.frame.get().unwrap().row;
        let right = row.activity.expect("paused timer remains");
        let rgn = unsafe { CreateRoundRectRgn(0, 0, 1, 1, 0, 0) };
        assert!(!rgn.is_null());
        let kind = unsafe { GetWindowRgn(w, rgn) };
        let center = unsafe { PtInRegion(rgn, d.dip((row.core.r + row.core.l) / 2), d.dip(18)) };
        let gap = unsafe { PtInRegion(rgn, d.dip((row.core.r + right.l) / 2), d.dip(18)) };
        unsafe { DeleteObject(rgn) };
        assert_ne!(kind, 0);
        assert_ne!(center, 0);
        assert_eq!(gap, 0, "flat fallback must retain the click-through gap");
        println!(
            "NX311_NATIVE_INPUT paired_split=PASS cross_segment=DENIED unpaired=DENIED region_clear_failure=HIDDEN flat_restore_failure=HIDDEN flat_gap=TRANSPARENT"
        );
        println!(
            "NX31_PRIVACY_UI states=11 split=PASS lock=REVOKED deadline=OFF desktop=NOT_CAPTURED source=INJECTED_ONLY private_print=DENIED"
        );
    }
}
