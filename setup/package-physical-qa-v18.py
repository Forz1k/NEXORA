"""Package exact V18 Windows QA programs while preserving the original V17 bundle."""

import argparse
import hashlib
import json
from pathlib import Path
import re
import runpy
import shutil
import stat
import subprocess
import tempfile
from zipfile import BadZipFile, ZipFile, ZipInfo, ZIP_DEFLATED, ZIP_STORED

HERE = Path(__file__).resolve().parent
GATE = runpy.run_path(str(HERE / "verify-qa-git-provenance.py"))
V17 = "NEXORA_Physical_QA_V17_Complete_Bundle.zip"
PROGRAMS17 = "NEXORA_V17_Programs.zip"
PROGRAMS18 = "NEXORA_V18_Programs.zip"
V17_SHA = "93109ad8a52e214feaa4a838e37f3bb8a914047d9eaa02adf38065464beb74b0"
V17_PROGRAMS_SHA = "ee96faef9c766eb89f6a01756171cb4482fc55f1274fd841fff69283f5e2df10"
V17_MANIFEST_SHA = "058898269dec40343d5567d687c861eab87a959473a639314a1b1ceca566ebce"
V17_HEAD = "5b49b6487af93dd70efe740810836b290036c031"
V17_TREE = "a82f1319d9274117ee5f90760462e4c9b649a79b"
SAFE_COMPONENT = re.compile(r"[A-Za-z0-9_][A-Za-z0-9._ -]{0,99}")
DIGEST = GATE["DIGEST"]
CORE = ("Nexora.exe", "Nexora.dll", "Nexora.Core.dll", "Nexora.deps.json", "Nexora.runtimeconfig.json",
        "en/Nexora.resources.dll", "native-pilot/nexora_native_ffi.dll", "native-runtime/nexora-host.exe")
PROBES = ("gpu_snapshot.exe", "snapshot_series.exe", "nexora-bench.exe")
RUNTIME_VERSION_MARKERS = {
    "runtime/shared/Microsoft.NETCore.App/10.0.15/.version",
    "runtime/shared/Microsoft.WindowsDesktop.App/10.0.15/.version",
}
RUNTIME_REQUIRED = RUNTIME_VERSION_MARKERS | {"runtime/dotnet.exe", "runtime/host/fxr/10.0.15/hostfxr.dll",
                    "runtime/shared/Microsoft.NETCore.App/10.0.15/coreclr.dll",
                    "runtime/shared/Microsoft.WindowsDesktop.App/10.0.15/PresentationFramework.dll",
                    "runtime/LICENSE.txt", "runtime/ThirdPartyNotices.txt", "runtime/pm261.exe",
                    "runtime/PresentMon-LICENSE.txt"}
TOOLS = ("setup/native-pilot-bench/Invoke-NexoraQaChild.ps1", "setup/native-pilot-bench/Read-NexoraRuntimeV17Active.ps1",
         "setup/gpu-v17/Read-NexoraGpuEngines.ps1", "setup/gpu-v17/GpuEngineRows.ps1",
         "setup/analyze_presentmon.py", "setup/capture_pairs.py", "THIRD_PARTY_NOTICES.md")
APP_PREFIX = "app-local-studio-v18/"
APP_MANIFEST = "nexora-app-local.sha256"
APP_PROOF = "native-v18-app-local-verdict.json"
APP_REQUIRED = {"hostfxr.dll", "hostpolicy.dll", "coreclr.dll", "PresentationFramework.dll",
                "native-runtime/nexora-host.exe", "native-pilot/nexora_native_ffi.dll"}
OUTER = {"BUILD_IDENTITY.json", "README.md", "NexoraPhysicalPackage.ps1", "Start-NexoraV18PhysicalQA.ps1", V17, PROGRAMS18}
MAX_APP_LOCAL_BYTES = 400 * 1024**2
MAX_PROGRAM_BYTES = 1024**3


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


def digest(stream):
    stream.seek(0)
    result = hashlib.file_digest(stream, "sha256").hexdigest()
    stream.seek(0)
    return result


def sha(data):
    return hashlib.sha256(data).hexdigest()


def json_bytes(record):
    return (json.dumps(record, sort_keys=True, indent=2) + "\n").encode("utf-8")


