"""Lossless hosted OWN-HWND only; the captured graphics use explicit fixtures, not a measured game."""
import hashlib, json, sys
from pathlib import Path
from PIL import Image, ImageChops

d = Path(sys.argv[1])
names = {"fps", "frametime", "fps-small", "method", "returned"}
if {p.stem for p in d.glob("*.bmp")} != names:
    raise ValueError("missing or unexpected capture")
images, records = {}, {}
for name in sorted(names):
    p = d / (name + ".bmp")
    with Image.open(p) as raw:
        raw.load()
        im = raw.convert("RGB")
    if not (340 <= im.width <= 1200 and 430 <= im.height <= 550):
        raise ValueError(f"{name}: unexpected size: {im.size}")
    dpi, left, top, right, bottom = map(int, p.with_suffix(".lane").read_text().split())
    if not (96 <= dpi <= 192 and 0 <= left < right <= im.width and 0 <= top < bottom <= im.height):
        raise ValueError("invalid measured plot lane")
    out = p.with_suffix(".png")
    im.save(out)
    images[name] = im
    records[name] = {"size": im.size, "sha256": hashlib.sha256(out.read_bytes()).hexdigest(),
                     "plot_rect": [left, top, right, bottom], "dpi": dpi}
plot = records["fps"]["plot_rect"]
for a,b,crop in [("fps","frametime",plot), ("fps","method",(20,425,740,475)),("fps","returned",plot)]:
    change = ImageChops.difference(images[a].crop(crop), images[b].crop(crop))
    if sum(max(px) >= 16 for px in change.getdata()) < 15:
        raise ValueError(f"{a}/{b}: relevant region unexpectedly identical")
# The same measured chart must not change when method details are toggled.
if ImageChops.difference(images["fps"].crop(plot),images["method"].crop(plot)).getbbox():
    raise ValueError("details toggle perturbed measured graph")
if images["fps-small"].width >= images["fps"].width:
    raise ValueError("responsive width not exercised")
(d/"chart-demo-qa.json").write_text(json.dumps({"scope":"OWN_HWND_DEMO; synthetic source. No game/process/overlay sampled.", "frames":records},indent=2))
