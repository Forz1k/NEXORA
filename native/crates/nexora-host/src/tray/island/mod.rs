//! Optional, user-opened native Island. Runs on the tray thread; no listener, hooks into
//! target processes, global hotkey, microphone access, shell change or persistent autostart.
mod behavior;
mod clipboard_ui;
mod gaming_chart;
pub(in crate::tray) mod gaming_icon;
mod gaming_notice;
#[cfg(nexora_gaming_pair_probe)]
mod gaming_pair_proof;
pub(in crate::tray) mod gaming_snapshot;
mod glass;
mod keyboard;
mod layer;
mod liquid;
mod load;
mod look;
#[cfg(feature = "gsmtc-media")]
mod lyrics_pick;
#[cfg(feature = "gsmtc-media")]
mod media;
mod morph_text;
mod paint;
#[cfg(feature = "gsmtc-media")]
mod privacy;
#[cfg(feature = "gsmtc-media")]
mod privacy_ui;
mod route_cycle;
mod session_notice;
pub(in crate::tray) use paint::gaming::run as run_gaming_preview;
mod pc;
mod scene;
mod typography;
#[cfg(feature = "gsmtc-media")]
mod wave;
mod weather;
use scene::{Page, Target};
mod volume;
use super::studio_route::{NotesFence, RouteResult, StudioRoute};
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
pub(crate) use volume::system_audio_status;

const CLASS: &str = "NEXORA.IntelligentDesktop.Island.1";
const MOTION_TICK: usize = 0x4911;
const FOCUS_TICK: usize = 0x4912;
const CLOCK_TICK: usize = 0x4913;
const PC_RESULT_TICK: usize = 0x4915;
const HOME_STATUS_TICK: usize = 0x4918;
const BORDER_TICK: usize = 0x4916;
#[cfg(feature = "gsmtc-media")]
const LYRIC_TICK: usize = 0x4917;
const AUTO_LEAVE_TICK: usize = 0x4914;
const CHECK_FOREGROUND: u32 = 0x8000 + 0x149;
const PMV2: isize = -4;
const REPOSITION: u32 = 0x0010 | 0x0040; // SWP_NOACTIVATE | SHOWWINDOW
const REDUCED_FALLBACK: bool = true;

