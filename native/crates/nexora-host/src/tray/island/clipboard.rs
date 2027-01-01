//! Optional Win32 boundary. NOT wired to island window yet. Create/enable only
//! after explicit user consent with an exact allow-list in History. Never open
//! the clipboard on startup. Read on a dedicated disposable owned worker, not
//! a rendering/message UI thread: delayed-rendering GetClipboardData can block.
//! A caller must drop pending results after epoch/policy/window/suspend changes.
#![allow(dead_code)]
use crate::island_model::clipboard::{
    Capture, Formats, History, MAX_DIB_BYTES, MAX_UTF16, Reject, Source, Thumbnail,
};
use std::ffi::c_void;
use std::marker::PhantomData;
use std::ptr::{copy_nonoverlapping, null_mut};
use std::rc::Rc;
use std::time::Instant;
type Raw = *mut c_void;
#[cfg(any(test, nexora_clipboard_hosted_qa))]
pub(crate) fn qualified_hosted_fixture() -> bool {
    let is = |key: &str, value: &str| std::env::var(key).as_deref() == Ok(value);
    is("GITHUB_ACTIONS", "true")
        && is("RUNNER_ENVIRONMENT", "github-hosted")
        && is("RUNNER_OS", "Windows")
        && is("GITHUB_REPOSITORY", "Forz1k/NEXORA")
        && is("GITHUB_EVENT_NAME", "push")
        && is("NEXORA_ISOLATED_CLIPBOARD_QA", "1")
        && matches!(
            std::env::var("GITHUB_REF").as_deref(),
            Ok("refs/heads/feature/island-clipboard-foundation"
                | "refs/heads/feature/island-clipboard-ui-v1"
                | "refs/heads/feature/island-clipboard-copy-v1"
                | "refs/heads/integration/dynamic-island-2-p4-p5"
                | "refs/heads/integration/dynamic-island-2-p4-p5-toast-qa"
                | "refs/heads/design/island-3-1-2-clipboard-toast"
                | "refs/heads/design/island-3-1-2-living-glass"
                | "refs/heads/design/island-3-1-3-art-qa"
                | "refs/heads/design/island-3-1-4-premium-motion-living-glass"
                | "refs/heads/design/island-3-1-5-motion-composition-final-art"
                | "refs/heads/design/island-3-1-6-final-readiness"
                | "refs/heads/design/island-3-1-7-visual-perfection"
                | "refs/heads/design/island-3-1-8-visual-performance")
        )
        && std::env::var("GITHUB_SHA")
            .is_ok_and(|s| s.len() == 40 && s.bytes().all(|c| c.is_ascii_hexdigit()))
}

