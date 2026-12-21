[CmdletBinding()]
param([string]$Application,[string]$NativeHost,[string]$NativeDll,[string]$BuildParent,[string]$PublishedNotices,
      [string]$LogDirectory,
      [ValidatePattern('^[0-9a-f]{40}$')][string]$SourceCommit,
      [ValidatePattern('^[0-9a-f]{40}$')][string]$SourceTree)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
if ($env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_OS -cne 'Windows') {
    throw 'This producer exercises an isolated GitHub Windows build only.'
}
. (Join-Path $PSScriptRoot 'Invoke-NexoraQaChild.ps1')
function Run-V18($file,$argList) {
    & $file @argList | Out-Host
    if ($LASTEXITCODE -ne 0) {throw 'App-local publish or manifest verification failed.'}
}
$base=Join-Path $BuildParent ('app-local-v18-'+[guid]::NewGuid().ToString('N'))
$first=Join-Path $base 'first'
$final=Join-Path $base 'final'
$manifest=Join-Path $base 'nexora-app-local.sha256'
$noticeItems=@(Get-ChildItem -LiteralPath $PublishedNotices)
if ($noticeItems.Count -lt 4) {throw 'The exact Windows runtime requires redistributable notices.'}
$publish=@('publish',$Application,'-c','Release','--self-contained','true','-r','win-x64','-m:1','--disable-build-servers',
    "-p:NexoraNativePilotFile=$NativeDll","-p:NexoraNativePilotSha256=$(Get-NexoraQaSha256 $NativeDll)",
    "-p:NexoraRuntimeHostFile=$NativeHost","-p:NexoraRuntimeHostSha256=$(Get-NexoraQaSha256 $NativeHost)",
    "-p:SourceRevisionId=$SourceCommit",'-p:NexoraOwnedLabBuild=true','-p:DebugType=none','-p:DebugSymbols=false','-warnaserror')
