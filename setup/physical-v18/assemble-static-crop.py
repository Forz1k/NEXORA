"""Off-device crop presentation; consumes only a verified V18 receipt and six gated PNGs."""
import argparse
import hashlib
import io
import json
import os
from pathlib import Path
import statistics
import subprocess
import tempfile
import zipfile

from PIL import Image

FRAME_SCHEMA = "nexora.physical.wallpaper.crop-sequence.v18"
RECEIPT_SCHEMA = "nexora.physical.static-wallpaper.v18"
COLORS = ((240, 32, 75), (18, 220, 186), (43, 74, 232), (245, 199, 31))


def require(ok, text):
    if not ok:
        raise ValueError(text)


def read(frames, receipt):
    require(frames.stat().st_size <= 65000 and receipt.stat().st_size <= 4096, "out-of-scope input sizes")
    status = json.loads(receipt.read_bytes())
    require(status["schema"] == RECEIPT_SCHEMA and status["disposition"] == "VERIFIED_ASSIGNMENT_AND_RESTORE" and
            status["apply"] == "Applied" and status["rollback"] == "Restored" and status["primaryUnchanged"] is True and
            status["secondaryOriginal"] is True and status["journalClosed"] is True and status["sample"] == "VERIFIED_STATIC_CROP_FRAMES" and
            status["exportedCropFrames"] == 6 and status["displayCount"] == 2, "missing authorized physical proof")
    names = [f"frames/{i:02}.png" for i in range(6)]
    with zipfile.ZipFile(frames) as z:
        require(len(z.infolist()) == 7 and set(z.namelist()) == {*names, "capture.json"}, "unexpected archive entries")
        require(all(0 < z.getinfo(n).file_size <= (4096 if n == "capture.json" else 8192) for n in z.namelist()),
                "oversize or empty entry")
        meta = json.loads(z.read("capture.json"))
        require(meta["schema"] == FRAME_SCHEMA and meta["width"] == 64 and meta["height"] == 64 and
                len(meta["frames"]) == len(names), "capture metadata not from controlled V18 scope")
        result = []
        prev = -1
        for seq, (name, row) in enumerate(zip(names, meta["frames"])):
            require(row["sequence"] == seq and row["file"] == name, "frame order mismatch")
            t = row["observedMilliseconds"]
            require(type(t) is int and prev < t <= 2600, "timestamp invalid")
            prev = t
            buf = z.read(name)
            require(hashlib.sha256(buf).hexdigest() == row["sha256"], "frame digest mismatch")
            with Image.open(io.BytesIO(buf), formats=["PNG"]) as img:
                require(img.mode == "RGB" and img.size == (64, 64) and getattr(img, "n_frames", 1) == 1, "wrong PNG type")
                for i, nominal in enumerate(COLORS):
                    x, y = (i % 2)*32, (i // 2)*32
                    actual = img.getpixel((x, y))
                    require(max(abs(a-b) for a,b in zip(actual, nominal)) <= 18 and all(
                        p == actual for p in img.crop((x,y,x+32,y+32)).get_flattened_data()), "not a pure observed marker")
            result.append((t, buf))
    return result


def build(frames, receipt, out, font):
    checked = read(frames, receipt)
    require(out.suffix.lower() == ".mp4" and not out.exists(), "new MP4 path required")
    require(font.is_file(), "known local font is required")
    offsets = [(b[0] - a[0])/1000 for a,b in zip(checked, checked[1:])]
    require(min(offsets) >= .1, "sample window too short")
    with tempfile.TemporaryDirectory(prefix="v18-crop-", dir=out.parent) as tmp:
        stage = Path(tmp)
        spec = ["ffconcat version 1.0"]
        for i, ((_, data), elapsed) in enumerate(zip(checked, [*offsets, statistics.median(offsets)])):
            name = f"sample-{i:02}.png"
            (stage / name).write_bytes(data)
            spec += [f"file {name}", f"duration {elapsed:.3f}"]
        # End-frame repeat is only a displayed final hold, not a seventh sample.
        spec.append("file sample-05.png")
        (stage/"verified.ffconcat").write_text("\n".join(spec) + "\n")
        label = "NEXORA V18 - STATIC - SECONDARY DISPLAY"
        suffix = "64x64 CROP - SIX OBSERVED SAMPLES"
        filters = ("scale=384:384:flags=neighbor,pad=384:440:0:56:color=0x141721,"+
                   f"drawtext=fontfile={font}:text={label}:fontcolor=white:fontsize=14:x=(w-tw)/2:y=11,"+
                   f"drawtext=fontfile={font}:text={suffix}:fontcolor=white:fontsize=11:x=(w-tw)/2:y=33")
        target = stage/"assembled.mp4"
        subprocess.run(["ffmpeg","-v","error","-nostdin","-protocol_whitelist","file,pipe","-f","concat",
            "-safe","1","-i","verified.ffconcat","-vf",filters,"-fps_mode","vfr","-an","-c:v","libx264",
            "-pix_fmt","yuv420p","-movflags","+faststart","-n",str(target)],cwd=stage,timeout=25,check=True)
        probe = json.loads(subprocess.check_output(["ffprobe","-v","error","-show_streams","-show_format",
            "-of","json",str(target)],timeout=10))
        require(len(probe["streams"]) == 1 and probe["streams"][0]["codec_type"] == "video" and
                (probe["streams"][0]["width"],probe["streams"][0]["height"]) == (384,440), "unexpected media output")
        os.link(target, out)
    print(json.dumps({"observations":6,"elapsedMillisecondsObserved":checked[-1][0]-checked[0][0],
        "sha256":hashlib.sha256(out.read_bytes()).hexdigest(),"reconstructedStaticCropOnly":True}))


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("frames", type=Path)
    cli.add_argument("receipt", type=Path)
    cli.add_argument("output", type=Path)
    args = cli.parse_args()
    build(args.frames.resolve(), args.receipt.resolve(), args.output.resolve(),
          Path("/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf"))
