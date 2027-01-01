//! User-controlled, memory-only Clipboard page. No direct clipboard read/write.
//! The only content ingress is an authenticated, revocable Session broker.
//! Keep this page out of presentation/RGB caches; never log or serialize strings.
use super::super::{
    clipboard_broker::{CopyOutcome, Event, Row},
    clipboard_session::{self, AppCandidate, Session, SessionState},
};
use super::{
    Data, Page, Raw, Rect, Target,
    scene::{self, Button},
};
use crate::island_model::clipboard::{Kind, Toast, ToastKind, ToastMode, ToastStamp};
use std::{
    ptr::null_mut,
    time::{Duration, Instant},
};
const TTL: Duration = Duration::from_secs(600);
const REVEAL: Duration = Duration::from_secs(12);
const PAGE_ROWS: usize = 4;
pub(super) const TICK: usize = 0x4921;
#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub(super) enum Action {
    Enable,
    EnableText,
    EnableImages,
    Stop,
    Search,
    ResetSearch,
    ToggleFilter,
    Reveal,
    Hide,
    Scroll(i32),
    Pin(u64, bool),
    Delete(u64),
    Copy(u64),
}
#[link(name = "user32")]
unsafe extern "system" {
    fn GetForegroundWindow() -> Raw;
    fn MessageBoxW(owner: Raw, text: *const u16, title: *const u16, flags: u32) -> i32;
    fn DialogBoxIndirectParamW(
        instance: Raw,
        template: *const u32,
        owner: Raw,
        proc: Option<unsafe extern "system" fn(Raw, u32, usize, isize) -> isize>,
        param: isize,
    ) -> isize;
    fn EndDialog(window: Raw, result: isize) -> i32;
    fn SetWindowLongPtrW(window: Raw, index: i32, value: isize) -> isize;
    fn GetWindowLongPtrW(window: Raw, index: i32) -> isize;
    fn GetDlgItem(window: Raw, id: i32) -> Raw;
    fn GetDlgItemTextW(window: Raw, id: i32, buf: *mut u16, max: i32) -> u32;
    fn SendMessageW(window: Raw, msg: u32, a: usize, b: isize) -> isize;
}
#[link(name = "kernel32")]
unsafe extern "system" {
    fn GetModuleHandleW(name: *const u16) -> Raw;
}
fn wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain([0]).collect()
}

/// Single immutable drawing frame. Plaintext preview is a bounded ephemeral
/// copy held only while rendering this frame; the retained hit stamp below
/// contains no text, query, path or preview strings.
pub(super) struct FrameRow {
    pub(super) id: u64,
    pub(super) kind: Kind,
    pub(super) pinned: bool,
    pub(super) expires_at: Instant,
    pub(super) preview: Option<String>,
    pub(super) copy_eligible: bool,
}
#[derive(Clone, Debug, PartialEq, Eq)]
struct RowStamp {
    id: u64,
    kind: Kind,
    pinned: bool,
    expires_at: Instant,
    copy_eligible: bool,
}
#[derive(Clone, Debug, PartialEq, Eq)]
pub(super) struct ActionHit {
    pub(super) action: Action,
    rect: [i32; 4],
}
impl ActionHit {
    pub(super) fn area(&self) -> Rect {
        scene::rect(self.rect[0], self.rect[1], self.rect[2], self.rect[3])
    }
}
#[derive(Clone, Debug, PartialEq, Eq)]
pub(super) struct FrameStamp {
    pub(super) width: i32,
    pub(super) height: i32,
    state: SessionState,
    offset: usize,
    reveal: bool,
    query: bool,
    filter: Option<Kind>,
    count: usize,
    matched: usize,
    rows: Vec<RowStamp>,
    pub(super) actions: Vec<ActionHit>,
}
pub(super) struct ClipboardFrame {
    pub(super) state: SessionState,
    pub(super) status: &'static str,
    pub(super) notice: &'static str,
    pub(super) count: usize,
    pub(super) matched: usize,
    pub(super) has_query: bool,
    pub(super) feedback: Option<ToastKind>,
    pub(super) rows: Vec<FrameRow>,
    pub(super) buttons: Vec<Button>,
    offset: usize,
    reveal: bool,
    filter: Option<Kind>,
}
impl ClipboardFrame {
    pub(super) fn stamp(&self, w: i32, h: i32) -> FrameStamp {
        FrameStamp {
            width: w,
            height: h,
            state: self.state,
            offset: self.offset,
            reveal: self.reveal,
            query: self.has_query,
            filter: self.filter,
            count: self.count,
            matched: self.matched,
            rows: self
                .rows
                .iter()
                .map(|r| RowStamp {
                    id: r.id,
                    kind: r.kind,
                    pinned: r.pinned,
                    expires_at: r.expires_at,
                    copy_eligible: r.copy_eligible,
                })
                .collect(),
            actions: self
                .buttons
                .iter()
                .filter(|b| b.fits(w, h))
                .filter_map(|b| {
                    let Target::Clipboard(action) = b.target else {
                        return None;
                    };
                    Some(ActionHit {
                        action,
                        rect: [b.area.l, b.area.t, b.area.r, b.area.b],
                    })
                })
                .collect(),
        }
    }
}
#[derive(Clone, Debug)]
pub(super) struct PaintedFrame {
    pub(super) revision: u64,
    pub(super) stamp: FrameStamp,
}
impl PaintedFrame {
    pub(super) fn current(&self, revision: u64, fresh: &FrameStamp) -> bool {
        self.revision == revision && &self.stamp == fresh
    }
}

