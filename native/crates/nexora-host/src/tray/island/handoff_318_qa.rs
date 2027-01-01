//! Exact hosted synthetic fixture; same test source on anchor F and candidate.
//! No external HWND, real providers, desktop pixels or OS preference writes.
use super::*;
use crate::island_media_center::MediaLayout;
use std::path::{Path, PathBuf};

thread_local! {
    static HCM:Cell<Option<bool>>=const{Cell::new(None)};
    static RESIZE_CALLBACK:Cell<Option<Raw>>=const{Cell::new(None)};
}
pub(super) fn high_contrast_override() -> Option<bool> {
    HCM.get()
}
/// Deterministic test callback after a successful owned presentation but before the
/// outer layered call returns. Reentrancy injection, NOT evidence of a real OS pump.
pub(super) fn after_present(d: &Data) {
    if RESIZE_CALLBACK.get() == Some(d.window.get()) {
        RESIZE_CALLBACK.set(None);
        assert!(d.reference_scene() && !d.private_pixel_surface() && d.page.get() == Page::Home);
        assert!(d.frame.get().is_some_and(|g| g.morph));
        d.qa_width.set(Some(340));
        d.invalidate_border_cache();
        d.paint_layout(true);
        assert!(
            d.frame
                .get()
                .is_some_and(|g| g.target.r - g.target.l == 340)
        );
    }
}
struct FixtureReset;
impl Drop for FixtureReset {
    fn drop(&mut self) {
        HCM.set(None);
        RESIZE_CALLBACK.set(None);
        ART_FRAME.set(None);
    }
}

