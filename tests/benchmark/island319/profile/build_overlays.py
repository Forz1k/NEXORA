#!/usr/bin/env python3
"""Regenerate the two checked-in explicit test overlays from exact detached sources.
No checkout/remote is mutated outside the supplied disposable worktrees."""
from pathlib import Path
import sys, subprocess, difflib
root=Path(__file__).resolve().parents[4]
base=Path('native/crates/nexora-host/src/tray/island')
here=Path(__file__).resolve().parent
qa=(here/'profile_qa.rs').read_text()
F='209b5d015b7a6e231658c9d0a91253891e5d94cf'; B='fa8a72726ecb59a65a612118d5a50139c355ebe4'
def cfg(tag,var='_nx318'):
 return f'\n    #[cfg(all(test,feature="gsmtc-media"))]\n    let {var}=super::profile_qa::span(super::profile_qa::Tag::{tag});'
def cnt(tag): return f'#[cfg(all(test,feature="gsmtc-media"))] super::profile_qa::count(super::profile_qa::Tag::{tag});'
def inject(s,a,tag):
 assert s.count(a)==1,(a,s.count(a));return s.replace(a,a+cfg(tag),1)
def sub(s,a,b,n=1):
 assert s.count(a)>=n,(a,s.count(a));return s.replace(a,b,n)
def expr(s,a,tag):
 # Lexical span around actual expression, not a held guard into later work.
 return sub(s,a,'{'+cfg(tag)+'\n        '+a+'}')
def edit(w,name,fn):
 p=w/base/name;s=p.read_text();out=fn(s)
 # Keep unchanged source bytes, remove only whitespace on generated lines.
 a=s.splitlines(True);b=out.splitlines(True)
 for tag,i,j,k,l in difflib.SequenceMatcher(None,a,b,autojunk=False).get_opcodes():
  if tag in ('insert','replace'):
   for n in range(k,l):b[n]=b[n].rstrip(' \t\n')+('\n' if b[n].endswith('\n') else '')
 p.write_text(''.join(b))