pub(super) struct View {
    session: Session,
    rows: Vec<Row>,
    query: String,
    filter: Option<Kind>,
    offset: usize,
    count: usize,
    matched: usize,
    reveal_until: Option<Instant>,
    feedback: Option<Toast>,
    request: u64,
    pending: Option<(u64, Instant)>,
    pending_copy: Option<u64>,
    dirty: bool,
    registered: bool,
    notice: &'static str,
}
impl View {
    pub(super) fn new() -> Self {
        Self {
            session: Session::new(clipboard_session::current_factory()),
            rows: Vec::new(),
            query: String::new(),
            filter: None,
            offset: 0,
            count: 0,
            matched: 0,
            reveal_until: None,
            feedback: None,
            request: 0,
            pending: None,
            pending_copy: None,
            dirty: false,
            registered: false,
            notice: "Только текст и ссылки · память, без облака",
        }
    }
    pub(super) fn state(&self) -> SessionState {
        self.session.state()
    }
    pub(super) fn needs_tick(&self) -> bool {
        matches!(
            self.state(),
            SessionState::Starting | SessionState::Active | SessionState::Retiring
        )
    }
    pub(super) fn status(&self) -> &'static str {
        match self.state() {
            SessionState::Unavailable => "Захват недоступен · нужен проверенный пакет Studio",
            SessionState::Off => "Выключено · выбери приложение",
            SessionState::Starting => "Запуск защищённого сеанса…",
            SessionState::Active => "Активно · выбранный путь",
            SessionState::Retiring => "Остановка защищённого сеанса…",
            SessionState::Blocked => "Остановка не подтверждена · захват заблокирован",
        }
    }
    pub(super) fn notice(&self) -> &'static str {
        self.notice
    }
    pub(super) fn toast(&self) -> Option<&Toast> {
        self.feedback.as_ref().filter(|t| {
            !t.expires(Instant::now()) && self.session.feedback_current(t.stamp.sequence)
        })
    }
    pub(super) fn feedback(&self) -> Option<ToastStamp> {
        self.toast().map(|t| t.stamp)
    }
    /// Check retained data, not merely a currently visible lane. A transition,
    /// expiry or competing capsule cannot turn its pixels into a public cache.
    pub(super) fn has_toast_payload(&self) -> bool {
        self.feedback.as_ref().is_some_and(Toast::private_pixels)
    }
    pub(super) fn discard_feedback(&mut self) {
        self.feedback = None;
    }
    pub(super) fn count(&self) -> usize {
        self.count
    }
    pub(super) fn matched(&self) -> usize {
        self.matched
    }
    pub(super) fn has_query(&self) -> bool {
        !self.query.is_empty()
    }
    pub(super) fn row_text_right(w: i32, copy: bool) -> i32 {
        match (w < 550, copy) {
            (true, true) => w - 225,
            (true, false) => w - 164,
            (false, true) => w - 320,
            (false, false) => w - 218,
        }
    }
    pub(super) fn can_copy(&self, row: &Row) -> bool {
        self.pending_copy.is_none() && self.preview(row).is_some()
    }
    fn rows_at(&self, now: Instant) -> impl Iterator<Item = &Row> {
        self.rows
            .iter()
            .skip(self.offset)
            .take(PAGE_ROWS)
            .filter(move |r| now < r.expires_at)
    }
    pub(super) fn rows(&self) -> impl Iterator<Item = &Row> {
        self.rows_at(Instant::now())
    }
    fn preview_at<'a>(&self, r: &'a Row, now: Instant) -> Option<&'a str> {
        (self.reveal_until.is_some_and(|until| now < until)
            && self.state() == SessionState::Active
            && now < r.expires_at)
            .then_some(r.preview.as_deref())
            .flatten()
    }
    pub(super) fn preview<'a>(&self, r: &'a Row) -> Option<&'a str> {
        self.preview_at(r, Instant::now())
    }
    pub(super) fn has_raw_preview(&self) -> bool {
        self.rows.iter().any(|r| r.preview.is_some())
    }
    pub(super) fn frame(&self, w: i32, now: Instant, include_preview: bool) -> ClipboardFrame {
        let state = self.state();
        let reveal =
            self.reveal_until.is_some_and(|until| now < until) && state == SessionState::Active;
        let rows: Vec<_> = self
            .rows_at(now)
            .map(|r| {
                let preview = self.preview_at(r, now);
                FrameRow {
                    id: r.id,
                    kind: r.kind,
                    pinned: r.pinned,
                    expires_at: r.expires_at,
                    copy_eligible: preview.is_some() && self.pending_copy.is_none(),
                    preview: if include_preview {
                        preview.map(str::to_owned)
                    } else {
                        None
                    },
                }
            })
            .collect();
        let buttons = self.buttons_for(w, state, reveal, &rows);
        ClipboardFrame {
            state,
            status: self.status(),
            notice: self.notice(),
            count: self.count(),
            matched: self.matched(),
            has_query: self.has_query(),
            feedback: self.toast().map(|t| t.stamp.kind),
            rows,
            buttons,
            offset: self.offset,
            reveal,
            filter: self.filter,
        }
    }
    fn hide(&mut self) -> bool {
        let changed = self.reveal_until.take().is_some();
        for row in &mut self.rows {
            row.preview = None;
        }
        if changed {
            self.dirty = true;
            self.pending = None;
        }
        changed
    }
    pub(super) fn enter_page(&mut self) {
        self.dirty = true;
        self.pending = None;
    }
    pub(super) fn hide_for_modal(&mut self) {
        self.hide();
        self.discard_feedback();
    }
    pub(super) fn no_source(&mut self) {
        self.notice = "Открой нужное приложение и повтори";
    }
    pub(super) fn leave_page(&mut self) {
        self.hide();
        self.discard_feedback();
        self.rows.clear();
        self.matched = 0;
        self.query.clear();
        self.filter = None;
        self.offset = 0;
        self.dirty = true;
        self.pending = None;
    }
    fn reset(&mut self) {
        self.rows.clear();
        self.query.clear();
        self.filter = None;
        self.offset = 0;
        self.count = 0;
        self.matched = 0;
        self.reveal_until = None;
        self.discard_feedback();
        self.pending = None;
        self.pending_copy = None;
        self.dirty = false;
    }
    pub(super) fn register_consent(&mut self, w: Raw) -> bool {
        if self.state() != SessionState::Off || self.registered || w.is_null() {
            return false;
        }
        self.registered = super::session_notice::acquire(w);
        if !self.registered {
            self.notice = "Не удалось включить защиту блокировки Windows";
        }
        self.registered
    }
    pub(super) fn cancel_consent(&mut self, w: Raw) {
        if self.registered && self.state() == SessionState::Off {
            super::session_notice::release(w);
            self.registered = false;
        }
    }
    pub(super) fn activate(
        &mut self,
        w: Raw,
        choice: AppCandidate,
        yes: bool,
        mode: ToastMode,
    ) -> bool {
        if !yes || !self.registered || self.state() != SessionState::Off {
            self.cancel_consent(w);
            return false;
        }
        self.reset();
        let ok = self
            .session
            .opt_in_with_toast(true, &[choice], &[], 20, TTL, mode);
        if !ok {
            self.cancel_consent(w);
            self.notice = "Не удалось подтвердить источник или запустить сеанс";
            return false;
        }
        self.notice = match mode {
            ToastMode::Generic => "Только подтверждённый путь · 20 записей, 10 мин",
            ToastMode::Text => "Текст в пилюле · до 4 с · подтверждённый путь",
            ToastMode::Images => "Текст и миниатюры · до 4 с · изображения без истории",
        };
        self.dirty = true;
        true
    }
    pub(super) fn revoke(&mut self, w: Raw) {
        if !self.registered && !self.needs_tick() {
            return;
        }
        let pending = self.pending_copy.is_some();
        self.reset();
        self.session.revoke();
        if self.registered {
            super::session_notice::release(w);
            self.registered = false;
        }
        self.notice = if pending {
            "История очищена · буфер мог измениться до остановки"
        } else {
            "История очищена · для включения нужно новое согласие"
        };
    }
    pub(super) fn on_sequence(&mut self, msg: u32) -> bool {
        // WndProc passes sequence metadata only; broker owns worker I/O.
        self.session.on_message(msg);
        // Even a rejected/busy newer clipboard sequence invalidates the old
        // toast. No stale payload can be shown as if it were the new copy.
        if self.feedback.is_some() && self.toast().is_none() {
            self.discard_feedback();
            true
        } else {
            false
        }
    }
    pub(super) fn tick(&mut self, w: Raw, visible: bool) -> bool {
        let before = self.state();
        let mut changed = false;
        if let Some(note) = self.session.copy_notice()
            && self.pending_copy == Some(note.request)
        {
            self.pending_copy = None;
            self.notice = match note.outcome {
                CopyOutcome::Copied => "Скопировано · без повторного добавления в историю",
                CopyOutcome::NotCopied => "Не скопировано · повторять автоматически нельзя",
                CopyOutcome::Cleared => "Ошибка копирования · предыдущий буфер очищен",
                CopyOutcome::Unconfirmed => "Результат не подтверждён · буфер мог измениться",
            };
            changed = true;
        }
        self.session.reap();
        if self.state() == SessionState::Starting {
            self.session.attach_ready(w);
        }
        changed |= self.state() != before;
        if !matches!(self.state(), SessionState::Active | SessionState::Starting) {
            changed |= !self.rows.is_empty() || self.count != 0 || self.feedback.is_some();
            if self.pending_copy.is_some() {
                self.notice = "Результат копирования не подтверждён · буфер мог измениться";
            }
            self.reset();
            if self.registered {
                super::session_notice::release(w);
                self.registered = false;
            }
            return changed;
        }
        if self.state() != SessionState::Active {
            return changed;
        }
        let now = Instant::now();
        if self.feedback.is_some() && self.toast().is_none() {
            self.discard_feedback();
            changed = true;
        }
        if !visible || self.reveal_until.is_some_and(|until| now >= until) {
            changed |= self.hide();
        }
        let old = self.rows.len();
        self.rows.retain(|r| now < r.expires_at);
        changed |= old != self.rows.len();
        if old != self.rows.len() {
            self.dirty = true;
        }
        if let Some(event) = self.session.event() {
            match event {
                Event::Changed { count, toast, .. } => {
                    changed |= self.count != count;
                    self.count = count;
                    self.dirty = true;
                    if let Some(toast) = toast
                        && !toast.expires(now)
                        && self.session.feedback_current(toast.stamp.sequence)
                    {
                        self.feedback = Some(toast);
                        changed = true;
                    }
                }
                Event::Snapshot {
                    request,
                    mut rows,
                    total,
                    ..
                } if self.pending.is_some_and(|(id, _)| id == request) => {
                    if !visible || !self.reveal_until.is_some_and(|until| now < until) {
                        for row in &mut rows {
                            row.preview = None;
                        }
                    }
                    self.rows = rows;
                    self.matched = total;
                    if self.offset >= self.rows.len() {
                        self.offset = 0;
                    }
                    self.pending = None;
                    changed = true;
                }
                _ => {}
            }
        }
        if self
            .pending
            .is_some_and(|(_, at)| now.duration_since(at) >= Duration::from_secs(1))
        {
            self.pending = None;
            self.dirty = true;
        }
        if visible && self.pending.is_none() && self.dirty {
            let Some(request) = self.request.checked_add(1) else {
                self.revoke(w);
                return true;
            };
            self.request = request;
            let reveal = self.reveal_until.is_some_and(|until| now < until);
            if self
                .session
                .query(request, &self.query, self.filter, reveal)
            {
                self.pending = Some((request, now));
                self.dirty = false;
            }
        }
        changed
    }
    #[cfg(nexora_clipboard_hosted_qa)]
    pub(super) fn qa_expire_top(&mut self) -> u64 {
        let r = &mut self.rows[self.offset];
        r.expires_at = Instant::now();
        r.id
    }
    #[cfg(nexora_clipboard_hosted_qa)]
    pub(super) fn qa_refresh(&mut self) {
        self.refresh();
    }
    fn refresh(&mut self) {
        self.dirty = true;
        self.pending = None;
    }
    pub(super) fn apply_search(&mut self, query: String) {
        if self.state() != SessionState::Active || query.len() > 256 {
            return;
        }
        self.hide();
        self.query = query;
        self.offset = 0;
        self.rows.clear();
        self.refresh();
    }
    pub(super) fn action(&mut self, w: Raw, a: Action) {
        if a == Action::Stop {
            self.revoke(w);
            return;
        }
        if self.state() != SessionState::Active {
            return;
        }
        match a {
            Action::Reveal => {
                self.reveal_until = Some(Instant::now() + REVEAL);
                self.refresh();
            }
            Action::Hide => {
                self.hide();
            }
            Action::ToggleFilter => {
                self.hide();
                self.filter = match self.filter {
                    None => Some(Kind::Text),
                    Some(Kind::Text) => Some(Kind::Link),
                    Some(Kind::Link) => None,
                };
                self.offset = 0;
                self.rows.clear();
                self.refresh();
            }
            Action::ResetSearch => self.apply_search(String::new()),
            Action::Scroll(delta) => {
                self.offset = if delta < 0 {
                    self.offset.saturating_sub(PAGE_ROWS)
                } else {
                    (self.offset + PAGE_ROWS)
                        .min(self.rows.len().saturating_sub(1) / PAGE_ROWS * PAGE_ROWS)
                };
            }
            Action::Pin(id, on) if self.rows().any(|r| r.id == id && r.pinned != on) => {
                if self.session.pin(id, on) {
                    self.refresh();
                } else {
                    self.notice = "Сеанс занят · повтори действие";
                }
            }
            Action::Delete(id) if self.rows().any(|r| r.id == id) => {
                if self.session.delete(id) {
                    self.rows.retain(|r| r.id != id);
                    self.refresh();
                } else {
                    self.notice = "Сеанс занят · повтори действие";
                }
            }
            Action::Copy(id) if self.rows().any(|r| r.id == id && self.can_copy(r)) => {
                let Some(request) = self.request.checked_add(1) else {
                    self.revoke(w);
                    return;
                };
                self.request = request;
                if self.session.copy(request, id) {
                    self.pending_copy = Some(request);
                    self.notice = "Копирование…";
                } else {
                    self.notice = "Сеанс занят · копирование не начато";
                }
            }
            _ => {}
        }
    }
    pub(super) fn buttons(&self, w: i32) -> Vec<Button> {
        self.frame(w, Instant::now(), false).buttons
    }
    fn buttons_for(
        &self,
        w: i32,
        state: SessionState,
        reveal: bool,
        rows: &[FrameRow],
    ) -> Vec<Button> {
        let mut result = Vec::new();
        let mut add = |area: Rect, action: Action, text: &str, primary: bool| {
            result.push(Button {
                area,
                target: Target::Clipboard(action),
                text: text.into(),
                icon: None,
                primary,
            })
        };
        let r = scene::rect;
        if state == SessionState::Off {
            let span = (w - 48) / 3;
            add(
                r(18, 174, 18 + span, 211),
                Action::Enable,
                if w < 550 {
                    "История"
                } else {
                    "Без превью"
                },
                true,
            );
            add(
                r(24 + span, 174, 24 + span * 2, 211),
                Action::EnableText,
                if w < 550 {
                    "Текст"
                } else {
                    "Текст в пилюле"
                },
                false,
            );
            add(
                r(30 + span * 2, 174, w - 18, 211),
                Action::EnableImages,
                if w < 550 {
                    "Текст + фото"
                } else {
                    "Текст + миниатюры"
                },
                false,
            );
        }
        if state == SessionState::Starting || state == SessionState::Active {
            add(
                r(w - 176, 109, w - 18, 142),
                Action::Stop,
                "Стоп и очистка",
                false,
            );
        }
        if state == SessionState::Active {
            let span = (w - 48) / 3;
            add(r(18, 154, 18 + span, 187), Action::Search, "Поиск", false);
            add(
                r(24 + span, 154, 24 + 2 * span, 187),
                Action::ToggleFilter,
                match self.filter {
                    None => "Все",
                    Some(Kind::Text) => "Текст",
                    Some(Kind::Link) => "Ссылки",
                },
                false,
            );
            add(
                r(30 + 2 * span, 154, w - 18, 187),
                if reveal { Action::Hide } else { Action::Reveal },
                if reveal {
                    "Скрыть"
                } else if w < 550 {
                    "Показать"
                } else {
                    "Показать текст"
                },
                true,
            );
            if !self.query.is_empty() {
                add(
                    r(18, 193, 130, 222),
                    Action::ResetSearch,
                    "Сброс поиска",
                    false,
                );
            }
            for (i, row) in rows.iter().enumerate() {
                let y = 238 + i as i32 * 51;
                if row.copy_eligible {
                    if w < 550 {
                        add(
                            r(w - 219, y + 7, w - 164, y + 38),
                            Action::Copy(row.id),
                            "Всё",
                            true,
                        );
                    } else {
                        add(
                            r(w - 314, y + 7, w - 216, y + 38),
                            Action::Copy(row.id),
                            "Весь текст",
                            true,
                        );
                    }
                }
                if w < 550 {
                    add(
                        r(w - 158, y + 7, w - 86, y + 38),
                        Action::Pin(row.id, !row.pinned),
                        if row.pinned {
                            "Снять"
                        } else {
                            "Фикс."
                        },
                        false,
                    );
                    add(
                        r(w - 80, y + 7, w - 18, y + 38),
                        Action::Delete(row.id),
                        "Удал.",
                        false,
                    );
                } else {
                    add(
                        r(w - 210, y + 7, w - 113, y + 38),
                        Action::Pin(row.id, !row.pinned),
                        if row.pinned {
                            "Снять"
                        } else {
                            "Закрепить"
                        },
                        false,
                    );
                    add(
                        r(w - 107, y + 7, w - 18, y + 38),
                        Action::Delete(row.id),
                        "Удалить",
                        false,
                    );
                }
            }
            if self.offset > 0 {
                add(r(18, 447, 110, 477), Action::Scroll(-1), "Назад", false);
            }
            if self.offset + PAGE_ROWS < self.rows.len() {
                add(
                    r(w - 110, 447, w - 18, 477),
                    Action::Scroll(1),
                    "Далее",
                    false,
                );
            }
        }
        result
    }
}
pub(super) fn foreground_candidate(owner: Raw) -> Option<AppCandidate> {
    let foreground = unsafe { GetForegroundWindow() };
    if foreground.is_null() || foreground == owner {
        return None;
    }
    AppCandidate::observe(foreground)
}
pub(super) fn consent(owner: Raw, app: &AppCandidate, mode: ToastMode) -> bool {
    let mut prompt = format!(
        "Собирать только новые текстовые записи из всех экземпляров приложения по этому точному пути до ручной остановки?\n\n{}\n\nДо 20 записей в памяти на 10 минут. Системные и неизвестные форматы отклоняются, но распознавание секретов и проверка издателя не гарантированы. Другие пути исключены. При блокировке, паузе и закрытии история удаляется.\n\nНикаких файлов истории, синхронизации или открытия ссылок.",
        app.path()
    );
    match mode{
        ToastMode::Generic=>prompt.push_str("\n\nВ пилюле только факт копирования, без содержимого."),
        ToastMode::Text=>prompt.push_str("\n\nПоказывать короткий текст каждого принятого копирования в пилюле до 4 секунд? Его могут увидеть рядом или при записи экрана. NEXORA не экспортирует его через WM_PRINT; это не блокировка записи экрана."),
        ToastMode::Images=>prompt.push_str("\n\nПоказывать короткий текст И миниатюру изображения в пилюле до 4 секунд? Их могут увидеть рядом или при записи экрана. Только тот же разрешённый путь, известные форматы; изображения не добавляются в историю и не сохраняются. Неподдерживаемые изображения — только подпись."),
    }
    let title = wide("NEXORA · Разрешение на историю буфера");
    (unsafe {
        MessageBoxW(
            owner,
            wide(&prompt).as_ptr(),
            title.as_ptr(),
            0x4 | 0x100 | 0x20,
        )
    }) == 6
}
// A separate native modal edit, entered only on explicit Search. It does not
// read the clipboard itself, persist the query, or send it to any other app.
pub(super) fn search(owner: Raw) -> Option<String> {
    let template = search_template();
    let mut answer: Option<String> = None;
    let result = unsafe {
        DialogBoxIndirectParamW(
            GetModuleHandleW(null_mut()),
            template.as_ptr(),
            owner,
            Some(search_proc),
            (&mut answer as *mut Option<String>) as isize,
        )
    };
    if result == 1 { answer } else { None }
}
fn search_template() -> Vec<u32> {
    fn d(v: &mut Vec<u16>, x: u32) {
        v.extend([x as u16, (x >> 16) as u16]);
    }
    fn z(v: &mut Vec<u16>, x: &str) {
        v.extend(wide(x));
    }
    fn item(v: &mut Vec<u16>, style: u32, geometry: [u16; 4], id: u16, class: u16, title: &str) {
        if !v.len().is_multiple_of(2) {
            v.push(0);
        }
        d(v, style);
        d(v, 0);
        v.extend(geometry);
        v.extend([id, 0xffff, class]);
        z(v, title);
        v.push(0);
    }
    let mut v = Vec::new();
    d(&mut v, 0x80c808c0);
    d(&mut v, 0);
    v.extend([4, 0, 0, 220, 75, 0, 0]);
    z(&mut v, "NEXORA · Поиск");
    v.push(9);
    z(&mut v, "Segoe UI");
    item(
        &mut v,
        0x50000000,
        [8, 7, 204, 12],
        0xffff,
        0x82,
        "Что найти в истории?",
    );
    item(&mut v, 0x50810080, [8, 22, 204, 14], 100, 0x81, "");
    item(&mut v, 0x50010001, [88, 49, 58, 16], 1, 0x80, "Найти");
    item(&mut v, 0x50010000, [154, 49, 58, 16], 2, 0x80, "Отмена");
    if !v.len().is_multiple_of(2) {
        v.push(0);
    }
    v.as_chunks::<2>()
        .0
        .iter()
        .map(|x| u32::from(x[0]) | (u32::from(x[1]) << 16))
        .collect()
}
unsafe extern "system" fn search_proc(w: Raw, msg: u32, a: usize, b: isize) -> isize {
    match msg {
        0x110 => {
            unsafe {
                SetWindowLongPtrW(w, 16, b);
                SendMessageW(GetDlgItem(w, 100), 0xc5, 256, 0);
            }
            1
        }
        0x111 => match a & 0xffff {
            1 => {
                let mut text = [0u16; 257];
                let n = unsafe { GetDlgItemTextW(w, 100, text.as_mut_ptr(), 257) } as usize;
                if let Ok(query) = String::from_utf16(&text[..n.min(256)])
                    && query.len() <= 256
                {
                    let result = unsafe { GetWindowLongPtrW(w, 16) } as *mut Option<String>;
                    if !result.is_null() {
                        unsafe {
                            *result = Some(query);
                            EndDialog(w, 1);
                        }
                        return 1;
                    }
                }
                1
            }
            2 => {
                unsafe {
                    EndDialog(w, 0);
                }
                1
            }
            _ => 0,
        },
        0x10 => {
            unsafe {
                EndDialog(w, 0);
            }
            1
        }
        _ => 0,
    }
}
/// No pixel cache or automatic preview on leaving the page; actual rendering
/// is in the existing glass scene so styling, controls and click geometry agree.
pub(super) fn is_visible(d: &Data) -> bool {
    d.page.get() == Page::Clipboard
        && d.pinned.get()
        && !d.suppressed.get()
        && !d.region_failed.get()
        && !d.passthrough.get()
}

