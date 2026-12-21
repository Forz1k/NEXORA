"""Combine the independent frozen V15 archive and a newly built hosted V16 pilot, never rewriting V15."""
from argparse import ArgumentParser
import hashlib
import json
from pathlib import Path
import re
import shutil
import stat
from zipfile import ZIP_DEFLATED, ZIP_STORED, ZipFile, ZipInfo

HERE = Path(__file__).resolve().parent
BASE = 'NEXORA_Physical_QA_V15_Complete_Bundle.zip'
OUTER = '94117a6be47e94d339a41249a2af757c74202850ccd29a29e41783cae27838ac'
INNER = '013c7bec60ac2dafb45a45aa657a69dca27ec6caaafd8f9c3f53723774f0dc09'
V15 = 'e6aa8d683b4443c2ecd3cf6e979b9f78c3ba50d4'
STUDIO = ('Nexora.dll','Nexora.Core.dll','Nexora.deps.json','Nexora.runtimeconfig.json',
          'native-runtime/nexora-host.exe','native-pilot/nexora_native_ffi.dll')
sha = lambda b: hashlib.sha256(b).hexdigest()


def checked_payload(logs, commit, tree):
    if (commit == V15 or any(re.fullmatch(r'[0-9a-f]{40}', s) is None for s in (commit,tree))):
        raise ValueError('Requires full new verified V16 source and tree identities')
    raw = (logs/'BUILD_PROVENANCE.json').read_bytes()
    if not 0 < len(raw) < 2 * 1024**2:
        raise ValueError('Invalid provenance size')
    record = json.loads(raw.decode('utf-8-sig'))
    source = record['source']
    if (source.get('sourceCommit') != commit or source.get('sourceTree') != tree
            or source.get('sourceTreeVerifiedByCheckout') is not True or source.get('treesEquivalent') is not True
            or record.get('physicalAcceptance') is not False):
        raise ValueError('Provenance does not identify this exact CI candidate')
    payload = {'BUILD_PROVENANCE.json': raw}
    proof = json.loads((logs/'native-pilot-proof.json').read_text('utf-8-sig'))
    if (proof.get('ownerHardware') is not False or proof.get('compiledCommit') != commit
            or proof.get('test') != 'success' or proof.get('target') != 'x86_64-pc-windows-msvc'):
        raise ValueError('Missing successful exact-source candidate proof')
    for rel in STUDIO:
        path = 'managed-wpf-probe/' + rel
        found = [i for i in record['files'] if i['path'] == path]
        if len(found) != 1 or not 0 < found[0]['bytes'] <= 128*1024**2:
            raise ValueError('Missing, duplicate or unbounded candidate binary')
        data = (logs/'native-pilot-binaries'/path).read_bytes()
        if sha(data) != found[0]['sha256'] or len(data) != found[0]['bytes']:
            raise ValueError('Candidate bytes do not match provenance: '+rel)
        key = {'Nexora.dll':'studioSha256','native-runtime/nexora-host.exe':'hostSha256',
               'native-pilot/nexora_native_ffi.dll':'nativeSha256'}.get(rel)
        if key and proof.get(key) != sha(data):
            raise ValueError('Candidate does not match hosted pilot proof: '+rel)
        if rel in ('Nexora.Core.dll','Nexora.dll') and commit.encode('ascii') not in data:
            raise ValueError('Candidate assembly missing exact source stamp')
        payload['candidate/'+rel] = data
    # Portable Rust --test executable; the only supported run is the owned fixture filter.
    labname='nexora-cleanup-owned-qa.exe'
    rows=[row for row in record['files'] if row['path']==labname]
    if len(rows)!=1 or not 0 < rows[0]['bytes'] <= 16*1024**2: raise ValueError('Missing exact lab fixture')
    lab=(logs/'native-pilot-binaries'/labname).read_bytes()
    off=int.from_bytes(lab[60:64],'little')
    if (len(lab)!=rows[0]['bytes'] or sha(lab)!=rows[0]['sha256'] or lab[:2]!=b'MZ'
            or not 64<=off<=len(lab)-6 or lab[off:off+6]!=b'PE\0\0\x64\x86'):
        raise ValueError('Exact hosted x64 lab fixture required')
    payload['lab/'+labname]=lab
    payload['BUILD_IDENTITY.json'] = (json.dumps(dict(schema='nexora.physical.v16',commit=commit,
        tree=tree,baselineOuter=OUTER,baselineInner=INNER,physicalStatus='NOT_RUN'),indent=2)+'\n').encode()
    return payload


def info(name, compress=ZIP_DEFLATED):
    i=ZipInfo(name,(1980,1,1,0,0,0)); i.compress_type=compress; i.external_attr=(stat.S_IFREG|0o644)<<16
    return i


def main():
    p=ArgumentParser(description=__doc__)
    for name in ('v15','logs','output'): p.add_argument('--'+name,required=True,type=Path)
    p.add_argument('--commit',required=True);p.add_argument('--tree',required=True)
    a=p.parse_args()
    payload=checked_payload(a.logs,a.commit,a.tree)
    for name in ('Start-NexoraV16PhysicalQA.ps1','README.md','SCENARIOS.json'):
        payload[name]=(HERE/'physical-v16'/name).read_bytes()
    payload['Read-NexoraRuntimeV16Active.ps1']=(HERE/'native-pilot-bench'/'Read-NexoraRuntimeV16Active.ps1').read_bytes()
    hashes={name:sha(data) for name,data in payload.items()};hashes[BASE]=OUTER
    payload['SHA256SUMS.txt']=''.join(f'{v}  {k}\n' for k,v in sorted(hashes.items())).encode('ascii')
    with a.v15.open('rb') as base:
        if hashlib.file_digest(base,'sha256').hexdigest() != OUTER: raise ValueError('V15 baseline digest mismatch')
        base.seek(0)
        with ZipFile(base) as inside:
            with inside.open('NEXORA_Interactive_QA_Runner_V8.zip') as f:
                if hashlib.file_digest(f,'sha256').hexdigest()!=INNER: raise ValueError('V15 inner Runner mismatch')
        base.seek(0)
        with ZipFile(a.output,'x') as out:
            for name,data in sorted(payload.items()): out.writestr(info(name),data)
            with out.open(info(BASE,ZIP_STORED),'w') as dst: shutil.copyfileobj(base,dst,1024**2)
    with ZipFile(a.output) as z:
        if set(z.namelist()) != set(payload)|{BASE} or z.testzip(): raise ValueError('Outer archive failed verification')
        for name,digest in hashes.items():
            with z.open(name) as f:
                if hashlib.file_digest(f,'sha256').hexdigest()!=digest:raise ValueError('Archive failed read-back')
    with a.output.open('rb') as f: print(json.dumps({'v16Sha256':hashlib.file_digest(f,'sha256').hexdigest(),
        'v15Unchanged':True,'commit':a.commit,'tree':a.tree,'physicalStatus':'NOT_RUN'}))
if __name__=='__main__':main()