def go(w,v):
 assert subprocess.check_output(['git','-C',str(w),'rev-parse','HEAD'],text=True).strip()=={'f':F,'v316':B,'k':'e474b119d70181064c284e8b1d03305121464fd9'}[v]
 assert not subprocess.check_output(['git','-C',str(w),'status','--porcelain'],text=True).strip()
 if v=='v316':
  for n in ('perf_qa.rs','perf_316_scope.rs','perf_317_scope.rs'):
   data=subprocess.check_output(['git','-C',str(root),'show',F+':'+str(base/n)])
   (w/base/n).write_bytes(data)
 (w/base/'profile_qa.rs').write_text(qa.replace('#[repr(usize)]','#[allow(dead_code)] // Some counters do not exist on V316.\n#[repr(usize)]'))
 def mod(s):
  s=inject(s,'    fn paint_layout(&self, force: bool) {','Layout');s=sub(s,'        let w = self.window.get();\n        let now=Instant::now();\n        let t=self.curve.get().value(now) as f32;',cfg('LayoutMath','layout_math')+'\n        let w = self.window.get();\n        let now=Instant::now();\n        let t=self.curve.get().value(now) as f32;')
  s=sub(s,'        let pill_changed = self.pill_seen.replace(signature) != signature;','        let pill_changed = self.pill_seen.replace(signature) != signature;\n        #[cfg(all(test,feature="gsmtc-media"))] drop(layout_math);')
  s=sub(s,'mod perf_qa;','mod perf_qa;\n#[cfg(all(test,feature="gsmtc-media"))]\nmod profile_qa;');return s.replace('super::profile_qa::','self::profile_qa::')
 edit(w,'mod.rs',mod)
 def layer(s):
  s=inject(s,'    fn present_frame(&self, w: Raw, place: Option<(super::Point, i32, i32)>, border_only:bool) -> bool {','Frame')
  s=inject(s,'pub(super) fn cut(pixels: &mut [u32], width: i32, shapes: &[Shape]) {','Mask')
  s=inject(s,'fn smoke_panel(pixels: &mut [u32], width: i32, panel: Rect) {','Smoke')
  s=inject(s,'    fn finish_band(&self, pixels:&mut [u32]) {','BorderBand')
  s=expr(s,'unsafe { CreateCompatibleDC(null_mut()) }','Dc')
  s=expr(s,'unsafe { CreateDIBSection(dc, info.as_ptr().cast(), 0, &mut bits, null_mut(), 0) }','Dib')
  s=sub(s,'                            for (y,row) in pixels.chunks_exact_mut(stride).enumerate().take(a.b.max(0) as usize).skip(a.t.max(0) as usize){','                            { '+cfg('Material')+'\n                            for (y,row) in pixels.chunks_exact_mut(stride).enumerate().take(a.b.max(0) as usize).skip(a.t.max(0) as usize){')
  s=sub(s,'                            paint::moving_header(dc,self,g);','                            }\n                            paint::moving_header(dc,self,g);')
  s=expr(s,'unsafe {\n                    UpdateLayeredWindow(w, null_mut(), at, &size, dc, &origin, 0, &blend, 2)\n                }','Present')
  s=sub(s,'                #[cfg(all(test, feature = "gsmtc-media"))]\n                let perf_only = ok && !private_surface','                '+cnt('PresentOk') .replace('super::profile_qa::count','if ok { super::profile_qa::count').replace(');','); }')+'\n                #[cfg(all(test, feature = "gsmtc-media"))]\n                let perf_only = ok && !private_surface')
  s=sub(s,'        unsafe {\n            if !bitmap.is_null() {\n                DeleteObject(bitmap);','        { '+cfg('SurfaceRelease')+'\n        unsafe {\n            if !bitmap.is_null() {\n                DeleteObject(bitmap);')
  s=sub(s,'        if ok && epoch==self.border_cache_epoch.get() && self.border_cache_eligible() {','        }\n        if ok && epoch==self.border_cache_epoch.get() && self.border_cache_eligible() {')
  # Count broad premultiplied conversion in moving smoke path too.
  s=sub(s,'                                let level=morph_smoke_alpha(g.progress);','                                '+cfg('Smoke')+'\n                                let level=morph_smoke_alpha(g.progress);')
  s=s.replace('unsafe { GdiFlush() }','{'+cfg('Flush')+'\nunsafe { GdiFlush() }}').replace('unsafe{GdiFlush()}','{'+cfg('Flush')+'\nunsafe{GdiFlush()}}')
  a='    fn present_frame(&self, w: Raw, place: Option<(super::Point, i32, i32)>, border_only:bool) -> bool {'
  s=sub(s,a,a+'\n        #[cfg(all(test,feature="gsmtc-media"))] let _band=super::profile_qa::frame(self.frame.get(),border_only);')
  return s
 edit(w,'layer.rs',layer)
 def paint(s):
  s=inject(s,'fn draw_scene_parts(dc: Raw, area: Rect, d: &Data, draw_contour: bool) {','Scene')
  arg="text: LabelText<'_>" if v=='k' else "s: &str"
  s=inject(s,'fn draw_label(dc: Raw, '+arg+', mut r: Rect, size: i32, weight: i32, color: u32, align: u32) {','Label')
  s=expr(s,'wide(s)','Utf16') if 'let words=wide(s);' in s and s.count('wide(s)')==1 else sub(s,'let words=wide(s);','let words={'+cfg('Utf16')+'\n        wide(s)};')
  s=inject(s,'fn numeric_run(dc:Raw,s:&str)->Option<NumericRun>{','Numeric')
  s=expr(s,'unsafe {DrawTextW(dc,words.as_ptr(),-1,&mut measure,0x400|0x20|0x800)}','TextMeasure')
  s=sub(s,'    if visible {unsafe {','    if visible { '+cfg('TextDraw')+'\n    unsafe {')
  if v!='v316':
   s=sub(s,'{return Some(*font);}','{'+cnt('FontHit')+'return Some(*font);}')
   s=sub(s,'        if cache.entries.len()>=16{return None;}','        '+cnt('FontMiss')+'\n        if cache.entries.len()>=16{return None;}')
   s=inject(s,'fn route_flow(page:Page,g:super::liquid::FrameGeometry)->Option<RouteFlow>{','RouteGeometry')
  # Group page's whole art, including two halos and actual image. Nested image tags below.
  s=sub(s,'        Page::Aurora => {','        Page::Aurora => {'+cfg('Aurora'))
  s=expr(s,'unsafe{GetCharABCWidthsW(dc,32,58,abc.as_mut_ptr())}','AbcQuery')
  for a in ('DrawTextW(dc,literal.as_ptr(),1,&mut cell,0x24|0x800|1);','DrawTextW(dc,words.as_ptr(),-1,&mut r,0x24|0x8000|0x800|align);'):
   assert s.count(a)==1,a
   s=s.replace(a,cnt('DrawCall')+a)
  return s
 edit(w,'paint.rs',paint)
 def glass(s):
  for a,t in [('    fn new(dc: Raw) -> Option<Self> {','GraphicsCreate'),('impl Drop for Graphics {\n    fn drop(&mut self) {','GraphicsRelease'),('pub(super) fn ambient(dc: Raw, r: Rect, color: u32, alpha: u32) {','Ambient'),('fn contour_points(r: Rect, radius: f32, inset: f32) -> Vec<(PointF, f32)> {','ContourPoints'),('pub(super) fn contour(dc: Raw, r: Rect, radius: f32, px: f32, behavior: super::behavior::Behavior, phase: f32, progress:f32, inner:u32, album:Option<u32>) {','Contour')]:s=inject(s,a,t)
  s=inject(s,'pub(super) fn portrait(dc:Raw,x:i32,y:i32,width:i32,height:i32)->bool {','AuroraAsset')
  s=inject(s,'pub(super) fn avatar(dc: Raw, x: i32, y: i32, size: i32) -> bool {','AuroraAsset')
  if v!='v316':s=inject(s,'pub(super) fn moving_aurora(d:&super::Data,dc:Raw,portrait:bool,r:Rect)->bool{','AuroraAsset')
  s=expr(s,'GdipDrawImageRectI(g.0, bitmap, x, y, size, size) == 0','ImageDraw')
  s=expr(s,'GdipDrawImageRectI(g.0,bitmap,x,y,width,height)==0','ImageDraw')
  # Wrap bitmap creation at the actual call sites instead of the full drawing pass.
  s=sub(s,'            GdipCreateBitmapFromScan0(\n','            {'+cfg('ImageCreate')+'\n            GdipCreateBitmapFromScan0(\n')
  s=sub(s,'                &mut bitmap,\n            )','                &mut bitmap,\n            )}')
  s=expr(s,'GdipCreateBitmapFromScan0(256,336,256*4,0x0026_200a,pixels.as_ptr().cast(),&mut bitmap)','ImageCreate')
  if v!='v316':
   s=inject(s,'fn softened_straight(graphics:&Graphics,run:&[(PointF,f32)],stroke:f32,color:impl Fn(f32)->u32)->bool {','SoftStraight')
   s=expr(s,'GdipCreateBitmapFromScan0(w,h,w*4,0x0026_200a,pixels.as_ptr().cast(),&mut image)','ImageCreate')
   s=expr(s,'GdipDrawImageRectI(g.0,self.image,r.l,r.t,r.r-r.l,r.b-r.t)==0','ImageDraw')
   s=sub(s,'    let Some(art)=d.aurora_motion_art.borrow_mut().take().filter(|a|a.portrait==portrait)\n        .or_else(||AuroraMotionArt::new(portrait))else{return false;};','    let prior=d.aurora_motion_art.borrow_mut().take().filter(|a|a.portrait==portrait);\n    '+cnt('ArtHit').replace('super::profile_qa::Tag::ArtHit','if prior.is_some(){super::profile_qa::Tag::ArtHit}else{super::profile_qa::Tag::ArtMiss}')+'\n    let Some(art)=prior.or_else(||AuroraMotionArt::new(portrait))else{return false;};')
   s=sub(s,'    let mut raw=null_mut();\n    if unsafe{GdipCreateLineBrush(&first,&last','    '+cfg('SoftBrush','soft_brush')+'\n    let mut raw=null_mut();\n    if unsafe{GdipCreateLineBrush(&first,&last')
   s=sub(s,'    let line=[first,last];','    #[cfg(all(test,feature="gsmtc-media"))] drop(soft_brush);\n    '+cfg('SoftDraw')+'\n    let line=[first,last];')
  # Comparable layer, native drawing and pen allocation for both exact bases.
  s=sub(s,'        if strength<=0.||path.len()<2{continue;}','        if strength<=0.||path.len()<2{continue;}'+cfg('ContourLayer'))
  s=expr(s,'unsafe{GdipCreatePen1(0xff00_0000,stroke,2,&mut pen)}','ContourPen')
  a='unsafe {if GdipSetPenColor(pen,color)==0 { GdipDrawLines(graphics.0,pen,segment.as_ptr(),2); }}'
  if a in s:s=s.replace(a,'{'+cfg('SegmentDraw')+'\n'+a+'}')
  else: # exact V316 spelling checked below
   a='unsafe {\n                if GdipSetPenColor(pen,color)==0 { GdipDrawLines(graphics.0,pen,segment.as_ptr(),2); }\n            }'
   assert a in s,'segment draw anchor';s=s.replace(a,'{'+cfg('SegmentDraw')+'\n'+a+'}')
  return s
 edit(w,'glass.rs',glass)
 edit(w,'behavior.rs',lambda s:inject(s,'    pub fn color_context(self, at: f32, phase: f32, album:Option<u32>) -> (u32, u32) {','ContourColor'))
 edit(w,'liquid.rs',lambda s:inject(s,'    pub fn new(row:scene::CompactLayout,source:usize,target:Rect,progress:f32,morph:bool)->Self{','RouteGeometry'))
 edit(w,'morph_text.rs',lambda s:inject(s,'    pub(super) fn opacity(self, r: Rect) -> u32 {','Gate'))
 edit(w,'typography.rs',lambda s:inject(s,'pub(super) fn make_font(size:i32,weight:i32)->Raw {','FontCreate'))
 def perf(s):
  s=sub(s,'fn verified_output() -> PathBuf {','fn verified_output() -> PathBuf {\n    if super::profile_qa::active(){return super::profile_qa::output();}')
  s=sub(s,'        self.sample("begin");','        self.sample("begin");\n        super::profile_qa::begin(phase);')
  s=sub(s,'        self.sample("end");','        super::profile_qa::end();\n        self.sample("end");')
  if v=='k':
   s=s.replace('scope317::active()||scope318::active()', 'scope317::active()||scope318::active()||super::profile_qa::active()')
  else:s=sub(s,'bounded_intervals: scope317::active(),' ,'bounded_intervals: scope317::active()||super::profile_qa::active(),')
  s=sub(s,'    for _ in 0..100 {','    for _ in 0..if super::profile_qa::active(){12}else{100} {')
  s=sub(s,'    .take(50)','    .take(if super::profile_qa::active(){10}else{50})')
  s=sub(s,'    for _ in 0..6 {','    for _ in 0..if super::profile_qa::active(){3}else{6} {')
  if v!='k':s=sub(s,'    if scope317::active() {','    if scope317::active()||super::profile_qa::active() {')
  s=sub(s,'            for _ in 0..5{','            for _ in 0..if super::profile_qa::active(){3}else{5}{')
  s=s.replace('meter.dwell(w,5500)','meter.dwell(w,if super::profile_qa::active(){2200}else{5500})').replace('meter.dwell(w, 5500)','meter.dwell(w, if super::profile_qa::active(){2200}else{5500})')
  s=sub(s,'        println!("NX317_ADDITIONAL_WORK routes=5 cycles_each=5 rgb08_ms=5500 rgb09_ms=5500 capture=OFF providers=OFF");','        if super::profile_qa::active(){println!("NX319_PROFILE_WORK routes=5 cycles_each=3 rgb08_ms=2200 rgb09_ms=2200 capture=OFF providers=OFF");}\n        else{println!("NX317_ADDITIONAL_WORK routes=5 cycles_each=5 rgb08_ms=5500 rgb09_ms=5500 capture=OFF providers=OFF");}')
  s=sub(s,'            > 30','            > if super::profile_qa::active(){15}else{30}')
  s=sub(s,'    println!(\n        "NX315_PERF_PASS cycles=100 tabs=50 reversals=12 presents={} desktop=NOT_CAPTURED providers=OFF capture=OFF",','    super::profile_qa::write(&out);\n    if super::profile_qa::active(){println!("NX319_PROFILE_COMPLETE cycles=12 tabs=10 reversals=6 presents={} desktop=NOT_CAPTURED providers=OFF capture=OFF",trace.frames.len());return;}\n    println!(\n        "NX315_PERF_PASS cycles=100 tabs=50 reversals=12 presents={} desktop=NOT_CAPTURED providers=OFF capture=OFF",')
  return s
 edit(w,'perf_qa.rs',perf)
 subprocess.run(['git','-C',str(w),'add','--',str(base)],check=True)
 out=subprocess.check_output(['git','-C',str(w),'diff','--cached','--binary','--no-ext-diff','--unified=0'])
 (here/(v+'.patch')).write_bytes(out)
for v,w in zip(('f','v316','k'),map(Path,sys.argv[1:]),strict=True):go(w.resolve(),v)
