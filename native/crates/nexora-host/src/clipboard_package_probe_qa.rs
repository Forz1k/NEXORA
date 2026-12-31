//! Hosted synthetic package fixture. Uses production StudioPackage validation
//! and dormant fixed-path launcher, never registers a product CLI or reads clipboard.
#![deny(unsafe_op_in_unsafe_fn)]
#[cfg(windows)]
mod island_model{pub(crate) mod clipboard;}
#[cfg(windows)]
#[path="tray/package.rs"]
mod package;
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
mod hosted{
use super::package::StudioPackage;
use crate::island_model::clipboard::History;
use std::ffi::c_void;
use std::io::{Read,Write};
use std::os::windows::{io::{AsRawHandle,FromRawHandle,OwnedHandle},process::CommandExt};
use std::process::{Child,Command,Stdio};
use std::ptr::{null,null_mut};
use std::sync::mpsc;
use std::thread;
use std::time::Duration;
type Raw=*mut c_void;
const LEN:usize=56;
const WAIT:Duration=Duration::from_secs(3);
#[repr(C)]
#[derive(Default)]
struct Basic{process_time:i64,job_time:i64,flags:u32,min_ws:usize,max_ws:usize,active:u32,affinity:usize,priority:u32,schedule:u32}
#[repr(C)]
#[derive(Default)]
struct Extended{basic:Basic,io:[u64;6],process_limit:usize,job_limit:usize,peak_process:usize,peak_job:usize}
#[repr(C)]
struct ProcessEntry{size:u32,usage:u32,pid:u32,heap:usize,module:u32,threads:u32,parent:u32,priority:i32,flags:u32,exe:[u16;260]}
#[link(name="kernel32")]
unsafe extern "system"{
    fn CreateJobObjectW(attributes:Raw,name:*const u16)->Raw;
    fn SetInformationJobObject(job:Raw,class:i32,info:*const Extended,size:u32)->i32;
    fn AssignProcessToJobObject(job:Raw,process:Raw)->i32;
    fn IsProcessInJob(process:Raw,job:Raw,result:*mut i32)->i32;
    fn WaitForSingleObject(h:Raw,ms:u32)->u32;
    fn GetProcessTimes(h:Raw,c:*mut[u32;2],e:*mut[u32;2],k:*mut[u32;2],u:*mut[u32;2])->i32;
    fn GetCurrentProcess()->Raw;
    fn GetStdHandle(which:u32)->Raw;
    fn GetFileType(h:Raw)->u32;
    fn GetNamedPipeServerProcessId(h:Raw,pid:*mut u32)->i32;
    fn GetNamedPipeClientProcessId(h:Raw,pid:*mut u32)->i32;
    fn CreateToolhelp32Snapshot(flags:u32,pid:u32)->Raw;
    fn Process32FirstW(snapshot:Raw,entry:*mut ProcessEntry)->i32;
    fn Process32NextW(snapshot:Raw,entry:*mut ProcessEntry)->i32;
    fn OpenProcess(access:u32,inherit:i32,pid:u32)->Raw;
    fn QueryFullProcessImageNameW(h:Raw,flags:u32,path:*mut u16,len:*mut u32)->i32;
}
#[link(name="bcrypt")]
unsafe extern "system"{fn BCryptGenRandom(algorithm:Raw,buffer:*mut u8,length:u32,flags:u32)->i32;}
fn note(s:&str){println!("CLIPBOARD_PACKAGE_PASS {s}")}
fn owned(h:Raw)->Option<OwnedHandle>{
    if h.is_null()||h.addr()==usize::MAX{None}else{Some(unsafe{OwnedHandle::from_raw_handle(h)})}
}
fn generation(h:Raw)->Option<u64>{
    let (mut c,mut e,mut k,mut u)=([0;2],[0;2],[0;2],[0;2]);
    if unsafe{GetProcessTimes(h,&mut c,&mut e,&mut k,&mut u)}==0{return None}
    let g=(u64::from(c[1])<<32)|u64::from(c[0]);(g!=0).then_some(g)
}
fn os_parent()->Option<u32>{
    let ss=owned(unsafe{CreateToolhelp32Snapshot(2,0)})?;
    let mut e=ProcessEntry{size:size_of::<ProcessEntry>() as u32,usage:0,pid:0,heap:0,module:0,threads:0,parent:0,priority:0,flags:0,exe:[0;260]};
    let mut more=unsafe{Process32FirstW(ss.as_raw_handle(),&mut e)};
    for _ in 0..65536{
        if more==0{return None}
        if e.pid==std::process::id(){return (e.parent!=0).then_some(e.parent)}
        more=unsafe{Process32NextW(ss.as_raw_handle(),&mut e)};
    }
    None
}
fn image(h:Raw)->Option<String>{
    let mut v=[0u16;1024];let mut n=v.len() as u32;
    if unsafe{QueryFullProcessImageNameW(h,0,v.as_mut_ptr(),&mut n)}==0||n==0||n as usize>=v.len(){return None}
    String::from_utf16(&v[..n as usize]).ok()
}
struct Job(OwnedHandle);
impl Job{
    fn assigned(child:&mut Child,active:u32)->Option<Self>{
        assert_eq!(size_of::<Extended>(),144);assert_eq!(std::mem::offset_of!(Basic,flags),16);
        let handle=owned(unsafe{CreateJobObjectW(null_mut(),null())})?;
        let mut limits=Extended::default();limits.basic.flags=0x2008;limits.basic.active=active;
        if unsafe{SetInformationJobObject(handle.as_raw_handle(),9,&limits,size_of::<Extended>() as u32)}==0{return None}
        if unsafe{AssignProcessToJobObject(handle.as_raw_handle(),child.as_raw_handle())}==0{return None}
        let mut attached=0;
        if unsafe{IsProcessInJob(child.as_raw_handle(),handle.as_raw_handle(),&mut attached)}==0||attached==0{return None}
        Some(Self(handle))
    }
}
fn frame(op:u8,parent:u32,pg:u64,cg:u64,epoch:u64,nonce:[u8;16])->[u8;LEN]{
    let mut b=[0;LEN];b[..4].copy_from_slice(b"NXCP");b[4]=1;b[5]=op;
    b[8..12].copy_from_slice(&parent.to_le_bytes());
    b[16..24].copy_from_slice(&pg.to_le_bytes());b[24..32].copy_from_slice(&cg.to_le_bytes());
    b[32..40].copy_from_slice(&epoch.to_le_bytes());b[40..].copy_from_slice(&nonce);b
}
fn probe_child()->u8{
    // Handshake-only: not a product entrypoint and no clipboard API in this binary.
    // Parent image, generation and pipe checks gate an echo of a fresh challenge,
    // not authority to capture. A process merely passing the flag isn't enough.
    let me=unsafe{GetCurrentProcess()};
    let mut in_job=0;if unsafe{IsProcessInJob(me,null_mut(),&mut in_job)}==0||in_job==0{return 2}
    if unsafe{GetFileType(GetStdHandle(-10i32 as u32))}!=3||unsafe{GetFileType(GetStdHandle(-11i32 as u32))}!=3{return 2}
    let Some(parent)=os_parent()else{return 2};
    for which in [-10i32,-11i32]{
        let pipe=unsafe{GetStdHandle(which as u32)};let mut server=0;let mut client=0;
        let s_ok=unsafe{GetNamedPipeServerProcessId(pipe,&mut server)}!=0;
        let c_ok=unsafe{GetNamedPipeClientProcessId(pipe,&mut client)}!=0;
        if !s_ok||!c_ok||server!=parent||client!=parent{return 2}
    }
    let Some(_handle)=owned(unsafe{OpenProcess(0x0010_1000,0,parent)})else{return 2};
    let h=_handle.as_raw_handle();let Ok(exe)=std::env::current_exe()else{return 2};
    if !image(h).is_some_and(|p|p.eq_ignore_ascii_case(&exe.to_string_lossy()))
        ||unsafe{WaitForSingleObject(h,0)}!=258{return 2}
    let (Some(pg),Some(cg))=(generation(h),generation(me))else{return 2};
    let mut b=[0;LEN];if std::io::stdin().read_exact(&mut b).is_err(){return 2}
    let epoch=u64::from_le_bytes(b[32..40].try_into().unwrap());let nonce:[u8;16]=b[40..].try_into().unwrap();
    if epoch==0||nonce==[0;16]||b!=frame(1,parent,pg,cg,epoch,nonce){return 2}
    let ack=frame(0x81,parent,pg,cg,epoch,nonce);
    if std::io::stdout().write_all(&ack).and_then(|_|std::io::stdout().flush()).is_err(){return 2}
    0
}
fn owned_launch(mut child:Child,h:&History){
    let Some(job)=Job::assigned(&mut child,1)else{let _=child.kill();panic!("assign before START")};
    let cg=generation(child.as_raw_handle()).unwrap();let pg=generation(unsafe{GetCurrentProcess()}).unwrap();
    let mut nonce=[0u8;16];assert!(unsafe{BCryptGenRandom(null_mut(),nonce.as_mut_ptr(),16,2)}>=0);assert_ne!(nonce,[0;16]);
    let permit=h.launch_permit().unwrap();let frame1=frame(1,std::process::id(),pg,cg,permit.epoch(),nonce);
    let mut input=child.stdout.take().unwrap();let mut output=child.stdin.take().unwrap();
    let (tx,rx)=mpsc::sync_channel(1);
    let reader=thread::spawn(move||{let mut b=[0;LEN];let result=input.read_exact(&mut b).map(|_|b);let _=tx.try_send(result);});
    // Gate: no frame emitted until private Job assignment. Child does not
    // access any clipboard or content; expected bounded echo only.
    output.write_all(&frame1).unwrap();output.flush().unwrap();drop(output);
    let ack=rx.recv_timeout(WAIT).expect("probe handshake deadline").unwrap();
    assert_eq!(ack,frame(0x81,std::process::id(),pg,cg,permit.epoch(),nonce));
    assert_eq!(unsafe{WaitForSingleObject(child.as_raw_handle(),3000)},0);
    assert_eq!(child.try_wait().unwrap().and_then(|s|s.code()),Some(0));
    assert!(reader.is_finished()||{thread::sleep(Duration::from_millis(20));reader.is_finished()});
    reader.join().unwrap();drop(job.0);note("actual_package_native_child_pipe_origin_generation_nonce_and_exit");
}
fn launcher(owner:u32,identity:&str,negative:bool)->u8{
    let mut start=[0u8;8];if std::io::stdin().read_exact(&mut start).is_err()||start!=*b"NXPKGQA1"{return 2}
    let proved=StudioPackage::from_parent(owner,identity);
    if negative{assert!(proved.is_err());note("actual_package_identity_or_tree_rejected");return 0}
    let package=proved.expect("actual package validator");
    let mut history=History::default();assert!(history.launch_permit().is_none());note("default_disabled_no_launch_permit");
    let path=std::env::current_exe().unwrap().to_string_lossy().to_string();
    assert!(history.opt_in(vec![path],vec![],5,Duration::from_secs(30)));
    let permit=history.launch_permit().unwrap();
    // Inject an unmanifested *synthetic fixture* file after validator and
    // before launch; launcher must still reject due to closed-tree recheck.
    let folder=std::env::current_exe().unwrap().parent().unwrap().parent().unwrap().to_owned();
    let rogue=folder.join("unmanifested-fixture.tmp");
    std::fs::write(&rogue,b"owned synthetic extra").unwrap();
    assert!(package.clipboard_native_probe(&permit).is_err());
    std::fs::remove_file(&rogue).unwrap();note("closed_tree_recheck_at_launch");
    let child=package.clipboard_native_probe(&permit).expect("fixed pinned native path");
    owned_launch(child,&history);
    // Package lives until after probe exits, preserving original manifest/file pins.
    history.pause(true);assert!(history.launch_permit().is_none());note("pause_revokes_launch_permit");
    0
}
fn parent(identity:&str,negative:bool)->u8{
    let exe=std::env::current_exe().unwrap();let native=exe.parent().unwrap().join("native-runtime").join("nexora-host.exe");
    // Direct worker flag from WPF-named fixture parent must fail, regardless of
    // private pipe setup. No handshake/data can be accepted.
    if !negative{
        let status=Command::new(&native).arg("--owned-clipboard-probe-v1").stdin(Stdio::null()).stdout(Stdio::null()).stderr(Stdio::null()).creation_flags(0x08000000).status().unwrap();
        assert_eq!(status.code(),Some(2));note("direct_probe_flag_without_native_parent_pipes_rejected");
    }
    let mut c=Command::new(native).arg("--fixture-validated-launcher").arg(std::process::id().to_string()).arg(identity).arg(if negative{"negative"}else{"positive"}).stdin(Stdio::piped()).spawn().unwrap();
    let Some(job)=Job::assigned(&mut c,2)else{let _=c.kill();panic!("launcher job")};
    // Outer fixture job owns launcher plus at most one nested probe.
    // Exact probe gets its own one-process job before handshake.
    let _job=job;
    c.stdin.take().unwrap().write_all(b"NXPKGQA1").unwrap();
    assert_eq!(unsafe{WaitForSingleObject(c.as_raw_handle(),10000)},0);
    assert_eq!(c.try_wait().unwrap().and_then(|s|s.code()),Some(0));0
}
fn real_worker_parent(identity:&str)->u8{
    let exe=std::env::current_exe().unwrap();let native=exe.parent().unwrap().join("native-runtime").join("nexora-host.exe");
    let status=Command::new(&native).arg("--owned-clipboard-worker-v1").stdin(Stdio::null()).stdout(Stdio::null()).stderr(Stdio::null()).creation_flags(0x08000000).status().unwrap();
    assert_eq!(status.code(),Some(2));note("actual_product_direct_worker_flag_rejected");
    let mut c=Command::new(native).arg("--qa-clipboard-package-worker").arg(std::process::id().to_string()).arg(identity).stdin(Stdio::piped()).spawn().unwrap();
    let Some(job)=Job::assigned(&mut c,2)else{let _=c.kill();panic!("launcher job")};
    let _job=job; c.stdin.take().unwrap().write_all(b"NXPKGQA1").unwrap();
    assert_eq!(unsafe{WaitForSingleObject(c.as_raw_handle(),60000)},0);
    assert_eq!(c.try_wait().unwrap().and_then(|s|s.code()),Some(0));note("actual_product_host_package_worker_exit");0
}
pub fn run()->u8{
    assert!(super::qualified_hosted_fixture());
    let a:Vec<_>=std::env::args().collect();
    match a.as_slice(){
        [_,flag]if flag=="--owned-clipboard-probe-v1"=>probe_child(),
        [_,flag,identity,mode]if flag=="--fixture-package-parent"&&matches!(mode.as_str(),"positive"|"negative")=>parent(identity,mode=="negative"),
        [_,flag,identity]if flag=="--fixture-real-worker-parent"=>real_worker_parent(identity),
        [_,flag,pid,identity,mode]if flag=="--fixture-validated-launcher"&&matches!(mode.as_str(),"positive"|"negative")=>launcher(pid.parse().unwrap(),identity,mode=="negative"),
        _=>2
    }
}
}
#[cfg(windows)]
fn main()->std::process::ExitCode{std::process::ExitCode::from(hosted::run())}
