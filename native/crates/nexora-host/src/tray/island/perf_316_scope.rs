//! V316 timing is an exact hosted push fixture, never a runtime entry point.
use super::{fs, git, Path, PathBuf, BASE, BASE_TREE};
const D: &str = "ae9a36605872882a7965ae38da058c3ee2cb6fa0";
const DT: &str = "f7e861852fe1d38efe64cf43f717377d38c99c1c";
pub(super) const BRANCH: &str = "refs/heads/design/island-3-1-6-final-readiness";

pub(super) fn output() -> PathBuf {
    for (k,v) in [("GITHUB_ACTIONS","true"),("GITHUB_EVENT_NAME","push"),
        ("GITHUB_REPOSITORY","Forz1k/NEXORA"),("GITHUB_REF",BRANCH),
        ("RUNNER_ENVIRONMENT","github-hosted"),("RUNNER_OS","Windows"),
        ("RUNNER_ARCH","X64"),("NEXORA_ISLAND_HOSTED_HWND","1")] {
        assert_eq!(std::env::var(k).as_deref(),Ok(v),"{k}");
    }
    let env = |s| std::env::var(s).unwrap();
    let root = Path::new(env!("CARGO_MANIFEST_DIR")).parent().unwrap().parent().unwrap();
    let tmp = PathBuf::from(env("RUNNER_TEMP"));
    let workspace = PathBuf::from(env("GITHUB_WORKSPACE"));
    let run_sha = env("GITHUB_SHA");
    let head = git(root,&["rev-parse","HEAD"]);
    let tree = git(root,&["rev-parse","HEAD^{tree}"]);
    assert!(run_sha.len()==40 && run_sha.bytes().all(|c|c.is_ascii_hexdigit()));
    assert_eq!(git(&workspace,&["rev-parse","HEAD"]),run_sha);
    git(&workspace,&["merge-base","--is-ancestor",D,"HEAD"]);
    let variant = env("NEXORA_ISLAND_PERF_VARIANT");
    let slot = env("NEXORA_ISLAND_PERF_SLOT");
    let pair = ["ab1","ba1","ba2","ab2"];
    let legal = match variant.as_str() {
        "v314"=>pair.iter().any(|p|slot==format!("anchor-{p}")),
        "d"=>pair.iter().any(|p|slot==format!("anchor-{p}") || slot==format!("final-{p}")),
        "cand"=>pair.iter().any(|p|slot==format!("final-{p}")),
        _=>false,
    };
    assert!(legal,"only fixed arm/pair names permitted");
    let status = git(root,&["status","--porcelain=v1","--untracked-files=all"]);
    if variant=="cand" {
        assert_eq!(head,run_sha);
        assert_eq!(root.canonicalize().unwrap(),workspace.canonicalize().unwrap());
        assert!(status.is_empty());
    } else {
        let is_base=variant=="v314";
        assert_eq!(head, if is_base { BASE } else { D });
        assert_eq!(tree, if is_base { BASE_TREE } else { DT });
        assert_eq!(root.canonicalize().unwrap(),tmp.join(format!("nx316-source-{variant}")).canonicalize().unwrap());
        let prefix="native/crates/nexora-host/src/tray/island/";
        let mut entries=vec![];
        if is_base {
            entries.push(format!("M  {prefix}layer.rs"));
            entries.push(format!("M  {prefix}mod.rs"));
        }
        entries.push(format!("A  {prefix}perf_316_scope.rs"));
        entries.push(format!("{}  {prefix}perf_qa.rs",if is_base {"A"} else {"M"}));
        assert_eq!(status,entries.join("\n"),"exact staged test-only overlay inventory");
        for f in ["perf_qa.rs","perf_316_scope.rs"] {
            assert_eq!(git(root,&["rev-parse",&format!(":{prefix}{f}")]),
                       git(&workspace,&["rev-parse",&format!("HEAD:{prefix}{f}")]));
        }
    }
    let name=format!("{slot}-{variant}");
    let profile=tmp.join(format!("nx316-profile-{name}"));
    assert_eq!(PathBuf::from(env("LOCALAPPDATA")),profile);
    assert!(profile.is_dir() && fs::read_dir(profile).unwrap().next().is_none());
    let out=tmp.join("nx316-perf-data").join(name);
    fs::create_dir(&out).expect("fresh fixed output");
    println!("NX316_PERF_SOURCE slot={slot} variant={variant} commit={head} tree={tree} run_sha={run_sha}");
    out
}
