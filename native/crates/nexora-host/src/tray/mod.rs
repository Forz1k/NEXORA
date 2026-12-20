//! Optional native Windows tray for an already-known, pinned Studio package.
//! Its menu is the only launch point. The named protocol remains read-only.
mod package;

use std::cell::{Cell, RefCell};
use std::ffi::c_void;
use std::io;
use std::mem::size_of;
use std::process::Child;
use std::ptr::{null, null_mut};
use std::sync::Arc;
use std::sync::mpsc::{self, Receiver};
use std::time::{Duration, Instant};

type Raw = *mut c_void;
const NOTIFY: u32 = 0x8000 + 37;
const CLOSE: u32 = 16;
const OPEN_STUDIO: u32 = 1;
const EXIT_RUNTIME: u32 = 2;

#[repr(C)]
struct Class {
    style: u32,
    callback: Option<unsafe extern "system" fn(Raw, u32, usize, isize) -> isize>,
    cls_extra: i32,
    wnd_extra: i32,
    module: Raw,
    icon: Raw,
    cursor: Raw,
    background: Raw,
    menu: *const u16,
    name: *const u16,
}
#[repr(C)]
#[derive(Default)]
struct Point {
    x: i32,
    y: i32,
}
#[repr(C)]
struct Msg {
    window: Raw,
    msg: u32,
    w: usize,
    l: isize,
    time: u32,
    point: Point,
    private: u32,
}
#[repr(C)]
struct Icon {
    size: u32,
    window: Raw,
    id: u32,
    flags: u32,
    callback: u32,
    image: Raw,
    tip: [u16; 128],
    state: u32,
    state_mask: u32,
    info: [u16; 256],
    timeout_or_version: u32,
    info_title: [u16; 64],
    info_flags: u32,
    guid: [u8; 16],
    balloon_icon: Raw,
}
#[link(name = "kernel32")]
unsafe extern "system" {
    fn GetModuleHandleW(name: *const u16) -> Raw;
    fn CreateEventW(security: Raw, manual_reset: i32, initial: i32, name: *const u16) -> Raw;
    fn SetEvent(event: Raw) -> i32;
    fn CloseHandle(event: Raw) -> i32;
}
#[link(name = "user32")]
unsafe extern "system" {
    fn RegisterClassW(class: *const Class) -> u16;
    fn RegisterWindowMessageW(name: *const u16) -> u32;
    fn CreateWindowExW(
        ex: u32,
        class: *const u16,
        title: *const u16,
        style: u32,
        x: i32,
        y: i32,
        width: i32,
        height: i32,
        parent: Raw,
        menu: Raw,
        module: Raw,
        param: Raw,
    ) -> Raw;
    fn DefWindowProcW(w: Raw, msg: u32, left: usize, right: isize) -> isize;
    fn SetWindowLongPtrW(w: Raw, index: i32, data: isize) -> isize;
    fn GetWindowLongPtrW(w: Raw, index: i32) -> isize;
    fn GetWindowThreadProcessId(w: Raw, pid: *mut u32) -> u32;
    fn DestroyWindow(w: Raw) -> i32;
    fn GetMessageW(msg: *mut Msg, w: Raw, min: u32, max: u32) -> i32;
    fn TranslateMessage(msg: *const Msg) -> i32;
    fn DispatchMessageW(msg: *const Msg) -> isize;
    fn PostMessageW(w: Raw, msg: u32, left: usize, right: isize) -> i32;
    fn PostQuitMessage(exit: i32);
    fn CreatePopupMenu() -> Raw;
    fn AppendMenuW(menu: Raw, flags: u32, id: usize, label: *const u16) -> i32;
    fn DestroyMenu(menu: Raw) -> i32;
    fn GetCursorPos(point: *mut Point) -> i32;
    fn SetForegroundWindow(w: Raw) -> i32;
    fn TrackPopupMenuEx(menu: Raw, flags: u32, x: i32, y: i32, w: Raw, params: Raw) -> u32;
    fn LoadIconW(module: Raw, name: *const u16) -> Raw;
}
#[link(name = "shell32")]
unsafe extern "system" {
    fn Shell_NotifyIconW(op: u32, data: *mut Icon) -> i32;
}

