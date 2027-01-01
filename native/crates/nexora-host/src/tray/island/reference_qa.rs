//! Only compiled into tests of the optional media build. Render fixed synthetic snapshots on
//! the real GDI Island window; never request a screen DC, live media, audio, or desktop frames.
use super::*;
use std::io::Write;
use std::path::Path;

#[link(name = "gdi32")]
unsafe extern "system" {
    fn CreateCompatibleDC(dc: Raw) -> Raw;
    fn CreateDIBSection(
        dc: Raw,
        header: *const u8,
        usage: u32,
        bits: *mut Raw,
        section: Raw,
        offset: u32,
    ) -> Raw;
    fn SelectObject(dc: Raw, object: Raw) -> Raw;
    fn DeleteDC(dc: Raw) -> i32;
    fn PtInRegion(r: Raw, x: i32, y: i32) -> i32;
    fn GdiFlush() -> i32;
}
#[link(name = "user32")]
unsafe extern "system" {
    fn GetWindowRgn(w: Raw, r: Raw) -> i32;
    fn UpdateWindow(w: Raw) -> i32;
    fn GetUpdateRect(w: Raw, rect: *mut super::Rect, erase: i32) -> i32;
    fn SendMessageW(w: Raw, msg: u32, a: usize, b: isize) -> isize;
}

/// Only explicitly owned design branches may render; anything else fails the exact comparison.
fn render_ref() -> &'static str {
    const HOME: &str = "refs/heads/feature/liquid-aurora-reference-reconstruction";
    const EXPRESSIVE: &str = "refs/heads/design/island-expressive-v1";
    const GLASS: &str = "refs/heads/design/island-glass-v2";
    const DYNAMIC: &str = "refs/heads/design/dynamic-island-2";
    const MEDIA: &str = "refs/heads/feature/island-media-ui-v2";
    const SYSTEM: &str = "refs/heads/feature/island-system-ui-v1";
    const COMBINED: &str = "refs/heads/integration/dynamic-island-2-p4-p5";
    const TOAST: &str = "refs/heads/integration/dynamic-island-2-p4-p5-toast-qa";
    match std::env::var("GITHUB_REF").as_deref() {
        Ok(HOME) => HOME,
        Ok(EXPRESSIVE) => EXPRESSIVE,
        Ok(GLASS) => GLASS,
        Ok(DYNAMIC) => DYNAMIC,
        Ok(MEDIA) => MEDIA,
        Ok(SYSTEM) => SYSTEM,
        Ok(COMBINED) => COMBINED,
        Ok(TOAST) => TOAST,
        Ok("refs/heads/design/island-3-liquid-motion-v3-0") => {
            "refs/heads/design/island-3-liquid-motion-v3-0"
        }
        Ok("refs/heads/design/island-3-1-2-living-glass") => {
            "refs/heads/design/island-3-1-2-living-glass"
        }
        Ok("refs/heads/design/island-3-1-3-art-qa") => "refs/heads/design/island-3-1-3-art-qa",
        Ok("refs/heads/design/island-3-1-4-premium-motion-living-glass") => {
            "refs/heads/design/island-3-1-4-premium-motion-living-glass"
        }
        Ok("refs/heads/design/island-3-1-5-motion-composition-final-art") => {
            "refs/heads/design/island-3-1-5-motion-composition-final-art"
        }
        Ok("refs/heads/design/island-3-1-6-final-readiness") => {
            "refs/heads/design/island-3-1-6-final-readiness"
        }
        Ok("refs/heads/design/island-3-1-7-visual-perfection") => {
            "refs/heads/design/island-3-1-7-visual-perfection"
        }
        Ok("refs/heads/design/island-3-1-8-visual-performance") => {
            "refs/heads/design/island-3-1-8-visual-performance"
        }
        _ => "refs/heads/design/liquid-reference-rc",
    }
}

pub(super) fn capture(island: &Island, dir: &Path, name: &str) {
    capture_on(island, dir, name, None)
}
fn capture_on(island: &Island, dir: &Path, name: &str, background: Option<u32>) {
    capture_or_verify(island, Some((dir, name, background)));
}
pub(super) fn verify_clipboard_print_denied(island: &Island) {
    assert_eq!(island.data.page.get(), Page::Clipboard);
    capture_or_verify(island, None);
}
fn capture_or_verify(island: &Island, output: Option<(&Path, &str, Option<u32>)>) {
    let w = island.data.window.get();
    let mut pid = 0;
    let mut r = Rect::default();
    assert!(island.live() && !w.is_null());
    assert_ne!(
        unsafe { super::super::GetWindowThreadProcessId(w, &mut pid) },
        0
    );
    assert_eq!(pid, std::process::id());
    assert_ne!(unsafe { IsWindowVisible(w) }, 0);
    assert_ne!(unsafe { GetClientRect(w, &mut r) }, 0);
    assert!((48..=1200).contains(&r.r) && (15..=1000).contains(&r.b));
    let expanded = island.data.curve.get().to == 1.;
    if expanded {
        assert!(r.r >= island.data.dip(340));
        assert_eq!(island.data.logical(r.b), island.data.content_height.get());
    } else {
        assert_eq!(island.data.logical(r.r), island.data.pill_width());
        assert_eq!(island.data.logical(r.b), scene::COMPACT_H);
    }
    let region = unsafe { CreateRoundRectRgn(0, 0, 4, 4, 1, 1) };
    assert!(!region.is_null());
    assert!(unsafe { GetWindowRgn(w, region) } > 0);
    assert_ne!(
        unsafe { PtInRegion(region, r.r / 2, island.data.dip(18)) },
        0
    );
    if expanded {
        assert_ne!(
            unsafe { PtInRegion(region, r.r / 2, island.data.dip(45)) },
            0,
            "expanded Island has one connected surface, no detached pill"
        );
        assert_ne!(
            unsafe { PtInRegion(region, r.r / 2, island.data.dip(68)) },
            0
        );
    }
    unsafe { DeleteObject(region) };
    let bytes = (4 * r.r * r.b) as usize;
    #[repr(C, align(4))]
    struct BitmapHeader([u8; 40]);
    let mut aligned = BitmapHeader([0u8; 40]);
    let info = &mut aligned.0;
    info[0..4].copy_from_slice(&40u32.to_le_bytes());
    info[4..8].copy_from_slice(&r.r.to_le_bytes());
    info[8..12].copy_from_slice(&(-r.b).to_le_bytes());
    info[12..14].copy_from_slice(&1u16.to_le_bytes());
    info[14..16].copy_from_slice(&32u16.to_le_bytes());
    info[20..24].copy_from_slice(&(bytes as u32).to_le_bytes());
    let mut bits = null_mut();
    let dc = unsafe { CreateCompatibleDC(null_mut()) };
    assert!(!dc.is_null());
    let bmp = unsafe { CreateDIBSection(dc, info.as_ptr(), 0, &mut bits, null_mut(), 0) };
    assert!(!bmp.is_null() && !bits.is_null());
    let old = unsafe { SelectObject(dc, bmp) };
    assert!(!old.is_null() && old as isize != -1);
    // WM_PRINTCLIENT is only delivered to the verified process-owned window. Its handler uses
    // paint::render, the exact scene also used by WM_PAINT. Not a physical screenshot.
    let Some((dir, name, background)) = output else {
        for (message, flags) in [(0x317, 4), (0x317, 0x32), (0x318, 4)] {
            unsafe {
                GdiFlush();
                std::ptr::write_bytes(bits.cast::<u8>(), 0xa5, bytes);
                SendMessageW(w, message, dc as usize, flags);
                GdiFlush();
            }
            assert!(
                unsafe { std::slice::from_raw_parts(bits.cast::<u8>(), bytes) }
                    .iter()
                    .all(|p| *p == 0xa5),
                "private clipboard page touched caller DC"
            );
        }
        unsafe {
            SelectObject(dc, old);
            DeleteObject(bmp);
            DeleteDC(dc);
        }
        return; // Denial produces no pixel artifact.
    };
    if island.data.privacy.enabled() {
        // Only a test-injected metadata Client exists; do not open any source.
        // Before exporting the synthetic view below, exercise an offscreen print
        // as a production caller. A private frame must not touch a single byte.
        let clock = island.data.reference_clock.replace(None);
        assert!(clock.is_some());
        unsafe {
            std::ptr::write_bytes(bits.cast::<u8>(), 0xA5, bytes);
            SendMessageW(w, 0x318, dc as usize, 4);
            GdiFlush();
        }
        let unchanged = unsafe { std::slice::from_raw_parts(bits.cast::<u8>(), bytes) }
            .iter()
            .all(|p| *p == 0xA5);
        island.data.reference_clock.set(clock);
        assert!(
            unchanged,
            "live-mode WM_PRINTCLIENT must not draw or clear the caller's DC"
        );
    }
    if island.data.page.get() == Page::Clipboard {
        for (message, flags) in [(0x317, 4), (0x317, 0x32), (0x318, 4)] {
            unsafe {
                GdiFlush();
                std::ptr::write_bytes(bits.cast::<u8>(), 0xa5, bytes);
                SendMessageW(w, message, dc as usize, flags);
                GdiFlush();
            }
            assert!(
                unsafe { std::slice::from_raw_parts(bits.cast::<u8>(), bytes) }
                    .iter()
                    .all(|p| *p == 0xa5)
            );
        }
        unsafe {
            std::ptr::write_bytes(bits.cast::<u8>(), 0, bytes);
        }
        super::paint::render_synthetic_clipboard_off(dc, w, &island.data);
    } else {
        unsafe { SendMessageW(w, 0x318, dc as usize, 4) };
    }
    unsafe { GdiFlush() };
    let mut pixels = unsafe { std::slice::from_raw_parts(bits.cast::<u8>(), bytes) }.to_vec();
    unsafe {
        SelectObject(dc, old);
        DeleteObject(bmp);
        DeleteDC(dc);
    }
    if !high_contrast()
        && island.data.look.get().theme == 0
        && matches!(name, "10-home-expanded.bmp" | "17-widgets.bmp")
    {
        // The default neutral glyphs must really be present in owned HWND pixels.
        // Do not confuse a route or catalogue type with a measured On status.
        // Ignore the shell, labels, artwork and semantic LEDs: test only the glyph boxes.
        let d = &island.data;
        let width = d.logical(r.r);
        let dp = |n| d.dip(n);
        let mut checked = 0;
        let mut assert_neutral = |x: i32, y: i32, s: i32| {
            let (l, t, size) = (dp(x), dp(y), dp(s));
            assert!(l >= 0 && t >= 0 && size > 0 && l + size <= r.r && t + size <= r.b);
            let mut bright = 0;
            let mut saturated = 0;
            for yy in t..t + size {
                for xx in l..l + size {
                    let at = (4 * (yy * r.r + xx)) as usize;
                    let p = &pixels[at..at + 3]; // 32-bit top-down DIB: B,G,R
                    let lo = *p.iter().min().unwrap();
                    let hi = *p.iter().max().unwrap();
                    if hi > 120 {
                        bright += 1;
                        if hi - lo > 48 {
                            saturated += 1;
                        }
                    }
                }
            }
            assert!(bright >= 12, "neutral glyph missing at ({x},{y})");
            assert_eq!(saturated, 0, "non-semantic bright color at ({x},{y})");
            checked += 1;
        };
        if name == "10-home-expanded.bmp" {
            for b in scene::buttons(d, width)
                .iter()
                .filter(|b| scene::is_home_tile(Page::Home, b.target))
            {
                let top = d.fit_y(b.area.t);
                let bottom = d.fit_y(if b.text.is_empty() {
                    b.area.b
                } else {
                    b.area.t + if b.area.b - b.area.t < 60 { 25 } else { 41 }
                });
                let size =
                    (if b.area.b - b.area.t < 60 { 19 } else { 26 }).min((bottom - top - 2).max(1));
                assert_neutral(
                    (b.area.l + b.area.r - size) / 2,
                    (top + bottom - size) / 2,
                    size,
                );
            }
            assert_eq!(checked, 6);
        } else {
            let small = scene::narrow(width);
            for card in scene::widget_cards(width) {
                if small {
                    let b = scene::widget_preview_bounds(card, small);
                    let group = scene::widget_preview(d.fit_y(b.t), d.fit_y(b.b), small)
                        .expect("catalogue glyph preview");
                    assert_neutral(
                        (card.l + card.r - group.icon_size) / 2,
                        group.icon_top,
                        group.icon_size,
                    );
                } else {
                    let row = scene::widget_list_row(d.fit_y(card.t), d.fit_y(card.b));
                    assert_neutral(card.l + 4, row.icon_top, row.icon_size);
                }
            }
            assert_eq!(checked, 12);
        }
        println!(
            "NEXORA_STRICT_GLYPHS=PASS;owned_hwnd;frame={name};regions={checked};bright_nonsemantic_color=0"
        );
    }
    if let Some(bg) = background {
        assert!(
            !expanded,
            "synthetic background is only for compact native alpha QA"
        );
        let mut words: Vec<u32> = pixels
            .as_chunks::<4>()
            .0
            .iter()
            .map(|p| u32::from_le_bytes(*p))
            .collect();
        layer::cut(&mut words, r.r, &island.data.shapes(r.r, r.b));
        for (p, x) in pixels.as_chunks_mut::<4>().0.iter_mut().zip(words) {
            let a = x >> 24;
            let mut v = 0u32;
            for shift in [0, 8, 16] {
                let channel =
                    ((x >> shift) & 255) + (((bg >> shift) & 255) * (255 - a) + 127) / 255;
                v |= channel.min(255) << shift;
            }
            p.copy_from_slice(&v.to_le_bytes());
        }
    }
    assert!(
        pixels
            .as_chunks::<4>()
            .0
            .iter()
            .any(|p| p[0] != pixels[0] || p[1] != pixels[1] || p[2] != pixels[2])
    );
    let mut f = std::fs::OpenOptions::new()
        .write(true)
        .create_new(true)
        .open(dir.join(name))
        .unwrap();
    f.write_all(b"BM").unwrap();
    f.write_all(&((54 + bytes) as u32).to_le_bytes()).unwrap();
    f.write_all(&[0; 4]).unwrap();
    f.write_all(&54u32.to_le_bytes()).unwrap();
    f.write_all(info).unwrap();
    f.write_all(&pixels).unwrap();
}

