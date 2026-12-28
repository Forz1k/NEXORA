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
    Pc,
    Tools,
    Widgets,
    Aurora,
    Power,
    Timer,
    Volume,
}
impl Page {
    pub(super) const fn size(self) -> (i32, i32) {
        match self {
            Self::Home => (850, 600),
            Self::Volume => (550, 230),
            Self::Pc => (850, 540),
            Self::Tools => (850, 254),
            Self::Widgets => (850, 530),
            Self::Aurora => (850, 400),
            Self::Power => (550, 250),
            Self::Timer => (408, 132),
            #[cfg(feature = "gsmtc-media")]
            Self::Music => (850, 352),
        }
    }
    pub(super) fn nav(self) -> (&'static str, Icon) {
        match self {
            Self::Home => ("Главная", Icon::Home),
            Self::Volume => ("Звук", Icon::Sound),
            Self::Pc => ("ПК", Icon::Pc),
            Self::Tools => ("Инструменты", Icon::Options),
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
        Self::Volume,
    ];
}
#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub(super) enum Icon {
    Home,
    Clock,
    Pc,
    Power,
    Sound,
    Options,
    Aurora,
    Back,
    Widgets,
    Calendar,
    Note,
    Check,
    Network,
    Photo,
    Disk,
    #[cfg(feature = "gsmtc-media")]
    Music,
}
#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub(super) enum Target {
    Tab(Page),
    Focus,
    Cancel,
    Presets,
    Volume,
    Aurora,
    WidgetEditor,
    NotesLanding,
    Refresh,
    #[cfg(feature = "gsmtc-media")]
    Players,
    #[cfg(feature = "gsmtc-media")]
    Transport(Action),
    #[cfg(feature = "gsmtc-media")]
    EnableMedia,
}
pub(super) struct Button {
    pub(super) area: Rect,
    pub(super) target: Target,
    pub(super) text: String,
    pub(super) icon: Option<Icon>,
    pub(super) primary: bool,
}
impl Button {
    pub(super) fn fits(&self, width: i32, height: i32) -> bool {
        let r = self.area;
        r.l >= 0 && r.t >= 0 && r.r <= width && r.b <= height && r.l < r.r && r.t < r.b
    }
}
pub(super) const fn narrow(width: i32) -> bool {
    width < 620
}
pub(super) const COMPACT_W: i32 = 196;
pub(super) const COMPACT_H: i32 = 40;
pub(super) const PANEL_Y: i32 = 50;
pub(super) const fn rect(l: i32, t: i32, r: i32, b: i32) -> Rect {
    Rect { l, t, r, b }
}
pub(super) fn pill(width: i32) -> Rect {
    let l = (width - COMPACT_W).max(0) / 2;
    rect(l, 0, (l + COMPACT_W).min(width), COMPACT_H)
}
pub(super) fn split(width: i32) -> i32 {
    width * 57 / 100
}
pub(super) fn timer_cut(width: i32) -> i32 {
    (width - 244).max(104)
}
#[cfg(feature = "gsmtc-media")]
pub(super) fn cover_size(width: i32) -> i32 {
    if narrow(width) { 92 } else { 155 }
}
#[cfg(feature = "gsmtc-media")]
pub(super) fn media_bottom(width: i32) -> i32 {
    if narrow(width) { 270 } else { 282 }
}
/// V1 094: only the real Studio route remains, centered when the prototype's
/// microphone/input controls are not implemented.
pub(super) fn aurora_action(w: i32) -> Rect {
    rect(w / 2 - 80, 337, w / 2 + 80, 373)
}
/// V1 092 uses a four-column grid on the wide panel. Missing capabilities
/// leave empty space, not painted or clickable mock controls. Narrow supports
/// exactly two columns while keeping both real buttons fully reachable.
pub(super) fn tool_card(w: i32, index: i32) -> Rect {
    let small = narrow(w);
    let (cols, gap) = if small { (2, 6) } else { (4, 8) };
    let width = (w - 36 - gap * (cols - 1)) / cols;
    let x = 18 + index * (width + gap);
    rect(x, 118, x + width, 190)
}
/// Twelve read-only catalogue cards: all fifteen existing WPF kinds, with
/// calendar/month, CPU/RAM, GPU/VRAM grouped. No active-layout/profile reads.
pub(super) fn widget_cards(w: i32) -> [Rect; 12] {
    let small = narrow(w);
    let cols = if small { 3 } else { 4 };
    let gap = if small { 6 } else { 8 };
    let span = (w - 32 - gap * (cols - 1)) / cols;
    std::array::from_fn(|i| {
        let i = i as i32;
        let x = 16 + (i % cols) * (span + gap);
        let y = 131 + (i / cols) * if small { 80 } else { 105 };
        rect(x, y, x + span, y + if small { 74 } else { 98 })
    })
}
pub(super) fn pc_cards(w: i32) -> [Rect; 4] {
    let narrow = narrow(w);
    let cols = if narrow { 2 } else { 4 };
    let width = (w - 32 - (cols - 1) * 8) / cols;
    std::array::from_fn(|i| {
        let i = i as i32;
        let x = 16 + (i % cols) * (width + 8);
        let y = 122 + (i / cols) * 86;
        rect(x, y, x + width, y + if narrow { 78 } else { 106 })
    })
}
pub(super) fn pc_system_top(w: i32) -> i32 {
    if narrow(w) { 296 } else { 238 }
}
pub(super) fn pc_groups_top(w: i32) -> i32 {
    if narrow(w) { 405 } else { 348 }
}
pub(super) fn buttons(d: &Data, w: i32) -> Vec<Button> {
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
    let name = match f {
        super::Focus::Idle => "Старт",
        super::Focus::Running(_) => "Пауза",
        super::Focus::Paused(_) => "Продолжить",
        super::Focus::Done => "Скрыть",
    };
    if page == Page::Volume {
        add(
            rect(18, 183, 130, 219),
            Target::Volume,
            "Управление",
            None,
            true,
        );
        add(
            rect(138, 183, 248, 219),
            Target::Refresh,
            "Обновить",
            None,
            false,
        );
        add(
            rect(w - 46, 183, w - 12, 219),
            Target::Tab(Page::Home),
            "",
            Some(Icon::Back),
            false,
        );
        return v;
    }
    if page == Page::Power {
        add(
            rect(18, 205, 136, 239),
            Target::Refresh,
            "Обновить",
            Some(Icon::Options),
            false,
        );
        add(
            rect(w - 124, 205, w - 12, 239),
            Target::Tab(Page::Home),
            "Главная",
            Some(Icon::Home),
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
    let tab_w = ((w - 36) / Page::TABS.len() as i32).max(36);
    for (i, &p) in Page::TABS.iter().enumerate() {
        let l = 18 + i as i32 * tab_w;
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
        add(
            rect(l, 65, l + tab_w - 4, 99),
            Target::Tab(p),
            n,
            Some(ic),
            p == page,
        );
    }
    match page {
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
        Page::Tools => {
            add(
                tool_card(w, 0),
                Target::Tab(Page::Timer),
                "Таймер",
                Some(Icon::Clock),
                false,
            );
            if d.notes_fence
                .borrow()
                .as_ref()
                .is_some_and(super::NotesFence::alive)
            {
                add(
                    tool_card(w, 1),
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
                    rect(w - 188, 482, w - 18, 517),
                    Target::WidgetEditor,
                    "Полный редактор",
                    None,
                    true,
                );
            }
        }
        Page::Pc => {
            let y = pc_groups_top(w);
            let mid = w / 2;
            let by = y + if narrow(w) { 47 } else { 63 };
            add(
                rect(28, by, mid - 10, by + 36),
                Target::Tab(Page::Power),
                "Питание",
                Some(Icon::Power),
                false,
            );
            add(
                rect(mid + 10, by, w - 28, by + 36),
                Target::Tab(Page::Volume),
                "Звук Windows",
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
                    Some(Icon::Options),
                    true,
                );
            }
        }
        Page::Home => {
            let s = split(w);
            let cell = |col: i32, row: i32| {
                if narrow(w) {
                    let i = 3 * row + col;
                    let c = (w - 62) / 2;
                    let x = 28 + (i % 2) * (c + 6);
                    let y = 211 + (i / 2) * 56;
                    rect(x, y, x + c, y + 50)
                } else {
                    let c = (s - 48) / 3;
                    let x = 28 + col * (c + 6);
                    let y = 211 + row * 80;
                    rect(x, y, x + c, y + 72)
                }
            };
            add(cell(0, 0), Target::Focus, name, Some(Icon::Clock), false);
            add(
                cell(1, 0),
                Target::Presets,
                "Интервал",
                Some(Icon::Options),
                false,
            );
            add(
                cell(2, 0),
                Target::Tab(Page::Volume),
                "Громкость",
                Some(Icon::Sound),
                false,
            );
            add(
                cell(0, 1),
                Target::Tab(Page::Power),
                "Питание",
                Some(Icon::Power),
                false,
            );
            add(
                cell(1, 1),
                Target::Tab(Page::Timer),
                "Таймер",
                Some(Icon::Clock),
                false,
            );
            #[cfg(feature = "gsmtc-media")]
            add(
                cell(2, 1),
                Target::Tab(Page::Music),
                "Музыка",
                Some(Icon::Music),
                false,
            );
            add(
                if narrow(w) {
                    rect(28, 388, w - 28, 425)
                } else {
                    rect(30, 383, s - 13, 420)
                },
                Target::Tab(Page::Volume),
                "Громкость Windows",
                Some(Icon::Sound),
                false,
            );
            let span = (w - 60) / if d.studio_route.is_some() { 3 } else { 2 };
            add(
                rect(28, 509, 28 + span, 577),
                Target::Tab(Page::Timer),
                "Таймер",
                Some(Icon::Clock),
                false,
            );
            add(
                rect(34 + span, 509, 34 + 2 * span, 577),
                Target::Tab(Page::Volume),
                "Звук Windows",
                Some(Icon::Sound),
                false,
            );
            if d.studio_route.is_some() {
                add(
                    rect(40 + 2 * span, 509, w - 27, 577),
                    Target::Aurora,
                    if narrow(w) {
                        "Аврора"
                    } else {
                        d.aurora_result.get().label()
                    },
                    Some(Icon::Aurora),
                    false,
                );
            }
        }
        #[cfg(feature = "gsmtc-media")]
        Page::Music => {
            if !d.media_enabled.get() {
                add(
                    if narrow(w) {
                        rect(28, 229, 262, 267)
                    } else {
                        rect(190, 219, 430, 256)
                    },
                    Target::EnableMedia,
                    "Показывать медиа Windows",
                    Some(Icon::Music),
                    true,
                );
            } else {
                let view = d.media_view.borrow();
                let start = if narrow(w) {
                    18
                } else {
                    17 + cover_size(w) + 18
                };
                let available = w - start - 18;
                let a = available.min(500);
                let l = start + (available - a) / 2;
                for act in view.actions() {
                    let dx = match act {
                        Action::Previous => 0,
                        Action::Play | Action::Pause => 1,
                        Action::Next => 2,
                    };
                    let x = l + dx * (a / 3) + 6;
                    add(
                        rect(x, 219, x + a / 3 - 12, 256),
                        Target::Transport(act),
                        act.label(),
                        None,
                        matches!(act, Action::Play | Action::Pause),
                    );
                }
                if view.generation != 0 {
                    add(
                        rect(w - 187, media_bottom(w) + 5, w - 26, media_bottom(w) + 41),
                        Target::Players,
                        "Выбрать плеер",
                        Some(Icon::Options),
                        false,
                    );
                }
            }
        }
        Page::Timer | Page::Volume | Page::Power => unreachable!(),
    }
    v
}
