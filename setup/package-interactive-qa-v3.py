#!/usr/bin/env python3
"""Build portable V3 through V8 QA using pinned redistributables and exact-source binaries."""

from argparse import ArgumentParser
import hashlib
import json
from pathlib import Path, PurePosixPath
import re
import runpy
import stat
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo

BASE_SHA256 = "7832c90dbde53c21c32427eed95c2031c3528e3bbfb7f31c2cb5ad2753e4f96f"
PM_SHA256 = "809c339627136cb618b1c702a330045614d90bed42a9a4c74f0d817d8142845a"
CLIPS = {"1920x1080-30.mp4", "1920x1080-60.mp4", "2560x1440-30.mp4", "2560x1440-60.mp4"}
REDISTRIBUTABLES = {"dotnet.exe", "pm261.exe", "LICENSE.txt", "ThirdPartyNotices.txt", "PresentMon-LICENSE.txt"} | CLIPS
RUNNER = "Nexora.VideoQa.V3"
ASSEMBLIES = {RUNNER + suffix for suffix in (".dll", ".deps.json", ".runtimeconfig.json")} | {
    "Nexora.dll", "Nexora.Core.dll",
}
SCRIPTS = {"Start-Video-QA.cmd", "Run-Video-QA.ps1"}
PILOT_MANAGED = {"Nexora.NativePilotBench" + suffix for suffix in (".dll", ".deps.json", ".runtimeconfig.json")}
PILOT_BIN = "nexora-bench.exe"
CHILD_HELPER = "Invoke-NexoraQaChild.ps1"
V5_SCRIPTS = ("Run-NexoraQaSuite.ps1", "Test-NexoraQaHost.ps1")
SMOKE_FILES = (
    "Nexora.dll", "Nexora.Core.dll", "Nexora.deps.json", "Nexora.runtimeconfig.json",
    "native-pilot/nexora_native_ffi.dll",
)


def sha(data):
    return hashlib.sha256(data).hexdigest()


def allowed_input(rel):
    return rel in REDISTRIBUTABLES or rel.startswith((
        "host/fxr/10.0.15/",
        "shared/Microsoft.NETCore.App/10.0.15/",
        "shared/Microsoft.WindowsDesktop.App/10.0.15/",
    ))


def safe_relative(rel):
    p = PurePosixPath(rel)
    return (p.parts and str(p) == rel and not p.is_absolute()
            and all(re.fullmatch(r"[A-Za-z0-9._ -]+", x) and
                    x not in {".", ".."} and not x.endswith((".", " "))
                    and not re.fullmatch(r"(?i:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])",
                                         x.split(".", 1)[0]) for x in p.parts))


def load_base(archive):
    with archive.open("rb") as f:
        if hashlib.file_digest(f, "sha256").hexdigest() != BASE_SHA256:
            raise ValueError("Unexpected V2 archive; use the independently checked original V2 package.")
    payload = {}
    seen = set()
    with ZipFile(archive) as z:
        for i in z.infolist():
            if i.is_dir():
                continue
            n = i.filename
            if not safe_relative(n) or stat.S_ISLNK(i.external_attr >> 16) or n.casefold() in seen:
                raise ValueError(f"Unsafe or duplicate package path: {n}")
            seen.add(n.casefold())
            if allowed_input(n):
                payload[n] = z.read(i)
    for required in REDISTRIBUTABLES | {
        "host/fxr/10.0.15/hostfxr.dll",
        "shared/Microsoft.NETCore.App/10.0.15/coreclr.dll",
        "shared/Microsoft.WindowsDesktop.App/10.0.15/PresentationFramework.dll",
    }:
        if required not in payload:
            raise ValueError(f"V2 dependency missing: {required}")
    if sha(payload["pm261.exe"]) != PM_SHA256:
        raise ValueError("Unexpected PresentMon binary.")
    return payload


def require_windows_x64(data, detail):
    off = int.from_bytes(data[60:64], "little")
    if data[:2] != b"MZ" or not 64 <= off <= len(data) - 6 or data[off:off+6] != b"PE\0\0\x64\x86":
        raise ValueError(f"{detail} requires a Windows x64 binary.")


