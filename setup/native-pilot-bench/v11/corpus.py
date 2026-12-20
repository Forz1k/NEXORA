"""Generate deterministic, synthetic V11 parity and timing corpora (no app data)."""
import argparse
import hashlib
import json
from pathlib import Path

HEADER = b"case\tformat\texpected\tfilename\tpayload_hex\n"
FORMATS = {
    "msbuild": (
        "MSBuild_pid-{pid}_{guid}.failure.txt",
        "UNHANDLED EXCEPTIONS FROM PROCESS {pid}:\n=====================\nSystem.Exception: synthetic\n",
        b"===================",
    ),
    "hotspot": (
        "hs_err_pid{pid}.log",
        "#\n# A fatal error has been detected by the Java Runtime Environment:\n# X, pid={pid}, tid=1\n# JRE version: Test\n",
        b"END.",
    ),
}
SIZES = {
    "256-511": (256, 257, 383, 511),
    "512-4096": (512, 1024, 4095, 4096),
    "4097-8192": (4097, 4128, 6144, 8192),
}


def row(kind, bucket, idx, target):
    pid = idx * 70003 + 11
    template, prefix, footer = FORMATS[kind]
    name = template.format(pid=pid, guid=f"{idx + target:032x}")
    header = prefix.format(pid=pid).encode("ascii")
    variant = idx % 8
    accepted = variant < 4
    if variant == 1:  # CRLF in the header, CRLF at EOF.
        header = header.replace(b"\n", b"\r\n")
    elif variant == 2:  # UTF-8 BOM.
        header = b"\xef\xbb\xbf" + header
    elif variant == 4:  # Recognizable body but wrong filename.
        name += ".bak"
    elif variant == 5:  # Correct filename, wrong PID in the mandatory header.
        header = prefix.format(pid=pid + 1).encode("ascii")
    elif variant == 6:  # Prefix damaged, including a binary NUL.
        header = b"\x00" + header[1:]
    elif variant == 7:  # Truncated terminal marker padded to the same target size.
        footer = b"?" + footer[1:]
    end = b"\n" + footer + (b"\r\n" if variant == 1 else b"\n")
    fill = (f"разбор №{idx} — λ🙂\n".encode() + b"\xff\xfe\n") if variant == 3 else f"fixture-{idx}: synthetic detail\n".encode()
    pad = target - len(header) - len(end)
    if pad < 0:
        raise ValueError("fixture cannot fit in requested size bucket")
    payload = header + (fill * (1 + pad // len(fill)))[:pad] + end
    return (kind + "-" + bucket + "-" + str(idx), kind, str(int(accepted)), name, payload.hex())


def serialized(rows):
    if not 4 <= len(rows) <= 512 or len({r[0] for r in rows}) != len(rows):
        raise ValueError("fixture size or unique identifiers")
    return HEADER + b"".join(("\t".join(r) + "\n").encode("ascii") for r in rows)


def fixture_groups():
    groups = {}
    for kind in FORMATS:
        for bucket, sizes in SIZES.items():
            # Same size distribution in every mutation class; no confounding with expected outcome.
            group = [row(kind, bucket, i, sizes[(i // 8) % len(sizes)]) for i in range(64)]
            groups[kind + "-" + bucket] = group
    # Round-robin to avoid arbitrarily benchmarking a fully sorted mixed corpus.
    return {"mixed": [r for positions in zip(*groups.values()) for r in positions], **groups}


def generate(parent):
    parent.mkdir(exist_ok=False)
    groups = {}
    for key, rows in fixture_groups().items():
        filename = key + ".tsv"
        payload = serialized(rows)
        with (parent / filename).open("xb") as f:
            f.write(payload)
        lengths = [len(r[4]) // 2 for r in rows]
        groups[key] = {
            "filename": filename, "sha256": hashlib.sha256(payload).hexdigest(),
            "format": rows[0][1] if key != "mixed" else "mixed",
            "case_count": len(rows), "expected_accepted": sum(r[2] == "1" for r in rows),
            "min_input_bytes": min(lengths), "max_input_bytes": max(lengths),
        }
    with (parent / "manifest.json").open("x", encoding="utf-8") as f:
        json.dump({"schema": "nexora.synthetic-parity.v11", "groups": groups}, f, indent=2)
        f.write("\n")


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("new_corpus_directory", type=Path)
    generate(cli.parse_args().new_corpus_directory)
