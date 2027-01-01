//! Logical pixels, relative to our own HWND. Rendering and hit-testing consume the same
//! list, so an unavailable, clipped or unpainted control cannot become an invisible action.
#[cfg(feature = "gsmtc-media")]
use super::Action;
use super::{Data, FocusCommand, Rect};
#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub(super) enum Page {
    Home,
    #[cfg(feature = "gsmtc-media")]
    Music,
    #[cfg(feature = "gsmtc-media")]
    Privacy,
    Pc,
    Tools,
    Clipboard,
    Widgets,
    Aurora,
    Power,
    Timer,
    Volume,
    #[cfg(test)]
    PrivacyFixture,
}
impl Page {
    pub(super) const fn size(self) -> (i32, i32) {
        match self {
            Self::Home => (640, 552),
            #[cfg(feature = "gsmtc-media")]
            Self::Privacy => (530, 310),
            Self::Volume => (550, 230),
            #[cfg(test)]
            Self::PrivacyFixture => (530, 287),
            Self::Pc => (640, 540),
            Self::Tools => (640, 307),
            Self::Clipboard => (640, 510),
            Self::Widgets => (640, 566),
            Self::Aurora => (640, 400),
            Self::Power => (550, 250),
            Self::Timer => (408, 132),
            #[cfg(feature = "gsmtc-media")]
            Self::Music => (640, 450),
        }
    }
    pub(super) fn nav(self) -> (&'static str, Icon) {
        match self {
            Self::Home => ("Главная", Icon::Home),
            #[cfg(feature = "gsmtc-media")]
            Self::Privacy => ("Микрофон", Icon::Shield),
            Self::Volume => ("Звук", Icon::Sound),
            #[cfg(test)]
            Self::PrivacyFixture => ("Микрофон · демо", Icon::Sound),
            Self::Pc => ("ПК", Icon::Pc),
            Self::Tools => ("Инструменты", Icon::Options),
            Self::Clipboard => ("Буфер обмена", Icon::Note),
            Self::Widgets => ("Виджеты", Icon::Widgets),
            Self::Aurora => ("Аврора", Icon::Aurora),
            Self::Power => ("Питание", Icon::Power),
            Self::Timer => ("Таймер", Icon::Clock),
            #[cfg(feature = "gsmtc-media")]
            Self::Music => ("Музыка", Icon::Music),
        }
    }
    pub(super) const TABS: &'static [Page] = &[
        Self::Home,
        #[cfg(feature = "gsmtc-media")]
        Self::Music,
        Self::Pc,
        Self::Tools,
        Self::Widgets,
        Self::Aurora,
    ];
}
#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub(super) enum Icon {
    Home,
    Clock,
    Pc,
    Power,
    Sound,
    Muted,
    Options,
    Aurora,
    Back,
    Forward,
    Widgets,
    Chip,
    Gpu,
    Uptime,
    Calendar,
    Note,
    Check,
    Network,
    Bluetooth,
    Shield,
    Moon,
    Photo,
    Disk,
    Refresh,
    Sun,
    Cloud,
    #[cfg(feature = "gsmtc-media")]
    Music,
}
#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub(super) enum SettingsLink {
    Wifi,
    Bluetooth,
    Security,
    #[cfg(feature = "gsmtc-media")]
    MicrophonePrivacy,
    Quiet,
    Display,
}
impl SettingsLink {
    /// Documented ms-settings pages. Opening one changes nothing by itself.
    pub(super) const fn uri(self) -> &'static str {
        match self {
            Self::Wifi => "ms-settings:network-wifi",
            Self::Bluetooth => "ms-settings:bluetooth",
            Self::Security => "ms-settings:windowsdefender",
            #[cfg(feature = "gsmtc-media")]
            Self::MicrophonePrivacy => "ms-settings:privacy-microphone",
            Self::Quiet => "ms-settings:quiethours",
            Self::Display => "ms-settings:display",
        }
    }
    pub(super) const ROW: [(Option<Self>, &'static str, Icon); 6] = [
        (Some(Self::Wifi), "Wi-Fi", Icon::Network),
        (Some(Self::Bluetooth), "Bluetooth", Icon::Bluetooth),
        (Some(Self::Security), "Безопасность", Icon::Shield),
        (Some(Self::Quiet), "Тихий режим", Icon::Moon),
        (Some(Self::Display), "Дисплей", Icon::Pc),
        (None, "Звук", Icon::Sound),
    ];
}
#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub(super) enum Target {
    Settings(SettingsLink),
    Tab(Page),
    Focus,
    Cancel,
    Presets,
    Volume,
    Aurora,
    WidgetEditor,
    NotesLanding,
    GameChart(Option<bool>),
    GameChartDetails,
    ShowCue,
    DismissCue,
    Clipboard(super::clipboard_ui::Action),
    Refresh,
    #[cfg(feature = "gsmtc-media")]
    Players,
    #[cfg(feature = "gsmtc-media")]
    Transport(Action),
    #[cfg(feature = "gsmtc-media")]
    EnableMedia,
    #[cfg(feature = "gsmtc-media")]
    PrivacyPermission,
    #[cfg(feature = "gsmtc-media")]
    PrivacyMore,
    #[cfg(feature = "gsmtc-media")]
    MediaSeek,
    #[cfg(feature = "gsmtc-media")]
    LyricImport,
    #[cfg(feature = "gsmtc-media")]
    LyricScroll(i32),
    #[cfg(feature = "gsmtc-media")]
    LyricFollow,
    #[cfg(feature = "gsmtc-media")]
    LyricOffset(i32),
    #[cfg(feature = "gsmtc-media")]
    MediaLayout(crate::island_media_center::MediaLayout),
}
#[derive(Clone)]
pub(super) struct Button {
    pub(super) area: Rect,
    pub(super) target: Target,
    pub(super) text: String,
    pub(super) icon: Option<Icon>,
    pub(super) primary: bool,
}
impl Button {
    pub(super) fn fits(&self, width: i32, height: i32) -> bool {
        button_fits(self.area, width, height)
    }
}
pub(super) fn button_fits(r: Rect, width: i32, height: i32) -> bool {
    r.l >= 0 && r.t >= 0 && r.r <= width && r.b <= height && r.l < r.r && r.t < r.b
}
pub(super) const fn narrow(width: i32) -> bool {
    width < 620
}
// V3.0: a stable symmetric envelope anchors the permanent core independently
// of activity membership. Empty slots are never painted or hit-testable.
// Both the Rust scene and Studio's preview consume this same build-pinned token resource.
const fn compact_tokens() -> [i32; 6] {
    let bytes = include_bytes!("../../../assets/island3-visual.tokens");
    let mut result = [0; 6];
    let mut i = 0;
    let mut pos = 0;
    let mut seen = false;
    while pos < bytes.len() {
        let b = bytes[pos];
        if b.is_ascii_digit() {
            assert!(i < 6);
            result[i] = result[i] * 10 + (b - b'0') as i32;
            seen = true;
        } else if matches!(b, b' ' | b'\n' | b'\r') {
            if seen {
                i += 1;
                seen = false;
            }
        } else {
            panic!("bad Island token");
        }
        pos += 1;
    }
    if seen {
        i += 1;
    }
    assert!(i == 6);
    assert!(matches!(result[0], 160..=220) && result[1] >= result[0] && result[1] <= 650);
    assert!(matches!(result[2], 30..=38) && matches!(result[3], 6..=10));
    assert!(matches!(result[4], 52..=220) && matches!(result[5], 44..=180));
    result
}
const COMPACT_TOKENS: [i32; 6] = compact_tokens();
pub(super) const COMPACT_W: i32 = COMPACT_TOKENS[0];
pub(super) const COMPACT_ENVELOPE_W: i32 = COMPACT_TOKENS[1];
pub(super) const COMPACT_H: i32 = COMPACT_TOKENS[2];
pub(super) const COMPACT_GAP: i32 = COMPACT_TOKENS[3];
pub(super) const fn rect(l: i32, t: i32, r: i32, b: i32) -> Rect {
    Rect { l, t, r, b }
}
pub(super) fn pill(width: i32, own: i32) -> Rect {
    let l = (width - own).max(0) / 2;
    rect(l, 0, (l + own).min(width), COMPACT_H)
}
#[derive(Clone, Copy)]
pub(super) struct CompactLayout {
    pub core: Rect,
    pub media: Option<Rect>,
    pub activity: Option<Rect>,
}
pub(super) fn compact_layout_sized(
    width: i32,
    media_width: i32,
    activity_width: i32,
) -> CompactLayout {
    let core = pill(width, COMPACT_W.min(width.max(1)));
    let side = (core.l - COMPACT_GAP)
        .clamp(0, COMPACT_TOKENS[4])
        .min(media_width.max(0));
    let right = (width - core.r - COMPACT_GAP)
        .clamp(
            0,
            if activity_width > 148 {
                200
            } else {
                COMPACT_TOKENS[5]
            },
        )
        .min(activity_width.max(0));
    CompactLayout {
        core,
        media: (side >= 52).then(|| {
            rect(
                core.l - COMPACT_GAP - side,
                0,
                core.l - COMPACT_GAP,
                COMPACT_H,
            )
        }),
        activity: (right >= 44).then(|| {
            rect(
                core.r + COMPACT_GAP,
                0,
                core.r + COMPACT_GAP + right,
                COMPACT_H,
            )
        }),
    }
}
#[cfg(test)]
pub(super) fn compact_layout(width: i32, media: bool, activity: bool) -> CompactLayout {
    compact_layout_sized(
        width,
        if media { COMPACT_TOKENS[4] } else { 0 },
        if activity { COMPACT_TOKENS[5] } else { 0 },
    )
}
impl CompactLayout {
    pub(super) fn rects(self) -> impl Iterator<Item = Rect> {
        [self.media, Some(self.core), self.activity]
            .into_iter()
            .flatten()
    }
}
/// Explicit close is separated from all inline media controls.
pub(super) fn close_area(width: i32) -> Rect {
    rect(width - 36, 6, width - 6, 34)
}
/// Play or pause at the right end of the track pill.
#[cfg(feature = "gsmtc-media")]
pub(super) fn pill_action(pill: Rect) -> Rect {
    rect(
        pill.r - 35,
        (pill.t + pill.b) / 2 - 14,
        pill.r - 7,
        (pill.t + pill.b) / 2 + 14,
    )
}
// One grid is shared by paint, moving selection and hit testing. Wide captions
// receive space in proportion to their actual Russian labels, not equal shares.
pub(super) fn tab_rect(w: i32, index: usize) -> Rect {
    tab_rect_projected(w, index, w >= 620)
}
/// Same layout ratios for the passive current-shell nav projection. The
/// normal settled hit layout still uses the exact original width threshold.
pub(super) fn tab_rect_projected(w: i32, index: usize, wide: bool) -> Rect {
    let weight = |p: Page| -> i32 {
        if !wide {
            return 1;
        }
        match p {
            Page::Home => 99,
            Page::Pc => 65,
            Page::Tools => 130,
            Page::Widgets => 111,
            Page::Aurora => 96,
            _ => 99,
        }
    };
    let tabs = Page::TABS;
    let total: i32 = tabs.iter().copied().map(weight).sum();
    let prior: i32 = tabs[..index].iter().copied().map(weight).sum();
    let x = |n| 18 + (w - 36) * n / total;
    rect(x(prior), 65, x(prior + weight(tabs[index])) - 4, 99)
}
pub(super) fn timer_cut(width: i32) -> i32 {
    (width - 244).max(96)
}
// Reserve the complete tabular MM:SS before allocating the decorative icon.
pub(super) fn timer_has_icon(width: i32) -> bool {
    timer_cut(width) >= 143
}
pub(super) fn timer_text_left(width: i32) -> i32 {
    if timer_has_icon(width) { 57 } else { 16 }
}
#[cfg(feature = "gsmtc-media")]
pub(super) fn media_split(w: i32, layout: crate::island_media_center::MediaLayout) -> bool {
    !narrow(w) && layout == crate::island_media_center::MediaLayout::Split
}
#[cfg(feature = "gsmtc-media")]
pub(super) fn media_player(w: i32, layout: crate::island_media_center::MediaLayout) -> Rect {
    rect(
        16,
        143,
        if media_split(w, layout) {
            (w * 54 / 100) - 7
        } else {
            w - 16
        },
        436,
    )
}
#[cfg(feature = "gsmtc-media")]
pub(super) fn media_lyrics(
    w: i32,
    layout: crate::island_media_center::MediaLayout,
) -> Option<Rect> {
    use crate::island_media_center::MediaLayout;
    match layout {
        MediaLayout::Split if media_split(w, layout) => {
            Some(rect(w * 54 / 100 + 5, 143, w - 16, 436))
        }
        MediaLayout::LyricsOnly => Some(rect(16, 143, w - 16, 436)),
        _ => None,
    }
}
#[cfg(feature = "gsmtc-media")]
pub(super) fn media_wide_solo(w: i32, layout: crate::island_media_center::MediaLayout) -> bool {
    !narrow(w) && layout == crate::island_media_center::MediaLayout::CoverOnly
}
/// One shared cover destination for settled and travelling art. Nominal DIP,
/// relative to the final page, before the caller's fit_y/DPI/page_origin mapping.
#[cfg(feature = "gsmtc-media")]
pub(super) fn media_cover(w: i32, layout: crate::island_media_center::MediaLayout) -> Rect {
    if media_wide_solo(w, layout) {
        return rect(32, 160, 224, 352);
    }
    let a = media_player(w, layout);
    let side = if narrow(w) { 96 } else { 108 };
    rect(a.l + 16, 156, a.l + 16 + side, 156 + side)
}
#[cfg(feature = "gsmtc-media")]
pub(super) fn media_info(w: i32, layout: crate::island_media_center::MediaLayout) -> Rect {
    let a = media_player(w, layout);
    let cover = media_cover(w, layout);
    if media_wide_solo(w, layout) {
        rect(244, 158, w - 32, 260)
    } else {
        rect(cover.r + 16, cover.t, a.r - 14, cover.t + 99)
    }
}
#[cfg(feature = "gsmtc-media")]
pub(super) fn transport(
    w: i32,
    layout: crate::island_media_center::MediaLayout,
    act: Action,
) -> Rect {
    let area = media_player(w, layout);
    let middle = if media_wide_solo(w, layout) {
        let info = media_info(w, layout);
        (info.l + info.r) / 2
    } else {
        (area.l + area.r) / 2
    };
    let y = 331;
    let (x, half) = match act {
        Action::Previous => (middle - 70, 19),
        Action::Play | Action::Pause => (middle, 27),
        Action::Next => (middle + 70, 19),
    };
    rect(x - half, y - half, x + half, y + half)
}
#[cfg(feature = "gsmtc-media")]
pub(super) fn media_seek(w: i32, layout: crate::island_media_center::MediaLayout) -> Rect {
    if media_wide_solo(w, layout) {
        let info = media_info(w, layout);
        return rect(info.l, 271, info.r, 293);
    }
    let a = media_player(w, layout);
    {
        let margin = if w >= 700 && !media_split(w, layout) {
            68
        } else {
            20
        };
        rect(a.l + margin, 276, a.r - margin, 298)
    }
}
/// V1 094: only the real Studio route remains, centered when the prototype's
/// microphone/input controls are not implemented.
pub(super) fn aurora_action(w: i32) -> Rect {
    aurora_action_layout(w, narrow(w))
}
pub(super) fn aurora_action_layout(w: i32, small: bool) -> Rect {
    if !small {
        return rect(w / 2 - 36, 271, w - 32, 313);
    }
    rect(w / 2 - 80, 337, w / 2 + 80, 373)
}
/// The two real tools share the row. A missing capability leaves empty space,
/// not a painted or clickable mock control.
pub(super) fn tool_card(w: i32, index: i32, notes_available: bool) -> Rect {
    if !notes_available {
        return rect(18, 118, w - 18, 190);
    }
    let small = narrow(w);
    let (cols, gap) = if small { (2, 6) } else { (2, 12) };
    let width = (w - 36 - gap * (cols - 1)) / cols;
    let x = 18 + index * (width + gap);
    rect(x, 118, x + width, 190)
}
/// Twelve read-only catalogue cards: all fifteen existing WPF kinds, with
/// calendar/month, CPU/RAM, GPU/VRAM grouped. No active-layout/profile reads.
/// V1 093 wide: 195×120 cards at the 850 DIP client, 11 DIP gaps and a
/// separate 36 DIP left editor action. Narrow keeps a three-column catalogue.
pub(super) fn widget_cards(w: i32) -> [Rect; 12] {
    widget_cards_layout(w, narrow(w))
}
pub(super) fn widget_cards_layout(w: i32, small: bool) -> [Rect; 12] {
    let (cols, gap, height) = if small { (3, 8, 88) } else { (3, 20, 60) };
    let span = (w - 36 - gap * (cols - 1)) / cols;
    std::array::from_fn(|i| {
        let i = i as i32;
        let x = 18 + (if small { i % cols } else { i / 4 }) * (span + gap);
        let y = if small {
            131 + (i / cols) * (height + 8)
        } else {
            215 + (i % 4) * 64
        };
        rect(x, y, x + span, y + height)
    })
}
const WIDGET_GRID_Y: i32 = 130;
pub(super) const WIDGET_FOOTER_Y: i32 = 513;
pub(super) const WIDGET_EDITOR: Rect = rect(18, 516, 178, 552);
/// Preserve the actual 36 DIP only-action hit height on short work areas.
/// Compress the informational grid, not the footer action; other pages keep
/// their existing mapping. The caller only uses this when the UI can fit.
pub(super) fn widget_fit_y(y: i32, fit: i32) -> i32 {
    let nominal = Page::Widgets.size().1;
    let footer = fit - (nominal - WIDGET_FOOTER_Y);
    if y <= WIDGET_GRID_Y {
        y
    } else if y >= WIDGET_FOOTER_Y {
        footer + y - WIDGET_FOOTER_Y
    } else {
        WIDGET_GRID_Y
            + (y - WIDGET_GRID_Y) * (footer - WIDGET_GRID_Y) / (WIDGET_FOOTER_Y - WIDGET_GRID_Y)
    }
}
pub(super) fn widget_original_y(y: i32, fit: i32) -> i32 {
    let nominal = Page::Widgets.size().1;
    let footer = fit - (nominal - WIDGET_FOOTER_Y);
    if y <= WIDGET_GRID_Y {
        y
    } else if y >= footer {
        WIDGET_FOOTER_Y + y - footer
    } else {
        WIDGET_GRID_Y
            + (y - WIDGET_GRID_Y) * (WIDGET_FOOTER_Y - WIDGET_GRID_Y) / (footer - WIDGET_GRID_Y)
    }
}
/// Real preview group positioned in the actual vertical (already mapped)
/// band; icon and value cannot overlap or leave it even in compact work areas.
pub(super) fn widget_preview_bounds(r: Rect, small: bool) -> Rect {
    let inset = if small { 5 } else { 7 };
    rect(
        r.l + inset,
        r.t + inset,
        r.r - inset,
        r.b - if small { 30 } else { 37 },
    )
}
pub(super) fn widget_catalog<'a>(clock: &'a str, date: &'a str) -> [(Icon, &'a str, &'a str); 12] {
    [
        (Icon::Clock, clock, "Часы"),
        (Icon::Calendar, date, "Календарь"),
        (Icon::Pc, "Система", "Сводка"),
        (Icon::Chip, "ЦП и RAM", "Два вида"),
        (Icon::Note, "Заметки", "Текст скрыт"),
        (Icon::Check, "Задачи", "Список скрыт"),
        (Icon::Network, "Сеть", "Скорость"),
        (Icon::Power, "Питание", "Источник"),
        (Icon::Photo, "Фото", "Рамка"),
        (Icon::Gpu, "GPU / VRAM", "Два вида"),
        (Icon::Disk, "Диск", "Накопитель"),
        (Icon::Uptime, "Аптайм", "Время работы"),
    ]
}
pub(super) fn widget_list<'a>(clock: &'a str, date: &'a str) -> [(Icon, &'a str, &'a str); 12] {
    let e = widget_catalog(clock, date);
    [
        (e[0].0, e[0].2, e[0].1),
        (e[1].0, e[1].2, e[1].1),
        e[4],
        e[5],
        e[2],
        e[3],
        e[9],
        e[10],
        e[6],
        e[7],
        e[11],
        e[8],
    ]
}
/// Logical column and heading, and a fitted row's text/icon placement. Both
/// painting and the existing typography/optical QA consume the same geometry.
pub(super) struct WidgetListRow {
    pub icon_top: i32,
    pub icon_size: i32,
    pub title_top: i32,
    pub title_bottom: i32,
    pub detail_bottom: i32,
    pub title_size: i32,
    pub detail_size: i32,
    pub label_left: i32,
}
pub(super) fn widget_list_row(top: i32, bottom: i32) -> WidgetListRow {
    let h = bottom - top;
    let title_size = if h >= 40 { 14 } else { 11 };
    let detail_size = if h >= 40 { 13 } else { 10 };
    let middle = top + h / 2;
    let a = title_size + if h >= 40 { 5 } else { 3 };
    let b = detail_size + if h >= 40 { 4 } else { 3 };
    let title_top = middle - (a + b) / 2;
    let title_bottom = title_top + a;
    // Wide, full-height catalogue rows have space for a real visual miniature.
    // On compressed work areas retain the original small glyph arrangement.
    let icon_size = (if h >= 48 {
        42
    } else if h >= 34 {
        28
    } else {
        22
    })
    .min(h - 4)
    .max(1);
    WidgetListRow {
        icon_top: middle - icon_size / 2,
        icon_size,
        title_top,
        title_bottom,
        detail_bottom: title_bottom + b,
        title_size,
        detail_size,
        label_left: (icon_size + 14).max(34),
    }
}
pub(super) fn widget_status(route: bool, result: super::RouteResult, small: bool) -> &'static str {
    use super::RouteResult;
    if !route {
        return "Редактор доступен из Studio";
    }
    match (result, small) {
        (RouteResult::Ready, true) => "Вход в Studio",
        (RouteResult::Queued, true) => "Запрос в Studio",
        (RouteResult::StudioExists, true) => "Studio уже открыта",
        (RouteResult::Unavailable, true) => "Редактор недоступен",
        (RouteResult::Wait, true) => "Повтори позже",
        (RouteResult::Ready, false) => "Размещение и настройка в редакторе Studio",
        (RouteResult::Queued, false) => "Запрос передан в Studio",
        (RouteResult::StudioExists, false) => "Studio уже открыта · Виджеты",
        (RouteResult::Unavailable, false) => "Редактор недоступен",
        (RouteResult::Wait, false) => "Повтори чуть позже",
    }
}
pub(super) fn widget_footer_caption(small: bool) -> &'static str {
    if small {
        "Типы, не статус"
    } else {
        "Здесь виды виджетов, а не список активных"
    }
}
pub(super) struct WidgetPreview {
    pub(super) icon_top: i32,
    pub(super) icon_size: i32,
    pub(super) value_top: i32,
    pub(super) value_bottom: i32,
    pub(super) value_size: i32,
}
pub(super) fn widget_preview(top: i32, bottom: i32, small: bool) -> Option<WidgetPreview> {
    let height = bottom - top;
    if height < 12 {
        return None;
    }
    let (value_size, value_band) = if small {
        if height < 32 { (11, 15) } else { (12, 18) }
    } else if height < 46 {
        (16, 23)
    } else {
        (18, 26)
    };
    let value_band = value_band.min((height - 9).max(1));
    let gap = if height >= 46 { 6 } else { 1 };
    let desired_icon = if small { 17 } else { 21 };
    let size = desired_icon.min((height - value_band - gap).max(0));
    let icon_size = if size >= 8 { size } else { 0 };
    let icon_space = if icon_size > 0 { icon_size + gap } else { 0 };
    let icon_top = top + (height - icon_space - value_band).max(0) / 2;
    let value_top = icon_top + icon_space;
    Some(WidgetPreview {
        icon_top,
        icon_size,
        value_top,
        value_bottom: value_top + value_band,
        value_size: value_size.min((value_band - 2).max(1)),
    })
}
/// Narrow Home fallback; layout and route semantics unchanged.
pub(super) fn home_cards(w: i32) -> [Rect; 4] {
    let span = w - 32;
    let a = 16 + span * 30 / 100;
    let b = a + 10 + span * 27 / 100;
    [
        rect(16, 120, a, 280),
        rect(a + 10, 120, b, 206),
        rect(b + 10, 120, w - 16, 206),
        rect(a + 10, 216, w - 16, 280),
    ]
}
/// Flat, shared wide composition: genuine context on one surface, routes below.
pub(super) struct HomeWide {
    pub greeting: Rect,
    pub weather: Rect,
    pub context: Rect,
    pub split: i32,
    pub media_cover: Rect,
    pub media_info: Rect,
    #[cfg(feature = "gsmtc-media")]
    pub media_action: Rect,
    pub metric_left: i32,
    pub metric_right: i32,
}
pub(super) fn home_wide(w: i32) -> HomeWide {
    let split = 16 + (w - 32) * 58 / 100;
    let weather_left = w * 62 / 100;
    HomeWide {
        greeting: rect(24, 105, weather_left - 8, 139),
        weather: rect(weather_left, 105, w - 24, 139),
        context: rect(16, 146, w - 16, 306),
        split,
        media_cover: rect(32, 188, 108, 264),
        media_info: rect(124, 187, split - 16, 253),
        #[cfg(feature = "gsmtc-media")]
        media_action: rect(124, 265, split - 16, 296),
        metric_left: split + 16,
        metric_right: w - 32,
    }
}
pub(super) fn home_quick_label_size(w: i32) -> i32 {
    if w < 640 { 11 } else { 12 }
}
pub(super) const HOME_TILES_Y: i32 = 300;
pub(super) fn is_home_tile(page: Page, target: Target) -> bool {
    page == Page::Home && matches!(target, Target::Settings(_) | Target::Tab(Page::Volume))
}
fn home_tile(w: i32, i: i32) -> Rect {
    if !narrow(w) {
        let gap = 6;
        let cell = (w - 32 - 5 * gap) / 6;
        let x = 16 + i * (cell + gap);
        return rect(x, 340, x + cell, 402);
    }
    let gap = 6;
    let width = (w - 32 - gap * 5) / 6;
    let x = 16 + i * (width + gap);
    rect(x, HOME_TILES_Y, x + width, HOME_TILES_Y + 80)
}
/// Read-only status panel. No hit targets, no switch visuals.
pub(super) fn home_status_cells(w: i32) -> [Rect; 6] {
    let cols = if w >= 620 { 6 } else { 3 };
    let row_h = if cols == 6 { 44 } else { 34 };
    let gap = 4;
    let width = (w - 48 - gap * (cols - 1)) / cols;
    std::array::from_fn(|i| {
        let i = i as i32;
        let x = 24 + (i % cols) * (width + gap);
        let y = (if cols == 6 { 441 } else { 416 }) + (i / cols) * (row_h + 4);
        rect(x, y, x + width, y + row_h)
    })
}
fn focus_label(f: super::Focus) -> &'static str {
    match f {
        super::Focus::Idle => "Старт",
        super::Focus::Running(_) => "Пауза",
        super::Focus::Paused(_) => "Продолжить",
        super::Focus::Done => "Скрыть",
    }
}
// Four (optionally five) real labels, icons and rectangles, shared by settled
// hit construction and passive paint. No full control table, writes or polling.
pub(super) fn home_bottom(
    d: &Data,
    w: i32,
) -> impl Iterator<Item = (Rect, Target, &'static str, Option<Icon>)> {
    let captions = !narrow(w);
    let focus = d.focus.get();
    let name = if captions && focus == super::Focus::Idle {
        if w >= 700 {
            "Запустить таймер"
        } else {
            "Начать таймер"
        }
    } else {
        focus_label(focus)
    };
    let studio = d.studio_route.is_some().then(|| {
        (
            Target::Aurora,
            if w < 700 {
                "Аврора"
            } else {
                d.aurora_result.get().label()
            },
            Icon::Aurora,
        )
    });
    let count = if studio.is_some() { 5 } else { 4 };
    [
        (Target::Focus, name, Icon::Clock),
        (Target::Presets, "Интервал", Icon::Options),
        (Target::Tab(Page::Timer), "Управление", Icon::Clock),
        (Target::Tab(Page::Power), "Питание", Icon::Power),
    ]
    .into_iter()
    .chain(studio)
    .enumerate()
    .map(move |(i, (target, label, icon))| {
        (
            home_action(w, i as i32, count),
            target,
            label,
            captions.then_some(icon),
        )
    })
}
fn home_action(w: i32, i: i32, count: i32) -> Rect {
    let gap = if narrow(w) { 5 } else { 10 };
    let width = (w - 32 - gap * (count - 1)) / count;
    let x = 16 + i * (width + gap);
    rect(x, 500, x + width, 538)
}
pub(super) fn pc_cards(w: i32) -> [Rect; 4] {
    let width = (w - 40) / 2;
    std::array::from_fn(|i| {
        let i = i as i32;
        let x = 16 + (i % 2) * (width + 8);
        let y = 122 + (i / 2) * 86;
        rect(x, y, x + width, y + 78)
    })
}
pub(super) fn pc_metric_fields(w: i32) -> [Rect; 2] {
    let mid = w / 2;
    [
        rect(30, 132, mid - 14, 232),
        rect(mid + 14, 132, w - 30, 232),
    ]
}
pub(super) fn pc_system_top(w: i32) -> i32 {
    if narrow(w) { 296 } else { 286 }
}
pub(super) fn pc_groups_top(w: i32) -> i32 {
    if narrow(w) { 405 } else { 370 }
}
pub(super) fn pc_group_actions(w: i32) -> [Rect; 2] {
    let mid = w / 2;
    let y = if narrow(w) {
        pc_groups_top(w) + 47
    } else {
        443
    };
    [
        rect(28, y, mid - 10, y + 36),
        rect(mid + 10, y, w - 28, y + 36),
    ]
}
pub(super) fn buttons(d: &Data, w: i32) -> Vec<Button> {
    buttons_with_clipboard(d, w, None)
}
pub(super) fn buttons_with_clipboard(
    d: &Data,
    w: i32,
    frame: Option<&super::clipboard_ui::ClipboardFrame>,
) -> Vec<Button> {
    let mut v = Vec::with_capacity(16);
    let mut add = |area: Rect, target: Target, text: &str, icon: Option<Icon>, primary: bool| {
        v.push(Button {
            area,
            target,
            text: text.to_owned(),
            icon,
            primary,
        })
    };
    let page = d.page.get();
    let f = d.focus.get();
    let name = focus_label(f);
    if page == Page::Volume {
        add(
            rect(18, 183, 130, 219),
            Target::Volume,
            "Управление",
            None,
            true,
        );
        add(
            rect(142, 183, 264, 219),
            Target::Refresh,
            "Обновить",
            Some(Icon::Refresh),
            false,
        );
        add(
            rect(w - 50, 63, w - 16, 97),
            Target::Tab(Page::Home),
            "",
            Some(Icon::Back),
            false,
        );
        return v;
    }
    if page == Page::Power {
        add(
            rect(18, 202, 140, 238),
            Target::Refresh,
            "Обновить",
            Some(Icon::Refresh),
            false,
        );
        add(
            rect(w - 50, 63, w - 16, 97),
            Target::Tab(Page::Home),
            "",
            Some(Icon::Back),
            false,
        );
        return v;
    }
    if page == Page::Timer {
        let cut = timer_cut(w);
        add(
            rect(cut, 76, cut + 114, 111),
            Target::Focus,
            name,
            None,
            true,
        );
        if f.allows(FocusCommand::Cancel) {
            add(
                rect(cut + 120, 76, w - 52, 111),
                Target::Cancel,
                "Отмена",
                None,
                false,
            )
        } else {
            add(
                rect(cut + 120, 76, w - 52, 111),
                Target::Presets,
                "Минуты",
                None,
                false,
            )
        }
        add(
            rect(w - 46, 76, w - 12, 111),
            Target::Tab(Page::Home),
            "",
            Some(Icon::Back),
            false,
        );
        return v;
    }
    for (i, &p) in Page::TABS.iter().enumerate() {
        let (n, ic) = p.nav();
        let n = if w < 400 {
            match p {
                Page::Home => "Главн.",
                Page::Tools => "Инстр.",
                Page::Widgets => "Видж.",
                Page::Power => "Питан.",
                _ => n,
            }
        } else if w < 620 && p == Page::Tools {
            "Инстр."
        } else {
            n
        };
        add(tab_rect(w, i), Target::Tab(p), n, Some(ic), p == page);
    }
    match page {
        #[cfg(feature = "gsmtc-media")]
        Page::Privacy => {
            let n = d.privacy.view().count();
            if n > 2 {
                add(
                    rect(w - 138, 232, w - 18, 259),
                    Target::PrivacyMore,
                    if d.privacy.offset(n) + 2 >= n {
                        "К началу"
                    } else {
                        "Следующие"
                    },
                    None,
                    false,
                );
            }
            let split = w - 136;
            add(
                rect(18, 264, split - 5, 300),
                Target::PrivacyPermission,
                if d.privacy.enabled() {
                    if w < 420 {
                        "Стоп наблюдения"
                    } else {
                        "Остановить наблюдение"
                    }
                } else if w < 420 {
                    "Включить на 10 мин…"
                } else {
                    "Разрешить на 10 минут…"
                },
                Some(Icon::Shield),
                true,
            );
            add(
                rect(split, 264, w - 18, 300),
                Target::Settings(SettingsLink::MicrophonePrivacy),
                "Windows",
                None,
                false,
            );
        }
        #[cfg(test)]
        Page::PrivacyFixture => {}
        Page::Aurora => {
            // A live weak reference means the verified local route is offered,
            // not a connected Aurora session. No query or launch from scene.
            if d.studio_route
                .as_ref()
                .is_some_and(|route| route.strong_count() != 0)
            {
                add(
                    aurora_action(w),
                    Target::Aurora,
                    "Открыть в Studio",
                    None,
                    true,
                );
            }
        }
        Page::Clipboard => {
            if let Some(frame) = frame {
                v.extend(frame.buttons.iter().cloned());
            } else {
                v.extend(d.clipboard.borrow().buttons(w));
            }
            return v;
        }
        Page::Tools => {
            add(
                rect(18, 252, w - 18, 291),
                Target::Tab(Page::Clipboard),
                "Буфер обмена",
                Some(Icon::Note),
                false,
            );
            let notes_available = d
                .notes_fence
                .borrow()
                .as_ref()
                .is_some_and(super::NotesFence::alive);
            add(
                tool_card(w, 0, notes_available),
                Target::Tab(Page::Timer),
                "Таймер",
                Some(Icon::Clock),
                false,
            );
            if notes_available {
                add(
                    tool_card(w, 1, notes_available),
                    Target::NotesLanding,
                    "Заметки",
                    Some(Icon::Note),
                    false,
                );
            }
        }
        Page::Widgets => {
            if d.studio_route.is_some() {
                add(
                    WIDGET_EDITOR,
                    Target::WidgetEditor,
                    "Полный редактор",
                    None,
                    true,
                );
            }
        }
        Page::Pc => {
            if let Some(c) = super::paint::visible_game(d).and_then(|v| v.cue) {
                if d.game_cue_open.get() == Some(c.event) {
                    add(
                        rect(18, 484, w - 18, 525),
                        Target::DismissCue,
                        "Закрыть уведомление",
                        Some(Icon::Check),
                        false,
                    );
                    return v;
                }
                add(
                    rect(18, 497, 150, 532),
                    Target::ShowCue,
                    "О сессии",
                    Some(Icon::Options),
                    false,
                );
            }
            if super::paint::visible_game(d).is_some_and(|v| v.chart.is_some()) && w >= 340 {
                if let Some(axis) = d.game_chart_axis.get() {
                    add(
                        rect(w - 135, 428, w - 20, 457),
                        Target::GameChartDetails,
                        "О замере",
                        Some(Icon::Options),
                        d.game_chart_details.get(),
                    );
                    let bw = (w - 56) / 3;
                    for (i, (a, name)) in [
                        (Some(false), "Present FPS"),
                        (Some(true), "Время кадра"),
                        (None, "Ресурсы"),
                    ]
                    .into_iter()
                    .enumerate()
                    {
                        let x = 20 + (bw + 8) * i as i32;
                        add(
                            rect(x, 481, x + bw, 523),
                            Target::GameChart(a),
                            name,
                            None,
                            a == Some(axis),
                        );
                    }
                    return v;
                }
                add(
                    rect(18, 497, 150, 532),
                    Target::GameChart(Some(false)),
                    "График игры",
                    Some(Icon::Options),
                    false,
                );
            }
            let [power, volume] = pc_group_actions(w);
            add(
                power,
                Target::Tab(Page::Power),
                "Подробнее",
                Some(Icon::Power),
                false,
            );
            add(
                volume,
                Target::Tab(Page::Volume),
                if narrow(w) {
                    "Открыть"
                } else {
                    "Открыть громкость"
                },
                Some(Icon::Sound),
                false,
            );
            // No invisible target during in-flight acquisition. Explicit navigation
            // to the current PC tab may recover a lost timer receipt, but cannot queue reads.
            if !matches!(*d.pc_view.borrow(), super::pc::View::Reading) {
                add(
                    rect(w - 146, 497, w - 18, 532),
                    Target::Refresh,
                    "Обновить",
                    Some(Icon::Refresh),
                    true,
                );
            }
        }
        Page::Home => {
            // Reference 03: one row of six quick tiles. Five open the matching Windows page,
            // their live state is not read, so no "on" dots are drawn. Sound stays in Island.
            let captions = !narrow(w);
            for (i, (link, text, icon)) in SettingsLink::ROW.into_iter().enumerate() {
                add(
                    home_tile(w, i as i32),
                    link.map_or(Target::Tab(Page::Volume), Target::Settings),
                    if captions { text } else { "" },
                    Some(icon),
                    false,
                );
            }
            #[cfg(feature = "gsmtc-media")]
            if w >= 620 {
                add(
                    home_wide(w).media_action,
                    Target::Tab(Page::Music),
                    "Открыть музыку",
                    Some(Icon::Music),
                    false,
                );
            }
            for (area, target, text, icon) in home_bottom(d, w) {
                add(area, target, text, icon, false);
            }
        }
        #[cfg(feature = "gsmtc-media")]
        Page::Music => {
            use crate::island_media_center::MediaLayout;
            let layout = d.media_layout.get();
            let mut modes = vec![
                (MediaLayout::CoverOnly, "Плеер"),
                (MediaLayout::LyricsOnly, "Текст"),
            ];
            if !narrow(w) {
                modes.insert(1, (MediaLayout::Split, "Вместе"));
            }
            let count = modes.len() as i32;
            for (i, (mode, label)) in modes.into_iter().enumerate() {
                let x = 16 + (w - 32) * i as i32 / count;
                add(
                    rect(x, 106, x + (w - 38) / count, 134),
                    Target::MediaLayout(mode),
                    label,
                    None,
                    mode == layout,
                );
            }
            let area = media_player(w, layout);
            if layout != MediaLayout::LyricsOnly {
                if !d.media_enabled.get() {
                    let consent = if media_wide_solo(w, layout) {
                        let i = media_info(w, layout);
                        rect(i.l, 313, i.r, 351)
                    } else {
                        rect(area.l + 20, 313, area.r - 20, 351)
                    };
                    add(
                        consent,
                        Target::EnableMedia,
                        "Подключить медиа Windows",
                        Some(Icon::Music),
                        true,
                    );
                } else {
                    let view = d.media_view.borrow();
                    for act in view.actions() {
                        add(
                            transport(w, layout, act),
                            Target::Transport(act),
                            act.label(),
                            None,
                            matches!(act, Action::Play | Action::Pause),
                        );
                    }
                    if view.timeline.is_some_and(|t| t.seek_window_ms().is_some())
                        && view.track_revision != 0
                    {
                        add(media_seek(w, layout), Target::MediaSeek, "", None, false);
                    }
                    if view.generation != 0 {
                        add(
                            rect(area.r - 154, 391, area.r - 12, 426),
                            Target::Players,
                            "Источник",
                            Some(Icon::Options),
                            false,
                        );
                    }
                    add(
                        rect(area.l + 12, 391, area.l + 145, 426),
                        Target::Tab(Page::Volume),
                        "Громкость",
                        Some(Icon::Sound),
                        false,
                    );
                }
            }
            if let Some(a) = media_lyrics(w, layout) {
                let key = d.track_key();
                if key.is_some() && d.lyric_pending.borrow().is_none() {
                    add(
                        rect(a.l + 12, a.t + 42, a.r - 12, a.t + 72),
                        Target::LyricImport,
                        "Выбрать TXT / LRC",
                        Some(Icon::Options),
                        false,
                    );
                }
                if d.local_lyrics.borrow_mut().reconcile(key).is_some() {
                    let count = 5;
                    let width = (a.r - a.l - 24) / count;
                    for (i, (target, title)) in [
                        (Target::LyricScroll(-1), "↑"),
                        (Target::LyricScroll(1), "↓"),
                        (Target::LyricFollow, "К строке"),
                        (Target::LyricOffset(-250), "−0,25"),
                        (Target::LyricOffset(250), "+0,25"),
                    ]
                    .into_iter()
                    .enumerate()
                    {
                        let left = a.l + 12 + i as i32 * width;
                        add(
                            rect(left, a.b - 35, left + width - 3, a.b - 8),
                            target,
                            title,
                            None,
                            false,
                        );
                    }
                }
            }
        }
        Page::Timer | Page::Volume | Page::Power => unreachable!(),
    }
    v
}

