// Only an ignored test binary on an explicitly scoped hosted runner. Never grant WM_PRINT access to real data.
use super::super::super::{
    GetForegroundWindow, IsWindow, Island, Page, behavior, gaming_snapshot, pc,
};
use super::super::{GetClientRect, Rect};
use super::{Canvas, Raw, SendMessageW};
use std::io::Write;
use std::path::Path;
#[link(name = "gdi32")]
unsafe extern "system" {
    fn GdiFlush() -> i32;
}
fn snapshot(fps: u16, kind: u8) -> gaming_snapshot::Snapshot {
    let now = unsafe { super::super::GetTickCount64() };
    assert!(now > 2000);
    let mut b = [0; 56];
    b[..4].copy_from_slice(b"NXG1");
    b[4] = 2;
    b[5] = 1;
    b[6] = kind;
    b[8] = 1;
    b[16..24].copy_from_slice(&now.to_le_bytes());
    b[24..28].copy_from_slice(&412u32.to_le_bytes());
    b[28..30].copy_from_slice(&fps.to_le_bytes());
    b[32..40].copy_from_slice(&now.to_le_bytes());
    b[40..48].copy_from_slice(&now.to_le_bytes());
    b[48..50].copy_from_slice(&100u16.to_le_bytes());
    b[50..52].copy_from_slice(&(if kind == 2 { 100u16 } else { 300 }).to_le_bytes());
    b[52..56].copy_from_slice(&(1_000_000u32 / u32::from(fps)).to_le_bytes());
    gaming_snapshot::read_one(&mut &b[..], 0, || now)
        .unwrap()
        .1
        .unwrap()
}
fn capture(island: &Island, path: &Path) -> (i32, i32) {
    let d = &island.data;
    let hwnd = d.window.get();
    assert_eq!(hwnd, island.data.window.get());
    let mut r = Rect::default();
    assert_ne!(unsafe { GetClientRect(hwnd, &mut r) }, 0);
    assert!((32..=1200).contains(&r.r) && (12..=550).contains(&r.b));
    assert!(d.reference_scene());
    assert!(!d.media_enabled.get());
    assert!(!d.privacy.enabled());
    // Geometry from the actual layout and its own DPI/work-area mapping, not a percent of bounding box.
    let width = d.logical(r.r);
    let (x0, y0, x1, y1) = if d.curve.get().to == 0. {
        let c = d.compact_layout(width).core;
        let (left, _, end) = super::super::live_game_lanes(c, false);
        (left, c.t + 3, end, c.b - 3)
    } else if std::env::var("NX_GH8_CUES").as_deref() == Ok("1") {
        (20, 106, width - 22, 465)
    } else if std::env::var("NX_GH7_GRAPH").as_deref() == Ok("1") {
        (54, 226, width - 32, 312)
    } else {
        assert!(
            !super::scene::narrow(width),
            "EC5 wide frame strip is the intended test screen"
        );
        (30, 244, width - 30, 270)
    };
    let lane = [d.dip(x0), d.dip(d.fit_y(y0)), d.dip(x1), d.dip(d.fit_y(y1))];
    assert!(
        lane[0] >= 0
            && lane[1] >= 0
            && lane[2] <= r.r
            && lane[3] <= r.b
            && lane[2] > lane[0]
            && lane[3] > lane[1]
    );
    let mut anchors = std::fs::File::create_new(path.with_extension("lane")).unwrap();
    writeln!(
        anchors,
        "{} {} {} {} {}",
        d.dpi(),
        lane[0],
        lane[1],
        lane[2],
        lane[3]
    )
    .unwrap();
    let canvas = Canvas::new(r.r, r.b).unwrap();
    let pattern = 0xa7u8;
    for msg in [0x317, 0x318] {
        unsafe {
            std::ptr::write_bytes(canvas.ptr.cast_mut(), pattern, canvas.len);
            if d.live_gaming.get().is_some() {
                SendMessageW(hwnd, msg, canvas.dc as usize, 4);
                assert_ne!(GdiFlush(), 0);
                assert!(
                    std::slice::from_raw_parts(canvas.ptr, canvas.len)
                        .iter()
                        .all(|&v| v == pattern),
                    "private print must leave every byte untouched"
                );
            }
        }
    }
    // In-process draw only in this test build with a synthetic scope; no screen source or product print API.
    assert!(super::super::render_actual(canvas.dc, hwnd, d));
    assert_ne!(unsafe { GdiFlush() }, 0);
    let bits = unsafe { std::slice::from_raw_parts(canvas.ptr, canvas.len) };
    assert!(
        bits.as_chunks::<4>()
            .0
            .iter()
            .any(|p| p[0] > 80 && p[1] > 80 && p[2] > 80)
    );
    let mut header = vec![0u8; 54];
    header[..2].copy_from_slice(b"BM");
    header[2..6].copy_from_slice(&((bits.len() + 54) as u32).to_le_bytes());
    header[10..14].copy_from_slice(&54u32.to_le_bytes());
    header[14..18].copy_from_slice(&40u32.to_le_bytes());
    header[18..22].copy_from_slice(&r.r.to_le_bytes());
    header[22..26].copy_from_slice(&(-r.b).to_le_bytes());
    header[26..28].copy_from_slice(&1u16.to_le_bytes());
    header[28..30].copy_from_slice(&32u16.to_le_bytes());
    let mut f = std::fs::File::create_new(path).unwrap();
    f.write_all(&header).unwrap();
    f.write_all(bits).unwrap();
    (r.r, r.b)
}
#[test]
#[ignore = "explicit hosted game projection, own HWND and synthetic scope only"]
fn verified_private_pixels_stable_geometry_no_focus() {
    for (name, value) in [
        ("GITHUB_ACTIONS", "true"),
        ("RUNNER_ENVIRONMENT", "github-hosted"),
        ("GITHUB_EVENT_NAME", "push"),
        ("GITHUB_REPOSITORY", "Forz1k/NEXORA"),
        ("GITHUB_REF", "refs/heads/feature/gaming-hub-v5-live-alerts"),
        ("NX_GH5_OWNED", "1"),
    ] {
        assert_eq!(std::env::var(name).as_deref(), Ok(value));
    }
    alerts_fixture();
}
fn alerts_fixture() {
    let dir = std::path::PathBuf::from(std::env::var_os("RUNNER_TEMP").unwrap())
        .join("gaming-owned-live-ui");
    std::fs::create_dir(&dir).unwrap();
    let foreground = unsafe { GetForegroundWindow() };
    let island = Island::open(false).unwrap();
    let d = &island.data;
    let hwnd = d.window.get();
    assert_ne!(hwnd, foreground);
    d.reference_clock.set(Some([2026, 12, 3, 30, 22, 48, 0, 0]));
    d.no_motion.set(true);
    d.media_enabled.set(false);
    d.set_behavior(behavior::Behavior {
        magnet: 0,
        border: 0,
        ..Default::default()
    });
    d.paint_layout(true);
    assert_eq!(unsafe { GetForegroundWindow() }, foreground);
    let compact = capture(&island, &dir.join("compact-normal.bmp"));
    for (kind, fps, name) in [
        (1, 90, "compact-slow-9"),
        (2, 990, "compact-recovered-99"),
        (3, 9990, "compact-rhythm-999"),
    ] {
        island.set_live_gaming(Some(snapshot(fps, kind)), true);
        assert!(d.private_pixel_surface() && d.curve.get().to == 0.);
        assert_eq!(capture(&island, &dir.join(format!("{name}.bmp"))), compact);
        assert_eq!(unsafe { GetForegroundWindow() }, foreground);
    }
    island.set_live_gaming(None, true);
    assert!(!d.private_pixel_surface());
    capture(&island, &dir.join("compact-cleared.bmp"));
    island.toggle_pin();
    d.page.set(Page::Pc);
    *d.pc_view.borrow_mut() = pc::View::Unavailable;
    d.paint_layout(true);
    let wide = capture(&island, &dir.join("expanded-normal.bmp"));
    assert!(wide.0 >= 340 && wide.1 > 200);
    for (k, name) in [
        (1, "expanded-slow"),
        (2, "expanded-recovered"),
        (3, "expanded-rhythm"),
    ] {
        island.set_live_gaming(Some(snapshot(360, k)), true);
        assert!(d.private_pixel_surface() && d.curve.get().to == 1.);
        assert_eq!(capture(&island, &dir.join(format!("{name}.bmp"))), wide);
    }
    island.set_live_gaming(None, true);
    assert!(!d.private_pixel_surface());
    capture(&island, &dir.join("expanded-cleared.bmp"));
    assert_eq!(unsafe { GetForegroundWindow() }, foreground);
    drop(island);
    assert_eq!(unsafe { IsWindow(hwnd as Raw) }, 0);
}

