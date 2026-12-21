"""Pack exact private V19 desktop QA deployment; do not make a release or claim a run."""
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
OLD = "NEXORA_Physical_QA_V18_Complete_Bundle.zip"
FROZEN = "1e0cb13fe81122de9e9fdf3b9a7fc630e6bc95a5be783c532f4b9b7744ea37ad"
INNER = "NEXORA_V19_Programs.zip"
OUTER = "NEXORA_Physical_QA_V19_Complete_Bundle.zip"
CLOSURE = runpy.run_path(str(HERE / "native-pilot-bench/v18_app_local_manifest.py"))
REQUIRED = CLOSURE["REQUIRED"] | {"native-pilot/nexora_native_ffi.dll"}


def require(test, reason):
    if not test:
        raise ValueError(reason)


def sha(path):
    with path.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()


def read_small(path, limit):
    require(stat.S_ISREG(CLOSURE["regular"](path)), "non-regular metadata file")
    require(0 < path.stat().st_size <= limit, "invalid metadata size")
    return path.read_bytes()


def json_bytes(record):
    return (json.dumps(record, sort_keys=True, indent=2) + "\n").encode()


def add_file(z, path, source, table, stored=False):
    require(path not in table, "duplicate package entry")
    require(stat.S_ISREG(CLOSURE["regular"](source)), "non-regular packaging input")
    table[path] = sha(source)
    z.write(source, arcname=path, compress_type=ZIP_STORED if stored else ZIP_DEFLATED)


def add_bytes(z, path, value, table):
    require(path not in table, "duplicate package entry")
    table[path] = hashlib.sha256(value).hexdigest()
    z.writestr(path, value)


def sums(z, table):
    raw = "".join(f"{h}  {n}\n" for n,h in sorted(table.items())).encode("ascii")
    z.writestr("SHA256SUMS.txt", raw)
    return hashlib.sha256(raw).hexdigest()


def verify(zpath, table, manifest):
    with ZipFile(zpath) as z:
        require(len(z.namelist()) == len(set(z.namelist())) and
                set(z.namelist()) == set(table) | {"SHA256SUMS.txt"}, "archive inventory changed")
        for entry, expected in {**table, "SHA256SUMS.txt":manifest}.items():
            with z.open(entry) as stream:
                require(hashlib.file_digest(stream, "sha256").hexdigest() == expected, "ZIP verification failed")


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
    require(sha(args.frozen) == FROZEN, "frozen V18 bytes differ")
    app = args.app
    closure = CLOSURE["make"](app)
    manifest_path = app / CLOSURE["MANIFEST"]
    require(read_small(manifest_path, 256*1024) == closure, "app-local manifest does not describe the exact output")
    proof_raw = read_small(args.provenance, 262144)
    proof = json.loads(proof_raw)
    require(proof.get("schema") == "nexora.app-local.private.v19" and
            proof.get("sourceCommit") == args.source and proof.get("sourceTree") == args.tree and
            proof.get("physicalAcceptance") is False and
            re.fullmatch(r"[a-f0-9]{40}", proof.get("testedHostedCommit") or "") and
            re.fullmatch(r"[a-f0-9]{64}", proof.get("hostedArtifactSha256") or "") and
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
        add_bytes(z,"RUNNER_EDITION.txt",b"19\n",inner_map)
        manifest=sums(z,inner_map)
    verify(inner,inner_map,manifest)
    identity={"schema":"nexora.physical.qa.v19","runnerEdition":19,"sourceCommit":args.source,"sourceTree":args.tree,
              "programsZipSha256":sha(inner),"programsZipBytes":inner.stat().st_size,"programsManifestSha256":manifest,
              "v18Sha256":FROZEN,"physicalAcceptance":False,"publisherSignature":False}
    outer, outer_map = args.output / OUTER, {}
    with ZipFile(outer,"x",compression=ZIP_DEFLATED) as z:
        add_bytes(z,"BUILD_IDENTITY.json",json_bytes(identity),outer_map)
        add_file(z,INNER,inner,outer_map,stored=True)
        add_file(z,OLD,args.frozen,outer_map,stored=True)
        for name,path in (
            ("NexoraPhysicalPackage.ps1","setup/physical-v15/NexoraPhysicalPackage.ps1"),
            ("Start-NexoraV19DesktopQA.ps1","setup/physical-v19/Start-NexoraV19DesktopQA.ps1"),
            ("Get-NexoraV19DesktopSnapshot.ps1","setup/physical-v19/Get-NexoraV19DesktopSnapshot.ps1"),
            ("README.md","setup/physical-v19/README.md"),
        ):
            add_bytes(z,name,source_bytes(path),outer_map)
        outer_manifest=sums(z,outer_map)
    verify(outer,outer_map,outer_manifest)
    (args.output/"NEXORA_Physical_QA_V19_Complete_Bundle.sha256").write_text(f"{sha(outer)}  {OUTER}\n",encoding="ascii")
    print(json.dumps({**identity,"outerSha256":sha(outer),"membersVerified":len(inner_map)+len(outer_map)}))


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    for name in ("repo","app","provenance","fixtures","frozen","output"):
        parser.add_argument("--"+name,type=Path,required=True)
    for name in ("source","tree"):
        parser.add_argument("--"+name,required=True)
    pack(parser.parse_args())


if __name__=="__main__":
    main()
