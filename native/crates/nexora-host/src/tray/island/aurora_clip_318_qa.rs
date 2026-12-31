//! Candidate-only actual HWND parity with exact on/off clip policy.
//! Synthetic ready/unavailable only, no route dispatch, no OS DPI/HCM writes.
use super::{*,handoff318 as test};
use std::path::{Path,PathBuf};
use std::rc::Rc;
use std::fmt::Write as FmtWrite;
use crate::island_media_center::MediaLayout;

fn git(root:&Path,args:&[&str])->String{
    let output=std::process::Command::new("git").current_dir(root).args(args).output().unwrap();
    assert!(output.status.success());String::from_utf8(output.stdout).unwrap().trim_end().to_owned()
}
fn scope()->PathBuf{
    for(k,v)in [("GITHUB_ACTIONS","true"),("GITHUB_EVENT_NAME","push"),("GITHUB_REPOSITORY","Forz1k/NEXORA"),
        ("GITHUB_REF","refs/heads/design/island-3-1-8-visual-performance"),("RUNNER_ENVIRONMENT","github-hosted"),
        ("RUNNER_OS","Windows"),("RUNNER_ARCH","X64"),("NEXORA_ISLAND_HOSTED_HWND","1"),("NEXORA_V318_AURORA_CLIP","1")]{
        assert_eq!(std::env::var(k).as_deref(),Ok(v),"{k}");
    }
    let root=Path::new(env!("CARGO_MANIFEST_DIR")).parent().unwrap().parent().unwrap();
    let ws=PathBuf::from(std::env::var_os("GITHUB_WORKSPACE").unwrap());
    assert_eq!(root.canonicalize().unwrap(),ws.canonicalize().unwrap());
    let head=git(root,&["rev-parse","HEAD"]);let tree=git(root,&["rev-parse","HEAD^{tree}"]);
    assert_eq!(head,std::env::var("GITHUB_SHA").unwrap());assert_eq!(head.len(),40);
    assert!(git(root,&["status","--porcelain=v1","--untracked-files=all"]).is_empty());
    let temp=PathBuf::from(std::env::var_os("RUNNER_TEMP").unwrap());
    let profile=temp.join("nx318-aurora-clip-profile");
    assert_eq!(profile,PathBuf::from(std::env::var_os("LOCALAPPDATA").unwrap()));
    assert!(std::fs::read_dir(profile).unwrap().next().is_none());
    let out=temp.join("nx318-aurora-clip-raw");
    std::fs::create_dir(&out).expect("fresh exact clip output");
    println!("NX318_AURORA_CLIP_SOURCE head={head} tree={tree} providers=OFF desktop=NOT_CAPTURED");
    out
}
// Pure route-lifetime fixture. No Studio process, no IPC, no keyboard input or
// navigation action; a dispatch is an error rather than simulated success.
struct Ready;
impl StudioRoute for Ready{
    fn request_aurora(&self)->RouteResult{panic!("fixture must not dispatch Aurora")}
    fn request_widgets(&self)->RouteResult{panic!("fixture must not dispatch Widgets")}
    fn notes_fence(&self)->Option<NotesFence>{None}
    fn request_notes(&self,_:&NotesFence)->RouteResult{panic!("fixture must not dispatch Notes")}
}
#[derive(Clone,Copy)]
struct Scenario{name:&'static str,width:i32,scale:u32,theme:u8,ready:bool,hc:bool,reduced:bool}
fn arm(d:&Data,c:Scenario,off:bool)->(test::Record,Vec<Vec<u32>>){
    let paint=||{
        test::controlled_hcm(None);d.system_reduced.set(false);
        test::seed(d,test::Case{name:c.name,width:c.width,scale:c.scale,theme:c.theme,
            ..test::route(c.name,Page::Aurora,MediaLayout::CoverOnly,1)});
        // Keep real broad and character illumination while fixing its phase
        // through established energy semantics. No clock edit or OS preference.
        d.set_living(behavior::Living{ambient:50,cursor:0,energy:true,micro:false,..Default::default()});
        d.set_behavior(behavior::Behavior{magnet:0,border:0,brightness:78,glow:66,..Default::default()});
        assert_eq!(d.ambient_phase(Instant::now()),0.);
        d.aurora_result.set(RouteResult::Ready);
        let mut rec=test::Record::new();let mut pixels=vec![];
        if c.hc||c.reduced {
            test::controlled_hcm(Some(c.hc));d.system_reduced.set(c.reduced);
            // Real accessibility endpoint path, never manufacture unsupported
            // motion while HCM or Reduce Motion is active.
            d.qa_morph_progress.set(None);d.pinned.set(true);d.target();d.paint_layout(true);
            assert!(!d.frame.get().unwrap().morph&&!d.border_timer.get());
            rec.capture(d,"restricted-expanded","settled",0);pixels.push(rec.stream.last.clone());
            d.dismiss_expansion();d.paint_layout(true);
            assert!(d.frame.get().unwrap().compact()&&!d.border_timer.get());
            rec.capture(d,"restricted-compact","compact",0);pixels.push(rec.stream.last.clone());
        }else{
            let phases=[0.1,0.25,0.5,0.75,0.90,0.98,0.995,1.];
            for opening in [true,false]{
                for i in 0..phases.len(){
                    let p=phases[if opening{i}else{phases.len()-1-i}];
                    test::exact(d,p,opening);
                    rec.capture(d,"clip-pair",if opening{"open"}else{"close"},0);
                    pixels.push(rec.stream.last.clone());
                }
            }
        }
        // Cache policy remains authoritative after endpoint.
        test::controlled_hcm(None);d.system_reduced.set(false);
        test::exact(d,1.,true);assert!(d.aurora_motion_art.borrow().is_none());
        d.qa_morph_progress.set(None);d.no_motion.set(true);d.dismiss_expansion();
        assert!(d.aurora_motion_art.borrow().is_none());
        (rec,pixels)
    };
    if off{super::super::morph_text::without_material_clip(paint)}else{paint()}
}
#[test]
#[ignore="exact hosted candidate, independent Aurora material clip byte parity"]
fn owned_aurora_clip_parity(){
    let out=scope();let _reset=test::FixtureReset;
    let scenarios=[
        Scenario{name:"default96-ready",width:0,scale:100,theme:0,ready:true,hc:false,reduced:false},
        Scenario{name:"340-96-unavailable",width:340,scale:100,theme:1,ready:false,hc:false,reduced:false},
        Scenario{name:"340-120-ready",width:340,scale:125,theme:2,ready:true,hc:false,reduced:false},
        Scenario{name:"640-144-unavailable",width:640,scale:150,theme:3,ready:false,hc:false,reduced:false},
        Scenario{name:"340-168-ready",width:340,scale:175,theme:0,ready:true,hc:false,reduced:false},
        Scenario{name:"640-192-unavailable",width:640,scale:200,theme:1,ready:false,hc:false,reduced:false},
        Scenario{name:"640-96-pure",width:640,scale:100,theme:4,ready:true,hc:false,reduced:false},
        Scenario{name:"controlled-hcm",width:340,scale:125,theme:0,ready:false,hc:true,reduced:false},
        Scenario{name:"controlled-reduced",width:640,scale:100,theme:0,ready:true,hc:false,reduced:true},
    ];
    let mut total=0;let mut bad=0;let mut rowlog=String::from("case,frame_id,metadata_equal,pixels,changed\n");
    let pc_before=pc::acquisition_count();
    for c in scenarios{
        let route:Rc<dyn StudioRoute>=Rc::new(Ready);
        let island=Island::open_with_studio_route(false,c.ready.then(||Rc::downgrade(&route))).expect("own synthetic HWND");
        let d=&island.data;
        assert_eq!(unsafe{GetDpiForWindow(d.window.get())},96);
        assert_eq!(d.studio_route.as_ref().is_some_and(|route|route.strong_count()!=0),c.ready);
        d.reference_clock.set(Some([2026,12,3,30,22,48,0,0]));
        let (normal,a)=arm(d,c,false);
        let (bypass,b)=arm(d,c,true);
        assert_eq!(a.len(),b.len());assert_eq!(a.len(),if c.hc||c.reduced{2}else{16});
        for (i,(a,b)) in a.iter().zip(&b).enumerate(){
            // Exclude only acquisition time; dimensions, phase, scale,
            // semantic control stamp, HCM/reduced state all remain exact.
            let equal_meta=normal.rows[i].split_once(',').unwrap().1==bypass.rows[i].split_once(',').unwrap().1;
            let changed=if a.len()==b.len(){a.iter().zip(b).filter(|(x,y)|x!=y).count()}else{a.len().max(b.len())};
            bad+=usize::from(!equal_meta||changed!=0);total+=1;
            writeln!(rowlog,"{},{i},{},{},{}",c.name,u8::from(equal_meta),a.len(),changed).unwrap();
        }
        let folder=out.join(c.name);std::fs::create_dir(&folder).unwrap();
        normal.finish(&folder.join("clip-on"));bypass.finish(&folder.join("clip-off"));
        assert!(d.media_client.borrow().is_none()&&!d.has_clipboard_toast_payload()&&d.pc_job.borrow().is_none());
    }
    let mut f=std::fs::OpenOptions::new().write(true).create_new(true).open(out.join("results.csv")).unwrap();
    std::io::Write::write_all(&mut f,rowlog.as_bytes()).unwrap();
    assert_eq!(pc::acquisition_count(),pc_before);
    println!("NX318_AURORA_CLIP_PARITY pairs={total} differing={bad} providers=OFF desktop=NOT_CAPTURED OS_DPI=96 controlled_only");
    assert_eq!(total,116);assert_eq!(bad,0,"actual owned native BGRA differs with material clip");
}