pub(crate) const WM_CLIPBOARDUPDATE: u32 = 0x031D;
const CF_UNICODETEXT: u32 = 13;
const CF_DIB: u32 = 8;
const MAX_GLOBAL: usize = (MAX_UTF16 + 2) * 2;
#[link(name = "user32")]
unsafe extern "system" {
    fn AddClipboardFormatListener(w: Raw) -> i32;
    fn RemoveClipboardFormatListener(w: Raw) -> i32;
    fn GetClipboardSequenceNumber() -> u32;
    fn OpenClipboard(w: Raw) -> i32;
    fn CloseClipboard() -> i32;
    fn GetClipboardOwner() -> Raw;
    fn GetForegroundWindow() -> Raw;
    fn GetWindowThreadProcessId(w: Raw, pid: *mut u32) -> u32;
    fn EnumClipboardFormats(prev: u32) -> u32;
    fn RegisterClipboardFormatW(s: *const u16) -> u32;
    fn GetClipboardData(fmt: u32) -> Raw;
    fn IsClipboardFormatAvailable(format: u32) -> i32;
    fn EmptyClipboard() -> i32;
    fn SetClipboardData(fmt: u32, data: Raw) -> Raw;
}
#[link(name = "kernel32")]
unsafe extern "system" {
    fn GlobalSize(h: Raw) -> usize;
    fn GlobalLock(h: Raw) -> Raw;
    fn GlobalUnlock(h: Raw) -> i32;
    fn GlobalAlloc(flags: u32, size: usize) -> Raw;
    fn GlobalFree(h: Raw) -> Raw;
    fn OpenProcess(access: u32, inherit: i32, pid: u32) -> Raw;
    fn QueryFullProcessImageNameW(h: Raw, flags: u32, path: *mut u16, size: *mut u32) -> i32;
    fn CloseHandle(h: Raw) -> i32;
    fn GetLastError() -> u32;
    fn SetLastError(code: u32);
}
fn wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain([0]).collect()
}
struct Open;
impl Open {
    fn try_open(w: Raw) -> Option<Self> {
        (unsafe { OpenClipboard(w) } != 0).then(|| Self)
    }
}
impl Drop for Open {
    fn drop(&mut self) {
        unsafe {
            CloseClipboard();
        }
    }
}
struct Proc(Raw);
impl Drop for Proc {
    fn drop(&mut self) {
        unsafe {
            CloseHandle(self.0);
        }
    }
}
struct Lock(Raw);
impl Drop for Lock {
    fn drop(&mut self) {
        unsafe {
            GlobalUnlock(self.0);
        }
    }
}
fn pid(w: Raw) -> Option<u32> {
    if w.is_null() {
        return None;
    }
    let mut pid = 0;
    (unsafe { GetWindowThreadProcessId(w, &mut pid) } != 0 && pid != 0).then_some(pid)
}
struct Attribution {
    window: Raw,
    pid: u32,
    _process: Proc,
    path: String,
}
impl Attribution {
    fn current() -> Option<Self> {
        let w = unsafe { GetClipboardOwner() };
        let pid_value = pid(w)?;
        if pid(unsafe { GetForegroundWindow() }) != Some(pid_value) {
            return None;
        }
        let h = unsafe { OpenProcess(0x1000, 0, pid_value) };
        if h.is_null() {
            return None;
        }
        let process = Proc(h);
        let mut path = [0u16; 1024];
        let mut len = path.len() as u32;
        if unsafe { QueryFullProcessImageNameW(h, 0, path.as_mut_ptr(), &mut len) } == 0
            || len == 0
            || len as usize >= path.len()
        {
            return None;
        }
        let result = Self {
            window: w,
            pid: pid_value,
            _process: process,
            path: String::from_utf16(&path[..len as usize]).ok()?,
        };
        result.unchanged().then_some(result)
    }
    fn unchanged(&self) -> bool {
        (unsafe { GetClipboardOwner() == self.window })
            && pid(self.window) == Some(self.pid)
            && pid(unsafe { GetForegroundWindow() }) == Some(self.pid)
    }
    fn source(&self) -> Source<'_> {
        Source {
            executable: &self.path,
            owner_foreground_match: self.unchanged(),
        }
    }
}
struct Privacy {
    exclude: u32,
    history: u32,
    cloud: u32,
}
impl Privacy {
    fn register() -> Option<Self> {
        let result = Self {
            exclude: unsafe {
                RegisterClipboardFormatW(
                    wide("ExcludeClipboardContentFromMonitorProcessing").as_ptr(),
                )
            },
            history: unsafe {
                RegisterClipboardFormatW(wide("CanIncludeInClipboardHistory").as_ptr())
            },
            cloud: unsafe { RegisterClipboardFormatW(wide("CanUploadToCloudClipboard").as_ptr()) },
        };
        (result.exclude != 0 && result.history != 0 && result.cloud != 0).then_some(result)
    }
    fn formats(&self) -> Formats {
        let mut prev = 0;
        let mut count = 0;
        let mut text = false;
        let mut text_family = false;
        let mut image = false;
        let mut palette = false;
        let mut unsupported = false;
        loop {
            // OpenClipboard RAII is held by caller; check native enumeration error.
            unsafe {
                SetLastError(0);
            }
            let f = unsafe { EnumClipboardFormats(prev) };
            if f == 0 {
                if unsafe { GetLastError() } != 0
                    || count == 0
                    || unsupported
                    || (text_family && (image || palette))
                {
                    return Formats::Unsupported;
                }
                return if image {
                    Formats::Image
                } else if text {
                    Formats::Plain
                } else {
                    Formats::Unsupported
                };
            }
            count += 1;
            if count > 32 || f == prev {
                return Formats::Unsupported;
            }
            // Conservative: reject presence even if producer sets explicit DWORD 1,
            // and every other registered/unknown format (password-manager markers,
            // RDP/clipboard broker/HTML and file/image data etc.) without reading it.
            if [self.exclude, self.history, self.cloud].contains(&f) {
                return Formats::Confidential;
            }
            match f {
                CF_UNICODETEXT => {
                    text = true;
                    text_family = true
                }
                1 | 7 | 16 => text_family = true,
                2 | 8 | 17 => image = true,
                9 => palette = true,
                _ => unsupported = true,
            }
            prev = f;
        }
    }
}
/// Strictly bounded HGLOBAL view, explicit terminator, well-formed UTF-16 only.
fn read_unicode() -> Option<String> {
    #[cfg(test)]
    qa::note_read();
    let h = unsafe { GetClipboardData(CF_UNICODETEXT) };
    if h.is_null() {
        return None;
    }
    let size = unsafe { GlobalSize(h) };
    if !(2..=MAX_GLOBAL).contains(&size) || !size.is_multiple_of(2) {
        return None;
    }
    let p = unsafe { GlobalLock(h) };
    if p.is_null() {
        return None;
    }
    let _lock = Lock(h);
    // Win32 owns the allocation; OpenClipboard and lock are both live.
    let units = unsafe { std::slice::from_raw_parts(p.cast::<u16>(), size / 2) };
    let end = units.iter().position(|u| *u == 0)?;
    if end == 0 || end > MAX_UTF16 {
        return None;
    }
    String::from_utf16(&units[..end]).ok()
}
/// Read one explicit event sequence in the owned clipboard worker. Never
/// invoked on the renderer; no listener registration, retry or polling here.
pub(crate) enum Candidate {
    Text {
        path: String,
        text: String,
    },
    Image {
        path: String,
        thumbnail: Option<Thumbnail>,
    },
}
/// One bounded raw view, no original image copied into child-managed buffers.
/// A missing/unsupported DIB gives a label-only toast after attribution checks.
fn read_thumbnail() -> Option<Thumbnail> {
    if unsafe { IsClipboardFormatAvailable(CF_DIB) } == 0 {
        return None;
    }
    #[cfg(test)]
    qa::note_read();
    let h = unsafe { GetClipboardData(CF_DIB) };
    if h.is_null() {
        return None;
    }
    let size = unsafe { GlobalSize(h) };
    if !(40..=MAX_DIB_BYTES).contains(&size) {
        return None;
    }
    let p = unsafe { GlobalLock(h) };
    if p.is_null() {
        return None;
    }
    let _lock = Lock(h);
    Thumbnail::from_dib(unsafe { std::slice::from_raw_parts(p.cast::<u8>(), size) })
}
pub(crate) fn capture_sequence(history: &History, seq: u32) -> Result<Candidate, Reject> {
    if !history.active() {
        return Err(Reject::Disabled);
    }
    if seq == 0 || unsafe { GetClipboardSequenceNumber() } != seq {
        return Err(Reject::Unsupported);
    }
    let Some(_guard) = Open::try_open(null_mut()) else {
        return Err(Reject::Unsupported);
    };
    if unsafe { GetClipboardSequenceNumber() } != seq {
        return Err(Reject::Unsupported);
    }
    #[cfg(test)]
    if !qa::test_owner_allowed() {
        return Err(Reject::Source);
    }
    let Some(source) = Attribution::current() else {
        return Err(Reject::Source);
    };
    if !history.accepts_source(&source.source()) {
        return Err(Reject::Source);
    }
    let privacy = Privacy::register().ok_or(Reject::Unsupported)?;
    match privacy.formats() {
        Formats::Confidential => Err(Reject::Private),
        Formats::Unsupported => Err(Reject::Unsupported),
        Formats::Plain => {
            let text = read_unicode().ok_or(Reject::Size)?;
            if unsafe { GetClipboardSequenceNumber() } != seq
                || !source.unchanged()
                || privacy.formats() != Formats::Plain
            {
                return Err(Reject::Source);
            }
            history.validate(&source.source(), Formats::Plain, &text)?;
            Ok(Candidate::Text {
                path: source.path.clone(),
                text,
            })
        }
        Formats::Image => {
            if !history.toast_mode().images() {
                return Err(Reject::Unsupported);
            }
            let thumbnail = read_thumbnail();
            if unsafe { GetClipboardSequenceNumber() } != seq
                || !source.unchanged()
                || privacy.formats() != Formats::Image
                || !history.accepts_source(&source.source())
            {
                return Err(Reject::Source);
            }
            Ok(Candidate::Image {
                path: source.path.clone(),
                thumbnail,
            })
        }
    }
}
/// HWND-bound, thread-affine listener; drop before DestroyWindow.
/// The type intentionally provides no public constructor other than explicit
/// start when core is opt-in. Merely registering doesn't read clipboard bytes.
pub(crate) struct Listener {
    window: Raw,
    sequence: u32,
    epoch: u64,
    privacy: Privacy,
    _thread: PhantomData<Rc<()>>,
}
impl Listener {
    /// SAFETY: caller owns live HWND on this thread; handler must not call
    /// potentially-blocking read directly on a rendering/UI thread.
    pub(crate) unsafe fn start(window: Raw, history: &History) -> Option<Self> {
        if window.is_null() || !history.active() {
            return None;
        }
        let privacy = Privacy::register()?;
        if unsafe { AddClipboardFormatListener(window) } == 0 {
            return None;
        }
        // Ignore pre-existing clipboard and notifications already queued at opt-in.
        let sequence = unsafe { GetClipboardSequenceNumber() };
        let listener = Self {
            window,
            sequence,
            epoch: history.epoch(),
            privacy,
            _thread: PhantomData,
        };
        (sequence != 0).then_some(listener)
    }
    /// Event handler for a dedicated worker. Busy clipboard is dropped, never
    /// retried by polling. No clipboard payload before source and marker checks.
    pub(crate) fn on_update(&mut self, history: &mut History, now: Instant) -> Capture {
        if !history.active() || self.epoch != history.epoch() {
            return Capture::Rejected(Reject::Disabled);
        }
        let seq = unsafe { GetClipboardSequenceNumber() };
        if seq == 0 || seq == self.sequence {
            return Capture::Rejected(Reject::Unsupported);
        }
        self.sequence = seq;
        let Some(_guard) = Open::try_open(self.window) else {
            return Capture::Rejected(Reject::Unsupported);
        };
        if unsafe { GetClipboardSequenceNumber() } != seq {
            return Capture::Rejected(Reject::Unsupported);
        }
        // Test harness may only ever read its own known synthetic owner.
        #[cfg(test)]
        if !qa::test_owner_allowed() {
            return Capture::Rejected(Reject::Source);
        }
        let Some(source) = Attribution::current() else {
            return Capture::Rejected(Reject::Source);
        };
        if !history.accepts_source(&source.source()) {
            return Capture::Rejected(Reject::Source);
        }
        match self.privacy.formats() {
            Formats::Confidential => return Capture::Rejected(Reject::Private),
            Formats::Unsupported | Formats::Image => return Capture::Rejected(Reject::Unsupported),
            Formats::Plain => {}
        }
        let Some(text) = read_unicode() else {
            return Capture::Rejected(Reject::Size);
        };
        // Delayed-rendering can change sequence; never store that uncertain sample.
        if unsafe { GetClipboardSequenceNumber() } != seq
            || !source.unchanged()
            || self.privacy.formats() != Formats::Plain
        {
            return Capture::Rejected(Reject::Source);
        }
        history.capture(source.source(), Formats::Plain, text, now)
    }
}
impl Drop for Listener {
    fn drop(&mut self) {
        unsafe {
            RemoveClipboardFormatListener(self.window);
        }
    }
}

