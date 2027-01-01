"""Lossless hosted own-HWND captures only. These are explicit QA fixtures, not a game benchmark."""
import hashlib, json, sys
from pathlib import Path
from PIL import Image, ImageChops
d=Path(sys.argv[1])
names=set('compact-ordinary compact-start start-wide compact-end end-missing end-held end-dismissed report-wide report-narrow report-revoked'.split())
assert {p.stem for p in d.glob('*.bmp')}==names
images={};lanes={};records={}
for name in sorted(names):
    p=d/(name+'.bmp')
    with Image.open(p) as raw:
        raw.load();im=raw.convert('RGB')
    dpi,*lane=map(int,p.with_suffix('.lane').read_text().split());lanes[name]=tuple(lane)
    assert len(lane)==4 and 0<=lane[0]<lane[2]<=im.width and 0<=lane[1]<lane[3]<=im.height
    assert im.height>(15 if name.startswith('compact') else 360)
    out=p.with_suffix('.png');im.save(out);images[name]=im
    records[name]={'size':list(im.size),'dpi':dpi,'audited_private_region':lane,'png_sha256':hashlib.sha256(out.read_bytes()).hexdigest()}
for a,b in [('compact-ordinary','compact-start'),('compact-ordinary','compact-end'),('compact-start','compact-end'),
              ('start-wide','end-missing'),('end-missing','end-dismissed'),('end-missing','report-wide'),('report-narrow','report-revoked')]:
    assert images[a].size==images[b].size and lanes[a]==lanes[b]
    x=ImageChops.difference(images[a].crop(lanes[a]),images[b].crop(lanes[b]))
    n=sum(max(c)>=16 for c in x.getdata());assert n>=35,(a,b,n);records[a]['delta_vs_'+b]=n
assert images['report-wide'].width>images['report-narrow'].width
(d/'lifecycle-qa.json').write_text(json.dumps({'scope':'exact own HWND; synthetic catalogue/mode/measurement fixtures for visual QA, not a physical game or measured benchmark; separate production handshake/descent proof in companion workflow','frames':records},indent=2))