def add_v5(payload, src, args):
    for name in V5_SCRIPTS:
        payload[name] = (src / name).read_bytes()
    payload[CHILD_HELPER] = (src.parent / "native-pilot-bench" / CHILD_HELPER).read_bytes()
    if not (args.native_host or args.native_smoke_studio or args.native_telemetry_series or args.native_gpu):
        return
    proof = json.loads(args.native_smoke_proof.read_text(encoding="utf-8-sig"))
    if (proof.get("compiledCommit"), proof.get("target"), proof.get("test"), proof.get("ownerHardware")) != (
        args.commit, "x86_64-pc-windows-msvc", "success", False
    ):
        raise ValueError("V5 smoke binaries require successful exact-source hosted Windows proof.")
    if args.native_host:
        host = args.native_host.read_bytes()
        require_windows_x64(host, "Native Host")
        if proof.get("hostSha256") != sha(host) or proof.get("benchCRT") != "static":
            raise ValueError("Native Host is not the verified portable build.")
        payload["nexora-host.exe"] = host
    if args.native_smoke_studio:
        for name in SMOKE_FILES:
            data = (args.native_smoke_studio / name).read_bytes()
            if not data:
                raise ValueError(f"Missing WPF smoke file: {name}")
            payload["native-smoke/" + name] = data
        app = payload["native-smoke/Nexora.dll"]
        core = payload["native-smoke/Nexora.Core.dll"]
        ffi = payload["native-smoke/native-pilot/nexora_native_ffi.dll"]
        if args.commit.encode("ascii") not in app or args.commit.encode("ascii") not in core:
            raise ValueError("The WPF smoke assemblies do not carry the declared source identity.")
        require_windows_x64(ffi, "Native scanner FFI")
        if proof.get("studioSha256") != sha(app) or proof.get("nativeSha256") != sha(ffi):
            raise ValueError("The WPF/FFI binary does not match hosted proof.")
        if sha(core) != sha(payload["Nexora.Core.dll"]):
            raise ValueError("The WPF smoke and portable Runner do not share the exact C# Core.")
    if (args.runner_v7 or args.runner_v8) and proof.get("namedRuntimeV13") is True:
        if not (args.native_host and args.native_smoke_studio):
            raise ValueError("Named Runtime proof requires both exact published Studio and portable Host.")
        packaged_runtime = args.native_smoke_studio / "native-runtime" / "nexora-host.exe"
        if not packaged_runtime.is_file():
            raise ValueError("The exact published Studio did not include its digest-bound Runtime.")
        host_copy = packaged_runtime.read_bytes()
        if sha(host_copy) != proof.get("hostSha256") or host_copy != payload["nexora-host.exe"]:
            raise ValueError("Published Studio and exact portable Runtime disagree.")
        payload["native-smoke/native-runtime/nexora-host.exe"] = host_copy
        if proof.get("namedRuntimeLifecycleV13") is True:
            fixture = src.parent / "native-pilot-bench" / "Test-NexoraNamedRuntimeLifecycle.ps1"
            payload[fixture.name] = fixture.read_bytes()
        if args.runner_v8 and proof.get("namedRuntimeHeadlessV14") is True:
            for name in ("Test-NexoraRuntimeV14Soak.ps1", "Read-NexoraRuntimeV14Transcript.ps1"):
                fixture = src.parent / "native-pilot-bench" / name
                payload[fixture.name] = fixture.read_bytes()
    # Only product evidence is needed in the package, not arbitrary job logs or files.
    retained = ("compiledCommit", "target", "test", "ownerHardware", "benchCRT",
                "hostSha256", "studioSha256", "nativeSha256", "testedCommit", "gpuSha256", "namedRuntimeV13", "namedRuntimeLifecycleV13", "namedRuntimeHeadlessV14")
    payload["NATIVE_SMOKE_PROOF.json"] = (json.dumps(
        {name: proof[name] for name in retained if name in proof}, indent=2, sort_keys=True
    ) + "\n").encode("utf-8")