def manifest(rows):
    return "".join(f"{checksum}  {name}\n" for name, checksum in sorted(rows.items())).encode("ascii")


def valid_name(name):
    if name in RUNTIME_VERSION_MARKERS:
        return True
    pieces = name.split("/")
    reserved = {"CON", "PRN", "NUL", "AUX"} | {f"{stem}{n}" for stem in ("COM", "LPT") for n in range(10)}
    return (len(name) <= 220 and len(pieces) <= 16 and
            all(SAFE_COMPONENT.fullmatch(p) and p[-1] not in " ." and p.split(".")[0].upper() not in reserved
                for p in pieces))


def read(archive, name, cap=64 * 1024**2):
    member = archive.getinfo(name)
    require(not member.is_dir() and 0 < member.file_size <= cap, f"Invalid bounded member: {name}")
    with archive.open(member) as stream:
        result = stream.read(cap + 1)
    require(len(result) == member.file_size, f"Readback size differs: {name}")
    return result


def add_bytes(archive, name, data):
    info = ZipInfo(name, (1980, 1, 1, 0, 0, 0))
    info.external_attr = (stat.S_IFREG | 0o644) << 16
    archive.writestr(info, data, compress_type=ZIP_DEFLATED, compresslevel=6)


def add_stream(archive, name, source):
    info = ZipInfo(name, (1980, 1, 1, 0, 0, 0))
    info.external_attr = (stat.S_IFREG | 0o644) << 16
    info.compress_type = ZIP_STORED
    source.seek(0)
    with archive.open(info, "w") as output:
        shutil.copyfileobj(source, output, 1024**2)
    source.seek(0)


def readback(archive, rows):
    require(len(archive.infolist()) == len(rows) + 1 and set(archive.namelist()) == rows.keys() | {"SHA256SUMS.txt"},
            "ZIP contains unexpected or missing members")
    require(read(archive, "SHA256SUMS.txt", 524288) == manifest(rows), "Manifest changed on readback")
    for name, expected in rows.items():
        with archive.open(name) as stream:
            require(hashlib.file_digest(stream, "sha256").hexdigest() == expected, f"Member changed: {name}")


def at_git(repo, commit, path):
    # The independent gate pins the checkout objects before any packaging.
    return subprocess.check_output(["git", "--no-replace-objects", "-c", "protocol.allow=never", "-C", str(repo),
                                    "show", commit + ":" + path], timeout=15)


def read_app_local(artifact, source, tree, put, files):
    names = {path[len(APP_PREFIX):] for path in artifact.namelist() if path.startswith(APP_PREFIX)}
    if not names:
        return "BLOCKED_PAYLOAD_NOT_INCLUDED"
    proof = GATE["read_receipt"](artifact, APP_PROOF)
    require(proof.get("schema") == "nexora.runtime.app-local-v18" and proof.get("status") == "WINDOWS_VM_QA_PASSED"
            and proof.get("sourceCommit") == source and proof.get("sourceTree") == tree
            and proof.get("physicalAcceptance") is False, "App-local payload is not bound to exact hosted proof")
    legacy = {name for name in CORE if "/" not in name}
    require(0 < len(names) <= 1030 and all(valid_name(name) and len(name.split("/")) <= 5 for name in names)
            and len({name.lower() for name in names}) == len(names), "Invalid app-local payload names")
    require(0 < sum(artifact.getinfo(APP_PREFIX + name).file_size for name in names) <= MAX_APP_LOCAL_BYTES,
            "App-local closure is too large")
    closure = read(artifact, APP_PREFIX + APP_MANIFEST, 256 * 1024)
    require(sha(closure) == proof.get("manifestSha256") and closure.endswith(b"\n") and b"\r" not in closure,
            "App-local manifest SHA or line format mismatch")
    lines = closure.decode("ascii").splitlines()
    require(lines and lines[0] == "NEXORA-APP-LOCAL-V1", "Unknown app-local manifest")
    entries = {}
    for line in lines[1:]:
        val, delim, path = line.partition("  ")
        require(delim and DIGEST.fullmatch(val) and valid_name(path) and path not in entries, "Invalid app-local manifest row")
        entries[path] = val
    require(list(entries) == sorted(entries) and set(entries) | legacy | {APP_MANIFEST} == names and
            not set(entries) & (legacy | {APP_MANIFEST}) and APP_REQUIRED <= entries.keys(),
            "App-local closure differs from the exact published files")
    for name in sorted(names):
        data = read(artifact, APP_PREFIX + name)
        pin = entries.get(name)
        if name == "Nexora.exe":
            pin = proof.get("appHostSha256")
        elif name == "Nexora.dll":
            pin = proof.get("studioSha256")
            require(source.encode() in data, "App-local Studio lacks the embedded source commit")
        elif name == "Nexora.Core.dll":
            require(source.encode() in data, "App-local Core lacks the embedded source commit")
        elif name == APP_MANIFEST:
            pin = proof.get("manifestSha256")
        if name not in legacy or name in ("Nexora.exe", "Nexora.dll"):
            require(pin is not None and sha(data) == pin, f"App-local bytes are not verified: {name}")
        if name in APP_REQUIRED and name.startswith("native-"):
            file_key = "managed-wpf-probe/" + name
            require(file_key in files and sha(data) == files[file_key]["sha256"], "App-local native engine differs from the native pilot")
        put("app-local/" + name, data)
    put("evidence/" + APP_PROOF, read(artifact, APP_PROOF, 256 * 1024))
    return "HOSTED_QA_ONLY"


