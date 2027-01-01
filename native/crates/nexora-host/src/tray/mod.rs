//! Optional native Windows tray for an already-known, pinned Studio package.
//! Its tray and explicit Island act on the same launcher. The named protocol remains read-only.
mod clipboard_broker;
mod clipboard_session;
mod clipboard_worker;
mod desktop;
mod island_package_route;
mod presentmon_watch;
pub(crate) fn run_profile_trace_watch(owner: u32, identity: &str) -> u8 {
    presentmon_watch::run_profile(owner, identity)
}
pub(crate) fn run_short_trace_watch(owner: u32, identity: &str) -> u8 {
    presentmon_watch::run_short(owner, identity)
}
#[cfg(nexora_pm_watch_qa)]
pub(crate) fn run_trace_watch_qa(owner: u32, identity: &str) -> u8 {
    presentmon_watch::run_qa(owner, identity)
}
pub(crate) fn run_verified_island_session(owner: u32, identity: &str) -> u8 {
    island_package_route::run(owner, identity)
}
pub(crate) fn run_verified_island_gaming_session(owner: u32, identity: &str, icons: bool) -> u8 {
    island_package_route::run_gaming(owner, identity, icons)
}
pub(crate) fn run_gaming_preview() -> u8 {
    island::run_gaming_preview()
}
pub(crate) fn run_clipboard_worker() -> u8 {
    clipboard_worker::child_main()
}
#[cfg(nexora_clipboard_hosted_qa)]
pub(crate) fn qa_clipboard_worker(owner: u32, identity: &str) -> u8 {
    clipboard_worker::hosted_qa(owner, identity)
}
mod island;
pub(crate) use island::system_audio_status;
pub(crate) fn run_island_session() -> u8 {
    island::standalone()
}
mod package;
mod studio_route;

use std::cell::{Cell, RefCell};
use std::ffi::c_void;
use std::io;
use std::mem::size_of;
use std::ptr::{null, null_mut};
use std::rc::Rc;
use std::sync::Arc;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::mpsc::{self, Receiver};
use std::time::{Duration, Instant};

type Raw = *mut c_void;
const NOTIFY: u32 = 0x8000 + 37;
const CLOSE: u32 = 16;
const OPEN_STUDIO: u32 = 1;
const EXIT_RUNTIME: u32 = 2;
const START_DESKTOP: u32 = 3;
const RELOAD_DESKTOP: u32 = 4;
const STOP_DESKTOP: u32 = 5;
const GAME_ON: u32 = 6;
const GAME_OFF: u32 = 7;
const TOGGLE_ISLAND: u32 = 8;
const EXPAND_ISLAND: u32 = 9;
use crate::island_model::volume::Command as VolumeCommand;
use crate::island_model::{Focus, FocusCommand};
const ANCHOR_ISLAND: u32 = 11;
const MOTION_ISLAND: u32 = 12;
const MONITOR_ISLAND: u32 = 13;
const PASS_ISLAND: u32 = 14;
#[cfg(feature = "gsmtc-media")]
const MEDIA_ISLAND: u32 = 15;
const STOP_WORKER_TIMER: usize = 0x4e54;
const RESTORE_TIMER: usize = 0x4e53;
#[cfg(nexora_gaming_worker_menu_qa)]
fn worker_menu_fixture(isolated: bool) -> bool {
    isolated
        && [
            ("GITHUB_ACTIONS", "true"),
            ("RUNNER_ENVIRONMENT", "github-hosted"),
            ("RUNNER_OS", "Windows"),
            ("GITHUB_EVENT_NAME", "push"),
            ("GITHUB_REPOSITORY", "Forz1k/NEXORA"),
            ("GITHUB_REF", "refs/heads/feature/gaming-hub-v5-live-alerts"),
            ("NEXORA_OWN_WORKER_MENU_QA", "1"),
        ]
        .iter()
        .all(|(k, v)| std::env::var(k).as_deref() == Ok(*v))
}

use crate::tray_retry::{ShellStep, shell_step};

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
    fn RegisterSuspendResumeNotification(window: Raw, flags: u32) -> Raw;
    fn UnregisterSuspendResumeNotification(notify: Raw) -> i32;
    fn SetTimer(window: Raw, id: usize, millis: u32, callback: Raw) -> usize;
    fn KillTimer(window: Raw, id: usize) -> i32;
}
#[link(name = "shell32")]
unsafe extern "system" {
    fn Shell_NotifyIconW(op: u32, data: *mut Icon) -> i32;
}

