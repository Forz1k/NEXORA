"""Produce a physical kit only from one GitHub-hosted result, a pinned V16 ZIP and matched source.
No build invocation, Windows settings changes, publication or baseline rewrites."""
import argparse, hashlib, io, json, os, re, shutil, stat, tempfile
from pathlib import Path
from zipfile import ZipFile, ZipInfo, ZIP_STORED, ZIP_DEFLATED

V16ZIP='NEXORA_Physical_QA_V16_Complete_Bundle.zip'
V15ZIP='NEXORA_Physical_QA_V15_Complete_Bundle.zip'
V8ZIP='NEXORA_Interactive_QA_Runner_V8.zip'
V16='1e0ef3aeac8d74046d4f8cc6ad9602cb4a25567158f10102b57509656fb3cca9'
V15='94117a6be47e94d339a41249a2af757c74202850ccd29a29e41783cae27838ac'
V8='013c7bec60ac2dafb45a45aa657a69dca27ec6caaafd8f9c3f53723774f0dc09'
OLD='eb995e8ba4c5a246ee0603e1430aa9b289e2b837'
OLDTREE='666156d0f09f82ddebae976c403fe2640bf92011'
NEWZIP='NEXORA_V17_Programs.zip'
CAND=['Nexora.exe','Nexora.dll','Nexora.Core.dll','Nexora.deps.json','Nexora.runtimeconfig.json','en/Nexora.resources.dll','native-pilot/nexora_native_ffi.dll','native-runtime/nexora-host.exe']
GEXE={'wpf':'GuiResearchWpf.exe','egui':'nexora-egui-v14-research.exe','tauri':'nexora-tauri-v14-research.exe'}
BINTOOLS=['setup/native-pilot-bench/Invoke-NexoraQaChild.ps1','setup/physical-v17/OwnedLabEvidence.ps1','setup/physical-v17/Invoke-NexoraV16OwnedLab.ps1','setup/physical-v17/OWNED_LAB.md','setup/native-pilot-bench/Read-NexoraRuntimeV17Active.ps1','setup/Test-NexoraOwnedWebviewPreviewV17.ps1','setup/analyze_presentmon.py','setup/capture_pairs.py','setup/gpu-v17/Read-NexoraGpuEngines.ps1','setup/gpu-v17/GpuEngineRows.ps1','setup/native-pilot-bench/Test-NexoraRuntimeV14Soak.ps1','setup/native-pilot-bench/Read-NexoraRuntimeV14Transcript.ps1']
OUTFILES=['BUILD_IDENTITY.json','README.md','NexoraPhysicalPackage.ps1','Start-NexoraV17PhysicalQA.ps1',V16ZIP,NEWZIP]
sha=lambda b:hashlib.sha256(b).hexdigest()
def ck(v,reason):
    if not v: raise ValueError(reason)
def digest(f):
    f.seek(0); h=hashlib.file_digest(f,'sha256').hexdigest();f.seek(0);return h
def rec(d):return (json.dumps(d,ensure_ascii=True,sort_keys=True,indent=2)+'\n').encode()
def manifest(rows):return ''.join(f'{v}  {k}\n' for k,v in sorted(rows.items())).encode('ascii')
def zi(n,stored=False):
    x=ZipInfo(n,(1980,1,1,0,0,0)); x.compress_type=ZIP_STORED if stored else ZIP_DEFLATED;x.external_attr=(stat.S_IFREG|0o644)<<16;return x
def add(out,name,data):
    if hasattr(data,'read'):
        data.seek(0)
        with out.open(zi(name,True),'w') as dst:shutil.copyfileobj(data,dst,1024*1024)
        data.seek(0)
    else:out.writestr(zi(name),data)
def uniquely(z,n):
    loc=[i.filename for i in z.infolist() if i.filename==n or i.filename.endswith('/'+n)]
    ck(len(loc)==1,'Expected a unique '+n);return loc[0]
def read_bounded(z,n,maxbytes=64*1024**2):
    item=z.getinfo(n);ck(0<item.file_size<=maxbytes,'Invalid bounded input '+n);return z.read(item)
def at_git(repo,commit,path):
    import subprocess
    # Reading an exact checked tree avoids packaging editable, uncommitted author paths.
    return subprocess.check_output(['git','-C',str(repo),'show',commit+':'+path])
