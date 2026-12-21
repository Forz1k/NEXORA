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
V20_OUTER_SHA = "d7e4cb3a53c8661d9d7a03af8a98f9b191dbb02c7c6be080e1f60aca2c26e8f0"
V20_PROGRAMS_SHA = "ff02f4ea9a4050cc59fee3d5e1648caa065e7e539069bc5cfef60d71eaf022c8"
V20_MANIFEST_SHA = "31aac5e34b7b9898613572103985dac8078ca0b1b87254e2f6ff38d7de14bd75"
V20_COMMIT = "4fed121d84b238d8a6162cefbc4abf8a508113dd"
V20_TREE = "89fae819171c05608e4f36818fcdbfa8af0a478a"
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


def verify_frozen_v20(path):
    """V21 references the independently accepted V20 archive, never re-nests or runs it."""
    require(stat.S_ISREG(CLOSURE["regular"](path)), "non-regular frozen V20 baseline")
    with path.open("rb") as stream:
        require(stream.seek(0, 2) == 79_247_879, "frozen V20 byte length differs")
        stream.seek(0)
        require(hashlib.file_digest(stream, "sha256").hexdigest() == V20_OUTER_SHA, "frozen V20 bytes differ")
        with ZipFile(stream) as z:
            identity = z.getinfo("BUILD_IDENTITY.json")
            require(0 < identity.file_size <= 16*1024, "frozen V20 identity size")
            v = json.loads(z.read(identity))
            root = z.getinfo(INNER)
            require(root.file_size == v.get("programsZipBytes") == 79_227_567, "frozen V20 Programs size")
            require((v.get("sourceCommit"), v.get("sourceTree"), v.get("programsZipSha256"), v.get("programsManifestSha256")) ==
                    (V20_COMMIT, V20_TREE, V20_PROGRAMS_SHA, V20_MANIFEST_SHA), "frozen V20 identity differs")
            with z.open(root) as leaf:
                require(hashlib.file_digest(leaf, "sha256").hexdigest() == V20_PROGRAMS_SHA, "frozen V20 Programs digest")
            with z.open(root) as leaf, ZipFile(leaf) as inner:
                m = inner.getinfo("SHA256SUMS.txt")
                require(0 < m.file_size <= 512*1024 and hashlib.sha256(inner.read(m)).hexdigest() == V20_MANIFEST_SHA,
                        "frozen V20 Programs manifest digest")
    historic = v.get("v19Baseline", {})
    require((historic.get("sourceCommit"), historic.get("sourceTree"), historic.get("sha256")) ==
            (FROZEN_COMMIT, FROZEN_TREE, FROZEN), "frozen V20 has a different historical V19 reference")
    return {"fileName": OUTER, "sha256": V20_OUTER_SHA, "bytes": 79_247_879, "programsZipSha256": V20_PROGRAMS_SHA,
            "programsManifestSha256": V20_MANIFEST_SHA, "sourceCommit": V20_COMMIT, "sourceTree": V20_TREE,
            "storedSeparately": True, "includedInV21": False}, historic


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
    require(args.source != FROZEN_COMMIT and args.tree != FROZEN_TREE, "V19 baseline cannot be repackaged")
    edition = getattr(args, "candidate_edition", 20)
    frozen_v20 = getattr(args, "frozen_v20", None)
    if edition == 21:
        require(frozen_v20 is not None and args.frozen is None, "V21 requires its exact V20 baseline only")
        require(args.source != V20_COMMIT and args.tree != V20_TREE, "V20 cannot be relabeled as V21")
        baseline_v20, baseline = verify_frozen_v20(frozen_v20)
        outer_name = "NEXORA_Physical_QA_V21_Complete_Bundle.zip"
        inner_name = "NEXORA_V21_Programs.zip"
    else:
        require(edition == 20 and args.frozen is not None and frozen_v20 is None, "V20 requires its exact V19 baseline only")
        baseline = verify_frozen(args.frozen)
        outer_name, inner_name = OUTER, INNER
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
    inner, inner_map = args.output / inner_name, {}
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
    if edition == 21:
        identity.update(schema="nexora.physical.qa.v21", candidateEdition=21, programFileName=inner_name,
                        v20Baseline=baseline_v20)
    outer, outer_map = args.output / outer_name, {}
    with ZipFile(outer,"x",compression=ZIP_DEFLATED) as z:
        add_bytes(z,"BUILD_IDENTITY.json",json_bytes(identity),outer_map)
        add_file(z,inner_name,inner,outer_map,stored=True)
        for name,path in (
            ("NexoraPhysicalPackage.ps1","setup/physical-v15/NexoraPhysicalPackage.ps1"),
            ("Start-NexoraV20DesktopQA.ps1","setup/physical-v20/Start-NexoraV20DesktopQA.ps1"),
            ("Get-NexoraV19DesktopSnapshot.ps1","setup/physical-v19/Get-NexoraV19DesktopSnapshot.ps1"),
            ("Measure-NexoraV20Desktop.ps1","setup/physical-v20/Measure-NexoraV20Desktop.ps1"),
            ("verify-desktop-resources-v20.py","setup/physical-v20/verify-desktop-resources-v20.py"),
            ("README.md", "setup/physical-v21/README.md" if edition == 21 else "setup/physical-v20/README.md"),
            *((("V20_RUNNER_GUIDE.md", "setup/physical-v20/README.md"),) if edition == 21 else ()),
        ):
            add_bytes(z,name,source_bytes(path),outer_map)
        outer_manifest=sums(z,outer_map)
    verify(outer,outer_map,outer_manifest)
    (args.output/Path(outer_name).with_suffix(".sha256")).write_text(f"{sha(outer)}  {outer_name}\n",encoding="ascii")
    print(json.dumps({**identity,"outerSha256":sha(outer),"membersVerified":len(inner_map)+len(outer_map)}))


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    for name in ("repo","app","provenance","fixtures","output"):
        parser.add_argument("--"+name,type=Path,required=True)
    parser.add_argument("--frozen", type=Path, help="unchanged V19 Complete Bundle for a V20 candidate")
    parser.add_argument("--frozen-v20", type=Path, help="unchanged V20 Complete Bundle for a V21 candidate")
    parser.add_argument("--candidate-edition",type=int,choices=(20,21),default=20)
    for name in ("source","tree","hosted-artifact-sha256"):
        parser.add_argument("--"+name,required=True)
    pack(parser.parse_args())


if __name__=="__main__":
    main()