#[repr(C)]
#[derive(Default, Clone, Copy, Debug, PartialEq, Eq)]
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
    fn SetForegroundWindow(w: Raw) -> i32;
    fn SetFocus(w: Raw) -> Raw;
    fn GetClassNameW(w: Raw, buf: *mut u16, count: i32) -> i32;
    fn GetShellWindow() -> Raw;
    fn IsIconic(w: Raw) -> i32;
    fn TrackMouseEvent(t: *mut Track) -> i32;
    fn UpdateWindow(w: Raw) -> i32;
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
    fn CombineRgn(dst: Raw, src1: Raw, src2: Raw, mode: i32) -> i32;
}
#[link(name = "kernel32")]
unsafe extern "system" {
    fn GetLocalTime(v: *mut [u16; 8]);
    fn GetSystemPowerStatus(data: *mut Power) -> i32;
}
#[repr(C)]
struct HighContrast {
    size: u32,
    flags: u32,
    scheme: *mut u16,
}
fn high_contrast() -> bool {
    #[cfg(all(test, feature = "gsmtc-media"))]
    if let Some(value) = liquid_qa::handoff_hc_override() {
        return value;
    }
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
fn light_progress(elapsed: std::time::Duration) -> f32 {
    let t = (elapsed.as_secs_f32() / 0.18).clamp(0., 1.);
    t * t * (3. - 2. * t)
}
#[cfg(test)]
#[test]
fn interaction_light_has_a_bounded_monotonic_endpoint() {
    use std::time::Duration;
    assert_eq!(light_progress(Duration::ZERO), 0.);
    assert!(light_progress(Duration::from_millis(40)) < light_progress(Duration::from_millis(120)));
    assert_eq!(light_progress(Duration::from_millis(180)), 1.);
    assert_eq!(light_progress(Duration::from_secs(2)), 1.);
}
fn os_reduced() -> bool {
    let mut enabled = 0i32;
    if unsafe { SystemParametersInfoW(0x1042, 0, (&mut enabled as *mut i32).cast(), 0) } == 0 {
        return REDUCED_FALLBACK;
    }
    enabled == 0 || high_contrast()
}
struct PowerView {
    source: &'static str,
    battery: &'static str,
    percent: Option<u8>,
    summary: String,
}
fn sample_power() -> PowerView {
    let mut v = Power {
        ac: 255,
        flag: 255,
        percent: 255,
        saving: 0,
        life: 0,
        full: 0,
    };
    if unsafe { GetSystemPowerStatus(&mut v) } == 0 {
        return PowerView {
            source: "Питание недоступно",
            battery: "Нет данных",
            percent: None,
            summary: "Питание недоступно".into(),
        };
    }
    let source = match v.ac {
        0 => "От батареи",
        1 => "Электросеть",
        _ => "Источник не определён",
    };
    let percent = if v.flag == 128 || v.flag == 255 || v.percent > 100 {
        None
    } else {
        Some(v.percent)
    };
    let battery = if v.flag == 128 {
        "Батарея не обнаружена"
    } else if percent.is_some() {
        "Заряд батареи"
    } else {
        "Нет данных"
    };
    PowerView {
        source,
        battery,
        percent,
        summary: power_label(v.ac, v.flag, v.percent),
    }
}
// SYSTEMTIME is eight WORDs: year, month, day-of-week, day, hour, minute, seconds, millis.
fn local_time() -> [u16; 8] {
    let mut v = [0u16; 8];
    unsafe { GetLocalTime(&mut v) };
    v
}
fn clock_caption(v: [u16; 8]) -> String {
    let day = ["Вс", "Пн", "Вт", "Ср", "Чт", "Пт", "Сб"]
        .get(v[2] as usize)
        .unwrap_or(&"‧");
    let month = [
        "янв.",
        "февр.",
        "мар.",
        "апр.",
        "мая",
        "июн.",
        "июл.",
        "авг.",
        "сент.",
        "окт.",
        "нояб.",
        "дек.",
    ]
    .get(v[1].saturating_sub(1) as usize)
    .unwrap_or(&"");
    format!("{day}, {} {month} · {:02}:{:02}", v[3], v[4], v[5])
}
fn long_date(v: [u16; 8], short: bool) -> String {
    let caption = clock_caption(v);
    if short {
        return caption
            .split_once(" · ")
            .map_or_else(String::new, |(date, _)| date.to_owned());
    }
    let day = [
        "Воскресенье",
        "Понедельник",
        "Вторник",
        "Среда",
        "Четверг",
        "Пятница",
        "Суббота",
    ]
    .get(v[2] as usize)
    .unwrap_or(&"");
    let month = [
        "января",
        "февраля",
        "марта",
        "апреля",
        "мая",
        "июня",
        "июля",
        "августа",
        "сентября",
        "октября",
        "ноября",
        "декабря",
    ]
    .get(v[1].saturating_sub(1) as usize)
    .unwrap_or(&"");
    format!("{day}, {} {month}", v[3])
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
// Semantic input identity; never keep source names or clipboard text here.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
enum PressPart {
    Core,
    Timer,
    Clipboard(crate::island_model::clipboard::ToastStamp, u64),
    #[cfg(feature = "gsmtc-media")]
    Media,
    #[cfg(feature = "gsmtc-media")]
    Transport(u64, u64, Action),
    #[cfg(any(test, feature = "gsmtc-media"))]
    Privacy,
    Moving(usize, Page, bool),
    Expanded(Page),
}
#[derive(Clone, Copy, Default, PartialEq, Eq)]
enum PressArm {
    #[default]
    Idle,
    Cancelled,
    Began(PressPart),
}
impl PressArm {
    fn accepts(self, up: Option<PressPart>) -> bool {
        match self {
            Self::Began(down) => Some(down) == up,
            // Settled panels keep their separate painted-action guards; compact
            // commands and interrupted motion require a paired, same-route press.
            Self::Idle => matches!(up, Some(PressPart::Expanded(_))),
            Self::Cancelled => false,
        }
    }
}
#[cfg(test)]
#[test]
fn compact_pointer_requires_matching_live_part_and_generation() {
    assert!(!PressArm::Idle.accepts(Some(PressPart::Core)));
    assert!(!PressArm::Cancelled.accepts(Some(PressPart::Timer)));
    let down = PressArm::Began(PressPart::Core);
    assert!(down.accepts(Some(PressPart::Core)));
    for other in [
        None,
        Some(PressPart::Timer),
        Some(PressPart::Expanded(Page::Home)),
    ] {
        assert!(!down.accepts(other));
    }
    #[cfg(feature = "gsmtc-media")]
    {
        let t = PressPart::Transport(7, 3, Action::Pause);
        let down = PressArm::Began(t);
        for k in [
            PressPart::Media,
            PressPart::Transport(8, 3, Action::Pause),
            PressPart::Transport(7, 4, Action::Pause),
            PressPart::Transport(7, 3, Action::Play),
        ] {
            assert!(!down.accepts(Some(k)));
        }
        assert!(down.accepts(Some(t)));
        assert!(!PressArm::Began(PressPart::Privacy).accepts(Some(PressPart::Timer)));
    }
}
struct Data {
    window: Cell<Raw>,
    mon: Cell<Raw>,
    hook: Cell<Raw>,
    location_hook: Cell<Raw>,
    passthrough: Cell<bool>,
    singleton: RefCell<Option<Instance>>,
    pinned: Cell<bool>,
    frame: Cell<Option<liquid::FrameGeometry>>,
    frame_dpi: Cell<u32>,
    prepared: RefCell<Option<layer::Prepared>>,
    magnet: Cell<liquid::Magnet>,
    press_arm: Cell<PressArm>,
    origin: Cell<usize>,
    sides: Cell<[liquid::SideMotion; 2]>,
    dwell: Cell<Option<(usize, Instant)>>,
    hover: Cell<bool>,
    hover_blocked: Cell<bool>,
    auto_leave_since: Cell<Option<Instant>>,
    behavior: Cell<behavior::Behavior>,
    flow_clock: Cell<behavior::FlowClock>,
    living: Cell<behavior::Living>,
    ambient_bucket: Cell<u64>,
    living_epoch: Instant,
    border_interval: Cell<u32>,
    border_timer: Cell<bool>,
    border_cache: RefCell<Option<layer::BorderCache>>,
    border_cache_epoch: Cell<u64>,
    border_cache_blocked: Cell<bool>,
    border_memory_probe: Cell<Option<(Instant, bool)>>,
    #[cfg(test)]
    force_cache_pressure: Cell<bool>,
    #[cfg(test)]
    border_cache_hits: Cell<u64>,
    #[cfg(test)]
    border_cache_misses: Cell<u64>,
    content_height: Cell<i32>,
    region_failed: Cell<bool>,
    #[cfg(all(test, feature = "gsmtc-media"))]
    force_bad_region: Cell<bool>,
    #[cfg(any(test, nexora_clipboard_hosted_qa))]
    qa_width: Cell<Option<i32>>,
    #[cfg(any(test, nexora_clipboard_hosted_qa))]
    qa_height: Cell<Option<i32>>,
    // Only the explicitly qualified owned-renderer test may set an exact
    // progress coordinate. The production transition/clock remains untouched.
    #[cfg(all(test, feature = "gsmtc-media"))]
    qa_morph_progress: Cell<Option<f32>>,
    no_motion: Cell<bool>,
    system_reduced: Cell<bool>,
    suppressed: Cell<bool>,
    game: Cell<bool>,
    live_gaming: Cell<Option<gaming_snapshot::Snapshot>>,
    game_tile: RefCell<Option<std::sync::Arc<gaming_icon::Tile>>>,
    game_icon_wts: Cell<bool>,
    game_icon_retired: Cell<bool>,
    game_icon_fence: Cell<u64>,

    hide_owned_gaming: Cell<bool>,
    game_cue_gate: Cell<gaming_notice::Gate>,
    game_cue_open: Cell<Option<u64>>,
    game_chart_details: Cell<bool>,
    game_chart_axis: Cell<Option<bool>>, // Some(false)=FPS, Some(true)=ms; changed only by explicit UI action.
    suspended: Cell<bool>,
    position: Cell<u8>,
    page: Cell<Page>,
    clipboard: RefCell<clipboard_ui::View>,
    clipboard_toast_painted: Cell<Option<crate::island_model::clipboard::ToastStamp>>,
    clipboard_revision: Cell<u64>,
    clipboard_paint_active: Cell<bool>,
    clipboard_pending_paint: RefCell<Option<clipboard_ui::PaintedFrame>>,
    clipboard_painted: RefCell<Option<clipboard_ui::PaintedFrame>>,
    drawn: Cell<Option<(Page, i32, i32)>>,
    #[cfg(test)]
    reference_clock: Cell<Option<[u16; 8]>>,
    #[cfg(test)]
    reference_privacy: Cell<u8>,
    curve: Cell<Transition>,
    focus: Cell<Focus>,
    volume_read: Cell<Option<crate::island_model::volume::State>>,
    volume_revision: Cell<u64>,
    volume_outcome: Cell<Option<VolumeOutcome>>,
    power: RefCell<PowerView>,
    home_load: Cell<load::HomeLoad>,
    load_timer: Cell<bool>,
    load_attempt: Cell<Option<Instant>>,
    load_history: RefCell<load::History>,
    home_system_sampler: RefCell<crate::island_system_status::Sampler>,
    home_system_status: Cell<Option<crate::island_system_status::SystemStatus>>,
    home_system_timer: Cell<bool>,
    #[cfg(test)]
    home_system_demands: Cell<u32>,
    look: Cell<look::Look>,
    /// Control under the pointer; only a painted, reachable one is ever lit.
    hot: Cell<Option<Target>>,
    keyboard: keyboard::KeyboardRoutes,
    light_since: Cell<Option<Instant>>,
    cursor_glow: Cell<behavior::CursorGlow>,
    tab_motion: Cell<Option<behavior::TabMotion>>,
    press_light: Cell<Option<(i32, i32, Instant)>>,
    /// Set once Windows refused per-pixel alpha; the window then keeps its flat region.
    flat: Cell<bool>,
    #[cfg(feature = "gsmtc-media")]
    wave: RefCell<wave::Wave>,
    /// The last painted frame contained the wave.
    wave_shown: Cell<bool>,
    #[cfg(feature = "gsmtc-media")]
    wave_timer: Cell<bool>,
    weather: RefCell<weather::Cache>,
    pc_job: RefCell<Option<pc::Job>>,
    pc_view: RefCell<pc::View>,
    size: Cell<(i32, i32)>,
    pill_seen: Cell<i32>,
    /// The outline region is off while the window moves; alpha alone shapes it then.
    loose: Cell<bool>,
    standalone: bool,
    studio_route: Option<Weak<dyn StudioRoute>>,
    aurora_presented: Cell<bool>,
    aurora_motion_art: RefCell<Option<glass::AuroraMotionArt>>,
    aurora_result: Cell<RouteResult>,
    widgets_result: Cell<RouteResult>,
    notes_fence: RefCell<Option<NotesFence>>,
    notes_result: Cell<RouteResult>,
    #[cfg(feature = "gsmtc-media")]
    privacy: privacy_ui::State,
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
    #[cfg(feature = "gsmtc-media")]
    media_layout: Cell<crate::island_media_center::MediaLayout>,
    #[cfg(feature = "gsmtc-media")]
    local_lyrics: RefCell<crate::island_media_center::LocalLyrics>,
    #[cfg(feature = "gsmtc-media")]
    lyric_view: RefCell<crate::island_media_center::LyricViewport>,
    #[cfg(feature = "gsmtc-media")]
    lyric_pending: RefCell<Option<lyrics_pick::Pending>>,
    #[cfg(feature = "gsmtc-media")]
    lyric_offset: Cell<i64>,
    #[cfg(feature = "gsmtc-media")]
    lyric_status: Cell<&'static str>,
    #[cfg(feature = "gsmtc-media")]
    seek_painted: Cell<Option<(usize, u64, crate::island_media_center::Timeline)>>,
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
    /// Hosted reference frames use fixed synthetic readings and no timers.
    #[cfg(feature = "gsmtc-media")]
    fn reference_scene(&self) -> bool {
        #[cfg(test)]
        return self.reference_clock.get().is_some();
        #[cfg(not(test))]
        false
    }
    #[cfg(feature = "gsmtc-media")]
    fn playing(&self) -> bool {
        self.media_enabled.get() && self.media_view.borrow().state == "Воспроизводится"
    }
    /// A named track has its own left capsule, independent of the core and timer.
    #[cfg(feature = "gsmtc-media")]
    fn track_pill(&self) -> bool {
        self.media_enabled.get() && !self.media_view.borrow().title.is_empty()
    }
    fn clipboard_feedback(&self) -> Option<crate::island_model::clipboard::ToastStamp> {
        let kind = self.clipboard.try_borrow().ok()?.feedback()?;
        if self.focus.get() != Focus::Idle
            || self.has_privacy_pill()
            || self.suppressed.get()
            || self.region_failed.get()
            || self.passthrough.get()
            || self.suspended.get()
        {
            return None;
        }
        #[cfg(feature = "gsmtc-media")]
        if self.media_enabled.get()
            && !self
                .media_view
                .try_borrow()
                .is_ok_and(|v| v.title.is_empty())
        {
            return None;
        }
        Some(kind)
    }
    fn pill_width(&self) -> i32 {
        scene::COMPACT_ENVELOPE_W
    }
    fn has_clipboard_toast_payload(&self) -> bool {
        self.clipboard
            .try_borrow()
            .map_or(true, |v| v.has_toast_payload())
    }
    fn private_pixel_surface(&self) -> bool {
        #[cfg(feature = "gsmtc-media")]
        if self.privacy.enabled() || self.page.get() == Page::Privacy {
            return true;
        }
        self.live_gaming.get().is_some()
            || self.page.get() == Page::Clipboard
            || self.has_clipboard_toast_payload()
    }
    fn has_privacy_pill(&self) -> bool {
        #[cfg(feature = "gsmtc-media")]
        {
            self.privacy.enabled()
                && matches!(
                    self.privacy.view(),
                    privacy::View::Active(..) | privacy::View::Unavailable
                )
        }
        #[cfg(not(feature = "gsmtc-media"))]
        {
            false
        }
    }
    fn privacy_fixture(&self) -> u8 {
        #[cfg(test)]
        {
            if self.reference_clock.get().is_some() {
                return self.reference_privacy.get().min(3);
            }
        }
        0
    }
    fn compact_activity_widths(&self) -> (i32, i32) {
        #[cfg(feature = "gsmtc-media")]
        let media = if self.track_pill() { 200 } else { 0 }; // same activity lane for short and long track titles
        #[cfg(not(feature = "gsmtc-media"))]
        let media = 0;
        let right = if self.privacy_fixture() != 0 || self.has_privacy_pill() {
            if self.focus.get() == Focus::Idle {
                148
            } else {
                200
            }
        } else if self.focus.get() != Focus::Idle {
            86
        } else if self.clipboard_feedback().is_some() {
            if self
                .clipboard
                .try_borrow()
                .ok()
                .is_some_and(|v| v.toast().is_some_and(|t| t.detailed))
            {
                200
            } else {
                148
            }
        } else {
            0
        };
        (media, right)
    }
    fn compact_layout(&self, width: i32) -> scene::CompactLayout {
        self.frame
            .get()
            .filter(|g| g.compact() || g.morph)
            .map_or_else(|| self.rest_layout(width), |g| g.row)
    }
    fn rest_layout(&self, width: i32) -> scene::CompactLayout {
        let (media, activity) = self.compact_activity_widths();
        scene::compact_layout_sized(width, media, activity)
    }
    // Preserve the old single-region expanded path; compact uses exactly
    // the same per-capsule rectangles as alpha composition and hit-testing.
    fn window_region(&self, width: i32, height: i32) -> Raw {
        let shapes = self.shapes(width, height);
        let mut region: Raw = null_mut();
        for shape in shapes {
            let r = shape.area;
            let rad = (shape.radius * 2.).round() as i32;
            let part = unsafe { CreateRoundRectRgn(r.l, r.t, r.r + 1, r.b + 1, rad, rad) };
            if part.is_null() {
                if !region.is_null() {
                    unsafe {
                        DeleteObject(region);
                    }
                }
                return null_mut();
            }
            if region.is_null() {
                region = part;
            } else {
                let ok = unsafe { CombineRgn(region, region, part, 2) };
                unsafe {
                    DeleteObject(part);
                }
                if ok == 0 {
                    unsafe {
                        DeleteObject(region);
                    }
                    return null_mut();
                }
            }
        }
        region
    }
    fn install_outline(&self, w: Raw, width: i32, height: i32, redraw: i32) -> bool {
        let region = self.window_region(width, height);
        if region.is_null() {
            return false;
        }
        let ok = true;
        #[cfg(all(test, feature = "gsmtc-media"))]
        let ok = ok && !self.force_bad_region.get();
        if ok && unsafe { SetWindowRgn(w, region, redraw) } != 0 {
            return true;
        }
        unsafe { DeleteObject(region) };
        false // ownership transfers only on success
    }
    fn enter_loose(&self, w: Raw) -> bool {
        if self.loose.get() {
            return true;
        }
        let ok = true;
        #[cfg(all(test, feature = "gsmtc-media"))]
        let ok = ok && !self.force_bad_region.get();
        if !ok || unsafe { SetWindowRgn(w, null_mut(), 0) } == 0 {
            self.fail_geometry(w);
            return false;
        }
        self.loose.set(true);
        true
    }
    fn enter_flat(&self, w: Raw) -> bool {
        // A constant-alpha layered HWND must never become an unshaped rectangle.
        // Rendering may fail half-way through a morph, after the old region was removed.
        let mut r = Rect::default();
        if w != self.window.get() || self.suppressed.get() || self.region_failed.get() {
            return false;
        }
        if unsafe { GetClientRect(w, &mut r) } == 0
            || (r.r, r.b) != self.size.get()
            || !self.install_outline(w, r.r, r.b, 0)
            || unsafe { SetLayeredWindowAttributes(w, 0, self.look.get().alpha(), 2) } == 0
        {
            self.fail_geometry(w);
            return false;
        }
        self.flat.set(true);
        self.loose.set(false);
        self.sync_field(0);
        self.sync_border();
        true
    }
    /// Lights the control under the pointer. Returns nothing outside a painted, settled page.
    fn point_at(&self, w: Raw, x: i32, y: i32, tracked: bool) {
        let mut r = Rect::default();
        let inside =
            unsafe { GetClientRect(w, &mut r) } != 0 && x >= 0 && y >= 0 && x < r.r && y < r.b;
        if tracked && inside && self.can_paint_controls(w, r) {
            self.cursor_retarget(Some((x, y)));
        } else {
            self.cursor_retarget(None);
        }
        let hot = (inside
            && self.can_paint_controls(w, r)
            && self.drawn.get() == Some((self.page.get(), self.logical(r.r), self.logical(r.b))))
        .then(|| {
            let (lw, h) = (self.logical(r.r), self.original_y(self.logical(r.b)));
            scene::buttons(self, lw)
                .into_iter()
                .find(|b| {
                    b.fits(lw, h)
                        && x >= self.dip(b.area.l)
                        && x < self.dip(b.area.r)
                        && y >= self.dip(self.fit_y(b.area.t))
                        && y < self.dip(self.fit_y(b.area.b))
                })
                .map(|b| b.target)
        })
        .flatten();
        if self.hot.replace(hot) != hot {
            if hot.is_some() {
                self.start_light();
            }
            self.redraw();
        }
    }
    fn cursor_allowed(&self) -> bool {
        let l = self.living.get();
        l.cursor != 0
            && l.micro
            && !l.energy
            && !self.passthrough.get()
            && self.look.get().theme != 4
            && self.frame.get().is_some_and(|g| !g.compact() && !g.morph)
            && self.lighting_allowed()
    }
    fn cursor_retarget(&self, point: Option<(i32, i32)>) {
        if !self.cursor_allowed() {
            return;
        }
        let now = Instant::now();
        let mut glow = self.cursor_glow.get();
        let arm = !glow.sample(now).1;
        if glow.retarget(now, point) {
            self.cursor_glow.set(glow);
            self.invalidate_border_cache();
            if arm && unsafe { SetTimer(self.window.get(), MOTION_TICK, 15, null_mut()) } == 0 {
                self.cursor_glow.set(behavior::CursorGlow::new(now));
            }
        }
    }
    // Short interaction-only reflection. The existing window timer services it
    // and stops at the exact endpoint; no idle animation or new timer source.
    fn light_phase(&self, now: Instant) -> f32 {
        if !self.living.get().micro
            || self.living.get().energy
            || self.no_motion.get()
            || self.system_reduced.get()
            || self.behavior.get().reduced
            || high_contrast()
            || self.suppressed.get()
            || self.region_failed.get()
        {
            return 1.;
        }
        self.light_since.get().map_or(1., |start| {
            light_progress(now.saturating_duration_since(start))
        })
    }
    fn tab_position(&self, now: Instant) -> Option<f32> {
        if self.light_phase(now) >= 1. {
            return None;
        }
        self.tab_motion.get().and_then(|m| {
            let (position, moving) = m.sample(now);
            moving.then_some(position)
        })
    }
    fn press_phase(&self, now: Instant) -> Option<(i32, i32, f32)> {
        if self.light_phase(now) >= 1. {
            return None;
        }
        self.press_light.get().and_then(|(x, y, t)| {
            let p = (now.saturating_duration_since(t).as_secs_f32() / 0.18).clamp(0., 1.);
            (p < 1.).then_some((x, y, p))
        })
    }
    fn start_light(&self) {
        if !self.living.get().micro
            || self.living.get().energy
            || self.no_motion.get()
            || self.system_reduced.get()
            || self.behavior.get().reduced
            || high_contrast()
            || self.suppressed.get()
            || self.region_failed.get()
        {
            self.light_since.set(None);
            return;
        }
        self.light_since.set(Some(Instant::now()));
        if unsafe { SetTimer(self.window.get(), MOTION_TICK, 15, null_mut()) } == 0 {
            self.light_since.set(None);
        }
    }
    fn clock(&self) -> [u16; 8] {
        #[cfg(test)]
        if let Some(sample) = self.reference_clock.get() {
            return sample;
        }
        local_time()
    }
    fn schedule_clock(&self) {
        let w = self.window.get();
        if w.is_null() {
            return;
        }
        unsafe { KillTimer(w, CLOCK_TICK) };
        if self.suppressed.get() || self.region_failed.get() {
            return;
        }
        let v = local_time();
        let delay = 60_000u32
            .saturating_sub(u32::from(v[6]) * 1000 + u32::from(v[7]))
            .max(50);
        unsafe { SetTimer(w, CLOCK_TICK, delay, null_mut()) };
    }
    fn read_volume_page(&self) {
        let view = self.capture_volume();
        let state = view.snapshot.map(|snap| snap.state);
        if self.volume_revision.get() == view.revision
            && self.page.get() == Page::Volume
            && self.focus_pointer_available(self.window.get())
        {
            self.volume_read.set(state);
            self.redraw()
        }
    }
    fn set_pc_view(&self, view: pc::View) {
        self.drawn.set(None);
        *self.pc_view.borrow_mut() = view;
        self.redraw()
    }
    fn cancel_pc(&self) {
        let w = self.window.get();
        if !w.is_null() {
            unsafe { KillTimer(w, PC_RESULT_TICK) };
        }
        let had = self.pc_job.borrow_mut().take().is_some();
        if had || !matches!(*self.pc_view.borrow(), pc::View::Idle) {
            self.set_pc_view(pc::View::Idle);
        }
    }
    fn pc_permitted(&self) -> bool {
        let w = self.window.get();
        self.page.get() == Page::Pc
            && self.focus_pointer_available(w)
            && !self.suspended.get()
            && (self.pinned.get() || self.hover.get() || self.curve.get().to == 1.)
            && unsafe { GetWindowLongPtrW(w, -21) } == self as *const Data as isize
    }
    fn request_pc(&self) {
        if !self.pc_permitted() {
            return;
        }
        // If a timer receipt was delayed, a second explicit navigation/refresh
        // consumes that exact owned receiver first. It cannot queue another worker.
        let pending = self.pc_job.borrow().is_some();
        if pending {
            self.poll_pc();
            if self.pc_job.borrow().is_some() {
                return;
            }
        }
        match pc::Job::start() {
            Ok(job) => {
                let w = self.window.get();
                if unsafe { SetTimer(w, PC_RESULT_TICK, 50, null_mut()) } == 0 {
                    drop(job);
                    self.set_pc_view(pc::View::Unavailable);
                    return;
                }
                *self.pc_job.borrow_mut() = Some(job);
                self.set_pc_view(pc::View::Reading);
            }
            Err(pc::StartError::Busy) => self.set_pc_view(pc::View::Busy),
            Err(pc::StartError::Unavailable) => self.set_pc_view(pc::View::Unavailable),
        }
    }
    fn poll_pc(&self) {
        if !self.pc_permitted() {
            self.cancel_pc();
            return;
        }
        let result = match self.pc_job.borrow().as_ref() {
            Some(job) if Instant::now() >= job.deadline => Some(None),
            Some(job) => job.take(),
            None => {
                unsafe { KillTimer(self.window.get(), PC_RESULT_TICK) };
                return;
            }
        };
        let Some(result) = result else {
            return;
        };
        self.pc_job.borrow_mut().take();
        unsafe { KillTimer(self.window.get(), PC_RESULT_TICK) };
        self.set_pc_view(match result {
            Some(r) if r.fresh() => pc::View::Ready(r),
            _ => pc::View::Unavailable,
        });
    }
    fn explicit_pc_open(&self) {
        if self.pinned.get()
            && self.page.get() == Page::Pc
            && matches!(*self.pc_view.borrow(), pc::View::Idle)
        {
            self.request_pc();
        }
    }
    fn clear_notes_fence(&self) {
        if self.notes_fence.borrow_mut().take().is_some() {
            self.drawn.set(None);
            self.redraw();
        }
    }
    fn explicit_tools_open(&self) {
        if self.page.get() != Page::Tools {
            return;
        }
        if !self.pinned.get() || !self.focus_pointer_available(self.window.get()) {
            self.clear_notes_fence();
            return;
        }
        // Explicit selection/pin only. Do not query child liveness from paints,
        // hover, timers or any background sampler. Fence is weak and local.
        *self.notes_fence.borrow_mut() = self
            .studio_route
            .as_ref()
            .and_then(Weak::upgrade)
            .and_then(|route| route.notes_fence());
        self.notes_result.set(RouteResult::Ready);
        self.drawn.set(None);
        self.redraw();
    }
    // This is a timer on the actual owner window, not an OS acquisition in paint.
    fn home_system_permitted(&self) -> bool {
        #[cfg(test)]
        if self.reference_clock.get().is_some() {
            return false;
        }
        let w = self.window.get();
        !w.is_null()
            && self.page.get() == Page::Home
            && self.curve.get().to == 1.
            && !self.curve.get().animating(Instant::now())
            && !self.suppressed.get()
            && !self.region_failed.get()
            && !self.suspended.get()
            && !self.game.get()
            && self.content_height.get() >= 490
            && self.logical(self.size.get().0) >= 340
            && self.logical(self.size.get().1) >= self.content_height.get()
            && unsafe { IsWindowVisible(w) } != 0
    }
    // Freshness is a memory-only check; a delayed timer cannot leave a stale active
    // status in a newly painted or contour-cached frame.
    fn home_system_view(&self) -> Option<crate::island_system_status::SystemStatus> {
        #[cfg(test)]
        if self.reference_clock.get().is_some() {
            return self.home_system_status.get();
        }
        let shown = self.home_system_status.get()?;
        self.home_system_sampler
            .try_borrow()
            .ok()?
            .current(Instant::now())
            .filter(|v| *v == shown)
    }
    fn expire_home_system_before_border(&self) {
        if self.home_system_status.get().is_some() && self.home_system_view().is_none() {
            self.home_system_status.set(None);
            self.redraw();
        }
    }
    fn stop_home_system(&self) {
        if self.home_system_timer.replace(false) && !self.window.get().is_null() {
            unsafe { KillTimer(self.window.get(), HOME_STATUS_TICK) };
        }
        self.home_system_sampler.borrow_mut().clear();
        if self.home_system_status.take().is_some() {
            self.invalidate_border_cache();
        }
    }
    fn sync_home_system(&self) {
        #[cfg(test)]
        if self.reference_clock.get().is_some() {
            return;
        }
        if !self.home_system_permitted() {
            self.stop_home_system();
            return;
        }
        if self.home_system_timer.get() {
            return;
        }
        let ms = self
            .home_system_sampler
            .borrow()
            .next_delay(Instant::now())
            .as_millis()
            .clamp(20, 5000) as u32;
        let armed = unsafe { SetTimer(self.window.get(), HOME_STATUS_TICK, ms, null_mut()) } != 0;
        self.home_system_timer.set(armed);
        if !armed {
            self.stop_home_system();
            self.redraw();
        }
    }
    fn home_system_tick(&self, w: Raw) {
        if !self.home_system_timer.replace(false) {
            return;
        }
        unsafe { KillTimer(w, HOME_STATUS_TICK) };
        if !self.home_system_permitted() {
            self.stop_home_system();
            return;
        }
        let mut sampler = self.home_system_sampler.borrow_mut();
        #[cfg(test)]
        if !sampler.pending() {
            self.home_system_demands
                .set(self.home_system_demands.get() + 1);
        }
        let next = sampler.refresh(Instant::now(), true);
        drop(sampler);
        if self.home_system_status.replace(next) != next {
            self.redraw();
        }
        self.sync_home_system();
    }
    fn invalidate_clipboard_actions(&self) {
        self.clipboard_revision
            .set(self.clipboard_revision.get().wrapping_add(1));
        self.clipboard_pending_paint.borrow_mut().take();
        self.clipboard_painted.borrow_mut().take();
    }
    fn begin_clipboard_paint(&self) {
        self.clipboard_pending_paint.borrow_mut().take();
        self.clipboard_painted.borrow_mut().take();
        self.clipboard_paint_active.set(true);
    }
    fn discard_clipboard_pending(&self) {
        self.clipboard_pending_paint.borrow_mut().take();
    }
    fn stage_clipboard_paint(&self, revision: u64, stamp: clipboard_ui::FrameStamp) {
        if self.clipboard_paint_active.get()
            && self.page.get() == Page::Clipboard
            && revision == self.clipboard_revision.get()
        {
            self.clipboard_pending_paint
                .replace(Some(clipboard_ui::PaintedFrame { revision, stamp }));
        }
    }
    fn finish_clipboard_paint(&self, ok: bool, w: i32, h: i32) {
        self.clipboard_paint_active.set(false);
        let pending = self.clipboard_pending_paint.borrow_mut().take();
        let proved = pending.filter(|p| {
            ok && self.page.get() == Page::Clipboard
                && p.revision == self.clipboard_revision.get()
                && p.stamp.width == w
                && p.stamp.height == h
        });
        self.clipboard_painted.replace(proved);
    }
    fn force_clipboard_privacy_paint(&self, w: Raw) {
        if !w.is_null()
            && self.window.get() == w
            && !self.suppressed.get()
            && !self.region_failed.get()
        {
            unsafe {
                UpdateWindow(w);
            }
        }
    }
    fn clipboard_action(&self, w: Raw, action: clipboard_ui::Action) {
        use clipboard_ui::Action;
        if !clipboard_ui::is_visible(self) {
            return;
        }
        self.invalidate_clipboard_actions();
        let had_raw = {
            let c = self.clipboard.borrow();
            c.has_raw_preview() || c.has_toast_payload()
        };
        match action {
            Action::Enable | Action::EnableText | Action::EnableImages => {
                use crate::island_model::clipboard::ToastMode;
                let mode = match action {
                    Action::EnableText => ToastMode::Text,
                    Action::EnableImages => ToastMode::Images,
                    _ => ToastMode::Generic,
                };
                let Some(candidate) = clipboard_ui::foreground_candidate(w) else {
                    self.clipboard.borrow_mut().no_source();
                    self.redraw();
                    return;
                };
                if !self.clipboard.borrow_mut().register_consent(w) {
                    self.redraw();
                    return;
                }
                // No RefCell borrow across modal nested-loop dispatch.
                let confirmed = clipboard_ui::consent(w, &candidate, mode);
                if clipboard_ui::is_visible(self) {
                    if self
                        .clipboard
                        .borrow_mut()
                        .activate(w, candidate, confirmed, mode)
                        && unsafe { SetTimer(w, clipboard_ui::TICK, 200, null_mut()) } == 0
                    {
                        self.revoke_clipboard(w);
                    }
                } else {
                    self.revoke_clipboard(w);
                }
            }
            Action::Search => {
                self.clipboard.borrow_mut().hide_for_modal();
                self.drawn.set(None);
                self.redraw();
                self.force_clipboard_privacy_paint(w);
                if let Some(query) = clipboard_ui::search(w)
                    && clipboard_ui::is_visible(self)
                {
                    self.clipboard.borrow_mut().apply_search(query);
                }
            }
            _ => self.clipboard.borrow_mut().action(w, action),
        }
        self.drawn.set(None);
        self.redraw();
        if had_raw && !self.clipboard.borrow().has_raw_preview() {
            self.force_clipboard_privacy_paint(w);
        }
    }
    fn clipboard_tick(&self, w: Raw) {
        let visible = clipboard_ui::is_visible(self);
        let mut view = self.clipboard.borrow_mut();
        let had_raw = view.has_raw_preview() || view.has_toast_payload();
        let changed = view.tick(w, visible);
        let clear = had_raw && changed;
        if !view.needs_tick() {
            unsafe {
                KillTimer(w, clipboard_ui::TICK);
            }
        }
        drop(view);
        if changed {
            self.drawn.set(None);
            self.paint_layout(false);
            self.redraw();
            if clear {
                self.force_clipboard_privacy_paint(w);
            }
        }
    }
    fn revoke_clipboard(&self, w: Raw) {
        self.clipboard.borrow_mut().revoke(w);
        self.invalidate_clipboard_actions();
        self.clipboard_toast_painted.set(None);
        self.invalidate_border_cache();
        self.drawn.set(None);
    }
    fn clear_game_tile(&self, terminal: bool) {
        if terminal {
            self.game_icon_retired.set(true);
        }
        if self.game_tile.take().is_some() {
            self.prepared.borrow_mut().take();
            self.redraw();
            self.force_clipboard_privacy_paint(self.window.get());
        }
    }
    fn cue_projection(
        &self,
        s: gaming_snapshot::Snapshot,
        now: u64,
    ) -> Option<(gaming_snapshot::View, u64)> {
        let (v, mut ttl) = s.project(now)?;
        if let Some(n) = v.cue {
            let mut g = self.game_cue_gate.get();
            let until = g.view(n, now);
            self.game_cue_gate.set(g);
            ttl = ttl.min(until?);
        }
        Some((v, ttl))
    }
    fn cue_hover(&self, on: bool) {
        let Some(s) = self.live_gaming.get() else {
            return;
        };
        let now = gaming_snapshot::now();
        let Some(c) = s.project(now).and_then(|v| v.0.cue) else {
            return;
        };
        let mut g = self.game_cue_gate.get();
        let changed = g.interaction(c, now, on);
        self.game_cue_gate.set(g);
        if changed {
            gaming_snapshot::recheck();
        }
    }
    fn to_page(&self, p: Page) {
        self.game_cue_open.set(None);
        self.game_chart_details.set(false);
        self.game_chart_axis.set(None);
        self.keyboard.clear();
        if p == Page::Pc && self.page.get() == Page::Pc {
            self.request_pc();
            return;
        }
        self.cancel_pc();
        self.clear_notes_fence();
        self.next_volume_revision();
        self.drawn.set(None);
        self.aurora_presented.set(false);
        #[cfg(feature = "gsmtc-media")]
        self.media_presented.set(0);
        #[cfg(feature = "gsmtc-media")]
        self.seek_painted.set(None);
        if p != Page::Home {
            self.stop_home_system();
        }
        if !matches!(p, Page::Home | Page::Pc) {
            self.stop_load();
        }
        self.invalidate_clipboard_actions();
        let previous = self.page.replace(p);
        let changed = previous != p;
        if previous == Page::Clipboard && changed {
            self.clipboard.borrow_mut().leave_page();
        }
        if p == Page::Clipboard {
            self.clipboard.borrow_mut().enter_page();
        }

        if changed {
            let now = Instant::now();
            self.cursor_glow.set(behavior::CursorGlow::new(now));
            self.press_light.set(None);
            let previous_index = Page::TABS.iter().position(|v| *v == previous);
            let next_index = Page::TABS.iter().position(|v| *v == p);
            let motion = previous_index
                .zip(next_index)
                .filter(|_| {
                    self.living.get().micro
                        && !self.living.get().energy
                        && self.frame.get().is_some_and(|g| !g.compact() && !g.morph)
                })
                .map(|(a, b)| {
                    let from = self.tab_motion.get().map_or(a as f32, |m| m.sample(now).0);
                    behavior::TabMotion::new(from, b as f32, now)
                });
            self.tab_motion.set(motion);
            self.start_light();
        }
        if p == Page::Widgets {
            self.widgets_result.set(RouteResult::Ready);
        }
        self.volume_read.set(None);
        self.paint_layout(true);
        if p == Page::Volume {
            self.read_volume_page()
        } else if p == Page::Pc {
            self.request_pc()
        } else if p == Page::Tools {
            self.explicit_tools_open()
        }
        self.sync_home_system();
        self.redraw();
        if previous == Page::Clipboard && changed {
            self.force_clipboard_privacy_paint(self.window.get());
        }
    }
    fn logical(&self, v: i32) -> i32 {
        let dpi = self.dpi() as i32;
        (v * 96 + dpi / 2) / dpi
    }
    fn fit_y(&self, y: i32) -> i32 {
        let nominal = self.page.get().size().1;
        let fit = self.content_height.get();
        if y <= 104 || fit >= nominal {
            return y;
        }
        if self.page.get() == Page::Widgets && fit >= 360 {
            return scene::widget_fit_y(y, fit);
        }
        104 + (y - 104) * (fit - 104).max(1) / (nominal - 104)
    }
    fn original_y(&self, y: i32) -> i32 {
        let nominal = self.page.get().size().1;
        let fit = self.content_height.get();
        if y <= 104 || fit >= nominal {
            return y;
        }
        if self.page.get() == Page::Widgets && fit >= 360 {
            return scene::widget_original_y(y, fit);
        }
        104 + (y - 104) * (nominal - 104) / (fit - 104).max(1)
    }
    fn can_paint_controls(&self, w: Raw, r: Rect) -> bool {
        // A clock reaching its target does not make the last partially
        // presented frame interactive until a settled presentation arrives.
        self.frame.get().is_some_and(|g| !g.compact() && !g.morph)
            && self.focus_pointer_available(w)
            && self.curve.get().to == 1.
            && !self.curve.get().animating(Instant::now())
            && r.r >= self.dip(340)
            && self.content_height.get() >= self.page.get().size().1.min(360)
            && self.logical(r.b) >= self.content_height.get()
    }
    fn cancel_compact_press(&self) {
        if self.press_arm.get() != PressArm::Idle {
            self.press_arm.set(PressArm::Cancelled);
        }
    }
    fn press_part(&self, w: Raw, x: i32, y: i32) -> Option<PressPart> {
        if !self.focus_pointer_available(w) {
            return None;
        }
        let g = self.frame.get()?;
        if !g.compact() && !g.morph {
            return Some(PressPart::Expanded(self.page.get()));
        }
        let source = self.capsule_at(x, y)?;
        if g.morph && source == g.source {
            return Some(PressPart::Moving(
                source,
                self.page.get(),
                self.curve.get().to == 1.,
            ));
        }
        match source {
            1 => Some(PressPart::Core),
            #[cfg(feature = "gsmtc-media")]
            0 if self.track_pill() => {
                let r = g.row.media?;
                let a = scene::pill_action(r);
                if r.r - r.l >= 104
                    && x >= self.dip(a.l)
                    && x < self.dip(a.r)
                    && y >= self.dip(a.t)
                    && y < self.dip(a.b)
                {
                    let generation = self.media_presented.get();
                    let v = self.media_view.borrow();
                    let action = v
                        .actions()
                        .find(|a| matches!(a, Action::Play | Action::Pause))?;
                    (generation != 0 && v.accepts(Request { generation, action }))
                        .then_some(PressPart::Transport(generation, v.track_revision, action))
                } else {
                    Some(PressPart::Media)
                }
            }
            2 => {
                #[cfg(any(test, feature = "gsmtc-media"))]
                if self.privacy_fixture() != 0 || self.has_privacy_pill() {
                    let r = g.row.activity?;
                    return Some(
                        if self.focus.get() != Focus::Idle
                            && r.r - r.l >= 175
                            && x >= self.dip(r.r - 68)
                        {
                            PressPart::Timer
                        } else {
                            PressPart::Privacy
                        },
                    );
                }
                if self.focus.get() != Focus::Idle {
                    Some(PressPart::Timer)
                } else {
                    self.clipboard_feedback()
                        .filter(|k| self.clipboard_toast_painted.get() == Some(*k))
                        .map(|k| PressPart::Clipboard(k, self.clipboard_revision.get()))
                }
            }
            _ => None,
        }
    }
    fn click(&self, w: Raw, x: i32, y: i32) {
        let mut r = Rect::default();
        if !self.focus_pointer_available(w) || unsafe { GetClientRect(w, &mut r) } == 0 {
            return;
        }
        if x < 0 || y < 0 || x >= r.r || y >= r.b {
            return;
        }
        let lw = self.logical(r.r);
        let h = self.logical(r.b);
        let hit = |r: Rect| {
            x >= self.dip(r.l)
                && x < self.dip(r.r)
                && y >= self.dip(self.fit_y(r.t))
                && y < self.dip(self.fit_y(r.b))
        };
        let Some(frame) = self.frame.get() else {
            return;
        };
        let slot = self.capsule_at(x, y);
        if frame.morph && slot == Some(frame.source) {
            if self.hover.get() {
                self.pinned.set(true);
                self.hover.set(false);
                self.cancel_auto_leave();
            } else {
                self.toggle_expansion();
            }
            return;
        }
        let open = !frame.compact() && !frame.morph;
        if !open {
            let Some(source) = slot else { return };
            self.origin.set(source);
        }
        if open && hit(scene::close_area(lw)) {
            self.dismiss_expansion();
            return;
        }
        if !open {
            let layout = self.compact_layout(lw);
            #[cfg(feature = "gsmtc-media")]
            if let Some(media) = layout.media.filter(|region| hit(*region))
                && self.track_pill()
            {
                if hit(scene::pill_action(media)) && media.r - media.l >= 104 {
                    let generation = self.media_presented.get();
                    let action = self
                        .media_view
                        .borrow()
                        .actions()
                        .find(|a| matches!(a, Action::Play | Action::Pause));
                    if let Some(action) = action
                        && generation != 0
                        && self
                            .media_view
                            .borrow()
                            .accepts(Request { generation, action })
                    {
                        self.media_command(generation, action);
                    }
                } else {
                    self.cancel_auto_leave();
                    self.pinned.set(true);
                    self.hover.set(false);
                    self.to_page(Page::Music);
                    self.target();
                }
                return;
            }
            if layout.activity.is_some_and(hit) && self.compact_activity_widths().1 != 0 {
                #[cfg(feature = "gsmtc-media")]
                if self.has_privacy_pill() {
                    let timer = self.focus.get() != Focus::Idle
                        && layout
                            .activity
                            .is_some_and(|r| r.r - r.l >= 175 && x >= self.dip(r.r - 68));
                    self.cancel_auto_leave();
                    self.pinned.set(true);
                    self.hover.set(false);
                    self.to_page(if timer { Page::Timer } else { Page::Privacy });
                    self.target();
                    return;
                }
                #[cfg(test)]
                if self.privacy_fixture() != 0 {
                    self.cancel_auto_leave();
                    self.pinned.set(true);
                    self.hover.set(false);
                    let timer = layout
                        .activity
                        .is_some_and(|r| r.r - r.l >= 175 && x >= self.dip(r.r - 68))
                        && self.focus.get() != Focus::Idle;
                    self.to_page(if timer {
                        Page::Timer
                    } else {
                        Page::PrivacyFixture
                    });
                    self.target();
                    return;
                }
                if self.focus.get() != Focus::Idle {
                    self.cancel_auto_leave();
                    self.pinned.set(true);
                    self.hover.set(false);
                    self.to_page(Page::Timer);
                    self.target();
                } else if let Some(kind) = self.clipboard_feedback()
                    && self.clipboard_toast_painted.get() == Some(kind)
                {
                    self.clipboard.borrow_mut().discard_feedback();
                    self.clipboard_toast_painted.set(None);
                    self.cancel_auto_leave();
                    self.pinned.set(true);
                    self.hover.set(false);
                    self.to_page(Page::Clipboard);
                    self.target();
                }
                return;
            }
            if hit(layout.core) {
                if !frame.morph
                    && let Some(n) = paint::visible_game(self).and_then(|v| v.cue)
                {
                    self.cancel_auto_leave();
                    self.pinned.set(true);
                    self.hover.set(false);
                    self.to_page(Page::Pc);
                    self.game_cue_open.set(Some(n.event));
                    self.target();
                    return;
                }
                if !frame.morph
                    && !self.pinned.get()
                    && self.curve.get().to == 0.
                    && paint::visible_game(self).is_some_and(|v| v.chart.is_some())
                {
                    self.cancel_auto_leave();
                    self.pinned.set(true);
                    self.hover.set(false);
                    self.to_page(Page::Pc);
                    self.game_chart_axis.set(Some(false));
                    self.target();
                    return;
                }
                if frame.morph {
                    self.pinned.set(true);
                    self.hover.set(false);
                    self.to_page(Page::Home);
                    self.target();
                } else if self.pinned.get() || self.hover.get() || self.curve.get().to == 1. {
                    self.dismiss_expansion();
                } else {
                    self.to_page(Page::Home);
                    self.toggle_expansion();
                }
            }
            return;
        }
        let pill = scene::pill(lw, scene::COMPACT_W.min((lw - 80).max(1)));
        if hit(pill) {
            if self.hover.get() {
                self.cancel_auto_leave();
                self.pinned.set(true);
                self.hover.set(false);
            } else {
                self.toggle_expansion();
            }
            return;
        }
        if self.drawn.get() != Some((self.page.get(), lw, h)) || !self.can_paint_controls(w, r) {
            return;
        }
        if self.page.get() == Page::Clipboard {
            // Authorize from the *painted* metadata map, never a remapped
            // dynamic scene. Expiry can change row order before a timer tick.
            let painted = self.clipboard_painted.borrow().clone();
            let Some(painted) = painted else {
                self.redraw();
                return;
            };
            let fresh = self
                .clipboard
                .borrow()
                .frame(lw, Instant::now(), false)
                .stamp(lw, self.original_y(h));
            if !painted.current(self.clipboard_revision.get(), &fresh) {
                self.redraw();
                return;
            }
            if let Some(action) = painted
                .stamp
                .actions
                .iter()
                .find(|action| hit(action.area()))
                .map(|action| action.action)
            {
                self.cancel_auto_leave();
                self.pinned.set(true);
                self.hover.set(false);
                self.clipboard_action(w, action);
                return;
            }
        }
        let Some(b) = scene::buttons(self, lw)
            .into_iter()
            .filter(|b| !matches!(b.target, Target::Clipboard(_)))
            .find(|b| b.fits(lw, self.original_y(h)) && hit(b.area))
        else {
            return;
        };
        // Explicit use of a real control ends hover-preview expiry before any modal action.
        self.cancel_auto_leave();
        self.pinned.set(true);
        self.hover.set(false);
        if scene::is_home_tile(self.page.get(), b.target) {
            self.activate_home_route(b.target);
            return;
        }
        match b.target {
            Target::ShowCue => {
                if self.page.get() == Page::Pc
                    && let Some(n) = paint::visible_game(self).and_then(|v| v.cue)
                {
                    self.game_cue_open.set(Some(n.event));
                    self.drawn.set(None);
                    self.redraw();
                }
            }
            Target::DismissCue => {
                if let Some(n) = paint::visible_game(self).and_then(|v| v.cue)
                    && self.game_cue_open.get() == Some(n.event)
                {
                    let mut g = self.game_cue_gate.get();
                    g.retire();
                    self.game_cue_gate.set(g);
                    self.game_cue_open.set(None);
                    self.drawn.set(None);
                    self.prepared.borrow_mut().take();
                    self.redraw();
                    gaming_snapshot::recheck();
                }
            }
            Target::GameChartDetails => {
                if self.page.get() == Page::Pc
                    && self.game_chart_axis.get().is_some()
                    && paint::visible_game(self).is_some_and(|v| v.chart.is_some())
                {
                    self.game_chart_details.set(!self.game_chart_details.get());
                    self.drawn.set(None);
                    self.prepared.borrow_mut().take();
                    self.redraw();
                }
            }
            Target::GameChart(axis) => {
                if self.page.get() == Page::Pc
                    && (axis.is_none()
                        || paint::visible_game(self).is_some_and(|v| v.chart.is_some()))
                {
                    self.game_chart_details.set(false);
                    self.game_chart_axis.set(axis);
                    self.drawn.set(None);
                    self.prepared.borrow_mut().take();
                    self.redraw();
                }
            }
            Target::Tab(p) => {
                self.pinned.set(true);
                self.to_page(p);
            }
            #[cfg(feature = "gsmtc-media")]
            Target::PrivacyPermission => self.privacy.toggle(self, w),
            #[cfg(feature = "gsmtc-media")]
            Target::PrivacyMore => {
                self.privacy.forward();
                self.redraw();
            }
            Target::Settings(link) => load::open_settings(link),
            Target::Focus => self.set_focus(self.focus.get().primary()),
            Target::Cancel => self.set_focus(FocusCommand::Cancel),
            Target::Presets => focus_popup(w, self),
            Target::Volume => {
                popup(w, self);
                if self.page.get() == Page::Volume && self.focus_pointer_available(w) {
                    self.read_volume_page()
                }
            }
            Target::Refresh => {
                if self.page.get() == Page::Volume {
                    self.read_volume_page()
                } else if self.page.get() == Page::Pc {
                    self.request_pc()
                } else {
                    *self.power.borrow_mut() = sample_power();
                    self.redraw()
                }
            }
            Target::Clipboard(_) => self.redraw(), // no unpainted/recomputed clipboard action fallback
            Target::NotesLanding => {
                // The exact painted scene/page + reachable client were checked
                // above. Never mint a fresh fence at click: an expired or
                // replaced Studio generation must reject this old gesture.
                if self.page.get() == Page::Tools {
                    let expected = self.notes_fence.borrow().clone();
                    let result = expected
                        .as_ref()
                        .and_then(|fence| {
                            self.studio_route
                                .as_ref()
                                .and_then(Weak::upgrade)
                                .map(|route| route.request_notes(fence))
                        })
                        .unwrap_or(RouteResult::Unavailable);
                    if result == RouteResult::Unavailable || result == RouteResult::StudioExists {
                        self.clear_notes_fence();
                    }
                    self.notes_result.set(result);
                    self.redraw();
                }
            }
            Target::WidgetEditor => {
                // Same live owned, actually painted client and exact current target
                // checks above. No launch on opening the catalog or hover.
                if self.page.get() == Page::Widgets {
                    let result = self
                        .studio_route
                        .as_ref()
                        .and_then(Weak::upgrade)
                        .map_or(RouteResult::Unavailable, |route| route.request_widgets());
                    self.widgets_result.set(result);
                    self.redraw();
                }
            }
            Target::Aurora => {
                if self.aurora_presented.get() {
                    self.request_aurora()
                }
            }
            #[cfg(feature = "gsmtc-media")]
            Target::EnableMedia => {
                if !self.media_enabled.get() {
                    self.toggle_media();
                }
            }
            #[cfg(feature = "gsmtc-media")]
            Target::Players => {
                if self.media_presented.get() != 0 {
                    media_popup(w, self)
                }
            }
            #[cfg(feature = "gsmtc-media")]
            Target::LyricImport => {
                if let Some(key) = self.track_key()
                    && self.lyric_pending.borrow().is_none()
                {
                    if let Some(p) = lyrics_pick::open(key) {
                        self.lyric_pending.replace(Some(p));
                        if unsafe { SetTimer(w, LYRIC_TICK, 100, null_mut()) } == 0 {
                            self.lyric_pending.borrow_mut().take();
                            self.lyric_status.set("Диалог недоступен");
                        } else {
                            self.lyric_status.set("Выбор локального файла…");
                        }
                    } else {
                        self.lyric_status.set("Диалог уже открыт или недоступен");
                    }
                    self.redraw();
                }
            }
            #[cfg(feature = "gsmtc-media")]
            Target::LyricScroll(delta) => {
                let key = self.track_key();
                let p = self.media_view.borrow().timeline.map(|t| t.elapsed_ms());
                let mut local = self.local_lyrics.borrow_mut();
                let doc = local.reconcile(key);
                self.lyric_view.borrow_mut().scroll(
                    key,
                    doc,
                    p,
                    self.lyric_offset.get(),
                    6,
                    delta as isize,
                );
                self.redraw();
            }
            #[cfg(feature = "gsmtc-media")]
            Target::LyricFollow => {
                self.lyric_view.borrow_mut().follow();
                self.redraw();
            }
            #[cfg(feature = "gsmtc-media")]
            Target::LyricOffset(delta) => {
                self.lyric_offset
                    .set((self.lyric_offset.get() + delta as i64).clamp(-60_000, 60_000));
                self.redraw();
            }
            #[cfg(feature = "gsmtc-media")]
            Target::MediaLayout(layout) => {
                self.media_layout.set(layout);
                self.seek_painted.set(None);
                self.drawn.set(None);
                self.redraw();
            }
            #[cfg(feature = "gsmtc-media")]
            Target::MediaSeek => {
                use crate::island_media_center::Seek;
                let Some((cookie, generation, timeline)) = self.seek_painted.take() else {
                    return;
                };
                let old = self.media_view.borrow().clone();
                if generation != self.media_presented.get()
                    || old.generation != generation
                    || old.timeline != Some(timeline)
                {
                    return;
                }
                let seek = scene::media_seek(lw, self.media_layout.get());
                let (left, right) = (self.dip(seek.l), self.dip(seek.r));
                if right <= left {
                    return;
                }
                let elapsed = timeline.duration_ms() * (x - left).clamp(0, right - left) as i64
                    / (right - left) as i64;
                let req = Seek {
                    generation,
                    elapsed_ms: elapsed,
                };
                let accepted = old.accepts_seek(req)
                    && self
                        .media_client
                        .borrow()
                        .as_ref()
                        .filter(|c| c.cookie == cookie)
                        .is_some_and(|c| c.seek(req));
                let mut view = self.media_view.borrow_mut();
                view.timeline = None;
                view.actions = 0;
                view.result = if accepted {
                    "Ожидание перемотки"
                } else {
                    "Перемотка недоступна"
                };
                drop(view);
                if !accepted && let Some(c) = self.media_client.borrow().as_ref() {
                    c.refresh()
                }
                self.media_presented.set(0);
                self.redraw();
            }
            #[cfg(feature = "gsmtc-media")]
            Target::Transport(action) => {
                let generation = self.media_presented.get();
                if generation != 0
                    && self
                        .media_view
                        .borrow()
                        .accepts(Request { generation, action })
                {
                    self.media_command(generation, action);
                }
            }
        }
    }
    fn request_aurora(&self) {
        let result = self
            .studio_route
            .as_ref()
            .and_then(Weak::upgrade)
            .map_or(RouteResult::Unavailable, |route| route.request_aurora());
        self.aurora_result.set(result);
        self.redraw();
    }

    #[cfg(feature = "gsmtc-media")]
    fn toggle_media(&self) {
        self.media_enabled.set(!self.media_enabled.get());
        if self.media_enabled.get() && !self.suppressed.get() {
            self.open_media();
        } else {
            self.close_media();
        }
        self.to_page(if self.media_enabled.get() {
            Page::Music
        } else {
            Page::Home
        });
    }
    #[cfg(feature = "gsmtc-media")]
    fn open_media(&self) {
        if self.reference_scene() {
            return;
        }
        if self.media_enabled.get()
            && !self.region_failed.get()
            && !self.suppressed.get()
            && self.media_client.borrow().is_none()
        {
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
        #[cfg(feature = "gsmtc-media")]
        self.seek_painted.set(None);
    }
    #[cfg(feature = "gsmtc-media")]
    fn track_key(&self) -> Option<crate::island_media_center::TrackKey> {
        let v = self.media_view.borrow();
        if !self.media_enabled.get()
            || v.track_revision == 0
            || (v.title.is_empty() && v.artist.is_empty())
        {
            return None;
        }
        self.media_client
            .borrow()
            .as_ref()
            .filter(|c| c.track_is_current(v.track_revision))
            .map(|c| crate::island_media_center::TrackKey {
                client_cookie: c.cookie,
                track_revision: v.track_revision,
            })
    }
    #[cfg(feature = "gsmtc-media")]
    fn revoke_lyrics(&self) {
        self.lyric_pending.borrow_mut().take();
        self.local_lyrics.borrow_mut().reconcile(None);
        self.lyric_offset.set(0);
        self.lyric_status.set("");
        self.lyric_view.borrow_mut().follow();
        let w = self.window.get();
        if !w.is_null() {
            unsafe { KillTimer(w, LYRIC_TICK) };
        }
    }
    #[cfg(feature = "gsmtc-media")]
    fn poll_lyrics(&self) {
        let current = self.track_key();
        if self.suppressed.get()
            || self.passthrough.get()
            || self
                .lyric_pending
                .borrow()
                .as_ref()
                .is_some_and(|p| Some(p.key) != current)
        {
            self.revoke_lyrics();
            self.redraw();
            return;
        }
        let result =
            self.lyric_pending
                .borrow()
                .as_ref()
                .and_then(|p| match p.receiver.try_recv() {
                    Ok(v) => Some((p.key, v)),
                    Err(std::sync::mpsc::TryRecvError::Disconnected) => Some((p.key, None)),
                    Err(_) => None,
                });
        if let Some((key, doc)) = result {
            self.lyric_pending.borrow_mut().take();
            unsafe { KillTimer(self.window.get(), LYRIC_TICK) };
            let attached =
                doc.is_some_and(|doc| self.local_lyrics.borrow_mut().attach(key, current, doc));
            self.lyric_status.set(if attached {
                "Локальный текст"
            } else {
                "Отменено или файл недоступен"
            });
            if attached {
                self.lyric_offset.set(0);
                self.lyric_view.borrow_mut().follow();
            }
            self.redraw();
        }
    }
    #[cfg(feature = "gsmtc-media")]
    fn close_media(&self) {
        self.stop_wave();
        self.revoke_lyrics();
        self.media_client.borrow_mut().take();
        *self.media_view.borrow_mut() = Snapshot::default();
        self.media_presented.set(0);
        #[cfg(feature = "gsmtc-media")]
        self.seek_painted.set(None);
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
        #[cfg(feature = "gsmtc-media")]
        self.seek_painted.set(None);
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
        #[cfg(feature = "gsmtc-media")]
        self.seek_painted.set(None);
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
        let d = if d == 0 { 96 } else { d.clamp(48, 768) };
        // The owner's size preference scales geometry, text and hit areas together.
        d * self.look.get().scale / 100
    }
    fn set_look(&self, look: look::Look) {
        if self.look.replace(look) == look {
            return;
        }
        self.cursor_glow
            .set(behavior::CursorGlow::new(Instant::now()));
        self.border_cache_blocked.set(false);
        self.invalidate_border_cache();
        if self.flat.get() {
            unsafe { SetLayeredWindowAttributes(self.window.get(), 0, look.alpha(), 2) };
        }
        if look.click && !self.pinned.get() {
            self.hover.set(false);
        }
        self.drawn.set(None);
        self.target();
        self.paint_layout(true);
        self.redraw();
    }
    fn dip(&self, v: i32) -> i32 {
        (v * (self.dpi() as i32) + 48) / 96
    }
    fn invalidate_border_cache(&self) {
        self.border_cache_epoch
            .set(self.border_cache_epoch.get().wrapping_add(1));
        self.border_cache.borrow_mut().take();
    }
    fn redraw(&self) {
        self.clipboard_toast_painted.set(None);
        self.invalidate_clipboard_actions();
        self.invalidate_border_cache();
        self.sync_border();
        let w = self.window.get();
        if !w.is_null() {
            unsafe { InvalidateRect(w, null(), 0) };
        }
    }
    fn fail_geometry(&self, w: Raw) {
        self.aurora_motion_art.borrow_mut().take();
        self.leave_route_keyboard(w, true);
        self.cancel_compact_press();
        self.cursor_glow
            .set(behavior::CursorGlow::new(Instant::now()));
        #[cfg(feature = "gsmtc-media")]
        self.privacy.stop(w);
        self.revoke_clipboard(w);
        self.cancel_pc();
        self.clear_notes_fence();
        self.sync_field(0);
        self.region_failed.set(true);
        self.stop_home_system();
        self.stop_load();
        self.cancel_auto_leave();
        self.sync_border();
        self.drawn.set(None);
        self.aurora_presented.set(false);
        self.hover_blocked.set(false);
        self.volume_read.set(None);
        self.next_volume_revision();
        unsafe {
            ShowWindow(w, 0);
            KillTimer(w, load::LOAD_TICK);
            KillTimer(w, CLOCK_TICK);
            KillTimer(w, FOCUS_TICK);
            KillTimer(w, MOTION_TICK);
        }
        #[cfg(feature = "gsmtc-media")]
        self.close_media();
    }
    fn paint_layout(&self, force: bool) {
        if self.suppressed.get() {
            return;
        }
        let w = self.window.get();
        let now = Instant::now();
        let t = self.curve.get().value(now) as f32;
        #[cfg(all(test, feature = "gsmtc-media"))]
        let t = self.qa_morph_progress.get().unwrap_or(t);
        if monitor_info(self.mon.get()).is_none() {
            self.mon.set(unsafe { MonitorFromWindow(w, 1) });
        }
        let Some(info) = monitor_info(self.mon.get()) else {
            return;
        };
        let area = info.work;
        let dpi = self.dpi();
        let dpi_changed = self.frame_dpi.replace(dpi) != dpi;
        let (ew, nominal) = self.page.get().size();
        #[cfg(any(test, nexora_clipboard_hosted_qa))]
        let ew = self
            .qa_width
            .get()
            .map_or(ew, |limit| limit.clamp(340, 850));
        let eh = nominal.min(self.logical((area.b - area.t - self.dip(12)).max(1)));
        #[cfg(any(test, nexora_clipboard_hosted_qa))]
        let eh = self.qa_height.get().map_or(eh, |limit| eh.min(limit));
        self.content_height.set(eh);
        let cw = self.pill_width();
        let moving =
            self.curve.get().animating(now) && !self.flat.get() && !self.region_failed.get();
        #[cfg(all(test, feature = "gsmtc-media"))]
        let moving = self.qa_morph_progress.get().map_or(moving, |p| {
            p > 0. && p < 1. && !self.flat.get() && !self.region_failed.get()
        });
        if !moving || force || dpi_changed {
            self.prepared.borrow_mut().take();
        }
        if !moving || self.page.get() != Page::Aurora || self.private_pixel_surface() {
            self.aurora_motion_art.borrow_mut().take();
        }
        let allowed = self.field_allowed();
        if !allowed || moving || t > 0. {
            self.sync_field(0);
        }
        if !allowed {
            self.magnet.set(Default::default());
        } else if !moving && t == 0. && self.magnet.get().interval == 0 {
            self.sync_field(50);
        }
        let available = (area.r - area.l).max(1);
        let width = self
            .dip(if moving {
                cw.max(ew)
            } else if t > 0. {
                ew
            } else {
                cw
            })
            .min(available);
        let logical = self.logical(width);
        let (media_width, right_width) = self.compact_activity_widths();
        let mut sides = self.sides.get();
        let animate = !moving
            && t == 0.
            && self.frame.get().is_some_and(|g| g.compact())
            && !self.system_reduced.get()
            && !self.no_motion.get()
            && !self.behavior.get().reduced
            && !self.flat.get()
            && !high_contrast();
        let changing =
            sides[0].update(now, media_width, animate) | sides[1].update(now, right_width, animate);
        if changing && unsafe { SetTimer(w, MOTION_TICK, 15, null_mut()) } == 0 {
            sides[0].update(now, media_width, false);
            sides[1].update(now, right_width, false);
        }
        self.sides.set(sides);
        let layout = scene::compact_layout_sized(
            logical,
            sides[0].visible_width(),
            sides[1].visible_width(),
        );
        let row = self.magnet.get().row(layout, logical);
        let goal_w = ew.min(logical);
        let goal_x = (logical - goal_w) / 2;
        let target = scene::rect(goal_x, 0, goal_x + goal_w, eh);
        let mut frame = liquid::FrameGeometry::new(row, self.origin.get(), target, t, moving);
        if moving
            && !dpi_changed
            && let Some(old) = self.frame.get().filter(|f| f.morph)
        {
            let fresh = frame;
            frame.carry(old, self.curve.get().to == 1.);
            // A compact/source change may also narrow or re-center the native
            // client without changing the target dimensions. Never present a
            // carried panel beyond that client. The normal curve and gates
            // still own the phase and the next endpoint.
            if frame.panel.l < 0 || frame.panel.r > logical {
                frame = fresh;
            }
        }
        let bottom = if frame.compact() || frame.siblings() > 0. {
            frame
                .row
                .rects()
                .map(|r| r.b)
                .max()
                .unwrap_or(36)
                .max(frame.panel.b)
        } else {
            frame.panel.b
        };
        let height = self.dip(bottom).min((area.b - area.t).max(1));
        let old = self.frame.replace(Some(frame));
        let frame_changed = dpi_changed
            || old.is_none_or(|g| {
                g.panel != frame.panel
                    || g.target != frame.target
                    || g.morph != moving
                    || g.progress != t
            });
        let pad = self.dip(12);
        let compact = self.dip(cw).min((area.r - area.l).max(1));
        let anchor = match self.position.get() {
            1 => area.l + pad + compact / 2,
            2 => area.r - pad - compact / 2,
            _ => (area.l + area.r) / 2,
        };
        let x = (anchor - width / 2).clamp(area.l, (area.r - width).max(area.l));
        let top = if self.look.get().edge { 0 } else { pad };
        let y = (area.t + top).min(area.b - height);
        let size = (width, height);
        let signature =
            1 + media_width + right_width * 256 + (self.privacy_fixture() as i32) * 65536;
        let pill_changed = self.pill_seen.replace(signature) != signature;
        if force
            || changing
            || frame_changed
            || old.is_some_and(|g| g.row.media != row.media || g.row.activity != row.activity)
            || pill_changed
            || self.size.get() != size
            || (self.loose.get() && !moving)
        {
            if moving && self.keyboard.current().is_some() {
                self.keyboard.clear();
            }
            if self.size.get() != size {
                self.border_cache_blocked.set(false);
                self.invalidate_clipboard_actions();
            }
            self.invalidate_border_cache();
            self.drawn.set(None);
            self.aurora_presented.set(false);
            self.size.set(size);
            let place = Some((Point { x, y }, width, height));
            if moving {
                if !self.enter_loose(w) {
                    return;
                }
                if self.present(w, place) {
                    return;
                }
            } else if self.loose.get() {
                // The last step of the movement; the exact outline returns right after it.
                self.present(w, place);
            }
            self.loose.set(false);
            if unsafe { SetWindowPos(w, -1isize as Raw, x, y, width, height, REPOSITION & !0x0040) }
                == 0
            {
                self.fail_geometry(w);
                return;
            }
            // Transparent spaces between compact capsules are outside the actual
            // native window region, including the non-layered fallback.
            if !self.install_outline(w, width, height, 1) {
                self.fail_geometry(w);
                return;
            }
            let recovered = self.region_failed.replace(false);
            unsafe { ShowWindow(w, 4) }; // SW_SHOWNOACTIVATE
            if recovered {
                self.sync_border();
                self.focus.set(self.focus.get().tick(Instant::now()));
                self.arm_timer();
                self.schedule_clock();
                self.announce_timer();
                #[cfg(feature = "gsmtc-media")]
                self.open_media();
            }
            self.redraw();
        }
        self.sync_home_system();
    }
    fn preview(&self, x: i32, y: i32) {
        let Some(i) = self.capsule_at(x, y) else {
            return;
        };
        // A passive game notice never arms a hover-preview or changes keyboard focus.
        if i == 1 && paint::visible_game(self).is_some_and(|v| v.cue.is_some()) {
            return;
        }
        if self.look.get().click
            || self.hover_blocked.get()
            || self.pinned.get()
            || self.hover.get()
            || self.magnet.get().blocked
            || self.magnet.get().pressed.is_some()
            || !self.focus_pointer_available(self.window.get())
        {
            return;
        }
        let current = self.logical(self.size.get().0);
        if !liquid::parts(self.rest_layout(current))[i]
            .is_some_and(|r| self.shape(r, 0.).cover(x, y) > 0)
        {
            return;
        }
        self.origin.set(i);
        let page = match i {
            #[cfg(feature = "gsmtc-media")]
            0 => Page::Music,
            #[cfg(feature = "gsmtc-media")]
            2 if self.has_privacy_pill()
                && !self
                    .frame
                    .get()
                    .and_then(|g| g.row.activity)
                    .is_some_and(|r| r.r - r.l >= 175 && x >= self.dip(r.r - 68)) =>
            {
                Page::Privacy
            }
            #[cfg(test)]
            2 if self.privacy_fixture() != 0
                && !self
                    .frame
                    .get()
                    .and_then(|g| g.row.activity)
                    .is_some_and(|r| r.r - r.l >= 175 && x >= self.dip(r.r - 68)) =>
            {
                Page::PrivacyFixture
            }
            2 if self.focus.get() != Focus::Idle => Page::Timer,
            _ => Page::Home,
        };
        self.hover.set(true);
        if self.page.get() != page {
            self.to_page(page);
        }
        self.target();
    }
    fn cancel_auto_leave(&self) {
        self.auto_leave_since.set(None);
        unsafe { KillTimer(self.window.get(), AUTO_LEAVE_TICK) };
    }
    fn can_auto_leave(&self) -> bool {
        let b = self.behavior.get();
        b.auto_leave
            && !b.keep_open
            && self.hover.get()
            && !self.pinned.get()
            && !self.suppressed.get()
            && !self.region_failed.get()
            && !self.passthrough.get()
    }
    fn set_behavior(&self, next: behavior::Behavior) {
        let old = self.behavior.get();
        if old != next {
            if old.speed != next.speed || old.reverse != next.reverse {
                let _ = self.border_phase(Instant::now()); // integrate old rate before applying a new one
            }
            self.behavior.set(next);
            #[cfg(feature = "gsmtc-media")]
            if next.reduced {
                self.stop_wave();
            }
            self.cursor_glow
                .set(behavior::CursorGlow::new(Instant::now()));
            self.border_cache_blocked.set(false);
            self.border_memory_probe.set(None);
            self.invalidate_border_cache();
            self.cancel_auto_leave();
            self.target();
            self.redraw();
        }
    }
    fn border_cache_safe_scene(&self) -> bool {
        #[cfg(feature = "gsmtc-media")]
        if self.privacy.enabled() || self.page.get() == Page::Privacy {
            return false;
        }
        if self.page.get() == Page::Clipboard
            || self.clipboard_feedback().is_some()
            || self.has_clipboard_toast_payload()
        {
            return false;
        }
        // Do not copy even our own potentially private text-bearing frames into the
        // animation cache. The static contour still renders on these scenes.
        // Any future private Clipboard page or preview must explicitly opt out here.
        if self.curve.get().to != 1. {
            #[cfg(feature = "gsmtc-media")]
            if self.media_enabled.get() && self.focus.get() == Focus::Idle {
                return self
                    .media_view
                    .try_borrow()
                    .is_ok_and(|v| v.title.is_empty());
            }
            return true;
        }
        match self.page.get() {
            Page::Aurora | Page::Clipboard => false,
            #[cfg(test)]
            Page::PrivacyFixture => false,
            #[cfg(feature = "gsmtc-media")]
            Page::Music | Page::Privacy => false,
            Page::Home => {
                #[cfg(feature = "gsmtc-media")]
                {
                    !self.media_enabled.get()
                }
                #[cfg(not(feature = "gsmtc-media"))]
                true
            }
            Page::Pc | Page::Tools | Page::Widgets | Page::Power | Page::Timer | Page::Volume => {
                true
            }
        }
    }
    fn border_memory_available(&self) -> bool {
        #[cfg(test)]
        if self.force_cache_pressure.get() {
            return false;
        }
        let now = Instant::now();
        if let Some((at, ok)) = self.border_memory_probe.get()
            && now.duration_since(at) < std::time::Duration::from_secs(1)
        {
            return ok;
        }
        let ok = load::cache_memory_available();
        self.border_memory_probe.set(Some((now, ok)));
        ok
    }
    fn lighting_allowed(&self) -> bool {
        !self.behavior.get().reduced
            && !self.no_motion.get()
            && !self.system_reduced.get()
            && !high_contrast()
            && !self.suppressed.get()
            && !self.region_failed.get()
            && !self.window.get().is_null()
            && !self.flat.get()
            && unsafe { IsWindowVisible(self.window.get()) } != 0
            && !self.border_cache_blocked.get()
            && layer::cache_fits(self.size.get())
            && self.border_memory_available()
    }
    fn border_motion(&self) -> bool {
        let b = self.behavior.get();
        let enabled = self.frame.get().is_some_and(|g| g.morph)
            && (b.enabled(false) || b.enabled(true))
            || b.enabled(self.curve.get().to == 1.);
        b.border != 13 && enabled && !self.living.get().energy && self.lighting_allowed()
    }
    // A visible dynamic contour is not authority to duplicate private pixels.
    fn border_cache_eligible(&self) -> bool {
        self.border_motion()
            && self.frame.get().is_some_and(|g| !g.compact() && !g.morph)
            && self.curve.get().to == 1.
            && !self.curve.get().animating(Instant::now())
            && self.light_since.get().is_none()
            && !(self.cursor_allowed() && self.cursor_glow.get().sample(Instant::now()).1)
            && !self.private_pixel_surface()
            && !self.border_cache_blocked.get()
            && self.border_cache_safe_scene()
    }
    fn ambient_motion(&self) -> bool {
        let l = self.living.get();
        l.ambient != 0
            && !l.energy
            && self.look.get().theme != 4
            && self.frame.get().is_some_and(|g| !g.compact() && !g.morph)
            && self.lighting_allowed()
    }
    fn set_living(&self, next: behavior::Living) {
        if self.living.replace(next) != next {
            #[cfg(feature = "gsmtc-media")]
            if next.energy {
                self.stop_wave();
            }
            self.ambient_bucket.set(u64::MAX);
            self.cursor_glow
                .set(behavior::CursorGlow::new(Instant::now()));
            self.prepared.borrow_mut().take();
            self.redraw();
        }
    }
    // Only the quiet, visible gaming readout gets the lower contour rate. Keep
    // normal K timings on every public page, on events, and while interacting.
    fn steady_gaming_contour(&self, compact: bool) -> bool {
        let Some(s) = self.live_gaming.get() else {
            return false;
        };
        let now = Instant::now();
        if self.suspended.get()
            || !self.frame.get().is_some_and(|g| !g.morph)
            || self.curve.get().animating(now)
            || self.light_since.get().is_some()
            || self.sides.get().iter().any(liquid::SideMotion::moving)
            || (self.cursor_allowed() && self.cursor_glow.get().sample(now).1)
        {
            return false;
        }
        let Some((v, _)) = s.project(gaming_snapshot::now()) else {
            return false;
        };
        !v.hide_owned
            && v.cue.is_none()
            && v.alert.is_none()
            && v.pressure.is_none()
            && (compact
                || (self.page.get() == Page::Pc
                    && self.game_chart_axis.get().is_some()
                    && v.chart.is_some()
                    && self.logical(self.size.get().0) >= 340))
    }
    fn sync_border(&self) {
        let w = self.window.get();
        let interval = if self.border_motion() {
            let compact = self.frame.get().is_some_and(|g| g.compact());
            if self.steady_gaming_contour(compact) {
                if compact { 60 } else { 100 }
            } else if self.border_cache_eligible() || compact {
                40
            } else {
                80
            }
        } else if self.ambient_motion() {
            120
        } else {
            0
        };
        if !self.border_cache_eligible() {
            self.border_cache.borrow_mut().take();
        }
        if interval != 0 && (!self.border_timer.get() || self.border_interval.get() != interval) {
            let ok = unsafe { SetTimer(w, BORDER_TICK, interval, null_mut()) } != 0;
            self.border_timer.set(ok);
            self.border_interval.set(if ok { interval } else { 0 });
            if !ok {
                unsafe { KillTimer(w, BORDER_TICK) };
            }
        } else if interval == 0 {
            if self.border_timer.replace(false) {
                unsafe { KillTimer(w, BORDER_TICK) };
            }
            self.border_interval.set(0);
            let mut clock = self.flow_clock.get();
            clock.advance(Instant::now(), 100, false, 1., false);
            self.flow_clock.set(clock);
            self.invalidate_border_cache();
        }
    }
    fn border_phase(&self, now: Instant) -> f32 {
        let b = self.behavior.get();
        let mut clock = self.flow_clock.get();
        // Use the same logical moving rectangle and radius as renderer shapes.
        // Fractional rate smoothly adapts as the perimeter changes. Compact
        // lanes share the clock and preserve their own rounded geometry.
        let ratio = self.frame.get().map_or(1., |g| {
            if g.compact() {
                return 1.;
            }
            let start = liquid::parts(g.row)[g.source].unwrap_or(g.row.core);
            let length = |s: layer::Shape| {
                2. * ((s.area.r - s.area.l + s.area.b - s.area.t) as f32 - 4. * s.radius)
                    + std::f32::consts::TAU * s.radius
            };
            (length(self.shape(start, 0.)) / length(self.shape(g.panel, g.progress)).max(1.))
                .clamp(0.12, 1.)
        });
        let allowed = self.border_motion();
        #[cfg(all(test, feature = "gsmtc-media"))]
        let before = clock.diagnostic();
        let phase = clock.advance(now, b.speed, b.reverse, ratio, allowed);
        #[cfg(all(test, feature = "gsmtc-media"))]
        liquid_qa::flow_sample(self, now, b, ratio, allowed, before, phase);
        self.flow_clock.set(clock);
        phase
    }
    fn ambient_phase(&self, now: Instant) -> f32 {
        if !self.living.get().energy && self.lighting_allowed() {
            self.living
                .get()
                .ambient_phase(std::time::Duration::from_millis(
                    (now.saturating_duration_since(self.living_epoch).as_millis() as u64 / 120)
                        * 120,
                ))
        } else {
            0.
        }
    }
    fn focus_keyboard(&self, w: Raw) -> bool {
        if !self.focus_pointer_available(w) {
            return false;
        }
        // Windows alone decides whether explicit activation is permitted; no background
        // retry, foreground lock manipulation, or focus request to another process.
        unsafe { SetForegroundWindow(w) };
        if unsafe { GetForegroundWindow() } != w {
            return false;
        }
        unsafe { SetFocus(w) };
        self.enter_route_keyboard(w)
    }
    fn toggle_expansion(&self) {
        if self.pinned.get() || self.hover.get() || self.curve.get().to == 1. {
            self.dismiss_expansion();
        } else {
            self.pinned.set(true);
            self.hover.set(false);
            self.target();
            self.explicit_pc_open();
            self.explicit_tools_open();
        }
    }
    fn dismiss_expansion(&self) {
        self.game_cue_open.set(None);
        self.game_chart_details.set(false);
        self.game_chart_axis.set(None);
        self.leave_route_keyboard(self.window.get(), true);
        self.cancel_auto_leave();
        self.pinned.set(false);
        self.hover.set(false);
        self.hover_blocked.set(true);
        self.target();
    }
    fn target(&self) {
        self.dwell.set(None);
        let now = Instant::now();
        let c = self.curve.get().retarget(
            now,
            self.pinned.get() || self.hover.get(),
            self.no_motion.get()
                || self.system_reduced.get()
                || self.behavior.get().reduced
                || self.flat.get()
                || high_contrast(),
        );
        self.curve.set(c);
        if c.to != 1. {
            self.leave_route_keyboard(self.window.get(), true);
            self.cursor_glow.set(behavior::CursorGlow::new(now));
            self.press_light.set(None);
            self.tab_motion.set(None);
            self.stop_home_system();
            self.stop_load();
            self.invalidate_clipboard_actions();
            self.clipboard.borrow_mut().leave_page();
            self.cancel_pc();
            self.clear_notes_fence();
            self.drawn.set(None);
            self.aurora_presented.set(false);
        }
        let w = self.window.get();
        if (c.animating(now) || self.light_phase(now) < 1.) && !self.suppressed.get() {
            if unsafe { SetTimer(w, MOTION_TICK, 15, null_mut()) } == 0 {
                self.curve.set(c.retarget(now, c.to == 1., true));
            }
        } else {
            unsafe { KillTimer(w, MOTION_TICK) };
        }
        let moving = self.curve.get().animating(Instant::now());
        self.paint_layout(false);
        // The first cold layout may include font initialization. Its preparation time
        // is latency, never elapsed travel through geometry we have not presented.
        if moving && c.start == now && self.curve.get().start == now {
            self.curve.set(Transition {
                start: Instant::now(),
                ..c
            });
        }
        self.sync_border();
        self.sync_home_system();
        // The motion timer owns moving frames; a successful layered presentation
        // already drew the geometry. Do not force a redundant full WM_PAINT here.
        if !moving || !self.loose.get() || self.flat.get() {
            self.redraw();
        }
    }
    fn arm_timer(&self) {
        let w = self.window.get();
        if matches!(self.focus.get(), Focus::Running(_))
            && !self.suppressed.get()
            && !self.region_failed.get()
        {
            if unsafe { SetTimer(w, FOCUS_TICK, 1000, null_mut()) } == 0 {
                self.focus
                    .set(self.focus.get().apply(Instant::now(), FocusCommand::Pause));
            }
        } else {
            unsafe { KillTimer(w, FOCUS_TICK) };
        }
    }
    #[cfg(any(test, nexora_clipboard_hosted_qa))]
    fn test_point(&self, target: Target) -> isize {
        let width = self.logical(self.size.get().0).max(340);
        let r = scene::buttons(self, width)
            .into_iter()
            .find(|b| b.target == target)
            .expect("available intended control")
            .area;
        ((self.dip(self.fit_y((r.t + r.b) / 2)) as isize) << 16)
            | (self.dip((r.l + r.r) / 2) as isize)
    }
    fn focus_pointer_available(&self, w: Raw) -> bool {
        !w.is_null()
            && !self.region_failed.get()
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
        self.paint_layout(false); // the timer may take the pill over from a track, or give it back
        self.redraw();
    }
    fn volume_permitted(&self, w: Raw) -> bool {
        !w.is_null()
            && !self.region_failed.get()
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
        let hide = self.suspended.get()
            || self.game.get()
            || self.hide_owned_gaming.get()
            || full_foreground(w, self.mon.get());
        let changed = self.suppressed.replace(hide) != hide;
        if changed && self.game_icon_wts.get() {
            self.game_icon_fence.set(gaming_snapshot::now());
        }
        if changed {
            self.next_volume_revision();
        }
        if hide {
            self.clear_game_tile(false);
            self.aurora_motion_art.borrow_mut().take();
            self.leave_route_keyboard(w, true);
            self.cancel_compact_press();
            self.prepared.borrow_mut().take();
            self.sync_field(0);
            self.magnet.set(Default::default());
            self.dwell.set(None);
            self.stop_home_system();
            self.stop_load();
            #[cfg(feature = "gsmtc-media")]
            self.privacy.stop(w);
            self.revoke_clipboard(w);
            self.cancel_auto_leave();
            self.sync_border();
            self.cancel_pc();
            self.clear_notes_fence();
            self.volume_read.set(None);
            self.hover_blocked.set(false);
            self.aurora_presented.set(false);
            if changed {
                self.hover.set(false);
                self.light_since.set(None);
                self.cursor_glow
                    .set(behavior::CursorGlow::new(Instant::now()));
                #[cfg(feature = "gsmtc-media")]
                self.close_media();
                unsafe {
                    KillTimer(w, MOTION_TICK);
                    KillTimer(w, FOCUS_TICK);
                    KillTimer(w, CLOCK_TICK);
                    self.drawn.set(None);
                    ShowWindow(w, 0)
                };
            }
            return;
        }
        if changed {
            #[cfg(feature = "gsmtc-media")]
            self.open_media();
            self.schedule_clock();
            self.focus.set(self.focus.get().tick(Instant::now()));
            self.arm_timer();
            self.announce_timer();
            self.target();
            self.paint_layout(true);
        }
    }
}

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
        Self::open_with_studio_route(standalone, None)
    }
    pub(in crate::tray) fn open_with_studio_route(
        standalone: bool,
        studio_route: Option<Weak<dyn StudioRoute>>,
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
        if !high_contrast() {
            let _ = typography::prepare();
        }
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
        let look = look::Look::load();
        let data = Rc::new(Data {
            singleton: RefCell::new(Some(singleton)),
            location_hook: Cell::new(null_mut()),
            passthrough: Cell::new(false),
            window: Cell::new(w),
            mon: Cell::new(mon),
            hook: Cell::new(null_mut()),
            pinned: Cell::new(false),
            frame: Cell::new(None),
            frame_dpi: Cell::new(0),
            prepared: RefCell::new(None),
            magnet: Cell::new(Default::default()),
            press_arm: Cell::new(PressArm::Idle),
            origin: Cell::new(1),
            sides: Cell::new(Default::default()),
            dwell: Cell::new(None),
            hover: Cell::new(false),
            hover_blocked: Cell::new(false),
            auto_leave_since: Cell::new(None),
            behavior: Cell::new(behavior::Behavior::load()),
            flow_clock: Cell::new(behavior::FlowClock::new(Instant::now())),
            living: Cell::new(behavior::Living::load()),
            ambient_bucket: Cell::new(u64::MAX),
            living_epoch: Instant::now(),
            border_interval: Cell::new(0),
            border_timer: Cell::new(false),
            border_cache: RefCell::new(None),
            border_cache_epoch: Cell::new(0),
            border_cache_blocked: Cell::new(false),
            border_memory_probe: Cell::new(None),
            #[cfg(test)]
            force_cache_pressure: Cell::new(false),
            #[cfg(test)]
            border_cache_hits: Cell::new(0),
            #[cfg(test)]
            border_cache_misses: Cell::new(0),
            content_height: Cell::new(Page::Home.size().1),
            region_failed: Cell::new(false),
            #[cfg(all(test, feature = "gsmtc-media"))]
            force_bad_region: Cell::new(false),
            #[cfg(any(test, nexora_clipboard_hosted_qa))]
            qa_width: Cell::new(None),
            #[cfg(any(test, nexora_clipboard_hosted_qa))]
            qa_height: Cell::new(None),
            #[cfg(all(test, feature = "gsmtc-media"))]
            qa_morph_progress: Cell::new(None),
            no_motion: Cell::new(false),
            system_reduced: Cell::new(os_reduced()),
            suppressed: Cell::new(true),
            game: Cell::new(false),
            live_gaming: Cell::new(None),
            game_tile: RefCell::new(None),
            game_icon_wts: Cell::new(false),
            game_icon_retired: Cell::new(false),
            game_icon_fence: Cell::new(0),
            hide_owned_gaming: Cell::new(false),
            game_cue_gate: Cell::default(),
            game_cue_open: Cell::new(None),
            game_chart_details: Cell::new(false),
            game_chart_axis: Cell::new(None),
            suspended: Cell::new(false),
            position: Cell::new(0),
            page: Cell::new(Page::Home),
            clipboard: RefCell::new(clipboard_ui::View::new()),
            clipboard_toast_painted: Cell::new(None),
            clipboard_revision: Cell::new(1),
            clipboard_paint_active: Cell::new(false),
            clipboard_pending_paint: RefCell::new(None),
            clipboard_painted: RefCell::new(None),
            drawn: Cell::new(None),
            #[cfg(test)]
            reference_clock: Cell::new(None),
            #[cfg(test)]
            reference_privacy: Cell::new(0),
            curve: Cell::new(Transition {
                start: Instant::now(),
                from: 0.,
                velocity: 0.,
                to: 0.,
            }),
            focus: Cell::new(Focus::Idle),
            volume_read: Cell::new(None),
            volume_revision: Cell::new(0),
            volume_outcome: Cell::new(None),
            power: RefCell::new(sample_power()),
            home_load: Cell::new(load::HomeLoad::default()),
            load_timer: Cell::new(false),
            load_attempt: Cell::new(None),
            load_history: RefCell::new(load::History::default()),
            home_system_sampler: RefCell::new(Default::default()),
            home_system_status: Cell::new(None),
            home_system_timer: Cell::new(false),
            #[cfg(test)]
            home_system_demands: Cell::new(0),
            look: Cell::new(look),
            hot: Cell::new(None),
            keyboard: Default::default(),
            light_since: Cell::new(None),
            cursor_glow: Cell::new(behavior::CursorGlow::new(Instant::now())),
            tab_motion: Cell::new(None),
            press_light: Cell::new(None),
            flat: Cell::new(false),
            #[cfg(feature = "gsmtc-media")]
            wave: RefCell::new(wave::Wave::default()),
            wave_shown: Cell::new(false),
            #[cfg(feature = "gsmtc-media")]
            wave_timer: Cell::new(false),
            weather: RefCell::new(weather::Cache::default()),
            pc_job: RefCell::new(None),
            pc_view: RefCell::new(pc::View::Idle),
            size: Cell::new((0, 0)),
            pill_seen: Cell::new(0),
            loose: Cell::new(false),
            standalone,
            studio_route,
            aurora_presented: Cell::new(false),
            aurora_motion_art: RefCell::new(None),
            aurora_result: Cell::new(RouteResult::Ready),
            widgets_result: Cell::new(RouteResult::Ready),
            notes_fence: RefCell::new(None),
            notes_result: Cell::new(RouteResult::Ready),
            #[cfg(feature = "gsmtc-media")]
            privacy: Default::default(),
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
            #[cfg(feature = "gsmtc-media")]
            media_layout: Cell::new(crate::island_media_center::MediaLayout::CoverOnly),
            #[cfg(feature = "gsmtc-media")]
            local_lyrics: RefCell::new(Default::default()),
            #[cfg(feature = "gsmtc-media")]
            lyric_view: RefCell::new(Default::default()),
            #[cfg(feature = "gsmtc-media")]
            lyric_pending: RefCell::new(None),
            #[cfg(feature = "gsmtc-media")]
            lyric_offset: Cell::new(0),
            #[cfg(feature = "gsmtc-media")]
            lyric_status: Cell::new(""),
            #[cfg(feature = "gsmtc-media")]
            seek_painted: Cell::new(None),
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
        self.data.toggle_expansion();
        if self.data.region_failed.get() {
            self.data.paint_layout(true)
        }
        self.data.explicit_pc_open();
        self.data.explicit_tools_open();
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
    /// Authenticated read-only route, UI thread only. No exposure of game name or PID,
    /// an external window operation, focus claim, driver access, or enabling any profile.
    #[cfg(nexora_gaming_pair_probe)]
    pub(in crate::tray) fn qualify_owned_gaming_paint(&self) -> std::io::Result<()> {
        gaming_pair_proof::write(self)
    }
    pub(in crate::tray) fn projected_game(
        &self,
        s: gaming_snapshot::Snapshot,
        now: u64,
    ) -> Option<(gaming_snapshot::View, u64)> {
        self.data.cue_projection(s, now)
    }
    pub(in crate::tray) fn enable_game_icon_session(&self) {
        let w = self.data.window.get();
        if !self.data.game_icon_wts.get() && !self.data.game_icon_retired.get() {
            if gaming_icon::available_desktop() && session_notice::acquire(w) {
                self.data.game_icon_wts.set(true);
            } else {
                self.data.clear_game_tile(true);
            }
        }
    }
    pub(in crate::tray) fn icon_allowed(&self, tick: u64) -> bool {
        let d = &*self.data;
        if !d.game_icon_wts.get() || d.game_icon_retired.get() || d.suspended.get() {
            return false;
        }
        if !gaming_icon::available_desktop() {
            d.clear_game_tile(true);
            return false;
        }
        tick > d.game_icon_fence.get() && !d.suppressed.get() && !d.region_failed.get()
    }
    #[cfg(all(test, feature = "gsmtc-media"))]
    pub(in crate::tray) fn set_live_gaming(
        &self,
        sample: Option<gaming_snapshot::Snapshot>,
        pixels_changed: bool,
    ) {
        self.apply_game_packet(sample, None, pixels_changed);
    }
    pub(in crate::tray) fn apply_game_packet(
        &self,
        sample: Option<gaming_snapshot::Snapshot>,
        tile: Option<std::sync::Arc<gaming_icon::Tile>>,
        pixels_changed: bool,
    ) {
        let prior_tile = self.data.game_tile.replace(tile);
        let mut removed = false;
        let icon_changed = {
            let current = self.data.game_tile.borrow();
            match (prior_tile.as_deref(), current.as_deref()) {
                (Some(a), Some(b)) => !std::ptr::eq(a, b) && a.pbgra != b.pbgra,
                (None, None) => false,
                (Some(_), None) => {
                    removed = true;
                    true
                }
                _ => true,
            }
        };
        let prior = self.data.live_gaming.replace(sample);
        let hide = sample
            .and_then(|s| s.project(gaming_snapshot::now()))
            .is_some_and(|(v, _)| v.hide_owned);
        let can_hide = self.data.hide_owned_gaming.get()
            || self.data.suppressed.get()
            || unsafe { IsWindowVisible(self.data.window.get()) } != 0;
        let hide = hide && can_hide; // if already invisible for unknown reasons never acquire ownership of a future restore
        if self.data.hide_owned_gaming.replace(hide) != hide {
            self.data.visibility();
        } // only this HWND; global hides still win

        if prior.is_some_and(|s| s.has_cue()) && sample.is_none_or(|s| !s.has_cue()) {
            let mut gate = self.data.game_cue_gate.get();
            gate.retire();
            self.data.game_cue_gate.set(gate);
        }
        if self.data.game_cue_open.get().is_some()
            && self.data.game_cue_open.get()
                != paint::visible_game(&self.data).and_then(|v| v.cue.map(|n| n.event))
        {
            self.data.game_cue_open.set(None);
            self.data.drawn.set(None);
        }
        if self.data.game_chart_axis.get().is_some()
            && paint::visible_game(&self.data).is_none_or(|v| v.chart.is_none())
        {
            self.data.game_chart_details.set(false);
            self.data.game_chart_axis.set(None);
            self.data.drawn.set(None);
        }
        if pixels_changed || icon_changed || (prior.is_some() && sample.is_none()) {
            self.data.prepared.borrow_mut().take();
            self.data.redraw();
            if removed {
                self.data
                    .force_clipboard_privacy_paint(self.data.window.get());
            }
        }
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
            self.data.cancel_compact_press();
            #[cfg(feature = "gsmtc-media")]
            self.data.privacy.stop(w);
            self.data.revoke_clipboard(w);
            self.data.cancel_pc();
            self.data.clear_notes_fence();
            self.data.dismiss_expansion();
        } else {
            self.data.paint_layout(true);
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
            m if m != 0 && m == look::message() => {
                d.set_look(look::Look::load());
                d.set_behavior(behavior::Behavior::load());
                d.set_living(behavior::Living::load());
                Some(0)
            }
            0x21 => Some(3), // WM_MOUSEACTIVATE: do not activate or discard the click
            0x14 => Some(1),
            0x0f => {
                paint::paint_window(w, d);
                Some(0)
            }
            // Refuse both print messages before WM_PRINT flag dispatch; do not
            // fall through to default nonclient/owned printing for a private page.
            0x317 | 0x318
                if d.live_gaming.get().is_some()
                    || d.page.get() == Page::Clipboard
                    || d.has_clipboard_toast_payload() =>
            {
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
            #[cfg(feature = "gsmtc-media")]
            0x113 if a == privacy::TICK => {
                d.privacy.tick(d, w);
                Some(0)
            }
            0x113 if a == liquid::FIELD_TICK => {
                d.field_tick();
                Some(0)
            }
            0x1f | 0x215 => {
                d.cancel_compact_press();
                None
            } // WM_CANCELMODE, WM_CAPTURECHANGED
            0x201 => {
                d.dwell.set(None);
                let mut mag = d.magnet.get();
                let (x, y) = (b as i16 as i32, (b >> 16) as i16 as i32);
                let part = d.press_part(w, x, y);
                d.press_arm
                    .set(part.map_or(PressArm::Cancelled, PressArm::Began));
                if matches!(part, Some(PressPart::Expanded(_)))
                    && d.living.get().micro
                    && !d.living.get().energy
                    && d.lighting_allowed()
                {
                    d.press_light.set(Some((
                        d.logical(x),
                        d.original_y(d.logical(y)),
                        Instant::now(),
                    )));
                    d.start_light();
                }
                mag.pressed = d.capsule_at(x, y);
                mag.blocked = false;
                d.magnet.set(mag);
                if d.field_allowed() {
                    d.sync_field(16);
                }
                Some(0)
            }
            0x200 => {
                if d.suppressed.get() || d.region_failed.get() {
                    return Some(0);
                }
                d.cancel_auto_leave();
                if !d.passthrough.get() {
                    let mut t = Track {
                        size: size_of::<Track>() as _,
                        flags: 2,
                        window: w,
                        delay: 0,
                    };
                    let tracked = unsafe { TrackMouseEvent(&mut t) } != 0;
                    if d.live_gaming.get().is_some() {
                        let (x, y) = (b as i16 as i32, (b >> 16) as i16 as i32);
                        d.cue_hover(
                            tracked
                                && (d.game_cue_open.get().is_some()
                                    || d.capsule_at(x, y) == Some(1)),
                        );
                    }
                    let mut mag = d.magnet.get();
                    if a & 0x13 != 0
                        && mag.pressed.is_none()
                        && d.frame.get().is_some_and(|g| g.compact())
                    {
                        mag.blocked = true;
                        d.magnet.set(mag);
                    }
                    if tracked
                        && !mag.blocked
                        && mag.pressed.is_none()
                        && !d.look.get().click
                        && !d.hover_blocked.get()
                        && !d.pinned.get()
                        && !d.hover.get()
                    {
                        let (x, y) = (b as i16 as i32, (b >> 16) as i16 as i32);
                        if !d.field_allowed() {
                            d.preview(x, y);
                        } else if let Some(i) = d.capsule_at(x, y)
                            && d.dwell.get().is_none_or(|(k, _)| i != k)
                        {
                            d.dwell.set(Some((i, Instant::now())));
                            d.sync_field(15);
                        }
                    }
                    d.point_at(w, b as i16 as i32, (b >> 16) as i16 as i32, tracked);
                }
                Some(0)
            }
            0x2a3 => {
                d.cue_hover(false);
                if d.suppressed.get() || d.region_failed.get() {
                    return Some(0);
                }
                d.cursor_retarget(None);
                if d.hot.replace(None).is_some() {
                    d.redraw();
                }
                // Leaving does not dismiss by default. Opt-in hover-preview expiry only;
                // any explicit panel action promotes the preview to an intentional open state.
                d.hover_blocked.set(false);
                d.dwell.set(None);
                d.cancel_compact_press();
                let mut mag = d.magnet.get();
                mag.blocked = false;
                mag.pressed = None;
                d.magnet.set(mag);
                if d.can_auto_leave()
                    && d.auto_leave_since.get().is_none()
                    && unsafe { SetTimer(w, AUTO_LEAVE_TICK, 700, null_mut()) } != 0
                {
                    d.auto_leave_since.set(Some(Instant::now()));
                }
                Some(0)
            }
            0x113 if a == AUTO_LEAVE_TICK => {
                if let Some(since) = d.auto_leave_since.get()
                    && since.elapsed() >= std::time::Duration::from_millis(700)
                {
                    d.cancel_auto_leave();
                    if d.can_auto_leave() {
                        d.dismiss_expansion();
                        d.hover_blocked.set(false);
                    }
                }
                Some(0)
            }
            0x113 if a == BORDER_TICK => {
                d.expire_home_system_before_border();
                let now = Instant::now();
                let rgb = d.border_motion();
                let ambient = d.ambient_motion();
                if !d.border_timer.get() || (!rgb && !ambient) {
                    d.sync_border();
                } else if !d.curve.get().animating(now)
                    && d.light_since.get().is_none()
                    && !(d.cursor_allowed() && d.cursor_glow.get().sample(now).1)
                {
                    let bucket =
                        (now.saturating_duration_since(d.living_epoch).as_millis() / 120) as u64;
                    let background_changed = ambient && d.ambient_bucket.replace(bucket) != bucket;
                    if background_changed {
                        d.invalidate_border_cache();
                    }
                    if background_changed
                        || (rgb
                            && (d.curve.get().to != 1.
                                || !d.border_cache_eligible()
                                || !d.present_cached_border(w)))
                    {
                        // Full normal WM_PAINT, not offscreen/private frame retention or action authorization.
                        unsafe {
                            InvalidateRect(w, null(), 0);
                        }
                    }
                }
                Some(0)
            }
            0x08 => {
                d.leave_route_keyboard(w, false);
                None
            } // WM_KILLFOCUS
            0x100 if d.route_key_down(w, a, b & (1 << 30) != 0) => Some(0),
            0x100 if matches!(a, 0x0d | 0x20) && b & (1 << 30) == 0 && d.has_window_keys(w) => {
                d.toggle_expansion();
                Some(0)
            }
            0x100 if a == 0x1b && d.has_window_keys(w) => {
                d.dismiss_expansion();
                Some(0)
            }
            super::clipboard_broker::WM_CLIPBOARDUPDATE => {
                if !d.suppressed.get() && !d.region_failed.get() && !d.passthrough.get() {
                    let cleared = d.clipboard.borrow_mut().on_sequence(m);
                    if cleared {
                        d.cancel_compact_press();
                        d.paint_layout(true);
                        d.redraw();
                        d.force_clipboard_privacy_paint(w);
                    }
                }
                Some(0)
            }
            0x02b1 => {
                // WTS session notifications; fail closed on any disconnect/lock/logoff
                if matches!(a, 2 | 4 | 6 | 7 | 9 | 10 | 11) {
                    d.clear_game_tile(true);
                    d.leave_route_keyboard(w, true);
                    d.cancel_compact_press();
                    #[cfg(feature = "gsmtc-media")]
                    d.privacy.stop(w);
                    d.revoke_clipboard(w);
                    d.paint_layout(true);
                    d.redraw();
                    d.force_clipboard_privacy_paint(w);
                }
                Some(0)
            }
            0x113 if a == clipboard_ui::TICK => {
                d.clipboard_tick(w);
                Some(0)
            }
            0x113 if a == CLOCK_TICK => {
                if !d.suppressed.get() && !d.region_failed.get() {
                    d.schedule_clock();
                    d.redraw()
                }
                Some(0)
            }
            0x001e => {
                d.schedule_clock();
                d.redraw();
                Some(0)
            }
            0x202 => {
                let mut mag = d.magnet.get();
                mag.pressed = None;
                d.magnet.set(mag);
                let (x, y) = (b as i16 as i32, (b >> 16) as i16 as i32);
                let arm = d.press_arm.replace(PressArm::Idle);
                if !mag.blocked && arm.accepts(d.press_part(w, x, y)) {
                    d.click(w, x, y);
                }
                Some(0)
            }
            0x205 => {
                d.cancel_auto_leave();
                if d.curve.get().to == 1. {
                    d.pinned.set(true);
                    d.hover.set(false);
                }
                popup(w, d);
                Some(0)
            }
            0x113 if a == MOTION_TICK => {
                if d.region_failed.get() || d.suppressed.get() {
                    d.light_since.set(None);
                    d.cursor_glow.set(behavior::CursorGlow::new(Instant::now()));
                    unsafe { KillTimer(w, MOTION_TICK) };
                    return Some(0);
                }
                let c = d.curve.get();
                let now = Instant::now();
                let light_was_active = d.light_since.get().is_some();
                let lit = d.light_phase(now) < 1.;
                if !lit {
                    d.light_since.set(None);
                    d.press_light.set(None);
                    d.tab_motion.set(None);
                }
                let cursor_moving = d.cursor_allowed() && d.cursor_glow.get().sample(now).1;
                if !c.animating(now) && !lit && !cursor_moving {
                    unsafe { KillTimer(w, MOTION_TICK) };
                }
                d.paint_layout(false);
                d.sync_home_system();
                if light_was_active && !c.animating(now) {
                    d.redraw();
                } else if !c.animating(now) && d.cursor_allowed() {
                    // Final sample also removes the old light after the fade. No action revisions changed.
                    d.invalidate_border_cache();
                    unsafe {
                        InvalidateRect(w, null(), 0);
                    }
                    if !cursor_moving {
                        d.sync_border();
                    }
                }
                Some(0)
            }
            0x113 if a == load::LOAD_TICK => {
                d.home_load_tick(w);
                Some(0)
            }
            #[cfg(feature = "gsmtc-media")]
            0x113 if a == wave::WAVE_TICK => {
                d.wave_tick(w);
                Some(0)
            }
            #[cfg(feature = "gsmtc-media")]
            0x113 if a == LYRIC_TICK => {
                d.poll_lyrics();
                Some(0)
            }
            0x113 if a == HOME_STATUS_TICK => {
                d.home_system_tick(w);
                Some(0)
            }
            0x113 if a == PC_RESULT_TICK => {
                d.poll_pc();
                Some(0)
            }
            0x113 if a == FOCUS_TICK => {
                // KillTimer does not discard an already queued WM_TIMER.
                if !d.suppressed.get()
                    && !d.region_failed.get()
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
                    // Do not borrow the client RefCell again until the event's borrow ends.
                    let old = d.media_view.borrow().track_revision;
                    *d.media_view.borrow_mut() = c.read();
                    if d.media_view.borrow().track_revision != old {
                        d.revoke_lyrics();
                    }

                    d.media_presented.set(0);
                    d.seek_painted.set(None);
                    d.paint_layout(false);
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
                    4 => {
                        d.suspended.set(true);
                        d.clear_game_tile(true);
                    }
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
                d.clear_game_tile(true);
                if d.game_icon_wts.replace(false) {
                    session_notice::release(w);
                }
                d.stop_home_system();
                d.stop_load();
                #[cfg(feature = "gsmtc-media")]
                d.privacy.stop(w);
                d.revoke_clipboard(w);
                unsafe {
                    KillTimer(w, clipboard_ui::TICK);
                }
                d.cancel_auto_leave();
                unsafe {
                    KillTimer(w, BORDER_TICK);
                    KillTimer(w, MOTION_TICK);
                }
                d.sync_field(0);
                d.border_timer.set(false);
                d.invalidate_border_cache();
                d.cancel_pc();
                d.clear_notes_fence();
                unsafe {
                    KillTimer(w, CLOCK_TICK);
                    KillTimer(w, load::LOAD_TICK);
                }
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
            if d.curve.get().to == 1. {
                "Свернуть"
            } else {
                "Закрепить раскрытым"
            },
        ),
        (2, "Клавиатура · Tab, Enter, Escape"),
        (3, "Сменить положение"),
        (4, "Уменьшить движение"),
        (5, "Закрыть Island"),
        #[cfg(feature = "gsmtc-media")]
        (8, "Индикатор сессий микрофона…"),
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
        && Page::TABS.iter().enumerate().all(|(ix,p)| unsafe{AppendMenuW(menu,if d.page.get()==*p {8}else{0},100+ix,wide(p.nav().0).as_ptr())}!=0)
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
        1 => d.toggle_expansion(),
        2 => {
            // This action is explicitly selected from our own context menu. Ordinary hover,
            // telemetry, and passive notifications never attempt to acquire focus.
            d.focus_keyboard(w);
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
        #[cfg(feature = "gsmtc-media")]
        8 => {
            d.pinned.set(true);
            d.hover.set(false);
            d.to_page(Page::Privacy);
            d.target();
        }
        id if (100..100 + Page::TABS.len() as u32).contains(&id) => {
            d.pinned.set(true);
            d.to_page(Page::TABS[(id - 100) as usize]);
            d.target();
        }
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

#[cfg(nexora_clipboard_hosted_qa)]
pub(super) fn clipboard_ui_hosted_qa(
    source: Raw,
    publish: impl Fn(bool) -> bool,
    publish_toast: impl Fn(u8) -> bool,
) -> u8 {
    use super::clipboard_session::{AppCandidate, SessionState};
    use crate::island_model::clipboard::{ToastKind, ToastMode};
    use clipboard_ui::Action;
    use std::time::Duration;
    #[link(name = "user32")]
    unsafe extern "system" {
        fn UpdateWindow(w: Raw) -> i32;
        fn SendMessageW(w: Raw, msg: u32, a: usize, b: isize) -> isize;
        fn SetForegroundWindow(w: Raw) -> i32;
        fn GetClipboardSequenceNumber() -> u32;
        fn PeekMessageW(msg: *mut Msg, w: Raw, min: u32, max: u32, flags: u32) -> i32;
    }
    let island = Island::open(true).expect("owned Clipboard UI window");
    let d = &island.data;
    let w = d.window.get();
    unsafe {
        SetForegroundWindow(source);
    }
    island.reduced();
    island.toggle_pin();
    let press = |target| unsafe {
        UpdateWindow(w);
        let p = d.test_point(target);
        SendMessageW(w, 0x201, 1, p);
        SendMessageW(w, 0x202, 0, p);
    };
    press(Target::Tab(Page::Tools));
    assert_eq!(d.page.get(), Page::Tools);
    press(Target::Tab(Page::Clipboard));
    assert_eq!(d.page.get(), Page::Clipboard);
    let pump = || {
        let mut msg: Msg = unsafe { zeroed() };
        // Both exact synthetic source and Island are owned by this thread;
        // a normal copy must service the source's WM_DESTROYCLIPBOARD.
        while unsafe { PeekMessageW(&mut msg, null_mut(), 0, 0, 1) } != 0 {
            if msg.msg == 0x12 {
                continue;
            }
            unsafe {
                TranslateMessage(&msg);
                DispatchMessageW(&msg);
            }
        }
        d.clipboard_tick(w);
        unsafe {
            UpdateWindow(w);
        }
        std::thread::sleep(Duration::from_millis(5));
    };
    let until = |predicate: &dyn Fn() -> bool, limit: Duration| {
        let end = Instant::now() + limit;
        while !predicate() {
            assert!(Instant::now() < end, "Clipboard UI fixture deadline");
            pump();
        }
    };
    assert_eq!(d.clipboard.borrow().state(), SessionState::Off);
    assert!(publish(false));
    for _ in 0..10 {
        pump();
    }
    assert_eq!(d.clipboard.borrow().count(), 0);
    assert!(!d.clipboard.borrow().needs_tick());
    println!("CLIPBOARD_UI_PASS actual_page_default_off_no_backfill");
    let images = std::path::PathBuf::from(std::env::var_os("RUNNER_TEMP").unwrap())
        .join("nexora-clipboard-ui-owned-bmp");
    std::fs::create_dir(&images).expect("fresh owned synthetic image directory");
    clipboard_ui::capture_owned(&island, &images, "clipboard-off.bmp");
    let activate = |confirmed: bool| {
        let Some(choice) = AppCandidate::observe(source) else {
            return false;
        };
        let mut view = d.clipboard.borrow_mut();
        assert!(
            view.register_consent(w),
            "hosted Windows session notifications unavailable"
        );
        view.activate(w, choice, confirmed, ToastMode::Generic)
    };
    // Exercise actual default-negative / affirmative native modal through
    // the own visible Island control. No external HWND is touched.
    unsafe {
        SetForegroundWindow(source);
    }
    let no = clipboard_ui::modal_fixture("NEXORA · Разрешение на историю буфера", 7, None);
    press(Target::Clipboard(Action::Enable));
    assert!(no.join().unwrap());
    assert_eq!(d.clipboard.borrow().state(), SessionState::Off);
    unsafe {
        SetForegroundWindow(source);
    }
    let yes = clipboard_ui::modal_fixture("NEXORA · Разрешение на историю буфера", 6, None);
    press(Target::Clipboard(Action::Enable));
    assert!(yes.join().unwrap());
    until(
        &|| d.clipboard.borrow().state() == SessionState::Active,
        Duration::from_secs(8),
    );
    unsafe {
        SetForegroundWindow(source);
    }
    println!("CLIPBOARD_UI_PASS actual_owned_native_consent_no_yes");
    assert!(publish(false));
    until(
        &|| d.clipboard.borrow().rows().next().is_some(),
        Duration::from_secs(5),
    );
    assert!(d.clipboard.borrow().rows().all(|r| r.preview.is_none()));
    assert!(!d.clipboard.borrow().has_toast_payload());
    let first = d.clipboard.borrow().rows().next().unwrap().id;
    until(
        &|| {
            d.clipboard_feedback()
                .is_some_and(|s| s.kind == crate::island_model::clipboard::ToastKind::Text)
        },
        Duration::from_secs(5),
    );
    assert_eq!(d.curve.get().to, 1.);
    assert_eq!(d.page.get(), Page::Clipboard);
    assert!(!d.border_cache_safe_scene());
    assert!(d.border_cache.borrow().is_none());
    println!("CLIPBOARD_UI_PASS explicit_scope_real_wm_clipboardupdate_generic_rows");
    assert_eq!(d.clipboard.borrow().rows().count(), 1);
    clipboard_ui::capture_owned(&island, &images, "clipboard-generic.bmp");
    for width in [340, 420, 620, 850] {
        let buttons = scene::buttons(d, width);
        assert!(
            buttons
                .iter()
                .all(|b| b.fits(width, Page::Clipboard.size().1))
        );
        let controls: Vec<_> = buttons
            .iter()
            .filter(|b| matches!(b.target, Target::Clipboard(_)))
            .collect();
        for (i, a) in controls.iter().enumerate() {
            for b in controls.iter().skip(i + 1) {
                assert!(
                    a.area.r <= b.area.l
                        || b.area.r <= a.area.l
                        || a.area.b <= b.area.t
                        || b.area.b <= a.area.t,
                    "overlapping Clipboard actions"
                );
            }
        }
    }
    d.qa_width.set(Some(420));
    d.paint_layout(true);
    unsafe {
        UpdateWindow(w);
    }
    clipboard_ui::capture_owned(&island, &images, "clipboard-generic-narrow.bmp");
    d.qa_width.set(None);
    d.paint_layout(true);
    unsafe {
        UpdateWindow(w);
    }
    println!("CLIPBOARD_UI_PASS four_control_widths_and_owned_narrow_render");
    // Feedback is based on a real additional accepted copy, not search/pin,
    // and never activates the Island or replaces a timer.
    d.dismiss_expansion();
    assert_eq!(d.curve.get().to, 0.);
    assert!(!d.border_cache_safe_scene());
    unsafe {
        SetForegroundWindow(source);
    }
    assert!(publish(false));
    until(
        &|| {
            d.clipboard_toast_painted
                .get()
                .is_some_and(|s| s.kind == crate::island_model::clipboard::ToastKind::Text)
        },
        Duration::from_secs(5),
    );
    assert_eq!(d.curve.get().to, 0.);
    assert_eq!(unsafe { GetForegroundWindow() }, source);
    clipboard_ui::capture_owned(&island, &images, "clipboard-toast-compact.bmp");
    until(
        &|| d.clipboard_feedback().is_none() && d.clipboard_toast_painted.get().is_none(),
        Duration::from_secs(5),
    );
    assert_eq!(d.curve.get().to, 0.);
    assert!(publish_toast(3));
    for _ in 0..170 {
        pump();
    }
    assert!(d.clipboard_feedback().is_none());
    assert_eq!(d.clipboard.borrow().count(), 1);
    println!("CLIPBOARD_TOAST_PASS generic_scope_does_not_acquire_images");
    d.set_focus(FocusCommand::Five);
    assert!(matches!(d.focus.get(), Focus::Running(_)));
    assert!(publish(false));
    until(
        &|| {
            d.clipboard
                .borrow()
                .feedback()
                .is_some_and(|s| s.kind == crate::island_model::clipboard::ToastKind::Text)
        },
        Duration::from_secs(5),
    );
    assert!(d.clipboard_feedback().is_none());
    assert!(d.clipboard_toast_painted.get().is_none());
    d.clipboard.borrow_mut().discard_feedback();
    d.set_focus(FocusCommand::Cancel);
    assert!(publish(false));
    until(
        &|| {
            d.clipboard_toast_painted
                .get()
                .is_some_and(|s| s.kind == crate::island_model::clipboard::ToastKind::Text)
        },
        Duration::from_secs(5),
    );
    let right = d
        .compact_layout(d.logical(d.size.get().0))
        .activity
        .expect("painted clipboard activity");
    let point = ((d.dip(18) as isize) << 16) | (d.dip((right.l + right.r) / 2) as isize);
    unsafe {
        SendMessageW(w, 0x201, 1, point);
        SendMessageW(w, 0x202, 0, point);
    }
    assert_eq!(d.page.get(), Page::Clipboard);
    assert_eq!(d.curve.get().to, 1.);
    assert_eq!(unsafe { GetForegroundWindow() }, source);
    until(
        &|| d.clipboard.borrow().rows().next().is_some(),
        Duration::from_secs(5),
    );
    println!("CLIPBOARD_UI_PASS actual_generic_toast_expiry_timer_priority_open_history_no_focus");

    press(Target::Clipboard(Action::Reveal));
    until(
        &|| {
            let v = d.clipboard.borrow();
            v.rows()
                .any(|r| v.preview(r) == Some("NEXORA synthetic clipboard fixture words"))
        },
        Duration::from_secs(5),
    );
    println!("CLIPBOARD_UI_PASS actual_owned_wm_lbuttonup_explicit_reveal");
    {
        let v = d.clipboard.borrow();
        assert_eq!(v.rows().count(), 1);
        assert!(
            v.rows()
                .all(|r| v.preview(r) == Some("NEXORA synthetic clipboard fixture words"))
        );
    }
    clipboard_ui::capture_owned(&island, &images, "clipboard-revealed-synthetic.bmp");
    d.qa_width.set(Some(420));
    d.paint_layout(true);
    unsafe {
        UpdateWindow(w);
    }
    assert!(
        scene::buttons(d, 420)
            .iter()
            .all(|b| b.fits(420, Page::Clipboard.size().1))
    );
    clipboard_ui::capture_owned(&island, &images, "clipboard-revealed-narrow-synthetic.bmp");
    d.qa_width.set(None);
    d.paint_layout(true);
    unsafe {
        UpdateWindow(w);
    }
    press(Target::Clipboard(Action::Copy(first)));
    until(
        &|| d.clipboard.borrow().notice().starts_with("Скопировано"),
        Duration::from_secs(5),
    );
    assert_eq!(d.clipboard.borrow().count(), 1);
    println!("CLIPBOARD_UI_PASS actual_owned_copy_button_and_confirmed_outcome");
    until(
        &|| {
            let v = d.clipboard.borrow();
            v.rows().next().is_some()
                && v.rows()
                    .all(|r| v.preview(r).is_none() && r.preview.is_none())
        },
        Duration::from_secs(14),
    );
    assert!(d.clipboard.borrow().rows().all(|r| r.preview.is_none()));
    println!("CLIPBOARD_UI_PASS real_twelve_second_reveal_expiry");
    clipboard_ui::capture_owned(&island, &images, "clipboard-after-expiry.bmp");
    assert!(publish(true));
    until(
        &|| d.clipboard.borrow().rows().count() == 2,
        Duration::from_secs(5),
    );
    // Actual WM_PAINT then actual click with a row expired before the timer:
    // a different row shifts into the same action coordinate. Never remap.
    for op in 0..3 {
        if scene::buttons(d, d.logical(d.size.get().0))
            .iter()
            .any(|b| b.target == Target::Clipboard(Action::Reveal))
        {
            press(Target::Clipboard(Action::Reveal));
        }
        until(
            &|| {
                d.clipboard.borrow().rows().all(|r| r.preview.is_some())
                    && d.clipboard.borrow().rows().count() == 2
            },
            Duration::from_secs(5),
        );
        let id = d.clipboard.borrow().rows().next().unwrap().id;
        let action = match op {
            0 => Action::Copy(id),
            1 => Action::Pin(id, true),
            _ => Action::Delete(id),
        };
        unsafe {
            UpdateWindow(w);
        }
        assert!(
            d.clipboard_painted
                .borrow()
                .as_ref()
                .unwrap()
                .stamp
                .actions
                .iter()
                .any(|a| a.action == action)
        );
        let point = d.test_point(Target::Clipboard(action));
        let before = d.clipboard.borrow().notice();
        let sequence = unsafe { GetClipboardSequenceNumber() };
        assert_eq!(d.clipboard.borrow_mut().qa_expire_top(), id);
        unsafe {
            SendMessageW(w, 0x202, 0, point);
        }
        assert!(
            d.clipboard_painted.borrow().is_none(),
            "stale click must invalidate proof"
        );
        assert_eq!(d.clipboard.borrow().notice(), before);
        d.clipboard.borrow_mut().qa_refresh();
        until(
            &|| d.clipboard.borrow().rows().count() == 2,
            Duration::from_secs(5),
        );
        for _ in 0..10 {
            pump();
        }
        assert_eq!(d.clipboard.borrow().count(), 2);
        assert_eq!(unsafe { GetClipboardSequenceNumber() }, sequence);
        assert!(d.clipboard.borrow().rows().all(|r| !r.pinned));
    }
    // Actual stale reveal/search/filter transitions without presenting another frame.
    for op in 0..3 {
        if scene::buttons(d, d.logical(d.size.get().0))
            .iter()
            .any(|b| b.target == Target::Clipboard(Action::Reveal))
        {
            press(Target::Clipboard(Action::Reveal));
        }
        until(
            &|| {
                d.clipboard.borrow().rows().count() == 2
                    && d.clipboard.borrow().rows().all(|r| r.preview.is_some())
            },
            Duration::from_secs(5),
        );
        unsafe {
            UpdateWindow(w);
        }
        let id = d.clipboard.borrow().rows().next().unwrap().id;
        let point = d.test_point(Target::Clipboard(Action::Copy(id)));
        match op {
            0 => d.clipboard.borrow_mut().action(w, Action::Hide),
            1 => d.clipboard.borrow_mut().apply_search("second".into()),
            _ => d.clipboard.borrow_mut().action(w, Action::ToggleFilter),
        }
        unsafe {
            SendMessageW(w, 0x202, 0, point);
        }
        assert!(d.clipboard_painted.borrow().is_none());
        d.clipboard.borrow_mut().apply_search(String::new());
        if op == 2 {
            d.clipboard.borrow_mut().action(w, Action::ToggleFilter);
            d.clipboard.borrow_mut().action(w, Action::ToggleFilter);
        }
        until(
            &|| d.clipboard.borrow().rows().count() == 2,
            Duration::from_secs(5),
        );
    }
    println!(
        "CLIPBOARD_UI_PASS actual_painted_copy_pin_delete_expiry_and_stale_reveal_search_filter_no_remap"
    );
    // Explicit reveal, then leave the page through its actual navigation.
    press(Target::Clipboard(Action::Reveal));
    until(
        &|| d.clipboard.borrow().has_raw_preview(),
        Duration::from_secs(5),
    );
    press(Target::Tab(Page::Tools));
    assert_eq!(d.page.get(), Page::Tools);
    assert!(!d.clipboard.borrow().has_raw_preview());
    assert!(d.clipboard_painted.borrow().is_none());
    clipboard_ui::capture_owned(&island, &images, "clipboard-after-leave.bmp");
    press(Target::Tab(Page::Clipboard));
    until(
        &|| d.clipboard.borrow().rows().count() == 2,
        Duration::from_secs(5),
    );
    assert!(!d.clipboard.borrow().has_raw_preview());
    println!("CLIPBOARD_UI_PASS actual_leave_clears_reveal_and_painted_metadata");
    let second = d
        .clipboard
        .borrow()
        .rows()
        .find(|r| r.id != first)
        .unwrap()
        .id;
    press(Target::Clipboard(Action::Delete(second)));
    until(
        &|| d.clipboard.borrow().count() == 1 && d.clipboard.borrow().rows().count() == 1,
        Duration::from_secs(5),
    );
    let find = clipboard_ui::modal_fixture("NEXORA · Поиск", 1, Some("synthetic"));
    press(Target::Clipboard(Action::Search));
    assert!(find.join().unwrap());
    assert!(d.clipboard.borrow().has_query());
    println!("CLIPBOARD_UI_PASS actual_owned_native_search_modal_edit_ok");
    until(
        &|| d.clipboard.borrow().rows().next().is_some(),
        Duration::from_secs(5),
    );
    press(Target::Clipboard(Action::Pin(first, true)));
    until(
        &|| {
            d.clipboard
                .borrow()
                .rows()
                .any(|r| r.id == first && r.pinned)
        },
        Duration::from_secs(5),
    );
    println!("CLIPBOARD_UI_PASS real_search_and_owned_pin");
    press(Target::Clipboard(Action::Delete(first)));
    until(
        &|| {
            let v = d.clipboard.borrow();
            v.rows().next().is_none() && v.count() == 0
        },
        Duration::from_secs(5),
    );
    press(Target::Clipboard(Action::Stop));
    assert_eq!(d.clipboard.borrow().count(), 0);
    until(
        &|| d.clipboard.borrow().state() == SessionState::Off,
        Duration::from_secs(8),
    );
    clipboard_ui::capture_owned(&island, &images, "clipboard-after-stop.bmp");
    println!("CLIPBOARD_UI_PASS actual_pause_clear_and_retire");
    assert!(activate(true));
    until(
        &|| d.clipboard.borrow().state() == SessionState::Active,
        Duration::from_secs(8),
    );
    unsafe {
        SetForegroundWindow(source);
    }
    assert!(publish(false));
    until(
        &|| d.clipboard.borrow().rows().next().is_some(),
        Duration::from_secs(5),
    );
    press(Target::Clipboard(Action::Reveal));
    until(
        &|| d.clipboard.borrow().has_raw_preview(),
        Duration::from_secs(5),
    );
    // Inject only the lock *notification* to owned HWND; never lock Windows.
    unsafe {
        SendMessageW(w, 0x02b1, 7, 0);
    }
    assert_eq!(d.clipboard.borrow().count(), 0);
    until(
        &|| d.clipboard.borrow().state() == SessionState::Off,
        Duration::from_secs(8),
    );
    clipboard_ui::capture_owned(&island, &images, "clipboard-after-lock.bmp");
    println!("CLIPBOARD_UI_PASS owned_lock_message_revokes_no_os_lock");
    // Fresh explicit session with detailed text only. Consent and exact source
    // are the ordinary product path, not a test-only authority bypass.
    let enable = |action: Action| {
        d.pinned.set(true);
        d.to_page(Page::Clipboard);
        d.target();
        unsafe {
            UpdateWindow(w);
            SetForegroundWindow(source);
        }
        let yes = clipboard_ui::modal_fixture("NEXORA · Разрешение на историю буфера", 6, None);
        press(Target::Clipboard(action));
        assert!(yes.join().unwrap());
        until(
            &|| d.clipboard.borrow().state() == SessionState::Active,
            Duration::from_secs(8),
        );
        d.dismiss_expansion();
        d.to_page(Page::Home);
        d.paint_layout(true);
        unsafe {
            UpdateWindow(w);
            SetForegroundWindow(source);
        }
    };
    enable(Action::EnableText);
    assert!(publish_toast(3));
    for _ in 0..170 {
        pump();
    }
    assert!(d.clipboard_feedback().is_none() && d.clipboard.borrow().count() == 0);
    assert!([320, 360, 420, 480, 604].into_iter().all(|w| {
        scene::compact_layout_sized(w, 0, 200)
            .activity
            .is_none_or(|r| {
                r.r - r.l <= 200
                    && r.r <= w
                    && (w == 604 || r.r - r.l < paint::TOAST_DETAIL_LANE_MIN)
            })
    }));
    let mut width = None;
    let mut previous_pixels = None;
    for (variant, name) in [
        (0, "clipboard-toast-text.bmp"),
        (1, "clipboard-toast-long.bmp"),
        (2, "clipboard-toast-unicode.bmp"),
    ] {
        assert!(publish_toast(variant));
        until(
            &|| {
                d.clipboard_toast_painted
                    .get()
                    .is_some_and(|s| s.kind == ToastKind::Text && Some(s) == d.clipboard_feedback())
            },
            Duration::from_secs(5),
        );
        {
            let v = d.clipboard.borrow();
            let t = v.toast().unwrap();
            let text = t.text.as_deref().unwrap();
            assert!(
                t.detailed
                    && t.thumbnail.is_none()
                    && text.encode_utf16().count() <= 64
                    && !text.contains(['\r', '\n'])
            );
            if variant == 0 {
                assert_eq!(text, "Готово, NEXORA!");
            }
            if variant == 1 {
                assert!(text.ends_with('…'));
            }
            if variant == 2 {
                assert!(text.contains("Пример") && text.contains("😀"));
            }
        }
        assert!(
            d.private_pixel_surface()
                && !d.border_cache_safe_scene()
                && d.border_cache.borrow().is_none()
        );
        let r = d
            .compact_layout(d.logical(d.size.get().0))
            .activity
            .unwrap();
        let nw = r.r - r.l;
        assert!(
            (paint::TOAST_DETAIL_LANE_MIN..=200).contains(&nw) && paint::clipboard_title_fits(d, r),
            "complete fixed toast title must fit selected native font"
        );
        if let Some(old) = width {
            assert_eq!(old, nw);
        }
        width = Some(nw);
        // Page::Home + compact raw toast: all external print DCs are denied;
        // capture only the private test harness' known own synthetic surface.
        clipboard_ui::capture_owned(&island, &images, name);
        let pixels = clipboard_ui::verify_toast_pixels(d, &images.join(name), false);
        if let Some(previous) = previous_pixels.replace(pixels.clone()) {
            assert_ne!(previous, pixels, "detail text pixels must actually change");
        }
        if variant == 0 {
            // The competing timer wins visually, but does not grant export or
            // cache authority over the still-retained explicit text payload.
            d.set_focus(FocusCommand::Five);
            unsafe {
                UpdateWindow(w);
            }
            assert!(d.clipboard.borrow().has_toast_payload() && d.clipboard_feedback().is_none());
            assert!(
                d.clipboard_toast_painted.get().is_none()
                    && d.private_pixel_surface()
                    && !d.border_cache_safe_scene()
                    && d.border_cache.borrow().is_none()
            );
            clipboard_ui::assert_private_print_denied(&island);
            d.set_focus(FocusCommand::Cancel);
            unsafe {
                UpdateWindow(w);
            }
            println!(
                "CLIPBOARD_TOAST_PASS retained_detail_timer_priority_print_denied_cache_closed"
            );
        }
    }
    unsafe {
        SendMessageW(w, 0x02b1, 7, 0);
    }
    assert!(!d.clipboard.borrow().has_toast_payload());
    until(
        &|| d.clipboard.borrow().state() == SessionState::Off,
        Duration::from_secs(8),
    );
    println!(
        "CLIPBOARD_TOAST_PASS text_explicit_unicode_bounded_constant_lane_print_denied_lock_clear"
    );
    enable(Action::EnableImages);
    assert!(publish_toast(3));
    until(
        &|| {
            d.clipboard_toast_painted
                .get()
                .is_some_and(|s| s.kind == ToastKind::Image && Some(s) == d.clipboard_feedback())
        },
        Duration::from_secs(5),
    );
    {
        let v = d.clipboard.borrow();
        let t = v.toast().unwrap();
        assert!(t.thumbnail.is_some() && t.text.is_none() && v.count() == 0);
    }
    clipboard_ui::capture_owned(&island, &images, "clipboard-toast-image.bmp");
    let _ = clipboard_ui::verify_toast_pixels(d, &images.join("clipboard-toast-image.bmp"), true);
    assert!(publish_toast(4));
    until(
        &|| {
            let v = d.clipboard.borrow();
            v.toast()
                .is_some_and(|t| t.stamp.kind == ToastKind::Image && t.thumbnail.is_none())
        },
        Duration::from_secs(5),
    );
    assert_eq!(d.clipboard.borrow().count(), 0);
    clipboard_ui::capture_owned(&island, &images, "clipboard-toast-image-label.bmp");
    let _ = clipboard_ui::verify_toast_pixels(
        d,
        &images.join("clipboard-toast-image-label.bmp"),
        false,
    );
    for variant in [5, 6] {
        assert!(publish_toast(variant));
        for _ in 0..170 {
            pump();
        }
        assert!(
            d.clipboard_feedback().is_none()
                && !d.clipboard.borrow().has_toast_payload()
                && d.clipboard.borrow().count() == 0
        );
    }
    assert!(publish_toast(3));
    until(
        &|| d.clipboard.borrow().has_toast_payload(),
        Duration::from_secs(5),
    );
    unsafe {
        SendMessageW(w, 0x02b1, 7, 0);
    }
    assert!(!d.clipboard.borrow().has_toast_payload());
    until(
        &|| d.clipboard.borrow().state() == SessionState::Off,
        Duration::from_secs(8),
    );
    println!(
        "CLIPBOARD_TOAST_PASS image_explicit_bounded_thumbnail_label_fallback_no_history_private_unknown_rejected_lock_clear"
    );
    d.pinned.set(true);
    d.to_page(Page::Clipboard);
    d.target();
    unsafe {
        UpdateWindow(w);
        SetForegroundWindow(source);
    }
    assert!(activate(true));
    until(
        &|| d.clipboard.borrow().state() == SessionState::Active,
        Duration::from_secs(8),
    );
    assert!(publish(false));
    until(
        &|| d.clipboard.borrow().rows().next().is_some(),
        Duration::from_secs(5),
    );
    unsafe {
        DestroyWindow(w);
    }
    assert!(d.window.get().is_null());
    assert_eq!(d.clipboard.borrow().count(), 0);
    until(
        &|| d.clipboard.borrow().state() == SessionState::Off,
        Duration::from_secs(8),
    );
    println!("CLIPBOARD_UI_PASS actual_hwnd_close_revokes_and_retires");
    println!(
        "CLIPBOARD_UI_LIMITATION actual_os_lock_and_physical_PC_NOT_RUN;no_desktop_capture;copy_explicit_qualified_synthetic_only"
    );
    0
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
    #[ignore = "explicit hosted Windows owned Island Tools and exact Notes fence only"]
    fn native_tools_owned_notes_fence() {
        use super::super::studio_route::{
            StudioPipe,
            tests::{private_pipe, verify_empty_and_occupied_slot},
        };
        use std::io::Read;
        for (k, v) in [
            ("GITHUB_ACTIONS", "true"),
            ("GITHUB_EVENT_NAME", "push"),
            ("RUNNER_ENVIRONMENT", "github-hosted"),
            ("GITHUB_REPOSITORY", "Forz1k/NEXORA"),
            ("GITHUB_REF", "refs/heads/design/liquid-reference-rc"),
            ("NEXORA_ISLAND_HOSTED_HWND", "1"),
        ] {
            assert_eq!(std::env::var(k).as_deref(), Ok(v));
        }
        verify_empty_and_occupied_slot();
        struct Sink {
            held: RefCell<Option<Rc<()>>>,
            pipe: RefCell<Option<StudioPipe>>,
            queries: Cell<u32>,
            requests: Cell<u32>,
            queued: Cell<u32>,
        }
        impl StudioRoute for Sink {
            fn request_aurora(&self) -> RouteResult {
                panic!("Notes cannot route Aurora")
            }
            fn request_widgets(&self) -> RouteResult {
                panic!("Notes cannot route Widgets")
            }
            fn notes_fence(&self) -> Option<NotesFence> {
                self.queries.set(self.queries.get() + 1);
                self.held.borrow().as_ref().map(NotesFence::capture)
            }
            fn request_notes(&self, expected: &NotesFence) -> RouteResult {
                self.requests.set(self.requests.get() + 1);
                if !self
                    .held
                    .borrow()
                    .as_ref()
                    .is_some_and(|id| expected.matches(id))
                {
                    return RouteResult::Unavailable;
                }
                if self.pipe.borrow().as_ref().is_some_and(StudioPipe::notes) {
                    self.queued.set(self.queued.get() + 1);
                    RouteResult::Queued
                } else {
                    RouteResult::Unavailable
                }
            }
        }
        let (mut read, write) = private_pipe();
        let sink = Rc::new(Sink {
            held: RefCell::new(None),
            pipe: RefCell::new(Some(StudioPipe::new(write).unwrap())),
            queries: Cell::new(0),
            requests: Cell::new(0),
            queued: Cell::new(0),
        });
        let route: Rc<dyn StudioRoute> = sink.clone();
        let foreground = unsafe { GetForegroundWindow() };
        let island = Island::open_with_studio_route(false, Some(Rc::downgrade(&route)))
            .expect("owned tools window");
        let d = &island.data;
        let w = d.window.get();
        let mut pid = 0;
        assert_ne!(
            unsafe { super::super::GetWindowThreadProcessId(w, &mut pid) },
            0
        );
        assert_eq!(pid, std::process::id());
        let base = pc::acquisition_count();
        island.reduced();
        island.toggle_pin();
        let press = |target| unsafe {
            UpdateWindow(w);
            SendMessageW(w, 0x202, 0, d.test_point(target));
        };
        press(Target::Tab(Page::Tools));
        assert_eq!(d.page.get(), Page::Tools);
        assert_eq!(island.focus(), Focus::Idle);
        assert!(d.notes_fence.borrow().is_none());
        assert!(
            !scene::buttons(d, 850)
                .iter()
                .any(|b| b.target == Target::NotesLanding)
        );
        assert_eq!(sink.queries.get(), 1);
        assert_eq!(sink.requests.get(), 0);
        for _ in 0..3 {
            d.redraw();
            unsafe {
                UpdateWindow(w);
            }
        }
        assert_eq!(
            sink.queries.get(),
            1,
            "no paint-time child liveness polling"
        );
        // Existing timer page first, no start from catalog. Existing keyboard-
        // accessible tray menu dispatch retains the exact timer session.
        press(Target::Tab(Page::Timer));
        assert_eq!(d.page.get(), Page::Timer);
        assert_eq!(island.focus(), Focus::Idle);
        island.focus_menu().dispatch(FocusCommand::Five);
        let running = island.focus();
        assert!(matches!(running, Focus::Running(_)));
        press(Target::Tab(Page::Home));
        let old = Rc::new(());
        *sink.held.borrow_mut() = Some(old.clone());
        press(Target::Tab(Page::Tools));
        assert_eq!(island.focus(), running);
        assert!(d.notes_fence.borrow().is_some());
        assert_eq!(sink.queries.get(), 2);
        press(Target::NotesLanding);
        assert_eq!(d.notes_result.get(), RouteResult::Queued);
        let mut byte = [0];
        read.read_exact(&mut byte).unwrap();
        assert_eq!(byte, [0x4e]);
        assert_eq!(sink.queued.get(), 1);
        assert_eq!(island.focus(), running);
        // Simulate replacement while the prior identity is still kept alive by
        // this fixture. A previously drawn button cannot silently recapture or
        // retarget a newer child generation.
        *sink.held.borrow_mut() = Some(Rc::new(()));
        press(Target::NotesLanding);
        assert_eq!(d.notes_result.get(), RouteResult::Unavailable);
        assert!(d.notes_fence.borrow().is_none());
        assert_eq!(sink.queued.get(), 1);
        assert_eq!(sink.queries.get(), 2);
        press(Target::Tab(Page::Tools));
        assert_eq!(sink.queries.get(), 3);
        press(Target::NotesLanding);
        read.read_exact(&mut byte).unwrap();
        assert_eq!(byte, [0x4e]);
        assert_eq!(sink.queued.get(), 2);
        assert_eq!(sink.requests.get(), 3);
        let point = d.test_point(Target::NotesLanding);
        let click = || unsafe { SendMessageW(w, 0x202, 0, point) };
        island.pass_through();
        click();
        assert_eq!(sink.requests.get(), 3);
        assert!(d.notes_fence.borrow().is_none());
        island.pass_through();
        unsafe {
            UpdateWindow(w);
        }
        island.hide_for_game(true);
        click();
        assert_eq!(sink.requests.get(), 3);
        island.hide_for_game(false);
        unsafe {
            UpdateWindow(w);
        }
        island.toggle_pin();
        click();
        assert!(d.notes_fence.borrow().is_none());
        assert_eq!(sink.requests.get(), 3);
        island.toggle_pin();
        unsafe {
            UpdateWindow(w);
        }
        island.focus_menu().dispatch(FocusCommand::Pause);
        let paused = island.focus();
        assert!(matches!(paused, Focus::Paused(_)));
        press(Target::Tab(Page::Timer));
        assert_eq!(island.focus(), paused);
        press(Target::Tab(Page::Home));
        press(Target::Tab(Page::Tools));
        assert_eq!(island.focus(), paused);
        island.focus_menu().dispatch(FocusCommand::Cancel);
        assert_eq!(island.focus(), Focus::Idle);
        sink.pipe.borrow_mut().take().unwrap().close();
        read.read_exact(&mut byte).unwrap();
        assert_eq!(byte, [0x53]);
        assert_eq!(read.read(&mut byte).unwrap(), 0);
        *sink.held.borrow_mut() = None;
        drop(old);
        drop(route);
        drop(sink);
        press(Target::Tab(Page::Tools));
        assert!(d.notes_fence.borrow().is_none());
        assert_eq!(pc::acquisition_count(), base);
        assert_eq!(unsafe { GetForegroundWindow() }, foreground);
        drop(island);
        assert_eq!(unsafe { IsWindow(w) }, 0);
        println!(
            "NEXORA_ISLAND_TOOLS_NOTES=PASS;owned_hwnd;held_only_0x4e;terminal_0x53;unheld_stale_generation_hidden_collapsed_passthrough_refused;explicit_lookup_only;focus_session_preserved;no_focus_steal;pc_acquisitions=0;profile=NOT_READ;installed_peer=NOT_RUN;physical=NOT_RUN"
        );
    }

    #[test]
    #[ignore = "explicit hosted Windows own Island widget editor navigation only"]
    fn native_widgets_owned_editor_route() {
        use super::super::studio_route::{
            StudioPipe,
            tests::{private_pipe, verify_empty_and_occupied_slot},
        };
        use std::io::Read;
        for (k, v) in [
            ("GITHUB_ACTIONS", "true"),
            ("GITHUB_EVENT_NAME", "push"),
            ("RUNNER_ENVIRONMENT", "github-hosted"),
            ("GITHUB_REPOSITORY", "Forz1k/NEXORA"),
            ("GITHUB_REF", "refs/heads/design/liquid-reference-rc"),
            ("NEXORA_ISLAND_HOSTED_HWND", "1"),
        ] {
            assert_eq!(std::env::var(k).as_deref(), Ok(v));
        }
        verify_empty_and_occupied_slot();
        struct Sink {
            pipe: RefCell<Option<StudioPipe>>,
            calls: Cell<u32>,
        }
        impl StudioRoute for Sink {
            fn request_aurora(&self) -> RouteResult {
                panic!("widget route must not call Aurora")
            }
            fn request_widgets(&self) -> RouteResult {
                self.calls.set(self.calls.get() + 1);
                if self.pipe.borrow().as_ref().is_some_and(StudioPipe::widgets) {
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
        let route: Rc<dyn StudioRoute> = sink.clone();
        let island = Island::open_with_studio_route(false, Some(Rc::downgrade(&route)))
            .expect("owned widget panel");
        let d = &island.data;
        let w = d.window.get();
        let mut pid = 0;
        assert_ne!(
            unsafe { super::super::GetWindowThreadProcessId(w, &mut pid) },
            0
        );
        assert_eq!(pid, std::process::id());
        let base = pc::acquisition_count();
        island.reduced();
        island.toggle_pin();
        let press = |target| unsafe {
            UpdateWindow(w);
            SendMessageW(w, 0x202, 0, d.test_point(target));
        };
        press(Target::Tab(Page::Widgets));
        assert_eq!(d.page.get(), Page::Widgets);
        assert_eq!(sink.calls.get(), 0, "catalog open never launches Studio");
        assert_eq!(pc::acquisition_count(), base);
        press(Target::WidgetEditor);
        assert_eq!(sink.calls.get(), 1);
        assert_eq!(d.widgets_result.get(), RouteResult::Queued);
        let mut byte = [0];
        read.read_exact(&mut byte).unwrap();
        assert_eq!(byte, [0x57]);
        // Reopening the exact same panel only dispatches at a second explicit click.
        press(Target::WidgetEditor);
        assert_eq!(sink.calls.get(), 2);
        read.read_exact(&mut byte).unwrap();
        assert_eq!(byte, [0x57]);
        let point = d.test_point(Target::WidgetEditor);
        let click = || unsafe { SendMessageW(w, 0x202, 0, point) };
        island.pass_through();
        click();
        assert_eq!(sink.calls.get(), 2);
        island.pass_through();
        unsafe {
            UpdateWindow(w);
        }
        island.hide_for_game(true);
        click();
        assert_eq!(sink.calls.get(), 2);
        island.hide_for_game(false);
        unsafe {
            UpdateWindow(w);
        }
        island.toggle_pin();
        unsafe {
            UpdateWindow(w);
        }
        click();
        assert_eq!(sink.calls.get(), 2);
        island.toggle_pin();
        unsafe {
            UpdateWindow(w);
        }
        press(Target::Tab(Page::Widgets));
        assert_eq!(sink.calls.get(), 2);
        // Force smaller owned client bounds (test-only; never change the
        // desktop/work area). The single existing CTA keeps 36 DIP of hit
        // height. The plane of informational cards and the old right-side
        // action/status are inert; only an explicit click on the real CTA
        // may dispatch the same exact byte at every requested width.
        for (i, width) in [340, 550, 620, 850].into_iter().enumerate() {
            d.qa_width.set(Some(width));
            d.qa_height.set(Some(360));
            d.paint_layout(true);
            unsafe { UpdateWindow(w) };
            let mut r = Rect::default();
            assert_ne!(unsafe { GetClientRect(w, &mut r) }, 0);
            assert_eq!(d.logical(r.r), width);
            assert_eq!(d.logical(r.b), 360);
            assert!(d.can_paint_controls(w, r));
            let target = scene::WIDGET_EDITOR;
            assert_eq!(d.fit_y(target.b) - d.fit_y(target.t), 36);
            let card = scene::widget_cards(width)[0];
            let point = |x, y| ((d.dip(d.fit_y(y)) as isize) << 16) | d.dip(x) as isize;
            unsafe {
                SendMessageW(
                    w,
                    0x202,
                    0,
                    point((card.l + card.r) / 2, (card.t + card.b) / 2),
                );
                SendMessageW(w, 0x202, 0, point(width - 100, (target.t + target.b) / 2));
            }
            assert_eq!(sink.calls.get(), 2 + i as u32);
            press(Target::WidgetEditor);
            assert_eq!(sink.calls.get(), 3 + i as u32);
            read.read_exact(&mut byte).unwrap();
            assert_eq!(byte, [0x57]);
        }
        d.qa_width.set(None);
        d.qa_height.set(None);
        d.paint_layout(true);
        sink.pipe.borrow_mut().take().unwrap().close();
        read.read_exact(&mut byte).unwrap();
        assert_eq!(byte, [0x53]);
        assert_eq!(read.read(&mut byte).unwrap(), 0);
        drop(route);
        drop(sink);
        press(Target::WidgetEditor);
        assert_eq!(d.widgets_result.get(), RouteResult::Unavailable);
        assert_eq!(pc::acquisition_count(), base);
        drop(island);
        assert_eq!(unsafe { IsWindow(w) }, 0);
        println!(
            "NEXORA_ISLAND_WIDGET_EDITOR=PASS;owned_hwnd;typed_0x57;terminal_0x53;owner_slot_gate;collapsed_passthrough_hidden_expired_refused;catalog_acquisitions=0;profile=NOT_READ;installed_peer=NOT_RUN;physical=NOT_RUN"
        );
        println!(
            "NEXORA_ISLAND_WIDGET_LAYOUT_HIT=PASS;owned_hwnd;widths_340_550_620_850;height=360;left_cta_160x36;read_only_cards_and_right_status_inert;explicit_exact_0x57;catalog_acquisitions=0;physical=NOT_RUN"
        );
    }

    #[test]
    #[ignore = "explicit hosted Windows actual on-demand owned PC panel, no desktop image"]
    fn native_pc_owned_demand() {
        use std::time::Duration;
        for (k, v) in [
            ("GITHUB_ACTIONS", "true"),
            ("RUNNER_ENVIRONMENT", "github-hosted"),
            ("GITHUB_EVENT_NAME", "push"),
            ("GITHUB_REPOSITORY", "Forz1k/NEXORA"),
            ("GITHUB_REF", "refs/heads/design/liquid-reference-rc"),
            ("NEXORA_ISLAND_HOSTED_HWND", "1"),
        ] {
            assert_eq!(std::env::var(k).as_deref(), Ok(v));
        }
        #[link(name = "user32")]
        unsafe extern "system" {
            fn PeekMessageW(msg: *mut Msg, w: Raw, min: u32, max: u32, flags: u32) -> i32;
        }
        let island = Island::open(false).expect("owned PC HWND");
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
        let pump = || {
            let mut msg: Msg = unsafe { zeroed() };
            while unsafe { PeekMessageW(&mut msg, w, 0, 0, 1) } != 0 {
                unsafe {
                    TranslateMessage(&msg);
                    DispatchMessageW(&msg)
                };
            }
        };
        let until = |condition: &dyn Fn() -> bool| {
            let deadline = Instant::now() + Duration::from_secs(5);
            while Instant::now() < deadline {
                pump();
                if condition() {
                    return true;
                }
                std::thread::sleep(Duration::from_millis(10));
            }
            false
        };
        let press = |target| unsafe {
            UpdateWindow(w);
            SendMessageW(w, 0x202, 0, d.test_point(target));
        };
        assert!(!pc::worker_busy());
        let initial = pc::acquisition_count();
        let idle = Instant::now() + Duration::from_millis(150);
        while Instant::now() < idle {
            pump();
            std::thread::sleep(Duration::from_millis(10));
        }
        assert_eq!(pc::acquisition_count(), initial);
        assert!(d.pc_job.borrow().is_none());
        press(Target::Tab(Page::Pc));
        assert_eq!(d.page.get(), Page::Pc);
        assert!(d.pc_job.borrow().is_some());
        assert!(until(&|| matches!(*d.pc_view.borrow(), pc::View::Ready(_))));
        assert_eq!(pc::acquisition_count(), initial + 2);
        assert!(d.pc_job.borrow().is_none());
        if let pc::View::Ready(r) = &*d.pc_view.borrow() {
            let n = r.numbers;
            assert!(n.cpu.is_some_and(|x| x <= 10_000));
            assert!(n.memory.is_some_and(|m| m.physical_total_bytes > 0
                && m.physical_available_bytes <= m.physical_total_bytes));
        } else {
            panic!("actual PC snapshot missing");
        }
        let idle = Instant::now() + Duration::from_millis(170);
        while Instant::now() < idle {
            pump();
            std::thread::sleep(Duration::from_millis(10));
        }
        assert_eq!(pc::acquisition_count(), initial + 2);
        // Refresh remains explicit. Exit the PC tab as soon as the first demand is observed,
        // proving the pending second demand and any old UI result are cancelled.
        press(Target::Refresh);
        assert!(until(&|| pc::acquisition_count() == initial + 3));
        press(Target::Tab(Page::Home));
        assert_eq!(d.page.get(), Page::Home);
        assert!(d.pc_job.borrow().is_none());
        assert!(matches!(*d.pc_view.borrow(), pc::View::Idle));
        assert!(until(&|| !pc::worker_busy()));
        assert_eq!(pc::acquisition_count(), initial + 3);
        let idle = Instant::now() + Duration::from_millis(150);
        while Instant::now() < idle {
            pump();
            std::thread::sleep(Duration::from_millis(10));
        }
        assert_eq!(pc::acquisition_count(), initial + 3);
        drop(island);
        assert_eq!(unsafe { IsWindow(w) }, 0);
        println!(
            "NEXORA_ISLAND_PC_DEMAND=PASS;actual_cpu_pair=2;actual_memory=VALID;idle_demands=0;cancelled_refresh_second=NOT_ACQUIRED;own_hwnd_removed;telemetry_transfer=NONE;physical=NOT_RUN"
        );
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
        #[link(name = "dwmapi")]
        unsafe extern "system" {
            fn DwmFlush() -> i32;
        }
        #[link(name = "user32")]
        unsafe extern "system" {
            fn ClientToScreen(w: Raw, p: *mut Point) -> i32;
        }
        struct DpiScope(Raw);
        impl Drop for DpiScope {
            fn drop(&mut self) {
                unsafe { SetThreadDpiAwarenessContext(self.0) };
            }
        }
        let old_dpi = unsafe { SetThreadDpiAwarenessContext(PMV2 as Raw) };
        assert!(!old_dpi.is_null());
        let _dpi_scope = DpiScope(old_dpi);
        let d = &island.data;
        let mut client = Rect::default();
        assert_ne!(unsafe { GetClientRect(w, &mut client) }, 0);
        let core = d.compact_layout(d.logical(client.r)).core;
        let center_x = d.dip((core.l + core.r) / 2);
        let center_y = d.dip((core.t + core.b) / 2);
        assert!(center_x > 0 && center_x < client.r && center_y > 0 && center_y < client.b);
        let mut pt = Point {
            x: center_x,
            y: center_y,
        };
        assert_ne!(unsafe { ClientToScreen(w, &mut pt) }, 0);
        let hit = || unsafe { WindowFromPoint(Point { x: pt.x, y: pt.y }) };
        let initially_ready = hit() == w;
        // ShowWindow + InvalidateRect leave WM_PAINT queued. A visible layered HWND
        // does not yet have a targetable alpha pixel until its real composition is accepted.
        // Leave the pointer, foreground, window placement and z-order alone.
        assert_ne!(unsafe { UpdateWindow(w) }, 0);
        assert!(!d.private_pixel_surface() && !d.flat.get() && !d.region_failed.get());
        assert!(
            d.present(w, None),
            "first ordinary layered frame was not accepted"
        );
        let require_hit = |owned: bool, stage: &str| {
            assert_eq!(
                unsafe { DwmFlush() },
                0,
                "cannot synchronize owned frame at {stage}"
            );
            let until = Instant::now() + std::time::Duration::from_millis(750);
            loop {
                let target = hit();
                if !target.is_null() && (target == w) == owned {
                    break;
                }
                assert!(
                    Instant::now() < until,
                    "actual hit did not match {stage}; initially_ready={initially_ready}, client={}x{}, foreground_unchanged={}",
                    client.r,
                    client.b,
                    unsafe { GetForegroundWindow() } == foreground
                );
                std::thread::sleep(std::time::Duration::from_millis(10));
            }
        };
        require_hit(true, "owned first paint");
        island.pass_through();
        assert_ne!(unsafe { GetWindowLongPtrW(w, -20) } & 0x20, 0);
        require_hit(false, "pointer passes to another actual window");
        island.pass_through();
        require_hit(true, "tray restores pointer interaction");
        println!(
            "NEXORA_ISLAND_HIT initial_owned={initially_ready};ordinary_frame_accepted=true;painted_owned=true;pass_through_other=true;restored_owned=true"
        );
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
            unsafe { UpdateWindow(w) };
            let pt = d.test_point(Target::Focus);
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
    #[ignore = "explicit hosted Windows owned Aurora navigation page only"]
    fn native_aurora_page_owned_route() {
        use super::super::studio_route::{
            StudioPipe,
            tests::{private_pipe, verify_empty_and_occupied_slot},
        };
        use std::io::Read;
        for (k, v) in [
            ("GITHUB_ACTIONS", "true"),
            ("GITHUB_EVENT_NAME", "push"),
            ("RUNNER_ENVIRONMENT", "github-hosted"),
            ("GITHUB_REPOSITORY", "Forz1k/NEXORA"),
            ("GITHUB_REF", "refs/heads/design/liquid-reference-rc"),
            ("NEXORA_ISLAND_HOSTED_HWND", "1"),
        ] {
            assert_eq!(std::env::var(k).as_deref(), Ok(v));
        }
        verify_empty_and_occupied_slot();
        struct Sink {
            pipe: RefCell<Option<StudioPipe>>,
            calls: Rc<Cell<u32>>,
        }
        impl StudioRoute for Sink {
            fn request_aurora(&self) -> RouteResult {
                self.calls.set(self.calls.get() + 1);
                if self.pipe.borrow().as_ref().is_some_and(StudioPipe::aurora) {
                    RouteResult::Queued
                } else {
                    RouteResult::Unavailable
                }
            }
            fn request_widgets(&self) -> RouteResult {
                panic!("Aurora only")
            }
            fn notes_fence(&self) -> Option<NotesFence> {
                None
            }
            fn request_notes(&self, _: &NotesFence) -> RouteResult {
                panic!("Aurora only")
            }
        }
        let (mut read, write) = private_pipe();
        let calls = Rc::new(Cell::new(0));
        let sink = Rc::new(Sink {
            pipe: RefCell::new(Some(StudioPipe::new(write).unwrap())),
            calls: calls.clone(),
        });
        let route: Rc<dyn StudioRoute> = sink.clone();
        let foreground = unsafe { GetForegroundWindow() };
        let island = Island::open_with_studio_route(false, Some(Rc::downgrade(&route)))
            .expect("owned Aurora page");
        let d = &island.data;
        let w = d.window.get();
        let mut pid = 0;
        assert_ne!(
            unsafe { super::super::GetWindowThreadProcessId(w, &mut pid) },
            0
        );
        assert_eq!(pid, std::process::id());
        let base = pc::acquisition_count();
        island.reduced();
        island.toggle_pin();
        let press = |target| unsafe {
            UpdateWindow(w);
            SendMessageW(w, 0x202, 0, d.test_point(target));
        };
        press(Target::Tab(Page::Aurora));
        assert_eq!(d.page.get(), Page::Aurora);
        assert_eq!(calls.get(), 0);
        assert_eq!(island.focus(), Focus::Idle);
        unsafe {
            UpdateWindow(w);
        }
        assert!(d.aurora_presented.get());
        let point = d.test_point(Target::Aurora);
        press(Target::Aurora);
        assert_eq!(calls.get(), 1);
        assert_eq!(d.aurora_result.get(), RouteResult::Queued);
        let mut byte = [0];
        read.read_exact(&mut byte).unwrap();
        assert_eq!(byte, [0x41]);
        press(Target::Tab(Page::Home));
        press(Target::Aurora);
        assert_eq!(calls.get(), 2);
        read.read_exact(&mut byte).unwrap();
        assert_eq!(byte, [0x41]);
        // 135 Power remains a real separate Home path, not a removed function.
        press(Target::Tab(Page::Power));
        assert_eq!(d.page.get(), Page::Power);
        press(Target::Tab(Page::Home));
        press(Target::Tab(Page::Tools));
        let click = || unsafe { SendMessageW(w, 0x202, 0, point) };
        unsafe {
            UpdateWindow(w);
        }
        click();
        assert_eq!(
            calls.get(),
            2,
            "old Aurora point outside Tools page must do nothing"
        );
        assert!(!d.aurora_presented.get());
        press(Target::Tab(Page::Aurora));
        unsafe {
            UpdateWindow(w);
        }
        assert!(d.aurora_presented.get());
        assert_eq!(calls.get(), 2);
        island.pass_through();
        click();
        assert_eq!(calls.get(), 2);
        island.pass_through();
        unsafe {
            UpdateWindow(w);
        }
        island.hide_for_game(true);
        click();
        assert_eq!(calls.get(), 2);
        island.hide_for_game(false);
        unsafe {
            UpdateWindow(w);
        }
        // Same suspension gate as actual lifecycle; do not touch OS lock/sleep.
        d.suspended.set(true);
        d.visibility();
        click();
        assert_eq!(calls.get(), 2);
        d.suspended.set(false);
        d.visibility();
        unsafe {
            UpdateWindow(w);
        }
        island.toggle_pin();
        click();
        assert_eq!(calls.get(), 2);
        island.toggle_pin();
        unsafe {
            UpdateWindow(w);
        }
        sink.pipe.borrow_mut().take().unwrap().close();
        read.read_exact(&mut byte).unwrap();
        assert_eq!(byte, [0x53]);
        assert_eq!(read.read(&mut byte).unwrap(), 0);
        drop(route);
        drop(sink);
        d.redraw();
        unsafe {
            UpdateWindow(w);
        }
        assert!(
            !scene::buttons(d, 850)
                .iter()
                .any(|b| b.target == Target::Aurora)
        );
        assert!(!d.aurora_presented.get());
        click();
        assert_eq!(calls.get(), 2);
        assert_eq!(pc::acquisition_count(), base);
        assert_eq!(unsafe { GetForegroundWindow() }, foreground);
        drop(island);
        assert_eq!(unsafe { IsWindow(w) }, 0);
        println!(
            "NEXORA_ISLAND_AURORA_PAGE=PASS;owned_hwnd;existing_0x41_home_and_page;terminal_0x53;tab_no_auto_route;old_page_hidden_collapsed_passthrough_suspended_expired_refused;power_home_preserved;no_focus_steal;pc_acquisitions=0;no_mic_model_text;installed_peer=NOT_RUN;physical=NOT_RUN"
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
        impl StudioRoute for Sink {
            fn request_widgets(&self) -> RouteResult {
                RouteResult::Unavailable
            }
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
        let route: Rc<dyn StudioRoute> = sink.clone();
        let foreground = unsafe { GetForegroundWindow() };
        let island = Island::open_with_studio_route(false, Some(Rc::downgrade(&route)))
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
        click(85, 535); // outside the actual collapsed client: never dispatch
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
        assert!(r.r >= d.dip(340) && r.b >= d.dip(Page::Home.size().1));
        let tap = |target| {
            unsafe { SendMessageW(w, 0x202, 0, d.test_point(target)) };
        };
        tap(Target::Focus); // original timer still independent
        assert!(matches!(d.focus.get(), Focus::Running(_)));
        assert_eq!(sink.calls.get(), 0);
        tap(Target::Aurora);
        assert_eq!(sink.calls.get(), 1);
        assert_eq!(d.aurora_result.get(), RouteResult::Queued);
        let mut byte = [0];
        read.read_exact(&mut byte).unwrap();
        assert_eq!(byte, [0x41]);
        #[cfg(feature = "gsmtc-media")]
        {
            // Neither the music view nor its empty state inherits the home route hotspot.
            // No adapter or source subscription is created by switching a view.
            let old = d.test_point(Target::Aurora);
            d.to_page(Page::Music);
            paint();
            assert!(!d.aurora_presented.get());
            unsafe { SendMessageW(w, 0x202, 0, old) };
            assert_eq!(sink.calls.get(), 1);
            d.to_page(Page::Home);
            paint();
            assert!(d.aurora_presented.get());
        }
        island.pass_through();
        tap(Target::Aurora);
        assert_eq!(
            sink.calls.get(),
            1,
            "click-through refuses route even by targeted message"
        );
        island.pass_through();
        paint();
        island.hide_for_game(true);
        tap(Target::Aurora);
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
        tap(Target::Aurora); // expired weak capability, no dangling owner or launch
        assert_eq!(d.aurora_result.get(), RouteResult::Unavailable);
        drop(island);
        assert_eq!(unsafe { IsWindow(w) }, 0);
        println!(
            "ISLAND_AURORA_PRIVATE_PIPE=owned_hwnd;typed_0x41;terminal_0x53;owned_singleton_gate;no_focus;collapsed_passthrough_hidden_expired_refused;installed_peer_NOT_RUN"
        );
    }
}

#[cfg(all(test, feature = "gsmtc-media"))]
mod liquid_qa;
#[cfg(all(test, feature = "gsmtc-media"))]
mod reference_qa;

#[cfg(all(test, feature = "gsmtc-media"))]
mod perf_qa;
