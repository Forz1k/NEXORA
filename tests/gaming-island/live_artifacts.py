"""Lossless conversions of synthetic owned-HWND originals. Never deduce physical gaming acceptance."""
from pathlib import Path
from PIL import Image,ImageChops
import sys, hashlib, json
d=Path(sys.argv[1])
expected=set('compact-normal compact-slow-9 compact-recovered-99 compact-rhythm-999 compact-cleared expanded-normal expanded-slow expanded-recovered expanded-rhythm expanded-cleared'.split())
assert {p.stem for p in d.glob('*.bmp')}==expected
seen={}; images={}
for name in sorted(expected):
    p=d/(name+'.bmp')
    with Image.open(p) as original:
        original.load();rgb=original.convert('RGB')
    if not (32<=rgb.width<=1200 and 12<=rgb.height<=550 and len(rgb.getcolors(rgb.width*rgb.height))>15):
        raise ValueError('invalid native image: '+name)
    out=d/(name+'.png');rgb.save(out);images[name]=rgb
    seen[name]={'width':rgb.width,'height':rgb.height,'source_sha256':hashlib.sha256(p.read_bytes()).hexdigest(),
        'png_sha256':hashlib.sha256(out.read_bytes()).hexdigest()}
for prefix in ('compact','expanded'):
    base=images[prefix+'-normal']
    for name,value in images.items():
        if not name.startswith(prefix):continue
        if value.size!=base.size:raise ValueError('geometry changed: '+name)
        # Compare actual in-place text lanes, not a whole dynamic frame/vague changed pixel total.
        lane=(int(base.width*0.12),0,int(base.width*.82),base.height) if prefix=='compact' else (24,int(base.height*.79),base.width-24,int(base.height*.93))
        crop=value.crop(lane)
        if name.endswith(('-normal','-cleared')):continue
        if ImageChops.difference(crop,base.crop(lane)).getbbox() is None:raise ValueError('missing private lane: '+name)
(d/'owned-ui.json').write_text(json.dumps({'fixture':'synthetic typed HUD values, own Windows HWND, not gameplay or real ETW alerts','files':seen},indent=2))
