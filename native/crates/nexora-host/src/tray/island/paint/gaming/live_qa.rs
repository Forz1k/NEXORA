// Only an ignored test binary on an explicitly scoped hosted runner. Never grant WM_PRINT access to real data.
use super::{Canvas,Raw,SendMessageW};
use super::super::{GetClientRect,Rect};
use super::super::super::{Island,Page,GetForegroundWindow,IsWindow,gaming_snapshot,pc,behavior};
use std::io::Write;
use std::path::Path;
#[link(name="gdi32")]
unsafe extern "system" {fn GdiFlush()->i32;}
fn snapshot(fps:u16,kind:u8)->gaming_snapshot::Snapshot{
    let now=unsafe{super::super::GetTickCount64()};assert!(now>2000);
    let mut b=[0;56];b[..4].copy_from_slice(b"NXG1");b[4]=2;b[5]=1;b[6]=kind;b[8]=1;
    b[16..24].copy_from_slice(&now.to_le_bytes());b[24..28].copy_from_slice(&412u32.to_le_bytes());
    b[28..30].copy_from_slice(&fps.to_le_bytes());b[32..40].copy_from_slice(&now.to_le_bytes());
    b[40..48].copy_from_slice(&now.to_le_bytes());b[48..50].copy_from_slice(&100u16.to_le_bytes());
    b[50..52].copy_from_slice(&(if kind==2{100u16}else{300}).to_le_bytes());
    b[52..56].copy_from_slice(&(1_000_000u32/u32::from(fps)).to_le_bytes());
    gaming_snapshot::read_one(&mut &b[..],0,||now).unwrap().1.unwrap()
}
fn capture(island:&Island,path:&Path)->(i32,i32){
    let d=&island.data;let hwnd=d.window.get();assert_eq!(hwnd,island.data.window.get());let mut r=Rect::default();
    assert_ne!(unsafe{GetClientRect(hwnd,&mut r)},0);assert!((32..=1200).contains(&r.r)&&(12..=550).contains(&r.b));
    assert!(d.reference_scene());assert!(!d.media_enabled.get());assert!(!d.privacy.enabled());
    // Geometry from the actual layout and its own DPI/work-area mapping, not a percent of bounding box.
    let width=d.logical(r.r);
    let (x0,y0,x1,y1)=if d.curve.get().to==0.{
        let c=d.compact_layout(width).core;let (left,_,end)=super::super::live_game_lanes(c,false);
        (left,c.t+3,end,c.b-3)
    }else{
        assert!(!super::scene::narrow(width),"EC5 wide frame strip is the intended test screen");
        (30,244,width-30,270)
    };
    let lane=[d.dip(x0),d.dip(d.fit_y(y0)),d.dip(x1),d.dip(d.fit_y(y1))];
    assert!(lane[0]>=0 && lane[1]>=0 && lane[2]<=r.r && lane[3]<=r.b && lane[2]>lane[0] && lane[3]>lane[1]);
    let mut anchors=std::fs::File::create_new(path.with_extension("lane")).unwrap();
    writeln!(anchors,"{} {} {} {} {}",d.dpi(),lane[0],lane[1],lane[2],lane[3]).unwrap();
    let canvas=Canvas::new(r.r,r.b).unwrap();let pattern=0xa7u8;
    for msg in [0x317,0x318]{unsafe{
        std::ptr::write_bytes(canvas.ptr.cast_mut(),pattern,canvas.len);
        if d.live_gaming.get().is_some(){
            SendMessageW(hwnd,msg,canvas.dc as usize,4);assert_ne!(GdiFlush(),0);
            assert!(std::slice::from_raw_parts(canvas.ptr,canvas.len).iter().all(|&v|v==pattern),"private print must leave every byte untouched");
        }
    }}
    // In-process draw only in this test build with a synthetic scope; no screen source or product print API.
    assert!(super::super::render_actual(canvas.dc,hwnd,d));assert_ne!(unsafe{GdiFlush()},0);
    let bits=unsafe{std::slice::from_raw_parts(canvas.ptr,canvas.len)};
    assert!(bits.as_chunks::<4>().0.iter().any(|p|p[0]>80 && p[1]>80 && p[2]>80));
    let mut header=vec![0u8;54];header[..2].copy_from_slice(b"BM");header[2..6].copy_from_slice(&((bits.len()+54) as u32).to_le_bytes());
    header[10..14].copy_from_slice(&54u32.to_le_bytes());header[14..18].copy_from_slice(&40u32.to_le_bytes());
    header[18..22].copy_from_slice(&r.r.to_le_bytes());header[22..26].copy_from_slice(&(-r.b).to_le_bytes());
    header[26..28].copy_from_slice(&1u16.to_le_bytes());header[28..30].copy_from_slice(&32u16.to_le_bytes());
    let mut f=std::fs::File::create_new(path).unwrap();f.write_all(&header).unwrap();f.write_all(bits).unwrap();(r.r,r.b)
}
#[test]
#[ignore="explicit hosted game projection, own HWND and synthetic scope only"]
fn verified_private_pixels_stable_geometry_no_focus(){
    for (name,value) in [("GITHUB_ACTIONS","true"),("RUNNER_ENVIRONMENT","github-hosted"),("GITHUB_EVENT_NAME","push"),
        ("GITHUB_REPOSITORY","Forz1k/NEXORA"),("GITHUB_REF","refs/heads/feature/gaming-hub-v5-live-alerts"),("NX_GH5_OWNED","1")]{
        assert_eq!(std::env::var(name).as_deref(),Ok(value));
    }
    let dir=std::path::PathBuf::from(std::env::var_os("RUNNER_TEMP").unwrap()).join("gaming-owned-live-ui");std::fs::create_dir(&dir).unwrap();
    let foreground=unsafe{GetForegroundWindow()};let island=Island::open(false).unwrap();let d=&island.data;let hwnd=d.window.get();
    assert_ne!(hwnd,foreground);d.reference_clock.set(Some([2026,12,3,30,22,48,0,0]));d.no_motion.set(true);
    d.media_enabled.set(false);d.set_behavior(behavior::Behavior{magnet:0,border:0,..Default::default()});d.paint_layout(true);
    assert_eq!(unsafe{GetForegroundWindow()},foreground);let compact=capture(&island,&dir.join("compact-normal.bmp"));
    for (kind,fps,name) in [(1,90,"compact-slow-9"),(2,990,"compact-recovered-99"),(3,9990,"compact-rhythm-999")]{
        island.set_live_gaming(Some(snapshot(fps,kind)),true);assert!(d.private_pixel_surface() && d.curve.get().to==0.);
        assert_eq!(capture(&island,&dir.join(format!("{name}.bmp"))),compact);
        assert_eq!(unsafe{GetForegroundWindow()},foreground);
    }
    island.set_live_gaming(None,true);assert!(!d.private_pixel_surface());capture(&island,&dir.join("compact-cleared.bmp"));
    island.toggle_pin();d.page.set(Page::Pc);*d.pc_view.borrow_mut()=pc::View::Unavailable;d.paint_layout(true);
    let wide=capture(&island,&dir.join("expanded-normal.bmp"));assert!(wide.0>=340&&wide.1>200);
    for (k,name) in [(1,"expanded-slow"),(2,"expanded-recovered"),(3,"expanded-rhythm")]{
        island.set_live_gaming(Some(snapshot(360,k)),true);assert!(d.private_pixel_surface() && d.curve.get().to==1.);
        assert_eq!(capture(&island,&dir.join(format!("{name}.bmp"))),wide);
    }
    island.set_live_gaming(None,true);assert!(!d.private_pixel_surface());capture(&island,&dir.join("expanded-cleared.bmp"));
    assert_eq!(unsafe{GetForegroundWindow()},foreground);
    drop(island);assert_eq!(unsafe{IsWindow(hwnd as Raw)},0);
}
