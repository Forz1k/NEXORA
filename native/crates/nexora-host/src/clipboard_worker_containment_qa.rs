//! Hosted-only fixture executable, never packaged or called by NEXORA.
//! No input path, command, or production clipboard capture. Parent creates
//! both exact child processes with inherited anonymous pipes and private jobs.
//! Synthetic delayed-rendering owner (source) blocks during WM_RENDERFORMAT;
//! worker only asks for that exact fixture HWND's synthetic format.
#![deny(unsafe_op_in_unsafe_fn)]
#[cfg(windows)]
fn qualified_hosted_fixture()->bool{
    let is=|key:&str,value:&str|std::env::var(key).as_deref()==Ok(value);
    is("GITHUB_ACTIONS","true")&&is("RUNNER_ENVIRONMENT","github-hosted")&&is("RUNNER_OS","Windows")&&
    is("GITHUB_REPOSITORY","Forz1k/NEXORA")&&is("GITHUB_EVENT_NAME","push")&&is("NEXORA_ISOLATED_CLIPBOARD_QA","1")&&
    matches!(std::env::var("GITHUB_REF").as_deref(),Ok("refs/heads/feature/island-clipboard-foundation"|"refs/heads/feature/island-clipboard-ui-v1"|"refs/heads/feature/island-clipboard-copy-v1"|"refs/heads/integration/dynamic-island-2-p4-p5"|"refs/heads/integration/dynamic-island-2-p4-p5-toast-qa"|"refs/heads/design/island-3-1-2-clipboard-toast"|"refs/heads/design/island-3-1-2-living-glass" | "refs/heads/design/island-3-1-3-art-qa" | "refs/heads/design/island-3-1-4-premium-motion-living-glass" | "refs/heads/design/island-3-1-5-motion-composition-final-art" | "refs/heads/design/island-3-1-6-final-readiness" | "refs/heads/design/island-3-1-7-visual-perfection" | "refs/heads/design/island-3-1-8-visual-performance"))&&
    std::env::var("GITHUB_SHA").is_ok_and(|s|s.len()==40&&s.bytes().all(|c|c.is_ascii_hexdigit()))
}

