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
    fn GdiFlush() -> i32;
}
#[link(name = "user32")]
unsafe extern "system" {
    fn SendMessageW(w: Raw, msg: u32, a: usize, b: isize) -> isize;
}

fn capture(island: &Island, dir: &Path, name: &str) {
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
    unsafe { SendMessageW(w, 0x318, dc as usize, 4) };
    unsafe { GdiFlush() };
    let pixels = unsafe { std::slice::from_raw_parts(bits.cast::<u8>(), bytes) }.to_vec();
    unsafe {
        SelectObject(dc, old);
        DeleteObject(bmp);
        DeleteDC(dc);
    }
    assert!(
        pixels
            .chunks_exact(4)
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
        ("GITHUB_REF", "refs/heads/design/liquid-reference-rc"),
        ("NEXORA_ISLAND_HOSTED_HWND", "1"),
    ] {
        assert_eq!(std::env::var(name).as_deref(), Ok(value));
    }
    let dir = std::path::PathBuf::from(std::env::var_os("RUNNER_TEMP").unwrap())
        .join("island-reference-bmp");
    std::fs::create_dir(&dir).expect("Fresh test-owned output directory");
    let island = Island::open(false).expect("Owned GDI Island");
    let d = &island.data;
    *d.power.borrow_mut() = "От сети · тестовый источник".into();
    d.no_motion.set(true);
    capture(&island, &dir, "086-compact.bmp");
    island.toggle_pin();
    capture(&island, &dir, "088-expanded.bmp");
    island.focus_menu().dispatch(FocusCommand::Five);
    assert!(matches!(island.focus(), Focus::Running(_)));
    capture(&island, &dir, "097-timer.bmp");
    island.focus_menu().dispatch(FocusCommand::Pause);
    assert!(matches!(island.focus(), Focus::Paused(_)));
    capture(&island, &dir, "097-paused.bmp");
    island.focus_menu().dispatch(FocusCommand::Cancel);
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
        state: "Пауза",
        actions: Action::Play.bit() | Action::Next.bit(),
        ..Snapshot::default()
    };
    d.paint_layout(true);
    capture(&island, &dir, "089-media.bmp");
    *d.media_view.borrow_mut() = Snapshot {
        state: "Источник недоступен",
        ..Snapshot::default()
    };
    capture(&island, &dir, "089-unavailable.bmp");
    d.media_enabled.set(false);
    assert!(d.media_client.borrow().is_none());
    drop(island);
    println!(
        "NEXORA_ISLAND_REFERENCE=PASS;frames=6;gdi=OWNED_WM_PRINTCLIENT;media=SYNTHETIC;audio=NOT_OPENED;desktop=NOT_CAPTURED"
    );
}
