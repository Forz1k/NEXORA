"""Export the real product HWND gallery, not redrawn approximations or screen grabs."""
from pathlib import Path
import hashlib, json, os, re, struct, subprocess, sys
from PIL import Image, ImageDraw

def require(test, message):
    if not test: raise ValueError(message)
def sha(data): return hashlib.sha256(data).hexdigest()
def main(exe, out):
    require(os.environ.get('GITHUB_ACTIONS')=='true' and os.environ.get('RUNNER_ENVIRONMENT')=='github-hosted'
        and os.name=='nt' and os.environ.get('GITHUB_REPOSITORY')=='Forz1k/NEXORA','not isolated hosted Windows')
    require(exe.is_file() and not out.exists(),'unexpected scope/path')
    out.mkdir()
    attempt=subprocess.run([str(exe),'--gaming-hub-preview-v1'],capture_output=True,timeout=12)
    if attempt.returncode:
        # Never echo unsanitized native output into logs.
        safe=re.fullmatch(rb'NXGP_ERROR stage=(register-class|create-dib|prepare-gdi-plus|create-window|owner|unexpected-visibility|paint|flush-dib|destroy-window) frame=([0-9]|1[0-6])',attempt.stderr[:128].strip())
        reason=safe.group(0).decode('ascii') if safe else 'no structured renderer failure'
        raise RuntimeError(f'owned gallery exit={attempt.returncode}; bytes={len(attempt.stdout)}; {reason}')
    raw=attempt.stdout
    require(raw[:8]==b'NXGP\x01\x11\0\0' and 8<len(raw)<16_000_000,'product header')
    names='start compact expanded alt-tab warning recovered summary unavailable network'.split()
    docs=[];images=[];idx=8
    for i in range(17):
        fi,kind,rsv,w,h,n=struct.unpack_from('<BBHHHI',raw,idx);idx+=12
        require((fi,kind,rsv)==(i,1,0) and 360<=w<=556 and 64<=h<=306 and w*h*4==n and idx+n<=len(raw),'frame header')
        pixels=raw[idx:idx+n];idx+=n
        pic=Image.frombytes('RGB',(w,h),pixels,'raw','BGRX')
        require(len(pic.getcolors(w*h))>=120 and pic.getpixel((0,0))==pic.getpixel((w-1,h-1)),'blank/incorrect surface')
        name=names[i] if i<9 else 'morph-%02d'%(i-8)
        f=out/(name+'.png');pic.save(f,format='PNG');images.append(pic)
        docs.append(dict(id=i,state=name,dimensions=[w,h],bgra_sha256=sha(pixels),png_sha256=sha(f.read_bytes())))
    require(idx==len(raw) and len({d['bgra_sha256'] for d in docs})==17,'duplicate/trailing data')
    require([p.size for p in images[:9]]==[(460,144),(388,64),(556,306),(388,64),(460,144),(460,144),(520,236),(460,144),(460,144)],'unstable layout')
    sequence=[images[1],*images[9:],images[2]]
    require(all(a.width<b.width and a.height<b.height for a,b in zip(sequence,sequence[1:])),'nonmonotonic morph')
    contact=Image.new('RGB',(1140,5*331),'#111019');draw=ImageDraw.Draw(contact)
    for i,p in enumerate(images[:9]):
        x=i%2*570+7;y=i//2*331+3
        draw.text((x+4,y),names[i],fill='#dfd9ec');contact.paste(p,(x,y+19))
    contact.save(out/'overview.png')
    # Fixed progress phases only. Duration here is for inspection and is NOT observed runtime cadence.
    animation=[]
    for p in sequence:
        a=Image.new('RGB',(556,306),p.getpixel((0,0)));a.paste(p,((556-p.width)//2,0));animation.append(a)
    animation[0].save(out/'fixed-phase-illustration.gif',save_all=True,append_images=animation[1:],duration=[650]+[100]*8+[850],loop=0,disposal=2)
    receipt=dict(source='real product hidden HWND -> guarded WM_PRINTCLIENT -> owned DIB; synthetic DEMO only',
        windows=os.environ.get('ImageVersion'),commit=os.environ['GITHUB_SHA'],run=os.environ['GITHUB_RUN_ID'],
        actual_motion_capture=False,desktop_captured=False,physical='NOT_RUN',frames=docs,exe_sha256=sha(exe.read_bytes()))
    (out/'gallery.json').write_text(json.dumps(receipt,indent=2),encoding='utf-8')
    print('OWNED_GAMING_GALLERY 9 product states + 8 fixed phases; no desktop or hardware data.')
if __name__=='__main__': main(Path(sys.argv[1]).resolve(), Path(sys.argv[2]))
