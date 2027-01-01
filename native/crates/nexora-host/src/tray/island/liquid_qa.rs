//! Local, explicit, test-only owned HWND. No desktop readback, system input or CI impersonation.
use super::*;
use std::{io::Write, time::Duration};
thread_local! {
    static TAPE:RefCell<Option<Tape>>=const{RefCell::new(None)};
}
struct Tape {
    start: Instant,
    save: bool,
    rows: Vec<String>,
    buffers: Vec<Vec<u8>>,
    hosted: bool,
    selected: Vec<Selected>,
    selected_bytes: usize,
    stream: Stream,
}
/// Test-only lossless delta/PackBits: all actual presentations, not an
/// interpolated strip of keyframes. No codec, file access or desktop readback
/// in the product. Bounded memory; an exceeded cap fails the proof.
#[derive(Default)]
struct Stream {
    last: Vec<u32>,
    size: (i32, i32),
    bytes: Vec<u8>,
    count: u32,
}
impl Stream {
    fn add(&mut self, w: i32, h: i32, us: u64, pixels: &[u32]) {
        assert_eq!(w as usize * h as usize, pixels.len());
        assert!(pixels.len() <= 2_000_000 && self.count < 1200);
        let delta = self.size == (w, h);
        let word = |i: usize| pixels[i] ^ if delta { self.last[i] } else { 0 };
        let mut encoded = Vec::new();
        let mut i = 0;
        while i < pixels.len() {
            let first = word(i);
            let mut same = 1;
            while same < 32767 && i + same < pixels.len() && word(i + same) == first {
                same += 1;
            }
            if same >= 3 {
                encoded.extend_from_slice(&(0x8000 | same as u16).to_le_bytes());
                encoded.extend_from_slice(&first.to_le_bytes());
                i += same;
            } else {
                let start = i;
                i += same;
                while i < pixels.len() && i - start < 32767 {
                    if i + 2 < pixels.len() && word(i) == word(i + 1) && word(i) == word(i + 2) {
                        break;
                    }
                    i += 1;
                }
                encoded.extend_from_slice(&((i - start) as u16).to_le_bytes());
                for pos in start..i {
                    encoded.extend_from_slice(&word(pos).to_le_bytes());
                }
            }
        }
        assert!(
            self.bytes.len() + 21 + encoded.len() <= 64 * 1024 * 1024,
            "synthetic capture limit"
        );
        self.bytes.extend_from_slice(&(w as u32).to_le_bytes());
        self.bytes.extend_from_slice(&(h as u32).to_le_bytes());
        self.bytes.extend_from_slice(&us.to_le_bytes());
        self.bytes.push(u8::from(delta));
        self.bytes
            .extend_from_slice(&(encoded.len() as u32).to_le_bytes());
        self.bytes.extend_from_slice(&encoded);
        self.last.clear();
        self.last.extend_from_slice(pixels);
        self.size = (w, h);
        self.count += 1;
    }
    fn write(&self, dir: &std::path::Path) {
        let mut f = std::fs::OpenOptions::new()
            .write(true)
            .create_new(true)
            .open(dir.join("motion.nxframes"))
            .unwrap();
        f.write_all(b"NXMF0001").unwrap();
        f.write_all(&self.count.to_le_bytes()).unwrap();
        f.write_all(&self.bytes).unwrap();
    }
}
struct Selected {
    name: String,
    w: i32,
    h: i32,
    bits: Vec<u32>,
}
impl Selected {
    fn write(&self, dir: &std::path::Path) {
        // 32-bit top-down DIB, composited against fixed neutral colour, only
        // from the buffer of an already successful owned UpdateLayeredWindow.
        let mut out = std::io::BufWriter::new(
            std::fs::OpenOptions::new()
                .write(true)
                .create_new(true)
                .open(dir.join(format!("{}.bmp", self.name)))
                .unwrap(),
        );
        let size = (self.bits.len() * 4) as u32;
        out.write_all(b"BM").unwrap();
        for value in [
            size + 54,
            0,
            54,
            40,
            self.w as u32,
            (-self.h) as u32,
            1 | (32 << 16),
            0,
            size,
            0,
            0,
            0,
            0,
        ] {
            out.write_all(&value.to_le_bytes()).unwrap();
        }
        for &p in &self.bits {
            let a = p >> 24;
            let rgb =
                [0, 8, 16].map(|s| ((((p >> s) & 255) + 238 * (255 - a) / 255).min(255)) as u8);
            out.write_all(&[rgb[0], rgb[1], rgb[2], 255]).unwrap();
        }
    }
}
// One-shot in-process, explicitly armed only by the synthetic artwork test.
thread_local! {static ART_FRAME:RefCell<Option<Option<Selected>>>=const{RefCell::new(None)};}
// Capture rectangles from the actual control painter in the same owned presentation.
thread_local! {static ART_CONTROLS:RefCell<Option<Vec<(Rect,bool)>>>=const{RefCell::new(None)};}
pub(super) fn media_control_paint(rect: Rect, blocked: bool) {
    ART_CONTROLS.with_borrow_mut(|list| {
        if let Some(list) = list {
            list.push((rect, blocked));
        }
    });
}
pub(super) fn capture_art(d: &Data, dir: &std::path::Path, name: &str) -> usize {
    assert!(d.reference_scene() && !d.flat.get() && d.page.get() != Page::Clipboard);
    ART_FRAME.set(Some(None));
    ART_CONTROLS.set(Some(Vec::new()));
    assert!(
        d.present(d.window.get(), None),
        "owned layered window presentation failed"
    );
    let mut selected = ART_FRAME.take().flatten().expect("actual owned HWND frame");
    selected.name = name.into();
    let controls = ART_CONTROLS.take().unwrap();
    let mut red = 0;
    let mut landed_red = 0;
    let landing = (name == "player" && d.page.get() == Page::Music).then(|| {
        let c = scene::media_cover(d.logical(selected.w), d.media_layout.get());
        let x = d.dip(c.l + 1);
        let y = d.dip(d.fit_y(c.t + 1));
        let side = d
            .dip(c.r - c.l - 2)
            .min(d.dip(d.fit_y(c.b - 1) - d.fit_y(c.t + 1)))
            .max(1);
        scene::rect(x, y, x + side, y + side)
    });
    for (i, &pixel) in selected.bits.iter().enumerate() {
        let (r, g, b) = ((pixel >> 16) & 255, (pixel >> 8) & 255, pixel & 255);
        if r <= 175 || !(43..85).contains(&g) || !(65..113).contains(&b) || r <= g * 2 {
            continue;
        }
        red += 1;
        let (x, y) = (i as i32 % selected.w, i as i32 / selected.w);
        if landing.is_some_and(|r| x >= r.l && x < r.r && y >= r.t && y < r.b) {
            landed_red += 1;
        }
        assert!(
            !controls.iter().any(|(c, blocked)| !*blocked
                && x >= c.l
                && x < c.r
                && y >= c.t
                && y < c.b),
            "actual artwork pixels cross a painted control at {name}"
        );
    }
    if landing.is_some() {
        assert!(
            landed_red > 200,
            "actual artwork must land in the shared resting cover bounds"
        );
    }
    if name.starts_with("opening-") {
        let hidden = controls.iter().filter(|(_, blocked)| *blocked).count();
        let g = d.frame.get().unwrap();
        if name == "opening-middle" {
            assert!(
                hidden > 0,
                "middle phase must exercise actual control suppression"
            );
        }
        if name == "opening-late" {
            assert!(
                controls.len() > hidden,
                "navigation must reappear at landing"
            );
        }
        println!(
            "ISLAND_ART_PHASE={name} progress={:.3} red={red} visible_controls={} reserved={hidden} overlap=0",
            g.progress,
            controls.len() - hidden
        );
    }
    selected.write(dir);
    red
}
/// In-memory comparison of the actual owned presented hero pixels. No file,
/// external HWND, old-page texture, screen DC or cached screenshot is involved.
pub(super) fn sample_owned_hero(d: &Data, region: Rect) -> Vec<u32> {
    assert!(
        d.reference_scene()
            && !d.flat.get()
            && d.page.get() == Page::Pc
            && !d.private_pixel_surface()
    );
    ART_FRAME.set(Some(None));
    assert!(d.present(d.window.get(), None));
    let frame = ART_FRAME.take().flatten().expect("actual owned hero frame");
    assert!(
        region.l >= 0
            && region.t >= 0
            && region.r <= frame.w
            && region.b <= frame.h
            && region.r > region.l
            && region.b > region.t
    );
    let mut pixels = Vec::with_capacity(((region.r - region.l) * (region.b - region.t)) as usize);
    for y in region.t..region.b {
        pixels.extend_from_slice(
            &frame.bits[(y * frame.w + region.l) as usize..(y * frame.w + region.r) as usize],
        );
    }
    pixels
}
// QA-only trace of actual clock evaluations and raster paths, without
// provider reads, desktop pixels, or retained real metadata.
thread_local! {static PHASE_TRACE:RefCell<Option<PhaseTrace>>=const{RefCell::new(None)};}
struct PhaseTrace {
    extended_schema: bool,
    start: Instant,
    frame: usize,
    calls: Vec<String>,
    rims: Vec<String>,
    active: usize,
    drawn: usize,
    settled_turns: f64,
    compact_turns: f64,
}
impl PhaseTrace {
    fn new(extended_schema: bool) -> Self {
        Self {
            extended_schema,
            start: Instant::now(),
            frame: 0,
            calls: vec![],
            rims: vec![],
            active: 0,
            drawn: 0,
            settled_turns: 0.,
            compact_turns: 0.,
        }
    }
    fn call(&mut self, mut row: String, morph: bool, brightness: u32) {
        if self.extended_schema {
            use std::fmt::Write as _;
            write!(row, ",{morph},{brightness}").unwrap();
        }
        self.calls.push(row);
    }
}
#[allow(clippy::too_many_arguments)]
pub(super) fn flow_sample(
    d: &Data,
    now: Instant,
    b: behavior::Behavior,
    ratio: f32,
    allowed: bool,
    before: (Instant, f32),
    phase: f32,
) {
    PHASE_TRACE.with_borrow_mut(|slot|if let Some(t)=slot{
        let dt=now.saturating_duration_since(before.0).as_secs_f32().min(0.2);
        let signed_rate=b.speed as f32/400.*ratio.clamp(0.12,1.).sqrt()*if b.reverse{-1.}else{1.};
        let expected=if allowed{(before.1+dt*signed_rate).rem_euclid(1.)}else{before.1};
        assert!((phase-expected).abs()<0.0001,"actual renderer phase failed integrated rate");
        if allowed&&dt>0.{t.active+=1;}
        assert!(t.calls.len()<20_000);
        let g=d.frame.get().unwrap();
        // Only nominal-rate turns count toward the V316 complete compact-cycle gate.
        if allowed&&g.compact()&&b.speed==100&&b.brightness==78&&!b.reverse{t.compact_turns+=f64::from((dt*signed_rate).abs());}
        if allowed&&!g.morph&&g.progress==1.{t.settled_turns+=f64::from((dt*signed_rate).abs());}
        t.call(format!("{},{},call,{},{},{},{:.8},{:.8},{:.9},{:.6},{:.7},{},{:.7},{},{},{},{},{},{:?}",t.frame,
            now.saturating_duration_since(t.start).as_micros(),b.border,b.speed,b.reverse,before.1,phase,dt,ratio,signed_rate,allowed,
            g.progress,g.source,g.panel.l,g.panel.t,g.panel.r,g.panel.b,d.media_layout.get()),g.morph,b.brightness);
    });
}
pub(super) fn rim_sample(
    r: Rect,
    radius: f32,
    inset: f32,
    b: behavior::Behavior,
    phase: f32,
    progress: f32,
    album: Option<u32>,
) {
    PHASE_TRACE.with_borrow_mut(|slot|if let Some(t)=slot{
        let w=(r.r-r.l)as f32-2.*inset;let h=(r.b-r.t)as f32-2.*inset;
        let a=(radius-inset).max(0.5).min(w/2.).min(h/2.);
        let length=2.*(w+h-4.*a)+std::f32::consts::TAU*a;
        assert!(length>0. && (0.0..=1.0).contains(&phase));
        let landmark=match b.border{
            6=>format!("{:.6}",(-phase).rem_euclid(1.)),
            8|9=>format!("{:.6}",phase.rem_euclid(1.)),
            10=>format!("{:.6}",(phase/2.+0.125).rem_euclid(1.)),
            _=>String::new(),
        };
        let signature=[0.,0.25,0.5,0.75].map(|at|{let(rgb,alpha)=b.color_context(at,phase,album);format!("{rgb:06x}/{alpha}")}).join(",");
        assert!(t.rims.len()<20_000);
        t.rims.push(format!("{},{},drawn,{},{phase:.7},{progress:.7},{},{},{},{},{radius:.3},{inset:.3},{length:.5},0,{landmark},{signature},{}",
            t.frame,t.start.elapsed().as_micros(),b.border,r.l,r.t,r.r,r.b,album.is_some()));
        t.drawn+=1;
    });
}
fn presented_phase(d: &Data) {
    PHASE_TRACE.with_borrow_mut(|slot|if let Some(t)=slot{
        let g=d.frame.get().unwrap();let b=d.behavior.get();
        let (_,phase)=d.flow_clock.get().diagnostic();
        t.call(format!("{},{},present,{},{},{},{phase:.8},{phase:.8},0,0,0,false,{:.7},{},{},{},{},{},{:?}",t.frame,
            t.start.elapsed().as_micros(),b.border,b.speed,b.reverse,g.progress,g.source,g.panel.l,g.panel.t,g.panel.r,g.panel.b,d.media_layout.get()),g.morph,b.brightness);
        if b.border==0||b.brightness==0{
            // Observe no rendered pattern. No invented peak or color sample.
            let a=d.shape(g.panel,g.progress).area;
            t.rims.push(format!("{},{},off,{},{phase:.7},{:.7},{},{},{},{},,,,,,,,,,",t.frame,
                t.start.elapsed().as_micros(),b.border,g.progress,a.l,a.t,a.r,a.b));
        }
        if g.morph{
            let mut r=Rect::default();
            if unsafe{GetClientRect(d.window.get(),&mut r)}!=0{assert!(!d.can_paint_controls(d.window.get(),r));}
        }
        t.frame+=1;
    });
}
pub(super) fn presented(d: &Data, r: Rect, bits: &[u32]) {
    presented_phase(d);
    ART_FRAME.with_borrow_mut(|f| {
        if let Some(entry) = f
            && entry.is_none()
        {
            *entry = Some(Selected {
                name: String::new(),
                w: r.r,
                h: r.b,
                bits: bits.to_vec(),
            });
        }
    });
    TAPE.with_borrow_mut(|slot| {
        let Some(t) = slot else { return };
        let g = d.frame.get().unwrap();
        let a = d.shape(g.panel, g.progress).area;
        let stamp = t.start.elapsed().as_micros();
        t.rows.push(format!(
            "{stamp},{},{},{},{},{},{},{},{},{:?},{}",
            r.r,
            r.b,
            g.progress,
            a.l,
            a.t,
            a.r,
            a.b,
            g.source,
            d.page.get(),
            d.behavior.get().border
        ));
        if t.hosted {
            t.stream.add(r.r, r.b, stamp.try_into().unwrap(), bits);
            let owner = match d.page.get() {
                Page::Home => "home",
                Page::Music => "music",
                Page::Timer => "timer",
                Page::PrivacyFixture => "privacy",
                _ => return,
            };
            let phase = if g.morph {
                if d.curve.get().to == 0. {
                    "close"
                } else {
                    "open"
                }
            } else if g.compact() {
                "compact"
            } else {
                "settled"
            };
            let bin = if g.morph {
                (g.progress * 6.).floor() as u8
            } else {
                0
            };
            let name = format!("{owner}-{phase}-{}-{bin}", g.source);
            let bytes = bits.len() * 4;
            let keyframe = !g.morph || matches!(bin, 1 | 2 | 3 | 5);
            if keyframe
                && t.selected.len() < 80
                && t.selected_bytes + bytes <= 48 * 1024 * 1024
                && !t.selected.iter().any(|f| f.name == name)
            {
                t.selected_bytes += bytes;
                t.selected.push(Selected {
                    name,
                    w: r.r,
                    h: r.b,
                    bits: bits.to_vec(),
                });
            }
        }
        if t.save {
            // Only hold the synthetic frames. No I/O or codec in the presentation loop.
            assert!(t.buffers.len() < 1200);
            t.buffers.push(
                unsafe { std::slice::from_raw_parts(bits.as_ptr().cast(), bits.len() * 4) }
                    .to_vec(),
            );
        }
    });
    handoff318::after_present(d);
}
#[link(name = "user32")]
unsafe extern "system" {
    fn PeekMessageW(msg: *mut Msg, w: Raw, min: u32, max: u32, flags: u32) -> i32;
    fn MsgWaitForMultipleObjectsEx(
        n: u32,
        handles: *const Raw,
        ms: u32,
        mask: u32,
        flags: u32,
    ) -> u32;
    fn WindowFromPoint(pt: Point) -> Raw;
    fn SendMessageW(w: Raw, msg: u32, a: usize, b: isize) -> isize;
}
#[test]
#[ignore = "explicit local synthetic HWND, requires NEXORA_LIQUID_QA directory"]
fn local_motion() {
    let dir = std::path::PathBuf::from(std::env::var_os("NEXORA_LIQUID_QA").unwrap());
    assert!(dir.is_dir());
    let scenario = std::env::var("NEXORA_LIQUID_MODE").unwrap_or_default();
    let hosted = scenario == "hosted";
    if hosted {
        assert!(matches!(
            std::env::var("GITHUB_REF").as_deref(),
            Ok("refs/heads/design/island-3-1-liquid-motion"
                | "refs/heads/design/island-3-1-1-physical-polish"
                | "refs/heads/design/island-3-1-2-living-glass"
                | "refs/heads/design/island-3-1-3-art-qa"
                | "refs/heads/design/island-3-1-4-premium-motion-living-glass"
                | "refs/heads/design/island-3-1-5-motion-composition-final-art"
                | "refs/heads/design/island-3-1-6-final-readiness"
                | "refs/heads/design/island-3-1-7-visual-perfection"
                | "refs/heads/design/island-3-1-8-visual-performance")
        ));
        for (k, v) in [
            ("GITHUB_ACTIONS", "true"),
            ("RUNNER_ENVIRONMENT", "github-hosted"),
            ("RUNNER_OS", "Windows"),
            ("GITHUB_REPOSITORY", "Forz1k/NEXORA"),
            ("GITHUB_EVENT_NAME", "push"),
            ("NEXORA_ISLAND_HOSTED_HWND", "1"),
        ] {
            assert_eq!(std::env::var(k).as_deref(), Ok(v));
        }
        assert_eq!(
            dir,
            std::path::PathBuf::from(std::env::var_os("RUNNER_TEMP").unwrap()).join("nx31-motion")
        );
        assert!(dir.read_dir().unwrap().next().is_none());
    }
    let record = scenario.is_empty() || hosted;
    let island = Island::open(false).expect("exclusive test window");
    let d = &island.data;
    let w = d.window.get();
    d.reference_clock.set(Some([2026, 12, 3, 30, 22, 48, 0, 0]));
    assert!(!d.suppressed.get() && !d.flat.get());
    d.look.set(look::Look {
        click: true,
        ..Default::default()
    });
    d.system_reduced.set(false); // explicit motion fixture, never changes OS settings
    d.no_motion.set(false);
    d.behavior.set(behavior::Behavior::default());
    d.paint_layout(true);
    unsafe { UpdateWindow(w) };
    let started = Instant::now();
    TAPE.set(Some(Tape {
        start: started,
        save: record && !hosted,
        rows: vec![],
        buffers: vec![],
        hosted,
        selected: vec![],
        selected_bytes: 0,
        stream: Stream::default(),
    }));
    let render = || {
        d.paint_layout(true);
        unsafe { UpdateWindow(w) };
        assert!(!d.flat.get() && !d.region_failed.get());
    };
    let click = |i: usize| {
        let g = d.frame.get().unwrap();
        let r = if g.morph {
            g.panel
        } else {
            liquid::parts(g.row)[i].unwrap()
        };
        let x = d.dip((r.l + r.r) / 2);
        let y = d.dip((r.t + r.b) / 2);
        let l = ((y as isize) << 16) | x as isize;
        unsafe {
            SendMessageW(w, 0x201, 1, l);
            SendMessageW(w, 0x202, 0, l);
        }
    };
    let run_queue = |ms: u64| {
        let deadline = Instant::now() + Duration::from_millis(ms);
        while Instant::now() < deadline {
            unsafe {
                let mut msg: Msg = std::mem::zeroed();
                // Only timer/paint work from this owned window, no injected cursor moves.
                for id in [0x113, 0xf] {
                    if PeekMessageW(&mut msg, w, id, id, 1) != 0 {
                        TranslateMessage(&msg);
                        DispatchMessageW(&msg);
                    }
                }
                let left = deadline
                    .saturating_duration_since(Instant::now())
                    .as_millis();
                MsgWaitForMultipleObjectsEx(0, null(), left.min(55) as u32, 0x30, 4);
            }
        }
    };
    let pump = |ms: u64| {
        let now = Instant::now();
        let mut next = now;
        while now.elapsed() < Duration::from_millis(ms) {
            unsafe {
                SendMessageW(w, 0x113, MOTION_TICK, 0);
                UpdateWindow(w);
            }
            next += Duration::from_micros(16667);
            std::thread::sleep(next.saturating_duration_since(Instant::now()));
        }
    };
    let check = || {
        let mut r = Rect::default();
        unsafe { GetWindowRect(w, &mut r) };
        let at=|x,y|unsafe{WindowFromPoint(Point{x:r.l+d.dip(x),y:r.t+d.dip(y)})}==w;
        let layout = d.frame.get().unwrap().row;
        let c = layout.core;
        assert!(at((c.l + c.r) / 2, 18));
        assert!(!at(c.l, c.t));
        if let Some(m) = layout.media {
            assert!(!at((m.r + c.l) / 2, 18));
        }
        if let Some(a) = layout.activity {
            assert!(!at((a.l + c.r) / 2, 18));
        }
    };
    if record {
        render();
        check();
        let mut next = Instant::now();
        for i in 0..142 {
            let mut m = d.magnet.get();
            let row = d.rest_layout(604);
            let x = match i {
                0..=45 => 533. - i as f32 * 3.5,
                46..=88 => 375. - (i - 45) as f32 * 5.,
                89..=107 => 130.,
                _ => 130. + (i - 107) as f32 * 6.,
            };
            let y = if i < 87 { 38. } else { 22. };
            m.pressed = (i > 135).then_some(1);
            m.update(Instant::now(), row, Some((x, y)), 1.);
            d.magnet.set(m);
            render();
            next += Duration::from_micros(16667);
            std::thread::sleep(next.saturating_duration_since(Instant::now()));
        }
        click(1);
        assert!(d.pinned.get());
        pump(570);
        d.dismiss_expansion();
        pump(340);
        d.magnet.set(Default::default());
        *d.media_view.borrow_mut() = Snapshot {
            generation: 1,
            track_revision: 1,
            title: "Тихий космос".into(),
            artist: "NEXORA QA".into(),
            source: "Тестовый плеер".into(),
            state: "Воспроизводится",
            actions: Action::Pause.bit(),
            ..Snapshot::default()
        };
        d.media_enabled.set(true);
        d.seed_wave(&[0.1, 0.4, 0.7, 0.2, 0.5]);
        d.reference_privacy.set(3);
        d.focus.set(Focus::Paused(Duration::from_secs(300)));
        d.behavior.set(behavior::Behavior {
            border: 1,
            ..Default::default()
        });
        render();
        pump(335);
        check();
        for (i, page) in [
            (0, Page::Music),
            (2, Page::PrivacyFixture),
            (2, Page::Timer),
            (1, Page::Home),
        ] {
            if page == Page::Timer {
                let a = d.frame.get().unwrap().row.activity.unwrap();
                let l = ((d.dip(18) as isize) << 16) | d.dip(a.r - 34) as isize;
                unsafe {
                    SendMessageW(w, 0x201, 1, l);
                    SendMessageW(w, 0x202, 0, l);
                }
            } else {
                click(i);
            }
            assert_eq!(d.page.get(), page);
            pump(480);
            d.dismiss_expansion();
            pump(350);
        }
        click(0);
        pump(55);
        d.media_enabled.set(false);
        d.paint_layout(true);
        pump(360);
        d.dismiss_expansion();
        pump(370);
        d.reference_privacy.set(0);
        render();
        pump(300);
        click(1);
        pump(80);
        click(1);
        pump(65);
        click(1);
        pump(415);
        d.dismiss_expansion();
        pump(350);
        d.no_motion.set(true);
        render();
        click(1);
        assert!(!d.frame.get().unwrap().morph);
        d.dismiss_expansion();
        assert!(d.frame.get().unwrap().compact());
        for scale in [80, 100, 120] {
            d.look.set(look::Look {
                scale,
                click: true,
                ..Default::default()
            });
            render();
            check();
        }
        assert!(d.media_client.borrow().is_none());
    } else {
        match scenario.as_str() {
            "static" => {
                render();
                run_queue(14000);
            }
            "rgb" => {
                d.set_behavior(behavior::Behavior {
                    border: 1,
                    ..Default::default()
                });
                render();
                run_queue(14000);
            }
            "repeat" => {
                for _ in 0..50 {
                    d.toggle_expansion();
                    run_queue(400);
                    d.dismiss_expansion();
                    run_queue(320);
                }
            }
            _ => panic!("unknown scenario"),
        }
    }
    let tape = TAPE.take().unwrap();
    let mut out = std::fs::File::create(dir.join("frames.csv")).unwrap();
    writeln!(
        out,
        "us,width,height,progress,left,top,right,bottom,source,page,border"
    )
    .unwrap();
    for row in &tape.rows {
        writeln!(out, "{row}").unwrap();
    }
    if hosted {
        for owner in ["home", "music", "timer", "privacy"] {
            assert!(
                tape.selected
                    .iter()
                    .any(|f| f.name.starts_with(&format!("{owner}-settled"))),
                "missing settled {owner}"
            );
            assert!(
                tape.selected
                    .iter()
                    .filter(|f| f.name.starts_with(&format!("{owner}-open")))
                    .count()
                    >= 2,
                "missing opening {owner}"
            );
        }
        assert_eq!(tape.stream.count as usize, tape.rows.len());
        tape.stream.write(&dir);
        for f in &tape.selected {
            f.write(&dir);
        }
        println!(
            "NX31_OWNED_MOTION rows={} selected={} desktop=NOT_CAPTURED real_microphone=NOT_RUN",
            tape.rows.len(),
            tape.selected.len()
        );
    } else if record {
        let mut raw =
            std::io::BufWriter::new(std::fs::File::create(dir.join("frames.bgra")).unwrap());
        for buf in tape.buffers {
            raw.write_all(&buf).unwrap();
        }
    }
    println!(
        "mode={scenario:?} dpi={} elapsed={:?}",
        d.dpi(),
        started.elapsed()
    );
}

