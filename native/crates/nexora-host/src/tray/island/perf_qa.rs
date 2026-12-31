//! Hosted-only timing and process counters for an isolated, owned Island.
//! Never records pixels or dispatches input to another window.
use super::{Island, Msg, Page, Raw, Target, behavior, look};
use std::cell::RefCell;
use std::fs::{self, OpenOptions};
use std::io::{self, BufWriter, Write};
use std::path::{Path, PathBuf};
use std::process::Command;
use std::time::{Duration, Instant};

const BASE: &str = "25b894618c91e0d7d1cf550fcb721790522fc011";
const BASE_TREE: &str = "320d91601e37085cab78522dc6be6b7921946133";
const BRANCH: &str = "refs/heads/design/island-3-1-5-motion-composition-final-art";
const FRAME_CAP: usize = 12_000;
const RUN_CAP: Duration = Duration::from_secs(180);
const SAMPLE_EVERY: Duration = Duration::from_millis(500);

#[repr(C)]
#[derive(Default)]
struct Memory {
    bytes: u32,
    page_faults: u32,
    peak_working_set: usize,
    working_set: usize,
    peak_paged_pool: usize,
    paged_pool: usize,
    peak_nonpaged_pool: usize,
    nonpaged_pool: usize,
    pagefile: usize,
    peak_pagefile: usize,
    private_usage: usize,
}

#[link(name = "kernel32")]
unsafe extern "system" {
    fn GetCurrentProcess() -> Raw;
    fn GetCurrentProcessId() -> u32;
    fn GetProcessTimes(
        h: Raw,
        created: *mut [u32; 2],
        exit: *mut [u32; 2],
        kernel: *mut [u32; 2],
        user: *mut [u32; 2],
    ) -> i32;
    fn GetProcessHandleCount(h: Raw, count: *mut u32) -> i32;
    fn K32GetProcessMemoryInfo(h: Raw, counters: *mut Memory, bytes: u32) -> i32;
    fn SetLastError(code: u32);
    fn GetLastError() -> u32;
}

#[link(name = "user32")]
unsafe extern "system" {
    fn GetGuiResources(h: Raw, flag: u32) -> u32;
    fn GetWindowThreadProcessId(w: Raw, pid: *mut u32) -> u32;
    fn PeekMessageW(msg: *mut Msg, w: Raw, min: u32, max: u32, flags: u32) -> i32;
    fn MsgWaitForMultipleObjectsEx(
        n: u32,
        handles: *const Raw,
        ms: u32,
        mask: u32,
        flags: u32,
    ) -> u32;
    fn SendMessageW(w: Raw, msg: u32, a: usize, b: isize) -> isize;
}

struct Resources {
    // FILETIME ticks (100 ns), separately for actual process kernel and user time.
    kernel: u64,
    user: u64,
    ws: usize,
    private: usize,
    handles: u32,
    user_objects: u32,
    gdi_objects: u32,
}

impl Resources {
    fn read() -> Self {
        let h = unsafe { GetCurrentProcess() };
        let (mut creation, mut exit, mut kernel, mut user) = ([0; 2], [0; 2], [0; 2], [0; 2]);
        let mut handles = 0;
        let bytes = std::mem::size_of::<Memory>() as u32;
        let mut memory = Memory {
            bytes,
            ..Default::default()
        };
        assert_ne!(
            unsafe { GetProcessTimes(h, &mut creation, &mut exit, &mut kernel, &mut user) },
            0,
            "process CPU clock: {}",
            io::Error::last_os_error()
        );
        assert_ne!(
            unsafe { K32GetProcessMemoryInfo(h, &mut memory, bytes) },
            0,
            "process memory: {}",
            io::Error::last_os_error()
        );
        assert_ne!(
            unsafe { GetProcessHandleCount(h, &mut handles) },
            0,
            "process handles: {}",
            io::Error::last_os_error()
        );
        let gui = |flag| {
            unsafe { SetLastError(0) };
            let n = unsafe { GetGuiResources(h, flag) };
            if n == 0 {
                assert_eq!(unsafe { GetLastError() }, 0, "process GUI object count");
            }
            n
        };
        let ticks = |words: [u32; 2]| u64::from(words[0]) | (u64::from(words[1]) << 32);
        Self {
            kernel: ticks(kernel),
            user: ticks(user),
            ws: memory.working_set,
            private: memory.private_usage,
            handles,
            user_objects: gui(1),
            gdi_objects: gui(0),
        }
    }
}

