//! Explicit hosted synthetic fixture; ignored by ordinary tests. Never inspect
//! clipboard contents unless owned by the fixture HWND inside OpenClipboard.
use super::*;
use crate::island_model::clipboard::{Kind, Reject};
use std::cell::{Cell, RefCell};
use std::sync::mpsc;
use std::thread;
use std::time::Duration;

thread_local! {
    static EXPECTED_OWNER:Cell<Raw>=const{Cell::new(null_mut())};
    static READS:Cell<u32>=const{Cell::new(0)};
    static TRANSFERS:RefCell<Vec<u32>>=const{RefCell::new(Vec::new())};
    static FAIL_FORMAT:Cell<Option<u32>>=const{Cell::new(None)};
    static FAIL_CLEANUP:Cell<bool>=const{Cell::new(false)};
}
pub(super) fn test_owner_allowed() -> bool {
    EXPECTED_OWNER.with(|w| !w.get().is_null() && unsafe { GetClipboardOwner() } == w.get())
}
pub(super) fn note_read() {
    assert!(test_owner_allowed());
    READS.with(|v| v.set(v.get() + 1));
}
pub(super) fn intercept_transfer(format: u32) -> bool {
    TRANSFERS.with(|v| v.borrow_mut().push(format));
    FAIL_FORMAT.with(|v| v.get() == Some(format))
}
pub(super) fn intercept_cleanup_empty() -> bool {
    FAIL_CLEANUP.with(Cell::get)
}
fn reads() -> u32 {
    READS.with(Cell::get)
}
fn transfers() -> Vec<u32> {
    TRANSFERS.with(|v| v.borrow().clone())
}
fn reset_transfers() {
    TRANSFERS.with(|v| v.borrow_mut().clear())
}
#[repr(C)]
struct Point {
    x: i32,
    y: i32,
}
#[repr(C)]
struct Msg {
    window: Raw,
    message: u32,
    w: usize,
    l: isize,
    time: u32,
    pt: Point,
    private: u32,
}
#[link(name = "user32")]
unsafe extern "system" {
    fn CreateWindowExW(
        ex: u32,
        class: *const u16,
        title: *const u16,
        style: u32,
        x: i32,
        y: i32,
        w: i32,
        h: i32,
        parent: Raw,
        menu: Raw,
        instance: Raw,
        param: Raw,
    ) -> Raw;
    fn DestroyWindow(w: Raw) -> i32;
    fn ShowWindow(w: Raw, cmd: i32) -> i32;
    fn SetForegroundWindow(w: Raw) -> i32;
    fn PeekMessageW(msg: *mut Msg, w: Raw, min: u32, max: u32, remove: u32) -> i32;
}
struct Fixture(Raw);
impl Fixture {
    fn own() -> Option<Self> {
        let raw = unsafe {
            CreateWindowExW(
                0,
                wide("STATIC").as_ptr(),
                wide("NEXORA owned synthetic Clipboard QA").as_ptr(),
                0x00cf0000,
                80,
                80,
                300,
                150,
                null_mut(),
                null_mut(),
                null_mut(),
                null_mut(),
            )
        };
        if raw.is_null() {
            return None;
        }
        unsafe {
            ShowWindow(raw, 5);
            SetForegroundWindow(raw);
        }
        Some(Self(raw))
    }
    fn now_foreground(&self) -> bool {
        pid(unsafe { GetForegroundWindow() }) == pid(self.0)
    }
    fn put(&self, text: &[u16], marker: Option<(u32, &[u8])>) {
        let end = Instant::now() + Duration::from_secs(3);
        let _o = loop {
            if let Some(o) = Open::try_open(self.0) {
                break o;
            }
            assert!(Instant::now() < end, "synthetic fixture clipboard busy");
            thread::sleep(Duration::from_millis(10));
        };
        assert_ne!(unsafe { EmptyClipboard() }, 0);
        assert!(test_owner_allowed());
        let raw = text
            .iter()
            .flat_map(|u| u.to_le_bytes())
            .collect::<Vec<_>>();
        if let Some((format, bytes)) = marker {
            assert!(OwnedGlobal::bytes(bytes).unwrap().transfer(format));
        }
        assert!(OwnedGlobal::bytes(&raw).unwrap().transfer(CF_UNICODETEXT));
    }
    fn put_text(&self, text: &str, marker: Option<(u32, &[u8])>) {
        self.put(&wide(text), marker)
    }
    fn next_update(&self, timeout: Duration) -> bool {
        let until = Instant::now() + timeout;
        loop {
            let mut m = std::mem::MaybeUninit::<Msg>::zeroed();
            if unsafe {
                PeekMessageW(
                    m.as_mut_ptr(),
                    self.0,
                    WM_CLIPBOARDUPDATE,
                    WM_CLIPBOARDUPDATE,
                    1,
                )
            } != 0
            {
                let m = unsafe { m.assume_init() };
                assert_eq!(m.window, self.0);
                assert_eq!(m.message, WM_CLIPBOARDUPDATE);
                return true;
            }
            if Instant::now() >= until {
                return false;
            }
            thread::sleep(Duration::from_millis(10));
        }
    }
    fn drain(&self) {
        for _ in 0..128 {
            if !self.next_update(Duration::ZERO) {
                return;
            }
        }
        panic!("excess fixture updates")
    }
    fn can_attribute(&self, history: &History) -> bool {
        let Some(_o) = Open::try_open(self.0) else {
            return false;
        };
        assert!(test_owner_allowed());
        Attribution::current().is_some_and(|a| history.accepts_source(&a.source()))
    }
    fn observe_formats(&self, privacy: &Privacy) -> Formats {
        let _o = Open::try_open(self.0).expect("own clipboard available");
        assert!(test_owner_allowed());
        privacy.formats()
    }
}
impl Drop for Fixture {
    fn drop(&mut self) {
        // Only clear our own synthetic data if ownership is unchanged under lock.
        if let Some(_o) = Open::try_open(self.0)
            && unsafe { GetClipboardOwner() } == self.0
        {
            unsafe {
                EmptyClipboard();
            }
        }
        EXPECTED_OWNER.with(|w| w.set(null_mut()));
        unsafe {
            DestroyWindow(self.0);
        }
    }
}
fn process_path(window: Raw) -> String {
    let h = unsafe { OpenProcess(0x1000, 0, pid(window).unwrap()) };
    assert!(!h.is_null());
    let _h = Proc(h);
    let mut p = [0u16; 1024];
    let mut n = p.len() as u32;
    assert_ne!(
        unsafe { QueryFullProcessImageNameW(h, 0, p.as_mut_ptr(), &mut n) },
        0
    );
    String::from_utf16(&p[..n as usize]).unwrap()
}
fn added(c: Capture) -> u64 {
    if let Capture::Added(id) = c {
        id
    } else {
        panic!("expected new retained row, got {c:?}")
    }
}
fn note(label: &str) {
    println!("CLIPBOARD_SYNTHETIC_PASS {label}")
}
fn owned_marker_dword(format: u32) -> u32 {
    assert!(test_owner_allowed());
    let h = unsafe { GetClipboardData(format) };
    assert!(!h.is_null());
    assert!(unsafe { GlobalSize(h) } >= 4);
    let p = unsafe { GlobalLock(h) };
    assert!(!p.is_null());
    let _guard = Lock(h);
    // Only four bytes of our known synthetic privacy marker.
    u32::from_le_bytes(unsafe { std::ptr::read_unaligned(p.cast::<[u8; 4]>()) })
}
#[test]
#[ignore = "only run explicitly in isolated GitHub-hosted Windows runner"]
fn isolated_hosted_owned_hwnd() {
    assert!(super::qualified_hosted_fixture());
    let Some(fix) = Fixture::own() else {
        println!("CLIPBOARD_SYNTHETIC_NOT_RUN owned HWND unavailable");
        return;
    };
    EXPECTED_OWNER.with(|w| w.set(fix.0));
    let path = process_path(fix.0);
    let mut model = History::default();
    let n = Instant::now();
    let privacy = Privacy::register().unwrap();
    // Write only our own synthetic fixture (no initial clipboard inspection).
    fix.put_text("Before consent synthetic fixture", None);
    assert!(unsafe { Listener::start(fix.0, &model) }.is_none());
    assert_eq!(reads(), 0);
    assert!(!fix.next_update(Duration::from_millis(120)));
    note("disabled_no_listener_no_read");
    if !model.opt_in(vec![path.clone()], vec![], 4, Duration::from_secs(30)) {
        println!("CLIPBOARD_SYNTHETIC_NOT_RUN fixture path declined");
        return;
    }
    let Some(mut listener) = (unsafe { Listener::start(fix.0, &model) }) else {
        println!("CLIPBOARD_SYNTHETIC_NOT_RUN listener registration unavailable");
        return;
    };
    assert_eq!(reads(), 0);
    assert_eq!(
        listener.on_update(&mut model, n),
        Capture::Rejected(Reject::Unsupported)
    );
    note("initial_sequence_no_backfill");
    fix.drain();
    fix.put_text("A harmless synthetic sentence", None);
    assert!(fix.next_update(Duration::from_secs(2)));
    fix.drain();
    note("actual_wm_clipboardupdate");
    assert_eq!(fix.observe_formats(&privacy), Formats::Plain);
    note("plain_format");
    // Native capture only after verified foreground; otherwise exercise
    // protected metadata/explicit-copy in own fixture but mark capture NOT_RUN.
    let foreground = fix.now_foreground();
    let mut first = None;
    if foreground {
        let c = listener.on_update(&mut model, n);
        if c == Capture::Rejected(Reject::Source) {
            println!("CLIPBOARD_SYNTHETIC_NOT_RUN same-owner/foreground source not stable");
        } else {
            let id = added(c);
            first = Some(id);
            assert_eq!(reads(), 1);
            note("plain_capture_verified_owner");
            fix.put_text("A harmless synthetic sentence", None);
            assert!(fix.next_update(Duration::from_secs(2)));
            fix.drain();
            assert_eq!(listener.on_update(&mut model, n), Capture::Duplicate(id));
            assert_eq!(model.find("SYNTHETIC", Some(Kind::Text), n).len(), 1);
            note("actual_dedup_search");
            // Invalid surrogate and oversize HGLOBAL: model should stay unchanged.
            for payload in [vec![0xd800, 0], vec![u16::from(b'a'); MAX_UTF16 + 8]] {
                fix.put(&payload, None);
                assert!(fix.next_update(Duration::from_secs(2)));
                fix.drain();
                assert_eq!(
                    listener.on_update(&mut model, n),
                    Capture::Rejected(Reject::Size)
                );
                assert_eq!(model.find("", None, n).len(), 1);
            }
            note("actual_malformed_and_size_rejected");
        }
    } else {
        println!("CLIPBOARD_SYNTHETIC_NOT_RUN foreground attribution unavailable");
    }
    let sensitive = [
        (privacy.exclude, &[1u8][..]),
        (privacy.history, &[0u8; 4][..]),
        (privacy.cloud, &[1u8; 4][..]),
        (privacy.history, &[1u8][..]),
    ];
    let mut marker_exact = true;
    for (marker, value) in sensitive {
        fix.put_text("Synthetic marked text", Some((marker, value)));
        assert!(fix.next_update(Duration::from_secs(2)));
        fix.drain();
        assert_eq!(fix.observe_formats(&privacy), Formats::Confidential);
        let attributed = fix.can_attribute(&model);
        let before = reads();
        let got = listener.on_update(&mut model, n);
        if attributed {
            assert_eq!(got, Capture::Rejected(Reject::Private));
        } else {
            marker_exact = false;
            assert!(matches!(
                got,
                Capture::Rejected(Reject::Private | Reject::Source)
            ));
        }

        assert_eq!(reads(), before);
    }
    note("privacy_marker_before_read");
    if marker_exact {
        note("explicit_privacy_marker_classification")
    } else {
        println!(
            "CLIPBOARD_SYNTHETIC_NOT_RUN marker classification: source attribution unavailable"
        );
    }
    let custom =
        unsafe { RegisterClipboardFormatW(wide("NEXORA.Synthetic.Private.Unknown.1").as_ptr()) };
    assert_ne!(custom, 0);
    fix.put_text("Unknown-format synthetic text", Some((custom, &[0])));
    assert!(fix.next_update(Duration::from_secs(2)));
    fix.drain();
    assert_eq!(fix.observe_formats(&privacy), Formats::Unsupported);
    let attributed = fix.can_attribute(&model);
    let before = reads();
    let got = listener.on_update(&mut model, n);
    if attributed {
        assert_eq!(got, Capture::Rejected(Reject::Unsupported));
        note("explicit_unknown_format_classification");
    } else {
        assert!(matches!(
            got,
            Capture::Rejected(Reject::Unsupported | Reject::Source)
        ));
        println!(
            "CLIPBOARD_SYNTHETIC_NOT_RUN unknown classification: source attribution unavailable"
        );
    }
    assert_eq!(reads(), before);
    note("unknown_format_before_read");

    // Explicitly excluded own executable must reject before payload access.
    drop(listener);
    fix.drain();
    assert!(model.opt_in(
        vec![path.clone()],
        vec![path.clone()],
        4,
        Duration::from_secs(30)
    ));
    let mut listener = unsafe { Listener::start(fix.0, &model) }.unwrap();
    let before = reads();
    fix.put_text("Excluded app synthetic fixture", None);
    assert!(fix.next_update(Duration::from_secs(2)));
    fix.drain();
    assert_eq!(
        listener.on_update(&mut model, n),
        Capture::Rejected(Reject::Source)
    );
    assert_eq!(reads(), before);
    assert!(model.find("", None, n).is_empty());
    note("excluded_source_before_read");
    drop(listener);
    fix.drain();
    assert!(model.opt_in(vec![path.clone()], vec![], 4, Duration::from_secs(30)));
    let mut listener = unsafe { Listener::start(fix.0, &model) }.unwrap();

    // Independent owned process thread holds clipboard open, without reads
    // or edits. The update must drop rather than block/retry; afterwards the
    // other thread can still close its own lock.
    fix.put_text("Busy synthetic fixture", None);
    assert!(fix.next_update(Duration::from_secs(2)));
    fix.drain();
    let (ready_tx, ready_rx) = mpsc::sync_channel(1);
    let (release_tx, release_rx) = mpsc::sync_channel(1);
    let t = thread::spawn(move || {
        let guard = Open::try_open(null_mut());
        let ok = guard.is_some();
        ready_tx.send(ok).unwrap();
        let _ = release_rx.recv_timeout(Duration::from_secs(4));
        drop(guard);
    });
    let held = ready_rx
        .recv_timeout(Duration::from_secs(2))
        .unwrap_or(false);
    if held {
        let before = reads();
        assert_eq!(
            listener.on_update(&mut model, n),
            Capture::Rejected(Reject::Unsupported)
        );
        assert_eq!(reads(), before);
        note("contention_no_read");
    } else {
        println!("CLIPBOARD_SYNTHETIC_NOT_RUN contention lock unavailable");
    }
    let _ = release_tx.send(());
    t.join().unwrap();

    let before = reads();
    fix.put_text("Queued old epoch synthetic fixture", None);
    assert!(fix.next_update(Duration::from_secs(2)));
    model.pause(true);
    model.pause(false);
    assert_eq!(
        listener.on_update(&mut model, n),
        Capture::Rejected(Reject::Disabled)
    );
    assert_eq!(reads(), before);
    assert!(model.find("", None, n).is_empty());
    note("revoke_queued_epoch");
    drop(listener);
    fix.drain();
    fix.put_text("Pause no backfill synthetic fixture", None);
    assert!(!fix.next_update(Duration::from_millis(200)));
    note("listener_removed");
    let mut listener = unsafe { Listener::start(fix.0, &model) }.unwrap();
    assert_eq!(
        listener.on_update(&mut model, n),
        Capture::Rejected(Reject::Unsupported)
    );
    assert_eq!(reads(), before);
    note("resume_no_backfill");
    let id = added(model.capture(
        Source {
            executable: &path,
            owner_foreground_match: true,
        },
        Formats::Plain,
        "Explicit synthetic copy".into(),
        n,
    ));
    assert!(model.pin(id, true, n));
    reset_transfers();
    let result = unsafe { copy_from_history(fix.0, &mut model, id, n) };
    assert_eq!(result, CopyResult::Copied);
    assert_eq!(
        transfers(),
        vec![
            privacy.exclude,
            privacy.history,
            privacy.cloud,
            CF_UNICODETEXT
        ]
    );
    assert_eq!(fix.observe_formats(&privacy), Formats::Confidential);
    {
        let _o = Open::try_open(fix.0).unwrap();
        assert!(test_owner_allowed());
        assert_eq!(read_unicode().as_deref(), Some("Explicit synthetic copy"));
        assert_eq!(owned_marker_dword(privacy.history), 0);
        assert_eq!(owned_marker_dword(privacy.cloud), 0);
    }
    note("explicit_copy_optout_first");
    assert!(fix.next_update(Duration::from_secs(2)));
    fix.drain();
    let attributed = fix.can_attribute(&model);
    let before = reads();
    let got = listener.on_update(&mut model, n);
    if attributed {
        assert_eq!(got, Capture::Rejected(Reject::Private));
        note("explicit_recopy_marker_classification");
    } else {
        assert!(matches!(
            got,
            Capture::Rejected(Reject::Private | Reject::Source)
        ));
        println!(
            "CLIPBOARD_SYNTHETIC_NOT_RUN recopy marker classification: source attribution unavailable"
        );
    }
    assert_eq!(reads(), before);
    note("no_own_recopy_retention");
    // Test fault injection asserts order and no text transfer when a marker fails.
    reset_transfers();
    FAIL_FORMAT.with(|v| v.set(Some(privacy.cloud)));
    assert_eq!(
        unsafe { copy_from_history(fix.0, &mut model, id, n) },
        CopyResult::ClipboardClearedAfterFailure
    );
    FAIL_FORMAT.with(|v| v.set(None));
    assert_eq!(
        transfers(),
        vec![privacy.exclude, privacy.history, privacy.cloud]
    );
    {
        let _o = Open::try_open(fix.0).unwrap();
        assert!(test_owner_allowed());
        assert_eq!(unsafe { EnumClipboardFormats(0) }, 0);
    }
    note("injected_marker_failure_no_payload");
    reset_transfers();
    FAIL_FORMAT.with(|v| v.set(Some(CF_UNICODETEXT)));
    assert_eq!(
        unsafe { copy_from_history(fix.0, &mut model, id, n) },
        CopyResult::ClipboardClearedAfterFailure
    );
    FAIL_FORMAT.with(|v| v.set(None));
    assert_eq!(
        transfers(),
        vec![
            privacy.exclude,
            privacy.history,
            privacy.cloud,
            CF_UNICODETEXT
        ]
    );
    {
        let _o = Open::try_open(fix.0).unwrap();
        assert!(test_owner_allowed());
        assert_eq!(unsafe { EnumClipboardFormats(0) }, 0);
    }
    note("injected_text_transfer_failure_cleared");
    reset_transfers();
    FAIL_FORMAT.with(|v| v.set(Some(CF_UNICODETEXT)));
    FAIL_CLEANUP.with(|v| v.set(true));
    assert_eq!(
        unsafe { copy_from_history(fix.0, &mut model, id, n) },
        CopyResult::UnconfirmedAfterFailure
    );
    FAIL_FORMAT.with(|v| v.set(None));
    FAIL_CLEANUP.with(|v| v.set(false));
    assert_eq!(
        transfers(),
        vec![
            privacy.exclude,
            privacy.history,
            privacy.cloud,
            CF_UNICODETEXT
        ]
    );
    // Only fixture markers remain: no text transfer succeeded. The cleanup
    // was simulated unavailable; explicitly clear owned fixture after test.
    {
        let _o = Open::try_open(fix.0).unwrap();
        assert!(test_owner_allowed());
        assert_eq!(privacy.formats(), Formats::Confidential);
        let mut f = unsafe { EnumClipboardFormats(0) };
        while f != 0 {
            assert_ne!(f, CF_UNICODETEXT);
            f = unsafe { EnumClipboardFormats(f) };
        }
        assert_ne!(unsafe { EmptyClipboard() }, 0);
        assert_eq!(unsafe { EnumClipboardFormats(0) }, 0);
    }
    note("injected_cleanup_failure_unconfirmed_no_retry");

    assert!(
        model
            .text_for_explicit_copy(id, n + Duration::from_secs(30))
            .is_none()
    );
    assert_eq!(
        unsafe { copy_from_history(fix.0, &mut model, id, n + Duration::from_secs(30)) },
        CopyResult::Unavailable
    );
    note("pinned_ttl_explicit_copy_rejected");
    if first.is_none() {
        println!("CLIPBOARD_SYNTHETIC_NOT_RUN native capture/dedup exact source gate");
    }
    drop(listener);
}