def extended_receipt(artifact, expected, source, tree):
    if artifact is None:
        require(expected is None, "Extended SHA requires its separate archive")
        return None
    require(expected and DIGEST.fullmatch(expected), "Extended archive requires an independently verified digest")
    with artifact.open("rb") as fp:
        require(fp.seek(0, 2) <= 64 * 1024**2 and digest(fp) == expected, "Extended archive digest mismatch")
        with ZipFile(fp) as archive:
            name = "native-scanner-four-lanes-v18.json"
            raw = read(archive, name, 1048576)
            proof = GATE["read_receipt"](archive, name)
        require(digest(fp) == expected, "Extended artifact changed during preflight")
    require(proof.get("schema") == "nexora.scanner-four-lanes.v18" and proof.get("status") == "PASS" and
            proof.get("sourceCommit") == source and proof.get("tree") == tree and proof.get("physicalAcceptance") is False,
            "Exact hosted four-lane receipt unavailable")
    data = proof.get("data")
    require(isinstance(data, list) and len(data) == 32 and all(isinstance(row, dict) for row in data),
            "Incomplete hosted four-lane frame evidence")
    orders = ["ABCD", "BCDA", "CDAB", "DABC"] * 2
    for n, order in enumerate(orders, 1):
        for k, lane in enumerate(order):
            row = data[(n - 1) * 4 + k]
            require(row.get("lane") == lane and row.get("round") == n and row.get("order") == order and
                    type(row.get("count")) is int and row["count"] == 520 and row.get("payloadBytes") == 520 * 28 and
                    isinstance(row.get("planSha256"), str) and DIGEST.fullmatch(row["planSha256"]) and
                    all(type(row.get(key)) is int and row[key] > 0 for key in ("scanNs", "requestToCompleteFrameNs", "verifyNs")),
                    "Hosted four-lane scope, frame, timing or order is invalid")
    require(len({row["planSha256"] for row in data}) == 1, "Hosted four-lane plans disagree")
    return raw