$generator=Join-Path $PSScriptRoot 'v18_app_local_manifest.py'
Run-V18 'dotnet' ($publish + @('-o',$first))
Copy-Item -LiteralPath $PublishedNotices -Destination (Join-Path $first 'notices') -Recurse
Run-V18 'python' @('-B',$generator,'write',$first,$manifest)
$hash=Get-NexoraQaSha256 $manifest
Run-V18 'dotnet' ($publish + @('-o',$final,"-p:NexoraPortableRuntimeManifest=$manifest","-p:NexoraPortableRuntimeSha256=$hash"))
Copy-Item -LiteralPath $PublishedNotices -Destination (Join-Path $final 'notices') -Recurse
Run-V18 'python' @('-B',$generator,'verify',$final,$manifest)
if ((Get-NexoraQaSha256 (Join-Path $final 'nexora-app-local.sha256')) -cne $hash) {throw 'The pinned closure did not enter the final payload.'}
$exe=Join-Path $final 'Nexora.exe'
$pins=[ordered]@{}
$sentinels=@('DOTNET_NEXORA_V18_CANARY','COREHOST_NEXORA_V18_CANARY','CORECLR_NEXORA_V18_CANARY','COMPLUS_NEXORA_V18_CANARY','COR_NEXORA_V18_CANARY','DOTNET_ROOT','DOTNET_ROOT_X64')
foreach ($n in $sentinels) {$pins[$n]=[Environment]::GetEnvironmentVariable($n);[Environment]::SetEnvironmentVariable($n,(Join-Path $base 'intentionally-absent'))}
try {
    $observed=Invoke-NexoraQaChild -File $exe -Arguments @('--qa-v18-app-local-reopen') -TimeoutMilliseconds 94000 -CaptureProcessIdentity
    $observed | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-v18-app-local-positive.json') -Encoding utf8
    $proofLines=@($observed.stdout.Trim() -split '\r?\n')
    if ($observed.status -cne 'EXITED' -or $observed.exitCode -ne 0 -or $observed.stderr.Trim() -or
        $proofLines.Count -ne 4 -or
        $proofLines[0] -cne 'NEXORA V18 proof: native owned launcher reopened the exact local CLR without inherited overrides.') {
        throw 'Same-package reopen did not prove the actual local apphost/CLR under stripped overrides.'
    }
    $auto=[regex]::Match($proofLines[1],'^NEXORA V19 auto game observer: pid=(?<pid>[1-9][0-9]{0,9}) creationFileTime=(?<generation>[1-9][0-9]{1,18}) childExit=0 hold=1 release=1$')
    if (!$auto.Success) { throw 'Automatic hold and natural owned-fixture exit/restoration were not both witnessed.' }
    [ordered]@{schema='nexora.desktop-auto-game.v19';status='WINDOWS_VM_QA_PASSED';scope='read-only automatic game observer holds and releases on exact disposable Host lifetime; no renderer, game or FPS';
        sourceCommit=$SourceCommit;sourceTree=$SourceTree;pid=[long]$auto.Groups['pid'].Value;creationFileTime=[long]$auto.Groups['generation'].Value;childExit=0;transitions=@('hold','release');
        nativeHostSha256=Get-NexoraQaSha256 $NativeHost;physicalAcceptance=$false} |
        ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-v19-auto-game-observer.json') -Encoding utf8
    if ($proofLines[2] -cne 'NEXORA V20 desktop control: ACK 64/128/1000; STOP; EOF; owned worker/job failure; malformed frame rejected.') {
        throw 'V20 private Desktop IPC fixture did not complete all required rounds.'
    }
    $crash=[regex]::Match($proofLines[3],'^NEXORA V20 owned crash: hostPid=(?<host>[1-9][0-9]{0,9}) hostGeneration=(?<hostTime>[1-9][0-9]{1,18}) hostExit=86 workerPid=(?<worker>[1-9][0-9]{0,9}) workerGeneration=(?<workerTime>[1-9][0-9]{1,18}) workerExited=1$')
    if (!$crash.Success -or $crash.Groups['host'].Value -eq $crash.Groups['worker'].Value -or
        [long]$crash.Groups['hostTime'].Value -ge [long]$crash.Groups['workerTime'].Value) {
        throw 'Terminating the original disposable Host did not prove exit of its pinned active worker.'
    }
    [ordered]@{schema='nexora.desktop-control.v20';status='WINDOWS_VM_QA_PASSED';
        scope='Rust Host and exact app-local managed worker control fixture; no desktop/profile/game'; sourceCommit=$SourceCommit;sourceTree=$SourceTree;
        commandsAcknowledged=@(64,128,1000);repeatedHoldRelease=$true;newWorkerGenerations=$true;stop=$true;eof=$true;
        ownedWorkerFailure=$true;ownedJobRevocation=$true;malformedFrameRejected=$true;physicalAcceptance=$false;
        ownedHostCrash=[ordered]@{hostPid=[long]$crash.Groups['host'].Value;hostCreation=[long]$crash.Groups['hostTime'].Value;hostExit=86;
            workerPid=[long]$crash.Groups['worker'].Value;workerCreation=[long]$crash.Groups['workerTime'].Value;workerExited=$true}} |
        ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-v20-desktop-control.json') -Encoding utf8
    $unlisted=Join-Path $final 'unexpected-runtime-v18.txt'
    [IO.File]::WriteAllText($unlisted,'Test-owned closure mutation, never loaded.')
    try {
        $blocked=Invoke-NexoraQaChild -File $exe -Arguments @('--qa-v18-app-local-reopen') -TimeoutMilliseconds 48000 -CaptureProcessIdentity
        if ($blocked.status -cne 'EXITED' -or $blocked.exitCode -ne 1 -or $blocked.stdout -match 'proof:') {throw 'Unlisted module did not fail closed.'}
        $blocked | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-v18-app-local-unlisted.json') -Encoding utf8
    } finally {[IO.File]::Delete($unlisted)}
    $leaf=Join-Path $final 'notices/THIRD_PARTY_NOTICES.md'
    $original=[IO.File]::ReadAllBytes($leaf)
    if (!$original.Length -or $original.Length -gt 1048576) {throw 'Expected bounded non-code fixture.'}
    try {
        $other=[byte[]]$original.Clone();$other[0]=$other[0] -bxor 1
        [IO.File]::WriteAllBytes($leaf,$other)
        $blocked=Invoke-NexoraQaChild -File $exe -Arguments @('--qa-v18-app-local-reopen') -TimeoutMilliseconds 48000 -CaptureProcessIdentity
        if ($blocked.status -cne 'EXITED' -or $blocked.exitCode -ne 1 -or $blocked.stdout -match 'proof:') {throw 'Digest drift did not fail closed.'}
        $blocked | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-v18-app-local-drift.json') -Encoding utf8
    } finally {[IO.File]::WriteAllBytes($leaf,$original)}
    Run-V18 'python' @('-B',$generator,'verify',$final,$manifest)
} finally {
    foreach ($n in $sentinels) {[Environment]::SetEnvironmentVariable($n,$pins[$n])}
}
[ordered]@{schema='nexora.runtime.app-local-v18';status='WINDOWS_VM_QA_PASSED';scope='actual fixed apphost relaunch; no Explorer/display or physical claim';
    sourceCommit=$SourceCommit;sourceTree=$SourceTree;manifestSha256=$hash;appHostSha256=Get-NexoraQaSha256 $exe;
    studioSha256=Get-NexoraQaSha256 (Join-Path $final 'Nexora.dll');physicalAcceptance=$false} |
    ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-v18-app-local-verdict.json') -Encoding utf8