#[test]
#[ignore = "explicit owned Island rendering on a disposable hosted runner only"]
fn native_reference_owned_frames() {
    for (name, value) in [
        ("GITHUB_ACTIONS", "true"),
        ("GITHUB_EVENT_NAME", "push"),
        ("RUNNER_ENVIRONMENT", "github-hosted"),
        ("GITHUB_REPOSITORY", "Forz1k/NEXORA"),
        ("GITHUB_REF", render_ref()),
        ("NEXORA_ISLAND_HOSTED_HWND", "1"),
    ] {
        assert_eq!(std::env::var(name).as_deref(), Ok(value));
    }
    let dir = std::path::PathBuf::from(std::env::var_os("RUNNER_TEMP").unwrap())
        .join("island-reference-bmp");
    std::fs::create_dir(&dir).expect("Fresh test-owned output directory");
    let island = Island::open(false).expect("Owned GDI Island");
    let d = &island.data;
    let w = d.window.get();
    assert!(
        Island::open(false).is_none(),
        "same session cannot create second owned Island HWND"
    );
    d.reference_clock.set(Some([2026, 12, 0, 27, 3, 12, 0, 0]));
    *d.power.borrow_mut() = PowerView {
        source: "От сети · тестовый источник",
        battery: "Нет данных",
        percent: None,
        summary: "От сети · тестовый источник".into(),
    };
    d.no_motion.set(true);
    let id = d.window.get();
    // Exercise 100 real owned HWND geometry cycles without moving the user's cursor.
    for _ in 0..100 {
        let x = d.size.get().0 / 2;
        let y = d.dip(20);
        unsafe {
            let l = ((y as isize) << 16) | x as isize;
            SendMessageW(w, 0x201, 1, l);
            SendMessageW(w, 0x202, 0, l);
        }
        assert_eq!(d.curve.get().to, 1.);
        assert_eq!(d.window.get(), id);
        assert_eq!(d.shapes(d.size.get().0, d.size.get().1).len(), 1);
        unsafe {
            SendMessageW(w, 0x2a3, 0, 0);
        }
        assert_eq!(d.curve.get().to, 1., "leave is not close");
        let close = scene::close_area(d.logical(d.size.get().0));
        let x = d.dip((close.l + close.r) / 2);
        let y = d.dip((close.t + close.b) / 2);
        unsafe {
            let l = ((y as isize) << 16) | x as isize;
            SendMessageW(w, 0x201, 1, l);
            SendMessageW(w, 0x202, 0, l);
        }
        assert_eq!(d.curve.get().to, 0.);
        assert_eq!(d.window.get(), id);
        unsafe {
            SendMessageW(w, 0x200, 0, 0);
        }
        assert!(!d.hover.get(), "explicit collapse gates hover until leave");
        assert_eq!(d.logical(d.size.get().1), scene::COMPACT_H);
    }
    println!(
        "NEXORA_ISLAND_SINGLE_SURFACE=PASS;cycles=100;owned_hwnd;same_window;leave_does_not_close;independent_duplicate=NOT_CREATED"
    );
    capture(&island, &dir, "086-compact.bmp");
    // Reverse an in-flight geometry transition using actual owned-window click dispatch.
    // Inject elapsed time for reproducibility, not a claim of host frame rate.
    let old_reduced = d.system_reduced.replace(false);
    if !high_contrast() {
        d.no_motion.set(false);
        let click_header = || unsafe {
            let l = ((d.dip(20) as isize) << 16) | (d.size.get().0 / 2) as isize;
            SendMessageW(w, 0x201, 1, l);
            SendMessageW(w, 0x202, 0, l);
        };
        click_header();
        let opened = d.curve.get();
        assert!(opened.animating(Instant::now()));
        let mut sample = opened;
        sample.start = Instant::now() - std::time::Duration::from_millis(110);
        d.curve.set(sample);
        unsafe {
            SendMessageW(w, 0x113, MOTION_TICK, 0);
        }
        click_header();
        let reverse = d.curve.get();
        assert_eq!(reverse.to, 0.);
        assert!(reverse.from > 0. && reverse.from <= 1.);
        click_header();
        assert_eq!(d.curve.get().to, 1.);
        d.no_motion.set(true);
        d.dismiss_expansion();
        assert_eq!(d.curve.get().to, 0.);
        println!(
            "NEXORA_ISLAND_REVERSE=PASS;actual_owned_WM_LBUTTONUP;elapsed_injected;no_fps_claim"
        );
    }
    d.system_reduced.set(old_reduced);
    d.no_motion.set(true);
    // Use a synthetic hover-intent fixture and actual leave/timer messages. Explicit use
    // is never subject to this opt-in expiry. Pin independently defeats the timer.
    d.hover.set(true);
    d.pinned.set(false);
    d.target();
    d.set_behavior(behavior::Behavior {
        auto_leave: true,
        keep_open: true,
        ..Default::default()
    });
    unsafe {
        SendMessageW(w, 0x2a3, 0, 0);
    }
    assert!(d.auto_leave_since.get().is_none());
    assert_eq!(d.curve.get().to, 1.);
    d.set_behavior(behavior::Behavior {
        auto_leave: true,
        ..Default::default()
    });
    unsafe {
        SendMessageW(w, 0x2a3, 0, 0);
    }
    assert!(d.auto_leave_since.get().is_some());
    d.auto_leave_since
        .set(Some(Instant::now() - std::time::Duration::from_millis(800)));
    unsafe {
        SendMessageW(w, 0x113, AUTO_LEAVE_TICK, 0);
    }
    assert_eq!(d.curve.get().to, 0.);
    assert!(d.auto_leave_since.get().is_none());
    d.set_behavior(behavior::Behavior::default());
    println!(
        "NEXORA_ISLAND_AUTO_LEAVE=PASS;opt_in;pin_prevents;owned_leave_timer;elapsed_injected"
    );
    island.toggle_pin();
    if d.focus_keyboard(w) {
        unsafe {
            SendMessageW(w, 0x100, 0x1b, 0);
        }
        assert_eq!(d.curve.get().to, 0.);
        println!("NEXORA_ISLAND_ESCAPE=PASS;explicit_owned_activation;actual_WM_KEYDOWN");
    } else {
        assert_eq!(d.curve.get().to, 1.);
        d.dismiss_expansion();
        println!("NEXORA_ISLAND_ESCAPE=NOT_RUN;Windows_denied_explicit_activation");
    }
    island.toggle_pin();
    capture(&island, &dir, "088-expanded.bmp");
    unsafe { UpdateWindow(w) };
    let press = |target| unsafe {
        UpdateWindow(w);
        SendMessageW(w, 0x202, 0, d.test_point(target));
    };
    press(Target::Tab(Page::Timer));
    assert_eq!(d.page.get(), Page::Timer);
    press(Target::Focus);
    assert!(matches!(island.focus(), Focus::Running(_)));
    capture(&island, &dir, "097-timer.bmp");
    press(Target::Focus);
    assert!(matches!(island.focus(), Focus::Paused(_)));
    capture(&island, &dir, "097-paused.bmp");
    for width in [340, 408] {
        let controls = scene::buttons(d, width);
        let resume = controls.iter().find(|b| b.target == Target::Focus).unwrap();
        assert_eq!(resume.text, "Продолжить");
        assert!(
            resume.area.r - resume.area.l >= 114 && resume.fits(width, scene::Page::Timer.size().1)
        );
        assert!(
            paint::button_text_fits(d, resume),
            "actual selected typography resume label does not fit"
        );
    }
    d.qa_width.set(Some(340));
    d.paint_layout(true);
    unsafe { UpdateWindow(w) };
    press(Target::Focus);
    assert!(matches!(island.focus(), Focus::Running(_)));
    press(Target::Focus);
    assert!(matches!(island.focus(), Focus::Paused(_)));
    d.qa_width.set(None);
    d.paint_layout(true);
    press(Target::Cancel);
    assert_eq!(island.focus(), Focus::Idle);
    // Synchronous paint of a seeded view. No worker creation, session acquisition, or action:
    // do not toggle the production media switch or pump incoming OS messages while it is seeded.
    assert!(d.media_client.borrow().is_none());
    d.media_enabled.set(true);
    *d.media_view.borrow_mut() = Snapshot {
        generation: 1,
        title: "Тестовый трек".into(),
        artist: "NEXORA Fixture".into(),
        source: "Тестовый плеер".into(),
        state: "На паузе",
        actions: Action::Play.bit() | Action::Next.bit(),
        ..Snapshot::default()
    };
    press(Target::Tab(Page::Home));
    press(Target::Tab(Page::Music));
    assert_eq!(d.page.get(), Page::Music);
    capture(&island, &dir, "089-media.bmp");
    *d.media_view.borrow_mut() = Snapshot {
        state: "Источник недоступен",
        ..Snapshot::default()
    };
    capture(&island, &dir, "089-unavailable.bmp");
    // Power remains separate actual Home/PC functionality, not a direct top tab.
    press(Target::Tab(Page::Home));
    press(Target::Tab(Page::Power));
    assert_eq!(d.page.get(), Page::Power);
    capture(&island, &dir, "135-power.bmp");
    // Seed display-only volume; never activate the production endpoint acquisition or mutate sound.
    d.page.set(Page::Volume);
    d.volume_read
        .set(crate::island_model::volume::State::new(0.7, false));
    d.paint_layout(true);
    capture(&island, &dir, "134-volume.bmp");
    assert!(d.volume_outcome.get().is_none());
    // Every owner-selectable look on the same page: accent themes, then size and placement.
    d.to_page(Page::Home);
    *d.media_view.borrow_mut() = Snapshot {
        generation: 1,
        title: "Тестовый трек".into(),
        artist: "NEXORA Fixture".into(),
        state: "Воспроизводится",
        actions: Action::Pause.bit() | Action::Previous.bit() | Action::Next.bit(),
        ..Snapshot::default()
    };
    d.seed_weather(Some(weather::Reading {
        degrees: -8,
        code: 3,
        day: true,
        minutes: 0,
        city: "Челябинск".into(),
    }));
    for (theme, name) in ["aurora", "obsidian", "ocean", "sakura", "pure"]
        .into_iter()
        .enumerate()
    {
        d.set_look(look::Look {
            theme: theme as u8,
            ..Default::default()
        });
        capture(&island, &dir, &format!("look-{name}.bmp"));
    }
    // The resting pill and the Music page with a playing track and a seeded loudness history.
    let peaks: Vec<f32> = (0..wave::BARS)
        .map(|i| {
            let x = i as f32;
            ((x * 0.55).sin() * 0.5 + 0.5) * ((x * 0.17).cos() * 0.35 + 0.45)
        })
        .collect();
    d.set_look(look::Look::default());
    d.seed_wave(&peaks);
    d.to_page(Page::Music);
    capture(&island, &dir, "089-playing.bmp");
    d.to_page(Page::Home);
    d.hot.set(Some(Target::Tab(Page::Volume)));
    capture(&island, &dir, "088-hover.bmp");
    d.hot.set(None);
    // Exact owned HWND, synthetic scene; change only the test-local motion state,
    // never OS preferences. The page is already fully expanded and stable.
    let system_reduced = d.system_reduced.replace(false);
    if !high_contrast() {
        d.no_motion.set(false);
        unsafe { UpdateWindow(w) };
        let point = d.test_point(Target::Tab(Page::Music));
        d.point_at(w, point as i16 as i32, (point >> 16) as i16 as i32, false);
        assert_eq!(d.hot.get(), Some(Target::Tab(Page::Music)));
        assert!(
            d.light_since.get().is_some(),
            "hover starts finite reflection"
        );
        d.light_since.set(Some(Instant::now()));
        capture(&island, &dir, "glass-hover-start.bmp");
        d.light_since
            .set(Some(Instant::now() - std::time::Duration::from_millis(90)));
        capture(&island, &dir, "glass-hover-middle.bmp");
        d.light_since
            .set(Some(Instant::now() - std::time::Duration::from_millis(220)));
        unsafe { SendMessageW(w, 0x113, MOTION_TICK, 0) };
        assert!(d.light_since.get().is_none());
        capture(&island, &dir, "glass-hover-end.bmp");
        unsafe { UpdateWindow(w) };
        assert_eq!(unsafe { GetUpdateRect(w, null_mut(), 0) }, 0);
        // Even an already queued tick after the endpoint must not repaint a settled page.
        unsafe { SendMessageW(w, 0x113, MOTION_TICK, 0) };
        assert_eq!(unsafe { GetUpdateRect(w, null_mut(), 0) }, 0);
        d.to_page(Page::Music);
        assert!(
            d.light_since.get().is_some(),
            "tab starts finite reflection"
        );
        d.no_motion.set(true);
        assert_eq!(d.light_phase(Instant::now()), 1.);
        d.start_light();
        assert!(
            d.light_since.get().is_none(),
            "reduced motion rejects a new animation"
        );
        d.no_motion.set(false);
        d.start_light();
        assert!(d.light_since.get().is_some());
        d.suppressed.set(true);
        unsafe { SendMessageW(w, 0x113, MOTION_TICK, 0) };
        assert!(
            d.light_since.get().is_none(),
            "hidden window stops finite reflection"
        );
        d.suppressed.set(false);
        d.no_motion.set(true);
        d.to_page(Page::Home);
        d.hot.set(None);
        // Actual per-pixel layered submission if supported by the disposable
        // hosted runner; the numeric two-background test covers the alpha maths.
        let layered = !d.flat.get() && d.present(w, None);
        println!(
            "NEXORA_ISLAND_GLASS_MOTION=PASS;owned_hwnd;hover_tab_start;endpoint_clears;queued_idle_tick_no_invalidation;reduced_motion;hidden_stops;layered_present={layered};desktop_readback=NOT_RUN"
        );
    } else {
        println!("NEXORA_ISLAND_GLASS_MOTION=SKIP;host_high_contrast");
    }
    d.no_motion.set(true);
    d.system_reduced.set(system_reduced);
    d.light_since.set(None);
    island.toggle_pin();
    capture(&island, &dir, "086-track.bmp");
    island.toggle_pin();
    d.set_look(look::Look {
        scale: 120,
        opacity: 80,
        edge: true,
        click: true,
        ..Default::default()
    });
    unsafe { SendMessageW(w, 0x200, 0, 0) };
    assert!(!d.hover.get(), "click-only Island must ignore hover");
    d.set_look(look::Look::default());
    // Config is strict and opt-in; actual native timer is armed only when visible and allowed.
    let reduced = d.system_reduced.replace(false);
    let normal_living = d.living.get();
    // Isolate cache/metadata comparison from intentional live ambience.
    d.set_living(behavior::Living {
        ambient: 0,
        cursor: 0,
        ..normal_living
    });
    d.no_motion.set(false);
    // A track title is private; cache qualification uses a utility scene with no
    // active media metadata. Verify the private-scene opt-out separately below.
    let had_media = d.media_enabled.replace(false);
    // A disabled source must never paint or cache old metadata, even if a callback's
    // previous snapshot is still present. Compare actual own-window BMPs, not strings.
    let prior_media = d.media_view.borrow().clone();
    *d.media_view.borrow_mut() = Snapshot {
        title: "PRIVATE_DISABLED_TITLE".into(),
        artist: "PRIVATE_DISABLED_ARTIST".into(),
        source: "PRIVATE_DISABLED_SOURCE".into(),
        state: "PRIVATE_DISABLED_STATE",
        ..Snapshot::default()
    };
    capture(&island, &dir, "disabled-media-stale.bmp");
    *d.media_view.borrow_mut() = Snapshot::default();
    capture(&island, &dir, "disabled-media-empty.bmp");
    assert!(
        std::fs::read(dir.join("disabled-media-stale.bmp")).unwrap()
            == std::fs::read(dir.join("disabled-media-empty.bmp")).unwrap(),
        "disabled media stale metadata rendered"
    );
    // P3 also renders album and sampled timing. Exercise stale disabled player view
    // with all those fields; no hidden metadata or lyric survives revocation.
    d.to_page(Page::Music);
    d.light_since.set(None);
    *d.media_view.borrow_mut() = Snapshot {
        generation: 17,
        track_revision: 11,
        title: "PRIVATE_STALE_TITLE".into(),
        artist: "PRIVATE_STALE_ARTIST".into(),
        album: "PRIVATE_STALE_ALBUM".into(),
        source: "PRIVATE_STALE_SOURCE".into(),
        state: "PRIVATE_STALE_STATE",
        timeline: crate::island_media_center::Timeline::from_ticks(
            0,
            50000000,
            10000000,
            Some((0, 50000000)),
        ),
        actions: Action::Play.bit(),
        ..Snapshot::default()
    };
    capture(&island, &dir, "disabled-music-stale.bmp");
    *d.media_view.borrow_mut() = Snapshot::default();
    capture(&island, &dir, "disabled-music-empty.bmp");
    assert_eq!(
        std::fs::read(dir.join("disabled-music-stale.bmp")).unwrap(),
        std::fs::read(dir.join("disabled-music-empty.bmp")).unwrap(),
        "disabled P3 player metadata rendered"
    );
    assert!(!d.border_timer.get() && d.border_cache.borrow().is_none());
    d.to_page(Page::Home);
    d.light_since.set(None);
    *d.media_view.borrow_mut() = prior_media;
    println!(
        "NEXORA_ISLAND_P3_PRIVATE_DISABLED=PASS;home_and_music;title_artist_album_source_state_timeline;actual_frame_byte_identical;no_cache"
    );
    println!(
        "NEXORA_ISLAND_PRIVATE_DISABLED=PASS;synthetic_seeded_title_artist_source_state;actual_frame_byte_exact_to_empty"
    );
    if !high_contrast() {
        d.set_behavior(behavior::Behavior {
            border: 1,
            ..Default::default()
        });
        assert!(d.border_timer.get());
        unsafe {
            UpdateWindow(w);
        }
        assert!(
            d.border_cache.borrow().is_some(),
            "settled visible safe scene must create bounded cache"
        );
        let hits = d.border_cache_hits.get();
        unsafe {
            SendMessageW(w, 0x113, BORDER_TICK, 0);
        }
        assert_eq!(d.border_cache_hits.get(), hits + 1);
        assert_eq!(
            unsafe { GetUpdateRect(w, null_mut(), 0) },
            0,
            "cache tick does not invalidate content"
        );
        d.redraw();
        assert!(
            d.border_cache.borrow().is_none(),
            "content invalidation drops base before repaint"
        );
        let misses = d.border_cache_misses.get();
        unsafe {
            SendMessageW(w, 0x113, BORDER_TICK, 0);
        }
        assert_eq!(d.border_cache_misses.get(), misses + 1);
        unsafe {
            UpdateWindow(w);
        }
        assert!(d.border_cache.borrow().is_some());
        capture(&island, &dir, "dynamic-contour-a.bmp");
        let phase = d.border_phase(Instant::now());
        std::thread::sleep(std::time::Duration::from_millis(180));
        assert_ne!(phase, d.border_phase(Instant::now()));
        unsafe {
            SendMessageW(w, 0x113, BORDER_TICK, 0);
        }
        capture(&island, &dir, "dynamic-contour-a-later.bmp");
        d.set_behavior(behavior::Behavior {
            border: 2,
            reverse: true,
            ..Default::default()
        });
        assert!(
            d.border_cache.borrow().is_none(),
            "palette change invalidates base"
        );
        unsafe {
            UpdateWindow(w);
        }
        assert!(d.border_cache.borrow().is_some());
        capture(&island, &dir, "dynamic-contour-b.bmp");
        d.set_behavior(behavior::Behavior {
            border: 5,
            reduced: true,
            ..Default::default()
        });
        assert!(!d.border_timer.get());
        assert!(d.border_cache.borrow().is_none());
        let reduced_phase = d.border_phase(Instant::now());
        std::thread::sleep(std::time::Duration::from_millis(30));
        assert_eq!(
            d.border_phase(Instant::now()),
            reduced_phase,
            "reduced motion freezes rather than resets the flow phase"
        );
        unsafe {
            UpdateWindow(w);
            SendMessageW(w, 0x113, BORDER_TICK, 0);
        }
        assert_eq!(unsafe { GetUpdateRect(w, null_mut(), 0) }, 0);
        d.set_behavior(behavior::Behavior {
            border: 5,
            ..Default::default()
        });
        assert!(d.border_timer.get());
        unsafe {
            UpdateWindow(w);
        }
        assert!(d.border_cache.borrow().is_some());
        d.force_cache_pressure.set(true);
        unsafe {
            SendMessageW(w, 0x113, BORDER_TICK, 0);
        }
        assert!(
            !d.border_timer.get() && d.border_cache.borrow().is_none(),
            "pressure releases cache and timer"
        );
        d.force_cache_pressure.set(false);
        d.redraw();
        unsafe {
            UpdateWindow(w);
        }
        assert!(d.border_timer.get() && d.border_cache.borrow().is_some());
        d.to_page(Page::Music);
        d.light_since.set(None);
        d.redraw();
        unsafe {
            UpdateWindow(w);
        }
        assert!(
            d.border_timer.get() && d.border_cache.borrow().is_none(),
            "private lyric/media scene animates without cached pixels"
        );
        assert_eq!(unsafe { GetUpdateRect(w, null_mut(), 0) }, 0);
        let phase = d.border_phase(Instant::now());
        std::thread::sleep(std::time::Duration::from_millis(90));
        unsafe {
            SendMessageW(w, 0x113, BORDER_TICK, 0);
        }
        assert_ne!(
            unsafe { GetUpdateRect(w, null_mut(), 0) },
            0,
            "private dynamic full paint was requested"
        );
        unsafe {
            UpdateWindow(w);
        }
        assert_ne!(phase, d.border_phase(Instant::now()));
        assert!(
            d.border_cache.borrow().is_none(),
            "private full paint must never populate the RGB cache"
        );
        d.to_page(Page::Home);
        d.light_since.set(None);
        unsafe {
            UpdateWindow(w);
        }
        assert!(d.border_timer.get() && d.border_cache.borrow().is_some());
        if had_media {
            d.media_enabled.set(true);
            d.redraw();
            assert!(
                d.border_timer.get() && d.border_cache.borrow().is_none(),
                "private track metadata never cached while contour animates"
            );
            d.media_enabled.set(false);
            d.redraw();
            unsafe {
                UpdateWindow(w);
            }
        }
        d.qa_width.set(Some(700));
        d.paint_layout(true);
        assert!(
            d.border_cache.borrow().is_none(),
            "resize invalidates before redraw"
        );
        unsafe {
            UpdateWindow(w);
        }
        assert!(d.border_cache.borrow().is_some());
        d.qa_width.set(None);
        d.paint_layout(true);
        unsafe {
            UpdateWindow(w);
        }
        island.hide_for_game(true);
        assert!(!d.border_timer.get() && d.border_cache.borrow().is_none());
        assert_eq!(unsafe { IsWindowVisible(w) }, 0);
        island.hide_for_game(false);
        unsafe {
            UpdateWindow(w);
        }
        assert!(d.border_timer.get() && d.border_cache.borrow().is_some());
        let point = d.test_point(Target::Tab(Page::Tools));
        d.point_at(w, point as i16 as i32, (point >> 16) as i16 as i32, false);
        assert!(
            d.border_cache.borrow().is_none(),
            "hover invalidates before reflection"
        );
        d.light_since.set(None);
        d.hot.set(None);
        d.redraw();
        unsafe {
            UpdateWindow(w);
        }
        d.suppressed.set(true);
        unsafe {
            SendMessageW(w, 0x113, BORDER_TICK, 0);
        }
        assert!(!d.border_timer.get());
        assert!(d.border_cache.borrow().is_none());
        assert_eq!(unsafe { GetUpdateRect(w, null_mut(), 0) }, 0);
        d.suppressed.set(false);
        println!(
            "NEXORA_ISLAND_RGB=PASS;owned_HWND;timer_enabled;reduced_stops;hidden_stops;queued_tick_no_invalidation;cache_hits={};cache_misses={};perimeter_full_alpha_exact;private_opt_out;memory_pressure_released;content_palette_resize_hover_game_invalidation",
            d.border_cache_hits.get(),
            d.border_cache_misses.get()
        );
    }
    d.set_behavior(behavior::Behavior::default());
    d.media_enabled.set(had_media);
    d.no_motion.set(true);
    d.set_living(normal_living);
    d.system_reduced.set(reduced);
    d.seed_weather(None);
    d.media_enabled.set(false);
    assert!(d.media_client.borrow().is_none());
    // Real HWND at the small-page boundaries. Do not query an endpoint, start a media
    // session, move the cursor, or include these diagnostic assertions as reference frames.
    d.to_page(Page::Home);
    for width in [340, 400, 480, 550, 619, 620, 700, 850] {
        d.qa_width.set(Some(width));
        d.paint_layout(true);
        unsafe { UpdateWindow(w) };
        let mut r = Rect::default();
        assert_ne!(unsafe { GetClientRect(w, &mut r) }, 0);
        let lw = d.logical(r.r);
        assert_eq!(lw, width);
        assert!(d.can_paint_controls(w, r));
        let buttons = scene::buttons(d, lw);
        for (i, b) in buttons.iter().enumerate() {
            assert!(b.fits(lw, d.original_y(d.logical(r.b))));
            let a = b.area;
            assert!(a.r - a.l >= 26 && d.fit_y(a.b) - d.fit_y(a.t) >= 23);
            for other in &buttons[..i] {
                let t = other.area;
                assert!(
                    a.l >= t.r || t.l >= a.r || a.t >= t.b || t.t >= a.b,
                    "overlapping actions at {lw} DIP"
                );
            }
        }
        let old = d.focus.get();
        unsafe {
            SendMessageW(
                w,
                0x202,
                0,
                ((d.dip(223) as isize) << 16) | (r.r as isize + 1),
            );
        }
        assert_eq!(d.focus.get(), old);
        press(Target::Tab(Page::Power));
        assert_eq!(d.page.get(), Page::Power);
        press(Target::Tab(Page::Home));
        assert_eq!(d.page.get(), Page::Home);
    }
    d.qa_width.set(None);
    d.paint_layout(true);
    println!(
        "NEXORA_ISLAND_NARROW=PASS;widths=340,400,480,550,619,620,700,850;owned=1;geometry_failure=SEPARATE"
    );
    // Fail after forming an HWND-owned candidate region but before transferring ownership.
    // Reject the whole scene; never keep old clickable coordinates on a stale shape.
    d.force_bad_region.set(true);
    d.paint_layout(true);
    assert!(d.region_failed.get());
    assert_eq!(unsafe { IsWindowVisible(w) }, 0);
    assert!(d.drawn.get().is_none());
    let focus = d.focus.get();
    unsafe { SendMessageW(w, 0x202, 0, (85 << 16) | 50) };
    assert_eq!(d.focus.get(), focus);
    d.force_bad_region.set(false);
    d.paint_layout(true);
    assert!(!d.region_failed.get());
    assert_ne!(unsafe { IsWindowVisible(w) }, 0);
    assert!(d.media_client.borrow().is_none());
    drop(island);
    println!(
        "NEXORA_ISLAND_REFERENCE=PASS;frames=8;gdi=OWNED_WM_PRINTCLIENT;media=SYNTHETIC;clock=FIXED;power=FIXED;volume=DISPLAY_ONLY;audio=NOT_OPENED;desktop=NOT_CAPTURED"
    );
}

