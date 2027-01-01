"""Generate *only* into a clean, exact-base disposable Git worktree. No product changes.
Keep the production renderer and real WM_TIMER cadence. Never compile cfg(test).
"""
from pathlib import Path
import hashlib, json, subprocess, sys
BASE='a84d269623e66b5f3d3337554234a2134628c004'; TREE='a4f35765f3b34fe74f345410d8d52e93145260ed'
here=Path(__file__).resolve().parent; work=Path(sys.argv[1]).resolve(); source=here.parents[3]; root=work/'native/crates/nexora-host/src'; island=root/'tray/island'
def git(*args):return subprocess.check_output(['git','-C',str(work),*args],text=True).strip()
assert work!=source and git('rev-parse','HEAD')==BASE and git('rev-parse','HEAD^{tree}')==TREE and not git('status','--porcelain')
def write(p,s):p.write_bytes(s.encode())
def rep(s,a,b,n=1):assert s.count(a)==n,(a,s.count(a));return s.replace(a,b)
def region(s,a,b,new):assert s.count(a)==1; i=s.index(a);j=s.index(b,i);return s[:i]+new+s[j:]
p=root/'main.rs';s=p.read_text(encoding='utf-8');i=s.index('fn main() -> ExitCode {');j=s.find('\n#[cfg(test)]',i);write(p,s[:i]+'''fn main() -> ExitCode {
    // Fixed standalone diagnostic binary, never a product command multiplexer.
    ExitCode::from(tray::profile_readiness())
}
'''+(s[j:] if j!=-1 else ''))
p=root/'tray/mod.rs';write(p,rep(p.read_text(encoding='utf-8'),'mod island;', 'mod island;\npub(crate) fn profile_readiness()->u8{island::readiness::entry()}'))
p=island/'mod.rs';s=p.read_text(encoding='utf-8');s='pub(super) mod readiness;\n'+s[s.index('mod behavior;'):];s=rep(s,'const CLASS: &str = "NEXORA.IntelligentDesktop.Island.1";','const CLASS: &str = "NEXORA.OwnedSynthetic.ProfileReadiness";')
s=region(s,'        let mut pt = Point::default();\n        unsafe { GetCursorPos(&mut pt) };','        let info = monitor_info(mon);','        let mon = unsafe { MonitorFromPoint(Point::default(), 1) };\n');s=rep(s,'                0x0808_0080,','                0x0808_00a0,');s=rep(s,'wide("NEXORA Island").as_ptr(),','wide("NEXORA — synthetic profile only").as_ptr(),');s=rep(s,'let look = look::Look::load();','let look = look::Look { click:true,..Default::default() };');s=rep(s,'Cell::new(behavior::Behavior::load())','Cell::new(behavior::Behavior{magnet:0,..Default::default()})');s=rep(s,'Cell::new(behavior::Living::load())','Cell::new(behavior::Living{cursor:0,..Default::default()})');s=rep(s,'system_reduced: Cell::new(os_reduced())','system_reduced: Cell::new(false)');s=rep(s,'power: RefCell::new(sample_power())','power: RefCell::new(readiness::power())');s=rep(s,'page: Cell::new(Page::Home)','page: Cell::new(Page::Pc)');s=region(s,'        // No in-process injection: OUTOFCONTEXT','        Some(Self { data })','        data.suppressed.set(false);\n        data.paint_layout(true);\n');s=region(s,'    fn clock(&self) -> [u16; 8] {','    fn schedule_clock','    fn clock(&self)->[u16;8]{[2026,12,3,30,22,48,0,0]}\n');s=region(s,'    fn sync_home_system(&self){','    fn home_system_tick','    fn sync_home_system(&self){debug_assert!(!self.home_system_timer.get())}\n');s=rep(s,'let ok=load::cache_memory_available();','let ok=true; // synthetic fixed cache-capacity condition; no system polling');
# Preserve default processing for creation/sizing/visibility, but no interactive commands,
# hooks, private settings refresh, WM_PRINT, clipboard or arbitrary WM_TIMER callbacks.
s=rep(s,'    let answer = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| {\n        let ptr = unsafe { GetWindowLongPtrW(w, -21) } as *const Data;', '''    if m==0x21 {return 3} if m==0x84 {return -1} if matches!(m,0x317|0x318){return 0}
    if matches!(m,0x11|0x218){readiness::cancel();return 1} if matches!(m,0x10|0x2b1){readiness::cancel();return 0}
    if !(matches!(m,0xf|0x14|0x82) || m==0x113 && matches!(a,MOTION_TICK|BORDER_TICK)) {return unsafe{DefWindowProcW(w,m,a,b)}}
    let answer = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| {
        let ptr = unsafe { GetWindowLongPtrW(w, -21) } as *const Data;''');s=region(s,'            m if m != 0 && m == look::message() => {','            0x21 =>','');s=rep(s,'SetWindowPos(w, -1isize as Raw, x, y, width, height, REPOSITION & !0x0040)','SetWindowPos(w, null_mut(), x, y, width, height, (REPOSITION & !0x0040)|4)');write(p,s)