def kit(v16, artifact, artifact_hash, run, commit, tree, repo, output):
    ck(re.fullmatch('[a-f0-9]{64}',artifact_hash) and str(run).isdigit() and 0<int(run)<=2**63-1 and
       all(re.fullmatch('[a-f0-9]{40}',x) for x in (commit,tree)) and commit!=OLD and tree!=OLDTREE,'Invalid new exact V17 identity')
    with artifact.open('rb') as af,v16.open('rb') as vf:
        ck(digest(af)==artifact_hash,'Hosted artifact SHA mismatch')
        ck(digest(vf)==V16,'Frozen V16 delivery SHA mismatch')
        with ZipFile(af) as a,ZipFile(vf) as b16,tempfile.TemporaryFile() as v15,tempfile.TemporaryFile() as v8,tempfile.TemporaryFile() as pz:
            ck(len(set(a.namelist()))==len(a.namelist()),'Duplicate hosted artifact members')
            n=uniquely(a,'BUILD_PROVENANCE.json'); prefix=n[:-len('BUILD_PROVENANCE.json')]
            def read(n,cap=64*1024**2):return read_bounded(a,prefix+n,cap)
            def parsed(n):return json.loads(read(n,2*1024**2).decode('utf-8-sig'))
            prov=parsed('BUILD_PROVENANCE.json'); proof=parsed('native-pilot-proof.json'); s=prov['source']
            ck(s.get('environment')=='github-hosted-windows' and s.get('physicalAcceptance') is False,'Build evidence is not hosted Windows')
            for key in ('workflowRunId','runId'):
                if key in s:ck(str(s[key])==str(run),'Run disagrees with source evidence')
            ck(s['sourceCommit']==commit and s['sourceTree']==s['testedTree']==tree and s['sourceTreeVerifiedByCheckout'] is True and s['treesEquivalent'] is True and prov['physicalAcceptance'] is False,'Wrong build source / checkout')
            ck(proof.get('ownerHardware') is False and proof.get('compiledCommit')==commit and proof.get('test')=='success' and proof.get('target')=='x86_64-pc-windows-msvc','No passing exact hosted pilot proof')
            # Hash the original sub-ZIPs before parsing them; never use their display names as authentication.
            for src,name,fp,pin in [(b16,V15ZIP,v15,V15)]:
                with src.open(name) as r:shutil.copyfileobj(r,fp,1024*1024)
                ck(digest(fp)==pin,'V15 baseline changed')
            with ZipFile(v15) as b15:
                with b15.open(V8ZIP) as r:shutil.copyfileobj(r,v8,1024*1024)
                ck(digest(v8)==V8,'V8 baseline changed')
            import subprocess
            if subprocess.check_output(['git','-C',str(repo),'rev-parse',commit+'^{tree}'],text=True).strip()!=tree:
                raise ValueError('Declared source tree disagrees with exact Git object')
            rows={}
            with ZipFile(pz,'w') as p:
                def put(n,d):
                    ck(re.fullmatch(r'[A-Za-z0-9._ -]+(?:/[A-Za-z0-9._ -]+)*',n) and n not in rows and all(part not in ('.','..') for part in n.split('/')),'Unexpected package member')
                    add(p,n,d);rows[n]=sha(d)
                with ZipFile(v8) as rz:
                    names=[n for n in rz.namelist() if n.startswith(('shared/','host/')) or n in ('dotnet.exe','LICENSE.txt','ThirdPartyNotices.txt','pm261.exe','PresentMon-LICENSE.txt')]
                    ck(len(names)>200 and len(names)==len(set(names)) and 'dotnet.exe' in names and 'pm261.exe' in names,'No exact portable redistributables')
                    for n in sorted(names):put('runtime/'+n,read_bounded(rz,n))
                def candidate(n,srcpath):
                    rows1=[x for x in prov['files'] if x['path']==srcpath]
                    ck(len(rows1)==1,'Not unique in provenance: '+srcpath)
                    b=read('native-pilot-binaries/'+srcpath);h=sha(b)
                    ck(len(b)==rows1[0]['bytes'] and h==rows1[0]['sha256'],'Unknown candidate bytes: '+n)
                    if n in ('candidate/Nexora.Core.dll','candidate/Nexora.dll'):ck(commit.encode() in b,'Missing embedded commit')
                    key={'candidate/Nexora.dll':'studioSha256','candidate/native-runtime/nexora-host.exe':'hostSha256','candidate/native-pilot/nexora_native_ffi.dll':'nativeSha256'}.get(n)
                    if key:ck(proof[key]==h,'Binary differs from pilot proof')
                    put(n,b)
                for n in CAND:candidate('candidate/'+n,'managed-wpf-probe/'+n)
                for n in ('gpu_snapshot.exe','snapshot_series.exe'):candidate('probes/'+n,n)
                put('BUILD_PROVENANCE.json',read('BUILD_PROVENANCE.json'));put('native-pilot-proof.json',read('native-pilot-proof.json'))
                gui=parsed('gui-research-v15.json')
                ck(gui['source']==commit and gui['tree']==tree and gui['physicalAcceptance'] is False,'Different GUI source')
                gui_safe={}
                for kind,exename in GEXE.items():
                    r=gui['modes'][kind];rr=r.get('transfer',[])
                    ck(r.get('status')=='WINDOWS_VM_QA_PASSED' and rr and exename in {q['name'] for q in rr},'Exact tested GUI missing: '+kind)
                    safe=[]
                    for q in rr:
                        n=q['name'];ck(re.fullmatch('[A-Za-z0-9_.-]+',n) and n.lower().endswith(('.exe','.dll','.json')),'Unknown GUI binary')
                        b=read('gui-candidate-binaries/'+kind+'/'+n)
                        ck(q['sha256']==sha(b) and q['bytes']==len(b) and (n!=exename or sha(b)==r['executableSha256']),'GUI candidate bytes not verified')
                        put('gui/'+kind+'/'+n,b);safe.append(q)
                    gui_safe[kind]={'executable':exename,'files':safe}
                put('gui/MANIFEST.json',rec(dict(source=commit,tree=tree,physicalAcceptance=False,candidates=gui_safe)))
                for n in BINTOOLS:put(n,at_git(repo,commit,n))
                for n in ('THIRD_PARTY_NOTICES.md','prototypes/gui-v14/fixture/dashboard.json'):
                    put(n,at_git(repo,commit,n))
                put('BUILD_SOURCE.txt',(commit+'\n').encode());put('BUILD_TREE.txt',(tree+'\n').encode());put('RUNNER_EDITION.txt',b'17\n')
                inner_man=manifest(rows);add(p,'SHA256SUMS.txt',inner_man)
            # Verify finished payload independently, including closed-world names and every decompressed hash.
            pz.seek(0)
            with ZipFile(pz) as ch:
                ck(len(ch.infolist())==len(rows)+1 and set(ch.namelist())==set(rows)|{'SHA256SUMS.txt'},'Leaked extra or missing child member')
                for k,v in rows.items():
                    with ch.open(k) as f:ck(hashlib.file_digest(f,'sha256').hexdigest()==v,'Payload readback mismatch '+k)
            psize=pz.seek(0,2); pdig=digest(pz)
            pin=dict(schema='nexora.physical.qa.v17',sourceCommit=commit,sourceTree=tree,runnerEdition=17,runnerBytes=psize,runnerZipSha256=pdig,runnerManifestSha256=sha(inner_man),run=int(run),artifactSha256=artifact_hash,v16Sha256=V16,v15Sha256=V15,baselineRunnerV8Sha256=V8,physicalStatus='NOT_RUN',publisherSignature=False)
            others={'BUILD_IDENTITY.json':rec(pin),'README.md':at_git(repo,commit,'setup/physical-v17/BUNDLE.md'),'Start-NexoraV17PhysicalQA.ps1':at_git(repo,commit,'setup/physical-v17/Start-NexoraV17PhysicalQA.ps1'),'NexoraPhysicalPackage.ps1':at_git(repo,commit,'setup/physical-v15/NexoraPhysicalPackage.ps1')}
            digests={k:sha(v) for k,v in others.items()};digests.update({V16ZIP:V16,NEWZIP:pdig})
            with output.open('xb') as of,ZipFile(of,'w') as out:
                for k,v in sorted(others.items()):add(out,k,v)
                add(out,V16ZIP,vf);add(out,NEWZIP,pz);add(out,'SHA256SUMS.txt',manifest(digests))
    with ZipFile(output) as z:
        ck(len(z.infolist())==len(OUTFILES)+1 and set(z.namelist())==set(OUTFILES)|{'SHA256SUMS.txt'},'Incomplete final outer')
        for k,v in digests.items():
            with z.open(k) as f:ck(hashlib.file_digest(f,'sha256').hexdigest()==v,'Outer readback mismatch '+k)
    with output.open('rb') as f:print(json.dumps(dict(output=output.name,sha256=digest(f),bytes=output.stat().st_size,innerEntries=len(rows)+1,commit=commit,tree=tree,untouchedV16=True,physicalStatus='NOT_RUN')))
if __name__=='__main__':
    p=argparse.ArgumentParser(description=__doc__)
    for n in ('v16','artifact','repo','output'):p.add_argument('--'+n,type=Path,required=True)
    for n in ('artifact-hash','run','commit','tree'):p.add_argument('--'+n,required=True)
    a=p.parse_args();kit(**vars(a))
