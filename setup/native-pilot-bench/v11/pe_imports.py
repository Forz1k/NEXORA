"""Check which native dependencies a portable x64 Windows Runner imports."""
import argparse
import json
from pathlib import Path
import struct


def libraries(path):
    if path.stat().st_size > 64 * 1024 * 1024:
        raise ValueError("unexpected PE size")
    data = path.read_bytes()

    def u16(o):
        return struct.unpack_from("<H", data, o)[0]

    def u32(o):
        return struct.unpack_from("<I", data, o)[0]

    if data[:2] != b"MZ" or len(data) < 64:
        raise ValueError("missing DOS header")
    pe = u32(60)
    if data[pe:pe+4] != b"PE\0\0" or u16(pe+4) != 0x8664:
        raise ValueError("expected an AMD64 PE")
    sections = u16(pe+6)
    opt_length = u16(pe+20)
    opt = pe+24
    if not 1 <= sections <= 96 or opt_length < 128 or u16(opt) != 0x20B or u32(opt+108) < 2:
        raise ValueError("expected a bounded PE32+ optional header")

    def position(rva):
        for i in range(sections):
            sec = opt + opt_length + 40*i
            va, n, raw = u32(sec+12), u32(sec+16), u32(sec+20)
            if va <= rva < va + n:
                offset = raw + rva - va
                limit = min(raw + n, len(data))
                if offset < limit:
                    return offset, limit
        raise ValueError("PE RVA outside file sections")

    result = set()
    for table, entry_size, name_field in ((1, 20, 12), (13, 32, 4)):
        if u32(opt+108) <= table or opt_length < 112 + 8*(table+1):
            continue
        rva, size = u32(opt+112+8*table), u32(opt+116+8*table)
        if not rva and not size:
            continue
        offset, limit = position(rva)
        table_end = offset + size
        if not entry_size <= size <= 64 * 1024 or table_end > limit:
            raise ValueError("invalid import table size")
        while offset + entry_size <= table_end:
            if not any(data[offset:offset+entry_size]):
                break
            if table == 13 and u32(offset) & 1 == 0:
                raise ValueError("unexpected legacy delay-load address")
            name, end = position(u32(offset + name_field))
            nul = data.find(b"\0", name, min(end, name+256))
            if nul <= name:
                raise ValueError("unterminated import name")
            result.add(data[name:nul].decode("ascii").lower())
            offset += entry_size
        else:
            raise ValueError("unterminated import table")
    if not result:
        raise ValueError("no PE imports found")
    return sorted(result)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("binaries", type=Path, nargs="+")
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    evidence = {p.name: libraries(p) for p in args.binaries}
    known = {"nexora-bench.exe","nexora-host.exe","nexora_native_ffi.dll"}
    if not known <= set(evidence) or set(evidence) - known - {"snapshot_series.exe", "gpu_snapshot.exe"} or len(evidence) != len(args.binaries):
        raise ValueError("unexpected or duplicate portable binary")
    denied = [item for path in evidence.values() for item in path
              if item.startswith(("vcruntime", "msvcp", "msvcr", "concrt", "api-ms-win-crt-"))]
    args.output.write_text(json.dumps({"runtimeDependencyGate": "FAILED" if denied else "PASS",
                                      "imports": evidence, "denied": denied}, indent=2) + "\n", encoding="utf-8")
    if denied:
        raise SystemExit("Portable binaries import a separate CRT: " + ", ".join(sorted(set(denied))))


if __name__ == "__main__":
    main()