struct OwnedGlobal(Raw);
impl OwnedGlobal {
    fn bytes(bytes: &[u8]) -> Option<Self> {
        let h = unsafe { GlobalAlloc(0x0002 | 0x0040, bytes.len()) }; // GMEM_MOVEABLE|ZEROINIT
        if h.is_null() {
            return None;
        }
        let result = Self(h);
        let p = unsafe { GlobalLock(h) };
        if p.is_null() {
            return None;
        }
        let _lock = Lock(h);
        unsafe {
            copy_nonoverlapping(bytes.as_ptr(), p.cast::<u8>(), bytes.len());
        }
        Some(result)
    }
    fn transfer(&mut self, fmt: u32) -> bool {
        #[cfg(test)]
        if qa::intercept_transfer(fmt) {
            return false;
        }
        if unsafe { SetClipboardData(fmt, self.0) }.is_null() {
            return false;
        }
        self.0 = null_mut();
        true // on success system owns HGLOBAL
    }
}
impl Drop for OwnedGlobal {
    fn drop(&mut self) {
        if !self.0.is_null() {
            unsafe {
                GlobalFree(self.0);
            }
        }
    }
}
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum CopyResult {
    Copied,
    Unavailable,
    ClipboardClearedAfterFailure,
    UnconfirmedAfterFailure,
}
/// Explicit user gesture only. Publish opt-outs *before* text, never text first.
/// Clipboard can be cleared in a mid-set failure; expose this fact to caller.
/// No automatic retry, paste, execution, link opening or forwarding.
pub(crate) unsafe fn copy_from_history(
    window: Raw,
    h: &mut History,
    id: u64,
    now: Instant,
) -> CopyResult {
    if window.is_null() {
        return CopyResult::Unavailable;
    }
    let Some(text) = h.text_for_explicit_copy(id, now) else {
        return CopyResult::Unavailable;
    };
    unsafe { copy_text(window, text) }
}
/// Private worker-only sink, called after exact protocol copy frame and
/// independently validated text; never by WndProc or arbitrary CLI.
unsafe fn copy_text(window: Raw, text: &str) -> CopyResult {
    if window.is_null() || !crate::island_model::clipboard::valid_explicit_copy_text(text) {
        return CopyResult::Unavailable;
    }
    let Some(privacy) = Privacy::register() else {
        return CopyResult::Unavailable;
    };
    let bytes: Vec<u8> = text
        .encode_utf16()
        .chain([0])
        .flat_map(u16::to_le_bytes)
        .collect();
    let (Some(mut ex), Some(mut hist), Some(mut cloud), Some(mut payload)) = (
        OwnedGlobal::bytes(&[1]),
        OwnedGlobal::bytes(&[0; 4]),
        OwnedGlobal::bytes(&[0; 4]),
        OwnedGlobal::bytes(&bytes),
    ) else {
        return CopyResult::Unavailable;
    };
    let Some(_guard) = Open::try_open(window) else {
        return CopyResult::Unavailable;
    };
    if unsafe { EmptyClipboard() } == 0 {
        return CopyResult::Unavailable;
    }
    if !ex.transfer(privacy.exclude)
        || !hist.transfer(privacy.history)
        || !cloud.transfer(privacy.cloud)
        || !payload.transfer(CF_UNICODETEXT)
    {
        // A second EmptyClipboard can itself fail. Do not claim the current
        // clipboard is empty unless that cleanup succeeded.
        #[cfg(test)]
        if qa::intercept_cleanup_empty() {
            return CopyResult::UnconfirmedAfterFailure;
        }
        return if unsafe { EmptyClipboard() } != 0 {
            CopyResult::ClipboardClearedAfterFailure
        } else {
            CopyResult::UnconfirmedAfterFailure
        };
    }
    CopyResult::Copied
}

