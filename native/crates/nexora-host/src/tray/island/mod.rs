//! Optional, user-opened native Island. Runs on the tray thread; no listener, hooks into
//! target processes, global hotkey, microphone access, shell change or persistent autostart.
#[cfg(feature = "gsmtc-media")]
mod media;
mod paint;
mod volume;
use super::studio_route::{AuroraRoute, RouteResult};
use super::{
    Class, CreateWindowExW, DefWindowProcW, DestroyWindow, DispatchMessageW, GetCursorPos,
    GetMessageW, GetModuleHandleW, GetWindowLongPtrW, KillTimer, Msg, Point, PostMessageW,
    PostQuitMessage, Raw, RegisterClassW, SetTimer, SetWindowLongPtrW, TranslateMessage, wide,
};
#[cfg(feature = "gsmtc-media")]
use crate::island_model::media::{Action, Choice, MAX_SESSIONS, Mode, Request, Select, Snapshot};
use crate::island_model::volume::{
    Command as VolumeCommand, Outcome as VolumeOutcome, Snapshot as VolumeSnapshot,
};
use crate::island_model::{Focus, FocusCommand, Transition, power_label};
use std::cell::{Cell, RefCell};
use std::mem::{size_of, zeroed};
use std::ptr::{null, null_mut};
use std::rc::{Rc, Weak};
use std::sync::OnceLock;
use std::time::Instant;

const CLASS: &str = "NEXORA.IntelligentDesktop.Island.1";
const MOTION_TICK: usize = 0x4911;
const FOCUS_TICK: usize = 0x4912;
const CHECK_FOREGROUND: u32 = 0x8000 + 0x149;
const PMV2: isize = -4;
const REPOSITION: u32 = 0x0010 | 0x0040; // SWP_NOACTIVATE | SHOWWINDOW
const REDUCED_FALLBACK: bool = true;

#[repr(C)]
#[derive(Default, Clone, Copy)]
struct Rect {
    l: i32,
    t: i32,
    r: i32,
    b: i32,
}
#[repr(C)]
struct Monitor {
    size: u32,
    rect: Rect,
    work: Rect,
    flags: u32,
}
#[repr(C)]
struct Track {
    size: u32,
    flags: u32,
    window: Raw,
    delay: u32,
}
#[repr(C)]
struct Power {
    ac: u8,
    flag: u8,
    percent: u8,
    saving: u8,
    life: u32,
    full: u32,
}
type HookProc = unsafe extern "system" fn(Raw, u32, Raw, i32, i32, u32, u32);
thread_local! { static EVENT_WINDOW:Cell<Raw>=const { Cell::new(null_mut()) }; }

#[link(name = "user32")]
unsafe extern "system" {
    fn MonitorFromPoint(pt: Point, flags: u32) -> Raw;
    fn MonitorFromWindow(w: Raw, flags: u32) -> Raw;
    fn GetMonitorInfoW(mon: Raw, info: *mut Monitor) -> i32;
    fn GetDpiForWindow(w: Raw) -> u32;
    fn SetThreadDpiAwarenessContext(ctx: Raw) -> Raw;
    fn ShowWindow(w: Raw, cmd: i32) -> i32;
    fn SetWindowPos(w: Raw, after: Raw, x: i32, y: i32, width: i32, height: i32, flags: u32)
    -> i32;
    fn SetWindowRgn(w: Raw, r: Raw, redraw: i32) -> i32;
    fn IsWindow(w: Raw) -> i32;
    fn IsWindowVisible(w: Raw) -> i32;
    fn GetWindowRect(w: Raw, r: *mut Rect) -> i32;
    fn GetClientRect(w: Raw, r: *mut Rect) -> i32;
    fn GetForegroundWindow() -> Raw;
    fn GetClassNameW(w: Raw, buf: *mut u16, count: i32) -> i32;
    fn GetShellWindow() -> Raw;
    fn IsIconic(w: Raw) -> i32;
    fn TrackMouseEvent(t: *mut Track) -> i32;
    fn InvalidateRect(w: Raw, r: *const Rect, erase: i32) -> i32;
    fn GetSysColor(which: i32) -> u32;
    fn SystemParametersInfoW(action: u32, param: u32, data: Raw, flags: u32) -> i32;
    fn SetWinEventHook(
        min: u32,
        max: u32,
        dll: Raw,
        proc: Option<HookProc>,
        pid: u32,
        tid: u32,
        flags: u32,
    ) -> Raw;
    fn UnhookWinEvent(h: Raw) -> i32;
    fn LoadCursorW(inst: Raw, name: *const u16) -> Raw;
}
#[link(name = "gdi32")]
unsafe extern "system" {
    fn CreateRoundRectRgn(l: i32, t: i32, r: i32, b: i32, ew: i32, eh: i32) -> Raw;
    fn DeleteObject(o: Raw) -> i32;
}
#[link(name = "kernel32")]
unsafe extern "system" {
    fn GetSystemPowerStatus(data: *mut Power) -> i32;
}
#[repr(C)]
struct HighContrast {
    size: u32,
    flags: u32,
    scheme: *mut u16,
}
fn high_contrast() -> bool {
    let mut hc = HighContrast {
        size: size_of::<HighContrast>() as _,
        flags: 0,
        scheme: null_mut(),
    };
    unsafe {
        SystemParametersInfoW(0x42, hc.size, (&mut hc as *mut HighContrast).cast(), 0) != 0
            && hc.flags & 1 != 0
    }
}
fn os_reduced() -> bool {
    let mut enabled = 0i32;
    if unsafe { SystemParametersInfoW(0x1042, 0, (&mut enabled as *mut i32).cast(), 0) } == 0 {
        return REDUCED_FALLBACK;
    }
    enabled == 0 || high_contrast()
}
fn sample_power() -> String {
    let mut v = Power {
        ac: 255,
        flag: 255,
        percent: 255,
        saving: 0,
        life: 0,
        full: 0,
    };
    if unsafe { GetSystemPowerStatus(&mut v) } == 0 {
        "Питание недоступно".to_string()
    } else {
        power_label(v.ac, v.flag, v.percent)
    }
}
fn monitor_info(m: Raw) -> Option<Monitor> {
    let mut i = Monitor {
        size: size_of::<Monitor>() as _,
        rect: Rect::default(),
        work: Rect::default(),
        flags: 0,
    };
    (!m.is_null() && unsafe { GetMonitorInfoW(m, &mut i) } != 0).then_some(i)
}
fn full_foreground(own: Raw, mon: Raw) -> bool {
    let f = unsafe { GetForegroundWindow() };
    if f.is_null()
        || f == own
        || f == unsafe { GetShellWindow() }
        || unsafe { IsIconic(f) } != 0
        || unsafe { MonitorFromWindow(f, 0) } != mon
    {
        return false;
    }
    let mut class = [0u16; 80];
    let n = unsafe { GetClassNameW(f, class.as_mut_ptr(), class.len() as _) };
    if n <= 0
        || matches!(
            String::from_utf16_lossy(&class[..n as usize]).as_str(),
            "Progman" | "WorkerW" | "Shell_TrayWnd" | "Shell_SecondaryTrayWnd"
        )
    {
        return false;
    }
    let mut r = Rect::default();
    let Some(i) = monitor_info(mon) else {
        return false;
    };
    unsafe {
        GetWindowRect(f, &mut r) != 0
            && r.l <= i.rect.l
            && r.r >= i.rect.r
            && r.t <= i.rect.t
            && r.b >= i.rect.b
    }
}
thread_local! {
    static WATCHED_FOREGROUND:Cell<Raw>=const { Cell::new(null_mut()) };
    static REFRESH_QUEUED:Cell<bool>=const {Cell::new(false)};
}
unsafe extern "system" fn foreground_event(
    _: Raw,
    event: u32,
    subject: Raw,
    object: i32,
    child: i32,
    _: u32,
    _: u32,
) {
    // Per-foreground-thread LOCATIONCHANGE covers F11/resizing without polling. Ignore
    // controls/caret and every unrelated HWND; coalesce bursts before posting to our UI.
    if event == 0x800b
        && (object != 0
            || child != 0
            || !WATCHED_FOREGROUND
                .try_with(|v| v.get() == subject)
                .unwrap_or(false))
    {
        return;
    }
    let _ = EVENT_WINDOW.try_with(|v| {
        let w = v.get();
        if !w.is_null() {
            let _ = REFRESH_QUEUED.try_with(|q| {
                if !q.replace(true) && unsafe { PostMessageW(w, CHECK_FOREGROUND, 0, 0) } == 0 {
                    q.set(false);
                }
            });
        }
    });
}
struct Data {
    window: Cell<Raw>,
    mon: Cell<Raw>,
    hook: Cell<Raw>,
    location_hook: Cell<Raw>,
    passthrough: Cell<bool>,
    singleton: RefCell<Option<Instance>>,
    pinned: Cell<bool>,
    hover: Cell<bool>,
    no_motion: Cell<bool>,
    system_reduced: Cell<bool>,
    suppressed: Cell<bool>,
    game: Cell<bool>,
    suspended: Cell<bool>,
    position: Cell<u8>,
    curve: Cell<Transition>,
    focus: Cell<Focus>,
    volume_revision: Cell<u64>,
    volume_outcome: Cell<Option<VolumeOutcome>>,
    power: RefCell<String>,
    size: Cell<(i32, i32)>,
    standalone: bool,
    aurora_route: Option<Weak<dyn AuroraRoute>>,
    aurora_presented: Cell<bool>,
    aurora_result: Cell<RouteResult>,
    #[cfg(feature = "gsmtc-media")]
    media_enabled: Cell<bool>,
    #[cfg(feature = "gsmtc-media")]
    media_follow_windows: Cell<bool>,
    #[cfg(feature = "gsmtc-media")]
    media_client: RefCell<Option<media::Client>>,
    #[cfg(feature = "gsmtc-media")]
    media_view: RefCell<Snapshot>,
    #[cfg(feature = "gsmtc-media")]
    media_presented: Cell<u64>,
}
struct Instance(Raw);
impl Instance {
    fn acquire() -> Option<Self> {
        unsafe {
            // Per logon/session single instance only, not a local authentication boundary.
            let h = CreateMutexW(
                null_mut(),
                0,
                wide("Local\\NEXORA.IntelligentDesktop.Island.v1").as_ptr(),
            );
            if h.is_null() {
                return None;
            }
            if GetLastError() == 183 {
                super::CloseHandle(h);
                return None;
            }
            Some(Self(h))
        }
    }
}
impl Drop for Instance {
    fn drop(&mut self) {
        unsafe { super::CloseHandle(self.0) };
    }
}
#[link(name = "kernel32")]
unsafe extern "system" {
    fn CreateMutexW(sa: Raw, take: i32, name: *const u16) -> Raw;
    fn GetLastError() -> u32;
}
#[link(name = "user32")]
unsafe extern "system" {
    fn SetWindowTextW(w: Raw, text: *const u16) -> i32;
    fn SetLayeredWindowAttributes(w: Raw, color: u32, alpha: u8, flags: u32) -> i32;
}
impl Data {
    fn aurora_extra(&self) -> i32 {
        if self.aurora_route.is_some() { 38 } else { 0 }
    }
    fn request_aurora(&self) {
        let result = self
            .aurora_route
            .as_ref()
            .and_then(Weak::upgrade)
            .map_or(RouteResult::Unavailable, |route| route.request_aurora());
        self.aurora_result.set(result);
        self.redraw();
    }

