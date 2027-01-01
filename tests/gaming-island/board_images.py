"""Own-window synthetic QA only, same size and same fixed numeric slots."""
import hashlib, json, sys
from pathlib import Path
from PIL import Image,ImageChops
d=Path(sys.argv[1]);names="ordinary unavailable measured zero expired withdrawn".split()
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
for a,b,n in [("ordinary","unavailable",24),("measured","unavailable",16),("zero","unavailable",12),("measured","zero",16),("unavailable","expired",0),("ordinary","withdrawn",0)]:
    assert images[a].size==images[b].size and lanes[a]==lanes[b]
    x=ImageChops.difference(images[a].crop(lanes[a]),images[b].crop(lanes[b]))
    count=sum(max(c)>=16 for c in x.getdata())
    assert (count>=n if n else count==0),(a,b,count)
(d/"board-qa.json").write_text(json.dumps({"scope":"Six explicit synthetic hardware-display fixtures, own private HWND; no claim about physical GPU or in-game focus","frames":manifest},indent=2))