#[test]
#[ignore = "hosted real WARP frame packet, owned native HWND and explicit local input only"]
fn verified_measured_chart_no_focus() {
    use super::super::super::{UpdateWindow, scene::Target};
    use std::{
        fs, thread,
        time::{Duration, Instant},
    };
    for (key, value) in [
        ("GITHUB_ACTIONS", "true"),
        ("RUNNER_ENVIRONMENT", "github-hosted"),
        ("GITHUB_EVENT_NAME", "push"),
        ("GITHUB_REPOSITORY", "Forz1k/NEXORA"),
        ("NX_GH7_GRAPH", "1"),
    ] {
        assert_eq!(std::env::var(key).as_deref(), Ok(value));
    }
    let base = std::path::PathBuf::from(std::env::var_os("RUNNER_TEMP").unwrap());
    let branch = std::env::var("GITHUB_REF").unwrap();
    assert!(matches!(
        branch.as_str(),
        "refs/heads/feature/gaming-hub-v7-frame-chart"
            | "refs/heads/feature/gaming-hub-v9-profile-insights"
    ));
    let profile = branch == "refs/heads/feature/gaming-hub-v9-profile-insights";
    let stream = base.join("NX-Gaming-Short-QA/chart.packet");
    let dir = base.join("gaming-measured-chart");
    fs::create_dir(&dir).unwrap();
    let get = |minimum: usize| {
        let start = Instant::now();
        loop {
            if let Ok(bytes) = fs::read(&stream)
                && bytes.len() == if profile { 682 } else { 680 }
            {
                let now = unsafe { super::super::GetTickCount64() };
                if let Ok((seq, Some(s))) = gaming_snapshot::read_one(&mut &bytes[..], 0, || now)
                    && s.project(now).is_some_and(|(v, _)| {
                        v.priority == if profile { 209 } else { 0 }
                            && v.chart.is_some_and(|c| usize::from(c.count) >= minimum)
                    })
                {
                    return (seq, s, bytes);
                }
            }
            assert!(
                start.elapsed() < Duration::from_secs(85),
                "no fresh chart from current ordinary WARP collector"
            );
            thread::sleep(Duration::from_millis(32));
        }
    };
    fs::write(dir.join("listener-ready"), b"1").unwrap();
    let (mut seq, initial, initial_bytes) = get(6);
    let foreground = unsafe { GetForegroundWindow() };
    let island = Island::open(false).unwrap();
    let d = &island.data;
    let hwnd = d.window.get();
    assert!(!foreground.is_null() && foreground != hwnd);
    d.reference_clock.set(Some([2026, 12, 3, 30, 22, 48, 0, 0]));
    d.no_motion.set(true);
    d.media_enabled.set(false);
    d.set_behavior(behavior::Behavior {
        magnet: 0,
        border: 0,
        ..Default::default()
    });
    island.set_live_gaming(Some(initial), true);
    assert_eq!(d.curve.get().to, 0.);
    assert_eq!(d.game_chart_axis.get(), None);
    if profile {
        capture(&island, &dir.join("compact-measured.bmp"));
        fs::write(dir.join("compact-measured.bin"), initial_bytes).unwrap();
    }
    island.toggle_pin();
    d.page.set(Page::Pc);
    *d.pc_view.borrow_mut() = pc::View::Unavailable;
    d.qa_width.set(Some(760));
    d.paint_layout(true);
    let click = |t| unsafe {
        UpdateWindow(hwnd);
        SendMessageW(hwnd, 0x202, 0, d.test_point(Target::GameChart(t)));
    };
    let mut latest = initial;
    for (name, width, axis) in [
        ("pc-before", 760, None),
        ("fps-wide", 760, Some(false)),
        ("frametime-wide", 760, Some(true)),
        ("frametime-small", 360, Some(true)),
        ("fps-small", 360, Some(false)),
        ("pc-return", 760, None),
    ] {
        let (q, s, bytes) = get(6);
        assert!(q >= seq);
        seq = q;
        latest = s;
        island.set_live_gaming(Some(s), true);
        d.qa_width.set(Some(width));
        d.paint_layout(true);
        if name != "pc-before" {
            click(axis);
        }
        assert_eq!(
            d.game_chart_axis.get(),
            axis,
            "actual button did not switch graph"
        );
        capture(&island, &dir.join(format!("{name}.bmp")));
        fs::write(dir.join(format!("{name}.bin")), bytes).unwrap();
        assert_eq!(unsafe { GetForegroundWindow() }, foreground);
    }
    // Real paint on source expiry, without sending ANY clear/updating source ticks.
    click(Some(false));
    thread::sleep(Duration::from_millis(2050));
    island.set_live_gaming(Some(latest), true);
    assert!(d.game_chart_axis.get().is_none());
    capture(&island, &dir.join("pc-after-expiry.bmp"));
    let timeout = Instant::now() + Duration::from_secs(55);
    loop {
        if let Ok(bytes) = fs::read(&stream)
            && bytes.len() == 32
            && let Ok((q, None)) = gaming_snapshot::read_one(&mut &bytes[..], seq, || unsafe {
                super::super::GetTickCount64()
            })
        {
            assert!(q > seq);
            island.set_live_gaming(None, true);
            break;
        }
        assert!(Instant::now() < timeout, "missing genuine terminal revoke");
        thread::sleep(Duration::from_millis(100));
    }
    assert!(d.live_gaming.get().is_none());
    capture(&island, &dir.join("pc-terminal.bmp"));
    assert_ne!(unsafe { GetForegroundWindow() }, hwnd);
    drop(island);
    assert_eq!(unsafe { IsWindow(hwnd as Raw) }, 0);
}