/// Actual synthetic owned-window snapshots and original timestamped presentations.
/// No provider is opened and no desktop/client content is captured.
#[test]
#[ignore = "explicit hosted Living Glass owned RGB/ambient fixture"]
fn living_glass_matrix() {
    for (k, v) in [
        ("GITHUB_ACTIONS", "true"),
        ("RUNNER_ENVIRONMENT", "github-hosted"),
        ("RUNNER_OS", "Windows"),
        ("GITHUB_REPOSITORY", "Forz1k/NEXORA"),
        ("GITHUB_EVENT_NAME", "push"),
        ("NEXORA_ISLAND_HOSTED_HWND", "1"),
    ] {
        assert_eq!(std::env::var(k).as_deref(), Ok(v));
    }
    assert!(matches!(
        std::env::var("GITHUB_REF").as_deref(),
        Ok("refs/heads/design/island-3-1-2-living-glass"
            | "refs/heads/design/island-3-1-3-art-qa"
            | "refs/heads/design/island-3-1-4-premium-motion-living-glass"
            | "refs/heads/design/island-3-1-5-motion-composition-final-art"
            | "refs/heads/design/island-3-1-6-final-readiness"
            | "refs/heads/design/island-3-1-7-visual-perfection"
            | "refs/heads/design/island-3-1-8-visual-performance")
    ));
    let dir =
        std::path::PathBuf::from(std::env::var_os("RUNNER_TEMP").unwrap()).join("nx312-living");
    std::fs::create_dir(&dir).expect("fresh owned output");
    let island = Island::open(false).expect("own HWND");
    let d = &island.data;
    let w = d.window.get();
    d.reference_clock.set(Some([2026, 12, 3, 30, 22, 48, 0, 0]));
    d.system_reduced.set(false);
    d.look.set(look::Look {
        click: true,
        ..Default::default()
    });
    d.set_living(behavior::Living {
        ambient: 0,
        cursor: 0,
        ..Default::default()
    });
    d.to_page(Page::Home);
    let render = || {
        d.paint_layout(true);
        unsafe { UpdateWindow(w) };
        assert!(!d.flat.get() && !d.region_failed.get());
    };
    let snap = |name: &str| -> Selected {
        assert!(d.reference_scene() && !d.private_pixel_surface());
        ART_FRAME.set(Some(None));
        assert!(d.present(w, None));
        let mut f = ART_FRAME
            .take()
            .flatten()
            .expect("owned compositor submission");
        f.name = name.into();
        f.write(&dir);
        f
    };
    let set_progress = |value: f64| {
        let curve = d.curve.get();
        let offset = (0..=400)
            .find(|&ms| {
                let p = curve.value(curve.start + Duration::from_millis(ms));
                if curve.to == 1. {
                    p >= value
                } else {
                    p <= value
                }
            })
            .unwrap();
        let mut c = curve;
        c.start = Instant::now() - Duration::from_millis(offset);
        d.curve.set(c);
        render();
    };
    let settle = || {
        let mut c = d.curve.get();
        c.start = Instant::now() - Duration::from_secs(1);
        d.curve.set(c);
        render();
    };
    for mode in 0..=14 {
        d.no_motion.set(true);
        d.dismiss_expansion();
        d.magnet.set(Default::default());
        render();
        d.set_behavior(behavior::Behavior {
            border: mode,
            brightness: 78,
            glow: 66,
            ..Default::default()
        });
        d.no_motion.set(false);
        d.light_since.set(None);
        d.sync_border();
        render();
        let tag = format!("mode-{mode:02}");
        let _ = snap(&format!("{tag}-compact"));
        let row = d.rest_layout(604);
        for _ in 0..5 {
            let mut m = d.magnet.get();
            m.update(Instant::now(), row, Some((375., 22.)), 1.);
            d.magnet.set(m);
            render();
            std::thread::sleep(Duration::from_millis(16));
        }
        let _ = snap(&format!("{tag}-hover"));
        d.magnet.set(Default::default());
        render();
        d.pinned.set(true);
        d.target();
        set_progress(0.45);
        let g = d.frame.get().unwrap();
        assert!(g.morph && g.progress > 0.2 && g.progress < 0.85);
        let _ = snap(&format!("{tag}-opening"));
        settle();
        assert!(!d.frame.get().unwrap().morph);
        let a = snap(&format!("{tag}-expanded"));
        std::thread::sleep(Duration::from_millis(220));
        let b = snap(&format!("{tag}-expanded-later"));
        if mode == 0 || mode == 13 {
            assert_eq!(a.bits, b.bits, "static mode changed");
        } else {
            assert_ne!(a.bits, b.bits, "dynamic contour did not change");
        }
        d.dismiss_expansion();
        set_progress(0.45);
        assert!(d.frame.get().unwrap().morph);
        let _ = snap(&format!("{tag}-closing"));
        settle();
        assert!(d.frame.get().unwrap().compact());
        let _ = snap(&format!("{tag}-returned"));
    }
    for mode in [1, 5, 8, 9] {
        d.no_motion.set(true);
        d.dismiss_expansion();
        render();
        d.set_behavior(behavior::Behavior {
            border: mode,
            brightness: 78,
            glow: 66,
            ..Default::default()
        });
        d.no_motion.set(false);
        d.light_since.set(None);
        let sub = dir.join(format!("flow-{mode:02}"));
        std::fs::create_dir(&sub).unwrap();
        TAPE.set(Some(Tape {
            start: Instant::now(),
            save: false,
            rows: vec![],
            buffers: vec![],
            hosted: true,
            selected: vec![],
            selected_bytes: 0,
            stream: Stream::default(),
        }));
        let run = |ms: u64, step: u64| {
            let start = Instant::now();
            while start.elapsed() < Duration::from_millis(ms) {
                d.paint_layout(false);
                assert!(d.present(w, None));
                std::thread::sleep(Duration::from_millis(step));
            }
        };
        run(300, 40);
        d.pinned.set(true);
        d.target();
        run(450, 25);
        run(12_000, 120);
        d.dismiss_expansion();
        run(400, 25);
        run(300, 40);
        let t = TAPE.take().unwrap();
        assert!(t.rows.len() >= 60 && t.stream.count as usize == t.rows.len());
        let mut out = std::fs::File::create(sub.join("frames.csv")).unwrap();
        writeln!(
            out,
            "us,width,height,progress,left,top,right,bottom,source,page,border"
        )
        .unwrap();
        for r in &t.rows {
            writeln!(out, "{r}").unwrap();
        }
        t.stream.write(&sub);
        for f in &t.selected {
            f.write(&sub);
        }
        println!(
            "NX312_FLOW mode={mode} frames={} exact_owned_only",
            t.rows.len()
        );
    }
    d.no_motion.set(true);
    d.dismiss_expansion();
    render();
    d.set_behavior(behavior::Behavior::default());
    d.set_living(behavior::Living::default());
    d.pinned.set(true);
    d.target();
    render();
    d.no_motion.set(false);
    d.light_since.set(None);
    d.sync_border();
    assert!(d.border_timer.get() && d.ambient_motion());
    let sub = dir.join("flow-living");
    std::fs::create_dir(&sub).unwrap();
    TAPE.set(Some(Tape {
        start: Instant::now(),
        save: false,
        rows: vec![],
        buffers: vec![],
        hosted: true,
        selected: vec![],
        selected_bytes: 0,
        stream: Stream::default(),
    }));
    let run = |ms: u64, step: u64| {
        let start = Instant::now();
        while start.elapsed() < Duration::from_millis(ms) {
            d.paint_layout(false);
            assert!(d.present(w, None));
            std::thread::sleep(Duration::from_millis(step));
        }
    };
    let a = snap("ambient-00");
    for t in [4, 8, 12] {
        run(4000, 120);
        let _ = snap(&format!("ambient-{t:02}"));
    }
    let end = snap("ambient-13");
    assert_ne!(a.bits, end.bits);
    d.cursor_retarget(Some((d.dip(65), d.dip(48))));
    run(150, 25);
    let a = snap("cursor-left");
    d.cursor_retarget(Some((d.dip(550), d.dip(48))));
    run(150, 25);
    let b = snap("cursor-right");
    assert_ne!(a.bits, b.bits);
    d.cursor_retarget(None);
    run(250, 25);
    let _ = snap("cursor-cleared");
    d.set_living(behavior::Living {
        ambient: 0,
        cursor: 0,
        ..Default::default()
    });
    d.to_page(Page::Widgets);
    let now = Instant::now();
    let idx = Page::TABS.iter().position(|p| *p == Page::Widgets).unwrap() as f32;
    d.tab_motion.set(Some(behavior::TabMotion::new(
        0.,
        idx,
        now - Duration::from_millis(65),
    )));
    d.light_since.set(Some(now - Duration::from_millis(65)));
    assert!(d.tab_position(Instant::now()).is_some());
    let _ = snap("tab-morph");
    run(230, 25);
    assert!(d.tab_position(Instant::now()).is_none());
    let _ = snap("tab-settled");
    let l = d.test_point(Target::Tab(Page::Widgets));
    unsafe {
        SendMessageW(w, 0x201, 1, l);
    }
    assert!(d.press_phase(Instant::now()).is_some());
    let _ = snap("press-ripple");
    run(80, 25);
    unsafe {
        SendMessageW(w, 0x1f, 0, 0);
    }
    run(230, 25);
    assert!(d.press_phase(Instant::now()).is_none());
    let _ = snap("press-cleared");
    println!("NX312_MICRO tab=PASS press=PASS owned_only");
    // Explicit synthetic inputs prove the real graph renderer without inventing
    // machine observations or generating a history from unavailable values.
    d.page.set(Page::Pc);
    *d.pc_view.borrow_mut() = pc::View::Ready(pc::Reading::fixture(
        crate::island_model::PcNumbers {
            cpu: Some(2700),
            memory: Some(nexora_telemetry::Memory {
                physical_total_bytes: 32 * 1_073_741_824,
                physical_available_bytes: 18 * 1_073_741_824,
            }),
            logical: Some(24),
            uptime_ms: Some(9_000_000),
        },
        PowerView {
            source: "Тестовый источник",
            battery: "Нет данных",
            percent: None,
            summary: "Синтетические данные QA".into(),
        },
    ));
    for (cpu, ram) in [
        (110, 408),
        (170, 416),
        (150, 422),
        (320, 436),
        (290, 438),
        (270, 437),
    ] {
        d.load_history.borrow_mut().push(Some(cpu), Some(ram));
    }
    render();
    let _ = snap("pc-history");
    run(400, 80);
    let t = TAPE.take().unwrap();
    assert!(t.rows.len() >= 60 && t.stream.count as usize == t.rows.len());
    let mut out = std::fs::File::create(sub.join("frames.csv")).unwrap();
    writeln!(
        out,
        "us,width,height,progress,left,top,right,bottom,source,page,border"
    )
    .unwrap();
    for r in &t.rows {
        writeln!(out, "{r}").unwrap();
    }
    t.stream.write(&sub);
    for f in &t.selected {
        f.write(&sub);
    }
    println!(
        "NX312_LIVING_DETAIL frames={} synthetic_pc_history=PASS",
        t.rows.len()
    );
    d.set_behavior(behavior::Behavior {
        reduced: true,
        border: 1,
        ..Default::default()
    });
    assert!(!d.border_timer.get() && !d.ambient_motion());
    println!(
        "NX312_LIVING_MATRIX modes=15 snapshots=118 flow_videos=5 ambient=PASS cursor=PASS reduced=PASS desktop=NOT_CAPTURED providers=OFF"
    );
}

