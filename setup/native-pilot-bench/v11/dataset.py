"""Generate bounded synthetic files for read-only scanner QA; never delete existing files."""
import argparse
import json
import os
from pathlib import Path
import shutil
import stat
import tempfile

COUNTS = (10_000, 100_000, 1_000_000)
PER_FILE_RESERVE = 8192  # Data + common local-FS metadata planning allowance, not a measured quota.
DEFAULT_HEADROOM = 512 * 1024 * 1024


def allowed_parent(raw):
    parent = Path(os.path.abspath(raw))
    if os.name == "nt":
        # Gate remote/mapped/removable volumes without changing system or network state.
        from ctypes import windll
        if not parent.drive or parent.drive.startswith("\\\\") or windll.kernel32.GetDriveTypeW(str(parent.anchor)) != 3:
            raise ValueError("choose a private scratch directory on a fixed local volume")
    for p in (parent, *parent.parents):
        st = p.lstat()
        if not stat.S_ISDIR(st.st_mode) or stat.S_ISLNK(st.st_mode) or getattr(st, "st_file_attributes", 0) & 0x400:
            raise ValueError("scratch parent and ancestors must be plain directories, not reparse points")
    return parent


def payload(index):
    prefix = index.to_bytes(8, byteorder="little")
    return (prefix * (1 + index % 8))  # 8–64 bytes; total is intentionally small.


def require_headroom(path, floor):
    available = shutil.disk_usage(path).free
    if available < floor:
        raise ValueError(f"insufficient free space on scratch volume: need {floor} bytes; found {available}")


def create(parent, count, layout, allow_million=False, headroom=DEFAULT_HEADROOM):
    if count not in COUNTS or layout not in ("flat", "nested"):
        raise ValueError("invalid bounded file count or layout")
    if count == 1_000_000 and not allow_million:
        raise ValueError("one million files requires explicit --allow-million")
    if type(headroom) is not int or headroom < DEFAULT_HEADROOM:
        raise ValueError("cannot lower the minimum post-test headroom")
    parent = allowed_parent(parent)
    require_headroom(parent, headroom + PER_FILE_RESERVE * count)
    root = Path(tempfile.mkdtemp(prefix="nexora-v11-scanner-", dir=parent))
    print("Created isolated QA workspace:", root, flush=True)
    data = root / "data"
    data.mkdir()
    visits = count
    logical = 0
    for i in range(count):
        if i % 1024 == 0:
            require_headroom(root, headroom + PER_FILE_RESERVE * min(count - i, 1024))
        directory = data
        if layout == "nested":
            directory = data / f"диск-{i // 10_000:03d}" / f"block {i // 250:05d}"
            if i % 250 == 0:
                if i % 10_000 == 0:
                    directory.parent.mkdir()
                    visits += 1
                directory.mkdir()
                visits += 1
        value = payload(i)
        with (directory / f"test-{i:07d}.bin").open("xb") as f:
            f.write(value)
        logical += len(value)
    with (root / "expected.json").open("x", encoding="utf-8") as f:
        json.dump({"schema": "nexora.scanner-dataset.v11", "synthetic": True,
                   "data_directory": "data", "layout": layout, "files": count, "logical_bytes": logical,
                   "expected_visited_including_subdirectories": visits,
                   "scratch_reserve_estimate_bytes": PER_FILE_RESERVE * count,
                   "preparation_effect": "writes just completed; cache not independently cold",
                   "status": "DATASET_READY_NOT_A_BENCHMARK"}, f, indent=2)
        f.write("\n")
    return root


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--private-scratch-parent", type=Path, required=True,
                     help="existing private directory on a scratch drive; never use a shared writable folder")
    cli.add_argument("--files", type=int, choices=COUNTS, default=10_000)
    cli.add_argument("--layout", choices=("flat", "nested"), default="nested")
    cli.add_argument("--allow-million", action="store_true")
    args = cli.parse_args()
    path = create(args.private_scratch_parent, args.files, args.layout, args.allow_million)
    print("Dataset manifest:", path / "expected.json")
    print("Only when done, remove that dedicated dataset directory with your usual tool; no automatic deletion.")


if __name__ == "__main__":
    main()