    fn media_enabled(&self) -> bool {
        #[cfg(feature = "gsmtc-media")]
        {
            self.media_enabled.get()
        }
        #[cfg(not(feature = "gsmtc-media"))]
        {
            false
        }
    }
    #[cfg(feature = "gsmtc-media")]
    fn toggle_media(&self) {
        self.media_enabled.set(!self.media_enabled.get());
        if self.media_enabled.get() && !self.suppressed.get() {
            self.open_media();
        } else {
            self.close_media();
        }
        self.paint_layout(false);
        self.redraw();
    }
    #[cfg(feature = "gsmtc-media")]
    fn open_media(&self) {
        if self.media_enabled.get() && self.media_client.borrow().is_none() {
            let c = media::Client::open(self.window.get(), self.media_follow_windows.get());
            *self.media_view.borrow_mut() = c.as_ref().map_or_else(
                || Snapshot {
                    state: "Медиа недоступны. Выключи и включи снова",
                    ..Snapshot::default()
                },
                media::Client::read,
            );
            self.media_client.replace(c);
        }
        self.media_presented.set(0);
    }
    #[cfg(feature = "gsmtc-media")]
    fn close_media(&self) {
        self.media_client.borrow_mut().take();
        *self.media_view.borrow_mut() = Snapshot::default();
        self.media_presented.set(0);
    }
    #[cfg(feature = "gsmtc-media")]
    fn media_command(&self, generation: u64, action: Action) {
        if self.suppressed.get() || self.passthrough.get() {
            return;
        }
        if let Some(client) = self.media_client.borrow().as_ref() {
            let accepted = client.command(Request { generation, action });
            let mut view = self.media_view.borrow_mut();
            view.result = if accepted {
                "Ожидание ответа"
            } else {
                "Сессия изменена или недоступна"
            };
            view.actions = 0;
        }
        self.media_presented.set(0);
        self.redraw();
    }
    #[cfg(feature = "gsmtc-media")]
    fn media_select(&self, cookie: usize, req: Select) -> bool {
        if self.suppressed.get() || self.passthrough.get() {
            return false;
        }
        let accepted = self
            .media_client
            .borrow()
            .as_ref()
            .filter(|c| c.cookie == cookie)
            .is_some_and(|c| c.select(req));
        if !accepted && let Some(client) = self.media_client.borrow().as_ref() {
            client.refresh();
        }
        if accepted {
            // Remember intent across suppression. If an exact fixed COM object is dropped
            // on hide, resume into ChooseAgain, NEVER silently follow Windows current.
            self.media_follow_windows
                .set(req.choice == Choice::FollowWindows);
        }
        let mut v = self.media_view.borrow_mut();
        v.actions = 0;
        v.result = if accepted {
            "Ожидание выбора"
        } else {
            "Список изменился. Выберите снова"
        };
        drop(v);
        self.media_presented.set(0);
        self.redraw();
        accepted
    }
    fn announce_timer(&self) {
        let s = match self.focus.get() {
            Focus::Idle => "NEXORA Island",
            Focus::Running(_) => "NEXORA Island · Таймер запущен",
            Focus::Paused(_) => "NEXORA Island · Таймер на паузе",
            Focus::Done => "NEXORA Island · Время вышло",
        };
        unsafe { SetWindowTextW(self.window.get(), wide(s).as_ptr()) };
    }
    fn watch_foreground(&self) {
        let fg = unsafe { GetForegroundWindow() };
        if WATCHED_FOREGROUND.with(|v| v.get()) == fg {
            return;
        }
        let h = self.location_hook.replace(null_mut());
        if !h.is_null() {
            unsafe { UnhookWinEvent(h) };
        }
        WATCHED_FOREGROUND.with(|v| v.set(fg));
        if fg.is_null() || fg == self.window.get() {
            return;
        }
        let mut pid = 0u32;
        let tid = unsafe { super::GetWindowThreadProcessId(fg, &mut pid) };
        if pid != 0 && tid != 0 {
            self.location_hook.set(unsafe {
                SetWinEventHook(
                    0x800b,
                    0x800b,
                    null_mut(),
                    Some(foreground_event),
                    pid,
                    tid,
                    2,
                )
            });
        }
    }
    fn dpi(&self) -> u32 {
        let d = unsafe { GetDpiForWindow(self.window.get()) };
        if d == 0 { 96 } else { d.clamp(48, 768) }
    }
    fn dip(&self, v: i32) -> i32 {
        (v * (self.dpi() as i32) + 48) / 96
    }
    fn redraw(&self) {
        let w = self.window.get();
        if !w.is_null() {
            unsafe { InvalidateRect(w, null(), 0) };
        }
    }
    fn paint_layout(&self, force: bool) {
        if self.suppressed.get() {
            return;
        }
        let w = self.window.get();
        let t = self.curve.get().value(Instant::now());
        if monitor_info(self.mon.get()).is_none() {
            self.mon.set(unsafe { MonitorFromWindow(w, 1) });
        }
        let Some(info) = monitor_info(self.mon.get()) else {
            return;
        };
        let area = info.work;
        let width = self
            .dip((178. + 154. * t).round() as _)
            .min((area.r - area.l).max(1));
        let height = self
            .dip(
                (40. + ((if self.media_enabled() { 214. } else { 98. })
                    + f64::from(self.aurora_extra()))
                    * t)
                    .round() as _,
            )
            .min((area.b - area.t).max(1));
        let pad = self.dip(12);
        let mid = (area.l + area.r - width) / 2;
        let x = match self.position.get() {
            1 => area.l + pad,
            2 => area.r - width - pad,
            _ => mid,
        }
        .clamp(area.l, (area.r - width).max(area.l));
        let y = (area.t + pad).min(area.b - height);
        let size = (width, height);
        if force || self.size.get() != size {
            self.size.set(size);
            unsafe { SetWindowPos(w, -1isize as Raw, x, y, width, height, REPOSITION) };
            let rad = self.dip(36).min(height);
            let region = unsafe { CreateRoundRectRgn(0, 0, width + 1, height + 1, rad, rad) };
            if !region.is_null() && unsafe { SetWindowRgn(w, region, 1) } == 0 {
                unsafe { DeleteObject(region) };
            }
            self.redraw();
        }
    }
    fn target(&self) {
        let now = Instant::now();
        let c = self.curve.get().retarget(
            now,
            self.pinned.get() || self.hover.get(),
            self.no_motion.get() || self.system_reduced.get(),
        );
        self.curve.set(c);
        if c.to != 1. {
            self.aurora_presented.set(false);
        }
        let w = self.window.get();
        if c.animating(now) && !self.suppressed.get() {
            if unsafe { SetTimer(w, MOTION_TICK, 16, null_mut()) } == 0 {
                self.curve.set(c.retarget(now, c.to == 1., true));
            }
        } else {
            unsafe { KillTimer(w, MOTION_TICK) };
        }
        self.paint_layout(false);
        self.redraw();
    }
    fn arm_timer(&self) {
        let w = self.window.get();
        if matches!(self.focus.get(), Focus::Running(_)) && !self.suppressed.get() {
            if unsafe { SetTimer(w, FOCUS_TICK, 1000, null_mut()) } == 0 {
                self.focus
                    .set(self.focus.get().apply(Instant::now(), FocusCommand::Pause));
            }
        } else {
            unsafe { KillTimer(w, FOCUS_TICK) };
        }
    }
    fn focus_pointer_available(&self, w: Raw) -> bool {
        !w.is_null()
            && self.window.get() == w
            && !self.suppressed.get()
            && !self.passthrough.get()
            && unsafe { IsWindowVisible(w) } != 0
    }
    fn dispatch_focus_pointer(&self, w: Raw, id: u32) {
        if self.focus_pointer_available(w)
            && let Some(command) = FocusCommand::from_menu(id)
        {
            self.set_focus(command);
        }
    }
    fn set_focus(&self, command: FocusCommand) {
        let before = self.focus.get();
        let after = before.apply(Instant::now(), command);
        if after == before {
            return;
        }
        self.focus.set(after);
        self.arm_timer();
        self.announce_timer();
        self.redraw();
    }
    fn volume_permitted(&self, w: Raw) -> bool {
        !w.is_null()
            && self.window.get() == w
            && !self.suppressed.get()
            && !self.suspended.get()
            && unsafe { IsWindowVisible(w) } != 0
            && unsafe { GetWindowLongPtrW(w, -21) } == self as *const Data as isize
    }
    fn next_volume_revision(&self) -> u64 {
        let next = self.volume_revision.get().wrapping_add(1);
        self.volume_revision.set(next);
        next
    }
    fn capture_volume(&self) -> VolumeView {
        let w = self.window.get();
        let revision = self.next_volume_revision();
        let mut snapshot = if self.volume_permitted(w) {
            volume::query()
        } else {
            None
        };
        // COM may pump messages on this STA. Do not retain a stale result if
        // the owner closed/hid/reopened the Island during that explicit read.
        if self.volume_revision.get() != revision || !self.volume_permitted(w) {
            snapshot = None
        }
        VolumeView {
            revision,
            snapshot,
            previous: self.volume_outcome.get(),
        }
    }
    fn dispatch_volume(&self, w: Raw, view: VolumeView, command: VolumeCommand, pointer: bool) {
        let permitted =
            || self.volume_permitted(w) && (!pointer || self.focus_pointer_available(w));
        if self.volume_revision.get() != view.revision || !permitted() {
            return;
        }
        let Some(expected) = view.snapshot else {
            return;
        };
        if command.change(expected.state).is_none() {
            return;
        }
        let consumed = self.next_volume_revision();
        let outcome = volume::apply(&expected, command, || {
            self.volume_revision.get() == consumed && permitted()
        });
        if self.volume_revision.get() == consumed && permitted() {
            self.volume_outcome.set(Some(outcome))
        }
    }
    fn visibility(&self) {
        self.watch_foreground();
        let w = self.window.get();
        let hide = self.suspended.get() || self.game.get() || full_foreground(w, self.mon.get());
        let changed = self.suppressed.replace(hide) != hide;
        if changed {
            self.next_volume_revision();
        }
        if hide {
            self.aurora_presented.set(false);
            if changed {
                self.hover.set(false);
                #[cfg(feature = "gsmtc-media")]
                self.close_media();
                unsafe {
                    KillTimer(w, MOTION_TICK);
                    KillTimer(w, FOCUS_TICK);
                    ShowWindow(w, 0)
                };
            }
            return;
        }
        if changed {
            #[cfg(feature = "gsmtc-media")]
            self.open_media();
            self.focus.set(self.focus.get().tick(Instant::now()));
            self.arm_timer();
            self.announce_timer();
            self.target();
            self.paint_layout(true);
        }
    }
}