#[test]
#[ignore = "hosted V4 known fixtures; only own window, bounded hover, explicit local input and source expiry"]
fn verified_cue_geometry_interaction_and_loss() {
    for (key, value) in [
        ("GITHUB_ACTIONS", "true"),
        ("RUNNER_ENVIRONMENT", "github-hosted"),
        ("GITHUB_EVENT_NAME", "push"),
        ("GITHUB_REPOSITORY", "Forz1k/NEXORA"),
        ("NX_GH8_CUES", "1"),
    ] {
        assert_eq!(std::env::var(key).as_deref(), Ok(value));
    }
    assert!(matches!(
        std::env::var("GITHUB_REF").as_deref(),
        Ok("refs/heads/feature/gaming-hub-v8-lifecycle"
            | "refs/heads/feature/gaming-hub-v9-profile-insights")
    ));
    cue_fixture();
}
fn cue_fixture() {
    use super::super::super::{UpdateWindow, scene::Target};
    use std::{fs, thread, time::Duration};
    let dir = std::path::PathBuf::from(std::env::var_os("RUNNER_TEMP").unwrap())
        .join("gaming-owned-cues");
    fs::create_dir(&dir).unwrap();
    let foreground = unsafe { GetForegroundWindow() };
    let island = Island::open(false).unwrap();
    let d = &island.data;
    let hwnd = d.window.get();
    assert_ne!(foreground, hwnd);
    d.reference_clock.set(Some([2026, 12, 3, 30, 22, 48, 0, 0]));
    d.no_motion.set(true);
    d.media_enabled.set(false);
    d.set_behavior(behavior::Behavior {
        magnet: 0,
        border: 0,
        ..Default::default()
    });
    d.paint_layout(true);
    let stamp = || unsafe { super::super::GetTickCount64() };
    let raw = |phase: u8, catalogue: u8, mode: u8, measured: bool, original: u64| {
        let now = stamp();
        let mut b = [0; 64];
        b[..4].copy_from_slice(b"NXG1");
        b[4] = 4;
        b[5] = phase;
        b[6] = catalogue;
        b[7] = mode;
        b[8] = 1;
        b[16..24].copy_from_slice(&now.to_le_bytes());
        b[24..28].copy_from_slice(&(if phase == 2 { 0u32 } else { 2174 }).to_le_bytes());
        b[28..32].copy_from_slice(&(if phase == 2 { 0u32 } else { 2052 }).to_le_bytes());
        b[32..40].copy_from_slice(&original.to_le_bytes());
        b[40..42].copy_from_slice(&(if phase == 2 { 3000u16 } else { 5000 }).to_le_bytes());
        b[52..62].fill(255);
        if measured {
            b[42] = 1;
            b[44..48].copy_from_slice(&5400u32.to_le_bytes());
            b[48..52].copy_from_slice(&30000u32.to_le_bytes());
            for (i, k) in [(52, 1800u16), (54, 2120), (56, 910), (58, 600), (60, 2)] {
                b[i..i + 2].copy_from_slice(&k.to_le_bytes());
            }
        }
        gaming_snapshot::read_one(&mut &b[..], 0, || now)
            .unwrap()
            .1
            .unwrap()
    };
    let click = |pt: isize| unsafe {
        UpdateWindow(hwnd);
        SendMessageW(hwnd, 0x201, 1, pt);
        SendMessageW(hwnd, 0x202, 0, pt);
        UpdateWindow(hwnd);
    };
    let core = || {
        let c = d.compact_layout(d.logical(d.size.get().0)).core;
        ((d.dip((c.t + c.b) / 2) as isize) << 16) | (d.dip((c.l + c.r) / 2) as isize)
    };
    let photo = |name: &str| {
        d.paint_layout(true);
        let size = capture(&island, &dir.join(format!("{name}.bmp")));
        assert_ne!(unsafe { GetForegroundWindow() }, hwnd);
        size
    };
    let base = photo("compact-ordinary");
    let start = stamp();
    island.set_live_gaming(Some(raw(2, 1, 1, false, start)), true);
    assert_eq!(d.curve.get().to, 0.);
    assert_eq!(photo("compact-start"), base);
    unsafe {
        SendMessageW(hwnd, 0x200, 0, core());
    }
    assert_eq!(d.curve.get().to, 0., "passive cue must not expand");
    click(core());
    assert_eq!(d.game_cue_open.get(), Some(start));
    d.qa_width.set(Some(760));
    photo("start-wide");
    // Confirm absence directly at the source-stamped deadline, even without the parent clearing it.
    assert!(d.live_gaming.get().unwrap().project(start + 3000).is_none());
    island.set_live_gaming(None, true);
    d.dismiss_expansion();
    d.qa_width.set(None);
    thread::sleep(Duration::from_millis(32));
    let end = stamp();
    island.set_live_gaming(Some(raw(3, 0, 0, false, end)), true);
    let finish = photo("compact-end");
    assert_eq!(finish, base);
    unsafe {
        SendMessageW(hwnd, 0x200, 0, core());
    } // authentic own-window pointer handler, never the system cursor
    click(core());
    assert_eq!(d.game_cue_open.get(), Some(end));
    d.qa_width.set(Some(760));
    photo("end-missing");
    // Keep source fresh while the user is interacting. Both the hold and release use the real WndProc.
    unsafe {
        SendMessageW(hwnd, 0x200, 0, 0x01000040);
    }
    thread::sleep(Duration::from_millis(2700));
    island.set_live_gaming(Some(raw(3, 0, 0, false, end)), false);
    thread::sleep(Duration::from_millis(2500));
    island.set_live_gaming(Some(raw(3, 0, 0, false, end)), false);
    assert!(
        stamp() - end >= 5000 && super::super::visible_game(d).and_then(|v| v.cue).is_some(),
        "hover may pause soft TTL, not owner TTL"
    );
    photo("end-held");
    assert_eq!(d.curve.get().to, 1.);
    unsafe {
        SendMessageW(hwnd, 0x2a3, 0, 0);
    } // WM_MOUSELEAVE
    click(d.test_point(Target::DismissCue));
    assert!(d.game_cue_open.get().is_none());
    assert!(super::super::visible_game(d).is_none());
    island.set_live_gaming(Some(raw(3, 0, 0, false, end)), true);
    assert!(
        super::super::visible_game(d).is_none(),
        "repeated same-key heartbeat may not resurrect dismissed notice"
    );
    photo("end-dismissed");
    let newer = stamp();
    assert!(newer > end);
    island.set_live_gaming(Some(raw(3, 1, 2, true, newer)), true);
    assert!(d.game_cue_open.get().is_none());
    click(d.test_point(Target::ShowCue));
    assert_eq!(d.game_cue_open.get(), Some(newer));
    photo("report-wide");
    d.qa_width.set(Some(360));
    photo("report-narrow");
    island.set_live_gaming(None, true);
    assert!(!d.private_pixel_surface() && d.game_cue_open.get().is_none());
    photo("report-revoked");
    assert_eq!(unsafe { GetForegroundWindow() }, foreground);
    drop(island);
    assert_eq!(unsafe { IsWindow(hwnd as Raw) }, 0);
}