def main():
    parser = ArgumentParser(description=__doc__)
    parser.add_argument("--v2", type=Path, required=True, help="Verified V2 package, not its unpacked directory")
    parser.add_argument("--binaries", type=Path, required=True, help="Fresh V3 build output directory")
    parser.add_argument("--commit", required=True, help="Exact SourceRevisionId used to build V3")
    parser.add_argument("--tree", required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--native-pilot-managed", type=Path, help="Fresh managed native-pilot build directory")
    parser.add_argument("--native-pilot-rust", type=Path, help="Fresh x64 Windows release nexora-bench.exe")
    parser.add_argument("--native-pilot-corpus", type=Path, help="Exact source diagnostic parity TSV")
    edition = parser.add_mutually_exclusive_group()
    edition.add_argument("--runner-v5", action="store_true", help="Include the V5 safe suite")
    edition.add_argument("--runner-v6", action="store_true", help="Include the V6 safe suite and identity stamp")
    edition.add_argument("--runner-v7", action="store_true", help="Include the V7 safe suite/telemetry and identity stamp")
    edition.add_argument("--runner-v8", action="store_true", help="Include V8 with opt-in hour-long headless Runtime QA")
    parser.add_argument("--native-host", type=Path, help="Verified statically linked Windows Host")
    parser.add_argument("--native-smoke-studio", type=Path, help="Verified Windows WPF native QA publish directory")
    parser.add_argument("--native-smoke-proof", type=Path, help="Successful exact-source CI proof for supplied smoke binaries")
    parser.add_argument("--native-telemetry-series",type=Path,help="Exact V12 Windows telemetry workload from verified CI")
    parser.add_argument("--native-gpu", type=Path, help="Exact optional V13 GPU snapshot probe from verified CI")
    args = parser.parse_args()
    optional = bool(args.native_host or args.native_smoke_studio or args.native_telemetry_series or args.native_gpu)
    if optional != bool(args.native_smoke_proof) or (optional and not (args.runner_v5 or args.runner_v6 or args.runner_v7 or args.runner_v8)):
        parser.error("Provide a portable runner edition and matching --native-smoke-proof for optional smoke binaries.")
    if args.native_gpu and not (args.runner_v7 or args.runner_v8):
        parser.error("The optional native GPU snapshot requires V7 or V8.")
    pilot = (args.native_pilot_managed, args.native_pilot_rust, args.native_pilot_corpus)
    if any(pilot) and not all(pilot):
        parser.error("Provide all three native-pilot paths, or none for V3.")
    if any(not re.fullmatch(r"[a-f0-9]{40}", x) for x in (args.commit, args.tree)):
        parser.error("Provide full lowercase Git SHA values.")
    payload = load_base(args.v2)
    src = Path(__file__).resolve().parent / "interactive-video-qa-v2"
    for name in sorted(ASSEMBLIES | SCRIPTS):
        data = ((src if name in SCRIPTS else args.binaries) / name).read_bytes()
        if not data:
            raise ValueError(f"Missing package content: {name}")
        payload[name] = data
    # Fresh clean build only: all three assemblies must carry the declared source ID.
    # This is a mix-up check, not an authenticity claim. The runner additionally checks its metadata at execution.
    for name in (RUNNER + ".dll", "Nexora.dll", "Nexora.Core.dll"):
        if args.commit.encode("ascii") not in payload[name]:
            raise ValueError(f"{name} must come from the same clean build with the declared SourceRevisionId.")
    if all(pilot):
        for name in sorted(PILOT_MANAGED):
            payload[name] = (args.native_pilot_managed / name).read_bytes()
        if sha((args.native_pilot_managed / "Nexora.Core.dll").read_bytes()) != sha(payload["Nexora.Core.dll"]):
            raise ValueError("Native pilot and runner use a different Nexora.Core.dll.")
        payload[PILOT_BIN] = args.native_pilot_rust.read_bytes()
        data = payload[PILOT_BIN]
        require_windows_x64(data, "Native comparison runner")
        for name in ("Nexora.NativePilotBench.dll", PILOT_BIN):
            if args.commit.encode("ascii") not in payload[name]:
                raise ValueError(f"{name} must be built with the declared source commit.")
        corpus_name = "diagnostic-parity.tsv"
        payload[corpus_name] = args.native_pilot_corpus.read_bytes()
        if not payload[corpus_name].startswith(b"case\tformat\texpected\tfilename\tpayload_hex"):
            raise ValueError("Native pilot corpus does not follow the expected TSV shape.")
        if payload[corpus_name] != (src.parent.parent / "native" / "crates" / "nexora-cleanup" /
                                    "fixtures" / corpus_name).read_bytes():
            raise ValueError("Native pilot corpus must exactly match the source fixture.")
        payload["Run-Native-Pilot.ps1"] = (src.parent / "native-pilot-bench" / "Run-Native-Pilot.ps1").read_bytes()
        payload["NATIVE_PILOT_README.md"] = (src.parent / "native-pilot-bench" / "README.md").read_bytes()
        payload[CHILD_HELPER] = (src.parent / "native-pilot-bench" / CHILD_HELPER).read_bytes()
    if args.runner_v5 or args.runner_v6 or args.runner_v7 or args.runner_v8:
        add_v5(payload, src, args)
    if args.runner_v6 or args.runner_v7 or args.runner_v8:
        payload["RUNNER_EDITION.txt"] = b"8\n" if args.runner_v8 else (b"7\n" if args.runner_v7 else b"6\n")
        if args.runner_v7 or args.runner_v8:
            payload["Test-NexoraV7Fixtures.ps1"] = (src / "Test-NexoraV7Fixtures.ps1").read_bytes()
        runtime_test = src / "Test-NexoraRuntimeV12.ps1"
        if args.native_host and runtime_test.is_file():
            payload[runtime_test.name] = runtime_test.read_bytes()
        bench = src.parent / "native-pilot-bench"
        runtime_series = bench / "Test-NexoraRuntimeV12Series.ps1"
        if args.native_host and runtime_series.is_file():
            payload[runtime_series.name] = runtime_series.read_bytes()
        physical = bench / "Measure-NexoraValidatorPhysical.ps1"
        if all(pilot) and physical.is_file():
            generator = runpy.run_path(str(bench / "v11" / "corpus.py"))
            mixed = generator["fixture_groups"]()["mixed"]
            if len(mixed) != 384:
                raise ValueError("The V6 standalone comparator requires the exact 384-case mixed corpus.")
            payload["physical-mixed-384.tsv"] = generator["serialized"](mixed)
            payload[physical.name] = physical.read_bytes()
    if args.native_telemetry_series:
        if not (args.runner_v6 or args.runner_v7 or args.runner_v8) or not args.native_smoke_proof:
            raise ValueError("V12 telemetry sampler requires V6 through V8 and exact smoke proof.")
        telemetry = args.native_telemetry_series.read_bytes()
        require_windows_x64(telemetry, "Native telemetry sampler")
        probe = json.loads(args.native_smoke_proof.read_text(encoding="utf-8-sig"))
        if probe.get("compiledCommit") != args.commit or probe.get("test") != "success" or probe.get("seriesSha256") != sha(telemetry):
            raise ValueError("Telemetry sampler does not match hosted proof.")
        if args.commit.encode("ascii") not in telemetry:
            raise ValueError("Telemetry sampler must embed the declared source.")
        payload["snapshot_series.exe"] = telemetry
    if args.native_gpu:
        gpu = args.native_gpu.read_bytes()
        require_windows_x64(gpu, "Native GPU snapshot")
        probe = json.loads(args.native_smoke_proof.read_text(encoding="utf-8-sig"))
        if probe.get("compiledCommit") != args.commit or probe.get("test") != "success" or probe.get("gpuSha256") != sha(gpu):
            raise ValueError("GPU snapshot does not match hosted proof.")
        if args.commit.encode("ascii") not in gpu:
            raise ValueError("GPU snapshot must embed the declared source.")
        payload["gpu_snapshot.exe"] = gpu
    payload["BUILD_SOURCE.txt"] = (args.commit + "\n").encode("ascii")
    payload["BUILD_TREE.txt"] = (args.tree + "\n").encode("ascii")
    readme = (src / "README.md").read_text(encoding="utf-8-sig")
    payload["README-QA.md"] = (readme + "\n\nExact source: https://github.com/Forz1k/NEXORA/tree/" + args.commit
        + "\nTree: " + args.tree
        + "\nSHA-256 detects mismatches; it does not authenticate a publisher.\n").encode("utf-8")
    ordered = sorted(payload, key=str.casefold)
    manifest = "".join(f"{sha(payload[n])}  {n}\n" for n in ordered).encode("ascii")
    payload["SHA256SUMS.txt"] = manifest
    with ZipFile(args.output, "x", ZIP_DEFLATED, compresslevel=4) as z:
        for name in (*ordered, "SHA256SUMS.txt"):
            info = ZipInfo(name, (1980, 1, 1, 0, 0, 0))
            info.compress_type = ZIP_DEFLATED
            info.external_attr = (stat.S_IFREG | 0o644) << 16
            z.writestr(info, payload[name], compress_type=ZIP_DEFLATED, compresslevel=4)
    with ZipFile(args.output) as z:
        if z.read("SHA256SUMS.txt") != manifest or any(sha(z.read(n)) != sha(payload[n]) for n in ordered):
            raise ValueError("ZIP round trip did not match the manifest.")
    print(f"{len(ordered)} verified files: {args.output}")


if __name__ == "__main__":
    main()
