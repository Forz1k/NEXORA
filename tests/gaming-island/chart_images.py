"""Verify the hosted live WARP source against each separate native raster, then convert losslessly."""
from pathlib import Path
from PIL import Image,ImageChops
from struct import unpack_from
import hashlib,json,sys,os
d=Path(sys.argv[1])
expected={'pc-before','fps-wide','frametime-wide','frametime-small','fps-small','pc-return','pc-after-expiry','pc-terminal'}
profile=os.environ.get("GITHUB_REF")=="refs/heads/feature/gaming-hub-v9-profile-insights"
if profile: expected.add("compact-measured")
assert {p.stem for p in d.glob('*.bmp')}==expected
records={};images={};lanes={}
for name in sorted(expected):
    source=d/(name+'.bmp')
    with Image.open(source) as raw:
        raw.load();im=raw.convert('RGB');assert (12<=im.height<=120 and 90<=im.width<=1200) if name=="compact-measured" else (im.height>420 and 320<=im.width<=1200)
    out=source.with_suffix('.png');im.save(out);images[name]=im
    dpi,*lane=map(int,source.with_suffix('.lane').read_text().split());lanes[name]=tuple(lane)
    assert len(lane)==4 and 0<=lane[0]<lane[2]<=im.width and 0<=lane[1]<lane[3]<=im.height
    info={'size':list(im.size),'dpi':dpi,'plot':lane,'bmp_sha':hashlib.sha256(source.read_bytes()).hexdigest(),'png_sha':hashlib.sha256(out.read_bytes()).hexdigest()}
    if source.with_suffix('.bin').exists():
        data=source.with_suffix('.bin').read_bytes();assert (len(data)==682 and data[:6]==b'NXG1\x05\x01' and data[7]==3 and unpack_from("<H",data,680)[0]==209) if profile else (len(data)==680 and data[:6]==b'NXG1\x03\x01')
        count=data[56];frames,ms,avg,low,low01=unpack_from('<IIHHH',data,60);assert 6<=count<=30 and frames>0 and 0<ms<=31000
        assert abs(avg/10-1000*frames/ms)<0.20
        info.update({'source_windows':count,'accepted_frames':frames,'covered_ms':ms,'average_FPS':avg/10,'packet_sha':hashlib.sha256(data).hexdigest(),
                     'low1':None if low==65535 else low/10,'low01':None if low01==65535 else low01/10})
        bins=[]
        for i in range(count):
            age,span,rate,mean=unpack_from('<HHHI',data,80+10*i)
            bins.append({'end_age_ms':age,'span_ms':span&32767,'joined':bool(span&32768),'fps_tenths':rate,'mean_ms_hundredths':mean})
        info['source_bins']=bins
    records[name]=info
for a,b in [('fps-wide','frametime-wide'),('fps-small','frametime-small'),('pc-before','fps-wide'),('fps-wide','pc-return')]:
    assert images[a].size==images[b].size and lanes[a]==lanes[b]
    x=ImageChops.difference(images[a].crop(lanes[a]),images[b].crop(lanes[b]))
    # FPS vs ms may show the same flat physical shape for a perfectly steady source. Count real RGB axis
    # changes, not invented variation. PC vs monitor must differ inside the measured plot.
    n=sum(max(c)>=16 for c in x.getdata())
    assert n>=12,(a,b,n)
    records[a]['plot_delta_vs_'+b]=n
assert images['fps-wide'].width>images['fps-small'].width
(d/'chart-qa.json').write_text(json.dumps({'scope':'concurrent ordinary PresentMon 2.6.1 on real D3D11 WARP and private own HWND, no game/owner PC; QA numeric mirror, not an end-to-end pipe delivery claim','frames':records},indent=2))