/// Hosted-only owned surface capture. No screen DC or personal desktop.
#[cfg(nexora_clipboard_hosted_qa)]
pub(super) fn capture_owned(island: &super::Island, dir: &std::path::Path, name: &str) {
    owned_fixture_frame(island, Some((dir, name)));
}
#[cfg(nexora_clipboard_hosted_qa)]
pub(super) fn assert_private_print_denied(island: &super::Island) {
    owned_fixture_frame(island, None);
}
#[cfg(nexora_clipboard_hosted_qa)]
fn owned_fixture_frame(island: &super::Island, destination: Option<(&std::path::Path, &str)>) {
    use std::io::Write;
    #[link(name = "gdi32")]
    unsafe extern "system" {
        fn CreateCompatibleDC(dc: Raw) -> Raw;
        fn CreateDIBSection(
            dc: Raw,
            header: *const u8,
            usage: u32,
            bits: *mut Raw,
            section: Raw,
            offset: u32,
        ) -> Raw;
        fn SelectObject(dc: Raw, object: Raw) -> Raw;
        fn DeleteDC(dc: Raw) -> i32;
        fn GdiFlush() -> i32;
    }
    let w = island.data.window.get();
    let mut r = Rect::default();
    let mut pid = 0;
    assert!(island.live());
    assert_ne!(
        unsafe { super::super::GetWindowThreadProcessId(w, &mut pid) },
        0
    );
    assert_eq!(pid, std::process::id());
    assert_ne!(unsafe { super::GetClientRect(w, &mut r) }, 0);
    assert!((48..=1200).contains(&r.r) && (15..=1000).contains(&r.b));
    let bytes = (4 * r.r * r.b) as usize;
    #[repr(C, align(4))]
    struct Header([u8; 40]);
    let mut header = Header([0; 40]);
    let info = &mut header.0;
    info[0..4].copy_from_slice(&40u32.to_le_bytes());
    info[4..8].copy_from_slice(&r.r.to_le_bytes());
    info[8..12].copy_from_slice(&(-r.b).to_le_bytes());
    info[12..14].copy_from_slice(&1u16.to_le_bytes());
    info[14..16].copy_from_slice(&32u16.to_le_bytes());
    info[20..24].copy_from_slice(&(bytes as u32).to_le_bytes());
    let mut bits = null_mut();
    let dc = unsafe { CreateCompatibleDC(null_mut()) };
    assert!(!dc.is_null());
    let bmp = unsafe { CreateDIBSection(dc, info.as_ptr(), 0, &mut bits, null_mut(), 0) };
    assert!(!bmp.is_null() && !bits.is_null());
    let old = unsafe { SelectObject(dc, bmp) };
    assert!(!old.is_null() && old as isize != -1);
    let private =
        island.data.page.get() == Page::Clipboard || island.data.has_clipboard_toast_payload();
    assert!(destination.is_some() || private);
    if private {
        // This exact private build owns the synthetic copy producer and HWND.
        // Both public routes must leave every sentinel byte intact, even during
        // the explicit synthetic reveal. Neither negative check writes an image.
        for (message, flags) in [(0x317, 4), (0x317, 0x32), (0x318, 4)] {
            unsafe {
                GdiFlush();
                std::ptr::write_bytes(bits.cast::<u8>(), 0xa5, bytes);
                SendMessageW(w, message, dc as usize, flags);
                GdiFlush();
            }
            assert!(
                unsafe { std::slice::from_raw_parts(bits.cast::<u8>(), bytes) }
                    .iter()
                    .all(|p| *p == 0xa5),
                "Clipboard print must leave caller DC unchanged"
            );
        }
        unsafe {
            std::ptr::write_bytes(bits.cast::<u8>(), 0, bytes);
        }
        // In the suppressed-payload regression only test the public DC; never
        // render or export the private synthetic source for this check.
        if destination.is_some() {
            super::paint::render_synthetic_clipboard(dc, w, &island.data);
        }
    } else {
        unsafe {
            SendMessageW(w, 0x318, dc as usize, 4);
        }
    }
    let Some((dir, name)) = destination else {
        unsafe {
            SelectObject(dc, old);
            super::DeleteObject(bmp);
            DeleteDC(dc);
        }
        return;
    };
    unsafe {
        GdiFlush();
    }
    let pixels = unsafe { std::slice::from_raw_parts(bits.cast::<u8>(), bytes) }.to_vec();
    unsafe {
        SelectObject(dc, old);
        super::DeleteObject(bmp);
        DeleteDC(dc);
    }
    assert!(
        pixels
            .as_chunks::<4>()
            .0
            .iter()
            .any(|p| p[..3] != pixels[..3])
    );
    let mut file = std::fs::OpenOptions::new()
        .create_new(true)
        .write(true)
        .open(dir.join(name))
        .unwrap();
    file.write_all(b"BM").unwrap();
    file.write_all(&((54 + bytes) as u32).to_le_bytes())
        .unwrap();
    file.write_all(&[0; 4]).unwrap();
    file.write_all(&54u32.to_le_bytes()).unwrap();
    file.write_all(info).unwrap();
    file.write_all(&pixels).unwrap();
}