#[test]
#[ignore = "hosted only, explicit synthetic memory events, private own HWND, no live sources; numeric real-time morph"]
fn verified_machine_pressure_no_focus_and_timed_morph() {
    for (key, value) in [
        ("GITHUB_ACTIONS", "true"),
        ("RUNNER_ENVIRONMENT", "github-hosted"),
        ("GITHUB_EVENT_NAME", "push"),
        ("GITHUB_REPOSITORY", "Forz1k/NEXORA"),
        (
            "GITHUB_REF",
            "refs/heads/feature/gaming-hub-v11-hardware-and-reports",
        ),
        ("NX_GH11_MEMORY_FIXTURE", "1"),
    ] {
        assert_eq!(std::env::var(key).as_deref(), Ok(value));
    }
    pressure_fixture();
}
fn pressure_fixture() {
    use std::fmt::Write as _;
    use std::{
        fs, thread,
        time::{Duration, Instant},
    };
    let dir = std::path::PathBuf::from(std::env::var_os("RUNNER_TEMP").unwrap())
        .join("gaming-memory-fixture");
    fs::create_dir(&dir).unwrap();
    let fg = unsafe { GetForegroundWindow() };
    let island = Island::open(false).unwrap();
    let d = &island.data;
    let hwnd = d.window.get();
    d.reference_clock.set(Some([2026, 12, 3, 30, 22, 48, 0, 0]));
    d.no_motion.set(true);
    d.media_enabled.set(false);
    d.system_reduced.set(false);
    d.set_behavior(behavior::Behavior {
        magnet: 0,
        border: 1,
        ..Default::default()
    });
    d.page.set(Page::Pc);
    *d.pc_view.borrow_mut() = pc::View::Unavailable;
    let sample = |kind: u8| {
        let now = unsafe { super::super::GetTickCount64() };
        let mut b = [0u8; 60];
        b[..4].copy_from_slice(b"NXG1");
        b[4] = 8;
        b[5] = 1;
        b[6] = kind;
        b[7] = 1;
        b[8] = 1;
        b[16..24].copy_from_slice(&now.to_le_bytes());
        b[24] = 30;
        b[28..30].copy_from_slice(&u16::MAX.to_le_bytes());
        b[36..44].copy_from_slice(&now.to_le_bytes());
        b[44] = if kind % 2 == 1 { 96 } else { 87 };
        b[52] = 100;
        gaming_snapshot::read_one(&mut &b[..], 0, || now)
            .unwrap()
            .1
            .unwrap()
    };
    let normal = capture(&island, &dir.join("ordinary.bmp"));
    for (kind, name) in [
        (1, "vram-high"),
        (2, "vram-recovered"),
        (3, "system-high"),
        (4, "system-recovered"),
    ] {
        island.set_live_gaming(Some(sample(kind)), true);
        assert!(d.private_pixel_surface() && d.curve.get().to == 0.);
        let dims = capture(&island, &dir.join(format!("{name}.bmp")));
        assert_eq!(dims, normal);
        assert_eq!(unsafe { GetForegroundWindow() }, fg);
    }
    // Real monotonic transitions. Layered presents only; never export private compositor buffers.
    island.set_live_gaming(Some(sample(3)), true);
    d.no_motion.set(false);
    assert!(d.qa_morph_progress.get().is_none());
    let start = Instant::now();
    let mut data = String::from("phase,us,progress,width,height\n");
    for (phase, dest) in [("open", 1.), ("close", 0.)] {
        let before = if dest == 1. { 0. } else { 1. };
        let mut prev = before;
        let mut mid = 0u32;
        island.toggle_pin();
        assert_eq!(d.curve.get().to, dest);
        let at = Instant::now();
        loop {
            assert!(d.qa_morph_progress.get().is_none() && d.private_pixel_surface());
            d.paint_layout(false);
            assert!(d.present(hwnd, None) && !d.flat.get() && !d.region_failed.get());
            let frame = d.frame.get().unwrap();
            let p = frame.progress;
            let mut r = Rect::default();
            assert_ne!(unsafe { GetClientRect(hwnd, &mut r) }, 0);
            assert!(r.r >= 32 && r.b >= 12 && unsafe { GetForegroundWindow() } == fg);
            if p > 0. && p < 1. {
                mid += 1;
                assert!(!d.can_paint_controls(hwnd, r));
            }
            assert!(if dest == 1. {
                p + 0.001 >= prev
            } else {
                p <= prev + 0.001
            });
            prev = p;
            writeln!(
                data,
                "{phase},{},{p},{},{}",
                start.elapsed().as_micros(),
                r.r,
                r.b
            )
            .unwrap();
            if p == dest as f32 {
                break;
            }
            assert!(
                at.elapsed() < Duration::from_secs(2),
                "target did not settle"
            );
            thread::sleep(Duration::from_millis(16));
        }
        assert!(mid >= 2, "need real intermediate presentations");
    }
    fs::write(dir.join("motion.csv"), data).unwrap();
    island.set_live_gaming(None, true);
    assert!(!d.private_pixel_surface());
    assert_eq!(capture(&island, &dir.join("withdrawn.bmp")), normal);
    assert_eq!(unsafe { GetForegroundWindow() }, fg);
    drop(island);
    assert_eq!(unsafe { IsWindow(hwnd as Raw) }, 0);
}