// Shared paint and hit bounds in device-independent units.
const CANCEL_X: i32 = 144;
const OPTIONS_X: i32 = 232;

/// The tray may run a nested modal message loop. Fence its menu to the actual Instance,
/// even if its HWND value is later recycled. Weak does not prolong the Island lifetime.
pub(super) struct FocusMenu {
    state: Focus,
    target: Weak<Data>,
}
impl FocusMenu {
    pub(super) fn state(&self) -> Focus {
        self.state
    }
    pub(super) fn dispatch(self, command: FocusCommand) {
        if !self.state.allows(command) {
            return;
        }
        if let Some(data) = self.target.upgrade() {
            let w = data.window.get();
            if !w.is_null()
                && unsafe { GetWindowLongPtrW(w, -21) } == (&*data as *const Data as isize)
            {
                // Tray is an explicit keyboard-accessible path, intentionally usable even
                // with click-through or hidden Island. The deadline is rechecked here.
                data.set_focus(command);
            }
        }
    }
}

pub(super) struct VolumeView {
    revision: u64,
    snapshot: Option<VolumeSnapshot>,
    previous: Option<VolumeOutcome>,
}
/// Captured weak lifetime before entering a native modal tray menu. COM reads
/// occur only after the parent releases its RefCell borrow.
pub(super) struct VolumeMenu {
    target: Weak<Data>,
    view: Option<VolumeView>,
}
impl VolumeMenu {
    pub(super) fn capture(&mut self) {
        self.view = self.target.upgrade().map(|d| d.capture_volume());
    }
    pub(super) fn view(&self) -> Option<&VolumeView> {
        self.view.as_ref()
    }
    pub(super) fn dispatch(self, command: VolumeCommand) {
        if let Some(data) = self.target.upgrade()
            && let Some(view) = self.view
        {
            data.dispatch_volume(data.window.get(), view, command, false);
        }
    }
}