#[test]
#[ignore = "explicit owned Island PC rendering on a disposable hosted runner only"]
fn native_pc_owned_reference() {
    for (name, value) in [
        ("GITHUB_ACTIONS", "true"),
        ("GITHUB_EVENT_NAME", "push"),
        ("RUNNER_ENVIRONMENT", "github-hosted"),
        ("GITHUB_REPOSITORY", "Forz1k/NEXORA"),
        ("GITHUB_REF", render_ref()),
        ("NEXORA_ISLAND_HOSTED_HWND", "1"),
    ] {
        assert_eq!(std::env::var(name).as_deref(), Ok(value));
    }
    let dir = std::path::PathBuf::from(std::env::var_os("RUNNER_TEMP").unwrap())
        .join("island-pc-reference-bmp");
    std::fs::create_dir(&dir).expect("Fresh PC output");
    let island = Island::open(false).expect("owned PC Island");
    let d = &island.data;
    let w = d.window.get();
    let before = pc::acquisition_count();
    d.reference_clock.set(Some([2026, 12, 0, 27, 3, 12, 0, 0]));
    d.no_motion.set(true);
    island.toggle_pin();
    // Deliberate direct synthetic snapshot for art QA only: never call Page::Pc's acquisition entry point.
    d.page.set(Page::Pc);
    *d.pc_view.borrow_mut() = pc::View::Ready(pc::Reading::fixture(
        crate::island_model::PcNumbers {
            cpu: Some(640),
            memory: Some(nexora_telemetry::Memory {
                physical_total_bytes: 32 * 1_073_741_824,
                physical_available_bytes: 18 * 1_073_741_824,
            }),
            logical: Some(24),
            uptime_ms: Some(9_000_000),
        },
        PowerView {
            source: "Тестовый источник",
            battery: "Нет данных",
            percent: None,
            summary: "Электросеть · тестовый источник".into(),
        },
    ));
    d.paint_layout(true);
    capture(&island, &dir, "091-pc-synthetic.bmp");
    for width in [340, 408, 550, 620, 640, 850] {
        d.qa_width.set(Some(width));
        d.paint_layout(true);
        unsafe { UpdateWindow(w) };
        let buttons = scene::buttons(d, width);
        for (i, b) in buttons.iter().enumerate() {
            assert!(b.fits(width, Page::Pc.size().1));
            for other in &buttons[..i] {
                let a = b.area;
                let t = other.area;
                assert!(a.l >= t.r || t.l >= a.r || a.t >= t.b || t.t >= a.b);
            }
        }
    }
    d.qa_width.set(None);
    *d.pc_view.borrow_mut() = pc::View::Unavailable;
    d.paint_layout(true);
    capture(&island, &dir, "091-pc-unavailable.bmp");
    assert!(d.pc_job.borrow().is_none());
    assert_eq!(pc::acquisition_count(), before);
    drop(island);
    println!(
        "NEXORA_ISLAND_PC_REFERENCE=PASS;frames=2;values=SYNTHETIC_AND_UNAVAILABLE;acquisitions=0;gdi=OWNED_WM_PRINTCLIENT;desktop=NOT_CAPTURED;physical=NOT_RUN"
    );
}

