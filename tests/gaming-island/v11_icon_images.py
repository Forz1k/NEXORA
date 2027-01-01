"""Private synthetic geometry; no desktop or other process is ever a pixel source."""
from pathlib import Path
import hashlib,json,sys
from PIL import Image,ImageChops
d=Path(sys.argv[1])
names={'brand','local-tile','locked'}; imgs={}; notes={}
if {p.stem for p in d.glob('*.bmp')}!=names:raise ValueError('incomplete icon cases')
for n in sorted(names):
    p=d/(n+'.bmp')
    with Image.open(p) as original:
        original.load()
        im=original.convert('RGB')
    if not (32<=im.width<=1200 and 12<=im.height<=120): raise ValueError('only own compact fixture expected')
    imgs[n]=im
    out=p.with_suffix('.png');im.save(out);notes[n]=hashlib.sha256(out.read_bytes()).hexdigest()
box=tuple(map(int,(d/'badge.bounds').read_text().split()))
def different(a,b):return sum(max(px)>=12 for px in ImageChops.difference(imgs[a].crop(box),imgs[b].crop(box)).getdata())
if different('brand','local-tile')<32 or different('brand','locked')!=0:raise ValueError('private tile absent or stale after lock')
(d/'icon-qa.json').write_text(json.dumps({'scope':'DEMO only: owned renderer + local synthetic WTS notification; not an actual Windows lock, game, or game asset.','frame_sha256':notes,'tile_rect':box,'changed_tile_pixels':different('brand','local-tile')},indent=2))
