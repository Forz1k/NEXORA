//! Isolated, finite, NO cfg(test) native diagnostic. This file is not a product source.
use super::{behavior, Island, Msg, Page, Raw};
use std::{cell::{Cell,RefCell}, fs::{self,File}, io::{self,Write}, time::{Duration,Instant}, sync::atomic::{AtomicBool,Ordering}};
/*OWN_RESOURCE_ABI*/
const LABELS:[&str;13]=["scene","image_draw","ambient_fill","material","mask","gdi_flush","present","text_draw","text_measure","route_geometry","widget_miniature","graphics_create","native_wait"];
const PHASES:[&str;6]=["startup","pc_ready","pc_unavailable","widgets","aurora","teardown"];
const CALLS:usize=8192;const CYCLES:u32=3;
static CANCEL:AtomicBool=AtomicBool::new(false);
pub(super) fn cancel(){CANCEL.store(true,Ordering::Relaxed);}
unsafe extern "system" fn ctrl(evt:u32)->i32 {if evt<=2{cancel();1}else{0}}
#[link(name="kernel32")] unsafe extern "system"{fn SetConsoleCtrlHandler(f:Option<unsafe extern "system" fn(u32)->i32>,add:i32)->i32;}
thread_local!{static ACTIVE:Cell<bool>=const{Cell::new(false)};static TRACE:RefCell<Option<Trace>>=const{RefCell::new(None)};}
#[derive(Copy,Clone,Default)]struct Stat {calls:u32,inc:u64,exclusive:u64}
struct Record {p:usize,us:u64,ok:bool,progress:u32}
struct Trace{start:Instant,w:Raw,p:usize,depth:usize,child:[u64;48],stats:[[[Stat;13];2];6],late:bool,rec:Vec<Record>,overflow:bool,pc:[[u32;3];6]}
pub(super) struct Scope(Option<(Instant,usize,usize,usize,usize)>);
pub(super) fn span(t:usize)->Scope {if !ACTIVE.get(){return Scope(None)};Scope(TRACE.with_borrow_mut(|opt|opt.as_mut().map(|m|{let n=m.depth;assert!(n<m.child.len());m.child[n]=0;m.depth+=1;(Instant::now(),m.p,usize::from(m.late),n,t)})))}
impl Drop for Scope {fn drop(&mut self){if let Some((at,p,b,n,t))=self.0{let ns=at.elapsed().as_nanos() as u64;TRACE.with_borrow_mut(|a|{let m=a.as_mut().unwrap();assert_eq!(m.depth,n+1);m.depth=n;let nested=m.child[n];if n>0{m.child[n-1]+=ns}let q=&mut m.stats[p][b][t];q.calls+=1;q.inc+=ns;q.exclusive+=ns.checked_sub(nested).unwrap();});}}}
pub(super) fn frame(p:f32){TRACE.with_borrow_mut(|a|if let Some(m)=a{m.late=p>=0.9&&p<1.})}
pub(super) fn pc_meter(cpu:Option<u32>,memory:Option<(u64,u64)>){TRACE.with_borrow_mut(|o|if let Some(m)=o{let i=match (cpu,memory){(Some(2700),Some((15032385536,34359738368)))=>0,(None,None)=>1,_=>2};m.pc[m.p][i]+=1;});}
pub(super) fn present(w:Raw,ok:bool,p:f32){TRACE.with_borrow_mut(|a|if let Some(m)=a{if m.w.is_null(){let mut pid=0;assert_ne!(unsafe{GetWindowThreadProcessId(w,&mut pid)},0);assert_eq!(pid,std::process::id());m.w=w}assert_eq!(m.w,w);if m.rec.len()>=CALLS{m.overflow=true;return}m.rec.push(Record{p:m.p,us:m.start.elapsed().as_micros() as u64,ok,progress:p.to_bits()});});}
pub(super) fn power()->super::PowerView{super::PowerView{source:"Тестовый источник",battery:"Нет данных",percent:None,summary:"Синтетические данные QA".into()}}
fn phase(p:usize){TRACE.with_borrow_mut(|a|{let m=a.as_mut().unwrap();assert_eq!(m.depth,0);m.p=p;m.late=false;});}
fn resources(file:&mut File,start:Instant,p:usize,tag:&str)->io::Result<()> {let r=Resources::read();writeln!(file,"{},{tag},{},{},{},{},{},{},{},{}",PHASES[p],start.elapsed().as_micros(),r.user,r.kernel,r.ws,r.private,r.handles,r.gdi_objects,r.user_objects)?;file.flush()}
fn stopped()->bool{CANCEL.load(Ordering::Relaxed)||fs::symlink_metadata("CANCEL").map_or_else(|e|e.kind()!=io::ErrorKind::NotFound, |_|true)}
fn wait(w:Raw,stop:impl Fn()->bool, mut sample:impl FnMut()->io::Result<()>)->Result<(),u8>{let until=Instant::now()+Duration::from_secs(3);loop{
 for _ in 0..32 {let mut m:Msg=unsafe{std::mem::zeroed()};if unsafe{PeekMessageW(&mut m,w,0,0,1)}==0{break}
 if m.window!=w{return Err(10)} if matches!(m.msg,0x10|0x11|0x218|0x2b1){cancel();break}
 if m.msg==0xf || (m.msg==0x113&&m.l==0&&matches!(m.w,super::BORDER_TICK|super::MOTION_TICK)){unsafe{super::DispatchMessageW(&m)};}
 // Input, settings, foreign protocol and irrelevant posted messages are never dispatched.
 }
 if stopped(){return Err(122)} if stop(){return Ok(())} if Instant::now()>=until{return Err(11)} sample().map_err(|_|12u8)?;
 {let _s=span(12);if unsafe{MsgWaitForMultipleObjectsEx(0,std::ptr::null(),30,0x38,0)}==u32::MAX{return Err(13)}}
}}
fn files()->io::Result<(File,File,File,File)> {let d=std::env::current_dir()?;use std::os::windows::fs::MetadataExt;
 let leaf=d.file_name().and_then(|n|n.to_str()).unwrap_or("");let key=leaf.strip_prefix("NX-Island-Profile-").unwrap_or("");
 if key.len()!=32||!key.bytes().all(|c|c.is_ascii_hexdigit())||d.to_string_lossy().starts_with("\\\\")||d.ancestors().any(|a|fs::symlink_metadata(a).map_or(true,|m|m.file_attributes()&0x400!=0))||fs::read_dir(&d)?.next().is_some(){return Err(io::Error::other("not a fresh local session"))}
 Ok((File::create_new("resources.csv")?,File::create_new("presents.csv")?,File::create_new("scopes.csv")?,File::create_new("summary.csv")?))}
