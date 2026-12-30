"""Stage notices directly from exact lock-pinned Cargo package archives."""
import argparse
import hashlib
import json
import re
import tarfile
import tomllib
from pathlib import Path

EXPECTED = {
    "proc-macro2", "quote", "syn", "unicode-ident", "windows",
    "windows-collections", "windows-core", "windows-future",
    "windows-implement", "windows-interface", "windows-link",
    "windows-numerics", "windows-result", "windows-strings", "windows-threading",
}
REGISTRY = "registry+https://github.com/rust-lang/crates.io-index"


def sha(data):
    return hashlib.sha256(data).hexdigest()


def stage(lock, cache, destination):
    packages = [p for p in tomllib.loads(lock.read_text(encoding="utf-8"))["package"] if "source" in p]
    if len(packages) != len(EXPECTED) or {p["name"] for p in packages} != EXPECTED:
        raise ValueError("Review media registry dependency graph before packaging")
    verified = {}
    manifest = []
    for p in packages:
        name, version, checksum = p["name"], p["version"], p["checksum"]
        if p["source"] != REGISTRY or not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+", version) or not re.fullmatch(r"[0-9a-f]{64}", checksum):
            raise ValueError("Unexpected locked registry package")
        prefix = f"{name}-{version}"
        archives = sorted(cache.glob(f"*/{prefix}.crate"))
        if not archives:
            raise ValueError(f"Cargo archive missing: {prefix}")
        for archive in archives:
            if archive.stat().st_size > 128 * 1024 * 1024 or sha(archive.read_bytes()) != checksum:
                raise ValueError(f"Archive checksum mismatch: {prefix}")
        files = {}
        meta = None
        with tarfile.open(archives[0], "r:gz") as tar:
            for m in tar:
                path = m.name.split("/")
                if len(path) != 2 or path[0] != prefix:
                    continue
                leaf = path[1]
                if leaf != "Cargo.toml" and not re.fullmatch(r"(?:LICENSE|LICENCE|COPYRIGHT|NOTICE)(?:[-_.][A-Za-z0-9_.-]+)?", leaf, re.I):
                    continue
                if not m.isfile() or m.size > 1024 * 1024 or m.size == 0 or leaf.lower() in {k.lower() for k in files}:
                    raise ValueError(f"Invalid notice: {prefix}/{leaf}")
                with tar.extractfile(m) as f:
                    data = f.read()
                if leaf == "Cargo.toml":
                    if meta is not None:
                        raise ValueError(f"Duplicate Cargo manifest: {prefix}")
                    meta = tomllib.loads(data.decode("utf-8"))
                else:
                    files[leaf] = data
        if meta is None or meta["package"]["name"] != name or meta["package"]["version"] != version:
            raise ValueError(f"Wrong archive metadata: {prefix}")
        license_expr = meta["package"].get("license", "")
        tokens = re.findall(r"[A-Za-z0-9.-]+", license_expr)
        if not tokens or set(tokens) - {"MIT", "Apache-2.0", "Unicode-3.0", "OR", "AND"}:
            raise ValueError(f"Unreviewed license: {prefix}: {license_expr}")
        # Require the relevant full license text in the package, not just metadata.
        joined = b"\n".join(files.values()).lower()
        if ("MIT" in tokens and b"permission is hereby granted" not in joined or
                "Apache-2.0" in tokens and b"apache license" not in joined or
                "Unicode-3.0" in tokens and b"unicode" not in joined):
            raise ValueError(f"Required license text absent: {prefix}")
        verified[prefix] = files
        manifest.append({"name": name, "version": version, "registry": p["source"], "archiveSha256": checksum,
                         "license": license_expr, "purpose": "media Island locked dependency",
                         "notices": {k: sha(v) for k, v in sorted(files.items())}})
    destination.mkdir()
    for prefix, files in verified.items():
        target = destination / prefix
        target.mkdir()
        for leaf, data in files.items():
            with (target / leaf).open("xb") as f:
                f.write(data)
    (destination / "LOCKED_MEDIA_DEPENDENCIES.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    print(f"NEXORA_MEDIA_NOTICES=PASS;packages={len(manifest)};verified_archive_sha256=true")


if __name__ == "__main__":
    p = argparse.ArgumentParser(description=__doc__)
    for name in ("lock", "cache", "destination"):
        p.add_argument(name, type=Path)
    a = p.parse_args()
    stage(a.lock, a.cache, a.destination)