/// Inspect only the already exported known own-window synthetic bitmap.
/// Title/second-line ink must actually exist in the bounded activity lane;
/// image marker hues must be in its 24-DIP miniature, not elsewhere on screen.
#[cfg(nexora_clipboard_hosted_qa)]
pub(super) fn verify_toast_pixels(d: &Data, path: &std::path::Path, expect_image: bool) -> Vec<u8> {
    let bmp = std::fs::read(path).unwrap();
    assert!(bmp.len() >= 54 && &bmp[..2] == b"BM");
    let w = i32::from_le_bytes(bmp[18..22].try_into().unwrap());
    let h = -i32::from_le_bytes(bmp[22..26].try_into().unwrap());
    assert!(w > 0 && h > 0 && bmp.len() == 54 + 4 * w as usize * h as usize);
    let a = d.compact_layout(d.logical(w)).activity.unwrap();
    assert!(a.r - a.l >= 120 && a.r - a.l <= 200);
    let pixel = |x: i32, y: i32| {
        assert!(x >= 0 && x < w && y >= 0 && y < h);
        let i = 54 + 4 * (y * w + x) as usize;
        [bmp[i + 2], bmp[i + 1], bmp[i]]
    };
    let ink = |p: [u8; 3]| p.iter().map(|v| u32::from(*v)).sum::<u32>() > 360;
    let left = d.dip(a.l + 34);
    let right = d.dip(a.r - 7);
    let mut title_ink = 0;
    for y in d.dip(a.t + 1)..d.dip(a.t + 15) {
        for x in left..right {
            if ink(pixel(x, y)) {
                title_ink += 1;
            }
        }
    }
    assert!(title_ink >= 8, "actual synthetic toast title ink absent");
    let mut second = Vec::new();
    let mut second_ink = 0;
    for y in d.dip(a.t + 16)..d.dip(a.b - 1) {
        for x in left..right {
            let p = pixel(x, y);
            if ink(p) {
                second_ink += 1
            };
            second.extend(p);
        }
    }
    assert!(second_ink >= 8, "actual synthetic toast detail ink absent");
    let mut green = 0;
    let mut pink = 0;
    let top = d.dip((a.t + a.b) / 2 - 12);
    let x = d.dip(a.l + 6);
    let side = d.dip(24);
    for y in top..top + side {
        for x in x..x + side {
            let [r, g, b] = pixel(x, y);
            if g > 150 && r < 150 && b < 150 {
                green += 1;
            }
            if r > 180 && b > 150 && g < 150 {
                pink += 1;
            }
        }
    }
    if expect_image {
        assert!(
            green >= 8 && pink >= 8,
            "actual owned miniature marker pixels absent"
        );
    } else {
        assert!(
            green < 8 && pink < 8,
            "unexpected image marker pixels in label/icon fallback"
        );
    }
    second
}