/// Execute on the already authenticated, job-contained native worker's
/// own synchronous thread. The hidden owner exists only for this single copy;
/// destroy it before ACK so no persistent owner can block foreign clipboard
/// clients. A failed destruction is unconfirmed and must retire the child.
pub(crate) fn copy_owned_worker(text: &str) -> std::io::Result<CopyResult> {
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
    }
    if !crate::island_model::clipboard::valid_explicit_copy_text(text) {
        return Ok(CopyResult::Unavailable);
    }
    let w = unsafe {
        CreateWindowExW(
            0,
            wide("STATIC").as_ptr(),
            wide("NEXORA Clipboard Output").as_ptr(),
            0x80000000,
            0,
            0,
            1,
            1,
            null_mut(),
            null_mut(),
            null_mut(),
            null_mut(),
        )
    };
    if w.is_null() {
        return Ok(CopyResult::Unavailable);
    }
    let result = unsafe { copy_text(w, text) };
    if unsafe { DestroyWindow(w) } == 0 {
        return Err(std::io::Error::last_os_error());
    }
    Ok(result)
}
#[cfg(nexora_clipboard_hosted_qa)]
pub(super) fn qa_verify_worker_copy(expected: &str) -> Option<u32> {
    let _guard = Open::try_open(null_mut())?;
    let privacy = Privacy::register()?;
    let seq = unsafe { GetClipboardSequenceNumber() };
    // Synthetic fixture only: verify exact privacy marker presence before
    // examining the known test payload. Never run against owner clipboard.
    if privacy.formats() != Formats::Confidential {
        return None;
    }
    let flags = [privacy.exclude, privacy.history, privacy.cloud]
        .iter()
        .all(|fmt| unsafe { IsClipboardFormatAvailable(*fmt) } != 0);
    fn zero_dword(fmt: u32) -> bool {
        let h = unsafe { GetClipboardData(fmt) };
        if h.is_null() || unsafe { GlobalSize(h) } < 4 {
            return false;
        }
        let p = unsafe { GlobalLock(h) };
        if p.is_null() {
            return false;
        }
        let _lock = Lock(h);
        unsafe { std::ptr::read_unaligned(p.cast::<u32>()) == 0 }
    }
    if !flags
        || !zero_dword(privacy.history)
        || !zero_dword(privacy.cloud)
        || read_unicode().as_deref() != Some(expected)
        || unsafe { GetClipboardSequenceNumber() } != seq
    {
        return None;
    }
    Some(seq)
}
#[cfg(nexora_clipboard_hosted_qa)]
pub(super) fn qa_hold_clipboard<T>(window: Raw, call: impl FnOnce() -> T) -> Option<T> {
    let _guard = Open::try_open(window)?;
    Some(call())
}