#[test]
#[ignore = "explicit hosted Windows synthetic widgets catalog own client only"]
fn native_widget_catalog_owned_reference() {
    for (name, value) in [
        ("GITHUB_ACTIONS", "true"),
        ("GITHUB_EVENT_NAME", "push"),
        ("RUNNER_ENVIRONMENT", "github-hosted"),
        ("GITHUB_REPOSITORY", "Forz1k/NEXORA"),
        ("GITHUB_REF", render_ref()),
        ("NEXORA_ISLAND_HOSTED_HWND", "1"),
    ] {
        assert_eq!(std::env::var(name).as_deref(), Ok(value));
    }
    struct NoLaunch;
    impl StudioRoute for NoLaunch {
        fn request_aurora(&self) -> RouteResult {
            panic!("visual fixture must not navigate")
        }
        fn request_widgets(&self) -> RouteResult {
            panic!("visual fixture must not navigate")
        }
    }
    let router: Rc<dyn StudioRoute> = Rc::new(NoLaunch);
    let dir = std::path::PathBuf::from(std::env::var_os("RUNNER_TEMP").unwrap())
        .join("island-widget-catalog-bmp");
    std::fs::create_dir(&dir).expect("fresh catalogue output");
    let island =
        Island::open_with_studio_route(false, Some(Rc::downgrade(&router))).expect("owned Island");
    let d = &island.data;
    let before = pc::acquisition_count();
    d.reference_clock.set(Some([2026, 12, 0, 27, 3, 12, 0, 0]));
    d.no_motion.set(true);
    island.toggle_pin();
    d.to_page(Page::Widgets);
    capture(&island, &dir, "093-widget-catalog.bmp");
    d.qa_width.set(Some(340));
    d.paint_layout(true);
    capture(&island, &dir, "093-widget-catalog-narrow.bmp");
    d.qa_width.set(None);
    d.paint_layout(true);
    for width in [340, 550, 620, 850] {
        let cards = scene::widget_cards(width);
        let controls = scene::buttons(d, width);
        let editor = controls
            .iter()
            .find(|b| b.target == Target::WidgetEditor)
            .unwrap();
        assert!(paint::button_text_fits(d, editor));
        assert_eq!(
            (editor.area.l, editor.area.t, editor.area.r, editor.area.b),
            (18, 516, 178, 552)
        );
        assert_eq!(
            (cards[0].l, cards[0].t),
            (18, if scene::narrow(width) { 131 } else { 215 })
        );
        for (i, c) in cards.iter().enumerate() {
            assert!(c.l >= 0 && c.r <= width && c.t >= 100 && c.b < editor.area.t);
            for previous in &cards[..i] {
                assert!(
                    c.l >= previous.r
                        || c.r <= previous.l
                        || c.t >= previous.b
                        || c.b <= previous.t
                );
            }
        }
        for (i, b) in controls.iter().enumerate() {
            assert!(b.fits(width, Page::Widgets.size().1));
            for other in &controls[..i] {
                let a = b.area;
                let t = other.area;
                assert!(a.l >= t.r || a.r <= t.l || a.t >= t.b || a.b <= t.t);
            }
        }
    }
    // Real bounded owned HWND layouts at all target widths and two compressed
    // heights. No new screenshot or desktop capture: the existing 093 two
    // frames are the only exported files. GDI measures the actual font widths;
    // in the short scene all 12 captions and icon/value bands remain legible,
    // separate from the one real uncompressed 36 DIP CTA.
    let hwnd = d.window.get();
    for height in [566, 420, 360] {
        for width in [340, 550, 620, 850] {
            d.qa_width.set(Some(width));
            d.qa_height.set(Some(height));
            d.paint_layout(true);
            unsafe { UpdateWindow(hwnd) };
            let mut client = Rect::default();
            assert_ne!(unsafe { GetClientRect(hwnd, &mut client) }, 0);
            assert_eq!(d.logical(client.r), width);
            assert_eq!(d.logical(client.b), height);
            assert!(d.can_paint_controls(hwnd, client));
            assert_eq!(d.drawn.get(), Some((Page::Widgets, width, height)));
            let editor = scene::WIDGET_EDITOR;
            assert_eq!(d.fit_y(editor.b) - d.fit_y(editor.t), 36);
            assert_eq!(d.original_y(d.fit_y(editor.t)), editor.t);
            assert_eq!(d.original_y(d.fit_y(editor.b)), editor.b);
            assert_eq!(d.original_y(height), Page::Widgets.size().1);
            for card in scene::widget_cards(width) {
                assert!(d.fit_y(card.t) < d.fit_y(card.b));
                assert!(d.fit_y(card.b) < d.fit_y(editor.t));
            }
            paint::assert_widget_text_fit(d, width);
        }
    }
    d.qa_width.set(None);
    d.qa_height.set(None);
    d.paint_layout(true);
    // Existing common tab text-extents and nonoverlapping painted control bounds for every
    // tabbed scene without acquiring PC/media or invoking any hidden action.
    for page in [
        Page::Home,
        Page::Pc,
        Page::Tools,
        Page::Widgets,
        Page::Aurora,
        Page::Music,
    ] {
        d.page.set(page);
        for width in [340, 550, 850] {
            let controls = scene::buttons(d, width);
            let tabs: Vec<_> = controls.iter().filter(|b| b.area.t == 65).collect();
            assert_eq!(tabs.len(), Page::TABS.len());
            for (i, b) in controls.iter().enumerate() {
                assert!(b.fits(width, page.size().1));
                if b.area.t == 65 {
                    assert!(
                        paint::tab_text_fits(d, b, width),
                        "tab {:?} width {} text {}",
                        page,
                        width,
                        b.text
                    );
                }
                for other in &controls[..i] {
                    let a = b.area;
                    let t = other.area;
                    assert!(a.l >= t.r || a.r <= t.l || a.t >= t.b || a.b <= t.t);
                }
            }
        }
    }
    d.page.set(Page::Widgets);
    assert_eq!(pc::acquisition_count(), before);
    assert!(matches!(d.widgets_result.get(), RouteResult::Ready));
    drop(island);
    let without_route = Island::open(false).expect("owned catalog without verified route");
    without_route.data.page.set(Page::Widgets);
    assert!(
        !scene::buttons(&without_route.data, 850)
            .iter()
            .any(|b| b.target == Target::WidgetEditor)
    );
    drop(without_route);
    println!(
        "NEXORA_ISLAND_WIDGET_CATALOG=PASS;frames=2;fixed_clock=YES;catalog_types=15;no_route_action_absent;tabbed_widths_340_550_850;active_status=NOT_READ;profile=NOT_READ;acquisitions=0;launch=NOT_RUN;gdi=OWNED_WM_PRINTCLIENT;desktop=NOT_CAPTURED;physical=NOT_RUN"
    );
    println!(
        "NEXORA_ISLAND_WIDGET_LAYOUT=PASS;owned_hwnd;client_layouts=12;widths_340_550_620_850;heights_360_420_566;left_cta_160x36;all_12_card_icon_value_caption_bands;actual_gdi_text_extents;frames=2;acquisitions=0;desktop=NOT_CAPTURED;physical=NOT_RUN"
    );
}