p=island/'pc.rs';s=p.read_text(encoding='utf-8');s=rep(s,'    #[cfg(all(test, feature = "gsmtc-media"))]\n    pub(super) fn fixture(numbers:', '    pub(super) fn fixture(numbers:');write(p,s)
p=island/'layer.rs';s=p.read_text(encoding='utf-8');s=rep(s,'                ok = unsafe {\n                    UpdateLayeredWindow(w, null_mut(), at, &size, dc, &origin, 0, &blend, 2)\n                } != 0;', '''                {let _s=super::readiness::span(6); ok=unsafe{UpdateLayeredWindow(w,null_mut(),at,&size,dc,&origin,0,&blend,2)}!=0;}
                super::readiness::present(w,ok,self.frame.get().map_or(0.,|g|g.progress));''');s=rep(s,'pub(super) fn cut(pixels: &mut [u32], width: i32, shapes: &[Shape]) {','pub(super) fn cut(pixels: &mut [u32], width: i32, shapes: &[Shape]) {let _s=super::readiness::span(4);');s=rep(s,'                            let material=MaterialRow','                            {let _s=super::readiness::span(3);\n                            let material=MaterialRow');s=rep(s,'                            paint::moving_header(dc,self,g);','                            }paint::moving_header(dc,self,g);');s=s.replace('unsafe { GdiFlush() }','{let _s=super::readiness::span(5);unsafe { GdiFlush() }}').replace('unsafe{GdiFlush()}','{let _s=super::readiness::span(5);unsafe{GdiFlush()}}');write(p,s)
p=island/'layer.rs';s=p.read_text(encoding='utf-8');sig='    fn present_frame(&self, w: Raw, place: Option<(super::Point, i32, i32)>, border_only:bool) -> bool {';write(p,rep(s,sig,sig+'super::readiness::frame(self.frame.get().map_or(0.,|g|g.progress));'))
p=island/'glass.rs';s=p.read_text(encoding='utf-8');
for sig,t in [('    fn new(dc: Raw) -> Option<Self> {',11),('pub(super) fn ambient(dc: Raw, r: Rect, color: u32, alpha: u32) {',2)]:s=rep(s,sig,sig+f'let _s=super::readiness::span({t});')
for expr in ['GdipDrawImageRectI(g.0, bitmap, x, y, size, size) == 0','GdipDrawImageRectI(g.0,bitmap,x,y,width,height)==0','GdipDrawImageRectI(g.0,self.image,r.l,r.t,r.r-r.l,r.b-r.t)==0']:s=rep(s,expr,'{let _s=super::readiness::span(1);'+expr+'}')
write(p,s);p=island/'paint.rs';s=p.read_text(encoding='utf-8');
for sig,t in [('fn draw_scene_parts(dc: Raw, area: Rect, d: &Data, draw_contour: bool) {',0),('fn widget_miniature(dc:Raw,glyph:Icon,r:Rect,time:[u16;8],ink:u32)->bool{',10),('fn route_flow(page:Page,g:super::liquid::FrameGeometry)->Option<RouteFlow>{',9)]:s=rep(s,sig,sig+f'let _s=super::readiness::span({t});')
s=rep(s,'unsafe {DrawTextW(dc,words.as_ptr(),-1,&mut measure,0x400|0x20|0x800)}','{let _s=super::readiness::span(8);unsafe {DrawTextW(dc,words.as_ptr(),-1,&mut measure,0x400|0x20|0x800)}}');s=rep(s,'    if visible {unsafe {','    if visible {let _s=super::readiness::span(7);unsafe {');write(p,s)
# Production pc_meters deliberately prefers live HomeLoad; a normal non-test EXE cannot seed it.
# Feed only synthetic one-shot data to that drawing branch in this fixture, and remove
# system acquisition at the HomeLoad boundary even if a different painter asks for it.
p=island/'load.rs';s=p.read_text(encoding='utf-8');write(p,region(s,'    pub(super) fn home_load(&self) -> HomeLoad {','    pub(super) fn stop_load', '    pub(super) fn home_load(&self)->HomeLoad{HomeLoad::default()}\n'))
p=island/'paint.rs';s=p.read_text(encoding='utf-8');s=rep(s,'    let live=Some(d.home_load());','    let live:Option<super::load::HomeLoad>=None; // one-shot synthetic pc::Reading');s=rep(s,'    PcMeters{is_live,cpu,memory}', '    super::readiness::pc_meter(cpu,memory);PcMeters{is_live,cpu,memory}');write(p,s)
# Reuse *only* validated own-process resource sampling ABI and identical native wait primitive.
previous=(here.parent/'narrow/perf_qa.rs').read_text(encoding='utf-8');abi=previous[previous.index('#[repr(C)]'):previous.index('struct Frame {')];abi=rep(abi,'    fn SendMessageW(w: Raw, msg: u32, a: usize, b: isize) -> isize;','');assert 'GetCurrentProcess()' in abi and 'GetForegroundWindow' not in abi
write(island/'readiness.rs',(here/'fixture.rs').read_text(encoding='utf-8').replace('/*OWN_RESOURCE_ABI*/',abi));
files=sorted([*map(lambda n:island/n,['mod.rs','pc.rs','load.rs','layer.rs','paint.rs','glass.rs','readiness.rs']),root/'tray/mod.rs',root/'main.rs']);print(json.dumps({str(p.relative_to(work)).replace('\\','/'):hashlib.sha256(p.read_bytes()).hexdigest() for p in files},sort_keys=True))
