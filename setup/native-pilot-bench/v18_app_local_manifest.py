"""Generate/verify the bounded Windows app-local tray closure on an owned publish directory."""

import argparse
import hashlib
import pathlib
import re
import stat

LEGACY = {"Nexora.exe", "Nexora.dll", "Nexora.Core.dll", "Nexora.deps.json", "Nexora.runtimeconfig.json"}
REQUIRED = {"hostfxr.dll", "hostpolicy.dll", "coreclr.dll", "PresentationFramework.dll", "native-runtime/nexora-host.exe"}
MANIFEST = "nexora-app-local.sha256"
HEADER = "NEXORA-APP-LOCAL-V1\n"
RESERVED = {"CON", "NUL", "PRN", "AUX"} | {p + str(i) for i in range(10) for p in ("COM", "LPT")}


def regular(path: pathlib.Path) -> int:
    st = path.lstat()
    if stat.S_ISLNK(st.st_mode) or getattr(st, "st_file_attributes", 0) & 0x400:
        raise ValueError(f"Not an ordinary package object: {path.name}")
    return st.st_mode


def make(root: pathlib.Path) -> bytes:
    if not stat.S_ISDIR(regular(root)):
        raise ValueError("Expected owned publish directory.")
    pending = [root]
    leaves = {}
    seen = set()
    total = 0
    directories = set()
    while pending:
        for path in pending.pop().iterdir():
            mode = regular(path)
            name = path.relative_to(root).as_posix()
            parts = name.split("/")
            if len(name) > 240 or len(parts) > 5 or any(
                not re.fullmatch(r"[a-zA-Z0-9_-][a-zA-Z0-9_.-]{0,99}", part)
                or part.endswith(".")
                or part.split(".")[0].upper() in RESERVED
                for part in parts
            ) or name.lower() in seen:
                raise ValueError("Invalid/conflicting path in app-local payload.")
            seen.add(name.lower())
            if stat.S_ISDIR(mode):
                directories.add(name)
                pending.append(path)
                if len(directories) > 128:
                    raise ValueError("Too many app-local directories.")
                continue
            if not stat.S_ISREG(mode):
                raise ValueError("Unexpected app-local non-file.")
            if name in LEGACY or name == MANIFEST:
                continue
            length = path.stat().st_size
            total += length
            if not 0 < length <= 64 * 1024**2 or total > 384 * 1024**2 or len(leaves) >= 1024:
                raise ValueError("App-local payload exceeds verified bounds.")
            with path.open("rb") as stream:
                leaves[name] = hashlib.file_digest(stream, "sha256").hexdigest()
    if not REQUIRED <= leaves.keys() or not {name.lower() for name in LEGACY} <= seen:
        raise ValueError("App-local or Studio binaries missing.")
    implied = {name[:i] for name in leaves for i, char in enumerate(name) if char == "/"}
    if directories != implied:
        raise ValueError("Unrepresented or empty app-local directory.")
    payload = (HEADER + "".join(f"{digest}  {name}\n" for name, digest in sorted(leaves.items()))).encode("ascii")
    if len(payload) > 256 * 1024:
        raise ValueError("App-local manifest exceeds verifier bound.")
    return payload


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("command", choices=["write", "verify"])
    parser.add_argument("publish", type=pathlib.Path)
    parser.add_argument("manifest", type=pathlib.Path)
    args = parser.parse_args()
    output = make(args.publish)
    if args.command == "write":
        with args.manifest.open("xb") as file:
            file.write(output)
    elif output != args.manifest.read_bytes():
        raise ValueError("Published app-local runtime changed after pinning.")


if __name__ == "__main__":
    main()