#[test]
#[ignore = "explicit hosted Windows synthetic Tools own client only"]
fn native_tools_owned_reference() {
    for (name, value) in [
        ("GITHUB_ACTIONS", "true"),
        ("GITHUB_EVENT_NAME", "push"),
        ("RUNNER_ENVIRONMENT", "github-hosted"),
        ("GITHUB_REPOSITORY", "Forz1k/NEXORA"),
        ("GITHUB_REF", render_ref()),
        ("NEXORA_ISLAND_HOSTED_HWND", "1"),
    ] {
        assert_eq!(std::env::var(name).as_deref(), Ok(value));
    }
    struct NoLaunch {
        held: RefCell<Option<Rc<()>>>,
    }
    impl StudioRoute for NoLaunch {
        fn request_aurora(&self) -> RouteResult {
            panic!("visual fixture must not navigate")
        }
        fn request_widgets(&self) -> RouteResult {
            panic!("visual fixture must not navigate")
        }
        fn notes_fence(&self) -> Option<NotesFence> {
            self.held.borrow().as_ref().map(NotesFence::capture)
        }
        fn request_notes(&self, _: &NotesFence) -> RouteResult {
            panic!("visual fixture must not navigate")
        }
    }
    let router = Rc::new(NoLaunch {
        held: RefCell::new(None),
    });
    let route: Rc<dyn StudioRoute> = router.clone();
    let dir = std::path::PathBuf::from(std::env::var_os("RUNNER_TEMP").unwrap())
        .join("island-tools-reference-bmp");
    std::fs::create_dir(&dir).expect("fresh tools output");
    let island = Island::open_with_studio_route(false, Some(Rc::downgrade(&route)))
        .expect("owned Tools window");
    let d = &island.data;
    let before = pc::acquisition_count();
    d.reference_clock.set(Some([2026, 12, 0, 27, 3, 12, 0, 0]));
    d.no_motion.set(true);
    island.toggle_pin();
    d.to_page(Page::Tools);
    d.qa_width.set(Some(340));
    d.paint_layout(true);
    capture(&island, &dir, "092-tools-timer-only.bmp");
    assert!(
        !scene::buttons(d, 340)
            .iter()
            .any(|b| b.target == Target::NotesLanding)
    );
    let only = scene::buttons(d, 340);
    let only_tiles: Vec<_> = only.iter().filter(|b| b.area.t == 118).collect();
    assert_eq!(only_tiles.len(), 1);
    assert_eq!(only_tiles[0].target, Target::Tab(Page::Timer));
    // A single real timer occupies the whole available width, not an empty second slot.
    assert_eq!(only_tiles[0].area.l, 18);
    assert_eq!(only_tiles[0].area.r, 322);
    assert_eq!(only_tiles[0].area.r - only_tiles[0].area.l, 304);
    assert!(only_tiles[0].fits(340, Page::Tools.size().1));
    assert_eq!(only_tiles[0].area.b - only_tiles[0].area.t, 72);
    *router.held.borrow_mut() = Some(Rc::new(()));
    d.qa_width.set(None);
    d.to_page(Page::Tools);
    d.paint_layout(true);
    capture(&island, &dir, "092-tools-held-notes.bmp");
    for width in [340, 550, 850] {
        let controls = scene::buttons(d, width);
        let tiles: Vec<_> = controls.iter().filter(|b| b.area.t == 118).collect();
        assert_eq!(tiles.len(), 2);
        let cols = 2;
        let gap = if width < 620 { 6 } else { 12 };
        let cell = (width - 36 - gap * (cols - 1)) / cols;
        assert!(
            tiles
                .iter()
                .enumerate()
                .all(|(i, b)| b.area.r - b.area.l == cell
                    && b.area.b - b.area.t == 72
                    && b.area.l == 18 + i as i32 * (cell + gap))
        );
        assert!(
            tiles.iter().any(|b| b.target == Target::Tab(Page::Timer))
                && tiles.iter().any(|b| b.target == Target::NotesLanding)
        );
        assert!(tiles.iter().all(|b| paint::button_text_fits(d, b)));
        for (i, b) in controls.iter().enumerate() {
            assert!(b.fits(width, Page::Tools.size().1));
            if b.area.t == 65 {
                assert!(
                    paint::tab_text_fits(d, b, width),
                    "Tools nav text {} width {}",
                    b.text,
                    width
                );
            }
            for other in &controls[..i] {
                let a = b.area;
                let t = other.area;
                assert!(a.l >= t.r || a.r <= t.l || a.t >= t.b || a.b <= t.t);
            }
        }
    }
    assert_eq!(island.focus(), Focus::Idle);
    assert_eq!(pc::acquisition_count(), before);
    drop(island);
    println!(
        "NEXORA_ISLAND_TOOLS_REFERENCE=PASS;frames=2;fixed_clock=YES;held_or_unheld_SYNTHETIC;only_real_timer_and_gated_notes;single_timer_full_width_or_two_real_tools;no_auto_start;tab_widths_340_550_850;acquisitions=0;launch=NOT_RUN;gdi=OWNED_WM_PRINTCLIENT;desktop=NOT_CAPTURED;physical=NOT_RUN"
    );
}

