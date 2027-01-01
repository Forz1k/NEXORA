//! V316 timing is an exact hosted push fixture, never a runtime entry point.
use super::{BASE, BASE_TREE, Path, PathBuf, fs, git};
const D: &str = "ae9a36605872882a7965ae38da058c3ee2cb6fa0";
const DT: &str = "f7e861852fe1d38efe64cf43f717377d38c99c1c";
pub(super) const BRANCH: &str = "refs/heads/design/island-3-1-6-final-readiness";

pub(super) fn output() -> PathBuf {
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
    let env = |s| std::env::var(s).unwrap();
    let root = Path::new(env!("CARGO_MANIFEST_DIR"))
        .parent()
        .unwrap()
        .parent()
        .unwrap();
    let tmp = PathBuf::from(env("RUNNER_TEMP"));
    let workspace = PathBuf::from(env("GITHUB_WORKSPACE"));
    let run_sha = env("GITHUB_SHA");
    let head = git(root, &["rev-parse", "HEAD"]);
    let tree = git(root, &["rev-parse", "HEAD^{tree}"]);
    assert!(run_sha.len() == 40 && run_sha.bytes().all(|c| c.is_ascii_hexdigit()));
    assert_eq!(git(&workspace, &["rev-parse", "HEAD"]), run_sha);
    git(&workspace, &["merge-base", "--is-ancestor", D, "HEAD"]);
    let variant = env("NEXORA_ISLAND_PERF_VARIANT");
    let slot = env("NEXORA_ISLAND_PERF_SLOT");
    let pair = ["ab1", "ba1", "ba2", "ab2"];
    let legal = match variant.as_str() {
        "v314" => pair.iter().any(|p| slot == format!("anchor-{p}")),
        "d" => pair
            .iter()
            .any(|p| slot == format!("anchor-{p}") || slot == format!("final-{p}")),
        "cand" => pair.iter().any(|p| slot == format!("final-{p}")),
        _ => false,
    };
    assert!(legal, "only fixed arm/pair names permitted");
    let status = git(root, &["status", "--porcelain=v1", "--untracked-files=all"]);
    if variant == "cand" {
        assert_eq!(head, run_sha);
        assert_eq!(
            root.canonicalize().unwrap(),
            workspace.canonicalize().unwrap()
        );
        assert!(status.is_empty());
    } else {
        let is_base = variant == "v314";
        assert_eq!(head, if is_base { BASE } else { D });
        assert_eq!(tree, if is_base { BASE_TREE } else { DT });
        assert_eq!(
            root.canonicalize().unwrap(),
            tmp.join(format!("nx316-source-{variant}"))
                .canonicalize()
                .unwrap()
        );
        let prefix = "native/crates/nexora-host/src/tray/island/";
        let mut entries = vec![];
        if is_base {
            entries.push(format!("M  {prefix}layer.rs"));
            entries.push(format!("M  {prefix}mod.rs"));
        }
        entries.push(format!("A  {prefix}perf_316_scope.rs"));
        entries.push(format!(
            "{}  {prefix}perf_qa.rs",
            if is_base { "A" } else { "M" }
        ));
        assert_eq!(
            status,
            entries.join("\n"),
            "exact staged test-only overlay inventory"
        );
        for f in ["perf_qa.rs", "perf_316_scope.rs"] {
            assert_eq!(
                git(root, &["rev-parse", &format!(":{prefix}{f}")]),
                git(&workspace, &["rev-parse", &format!("HEAD:{prefix}{f}")])
            );
        }
    }
    let name = format!("{slot}-{variant}");
    let profile = tmp.join(format!("nx316-profile-{name}"));
    assert_eq!(PathBuf::from(env("LOCALAPPDATA")), profile);
    assert!(profile.is_dir() && fs::read_dir(profile).unwrap().next().is_none());
    let out = tmp.join("nx316-perf-data").join(name);
    fs::create_dir(&out).expect("fresh fixed output");
    println!(
        "NX316_PERF_SOURCE slot={slot} variant={variant} commit={head} tree={tree} run_sha={run_sha}"
    );
    out
}

