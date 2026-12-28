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
    Power,
    Timer,
    Volume,
}
impl Page {
    pub(super) const fn size(self) -> (i32, i32) {
        match self {
            Self::Home => (850, 600),
            Self::Volume => (550, 150),
            Self::Power => (635, 256),
            Self::Timer => (408, 132),
            #[cfg(feature = "gsmtc-media")]
            Self::Music => (850, 352),
        }
    }
    pub(super) fn nav(self) -> (&'static str, Icon) {
        match self {
            Self::Home => ("Главная", Icon::Home),
            Self::Volume => ("Звук", Icon::Sound),
            Self::Power => ("ПК", Icon::Power),
            Self::Timer => ("Таймер", Icon::Clock),
            #[cfg(feature = "gsmtc-media")]
            Self::Music => ("Музыка", Icon::Music),
        }
    }
    pub(super) const TABS: &'static [Page] = &[
        Self::Home,
        #[cfg(feature = "gsmtc-media")]
        Self::Music,
        Self::Power,
        Self::Timer,
        Self::Volume,
    ];
}
#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub(super) enum Icon {
    Home,
    Clock,
    Power,
    Sound,
    Options,
    Aurora,
    Back,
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
            rect(w - 209, 89, w - 97, 126),
            Target::Volume,
            "Управление",
            None,
            true,
        );
        add(
            rect(w - 91, 89, w - 53, 126),
            Target::Refresh,
            "↻",
            None,
            false,
        );
        add(
            rect(w - 47, 89, w - 12, 126),
            Target::Tab(Page::Home),
            "",
            Some(Icon::Back),
            false,
        );
        return v;
    }
    if page == Page::Timer {
        let cut = (w - 225).max(104);
        add(
            rect(cut, 76, cut + 96, 111),
            Target::Focus,
            name,
            None,
            true,
        );
        if f.allows(FocusCommand::Cancel) {
            add(
                rect(cut + 102, 76, w - 52, 111),
                Target::Cancel,
                "Отмена",
                None,
                false,
            )
        } else {
            add(
                rect(cut + 102, 76, w - 52, 111),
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
        add(
            rect(l, 65, l + tab_w - 4, 99),
            Target::Tab(p),
            n,
            Some(ic),
            p == page,
        );
    }
    match page {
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
            let span = (w - 60) / if d.aurora_route.is_some() { 3 } else { 2 };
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
            if d.aurora_route.is_some() {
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
        Page::Power => {
            add(
                rect(30, 203, 160, 237),
                Target::Refresh,
                "Обновить",
                Some(Icon::Power),
                false,
            );
            add(
                rect(168, 203, (w - 28).min(356), 237),
                Target::Tab(Page::Home),
                "Главная",
                Some(Icon::Home),
                false,
            );
        }
        #[cfg(feature = "gsmtc-media")]
        Page::Music => {
            if !d.media_enabled.get() {
                add(
                    rect(28, 229, 262, 267),
                    Target::EnableMedia,
                    "Показывать медиа Windows",
                    Some(Icon::Music),
                    true,
                );
            } else {
                let view = d.media_view.borrow();
                let a = w.min(500);
                let l = (w - a) / 2;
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
                        rect(w - 187, 284, w - 26, 320),
                        Target::Players,
                        "Выбрать плеер",
                        Some(Icon::Options),
                        false,
                    );
                }
            }
        }
        Page::Timer | Page::Volume => unreachable!(),
    }
    v
}