#[test]
#[ignore = "explicit hosted Windows synthetic Aurora page own client only"]
fn native_aurora_page_owned_reference() {
    for (name, value) in [
        ("GITHUB_ACTIONS", "true"),
        ("GITHUB_EVENT_NAME", "push"),
        ("RUNNER_ENVIRONMENT", "github-hosted"),
        ("GITHUB_REPOSITORY", "Forz1k/NEXORA"),
        ("GITHUB_REF", render_ref()),
        ("NEXORA_ISLAND_HOSTED_HWND", "1"),
    ] {
        assert_eq!(std::env::var(name).as_deref(), Ok(value));
    }
    struct NoLaunch;
    impl StudioRoute for NoLaunch {
        fn request_aurora(&self) -> RouteResult {
            panic!("visual fixture must not navigate")
        }
        fn request_widgets(&self) -> RouteResult {
            panic!("visual fixture must not navigate")
        }
        fn request_notes(&self, _: &NotesFence) -> RouteResult {
            panic!("visual fixture must not navigate")
        }
    }
    let router: Rc<dyn StudioRoute> = Rc::new(NoLaunch);
    let dir = std::path::PathBuf::from(std::env::var_os("RUNNER_TEMP").unwrap())
        .join("island-aurora-page-bmp");
    std::fs::create_dir(&dir).expect("fresh Aurora output");
    let island = Island::open_with_studio_route(false, Some(Rc::downgrade(&router)))
        .expect("owned Aurora window");
    let d = &island.data;
    let before = pc::acquisition_count();
    d.reference_clock.set(Some([2026, 12, 0, 27, 3, 12, 0, 0]));
    d.no_motion.set(true);
    island.toggle_pin();
    d.to_page(Page::Aurora);
    capture(&island, &dir, "094-aurora-route.bmp");
    for width in [340, 408, 550, 620, 640, 850] {
        let controls = scene::buttons(d, width);
        let actions: Vec<_> = controls.iter().filter(|b| b.area.t != 65).collect();
        assert_eq!(actions.len(), 1, "no fake input/mic/model actions");
        let opener = actions[0];
        assert_eq!(opener.target, Target::Aurora);
        let expected = if scene::narrow(width) {
            scene::rect(width / 2 - 80, 337, width / 2 + 80, 373)
        } else {
            scene::rect(width / 2 - 36, 271, width - 32, 313)
        };
        assert_eq!(opener.area, expected, "exact visible Aurora CTA geometry");
        assert!(paint::button_text_fits(d, opener));
        for (i, b) in controls.iter().enumerate() {
            assert!(b.fits(width, Page::Aurora.size().1));
            if b.area.t == 65 {
                assert!(
                    paint::tab_text_fits(d, b, width),
                    "Aurora nav width {} label {}",
                    width,
                    b.text
                );
            }
            for other in &controls[..i] {
                let a = b.area;
                let t = other.area;
                assert!(a.l >= t.r || a.r <= t.l || a.t >= t.b || a.b <= t.t);
            }
        }
    }
    assert_eq!(pc::acquisition_count(), before);
    drop(island);
    drop(router);
    let without = Island::open(false).expect("owned Aurora no route");
    let d = &without.data;
    d.reference_clock.set(Some([2026, 12, 0, 27, 3, 12, 0, 0]));
    d.no_motion.set(true);
    without.toggle_pin();
    d.qa_width.set(Some(340));
    d.to_page(Page::Aurora);
    capture(&without, &dir, "094-aurora-no-route-narrow.bmp");
    assert!(scene::buttons(d, 340).iter().all(|b| b.area.t == 65));
    unsafe {
        UpdateWindow(d.window.get());
    }
    assert!(!d.aurora_presented.get());
    assert_eq!(pc::acquisition_count(), before);
    drop(without);
    println!(
        "NEXORA_ISLAND_AURORA_REFERENCE=PASS;frames=2;fixed_clock=YES;route_available_or_absent_SYNTHETIC;static_orb;one_real_open_or_no_action;tab_widths_340_550_850;acquisitions=0;launch=NOT_RUN;no_input_mic_model_reply;gdi=OWNED_WM_PRINTCLIENT;desktop=NOT_CAPTURED;physical=NOT_RUN"
    );
}

// Specific media center capture, no real sessions or content acquisition.
#[test]
#[ignore = "isolated hosted-owned synthetic app surface"]
fn native_media_center_owned_frames() {
    for (name, value) in [
        ("GITHUB_ACTIONS", "true"),
        ("RUNNER_ENVIRONMENT", "github-hosted"),
        ("GITHUB_REPOSITORY", "Forz1k/NEXORA"),
        ("GITHUB_EVENT_NAME", "push"),
        ("GITHUB_REF", render_ref()),
        ("NEXORA_ISLAND_HOSTED_HWND", "1"),
    ] {
        assert_eq!(std::env::var(name).as_deref(), Ok(value));
    }
    assert!(matches!(
        render_ref(),
        "refs/heads/feature/island-media-ui-v2"
            | "refs/heads/feature/island-system-ui-v1"
            | "refs/heads/integration/dynamic-island-2-p4-p5"
            | "refs/heads/integration/dynamic-island-2-p4-p5-toast-qa"
    ));
    use crate::island_media_center::{MediaLayout, Timeline};
    let dir =
        std::path::PathBuf::from(std::env::var_os("RUNNER_TEMP").unwrap()).join("media-center-bmp");
    std::fs::create_dir(&dir).unwrap();
    let island = Island::open(false).unwrap();
    let d = &island.data;
    let w = d.window.get();
    d.reference_clock.set(Some([2026, 12, 0, 27, 3, 12, 0, 0]));
    d.no_motion.set(true);
    d.pinned.set(true);
    d.target();
    d.media_enabled.set(true);
    *d.media_view.borrow_mut() = Snapshot {
        generation: 1,
        track_revision: 1,
        title: "Локальная проверка".into(),
        artist: "NEXORA QA".into(),
        album: "Тестовый альбом".into(),
        source: "Синтетический плеер".into(),
        state: "На паузе",
        actions: Action::Previous.bit() | Action::Play.bit() | Action::Next.bit(),
        timeline: Timeline::from_ticks(0, 900_000_000, 210_000_000, Some((0, 900_000_000))),
        ..Snapshot::default()
    };
    d.to_page(Page::Music);
    d.paint_layout(true);
    unsafe { UpdateWindow(w) };
    capture(&island, &dir, "split.bmp");
    // No live Client: even seeded metadata cannot authorize OS transport.
    assert!(d.seek_painted.get().is_none());
    for (layout, name) in [
        (MediaLayout::CoverOnly, "player.bmp"),
        (MediaLayout::LyricsOnly, "lyrics.bmp"),
        (MediaLayout::Split, "split-return.bmp"),
    ] {
        let b = d.test_point(Target::MediaLayout(layout));
        unsafe {
            SendMessageW(w, 0x202, 0, b);
            UpdateWindow(w);
        }
        assert_eq!(d.media_layout.get(), layout);
        capture(&island, &dir, name);
    }
    d.media_view.borrow_mut().timeline = None;
    d.media_view.borrow_mut().album.clear();
    d.media_view.borrow_mut().actions = 0;
    d.redraw();
    unsafe { UpdateWindow(w) };
    assert!(
        !scene::buttons(d, d.logical(d.size.get().0))
            .iter()
            .any(|b| b.target == Target::MediaSeek)
    );
    capture(&island, &dir, "unavailable.bmp");
    assert!(d.media_client.borrow().is_none());
    println!(
        "ISLAND_MEDIA_VISUAL_PASS=owned_five_frames;three_layouts;no_real_media;unavailable_seek_absent;fixture=display_only"
    );
}

#[test]
#[ignore = "disposable hosted own window; read-only aggregate, no user devices"]
fn native_system_status_owned_home() {
    assert!(matches!(
        render_ref(),
        "refs/heads/feature/island-system-ui-v1"
            | "refs/heads/integration/dynamic-island-2-p4-p5"
            | "refs/heads/integration/dynamic-island-2-p4-p5-toast-qa"
    ));
    for (name, value) in [
        ("GITHUB_ACTIONS", "true"),
        ("RUNNER_ENVIRONMENT", "github-hosted"),
        ("GITHUB_REPOSITORY", "Forz1k/NEXORA"),
        ("GITHUB_REF", render_ref()),
        ("NEXORA_ISLAND_HOSTED_HWND", "1"),
        ("NEXORA_ISLAND_HOSTED_STATUS", "1"),
    ] {
        assert_eq!(std::env::var(name).as_deref(), Ok(value));
    }
    use crate::island_system_status::{
        BluetoothAdapter, CaptureEndpoint, OutputEndpoint, SystemStatus,
    };
    use nexora_telemetry::{LocalLinkState, LocalLinks};
    use std::time::Duration;
    let dir = std::path::PathBuf::from(std::env::var_os("RUNNER_TEMP").unwrap())
        .join("island-system-home-bmp");
    std::fs::create_dir(&dir).unwrap();
    let island = Island::open(false).unwrap();
    let d = &island.data;
    let w = d.window.get();
    assert!(!d.home_system_timer.get());
    assert!(d.home_system_status.get().is_none());
    unsafe { SendMessageW(w, 0x113, HOME_STATUS_TICK, 0) };
    assert_eq!(d.home_system_demands.get(), 0);
    d.no_motion.set(true);
    island.toggle_pin();
    unsafe { UpdateWindow(w) };
    assert!(d.home_system_permitted() && d.home_system_timer.get());
    unsafe { SendMessageW(w, 0x113, HOME_STATUS_TICK, 0) };
    assert!(d.home_system_sampler.borrow().pending());
    let started = Instant::now();
    while d.home_system_sampler.borrow().pending()
        && started.elapsed() < Duration::from_millis(2300)
    {
        std::thread::sleep(Duration::from_millis(50));
        unsafe { SendMessageW(w, 0x113, HOME_STATUS_TICK, 0) };
    }
    assert!(!d.home_system_sampler.borrow().pending());
    if let Some(s) = d.home_system_status.get() {
        println!(
            "NEXORA_ISLAND_HOME_STATUS_OBSERVED=ethernet:{:?};wifi:{:?};bluetooth:{:?};capture:{:?};output:{:?}",
            s.links.ethernet, s.links.wifi, s.bluetooth, s.capture, s.output
        );
    } else {
        println!("NEXORA_ISLAND_HOME_STATUS_UNAVAILABLE=worker_deadline;no_stale_sample");
    }
    unsafe { UpdateWindow(w) };
    capture(&island, &dir, "home-status-real.bmp");
    let unchanged_epoch = d.border_cache_epoch.get();
    let unchanged_value = d.home_system_status.get();
    unsafe { SendMessageW(w, 0x113, HOME_STATUS_TICK, 0) };
    assert_eq!(d.home_system_status.get(), unchanged_value);
    assert_eq!(
        d.border_cache_epoch.get(),
        unchanged_epoch,
        "same status must not invalidate or redraw"
    );

    d.to_page(Page::Tools);
    assert!(
        !d.home_system_timer.get()
            && d.home_system_status.get().is_none()
            && !d.home_system_sampler.borrow().pending()
    );
    let prior = d.home_system_demands.get();
    unsafe { SendMessageW(w, 0x113, HOME_STATUS_TICK, 0) };
    assert_eq!(d.home_system_demands.get(), prior);
    d.to_page(Page::Home);
    unsafe { SendMessageW(w, 0x113, HOME_STATUS_TICK, 0) };
    assert!(
        !d.home_system_sampler.borrow().pending(),
        "rapid re-entry must preserve observation interval"
    );
    island.hide_for_game(true);
    assert!(!d.home_system_timer.get() && d.home_system_status.get().is_none());
    island.hide_for_game(false);
    d.dismiss_expansion();
    assert!(!d.home_system_timer.get() && d.home_system_status.get().is_none());
    // Synthetic variants thereafter use fixed reference clock and no acquisition.
    d.reference_clock.set(Some([2026, 12, 0, 27, 3, 12, 0, 0]));
    d.pinned.set(true);
    d.target();
    d.to_page(Page::Home);
    let synthetic = SystemStatus {
        links: LocalLinks {
            ethernet: LocalLinkState::Active,
            wifi: LocalLinkState::Inactive,
        },
        bluetooth: BluetoothAdapter::Enumerated,
        capture: CaptureEndpoint::Muted,
        output: OutputEndpoint::Available {
            percent: 37,
            muted: false,
        },
    };
    d.home_system_status.set(Some(synthetic));
    d.redraw();
    unsafe { UpdateWindow(w) };
    capture(&island, &dir, "home-status-synthetic.bmp");
    for width in [340, 550, 620, 850] {
        for rect in scene::home_status_cells(width) {
            assert!(
                rect.l >= 16
                    && rect.r <= width - 16
                    && rect.t >= 415
                    && rect.b < 500
                    && rect.r > rect.l
                    && rect.b > rect.t
            );
        }
        d.qa_width.set(Some(width));
        d.paint_layout(true);
        unsafe { UpdateWindow(w) };
        if width == 340 {
            capture(&island, &dir, "home-status-narrow.bmp");
        }
    }
    d.qa_width.set(None);
    d.qa_height.set(Some(360));
    d.paint_layout(true);
    unsafe { UpdateWindow(w) };
    capture(&island, &dir, "home-status-height-constrained.bmp");
    d.qa_height.set(None);
    d.paint_layout(true);
    d.home_system_status.set(None);
    d.redraw();
    unsafe { UpdateWindow(w) };
    capture(&island, &dir, "home-status-unavailable.bmp");
    assert!(!d.home_system_timer.get() && !d.home_system_sampler.borrow().pending());
    println!(
        "NEXORA_ISLAND_HOME_SYSTEM_UI=PASS;visible_demand;reentry_cooldown;page_hidden_collapse_clear;five_own_frames;read_only;no_recording_no_network;physical_NOT_RUN"
    );
}

