//! Only explicit user action launches one separate local file chooser. No media lookup.
use super::Raw;
use crate::island_media_center::{Format, Lyrics, TrackKey};
use std::{
    ffi::{OsString, c_void},
    os::windows::ffi::OsStringExt,
    path::PathBuf,
    ptr::null_mut,
    sync::{
        Arc,
        atomic::{AtomicBool, Ordering},
        mpsc::{self, Receiver},
    },
};
static ACTIVE: AtomicBool = AtomicBool::new(false);
#[repr(C)]
struct OpenFileName {
    size: u32,
    owner: Raw,
    instance: Raw,
    filter: *const u16,
    custom: *mut u16,
    custom_max: u32,
    filter_index: u32,
    file: *mut u16,
    max_file: u32,
    file_title: *mut u16,
    max_title: u32,
    initial: *const u16,
    title: *const u16,
    flags: u32,
    file_offset: u16,
    file_extension: u16,
    default_ext: *const u16,
    custom_data: isize,
    hook: *const c_void,
    template: *const u16,
    reserved: *mut c_void,
    reserved2: u32,
    flags_ex: u32,
}
#[cfg(target_pointer_width = "64")]
const _: () = assert!(std::mem::size_of::<OpenFileName>() == 152);
#[link(name = "comdlg32")]
unsafe extern "system" {
    fn GetOpenFileNameW(open: *mut OpenFileName) -> i32;
}
#[link(name = "ole32")]
unsafe extern "system" {
    fn CoInitializeEx(reserved: Raw, flags: u32) -> i32;
    fn CoUninitialize();
}
pub(super) struct Pending {
    pub key: TrackKey,
    pub receiver: Receiver<Option<Lyrics>>,
    cancel: Arc<AtomicBool>,
}
impl Drop for Pending {
    fn drop(&mut self) {
        self.cancel.store(true, Ordering::Release)
    }
}
pub(super) fn open(key: TrackKey) -> Option<Pending> {
    if ACTIVE
        .compare_exchange(false, true, Ordering::AcqRel, Ordering::Relaxed)
        .is_err()
    {
        return None;
    }
    let (tx, receiver) = mpsc::sync_channel(1);
    let cancel = Arc::new(AtomicBool::new(false));
    let c = cancel.clone();
    if std::thread::Builder::new()
        .name("NexoraLocalLyricPicker".into())
        .spawn(move || {
            struct Done;
            impl Drop for Done {
                fn drop(&mut self) {
                    ACTIVE.store(false, Ordering::Release)
                }
            }
            let _done = Done;
            let result = pick(&c);
            let _ = tx.try_send(result);
        })
        .is_err()
    {
        ACTIVE.store(false, Ordering::Release);
        return None;
    }
    Some(Pending {
        key,
        receiver,
        cancel,
    })
}
fn pick(cancel: &AtomicBool) -> Option<Lyrics> {
    if unsafe { CoInitializeEx(null_mut(), 2) } < 0 {
        return None;
    }
    struct Apartment;
    impl Drop for Apartment {
        fn drop(&mut self) {
            unsafe { CoUninitialize() }
        }
    }
    let _apartment = Apartment;
    let mut buffer = vec![0u16; 4097];
    let filter = "Текст (*.txt;*.lrc)\0*.txt;*.lrc\0\0"
        .encode_utf16()
        .collect::<Vec<_>>();
    let title = "NEXORA — выбрать локальный текст песни\0"
        .encode_utf16()
        .collect::<Vec<_>>();
    let mut ofn: OpenFileName = unsafe { std::mem::zeroed() };
    ofn.size = std::mem::size_of::<OpenFileName>() as u32;
    ofn.filter = filter.as_ptr();
    ofn.filter_index = 1;
    ofn.file = buffer.as_mut_ptr();
    ofn.max_file = buffer.len() as u32;
    ofn.title = title.as_ptr();
    // Standalone worker modal window, never disable or block the Island thread.
    // No automatic recent-list update, link dereference, working-directory change.
    ofn.flags = 0x0008
        | 0x0004
        | 0x0800
        | 0x1000
        | 0x0200_0000
        | 0x0010_0000
        | 0x0002_0000
        | 0x0008_0000
        | 0x0080_0000;
    if cancel.load(Ordering::Acquire)
        || unsafe { GetOpenFileNameW(&mut ofn) } == 0
        || cancel.load(Ordering::Acquire)
    {
        return None;
    }
    let n = buffer.iter().position(|&u| u == 0)?;
    let path = PathBuf::from(OsString::from_wide(&buffer[..n]));
    load_path(&path, cancel)
}
fn load_path(path: &std::path::Path, cancel: &AtomicBool) -> Option<Lyrics> {
    let ext = path.extension()?.to_str()?;
    let fmt = if ext.eq_ignore_ascii_case("lrc") {
        Format::Lrc
    } else if ext.eq_ignore_ascii_case("txt") {
        Format::Plain
    } else {
        return None;
    };
    let bytes = nexora_cleanup::read_selected_local_lyrics(path, cancel).ok()?;
    if cancel.load(Ordering::Acquire) {
        return None;
    }
    Lyrics::parse(&bytes, fmt).ok()
}

