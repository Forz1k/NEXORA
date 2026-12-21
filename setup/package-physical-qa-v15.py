#!/usr/bin/env python3
"""Build a self-contained V15 physical QA kit around the untouched exact Runner ZIP."""

import argparse
import hashlib
import json
from pathlib import Path
import re
import shutil
import stat
from zipfile import ZIP_DEFLATED, ZIP_STORED, ZipFile, ZipInfo

HERE = Path(__file__).resolve().parent / "physical-v15"
RUNNER_NAME = "NEXORA_Interactive_QA_Runner_V8.zip"
MANIFEST = "SHA256SUMS.txt"
CLEANUP_NAME = "nexora-cleanup-owned-qa.exe"
KIT_FILES = ("Start-NexoraV15PhysicalQA.ps1", "NexoraPhysicalPackage.ps1",
             "RUNNER_REQUIRED.txt", "README.md")


def sha(stream):
    return hashlib.file_digest(stream, "sha256").hexdigest()


def check_name(name):
    if len(name) > 220 or not re.fullmatch(r"[A-Za-z0-9._ -]+(?:/[A-Za-z0-9._ -]+)*", name):
        raise ValueError(f"Unsafe package path {name!r}")
    for part in name.split("/"):
        if (len(part) > 100 or part.endswith((".", " "))
                or re.match(r"(?i)^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9]) *(?:[.]|$)", part)):
            raise ValueError(f"Unsafe package path segment {part!r}")


def small(archive, infos, name, limit):
    if name not in infos or not 0 < infos[name].file_size <= limit:
        raise ValueError(f"Missing or oversize metadata {name}")
    return archive.read(infos[name])


def inspect(source, runner_sha, commit, tree, required):
    source.seek(0, 2)
    size = source.tell()
    source.seek(0)
    if not 0 < size <= 768 * 1024**2 or sha(source) != runner_sha:
        raise ValueError("Untouched Runner ZIP failed its delivery SHA")
    source.seek(0)
    with ZipFile(source) as archive:
        members = archive.infolist()
        if not 2 <= len(members) <= 4096:
            raise ValueError("Unexpected ZIP entry count")
        infos, prefixes, folded = {}, {}, set()
        total = 0
        for member in members:
            name = member.filename
            check_name(name)
            if (member.orig_filename != name or name.lower() in folded or member.is_dir()
                    or member.flag_bits & 1 or member.external_attr & 0x410
                    or stat.S_IFMT(member.external_attr >> 16) not in (0, stat.S_IFREG)):
                raise ValueError("Duplicate or non-regular ZIP entry")
            folded.add(name.lower())
            infos[name] = member
            for index in (m.start() for m in re.finditer("/", name)):
                prefix = name[:index]
                if prefixes.setdefault(prefix.lower(), prefix) != prefix:
                    raise ValueError("Conflicting ZIP directory casing")
            total += member.file_size
            if not 0 < member.file_size <= 256 * 1024**2 or total > 1024**3:
                raise ValueError("ZIP file exceeds allowed unpacked sizes")
        if folded.intersection(prefixes):
            raise ValueError("ZIP file/directory collision")
        manifest_raw = small(archive, infos, MANIFEST, 524_288)
        listed = {}
        for line in manifest_raw.decode("ascii").rstrip("\n").split("\n"):
            match = re.fullmatch(r"([a-f0-9]{64})  (.+)", line)
            if not match:
                raise ValueError("Malformed manifest file")
            digest, name = match.groups()
            check_name(name)
            if name in listed or name == MANIFEST:
                raise ValueError("Duplicate or recursive manifest entry")
            listed[name] = digest
        if set(listed) != (infos.keys() - {MANIFEST}):
            raise ValueError("Runner ZIP and manifest must contain exactly the same files")
        missing = sorted(set(required) - listed.keys())
        if missing:
            raise ValueError(f"Missing portable Runner dependencies: {', '.join(missing)}")
        for name, digest in listed.items():
            with archive.open(infos[name]) as entry:
                if sha(entry) != digest:
                    raise ValueError(f"ZIP member hash mismatch: {name}")
        for name, expected in (("BUILD_SOURCE.txt", commit), ("BUILD_TREE.txt", tree),
                               ("RUNNER_EDITION.txt", "8")):
            if small(archive, infos, name, 64).decode("ascii").strip() != expected:
                raise ValueError(f"Runner provenance mismatch: {name}")
        proof = json.loads(small(archive, infos, "NATIVE_SMOKE_PROOF.json", 16384))
        if (proof.get("compiledCommit") != commit or proof.get("target") != "x86_64-pc-windows-msvc"
                or proof.get("test") != "success" or proof.get("ownerHardware") is not False
                or proof.get("benchCRT") != "static"
                or any(proof.get(key) is not True for key in ("namedRuntimeV13", "namedRuntimeLifecycleV13",
                                                             "namedRuntimeHeadlessV14"))
                or any(proof.get(key) != listed[name] for key, name in (
                    ("hostSha256", "nexora-host.exe"), ("hostSha256", "native-smoke/native-runtime/nexora-host.exe"),
                    ("studioSha256", "native-smoke/Nexora.dll"), ("gpuSha256", "gpu_snapshot.exe"),
                    ("nativeSha256", "native-smoke/native-pilot/nexora_native_ffi.dll")))):
            raise ValueError("Required exact Windows portable binary proof missing or inconsistent")
    source.seek(0)
    return {
        "schema": "nexora.physical.qa.v15", "sourceCommit": commit, "sourceTree": tree,
        "runnerZipSha256": runner_sha, "runnerManifestSha256": hashlib.sha256(manifest_raw).hexdigest(),
        "runnerEdition": 8, "runnerBytes": size,
    }


