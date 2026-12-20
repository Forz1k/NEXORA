#!/usr/bin/env python3
"""Build a portable V3 QA package with pinned V2 redistributables and fresh V3 binaries."""

from argparse import ArgumentParser
import hashlib
from pathlib import Path, PurePosixPath
import re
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
    args = parser.parse_args()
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
        pe_offset = int.from_bytes(data[60:64], "little")
        if data[:2] != b"MZ" or not 64 <= pe_offset <= len(data) - 6 or data[pe_offset:pe_offset+6] != b"PE\0\0\x64\x86":
            raise ValueError("Native pilot requires a Windows x64 executable.")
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