/// Hosted-only exact own-thread modal driver. No arbitrary window, user
/// desktop, or clipboard read; actual native button/edit messages only.
#[cfg(nexora_clipboard_hosted_qa)]
pub(super) fn modal_fixture(
    title: &'static str,
    button: u16,
    search: Option<&'static str>,
) -> std::thread::JoinHandle<bool> {
    #[link(name = "kernel32")]
    unsafe extern "system" {
        fn GetCurrentThreadId() -> u32;
    }
    #[link(name = "user32")]
    unsafe extern "system" {
        fn EnumThreadWindows(
            thread: u32,
            callback: Option<unsafe extern "system" fn(Raw, isize) -> i32>,
            param: isize,
        ) -> i32;
        fn GetWindowTextW(w: Raw, text: *mut u16, max: i32) -> i32;
        fn GetClassNameW(w: Raw, text: *mut u16, max: i32) -> i32;
        fn GetWindowThreadProcessId(w: Raw, pid: *mut u32) -> u32;
        fn PostMessageW(w: Raw, msg: u32, a: usize, b: isize) -> i32;
        fn SendMessageTimeoutW(
            w: Raw,
            msg: u32,
            a: usize,
            b: isize,
            flags: u32,
            ms: u32,
            result: *mut usize,
        ) -> isize;
    }
    struct Pick {
        title: &'static str,
        thread: u32,
        found: Raw,
    }
    unsafe extern "system" fn choose(w: Raw, data: isize) -> i32 {
        let pick = unsafe { &mut *(data as *mut Pick) };
        let mut pid = 0;
        let thread = unsafe { GetWindowThreadProcessId(w, &mut pid) };
        if thread != pick.thread || pid != std::process::id() {
            return 1;
        }
        let mut class = [0u16; 64];
        let n = unsafe { GetClassNameW(w, class.as_mut_ptr(), 64) };
        if n <= 0 || String::from_utf16_lossy(&class[..n as usize]) != "#32770" {
            return 1;
        }
        let mut text = [0u16; 256];
        let n = unsafe { GetWindowTextW(w, text.as_mut_ptr(), 256) };
        if n > 0 && String::from_utf16_lossy(&text[..n as usize]) == pick.title {
            pick.found = w;
            0
        } else {
            1
        }
    }
    let thread = unsafe { GetCurrentThreadId() };
    std::thread::spawn(move || {
        let end = Instant::now() + Duration::from_secs(4);
        let mut pick = Pick {
            title,
            thread,
            found: null_mut(),
        };
        loop {
            unsafe {
                EnumThreadWindows(thread, Some(choose), (&mut pick as *mut Pick) as isize);
            }
            if !pick.found.is_null() {
                let dialog = pick.found;
                let mut pid = 0;
                if unsafe { GetWindowThreadProcessId(dialog, &mut pid) } != thread
                    || pid != std::process::id()
                {
                    return false;
                }
                let control = unsafe { GetDlgItem(dialog, i32::from(button)) };
                if control.is_null() {
                    unsafe {
                        PostMessageW(dialog, 0x10, 0, 0);
                    }
                    return false;
                }
                if let Some(text) = search {
                    let edit = unsafe { GetDlgItem(dialog, 100) };
                    if edit.is_null() {
                        unsafe {
                            PostMessageW(dialog, 0x10, 0, 0);
                        }
                        return false;
                    }
                    let value = wide(text);
                    let mut accepted = 0;
                    if unsafe {
                        SendMessageTimeoutW(
                            edit,
                            0x0c,
                            0,
                            value.as_ptr() as isize,
                            3,
                            1000,
                            &mut accepted,
                        )
                    } == 0
                        || accepted == 0
                    {
                        unsafe {
                            PostMessageW(dialog, 0x10, 0, 0);
                        }
                        return false;
                    }
                }
                return unsafe {
                    PostMessageW(dialog, 0x111, usize::from(button), control as isize)
                } != 0;
            }
            if Instant::now() >= end {
                return false;
            }
            std::thread::sleep(Duration::from_millis(10));
        }
    })
}