fn run(instrument:bool,control:u8)->Result<(),u8>{let start=Instant::now();let(mut resource,mut frames,mut scopes,mut summary)=files().map_err(|_|20u8)?;
 let duration=if control==1{4}else{100};std::thread::spawn(move||{std::thread::sleep(Duration::from_secs(duration));std::process::exit(124)});
 if unsafe{SetConsoleCtrlHandler(Some(ctrl),1)}==0{return Err(21)}
 TRACE.replace(Some(Trace{start,w:std::ptr::null_mut(),p:0,depth:0,child:[0;48],stats:[[[Stat::default();13];2];6],late:false,rec:Vec::with_capacity(CALLS),overflow:false,pc:[[0;3];6]}));ACTIVE.set(instrument);
 writeln!(resource,"phase,marker,wall_us,user_100ns,kernel_100ns,ws_bytes,private_bytes,handles,gdi,user").map_err(|_|12u8)?;
 resources(&mut resource,start,0,"begin").map_err(|_|12u8)?;if super::high_contrast(){return Err(22)}
 let island=Island::open(false).ok_or(23u8)?;let d=&island.data;let w=d.window.get();let mut pid=0;
 if unsafe{GetWindowThreadProcessId(w,&mut pid)}==0||pid!=std::process::id()||d.hook.get()!=std::ptr::null_mut()||!d.location_hook.get().is_null(){return Err(24)}
 if control==1{std::thread::sleep(Duration::from_secs(60));return Err(25)}
 if control==2{if unsafe{super::PostMessageW(w,0x10,0,0)}==0{return Err(31)}wait(w,||false,||Ok(()))?;return Err(32)}
 let endpoint=|open:bool|!d.loose.get()&&d.frame.get().is_some_and(|g|!g.morph&&g.compact()!=open)&&(!open||d.drawn.get().is_some_and(|(p,_,_)|p==d.page.get()));
 wait(w,||endpoint(false),||Ok(()))?;let dpi=d.dpi();resources(&mut resource,start,0,"end").map_err(|_|12u8)?;
 for (i,page) in [Page::Pc,Page::Pc,Page::Widgets,Page::Aurora].into_iter().enumerate(){let n=i+1;phase(n);d.page.set(page);d.origin.set(1);resources(&mut resource,start,n,"begin").map_err(|_|12u8)?;let mut next=Instant::now()+Duration::from_millis(250);
 for _ in 0..CYCLES{if n<=2{*d.pc_view.borrow_mut()=if n==1{super::pc::View::Ready(super::pc::Reading::fixture(crate::island_model::PcNumbers{cpu:Some(2700),memory:Some(nexora_telemetry::Memory{physical_total_bytes:32<<30,physical_available_bytes:18<<30}),logical:Some(24),uptime_ms:Some(9_000_000)},power()))}else{super::pc::View::Unavailable};}
 let before=TRACE.with_borrow(|a|a.as_ref().unwrap().rec.len());for open in [true,false]{if open{d.pinned.set(true);d.target()}else{d.dismiss_expansion()}
 wait(w,||endpoint(open),||{if Instant::now()>=next{resources(&mut resource,start,n,"sample")?;next=Instant::now()+Duration::from_millis(250)}Ok(())})?;}
 if d.flat.get()||d.region_failed.get()||d.private_pixel_surface()||d.pc_job.borrow().is_some()||d.media_client.borrow().is_some()||d.privacy.enabled()||d.home_system_timer.get()||d.load_timer.get()||d.has_clipboard_toast_payload()||d.behavior.get().border!=behavior::Behavior::default().border{return Err(26)}
 if !TRACE.with_borrow(|a|a.as_ref().unwrap().rec[before..].iter().any(|r|r.ok&&f32::from_bits(r.progress)>0.&&f32::from_bits(r.progress)<1.)){return Err(27)}
 }resources(&mut resource,start,n,"end").map_err(|_|12u8)?;}
 phase(5);resources(&mut resource,start,5,"begin").map_err(|_|12u8)?;drop(island);if unsafe{super::IsWindow(w)}!=0{return Err(28)}resources(&mut resource,start,5,"end").map_err(|_|12u8)?;
 ACTIVE.set(false);let m=TRACE.take().unwrap();if m.overflow||m.depth!=0{return Err(29)}
 let writeout=||->io::Result<()>{writeln!(frames,"phase,completion_us,success,progress_bits")?;for r in &m.rec{writeln!(frames,"{},{},{},{}",PHASES[r.p],r.us,u8::from(r.ok),r.progress)?;}
 writeln!(scopes,"phase,late_090_to_100,section,calls,inclusive_wall_ns,exclusive_wall_ns")?;
 for (p,name)in PHASES.iter().enumerate(){for b in 0..2{for(i,tag)in LABELS.iter().enumerate(){let s=m.stats[p][b][i];if s.calls>0{writeln!(scopes,"{name},{b},{tag},{},{},{}",s.calls,s.inc,s.exclusive)?;}}}}
 writeln!(summary,"phase,cycles,attempts,successes,gaps,p50_us,p95_us,p99_us,max_us,dpi,pc_ready_draws,pc_missing_draws,pc_unexpected_draws")?;
 for (p,route)in PHASES.iter().enumerate().skip(1).take(4){let rs:Vec<_>=m.rec.iter().filter(|r|r.p==p).collect();let ok:Vec<_>=rs.iter().filter(|r|r.ok).map(|r|r.us).collect();let mut gaps:Vec<_>=ok.windows(2).map(|w|w[1]-w[0]).collect();gaps.sort_unstable();if gaps.is_empty(){return Err(io::Error::other("no measured intervals"))}let q=|x:usize|gaps[(x*gaps.len()).div_ceil(100)-1];writeln!(summary,"{route},{CYCLES},{},{},{},{},{},{},{},{dpi},{},{},{}",rs.len(),ok.len(),gaps.len(),q(50),q(95),q(99),q(100),m.pc[p][0],m.pc[p][1],m.pc[p][2])?;}for f in [&mut frames,&mut scopes,&mut summary,&mut resource]{f.flush()?;f.sync_all()?;}Ok(())};let mut writeout=writeout;writeout().map_err(|_|12u8)?;
 if stopped(){return Err(122)}let mut mark=File::create_new("COMPLETE.txt").map_err(|_|12u8)?;writeln!(mark,"FIXTURE_COMPLETE owned_hwnd_destroyed=1 cycles_each=3 mode={}",if instrument{"numeric"}else{"counters"}).map_err(|_|12u8)?;Ok(())}
pub(crate) fn entry()->u8{let args:Vec<_>=std::env::args_os().skip(1).take(2).collect();let (ins,deadline)=match args.as_slice(){[a]if a=="--owned-synthetic-numeric"=>(true,0),[a]if a=="--owned-synthetic-counters"=>(false,0),[a]if a=="--control-watchdog"=>(false,1),[a]if a=="--control-own-close"=>(false,2),_=>return 2};std::panic::set_hook(Box::new(|_|eprintln!("fixture failed closed; no private diagnostics")));std::panic::catch_unwind(||run(ins,deadline)).map_or(30,|r|r.err().unwrap_or(0))}