#[test]
#[ignore = "hosted only, separate explicitly synthetic global-device field states, private own HWND"]
fn verified_board_slots_owned_focus_and_geometry() {
    for (key, value) in [
        ("GITHUB_ACTIONS", "true"),
        ("RUNNER_ENVIRONMENT", "github-hosted"),
        ("GITHUB_EVENT_NAME", "push"),
        ("GITHUB_REPOSITORY", "Forz1k/NEXORA"),
        (
            "GITHUB_REF",
            "refs/heads/feature/gaming-hub-v13-device-slots",
        ),
        ("NX_GH13_BOARD_FIXTURE", "1"),
    ] {
        assert_eq!(std::env::var(key).as_deref(), Ok(value));
    }
    board_fixture();
}
fn board_fixture() {
    use std::{fs, path::PathBuf};
    let dir = PathBuf::from(std::env::var_os("RUNNER_TEMP").unwrap()).join("gaming-board-fixture");
    fs::create_dir(&dir).unwrap();
    let fg = unsafe { GetForegroundWindow() };
    let island = Island::open(false).unwrap();
    let d = &island.data;
    let hwnd = d.window.get();
    d.reference_clock.set(Some([2026, 12, 3, 30, 22, 48, 0, 0]));
    d.no_motion.set(true);
    d.media_enabled.set(false);
    d.system_reduced.set(false);
    d.set_behavior(behavior::Behavior {
        magnet: 0,
        border: 0,
        ..Default::default()
    });
    d.page.set(Page::Pc);
    *d.pc_view.borrow_mut() = pc::View::Unavailable;
    let sample = |seq: u64, age: u64, temp: u8, busy: u8, used: u64, cap: u64| {
        let now = unsafe { super::super::GetTickCount64() };
        assert!(now > age);
        let mut b = [0u8; 72];
        b[..4].copy_from_slice(b"NXG1");
        b[4] = 9;
        b[5] = 1;
        b[8] = 32;
        b[10..12].copy_from_slice(&501u16.to_le_bytes());
        let tick = if temp == 255 && busy == 255 && cap == 0 {
            0
        } else {
            now - age
        };
        b[12..20].copy_from_slice(&tick.to_le_bytes());
        b[20] = temp;
        b[21] = busy;
        b[24..32].copy_from_slice(&used.to_le_bytes());
        b[32..40].copy_from_slice(&cap.to_le_bytes());
        let q = &mut b[40..];
        q[..4].copy_from_slice(b"NXG1");
        q[4] = 1;
        q[5] = 1;
        q[8..16].copy_from_slice(&seq.to_le_bytes());
        q[16..24].copy_from_slice(&now.to_le_bytes());
        q[24] = 30;
        q[28..30].copy_from_slice(&u16::MAX.to_le_bytes());
        gaming_snapshot::read_one(&mut &b[..], seq - 1, || now)
            .unwrap()
            .1
            .unwrap()
    };
    // First deliver a normal public frame: a cold GDI+ process may use its flat brush
    // on that first drawing. Compare identically settled public states before/after revoke.
    assert!(!d.private_pixel_surface() && !d.flat.get());
    assert!(
        d.present(hwnd, None),
        "first public native presentation must succeed"
    );
    assert_eq!(unsafe { GetForegroundWindow() }, fg);
    let dims = capture(&island, &dir.join("ordinary.bmp"));
    for (i, (name, age, c, b, u, t)) in [
        ("unavailable", 0, 255, 255, 0, 0),
        ("measured", 0, 64, 78, 2_642_411_520, 3_221_225_472),
        ("zero", 0, 0, 0, 0, 3_221_225_472),
        ("expired", 5100, 64, 78, 2_642_411_520, 3_221_225_472),
    ]
    .into_iter()
    .enumerate()
    {
        island.set_live_gaming(Some(sample(i as u64 + 1, age, c, b, u, t)), true);
        assert!(d.private_pixel_surface() && d.curve.get().to == 0.);
        assert_eq!(dims, capture(&island, &dir.join(format!("{name}.bmp"))));
        assert_eq!(unsafe { GetForegroundWindow() }, fg);
    }
    island.set_live_gaming(None, true);
    assert!(!d.private_pixel_surface());
    assert_eq!(capture(&island, &dir.join("withdrawn.bmp")), dims);
    drop(island);
    assert_eq!(unsafe { IsWindow(hwnd as Raw) }, 0);
}

