//! Opt-in, memory-only clipboard model. No clipboard APIs, filesystem, network,
//! logging, persistence, or implicit copy/open/forward action.
#![allow(dead_code)] // integration is separately gated
use std::collections::VecDeque;
use std::time::{Duration, Instant};

pub(crate) const MAX_UTF16: usize = 4096;
const MAX_TEXT_BYTES: usize = MAX_UTF16 * 3;
const MAX_ROWS: usize = 50;
const MAX_TTL: Duration = Duration::from_secs(60 * 60);
const MAX_APPS: usize = 32;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum Kind { Text, Link }
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum Reject { Disabled, Source, Private, Unsupported, Size, Sensitive, Full }
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum Capture { Added(u64), Duplicate(u64), Rejected(Reject) }

/// OS attribution is a conservative signal, not authentication of the data.
pub(crate) struct Source<'a> {
    pub(crate) executable: &'a str,
    pub(crate) owner_foreground_match: bool,
}
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum Formats { Plain, Confidential, Unsupported }

/// No Debug/Serialize/Clone on text-bearing records. Views borrow, never copy,
/// and the history does not expose records when capture is paused.
pub(crate) struct Entry {
    id: u64,
    text: String,
    app: String,
    kind: Kind,
    at: Instant,
    pinned: bool,
}
impl Entry {
    pub(crate) fn id(&self) -> u64 { self.id }
    pub(crate) fn text(&self) -> &str { &self.text }
    pub(crate) fn kind(&self) -> Kind { self.kind }
    pub(crate) fn copied_at(&self) -> Instant { self.at }
    pub(crate) fn pinned(&self) -> bool { self.pinned }
}
/// At most 50 rows, 4096 UTF-16 units each; pinned records still expire.
/// Uses monotonic time; expired records are inaccessible at every API boundary.
/// Caller must schedule a single next-expiry wake while nonempty, and clear
/// on lock/suspend/suppression/window close, not retain indefinitely while idle.
pub(crate) struct History {
    enabled: bool,
    paused: bool,
    allowed: Vec<String>,
    excluded: Vec<String>,
    ttl: Duration,
    limit: usize,
    next_id: u64,
    epoch: u64,
    rows: VecDeque<Entry>,
}
impl Default for History {
    fn default() -> Self {
        Self { enabled: false, paused: false, allowed: vec![], excluded: vec![],
            ttl: Duration::from_secs(15 * 60), limit: 20, next_id: 1, epoch: 1, rows: VecDeque::new() }
    }
}
// Ordinal full-path comparison: conservative ASCII case-fold only. Never basename,
// prefix, wildcard or path canonicalization supplied by an untrusted caller.
fn full_executable(path: &str) -> bool {
    let b = path.as_bytes();
    (7..=1024).contains(&b.len()) && b[0].is_ascii_alphabetic()
        && b[1] == b':' && b[2] == b'\\'
        && path.is_ascii() && !path.contains(['/', '*', '?', '\0', '"'])
        && !path.chars().any(char::is_control)
        && path.get(3..).is_some_and(|p| p.split('\\').all(|c| !c.is_empty()
            && !matches!(c, "." | "..") && !c.contains(':') && !c.ends_with(['.', ' '])))
        && path.to_ascii_lowercase().ends_with(".exe")
}
fn equal_app(a:&str,b:&str)->bool { a.eq_ignore_ascii_case(b) }