pub(in crate::tray) struct Island {
    data: Rc<Data>,
}
impl Island {
    pub(in crate::tray) fn open(standalone: bool) -> Option<Self> {
        Self::open_with_aurora(standalone, None)
    }
    pub(in crate::tray) fn open_with_aurora(
        standalone: bool,
        aurora_route: Option<Weak<dyn AuroraRoute>>,
    ) -> Option<Self> {
        static REG: OnceLock<bool> = OnceLock::new();
        let module = unsafe { GetModuleHandleW(null()) };
        let class = wide(CLASS);
        if !*REG.get_or_init(|| {
            let c = Class {
                style: 0,
                callback: Some(proc),
                cls_extra: 0,
                wnd_extra: 0,
                module,
                icon: null_mut(),
                cursor: unsafe { LoadCursorW(null_mut(), 32512usize as _) },
                background: null_mut(),
                menu: null(),
                name: class.as_ptr(),
            };
            unsafe { RegisterClassW(&c) != 0 }
        }) {
            return None;
        }
        let singleton = Instance::acquire()?;
        let prior = unsafe { SetThreadDpiAwarenessContext(PMV2 as Raw) };
        let mut pt = Point::default();
        unsafe { GetCursorPos(&mut pt) };
        let mon = unsafe { MonitorFromPoint(pt, 1) };
        let info = monitor_info(mon);
        let (x, y) = info.as_ref().map_or((0, 0), |i| (i.work.l, i.work.t));
        let w = unsafe {
            CreateWindowExW(
                0x0808_0080,
                class.as_ptr(),
                wide("NEXORA Island").as_ptr(),
                0x8000_0000,
                x,
                y,
                1,
                1,
                null_mut(),
                null_mut(),
                module,
                null_mut(),
            )
        };
        if !prior.is_null() {
            unsafe { SetThreadDpiAwarenessContext(prior) };
        }
        if w.is_null() {
            return None;
        }
        if unsafe { SetLayeredWindowAttributes(w, 0, 255, 2) } == 0 {
            unsafe { DestroyWindow(w) };
            return None;
        }
        let data = Rc::new(Data {
            singleton: RefCell::new(Some(singleton)),
            location_hook: Cell::new(null_mut()),
            passthrough: Cell::new(false),
            window: Cell::new(w),
            mon: Cell::new(mon),
            hook: Cell::new(null_mut()),
            pinned: Cell::new(false),
            hover: Cell::new(false),
            no_motion: Cell::new(false),
            system_reduced: Cell::new(os_reduced()),
            suppressed: Cell::new(true),
            game: Cell::new(false),
            suspended: Cell::new(false),
            position: Cell::new(0),
            curve: Cell::new(Transition {
                start: Instant::now(),
                from: 0.,
                to: 0.,
            }),
            focus: Cell::new(Focus::Idle),
            volume_revision: Cell::new(0),
            volume_outcome: Cell::new(None),
            power: RefCell::new(sample_power()),
            size: Cell::new((0, 0)),
            standalone,
            aurora_route,
            aurora_presented: Cell::new(false),
            aurora_result: Cell::new(RouteResult::Ready),
            #[cfg(feature = "gsmtc-media")]
            media_enabled: Cell::new(false),
            #[cfg(feature = "gsmtc-media")]
            media_follow_windows: Cell::new(true),
            #[cfg(feature = "gsmtc-media")]
            media_client: RefCell::new(None),
            #[cfg(feature = "gsmtc-media")]
            media_view: RefCell::new(Snapshot::default()),
            #[cfg(feature = "gsmtc-media")]
            media_presented: Cell::new(0),
        });
        // HWND holds its own strong ref until WM_NCDESTROY. A failed DestroyWindow in
        // Island::drop must never turn GWLP_USERDATA into a dangling pointer.
        let ptr = Rc::into_raw(Rc::clone(&data)) as isize;
        unsafe { SetWindowLongPtrW(w, -21, ptr) };
        if unsafe { GetWindowLongPtrW(w, -21) } != ptr {
            unsafe {
                drop(Rc::from_raw(ptr as *const Data));
                DestroyWindow(w)
            };
            return None;
        }
        // No in-process injection: OUTOFCONTEXT, event only (foreground change), no window titles.
        EVENT_WINDOW.with(|v| v.set(w));
        let hook = unsafe { SetWinEventHook(3, 3, null_mut(), Some(foreground_event), 0, 0, 0) };
        if hook.is_null() {
            EVENT_WINDOW.with(|v| v.set(null_mut()));
            unsafe {
                if SetWindowLongPtrW(w, -21, 0) == ptr {
                    drop(Rc::from_raw(ptr as *const Data));
                }
                DestroyWindow(w)
            };
            return None;
        }
        data.hook.set(hook);
        data.visibility();
        Some(Self { data })
    }
    pub(in crate::tray) fn live(&self) -> bool {
        !self.data.window.get().is_null()
    }
    pub(in crate::tray) fn toggle_pin(&self) {
        self.data.pinned.set(!self.data.pinned.get());
        self.data.target();
    }
    fn focus(&self) -> Focus {
        self.data.focus.get().tick(Instant::now())
    }
    pub(super) fn focus_menu(&self) -> FocusMenu {
        FocusMenu {
            state: self.focus(),
            target: Rc::downgrade(&self.data),
        }
    }
    pub(super) fn volume_menu(&self) -> VolumeMenu {
        VolumeMenu {
            target: Rc::downgrade(&self.data),
            view: None,
        }
    }
    #[cfg(feature = "gsmtc-media")]
    pub(in crate::tray) fn toggle_media(&self) {
        self.data.toggle_media();
    }
    pub(in crate::tray) fn hide_for_game(&self, value: bool) {
        self.data.game.set(value);
        self.data.visibility();
    }
    pub(in crate::tray) fn pass_through(&self) {
        let w = self.data.window.get();
        if w.is_null() {
            return;
        }
        self.data.next_volume_revision();
        let old = unsafe { GetWindowLongPtrW(w, -20) };
        let next = if old & 0x20 == 0 {
            old | 0x20
        } else {
            old & !0x20
        };
        unsafe {
            SetWindowLongPtrW(w, -20, next);
            SetWindowPos(w, null_mut(), 0, 0, 0, 0, 0x37)
        };
        self.data
            .passthrough
            .set(unsafe { GetWindowLongPtrW(w, -20) } & 0x20 != 0);
        self.data.aurora_presented.set(false);
        if self.data.passthrough.get() {
            self.data.hover.set(false);
            self.data.target();
        } else {
            self.data.redraw();
        }
    }
    pub(in crate::tray) fn reduced(&self) {
        self.data.no_motion.set(!self.data.no_motion.get());
        self.data.target();
    }
    pub(in crate::tray) fn move_anchor(&self) {
        self.data.position.set((self.data.position.get() + 1) % 3);
        self.data.paint_layout(true);
    }
    pub(in crate::tray) fn move_monitor(&self) {
        let mut pt = Point::default();
        if unsafe { GetCursorPos(&mut pt) } != 0 {
            self.data.mon.set(unsafe { MonitorFromPoint(pt, 1) });
            self.data.visibility();
            self.data.paint_layout(true);
        }
    }
}
impl Drop for Island {
    fn drop(&mut self) {
        let w = self.data.window.get();
        if !w.is_null()
            && unsafe { IsWindow(w) } != 0
            && unsafe { GetWindowLongPtrW(w, -21) } == (&*self.data as *const Data as isize)
        {
            unsafe { DestroyWindow(w) };
        }
    }
}

