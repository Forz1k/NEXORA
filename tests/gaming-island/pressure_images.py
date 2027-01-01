"""Only synthetic, already rendered own-window PNGs and numeric evidence of real-time morph. No video claim."""
import csv, hashlib, json, sys
from pathlib import Path
from PIL import Image, ImageChops
d=Path(sys.argv[1])
names=["ordinary","vram-high","vram-recovered","system-high","system-recovered","withdrawn"]
assert {x.stem for x in d.glob("*.bmp")}==set(names)
images={};manifest={};lanes={}
for name in names:
    p=d/(name+".bmp")
    with Image.open(p) as raw:
        raw.load();im=raw.convert("RGB")
    dpi,*lane=map(int,p.with_suffix(".lane").read_text().split());lanes[name]=lane
    assert 0<=lane[0]<lane[2]<=im.width and 0<=lane[1]<lane[3]<=im.height<150
    im.save(p.with_suffix(".png"));images[name]=im
    manifest[name]={"size":list(im.size),"dpi":dpi,"scope":"synthetic own HWND","lane":lane,"sha256":hashlib.sha256(p.with_suffix(".png").read_bytes()).hexdigest()}
for a,b in [("ordinary","vram-high"),("vram-high","vram-recovered"),("system-high","system-recovered"),("system-high","vram-high"),("system-recovered","withdrawn")]:
    assert images[a].size==images[b].size and lanes[a]==lanes[b]
    x=ImageChops.difference(images[a].crop(lanes[a]),images[b].crop(lanes[b]))
    assert sum(max(c)>=16 for c in x.getdata())>=25,(a,b)
rows=list(csv.DictReader((d/"motion.csv").open()))
assert 6<=len(rows)<=252 and all(int(b["us"])>int(a["us"]) for a,b in zip(rows,rows[1:]))
phases={}
for name,dest in [("open",1),("close",0)]:
    group=[r for r in rows if r["phase"]==name];p=[float(r["progress"]) for r in group]
    assert p[-1]==dest and sum(0<x<1 for x in p)>=2
    assert all(0<=x<=1 for x in p) and all(0<=int(x["width"])<=1600 and 12<=int(x["height"])<=900 for x in group)
    assert all(a<=b+.001 if dest==1 else b<=a+.001 for a,b in zip(p,p[1:]))
    us=[int(r["us"]) for r in group]
    phases[name]={"successful_presentations":len(p),"intermediate":sum(0<x<1 for x in p),"first_to_final_ms":(us[-1]-us[0])/1000,
                  "max_observed_gap_ms":max(b-a for a,b in zip(us,us[1:]))/1000}
(d/"pressure-qa.json").write_text(json.dumps({"scope":"Six synthetic own-window pressure states. Actual clock/geometry and successful UpdateLayeredWindow from explicitly sampled open/close of same synthetic context. NOT video, performance benchmark or physical gaming.","frames":manifest,"motion":phases},indent=2))
