"""Bounded decoder for the three exact owned 192x144 V57 WPF render receipts.

Only noninterlaced 8-bit RGB/RGBA PNG is admitted. No image rewriting,
dependency download, arbitrary fixture generation or screenshot substitution.
"""
from pathlib import Path
import struct
import sys
import zlib

SIGNATURE = b"\x89PNG\r\n\x1a\n"
NAMES = {"playlist-first.png", "playlist-video.png", "playlist-last.png"}
MAX_BYTES = 256 * 1024
WIDTH, HEIGHT = 192, 144


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


def paeth(a, b, c):
    p = a + b - c
    pa, pb, pc = abs(p-a), abs(p-b), abs(p-c)
    return a if pa <= pb and pa <= pc else b if pb <= pc else c


def verify(data, expected):
    require(45 <= len(data) <= MAX_BYTES and data[:8] == SIGNATURE, "PNG signature/size")
    pos, stride, channels, center = 8, 0, 0, None
    idat = bytearray()
    ended_idat = False
    while pos < len(data):
        require(pos + 12 <= len(data), "truncated PNG chunk")
        length, kind = struct.unpack_from(">I4s", data, pos)
        end = pos+12+length
        require(end <= len(data), "PNG chunk bound")
        body = data[pos+8:end-4]
        require(zlib.crc32(kind+body) == struct.unpack_from(">I", data, end-4)[0], "PNG chunk CRC")
        if pos == 8:
            require(kind == b"IHDR" and length == 13, "PNG IHDR")
            w, h, depth, color, compression, filtering, interlace = struct.unpack(">IIBBBBB", body)
            require((w,h,depth,compression,filtering,interlace) == (WIDTH,HEIGHT,8,0,0,0)
                    and color in (2,6), "fixed PNG geometry/format")
            channels = 3 if color == 2 else 4
            stride = WIDTH*channels
        elif kind == b"IDAT":
            require(not ended_idat, "noncontiguous PNG data")
            idat.extend(body)
        elif kind == b"IEND":
            require(length == 0 and end == len(data) and bool(idat), "PNG ending")
            break
        else:
            # The WPF encoder emits ancillary color/density metadata. No
            # unknown critical chunk, second IHDR or animated PNG is accepted.
            require(kind in (b"sRGB", b"gAMA", b"pHYs", b"cHRM"), "unexpected PNG chunk")
            if idat:
                ended_idat = True
        pos = end
    else:
        raise ValueError("missing PNG IEND")
    raw_len = HEIGHT*(stride+1)
    decoder = zlib.decompressobj()
    raw = decoder.decompress(idat,raw_len+1)
    require(len(raw) == raw_len and decoder.eof and not decoder.unconsumed_tail
            and not decoder.unused_data, "bounded complete PNG inflation")
    previous = bytearray(stride)
    for y in range(HEIGHT):
        start = y*(stride+1)
        mode = raw[start]
        require(mode <= 4, "PNG filter")
        row = bytearray(raw[start+1:start+1+stride])
        for x in range(stride) if mode else ():
            a = row[x-channels] if x >= channels else 0
            b = previous[x]
            c = previous[x-channels] if x >= channels else 0
            pred = a if mode == 1 else b if mode == 2 else (a+b)//2 if mode == 3 else paeth(a,b,c)
            row[x] = (row[x]+pred)&255
        if y == HEIGHT//2:
            offset = WIDTH//2*channels
            center = int.from_bytes(row[offset:offset+3],"big")
            require(channels == 3 or row[offset+3] == 255, "nonopaque PNG center")
        previous = row
    require(center == expected, "rendered PNG center does not match exact receipt")
    return center


def self_test():
    def chunk(kind, body):
        return struct.pack(">I",len(body))+kind+body+struct.pack(">I",zlib.crc32(kind+body))

    def make(rgb=0xff0000, w=WIDTH, h=HEIGHT, alpha=255, bad_filter=False, oversized=False):
        header = struct.pack(">IIBBBBB",w,h,8,6,0,0,0)
        pixel = rgb.to_bytes(3,"big")+bytes([alpha])
        rows = (bytes([5 if bad_filter else 0])+pixel*w)*h + (b"x" if oversized else b"")
        return SIGNATURE+chunk(b"IHDR",header)+chunk(b"IDAT",zlib.compress(rows))+chunk(b"IEND",b"")

    good = make()
    require(len(good)<1000 and verify(good,0xff0000)==0xff0000, "valid small owned-color fixture")
    invalid = [make(0x00ff00), make(w=193), good[:-1], good[:-1]+bytes([good[-1]^1]),
               make(alpha=127), make(bad_filter=True), make(oversized=True), good+b"x"]
    for bad in invalid:
        try:
            verify(bad,0xff0000)
        except (ValueError,zlib.error):
            continue
        raise RuntimeError("invalid test image accepted")
    print("NEXORA_INTEGRATED_PLAYLIST_PNG_TEST=9/9;fixed_geometry_and_exact_rgb;synthetic_only")


def main():
    if sys.argv[1:] == ["--self-test"]:
        self_test()
        return
    require(len(sys.argv)==3,"exact PNG and RGB arguments required")
    path = Path(sys.argv[1])
    require(path.name in NAMES and sys.argv[2].isascii() and sys.argv[2].isdigit(),"fixed playlist receipt")
    expected = int(sys.argv[2])
    require(0 <= expected <= 0xffffff,"RGB range")
    with path.open("rb") as stream:
        data = stream.read(MAX_BYTES+1)
    color = verify(data,expected)
    print(f"NEXORA_INTEGRATED_PLAYLIST_PNG={path.name};{len(data)};192x144;{color:06X}")


if __name__ == "__main__":
    try:
        main()
    except (ValueError,zlib.error,OSError) as exc:
        # No arbitrary path in diagnostics, just the bounded verification failure.
        print("INTEGRATED_PLAYLIST_PNG_REJECTED: "+(str(exc) if isinstance(exc,ValueError) else type(exc).__name__),file=sys.stderr)
        sys.exit(1)