struct Signal(usize);
impl Signal {
    fn new() -> io::Result<Self> {
        // SAFETY: private manual-reset non-inheritable event, with no supplied ACL path.
        let handle = unsafe { CreateEventW(null_mut(), 1, 0, null()) };
        if handle.is_null() {
            Err(io::Error::last_os_error())
        } else {
            Ok(Self(handle.addr()))
        }
    }
    fn set(&self) {
        // SAFETY: the Arc owns this local Win32 event until all threads are finished using it.
        unsafe { SetEvent(self.0 as Raw) };
    }
}
impl Drop for Signal {
    fn drop(&mut self) {
        // SAFETY: this type owns this Win32 event exactly once.
        unsafe { CloseHandle(self.0 as Raw) };
    }
}
struct Context {
    stop: Arc<Signal>,
    package: package::StudioPackage,
    child: RefCell<Option<Child>>,
    last_open: Cell<Option<Instant>>,
    explorer: u32,
}
impl Context {
    fn launch(&self) {
        if self
            .last_open
            .get()
            .is_some_and(|x| x.elapsed() < Duration::from_secs(2))
        {
            return;
        }
        {
            let mut active = self.child.borrow_mut();
            if active
                .as_mut()
                .is_some_and(|process| !matches!(process.try_wait(), Ok(Some(_))))
            {
                return;
            }
        }
        self.last_open.set(Some(Instant::now()));
        if let Ok(child) = self.package.open_studio() {
            *self.child.borrow_mut() = Some(child);
        }
    }
}
fn wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain([0]).collect()
}

fn icon(window: Raw, op: u32) -> bool {
    let mut data = Icon {
        size: size_of::<Icon>() as u32,
        window,
        id: 1,
        flags: 7,
        callback: NOTIFY,
        image: null_mut(),
        tip: [0; 128],
        state: 0,
        state_mask: 0,
        info: [0; 256],
        timeout_or_version: 0,
        info_title: [0; 64],
        info_flags: 0,
        guid: [0; 16],
        balloon_icon: null_mut(),
    };
    if op == 0 {
        // SAFETY: null module and MAKEINTRESOURCE(IDI_APPLICATION) obtain the system-owned icon; not destroyed.
        data.image = unsafe { LoadIconW(null_mut(), 32512usize as *const u16) };
        let label = wide("NEXORA Runtime (Rust, эксперимент)");
        data.tip[..label.len()].copy_from_slice(&label);
    }
    // SAFETY: x64 NOTIFYICONDATAW is fully initialized, data only needed during this call.
    unsafe { Shell_NotifyIconW(op, &mut data) != 0 }
}

fn menu(window: Raw) -> u32 {
    // SAFETY: Win32 allocates a temporary menu, destroyed before returning.
    let menu = unsafe { CreatePopupMenu() };
    if menu.is_null() {
        return 0;
    }
    let mut cursor = Point::default();
    let open = wide("Открыть Studio");
    let stop = wide("Завершить Rust Runtime");
    // SAFETY: strings are nul-terminated, cursor is mutable local storage, no borrowed
    // mutable Rust state is held during the potentially reentrant window operations.
    let command = unsafe {
        if AppendMenuW(menu, 0, OPEN_STUDIO as usize, open.as_ptr()) == 0
            || AppendMenuW(menu, 0, EXIT_RUNTIME as usize, stop.as_ptr()) == 0
            || GetCursorPos(&mut cursor) == 0
        {
            0
        } else {
            SetForegroundWindow(window);
            let result = TrackPopupMenuEx(menu, 0x0102, cursor.x, cursor.y, window, null_mut());
            PostMessageW(window, 0, 0, 0);
            result
        }
    };
    // SAFETY: menu is owned by this invocation and no longer tracked by Windows.
    unsafe { DestroyMenu(menu) };
    command
}

unsafe extern "system" fn window_proc(
    window: Raw,
    message: u32,
    left: usize,
    right: isize,
) -> isize {
    let action = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| {
        // SAFETY: worker stores only the pointer to its stable Box<Context>; it outlives this window.
        let state = unsafe { GetWindowLongPtrW(window, -21) } as *const Context;
        if state.is_null() {
            return None;
        }
        // SAFETY: shared borrow permits nested WndProc calls; mutable process state uses RefCell.
        let context = unsafe { &*state };
        match message {
            NOTIFY if left == 1 => {
                let click = (right & 0xffff) as u16;
                if click == 0x0202 {
                    context.launch();
                } else if click == 0x0205 {
                    match menu(window) {
                        OPEN_STUDIO => context.launch(),
                        EXIT_RUNTIME => {
                            // SAFETY: closing our own window using an asynchronous message avoids mutating within menu dispatch.
                            unsafe { PostMessageW(window, CLOSE, 0, 0) };
                        }
                        _ => {}
                    }
                }
                Some(0)
            }
            CLOSE => {
                context.stop.set();
                icon(window, 2);
                // SAFETY: HWND belongs to this UI thread, not to Explorer or other application.
                unsafe { DestroyWindow(window) };
                Some(0)
            }
            2 => {
                context.stop.set();
                // SAFETY: exits only this private tray's message loop.
                unsafe { PostQuitMessage(0) };
                Some(0)
            }
            m if m == context.explorer && m != 0 => {
                icon(window, 0);
                Some(0)
            }
            _ => None,
        }
    }));
    if let Ok(Some(value)) = action {
        return value;
    }
    // SAFETY: default processing of Windows-provided parameters for this exact window.
    unsafe { DefWindowProcW(window, message, left, right) }
}