#[cfg(test)]
#[path = "clipboard_qa.rs"]
mod qa;

#[cfg(nexora_clipboard_hosted_qa)]
pub(super) fn qa_publish(window: Raw, private: bool) -> Option<u32> {
    qa_publish_variant(window, private, false)
}
#[cfg(nexora_clipboard_hosted_qa)]
pub(super) fn qa_publish_variant(window: Raw, private: bool, second: bool) -> Option<u32> {
    if !qualified_hosted_fixture() {
        return None;
    }
    let _g = Open::try_open(window)?;
    if unsafe { EmptyClipboard() } == 0 || unsafe { GetClipboardOwner() } != window {
        return None;
    }
    if private {
        let privacy = Privacy::register()?;
        if !OwnedGlobal::bytes(&[0; 4])?.transfer(privacy.history) {
            return None;
        }
    }
    let bytes: Vec<u8> = (if second {
        "NEXORA synthetic second fixture words"
    } else {
        "NEXORA synthetic clipboard fixture words"
    })
    .encode_utf16()
    .chain([0])
    .flat_map(u16::to_le_bytes)
    .collect();
    if !OwnedGlobal::bytes(&bytes)?.transfer(CF_UNICODETEXT) {
        return None;
    }
    drop(_g);
    Some(unsafe { GetClipboardSequenceNumber() })
}
#[cfg(nexora_clipboard_hosted_qa)]
pub(super) fn qa_clear(window: Raw) {
    if let Some(_g) = Open::try_open(window)
        && unsafe { GetClipboardOwner() } == window
    {
        unsafe {
            EmptyClipboard();
        }
    }
}