// New hosted fixture entry points. Historical entry points retain their original
// exact branches, syntax and gates. No product route accepts any fixture flag.
fn v11_hosted(flag: &str) {
    for (k, v) in [
        ("GITHUB_ACTIONS", "true"),
        ("RUNNER_ENVIRONMENT", "github-hosted"),
        ("GITHUB_EVENT_NAME", "push"),
        ("GITHUB_REPOSITORY", "Forz1k/NEXORA"),
        ("NX_GH11_REFINEMENT", "1"),
        (flag, "1"),
    ] {
        assert_eq!(std::env::var(k).as_deref(), Ok(v));
    }
    assert!(matches!(
        std::env::var("GITHUB_REF").as_deref(),
        Ok("refs/heads/feature/gaming-hub-v1-1-visual-qa"
            | "refs/heads/feature/gaming-hub-v1-1-physical-visual")
    ));
}
#[test]
#[ignore = "scoped V1.1 held/revoked cues"]
fn v11_cue() {
    v11_hosted("NX_GH8_CUES");
    cue_fixture();
}
#[test]
#[ignore = "scoped V1.1 no-focus alert states"]
fn v11_alerts() {
    v11_hosted("NX_GH5_OWNED");
    alerts_fixture();
}
#[test]
#[ignore = "scoped V1.1 pressure and actual motion times"]
fn v11_pressure() {
    v11_hosted("NX_GH11_MEMORY_FIXTURE");
    pressure_fixture();
}
#[test]
#[ignore = "scoped V1.1 fresh, zero, missing and expired board readings"]
fn v11_board() {
    v11_hosted("NX_GH13_BOARD_FIXTURE");
    board_fixture();
}

