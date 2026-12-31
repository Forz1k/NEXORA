//! Reveal a complete line of glyphs, not fragments exposed by the growing panel.
//! Never inspect a screen DC. The recording path is for the already cacheable Home
//! material only; other pages use measured ink and never retain text or pixels here.
use super::{Raw, Rect, layer::Shape};
use std::cell::RefCell;

#[derive(Clone, Copy)]
pub(super) struct Gate {
    pub shape: Shape,
    pub offset: i32,
    pub ramp: i32,
}
impl Gate {
    /// Bounds of all source pixels which can survive the actual material shift
    /// and rounded mask in layer.rs. Two native pixels of padding keep raster
    /// antialiasing and interpolation away from any retained pixel.
    fn material_clip(self)->Option<Rect>{
        let a=self.shape.area;
        if self.offset<0||a.l>=a.r||a.t>=a.b{return None;}
        Some(Rect{l:a.l.checked_sub(self.offset)?.checked_sub(2)?,
            t:a.t.checked_sub(2)?,r:a.r.checked_sub(self.offset)?.checked_add(2)?,b:a.b.checked_add(2)?})
    }
    /// Conservative pixel-space culling for a public route's specified paint
    /// bounds. Two extra pixels preserve antialias/rounding at the actual rim;
    /// a partly visible or ambiguous bound must still paint normally.
    pub(super) fn may_touch(self,r:Rect)->bool {
        let a=self.shape.area;
        r.r>r.l && r.b>r.t && r.r+self.offset>a.l-2 && r.l+self.offset<a.r+2
            && r.b>a.t-2 && r.t<a.b+2
    }
    pub(super) fn opacity(self, r: Rect) -> u32 {
        if r.r <= r.l || r.b <= r.t { return 0; }
        let a=self.shape.area;
        let radius=self.shape.radius;
        let margin = |x:i32, y:i32| {
            let x=x as f32+0.5; let y=y as f32+0.5;
            let qx=(a.l as f32+radius-x).max(x-(a.r as f32-radius));
            let qy=(a.t as f32+radius-y).max(y-(a.b as f32-radius));
            radius - (qx.max(0.).hypot(qy.max(0.)) + qx.max(qy).min(0.))
        };
        let l=r.l+self.offset; let right=r.r-1+self.offset;
        // A rounded rectangle is convex: all four corners inside means the whole run fits.
        let inset=margin(l,r.t).min(margin(right,r.t)).min(margin(l,r.b-1)).min(margin(right,r.b-1));
        // Five logical pixels of air separate a complete group from the shell. The
        // edge fade in the compositor ends before this line at every DPI.
        let safe=(self.ramp as f32*5./12.).max(1.);
        let t=((inset-safe)/self.ramp.max(1) as f32).clamp(0.,1.);
        (256.*t*t*(3.-2.*t)).round() as u32
    }
}
pub(super) struct Patch { bounds:Rect, changes:Vec<(u32,u32,u32)> }
impl Patch {
    pub(super) fn reveal(&self, pixels:&mut [u32], gate:Gate) {
        let alpha=gate.opacity(self.bounds);
        if alpha==256 {return;}
        for &(idx,before,after) in &self.changes {
            if let Some(p)=pixels.get_mut(idx as usize) && *p==after {
                *p=super::layer::blend_pixel(after,before,alpha);
            }
        }
    }
}
struct Backing { ptr:*const u32, width:i32, height:i32 }
struct State {
    dc:Raw, gate:Gate, backing:Option<Backing>, patches:Vec<Patch>, count:usize, complete:bool, group:bool
}
thread_local! { static STATE:RefCell<Option<State>>=const{RefCell::new(None)}; }
struct Restore(Option<State>);
impl Drop for Restore { fn drop(&mut self){STATE.with(|s|{s.replace(self.0.take());});} }

