// Uploaded only as a test-fixture overlay in one exact hosted workflow; not a runtime entry.
use super::{fs,git,Path,PathBuf};
const BRANCH:&str="refs/heads/design/island-3-1-9-measured-performance-recovery";
const K:&str="e474b119d70181064c284e8b1d03305121464fd9";
const KT:&str="d2736f1043e41fd55a99d9a20d39f8bcd49598c8";
pub(super) fn output()->PathBuf {
    for (name,value) in [("GITHUB_ACTIONS","true"),("GITHUB_REPOSITORY","Forz1k/NEXORA"),
        ("GITHUB_EVENT_NAME","push"),("GITHUB_REF",BRANCH),("RUNNER_ENVIRONMENT","github-hosted"),
        ("RUNNER_OS","Windows"),("RUNNER_ARCH","X64"),("NEXORA_ISLAND_HOSTED_HWND","1")] {
        assert_eq!(std::env::var(name).as_deref(),Ok(value),"{name}");
    }
    for name in ["NEXORA_ISLAND_PROFILE_318","NEXORA_ISLAND_PROFILE_319","RUSTFLAGS","CARGO_ENCODED_RUSTFLAGS","RUSTC_WRAPPER","RUSTC_WORKSPACE_WRAPPER"] {assert!(std::env::var_os(name).is_none());}
    let var=|name|std::env::var(name).unwrap();
    let tmp=PathBuf::from(var("RUNNER_TEMP"));
    let workspace=PathBuf::from(var("GITHUB_WORKSPACE"));
    let root=Path::new(env!("CARGO_MANIFEST_DIR")).parent().unwrap().parent().unwrap();
    let run=var("GITHUB_SHA");assert!(run.len()==40 && run.bytes().all(|c|c.is_ascii_hexdigit()));
    assert_eq!(git(&workspace,&["rev-parse","HEAD"]),run);
    git(&workspace,&["merge-base","--is-ancestor",K,"HEAD"]);
    assert_eq!(git(&workspace,&["rev-parse",&format!("{K}^{{tree}}")]),KT);
    let slot=var("NEXORA_ISLAND_PERF_SLOT");assert!(matches!(slot.as_str(),"ab1"|"ba1"|"ba2"|"ab2"));
    let arm=var("NEXORA_ISLAND_PERF_VARIANT");assert!(matches!(arm.as_str(),"k"|"cand"));
    let head=git(root,&["rev-parse","HEAD"]);let tree=git(root,&["rev-parse","HEAD^{tree}"]);
    assert_eq!(root.canonicalize().unwrap(),tmp.join(format!("nx319-narrow-source-{arm}")).canonicalize().unwrap());
    assert_eq!(head,if arm=="k"{K}else{&run});
    assert_eq!(tree,if arm=="k"{KT.into()}else{git(&workspace,&["rev-parse","HEAD^{tree}"])});
    let prefix="native/crates/nexora-host/src/tray/island/";
    assert_eq!(git(root,&["status","--porcelain=v1","--untracked-files=all"]),
        format!("M  {prefix}handoff_318_qa.rs\nA  {prefix}perf_319_narrow.rs\nM  {prefix}perf_qa.rs"));
    assert_eq!(git(root,&["rev-parse",&format!(":{prefix}perf_319_narrow.rs")]),
        git(&workspace,&["rev-parse","HEAD:tests/benchmark/island319/narrow/scope.rs"]));
    assert_eq!(git(root,&["rev-parse",&format!(":{prefix}perf_qa.rs")]),
        git(&workspace,&["rev-parse","HEAD:tests/benchmark/island319/narrow/perf_qa.rs"]));
    assert_eq!(git(root,&["rev-parse",&format!(":{prefix}handoff_318_qa.rs")]),
        git(&workspace,&["rev-parse","HEAD:tests/benchmark/island319/narrow/handoff_318_qa.rs"]));
    let local=tmp.join(format!("nx319-narrow-local-{slot}-{arm}"));
    assert_eq!(local,PathBuf::from(var("LOCALAPPDATA")));
    assert!(local.is_dir()&&fs::read_dir(local).unwrap().next().is_none());
    let out=tmp.join("nx319-narrow-data").join(format!("{slot}-{arm}"));fs::create_dir(&out).unwrap();
    println!("NX319_NARROW_SOURCE slot={slot} arm={arm} head={head} tree={tree} run={run}");
    out
}
