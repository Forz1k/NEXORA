//! Exact uninstrumented V318 timing ownership. No profile overlay enters this fixture.
use super::{Path, PathBuf, fs, git};
pub(super) const BRANCH: &str = "refs/heads/design/island-3-1-8-visual-performance";
pub(super) const F: &str = "209b5d015b7a6e231658c9d0a91253891e5d94cf";
const FT: &str = "29840dc00f0619136f404a124f953dd90235c77c";
const BASE: &str = "fa8a72726ecb59a65a612118d5a50139c355ebe4";
const BT: &str = "dcee321372c09c169b44b8daf6d744ed903fd12b";
pub(super) fn active() -> bool {
    std::env::var("GITHUB_REF").as_deref() == Ok(BRANCH)
}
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
    assert!(
        std::env::var_os("NEXORA_ISLAND_PROFILE_318").is_none(),
        "timing cannot use profile scope"
    );
    let var = |k| std::env::var(k).unwrap();
    let root = Path::new(env!("CARGO_MANIFEST_DIR"))
        .parent()
        .unwrap()
        .parent()
        .unwrap();
    let tmp = PathBuf::from(var("RUNNER_TEMP"));
    let work = PathBuf::from(var("GITHUB_WORKSPACE"));
    let run = var("GITHUB_SHA");
    assert!(run.len() == 40 && run.bytes().all(|c| c.is_ascii_hexdigit()));
    assert_eq!(git(&work, &["rev-parse", "HEAD"]), run);
    git(&work, &["merge-base", "--is-ancestor", F, "HEAD"]);
    assert_eq!(git(&work, &["rev-parse", &format!("{F}^{{tree}}")]), FT);
    git(&work, &["merge-base", "--is-ancestor", BASE, "HEAD"]);
    assert_eq!(git(&work, &["rev-parse", &format!("{BASE}^{{tree}}")]), BT);
    let head = git(root, &["rev-parse", "HEAD"]);
    let tree = git(root, &["rev-parse", "HEAD^{tree}"]);
    let arm = var("NEXORA_ISLAND_PERF_VARIANT");
    let slot = var("NEXORA_ISLAND_PERF_SLOT");
    let pairs = ["ab1", "ba1", "ba2", "ab2"];
    assert!(
        pairs.iter().any(|p| slot == format!("baseline-{p}")
            && matches!(arm.as_str(), "v316" | "cand")
            || slot == format!("against-f-{p}") && matches!(arm.as_str(), "f" | "cand")),
        "exact pair and arm"
    );
    let status = git(root, &["status", "--porcelain=v1", "--untracked-files=all"]);
    if arm == "cand" {
        assert_eq!(head, run);
        assert!(status.is_empty());
        assert_eq!(root.canonicalize().unwrap(), work.canonicalize().unwrap());
    } else {
        let is_base = arm == "v316";
        assert_eq!(head, if is_base { BASE } else { F });
        assert_eq!(tree, if is_base { BT } else { FT });
        assert_eq!(
            root.canonicalize().unwrap(),
            tmp.join(format!("nx318-timing-source-{arm}"))
                .canonicalize()
                .unwrap()
        );
        let prefix = "native/crates/nexora-host/src/tray/island/";
        let mut allowed = vec![("M", "perf_316_scope.rs")];
        if is_base {
            allowed.push(("A", "perf_317_scope.rs"));
        }
        allowed.extend([("A", "perf_318_scope.rs"), ("M", "perf_qa.rs")]);
        assert_eq!(
            status,
            allowed
                .into_iter()
                .map(|(kind, name)| format!("{kind}  {prefix}{name}"))
                .collect::<Vec<_>>()
                .join("\n")
        );
        for name in [
            "perf_316_scope.rs",
            "perf_317_scope.rs",
            "perf_318_scope.rs",
            "perf_qa.rs",
        ] {
            assert_eq!(
                git(root, &["rev-parse", &format!(":{prefix}{name}")]),
                git(&work, &["rev-parse", &format!("HEAD:{prefix}{name}")])
            );
        }
    }
    let local = tmp.join(format!("nx318-timing-local-{slot}-{arm}"));
    assert_eq!(PathBuf::from(var("LOCALAPPDATA")), local);
    assert!(local.is_dir() && fs::read_dir(&local).unwrap().next().is_none());
    let out = tmp.join("nx318-timing-data").join(format!("{slot}-{arm}"));
    fs::create_dir(&out).expect("fresh bounded timing output");
    println!(
        "NX318_TIMING_SOURCE slot={slot} variant={arm} commit={head} tree={tree} run_sha={run}"
    );
    out
}