/// Complete bounded V3.1.4 renderer evidence. No live providers, screen DC,
/// real capture metadata, or private Clipboard page.
#[test]
#[ignore = "explicit exact hosted V3.1.4 synthetic contour and page replay"]
fn premium_motion_phase_matrix() {
    for (k, v) in [
        ("GITHUB_ACTIONS", "true"),
        ("RUNNER_ENVIRONMENT", "github-hosted"),
        ("RUNNER_OS", "Windows"),
        ("GITHUB_REPOSITORY", "Forz1k/NEXORA"),
        ("GITHUB_EVENT_NAME", "push"),
        ("NEXORA_ISLAND_HOSTED_HWND", "1"),
    ] {
        assert_eq!(std::env::var(k).as_deref(), Ok(v));
    }
    assert!(matches!(
        std::env::var("GITHUB_REF").as_deref(),
        Ok("refs/heads/design/island-3-1-4-premium-motion-living-glass"
            | "refs/heads/design/island-3-1-5-motion-composition-final-art"
            | "refs/heads/design/island-3-1-6-final-readiness"
            | "refs/heads/design/island-3-1-7-visual-perfection"
            | "refs/heads/design/island-3-1-8-visual-performance")
    ));
    let full_cycle = matches!(
        std::env::var("GITHUB_REF").as_deref(),
        Ok(
            "refs/heads/design/island-3-1-5-motion-composition-final-art"
                | "refs/heads/design/island-3-1-6-final-readiness"
                | "refs/heads/design/island-3-1-7-visual-perfection"
                | "refs/heads/design/island-3-1-8-visual-performance"
        )
    );
    let dir = std::path::PathBuf::from(std::env::var_os("RUNNER_TEMP").unwrap())
        .join("nx314-premium-motion");
    std::fs::create_dir(&dir).expect("fresh owned output");
    let compact_cycle = matches!(
        std::env::var("GITHUB_REF").as_deref(),
        Ok("refs/heads/design/island-3-1-6-final-readiness"
            | "refs/heads/design/island-3-1-7-visual-perfection"
            | "refs/heads/design/island-3-1-8-visual-performance")
    );
    let island = Island::open(false).expect("own HWND");
    let d = &island.data;
    let w = d.window.get();
    d.reference_clock.set(Some([2026, 12, 3, 30, 22, 48, 0, 0]));
    d.look.set(look::Look {
        click: true,
        ..Default::default()
    });
    d.system_reduced.set(false);
    d.set_living(behavior::Living {
        ambient: 0,
        cursor: 0,
        ..Default::default()
    });
    let render = || {
        d.paint_layout(false);
        assert!(d.present(w, None));
        assert!(!d.flat.get() && !d.region_failed.get());
    };
    let run = |ms: u64, step: u64| {
        let now = Instant::now();
        while now.elapsed() < Duration::from_millis(ms) {
            render();
            std::thread::sleep(Duration::from_millis(step));
        }
    };
    let start = || {
        PHASE_TRACE.set(Some(PhaseTrace::new(compact_cycle)));
        TAPE.set(Some(Tape {
            start: Instant::now(),
            save: false,
            rows: vec![],
            buffers: vec![],
            hosted: true,
            selected: vec![],
            selected_bytes: 0,
            stream: Stream::default(),
        }));
    };
    let finish = |path: &std::path::Path, mode: u8| {
        let t = TAPE.take().unwrap();
        let p = PHASE_TRACE.take().unwrap();
        assert!(
            t.rows.len() >= 10 && t.rows.len() == p.frame && t.stream.count as usize == p.frame
        );
        if mode == 0 {
            assert_eq!(p.drawn, 0);
            assert_eq!(p.active, 0);
        } else if mode == 13 {
            assert!(p.drawn > 0);
            assert_eq!(p.active, 0);
        } else {
            assert!(p.drawn > 0 && p.active > 0, "animated mode did not advance");
            if (full_cycle || compact_cycle)
                && path
                    .file_name()
                    .and_then(|s| s.to_str())
                    .is_some_and(|s| s.starts_with("mode-"))
            {
                assert!(
                    p.settled_turns >= 1.,
                    "RGB mode {mode}: less than one actual settled cycle"
                );
                if compact_cycle {
                    assert!(
                        p.compact_turns >= 1.,
                        "RGB mode {mode}: incomplete nominal compact cycle"
                    );
                    println!(
                        "NX316_RGB_CYCLE mode={mode:02} compact={:.6} expanded={:.6}",
                        p.compact_turns, p.settled_turns
                    );
                }
                println!(
                    "NX315_RGB_FULL_CYCLE mode={mode:02} settled_turns={:.6}",
                    p.settled_turns
                );
            }
        }
        std::fs::create_dir(path).unwrap();
        let mut out = std::fs::File::create(path.join("frames.csv")).unwrap();
        writeln!(
            out,
            "us,width,height,progress,left,top,right,bottom,source,page,border"
        )
        .unwrap();
        for r in &t.rows {
            writeln!(out, "{r}").unwrap();
        }
        t.stream.write(path);
        let mut out = std::fs::File::create(path.join("phase-calls.csv")).unwrap();
        writeln!(out,"frame_id,us,kind,mode,speed,reverse,phase_before,phase_after,dt_used,perimeter_ratio,signed_rate,allowed,progress,source,left,top,right,bottom,media_layout{}",if p.extended_schema{",morph,brightness"}else{""}).unwrap();
        for r in &p.calls {
            writeln!(out, "{r}").unwrap();
        }
        let mut out = std::fs::File::create(path.join("rims.csv")).unwrap();
        writeln!(out,"frame_id,us,kind,mode,phase,progress,left,top,right,bottom,radius,inset,perimeter,origin_s,peak_s,sample_0,sample_25,sample_50,sample_75,album_available").unwrap();
        for r in &p.rims {
            writeln!(out, "{r}").unwrap();
        }
        println!(
            "NX314_PHASE_TRACE mode={mode:02} frames={} calls={} rims={} active={}",
            p.frame,
            p.calls.len(),
            p.rims.len(),
            p.active
        );
    };
    let begin = |page: Page, mode: u8, source: usize| {
        d.no_motion.set(true);
        d.dismiss_expansion();
        d.page.set(page);
        d.origin.set(source);
        d.set_behavior(behavior::Behavior {
            border: mode,
            brightness: 78,
            glow: 66,
            ..Default::default()
        });
        d.magnet.set(Default::default());
        d.no_motion.set(false);
        d.light_since.set(None);
        d.sync_border();
        render();
    };
    for mode in 0..=14 {
        d.reference_privacy.set(1);
        begin(Page::Home, mode, 1);
        start();
        if compact_cycle && mode != 0 && mode != 13 {
            // Wall time is an upper bound, not a proxy for a rendered revolution.
            let wait = Instant::now();
            while PHASE_TRACE.with_borrow(|v| v.as_ref().unwrap().compact_turns) < 1.02
                && wait.elapsed() < Duration::from_secs(8)
            {
                run(160, 65);
            }
        } else {
            run(250, 65);
        }
        d.pinned.set(true);
        d.target();
        run(430, 25);
        run(
            if full_cycle || compact_cycle {
                12_500
            } else {
                4_900
            },
            120,
        );
        d.dismiss_expansion();
        run(90, 18);
        d.pinned.set(true);
        d.target();
        run(420, 25);
        d.dismiss_expansion();
        run(400, 25);
        run(200, 70);
        if compact_cycle {
            let nominal = d.behavior.get();
            let counts = || {
                PHASE_TRACE.with_borrow(|v| {
                    let p = v.as_ref().unwrap();
                    (p.frame, p.active, p.drawn)
                })
            };
            for (brightness, speed, reverse) in
                [(0, 100, false), (100, 25, false), (100, 200, true)]
            {
                let requested = behavior::Behavior {
                    brightness,
                    speed,
                    reverse,
                    ..nominal
                };
                d.set_behavior(requested);
                assert_eq!(d.behavior.get(), requested);
                assert!(d.frame.get().is_some_and(|g| g.compact()));
                let (first, active, drawn) = counts();
                run(350, 52);
                let (end, new_active, new_drawn) = counts();
                assert!(end > first);
                if mode == 0 || brightness == 0 {
                    assert_eq!((new_active, new_drawn), (active, drawn));
                } else {
                    assert!(new_drawn > drawn);
                    assert_eq!(new_active > active, mode != 13);
                }
                // Raw phase-calls and rim rows can be joined by the half-open frame range.
                println!(
                    "NX316_RGB_EXTREME mode={mode:02} brightness={brightness} speed={speed} reverse={reverse} frames={first}..{end}"
                );
            }
            d.set_behavior(nominal);
        }
        finish(&dir.join(format!("mode-{mode:02}")), mode);
    }
    if compact_cycle {
        println!("NX316_RGB_MATRIX animated_both=13 off_static=2 extremes=45 phase=PASS");
    }
    if full_cycle || compact_cycle {
        println!(
            "NX315_FULL_RGB_CYCLE animated=13 settled_turns_at_least=1 phase=PASS desktop=NOT_CAPTURED providers=OFF"
        );
    }
    println!(
        "NX314_PREMIUM_PHASE modes=15 raw_flows=15 phase=PASS desktop=NOT_CAPTURED providers=OFF"
    );
    let pages = dir.join("pages");
    std::fs::create_dir(&pages).unwrap();
    for (name, page, source) in [
        ("music", Page::Music, 0),
        ("pc", Page::Pc, 1),
        ("tools", Page::Tools, 1),
        ("widgets", Page::Widgets, 1),
        ("aurora", Page::Aurora, 1),
        ("volume", Page::Volume, 1),
        ("power", Page::Power, 1),
        ("privacy-demo", Page::PrivacyFixture, 2),
    ] {
        d.media_enabled.set(page == Page::Music);
        *d.media_view.borrow_mut() = if page == Page::Music {
            Snapshot {
                generation: 1,
                track_revision: 1,
                title: "Тихий космос — синтетический длинный заголовок".into(),
                artist: "NEXORA QA".into(),
                source: "Тестовый плеер".into(),
                state: "Воспроизводится",
                actions: Action::Pause.bit(),
                ..Snapshot::default()
            }
        } else {
            Snapshot::default()
        };
        use crate::island_media_center::MediaLayout;
        // Keep the eight exact output folders. The Music stream contains three
        // individually tagged layout intervals in phase-calls.csv.
        let layouts: &[MediaLayout] = if page == Page::Music {
            &[
                MediaLayout::CoverOnly,
                MediaLayout::Split,
                MediaLayout::LyricsOnly,
            ]
        } else {
            &[MediaLayout::CoverOnly]
        };
        d.media_layout.set(layouts[0]);
        begin(page, 1, source);
        start();
        for (i, &layout) in layouts.iter().enumerate() {
            if i != 0 {
                d.media_layout.set(layout);
                begin(page, 1, source);
            }
            run(140, 35);
            d.pinned.set(true);
            d.target();
            run(85, 18);
            d.dismiss_expansion();
            run(45, 15);
            d.pinned.set(true);
            d.target();
            run(420, 23);
            run(250, 70);
            d.dismiss_expansion();
            run(440, 22);
        }
        finish(&pages.join(name), 1);
    }
    assert!(d.media_client.borrow().is_none());
    assert!(!d.has_clipboard_toast_payload());
    println!(
        "NX314_PREMIUM_PAGES pages=8 raw_flows=8 reversals=YES desktop=NOT_CAPTURED providers=OFF clipboard=EXCLUDED_PRIVATE_SURFACE"
    );
}