#[test]
#[ignore = "owned Island V3 synthetic visual QA only"]
fn native_liquid_motion_v3_owned_visual_frames() {
    assert!(matches!(
        std::env::var("GITHUB_REF").as_deref(),
        Ok("refs/heads/design/island-3-liquid-motion-v3-0"
            | "refs/heads/design/island-3-1-1-physical-polish"
            | "refs/heads/design/island-3-1-2-living-glass"
            | "refs/heads/design/island-3-1-3-art-qa"
            | "refs/heads/design/island-3-1-4-premium-motion-living-glass"
            | "refs/heads/design/island-3-1-5-motion-composition-final-art"
            | "refs/heads/design/island-3-1-6-final-readiness"
            | "refs/heads/design/island-3-1-7-visual-perfection"
            | "refs/heads/design/island-3-1-8-visual-performance")
    ));
    for (name, value) in [
        ("GITHUB_ACTIONS", "true"),
        ("GITHUB_EVENT_NAME", "push"),
        ("RUNNER_ENVIRONMENT", "github-hosted"),
        ("GITHUB_REPOSITORY", "Forz1k/NEXORA"),
        ("NEXORA_ISLAND_HOSTED_HWND", "1"),
    ] {
        assert_eq!(std::env::var(name).as_deref(), Ok(value));
    }
    // Log the actually selected GDI names and pinned table proofs in the
    // explicit hosted fixture (normal successful test output is captured).
    super::typography::verify_selected_faces();
    let dir = std::path::PathBuf::from(std::env::var_os("RUNNER_TEMP").unwrap())
        .join("island-v3-visual-bmp");
    std::fs::create_dir(&dir).unwrap();
    let island = Island::open(false).expect("owned native Island");
    let d = &island.data;
    let w = d.window.get();
    d.reference_clock.set(Some([2026, 12, 3, 30, 22, 48, 0, 0]));
    d.no_motion.set(true);
    d.media_enabled.set(false);
    d.focus.set(Focus::Idle);
    d.to_page(Page::Home);
    d.dismiss_expansion();
    d.paint_layout(true);
    let origin = d.size.get().0;
    let check = |media: bool, right: bool| {
        assert_eq!(d.size.get().0, origin, "fixed core envelope");
        let layout = d.compact_layout(d.logical(origin));
        assert_eq!(layout.media.is_some(), media);
        assert_eq!(layout.activity.is_some(), right);
        let region = unsafe { CreateRoundRectRgn(0, 0, 1, 1, 1, 1) };
        assert!(!region.is_null() && unsafe { GetWindowRgn(w, region) } > 0);
        let inside = |x| unsafe { PtInRegion(region, d.dip(x), d.dip(18)) } != 0;
        assert!(inside((layout.core.l + layout.core.r) / 2));
        if let Some(m) = layout.media {
            assert!(inside((m.l + m.r) / 2));
            assert!(!inside((m.r + layout.core.l) / 2));
        }
        if let Some(a) = layout.activity {
            assert!(inside((a.l + a.r) / 2));
            assert!(!inside((layout.core.r + a.l) / 2));
        }
        unsafe {
            DeleteObject(region);
        }
    };
    check(false, false);
    capture_on(&island, &dir, "01-core-light.bmp", Some(0xf3f4f6));
    capture_on(&island, &dir, "02-core-dark.bmp", Some(0x1a1d26));
    // All activity values are fixed synthetic metadata; no audio sessions/recording.
    *d.media_view.borrow_mut() = Snapshot {
        generation: 1,
        track_revision: 1,
        title: "Тихий космос".into(),
        artist: "NEXORA QA".into(),
        source: "Тестовый плеер".into(),
        state: "Воспроизводится",
        actions: Action::Pause.bit(),
        ..Snapshot::default()
    };
    d.media_enabled.set(true);
    d.seed_wave(&[0.1, 0.4, 0.7, 0.2, 0.5]);
    d.paint_layout(false);
    check(true, false);
    capture_on(&island, &dir, "03-media-core.bmp", Some(0xf3f4f6));
    d.focus.set(Focus::Running(
        Instant::now() + std::time::Duration::from_secs(300),
    ));
    d.paint_layout(false);
    check(true, true);
    capture_on(&island, &dir, "04-media-core-timer.bmp", Some(0x1a1d26));
    d.focus.set(Focus::Idle);
    d.media_enabled.set(false);
    d.reference_privacy.set(1);
    d.paint_layout(false);
    check(false, true);
    capture_on(&island, &dir, "05-discord-demo.bmp", Some(0xf3f4f6));
    d.reference_privacy.set(2);
    d.paint_layout(false);
    check(false, true);
    capture_on(&island, &dir, "06-telegram-demo.bmp", Some(0x1a1d26));
    d.reference_privacy.set(3);
    d.media_enabled.set(true);
    d.focus.set(Focus::Running(
        Instant::now() + std::time::Duration::from_secs(300),
    ));
    d.paint_layout(false);
    check(true, true);
    capture_on(&island, &dir, "07-multiple-demo.bmp", Some(0xf3f4f6));
    // Explicit combinations, all using only the local synthetic fixture.
    d.reference_privacy.set(1);
    d.focus.set(Focus::Idle);
    d.paint_layout(false);
    check(true, true);
    capture_on(&island, &dir, "20-mic-media-demo.bmp", Some(0x1a1d26));
    d.media_enabled.set(false);
    d.focus.set(Focus::Running(
        Instant::now() + std::time::Duration::from_secs(300),
    ));
    d.paint_layout(false);
    check(false, true);
    capture_on(&island, &dir, "21-mic-timer-demo.bmp", Some(0xf3f4f6));
    d.reference_privacy.set(0);
    d.focus.set(Focus::Idle);
    d.media_enabled.set(true);
    d.media_view.borrow_mut().title = "Видео • демо".into();
    d.paint_layout(false);
    check(true, false);
    capture_on(&island, &dir, "22-video-title-demo.bmp", Some(0xf3f4f6));
    d.media_view.borrow_mut().title = "Тихий космос".into();
    d.reference_privacy.set(3);
    d.focus.set(Focus::Running(
        Instant::now() + std::time::Duration::from_secs(300),
    ));
    d.paint_layout(false);
    let activity = d.compact_layout(d.logical(origin)).activity.unwrap();
    let click = |r: Rect| {
        let x = d.dip((r.l + r.r) / 2);
        let y = d.dip(18);
        unsafe {
            let l = ((y as isize) << 16) | x as isize;
            SendMessageW(w, 0x201, 1, l);
            SendMessageW(w, 0x202, 0, l);
        }
    };
    click(activity);
    assert_eq!(d.page.get(), Page::PrivacyFixture);
    assert_eq!(d.curve.get().to, 1.);
    capture(&island, &dir, "08-microphone-privacy-demo.bmp");
    d.dismiss_expansion();
    let media = d.compact_layout(d.logical(origin)).media.unwrap();
    click(media);
    assert_eq!(d.page.get(), Page::Music);
    assert_eq!(d.curve.get().to, 1.);
    capture(&island, &dir, "09-music-expanded.bmp");
    d.dismiss_expansion();
    d.reference_privacy.set(0);
    d.media_enabled.set(false);
    d.focus.set(Focus::Idle);
    d.paint_layout(false);
    click(d.compact_layout(d.logical(origin)).core);
    assert_eq!(d.page.get(), Page::Home);
    assert_eq!(d.curve.get().to, 1.);
    capture(&island, &dir, "10-home-expanded.bmp");
    d.to_page(Page::Aurora);
    capture(&island, &dir, "11-aurora-expanded.bmp");
    d.dismiss_expansion();
    for (i, theme) in [0, 1, 2, 3, 4].into_iter().enumerate() {
        d.set_look(look::Look {
            theme,
            ..Default::default()
        });
        d.paint_layout(true);
        capture_on(&island, &dir, &format!("12-theme-{i}.bmp"), Some(0x1a1d26));
        d.to_page(Page::Home);
        d.toggle_expansion();
        capture(&island, &dir, &format!("13-home-theme-{i}.bmp"));
        d.dismiss_expansion();
    }
    d.set_look(look::Look::default());
    d.to_page(Page::Home);
    d.toggle_expansion();
    let before = pc::acquisition_count();
    // These views use only fixed synthetic values and never enter a real
    // acquisition or control path, as in native_pc_owned_reference.
    d.page.set(Page::Pc);
    *d.pc_view.borrow_mut() = pc::View::Ready(pc::Reading::fixture(
        crate::island_model::PcNumbers {
            cpu: Some(640),
            memory: Some(nexora_telemetry::Memory {
                physical_total_bytes: 32 * 1_073_741_824,
                physical_available_bytes: 18 * 1_073_741_824,
            }),
            logical: Some(24),
            uptime_ms: Some(9_000_000),
        },
        PowerView {
            source: "Тестовый источник",
            battery: "Нет данных",
            percent: None,
            summary: "Электросеть · тестовый источник".into(),
        },
    ));
    d.paint_layout(true);
    capture(&island, &dir, "14-pc-synthetic.bmp");
    *d.pc_view.borrow_mut() = pc::View::Unavailable;
    d.paint_layout(true);
    capture(&island, &dir, "15-pc-unavailable.bmp");
    assert_eq!(pc::acquisition_count(), before);
    d.to_page(Page::Tools);
    capture(&island, &dir, "16-tools.bmp");
    d.to_page(Page::Widgets);
    capture(&island, &dir, "17-widgets.bmp");
    d.to_page(Page::Timer);
    capture(&island, &dir, "18-timer.bmp");
    d.page.set(Page::Volume);
    d.volume_read
        .set(crate::island_model::volume::State::new(0.7, false));
    d.paint_layout(true);
    capture(&island, &dir, "19-volume-demo.bmp");
    assert!(d.volume_outcome.get().is_none());
    // Separate, exact synthetic samples. Do not alter the legacy 32-file inventory.
    let art313 = dir.join("v313-art");
    std::fs::create_dir(&art313).unwrap();
    let prior = d.focus.get();
    for (width, level, muted, name) in [
        (340, 0.7, true, "volume-340-muted-70.bmp"),
        (550, 0.7, true, "volume-550-muted-70.bmp"),
        (550, 0., false, "volume-550-zero-active.bmp"),
        (550, 0.7, false, "volume-550-active-70.bmp"),
    ] {
        d.qa_width.set(Some(width));
        d.volume_read
            .set(crate::island_model::volume::State::new(level, muted));
        d.paint_layout(true);
        capture(&island, &art313, name);
        assert!(d.volume_outcome.get().is_none());
    }
    d.page.set(Page::Timer);
    d.qa_width.set(Some(340));
    for (focus, name) in [
        (Focus::Idle, "timer-340-idle.bmp"),
        (
            Focus::Paused(std::time::Duration::from_secs(5999)),
            "timer-340-paused-max.bmp",
        ),
    ] {
        d.focus.set(focus);
        d.paint_layout(true);
        capture(&island, &art313, name);
    }
    d.qa_width.set(None);
    d.focus.set(prior);
    d.page.set(Page::Volume);
    d.volume_read
        .set(crate::island_model::volume::State::new(0.7, false));
    d.paint_layout(true);
    println!("NX313_ART_GATE=PASS;frames=6;synthetic_only;desktop=NOT_CAPTURED");
    d.reference_privacy.set(0);
    d.media_enabled.set(false);
    d.focus.set(Focus::Idle);
    let clipboard_state = d.clipboard.borrow().state();
    assert!(matches!(
        clipboard_state,
        super::super::clipboard_session::SessionState::Off
            | super::super::clipboard_session::SessionState::Unavailable
    ));
    d.to_page(Page::Clipboard);
    capture(&island, &dir, "23-clipboard-off.bmp");
    assert_eq!(d.clipboard.borrow().state(), clipboard_state);
    d.dismiss_expansion();
    d.paint_layout(true);
    check(false, false);
    capture_on(
        &island,
        &dir,
        "24-core-bright-synthetic.bmp",
        Some(0x66d7f4),
    );
    // This is the already owned synthetic fixture, never a provider or OS
    // action. Exercise the same measured glyph bounds at the real selected
    // typeface and three owner-scale settings; no new artifact filenames.
    for scale in [80, 100, 120] {
        d.set_look(look::Look {
            scale,
            ..Default::default()
        });
        d.paint_layout(true);
        paint::assert_typography_key_fit(d);
    }
    d.set_look(look::Look::default());
    d.paint_layout(true);
    use crate::island_media_center::{MediaLayout, Timeline};
    let overlap = |a: Rect, b: Rect| a.l < b.r && b.l < a.r && a.t < b.b && b.t < a.b;
    // Real owned client/hit geometry. Display-only metadata, no native client,
    // provider, action request, dynamic clipboard or external window.
    d.pinned.set(true);
    d.target();
    d.to_page(Page::Home);
    d.qa_width.set(Some(640));
    d.paint_layout(true);
    unsafe {
        UpdateWindow(w);
    }
    let r = scene::home_wide(640).media_action;
    let pt = ((d.dip(d.fit_y((r.t + r.b) / 2)) as isize) << 16) | d.dip((r.l + r.r) / 2) as isize;
    unsafe {
        SendMessageW(w, 0x201, 1, pt);
        SendMessageW(w, 0x202, 0, pt);
        UpdateWindow(w);
    }
    assert_eq!(d.page.get(), Page::Music);
    assert!(!d.media_enabled.get() && d.media_client.borrow().is_none());
    d.media_enabled.set(true);
    *d.media_view.borrow_mut() = Snapshot {
        generation: 1,
        track_revision: 1,
        title: "Синтетический заголовок".into(),
        artist: "NEXORA QA".into(),
        album: "Тестовый альбом".into(),
        source: "Локальный тест".into(),
        state: "На паузе",
        actions: Action::Previous.bit() | Action::Play.bit() | Action::Next.bit(),
        timeline: Timeline::from_ticks(0, 900_000_000, 210_000_000, Some((0, 900_000_000))),
        ..Snapshot::default()
    };
    for width in [340, 408, 550, 620, 640, 850] {
        d.qa_width.set(Some(width));
        for height in [360, 450] {
            d.qa_height.set(Some(height));
            for layout in [
                MediaLayout::CoverOnly,
                MediaLayout::Split,
                MediaLayout::LyricsOnly,
            ] {
                d.media_layout.set(layout);
                d.paint_layout(true);
                unsafe {
                    UpdateWindow(w);
                }
                let mut client = Rect::default();
                assert_ne!(unsafe { GetClientRect(w, &mut client) }, 0);
                assert_eq!(d.logical(client.r), width);
                assert!(d.can_paint_controls(w, client));
                let buttons = scene::buttons(d, width);
                for (i, b) in buttons.iter().enumerate() {
                    assert!(b.fits(width, d.original_y(d.logical(client.b))));
                    assert!(
                        d.fit_y(b.area.b) > d.fit_y(b.area.t)
                            && buttons[..i].iter().all(|c| !overlap(c.area, b.area))
                    );
                }
                if layout == MediaLayout::LyricsOnly {
                    assert!(
                        !buttons
                            .iter()
                            .any(|b| matches!(b.target, Target::MediaSeek | Target::Transport(_)))
                    );
                } else {
                    let cover = scene::media_cover(width, layout);
                    let info = scene::media_info(width, layout);
                    assert!(!overlap(cover, info));
                    for b in buttons
                        .iter()
                        .filter(|b| matches!(b.target, Target::MediaSeek | Target::Transport(_)))
                    {
                        assert!(
                            !overlap(cover, b.area),
                            "shared cover overlaps an actual target: width {width}, layout {layout:?}"
                        );
                    }
                }
                assert!(d.seek_painted.get().is_none() && d.media_client.borrow().is_none());
                // Existing explicit layout button, not a playback or provider action.
                let destination = if layout == MediaLayout::LyricsOnly {
                    MediaLayout::CoverOnly
                } else {
                    MediaLayout::LyricsOnly
                };
                let point = d.test_point(Target::MediaLayout(destination));
                unsafe {
                    SendMessageW(w, 0x201, 1, point);
                    SendMessageW(w, 0x202, 0, point);
                    UpdateWindow(w);
                }
                assert_eq!(d.media_layout.get(), destination);
            }
        }
    }
    d.media_enabled.set(false);
    d.qa_width.set(None);
    d.qa_height.set(None);
    d.media_layout.set(MediaLayout::CoverOnly);
    d.to_page(Page::Home);
    // Incoming accents consume this already existing guard only; verify all
    // disabling paths with a synthetic tab clock, with no extra renderer timer.
    if !high_contrast() {
        let old_behavior = d.behavior.get();
        let old_living = d.living.get();
        let old_system = d.system_reduced.get();
        d.behavior.set(behavior::Behavior {
            reduced: false,
            ..old_behavior
        });
        d.living.set(behavior::Living {
            micro: true,
            energy: false,
            ..old_living
        });
        d.system_reduced.set(false);
        d.no_motion.set(false);
        let stamp = Instant::now();
        d.light_since.set(Some(stamp));
        d.tab_motion
            .set(Some(behavior::TabMotion::new(0., 2., stamp)));
        assert!(d.tab_position(stamp).is_some());
        d.no_motion.set(true);
        assert!(d.tab_position(stamp).is_none());
        d.no_motion.set(false);
        d.system_reduced.set(true);
        assert!(d.tab_position(stamp).is_none());
        d.system_reduced.set(false);
        d.behavior.set(behavior::Behavior {
            reduced: true,
            ..old_behavior
        });
        assert!(d.tab_position(stamp).is_none());
        d.behavior.set(behavior::Behavior {
            reduced: false,
            ..old_behavior
        });
        d.living.set(behavior::Living {
            micro: true,
            energy: true,
            ..old_living
        });
        assert!(d.tab_position(stamp).is_none());
        d.living.set(behavior::Living {
            micro: false,
            energy: false,
            ..old_living
        });
        assert!(d.tab_position(stamp).is_none());
        // Actual owned surface evidence of the incoming hero accent, not just
        // the clock. Freeze all ambient/cursor changes, seed one factual
        // synthetic PC view directly (no acquisition), and compare the same
        // hero ROI at three deterministic tab clock offsets.
        d.living.set(behavior::Living {
            micro: true,
            energy: false,
            ambient: 0,
            cursor: 0,
            ..old_living
        });
        d.page.set(Page::Pc);
        d.qa_width.set(Some(640));
        *d.pc_view.borrow_mut() = pc::View::Ready(pc::Reading::fixture(
            crate::island_model::PcNumbers {
                cpu: Some(640),
                memory: None,
                logical: None,
                uptime_ms: None,
            },
            PowerView {
                source: "Тест",
                battery: "Нет данных",
                percent: None,
                summary: "Синтетический снимок".into(),
            },
        ));
        d.paint_layout(true);
        let hero = scene::rect(
            d.dip(24),
            d.dip(d.fit_y(128)),
            d.dip(616),
            d.dip(d.fit_y(235)),
        );
        let sample = |ms: u64| {
            let start = Instant::now() - std::time::Duration::from_millis(ms);
            d.light_since.set(Some(start));
            d.tab_motion
                .set(Some(behavior::TabMotion::new(1., 2., start)));
            super::liquid_qa::sample_owned_hero(d, hero)
        };
        let early = sample(10);
        let middle = sample(85);
        let settled = sample(190);
        let repeated = sample(190);
        let difference = |a: &[u32], b: &[u32]| {
            assert_eq!(a.len(), b.len());
            a.iter()
                .zip(b)
                .map(|(x, y)| {
                    [0, 8, 16]
                        .into_iter()
                        .map(|shift| u64::from(((x >> shift) & 255).abs_diff((y >> shift) & 255)))
                        .sum::<u64>()
                })
                .sum::<u64>()
        };
        let first = difference(&early, &settled);
        let second = difference(&middle, &settled);
        assert!(
            first > second && second > 0,
            "actual incoming hero accent must decay: {first} / {second}"
        );
        assert_eq!(settled, repeated, "settled hero must be pixel stable");
        println!(
            "NX312_COMPOSITION_INCOMING=PASS;owned_surface;pc_hero_roi;tab_10_85_190ms;rgb_delta={first},{second},0;no_old_cache_or_export"
        );
        d.behavior.set(old_behavior);
        d.living.set(old_living);
        d.system_reduced.set(old_system);
        d.no_motion.set(true);
        d.light_since.set(None);
        d.tab_motion.set(None);
        d.qa_width.set(None);
        d.to_page(Page::Home);
    }
    d.dismiss_expansion();
    d.paint_layout(true);
    println!(
        "NX312_COMPOSITION_GEOMETRY=PASS;owned_hwnd;home_music_exact_cta;media_layout_widths_340_408_550_620_640_850;heights_360_450;no_provider_or_playback;no_overlap;existing_tab_guards;physical_NOT_RUN"
    );
    println!(
        "NEXORA_LIQUID_V3_NATIVE=PASS;owned_hwnd;core_anchor;union_gap;media+timer;synthetic_privacy_priority;independent_routes;frames=32;no_live_microphone;desktop=NOT_CAPTURED;physical=NOT_RUN"
    );
}
