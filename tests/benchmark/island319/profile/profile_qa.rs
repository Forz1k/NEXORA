//! Explicit hosted-only profile overlay. Not part of ordinary timing or production.
//! Single owned renderer thread, numeric spans only. Inclusive/exclusive WALL time
//! is not CPU. GetProcessTimes remains the independent Resources instrument.
use std::{cell::{Cell,RefCell},fs,io::Write,path::{Path,PathBuf},process::Command,time::Instant};
#[repr(usize)]
#[derive(Clone,Copy)]
pub(super) enum Tag{Layout,LayoutMath,Frame,Dc,Dib,SurfaceRelease,Scene,Label,FontCreate,FontHit,FontMiss,Utf16,Numeric,TextMeasure,TextDraw,RouteGeometry,Gate,GraphicsCreate,GraphicsRelease,Aurora,AuroraAsset,ImageCreate,ImageDraw,ArtHit,ArtMiss,Ambient,Contour,ContourPoints,ContourColor,ContourLayer,SoftStraight,SoftBrush,SoftDraw,SegmentDraw,ContourPen,Mask,Material,Smoke,BorderBand,Present,PresentOk,Empty,Flush,AbcQuery,DrawCall,Count}
const N:usize=Tag::Count as usize;
const NAMES:[&str;N]=["layout","layout_math","frame","dc_create","dib_create","surface_release","scene","label","font_create","font_hit","font_miss","utf16","numeric","text_measure","text_draw","route_geometry","gate","graphics_create","graphics_release","aurora","aurora_asset","image_create","image_draw","art_hit","art_miss","ambient","contour","contour_points","contour_color","contour_layer","soft_straight","soft_brush","soft_draw","segment_draw","contour_pen","mask","material","smoke","border_band","update_layered_window","present_success","empty_probe","gdi_flush","abc_query","draw_call"];
#[derive(Clone,Copy,Default)]
struct Stat{calls:u64,inclusive:u128,exclusive:u128,max:u128}
struct Collector{phase:&'static str,start:Instant,children:Vec<u128>,stats:[Stat;N],bands:Box<[[Stat;N];B]>}
const B:usize=10;
const BANDS:[&str;B]=["outside","no_geometry","compact","settled","0-.25",".25-.5",".5-.75",".75-.9",".9-.98",".98-1"];
struct FrameRow{phase:&'static str,band:usize,bits:u32,rect:[i32;4],source:usize,border:bool}
thread_local!{static BAND:Cell<usize>=const{Cell::new(0)};static ROWS:RefCell<Vec<FrameRow>>=const{RefCell::new(Vec::new())};}
pub(super) struct Band(usize);
impl Drop for Band{fn drop(&mut self){BAND.set(self.0);}}
pub(super) fn frame(g:Option<super::liquid::FrameGeometry>,border:bool)->Band{
 let (b,bits,r,source)=if let Some(g)=g{let p=g.progress;assert!(p.is_finite()&&(0.0..=1.0).contains(&p));
 (if g.compact(){2}else if !g.morph{3}else if p<0.25{4}else if p<0.5{5}else if p<0.75{6}else if p<0.9{7}else if p<0.98{8}else{9},p.to_bits(),[g.panel.l,g.panel.t,g.panel.r,g.panel.b],g.source)}else{(1,0,[0;4],0)};
 ACTIVE.with_borrow(|a|{if let Some(a)=a{ROWS.with_borrow_mut(|rows|{assert!(rows.len()<20000);rows.push(FrameRow{phase:a.phase,band:b,bits,rect:r,source,border});});}});
 Band(BAND.replace(b))
}
struct Record{phase:&'static str,wall:u128,stats:[Stat;N],bands:Box<[[Stat;N];B]>}
thread_local!{static ACTIVE:RefCell<Option<Collector>>=const{RefCell::new(None)};static RECORDS:RefCell<Vec<Record>>=const{RefCell::new(Vec::new())};}
pub(super) struct Span{tag:Tag,depth:usize,start:Option<Instant>,band:usize}
pub(super) fn span(tag:Tag)->Span{
    let depth=ACTIVE.with_borrow_mut(|s|s.as_mut().map(|c|{assert!(c.children.len()<64,"bounded profile recursion");let depth=c.children.len();c.children.push(0);depth}));
    Span{tag,band:BAND.get(),depth:depth.unwrap_or(0),start:depth.map(|_|Instant::now())}
}
impl Drop for Span{fn drop(&mut self){if let Some(start)=self.start{
    let ns=start.elapsed().as_nanos();
    ACTIVE.with_borrow_mut(|s|{let c=s.as_mut().expect("profile span outlived phase");assert_eq!(c.children.len(),self.depth+1);
        let nested=c.children.pop().unwrap();if let Some(parent)=c.children.last_mut(){*parent+=ns;}
        assert!(ns>=nested,"nested wall time exceeds parent");for st in [&mut c.stats[self.tag as usize],&mut c.bands[self.band][self.tag as usize]]{st.calls+=1;st.inclusive+=ns;st.exclusive+=ns-nested;st.max=st.max.max(ns);}});
}}}
pub(super) fn count(tag:Tag){ACTIVE.with_borrow_mut(|s|{if let Some(c)=s.as_mut(){c.stats[tag as usize].calls+=1;c.bands[BAND.get()][tag as usize].calls+=1;}});}
pub(super) fn active()->bool{std::env::var("NEXORA_ISLAND_PROFILE_319").as_deref()==Ok("1")}
pub(super) fn begin(phase:&'static str){if active(){assert!(ACTIVE.replace(Some(Collector{phase,start:Instant::now(),children:Vec::with_capacity(64),stats:[Stat::default();N],bands:Box::new([[Stat::default();N];B])})).is_none());}}
pub(super) fn end(){if active(){let c=ACTIVE.take().expect("profile phase");assert!(c.children.is_empty());RECORDS.with_borrow_mut(|r|r.push(Record{phase:c.phase,wall:c.start.elapsed().as_nanos(),stats:c.stats,bands:c.bands}));}}
pub(super) fn write(out:&Path){if !active(){return;}
    // Empty spans expose profiler overhead, not a global subtraction/correction.
    begin("empty_probe");for _ in 0..10_000{drop(span(Tag::Empty));}end();
    let records=RECORDS.take();assert!(records.len()<32);
    let mut f=fs::File::create_new(out.join("profile-spans.csv")).unwrap();
    writeln!(f,"phase,section,kind,calls,inclusive_wall_ns,exclusive_wall_ns,max_inclusive_wall_ns,phase_wall_ns").unwrap();
    let mut br=std::io::BufWriter::new(fs::File::create_new(out.join("progress-bands.csv")).unwrap());
    writeln!(br,"phase,band,section,calls,inclusive_wall_ns,exclusive_wall_ns").unwrap();
    let mut fr=std::io::BufWriter::new(fs::File::create_new(out.join("frame-geometry.csv")).unwrap());
    writeln!(fr,"frame,phase,band,progress_bits,l,t,r,b,source,border").unwrap();
    for(i,row) in ROWS.take().into_iter().enumerate(){writeln!(fr,"{i},{},{},{:08x},{},{},{},{},{},{}",row.phase,BANDS[row.band],row.bits,row.rect[0],row.rect[1],row.rect[2],row.rect[3],row.source,row.border).unwrap();}
    fr.flush().unwrap();
    for r in records{for (bi,stats) in r.bands.iter().enumerate(){for(i,v) in stats.iter().enumerate(){if v.calls>0{writeln!(br,"{},{},{},{},{},{}",r.phase,BANDS[bi],NAMES[i],v.calls,v.inclusive,v.exclusive).unwrap();}}}writeln!(f,"{},phase_wall,phase,1,{},0,{},{}",r.phase,r.wall,r.wall,r.wall).unwrap();for (i,s) in r.stats.iter().enumerate(){if s.calls!=0{
        let kind=if matches!(NAMES[i],"font_hit"|"font_miss"|"art_hit"|"art_miss"|"present_success"|"draw_call"){"count"}else{"span"};
        writeln!(f,"{},{},{kind},{},{},{},{},{}",r.phase,NAMES[i],s.calls,s.inclusive,s.exclusive,s.max,r.wall).unwrap();
    }}}
    br.flush().unwrap();
}
fn git(root:&Path,args:&[&str])->String{let o=Command::new("git").current_dir(root).args(args).output().unwrap();assert!(o.status.success(),"git {args:?}");String::from_utf8(o.stdout).unwrap().trim_end().to_owned()}
pub(super) fn output()->PathBuf{
    for(k,v)in [("NEXORA_ISLAND_PROFILE_319","1"),("GITHUB_ACTIONS","true"),("GITHUB_EVENT_NAME","push"),("GITHUB_REPOSITORY","Forz1k/NEXORA"),("GITHUB_REF","refs/heads/design/island-3-1-9-measured-performance-recovery"),("RUNNER_ENVIRONMENT","github-hosted"),("RUNNER_OS","Windows"),("RUNNER_ARCH","X64"),("NEXORA_ISLAND_HOSTED_HWND","1")]{assert_eq!(std::env::var(k).as_deref(),Ok(v),"{k}");}
    let var=|k|std::env::var(k).unwrap();let tmp=PathBuf::from(var("RUNNER_TEMP"));let work=PathBuf::from(var("GITHUB_WORKSPACE"));let root=Path::new(env!("CARGO_MANIFEST_DIR")).parent().unwrap().parent().unwrap();
    let run=var("GITHUB_SHA");assert!(run.len()==40&&run.bytes().all(|c|c.is_ascii_hexdigit()));assert_eq!(git(&work,&["rev-parse","HEAD"]),run);assert!(git(&work,&["status","--porcelain=v1","--untracked-files=all"]).is_empty());
    let v=var("NEXORA_ISLAND_PERF_VARIANT");let slot=var("NEXORA_ISLAND_PERF_SLOT");assert!(matches!(slot.as_str(),"profile-ab"|"profile-ba"));
    let (head,tree)=match v.as_str(){"k"=>("e474b119d70181064c284e8b1d03305121464fd9","d2736f1043e41fd55a99d9a20d39f8bcd49598c8"),"f"=>("209b5d015b7a6e231658c9d0a91253891e5d94cf","29840dc00f0619136f404a124f953dd90235c77c"),"v316"=>("fa8a72726ecb59a65a612118d5a50139c355ebe4","dcee321372c09c169b44b8daf6d744ed903fd12b"),_=>panic!("pinned profile base only")};
    assert_eq!(git(root,&["rev-parse","HEAD"]),head);assert_eq!(git(root,&["rev-parse","HEAD^{tree}"]),tree);assert_eq!(root.canonicalize().unwrap(),tmp.join(format!("nx319-profile-source-{v}")).canonicalize().unwrap());
    let prefix="native/crates/nexora-host/src/tray/island/";
    let mut expected=vec!["M  behavior.rs","M  glass.rs","M  layer.rs","M  liquid.rs","M  mod.rs","M  morph_text.rs","M  paint.rs","M  perf_qa.rs","A  profile_qa.rs","M  typography.rs"];
    if v=="v316"{expected.extend(["M  perf_316_scope.rs","A  perf_317_scope.rs"]);}
    let mut expected:Vec<_>=expected.into_iter().map(|s|format!("{}{prefix}{}",&s[..3],&s[3..])).collect();expected.sort_by(|a,b|a[3..].cmp(&b[3..]));
    assert_eq!(git(root,&["status","--porcelain=v1","--untracked-files=all"]),expected.join("\n"),"only exact staged instrument overlay");
    let app=tmp.join(format!("nx319-profile-local-{slot}-{v}"));assert_eq!(PathBuf::from(var("LOCALAPPDATA")),app);assert!(app.is_dir()&&fs::read_dir(&app).unwrap().next().is_none());
    let out=tmp.join("nx319-profile-data").join(format!("{slot}-{v}"));fs::create_dir(&out).unwrap();println!("NX319_PROFILE_SOURCE variant={v} slot={slot} commit={head} tree={tree} run={run}");out
}