// Independent exclusive hosted process; no on-PC or non-GitHub fallback.
// The ordinary timing workload above remains byte-identical to the V315 fixture.
#[test]
#[ignore = "explicit V316 900-second hosted soak, exact candidate only"]
fn hosted_owned_soak() {
    use super::{
        GetCurrentProcessId, GetWindowThreadProcessId, MsgWaitForMultipleObjectsEx, PeekMessageW,
        Resources, TRACE, Trace, behavior, look,
    };
    use crate::island_media_center::MediaLayout;
    use crate::tray::island::{
        CLOCK_TICK, DispatchMessageW, IsWindow, Island, KillTimer, Msg, Page, Snapshot, Target,
    };
    use std::{
        io::{BufWriter, Write},
        time::{Duration, Instant},
    };
    let (branch, anchor) = if super::scope318::active() {
        (super::scope318::BRANCH, super::scope318::F)
    } else if super::scope317::active() {
        (super::scope317::BRANCH, super::scope317::BASE)
    } else {
        (BRANCH, D)
    };
    for (k, v) in [
        ("GITHUB_ACTIONS", "true"),
        ("GITHUB_EVENT_NAME", "push"),
        ("GITHUB_REPOSITORY", "Forz1k/NEXORA"),
        ("GITHUB_REF", branch),
        ("RUNNER_ENVIRONMENT", "github-hosted"),
        ("RUNNER_OS", "Windows"),
        ("RUNNER_ARCH", "X64"),
        ("NEXORA_ISLAND_HOSTED_HWND", "1"),
        ("NEXORA_ISLAND_PERF_VARIANT", "cand"),
        ("NEXORA_ISLAND_PERF_SLOT", "soak"),
    ] {
        assert_eq!(std::env::var(k).as_deref(), Ok(v), "{k}");
    }
    let root = Path::new(env!("CARGO_MANIFEST_DIR"))
        .parent()
        .unwrap()
        .parent()
        .unwrap();
    let tmp = PathBuf::from(std::env::var_os("RUNNER_TEMP").unwrap());
    let ws = PathBuf::from(std::env::var_os("GITHUB_WORKSPACE").unwrap());
    let head = git(root, &["rev-parse", "HEAD"]);
    assert_eq!(root.canonicalize().unwrap(), ws.canonicalize().unwrap());
    assert_eq!(head, std::env::var("GITHUB_SHA").unwrap());
    assert!(git(root, &["status", "--porcelain", "--untracked-files=all"]).is_empty());
    git(root, &["merge-base", "--is-ancestor", anchor, "HEAD"]);
    let profile = tmp.join("nx316-soak-child");
    assert_eq!(
        profile,
        PathBuf::from(std::env::var_os("LOCALAPPDATA").unwrap())
    );
    assert!(fs::read_dir(profile).unwrap().next().is_none());
    let out = tmp.join("nx316-soak-data");
    let mut raw = BufWriter::new(fs::File::create_new(out.join("samples.csv")).unwrap());
    writeln!(raw,"sample,at_ms,step,cycle,presents,kernel_100ns,user_100ns,private_bytes,working_set_bytes,handles,user_objects,gdi_objects").unwrap();
    let sample = |file: &mut BufWriter<fs::File>,
                  tag: &str,
                  at: u128,
                  step: u64,
                  cycle: u64,
                  presents: u64| {
        let r = Resources::read();
        writeln!(
            file,
            "{tag},{at},{step},{cycle},{presents},{},{},{},{},{},{},{}",
            r.kernel, r.user, r.private, r.ws, r.handles, r.user_objects, r.gdi_objects
        )
        .unwrap();
        file.flush().unwrap(); // partial samples survive a failed gate
    };
    sample(&mut raw, "before_window", 0, 0, 0, 0);
    let island = Island::open(false).expect("exclusive owned Island");
    let d = &island.data;
    let w = d.window.get();
    let mut pid = 0;
    assert_ne!(unsafe { GetWindowThreadProcessId(w, &mut pid) }, 0);
    assert_eq!(pid, unsafe { GetCurrentProcessId() });
    d.reference_clock.set(Some([2026, 12, 3, 30, 22, 48, 0, 0]));
    d.system_reduced.set(false);
    d.set_living(behavior::Living {
        ambient: 0,
        cursor: 0,
        ..Default::default()
    });
    d.set_look(look::Look {
        click: true,
        ..Default::default()
    });
    let off = behavior::Behavior {
        magnet: 0,
        ..Default::default()
    };
    d.set_behavior(off);
    unsafe { KillTimer(w, CLOCK_TICK) };
    assert!(!crate::tray::island::high_contrast());
    let pc_starts = crate::tray::island::pc::acquisition_count();
    let start = Instant::now();
    TRACE.with_borrow_mut(|s| {
        *s = Some(Trace {
            owner: w,
            start,
            phase: "soak",
            frames: Vec::with_capacity(240),
            overflow: false,
            moving: 0,
        })
    });
    let mut next = 0u64;
    let mut last_step = None;
    let mut total = 0;
    let mut layouts = [0; 3];
    let mut cycles = 0;
    let elapsed = loop {
        let now = start.elapsed();
        assert!(now < Duration::from_secs(913), "bounded fixture deadline");
        if now >= Duration::from_secs(900) {
            break now;
        }
        // 30 second cycle: closed -> open Home -> Music, RGB -> Home off -> close -> idle.
        let step = now.as_secs() / 5;
        let cycle = step / 6;
        if Some(step) != last_step {
            if let Some(prev) = last_step {
                assert_eq!(step, prev + 1, "stage skipped");
            }
            match step % 6 {
                0 => {
                    assert!(!d.pinned.get());
                    island.toggle_pin();
                }
                1 => {
                    assert!(d.frame.get().is_some_and(|g| !g.compact() && !g.morph));
                    let i = (cycle % 3) as usize;
                    let layout = [
                        MediaLayout::CoverOnly,
                        MediaLayout::Split,
                        MediaLayout::LyricsOnly,
                    ][i];
                    d.set_look(look::Look {
                        theme: (cycle % 4) as u8,
                        click: true,
                        ..Default::default()
                    });
                    *d.media_view.borrow_mut() = Snapshot {
                        generation: cycle + 1,
                        track_revision: cycle + 1,
                        title: "Synthetic fixture".into(),
                        artist: "QA".into(),
                        source: "Local fixture".into(),
                        state: "Paused",
                        ..Default::default()
                    };
                    d.media_enabled.set(true);
                    d.media_layout.set(layout);
                    // A look change can clear drawn state. This soak tests paint lifetime, not input UX:
                    // use the same product route transition directly, avoiding a click on an undrawn tab.
                    d.to_page(Page::Music);
                    assert_eq!(d.page.get(), Page::Music);
                    d.set_behavior(behavior::Behavior {
                        border: [6, 7, 8, 9][(cycle % 4) as usize],
                        ..off
                    });
                    layouts[i] += 1;
                }
                2 => {
                    assert!(d.border_timer.get() && d.page.get() == Page::Music);
                    d.set_behavior(behavior::Behavior { border: 13, ..off });
                }
                3 => {
                    assert!(!d.border_timer.get());
                    d.set_behavior(off);
                    super::tap(w, d.test_point(Target::Tab(Page::Home)));
                    assert_eq!(d.page.get(), Page::Home);
                    d.media_enabled.set(false);
                    *d.media_view.borrow_mut() = Snapshot::default();
                }
                4 => {
                    assert!(d.pinned.get());
                    island.toggle_pin();
                }
                5 => {
                    assert!(
                        !d.border_timer.get()
                            && d.frame.get().is_some_and(|g| g.compact() && !g.morph)
                    );
                    cycles += 1;
                }
                _ => unreachable!(),
            }
            last_step = Some(step);
        }
        for id in [0x113, 0xf] {
            let mut msg: Msg = unsafe { std::mem::zeroed() };
            if unsafe { PeekMessageW(&mut msg, w, id, id, 1) } != 0 {
                assert_eq!(msg.window, w);
                unsafe { DispatchMessageW(&msg) };
            }
        }
        if now.as_secs() >= next {
            assert!(
                d.focus_pointer_available(w)
                    && !d.flat.get()
                    && !d.region_failed.get()
                    && !d.private_pixel_surface()
                    && d.media_client.borrow().is_none()
                    && !d.home_system_timer.get()
                    && !d.privacy.enabled()
            );
            let n = TRACE.with_borrow_mut(|s| {
                let t = s.as_mut().unwrap();
                assert!(!t.overflow);
                let n = t.frames.len() as u64;
                t.frames.clear();
                n
            });
            total += n;
            sample(&mut raw, "active", now.as_millis(), step % 6, cycle, n);
            next = now.as_secs() + 1;
        }
        assert_ne!(
            unsafe { MsgWaitForMultipleObjectsEx(0, std::ptr::null(), 25, 0x30, 4) },
            u32::MAX
        );
    };
    let tail = TRACE.with_borrow_mut(|s| s.take().unwrap());
    assert!(!tail.overflow);
    total += tail.frames.len() as u64;
    assert_eq!(cycles, 30);
    assert_eq!(layouts, [10; 3]);
    assert!(total > 1000);
    assert_eq!(crate::tray::island::pc::acquisition_count(), pc_starts);
    assert!(!d.has_clipboard_toast_payload());
    sample(
        &mut raw,
        "before_teardown",
        elapsed.as_millis(),
        5,
        30,
        tail.frames.len() as u64,
    );
    drop(island);
    assert_eq!(unsafe { IsWindow(w) }, 0);
    sample(
        &mut raw,
        "after_teardown",
        start.elapsed().as_millis(),
        5,
        30,
        0,
    );
    let mut f = fs::File::create_new(out.join("final.txt")).unwrap();
    writeln!(f,"NX316_SOAK_COMPLETE duration_ms={} cycles={cycles} layouts=10/10/10 presents={total} own_window_closed=YES capture=OFF providers=OFF",elapsed.as_millis()).unwrap();
    println!(
        "NX316_SOAK_COMPLETE cycles={cycles} duration_ms={} presents={total} own_window_closed=YES",
        elapsed.as_millis()
    );
}
