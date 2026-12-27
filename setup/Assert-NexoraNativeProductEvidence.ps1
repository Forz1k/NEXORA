[CmdletBinding()]
param([Parameter(Mandatory)][string]$ReceiptJson,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{40}$')][string]$ExpectedCommit,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{40}$')][string]$ExpectedTree)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
# Pure receipt validator; never runs a binary, reads a profile or grants authority.
if ($ReceiptJson.Length -gt 262144){throw 'Receipt bound.'}
$r=$ReceiptJson|ConvertFrom-Json
function Need([bool]$Ok,[string]$Reason){if(!$Ok){throw "Native product evidence: $Reason"}}
$fields=@('schema','sourceCommit','sourceTree','testedCommit','testedTree','repositoryPrivate','compiler','target','crtStatic',
    'nativeFeatures','exports','rustNoticeCount','rustNoticeDigests','dotnetSdk','hostSha256','ffiSha256','studioExeSha256',
    'studioAssemblySha256','studioFileCount','frameworkDependent','ownedLabEnabled','productBindingRestored','originalBytesUnchanged',
    'installerRegistrationAbsent','startupAbsent','profileAbsent','ownedProcessesGone','ownedReadOnlyFixturesGone','privateRuntimeInstaller',
    'installedSlotMigration','windowsClient','physicalAcceptance','releaseApproved','cases','scratchDeleted','result')
Need ((($r.PSObject.Properties.Name|Sort-Object)-join '|') -ceq (($fields|Sort-Object)-join '|')) 'exact receipt fields'
Need ($r.schema -ceq 'nexora.native-product-disposable.v43' -and $r.result -ceq 'HOSTED_NATIVE_PRODUCT_BINDING_PASSED' -and
    $r.sourceCommit -ceq $ExpectedCommit -and $r.testedCommit -ceq $ExpectedCommit -and
    $r.sourceTree -ceq $ExpectedTree -and $r.testedTree -ceq $ExpectedTree) 'exact provenance'
Need ($r.repositoryPrivate -is [bool] -and $r.compiler -cmatch '(?m)^release: 1\.100\.1\s*$' -and
    $r.compiler -cmatch '(?m)^host: x86_64-pc-windows-msvc\s*$' -and $r.target -ceq 'x86_64-pc-windows-msvc' -and
    $r.dotnetSdk -cmatch '^10\.\d+\.\d+$' -and @($r.nativeFeatures).Count -eq 0 -and $r.exports -eq 14 -and
    $r.rustNoticeCount -eq 15 -and $r.studioFileCount -gt 0) 'compiler, feature, export and notice scope'
foreach($name in @('crtStatic','frameworkDependent','productBindingRestored','originalBytesUnchanged','installerRegistrationAbsent',
    'startupAbsent','profileAbsent','ownedProcessesGone','ownedReadOnlyFixturesGone','scratchDeleted')){
    Need ($r.$name -is [bool] -and $r.$name -eq $true) $name
}
foreach($name in @('ownedLabEnabled','physicalAcceptance','releaseApproved')){
    Need ($r.$name -is [bool] -and $r.$name -eq $false) $name
}
Need ($r.privateRuntimeInstaller -ceq 'NOT_RUN_PRIVATE_GUARD' -and $r.installedSlotMigration -ceq 'NOT_RUN_PRIVATE_GUARD' -and
    $r.windowsClient -ceq 'NOT_RUN') 'no private installation or physical acceptance claim'
foreach($name in @('hostSha256','ffiSha256','studioExeSha256','studioAssemblySha256')){
    Need ($r.$name -cmatch '^[0-9a-f]{64}$') $name
}

$legalNames=@('COPYRIGHT-library.html','licenses/Apache-2.0.txt','licenses/BSD-2-Clause.txt','licenses/CC-BY-SA-4.0.txt','licenses/GCC-exception-3.1.txt','licenses/GPL-2.0-only.txt','licenses/GPL-3.0-or-later.txt','licenses/ISC.txt','licenses/LLVM-exception.txt','licenses/MIT.txt','licenses/NCSA.txt','licenses/OFL-1.1.txt','licenses/Unicode-3.0.txt','compiler-builtins-LICENSE.txt','libm-LICENSE.txt')
Need ((($r.rustNoticeDigests.PSObject.Properties.Name|Sort-Object)-join '|') -ceq (($legalNames|Sort-Object)-join '|')) 'exact legal notice names'
foreach($prop in $r.rustNoticeDigests.PSObject.Properties){Need ($prop.Value -cmatch '^[0-9a-f]{64}$') 'notice hash'}
$wanted=@('product-read-only-ffi','product-pinned-host','production-denies-owned-lab','changed-dll-rejected','missing-dll-rejected',
    'changed-host-rejected','missing-host-rejected','restored-read-only-ffi','restored-pinned-host')
$exits=@(0,0,2,1,1,1,1,0,0)
Need (@($r.cases).Count -eq $wanted.Count) 'all nine actual fixture receipts'
$generations=[Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
$scannerProof=@('NEXORA streaming scanner proof: recursive small batches, managed cancellation, and repeat after close.',
    'NEXORA V10 native Windows proof: ABI, diagnostics parity, read-only scan, memory, process and monotonic counters.',
    'NEXORA Care V16: full normalized MSI and application dump plans agree; malformed, fresh, unrelated leaves preserved.')
$hostProof='NEXORA named Runtime V13 proof: authenticated local reconnect to same Host and bounded shutdown.'
for($i=0;$i -lt $wanted.Count;$i++){
    $case=$r.cases[$i]
    Need ($case.name -ceq $wanted[$i] -and $case.exit -eq $exits[$i] -and
        $case.pid -gt 0 -and $case.creationFileTime -cmatch '^[1-9][0-9]{1,18}$' -and $case.elapsedMs -gt 0 -and
        $generations.Add(('{0}/{1}' -f $case.pid,$case.creationFileTime))) 'actual fixture identity/status'
    $stdout=([string]$case.stdout).Trim();$stderr=([string]$case.stderr).Trim()
    switch($case.name){
        {$_ -in @('product-read-only-ffi','restored-read-only-ffi')} {
            Need ($stderr.Length -eq 0) 'scanner errors'
            $lines=@($stdout -split '\r?\n')
            foreach($line in $scannerProof){Need ($lines -ccontains $line) 'scanner proof line'}
        }
        {$_ -in @('product-pinned-host','restored-pinned-host')} {Need ($stderr.Length -eq 0 -and $stdout -ceq $hostProof) 'authenticated host proof'}
        'production-denies-owned-lab' {Need ($stdout.Length -eq 0 -and $stderr.Length -eq 0) 'production lab denial'}
        'changed-dll-rejected' {Need ($stdout.Length -eq 0 -and $stderr -ceq 'InvalidDataException: Native DLL does not match the digest embedded at build.') 'tampered DLL denial'}
        'missing-dll-rejected' {Need ($stdout.Length -eq 0 -and $stderr -ceq 'InvalidDataException: Native module path could not be pinned.') 'missing DLL denial'}
        {$_ -in @('changed-host-rejected','missing-host-rejected')} {Need ($stdout.Length -eq 0 -and $stderr -ceq 'Named Rust Runtime fixture: InvalidDataException') 'host digest/pin denial'}
        default {throw 'Unexpected case.'}
    }
}
Write-Output 'NEXORA_NATIVE_PRODUCT_RECEIPT_VALIDATED'