def cleanup_fixture(binary, provenance, commit, tree):
    raw = provenance.read_bytes()
    if not 0 < len(raw) <= 2 * 1024**2:
        raise ValueError("Invalid hosted provenance size")
    record = json.loads(raw.decode("utf-8-sig"))
    identity = record["source"]
    if (identity.get("sourceCommit") != commit or identity.get("sourceTree") != tree
            or identity.get("sourceTreeVerifiedByCheckout") is not True
            or identity.get("treesEquivalent") is not True or record.get("physicalAcceptance") is not False):
        raise ValueError("Optional native fixture lacks matching exact hosted source provenance")
    if not 0 < binary.stat().st_size <= 16 * 1024**2:
        raise ValueError("Invalid owned test executable size")
    data = binary.read_bytes()
    off = int.from_bytes(data[60:64], "little")
    if data[:2] != b"MZ" or not 64 <= off <= len(data) - 6 or data[off:off+6] != b"PE\0\0\x64\x86":
        raise ValueError("Owned cleanup fixture must be the exact x64 test executable")
    entries = [item for item in record["files"] if item.get("path") == CLEANUP_NAME]
    digest = hashlib.sha256(data).hexdigest()
    if len(entries) != 1 or entries[0].get("sha256") != digest or entries[0].get("bytes") != len(data):
        raise ValueError("Owned cleanup test executable does not match hosted provenance")
    return data, raw, digest


def info(name, compression=ZIP_DEFLATED):
    item = ZipInfo(name, (1980, 1, 1, 0, 0, 0))
    item.compress_type = compression
    item.external_attr = (stat.S_IFREG | 0o644) << 16
    return item


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--runner", required=True, type=Path)
    parser.add_argument("--runner-sha256", required=True)
    parser.add_argument("--commit", required=True)
    parser.add_argument("--tree", required=True)
    parser.add_argument("--output", required=True, type=Path)
    parser.add_argument("--cleanup-fixture", type=Path, help="Optional exact-hosted lab-only owned cleanup test executable")
    parser.add_argument("--build-provenance", type=Path, help="Required exact Windows BUILD_PROVENANCE.json for the optional fixture")
    args = parser.parse_args()
    if bool(args.cleanup_fixture) != bool(args.build_provenance):
        parser.error("Provide both optional cleanup fixture and its exact hosted provenance, or neither")
    if not (re.fullmatch(r"[a-f0-9]{64}", args.runner_sha256)
            and all(re.fullmatch(r"[a-f0-9]{40}", x) for x in (args.commit, args.tree))):
        parser.error("Supply exact lowercase SHA-256 and full Git source/tree pins")
    required = (HERE / "RUNNER_REQUIRED.txt").read_text(encoding="ascii").splitlines()
    payload = {name: (HERE / name).read_bytes() for name in KIT_FILES}
    with args.runner.open("rb") as source:
        pin = inspect(source, args.runner_sha256, args.commit, args.tree, required)
        if args.cleanup_fixture:
            data, provenance, digest = cleanup_fixture(args.cleanup_fixture, args.build_provenance, args.commit, args.tree)
            payload[CLEANUP_NAME] = data
            payload["BUILD_PROVENANCE.json"] = provenance
            pin["cleanupFixtureSha256"] = digest
        payload["EXPECTED_BUILD.json"] = (json.dumps(pin, indent=2, sort_keys=True) + "\n").encode()
        outer_lines = {name: hashlib.sha256(blob).hexdigest() for name, blob in payload.items()}
        outer_lines[RUNNER_NAME] = args.runner_sha256
        payload[MANIFEST] = "".join(f"{digest}  {name}\n" for name, digest in sorted(outer_lines.items())).encode("ascii")
        with ZipFile(args.output, "x") as archive:
            for name, blob in sorted(payload.items()):
                archive.writestr(info(name), blob)
            with archive.open(info(RUNNER_NAME, ZIP_STORED), "w") as nested:
                shutil.copyfileobj(source, nested, length=1024**2)
    with ZipFile(args.output) as after:
        if set(after.namelist()) != payload.keys() | {RUNNER_NAME}:
            raise ValueError("Outer ZIP is not closed-world")
        for name, data in payload.items():
            if after.read(name) != data:
                raise ValueError(f"Outer file did not round-trip: {name}")
        with after.open(RUNNER_NAME) as nested:
            if sha(nested) != args.runner_sha256:
                raise ValueError("Nested archive did not round-trip unchanged")
    with args.output.open("rb") as outer:
        print(json.dumps({**pin, "bundleSha256": sha(outer), "bundleBytes": args.output.stat().st_size},
                         indent=2, sort_keys=True))


if __name__ == "__main__":
    main()