unsafe extern "system" fn proc(w: Raw, m: u32, a: usize, b: isize) -> isize {
    let answer = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| {
        let ptr = unsafe { GetWindowLongPtrW(w, -21) } as *const Data;
        if ptr.is_null() {
            return None;
        }
        unsafe { Rc::increment_strong_count(ptr) };
        let held = unsafe { Rc::from_raw(ptr) };
        let d = &*held;
        match m {
            0x21 => Some(3), // WM_MOUSEACTIVATE: do not activate or discard the click
            0x14 => Some(1),
            0x0f => {
                paint::paint_window(w, d);
                Some(0)
            }
            0x317 if b & 4 != 0 => {
                if a != 0 {
                    paint::render(a as Raw, w, d);
                }
                Some(0)
            }
            0x318 => {
                if a != 0 {
                    paint::render(a as Raw, w, d);
                }
                Some(0)
            }
            0x200 => {
                if !d.passthrough.get() && !d.hover.get() {
                    let mut t = Track {
                        size: size_of::<Track>() as _,
                        flags: 2,
                        window: w,
                        delay: 0,
                    };
                    if unsafe { TrackMouseEvent(&mut t) } != 0 {
                        d.hover.set(true);
                        d.target();
                    }
                }
                Some(0)
            }
            0x2a3 => {
                d.hover.set(false);
                d.target();
                Some(0)
            }
            0x202 => {
                let y = (b >> 16) as i16 as i32;
                let x = b as i16 as i32;
                if d.aurora_route.is_some() && y >= d.dip(134) && y < d.dip(172) {
                    let mut area = Rect::default();
                    if d.aurora_presented.get()
                        && d.curve.get().to == 1.
                        && !d.passthrough.get()
                        && !d.suppressed.get()
                        && unsafe { IsWindowVisible(w) } != 0
                        && unsafe { GetClientRect(w, &mut area) } != 0
                        && area.r >= d.dip(317)
                        && area.b >= d.dip(164)
                        && x >= d.dip(15)
                        && x < d.dip(317)
                        && y < d.dip(164)
                    {
                        d.request_aurora();
                    }
                    return Some(0);
                }
                #[cfg(feature = "gsmtc-media")]
                if d.media_enabled.get() && y >= d.dip(134 + d.aurora_extra()) {
                    if y >= d.dip(140 + d.aurora_extra())
                        && y < d.dip(159 + d.aurora_extra())
                        && x >= d.dip(242)
                        && x < d.dip(315)
                        && d.media_presented.get() != 0
                    {
                        media_popup(w, d);
                        return Some(0);
                    }
                    if y >= d.dip(207 + d.aurora_extra())
                        && y < d.dip(234 + d.aurora_extra())
                        && d.media_presented.get() != 0
                    {
                        let v = d.media_view.borrow();
                        let action = if x >= d.dip(18) && x < d.dip(108) {
                            Some(Action::Previous)
                        } else if x >= d.dip(120) && x < d.dip(210) {
                            v.actions()
                                .find(|a| matches!(a, Action::Play | Action::Pause))
                        } else if x >= d.dip(222) && x < d.dip(314) {
                            Some(Action::Next)
                        } else {
                            None
                        };
                        let req = action.filter(|&action| {
                            v.accepts(Request {
                                generation: d.media_presented.get(),
                                action,
                            })
                        });
                        drop(v);
                        if let Some(action) = req {
                            d.media_command(d.media_presented.get(), action);
                        }
                    }
                    return Some(0);
                }
                if d.curve.get().to == 1. && y >= d.dip(95) {
                    let mut area = Rect::default();
                    if d.focus_pointer_available(w)
                        && unsafe { GetClientRect(w, &mut area) } != 0
                        && area.r >= d.dip(317)
                        && area.b >= d.dip(126)
                        && x >= d.dip(15)
                        && x < d.dip(317)
                        && y >= d.dip(98)
                        && y < d.dip(126)
                    {
                        if x >= d.dip(OPTIONS_X) {
                            focus_popup(w, d);
                        } else if x >= d.dip(CANCEL_X) && d.focus.get().allows(FocusCommand::Cancel)
                        {
                            d.set_focus(FocusCommand::Cancel);
                        } else {
                            d.set_focus(d.focus.get().primary());
                        }
                    }
                } else {
                    d.pinned.set(!d.pinned.get());
                    d.target();
                }
                Some(0)
            }
            0x205 => {
                popup(w, d);
                Some(0)
            }
            0x113 if a == MOTION_TICK => {
                let c = d.curve.get();
                if !c.animating(Instant::now()) {
                    unsafe { KillTimer(w, MOTION_TICK) };
                }
                d.paint_layout(false);
                Some(0)
            }
            0x113 if a == FOCUS_TICK => {
                // KillTimer does not discard an already queued WM_TIMER.
                if !d.suppressed.get()
                    && let Focus::Running(_) = d.focus.get()
                {
                    let next = d.focus.get().tick(Instant::now());
                    if next == Focus::Done {
                        d.focus.set(next);
                        d.arm_timer();
                        d.announce_timer();
                    }
                    d.redraw();
                }
                Some(0)
            }
            #[cfg(feature = "gsmtc-media")]
            media::UPDATED => {
                if let Some(c) = d.media_client.borrow().as_ref().filter(|c| c.cookie == a) {
                    *d.media_view.borrow_mut() = c.read();
                    d.media_presented.set(0);
                    d.redraw();
                }
                Some(0)
            }
            CHECK_FOREGROUND => {
                REFRESH_QUEUED.with(|q| q.set(false));
                d.visibility();
                Some(0)
            }
            0x0218 => {
                match a {
                    4 => d.suspended.set(true),
                    7 | 18 => d.suspended.set(false),
                    _ => {}
                };
                *d.power.borrow_mut() = sample_power();
                d.visibility();
                d.redraw();
                Some(1)
            }
            0x02e0 | 0x007e | 0x001a => {
                d.system_reduced.set(os_reduced());
                d.visibility();
                d.target();
                d.paint_layout(true);
                Some(0)
            }
            0x10 => {
                unsafe { DestroyWindow(w) };
                Some(0)
            }
            0x82 => {
                #[cfg(feature = "gsmtc-media")]
                d.close_media();
                let lh = d.location_hook.replace(null_mut());
                if !lh.is_null() {
                    unsafe { UnhookWinEvent(lh) };
                }
                WATCHED_FOREGROUND.with(|v| v.set(null_mut()));
                REFRESH_QUEUED.with(|v| v.set(false));
                let hook = d.hook.replace(null_mut());
                if !hook.is_null() {
                    unsafe { UnhookWinEvent(hook) };
                }
                EVENT_WINDOW.with(|v| {
                    if v.get() == w {
                        v.set(null_mut());
                    }
                });
                d.window.set(null_mut());
                d.singleton.borrow_mut().take();
                // Drop only the strong ref actually removed from this HWND. The temporary
                // proc ref remains valid throughout the non-client destruction callback.
                if unsafe { SetWindowLongPtrW(w, -21, 0) } == ptr as isize {
                    unsafe { drop(Rc::from_raw(ptr)) };
                }
                if d.standalone {
                    unsafe { PostQuitMessage(0) };
                }
                None
            }
            _ => None,
        }
    }));
    if let Ok(Some(v)) = answer {
        v
    } else {
        unsafe { DefWindowProcW(w, m, a, b) }
    }
}
// A native HMENU is keyboard-navigable and exposed to Win32 accessibility clients.
// No timers, callbacks, network or audio are created by the menu.
fn make_focus_menu(focus: Focus) -> Raw {
    use super::{AppendMenuW, CreatePopupMenu, DestroyMenu};
    let menu = unsafe { CreatePopupMenu() };
    if !menu.is_null()
        && !FocusCommand::ENTRIES
            .iter()
            .filter(|(cmd, _)| focus.allows(*cmd))
            .all(|(cmd, text)| unsafe {
                AppendMenuW(menu, 0, *cmd as usize, wide(text).as_ptr()) != 0
            })
    {
        unsafe { DestroyMenu(menu) };
        return null_mut();
    }
    menu
}
pub(super) fn append_focus_menu(parent: Raw, focus: Focus) -> bool {
    use super::{AppendMenuW, DestroyMenu};
    let sub = make_focus_menu(focus);
    if sub.is_null() {
        return false;
    }
    // A successful MF_POPUP append transfers the submenu to its parent.
    if unsafe { AppendMenuW(parent, 0x10, sub as usize, wide("Фокус-таймер").as_ptr()) } == 0
    {
        unsafe { DestroyMenu(sub) };
        return false;
    }
    true
}
fn focus_popup(w: Raw, d: &Data) {
    use super::{DestroyMenu, TrackPopupMenuEx};
    if !d.focus_pointer_available(w) {
        return;
    }
    let menu = make_focus_menu(d.focus.get().tick(Instant::now()));
    if menu.is_null() {
        return;
    }
    let mut cursor = Point::default();
    let id = if unsafe { GetCursorPos(&mut cursor) } != 0 {
        unsafe { TrackPopupMenuEx(menu, 0x0102, cursor.x, cursor.y, w, null_mut()) }
    } else {
        0
    };
    unsafe { DestroyMenu(menu) };
    d.dispatch_focus_pointer(w, id);
}
/// Native HMENU supports keyboard navigation; no live readings or control
/// callbacks exist outside the explicit menu opening and selection.
pub(super) fn append_volume_menu(parent: Raw, view: Option<&VolumeView>) -> bool {
    use super::{AppendMenuW, CreatePopupMenu, DestroyMenu};
    let sub = unsafe { CreatePopupMenu() };
    if sub.is_null() {
        return false;
    }
    let state = view.and_then(|v| v.snapshot.as_ref()).map(|v| v.state);
    let name = state
        .map(|s| s.label())
        .unwrap_or_else(|| "Громкость Windows недоступна".into());
    let ready = unsafe { AppendMenuW(sub, 1, 0, wide(&name).as_ptr()) } != 0
        && VolumeCommand::ENTRIES.iter().all(|(c, title)| unsafe {
            AppendMenuW(
                sub,
                if state.and_then(|s| c.change(s)).is_some() {
                    0
                } else {
                    1
                },
                *c as usize,
                wide(title).as_ptr(),
            ) != 0
        })
        && view.and_then(|v| v.previous).is_none_or(|outcome| unsafe {
            AppendMenuW(
                sub,
                1,
                0,
                wide(&format!("Ранее: {}", outcome.label())).as_ptr(),
            ) != 0
        });
    if !ready
        || unsafe {
            AppendMenuW(
                parent,
                0x10,
                sub as usize,
                wide("Громкость Windows").as_ptr(),
            )
        } == 0
    {
        unsafe { DestroyMenu(sub) };
        return false;
    }
    true
}
fn popup(w: Raw, d: &Data) {
    use super::{AppendMenuW, CreatePopupMenu, DestroyMenu, TrackPopupMenuEx};
    if !d.focus_pointer_available(w) {
        return;
    }
    let mut volume_view = Some(d.capture_volume());
    if !d.focus_pointer_available(w) {
        return;
    }
    let menu = unsafe { CreatePopupMenu() };
    if menu.is_null() {
        return;
    }
    let mut cursor = Point::default();
    let entries = [
        (
            1,
            if d.pinned.get() {
                "Свернуть"
            } else {
                "Закрепить раскрытым"
            },
        ),
        (3, "Сменить положение"),
        (4, "Уменьшить движение"),
        (5, "Закрыть Island"),
        #[cfg(feature = "gsmtc-media")]
        (
            6,
            if d.media_enabled.get() {
                "Отключить медиа"
            } else {
                "Показывать медиа Windows"
            },
        ),
    ];
    let ready = d.focus_pointer_available(w)
        && append_focus_menu(menu, d.focus.get().tick(Instant::now()))
        && append_volume_menu(menu, volume_view.as_ref())
        && entries.iter().all(|(id, text)| unsafe {
            AppendMenuW(
                menu,
                if *id == 4 && d.no_motion.get() { 8 } else { 0 },
                *id,
                wide(text).as_ptr(),
            ) != 0
        });
    #[cfg(feature = "gsmtc-media")]
    let ready = ready
        && (!d.media_enabled.get()
            || d.media_view.borrow().generation == 0
            || unsafe {
                AppendMenuW(menu, 0, 7, wide("Выбрать медиасессию…").as_ptr()) != 0
            });
    let cmd = if ready && unsafe { GetCursorPos(&mut cursor) } != 0 {
        unsafe { TrackPopupMenuEx(menu, 0x0102, cursor.x, cursor.y, w, null_mut()) }
    } else {
        0
    };
    unsafe { DestroyMenu(menu) };
    if !d.focus_pointer_available(w) {
        return;
    }
    match cmd {
        1 => {
            d.pinned.set(!d.pinned.get());
            d.target()
        }
        3 => {
            d.position.set((d.position.get() + 1) % 3);
            d.paint_layout(true)
        }
        4 => {
            d.no_motion.set(!d.no_motion.get());
            d.target()
        }
        5 => {
            unsafe { PostMessageW(w, 0x10, 0, 0) };
        }
        #[cfg(feature = "gsmtc-media")]
        6 => d.toggle_media(),
        #[cfg(feature = "gsmtc-media")]
        7 => media_popup(w, d),
        id if VolumeCommand::from_menu(id).is_some() => {
            if let Some(command) = VolumeCommand::from_menu(id)
                && let Some(view) = volume_view.take()
            {
                d.dispatch_volume(w, view, command, true)
            }
        }
        id => d.dispatch_focus_pointer(w, id),
    }
}

