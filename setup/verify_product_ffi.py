"""Read-only, fail-closed check of our own Windows x64 product DLL's named export set."""
import struct
import sys
from pathlib import Path

EXPECTED = frozenset("""
nexora_abi_version nexora_observe_game_process_v1 nexora_preview_plan_next_v1
nexora_preview_plan_open_v1 nexora_rule_plan_open_v2 nexora_scan_cancel_v2
nexora_scan_close_v2 nexora_scan_next_v2 nexora_scan_open_v2 nexora_scan_v1
nexora_telemetry_v1 nexora_validate_asset_utf16_v2 nexora_validate_asset_v1 nexora_validate_batch_v1
""".split())


def verify(data):
    def require(ok):
        if not ok:
            raise ValueError("Invalid production FFI export table")

    def get(fmt, offset):
        require(0 <= offset <= len(data) - struct.calcsize("<" + fmt))
        return struct.unpack_from("<" + fmt, data, offset)

    require(64 <= len(data) <= 64 * 1024**2 and data[:2] == b"MZ")
    pe, = get("I", 60)
    require(data[pe:pe+4] == b"PE\0\0")
    machine, count, _, _, _, opt_size, flags = get("HHIIIHH", pe+4)
    opt = pe+24
    require(machine == 0x8664 and 0 < count <= 96 and flags & 0x2000 and opt_size >= 120)
    require(get("H", opt)[0] == 0x20b and get("I", opt+108)[0] >= 1)
    directory, size = get("II", opt+112)
    require(directory and size >= 40)
    sections = [get("IIII", opt+opt_size+40*i+8) for i in range(count)]

    def addr(rva, length):
        hits = [ptr+rva-va for vsize, va, raw, ptr in sections
                if va <= rva and rva+length <= va+min(vsize,raw) and ptr+raw <= len(data)]
        require(len(hits) == 1)
        return hits[0]

    exp = addr(directory, 40)
    nfunc, nname, funcs, names, ords = get("IIIII",exp+20)
    require(nfunc == nname == len(EXPECTED))
    found, indices = set(), set()
    for i in range(nname):
        name_rva, = get("I", addr(names+i*4,4))
        index, = get("H", addr(ords+i*2,2))
        require(index < nfunc and index not in indices)
        indices.add(index)
        function, = get("I", addr(funcs+index*4,4))
        require(function != 0 and not directory <= function < directory+size)
        addr(function,1)  # Only direct function RVAs, never forwarded exports.
        start = addr(name_rva,1)
        end = data.find(b"\0",start,start+96)
        require(end > start and addr(name_rva,end-start+1) == start)
        name = data[start:end].decode("ascii")
        require(name not in found)
        found.add(name)
    require(found == EXPECTED)


if __name__ == "__main__":
    path = Path(sys.argv[1])
    if not path.is_file() or path.stat().st_size > 64*1024**2:
        raise SystemExit("Unexpected product DLL")
    verify(path.read_bytes())
    print(f"PASS: x64 production DLL, {len(EXPECTED)} exact named direct exports, no owned-lab")