#[test]
#[ignore = "scoped V1.1 synthetic chart and private own-window interaction"]
fn v11_chart() {
    use super::super::super::{UpdateWindow, scene::Target};
    v11_hosted("NX_GH7_GRAPH");
    let out =
        std::path::PathBuf::from(std::env::var_os("RUNNER_TEMP").unwrap()).join("gaming-v11-chart");
    std::fs::create_dir(&out).unwrap();
    let fg = unsafe { GetForegroundWindow() };
    let island = Island::open(false).unwrap();
    let d = &island.data;
    let hwnd = d.window.get();
    d.reference_clock.set(Some([2026, 12, 3, 30, 22, 48, 0, 0]));
    d.no_motion.set(true);
    d.media_enabled.set(false);
    d.system_reduced.set(false);
    d.set_behavior(behavior::Behavior {
        magnet: 0,
        border: 0,
        ..Default::default()
    });
    let packet = || {
        let now = unsafe { super::super::GetTickCount64() };
        let mut b = [0u8; 680];
        b[..4].copy_from_slice(b"NXG1");
        b[4] = 3;
        b[5] = 1;
        b[8] = 1;
        b[16..24].copy_from_slice(&now.to_le_bytes());
        b[24..28].copy_from_slice(&380u32.to_le_bytes());
        b[28..30].copy_from_slice(&600u16.to_le_bytes());
        b[32..40].copy_from_slice(&now.to_le_bytes());
        b[48..52].fill(255);
        b[52..56].copy_from_slice(&1667u32.to_le_bytes());
        b[56] = 4;
        b[60..64].copy_from_slice(&240u32.to_le_bytes());
        b[64..68].copy_from_slice(&4000u32.to_le_bytes());
        b[68..70].copy_from_slice(&600u16.to_le_bytes());
        b[70..74].fill(255);
        for (i, (age, joined, rate, avg)) in [
            (23000u16, false, 600u16, 1667u32),
            (22000, true, 630, 1587),
            (1000, false, 570, 1754),
            (0, true, 600, 1667),
        ]
        .into_iter()
        .enumerate()
        {
            let at = 80 + i * 10;
            b[at..at + 2].copy_from_slice(&age.to_le_bytes());
            b[at + 2..at + 4]
                .copy_from_slice(&(if joined { 0x8000 | 1000u16 } else { 1000 }).to_le_bytes());
            b[at + 4..at + 6].copy_from_slice(&rate.to_le_bytes());
            b[at + 6..at + 10].copy_from_slice(&avg.to_le_bytes());
        }
        gaming_snapshot::read_one(&mut &b[..], 0, || now)
            .unwrap()
            .1
            .unwrap()
    };
    island.set_live_gaming(Some(packet()), true);
    d.paint_layout(true);
    assert_eq!(d.curve.get().to, 0.);
    let c = d.compact_layout(d.logical(d.size.get().0)).core;
    let center = ((d.dip((c.t + c.b) / 2) as isize) << 16) | d.dip((c.l + c.r) / 2) as isize;
    unsafe {
        UpdateWindow(hwnd);
        SendMessageW(hwnd, 0x201, 1, center);
        SendMessageW(hwnd, 0x202, 0, center);
        UpdateWindow(hwnd);
    }
    assert_eq!(d.page.get(), Page::Pc);
    assert_eq!(d.game_chart_axis.get(), Some(false));
    assert_eq!(unsafe { GetForegroundWindow() }, fg);
    *d.pc_view.borrow_mut() = pc::View::Unavailable;
    let click = |target| unsafe {
        UpdateWindow(hwnd);
        SendMessageW(hwnd, 0x202, 0, d.test_point(target));
        UpdateWindow(hwnd);
    };
    for (name, width, axis, info) in [
        ("fps", 760, false, false),
        ("frametime", 760, true, false),
        ("fps-small", 360, false, false),
        ("method", 760, false, true),
    ] {
        island.set_live_gaming(Some(packet()), true);
        d.qa_width.set(Some(width));
        d.paint_layout(true);
        click(Target::GameChart(Some(axis)));
        if info {
            click(Target::GameChartDetails);
        }
        assert_eq!(d.game_chart_axis.get(), Some(axis));
        assert_eq!(d.game_chart_details.get(), info);
        assert!(d.private_pixel_surface());
        capture(&island, &out.join(format!("{name}.bmp")));
        assert_eq!(unsafe { GetForegroundWindow() }, fg);
    }
    // A withdrawn context must hide details and stop painting any game content.
    island.set_live_gaming(None, true);
    assert!(d.game_chart_axis.get().is_none() && !d.game_chart_details.get());
    capture(&island, &out.join("returned.bmp"));
    assert_eq!(unsafe { GetForegroundWindow() }, fg);

    // Real SetTimer return / active interval on this owned HWND. No game or
    // system settings touched; this classifies requested wakeups, not perf.
    d.no_motion.set(false);
    d.light_since.set(None);
    d.set_behavior(behavior::Behavior {
        magnet: 0,
        border: 1,
        ..Default::default()
    });
    d.paint_layout(true);
    d.sync_border();
    let ordinary = d.border_interval.get();
    assert!(matches!(ordinary, 40 | 80) && d.border_timer.get());
    d.game_chart_axis.set(Some(false));
    island.set_live_gaming(Some(packet()), true);
    assert_eq!(d.border_interval.get(), 100);
    assert!(d.border_timer.get() && d.border_cache.borrow().is_none());
    island.set_live_gaming(None, true);
    assert_eq!(d.border_interval.get(), ordinary);
    // Test the compact endpoint without a simulated transition clock. The
    // original pressure fixture separately records a genuinely timed morph.
    d.no_motion.set(true);
    island.toggle_pin();
    d.no_motion.set(false);
    d.paint_layout(true);
    d.sync_border();
    assert!(d.frame.get().unwrap().compact());
    assert_eq!(d.border_interval.get(), 40);
    island.set_live_gaming(Some(packet()), true);
    assert_eq!(d.border_interval.get(), 60);
    island.set_live_gaming(Some(snapshot(360, 1)), true);
    assert_eq!(d.border_interval.get(), 40); // urgent alert retains the ordinary cadence
    island.set_live_gaming(None, true);
    assert_eq!(d.border_interval.get(), 40);
    assert_eq!(unsafe { GetForegroundWindow() }, fg);
    std::fs::write(out.join("cadence.json"),format!(r#"{{"scope":"hosted synthetic owned HWND; requested RGB contour timer ms, not FPS or measured wake frequency","private_compact":60,"ordinary_compact":40,"alert_compact":40,"private_expanded_chart":100,"ordinary_expanded_restored":{ordinary},"morph_timer_unchanged":true}}"#)).unwrap();
    drop(island);
    assert_eq!(unsafe { IsWindow(hwnd as Raw) }, 0);
}

#[test]
#[ignore = "scoped V1.1 no-RTT fallback projection, own HWND and fixed geometry"]
fn v11_fallback() {
    v11_hosted("NX_GH11_FALLBACK");
    let path = std::path::PathBuf::from(std::env::var_os("RUNNER_TEMP").unwrap())
        .join("gaming-v11-fallback");
    std::fs::create_dir(&path).unwrap();
    let fg = unsafe { GetForegroundWindow() };
    let island = Island::open(false).unwrap();
    let d = &island.data;
    let hwnd = d.window.get();
    d.reference_clock.set(Some([2026, 12, 3, 30, 22, 48, 0, 0]));
    d.no_motion.set(true);
    d.media_enabled.set(false);
    d.system_reduced.set(false);
    d.set_behavior(behavior::Behavior {
        magnet: 0,
        border: 0,
        ..Default::default()
    });
    // This is the *resolved* v9 profile (FPS, GPU °C, GPU utilization), not an RTT reading.
    let mut baseline = None;
    for (name, fps, temp, busy) in [
        ("no-ping", 1840u16, 64u8, 78u8),
        ("large-fps", 65534, 66, 100),
        ("zero-board", 300, 0, 0),
    ] {
        let now = unsafe { super::super::GetTickCount64() };
        let mut bytes = [0u8; 96];
        bytes[..4].copy_from_slice(b"NXG1");
        bytes[4] = 9;
        bytes[5] = 1;
        bytes[8] = 56;
        bytes[10..12].copy_from_slice(&(1 | (5 << 3) | (6u16 << 6)).to_le_bytes());
        bytes[12..20].copy_from_slice(&now.to_le_bytes());
        bytes[20] = temp;
        bytes[21] = busy;
        let b = &mut bytes[40..];
        b[..4].copy_from_slice(b"NXG1");
        b[4] = 2;
        b[5] = 1;
        b[8] = 1;
        b[16..24].copy_from_slice(&now.to_le_bytes());
        b[24..28].copy_from_slice(&179u32.to_le_bytes());
        b[28..30].copy_from_slice(&fps.to_le_bytes());
        b[32..40].copy_from_slice(&now.to_le_bytes());
        b[48..52].fill(255);
        b[52..56].copy_from_slice(&((1_000_000.0 / f64::from(fps)).round() as u32).to_le_bytes());
        let snap = gaming_snapshot::read_one(&mut &bytes[..], 0, || now)
            .unwrap()
            .1
            .unwrap();
        island.set_live_gaming(Some(snap), true);
        d.paint_layout(true);
        assert!(d.private_pixel_surface() && d.curve.get().to == 0.);
        let dims = capture(&island, &path.join(format!("{name}.bmp")));
        assert_eq!(*baseline.get_or_insert(dims), dims);
        assert_eq!(unsafe { GetForegroundWindow() }, fg);
    }
    island.set_live_gaming(None, true);
    drop(island);
    assert_eq!(unsafe { IsWindow(hwnd as Raw) }, 0);
}

#[test]
#[ignore = "V1.1 disposable negotiated synthetic tile own-HWND only"]
fn v11_icon() {
    use super::super::super::gaming_icon;
    v11_hosted("NX_GH11_TILE");
    let dir =
        std::path::PathBuf::from(std::env::var_os("RUNNER_TEMP").unwrap()).join("gaming-v11-tile");
    std::fs::create_dir(&dir).unwrap();
    let mut previous = gaming_icon::SourceOrder::default();
    let fg = unsafe { GetForegroundWindow() };
    let island = Island::open(false).unwrap();
    let d = &island.data;
    let hwnd = d.window.get();
    d.reference_clock.set(Some([2026, 12, 3, 30, 22, 48, 0, 0]));
    d.no_motion.set(true);
    d.media_enabled.set(false);
    d.system_reduced.set(false);
    d.set_behavior(behavior::Behavior {
        magnet: 0,
        border: 0,
        ..Default::default()
    });
    d.paint_layout(true);
    island.enable_game_icon_session();
    let now = gaming_snapshot::now();
    assert!(island.icon_allowed(now));
    let mut data = vec![0u8; 24 + 32 + 1600];
    data[..8].copy_from_slice(b"NXG1\x0a\x01\x00\x00");
    data[8..10].copy_from_slice(&32u16.to_le_bytes());
    data[10..12].copy_from_slice(&1600u16.to_le_bytes());
    data[16..24].copy_from_slice(&now.to_le_bytes());
    data[24..32].copy_from_slice(b"NXG1\x01\x01\x00\x00");
    data[32] = 2;
    data[40..48].copy_from_slice(&now.to_le_bytes());
    data[48] = 10;
    data[52..54].copy_from_slice(&u16::MAX.to_le_bytes());
    // Bounded synthetic rune: opaque core and translucent edge; known coordinates and no external source.
    for y in 1..19i32 {
        for x in 1..19i32 {
            let n = (x - 10).abs() + (y - 10).abs();
            if n < 9 {
                let p = 56 + (y * 20 + x) as usize * 4;
                data[p..p + 4].copy_from_slice(if n < 6 {
                    &[186, 230, 30, 255]
                } else {
                    &[60, 90, 15, 110]
                });
            }
        }
    }
    let (_, packet) =
        gaming_icon::read(&mut &data[..], true, 0, &mut previous, gaming_snapshot::now).unwrap();
    island.apply_game_packet(packet.sample, None, true);
    let sz = capture(&island, &dir.join("brand.bmp"));
    island.apply_game_packet(packet.sample, packet.tile.clone(), true);
    assert_eq!(capture(&island, &dir.join("local-tile.bmp")), sz);
    let c = d.compact_layout(d.logical(d.size.get().0)).core;
    std::fs::write(
        dir.join("badge.bounds"),
        format!(
            "{} {} {} {}",
            d.dip(c.l + 12),
            d.dip((c.t + c.b) / 2 - 10),
            d.dip(c.l + 32),
            d.dip((c.t + c.b) / 2 + 10)
        ),
    )
    .unwrap();
    // Only simulate the WTS event for this window; no user session is actually locked.
    unsafe {
        SendMessageW(hwnd, 0x02b1, 7, 0);
    }
    assert!(d.game_tile.borrow().is_none() && !island.icon_allowed(gaming_snapshot::now()));
    assert_eq!(capture(&island, &dir.join("locked.bmp")), sz);
    assert_eq!(unsafe { GetForegroundWindow() }, fg);
    island.set_live_gaming(None, true);
    drop(island);
    assert_eq!(unsafe { IsWindow(hwnd) }, 0);
}
