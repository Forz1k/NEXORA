//! Test-only ownership and provenance gate for the V316/V317 balanced comparison.
use super::{Path, PathBuf, fs, git};

pub(super) const BRANCH: &str = "refs/heads/design/island-3-1-7-visual-perfection";
pub(super) const BASE: &str = "fa8a72726ecb59a65a612118d5a50139c355ebe4";
const TREE: &str = "dcee321372c09c169b44b8daf6d744ed903fd12b";

pub(super) fn active() -> bool {
    std::env::var("GITHUB_REF").as_deref() == Ok(BRANCH)
}

pub(super) fn output() -> PathBuf {
    for (key, value) in [
        ("GITHUB_ACTIONS", "true"),
        ("GITHUB_EVENT_NAME", "push"),
        ("GITHUB_REPOSITORY", "Forz1k/NEXORA"),
        ("GITHUB_REF", BRANCH),
        ("RUNNER_ENVIRONMENT", "github-hosted"),
        ("RUNNER_OS", "Windows"),
        ("RUNNER_ARCH", "X64"),
        ("NEXORA_ISLAND_HOSTED_HWND", "1"),
    ] {
        assert_eq!(std::env::var(key).as_deref(), Ok(value), "{key}");
    }
    let var = |s| std::env::var(s).unwrap();
    let root = Path::new(env!("CARGO_MANIFEST_DIR"))
        .parent()
        .unwrap()
        .parent()
        .unwrap();
    let tmp = PathBuf::from(var("RUNNER_TEMP"));
    let workspace = PathBuf::from(var("GITHUB_WORKSPACE"));
    let run = var("GITHUB_SHA");
    assert!(run.len() == 40 && run.bytes().all(|c| c.is_ascii_hexdigit()));
    assert_eq!(git(&workspace, &["rev-parse", "HEAD"]), run);
    git(&workspace, &["merge-base", "--is-ancestor", BASE, "HEAD"]);
    let head = git(root, &["rev-parse", "HEAD"]);
    let tree = git(root, &["rev-parse", "HEAD^{tree}"]);
    let arm = var("NEXORA_ISLAND_PERF_VARIANT");
    let slot = var("NEXORA_ISLAND_PERF_SLOT");
    assert!(matches!(
        slot.as_str(),
        "final-ab1" | "final-ba1" | "final-ba2" | "final-ab2"
    ));
    let status = git(root, &["status", "--porcelain=v1", "--untracked-files=all"]);
    match arm.as_str() {
        "v316" => {
            assert_eq!(head, BASE);
            assert_eq!(tree, TREE);
            assert_eq!(
                root.canonicalize().unwrap(),
                tmp.join("nx317-source-v316").canonicalize().unwrap()
            );
            let prefix = "native/crates/nexora-host/src/tray/island/";
            let entries = [
                ("M", "perf_316_scope.rs"),
                ("A", "perf_317_scope.rs"),
                ("M", "perf_qa.rs"),
            ];
            let allowed = entries.map(|(kind, name)| format!("{kind}  {prefix}{name}"));
            assert_eq!(status, allowed.join("\n"));
            for (_, name) in entries {
                assert_eq!(
                    git(root, &["rev-parse", &format!(":{prefix}{name}")]),
                    git(&workspace, &["rev-parse", &format!("HEAD:{prefix}{name}")])
                );
            }
        }
        "cand" => {
            assert_eq!(head, run);
            assert!(status.is_empty());
            assert_eq!(
                root.canonicalize().unwrap(),
                workspace.canonicalize().unwrap()
            );
        }
        _ => panic!("only exact V316 and candidate timing arms allowed"),
    }
    let profile = tmp.join(format!("nx317-profile-{slot}-{arm}"));
    assert_eq!(profile, PathBuf::from(var("LOCALAPPDATA")));
    assert!(profile.is_dir() && fs::read_dir(profile).unwrap().next().is_none());
    let out = tmp.join("nx317-perf-data").join(format!("{slot}-{arm}"));
    fs::create_dir(&out).expect("fresh synthetic timing output");
    println!("NX317_PERF_SOURCE slot={slot} variant={arm} commit={head} tree={tree} run_sha={run}");
    out
}