/// Borrowed immutable live policy; cannot survive a mutating revoke/pause on
/// the same History in trusted parent code. No serialization or external input
/// path creates this permit; call only after an explicit UI opt-in.
pub(crate) struct LaunchPermit<'a> { history: &'a History }
impl LaunchPermit<'_> {
    pub(crate) fn epoch(&self)->u64{self.history.epoch()}
    pub(crate) fn allow(&self)->&[String]{&self.history.allowed}
    pub(crate) fn exclude(&self)->&[String]{&self.history.excluded}
    pub(crate) fn limit(&self)->usize{self.history.limit}
    pub(crate) fn ttl(&self)->Duration{self.history.ttl}
}
impl History {
    pub(crate) fn launch_permit(&self)->Option<LaunchPermit<'_>>{
        (self.active()&&!self.allowed.is_empty()).then_some(LaunchPermit{history:self})
    }

    /// Explicit UI action with exact executable allow-list. Configuration changes
    /// discard all history (including pins), preventing old policy bypass.
    pub(crate) fn opt_in(&mut self, allowed: Vec<String>, excluded: Vec<String>,
                         limit: usize, ttl: Duration) -> bool {
        if allowed.is_empty() || allowed.len() > MAX_APPS || excluded.len() > MAX_APPS
            || !allowed.iter().chain(&excluded).all(|p| full_executable(p))
            || !(1..=MAX_ROWS).contains(&limit)
            || ttl < Duration::from_secs(30) || ttl > MAX_TTL {
            self.disable();
            return false;
        }
        self.clear();
        if self.epoch == u64::MAX { self.disable(); return false; }
        self.allowed = allowed; self.excluded = excluded; self.limit = limit; self.ttl = ttl;
        self.enabled = true; self.paused = false;
        true
    }
    pub(crate) fn disable(&mut self) {
        self.clear(); self.enabled=false; self.paused=false;
        self.allowed.clear(); self.excluded.clear();
    }
    /// Pause includes a privacy reset; resume never backfills missed content.
    pub(crate) fn pause(&mut self, value: bool) {
        self.clear(); self.paused = value;
    }
    pub(crate) fn active(&self) -> bool { self.enabled && !self.paused && self.epoch != u64::MAX }
    pub(crate) fn epoch(&self) -> u64 { self.epoch }
    pub(crate) fn accepts_source(&self, s: &Source<'_>) -> bool {
        self.active() && s.owner_foreground_match && full_executable(s.executable)
            && self.allowed.iter().any(|p| equal_app(p,s.executable))
            && !self.excluded.iter().any(|p| equal_app(p,s.executable))
    }
    pub(crate) fn prune(&mut self, now: Instant) {
        self.rows.retain(|v| now.checked_duration_since(v.at).is_some_and(|age| age < self.ttl));
    }
    pub(crate) fn next_expiry(&mut self, now: Instant) -> Option<Instant> {
        self.prune(now); self.rows.iter().filter_map(|v|v.at.checked_add(self.ttl)).min()
    }
    pub(crate) fn clear(&mut self) { self.rows.clear(); self.epoch = self.epoch.saturating_add(1); }
    pub(crate) fn validate(&self,source:&Source<'_>,formats:Formats,text:&str)->Result<Kind,Reject>{
        if !self.active(){return Err(Reject::Disabled)}
        if !self.accepts_source(source){return Err(Reject::Source)}
        match formats{Formats::Confidential=>return Err(Reject::Private),Formats::Unsupported=>return Err(Reject::Unsupported),Formats::Plain=>{}}
        if text.is_empty()||text.len()>MAX_TEXT_BYTES||text.encode_utf16().count()>MAX_UTF16||text.trim().is_empty(){return Err(Reject::Size)}
        classify(text).ok_or(Reject::Sensitive)
    }
    pub(crate) fn capture(&mut self, source: Source<'_>, formats: Formats, text: String,
                         now: Instant) -> Capture {
        self.prune(now);
        let kind=match self.validate(&source,formats,&text){Ok(k)=>k,Err(e)=>return Capture::Rejected(e)};
        if let Some(i)=self.rows.iter().position(|v|v.text==text && equal_app(&v.app, source.executable)) {
            let Some(mut v)=self.rows.remove(i) else { return Capture::Rejected(Reject::Full); };
            v.at=now; let id=v.id; self.rows.push_front(v);
            return Capture::Duplicate(id);
        }
        let Some(next)=self.next_id.checked_add(1) else { return Capture::Rejected(Reject::Full); };
        if self.rows.len()>=self.limit {
            let Some(i)=self.rows.iter().rposition(|v| !v.pinned) else { return Capture::Rejected(Reject::Full); };
            self.rows.remove(i);
        }
        let id=self.next_id; self.next_id=next;
        self.rows.push_front(Entry { id,text,app:source.executable.to_owned(),kind,at:now,pinned:false });
        Capture::Added(id)
    }
    pub(crate) fn find(&mut self, needle:&str, kind:Option<Kind>, now:Instant) -> Vec<&Entry> {
        self.prune(now);
        if !self.active() || needle.len()>MAX_TEXT_BYTES { return vec![]; }
        let needle=needle.to_lowercase();
        self.rows.iter().filter(|v|kind.is_none_or(|k|v.kind==k)
            && (needle.is_empty() || v.text.to_lowercase().contains(&needle))).collect()
    }
    pub(crate) fn pin(&mut self,id:u64,on:bool,now:Instant)->bool {
        self.prune(now);
        if !self.active() { return false; }
        self.rows.iter_mut().find(|v|v.id==id).is_some_and(|v|{v.pinned=on;true})
    }
    pub(crate) fn delete(&mut self,id:u64,now:Instant)->bool {
        self.prune(now); let n=self.rows.len();self.rows.retain(|v|v.id!=id);n!=self.rows.len()
    }
    /// Called only on a fresh user-initiated copy gesture. Return a borrowed
    /// value, not a token that can outlive privacy reset, TTL or policy change.
    pub(crate) fn text_for_explicit_copy(&mut self,id:u64,now:Instant)->Option<&str> {
        self.prune(now);
        if !self.active(){return None}
        self.rows.iter().find(|v|v.id==id).map(|v|v.text.as_str())
    }
}

