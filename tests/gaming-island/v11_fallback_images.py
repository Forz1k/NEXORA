"""One real compact rectangle, three independent synthetic profile projections."""
from pathlib import Path
import hashlib,json,sys
from PIL import Image,ImageChops

d=Path(sys.argv[1]);states={'no-ping','large-fps','zero-board'}
if {x.stem for x in d.glob('*.bmp')} != states: raise ValueError('incomplete fallback evidence')
crops=[];frames={};lanes=set()
for k in sorted(states):
    p=d/(k+'.bmp');im=Image.open(p).convert('RGB');dpi,*xy=map(int,p.with_suffix('.lane').read_text().split())
    if not (90<=im.width<=1200 and 12<=im.height<=120 and 0<=xy[0]<xy[2]<=im.width and 0<=xy[1]<xy[3]<=im.height):
        raise ValueError('invalid own-HWND slot bounds')
    lanes.add((im.size,dpi,tuple(xy))); crops.append(im.crop(xy)); out=p.with_suffix('.png');im.save(out)
    frames[k]={'sha256':hashlib.sha256(out.read_bytes()).hexdigest(),'size':im.size,'lane':xy}
if len(lanes)!=1:raise ValueError('slot geometry varied with values')
if any(not ImageChops.difference(a,b).getbbox() for a,b in zip(crops,crops[1:])):raise ValueError('distinct values did not repaint')
(d/'fallback-qa.json').write_text(json.dumps({'scope':'DEMO; scoped production renderer only. Profile projected, no RTT provided.', 'frames':frames},indent=2))