struct Frame {
    phase: &'static str,
    at: u128,
    progress: Option<f32>,
    cached: bool,
}
struct Trace {
    owner: Raw,
    start: Instant,
    phase: &'static str,
    frames: Vec<Frame>,
    overflow: bool,
    moving: usize,
}
thread_local! { static TRACE: RefCell<Option<Trace>> = const { RefCell::new(None) }; }

// Called immediately after a successful UpdateLayeredWindow, after the fixture verifies
// the HWND's PID. Inactive for normal tests. This never receives frame memory.
pub(super) fn presented(w: Raw, progress: Option<f32>, cached: bool) -> bool {
    TRACE.with_borrow_mut(|slot| {
        let Some(t) = slot.as_mut().filter(|t| t.owner == w) else {
            return false;
        };
        if !t.phase.is_empty() {
            if t.frames.len() == FRAME_CAP {
                t.overflow = true;
            } else {
                t.moving += usize::from(progress.is_some_and(|p| p > 0. && p < 1.));
                t.frames.push(Frame {
                    phase: t.phase,
                    at: t.start.elapsed().as_micros(),
                    progress,
                    cached,
                });
            }
        }
        true
    })
}

fn moving_presents() -> usize {
    TRACE.with_borrow(|slot| slot.as_ref().unwrap().moving)
}

struct Meter {
    start: Instant,
    phase: &'static str,
    next: Instant,
    bounded_intervals: bool,
    rows: Vec<(&'static str, &'static str, u128, Resources)>,
}
impl Meter {
    fn sample(&mut self, marker: &'static str) {
        let now = Instant::now();
        self.rows.push((
            self.phase,
            marker,
            now.duration_since(self.start).as_micros(),
            Resources::read(),
        ));
        self.next = now + SAMPLE_EVERY;
    }

    fn begin(&mut self, phase: &'static str) {
        assert!(self.start.elapsed() < RUN_CAP, "bounded workload");
        self.phase = phase;
        TRACE.with_borrow_mut(|slot| {
            if let Some(t) = slot {
                t.phase = phase;
            }
        });
        self.sample("begin");
    }

    fn end(&mut self) {
        self.sample("end");
        if self.bounded_intervals {
            self.phase = "";
        }
        TRACE.with_borrow_mut(|slot| {
            if let Some(t) = slot {
                t.phase = "";
            }
        });
    }

    fn periodic(&mut self, now: Instant) {
        if now >= self.next {
            // V317 measures explicit intervals only. There may be an unmeasured
            // warmup/retarget between them; stay on the same bounded timer cadence
            // but never stamp a post-end sample as the previous measured phase.
            if self.bounded_intervals && self.phase.is_empty() {
                self.next = now + SAMPLE_EVERY;
            } else {
                self.sample("periodic");
            }
        }
    }

    fn pump(&mut self, w: Raw, until: Instant, mut settled: impl FnMut() -> bool) {
        loop {
            // Same owned timer/paint-only queue as the existing motion fixture. No
            // cursor move, no forced WM_TIMER, UpdateWindow, DWM flush or capture.
            for id in [0x113, 0xf] {
                let mut msg: Msg = unsafe { std::mem::zeroed() };
                if unsafe { PeekMessageW(&mut msg, w, id, id, 1) } != 0 {
                    assert_eq!(msg.window, w);
                    unsafe { super::DispatchMessageW(&msg) };
                }
            }
            let now = Instant::now();
            assert!(now.duration_since(self.start) < RUN_CAP, "bounded workload");
            self.periodic(now);
            if now >= until || settled() {
                break;
            }
            let wake = until.min(self.next).saturating_duration_since(now);
            let ms = wake.as_millis().clamp(1, 30) as u32;
            assert_ne!(
                unsafe { MsgWaitForMultipleObjectsEx(0, std::ptr::null(), ms, 0x30, 4) },
                u32::MAX
            );
        }
    }
    fn dwell(&mut self, w: Raw, ms: u64) {
        self.pump(w, Instant::now() + Duration::from_millis(ms), || false);
    }
}