# Publish safe package inventory, never the clear app-local distribution on a public repository.
# This lets a privately reproduced copy distinguish exact hosted bytes from a new build.
$map = [ordered]@{}
foreach($file in @(Get-ChildItem -LiteralPath $final -File -Recurse)) {
    $relative = [IO.Path]::GetRelativePath($final, $file.FullName).Replace('\','/')
    $map[$relative] = Get-NexoraQaSha256 $file.FullName
}
$manifestFileRecords = @(Get-Content -LiteralPath $manifest | Select-Object -Skip 1).Count
$packageDirectoryCount = @(Get-ChildItem -LiteralPath $final -Directory -Recurse).Count
[ordered]@{schema='nexora.app-local.inventory.v19';sourceCommit=$SourceCommit;sourceTree=$SourceTree;
    manifestSha256=$hash;files=$map;physicalAcceptance=$false;dotnetSdk=(& dotnet --version).Trim();
    retainedPinPolicy=[ordered]@{manifestFileRecords=$manifestFileRecords; packageDirectories=$packageDirectoryCount;legacyLeaves=5;
        manifestLeaf=1;ancestorDirectoryCount='installation-path dependent';intent='retains verified file and directory generations; not an observed process handle count'}} |
    ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-v19-app-local-inventory.json') -Encoding utf8
# Wrong package layout cannot activate a physical fixture or fall through into the real Studio.
foreach ($invalid in @('--desktop-studio-v19-qa','--desktop-worker-v19-qa')) {
    $declined=Invoke-NexoraQaChild -File $exe -Arguments @($invalid) -TimeoutMilliseconds 10000 -CaptureProcessIdentity
    if ($declined.status -cne 'EXITED' -or $declined.exitCode -ne 2) {
        throw 'A desktop QA command accepted an unprepared disposable profile.'
    }
}
# Only explicit research artifact builds retain the fully licensed exact app-local payload, separate
# from the compact framework-dependent Studio used by the V15/V16/V17 baseline scenarios.
if ($env:NEXORA_V18_APP_LOCAL_ARTIFACT -ceq 'hosted') {
    Copy-Item -LiteralPath $final -Destination (Join-Path $LogDirectory 'app-local-studio-v18') -Recurse
}