#[cfg(test)]
#[test]
fn immutable_painted_actions_reject_expiry_remap_and_other_revisions() {
    let now = Instant::now();
    let row = |id| RowStamp {
        id,
        kind: Kind::Text,
        pinned: false,
        expires_at: now + TTL,
        copy_eligible: true,
    };
    for action in [Action::Copy(1), Action::Pin(1, true), Action::Delete(1)] {
        let mapped = match action {
            Action::Copy(_) => Action::Copy(2),
            Action::Pin(_, b) => Action::Pin(2, b),
            Action::Delete(_) => Action::Delete(2),
            _ => unreachable!(),
        };
        let stamp = FrameStamp {
            width: 620,
            height: 500,
            state: SessionState::Active,
            offset: 0,
            reveal: true,
            query: false,
            filter: None,
            count: 2,
            matched: 2,
            rows: vec![row(1), row(2)],
            actions: vec![ActionHit {
                action,
                rect: [300, 245, 400, 276],
            }],
        };
        let painted = PaintedFrame {
            revision: 5,
            stamp: stamp.clone(),
        };
        assert!(painted.current(5, &stamp));
        assert!(!painted.current(6, &stamp));
        let mut fresh = stamp.clone();
        fresh.rows.remove(0);
        fresh.actions[0].action = mapped;
        assert!(!painted.current(5, &fresh));
        let mut fresh = stamp.clone();
        fresh.reveal = false;
        assert!(!painted.current(5, &fresh));
        let mut fresh = stamp.clone();
        fresh.filter = Some(Kind::Link);
        assert!(!painted.current(5, &fresh));
        let mut fresh = stamp.clone();
        fresh.query = true;
        assert!(!painted.current(5, &fresh));
    }
}