// Numeric sampling only; no HWND, real provider, sleep, or fixture environment needed.
#[test]
fn v317_meter_never_records_a_post_end_periodic_as_the_previous_phase() {
    let now = Instant::now();
    let mut meter = Meter { start: now, phase: "", next: now, bounded_intervals: true, rows: vec![] };
    meter.begin("first");
    meter.periodic(meter.next);
    meter.end();
    let due = meter.next;
    meter.periodic(due);
    assert_eq!(meter.next, due + SAMPLE_EVERY);
    assert_eq!(meter.rows.len(), 3);
    meter.begin("second");
    meter.end();
    assert_eq!(meter.rows.iter().map(|(phase, tag, _, _)| (*phase,*tag)).collect::<Vec<_>>(),
        [("first","begin"),("first","periodic"),("first","end"),("second","begin"),("second","end")]);
}

fn git(root: &Path, args: &[&str]) -> String {
    let out = Command::new("git")
        .current_dir(root)
        .args(args)
        .output()
        .expect("Git provenance");
    assert!(out.status.success(), "Git provenance: {args:?}");
    String::from_utf8(out.stdout).unwrap().trim_end().to_owned()
}

#[path = "perf_316_scope.rs"]
mod scope316;
#[path = "perf_317_scope.rs"]
mod scope317;
#[path = "perf_318_scope.rs"]
mod scope318;
fn verified_output() -> PathBuf {
    if scope318::active(){return scope318::output();}
    if scope317::active(){return scope317::output();}
    if std::env::var("GITHUB_REF").as_deref()==Ok(scope316::BRANCH) {
        return scope316::output();
    }
    for (key, expected) in [
        ("GITHUB_ACTIONS", "true"),
        ("GITHUB_EVENT_NAME", "push"),
        ("GITHUB_REPOSITORY", "Forz1k/NEXORA"),
        ("GITHUB_REF", BRANCH),
        ("RUNNER_ENVIRONMENT", "github-hosted"),
        ("RUNNER_OS", "Windows"),
        ("RUNNER_ARCH", "X64"),
        ("NEXORA_ISLAND_HOSTED_HWND", "1"),
    ] {
        assert_eq!(std::env::var(key).as_deref(), Ok(expected), "{key}");
    }
    let variant = std::env::var("NEXORA_ISLAND_PERF_VARIANT").unwrap();
    let temp = PathBuf::from(std::env::var_os("RUNNER_TEMP").unwrap());
    let root = Path::new(env!("CARGO_MANIFEST_DIR"))
        .parent()
        .unwrap()
        .parent()
        .unwrap();
    let head = git(root, &["rev-parse", "HEAD"]);
    let tree = git(root, &["rev-parse", "HEAD^{tree}"]);
    let sha = std::env::var("GITHUB_SHA").unwrap();
    assert!(sha.len() == 40 && sha.bytes().all(|c| c.is_ascii_hexdigit()));
    let status = git(root, &["status", "--porcelain=v1", "--untracked-files=all"]);
    match variant.as_str() {
        "candidate" => {
            assert_eq!(head, sha);
            assert_eq!(
                root.canonicalize().unwrap(),
                PathBuf::from(std::env::var_os("GITHUB_WORKSPACE").unwrap())
                    .canonicalize()
                    .unwrap()
            );
            assert!(status.is_empty(), "candidate checkout must be clean");
            git(root, &["merge-base", "--is-ancestor", BASE, "HEAD"]);
        }
        "baseline" => {
            assert_eq!(head, BASE);
            assert_eq!(tree, BASE_TREE);
            assert_eq!(
                root.canonicalize().unwrap(),
                temp.join("nx315-perf-baseline").canonicalize().unwrap()
            );
            let expected = ["layer.rs", "mod.rs", "perf_qa.rs"]
                .map(|name| format!("M  native/crates/nexora-host/src/tray/island/{name}"));
            let actual: Vec<_> = status.lines().collect();
            assert_eq!(
                actual.len(),
                3,
                "only the staged QA-only overlay is allowed"
            );
            assert_eq!(actual[0], expected[0]);
            assert_eq!(actual[1], expected[1]);
            assert_eq!(actual[2], expected[2].replacen("M  ", "A  ", 1));
        }
        _ => panic!("explicit baseline/candidate variant required"),
    }
    let profile = PathBuf::from(std::env::var_os("LOCALAPPDATA").unwrap());
    assert_eq!(profile, temp.join(format!("nx315-perf-{variant}-profile")));
    assert!(profile.is_dir() && fs::read_dir(&profile).unwrap().next().is_none());
    let out = temp.join("nx315-perf-data").join(&variant);
    fs::create_dir(&out).expect("fresh bounded perf output");
    println!("NX315_PERF_SOURCE variant={variant} commit={head} tree={tree} run_sha={sha}");
    out
}