#[cfg(not(windows))]
fn main(){panic!("Windows fixture only")}
#[cfg(windows)]
mod hosted {
use std::ffi::c_void;
use std::fs::{File,OpenOptions};
use std::io::{Read,Write};
use std::os::windows::{fs::OpenOptionsExt,io::{AsRawHandle,FromRawHandle,OwnedHandle},process::CommandExt};
use std::path::Path;
use std::process::{Child,Command,Stdio};
use std::ptr::{null,null_mut};
use std::sync::mpsc::{self,Receiver,SyncSender};
use std::thread;
use std::time::{Duration,Instant};
type Raw=*mut c_void;
const LEN:usize=32;
const TIMEOUT:Duration=Duration::from_secs(3);
const RENDER_TIMEOUT:Duration=Duration::from_millis(500);
const WM_RENDERFORMAT:u32=0x305;
const WM_APP_TEST:u32=0x8000+142;
const CLASS:&str="NEXORA.HostedSyntheticClipboardDelayed.1";
#[repr(C)]
#[derive(Default)]
struct BasicLimits{process_time:i64,job_time:i64,flags:u32,min_working_set:usize,max_working_set:usize,active_processes:u32,affinity:usize,priority:u32,scheduling:u32}
#[repr(C)]
#[derive(Default)]
struct ExtendedLimits{basic:BasicLimits,io_counters:[u64;6],process_memory_limit:usize,job_memory_limit:usize,peak_process_memory:usize,peak_job_memory:usize}
#[repr(C)]
struct Class{style:u32,callback:Option<unsafe extern "system" fn(Raw,u32,usize,isize)->isize>,cls_extra:i32,wnd_extra:i32,module:Raw,icon:Raw,cursor:Raw,background:Raw,menu:*const u16,name:*const u16}
#[repr(C)]
struct Point{x:i32,y:i32}
#[repr(C)]
struct Msg{window:Raw,msg:u32,w:usize,l:isize,time:u32,point:Point,private:u32}
#[link(name="kernel32")]
unsafe extern "system" {
    fn CreateJobObjectW(attributes:Raw,name:*const u16)->Raw;
    fn SetInformationJobObject(job:Raw,class:i32,info:*const ExtendedLimits,size:u32)->i32;
    fn AssignProcessToJobObject(job:Raw,process:Raw)->i32;
    fn IsProcessInJob(process:Raw,job:Raw,result:*mut i32)->i32;
    fn WaitForSingleObject(handle:Raw,timeout:u32)->u32;
    fn GetProcessTimes(process:Raw,creation:*mut [u32;2],exit:*mut [u32;2],kernel:*mut [u32;2],user:*mut [u32;2])->i32;
    fn GetModuleHandleW(name:*const u16)->Raw;
    fn GetCurrentProcess()->Raw;
    fn OpenProcess(access:u32,inherit:i32,pid:u32)->Raw;
    fn QueryFullProcessImageNameW(h:Raw,flags:u32,path:*mut u16,size:*mut u32)->i32;
}
#[link(name="user32")]
unsafe extern "system" {
    fn OpenClipboard(window:Raw)->i32;fn CloseClipboard()->i32;fn EmptyClipboard()->i32;
    fn SetClipboardData(format:u32,data:Raw)->Raw;fn GetClipboardData(format:u32)->Raw;
    fn GetClipboardOwner()->Raw;fn IsClipboardFormatAvailable(format:u32)->i32;
    fn GetWindowThreadProcessId(w:Raw,pid:*mut u32)->u32;
    fn GetClassNameW(w:Raw,buf:*mut u16,count:i32)->i32;
    fn RegisterClassW(class:*const Class)->u16;
    fn CreateWindowExW(ex:u32,class:*const u16,title:*const u16,style:u32,x:i32,y:i32,width:i32,height:i32,parent:Raw,menu:Raw,module:Raw,param:Raw)->Raw;
    fn DestroyWindow(w:Raw)->i32;
    fn DefWindowProcW(w:Raw,msg:u32,left:usize,right:isize)->isize;
    fn GetMessageW(msg:*mut Msg,w:Raw,min:u32,max:u32)->i32;
    fn TranslateMessage(msg:*const Msg)->i32;fn DispatchMessageW(msg:*const Msg)->isize;
    fn PeekMessageW(msg:*mut Msg,w:Raw,min:u32,max:u32,remove:u32)->i32;
    fn PostMessageW(w:Raw,msg:u32,left:usize,right:isize)->i32;
}
fn wide(s:&str)->Vec<u16>{s.encode_utf16().chain([0]).collect()}
fn note(s:&str){println!("CLIPBOARD_WORKER_PASS {s}");}
fn frame(tag:u8,generation:u64,source_pid:u32,hwnd:u64)->[u8;LEN]{
    let mut b=[0;LEN];b[..4].copy_from_slice(b"NXCF");b[4]=1;b[5]=tag;
    b[8..16].copy_from_slice(&generation.to_le_bytes());b[16..20].copy_from_slice(&source_pid.to_le_bytes());
    b[20..28].copy_from_slice(&hwnd.to_le_bytes());b
}
fn parse(b:[u8;LEN],tag:u8)->Option<(u64,u32,u64)>{
    let generation=u64::from_le_bytes(b[8..16].try_into().ok()?);
    let p=u32::from_le_bytes(b[16..20].try_into().ok()?);
    let w=u64::from_le_bytes(b[20..28].try_into().ok()?);
    (generation!=0&&b==frame(tag,generation,p,w)).then_some((generation,p,w))
}
fn current_gen_of(h:Raw)->u64{
    let mut create=[0;2];let mut exit=[0;2];let mut kernel=[0;2];let mut user=[0;2];
    assert_ne!(unsafe{GetProcessTimes(h,&mut create,&mut exit,&mut kernel,&mut user)},0);
    let g=(u64::from(create[1])<<32)|u64::from(create[0]);assert_ne!(g,0);g
}
struct Job(OwnedHandle);
impl Job{
    fn new()->Self{
        assert_eq!(size_of::<ExtendedLimits>(),144);assert_eq!(std::mem::offset_of!(BasicLimits,flags),16);
        let raw=unsafe{CreateJobObjectW(null_mut(),null())};assert!(!raw.is_null());
        let job=Self(unsafe{OwnedHandle::from_raw_handle(raw)});
        let mut lim=ExtendedLimits::default();lim.basic.flags=0x2000|0x8; // KILL_ON_JOB_CLOSE + ACTIVE_PROCESS_LIMIT
        lim.basic.active_processes=1;assert_ne!(unsafe{SetInformationJobObject(raw,9,&lim,size_of::<ExtendedLimits>() as u32)},0);job
    }
    fn assign(&self,c:&Child)->bool{
        let h=c.as_raw_handle();let j=self.0.as_raw_handle();
        if unsafe{AssignProcessToJobObject(j,h)}==0{return false}
        let mut got=0;(unsafe{IsProcessInJob(h,j,&mut got)})!=0 && got!=0
    }
}
struct Peer{child:Child,send:SyncSender<[u8;LEN]>,replies:Receiver<[u8;LEN]>,job:Option<Job>,generation:u64,writer:Option<thread::JoinHandle<()>>,reader:Option<thread::JoinHandle<()>>}
impl Peer{
    fn launch(exe:&Path,role:&str)->Self{
        assert!(matches!(role,"--fixture-delayed-owner"|"--fixture-reader"|"--fixture-destroy-owner"|"--fixture-copy-writer"));
        let job=Job::new();
        let mut c=Command::new(exe).arg(role).stdin(Stdio::piped()).stdout(Stdio::piped()).stderr(Stdio::null()).creation_flags(0x08000000).spawn().expect("spawn exact pinned fixture");
        if !job.assign(&c){
            // Before START child cannot access clipboard. Kill only exact Child handle.
            let _=c.kill();panic!("job assignment unavailable; fixture disabled");
        }
        let generation=current_gen_of(c.as_raw_handle());
        let mut output=c.stdin.take().unwrap();let mut input=c.stdout.take().unwrap();
        let (send,write_queue)=mpsc::sync_channel::<[u8;LEN]>(1);
        let writer=thread::spawn(move||{while let Ok(b)=write_queue.recv(){if output.write_all(&b).and_then(|_|output.flush()).is_err(){break}}});
        let (reply,replies)=mpsc::sync_channel(1);
        let reader=thread::spawn(move||{loop{let mut b=[0;LEN];if input.read_exact(&mut b).is_err()||reply.try_send(b).is_err(){break}}});
        Self{child:c,send,replies,job:Some(job),generation,writer:Some(writer),reader:Some(reader)}
    }
    fn submit(&self,tag:u8,src:u32,hwnd:u64){self.send.try_send(frame(tag,self.generation,src,hwnd)).expect("single bounded write slot")}
    fn reply(&self,tag:u8,timeout:Duration)->(u32,u64){
        let bytes=self.replies.recv_timeout(timeout).expect("fixture reply deadline");
        let (g,p,w)=parse(bytes,tag).expect("exact synthetic reply kind and framing");
        assert_eq!(g,self.generation);(p,w)
    }
    fn nonblocking_idle(&self)->bool{matches!(self.replies.try_recv(),Err(mpsc::TryRecvError::Empty))}
    fn retire(mut self){
        // Parent closes only this private job; the exact child process handle is
        // retained to independently prove termination. Drop sender so writer exits.
        drop(self.job.take());
        assert_eq!(unsafe{WaitForSingleObject(self.child.as_raw_handle(),3000)},0,"exact child exit not proven");
        assert!(self.child.try_wait().unwrap().is_some());
        // No blocking join until thread exit is explicitly observed.
        let end=Instant::now()+TIMEOUT;
        self.send=mpsc::sync_channel(0).0;
        while !(self.writer.as_ref().unwrap().is_finished()&&self.reader.as_ref().unwrap().is_finished()){
            assert!(Instant::now()<end,"bounded fixture pipes not closed");thread::sleep(Duration::from_millis(5));
        }
        self.writer.take().unwrap().join().unwrap();self.reader.take().unwrap().join().unwrap();
    }
}
fn emit(tag:u8,generation:u64,pid:u32,hwnd:u64){
    let mut stdout=std::io::stdout().lock();stdout.write_all(&frame(tag,generation,pid,hwnd)).unwrap();stdout.flush().unwrap();
}
fn receive(tag:u8)->Option<(u64,u32,u64)>{
    let mut b=[0;LEN];std::io::stdin().lock().read_exact(&mut b).ok()?;let r=parse(b,tag)?;
    (r.0==current_gen_of(unsafe{GetCurrentProcess()})).then_some(r)
}
fn pid(w:Raw)->Option<u32>{
    if w.is_null(){return None}let mut p=0;(unsafe{GetWindowThreadProcessId(w,&mut p)}!=0&&p!=0).then_some(p)
}
fn same_fixture_process(pid:u32)->Option<OwnedHandle>{
    let raw=unsafe{OpenProcess(0x1000,0,pid)};if raw.is_null(){return None}
    let owned=unsafe{OwnedHandle::from_raw_handle(raw)};let mut v=[0u16;1024];let mut n=v.len() as u32;
    if unsafe{QueryFullProcessImageNameW(raw,0,v.as_mut_ptr(),&mut n)}==0||n==0||n as usize>=v.len(){return None}
    let observed=String::from_utf16(&v[..n as usize]).ok()?;
    let exe=std::env::current_exe().ok()?;
    if !observed.eq_ignore_ascii_case(exe.to_str()?) {return None}
    Some(owned)
}
struct Clip;
impl Clip{fn open(w:Raw)->Option<Self>{(unsafe{OpenClipboard(w)}!=0).then(||Self)}}
impl Drop for Clip{fn drop(&mut self){unsafe{CloseClipboard();}}}
thread_local!{static OWNER_GENERATION:std::cell::Cell<u64>=const{std::cell::Cell::new(0)};static DESTROY_BLOCK:std::cell::Cell<bool>=const{std::cell::Cell::new(false)};}
unsafe extern "system" fn window_proc(w:Raw,msg:u32,a:usize,b:isize)->isize{
    let destroy=DESTROY_BLOCK.with(|x|x.get());
    if (!destroy&&msg==WM_RENDERFORMAT&&a==13)||(destroy&&msg==0x0307){
        let g=OWNER_GENERATION.with(|x|x.get());
        if g!=0 {
            emit(4,g,std::process::id(),w.addr() as u64);
            // Deliberate foreign render hang, not a lock in parent or worker.
            // This process is the test-owned source, killed only by its own job.
            thread::sleep(Duration::from_secs(60));return 0
        }
    }
    unsafe{DefWindowProcW(w,msg,a,b)}
}
struct Window(Raw);
impl Window{
    fn new()->Self{
        let name=wide(CLASS);let module=unsafe{GetModuleHandleW(null())};
        let c=Class{style:0,callback:Some(window_proc),cls_extra:0,wnd_extra:0,module,icon:null_mut(),cursor:null_mut(),background:null_mut(),menu:null(),name:name.as_ptr()};
        assert_ne!(unsafe{RegisterClassW(&c)},0);
        let w=unsafe{CreateWindowExW(0,name.as_ptr(),wide("NEXORA hosted-only synthetic owner").as_ptr(),0,0,0,1,1,null_mut(),null_mut(),module,null_mut())};
        assert!(!w.is_null());Self(w)
    }
}
impl Drop for Window{fn drop(&mut self){unsafe{DestroyWindow(self.0);}}}
fn source_child(destroy:bool){
    let Some((g,p,w))=receive(1)else{return};if p!=0||w!=0{return}
    let window=Window::new();OWNER_GENERATION.with(|x|x.set(g));DESTROY_BLOCK.with(|x|x.set(destroy));
    let Some(_guard)=Clip::open(window.0)else{return};assert_ne!(unsafe{EmptyClipboard()},0);
    assert_eq!(unsafe{GetClipboardOwner()},window.0);
    // Delayed data is intentionally NULL. GetClipboardData must ask this
    // exact owner to render. No real content exists here, only synthetic format.
    unsafe{SetClipboardData(13,null_mut());}
    assert_ne!(unsafe{IsClipboardFormatAvailable(13)},0);drop(_guard);
    emit(2,g,std::process::id(),window.0.addr() as u64);
    loop{
        let mut m=std::mem::MaybeUninit::<Msg>::zeroed();let r=unsafe{GetMessageW(m.as_mut_ptr(),null_mut(),0,0)};if r<=0{break}
        let m=unsafe{m.assume_init()};unsafe{TranslateMessage(&m);DispatchMessageW(&m);}
    }
}
fn reader_child(){
    let Some((g,source_pid,hwnd))=receive(3)else{return};
    if source_pid==0||hwnd==0{return}
    let expected=hwnd as Raw;
    let Some(_pin)=same_fixture_process(source_pid)else{return};
    let mut class=[0u16;128];let n=unsafe{GetClassNameW(expected,class.as_mut_ptr(),128)};
    if n<=0||String::from_utf16_lossy(&class[..n as usize])!=CLASS||pid(expected)!=Some(source_pid){return}
    let Some(_guard)=Clip::open(null_mut())else{return};
    // This fixture cannot read arbitrary clipboard payload. Expected source
    // must be exact HWND, same test binary and exact process, while clipboard locked.
    if unsafe{GetClipboardOwner()}!=expected||pid(expected)!=Some(source_pid){return}
    emit(5,g,source_pid,hwnd);
    // Only synthetic delayed source; parent proves its WndProc was reached.
    // No conversion or inspection of returned payload, even unexpected success.
    let result=unsafe{GetClipboardData(13)};let _=result;
    emit(6,g,source_pid,hwnd); // any return in stalled case is failure in parent
}
fn copy_writer_child(){
    let Some((g,source_pid,hwnd))=receive(3)else{return};
    if source_pid==0||hwnd==0{return}
    let expected=hwnd as Raw;
    let Some(_pin)=same_fixture_process(source_pid)else{return};
    let mut class=[0u16;128];let n=unsafe{GetClassNameW(expected,class.as_mut_ptr(),128)};
    if n<=0||String::from_utf16_lossy(&class[..n as usize])!=CLASS||pid(expected)!=Some(source_pid){return}
    let own=Window::new();
    let Some(_guard)=Clip::open(own.0)else{return};
    // The only allowed target is the exact synthetic owner while clipboard
    // is locked. Exercise only EmptyClipboard's destroy callback, no text.
    if unsafe{GetClipboardOwner()}!=expected||pid(expected)!=Some(source_pid){return}
    emit(5,g,source_pid,hwnd);
    unsafe{EmptyClipboard();}
    emit(6,g,source_pid,hwnd);
}
fn ui_tick(window:Raw)->bool{
    assert_ne!(unsafe{PostMessageW(window,WM_APP_TEST,0,0)},0);
    let mut m=std::mem::MaybeUninit::<Msg>::zeroed();
    if unsafe{PeekMessageW(m.as_mut_ptr(),window,WM_APP_TEST,WM_APP_TEST,1)}!=0{
        assert_eq!(unsafe{m.assume_init()}.msg,WM_APP_TEST);true
    }else{false}
}
fn pump_ui_proxy(window:Raw,deadline:Instant,reader:&Peer)->usize{
    let mut ticks=0;
    while Instant::now()<deadline{
        assert!(reader.nonblocking_idle(),"stalled reader unexpectedly returned/disconnected");
        if ui_tick(window){ticks+=1;}
        thread::sleep(Duration::from_millis(10));
    }
    ticks
}
fn retire_async(window:Raw,peer:Peer)->(Duration,usize){
    // The UI proxy never waits on the exact process handle or joins a live
    // pipe thread. A bounded supervisor owns private job closure + exit proof.
    let (tx,rx)=mpsc::sync_channel(1);
    let start=Instant::now();
    let reaper=thread::spawn(move||{peer.retire();let _=tx.try_send(());});
    let mut ticks=0;
    loop{
        if ui_tick(window){ticks+=1;}
        match rx.try_recv(){
            Ok(())=>break,
            Err(mpsc::TryRecvError::Disconnected)=>panic!("owned child reaper failed"),
            Err(mpsc::TryRecvError::Empty)=>{}
        }
        assert!(start.elapsed()<Duration::from_secs(7),"reaper deadline; fixture unavailable");
        thread::sleep(Duration::from_millis(5));
    }
    while !reaper.is_finished(){
        assert!(start.elapsed()<Duration::from_secs(7));if ui_tick(window){ticks+=1;}
        thread::sleep(Duration::from_millis(5));
    }
    reaper.join().unwrap();(start.elapsed(),ticks)
}
fn parent(){
    let exe=std::env::current_exe().unwrap();
    let _image_pin:File=OpenOptions::new().read(true).share_mode(1).open(&exe).expect("pin exact current fixture image");
    let ui=Window::new();
    let mut src=Peer::launch(&exe,"--fixture-delayed-owner");
    let before=Instant::now();
    while before.elapsed()<Duration::from_millis(80){
        assert!(src.nonblocking_idle());assert_ne!(pid(unsafe{GetClipboardOwner()}),Some(src.child.id()));assert!(ui_tick(ui.0));
        thread::sleep(Duration::from_millis(5));
    }
    note("source_no_action_before_job_and_start");
    src.submit(1,0,0);let (source_pid,w)=src.reply(2,TIMEOUT);assert_eq!(source_pid,src.child.id());
    assert_eq!(pid(w as Raw),Some(source_pid));note("exact_delayed_owner_started");
    let reader=Peer::launch(&exe,"--fixture-reader");
    let before=Instant::now();
    while before.elapsed()<Duration::from_millis(80){
        assert!(reader.nonblocking_idle());assert!(src.nonblocking_idle());assert!(ui_tick(ui.0));thread::sleep(Duration::from_millis(5));
    }
    note("reader_no_render_before_start");
    reader.submit(3,source_pid,w);assert_eq!(reader.reply(5,TIMEOUT),(source_pid,w));
    assert_eq!(src.reply(4,TIMEOUT),(source_pid,w));note("actual_foreign_wm_renderformat_entered");
    let begin=Instant::now();let ticks=pump_ui_proxy(ui.0,begin+RENDER_TIMEOUT,&reader);
    assert!(ticks>=12);note("ui_message_proxy_remained_responsive");
    println!("CLIPBOARD_WORKER_MEASURE stall_window_ms={} ui_messages={ticks}",begin.elapsed().as_millis());
    let (elapsed,retire_ticks)=retire_async(ui.0,reader);assert!(elapsed<Duration::from_secs(7));assert!(retire_ticks>=1);
    println!("CLIPBOARD_WORKER_MEASURE reader_retire_ms={} ui_messages={retire_ticks}",elapsed.as_millis());
    note("timed_out_exact_reader_exit_and_pipe_eof");note("ui_proxy_during_async_retire");
    // Source still deliberately blocked. Kill only our own other job,
    // never touch Windows clipboard content unless it belongs to our fixture.
    assert_eq!(src.child.try_wait().unwrap(),None);let (elapsed,retire_ticks)=retire_async(ui.0,src);
    println!("CLIPBOARD_WORKER_MEASURE source_retire_ms={} ui_messages={retire_ticks}",elapsed.as_millis());
    assert!(retire_ticks>=1);note("exact_synthetic_source_exit");
    let until=Instant::now()+TIMEOUT;loop{if let Some(_guard)=Clip::open(ui.0){break}
        assert!(Instant::now()<until,"clipboard lock stranded after fixture exits");
        thread::sleep(Duration::from_millis(10));}
    note("no_stranded_clipboard_lock");
    // Independent copy-side containment. EmptyClipboard can enter foreign
    // WM_DESTROYCLIPBOARD; prove it with only exact synthetic owned processes.
    let mut destroy_src=Peer::launch(&exe,"--fixture-destroy-owner");
    destroy_src.submit(1,0,0);let (copy_source,copy_hwnd)=destroy_src.reply(2,TIMEOUT);
    assert_eq!(copy_source,destroy_src.child.id());assert_eq!(pid(copy_hwnd as Raw),Some(copy_source));
    let writer=Peer::launch(&exe,"--fixture-copy-writer");
    writer.submit(3,copy_source,copy_hwnd);assert_eq!(writer.reply(5,TIMEOUT),(copy_source,copy_hwnd));
    assert_eq!(destroy_src.reply(4,TIMEOUT),(copy_source,copy_hwnd));
    note("actual_foreign_wm_destroyclipboard_entered");
    let begin=Instant::now();let ticks=pump_ui_proxy(ui.0,begin+RENDER_TIMEOUT,&writer);assert!(ticks>=12);
    println!("CLIPBOARD_WORKER_MEASURE copy_stall_window_ms={} ui_messages={ticks}",begin.elapsed().as_millis());
    let (elapsed,retire_ticks)=retire_async(ui.0,writer);assert!(retire_ticks>=1);
    println!("CLIPBOARD_WORKER_MEASURE writer_retire_ms={} ui_messages={retire_ticks}",elapsed.as_millis());
    note("timed_out_exact_copy_writer_exit_and_ui_responsive");
    assert_eq!(destroy_src.child.try_wait().unwrap(),None);
    let (_,ticks)=retire_async(ui.0,destroy_src);assert!(ticks>=1);
    let end=Instant::now()+TIMEOUT;loop{if let Some(_guard)=Clip::open(ui.0){break}
        assert!(Instant::now()<end);thread::sleep(Duration::from_millis(10));}
    note("copy_stall_no_stranded_clipboard_lock");
    // Third exact child receives malformed request. No source is still alive;
    // child must exit on invalid frame without reader entry.
    let mut rejected=Peer::launch(&exe,"--fixture-reader");
    let mut bad=frame(3,rejected.generation,0,0);bad[7]=9;
    rejected.send.try_send(bad).unwrap();
    assert_eq!(unsafe{WaitForSingleObject(rejected.child.as_raw_handle(),3000)},0);
    assert_eq!(rejected.child.try_wait().unwrap().and_then(|s|s.code()),Some(0));
    assert!(matches!(rejected.replies.recv_timeout(Duration::from_secs(1)),Err(mpsc::RecvTimeoutError::Disconnected)));
    rejected.retire();note("malformed_start_no_reader_action");
    let mut stale=Peer::launch(&exe,"--fixture-reader");
    stale.send.try_send(frame(3,stale.generation^1,1,1)).unwrap();
    assert_eq!(unsafe{WaitForSingleObject(stale.child.as_raw_handle(),3000)},0);
    assert_eq!(stale.child.try_wait().unwrap().and_then(|s|s.code()),Some(0));
    assert!(matches!(stale.replies.recv_timeout(Duration::from_secs(1)),Err(mpsc::RecvTimeoutError::Disconnected)));
    stale.retire();note("stale_generation_no_reader_action");
}
pub fn run(){
    assert!(super::qualified_hosted_fixture());
    let args:Vec<_>=std::env::args().collect();
    match args.get(1).map(String::as_str){
        None=>parent(),Some("--fixture-delayed-owner")if args.len()==2=>source_child(false),Some("--fixture-destroy-owner")if args.len()==2=>source_child(true),Some("--fixture-copy-writer")if args.len()==2=>copy_writer_child(),
        Some("--fixture-reader")if args.len()==2=>reader_child(),_=>panic!("fixed synthetic roles only")
    }
}
}
#[cfg(windows)]
fn main(){hosted::run()}