pub(crate) struct Control {
    window: usize,
    signal: Arc<Signal>,
    done: Receiver<()>,
}
impl Control {
    pub(crate) fn launch(pid: u32, identity: &str) -> io::Result<Self> {
        let studio = package::StudioPackage::from_parent(pid, identity)?;
        if size_of::<Icon>() != 976 || size_of::<Class>() != 72 || size_of::<Msg>() != 48 {
            return Err(io::ErrorKind::Unsupported.into());
        }
        let signal = Arc::new(Signal::new()?);
        let worker = signal.clone();
        let (ready, channel) = mpsc::sync_channel(1);
        let (finished, done) = mpsc::sync_channel(1);
        std::thread::Builder::new()
            .name("nexora-native-tray".into())
            .spawn(move || {
                run(studio, worker, ready);
                let _ = finished.send(());
            })?;
        let window = channel
            .recv_timeout(Duration::from_secs(5))
            .map_err(|_| io::Error::from(io::ErrorKind::TimedOut))?;
        Ok(Self {
            window,
            signal,
            done,
        })
    }
    pub(crate) fn stop_event(&self) -> usize {
        self.signal.0
    }
}
impl Drop for Control {
    fn drop(&mut self) {
        self.signal.set();
        if self.done.try_recv().is_ok() {
            return;
        }
        let mut pid = 0;
        // SAFETY: close only our owned tray window if it still exists in this process.
        unsafe {
            if GetWindowThreadProcessId(self.window as Raw, &mut pid) != 0
                && pid == std::process::id()
            {
                PostMessageW(self.window as Raw, CLOSE, 0, 0);
            }
        }
        let _ = self.done.recv_timeout(Duration::from_secs(2));
    }
}

fn run(package: package::StudioPackage, stop: Arc<Signal>, ready: mpsc::SyncSender<usize>) {
    let name = wide("NEXORA.NativeTray.V14");
    let restart = wide("TaskbarCreated");
    // SAFETY: asking for this module and registering a fixed nul-terminated shell broadcast name.
    let module = unsafe { GetModuleHandleW(null()) };
    let explorer = unsafe { RegisterWindowMessageW(restart.as_ptr()) };
    if module.is_null() {
        return;
    }
    let class = Class {
        style: 0,
        callback: Some(window_proc),
        cls_extra: 0,
        wnd_extra: 0,
        module,
        icon: null_mut(),
        cursor: null_mut(),
        background: null_mut(),
        menu: null(),
        name: name.as_ptr(),
    };
    // SAFETY: temporary class layout and nul-terminated name are valid during registration.
    if unsafe { RegisterClassW(&class) } == 0 {
        return;
    }
    // Normal hidden top-level window to receive TaskbarCreated; never shown or activated by startup.
    // SAFETY: class registered above, pointers and scalar args valid.
    let window = unsafe {
        CreateWindowExW(
            0x80,
            name.as_ptr(),
            name.as_ptr(),
            0,
            0,
            0,
            0,
            0,
            null_mut(),
            null_mut(),
            module,
            null_mut(),
        )
    };
    if window.is_null() {
        return;
    }
    let state = Box::new(Context {
        stop,
        package,
        child: RefCell::new(None),
        last_open: Cell::new(None),
        explorer,
    });
    // SAFETY: keep this Box at stable address until HWND is fully destroyed.
    unsafe { SetWindowLongPtrW(window, -21, (&*state as *const Context).addr() as isize) };
    if !icon(window, 0) || ready.send(window.addr()).is_err() {
        icon(window, 2);
        // SAFETY: this is the owned window and state is still live.
        unsafe { DestroyWindow(window) };
        return;
    }
    let mut message = Msg {
        window: null_mut(),
        msg: 0,
        w: 0,
        l: 0,
        time: 0,
        point: Point::default(),
        private: 0,
    };
    // SAFETY: Msg is initialized for this loop; Dispatch may call window_proc with the live state.
    while unsafe { GetMessageW(&mut message, null_mut(), 0, 0) } > 0 {
        unsafe {
            TranslateMessage(&message);
            DispatchMessageW(&message);
        }
    }
    // SAFETY: defensive cleanup on a GetMessage failure. A previously destroyed handle is harmless in this owner thread.
    unsafe {
        if GetWindowLongPtrW(window, -21) == (&*state as *const Context).addr() as isize {
            DestroyWindow(window);
        }
    }
    state.stop.set();
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn windows_shell_abi_layout() {
        assert_eq!(size_of::<Icon>(), 976);
        assert_eq!(std::mem::offset_of!(Icon, tip), 40);
        assert_eq!(std::mem::offset_of!(Icon, balloon_icon), 968);
        assert_eq!(size_of::<Class>(), 72);
        assert_eq!(size_of::<Msg>(), 48);
    }
}