fn tap(w: Raw, point: isize) {
    unsafe {
        SendMessageW(w, 0x201, 1, point);
        SendMessageW(w, 0x202, 0, point);
    }
}

#[test]
#[ignore = "explicit exact hosted Windows owned HWND performance A/B only"]
fn hosted_owned_performance() {
    let out = verified_output();
    let start = Instant::now();
    let mut meter = Meter {
        start,
        phase: "",
        next: start,
        bounded_intervals: scope317::active()||scope318::active(),
        rows: Vec::with_capacity(512),
    };
    meter.begin("startup");
    let island = Island::open(false).expect("exclusive own HWND");
    let d = &island.data;
    let w = d.window.get();
    let mut pid = 0;
    assert_ne!(unsafe { GetWindowThreadProcessId(w, &mut pid) }, 0);
    assert_eq!(pid, unsafe { GetCurrentProcessId() });

    let no_ambient = behavior::Living {
        ambient: 0,
        cursor: 0,
        ..Default::default()
    };
    let off = behavior::Behavior {
        magnet: 0,
        ..Default::default()
    };
    d.reference_clock.set(Some([2026, 12, 3, 30, 22, 48, 0, 0]));
    d.system_reduced.set(false); // fixture only; never changes OS settings
    d.set_living(no_ambient);
    d.set_look(look::Look {
        click: true,
        ..Default::default()
    });
    d.set_behavior(off);
    unsafe { super::KillTimer(w, super::CLOCK_TICK) };
    assert!(
        !super::high_contrast(),
        "runner cannot present the motion fixture"
    );
    let safe = || {
        assert!(d.focus_pointer_available(w) && !d.flat.get() && !d.region_failed.get());
        assert!(!d.private_pixel_surface() && d.media_client.borrow().is_none());
        assert!(!d.home_system_timer.get() && !d.privacy.enabled());
    };
    let wait_endpoint = |meter: &mut Meter, expanded: bool| {
        let reached = || {
            !d.loose.get()
                && d.frame
                    .get()
                    .is_some_and(|f| !f.morph && f.compact() != expanded)
                && (!expanded
                    || d.drawn
                        .get()
                        .is_some_and(|(page, _, _)| page == d.page.get()))
        };
        meter.pump(w, Instant::now() + Duration::from_millis(650), reached);
        assert!(
            reached(),
            "presented endpoint not reached: expanded={expanded}"
        );
        safe();
    };
    let pc_starts = super::pc::acquisition_count();
    // Warm the actual window and fonts before timing any measured phases.
    island.toggle_pin();
    wait_endpoint(&mut meter, true);
    let expanded = d.size.get();
    island.toggle_pin();
    wait_endpoint(&mut meter, false);
    let compact = d.size.get();
    meter.end();
    println!(
        "NX315_PERF_GEOMETRY dpi={} compact={}x{} expanded={}x{}",
        d.dpi(),
        compact.0,
        compact.1,
        expanded.0,
        expanded.1
    );

    TRACE.with_borrow_mut(|slot| {
        *slot = Some(Trace {
            owner: w,
            start,
            phase: "",
            frames: Vec::with_capacity(FRAME_CAP),
            overflow: false,
            moving: 0,
        });
    });

    meter.begin("open_close_off");
    for _ in 0..100 {
        for expanded in [true, false] {
            let before = moving_presents();
            island.toggle_pin();
            wait_endpoint(&mut meter, expanded);
            assert!(
                moving_presents() > before,
                "no layered presents during morph"
            );
        }
    }
    meter.end();

    island.toggle_pin();
    wait_endpoint(&mut meter, true);
    *d.media_view.borrow_mut() = super::Snapshot {
        generation: 1,
        track_revision: 1,
        title: "Тихий космос — синтетический длинный заголовок".into(),
        artist: "NEXORA QA".into(),
        source: "Тестовый плеер".into(),
        state: "На паузе",
        ..Default::default()
    };
    d.media_enabled.set(true);
    d.media_layout
        .set(crate::island_media_center::MediaLayout::Split);
    meter.begin("tabs_off");
    for page in [
        Page::Music,
        Page::Tools,
        Page::Widgets,
        Page::Aurora,
        Page::Home,
    ]
    .into_iter()
    .cycle()
    .take(50)
    {
        let at = Instant::now();
        tap(w, d.test_point(Target::Tab(page)));
        assert_eq!(d.page.get(), page);
        meter.pump(w, at + Duration::from_millis(100), || false);
        wait_endpoint(&mut meter, true);
    }
    meter.dwell(w, 210);
    meter.end();
    d.media_enabled.set(false);
    *d.media_view.borrow_mut() = super::Snapshot::default();
    island.toggle_pin();
    wait_endpoint(&mut meter, false);

    meter.begin("reversal_off");
    for _ in 0..6 {
        island.toggle_pin();
        meter.dwell(w, 72);
        assert!(
            d.frame
                .get()
                .is_some_and(|f| f.morph && f.progress > 0. && f.progress < 1.)
        );
        island.toggle_pin();
        assert!(d.curve.get().from > 0. && d.curve.get().from < 1.);
        meter.dwell(w, 56);
        island.toggle_pin();
        assert!(d.curve.get().from > 0. && d.curve.get().from < 1.);
        wait_endpoint(&mut meter, true);
        island.toggle_pin();
        wait_endpoint(&mut meter, false);
    }
    meter.end();

    island.toggle_pin();
    wait_endpoint(&mut meter, true);
    assert!(!d.border_timer.get());
    meter.begin("expanded_idle_off");
    meter.dwell(w, 3000);
    meter.end();

    d.set_behavior(behavior::Behavior { border: 13, ..off });
    meter.dwell(w, 150);
    assert!(!d.border_timer.get());
    meter.begin("expanded_static");
    meter.dwell(w, 3000);
    meter.end();

    d.set_behavior(behavior::Behavior { border: 8, ..off });
    meter.dwell(w, 350);
    assert!(d.border_timer.get());
    meter.begin("expanded_rgb");
    let flow_begin = d.flow_clock.get().diagnostic().1;
    meter.dwell(w, 5500);
    assert_ne!(d.flow_clock.get().diagnostic().1, flow_begin);
    meter.end();

    d.set_behavior(off);
    island.toggle_pin();
    wait_endpoint(&mut meter, false);
    meter.begin("compact_recovery_off");
    meter.dwell(w, 2500);
    meter.end();
    safe();
    assert_eq!(super::pc::acquisition_count(), pc_starts);
    assert!(!d.has_clipboard_toast_payload());

    if scope317::active()||scope318::active() {
        // Original 100/50/12, RGB08 and all idle phases above are unchanged.
        // Add deterministic public-route transitions without calling explicit_pc_open,
        // starting a tools refresh or changing a system value. Same source on both arms.
        for (phase,page) in [("route_pc_ready",Page::Pc),("route_pc_unavailable",Page::Pc),
            ("route_tools",Page::Tools),("route_widgets",Page::Widgets),("route_aurora",Page::Aurora)]{
            d.page.set(page);d.origin.set(1);
            meter.begin(phase);
            for _ in 0..5{
                if page==Page::Pc {
                    *d.pc_view.borrow_mut()=if phase=="route_pc_ready"{
                        super::pc::View::Ready(super::pc::Reading::fixture(crate::island_model::PcNumbers{
                            cpu:Some(2700),memory:Some(nexora_telemetry::Memory{physical_total_bytes:32*1_073_741_824,
                            physical_available_bytes:18*1_073_741_824}),logical:Some(24),uptime_ms:Some(9_000_000)},
                            super::PowerView{source:"Тестовый источник",battery:"Нет данных",percent:None,summary:"Синтетические данные QA".into()}))
                    }else{super::pc::View::Unavailable};
                }
                let n=moving_presents(); d.pinned.set(true);d.target();wait_endpoint(&mut meter,true);
                d.dismiss_expansion();wait_endpoint(&mut meter,false);assert!(moving_presents()>n);
                assert!(d.pc_job.borrow().is_none());assert_eq!(super::pc::acquisition_count(),pc_starts);
            }
            meter.end();
        }
        d.page.set(Page::Home);d.pinned.set(true);d.target();wait_endpoint(&mut meter,true);
        d.set_behavior(behavior::Behavior{border:9,..off});meter.dwell(w,350);assert!(d.border_timer.get());
        meter.begin("expanded_rgb09");let before=d.flow_clock.get().diagnostic().1;meter.dwell(w,5500);
        assert_ne!(before,d.flow_clock.get().diagnostic().1);meter.end();d.set_behavior(off);
        d.dismiss_expansion();wait_endpoint(&mut meter,false);safe();
        println!("NX317_ADDITIONAL_WORK routes=5 cycles_each=5 rgb08_ms=5500 rgb09_ms=5500 capture=OFF providers=OFF");
    }

    let trace = TRACE.with_borrow_mut(|slot| slot.take().unwrap());
    meter.begin("teardown");
    drop(island);
    assert_eq!(unsafe { super::IsWindow(w) }, 0);
    meter.end();
    assert!(start.elapsed() < RUN_CAP && !trace.overflow);
    assert!(
        trace
            .frames
            .iter()
            .filter(|f| f.phase == "expanded_rgb")
            .count()
            > 30
    );
    let writer = |name| {
        BufWriter::new(
            OpenOptions::new()
                .write(true)
                .create_new(true)
                .open(out.join(name))
                .unwrap(),
        )
    };
    let mut file = writer("presents.csv");
    writeln!(file, "phase,at_us,progress,cache").unwrap();
    for f in &trace.frames {
        let progress = f.progress.map_or_else(String::new, |p| format!("{p:.6}"));
        writeln!(
            file,
            "{},{},{},{}",
            f.phase,
            f.at,
            progress,
            u8::from(f.cached)
        )
        .unwrap();
    }
    file.flush().unwrap();
    let mut file = writer("resources.csv");
    writeln!(file, "phase,sample,at_us,kernel_100ns,user_100ns,working_set_bytes,private_bytes,handles,user_objects,gdi_objects").unwrap();
    for (phase, marker, at, r) in meter.rows {
        writeln!(
            file,
            "{phase},{marker},{at},{},{},{},{},{},{},{}",
            r.kernel, r.user, r.ws, r.private, r.handles, r.user_objects, r.gdi_objects
        )
        .unwrap();
    }
    file.flush().unwrap();
    println!(
        "NX315_PERF_PASS cycles=100 tabs=50 reversals=12 presents={} desktop=NOT_CAPTURED providers=OFF capture=OFF",
        trace.frames.len()
    );
}