struct Signal(usize);
impl Signal {
    fn new(manual_reset: bool) -> io::Result<Self> {
        // SAFETY: private non-inheritable event, with no externally supplied name/handle.
        let handle = unsafe { CreateEventW(null_mut(), i32::from(manual_reset), 0, null()) };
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
    signals: Arc<Signals>,
    package: Rc<package::StudioPackage>,
    studio: Rc<studio_route::StudioLauncher>,
    startup: RefCell<Option<mpsc::SyncSender<usize>>>,
    desktop: RefCell<Option<desktop::Owned>>,
    island: RefCell<Option<island::Island>>,
    game_manual: Cell<bool>,
    last_desktop_stop: RefCell<Option<String>>,
    last_desktop_start: Cell<Option<Instant>>,
    explorer: u32,
    restore_attempt: Cell<usize>,
    last_resume: Cell<Option<Instant>>,
    suspended: Cell<bool>,
    persistent: bool,
    isolated: bool,
}
struct Signals {
    stop: Signal,
    refresh: Signal,
    icon_ready: AtomicBool,
}
struct PowerRegistration(Raw);
impl Drop for PowerRegistration {
    fn drop(&mut self) {
        if !self.0.is_null() {
            // SAFETY: the successful window-bound registration is owned only by this UI thread.
            unsafe { UnregisterSuspendResumeNotification(self.0) };
        }
    }
}
impl Context {
    fn cancel_restore(&self, window: Raw) {
        // SAFETY: a private timer of the owned window, safe if it did not exist.
        unsafe { KillTimer(window, RESTORE_TIMER) };
    }
    fn check_icon(&self, window: Raw) {
        self.cancel_restore(window);
        if self.suspended.get() {
            return;
        }
        let ready = icon(window, 1) || icon(window, 0);
        self.signals.icon_ready.store(ready, Ordering::Release);
        let attempt = self.restore_attempt.get();
        let startup_failed = match shell_step(ready, attempt) {
            ShellStep::Registered => self
                .startup
                .borrow_mut()
                .take()
                .is_some_and(|sender| sender.try_send(window.addr()).is_err()),
            ShellStep::Retry(delay) => {
                self.restore_attempt.set(attempt + 1);
                // SAFETY: fixed finite UI retry; handlers kill it before acting; no callback.
                unsafe { SetTimer(window, RESTORE_TIMER, delay, null_mut()) == 0 }
            }
            ShellStep::Unavailable => true,
        };
        if startup_failed {
            // Drop an uncompleted one-shot handshake before closing a failed startup.
            // A previously running tray instead stays event-driven until the next shell broadcast.
            let unacknowledged = self.startup.borrow_mut().take().is_some();
            if unacknowledged || ready {
                // SAFETY: ask only our own hidden window to process a normal close.
                unsafe { PostMessageW(window, CLOSE, 0, 0) };
            }
        }
    }
    fn restore(&self, window: Raw) {
        self.restore_attempt.set(0);
        self.check_icon(window);
    }
    fn suspend(&self, window: Raw) {
        self.cancel_restore(window);
        self.last_resume.set(None);
        self.suspended.set(true);
        self.send_desktop(2);
        self.signals.icon_ready.store(false, Ordering::Release);
        self.signals.refresh.set();
    }
    fn resume(&self, window: Raw) {
        let now = Instant::now();
        if self
            .last_resume
            .get()
            .is_some_and(|last| now.saturating_duration_since(last) < Duration::from_millis(250))
        {
            return; // Windows may issue both automatic and user-attended resume notifications.
        }
        self.last_resume.set(Some(now));
        self.suspended.set(false);
        self.send_desktop(3);
        self.signals.refresh.set();
        self.restore(window);
    }
    fn desktop_live(&self) -> bool {
        let mut slot = self.desktop.borrow_mut();
        if let Some(outcome) = slot.as_ref().and_then(|owned| owned.terminal_status()) {
            *self.last_desktop_stop.borrow_mut() = Some(outcome);
            slot.take();
        }
        slot.is_some()
    }
    fn start_desktop(&self) {
        if !self.persistent
            || !self.package.desktop_available()
            || self.desktop_live()
            || self
                .last_desktop_start
                .get()
                .is_some_and(|t| t.elapsed() < Duration::from_secs(3))
        {
            return;
        }
        self.last_desktop_start.set(Some(Instant::now()));
        if let Ok(owned) = desktop::Owned::start(&self.package, self.isolated, self.suspended.get())
        {
            self.last_desktop_stop.borrow_mut().take();
            *self.desktop.borrow_mut() = Some(owned);
        }
    }
    fn send_desktop(&self, byte: u8) {
        if let Some(owned) = self.desktop.borrow().as_ref() {
            owned.command(byte);
        }
    }
    fn stop_desktop(&self) {
        if let Some(owned) = self.desktop.borrow().as_ref() {
            owned.close_input();
        }
    }
    fn island_live(&self) -> bool {
        self.island
            .borrow()
            .as_ref()
            .is_some_and(island::Island::live)
    }
    fn toggle_island(&self) {
        if self.island_live() {
            self.island.borrow_mut().take();
        } else {
            let opened = if self.studio.route_available() {
                let route: Rc<dyn studio_route::StudioRoute> = self.studio.clone();
                island::Island::open_with_studio_route(false, Some(Rc::downgrade(&route)))
            } else {
                island::Island::open(false)
            };
            if let Some(i) = &opened {
                i.hide_for_game(self.game_manual.get());
            }
            *self.island.borrow_mut() = opened;
        }
    }
    fn manual_game(&self, on: bool) {
        self.game_manual.set(on);
        self.send_desktop(if on { 4 } else { 5 });
        if let Some(i) = self.island.borrow().as_ref().filter(|i| i.live()) {
            i.hide_for_game(on);
        }
    }
    fn launch(&self) {
        self.studio.open();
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
    if op == 0 || op == 1 {
        // SAFETY: null module and MAKEINTRESOURCE(IDI_APPLICATION) obtain the system-owned icon; not destroyed.
        data.image = unsafe { LoadIconW(null_mut(), 32512usize as *const u16) };
        let label = wide("NEXORA Runtime (Rust, эксперимент)");
        data.tip[..label.len()].copy_from_slice(&label);
    }
    // SAFETY: x64 NOTIFYICONDATAW is fully initialized, data only needed during this call.
    unsafe { Shell_NotifyIconW(op, &mut data) != 0 }
}

fn menu(
    window: Raw,
    supported: bool,
    active: bool,
    focus: Option<Focus>,
    volume: Option<&island::VolumeView>,
    status: Option<&str>,
) -> u32 {
    // SAFETY: Win32 allocates a temporary menu, destroyed before returning.
    let menu = unsafe { CreatePopupMenu() };
    if menu.is_null() {
        return 0;
    }
    let mut cursor = Point::default();
    let open = wide("Открыть Studio");
    let stop = wide("Завершить Rust Runtime");
    let start_desktop = wide("Запустить рабочий стол");
    let reload = wide("Перечитать настройки рабочего стола");
    let stop_desktop = wide("Остановить рабочий стол");
    let game_on = wide("Включить игровой режим рабочего стола");
    let game_off = wide("Вернуть обычный режим рабочего стола");
    let disabled = |available: bool| if available { 0 } else { 1 };
    // SAFETY: strings are nul-terminated, cursor is mutable local storage, no borrowed
    // mutable Rust state is held during the potentially reentrant window operations.
    let command = unsafe {
        if status.is_some_and(|text| AppendMenuW(menu, 1, 0, wide(text).as_ptr()) == 0)
            || AppendMenuW(menu, 0, OPEN_STUDIO as usize, open.as_ptr()) == 0
            || AppendMenuW(
                menu,
                disabled(supported && !active),
                START_DESKTOP as usize,
                start_desktop.as_ptr(),
            ) == 0
            || AppendMenuW(
                menu,
                disabled(supported && active),
                RELOAD_DESKTOP as usize,
                reload.as_ptr(),
            ) == 0
            || AppendMenuW(
                menu,
                disabled(supported && active),
                STOP_DESKTOP as usize,
                stop_desktop.as_ptr(),
            ) == 0
            || AppendMenuW(menu, disabled(active), GAME_ON as usize, game_on.as_ptr()) == 0
            || AppendMenuW(menu, disabled(active), GAME_OFF as usize, game_off.as_ptr()) == 0
            || AppendMenuW(
                menu,
                0,
                TOGGLE_ISLAND as usize,
                wide(if focus.is_some() {
                    "Закрыть NEXORA Island"
                } else {
                    "Показать NEXORA Island"
                })
                .as_ptr(),
            ) == 0
            || focus.is_some_and(|f| !island::append_focus_menu(menu, f))
            || (focus.is_some() && !island::append_volume_menu(menu, volume))
            || (focus.is_some()
                && [
                    (EXPAND_ISLAND, "Island: закрепить / свернуть"),
                    (ANCHOR_ISLAND, "Island: следующее положение"),
                    (MONITOR_ISLAND, "Island: монитор под курсором"),
                    (PASS_ISLAND, "Island: пропускать / принимать нажатия"),
                    #[cfg(feature = "gsmtc-media")]
                    (MEDIA_ISLAND, "Island: вкл. / выкл. медиа Windows"),
                    (MOTION_ISLAND, "Island: переключить сокращённые анимации"),
                ]
                .iter()
                .any(|(id, title)| AppendMenuW(menu, 0, *id as usize, wide(title).as_ptr()) == 0))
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
                } else if matches!(click, 0x0205 | 0x007b) {
                    let active = context.desktop_live();
                    // Copy the status before TrackPopupMenu: modal Win32 callbacks may re-enter.
                    let stopping = context
                        .desktop
                        .borrow()
                        .as_ref()
                        .is_some_and(|d| d.stopping());
                    let status = if stopping {
                        Some("Рабочий стол: ожидается завершение процесса".to_owned())
                    } else {
                        context.last_desktop_stop.borrow().clone()
                    };
                    // Keep RefCell borrows out of the native modal message loop.
                    let focus_menu = context
                        .island
                        .borrow()
                        .as_ref()
                        .filter(|i| i.live())
                        .map(island::Island::focus_menu);
                    let mut volume_menu = context
                        .island
                        .borrow()
                        .as_ref()
                        .filter(|i| i.live())
                        .map(island::Island::volume_menu);
                    if let Some(v) = &mut volume_menu {
                        v.capture();
                    }
                    if unsafe { GetWindowLongPtrW(window, -21) } != state as isize {
                        return Some(0);
                    }
                    match menu(
                        window,
                        context.persistent && context.package.desktop_available(),
                        active,
                        focus_menu.as_ref().map(island::FocusMenu::state),
                        volume_menu.as_ref().and_then(island::VolumeMenu::view),
                        status.as_deref(),
                    ) {
                        OPEN_STUDIO => context.launch(),
                        START_DESKTOP => context.start_desktop(),
                        RELOAD_DESKTOP => context.send_desktop(1),
                        STOP_DESKTOP => {
                            context.stop_desktop();
                            // SAFETY: schedule one bounded check on our own window after graceful EOF.
                            if unsafe { SetTimer(window, STOP_WORKER_TIMER, 1800, null_mut()) } == 0
                            {
                                // Do not lose the hard bound when Windows cannot create a timer.
                                // Revoke only our original Job; keep its generation fenced.
                                if let Some(owned) = context.desktop.borrow_mut().as_mut() {
                                    owned.revoke_if_stopping();
                                }
                            }
                        }
                        GAME_ON => context.manual_game(true),
                        GAME_OFF => context.manual_game(false),
                        TOGGLE_ISLAND => context.toggle_island(),
                        command_island @ (EXPAND_ISLAND | ANCHOR_ISLAND | MOTION_ISLAND
                        | MONITOR_ISLAND | PASS_ISLAND) => {
                            if let Some(i) = context.island.borrow().as_ref().filter(|i| i.live()) {
                                match command_island {
                                    EXPAND_ISLAND => i.toggle_pin(),
                                    ANCHOR_ISLAND => i.move_anchor(),
                                    MOTION_ISLAND => i.reduced(),
                                    PASS_ISLAND => i.pass_through(),
                                    _ => i.move_monitor(),
                                }
                            }
                        }
                        #[cfg(feature = "gsmtc-media")]
                        MEDIA_ISLAND => {
                            if let Some(i) = context.island.borrow().as_ref().filter(|i| i.live()) {
                                i.toggle_media();
                            }
                        }
                        EXIT_RUNTIME => {
                            // Only our originally spawned, still-owned Studio can receive this byte.
                            // The desktop worker/QA Studio use their own Host fences. EOF alone
                            // (crash, external stop, logoff) is never an instruction to close Studio.
                            context.studio.close_owned();
                            // SAFETY: closing our own window using an asynchronous message avoids mutating within menu dispatch.
                            unsafe { PostMessageW(window, CLOSE, 0, 0) };
                        }
                        id => {
                            if let Some(cmd) = FocusCommand::from_menu(id)
                                && let Some(menu) = focus_menu
                            {
                                menu.dispatch(cmd);
                            } else if let Some(cmd) = VolumeCommand::from_menu(id)
                                && let Some(menu) = volume_menu
                            {
                                menu.dispatch(cmd);
                            }
                        }
                    }
                }
                Some(0)
            }
            0x0011 => Some(1), // WM_QUERYENDSESSION: never block Windows logoff/close.
            0x0016 if left != 0 => {
                // WM_ENDSESSION, session ending not cancelled.
                context.signals.stop.set();
                context.signals.icon_ready.store(false, Ordering::Release);
                context.cancel_restore(window);
                icon(window, 2);
                // SAFETY: only the owned hidden window is destroyed.
                unsafe { DestroyWindow(window) };
                Some(0)
            }
            0x0218 if left == 4 => {
                // WM_POWERBROADCAST/PBT_APMSUSPEND.
                context.suspend(window);
                Some(1)
            }
            0x0218 if matches!(left, 7 | 18) => {
                // PBT_APMRESUMESUSPEND or PBT_APMRESUMEAUTOMATIC.
                context.resume(window);
                Some(1)
            }
            #[cfg(nexora_gaming_worker_menu_qa)]
            0x0113 if left == 0x5e31 && worker_menu_fixture(context.isolated) => {
                // SAFETY: this test-only one-shot is installed on the fixture tray HWND itself.
                unsafe {
                    KillTimer(window, 0x5e31);
                }
                if context.signals.icon_ready.load(Ordering::Acquire) {
                    context.start_desktop();
                }
                Some(0)
            }
            #[cfg(nexora_gaming_worker_menu_qa)]
            0x0113 if left == 0x5e32 && worker_menu_fixture(context.isolated) => {
                // Bounded lifetime for this one synthetic CI tray only.
                unsafe {
                    KillTimer(window, 0x5e32);
                    PostMessageW(window, CLOSE, 0, 0);
                }
                Some(0)
            }
            0x0113 if left == STOP_WORKER_TIMER => {
                // SAFETY: single timer on our own HWND; do not retire a freshly re-started child.
                unsafe { KillTimer(window, STOP_WORKER_TIMER) };
                if let Some(owned) = context.desktop.borrow_mut().as_mut() {
                    owned.revoke_if_stopping();
                }
                let _ = context.desktop_live();
                Some(0)
            }
            0x0113 if left == RESTORE_TIMER => {
                context.check_icon(window);
                Some(0)
            }
            CLOSE => {
                context.stop_desktop();
                context.signals.stop.set();
                context.signals.icon_ready.store(false, Ordering::Release);
                context.cancel_restore(window);
                icon(window, 2);
                // SAFETY: HWND belongs to this UI thread, not to Explorer or other application.
                unsafe { DestroyWindow(window) };
                Some(0)
            }
            2 => {
                context.signals.stop.set();
                context.signals.icon_ready.store(false, Ordering::Release);
                // SAFETY: exits only this private tray's message loop.
                unsafe { PostQuitMessage(0) };
                Some(0)
            }
            m if m == context.explorer && m != 0 => {
                context.send_desktop(6);
                context.restore(window);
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
    signals: Arc<Signals>,
    done: Receiver<()>,
}
impl Control {
    pub(crate) fn launch(
        pid: u32,
        identity: &str,
        persistent: bool,
        isolated: bool,
    ) -> io::Result<Self> {
        let studio = package::StudioPackage::from_parent(pid, identity)?;
        if size_of::<Icon>() != 976 || size_of::<Class>() != 72 || size_of::<Msg>() != 48 {
            return Err(io::ErrorKind::Unsupported.into());
        }
        let signals = Arc::new(Signals {
            stop: Signal::new(true)?,
            refresh: Signal::new(false)?,
            icon_ready: AtomicBool::new(false),
        });
        let worker = signals.clone();
        let (ready, channel) = mpsc::sync_channel(1);
        let (finished, done) = mpsc::sync_channel(1);
        std::thread::Builder::new()
            .name("nexora-native-tray".into())
            .spawn(move || {
                run(studio, worker, ready, persistent, isolated);
                let _ = finished.send(());
            })?;
        let window = channel
            .recv_timeout(Duration::from_secs(5))
            .map_err(|_| io::Error::from(io::ErrorKind::TimedOut))?;
        Ok(Self {
            window,
            signals,
            done,
        })
    }
    pub(crate) fn events(&self) -> (usize, usize) {
        (self.signals.stop.0, self.signals.refresh.0)
    }
    pub(crate) fn icon_ready(&self) -> bool {
        self.signals.icon_ready.load(Ordering::Acquire)
    }
}
impl Drop for Control {
    fn drop(&mut self) {
        self.signals.stop.set();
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

fn run(
    package: package::StudioPackage,
    signals: Arc<Signals>,
    ready: mpsc::SyncSender<usize>,
    persistent: bool,
    isolated: bool,
) {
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
    // SAFETY: register notifications for this actual top-level HWND. Null is
    // tolerated because normal WM_POWERBROADCAST can still arrive.
    let _power = PowerRegistration(unsafe { RegisterSuspendResumeNotification(window, 0) });
    let package = Rc::new(package);
    let studio = Rc::new(studio_route::StudioLauncher::new(
        package.clone(),
        persistent,
        isolated,
    ));
    let state = Box::new(Context {
        signals,
        package,
        studio,
        startup: RefCell::new(Some(ready)),
        desktop: RefCell::new(None),
        island: RefCell::new(None),
        game_manual: Cell::new(false),
        last_desktop_stop: RefCell::new(None),
        last_desktop_start: Cell::new(None),
        explorer,
        restore_attempt: Cell::new(0),
        last_resume: Cell::new(None),
        suspended: Cell::new(false),
        persistent,
        isolated,
    });
    // SAFETY: keep this Box at stable address until HWND is fully destroyed.
    unsafe { SetWindowLongPtrW(window, -21, (&*state as *const Context).addr() as isize) };
    // Explorer may be rebuilding when the user explicitly starts the Runtime. Use
    // the same bounded message-driven restore path before acknowledging readiness.
    state.restore(window);
    #[cfg(nexora_gaming_worker_menu_qa)]
    if state.persistent && worker_menu_fixture(state.isolated) {
        // Exercise the existing native menu implementation after its pipe is available. The
        // ordinary product never compiles these timers; worker still authenticates exact parent.
        unsafe {
            SetTimer(window, 0x5e31, 4500, null_mut());
            SetTimer(window, 0x5e32, 85000, null_mut());
        }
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
    state.signals.stop.set();
}

// One-shot QA uses the identical pinned launch path, not Explorer/menu events or IPC.
pub(crate) fn qa_reopen(pid: u32, identity: &str) -> u8 {
    fn run(pid: u32, identity: &str) -> Result<(), u8> {
        let package = package::StudioPackage::from_parent(pid, identity).map_err(|_| 2u8)?;
        let mut child = package.qa_reopen().map_err(|_| 3u8)?;
        let deadline = Instant::now() + Duration::from_secs(8);
        loop {
            match child.try_wait() {
                Ok(Some(status)) => {
                    if !status.success() {
                        return Err(4);
                    }
                    return desktop::qa(&package);
                }
                Ok(None) if Instant::now() < deadline => {
                    std::thread::sleep(Duration::from_millis(20))
                }
                _ => {
                    child.kill().ok(); // exact owned original child only
                    child.wait().ok();
                    return Err(5);
                }
            }
        }
    }
    run(pid, identity).err().unwrap_or(0)
}

pub(crate) fn qa_desktop_crash(pid: u32, identity: &str) -> u8 {
    if std::env::var("GITHUB_ACTIONS").as_deref() != Ok("true")
        || std::env::var("RUNNER_ENVIRONMENT").as_deref() != Ok("github-hosted")
        || std::env::var("RUNNER_OS").as_deref() != Ok("Windows")
    {
        return 2;
    }
    match package::StudioPackage::from_parent(pid, identity)
        .and_then(|package| desktop::qa_crash(&package))
    {
        Ok(()) => 0,
        Err(_) => 2,
    }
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