/// Child-side independent validation of text authorized by an explicit
/// History entry copy gesture. This is not a guarantee of secret detection.
pub(crate) fn valid_explicit_copy_text(text:&str)->bool {
    !text.is_empty()&&text.len()<=MAX_TEXT_BYTES&&text.encode_utf16().count()<=MAX_UTF16&&
        !text.trim().is_empty()&&classify(text).is_some()
}

fn classify(text: &str) -> Option<Kind> {
    // Fail closed for bidi/control characters used for deceptive previews.
    if text.chars().any(|c| (c.is_control() && !matches!(c,'\t'|'\r'|'\n'))
        || matches!(c,'\u{200b}'..='\u{200f}'|'\u{202a}'..='\u{202e}'|'\u{2060}'..='\u{206f}'|'\u{feff}')) {
        return None;
    }
    let t=text.trim(); let lower=t.to_lowercase();
    if ["password","passphrase","passwd","secret","api_key","api-key","apikey","token","authorization",
        "bearer ","private key","пароль","секрет","токен","otp","recovery code","код подтверждения"]
        .iter().any(|word| lower.contains(word)) {return None}
    // Drop all short standalone ASCII digit strings (OTP/PIN), emails and long
    // digit runs with common separators (bank cards, telephone, IDs).
    if t.contains('@') || (t.chars().all(|c| c.is_ascii_digit())&&t.len()<=12) {return None}
    let mut digits=0;
    for c in t.chars() {
        if c.is_ascii_digit() { digits+=1; if digits>=9 { return None; } }
        else if !matches!(c,' '|'-'|'('|')'|'+') { digits=0; }
    }
    // Links only simple public-looking http(s), no query, fragment, user-info,
    // encoding/escaping, port, non-ASCII or IP literal. Never auto-navigate.
    if let Some(url)=lower.strip_prefix("https://").or_else(||lower.strip_prefix("http://")) {
        if t.chars().any(|c| c.is_whitespace() || !c.is_ascii() || matches!(c,'?'|'#'|'%'|'\\')) {return None}
        let (host,path)=url.split_once('/').unwrap_or((url,""));
        if !host.contains('.') || !host.chars().any(|c|c.is_ascii_alphabetic())
            || host.split('.').any(|p|p.is_empty()||p.starts_with('-')||p.ends_with('-')
            || !p.chars().all(|c|c.is_ascii_alphanumeric()||c=='-')) || host.ends_with(".local")
            || path.split('/').any(|p|p.len()>24)
            || !path.chars().all(|c|c.is_ascii_alphanumeric()||matches!(c,'/'|'.'|'_'|'-'|'~')) {return None}
        // Path elements may themselves contain keys; conservative opaque token rule below.
        if t.split(|c:char| !c.is_ascii_alphanumeric()).any(|s|s.len()>=16&&s.chars().any(|c| c.is_ascii_digit())){return None}
        return Some(Kind::Link)
    }
    // Reject non-http schemes/embedded URLs instead of storing auth URLs as text.
    if lower.contains("://") || lower.starts_with("mailto:") || lower.starts_with("data:") {
        return None;
    }
    // Unlabelled candidate password/token: single mixed-character word, long
    // opaque alphanumeric chunks or command-like assignment with credential key.
    if !t.chars().any(char::is_whitespace) && t.len()>=8
        && (t.chars().any(|c|c.is_ascii_digit()) || t.chars().any(|c|c.is_ascii_punctuation())) {return None}
    if t.split(|c:char| !c.is_ascii_alphanumeric()).any(|word| word.len()>=24
        || (word.len()>=12&&word.chars().any(|c|c.is_ascii_digit())&&word.chars().any(|c|c.is_ascii_alphabetic()))) {return None}
    Some(Kind::Text)
}