#[cfg(test)]
mod liquid_compact_tests {
    use super::*;
    #[test]
    fn expanded_composition_keeps_real_route_geometry() {
        let overlap = |a: Rect, b: Rect| a.l < b.r && b.l < a.r && a.t < b.b && b.t < a.b;
        let inside = |r: Rect, w: i32, h: i32| {
            r.l >= 0 && r.r <= w && r.t >= 0 && r.b <= h && r.l < r.r && r.t < r.b
        };
        for w in [340, 408, 550, 619, 620, 640, 700, 850] {
            let mut routes = Vec::new();
            for i in 0..6 {
                let r = home_tile(w, i);
                assert!(inside(r, w, Page::Home.size().1));
                assert!(routes.iter().all(|s| !overlap(*s, r)));
                routes.push(r);
            }
            let actions = pc_group_actions(w);
            assert!(actions.into_iter().all(|r| inside(r, w, Page::Pc.size().1)));
            assert!(!overlap(actions[0], actions[1]));
            let aurora = aurora_action(w);
            assert!(inside(aurora, w, Page::Aurora.size().1));
            if !narrow(w) {
                let a = home_wide(w);
                assert!(!overlap(a.greeting, a.weather));
                assert!(
                    a.media_cover.r < a.media_info.l
                        && a.media_info.r < a.split
                        && a.metric_left > a.split
                );
                assert!(!overlap(a.media_cover, a.media_info));
                assert!(
                    routes
                        .iter()
                        .all(|r| !overlap(*r, a.context) && r.t == 340 && r.b == 402)
                );
                let fields = pc_metric_fields(w);
                assert!(
                    !overlap(fields[0], fields[1])
                        && ((fields[0].r - fields[0].l) - (fields[1].r - fields[1].l)).abs() <= 1
                );
                assert_eq!(actions[0].t, 443);
                assert_eq!(actions[1].b, 479);
                assert_eq!(aurora, rect(w / 2 - 36, 271, w - 32, 313));
                #[cfg(feature = "gsmtc-media")]
                {
                    assert!(
                        !overlap(a.media_cover, a.media_action)
                            && !overlap(a.media_info, a.media_action)
                    );
                    assert!(inside(a.media_action, w, Page::Home.size().1));
                    use crate::island_media_center::MediaLayout;
                    let cover = media_cover(w, MediaLayout::CoverOnly);
                    let info = media_info(w, MediaLayout::CoverOnly);
                    assert_eq!(cover, rect(32, 160, 224, 352));
                    assert!(!overlap(cover, info));
                }
            } else {
                assert!(routes.iter().all(|r| r.t == 300 && r.b == 380));
                assert_eq!(aurora, rect(w / 2 - 80, 337, w / 2 + 80, 373));
            }
        }
    }
    #[test]
    fn stable_core_and_nonintersecting_activity_rectangles() {
        for w in 1..=850 {
            let idle = compact_layout(w, false, false);
            for media in [false, true] {
                for activity in [false, true] {
                    let a = compact_layout(w, media, activity);
                    assert_eq!((a.core.l, a.core.r), (idle.core.l, idle.core.r));
                    assert!((a.core.l + a.core.r - w).abs() <= 1);
                    for r in a.rects() {
                        assert!(r.l >= 0 && r.r <= w && r.l < r.r && r.t == 0 && r.b == COMPACT_H);
                    }
                    if let Some(r) = a.media {
                        assert!(media && r.r + COMPACT_GAP <= a.core.l);
                    }
                    if let Some(r) = a.activity {
                        assert!(activity && a.core.r + COMPACT_GAP <= r.l);
                    }
                }
            }
        }
        let a = compact_layout(COMPACT_ENVELOPE_W, true, true);
        assert_eq!(a.rects().count(), 3);
        assert_eq!(a.core.r - a.core.l, COMPACT_W);
        let short = compact_layout_sized(COMPACT_ENVELOPE_W, 128, 86);
        assert_eq!((short.core.l, short.core.r), (a.core.l, a.core.r));
        let left = short.media.unwrap();
        let right = short.activity.unwrap();
        assert_eq!(left.r - left.l, 128);
        assert_eq!(right.r - right.l, 86);
    }
}