/// Exact hosted fixture producer. All payloads authored here; never read or
/// substitute clipboard data from another process.
#[cfg(nexora_clipboard_hosted_qa)]
pub(super) fn qa_publish_toast(window: Raw, variant: u8) -> bool {
    if !qualified_hosted_fixture() || pid(window) != Some(std::process::id()) {
        return false;
    }
    let Some(_g) = Open::try_open(window) else {
        return false;
    };
    if unsafe { EmptyClipboard() } == 0 || unsafe { GetClipboardOwner() } != window {
        return false;
    }
    if variant < 3 {
        let text=match variant{0=>"Готово, NEXORA!".to_owned(),
            1=>"A long synthetic clipboard sentence with many short words visible on one bounded line ".repeat(12),
            _=>"Пример e\u{301} 😀 中文\nда".to_owned()};
        let bytes: Vec<u8> = text
            .encode_utf16()
            .chain([0])
            .flat_map(u16::to_le_bytes)
            .collect();
        return OwnedGlobal::bytes(&bytes).is_some_and(|mut m| m.transfer(CF_UNICODETEXT));
    }
    if variant == 5 {
        let Some(privacy) = Privacy::register() else {
            return false;
        };
        if !OwnedGlobal::bytes(&[0; 4]).is_some_and(|mut m| m.transfer(privacy.history)) {
            return false;
        }
    }
    if variant == 6 {
        let unknown =
            unsafe { RegisterClipboardFormatW(wide("NEXORA_TEST_UNKNOWN_IMAGE").as_ptr()) };
        if unknown == 0 || !OwnedGlobal::bytes(&[1, 2, 3]).is_some_and(|mut m| m.transfer(unknown))
        {
            return false;
        }
    }
    let mut dib = vec![0u8; 40 + 64 * 48 * 3];
    for (i, n) in [(0, 40u32), (4, 64), (8, 48), (20, 64 * 48 * 3)] {
        dib[i..i + 4].copy_from_slice(&n.to_le_bytes())
    }
    dib[12..14].copy_from_slice(&1u16.to_le_bytes());
    dib[14..16].copy_from_slice(&24u16.to_le_bytes());
    for y in 0..48 {
        for x in 0..64 {
            let i = 40 + (y * 64 + x) * 3;
            dib[i..i + 3].copy_from_slice(if (x / 16 + y / 12) % 2 == 0 {
                &[0x50, 0xd8, 0x68]
            } else {
                &[0xdc, 0x54, 0xed]
            });
        }
    }
    if variant == 4 {
        dib[16..20].copy_from_slice(&1u32.to_le_bytes());
    } // unsupported compression, label only
    OwnedGlobal::bytes(&dib).is_some_and(|mut m| m.transfer(CF_DIB))
}
