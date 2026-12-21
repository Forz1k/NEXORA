"""Generate private desktop QA inputs; never reads any screen or user media."""
import argparse
import hashlib
import json
from pathlib import Path
import subprocess


def run(argv):
    return subprocess.run(argv, check=True, stdout=subprocess.PIPE,
                          stderr=subprocess.PIPE, timeout=60, text=True).stdout


def probe(tool, file):
    parsed = json.loads(run([tool, "-v", "error", "-show_streams", "-show_format",
                             "-of", "json", str(file)]))
    streams = parsed["streams"]
    if len(streams) != 1 or streams[0]["codec_type"] != "video":
        raise RuntimeError("exactly one video stream and no audio required")
    return streams[0], parsed["format"]


def generate(output, ffmpeg, ffprobe):
    output.mkdir(mode=0o700, parents=False, exist_ok=False)
    opts = [ffmpeg, "-hide_banner", "-loglevel", "error", "-nostdin", "-n"]
    video, still = output / "nexora-test-pattern.mp4", output / "nexora-test-still.png"
    run(opts + ["-f", "lavfi", "-i", "testsrc2=size=1280x720:rate=30:duration=8",
                "-map_metadata", "-1", "-an", "-c:v", "libx264", "-threads", "1",
                "-pix_fmt", "yuv420p", "-preset", "veryfast", "-g", "30",
                "-movflags", "+faststart", str(video)])
    run(opts + ["-f", "lavfi", "-i", "smptebars=size=1280x720:rate=1",
                "-map_metadata", "-1", "-frames:v", "1", "-c:v", "png",
                "-threads", "1", "-update", "1", str(still)])
    video_stream, video_format = probe(ffprobe, video)
    still_stream, _ = probe(ffprobe, still)
    if (video_stream["codec_name"], video_stream["width"], video_stream["height"],
            video_stream["avg_frame_rate"], video_stream["nb_frames"]) != ("h264", 1280, 720, "30/1", "240"):
        raise RuntimeError("unexpected synthetic video format")
    if float(video_format["duration"]) != 8.0 or (
            still_stream["codec_name"], still_stream["width"], still_stream["height"]) != ("png", 1280, 720):
        raise RuntimeError("unexpected synthetic still or duration")
    files = {f.name: {"bytes": f.stat().st_size, "sha256": hashlib.sha256(f.read_bytes()).hexdigest()}
             for f in (video, still)}
    report = {
        "schema": "nexora.desktop-synthetic-inputs.v19",
        "scope": "generated source patterns only; not a screenshot or desktop acceptance",
        "physicalAcceptance": False,
        "ffmpeg": run([ffmpeg, "-version"]).splitlines()[0],
        "video": {"codec": "h264", "width": 1280, "height": 720, "fps": 30, "frames": 240,
                  "durationSeconds": 8, "audio": False},
        "files": files,
    }
    (output / "SYNTHETIC_MEDIA.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    (output / "SHA256SUMS.txt").write_text(
        "".join(f"{fact['sha256']}  {name}\n" for name, fact in sorted(files.items())), encoding="ascii")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path, help="a new private directory")
    parser.add_argument("--ffmpeg", default="ffmpeg")
    parser.add_argument("--ffprobe", default="ffprobe")
    args = parser.parse_args()
    generate(args.output, args.ffmpeg, args.ffprobe)


if __name__ == "__main__":
    main()