/// Native local menu. We hold only a bounded copy of display data across TrackPopupMenuEx;
/// the generation/cookie must still be exact when the returned selection is committed.
#[cfg(feature = "gsmtc-media")]
fn media_popup(w: Raw, d: &Data) {
    use super::{AppendMenuW, CreatePopupMenu, DestroyMenu, TrackPopupMenuEx};
    if d.suppressed.get() || d.passthrough.get() {
        return;
    }
    let view = d.media_view.borrow().clone();
    let Some(cookie) = d.media_client.borrow().as_ref().map(|c| c.cookie) else {
        return;
    };
    if view.generation == 0 {
        return;
    }
    let menu = unsafe { CreatePopupMenu() };
    if menu.is_null() {
        return;
    }
    let flags = if view.mode == Mode::FollowWindows {
        8
    } else {
        0
    };
    let mut ready = unsafe {
        AppendMenuW(
            menu,
            flags,
            1,
            wide("Следовать текущей сессии Windows").as_ptr(),
        ) != 0
    };
    if view.list_known {
        for row in view.listed.iter().take(MAX_SESSIONS) {
            ready &= unsafe {
                AppendMenuW(
                    menu,
                    if row.selected && view.mode == Mode::Fixed {
                        8
                    } else {
                        0
                    },
                    10 + row.id as usize,
                    wide(&row.label()).as_ptr(),
                ) != 0
            };
        }
        if view.listed.is_empty() {
            ready &= unsafe {
                AppendMenuW(menu, 1, 0, wide("Нет медиасессий").as_ptr()) != 0
            };
        }
        if view.current_unmapped {
            ready &= unsafe {
                AppendMenuW(menu, 1, 0, wide("Текущая сессия не сопоставлена").as_ptr()) != 0
            };
        }
        if view.truncated {
            ready &= unsafe {
                AppendMenuW(
                    menu,
                    1,
                    0,
                    wide("Показаны первые 8 сессий Windows").as_ptr(),
                ) != 0
            };
        }
    } else {
        ready &= unsafe {
            AppendMenuW(
                menu,
                1,
                0,
                wide("Список недоступен или обновляется").as_ptr(),
            ) != 0
        };
    }
    let mut cursor = Point::default();
    let cmd = if ready && unsafe { GetCursorPos(&mut cursor) } != 0 {
        unsafe { TrackPopupMenuEx(menu, 0x0102, cursor.x, cursor.y, w, null_mut()) }
    } else {
        0
    };
    unsafe { DestroyMenu(menu) };
    if d.window.get() != w {
        return;
    }
    let choice = match cmd {
        1 => Some(Choice::FollowWindows),
        10..=17 => Some(Choice::Session((cmd - 10) as u8)),
        _ => None,
    };
    if let Some(choice) = choice {
        let req = Select {
            generation: view.generation,
            choice,
        };
        if view.accepts_selection(req) {
            d.media_select(cookie, req);
        }
    }
}

pub(in crate::tray) fn standalone() -> u8 {
    let Some(_island) = Island::open(true) else {
        return 2;
    };
    let mut msg: Msg = unsafe { zeroed() };
    loop {
        let result = unsafe { GetMessageW(&mut msg, null_mut(), 0, 0) };
        if result <= 0 {
            return if result == 0 { 0 } else { 2 };
        }
        unsafe {
            TranslateMessage(&msg);
            DispatchMessageW(&msg)
        };
    }
}

#[cfg(test)]
mod hosted_qualification {
    use super::*;
    #[link(name = "user32")]
    unsafe extern "system" {
        fn WindowFromPoint(pt: Point) -> Raw;
        fn SendMessageW(w: Raw, message: u32, a: usize, b: isize) -> isize;
        fn UpdateWindow(w: Raw) -> i32;
    }
    #[test]
    #[ignore = "explicit hosted Windows HWND only"]
    fn native_owner_hit_test_and_release() {
        assert_eq!(
            std::env::var("RUNNER_ENVIRONMENT").as_deref(),
            Ok("github-hosted")
        );
        assert_eq!(std::env::var("GITHUB_ACTIONS").as_deref(), Ok("true"));
        assert_eq!(
            std::env::var("NEXORA_ISLAND_HOSTED_HWND").as_deref(),
            Ok("1")
        );
        let foreground = unsafe { GetForegroundWindow() };
        let island = Island::open(false).expect("opt-in tray-owned Island");
        let w = island.data.window.get();
        let mut pid = 0;
        assert!(
            !w.is_null() && unsafe { super::super::GetWindowThreadProcessId(w, &mut pid) } != 0
        );
        assert_eq!(pid, std::process::id());
        assert!(island.live());
        assert_ne!(unsafe { IsWindowVisible(w) }, 0);
        assert_eq!(
            unsafe { GetWindowLongPtrW(w, -20) } & 0x0808_0080,
            0x0808_0080
        );
        let hit = || {
            let mut rect = Rect::default();
            assert_ne!(unsafe { GetWindowRect(w, &mut rect) }, 0);
            let pt = Point {
                x: (rect.l + rect.r) / 2,
                y: (rect.t + rect.b) / 2,
            };
            unsafe { WindowFromPoint(pt) }
        };
        assert_eq!(
            hit(),
            w,
            "owned center should be a normal hit target initially"
        );
        island.pass_through();
        assert_ne!(unsafe { GetWindowLongPtrW(w, -20) } & 0x20, 0);
        assert_ne!(
            hit(),
            w,
            "layered transparent Island must yield the actual hit target"
        );
        island.pass_through();
        assert_eq!(hit(), w, "tray restores pointer interaction");
        island.reduced();
        island.toggle_pin();
        assert_eq!(island.data.curve.get().value(Instant::now()), 1.0);
        island.focus_menu().dispatch(FocusCommand::Five);
        assert!(matches!(island.data.focus.get(), Focus::Running(_)));
        island.hide_for_game(true);
        assert_eq!(unsafe { IsWindowVisible(w) }, 0);
        island.hide_for_game(false);
        assert_ne!(unsafe { IsWindowVisible(w) }, 0);
        assert_eq!(unsafe { GetForegroundWindow() }, foreground);
        drop(island);
        assert_eq!(unsafe { IsWindow(w) }, 0);
        let reopened =
            Island::open(false).expect("same tray thread can reopen after owned teardown");
        assert!(reopened.live());
        drop(reopened);
    }

