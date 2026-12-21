[CmdletBinding()]
param([ValidateSet('Verify','Stage','OwnedCancellation')][string]$Mode='Verify',[switch]$ConfirmStage,[switch]$ConfirmOwnedCancellation)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
if ($ConfirmStage.IsPresent -ne ($Mode -ceq 'Stage') -or
    $ConfirmOwnedCancellation.IsPresent -ne ($Mode -ceq 'OwnedCancellation')) {
    throw 'Select exactly the confirmation for the requested stage or owned cancellation mode.'
}
$old='NEXORA_Physical_QA_V17_Complete_Bundle.zip'
$pilot='NEXORA_V18_Programs.zip'
$names=@('BUILD_IDENTITY.json','README.md','NexoraPhysicalPackage.ps1','Start-NexoraV18PhysicalQA.ps1',$old,$pilot)
$frozen='93109ad8a52e214feaa4a838e37f3bb8a914047d9eaa02adf38065464beb74b0'
function Assert-RealV18([string]$Path) {
    $entry=Get-Item -LiteralPath $Path -Force
    while ($null -ne $entry) {
        if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) {throw 'Unexpected link in bundle path.'}
        $entry=if ($entry -is [IO.DirectoryInfo]) {$entry.Parent} else {$entry.Directory}
    }
}
function Measure-HeldV18([IO.FileStream]$Stream) {
    $Stream.Position=0
    $alg=[Security.Cryptography.SHA256]::Create()
    try {[BitConverter]::ToString($alg.ComputeHash($Stream)).Replace('-','').ToLowerInvariant()}
    finally {$alg.Dispose(); $Stream.Position=0}
}
function Read-HeldSmallV18([IO.FileStream]$Stream,[int]$Maximum) {
    if ($Stream.Length -lt 1 -or $Stream.Length -gt $Maximum) {throw 'Invalid receipt size.'}
    $Stream.Position=0
    $reader=[IO.StreamReader]::new($Stream,[Text.UTF8Encoding]::new($false,$true),$false,4096,$true)
    try {$reader.ReadToEnd()} finally {$reader.Dispose();$Stream.Position=0}
}
Assert-RealV18 $PSScriptRoot
$all=@(Get-ChildItem -LiteralPath $PSScriptRoot -Force)
if ($all.Count -ne $names.Count+1) {throw 'Use a fresh outer extraction with exactly the listed files.'}
foreach ($f in $all) {
    if ($f -isnot [IO.FileInfo] -or ($f.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        ($f.Name -cne 'SHA256SUMS.txt' -and $f.Name -cnotin $names)) {throw 'Unexpected outer member.'}
}
$leases=[Collections.Generic.Dictionary[string,IO.FileStream]]::new([StringComparer]::Ordinal)
try {
    foreach ($f in $all) {$leases.Add($f.Name,[IO.File]::Open($f.FullName,'Open','Read','Read'))}
    $hash=[Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    foreach ($line in (Read-HeldSmallV18 $leases['SHA256SUMS.txt'] 4096).TrimEnd([char]10).Split([char]10)) {
        if ($line -cnotmatch '^([0-9a-f]{64})  (.+)$' -or $Matches[2] -cnotin $names -or $hash.ContainsKey($Matches[2])) {
            throw 'Invalid outer manifest entry.'
        }
        $hash.Add($Matches[2],$Matches[1])
    }
    if ($hash.Count -ne $names.Count -or $hash[$old] -cne $frozen) {throw 'Incomplete manifest or changed frozen V17.'}
    foreach ($name in $names) {
        if ((Measure-HeldV18 $leases[$name]) -cne $hash[$name]) {throw 'Outer payload SHA mismatch.'}
    }
    $pin=(Read-HeldSmallV18 $leases['BUILD_IDENTITY.json'] 16384) | ConvertFrom-Json
    $ids=@($pin.sourceCommit,$pin.sourceTree,$pin.testedCommit,$pin.baseCommit)
    if ($pin.schema -cne 'nexora.physical.qa.v18' -or $pin.runnerEdition -ne 18 -or
        @($ids | Where-Object {$_ -cnotmatch '^[0-9a-f]{40}$'}).Count -ne 0 -or
        $pin.sourceCommit -ceq '5b49b6487af93dd70efe740810836b290036c031' -or
        $pin.sourceTree -ceq 'a82f1319d9274117ee5f90760462e4c9b649a79b' -or
        $pin.runnerBytes -le 0 -or $pin.runnerBytes -gt 768MB -or $pin.runnerBytes -ne $leases[$pilot].Length -or
        $pin.runnerZipSha256 -cne $hash[$pilot] -or $pin.runnerManifestSha256 -cnotmatch '^[0-9a-f]{64}$' -or
        $pin.v17Sha256 -cne $frozen -or $pin.v17ProgramsSha256 -cne 'ee96faef9c766eb89f6a01756171cb4482fc55f1274fd841fff69283f5e2df10' -or
        $pin.v17ManifestSha256 -cne '058898269dec40343d5567d687c861eab87a959473a639314a1b1ceca566ebce' -or
        $pin.artifactSha256 -cnotmatch '^[0-9a-f]{64}$' -or $pin.run -le 0 -or $pin.artifactId -le 0 -or
        $pin.physicalStatus -cne 'NOT_RUN' -or $pin.publisherSignature -isnot [bool] -or $pin.publisherSignature -or
        $pin.appLocalTrayScope -cnotin @('BLOCKED_PAYLOAD_NOT_INCLUDED','HOSTED_QA_ONLY') -or
        $pin.fourLaneScope -cnotin @('NOT_INCLUDED','HOSTED_QA_ONLY')) {throw 'Invalid exact V18 build identity.'}
    . (Join-Path $PSScriptRoot 'NexoraPhysicalPackage.ps1')
    $required=@('candidate/Nexora.exe','candidate/Nexora.dll','candidate/Nexora.Core.dll','candidate/Nexora.deps.json',
        'candidate/Nexora.runtimeconfig.json','candidate/native-runtime/nexora-host.exe','candidate/native-pilot/nexora_native_ffi.dll',
        'runtime/dotnet.exe','runtime/host/fxr/10.0.15/hostfxr.dll','runtime/shared/Microsoft.NETCore.App/10.0.15/coreclr.dll',
        'runtime/shared/Microsoft.WindowsDesktop.App/10.0.15/PresentationFramework.dll','runtime/pm261.exe','runtime/PresentMon-LICENSE.txt',
        'runtime/shared/Microsoft.NETCore.App/10.0.15/.version','runtime/shared/Microsoft.WindowsDesktop.App/10.0.15/.version',
        'runtime/ThirdPartyNotices.txt','runtime/LICENSE.txt','evidence/source-identity.json','evidence/BUILD_PROVENANCE.json',
        'evidence/native-pilot-proof.json','evidence/QA_GIT_PROVENANCE.json','lab/nexora-cleanup-owned-qa.exe','setup/native-pilot-bench/Invoke-NexoraQaChild.ps1',
        'setup/native-pilot-bench/Read-NexoraRuntimeV17Active.ps1','setup/gpu-v17/Read-NexoraGpuEngines.ps1',
        'setup/gpu-v17/GpuEngineRows.ps1','setup/analyze_presentmon.py','setup/capture_pairs.py','THIRD_PARTY_NOTICES.md')
    if ($pin.appLocalTrayScope -ceq 'HOSTED_QA_ONLY') {
        $required+=@('evidence/native-v18-app-local-verdict.json','app-local/nexora-app-local.sha256','app-local/Nexora.exe','app-local/Nexora.dll',
            'app-local/hostfxr.dll','app-local/hostpolicy.dll','app-local/coreclr.dll','app-local/PresentationFramework.dll')
    }
    if ($pin.fourLaneScope -ceq 'HOSTED_QA_ONLY') {
        if ($pin.extendedArtifactSha256 -cnotmatch '^[0-9a-f]{64}$') {throw 'Invalid hosted four-lane artifact SHA.'}
        $required+=@('evidence/native-scanner-four-lanes-v18.json')
    } elseif ($null -ne $pin.extendedArtifactSha256) {throw 'Unexpected hosted four-lane artifact SHA.'}
    $invoke=@{Zip=(Join-Path $PSScriptRoot $pilot);Pin=$pin;Required=$required}
    $stage=$null
    if ($Mode -cne 'Verify') {
        if ($env:OS -cne 'Windows_NT' -or ![Environment]::Is64BitProcess) {throw 'Staging requires x64 Windows.'}
        $self=[Security.Principal.WindowsIdentity]::GetCurrent()
        try {
            if (([Security.Principal.WindowsPrincipal]::new($self)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {throw 'Use ordinary user rights.'}
        } finally {$self.Dispose()}
        $tmp=[IO.Path]::GetFullPath([IO.Path]::GetTempPath());Assert-RealV18 $tmp
        $disk=[IO.DriveInfo]::new([IO.Path]::GetPathRoot($tmp))
        if ($disk.DriveType -ne 'Fixed' -or $disk.DriveFormat -cne 'NTFS' -or $disk.AvailableFreeSpace -lt 3GB) {throw 'Need local fixed NTFS with 3 GiB free.'}
        $stage=Join-Path $tmp ('NEXORA-V18-'+[guid]::NewGuid().ToString('N'))
        $invoke['Stage']=$stage
    }
    $receipt=Test-NexoraPhysicalRunnerArchive @invoke
    if ($Mode -ceq 'OwnedCancellation') {
        $manifestPath=Join-Path $stage 'SHA256SUMS.txt'
        $qaPath=Join-Path $stage 'setup/native-pilot-bench/Invoke-NexoraQaChild.ps1'
        $exe=Join-Path $stage 'lab/nexora-cleanup-owned-qa.exe'
        foreach ($path in @($manifestPath,$qaPath,$exe)) {Assert-RealV18 $path}
        $manifestHold=[IO.File]::Open($manifestPath,'Open','Read','Read')
        try {
            if ((Measure-HeldV18 $manifestHold) -cne $pin.runnerManifestSha256) {throw 'Invalid staged manifest digest.'}
            $requiredPins=@{}
            foreach ($line in (Read-HeldSmallV18 $manifestHold 524288).TrimEnd([char]10).Split([char]10)) {
                if ($line -cmatch '^([a-f0-9]{64})  (lab/nexora-cleanup-owned-qa\.exe|setup/native-pilot-bench/Invoke-NexoraQaChild\.ps1)$') {
                    if ($requiredPins.ContainsKey($Matches[2])) {throw 'Repeated cancellation scenario member.'}
                    $requiredPins[$Matches[2]]=$Matches[1]
                }
            }
            if ($requiredPins.Count -ne 2) {throw 'Missing exact cancellation scenario members.'}
            $scriptHold=[IO.File]::Open($qaPath,'Open','Read','Read')
            try {
                $exeHold=[IO.File]::Open($exe,'Open','Read','Read')
                try {
                    if ((Measure-HeldV18 $scriptHold) -cne $requiredPins['setup/native-pilot-bench/Invoke-NexoraQaChild.ps1'] -or
                        (Measure-HeldV18 $exeHold) -cne $requiredPins['lab/nexora-cleanup-owned-qa.exe']) {
                        throw 'Verified lab executable or invocation helper changed.'
                    }
                    $fixture=Join-Path $stage ('cancel-fixture-'+[guid]::NewGuid().ToString('N'))
                    $null=New-Item -ItemType Directory -Path $fixture -ErrorAction Stop
                    Assert-RealV18 $fixture
                    . $qaPath
                    $name='windows::fixture_executor::v17_tests::cancelled_batch_does_not_resume_if_signal_was_transient'
                    $started=[DateTimeOffset]::UtcNow
                    $result=Invoke-NexoraQaChild -File $exe -Arguments @($name,'--exact','--test-threads=1','--format','pretty','--color','never') `
                         -TimeoutMilliseconds 60000 -MaximumCharacters 16384 -CaptureProcessIdentity -OwnedFixtureDirectory $fixture
                    $remaining=@(Get-ChildItem -LiteralPath $fixture -Force)
                    $emptyOwnedSandbox=$false
                    if ($remaining.Count -eq 1 -and $result.processId -is [int] -and $result.processId -gt 0 -and
                        $remaining[0] -is [IO.DirectoryInfo] -and
                        !($remaining[0].Attributes -band [IO.FileAttributes]::ReparsePoint) -and
                        $remaining[0].Name -cmatch ('^Nexora-V15-Owned-QA-'+$result.processId+'-[0-9]{1,39}-[0-9]{1,20}$')) {
                        Assert-RealV18 $remaining[0].FullName
                        $emptyOwnedSandbox=@(Get-ChildItem -LiteralPath $remaining[0].FullName -Force).Count -eq 0
                    }
                    $lines=@($result.stdout -split '\r?\n' | Where-Object {$_ -cne ''})
                    $verbatim=($lines.Count -eq 3 -and $lines[0] -ceq 'running 1 test' -and
                        $lines[1] -ceq ('test '+$name+' ... ok') -and
                        $lines[2] -cmatch '^test result: ok\. 1 passed; 0 failed; 0 ignored; 0 measured; [0-9]+ filtered out; finished in [0-9]+(\.[0-9]+)?s$')
                    $outcome=if ($result.status -ceq 'EXITED' -and $result.exitCode -is [int] -and $result.exitCode -eq 0 -and
                        $result.processId -is [int] -and $result.processId -gt 0 -and
                        $result.processCreatedFileTime -cmatch '^\d{15,20}$' -and !$result.stderr.Trim() -and
                        $emptyOwnedSandbox -and $verbatim) {'SCENARIO_PASSED'} else {'FAILED'}
                    # Keep untrusted child failure bytes local; never place possible private file paths in the portable receipt.
                    if ($outcome -cne 'SCENARIO_PASSED') {
                        $private=Join-Path $stage 'LOCAL-ONLY-UNREDACTED-cancellation.json'
                        $privateFile=[IO.File]::Open($private,'CreateNew','Write','None')
                        try {$bytes=[Text.UTF8Encoding]::new($false).GetBytes(($result | ConvertTo-Json -Depth 8));$privateFile.Write($bytes,0,$bytes.Length)}
                        finally {$privateFile.Dispose()}
                    }
                    $record=[pscustomobject]@{schema='nexora.qa.owned-cancellation.v18';scope=$Mode;candidate='V18';commit=$pin.sourceCommit;
                        tree=$pin.sourceTree;programsSha256=$receipt.inner_sha256;labSha256=$requiredPins['lab/nexora-cleanup-owned-qa.exe'];
                        startedUtc=$started.ToString('O');finishedUtc=[DateTimeOffset]::UtcNow.ToString('O');result=$outcome;
                        raw=if($outcome -ceq 'SCENARIO_PASSED'){$lines}else{$null};
                        childStatus=$result.status;childExit=$result.exitCode;childPid=$result.processId;childCreation=$result.processCreatedFileTime;
                        elapsedMilliseconds=$result.elapsedMilliseconds;remainingFixtureEntries=$remaining.Count;verifiedEmptyOwnedSandbox=$emptyOwnedSandbox;
                        binaryStarted=([int]$result.processId -gt 0);physicalAcceptance=$false}
                    $json=$record | ConvertTo-Json -Depth 8
                    $outPath=Join-Path $stage 'owned-cancellation-v18-receipt.json'
                    $outFile=[IO.File]::Open($outPath,'CreateNew','Write','None')
                    try {$raw=[Text.UTF8Encoding]::new($false).GetBytes($json);$outFile.Write($raw,0,$raw.Length);$outFile.Flush($true)}
                    finally {$outFile.Dispose()}
                    $json
                    if ($outcome -cne 'SCENARIO_PASSED') {throw 'Owned cancellation scenario did not pass; keep the receipt.'}
                } finally {$exeHold.Dispose()}
            } finally {$scriptHold.Dispose()}
        } finally {$manifestHold.Dispose()}
    } else {
        [pscustomobject]@{scope=$Mode;candidate='V18';commit=$pin.sourceCommit;tree=$pin.sourceTree;checkedPayloadFiles=$receipt.files;
            baselineV17Sha256=$frozen;programsSha256=$receipt.inner_sha256;appLocalTrayScope=$pin.appLocalTrayScope;fourLaneScope=$pin.fourLaneScope;
            binaryStarted=$false;physicalAcceptance=$false;stagedTo=$stage} | ConvertTo-Json
    }
} finally {foreach ($l in $leases.Values) {$l.Dispose()}}