const BRANCH: &str = "refs/heads/design/island-3-1-8-visual-performance";
const F: &str = "209b5d015b7a6e231658c9d0a91253891e5d94cf";
const FT: &str = "29840dc00f0619136f404a124f953dd90235c77c";
fn rev(dir: &Path, args: &[&str]) -> String {
    let out = std::process::Command::new("git")
        .current_dir(dir)
        .args(args)
        .output()
        .unwrap();
    assert!(out.status.success(), "exact owned fixture git provenance");
    String::from_utf8(out.stdout).unwrap().trim_end().to_owned()
}
fn scope() -> PathBuf {
    for (k, v) in [
        ("GITHUB_ACTIONS", "true"),
        ("GITHUB_EVENT_NAME", "push"),
        ("GITHUB_REPOSITORY", "Forz1k/NEXORA"),
        ("GITHUB_REF", BRANCH),
        ("RUNNER_ENVIRONMENT", "github-hosted"),
        ("RUNNER_OS", "Windows"),
        ("RUNNER_ARCH", "X64"),
        ("NEXORA_ISLAND_HOSTED_HWND", "1"),
    ] {
        assert_eq!(std::env::var(k).as_deref(), Ok(v), "{k}");
    }
    let root = Path::new(env!("CARGO_MANIFEST_DIR"))
        .parent()
        .unwrap()
        .parent()
        .unwrap();
    let run = std::env::var("GITHUB_SHA").unwrap();
    assert_eq!(run.len(), 40);
    assert!(run.bytes().all(|b| b.is_ascii_hexdigit()));
    let arm = std::env::var("NEXORA_V318_VISUAL_ARM").unwrap();
    let tmp = PathBuf::from(std::env::var_os("RUNNER_TEMP").unwrap());
    let ws = PathBuf::from(std::env::var_os("GITHUB_WORKSPACE").unwrap());
    assert_eq!(rev(&ws, &["rev-parse", "HEAD"]), run);
    let status = rev(root, &["status", "--porcelain=v1", "--untracked-files=all"]);
    let head = rev(root, &["rev-parse", "HEAD"]);
    let tree = rev(root, &["rev-parse", "HEAD^{tree}"]);
    if arm == "f" {
        assert_eq!(head, F);
        assert_eq!(tree, FT);
        assert_eq!(
            root.canonicalize().unwrap(),
            tmp.join("nx318-handoff-anchor").canonicalize().unwrap()
        );
        let prefix = "native/crates/nexora-host/src/tray/island/";
        let expected =
            format!("A  {prefix}handoff_318_qa.rs\nM  {prefix}liquid_qa.rs\nM  {prefix}mod.rs");
        assert_eq!(
            status, expected,
            "only exact test module/hooks allowed in anchor"
        );
        assert_eq!(
            rev(root, &["rev-parse", &format!(":{prefix}handoff_318_qa.rs")]),
            rev(
                &ws,
                &["rev-parse", &format!("HEAD:{prefix}handoff_318_qa.rs")]
            )
        );
    } else {
        assert_eq!(arm, "candidate");
        assert_eq!(head, run);
        assert!(status.is_empty());
        assert_eq!(root.canonicalize().unwrap(), ws.canonicalize().unwrap());
    }
    let profile = tmp.join(format!("nx318-handoff-profile-{arm}"));
    assert_eq!(
        profile,
        PathBuf::from(std::env::var_os("LOCALAPPDATA").unwrap())
    );
    assert!(
        std::fs::read_dir(profile).unwrap().next().is_none(),
        "fresh owned profile"
    );
    let out = tmp.join("nx318-handoff-raw").join(&arm);
    std::fs::create_dir(&out).expect("fresh exact arm output");
    println!(
        "NX318_HANDOFF_SOURCE arm={arm} head={head} tree={tree} candidate={run} providers=OFF desktop=NOT_CAPTURED"
    );
    out
}
#[derive(Clone, Copy)]
struct Case {
    name: &'static str,
    page: Page,
    layout: MediaLayout,
    source: usize,
    width: i32,
    scale: u32,
    theme: u8,
}
fn seed(d: &Data, c: Case) {
    d.qa_morph_progress.set(None);
    d.no_motion.set(true);
    d.dismiss_expansion();
    d.page.set(c.page);
    d.reference_privacy.set(1);
    d.origin.set(c.source);
    d.magnet.set(Default::default());
    d.qa_width.set((c.width != 0).then_some(c.width));
    d.qa_height.set(None);
    d.look.set(look::Look {
        theme: c.theme,
        scale: c.scale,
        click: true,
        ..Default::default()
    });
    d.system_reduced.set(false);
    d.focus.set(if c.page == Page::Timer {
        Focus::Paused(Duration::from_secs(300))
    } else {
        Focus::Idle
    });
    d.media_layout.set(c.layout);
    d.media_enabled.set(c.page == Page::Music);
    *d.media_view.borrow_mut() = if c.page == Page::Music {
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
    *d.pc_view.borrow_mut() = if c.name == "pc-available" {
        *d.load_history.borrow_mut() = Default::default();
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
    if c.page == Page::Volume {
        d.volume_read
            .set(crate::island_model::volume::State::new(0.7, false));
    }
    d.light_since.set(None);
    d.tab_motion.set(None);
    d.press_light.set(None);
    d.paint_layout(true);
    d.no_motion.set(false);
}
/// Freeze phase entirely through existing monotonic clock logic in this test
/// only. 125ms steps at 200% rate exactly produce binary 0.0625 increments.
/// The future anchor is never installed in a real user process or a timing arm.
fn fixed_flow(d: &Data, quarter: u8) {
    assert!(quarter < 4);
    let base = Instant::now() + Duration::from_secs(60);
    let mut clock = behavior::FlowClock::new(base);
    for step in 1..=4 * u64::from(quarter) {
        clock.advance(
            base + Duration::from_millis(step * 125),
            200,
            false,
            1.,
            true,
        );
    }
    assert_eq!(clock.diagnostic().1, f32::from(quarter) * 0.25);
    d.flow_clock.set(clock);
}
fn exact(d: &Data, p: f32, opening: bool) {
    let endpoint = p == 0. || p == 1.;
    let to = if endpoint {
        f64::from(p)
    } else if opening {
        1.
    } else {
        0.
    };
    let from = if endpoint { to } else { 1. - to };
    d.curve.set(Transition {
        start: Instant::now(),
        from,
        velocity: 0.,
        to,
    });
    d.pinned.set((opening && p > 0.) || p == 1.);
    d.qa_morph_progress.set(Some(p));
    d.paint_layout(true);
}
struct Record {
    stream: Stream,
    rows: Vec<String>,
    start: Instant,
}
impl Record {
    fn new() -> Self {
        Self {
            stream: Default::default(),
            rows: vec![],
            start: Instant::now(),
        }
    }
    fn capture(&mut self, d: &Data, label: &str, direction: &str, quarter: u8) {
        assert!(
            d.reference_scene() && !d.private_pixel_surface() && d.media_client.borrow().is_none()
        );
        assert!(
            !d.flat.get()
                && !d.region_failed.get()
                && !d.has_clipboard_toast_payload()
                && d.pc_job.borrow().is_none()
        );
        fixed_flow(d, quarter);
        let w = d.window.get();
        ART_FRAME.set(Some(None));
        // Real WM_PAINT stamps the painted geometry/input gate; don't set drawn
        // or invoke the actual settings/player action from the fixture.
        unsafe {
            InvalidateRect(w, null(), 0);
            UpdateWindow(w);
        }
        let frame = ART_FRAME
            .take()
            .flatten()
            .expect("successful owned native presentation");
        let g = d.frame.get().unwrap();
        let a = d.shape(g.panel, g.progress).area;
        let mut r = Rect::default();
        assert_ne!(unsafe { GetClientRect(w, &mut r) }, 0);
        assert_eq!((r.r, r.b), (frame.w, frame.h));
        let can = d.can_paint_controls(w, r);
        let stamp = d.drawn.get().is_some();
        let lw = d.logical(r.r);
        let h = d.original_y(d.logical(r.b));
        let mut targets = 0;
        let mut expanded = 0;
        for b in scene::buttons(d, lw).iter().filter(|b| b.fits(lw, h)) {
            let x = d.dip((b.area.l + b.area.r) / 2);
            let y = d.dip(d.fit_y((b.area.t + b.area.b) / 2));
            if x >= 0 && y >= 0 && x < r.r && y < r.b {
                targets += 1;
                if matches!(d.press_part(w, x, y), Some(PressPart::Expanded(_))) {
                    expanded += 1;
                }
            }
        }
        if g.morph || g.compact() {
            assert!(!can && !stamp && expanded == 0, "early semantic target");
        }
        if can {
            assert!(
                stamp && targets > 0,
                "settled real paint must publish only available controls"
            );
        }
        assert_eq!(d.flow_clock.get().diagnostic().1, f32::from(quarter) * 0.25);
        let us = self.start.elapsed().as_micros().try_into().unwrap();
        self.stream.add(frame.w, frame.h, us, &frame.bits);
        self.rows.push(format!("{us},{},{},{:.6},{},{},{},{},{},{:?},{},{},{label},{direction},{:.6},{},{},{},{},{},{},{},{},{},{},{},{},{},{}",
            frame.w,frame.h,g.progress,a.l,a.t,a.r,a.b,g.source,d.page.get(),d.behavior.get().border,self.stream.count-1,
            f32::from(quarter)*0.25,d.look.get().theme,d.qa_width.get().unwrap_or(0),d.look.get().scale,
            unsafe{GetDpiForWindow(w)},d.dpi(),u8::from(g.morph),u8::from(can),u8::from(stamp),targets,expanded,
            u8::from(high_contrast()),u8::from(d.system_reduced.get()),u8::from(d.border_timer.get()),g.target.r-g.target.l));
    }
    fn finish(self, out: &Path) {
        std::fs::create_dir(out).unwrap();
        assert_eq!(self.rows.len(), self.stream.count as usize);
        self.stream.write(out);
        let mut file = std::fs::File::create(out.join("frames.csv")).unwrap();
        writeln!(file,"us,width,height,progress,left,top,right,bottom,source,page,border,frame_id,stage,direction,rgb_phase,theme,requested_width_dip,fixture_scale_percent,os_dpi,effective_dpi,morph,control_gate,painted_stamp,fit_targets,expanded_press_targets,controlled_hcm,controlled_reduced,border_timer,target_width_dip").unwrap();
        for s in &self.rows {
            writeln!(file, "{s}").unwrap();
        }
    }
}
fn route(name: &'static str, page: Page, layout: MediaLayout, source: usize) -> Case {
    Case {
        name,
        page,
        layout,
        source,
        width: 0,
        scale: 100,
        theme: 0,
    }
}
#[test]
#[ignore = "explicit hosted V318 exact synthetic fixed phases only"]
fn owned_handoff_matrix() {
    let out = scope();
    let _reset = FixtureReset;
    let island = Island::open(false).expect("exclusive owned HWND");
    let d = &island.data;
    let w = d.window.get();
    assert_eq!(
        unsafe { GetDpiForWindow(w) },
        96,
        "controlled fixture expects standard hosted OS DPI; never change OS"
    );
    d.reference_clock.set(Some([2026, 12, 3, 30, 22, 48, 0, 0]));
    d.set_living(behavior::Living {
        ambient: 0,
        cursor: 0,
        ..Default::default()
    });
    let off = behavior::Behavior {
        magnet: 0,
        border: 0,
        brightness: 78,
        glow: 66,
        ..Default::default()
    };
    d.set_behavior(off);
    let pc_before = pc::acquisition_count();
    let home = route("home", Page::Home, MediaLayout::CoverOnly, 1);
    let cover = route("music-cover", Page::Music, MediaLayout::CoverOnly, 0);
    let split = route("music-split", Page::Music, MediaLayout::Split, 0);
    let lyrics = route("music-lyrics", Page::Music, MediaLayout::LyricsOnly, 0);
    let cases = [
        home,
        cover,
        split,
        lyrics,
        route("pc-available", Page::Pc, MediaLayout::CoverOnly, 1),
        route("pc-unavailable", Page::Pc, MediaLayout::CoverOnly, 1),
        route("tools", Page::Tools, MediaLayout::CoverOnly, 1),
        route("widgets", Page::Widgets, MediaLayout::CoverOnly, 1),
        route("aurora", Page::Aurora, MediaLayout::CoverOnly, 1),
        route("timer", Page::Timer, MediaLayout::CoverOnly, 2),
        route("volume", Page::Volume, MediaLayout::CoverOnly, 1),
        route("power", Page::Power, MediaLayout::CoverOnly, 1),
        Case {
            name: "home-340-120-pure",
            width: 340,
            scale: 125,
            theme: 4,
            ..home
        },
        Case {
            name: "cover-480-144-ocean",
            width: 480,
            scale: 150,
            theme: 2,
            ..cover
        },
        Case {
            name: "split-340-168-sakura",
            width: 340,
            scale: 175,
            theme: 3,
            ..split
        },
        Case {
            name: "lyrics-480-192-obsidian",
            width: 480,
            scale: 200,
            theme: 1,
            ..lyrics
        },
    ];
    let mut route_frames = 0;
    for c in cases {
        seed(d, c);
        let mut rec = Record::new();
        let ps: &[f32] = if matches!(c.page, Page::Home | Page::Music) {
            &[0.85, 0.90, 0.93, 0.95, 0.97, 0.98, 0.99, 0.995, 1.]
        } else {
            &[0.50, 0.75, 0.90, 0.98, 0.995, 1.]
        };
        for opening in [true, false] {
            let dir = if opening { "open" } else { "close" };
            for i in 0..ps.len() {
                let p = ps[if opening { i } else { ps.len() - 1 - i }];
                exact(d, p, opening);
                assert_eq!(d.frame.get().unwrap().progress, p);
                rec.capture(d, "fixed", dir, 0);
            }
        }
        route_frames += rec.rows.len();
        rec.finish(&out.join(c.name));
    }
    assert_eq!(route_frames, 240);
    // Exact normalized phase at all five palette settings, all 06–09, both
    // endpoints; 4 phases per mode. Full live cycles/extremes are preserved
    // separately in the existing premium_motion_phase_matrix.
    let mut rgb_frames = 0;
    for theme in 0..5 {
        for mode in [0u8, 6, 7, 8, 9, 13] {
            seed(d, Case { theme, ..home });
            d.set_behavior(behavior::Behavior {
                border: mode,
                ..off
            });
            let mut rec = Record::new();
            for p in [0., 1.] {
                for q in 0..if mode == 0 || mode == 13 { 1 } else { 4 } {
                    exact(d, p, true);
                    rec.capture(
                        d,
                        if p == 0. { "compact" } else { "expanded" },
                        "settled",
                        q,
                    );
                }
            }
            rgb_frames += rec.rows.len();
            rec.finish(&out.join(format!("rgb-t{theme}-m{mode:02}")));
        }
    }
    assert_eq!(rgb_frames, 180);
    let mut restricted = Record::new();
    for (name, hc, reduced) in [
        ("controlled-hcm", true, false),
        ("controlled-reduced", false, true),
    ] {
        seed(d, home);
        d.set_behavior(behavior::Behavior { border: 8, ..off });
        HCM.set(Some(hc));
        d.system_reduced.set(reduced);
        d.pinned.set(true);
        d.target();
        d.paint_layout(true);
        assert!(!d.frame.get().unwrap().morph && !d.border_timer.get());
        restricted.capture(d, name, "settled", 0);
        d.dismiss_expansion();
        d.paint_layout(true);
        assert!(d.frame.get().unwrap().compact() && !d.border_timer.get());
        restricted.capture(d, name, "compact", 0);
        HCM.set(None);
        d.system_reduced.set(false);
    }
    restricted.finish(&out.join("restrictions"));
    seed(d, Case { width: 640, ..home });
    d.set_behavior(off);
    exact(d, 0.95, true);
    let mut resize = Record::new();
    resize.capture(d, "before", "open", 0);
    let epoch = d.border_cache_epoch.get();
    RESIZE_CALLBACK.set(Some(w));
    assert!(d.present(w, None));
    assert!(RESIZE_CALLBACK.get().is_none() && d.border_cache_epoch.get() != epoch);
    let g = d.frame.get().unwrap();
    assert_eq!(g.target.r - g.target.l, 340);
    assert_eq!(
        g.panel,
        liquid::FrameGeometry::new(g.row, g.source, g.target, g.progress, g.morph).panel
    );
    assert!(
        d.border_cache.borrow().is_none(),
        "stale earlier morph contour resurrected"
    );
    resize.capture(d, "injected-reentrant-resize-after", "open", 0);
    exact(d, 1., true);
    resize.capture(d, "after-settled", "open", 0);
    exact(d, 0., false);
    resize.capture(d, "after-compact", "close", 0);
    resize.finish(&out.join("reentrant-resize"));
    assert_eq!(pc::acquisition_count(), pc_before);
    assert!(d.media_client.borrow().is_none() && !d.has_clipboard_toast_payload());
    d.qa_morph_progress.set(None);
    d.no_motion.set(true);
    d.dismiss_expansion();
    println!(
        "NX318_HANDOFF_DONE fixed={route_frames} rgb={rgb_frames} restrictions=4 reentrant=4 providers=OFF desktop=NOT_CAPTURED OS_DPI=96 controlled_only"
    );
}