    #[test]
    #[ignore = "explicit hosted Windows HWND only"]
    fn native_focus_owned_menu_and_countdown() {
        use super::super::{CreatePopupMenu, DestroyMenu};
        use FocusCommand::*;
        #[link(name = "user32")]
        unsafe extern "system" {
            fn PeekMessageW(msg: *mut Msg, w: Raw, min: u32, max: u32, flags: u32) -> i32;
            fn GetSubMenu(menu: Raw, pos: i32) -> Raw;
            fn GetMenuItemCount(menu: Raw) -> i32;
            fn GetMenuItemID(menu: Raw, pos: i32) -> u32;
            fn GetWindowTextW(w: Raw, text: *mut u16, max: i32) -> i32;
            fn ValidateRect(w: Raw, rect: *const Rect) -> i32;
            fn GetUpdateRect(w: Raw, rect: *mut Rect, erase: i32) -> i32;
        }
        assert_eq!(
            std::env::var("RUNNER_ENVIRONMENT").as_deref(),
            Ok("github-hosted")
        );
        assert_eq!(std::env::var("GITHUB_ACTIONS").as_deref(), Ok("true"));
        assert_eq!(
            std::env::var("NEXORA_ISLAND_HOSTED_HWND").as_deref(),
            Ok("1")
        );
        let foreground = unsafe { GetForegroundWindow() };
        let island = Island::open(false).expect("owned HWND");
        let d = &island.data;
        let w = d.window.get();
        let mut pid = 0;
        assert_ne!(
            unsafe { super::super::GetWindowThreadProcessId(w, &mut pid) },
            0
        );
        assert_eq!(pid, std::process::id());
        island.reduced();
        island.toggle_pin();
        let click = || {
            let pt = (d.dip(108) as isize) << 16 | d.dip(85) as isize;
            unsafe { SendMessageW(w, 0x202, 0, pt) };
        };
        let name = || {
            let mut s = [0u16; 128];
            let n = unsafe { GetWindowTextW(w, s.as_mut_ptr(), s.len() as i32) };
            assert!(n > 0);
            String::from_utf16(&s[..n as usize]).unwrap()
        };
        // Query actual native menu objects, rather than proving IDs exist only in Rust.
        let menu = || {
            let parent = unsafe { CreatePopupMenu() };
            assert!(!parent.is_null());
            assert!(append_focus_menu(parent, island.focus()));
            let sub = unsafe { GetSubMenu(parent, 0) };
            assert!(!sub.is_null());
            let n = unsafe { GetMenuItemCount(sub) };
            let commands: Vec<_> = (0..n)
                .map(|p| FocusCommand::from_menu(unsafe { GetMenuItemID(sub, p) }).unwrap())
                .collect();
            assert_ne!(unsafe { DestroyMenu(parent) }, 0);
            commands
        };
        assert_eq!(menu(), [Five, Fifteen, TwentyFive, FortyFive]);
        click();
        assert!(matches!(d.focus.get(), Focus::Running(_)));
        assert_eq!(menu(), [Pause, Cancel]);
        click();
        let paused = d.focus.get();
        assert!(matches!(paused, Focus::Paused(_)));
        assert!(name().contains("на паузе"));
        assert_eq!(menu(), [Resume, Cancel]);
        let menu_resume = island.focus_menu();
        island.hide_for_game(true);
        assert_eq!(unsafe { IsWindowVisible(w) }, 0);
        // Delivery after the context menu opened but the Island became suppressed.
        d.dispatch_focus_pointer(w, Resume as u32);
        click();
        assert_eq!(d.focus.get(), paused);
        // The separate explicit tray remains usable; a hidden Island never catches clicks.
        menu_resume.dispatch(Resume);
        assert!(matches!(d.focus.get(), Focus::Running(_)));
        island.focus_menu().dispatch(Pause);
        let paused = d.focus.get();
        island.hide_for_game(false);
        assert_eq!(d.focus.get(), paused);
        island.pass_through();
        d.dispatch_focus_pointer(w, Resume as u32);
        assert_eq!(d.focus.get(), paused);
        island.pass_through();
        click();
        assert!(matches!(d.focus.get(), Focus::Running(_)));
        island.focus_menu().dispatch(Cancel);
        for (command, seconds) in [
            (Five, 300),
            (Fifteen, 900),
            (TwentyFive, 1500),
            (FortyFive, 2700),
        ] {
            let picked = menu().into_iter().find(|c| *c == command).unwrap();
            island.focus_menu().dispatch(picked);
            let remain = island.focus().remaining(Instant::now()).unwrap();
            assert!((seconds - 2..=seconds).contains(&remain));
            island.focus_menu().dispatch(Cancel);
        }
        // User entry starts a real OS timer. Advance only the test-owned deadline;
        // observe its actual queued WM_TIMER without sleeping for 5 minutes.
        click();
        assert!(matches!(d.focus.get(), Focus::Running(_)));
        d.focus.set(Focus::Running(Instant::now()));
        let bound = Instant::now() + std::time::Duration::from_secs(8);
        let mut got_os_tick = false;
        while Instant::now() < bound {
            let mut msg: Msg = unsafe { zeroed() };
            if unsafe { PeekMessageW(&mut msg, w, 0x113, 0x113, 1) } != 0 && msg.w == FOCUS_TICK {
                unsafe { DispatchMessageW(&msg) };
                got_os_tick = true;
                break;
            }
            std::thread::sleep(std::time::Duration::from_millis(16));
        }
        assert!(
            got_os_tick,
            "real timer message not observed on owned window"
        );
        assert_eq!(island.focus(), Focus::Done);
        assert!(name().contains("Время вышло"));
        assert_eq!(menu(), [Five, Fifteen, TwentyFive, FortyFive, Dismiss]);
        assert_ne!(unsafe { ValidateRect(w, null()) }, 0);
        unsafe { SendMessageW(w, 0x113, FOCUS_TICK, 0) };
        assert_eq!(
            unsafe { GetUpdateRect(w, null_mut(), 0) },
            0,
            "stale tick redrew done"
        );
        click();
        assert_eq!(island.focus(), Focus::Idle);
        assert_eq!(name(), "NEXORA Island");
        unsafe {
            ValidateRect(w, null());
            SendMessageW(w, 0x113, FOCUS_TICK, 0);
        }
        assert_eq!(unsafe { GetUpdateRect(w, null_mut(), 0) }, 0);
        assert_eq!(unsafe { GetForegroundWindow() }, foreground);
        let old_menu = island.focus_menu();
        let old_data = island.data.clone();
        drop(island);
        assert_eq!(unsafe { IsWindow(w) }, 0);
        let reopened = Island::open(false).expect("same tray thread reopens Island");
        old_menu.dispatch(TwentyFive);
        old_data.dispatch_focus_pointer(w, TwentyFive as u32);
        assert_eq!(old_data.focus.get(), Focus::Idle);
        assert_eq!(
            reopened.focus(),
            Focus::Idle,
            "stale menu must not start a timer in replacement Island"
        );
        drop(reopened);

        println!(
            "NEXORA_FOCUS_OWNED_V35=PASS;presets=5,15,25,45;popup=HMENU_IDS;input=OWNED_WM_LBUTTONUP;expiry=SEEDED_DEADLINE_REAL_WM_TIMER;idle_repaint=0;lifecycle_dispatch=EXACT_INSTANCE;keyboard_automation=NOT_RUN"
        );
    }

