[CmdletBinding()]
param([string]$ScratchParent=[IO.Path]::GetTempPath())
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. (Join-Path (Split-Path -Parent $PSScriptRoot) 'NexoraPhysicalPackage.ps1')
Add-Type -AssemblyName System.IO.Compression
function Sha([byte[]]$Bytes) {
    $stream=[IO.MemoryStream]::new($Bytes)
    try { Get-PhysicalStreamSha $stream } finally { $stream.Dispose() }
}
function Fixture([string]$Path,[string]$Change) {
    $map=[ordered]@{
        'BUILD_SOURCE.txt'=$commit; 'BUILD_TREE.txt'=$tree; 'RUNNER_EDITION.txt'='8'
        'dummy/data.txt'='Inert QA data'; 'Run-Video-QA.ps1'='inert launcher fixture'
        'native-smoke/Nexora.Core.dll'='inert dependency fixture'; 'nexora-host.exe'='inert executable fixture'
    }
    $manifest=[Text.StringBuilder]::new()
    if ($Change -ceq 'source') { $map['BUILD_SOURCE.txt']='c'*40 }
    foreach ($name in $map.Keys) {
        $hash=Sha ([Text.Encoding]::ASCII.GetBytes($map[$name]))
        $null=$manifest.AppendLine("$hash  $name")
    }
    $map['SHA256SUMS.txt']=$manifest.ToString().Replace([string][char]13,[string]::Empty)
    if ($Change -ceq 'extra') { $map['extra.txt']='unlisted inert data' }
    if ($Change -ceq 'member') { $map['dummy/data.txt']='changed inert data' }
    if ($Change -ceq 'dll-with-original-launcher') { $map['native-smoke/Nexora.Core.dll']='changed inert dependency' }
    if ($Change -ceq 'exe-substitution') { $map['nexora-host.exe']='changed inert executable' }
    if ($Change -ceq 'absent') { $map.Remove('dummy/data.txt') }
    if ($Change -ceq 'reserved') { $map['dummy/NUL.txt']='inert data' }
    $stream=[IO.File]::Open($Path,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try {
        $archive=[IO.Compression.ZipArchive]::new($stream,[IO.Compression.ZipArchiveMode]::Create,$true)
        try {
            foreach($name in $map.Keys) {
                $entry=$archive.CreateEntry([string]$name)
                $bytes=[Text.Encoding]::ASCII.GetBytes($map[$name])
                $out=$entry.Open()
                try { $out.Write($bytes,0,$bytes.Length) } finally { $out.Dispose() }
            }
        } finally { $archive.Dispose() }
    } finally { $stream.Dispose() }
    return [pscustomobject]@{
        schema='nexora.physical.qa.v15'; sourceCommit=$commit; sourceTree=$tree
        runnerZipSha256=Sha ([IO.File]::ReadAllBytes($Path)); runnerManifestSha256=Sha ([Text.Encoding]::ASCII.GetBytes($map['SHA256SUMS.txt']))
        runnerEdition=8;runnerBytes=(Get-Item -LiteralPath $Path).Length
    }
}
function Reject([string]$Name,[scriptblock]$Test,[string]$Message) {
    $rejected=$false
    try { & $Test | Out-Null }
    catch {
        if ($_.Exception.Message -notlike "*$Message*") { throw "Unexpected rejection for $($Name): $_" }
        $rejected=$true
    }
    if (!$rejected) { throw "Not rejected: $Name" }
    "PASS (inert negative): $Name"
}
$root=Join-Path $ScratchParent ('NEXORA-Package-Fixture-'+[Guid]::NewGuid().ToString('N'))
if (Test-Path -LiteralPath $root) { throw 'Fixture root exists.' }
$null=[IO.Directory]::CreateDirectory($root)
$commit='a'*40
$tree='b'*40
$required=@('BUILD_SOURCE.txt','BUILD_TREE.txt','RUNNER_EDITION.txt','dummy/data.txt',
    'Run-Video-QA.ps1','native-smoke/Nexora.Core.dll','nexora-host.exe')
try {
    $good=Join-Path $root 'original.zip'
    $pin=Fixture $good 'none'
    $receipt=Join-Path $root 'exact.json'
    [IO.File]::WriteAllText($receipt,($pin | ConvertTo-Json))
    $null=Read-PhysicalRunnerPin $receipt
    $stage=Join-Path $root 'Never_executed'
    $actual=Test-NexoraPhysicalRunnerArchive -Zip $good -Pin $pin -Required $required
    if ($actual.files -ne $required.Count -or (Test-Path -LiteralPath $stage)) { throw 'Verification-only test did not preserve scope.' }
    $actual=Test-NexoraPhysicalRunnerArchive -Zip $good -Pin $pin -Required $required -Stage $stage
    if ($actual.source -cne $commit -or [IO.File]::ReadAllText((Join-Path $stage 'dummy/data.txt')) -cne 'Inert QA data') {
        throw 'Staging did not preserve the checked bytes.'
    }
    'PASS (inert positive): original ZIP verify and separately staged bytes'
    $refuse=Join-Path $root 'Must_not_be_created'
    foreach ($row in @(@('extra','unlisted'),@('member','hash mismatch'),@('absent','exactly the same'),@('source','edition mismatch'),
                      @('reserved','Unsafe ZIP path segment'),
                      @('dll-with-original-launcher','hash mismatch'),@('exe-substitution','hash mismatch'))) {
        $path=Join-Path $root ($row[0]+'.zip')
        $alternate=Fixture $path $row[0]
        if ($row[0] -ceq 'member') {
            Reject 'wrong original ZIP SHA' { Test-NexoraPhysicalRunnerArchive -Zip $path -Pin $pin -Required $required -Stage $refuse } 'size/SHA-256 pin'
        }
        Reject $row[0] { Test-NexoraPhysicalRunnerArchive -Zip $path -Pin $alternate -Required $required -Stage $refuse } $row[1]
        if (Test-Path -LiteralPath $refuse) { throw 'Rejected ZIP was extracted.' }
    }
    Reject 'missing embedded portable dependency' { Test-NexoraPhysicalRunnerArchive -Zip $good -Pin $pin -Required ($required+@('different.txt')) -Stage $refuse } 'dependency is missing'
    $badPin=$pin.PSObject.Copy()
    $badPin.runnerManifestSha256='0'*64
    Reject 'separate manifest pin' { Test-NexoraPhysicalRunnerArchive -Zip $good -Pin $badPin -Required $required -Stage $refuse } 'delivery pin'
    Reject 'existing extraction' { Test-NexoraPhysicalRunnerArchive -Zip $good -Pin $pin -Required $required -Stage $stage } 'fresh staging directory'

    $reportPath=Join-Path $root 'runner.v5.json'
    $now=[DateTimeOffset]::UtcNow
    $argsUnderTest=@{Report=$reportPath;Scenario='native-scanner';Pin=$pin;ExitCode=0;NotBefore=$now.AddSeconds(-1);NotAfter=$now.AddSeconds(1)}
    if ((Get-NexoraPhysicalScenarioResult @argsUnderTest).status -cne 'INCOMPLETE') { throw 'Missing report passed.' }
    [IO.File]::WriteAllText($reportPath,'{"unclosed":')
    if ((Get-NexoraPhysicalScenarioResult @argsUnderTest).status -cne 'INVALID_EVIDENCE') { throw 'Truncated report passed.' }
    $body=[ordered]@{schema='nexora.portable.suite.v5';runner_edition=8;scenario='native-scanner';source_commit=$commit
        source_tree=$tree;package_manifest_sha256=$pin.runnerManifestSha256;outcome='PASS';started_at=$now.ToString('O');ended_at=$now.ToString('O')
        results=@(@{scenario='native-scanner';status='PASS';evidence='test-only contract data'})}
    [IO.File]::WriteAllText($reportPath,($body | ConvertTo-Json -Depth 6))
    if ((Get-NexoraPhysicalScenarioResult @argsUnderTest).status -cne 'PASS') { throw 'Complete synthetic schema fixture not accepted.' }
    $argsUnderTest.ExitCode=3
    if ((Get-NexoraPhysicalScenarioResult @argsUnderTest).status -cne 'INVALID_EVIDENCE') { throw 'Mismatched process exit passed.' }
    $argsUnderTest.ExitCode=0
    $body.source_tree='c'*40
    [IO.File]::WriteAllText($reportPath,($body | ConvertTo-Json -Depth 6))
    if ((Get-NexoraPhysicalScenarioResult @argsUnderTest).status -cne 'INVALID_EVIDENCE') { throw 'Wrong tree report passed.' }
    $body.source_tree=$tree
    $body.started_at=$now.AddHours(-1).ToString('O')
    [IO.File]::WriteAllText($reportPath,($body | ConvertTo-Json -Depth 6))
    if ((Get-NexoraPhysicalScenarioResult @argsUnderTest).status -cne 'INVALID_EVIDENCE') { throw 'Stale report passed.' }
    'PASS (inert reports): valid, absent, malformed, exit disagreement, wrong tree, stale'
    $body.started_at=$now.ToString('O')
    $body.scenario='native-runtime-soak'
    $body.results[0].scenario=$body.scenario
    $argsUnderTest.Scenario=$body.scenario
    $body.results[0].evidence=@{raw='native-runtime-v14-soak.jsonl';independent_verification=@{
        status='PASS';hour_completed=$false;host_exit_verified=$true;coverage_ms=1650000;reconnects=25;samples=330
    }}
    [IO.File]::WriteAllText($reportPath,($body | ConvertTo-Json -Depth 6))
    if ((Get-NexoraPhysicalScenarioResult @argsUnderTest).status -cne 'INVALID_EVIDENCE') {
        throw 'Interrupted duration report accepted as a completed hour.'
    }
    'PASS (inert reports): interrupted duration cannot masquerade as an hour'
    $outputFolder=Join-Path $root 'archive-scope'
    $null=[IO.Directory]::CreateDirectory($outputFolder)
    [IO.File]::WriteAllText((Join-Path $outputFolder 'physical-dispatch.ndjson'),'owned inert evidence')
    $payloadFolder=Join-Path $outputFolder 'runner'
    $null=[IO.Directory]::CreateDirectory($payloadFolder)
    [IO.File]::WriteAllText((Join-Path $payloadFolder 'not-evidence.json'),'inert dependency')
    $resultZip=Export-NexoraPhysicalEvidence -Root $outputFolder
    $testStream=[IO.File]::OpenRead($resultZip)
    try {
        $testZip=[IO.Compression.ZipArchive]::new($testStream,[IO.Compression.ZipArchiveMode]::Read,$true)
        try {
            if ($testZip.Entries.Count -ne 1 -or $testZip.Entries[0].FullName -cne 'physical-dispatch.ndjson') {
                throw 'Result archive recursed into the staged Runner or omitted evidence.'
            }
        } finally { $testZip.Dispose() }
    } finally { $testStream.Dispose() }
    'PASS (inert positive): results archive excludes staged Runner'

} finally {
    # Only this randomly named test-owned directory was ever written.
    Remove-Item -LiteralPath $root -Recurse -Force
}
