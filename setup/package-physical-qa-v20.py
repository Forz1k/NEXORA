"""Pack exact private V20 desktop QA deployment; verify but do not replicate the frozen V19 baseline."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import runpy
import stat
import subprocess
from zipfile import ZipFile, ZIP_DEFLATED, ZIP_STORED

HERE = Path(__file__).resolve().parent
OLD = "NEXORA_Physical_QA_V19_Complete_Bundle.zip"
FROZEN = "7e423801913486b0a54bb190cdc337dcce250f8e5027ef9331a603d8e0a1ff3d"
FROZEN_PROGRAMS = "7df21aa033a91d6302528dabbd649d64e435ac707bcf4bc0494fa075b184ea96"
FROZEN_PROGRAMS_MANIFEST = "78f745876eae07a072152cabcca6a5bef06ed9e0a62e6ec119f47290449cd258"
FROZEN_COMMIT = "2250b5326db32fb68ea38cfe6574fafcafa29d65"
FROZEN_TREE = "172e293325140a8d3e911a837ccd20943987667c"
V19_PROGRAMS = "NEXORA_V19_Programs.zip"
VIDEO_HASH = "9ff82c912b22f7c610061ed32c5fa0de33e993eb30da6654a8fd13675348148f"
INNER = "NEXORA_V20_Programs.zip"
OUTER = "NEXORA_Physical_QA_V20_Complete_Bundle.zip"
# Reuse the already audited ZIP writer and bounded app-local closure model.
# Running the historical packer as a module does not modify or invoke V19.
COMMON = runpy.run_path(str(HERE / "package-physical-qa-v19.py"))
CLOSURE, REQUIRED = COMMON["CLOSURE"], COMMON["REQUIRED"]
require, sha, read_small, json_bytes = (COMMON[k] for k in ("require","sha","read_small","json_bytes"))
add_file, add_bytes, sums, verify = (COMMON[k] for k in ("add_file","add_bytes","sums","verify"))


def verify_frozen(path):
    require(stat.S_ISREG(CLOSURE["regular"](path)), "non-regular frozen baseline")
    with path.open("rb") as stream:
        require(hashlib.file_digest(stream, "sha256").hexdigest() == FROZEN, "frozen V19 bytes differ")
        total = stream.seek(0, 2)
        require(0 < total <= 1024**3, "frozen V19 size")
        with ZipFile(stream) as z:
            p = z.getinfo("BUILD_IDENTITY.json")
            require(0 < p.file_size <= 16*1024, "frozen V19 identity size")
            v = json.loads(z.read(p))
            require((v["sourceCommit"],v["sourceTree"],v["programsZipSha256"],v["programsManifestSha256"]) ==
                    (FROZEN_COMMIT,FROZEN_TREE,FROZEN_PROGRAMS,FROZEN_PROGRAMS_MANIFEST), "frozen V19 identity mismatch")
            entry = z.getinfo(V19_PROGRAMS)
            require(entry.file_size == v["programsZipBytes"] and 0 < entry.file_size <= 512*1024**2,
                    "frozen V19 Programs size")
            with z.open(entry) as leaf:
                require(hashlib.file_digest(leaf, "sha256").hexdigest() == FROZEN_PROGRAMS, "frozen Programs digest")
            with z.open(entry) as leaf, ZipFile(leaf) as inner:
                m = inner.getinfo("SHA256SUMS.txt")
                require(0 < m.file_size <= 512*1024 and hashlib.sha256(inner.read(m)).hexdigest() ==
                        FROZEN_PROGRAMS_MANIFEST, "frozen Programs manifest digest")
    return {"fileName":OLD,"sha256":FROZEN,"bytes":total,"programsZipSha256":FROZEN_PROGRAMS,
            "programsManifestSha256":FROZEN_PROGRAMS_MANIFEST,"sourceCommit":FROZEN_COMMIT,
            "sourceTree":FROZEN_TREE,"storedSeparately":True,"includedInV20":False}


def pack(args):
    require(re.fullmatch(r"[a-f0-9]{40}", args.source) and re.fullmatch(r"[a-f0-9]{40}", args.tree),
            "require exact source commit and tree")
    actual_sha, actual_tree = subprocess.check_output(
        ["git","--no-replace-objects","-C", str(args.repo),"show","--no-patch","--format=%H %T",args.source],
        text=True, timeout=10).split()
    require((actual_sha, actual_tree) == (args.source,args.tree), "source commit/tree differs")
    def source_bytes(relative):
        blob=subprocess.check_output(
            ["git","--no-replace-objects","-c","protocol.allow=never","-C",str(args.repo),
             "show",f"{args.source}:{relative}"],timeout=10)
        require(0 < len(blob) <= 256*1024,"unbounded source packaging helper")
        return blob
    require(args.source != FROZEN_COMMIT and args.tree != FROZEN_TREE,
            "V19 baseline cannot be repackaged as V20")
    baseline = verify_frozen(args.frozen)
    require(re.fullmatch(r"[a-f0-9]{64}", args.hosted_artifact_sha256 or ""),
            "independently obtained hosted artifact digest required")
    app = args.app
    closure = CLOSURE["make"](app)
    manifest_path = app / CLOSURE["MANIFEST"]
    require(read_small(manifest_path, 256*1024) == closure, "app-local manifest does not describe the exact output")
    proof_raw = read_small(args.provenance, 262144)
    proof = json.loads(proof_raw)
    require(proof.get("schema") in {"nexora.app-local.private.v19", "nexora.app-local.private.v20"} and
            proof.get("sourceCommit") == args.source and proof.get("sourceTree") == args.tree and
            proof.get("physicalAcceptance") is False and
            re.fullmatch(r"[a-f0-9]{40}", proof.get("testedHostedCommit") or "") and
            proof.get("hostedArtifactSha256") == args.hosted_artifact_sha256 and
            proof.get("manifestSha256") == sha(manifest_path) and
            isinstance(proof.get("files"), dict), "the independent build receipt has a different identity")
    parents=subprocess.check_output(
        ["git","--no-replace-objects","-C",str(args.repo),"show","--no-patch","--format=%T %P",
         proof["testedHostedCommit"]],text=True,timeout=10).split()
    require(len(parents) == 3 and parents[0] == args.tree and parents[2] == args.source,
            "the hosted test merge is not the requested source tree")
    files = sorted((p.relative_to(app).as_posix(), p) for p in app.rglob("*") if p.is_file())
    names = {name for name, _ in files}
    require(REQUIRED <= names and names == set(proof["files"]), "incomplete build receipt or package")
    for name,p in files:
        require(sha(p) == proof["files"][name], "app-local file differs from the build receipt")
    for name in REQUIRED | {"Nexora.exe", "Nexora.dll", "Nexora.Core.dll"}:
        with (app / name).open("rb") as f:
            require(f.read(2) == b"MZ" and (app / name).stat().st_size >= 1024, "invalid PE image")
    for name in ("Nexora.dll", "Nexora.Core.dll"):
        raw=read_small(app / name, 32*1024**2)
        require(args.source.encode() in raw,"embedded source identity missing")
        if name == "Nexora.dll":
            require(proof["manifestSha256"].encode("ascii") in raw,"embedded app-local manifest anchor missing")
    synthetic_raw = read_small(args.fixtures / "SYNTHETIC_MEDIA.json", 16384)
    synthetic = json.loads(synthetic_raw)
    fixtures = ("nexora-test-pattern.mp4", "nexora-test-still.png")
    require(synthetic.get("schema") == "nexora.desktop-synthetic-inputs.v19" and
            synthetic.get("physicalAcceptance") is False and set(synthetic["files"]) == set(fixtures),
            "unrecognized fixture inputs")
    for name in fixtures:
        p = args.fixtures / name
        require(0 < p.stat().st_size <= 16*1024**2 and synthetic["files"][name] ==
                {"bytes":p.stat().st_size,"sha256":sha(p)}, "synthetic input does not match its provenance")
    require(sha(args.fixtures / fixtures[0]) == VIDEO_HASH, "unexpected V20 synthetic MP4 input")
    args.output.mkdir(mode=0o700,parents=False,exist_ok=False)
    inner, inner_map = args.output / INNER, {}
    with ZipFile(inner,"x",compression=ZIP_DEFLATED) as z:
        for name,p in files:
            add_file(z, "app-local/" + name, p, inner_map)
        for name in fixtures:
            add_file(z, "fixtures/" + name,args.fixtures/name,inner_map)
        add_bytes(z,"fixtures/SYNTHETIC_MEDIA.json",synthetic_raw,inner_map)
        add_bytes(z,"BUILD_PROVENANCE.json",proof_raw,inner_map)
        add_bytes(z,"BUILD_SOURCE.txt",(args.source+"\n").encode("ascii"),inner_map)
        add_bytes(z,"BUILD_TREE.txt",(args.tree+"\n").encode("ascii"),inner_map)
        add_bytes(z,"RUNNER_EDITION.txt",b"20\n",inner_map)
        manifest=sums(z,inner_map)
    verify(inner,inner_map,manifest)
    identity={"schema":"nexora.physical.qa.v20","runnerEdition":20,"sourceCommit":args.source,"sourceTree":args.tree,
              "programsZipSha256":sha(inner),"programsZipBytes":inner.stat().st_size,"programsManifestSha256":manifest,
              "v19Baseline":baseline,"physicalAcceptance":False,"publisherSignature":False}
    outer, outer_map = args.output / OUTER, {}
    with ZipFile(outer,"x",compression=ZIP_DEFLATED) as z:
        add_bytes(z,"BUILD_IDENTITY.json",json_bytes(identity),outer_map)
        add_file(z,INNER,inner,outer_map,stored=True)
        for name,path in (
            ("NexoraPhysicalPackage.ps1","setup/physical-v15/NexoraPhysicalPackage.ps1"),
            ("Start-NexoraV20DesktopQA.ps1","setup/physical-v20/Start-NexoraV20DesktopQA.ps1"),
            ("Get-NexoraV19DesktopSnapshot.ps1","setup/physical-v19/Get-NexoraV19DesktopSnapshot.ps1"),
            ("Measure-NexoraV20Desktop.ps1","setup/physical-v20/Measure-NexoraV20Desktop.ps1"),
            ("verify-desktop-resources-v20.py","setup/physical-v20/verify-desktop-resources-v20.py"),
            ("README.md","setup/physical-v20/README.md"),
        ):
            add_bytes(z,name,source_bytes(path),outer_map)
        outer_manifest=sums(z,outer_map)
    verify(outer,outer_map,outer_manifest)
    (args.output/"NEXORA_Physical_QA_V20_Complete_Bundle.sha256").write_text(f"{sha(outer)}  {OUTER}\n",encoding="ascii")
    print(json.dumps({**identity,"outerSha256":sha(outer),"membersVerified":len(inner_map)+len(outer_map)}))


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    for name in ("repo","app","provenance","fixtures","frozen","output"):
        parser.add_argument("--"+name,type=Path,required=True)
    for name in ("source","tree","hosted-artifact-sha256"):
        parser.add_argument("--"+name,required=True)
    pack(parser.parse_args())


if __name__=="__main__":
    main()