#[cfg(test)]
pub(super) fn own_fixture(key: TrackKey, path: &std::path::Path) -> Option<Pending> {
    assert_eq!(
        std::env::var("RUNNER_ENVIRONMENT").as_deref(),
        Ok("github-hosted")
    );
    // Additional private artwork regression branch: accept only this process's exact
    // synthetic fixture in the hosted runner temp directory, never a user-picked file.
    let art_opted_in = matches!(
        std::env::var("GITHUB_REF").as_deref(),
        Ok("refs/heads/design/island-31-media-art"
            | "refs/heads/design/island-3-1-liquid-motion"
            | "refs/heads/design/island-3-1-1-physical-polish"
            | "refs/heads/design/island-3-1-2-living-glass"
            | "refs/heads/design/island-3-1-3-art-qa"
            | "refs/heads/design/island-3-1-4-premium-motion-living-glass"
            | "refs/heads/design/island-3-1-5-motion-composition-final-art"
            | "refs/heads/design/island-3-1-6-final-readiness"
            | "refs/heads/design/island-3-1-7-visual-perfection"
            | "refs/heads/design/island-3-1-8-visual-performance")
    ) && std::env::var("NEXORA_ISLAND_ART_QA").as_deref() == Ok("1");
    // The full integration gate uses only the existing current-process create_new
    // fixture. It does not enable private artwork QA or broaden a product file picker.
    let integration_opted_in = std::env::var("GITHUB_ACTIONS").as_deref() == Ok("true")
        && matches!(
            std::env::var("GITHUB_REF").as_deref(),
            Ok(
                "refs/heads/feature/gaming-hub-v14-integration-qualification"
                    | "refs/heads/feature/gaming-hub-v1-1-physical-visual"
            )
        )
        && std::env::var("NEXORA_ISLAND_HOSTED_HWND").as_deref() == Ok("1")
        && std::env::var("NEXORA_GAMING_INTEGRATION_LRC_QA").as_deref() == Ok("1");
    let own_bounded_fixture = (art_opted_in || integration_opted_in)
        && std::env::var("GITHUB_REPOSITORY").as_deref() == Ok("Forz1k/NEXORA")
        && std::env::var("GITHUB_EVENT_NAME").as_deref() == Ok("push")
        && std::env::var_os("RUNNER_TEMP").is_some_and(|v| {
            std::path::PathBuf::from(v)
                .join(format!("nexora-island-lyrics-{}.lrc", std::process::id()))
                == path
        });
    assert!(
        own_bounded_fixture
            || matches!(
                std::env::var("GITHUB_REF").as_deref(),
                Ok("refs/heads/feature/island-media-ui-v2"
                    | "refs/heads/feature/island-system-ui-v1"
                    | "refs/heads/integration/dynamic-island-2-p4-p5"
                    | "refs/heads/integration/dynamic-island-2-p4-p5-toast-qa")
            )
    );
    let cancel = Arc::new(AtomicBool::new(false));
    let (tx, receiver) = mpsc::sync_channel(1);
    tx.try_send(load_path(path, &cancel)).ok()?;
    Some(Pending {
        key,
        receiver,
        cancel,
    })
}
