//! Local, explicit, test-only owned HWND. No desktop readback, system input or CI impersonation.
use super::*;
use std::{time::Duration,io::Write};
thread_local! {
    static TAPE:RefCell<Option<Tape>>=const{RefCell::new(None)};
}
struct Tape {
    start:Instant, save:bool, rows:Vec<String>, buffers:Vec<Vec<u8>>,
}
pub(super) fn presented(d:&Data,r:Rect,bits:&[u32]){
    TAPE.with_borrow_mut(|slot|{
        let Some(t)=slot else{return};
        let g=d.frame.get().unwrap();
        let a=d.shape(g.panel,g.progress).area;
        let stamp=t.start.elapsed().as_micros();
        t.rows.push(format!("{stamp},{},{},{},{},{},{},{},{},{:?},{}",r.r,r.b,g.progress,a.l,a.t,a.r,a.b,g.source,d.page.get(),d.behavior.get().border));
        if t.save{
            // Only hold the synthetic frames. No I/O or codec in the presentation loop.
            assert!(t.buffers.len()<1200);
            t.buffers.push(unsafe{std::slice::from_raw_parts(bits.as_ptr().cast(),bits.len()*4)}.to_vec());
        }
    });
}
#[link(name="user32")]
unsafe extern "system"{
    fn PeekMessageW(msg:*mut Msg,w:Raw,min:u32,max:u32,flags:u32)->i32;
    fn MsgWaitForMultipleObjectsEx(n:u32,handles:*const Raw,ms:u32,mask:u32,flags:u32)->u32;
    fn WindowFromPoint(pt:Point)->Raw;
    fn SendMessageW(w:Raw,msg:u32,a:usize,b:isize)->isize;
}
#[test]
#[ignore="explicit local synthetic HWND, requires NEXORA_LIQUID_QA directory"]
fn local_motion(){
    let dir=std::path::PathBuf::from(std::env::var_os("NEXORA_LIQUID_QA").unwrap());
    assert!(dir.is_dir());
    let scenario=std::env::var("NEXORA_LIQUID_MODE").unwrap_or_default();
    let record=scenario.is_empty();
    let island=Island::open(false).expect("exclusive test window");
    let d=&island.data;let w=d.window.get();
    d.reference_clock.set(Some([2026,12,3,30,22,48,0,0]));
    assert!(!d.suppressed.get()&&!d.flat.get());
    d.look.set(look::Look{click:true,..Default::default()});
    d.system_reduced.set(false); // explicit motion fixture, never changes OS settings
    d.no_motion.set(false);
    d.behavior.set(behavior::Behavior::default());
    d.paint_layout(true);unsafe{UpdateWindow(w)};
    let started=Instant::now();
    TAPE.set(Some(Tape{start:started,save:record,rows:vec![],buffers:vec![]}));
    let render=||{
        d.paint_layout(true);
        unsafe{UpdateWindow(w)};
        assert!(!d.flat.get()&&!d.region_failed.get());
    };
    let click=|i:usize|{
        let g=d.frame.get().unwrap();
        let r=if g.morph{g.panel}else{liquid::parts(g.row)[i].unwrap()};
        let x=d.dip((r.l+r.r)/2);let y=d.dip((r.t+r.b)/2);
        let l=((y as isize)<<16)|x as isize;
        unsafe{SendMessageW(w,0x201,1,l);SendMessageW(w,0x202,0,l);}
    };
    let run_queue=|ms:u64|{
        let deadline=Instant::now()+Duration::from_millis(ms);
        while Instant::now()<deadline{
            unsafe{
                let mut msg:Msg=std::mem::zeroed();
                // Only timer/paint work from this owned window, no injected cursor moves.
                for id in [0x113,0xf]{
                    if PeekMessageW(&mut msg,w,id,id,1)!=0 {TranslateMessage(&msg);DispatchMessageW(&msg);}
                }
                let left=deadline.saturating_duration_since(Instant::now()).as_millis();
                MsgWaitForMultipleObjectsEx(0,null(),left.min(55)as u32,0x30,4);
            }
        }
    };
    let pump=|ms:u64|{
        let now=Instant::now();
        let mut next=now;
        while now.elapsed()<Duration::from_millis(ms) {
            unsafe{SendMessageW(w,0x113,MOTION_TICK,0);UpdateWindow(w);}
            next+=Duration::from_micros(16667);
            std::thread::sleep(next.saturating_duration_since(Instant::now()));
        }
    };
    let check=||{
        let mut r=Rect::default();
        unsafe{GetWindowRect(w,&mut r)};
        let at=|x,y|unsafe{WindowFromPoint(Point{x:r.l+d.dip(x),y:r.t+d.dip(y)})}==w;
        let layout=d.frame.get().unwrap().row;
        let c=layout.core;
        assert!(at((c.l+c.r)/2,18));
        assert!(!at(c.l,c.t));
        if let Some(m)=layout.media{assert!(!at((m.r+c.l)/2,18));}
        if let Some(a)=layout.activity{assert!(!at((a.l+c.r)/2,18));}
    };
    if record{
        render();check();
        let mut next=Instant::now();
        for i in 0..142{
            let mut m=d.magnet.get();
            let row=d.rest_layout(604);
            let x=match i{0..=45=>533.-i as f32*3.5,46..=88=>375.-(i-45)as f32*5.,89..=107=>130.,_=>130.+(i-107)as f32*6.};
            let y=if i<87{38.}else{22.};
            m.pressed=(i>135).then_some(1);
            m.update(Instant::now(),row,Some((x,y)),1.);
            d.magnet.set(m);render();
            next+=Duration::from_micros(16667);
            std::thread::sleep(next.saturating_duration_since(Instant::now()));
        }
        click(1);assert!(d.pinned.get());pump(570);
        d.dismiss_expansion();pump(340);
        d.magnet.set(Default::default());
        *d.media_view.borrow_mut()=Snapshot{generation:1,track_revision:1,title:"Тихий космос".into(),artist:"NEXORA QA".into(),source:"Тестовый плеер".into(),state:"Воспроизводится",actions:Action::Pause.bit(),..Snapshot::default()};
        d.media_enabled.set(true);d.seed_wave(&[0.1,0.4,0.7,0.2,0.5]);
        d.reference_privacy.set(3);
        d.focus.set(Focus::Paused(Duration::from_secs(300)));
        d.behavior.set(behavior::Behavior{border:1,..Default::default()});
        render();pump(335);check();
        for (i,page) in [(0,Page::Music),(2,Page::PrivacyFixture),(2,Page::Timer),(1,Page::Home)] {
            if page==Page::Timer{
                let a=d.frame.get().unwrap().row.activity.unwrap();
                let l=((d.dip(18)as isize)<<16)|d.dip(a.r-34)as isize;
                unsafe{SendMessageW(w,0x201,1,l);SendMessageW(w,0x202,0,l);}
            }else{click(i);}
            assert_eq!(d.page.get(),page);pump(480);
            d.dismiss_expansion();pump(350);
        }
        click(0);pump(55);
        d.media_enabled.set(false);
        d.paint_layout(true);
        pump(360);d.dismiss_expansion();pump(370);
        d.reference_privacy.set(0);render();pump(300);
        click(1);pump(80);click(1);pump(65);click(1);pump(415);
        d.dismiss_expansion();pump(350);
        d.no_motion.set(true);render();click(1);assert!(!d.frame.get().unwrap().morph);
        d.dismiss_expansion();assert!(d.frame.get().unwrap().compact());
        for scale in [80,100,120]{
            d.look.set(look::Look{scale,click:true,..Default::default()});
            render();check();
        }
        assert!(d.media_client.borrow().is_none());
    }else{
        match scenario.as_str(){
            "static"=>{render();run_queue(14000);},
            "rgb"=>{d.set_behavior(behavior::Behavior{border:1,..Default::default()});render();
                run_queue(14000);
            },
            "repeat"=>for _ in 0..50{d.toggle_expansion();run_queue(400);d.dismiss_expansion();run_queue(320);},
            _=>panic!("unknown scenario"),
        }
    }
    let tape=TAPE.take().unwrap();
    let mut out=std::fs::File::create(dir.join("frames.csv")).unwrap();
    writeln!(out,"us,width,height,progress,left,top,right,bottom,source,page,border").unwrap();
    for row in tape.rows {writeln!(out,"{row}").unwrap();}
    if record {
        let mut raw=std::io::BufWriter::new(std::fs::File::create(dir.join("frames.bgra")).unwrap());
        for buf in tape.buffers{raw.write_all(&buf).unwrap();}
    }
    println!("mode={scenario:?} dpi={} elapsed={:?}",d.dpi(),started.elapsed());
}
