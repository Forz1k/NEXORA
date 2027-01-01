// Fixed 32-byte one-way display protocol after mode-specific, pinned parent/child hello.
// No OS HWND message carries snapshot bytes, executable paths, names, IDs or commands.
use super::super::{island::Island,DispatchMessageW,GetMessageW,KillTimer,Msg,SetTimer,TranslateMessage};
use std::io::{self,Read};
use std::ptr::null_mut;
use std::sync::{Arc,Mutex};
use std::time::Duration;
const WAKE:u32=0x8000+0x3b0;
const FRAME:usize=32;
const MAX_AGE:u64=6000;
#[link(name="kernel32")]
unsafe extern "system" { fn GetTickCount64()->u64;fn GetCurrentThreadId()->u32; }
#[link(name="user32")]
unsafe extern "system" { fn PostThreadMessageW(thread:u32,message:u32,w:usize,l:isize)->i32; }
#[derive(Clone,Copy,Debug,PartialEq,Eq)]
struct Observation{seq:u64,tick:u64,data:Option<(u32,Option<u16>)>}
fn decode(b:&[u8;FRAME],prior:u64,now:u64)->Option<Observation>{
    let seq=u64::from_le_bytes(b[8..16].try_into().ok()?);
    let tick=u64::from_le_bytes(b[16..24].try_into().ok()?);
    let elapsed=u32::from_le_bytes(b[24..28].try_into().ok()?);
    let fps=u16::from_le_bytes(b[28..30].try_into().ok()?);
    if b[..4]!=*b"NXG1"||b[4]!=1||b[6..8]!=[0;2]||b[30..]!=[0;2]||seq<=prior||tick>now{return None}
    let data=match b[5]{
        0 if elapsed==0&&fps==u16::MAX=>None,
        1 if elapsed<=31_536_000 && now-tick<=MAX_AGE=>Some((elapsed,(fps!=u16::MAX).then_some(fps))),
        1 if elapsed<=31_536_000=>None, // expired: no new authority
        _=>return None,
    };
    Some(Observation{seq,tick,data})
}

pub(super) fn run(island:&Island)->u8{
    #[cfg(nexora_gaming_pair_probe)]
    if island.qualify_owned_gaming_paint().is_err(){return 2}
    let thread=unsafe{GetCurrentThreadId()};
    let state:Arc<Mutex<Option<Observation>>>=Arc::new(Mutex::new(None));
    let pending=state.clone();
    if std::thread::Builder::new().name("island-gaming-read".into()).spawn(move||{
        let mut input=io::stdin().lock();let mut prior=0;let mut buf=[0;FRAME];
        while input.read_exact(&mut buf).is_ok(){
            let Some(v)=decode(&buf,prior,unsafe{GetTickCount64()})else{break};prior=v.seq;
            if let Ok(mut slot)=pending.lock(){*slot=Some(v)}else{break}
            if unsafe{PostThreadMessageW(thread,WAKE,0,0)}==0{break}
        }
        if let Ok(mut slot)=pending.lock(){*slot=None}
        unsafe{PostThreadMessageW(thread,WAKE,0,0)};
    }).is_err(){return 2}
    let mut timer=0;let mut applied=None;
    let mut msg:Msg=unsafe{std::mem::zeroed()};
    loop{
        let r=unsafe{GetMessageW(&mut msg,null_mut(),0,0)};
        if r<=0{if timer!=0{unsafe{KillTimer(null_mut(),timer)};}return if r==0{0}else{2}}
        if msg.window.is_null()&&msg.msg==WAKE || timer!=0&&msg.window.is_null()&&msg.msg==0x113&&msg.w==timer{
            let now=unsafe{GetTickCount64()};
            let v=state.lock().ok().and_then(|v|*v).filter(|v|now.saturating_sub(v.tick)<MAX_AGE);
            let mut value=v.and_then(|v|v.data);
            if timer!=0{unsafe{KillTimer(null_mut(),timer)};timer=0;}
            if let Some(v)=v && value.is_some(){
                let left=Duration::from_millis(MAX_AGE.saturating_sub(now-v.tick).max(1));
                timer=unsafe{SetTimer(null_mut(),0,left.as_millis() as u32,null_mut())};
                if timer==0{value=None;}
            }
            if value!=applied{
                applied=value;island.set_live_gaming(value);
                #[cfg(nexora_gaming_pair_probe)]
                if island.qualify_owned_gaming_paint().is_err(){return 2}
            }
            continue;
        }
        unsafe{TranslateMessage(&msg);DispatchMessageW(&msg);}
    }
}
#[cfg(test)]
mod tests{
    use super::*;
    #[test]fn no_unknown_future_replay_overflow_or_reserved(){
        let mut b=[0;FRAME];b[..4].copy_from_slice(b"NXG1");b[4]=1;b[5]=1;b[8]=1;b[16]=10;b[24]=2;
        b[28..30].copy_from_slice(&u16::MAX.to_le_bytes());
        assert_eq!(decode(&b,0,20).unwrap().data,Some((2,None)));
        assert_eq!(decode(&b,0,7011).unwrap().data,None);assert!(decode(&b,1,20).is_none());
        assert!(decode(&b,0,8).is_none());b[7]=3;assert!(decode(&b,0,20).is_none());
        b[7]=0;b[5]=0;assert!(decode(&b,0,20).is_none());b[24]=0;assert_eq!(decode(&b,0,20).unwrap().data,None);
    }
}
