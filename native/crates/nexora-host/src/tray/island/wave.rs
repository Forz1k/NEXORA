//! Explicit, visible, aggregate default-render endpoint peak meter. It never opens
//! an audio stream, reads PCM, records a microphone, identifies apps or logs peaks.
//! One caller-driven request in flight, process-wide worker lease, memory-only history.
use super::{Data, KillTimer, Raw, SetTimer, volume};
use std::{collections::VecDeque, ptr::null_mut, sync::{Arc,atomic::{AtomicBool,Ordering},mpsc::{self,Receiver,SyncSender,TryRecvError}}, time::{Duration,Instant}};
pub(super) const WAVE_TICK: usize = 0x4e58_5756;
const BARS: usize = 64;
const INTERVAL: Duration = Duration::from_millis(160);
const RETRY: Duration = Duration::from_secs(2);
const DEADLINE: Duration = Duration::from_secs(1);
static BUSY:AtomicBool=AtomicBool::new(false);

#[derive(Clone,Copy,Default,Debug,Eq,PartialEq)]
pub(super) enum Status { #[default] Off, Waiting, Unavailable, Peak(u8) }
#[derive(Clone,Copy)]
struct Receipt { epoch:u64, at:Instant, peak:Option<u8>, reset:bool }
struct Lease;
impl Drop for Lease { fn drop(&mut self){BUSY.store(false,Ordering::Release);} }
struct Worker { request:SyncSender<u64>, reply:Receiver<Receipt>, cancel:Arc<AtomicBool> }
impl Drop for Worker { fn drop(&mut self){self.cancel.store(true,Ordering::Release);} }
impl Worker {
    fn open()->Option<Self>{
        if BUSY.compare_exchange(false,true,Ordering::AcqRel,Ordering::Acquire).is_err(){return None}
        let (request,input)=mpsc::sync_channel(1);
        let (output,reply)=mpsc::sync_channel(1);
        let cancel=Arc::new(AtomicBool::new(false));
        let stop=cancel.clone(); let lease=Lease;
        let _worker=std::thread::Builder::new().name("island-render-peak".into()).spawn(move||{
            let _lease=lease;
            let mut meter=None::<volume::Meter>;
            while let Ok(epoch)=input.recv(){
                if stop.load(Ordering::Acquire){break}
                let opened=meter.is_none();
                if opened{meter=volume::Meter::open();}
                let peak=meter.as_ref().and_then(volume::Meter::peak).map(|value|(value*100.).round() as u8);
                if peak.is_none(){meter=None;}
                if stop.load(Ordering::Acquire){break}
                if output.try_send(Receipt{epoch,at:Instant::now(),peak,reset:opened||peak.is_none()}).is_err(){break}
            }
        }).ok()?;
        Some(Self{request,reply,cancel})
    }
}
#[derive(Default)]
pub(super) struct Wave {
    opted:bool,
    epoch:u64,
    worker:Option<Worker>,
    pending:Option<Instant>,
    next:Option<Instant>,
    receipt:Option<Instant>,
    status:Status,
    values:VecDeque<u8>,
}
impl Wave {
    pub(super) fn enabled(&self)->bool{self.opted}
    pub(super) fn fence(&self)->(u64,bool){(self.epoch,self.opted)}
    pub(super) fn view(&self,now:Instant)->Status{
        if matches!(self.status,Status::Peak(_))&&self.receipt.is_none_or(|at|now.checked_duration_since(at).is_none_or(|age|age>DEADLINE)){
            Status::Unavailable
        }else{self.status}
    }
    pub(super) fn history(&self,now:Instant)->impl Iterator<Item=u8>+'_ {
        let valid=matches!(self.view(now),Status::Peak(_));
        self.values.iter().copied().filter(move |_|valid)
    }
    fn enable(&mut self){
        self.revoke();
        self.opted=true;self.status=Status::Waiting;
    }
    fn revoke(&mut self){
        self.epoch=self.epoch.wrapping_add(1);
        self.worker=None;self.pending=None;self.next=None;self.receipt=None;
        self.values.clear();self.status=Status::Off;self.opted=false;
    }
    fn unavailable(&mut self)->bool{
        let changed=self.status!=Status::Unavailable||!self.values.is_empty();
        self.status=Status::Unavailable;self.values.clear();self.receipt=None;changed
    }
    fn accept(&mut self,r:Receipt,started:Instant,now:Instant)->bool{
        if !self.opted||r.epoch!=self.epoch{return false}
        if !r.at.checked_duration_since(started).is_some_and(|age|age<=DEADLINE)
            || !now.checked_duration_since(r.at).is_some_and(|age|age<=DEADLINE) {
            return self.unavailable()
        }
        let Some(peak)=r.peak.filter(|p|*p<=100) else{return self.unavailable()};
        let changed=self.status!=Status::Peak(peak)||r.reset||self.values.len()<BARS||self.values.iter().any(|v|*v!=peak);
        if r.reset{self.values.clear();}
        self.status=Status::Peak(peak);self.receipt=Some(r.at);
        self.values.push_front(peak);self.values.truncate(BARS);
        changed
    }
    fn tick(&mut self,now:Instant)->bool{
        if !self.opted{return false}
        let mut changed=false;
        if let Some(started)=self.pending {
            let result=self.worker.as_ref().map(|w|w.reply.try_recv());
            match result {
                Some(Ok(r))=>{
                    self.pending=None;changed|=self.accept(r,started,now);
                    self.next=Some(now+if r.peak.is_some(){INTERVAL}else{RETRY});
                }
                Some(Err(TryRecvError::Empty)) if now.saturating_duration_since(started)<DEADLINE=>{},
                _=>{self.pending=None;self.worker=None;changed|=self.unavailable();self.next=Some(now+RETRY);}
            }
        }
        if self.view(now)==Status::Unavailable&&matches!(self.status,Status::Peak(_)){changed|=self.unavailable();}
        if self.pending.is_none()&&self.next.is_none_or(|at|now>=at){
            if self.worker.is_none(){self.worker=Worker::open();}
            if self.worker.as_ref().is_some_and(|w|w.request.try_send(self.epoch).is_ok()){
                self.pending=Some(now);
            }else{
                self.worker=None;self.next=Some(now+RETRY);changed|=self.unavailable();
            }
        }
        changed
    }
    fn delay(&self,now:Instant)->u32{
        if self.pending.is_some(){80}else{self.next.map_or(20,|at|at.saturating_duration_since(now).as_millis().clamp(20,2000) as u32)}
    }
    #[cfg(test)]
    pub(super) fn synthetic(&mut self,peaks:&[u8]){
        self.enable();
        let now=Instant::now();
        for &peak in peaks {self.accept(Receipt{epoch:self.epoch,at:now,peak:Some(peak),reset:false},now,now);}
    }
    #[cfg(test)]
    pub(super) fn synthetic_unavailable(&mut self){self.enable();self.unavailable();}
}
impl Data {
    pub(super) fn wave_permitted(&self)->bool{
        let w=self.window.get();
        self.media_enabled.get() && self.page.get()==super::Page::Music
            && self.media_layout.get()!=crate::island_media_center::MediaLayout::LyricsOnly
            && self.curve.get().to==1. && !self.curve.get().animating(Instant::now())
            && self.content_height.get()>=500 && self.logical(self.size.get().0)>=340
            && self.logical(self.size.get().1)>=self.content_height.get()
            && !self.suspended.get()&&!self.game.get()&&self.focus_pointer_available(w)
    }
    pub(super) fn stop_wave(&self){
        let w=self.window.get();
        if self.wave_timer.replace(false)&&!w.is_null(){unsafe{KillTimer(w,WAVE_TICK)};}
        let was_enabled=self.wave.borrow().enabled();
        self.wave.borrow_mut().revoke();
        if was_enabled{self.drawn.set(None);}
        self.wave_painted.set(None);
    }
    pub(super) fn toggle_wave(&self){
        // Exact rendered consent text, not a fresh action inferred from a stale
        // click after an automatic revoke or a previous enable/disable.
        let fence=self.wave.borrow().fence();
        if self.wave_painted.take()!=Some(fence)||!self.wave_permitted(){return}
        self.drawn.set(None);
        if fence.1{self.stop_wave();}
        else{self.wave.borrow_mut().enable();self.sync_wave();}
        self.redraw();
    }
    pub(super) fn sync_wave(&self){
        if self.reference_scene(){return}
        if !self.wave.borrow().enabled(){return}
        if !self.wave_permitted(){self.stop_wave();return}
        // One timer on owner window, no sampling in paint. Never arm a second
        // producer; SetTimer replaces the same ID.
        if self.wave_timer.get(){return}
        let delay=self.wave.borrow().delay(Instant::now());
        let armed=unsafe{SetTimer(self.window.get(),WAVE_TICK,delay,null_mut())}!=0;
        self.wave_timer.set(armed);
        if !armed{self.stop_wave();}
    }
    pub(super) fn wave_tick(&self,w:Raw){
        if !self.wave_timer.replace(false){return}
        unsafe{KillTimer(w,WAVE_TICK)};
        if !self.wave_permitted(){self.stop_wave();return}
        if self.wave.borrow_mut().tick(Instant::now()){self.redraw();}
        self.sync_wave();
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    fn receipt(s:&Wave,now:Instant,peak:Option<u8>,reset:bool)->Receipt{Receipt{epoch:s.epoch,at:now,peak,reset}}
    #[test]
    fn unavailable_is_not_zero_and_endpoint_change_resets_history(){
        let mut s=Wave::default();let now=Instant::now();
        assert_eq!(s.view(now),Status::Off);s.enable();assert_eq!(s.view(now),Status::Waiting);
        assert!(s.accept(receipt(&s,now,Some(0),true),now,now));
        assert_eq!(s.view(now),Status::Peak(0));assert_eq!(s.values.len(),1);
        s.accept(receipt(&s,now,Some(83),false),now,now);assert_eq!(s.values.len(),2);
        s.accept(receipt(&s,now,Some(12),true),now,now);assert_eq!(s.values.iter().copied().collect::<Vec<_>>(),vec![12]);
        s.accept(receipt(&s,now,None,false),now,now);assert_eq!(s.view(now),Status::Unavailable);assert!(s.values.is_empty());
        for _ in 0..90 {s.accept(receipt(&s,now,Some(21),false),now,now);}
        assert_eq!(s.values.len(),BARS);
        assert_eq!(s.view(now+DEADLINE+Duration::from_millis(1)),Status::Unavailable);
        assert_eq!(s.history(now+DEADLINE+Duration::from_millis(1)).count(),0);
    }
    #[test]
    fn revoked_and_late_receipts_do_not_repopulate(){
        let mut s=Wave::default();let now=Instant::now();s.enable();
        let old=receipt(&s,now,Some(90),false);s.revoke();s.enable();
        assert!(!s.accept(old,now,now));assert_eq!(s.view(now),Status::Waiting);
        let late=receipt(&s,now,Some(90),false);
        assert!(s.accept(late,now-DEADLINE-Duration::from_millis(1),now));
        assert_eq!(s.view(now),Status::Unavailable);assert!(s.values.is_empty());
        s.revoke();assert_eq!(s.view(now),Status::Off);assert!(s.worker.is_none());
    }
    #[test]
    #[ignore="disposable hosted default render endpoint read-only; no stream or settings change"]
    fn hosted_render_peak_read_only(){
        assert_eq!(std::env::var("GITHUB_ACTIONS").as_deref(),Ok("true"));
        assert_eq!(std::env::var("RUNNER_ENVIRONMENT").as_deref(),Ok("github-hosted"));
        assert_eq!(std::env::var("GITHUB_REPOSITORY").as_deref(),Ok("Forz1k/NEXORA"));
        assert_eq!(std::env::var("GITHUB_REF").as_deref(),Ok("refs/heads/feature/island-output-peak-v1"));
        assert_eq!(std::env::var("NEXORA_ISLAND_HOSTED_PEAK").as_deref(),Ok("1"));
        let mut s=Wave::default();s.enable();
        let started=Instant::now();
        while started.elapsed()<Duration::from_secs(3){
            s.tick(Instant::now());
            if !matches!(s.view(Instant::now()),Status::Waiting){break}
            std::thread::sleep(Duration::from_millis(25));
        }
        match s.view(Instant::now()){
            Status::Peak(p)=>{
                assert!(p<=100);
                // Only this explicitly guarded disposable runner may play the
                // original isolated non-musical test tone; no settings writes.
                #[link(name="kernel32")]
                unsafe extern "system"{fn Beep(frequency:u32,duration:u32)->i32;}
                let tone=std::thread::spawn(||unsafe{Beep(440,800)}!=0);
                let started=Instant::now();let mut min=p;let mut max=p;
                while started.elapsed()<Duration::from_millis(1300){
                    s.tick(Instant::now());
                    if let Status::Peak(value)=s.view(Instant::now()){min=min.min(value);max=max.max(value);}
                    std::thread::sleep(Duration::from_millis(30));
                }
                let played=tone.join().unwrap_or(false);
                println!("ISLAND_PEAK_ACTUAL=OBSERVED;range_valid=YES;scope=default_render_aggregate;own_tone_played={played};variation_observed={};positive_peak_observed={};recording=NONE",min!=max,max>0);
            }
            _=>println!("ISLAND_PEAK_ACTUAL=UNAVAILABLE;scope=default_render_aggregate;recording=NONE"),
        }
        s.revoke();assert_eq!(s.view(Instant::now()),Status::Off);assert_eq!(s.history(Instant::now()).count(),0);
        let end=Instant::now()+Duration::from_secs(2);
        while BUSY.load(Ordering::Acquire)&&Instant::now()<end{std::thread::sleep(Duration::from_millis(20));}
        assert!(!BUSY.load(Ordering::Acquire),"owned meter worker did not retire");
        println!("ISLAND_PEAK_WORKER=PASS;revoked_and_retired;no_pcm_mic_stream");
    }
}