// V318 one-hotspot experiment. The same test-only source is overlaid on exact
// G; none of the meter/fixtures here are compiled into a normal release.
mod aurora318 {
    use super::*;
    const G:&str="d7c7b4d074635a962f19dc2be9710a4f44f0ee8d";
    const GT:&str="07407dab4ea7e2c2f0ad1101dc2801248b37f2f5";
    const CYCLES:usize=20;
    fn output()->PathBuf{
        for (k,v) in [("GITHUB_ACTIONS","true"),("GITHUB_EVENT_NAME","push"),("GITHUB_REPOSITORY","Forz1k/NEXORA"),
            ("GITHUB_REF",scope318::BRANCH),("RUNNER_ENVIRONMENT","github-hosted"),("RUNNER_OS","Windows"),("RUNNER_ARCH","X64"),
            ("NEXORA_ISLAND_HOSTED_HWND","1")]{
            assert_eq!(std::env::var(k).as_deref(),Ok(v),"{k}");
        }
        assert!(std::env::var_os("NEXORA_ISLAND_PROFILE_318").is_none(),"no profile instrumentation");
        let var=|k|std::env::var(k).unwrap();
        let root=Path::new(env!("CARGO_MANIFEST_DIR")).parent().unwrap().parent().unwrap();
        let work=PathBuf::from(var("GITHUB_WORKSPACE"));let tmp=PathBuf::from(var("RUNNER_TEMP"));
        let run=var("GITHUB_SHA");assert!(run.len()==40&&run.bytes().all(|c|c.is_ascii_hexdigit()));
        assert_eq!(git(&work,&["rev-parse","HEAD"]),run);
        git(&work,&["merge-base","--is-ancestor",G,"HEAD"]);
        assert_eq!(git(&work,&["rev-parse",&format!("{G}^{{tree}}")]),GT);
        let head=git(root,&["rev-parse","HEAD"]);let tree=git(root,&["rev-parse","HEAD^{tree}"]);
        let arm=var("NEXORA_ISLAND_PERF_VARIANT");let slot=var("NEXORA_ISLAND_PERF_SLOT");
        assert!(["aurora-ab1","aurora-ba1","aurora-ba2","aurora-ab2"].contains(&slot.as_str()));
        let status=git(root,&["status","--porcelain=v1","--untracked-files=all"]);
        if arm=="g"{
            assert_eq!(head,G);assert_eq!(tree,GT);
            assert_eq!(root.canonicalize().unwrap(),tmp.join("nx318-aurora-source-g").canonicalize().unwrap());
            let path="native/crates/nexora-host/src/tray/island/perf_qa.rs";
            assert_eq!(status,format!("M  {path}"));
            assert_eq!(git(root,&["rev-parse",&format!(":{path}")]),git(&work,&["rev-parse",&format!("HEAD:{path}")]));
        }else{
            assert_eq!(arm,"clip");assert_eq!(head,run);assert!(status.is_empty());
            assert_eq!(root.canonicalize().unwrap(),work.canonicalize().unwrap());
        }
        let profile=tmp.join(format!("nx318-aurora-local-{slot}-{arm}"));
        assert_eq!(PathBuf::from(var("LOCALAPPDATA")),profile);
        assert!(profile.is_dir()&&fs::read_dir(&profile).unwrap().next().is_none());
        let out=tmp.join("nx318-aurora-timing-data").join(format!("{slot}-{arm}"));
        fs::create_dir(&out).expect("fresh exact Aurora arm");
        println!("NX318_AURORA_SOURCE slot={slot} arm={arm} head={head} tree={tree} candidate={run}");
        out
    }
    #[test]
    #[ignore="explicit hosted uninstrumented V318 G vs clip narrow Aurora route cycles"]
    fn hosted_aurora_experiment(){
        let out=output();let start=Instant::now();
        let mut meter=Meter{start,phase:"",next:start,bounded_intervals:true,rows:Vec::with_capacity(128)};
        let island=Island::open(false).expect("exclusive owned HWND");let d=&island.data;
        let w=d.window.get();let mut pid=0;
        assert_ne!(unsafe{GetWindowThreadProcessId(w,&mut pid)},0);assert_eq!(pid,unsafe{GetCurrentProcessId()});
        let pc_starts=super::super::pc::acquisition_count();
        d.reference_clock.set(Some([2026,12,3,30,22,48,0,0]));
        d.system_reduced.set(false);
        // Precisely the original timing workload's setting: no broad ambient
        // motion; Aurora's real local halo and approved asset still render.
        d.set_living(behavior::Living{ambient:0,cursor:0,..Default::default()});
        d.set_look(look::Look{click:true,..Default::default()});
        d.set_behavior(behavior::Behavior{magnet:0,..Default::default()});
        unsafe{super::super::KillTimer(w,super::super::CLOCK_TICK)};
        assert!(!super::super::high_contrast());
        let safe=||{
            assert!(d.focus_pointer_available(w)&&!d.flat.get()&&!d.region_failed.get()&&d.page.get()==Page::Aurora);
            assert!(!d.private_pixel_surface()&&d.media_client.borrow().is_none()&&!d.home_system_timer.get()&&!d.privacy.enabled());
            assert!(d.pc_job.borrow().is_none()&&!d.has_clipboard_toast_payload());
            assert_eq!(super::super::pc::acquisition_count(),pc_starts);
        };
        let wait=|meter:&mut Meter,expanded:bool|{
            let reached=||!d.loose.get()&&d.frame.get().is_some_and(|f|!f.morph&&f.compact()!=expanded)
                &&(!expanded||d.drawn.get().is_some_and(|(page,_,_)|page==Page::Aurora));
            meter.pump(w,Instant::now()+Duration::from_millis(650),reached);
            assert!(reached(),"actual own endpoint");safe();
        };
        d.page.set(Page::Aurora);d.origin.set(1);
        d.pinned.set(true);d.target();wait(&mut meter,true);let expanded=d.size.get();
        d.dismiss_expansion();wait(&mut meter,false);let compact=d.size.get();
        println!("NX318_AURORA_GEOMETRY dpi={} compact={}x{} expanded={}x{}",d.dpi(),compact.0,compact.1,expanded.0,expanded.1);
        TRACE.with_borrow_mut(|slot|*slot=Some(Trace{owner:w,start,phase:"",frames:Vec::with_capacity(FRAME_CAP),overflow:false,moving:0}));
        let mut cycles=Vec::with_capacity(CYCLES);
        meter.begin("route_aurora");
        for cycle in 0..CYCLES{
            let before=moving_presents();let begin=start.elapsed().as_micros();
            d.page.set(Page::Aurora);d.origin.set(1);
            d.pinned.set(true);d.target();wait(&mut meter,true);
            let open=moving_presents()-before;assert!(open>0);let opened=start.elapsed().as_micros();
            d.dismiss_expansion();wait(&mut meter,false);
            let close=moving_presents()-before-open;assert!(close>0);
            cycles.push((cycle+1,begin,opened,start.elapsed().as_micros(),open,close));
        }
        meter.end();
        let trace=TRACE.with_borrow_mut(|slot|slot.take().unwrap());
        safe();drop(island);assert_eq!(unsafe{super::super::IsWindow(w)},0);
        assert!(!trace.overflow&&start.elapsed()<Duration::from_secs(60));
        let writer=|name|BufWriter::new(OpenOptions::new().write(true).create_new(true).open(out.join(name)).unwrap());
        let mut f=writer("presents.csv");writeln!(f,"phase,at_us,progress,cache").unwrap();
        for row in &trace.frames{
            let progress=row.progress.map_or_else(String::new,|p|format!("{p:.6}"));
            writeln!(f,"{},{},{},{}",row.phase,row.at,progress,u8::from(row.cached)).unwrap();
        }
        f.flush().unwrap();
        let mut f=writer("resources.csv");writeln!(f,"phase,sample,at_us,kernel_100ns,user_100ns,working_set_bytes,private_bytes,handles,user_objects,gdi_objects").unwrap();
        for (phase,marker,at,r) in meter.rows{writeln!(f,"{phase},{marker},{at},{},{},{},{},{},{},{}",r.kernel,r.user,r.ws,r.private,r.handles,r.user_objects,r.gdi_objects).unwrap();}
        f.flush().unwrap();
        let mut f=writer("cycles.csv");writeln!(f,"cycle,begin_us,opened_us,closed_us,opening_moving_presents,closing_moving_presents").unwrap();
        for (cycle,begin,opened,closed,open,close) in cycles{writeln!(f,"{cycle},{begin},{opened},{closed},{open},{close}").unwrap();}
        f.flush().unwrap();
        println!("NX318_AURORA_EXPERIMENT_PASS cycles={CYCLES} presents={} moving={} own_window_closed=YES desktop=NOT_CAPTURED providers=OFF capture=OFF",trace.frames.len(),trace.moving);
    }
}