/// SAFETY: if supplied, the backing is this DC's selected top-down 32-bit DIB,
/// valid for width*height pixels until draw returns (also through unwind).
pub(super) unsafe fn paint(dc:Raw,gate:Gate, backing:Option<(*const u32,i32,i32)>,draw:impl FnOnce())->(Vec<Patch>,bool) {
    let state=State{dc,gate,backing:backing.map(|(ptr,width,height)|Backing{ptr,width,height}),patches:vec![],count:0,complete:true,group:false};
    let _restore=Restore(STATE.replace(Some(state)));
    draw();
    let state=STATE.take().unwrap();
    (state.patches,state.complete)
}
#[cfg(all(test,feature="gsmtc-media"))]
thread_local! { static TEST_DISABLE_MATERIAL_CLIP:std::cell::Cell<bool>=const{std::cell::Cell::new(false)}; }
#[cfg(all(test,feature="gsmtc-media"))]
pub(super) fn without_material_clip<T>(draw:impl FnOnce()->T)->T{
    struct Restore(bool);
    impl Drop for Restore{fn drop(&mut self){TEST_DISABLE_MATERIAL_CLIP.set(self.0);}}
    let _restore=Restore(TEST_DISABLE_MATERIAL_CLIP.replace(true));
    draw()
}
/// Only the synchronous, non-recording material paint on its own DC can
/// supply this clip. Prepared/replayed content, settled and flat paints use
/// their original rasterization path. This is geometry, not a pixel cache.
pub(super) fn material_clip(dc:Raw)->Option<Rect>{
    #[cfg(all(test,feature="gsmtc-media"))]
    if TEST_DISABLE_MATERIAL_CLIP.get(){return None;}
    STATE.with_borrow(|slot| {
        let s=slot.as_ref().filter(|s|s.dc==dc&&s.backing.is_none())?;
        s.gate.material_clip()
    })
}
pub(super) fn active(dc:Raw)->bool {STATE.with_borrow(|s|s.as_ref().is_some_and(|s|s.dc==dc && !s.group))}
/// Treat the face, glow, icon and caption of an action as one reveal unit.
/// The guards live only for the synchronous paint call (including early continue).
pub(super) struct Group { dc:Raw, owned:bool, before:Option<Before>, pub visible:bool }
impl Drop for Group {
    fn drop(&mut self) {
        if self.owned {
            if let Some(old)=self.before.take(){after(self.dc,old);}
            STATE.with_borrow_mut(|s|{if let Some(s)=s.as_mut().filter(|s|s.dc==self.dc){s.group=false;}});
        }
    }
}
pub(super) fn group(dc:Raw,r:Rect)->Group {
    group_in(dc,r,r)
}
// The capture area belongs to this member. Visibility belongs to its full
// semantic row. Do not make six copies of the entire nav bar for six buttons.
pub(super) fn group_in(dc:Raw,r:Rect,whole:Rect)->Group {
    let owned=active(dc);
    let (alpha,old)=if owned{before_in(dc,r,whole)}else{(256,None)};
    if owned{STATE.with_borrow_mut(|s|s.as_mut().unwrap().group=true);}
    Group{dc,owned,before:old,visible:alpha>0}
}
pub(super) struct Before {bounds:Rect, captured:Rect,pixels:Vec<u32>}
#[link(name="gdi32")]
unsafe extern "system" {fn GdiFlush()->i32;}
pub(super) fn before(dc:Raw,bounds:Rect)->(u32,Option<Before>){
    before_in(dc,bounds,bounds)
}
fn before_in(dc:Raw,area:Rect,bounds:Rect)->(u32,Option<Before>){
    STATE.with_borrow_mut(|s|{
        let Some(s)=s.as_mut().filter(|s|s.dc==dc) else{return (256,None)};
        let Some(b)=&s.backing else{return (s.gate.opacity(bounds),None)};
        let r=Rect{l:area.l.clamp(0,b.width),t:area.t.clamp(0,b.height),r:area.r.clamp(0,b.width),b:area.b.clamp(0,b.height)};
        if r.l>=r.r || r.t>=r.b {return (0,None)}
        let n=((r.r-r.l)*(r.b-r.t))as usize;
        if n>65536 || s.count+n>524288 || s.patches.len()>=160 {s.complete=false;return (s.gate.opacity(bounds),None)}
        let mut pixels=Vec::new();
        if pixels.try_reserve_exact(n).is_err(){s.complete=false;return (s.gate.opacity(bounds),None)}
        unsafe{GdiFlush()};
        for y in r.t..r.b {
            let at=(y*b.width+r.l)as usize;
            // Bounds are clipped to the current owned DIB, no GDI writes in this loop.
            pixels.extend_from_slice(unsafe{std::slice::from_raw_parts(b.ptr.add(at),(r.r-r.l)as usize)});
        }
        s.count+=n;
        (256,Some(Before{bounds,captured:r,pixels}))
    })
}
pub(super) fn after(dc:Raw,before:Before){
    STATE.with_borrow_mut(|s|{
        let Some(s)=s.as_mut().filter(|s|s.dc==dc) else{return};
        let Some(b)=&s.backing else{return};
        unsafe{GdiFlush()};
        let r=before.captured;let mut old=before.pixels.into_iter();let mut changes=Vec::new();
        for y in r.t..r.b {for x in r.l..r.r{
            let at=(y*b.width+x)as usize;
            let prev=old.next().unwrap();
            let next=unsafe{*b.ptr.add(at)};
            if prev!=next {changes.push((at as u32,prev,next));}
        }}
        if !changes.is_empty(){s.patches.push(Patch{bounds:before.bounds,changes});}
    });
}
#[cfg(test)]
mod tests {
    use super::*;
    #[cfg(feature="gsmtc-media")]
    #[test] fn hosted_material_clip_bypass_is_scoped_and_restores(){
        let rect=super::super::scene::rect;
        let gate=Gate{shape:Shape{area:rect(4,0,45,33),radius:12.},offset:5,ramp:12};
        let dc=std::ptr::null_mut(); // Pure geometry scope; no DC operations here.
        unsafe{paint(dc,gate,None,||{
            assert!(material_clip(dc).is_some());
            without_material_clip(||{
                assert!(material_clip(dc).is_none());
                without_material_clip(||assert!(material_clip(dc).is_none()));
                assert!(material_clip(dc).is_none());
            });
            assert!(material_clip(dc).is_some());
        });}
        assert!(material_clip(dc).is_none());
    }
    #[test] fn material_clip_contains_every_retained_source_pixel(){
        let rect=super::super::scene::rect;
        for dpi in [96,120,144,168,192]{
            let dp=|x:i32|(x*dpi+48)/96;
            for (l,r,b,offset) in [(0,120,64,0),(42,240,116,18),(55,320,286,90),(0,640,410,0),(93,640,440,280)]{
                let gate=Gate{shape:Shape{area:rect(dp(l),0,dp(r),dp(b)),radius:dp(22)as f32},offset:dp(offset),ramp:dp(12)};
                let clip=gate.material_clip().unwrap();
                for y in gate.shape.area.t..gate.shape.area.b{
                    for x in gate.shape.area.l..gate.shape.area.r{
                        if gate.shape.cover(x,y)>0{
                            let src=x-gate.offset;
                            assert!(src>=clip.l+2&&src<clip.r-2&&y>=clip.t+2&&y<clip.b-2);
                        }
                    }
                }
            }
        }
        let invalid=Gate{shape:Shape{area:rect(0,0,20,20),radius:0.},offset:-1,ramp:12};
        assert!(invalid.material_clip().is_none());
        let invalid=Gate{shape:Shape{area:rect(i32::MIN,0,20,20),radius:0.},offset:1,ramp:12};
        assert!(invalid.material_clip().is_none());
    }
    #[test] fn coarse_public_cull_never_skips_an_admitted_ink_rect(){
        let rect=super::super::scene::rect;
        for offset in [0,12,60,130]{
            let gate=Gate{shape:Shape{area:rect(40,0,240,90),radius:20.},offset,ramp:12};
            for x in (-200..280).step_by(9){for y in (-40..140).step_by(7){
                let a=rect(x,y,x+17,y+14);
                if !gate.may_touch(a){
                    assert_eq!(gate.opacity(a),0);
                    // No contained pixel can survive even the actual curved mask.
                    for p in a.l+offset..a.r+offset{for q in a.t..a.b{assert_eq!(gate.shape.cover(p,q),0);}}
                }
            }}
        }
    }
    #[test] fn reveal_requires_the_whole_line_including_rounded_corners() {
        let rect=super::super::scene::rect;
        let gate=Gate{shape:Shape{area:rect(40,0,240,90),radius:20.},offset:0,ramp:12};
        for r in [rect(38,30,145,42),rect(86,25,243,43),rect(90,82,152,92),rect(40,0,60,15)] {
            assert_eq!(gate.opacity(r),0);
        }
        assert_eq!(gate.opacity(rect(58,28,200,42)),256);
        let partial=gate.opacity(rect(47,25,198,45)); assert!(partial>0&&partial<256);
        let translated=Gate{offset:30,..gate};
        assert_eq!(translated.opacity(rect(28,28,170,42)),256);
    }
    #[test] fn reversible_semantic_rows_stay_inside_the_actual_rounded_panel(){
        use super::super::{liquid::FrameGeometry,scene::{rect,CompactLayout}};
        let row=CompactLayout{media:Some(rect(3,0,155,36)),core:rect(160,0,357,36),activity:Some(rect(362,0,545,36))};
        for width in [340,360,379,380,408,420,550,619,620,640,700,850]{
          for height in [360,410,441,550]{for dpi in [76,96,115,120,144,192]{
            let dp=|x:i32|(x*dpi+48)/96;
            let target=rect(7,0,width+7,height);
            let boxes=[rect(12,59,width-12,105),rect(10,100,width-10,140),rect(122,185,width/2-2,255),rect(width/2-98,298,width/2+98,364)];
            for source in 0..3{
              let mut prev=None;
              for (from,to) in [(0i32,200i32),(200,30),(30,70),(70,0),(0,86),(86,20),(20,136),(136,10),(10,180),(180,0)]{
                for n in 0..=(to-from).abs(){
                    let step=if to>=from{from+n}else{from-n};
                    let p=step as f32/200.;
                    let mut geom=FrameGeometry::new(row,source,target,p,true);
                    if let Some(old)=prev{geom.carry(old,to>=from);}prev=Some(geom);
                    let a=geom.panel;
                    let shape=Shape{area:rect(dp(a.l),dp(a.t),dp(a.r),dp(a.b)),radius:dp(18)as f32};
                    let gate=Gate{shape,offset:dp(geom.page_origin()),ramp:dp(12)};
                    for b in boxes{
                        let run=rect(dp(b.l),dp(b.t),dp(b.r),dp(b.b));
                        if gate.opacity(run)==0{continue;}
                        for x in [run.l+gate.offset,run.r-1+gate.offset]{for y in [run.t,run.b-1]{
                            // Independent raster coverage around each painted extremum.
                            let inset=dp(4).max(1);
                            for (dx,dy) in [(inset,0),(-inset,0),(0,inset),(0,-inset)]{
                                assert_eq!(shape.cover(x+dx,y+dy),255,"partial group width={width} height={height} dpi={dpi} source={source} p={p}");
                            }
                        }}
                    }
                }
              }
            }
          }}
        }
    }
    #[test] fn reveal_does_not_overwrite_later_paint_or_another_rows_pixels(){
        let rect=super::super::scene::rect;
        let gate=Gate{shape:Shape{area:rect(0,0,10,10),radius:0.},offset:0,ramp:6};
        let patch=Patch{bounds:rect(-4,2,8,6),changes:vec![(0,0x112233,0xffffff),(1,0x111111,0xffffff),(10,0,0xffffff)]};
        let mut pixels=[0xffffff,0x888888,0x123456];
        patch.reveal(&mut pixels,gate);assert_eq!(pixels,[0x112233,0x888888,0x123456]);
    }
}