/// Exact composition grid plus the ordinary timed retarget/reversal path.
/// This explicit hosted fixture uses synthetic title/state and only our own
/// renderer buffers. Grid timestamps are capture timestamps, not real FPS.
#[test]
#[ignore = "explicit exact hosted V3.1.5 composition evidence"]
fn motion_composition_grid() {
    assert!(matches!(
        std::env::var("GITHUB_REF").as_deref(),
        Ok(
            "refs/heads/design/island-3-1-5-motion-composition-final-art"
                | "refs/heads/design/island-3-1-6-final-readiness"
                | "refs/heads/design/island-3-1-7-visual-perfection"
                | "refs/heads/design/island-3-1-8-visual-performance"
        )
    ));
    use crate::island_media_center::MediaLayout;
    for (k, v) in [
        ("GITHUB_ACTIONS", "true"),
        ("RUNNER_ENVIRONMENT", "github-hosted"),
        ("RUNNER_OS", "Windows"),
        ("GITHUB_REPOSITORY", "Forz1k/NEXORA"),
        ("GITHUB_EVENT_NAME", "push"),
        ("NEXORA_ISLAND_HOSTED_HWND", "1"),
    ] {
        assert_eq!(std::env::var(k).as_deref(), Ok(v));
    }
    let dense = matches!(
        std::env::var("GITHUB_REF").as_deref(),
        Ok("refs/heads/design/island-3-1-6-final-readiness"
            | "refs/heads/design/island-3-1-7-visual-perfection"
            | "refs/heads/design/island-3-1-8-visual-performance")
    );
    let all_routes = matches!(
        std::env::var("GITHUB_REF").as_deref(),
        Ok("refs/heads/design/island-3-1-7-visual-perfection"
            | "refs/heads/design/island-3-1-8-visual-performance")
    );
    let root = std::path::PathBuf::from(std::env::var_os("RUNNER_TEMP").unwrap())
        .join("nx315-composition");
    std::fs::create_dir(&root).expect("fresh owned output");
    let island = Island::open(false).expect("own HWND");
    let d = &island.data;
    let w = d.window.get();
    d.reference_clock.set(Some([2026, 12, 3, 30, 22, 48, 0, 0]));
    d.look.set(look::Look {
        click: true,
        ..Default::default()
    });
    d.system_reduced.set(false);
    d.set_living(behavior::Living {
        ambient: 0,
        cursor: 0,
        ..Default::default()
    });
    d.set_behavior(behavior::Behavior {
        border: 1,
        brightness: 78,
        glow: 66,
        ..Default::default()
    });
    let render = || {
        d.paint_layout(false);
        assert!(d.present(w, None));
        assert!(!d.flat.get() && !d.region_failed.get());
        let g = d.frame.get().unwrap();
        if g.morph {
            let mut r = Rect::default();
            assert_ne!(unsafe { GetClientRect(w, &mut r) }, 0);
            assert!(
                !d.can_paint_controls(w, r),
                "exact moving frame is interactive"
            );
        }
    };
    let timed = |ms: u64, step: u64| {
        assert!(d.qa_morph_progress.get().is_none());
        let start = Instant::now();
        while start.elapsed() < Duration::from_millis(ms) {
            render();
            std::thread::sleep(Duration::from_millis(step));
        }
    };
    let mut cases = vec![
        ("home", Page::Home, MediaLayout::CoverOnly, 1),
        ("music-cover", Page::Music, MediaLayout::CoverOnly, 0),
        ("music-split", Page::Music, MediaLayout::Split, 0),
        ("music-lyrics", Page::Music, MediaLayout::LyricsOnly, 0),
    ];
    if all_routes {
        for (name, page, source) in [
            ("pc-available", Page::Pc, 1),
            ("pc-unavailable", Page::Pc, 1),
            ("tools", Page::Tools, 1),
            ("widgets", Page::Widgets, 1),
            ("aurora", Page::Aurora, 1),
            ("timer", Page::Timer, 2),
            ("volume", Page::Volume, 1),
            ("power", Page::Power, 1),
        ] {
            cases.push((name, page, MediaLayout::CoverOnly, source));
        }
    }
    let pc_before = pc::acquisition_count();
    let mut total_fixed = 0usize;
    for (case, (name, page, layout, source)) in cases.into_iter().enumerate() {
        d.no_motion.set(true);
        d.dismiss_expansion();
        d.page.set(page);
        d.media_layout.set(layout);
        d.origin.set(source);
        d.magnet.set(Default::default());
        d.reference_privacy.set(1);
        d.media_enabled.set(page == Page::Music);
        *d.media_view.borrow_mut() = if page == Page::Music {
            Snapshot {
                generation: 1,
                track_revision: 1,
                title: "Тихий космос — синтетический длинный заголовок".into(),
                artist: "NEXORA QA".into(),
                source: "Тестовый плеер".into(),
                state: "Воспроизводится",
                actions: Action::Pause.bit(),
                ..Snapshot::default()
            }
        } else {
            Snapshot::default()
        };
        let pc_seed = || {
            if page != Page::Pc {
                return;
            }
            *d.load_history.borrow_mut() = Default::default();
            *d.pc_view.borrow_mut() = if name == "pc-available" {
                for (cpu, ram) in [
                    (110, 408),
                    (170, 416),
                    (150, 422),
                    (320, 436),
                    (290, 438),
                    (270, 437),
                ] {
                    d.load_history.borrow_mut().push(Some(cpu), Some(ram));
                }
                pc::View::Ready(pc::Reading::fixture(
                    crate::island_model::PcNumbers {
                        cpu: Some(2700),
                        memory: Some(nexora_telemetry::Memory {
                            physical_total_bytes: 32 * 1_073_741_824,
                            physical_available_bytes: 18 * 1_073_741_824,
                        }),
                        logical: Some(24),
                        uptime_ms: Some(9_000_000),
                    },
                    PowerView {
                        source: "Тестовый источник",
                        battery: "Нет данных",
                        percent: None,
                        summary: "Синтетические данные QA".into(),
                    },
                ))
            } else {
                pc::View::Unavailable
            };
        };
        pc_seed();
        if all_routes {
            d.focus.set(if page == Page::Timer {
                Focus::Paused(Duration::from_secs(300))
            } else {
                Focus::Idle
            });
            if page == Page::Volume {
                d.volume_read
                    .set(crate::island_model::volume::State::new(0.7, false));
            }
        }
        render();
        assert!(d.frame.get().unwrap().compact());
        d.no_motion.set(false);
        d.light_since.set(None);
        d.sync_border();
        TAPE.set(Some(Tape {
            start: Instant::now(),
            save: false,
            rows: vec![],
            buffers: vec![],
            hosted: true,
            selected: vec![],
            selected_bytes: 0,
            stream: Stream::default(),
        }));
        let mut grid = Vec::new();
        let phases: &[f32] = if all_routes && case < 4 {
            &[
                0., 0.10, 0.25, 0.40, 0.50, 0.60, 0.65, 0.70, 0.75, 0.80, 0.85, 0.90, 0.95, 0.98,
                1.,
            ]
        } else if all_routes {
            &[
                0., 0.10, 0.25, 0.40, 0.50, 0.60, 0.70, 0.75, 0.80, 0.85, 0.90, 0.95, 0.98, 1.,
            ]
        } else if dense {
            &[
                0., 0.1, 0.25, 0.5, 0.60, 0.65, 0.75, 0.80, 0.85, 0.90, 0.95, 0.98, 1.,
            ]
        } else {
            &[0., 0.1, 0.25, 0.5, 0.75, 0.9, 1.]
        };
        for (opening, direction) in [(true, "open"), (false, "close")] {
            for i in 0..phases.len() {
                let p = phases[if opening { i } else { phases.len() - 1 - i }];
                let endpoint = p == 0. || p == 1.;
                let to = if endpoint {
                    f64::from(p)
                } else if opening {
                    1.
                } else {
                    0.
                };
                let from = if endpoint { to } else { 1. - to };
                // Same layout/render path, exact progress chosen in-memory.
                // Neither the real clock nor OS/user settings are changed.
                d.curve.set(Transition {
                    start: Instant::now(),
                    from,
                    velocity: 0.,
                    to,
                });
                d.pinned.set((opening && p > 0.) || p == 1.);
                d.qa_morph_progress.set(Some(p));
                render();
                let g = d.frame.get().unwrap();
                assert_eq!(g.progress, p);
                assert_eq!(g.morph, !endpoint);
                TAPE.with_borrow(|slot| {
                    let t = slot.as_ref().unwrap();
                    let id = t.rows.len() - 1;
                    let row = t.rows.last().unwrap();
                    let us = row.split(',').next().unwrap();
                    assert_eq!(row.split(',').nth(3).unwrap().parse::<f32>().unwrap(), p);
                    grid.push(format!("{direction},{p},{id},{},{us}", g.progress));
                });
            }
        }
        d.qa_morph_progress.set(None);
        // The following actual page sequence uses only the normal monotonic
        // clock and the real target/dismiss path; the grid is not cadence data.
        d.no_motion.set(true);
        d.dismiss_expansion();
        pc_seed();
        render();
        d.no_motion.set(false);
        timed(140, 35);
        d.pinned.set(true);
        d.target();
        timed(85, 18);
        let before = d.frame.get().unwrap().progress;
        assert!(
            before > 0. && before < 1.,
            "timed open needs an intermediate frame"
        );
        d.dismiss_expansion();
        timed(45, 15);
        if d.frame.get().unwrap().progress >= before {
            timed(60, 15);
        }
        let reverse = d.frame.get().unwrap().progress;
        assert!(
            reverse > 0. && reverse < before,
            "timed reversal must precede compact landing"
        );
        d.pinned.set(true);
        d.target();
        timed(480, 23);
        assert_eq!(d.frame.get().unwrap().progress, 1.);
        timed(150, 50);
        d.dismiss_expansion();
        timed(460, 22);
        println!(
            "NX315_COMPOSITION_REVERSE scenario={name} initial={before:.6} reversed={reverse:.6} opened=1 closed=0"
        );
        assert!(d.frame.get().unwrap().compact() && !d.pinned.get());
        assert!(d.media_client.borrow().is_none() && !d.has_clipboard_toast_payload());
        assert_eq!(
            pc::acquisition_count(),
            pc_before,
            "synthetic-only PC matrix"
        );
        // A separate post-timed range, not part of either exact grid or natural reversal.
        // Log the exact owned presentation associated with each boundary and fixture.
        let mut risk = Vec::new();
        if all_routes {
            let record = |risk: &mut Vec<String>, name: &str| {
                render();
                let g = d.frame.get().unwrap();
                let id = TAPE.with_borrow(|slot| slot.as_ref().unwrap().rows.len() - 1);
                let actual_os = unsafe { GetDpiForWindow(w) };
                risk.push(format!(
                    "{name},{id},{},{},{},{actual_os},{}",
                    g.progress,
                    d.qa_width.get().unwrap_or(0),
                    d.look.get().scale,
                    d.dpi()
                ));
            };
            record(&mut risk, "natural-end-compact");
            let at = |p: f32| {
                d.pinned.set(true);
                d.curve.set(Transition {
                    start: Instant::now(),
                    from: 0.,
                    velocity: 0.,
                    to: 1.,
                });
                d.qa_morph_progress.set(Some(p));
                render();
            };
            match name {
                "pc-available" => {
                    at(0.75);
                    assert!(d.pc_permitted() && d.pc_job.borrow().is_none());
                    for (label, fresh, missing) in [
                        ("pc-fresh-during-open", true, false),
                        ("pc-stale-during-open", false, false),
                        ("pc-error-during-open", false, true),
                    ] {
                        pc_seed();
                        let sample = match d.pc_view.replace(pc::View::Reading) {
                            pc::View::Ready(v) => v,
                            _ => unreachable!(),
                        };
                        let payload = (!missing).then_some(sample);
                        d.pc_job
                            .replace(Some(pc::Job::fixture_completed(payload, !fresh)));
                        d.poll_pc();
                        assert!(d.pc_job.borrow().is_none());
                        assert_eq!(matches!(*d.pc_view.borrow(), pc::View::Ready(_)), fresh);
                        if !fresh {
                            assert!(matches!(*d.pc_view.borrow(), pc::View::Unavailable));
                        }
                        record(&mut risk, label);
                    }
                }
                "timer" => {
                    at(0.85);
                    for (label, state) in [
                        ("timer-idle", Focus::Idle),
                        (
                            "timer-running",
                            Focus::Running(Instant::now() + Duration::from_secs(301)),
                        ),
                        ("timer-paused", Focus::Paused(Duration::from_secs(300))),
                        ("timer-done", Focus::Done),
                    ] {
                        d.focus.set(state);
                        record(&mut risk, label);
                    }
                    d.focus.set(Focus::Idle);
                }
                "tools" | "widgets" | "aurora" | "home" => {
                    let old = d.look.get();
                    // Preserve the exact old A/B sequence as a distinct regression.
                    // It intentionally retargets the geometry during a fixed-phase
                    // morph, exposing the former stale-panel/offset artifact.
                    let observed_rebase = || {
                        let g = d.frame.get().unwrap();
                        let expected = liquid::FrameGeometry::new(
                            g.row, g.source, g.target, g.progress, g.morph,
                        );
                        assert_eq!(
                            g.panel, expected.panel,
                            "target width/scale changed but panel kept stale basis"
                        );
                    };
                    for (width, scale, p, label) in [
                        (340, 100, 0.75, "narrow-340-early"),
                        (408, 125, 0.90, "narrow-408-scaled"),
                        (640, 100, 0.98, "regular-640-late"),
                    ] {
                        let prev = d.frame.get().unwrap();
                        d.qa_width.set(Some(width));
                        d.look.set(look::Look { scale, ..old });
                        at(p);
                        let now = d.frame.get().unwrap();
                        if prev.morph
                            && (prev.target.r - prev.target.l, prev.target.b - prev.target.t)
                                != (now.target.r - now.target.l, now.target.b - now.target.t)
                        {
                            observed_rebase();
                        }
                        record(&mut risk, &format!("sequential-{label}"));
                    }
                    if name == "home" {
                        for scale in [100, 125, 150, 175, 200] {
                            let prev = d.frame.get().unwrap();
                            d.qa_width.set(Some(340));
                            d.look.set(look::Look { scale, ..old });
                            at(0.98);
                            let now = d.frame.get().unwrap();
                            if prev.morph
                                && (prev.target.r - prev.target.l, prev.target.b - prev.target.t)
                                    != (now.target.r - now.target.l, now.target.b - now.target.t)
                            {
                                observed_rebase();
                            }
                            record(&mut risk, &format!("sequential-render-scale-{scale}"));
                        }
                    }
                    // Isolated controls: finish the preceding curve and clear the moving
                    // preparation via the normal compact path before changing geometry.
                    // This is NOT a substitute for the live resize test below.
                    let fresh = |width: u32, scale: u32| {
                        d.qa_morph_progress.set(None);
                        d.no_motion.set(true);
                        d.dismiss_expansion();
                        d.qa_width.set(Some(width as i32));
                        d.look.set(look::Look { scale, ..old });
                        d.paint_layout(true);
                        render();
                        assert!(d.frame.get().unwrap().compact());
                        d.no_motion.set(false);
                    };
                    for (width, scale, p, label) in [
                        (340, 100, 0.75, "narrow-340-early"),
                        (408, 125, 0.90, "narrow-408-scaled"),
                        (640, 100, 0.98, "regular-640-late"),
                    ] {
                        fresh(width, scale);
                        at(p);
                        record(&mut risk, label);
                    }
                    if name == "home" {
                        for scale in [100, 125, 150, 175, 200] {
                            // Controlled render DPI only: never write a user preference or
                            // change OS DPI. Each case starts from the same compact route.
                            fresh(340, scale);
                            at(0.98);
                            record(&mut risk, &format!("controlled-render-scale-{scale}"));
                        }
                        // Genuine monotonic in-flight reflow. The QA width is a bounded
                        // constraint, not an OS display mode change. Do not clear the old
                        // frame or use qa_morph_progress across this resize; use the actual
                        // existing paint_layout(true) path while the transition is active.
                        fresh(640, 100);
                        assert!(d.qa_morph_progress.get().is_none());
                        d.pinned.set(true);
                        d.target();
                        timed(72, 16);
                        let before = d.frame.get().unwrap();
                        assert!(before.morph && before.progress > 0. && before.progress < 1.);
                        record(&mut risk, "resize-live-before-640");
                        let current = d.frame.get().unwrap();
                        assert!(current.morph, "resize must be issued in flight");
                        d.qa_width.set(Some(340));
                        d.paint_layout(true);
                        observed_rebase();
                        record(&mut risk, "resize-live-after-340");
                        timed(480, 23);
                        let settled = d.frame.get().unwrap();
                        assert_eq!(settled.progress, 1.);
                        assert!(!settled.morph);
                        assert_eq!(settled.panel.r - settled.panel.l, 340);
                        record(&mut risk, "resize-live-settled-340");
                        d.dismiss_expansion();
                        timed(460, 22);
                        assert!(d.frame.get().unwrap().compact());
                        record(&mut risk, "resize-live-compact-340");
                        // Converse width constraint change while closing, again preserving
                        // the real monotonic curve and the preceding rendered frame.
                        d.pinned.set(true);
                        d.target();
                        timed(480, 23);
                        assert_eq!(d.frame.get().unwrap().progress, 1.);
                        d.dismiss_expansion();
                        timed(72, 16);
                        let before = d.frame.get().unwrap();
                        assert!(before.morph && before.progress > 0. && before.progress < 1.);
                        record(&mut risk, "resize-close-before-340");
                        assert!(
                            d.frame.get().unwrap().morph,
                            "close resize must be in flight"
                        );
                        d.qa_width.set(Some(640));
                        d.paint_layout(true);
                        observed_rebase();
                        record(&mut risk, "resize-close-after-640");
                        timed(460, 22);
                        assert!(d.frame.get().unwrap().compact());
                        record(&mut risk, "resize-close-compact-640");
                    }
                    fresh(640, 100);
                    d.look.set(old);
                    d.qa_width.set(None);
                }
                _ => {}
            }
            d.qa_morph_progress.set(None);
            d.no_motion.set(true);
            d.dismiss_expansion();
            d.no_motion.set(false);
            assert!(
                d.pc_job.borrow().is_none()
                    && d.media_client.borrow().is_none()
                    && !d.has_clipboard_toast_payload()
            );
            assert_eq!(pc::acquisition_count(), pc_before);
        }
        total_fixed += grid.len();
        let tape = TAPE.take().unwrap();
        assert_eq!(grid.len(), phases.len() * 2);
        assert_eq!(tape.rows.len(), tape.stream.count as usize);
        let last: usize = grid
            .last()
            .unwrap()
            .split(',')
            .nth(2)
            .unwrap()
            .parse()
            .unwrap();
        assert!(last + 10 < tape.rows.len(), "timed trace missing");
        let path = root.join(name);
        std::fs::create_dir(&path).unwrap();
        let mut out = std::fs::File::create(path.join("frames.csv")).unwrap();
        writeln!(
            out,
            "us,width,height,progress,left,top,right,bottom,source,page,border"
        )
        .unwrap();
        for row in &tape.rows {
            writeln!(out, "{row}").unwrap();
        }
        if all_routes {
            let mut out = std::fs::File::create(path.join("risk.csv")).unwrap();
            writeln!(out,"case,frame_id,progress,fixture_width_dip,fixture_scale_percent,os_dpi,effective_dpi").unwrap();
            for row in &risk {
                writeln!(out, "{row}").unwrap();
            }
        }
        tape.stream.write(&path);
        let mut out = std::fs::File::create(path.join("grid.csv")).unwrap();
        writeln!(out, "direction,target,frame_id,progress,us").unwrap();
        for row in &grid {
            writeln!(out, "{row}").unwrap();
        }
        println!(
            "NX315_COMPOSITION scenario={name} grid={} frames={} timed_start={}",
            grid.len(),
            tape.rows.len(),
            last + 1
        );
    }
    if all_routes {
        assert_eq!(total_fixed, 344);
        println!(
            "NX317_COMPOSITION_GRID scenarios=12 grid=344 raw_flows=12 reversals=YES providers=OFF desktop=NOT_CAPTURED"
        );
    } else {
        println!(
            "{}_COMPOSITION_GRID scenarios=4 grid={} raw_flows=4 reversals=YES providers=OFF desktop=NOT_CAPTURED",
            if dense { "NX316" } else { "NX315" },
            if dense { 104 } else { 56 }
        );
    }
}

// V318 fixed-phase/pure synthetic owned window reference, not a runtime entry.
#[path = "handoff_318_qa.rs"]
mod handoff318;
pub(super) fn handoff_hc_override() -> Option<bool> {
    handoff318::high_contrast_override()
}
