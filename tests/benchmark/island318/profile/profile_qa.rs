//! Explicit hosted-only profile overlay. Not part of ordinary timing or production.
//! Single owned renderer thread, numeric spans only. Inclusive/exclusive WALL time
//! is not CPU. GetProcessTimes remains the independent Resources instrument.
use std::{cell::RefCell,fs,io::Write,path::{Path,PathBuf},process::Command,time::Instant};
#[repr(usize)]
#[derive(Clone,Copy)]
pub(super) enum Tag{Layout,LayoutMath,Frame,Dc,Dib,SurfaceRelease,Scene,Label,FontCreate,FontHit,FontMiss,Utf16,Numeric,TextMeasure,TextDraw,RouteGeometry,Gate,GraphicsCreate,GraphicsRelease,Aurora,AuroraAsset,ImageCreate,ImageDraw,ArtHit,ArtMiss,Ambient,Contour,ContourPoints,ContourColor,ContourLayer,SoftStraight,SoftBrush,SoftDraw,SegmentDraw,ContourPen,Mask,Material,Smoke,BorderBand,Present,PresentOk,Empty,Count}
const N:usize=Tag::Count as usize;
const NAMES:[&str;N]=["layout","layout_math","frame","dc_create","dib_create","surface_release","scene","label","font_create","font_hit","font_miss","utf16","numeric","text_measure","text_draw","route_geometry","gate","graphics_create","graphics_release","aurora","aurora_asset","image_create","image_draw","art_hit","art_miss","ambient","contour","contour_points","contour_color","contour_layer","soft_straight","soft_brush","soft_draw","segment_draw","contour_pen","mask","material","smoke","border_band","update_layered_window","present_success","empty_probe"];
#[derive(Clone,Copy,Default)]
struct Stat{calls:u64,inclusive:u128,exclusive:u128,max:u128}
struct Collector{phase:&'static str,start:Instant,children:Vec<u128>,stats:[Stat;N]}
struct Record{phase:&'static str,wall:u128,stats:[Stat;N]}
thread_local!{static ACTIVE:RefCell<Option<Collector>>=const{RefCell::new(None)};static RECORDS:RefCell<Vec<Record>>=const{RefCell::new(Vec::new())};}
pub(super) struct Span{tag:Tag,depth:usize,start:Option<Instant>}
pub(super) fn span(tag:Tag)->Span{
    let depth=ACTIVE.with_borrow_mut(|s|s.as_mut().map(|c|{assert!(c.children.len()<64,"bounded profile recursion");let depth=c.children.len();c.children.push(0);depth}));
    Span{tag,depth:depth.unwrap_or(0),start:depth.map(|_|Instant::now())}
}
impl Drop for Span{fn drop(&mut self){if let Some(start)=self.start{
    let ns=start.elapsed().as_nanos();
    ACTIVE.with_borrow_mut(|s|{let c=s.as_mut().expect("profile span outlived phase");assert_eq!(c.children.len(),self.depth+1);
        let nested=c.children.pop().unwrap();if let Some(parent)=c.children.last_mut(){*parent+=ns;}
        let st=&mut c.stats[self.tag as usize];st.calls+=1;st.inclusive+=ns;st.exclusive+=ns.saturating_sub(nested);st.max=st.max.max(ns);});
}}}
pub(super) fn count(tag:Tag){ACTIVE.with_borrow_mut(|s|{if let Some(c)=s.as_mut(){c.stats[tag as usize].calls+=1;}});}
pub(super) fn active()->bool{std::env::var("NEXORA_ISLAND_PROFILE_318").as_deref()==Ok("1")}
pub(super) fn begin(phase:&'static str){if active(){assert!(ACTIVE.replace(Some(Collector{phase,start:Instant::now(),children:Vec::with_capacity(64),stats:[Stat::default();N]})).is_none());}}
pub(super) fn end(){if active(){let c=ACTIVE.take().expect("profile phase");assert!(c.children.is_empty());RECORDS.with_borrow_mut(|r|r.push(Record{phase:c.phase,wall:c.start.elapsed().as_nanos(),stats:c.stats}));}}
pub(super) fn write(out:&Path){if !active(){return;}
    // Empty spans expose profiler overhead, not a global subtraction/correction.
    begin("empty_probe");for _ in 0..10_000{drop(span(Tag::Empty));}end();
    let records=RECORDS.take();assert!(records.len()<32);
    let mut f=fs::File::create_new(out.join("profile-spans.csv")).unwrap();
    writeln!(f,"phase,section,kind,calls,inclusive_wall_ns,exclusive_wall_ns,max_inclusive_wall_ns,phase_wall_ns").unwrap();
    for r in records{writeln!(f,"{},phase_wall,phase,1,{},0,{},{}",r.phase,r.wall,r.wall,r.wall).unwrap();for (i,s) in r.stats.iter().enumerate(){if s.calls!=0{
        let kind=if matches!(NAMES[i],"font_hit"|"font_miss"|"art_hit"|"art_miss"|"present_success"){"count"}else{"span"};
        writeln!(f,"{},{},{kind},{},{},{},{},{}",r.phase,NAMES[i],s.calls,s.inclusive,s.exclusive,s.max,r.wall).unwrap();
    }}}
}
fn git(root:&Path,args:&[&str])->String{let o=Command::new("git").current_dir(root).args(args).output().unwrap();assert!(o.status.success(),"git {args:?}");String::from_utf8(o.stdout).unwrap().trim_end().to_owned()}
pub(super) fn output()->PathBuf{
    for(k,v)in [("NEXORA_ISLAND_PROFILE_318","1"),("GITHUB_ACTIONS","true"),("GITHUB_EVENT_NAME","push"),("GITHUB_REPOSITORY","Forz1k/NEXORA"),("GITHUB_REF","refs/heads/design/island-3-1-8-visual-performance"),("RUNNER_ENVIRONMENT","github-hosted"),("RUNNER_OS","Windows"),("RUNNER_ARCH","X64"),("NEXORA_ISLAND_HOSTED_HWND","1")]{assert_eq!(std::env::var(k).as_deref(),Ok(v),"{k}");}
    let var=|k|std::env::var(k).unwrap();let tmp=PathBuf::from(var("RUNNER_TEMP"));let work=PathBuf::from(var("GITHUB_WORKSPACE"));let root=Path::new(env!("CARGO_MANIFEST_DIR")).parent().unwrap().parent().unwrap();
    let run=var("GITHUB_SHA");assert!(run.len()==40&&run.bytes().all(|c|c.is_ascii_hexdigit()));assert_eq!(git(&work,&["rev-parse","HEAD"]),run);assert!(git(&work,&["status","--porcelain=v1","--untracked-files=all"]).is_empty());
    let v=var("NEXORA_ISLAND_PERF_VARIANT");let slot=var("NEXORA_ISLAND_PERF_SLOT");assert!(matches!(slot.as_str(),"profile-ab"|"profile-ba"));
    let (head,tree)=match v.as_str(){"f"=>("209b5d015b7a6e231658c9d0a91253891e5d94cf","29840dc00f0619136f404a124f953dd90235c77c"),"v316"=>("fa8a72726ecb59a65a612118d5a50139c355ebe4","dcee321372c09c169b44b8daf6d744ed903fd12b"),_=>panic!("pinned profile base only")};
    assert_eq!(git(root,&["rev-parse","HEAD"]),head);assert_eq!(git(root,&["rev-parse","HEAD^{tree}"]),tree);assert_eq!(root.canonicalize().unwrap(),tmp.join(format!("nx318-profile-source-{v}")).canonicalize().unwrap());
    let prefix="native/crates/nexora-host/src/tray/island/";
    let mut expected=vec!["M  behavior.rs","M  glass.rs","M  layer.rs","M  liquid.rs","M  mod.rs","M  morph_text.rs","M  paint.rs","M  perf_qa.rs","A  profile_qa.rs","M  typography.rs"];
    if v=="v316"{expected.extend(["M  perf_316_scope.rs","A  perf_317_scope.rs"]);}
    let mut expected:Vec<_>=expected.into_iter().map(|s|format!("{}{prefix}{}",&s[..3],&s[3..])).collect();expected.sort_by(|a,b|a[3..].cmp(&b[3..]));
    assert_eq!(git(root,&["status","--porcelain=v1","--untracked-files=all"]),expected.join("\n"),"only exact staged instrument overlay");
    let app=tmp.join(format!("nx318-profile-local-{slot}-{v}"));assert_eq!(PathBuf::from(var("LOCALAPPDATA")),app);assert!(app.is_dir()&&fs::read_dir(&app).unwrap().next().is_none());
    let out=tmp.join("nx318-profile-data").join(format!("{slot}-{v}"));fs::create_dir(&out).unwrap();println!("NX318_PROFILE_SOURCE variant={v} slot={slot} commit={head} tree={tree} run={run}");out
}
