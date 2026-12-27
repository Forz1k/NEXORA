[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
# Only synthetic JSON fixtures, not a hosted/physical acceptance or executable run.
$validator=Join-Path $PSScriptRoot 'Assert-NexoraNativeProductEvidence.ps1'
$commit='1'*40;$tree='2'*40;$sha='3'*64
function Fixture {
    $cases=@();$i=0
    foreach($name in @('product-read-only-ffi','product-pinned-host','production-denies-owned-lab','changed-dll-rejected','missing-dll-rejected','changed-host-rejected','missing-host-rejected','restored-read-only-ffi','restored-pinned-host')){
        $out='';$err='';$code=0
        switch($name){
            {$_ -in @('product-read-only-ffi','restored-read-only-ffi')} {
                $out=@('NEXORA streaming scanner proof: recursive small batches, managed cancellation, and repeat after close.',
                    'NEXORA V10 native Windows proof: ABI, diagnostics parity, read-only scan, memory, process and monotonic counters.',
                    'NEXORA Care V16: full normalized MSI and application dump plans agree; malformed, fresh, unrelated leaves preserved.')-join "`n"
            }
            {$_ -in @('product-pinned-host','restored-pinned-host')} {$out='NEXORA named Runtime V13 proof: authenticated local reconnect to same Host and bounded shutdown.'}
            'production-denies-owned-lab' {$code=2}
            'changed-dll-rejected' {$code=1;$err='InvalidDataException: Native DLL does not match the digest embedded at build.'}
            'missing-dll-rejected' {$code=1;$err='InvalidDataException: Native module path could not be pinned.'}
            {$_ -in @('changed-host-rejected','missing-host-rejected')} {$code=1;$err='Named Rust Runtime fixture: InvalidDataException'}
        }
        $i++;$cases+=@{name=$name;exit=$code;pid=$i+100;creationFileTime=('1400000000000000'+$i);elapsedMs=5;stdout=$out;stderr=$err}
    }
    $notices=[ordered]@{}
    foreach($notice in @('COPYRIGHT-library.html','licenses/Apache-2.0.txt','licenses/BSD-2-Clause.txt','licenses/CC-BY-SA-4.0.txt','licenses/GCC-exception-3.1.txt','licenses/GPL-2.0-only.txt','licenses/GPL-3.0-or-later.txt','licenses/ISC.txt','licenses/LLVM-exception.txt','licenses/MIT.txt','licenses/NCSA.txt','licenses/OFL-1.1.txt','licenses/Unicode-3.0.txt','compiler-builtins-LICENSE.txt','libm-LICENSE.txt')){$notices[$notice]=$sha}
    [ordered]@{schema='nexora.native-product-disposable.v43';sourceCommit=$commit;sourceTree=$tree;testedCommit=$commit;testedTree=$tree;
        repositoryPrivate=$false;compiler="release: 1.100.1`nhost: x86_64-pc-windows-msvc";target='x86_64-pc-windows-msvc';crtStatic=$true;
        nativeFeatures=@();exports=14;rustNoticeCount=15;rustNoticeDigests=$notices;dotnetSdk='10.0.404';hostSha256=$sha;ffiSha256=$sha;
        studioExeSha256=$sha;studioAssemblySha256=$sha;studioFileCount=10;frameworkDependent=$true;ownedLabEnabled=$false;
        productBindingRestored=$true;originalBytesUnchanged=$true;installerRegistrationAbsent=$true;startupAbsent=$true;profileAbsent=$true;
        ownedProcessesGone=$true;ownedReadOnlyFixturesGone=$true;privateRuntimeInstaller='NOT_RUN_PRIVATE_GUARD';installedSlotMigration='NOT_RUN_PRIVATE_GUARD';
        windowsClient='NOT_RUN';physicalAcceptance=$false;releaseApproved=$false;cases=$cases;scratchDeleted=$true;result='HOSTED_NATIVE_PRODUCT_BINDING_PASSED'}
}
function Check($fixture){ & $validator -ReceiptJson ($fixture|ConvertTo-Json -Depth 7 -Compress) -ExpectedCommit $commit -ExpectedTree $tree }
if ((Check (Fixture)) -cne 'NEXORA_NATIVE_PRODUCT_RECEIPT_VALIDATED'){throw 'Synthetic valid shape refused.'}
$negative=@(
    {param($f)$f.sourceTree='4'*40},
    {param($f)$f.cases=@($f.cases|Select-Object -SkipLast 1)},
    {param($f)$f.ownedLabEnabled=$true},
    {param($f)$f.exports=15},
    {param($f)$f.scratchDeleted=$false},
    {param($f)$f.privateRuntimeInstaller='PASS'},
    {param($f)$f.cases[3].exit=0},
    {param($f)$f.cases[4].stderr='different failure'},
    {param($f)$f.cases[5].pid=$f.cases[4].pid;$f.cases[5].creationFileTime=$f.cases[4].creationFileTime},
    {param($f)$f.cases[0].stdout='no actual scanner marker'},
    {param($f)$f.rustNoticeDigests.Remove('COPYRIGHT-library.html')},
    {param($f)$f['payloadZip']='unexpected'},
    {param($f)$f.physicalAcceptance=$true},
    {param($f)$f.frameworkDependent='true'},
    {param($f)$f.nativeFeatures=@('owned-lab')}
)
$count=1
foreach($mutate in $negative){
    $fixture=Fixture;& $mutate $fixture|Out-Null
    $refused=$false
    try {Check $fixture|Out-Null}catch{$refused=$true}
    if(!$refused){throw "Synthetic negative receipt $count accepted."}
    $count++
}
Write-Output "Synthetic native product receipt validator: $count/$count cases. No Windows execution claimed."