#[cfg(test)]
mod tests {
use super::*;
const APP:&str=r"C:\Tools\Editor.exe";
fn source()->Source<'static>{Source{executable:APP,owner_foreground_match:true}}
fn model(limit:usize)->History {let mut h=History::default();assert!(h.opt_in(vec![APP.into()],vec![],limit,Duration::from_secs(30)));h}
fn add(h:&mut History,s:&str,at:Instant)->Capture{h.capture(source(),Formats::Plain,s.into(),at)}
#[test] fn default_off_and_unknown_owner(){let mut h=History::default();let n=Instant::now();assert_eq!(add(&mut h,"hello",n),Capture::Rejected(Reject::Disabled));h=model(2);assert_eq!(h.capture(Source{owner_foreground_match:false,..source()},Formats::Plain,"hello".into(),n),Capture::Rejected(Reject::Source));assert!(!h.accepts_source(&Source{executable:r"D:\Tools\Editor.exe",..source()}))}
#[test] fn scope_exclusion_and_policy_clear(){let mut h=model(2);let n=Instant::now();add(&mut h,"text",n);assert!(h.opt_in(vec![APP.into()],vec![APP.to_lowercase()],2,Duration::from_secs(30)));assert_eq!(add(&mut h,"text",n),Capture::Rejected(Reject::Source));assert!(h.find("",None,n).is_empty());assert!(!h.opt_in(vec!["Editor.exe".into()],vec![],2,Duration::from_secs(30)))}
#[test] fn privacy_flags_and_limits(){let mut h=model(2);let n=Instant::now();assert_eq!(h.capture(source(),Formats::Confidential,"public text".into(),n),Capture::Rejected(Reject::Private));assert_eq!(h.capture(source(),Formats::Unsupported,"public text".into(),n),Capture::Rejected(Reject::Unsupported));assert_eq!(add(&mut h,&"я".repeat(MAX_UTF16+1),n),Capture::Rejected(Reject::Size));assert!(h.find("",None,n).is_empty())}
#[test] fn sensitive_inputs_never_retained(){let mut h=model(3);let n=Instant::now();for x in ["password=example","пароль test","123456","1234 5678 9012 3456","name@example.com","https://example.com/a?x=y","https://user@example.com","http://host.local","abCD1234!","x\u{202e}y","https://example.com/path#code","example bearer xyz","singlewordABC123456789"] {assert_eq!(add(&mut h,x,n),Capture::Rejected(Reject::Sensitive));}assert!(h.find("",None,n).is_empty())}
#[test] fn exact_dedupe_pin_limits_and_search(){let mut h=model(2);let n=Instant::now();let Capture::Added(id)=add(&mut h,"Обычный текст",n)else{panic!()};assert_eq!(add(&mut h,"Обычный текст",n),Capture::Duplicate(id));assert!(h.pin(id,true,n));let Capture::Added(other)=add(&mut h,"https://github.com/Forz1k/NEXORA",n)else{panic!()};assert_eq!(h.find("GITHUB",Some(Kind::Link),n).len(),1);assert!(h.pin(other,true,n));assert_eq!(add(&mut h,"третий",n),Capture::Rejected(Reject::Full));assert!(h.pin(other,false,n));assert!(matches!(add(&mut h,"третий",n),Capture::Added(_)));assert_eq!(h.text_for_explicit_copy(id,n),Some("Обычный текст"));assert!(h.delete(id,n));assert!(h.text_for_explicit_copy(id,n).is_none());}
#[test] fn ttl_applies_to_pins_and_pause_clears(){let mut h=model(2);let n=Instant::now();let Capture::Added(id)=add(&mut h,"hello world",n)else{panic!()};assert!(h.pin(id,true,n));let deadline=n+Duration::from_secs(30);assert_eq!(h.next_expiry(n),Some(deadline));assert!(h.text_for_explicit_copy(id,deadline).is_none());add(&mut h,"another",deadline);h.pause(true);assert!(h.find("",None,deadline).is_empty());assert_eq!(add(&mut h,"hello",deadline),Capture::Rejected(Reject::Disabled));h.pause(false);assert!(h.find("",None,deadline).is_empty());h.disable();assert!(!h.active())}
#[test] fn stale_clock_and_clear(){let mut h=model(2);let n=Instant::now();add(&mut h,"hello world",n);assert!(h.find("",None,n-Duration::from_millis(1)).is_empty());add(&mut h,"hello world",n);h.clear();assert_eq!(h.next_expiry(n),None)}
#[test] fn launch_permit_requires_live_consent(){let mut h=History::default();assert!(h.launch_permit().is_none());h=model(3);let p=h.launch_permit().unwrap();assert_eq!(p.allow(),&[APP.to_owned()]);assert!(p.exclude().is_empty());assert_eq!(p.epoch(),h.epoch());assert_eq!(p.limit(),3);assert_eq!(p.ttl(),Duration::from_secs(30));h.pause(true);assert!(h.launch_permit().is_none());h.disable();assert!(h.launch_permit().is_none());}
#[test] fn clearing_privacy_revokes_listener_epoch(){let mut h=model(2);let e=h.epoch();h.clear();assert_ne!(e,h.epoch());let e=h.epoch();h.pause(true);h.pause(false);assert_ne!(e,h.epoch());assert!(!h.opt_in(vec!["bad path".into()],vec![],2,Duration::from_secs(30)));assert!(!h.active());}
#[test] fn exact_source_paths(){for p in [r"C:\Tools\..\Editor.exe",r"C:\Tools\*\Editor.exe",r"C:\Tools\Editor.exe:stream",r"\\server\file.exe",r"C:\Tools\Editor.exe ",r"C:\Tools\Редактор.exe"] {assert!(!full_executable(p));}assert!(full_executable(APP))}
}