    #[test]
    #[ignore = "explicit hosted owned native HWND + fake endpoint only"]
    fn native_volume_owned_menu_fence() {
        use crate::island_model::volume::State;
        use VolumeCommand::*;
        use VolumeOutcome::*;
        #[link(name = "user32")]
        unsafe extern "system" {
            fn GetSubMenu(menu: Raw, index: i32) -> Raw;
            fn GetMenuItemCount(menu: Raw) -> i32;
            fn GetMenuItemID(menu: Raw, index: i32) -> u32;
            fn GetMenuState(menu: Raw, id: u32, flags: u32) -> u32;
            fn GetMenuStringW(menu: Raw, id: u32, text: *mut u16, len: i32, flags: u32) -> i32;
        }
        assert_eq!(
            std::env::var("RUNNER_ENVIRONMENT").as_deref(),
            Ok("github-hosted")
        );
        assert_eq!(std::env::var("GITHUB_ACTIONS").as_deref(), Ok("true"));
        assert_eq!(
            std::env::var("NEXORA_ISLAND_HOSTED_HWND").as_deref(),
            Ok("1")
        );
        let snapshot = |id: u16, level: f32, muted: bool| VolumeSnapshot {
            endpoint: Box::new([id]),
            state: State::new(level, muted).unwrap(),
        };
        let fake = volume::fake::Scope::install(Some(snapshot(1, 0.5, false)));
        let island = Island::open(false).expect("owned HWND");
        let d = &island.data;
        let w = d.window.get();
        let mut pid = 0;
        assert_ne!(
            unsafe { super::super::GetWindowThreadProcessId(w, &mut pid) },
            0
        );
        assert_eq!(pid, std::process::id());
        island.reduced();
        island.toggle_pin();
        assert_eq!(
            fake.counts(),
            (0, 0),
            "no query on idle or visual animation"
        );
        let build = || {
            let mut menu = island.volume_menu();
            menu.capture();
            menu
        };
        let menu = build();
        let parent = unsafe { super::super::CreatePopupMenu() };
        assert!(!parent.is_null());
        assert!(append_volume_menu(parent, menu.view()));
        let sub = unsafe { GetSubMenu(parent, 0) };
        assert!(!sub.is_null() && unsafe { GetMenuItemCount(sub) } >= 5);
        let mut label = [0u16; 128];
        let n = unsafe { GetMenuStringW(sub, 0, label.as_mut_ptr(), 128, 0x400) };
        assert!(n > 0 && String::from_utf16_lossy(&label[..n as usize]).contains("50%"));
        let ids = (1..=4)
            .map(|pos| VolumeCommand::from_menu(unsafe { GetMenuItemID(sub, pos) }).unwrap())
            .collect::<Vec<_>>();
        assert_eq!(ids, [Down, Up, Mute, Unmute]);
        assert_eq!(unsafe { GetMenuState(sub, Mute as u32, 0) } & 3, 0);
        assert_ne!(unsafe { GetMenuState(sub, Unmute as u32, 0) } & 3, 0);
        assert_ne!(unsafe { super::super::DestroyMenu(parent) }, 0);
        menu.dispatch(ids[0]); // exact shared tray dispatch from actual HMENU item
        assert_eq!(fake.counts(), (1, 1));
        assert!(
            matches!(d.volume_outcome.get(),Some(Applied(state)) if state.level()==0.45&&!state.muted())
        );
        build().dispatch(Mute);
        assert!(
            matches!(d.volume_outcome.get(),Some(Applied(state)) if state.level()==0.45&&state.muted())
        );
        let writes = fake.counts().1;
        let stale = build();
        fake.replace(Some(snapshot(2, 0.45, true)));
        stale.dispatch(Unmute);
        assert_eq!(fake.counts().1, writes);
        assert_eq!(d.volume_outcome.get(), Some(Stale));
        let stale = build();
        fake.replace(Some(snapshot(2, 0.51, true)));
        stale.dispatch(Down);
        assert_eq!(fake.counts().1, writes);
        let stale = build();
        let fresh = build();
        stale.dispatch(Down);
        assert_eq!(fake.counts().1, writes);
        fresh.dispatch(Unmute);
        assert_eq!(fake.counts().1, writes + 1);
        let writes = fake.counts().1;
        let stale = d.capture_volume();
        island.pass_through();
        island.pass_through();
        d.dispatch_volume(w, stale, Down, true);
        assert_eq!(fake.counts().1, writes);
        let stale = build();
        island.hide_for_game(true);
        assert_eq!(unsafe { IsWindowVisible(w) }, 0);
        let qs = fake.counts().0;
        build().dispatch(Down);
        assert_eq!(fake.counts().0, qs, "no read while suppressed");
        island.hide_for_game(false);
        stale.dispatch(Down);
        assert_eq!(fake.counts().1, writes);
        // Both pointer dispatch and tray dispatch share the exact same state fence.
        let view = d.capture_volume();
        d.dispatch_volume(w, view, Up, true);
        assert_eq!(fake.counts().1, writes + 1);
        let writes = fake.counts().1;
        let old = build();
        let keep = island.data.clone();
        drop(island);
        assert_eq!(unsafe { IsWindow(w) }, 0);
        let recreated = Island::open(false).expect("reopen exact instance");
        old.dispatch(Down);
        assert_eq!(fake.counts().1, writes);
        drop(keep);
        fake.replace(None);
        let mut menu = recreated.volume_menu();
        menu.capture();
        let parent = unsafe { super::super::CreatePopupMenu() };
        assert!(append_volume_menu(parent, menu.view()));
        let sub = unsafe { GetSubMenu(parent, 0) };
        assert!(!sub.is_null());
        for command in [Down, Up, Mute, Unmute] {
            let flag = unsafe { GetMenuState(sub, command as u32, 0) };
            assert_ne!(flag, u32::MAX);
            assert_ne!(flag & 3, 0);
        }
        unsafe { super::super::DestroyMenu(parent) };
        menu.dispatch(Mute);
        assert_eq!(fake.counts().1, writes);
        drop(recreated);
        println!(
            "NEXORA_VOLUME_OWNED_V42=PASS;menu=REAL_HMENU;endpoint=FAKE;dispatch=EXACT_INSTANCE_GENERATION_STATE;idle_queries=0;unavailable=DISABLED;keyboard_automation=NOT_RUN"
        );
    }

    #[test]
    #[ignore = "explicit hosted owned native HWND and private byte pipe only"]
    fn native_aurora_owned_click_private_pipe() {
        use super::super::studio_route::{
            StudioPipe,
            tests::{private_pipe, verify_empty_and_occupied_slot},
        };
        use std::io::Read;
        assert_eq!(
            std::env::var("RUNNER_ENVIRONMENT").as_deref(),
            Ok("github-hosted")
        );
        assert_eq!(std::env::var("GITHUB_ACTIONS").as_deref(), Ok("true"));
        assert_eq!(
            std::env::var("NEXORA_ISLAND_HOSTED_HWND").as_deref(),
            Ok("1")
        );
        verify_empty_and_occupied_slot();
        // Test route receives the real owned HWND action and writes to the
        // exact same production private-pipe broker. No installed Studio peer
        // or real parent/package identity is claimed by this native fixture.
        struct Sink {
            pipe: RefCell<Option<StudioPipe>>,
            calls: Cell<u32>,
        }
        impl AuroraRoute for Sink {
            fn request_aurora(&self) -> RouteResult {
                self.calls.set(self.calls.get() + 1);
                if self.pipe.borrow().as_ref().is_some_and(StudioPipe::aurora) {
                    RouteResult::Queued
                } else {
                    RouteResult::Unavailable
                }
            }
        }
        let (mut read, write) = private_pipe();
        let sink = Rc::new(Sink {
            pipe: RefCell::new(Some(StudioPipe::new(write).unwrap())),
            calls: Cell::new(0),
        });
        let route: Rc<dyn AuroraRoute> = sink.clone();
        let foreground = unsafe { GetForegroundWindow() };
        let island = Island::open_with_aurora(false, Some(Rc::downgrade(&route)))
            .expect("owned route Island");
        let d = &island.data;
        let w = d.window.get();
        let mut pid = 0;
        assert_ne!(
            unsafe { super::super::GetWindowThreadProcessId(w, &mut pid) },
            0
        );
        assert_eq!(pid, std::process::id());
        let click = |x, y| {
            let at = (d.dip(y) << 16 | d.dip(x)) as isize;
            unsafe { SendMessageW(w, 0x202, 0, at) };
        };
        let paint = || {
            // Own HWND only, not a desktop DC or global input.
            unsafe {
                InvalidateRect(w, null(), 0);
                UpdateWindow(w);
            }
        };
        click(85, 149); // outside the actual collapsed client: never dispatch
        assert_eq!(sink.calls.get(), 0);
        island.reduced();
        island.toggle_pin();
        paint();
        assert!(
            d.aurora_presented.get(),
            "action reached actual full painted bounds"
        );
        let mut r = Rect::default();
        assert_ne!(unsafe { GetClientRect(w, &mut r) }, 0);
        assert!(r.r >= d.dip(317) && r.b >= d.dip(164));
        click(85, 108); // original timer still independent
        assert!(matches!(d.focus.get(), Focus::Running(_)));
        assert_eq!(sink.calls.get(), 0);
        click(85, 149);
        assert_eq!(sink.calls.get(), 1);
        assert_eq!(d.aurora_result.get(), RouteResult::Queued);
        let mut byte = [0];
        read.read_exact(&mut byte).unwrap();
        assert_eq!(byte, [0x41]);
        #[cfg(feature = "gsmtc-media")]
        {
            // Verify shifted empty media layout, not playback/session control.
            // No adapter or source subscription is created.
            d.media_enabled.set(true);
            d.paint_layout(true);
            paint();
            assert_ne!(unsafe { GetClientRect(w, &mut r) }, 0);
            assert!(r.b >= d.dip(234 + d.aurora_extra()) && d.aurora_presented.get());
            d.media_enabled.set(false);
            d.paint_layout(true);
            paint();
        }
        island.pass_through();
        click(85, 149);
        assert_eq!(
            sink.calls.get(),
            1,
            "click-through refuses route even by targeted message"
        );
        island.pass_through();
        paint();
        island.hide_for_game(true);
        click(85, 149);
        assert_eq!(sink.calls.get(), 1, "hidden Island refuses route");
        island.hide_for_game(false);
        paint();
        assert!(d.aurora_presented.get());
        assert_eq!(unsafe { GetForegroundWindow() }, foreground);
        sink.pipe.borrow_mut().take().unwrap().close();
        read.read_exact(&mut byte).unwrap();
        assert_eq!(byte, [0x53]);
        assert_eq!(read.read(&mut byte).unwrap(), 0);
        drop(route);
        drop(sink);
        click(85, 149); // expired weak capability, no dangling owner or launch
        assert_eq!(d.aurora_result.get(), RouteResult::Unavailable);
        drop(island);
        assert_eq!(unsafe { IsWindow(w) }, 0);
        println!(
            "ISLAND_AURORA_PRIVATE_PIPE=owned_hwnd;typed_0x41;terminal_0x53;owned_singleton_gate;no_focus;collapsed_passthrough_hidden_expired_refused;installed_peer_NOT_RUN"
        );
    }
}

#[cfg(all(test, feature = "gsmtc-media"))]
mod reference_qa;
