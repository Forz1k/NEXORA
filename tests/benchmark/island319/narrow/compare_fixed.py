"""Decode 428 x two bounded synthetic owned frames and compare actual BGRA, not PNG."""
from pathlib import Path
import csv,hashlib,struct,sys
def req(v,s):
 if not v:raise ValueError(s)
def read(d):
 p=d/'motion.nxframes';req(not p.is_symlink() and 12<p.stat().st_size<=64*1024**2+12,'invalid stream');data=p.read_bytes()
 req(data[:8]==b'NXMF0001','magic');n,=struct.unpack_from('<I',data,8);pos=12;prev=b'';size=None
 with (d/'frames.csv').open(encoding='utf-8-sig',newline='')as f:rows=list(csv.DictReader(f))
 req(len(rows)==n and 0<n<=1200,'count');last_us=-1
 for i,r in enumerate(rows):
  w,h,us,delta,z=struct.unpack_from('<IIQBI',data,pos);pos+=21
  req(0<w*h<=2000000 and pos+z<=len(data) and delta==int(size==(w,h)) and last_us<=us and us==int(r['us']) and i==int(r['frame_id']) and (w,h)==(int(r['width']),int(r['height'])),'frame header/order')
  payload=memoryview(data)[pos:pos+z];pos+=z;j=0;raw=bytearray()
  while j<z:
   run,=struct.unpack_from('<H',payload,j);j+=2;count=run&32767
   req(count>0 and len(raw)+count*4<=w*h*4,'invalid run')
   if run&32768:
    req(j+4<=z,'short RLE word');raw.extend(bytes(payload[j:j+4])*count);j+=4
   else:
    req(j+count*4<=z,'short literals');raw.extend(payload[j:j+count*4]);j+=count*4
  req(len(raw)==w*h*4 and j==z,'wrong extent')
  raw=(int.from_bytes(raw,'little')^int.from_bytes(prev,'little')).to_bytes(len(raw),'little') if delta else bytes(raw)
  yield {k:v for k,v in r.items()if k!='us'},raw
  prev=raw;size=(w,h);last_us=us
 req(pos==len(data),'trailing bytes')
def main(root,out):
 names={'home','music-cover','music-split','music-lyrics','pc-available','pc-unavailable','tools','widgets','aurora','timer','volume','power','home-340-120-pure','cover-480-144-ocean','split-340-168-sakura','lyrics-480-192-obsidian','restrictions','reentrant-resize'}
 names|={f'rgb-t{t}-m{m:02}'for t in range(5)for m in (0,6,7,8,9,13)}
 for v in ('k','cand'):
  req({p.name for p in (root/v).iterdir()}==names,'wrong scenario inventory')
 rows=[]
 for name in sorted(names):
  for (a,x),(b,y)in zip(read(root/'k'/name),read(root/'cand'/name),strict=True):
   rows.append(dict(scenario=name,**a,metadata_match=a==b,k_bgra_sha256=hashlib.sha256(x).hexdigest(),cand_bgra_sha256=hashlib.sha256(y).hexdigest(),raw_bytes=len(x),equal=x==y))
 req(len(rows)==428,'incorrect overall fixed coverage')
 with out.open('x',encoding='utf-8',newline='')as f:w=csv.DictWriter(f,fieldnames=rows[0]);w.writeheader();w.writerows(rows)
 req(all(r['equal']and r['metadata_match']for r in rows),'nonidentical native fixed pixels or controls')
 print('NX319_FIXED_RAW_EXACT 428/428, all four bytes and control metadata reconciled, synthetic own HWND only')
if __name__=='__main__':main(Path(sys.argv[1]),Path(sys.argv[2]))
