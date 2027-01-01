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
        dpi,*lane=map(int,(d/(name+'.lane')).read_text(encoding="ascii").split())
        if dpi<48 or dpi>400 or len(lane)!=4 or not (0<=lane[0]<lane[2]<=base.width and 0<=lane[1]<lane[3]<=base.height):raise ValueError('invalid native bounds')
        if list(map(int,(d/(prefix+'-normal.lane')).read_text().split()))!=[dpi,*lane]:raise ValueError('value changed native bounds')
        seen[name]['dpi']=dpi;seen[name]['measured_lane']=lane
        crop=value.crop(lane).convert('L'); public=base.crop(lane).convert('L')
        # Count large glyph-strength contrast differences, not ambient one-level changes or content of other cards.
        change=ImageChops.difference(crop,public)
        changed=sum(change.histogram()[48:]);seen[name]['high_contrast_changed_pixels']=changed
        if name.endswith(('-normal','-cleared')):
            if changed>8:raise ValueError('withdrawn text did not match real public control: '+name)
        elif changed<12:raise ValueError('missing change inside measured text strip: '+name)
(d/'owned-ui.json').write_text(json.dumps({'fixture':'synthetic typed HUD values, own Windows HWND, not gameplay or real ETW alerts','files':seen},indent=2))