def kit(repo, v17, artifact, artifact_sha256, run, artifact_id, base, source, tested, extended, extended_sha256, output):
    require(source != V17_HEAD and type(run) is int and 0 < run <= 2**63 - 1 and
            type(artifact_id) is int and 0 < artifact_id <= 2**63 - 1, "Invalid new build or authenticated Actions identifiers")
    preflight = GATE["verify"](repo, artifact, artifact_sha256, base, source, tested)
    tree = preflight["sourceTree"]
    require(tree != V17_TREE, "Unchanged V17 tree is not a new kit")
    ext = extended_receipt(extended, extended_sha256, source, tree)
    with (v17.open("rb") as frozen, artifact.open("rb") as windows,
          tempfile.TemporaryFile() as inherited, tempfile.TemporaryFile() as packed):
        require(digest(frozen) == V17_SHA, "Immutable V17 outer payload mismatch")
        require(digest(windows) == artifact_sha256, "Hosted payload changed after source check")
        with ZipFile(frozen) as baseline, ZipFile(windows) as hosted:
            require(baseline.getinfo(PROGRAMS17).file_size <= MAX_PROGRAM_BYTES, "Invalid baseline programs archive size")
            with baseline.open(PROGRAMS17) as fp:
                shutil.copyfileobj(fp, inherited, 1024**2)
            require(digest(inherited) == V17_PROGRAMS_SHA, "Immutable V17 programs archive mismatch")
            provenance = GATE["read_receipt"](hosted, "BUILD_PROVENANCE.json")
            proof = GATE["read_receipt"](hosted, "native-pilot-proof.json")
            require(proof.get("test") == "success" and proof.get("ownerHardware") is False and
                    proof.get("compiledCommit") == source and proof.get("testedCommit") == tested and
                    proof.get("target") == "x86_64-pc-windows-msvc", "Exact successful native pilot proof unavailable")
            files = {f["path"]: f for f in provenance["files"]}
            require(len(files) == len(provenance["files"]), "Duplicate hosted binary provenance")
            rows, seen, directories = {}, set(), {}
            total = 0
            with ZipFile(packed, "w") as programs, ZipFile(inherited) as old_programs:
                def put(name, data):
                    nonlocal total
                    require(valid_name(name) and name.lower() not in seen and len(rows) < 4095 and data,
                            f"Invalid or colliding payload member: {name}")
                    total += len(data)
                    require(total <= MAX_PROGRAM_BYTES and len(data) <= 256 * 1024**2, "Payload exceeds Windows verifier limits")
                    parts = name.split("/")
                    for i in range(1, len(parts)):
                        directory = "/".join(parts[:i]); key = directory.lower()
                        require(key not in seen and directories.setdefault(key, directory) == directory, "Payload directory collision")
                    require(name.lower() not in directories, "Payload file and directory collide")
                    seen.add(name.lower()); rows[name] = sha(data)
                    add_bytes(programs, name, data)

                frozen_manifest = read(old_programs, "SHA256SUMS.txt", 524288)
                require(sha(frozen_manifest) == V17_MANIFEST_SHA, "Immutable V17 manifest mismatch")
                runtime_rows = {line[66:]: line[:64] for line in frozen_manifest.decode("ascii").splitlines()
                                if line[66:].startswith("runtime/")}
                require(RUNTIME_REQUIRED <= runtime_rows.keys() and len(runtime_rows) > 200, "Portable runtime closure incomplete")
                for name, checksum in sorted(runtime_rows.items()):
                    data = read(old_programs, name); require(sha(data) == checksum, "Inherited runtime member differs")
                    put(name, data)

                for path, target in [("managed-wpf-probe/" + n, "candidate/" + n) for n in CORE] + [(n, "probes/" + n) for n in PROBES]:
                    require(path in files, f"Missing candidate provenance: {path}")
                    row = files[path]; data = read(hosted, "native-pilot-binaries/" + path)
                    require(len(data) == row["bytes"] and sha(data) == row["sha256"], f"Invalid candidate bytes: {path}")
                    if target in ("candidate/Nexora.dll", "candidate/Nexora.Core.dll"):
                        require(source.encode() in data, "Mixed embedded source version")
                    pin_key = {"candidate/Nexora.dll": "studioSha256", "candidate/native-runtime/nexora-host.exe": "hostSha256",
                               "candidate/native-pilot/nexora_native_ffi.dll": "nativeSha256", "probes/gpu_snapshot.exe": "gpuSha256",
                               "probes/snapshot_series.exe": "seriesSha256"}.get(target)
                    if pin_key:
                        require(sha(data) == proof.get(pin_key), f"Candidate disagrees with pilot proof: {path}")
                    put(target, data)

                lab_name = "nexora-cleanup-owned-qa.exe"
                require(lab_name in files, "Exact isolated Native Executor fixture is absent")
                lab = read(hosted, "native-pilot-binaries/" + lab_name)
                require(len(lab) == files[lab_name]["bytes"] and sha(lab) == files[lab_name]["sha256"],
                        "Native Executor fixture differs from candidate provenance")
                put("lab/" + lab_name, lab)
                app_local = read_app_local(hosted, source, tree, put, files)
                for name in ("source-identity.json", "BUILD_PROVENANCE.json", "native-pilot-proof.json"):
                    put("evidence/" + name, read(hosted, name, 2 * 1024**2))
                put("evidence/QA_GIT_PROVENANCE.json", json_bytes(preflight))
                if ext is not None:
                    put("evidence/native-scanner-four-lanes-v18.json", ext)
                for name in TOOLS:
                    put(name, at_git(repo, source, name))
                for name, value in (("BUILD_SOURCE.txt",source),("BUILD_TREE.txt",tree),("RUNNER_EDITION.txt","18")):
                    put(name, (value + "\n").encode())
                m = manifest(rows)
                add_bytes(programs, "SHA256SUMS.txt", m)
        require(digest(windows) == artifact_sha256 and digest(frozen) == V17_SHA, "Input changed during packaging")
        packed.seek(0)
        with ZipFile(packed) as check:
            readback(check, rows)
        size = packed.seek(0, 2)
        programs_sha = digest(packed)
        pin = dict(schema="nexora.physical.qa.v18", sourceCommit=source, sourceTree=tree, testedCommit=tested, baseCommit=base,
                   runnerEdition=18, runnerBytes=size, runnerZipSha256=programs_sha, runnerManifestSha256=sha(m),
                   run=run, artifactId=artifact_id, artifactSha256=artifact_sha256, extendedArtifactSha256=extended_sha256,
                   v17Sha256=V17_SHA, v17ProgramsSha256=V17_PROGRAMS_SHA, v17ManifestSha256=V17_MANIFEST_SHA,
                   appLocalTrayScope=app_local, fourLaneScope="HOSTED_QA_ONLY" if ext is not None else "NOT_INCLUDED",
                   physicalStatus="NOT_RUN", publisherSignature=False)
        leaves = {"BUILD_IDENTITY.json": json_bytes(pin), "README.md": at_git(repo, source, "setup/physical-v18/BUNDLE.md"),
                  "Start-NexoraV18PhysicalQA.ps1": at_git(repo, source, "setup/physical-v18/Start-NexoraV18PhysicalQA.ps1"),
                  "NexoraPhysicalPackage.ps1": at_git(repo, source, "setup/physical-v15/NexoraPhysicalPackage.ps1")}
        hashes = {name: sha(data) for name, data in leaves.items()} | {V17: V17_SHA, PROGRAMS18: programs_sha}
        require(set(hashes) == OUTER, "Outer delivery layout is inconsistent")
        # Validate and read back a temporary sibling before promoting it without overwrite.
        with tempfile.TemporaryDirectory(prefix="nexora-v18-package-", dir=output.parent) as tmp:
            intermediate = Path(tmp) / "verified.zip"
            with ZipFile(intermediate, "x") as full:
                for name, data in sorted(leaves.items()):
                    add_bytes(full, name, data)
                add_stream(full, V17, frozen)
                add_stream(full, PROGRAMS18, packed)
                add_bytes(full, "SHA256SUMS.txt", manifest(hashes))
            with ZipFile(intermediate) as full:
                readback(full, hashes)
            original = intermediate.stat().st_size
            with intermediate.open("rb") as fp:
                checked = digest(fp)
            import os
            os.link(intermediate, output)  # Atomic no-overwrite publication to the local delivery path only.
    return dict(sha256=checked, bytes=original, commit=source, tree=tree, payloadFiles=len(rows),
                v17Unchanged=True, appLocalTrayScope=app_local, physicalStatus="NOT_RUN")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("repo", "v17", "artifact", "output"):
        parser.add_argument("--" + name, required=True, type=Path)
    parser.add_argument("--extended", type=Path)
    parser.add_argument("--extended-sha256")
    for name in ("artifact-sha256", "base", "source", "tested"):
        parser.add_argument("--" + name, required=True)
    for name in ("run", "artifact-id"):
        parser.add_argument("--" + name, type=int, required=True)
    try:
        print(json.dumps(kit(**vars(parser.parse_args())), indent=2, sort_keys=True))
    except (ValueError, KeyError, TypeError, OSError, BadZipFile, subprocess.SubprocessError) as error:
        parser.exit(2, f"BLOCKED: {error}\n")


if __name__ == "__main__":
    main()
