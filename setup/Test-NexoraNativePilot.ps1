[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$LogDirectory,
    [Parameter(Mandatory)][string]$SourceCommit,
    [Parameter(Mandatory)][string]$PackageCommit
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or !$env:GITHUB_ACTIONS -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
    $env:RUNNER_OS -ne 'Windows' -or $SourceCommit -cnotmatch '^[a-f0-9]{40}$' -or $PackageCommit -cnotmatch '^[a-f0-9]{40}$') {
    throw 'The Windows native pilot QA is a hosted, exact-source experiment; no local settings are modified.'
}
$nativeSource = (Resolve-Path (Join-Path $PSScriptRoot '../native')).Path
$target = Join-Path (Split-Path -Parent $LogDirectory) 'native-pilot-build'
$proof = Join-Path $LogDirectory 'native-pilot-windows.log'
New-Item -ItemType Directory -Force -Path $target | Out-Null
$env:CARGO_TARGET_DIR = Join-Path $target 'cargo'
$env:NEXORA_SOURCE_COMMIT = $PackageCommit
$version = '1.100.1'
$triple = 'x86_64-pc-windows-msvc'

function Run([string]$Command, [string[]]$Arguments) {
    $old = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        & $Command @Arguments 2>&1 | Tee-Object -FilePath $proof -Append
        if ($LASTEXITCODE -ne 0) { throw "$Command failed with exit code $LASTEXITCODE" }
    } finally { $ErrorActionPreference = $old }
}
# Artifact identity is derived from the exact checkout before compiling; never
# embed the proposed PR head identifier in binaries built from a different tree.
# Test the portable verifier in the built-in Windows PowerShell, not just
# Actions' modern PowerShell. No changes to policies or module paths.
$inboxPowerShell = Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'
Run $inboxPowerShell @('-NoLogo','-NoProfile','-NonInteractive','-File',
    (Join-Path $PSScriptRoot 'interactive-video-qa-v2/tests/Runner-Integrity.ps1'),
    '-ScratchParent',$target)
Run $inboxPowerShell @('-NoLogo','-NoProfile','-NonInteractive','-File',
    (Join-Path $PSScriptRoot 'physical-v15/tests/Package-Integrity.ps1'),
    '-ScratchParent',$target)
$physicalTokens = $null
$physicalErrors = $null
[System.Management.Automation.Language.Parser]::ParseFile(
    (Join-Path $PSScriptRoot 'native-pilot-bench/Measure-NexoraValidatorPhysical.ps1'),
    [ref]$physicalTokens,[ref]$physicalErrors) | Out-Null
if ($physicalErrors.Count -gt 0) { throw 'V12 physical benchmark script did not parse.' }
$identityPath = Join-Path $LogDirectory 'source-identity.json'
$identity = Get-Content -LiteralPath $identityPath -Raw | ConvertFrom-Json
if ($identity.sourceCommit -cne $PackageCommit -or $identity.testedCommit -cne $SourceCommit -or
    $identity.sourceTreeVerifiedByCheckout -ne $true -or $identity.treesEquivalent -ne $true) {
    throw 'Cannot package a different or unverified source tree.'
}
Run 'rustup' @('toolchain','install',$version,'--profile','minimal','--component','rustfmt','--component','clippy')
Run 'rustc' @("+$version",'-vV')
Run 'cargo' @("+$version",'fmt','--manifest-path',"$nativeSource/Cargo.toml",'--all','--','--check')
Run 'cargo' @("+$version",'clippy','--manifest-path',"$nativeSource/Cargo.toml",'--workspace','--all-targets','--offline','--locked','--target',$triple,'--','-D','warnings')
Run 'cargo' @("+$version",'test','--manifest-path',"$nativeSource/Cargo.toml",'--workspace','--offline','--locked','--target',$triple)
# Test actual Windows symlink handling when the hosted disposable account can
# create one without elevation or changing Developer Mode.
$probePath = Join-Path $target 'isolated-link-probe'
New-Item -ItemType Directory -Path $probePath | Out-Null
$linkTarget = Join-Path $probePath 'target.txt'
$linkName = Join-Path $probePath 'link.txt'
[IO.File]::WriteAllText($linkTarget,'NEXORA owned symlink test')
$linkCreated = $false
$linkOutcome = 'NOT_RUN'
$linkReason = $null
try {
    try { [IO.File]::CreateSymbolicLink($linkName,$linkTarget) | Out-Null; $linkCreated = $true }
    catch [IO.IOException] { $linkReason = $_.Exception.GetType().Name }
    catch [UnauthorizedAccessException] { $linkReason = $_.Exception.GetType().Name }
    if ($linkCreated) {
        Run 'cargo' @("+$version",'test','--manifest-path',"$nativeSource/Cargo.toml",'--offline','--locked',
            '--package','nexora-cleanup','--target',$triple,
            'windows::tests::real_symlink_entries_and_directory_ancestors_are_not_followed','--','--ignored','--exact')
        $linkOutcome = 'PASS'
    }
} finally {
    if ($linkCreated) { [IO.File]::Delete($linkName) }
    [IO.File]::Delete($linkTarget)
}
[ordered]@{ sourceCommit=$PackageCommit; symlink=$linkOutcome; reason=$linkReason; physicalAcceptance=$false } |
    ConvertTo-Json | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-filesystem-v12.json') -Encoding utf8

Run 'cargo' @("+$version",'build','--manifest-path',"$nativeSource/Cargo.toml",'--release','--offline','--locked','--workspace','--target',$triple)
$bin = Join-Path $env:CARGO_TARGET_DIR "$triple/release"
Run 'cargo' @("+$version",'build','--manifest-path',"$nativeSource/Cargo.toml",'--release','--offline','--locked',
    '--package','nexora-bench','--example','scan_dataset','--target',$triple)
Run 'python' @('-B',(Join-Path $PSScriptRoot 'native-pilot-bench/v11/hosted_scan.py'),
    '--binary',(Join-Path $bin 'examples/scan_dataset.exe'),'--scratch',(Join-Path $target 'isolated-scanner-data'),
    '--commit',$PackageCommit,'--output',(Join-Path $LogDirectory 'native-scanner-v11-windows-hosted.json'))

# The portable benchmark requires no separately installed Visual C++ redistributable.
# Compile every portable native binary with static CRT. No allocator-owned buffer crosses the DLL ABI.
$workspaceTarget = $env:CARGO_TARGET_DIR
$portable = Join-Path $target 'portable-cargo'
$env:CARGO_TARGET_DIR = $portable
$priorRustFlags = $env:CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_RUSTFLAGS
try {
    $env:CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_RUSTFLAGS = '-C target-feature=+crt-static'
    Run 'cargo' @("+$version",'build','--manifest-path',"$nativeSource/Cargo.toml",'--release','--offline','--locked','--package','nexora-bench','--package','nexora-host','--package','nexora-native-ffi','--features','nexora-native-ffi/owned-lab','--target',$triple)
    Run 'cargo' @("+$version",'build','--manifest-path',"$nativeSource/Cargo.toml",'--release','--offline','--locked',
        '--package','nexora-telemetry','--example','snapshot_series','--example','gpu_snapshot','--target',$triple)
    # Cargo identifies the exact stand-alone test executable; no wildcard picks
    # a stale build. The production cdylib never includes the executor.
    $cargoEvents = @(& cargo "+$version" test --manifest-path "$nativeSource/Cargo.toml" --no-run --release --offline --locked --package nexora-cleanup --lib --target $triple --message-format json)
    if ($LASTEXITCODE -ne 0) { throw 'Portable owned cleanup fixture did not build.' }
    $ownedTestBins = @($cargoEvents | ConvertFrom-Json | Where-Object {
        $_.reason -ceq 'compiler-artifact' -and $_.target.name -ceq 'nexora_cleanup' -and $_.profile.test -eq $true -and $_.executable
    } | ForEach-Object executable)
    if ($ownedTestBins.Count -ne 1 -or !(Test-Path -LiteralPath $ownedTestBins[0] -PathType Leaf)) {
        throw 'Expected exactly one verified portable cleanup QA binary.'
    }
    $portableCleanup = Join-Path $target 'nexora-cleanup-owned-qa.exe'
    Copy-Item -LiteralPath $ownedTestBins[0] -Destination $portableCleanup
} finally {
    $env:CARGO_TARGET_DIR = $workspaceTarget
    $env:CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_RUSTFLAGS = $priorRustFlags
}
$portableBench = Join-Path $portable "$triple/release/nexora-bench.exe"
$portableHost = Join-Path $portable "$triple/release/nexora-host.exe"
$portableSeries = Join-Path $portable "$triple/release/examples/snapshot_series.exe"
$portableGpu = Join-Path $portable "$triple/release/examples/gpu_snapshot.exe"
foreach ($path in @($portableBench, $portableHost, $portableSeries, $portableGpu)) {
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing portable executable: $path" }
}
# Execute the exact static executable copies that a standalone Runner will ship.
. (Join-Path $PSScriptRoot 'native-pilot-bench/Invoke-NexoraQaChild.ps1')
$clean = Invoke-NexoraQaChild -File $portableCleanup -Arguments @('windows::fixture_executor::tests::','--test-threads=1') -TimeoutMilliseconds 20000
$clean.stdout | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-cleanup-owned-v15.log') -Encoding utf8
$clean.stderr | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-cleanup-owned-v15.stderr.txt') -Encoding utf8
if ($clean.status -cne 'EXITED' -or $clean.exitCode -ne 0 -or $clean.stderr.Trim() -or
    $clean.stdout -cnotmatch 'test result: ok\. 4 passed; 0 failed' -or
    $clean.stdout -cnotmatch 'only_approved_owned_entry_removed_and_others_byte_exact \.\.\. ok' -or
    $clean.stdout -cnotmatch 'changed_owned_payload_is_preserved_and_other_selection_proceeds \.\.\. ok') {
    throw 'The packaged Windows cleanup fixture did not prove real isolated execution.'
}
$cleanV16 = Invoke-NexoraQaChild -File $portableCleanup -Arguments @('windows::fixture_executor::v16_tests::','--test-threads=1') -TimeoutMilliseconds 20000
$cleanV16.stdout | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-cleanup-owned-v16.log') -Encoding utf8
$cleanV16.stderr | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-cleanup-owned-v16.stderr.txt') -Encoding utf8
if ($cleanV16.status -cne 'EXITED' -or $cleanV16.exitCode -ne 0 -or $cleanV16.stderr.Trim() -or
    $cleanV16.stdout -cnotmatch 'test result: ok\. 3 passed; 0 failed' -or
    $cleanV16.stdout -cnotmatch 'competing_approvals_do_not_count_the_same_file_twice \.\.\. ok') {
    throw 'The V16 owned executor proof did not complete.'
}

$cleanV17 = Invoke-NexoraQaChild -File $portableCleanup -Arguments @('windows::fixture_executor::v17_tests::','--test-threads=1') -TimeoutMilliseconds 20000
$cleanV17.stdout | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-cleanup-owned-v17.log') -Encoding utf8
$cleanV17.stderr | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-cleanup-owned-v17.stderr.txt') -Encoding utf8
if ($cleanV17.status -cne 'EXITED' -or $cleanV17.exitCode -ne 0 -or $cleanV17.stderr.Trim() -or
    $cleanV17.stdout -cnotmatch 'test result: ok\. 1 passed; 0 failed' -or
    $cleanV17.stdout -cnotmatch 'cancelled_batch_does_not_resume_if_signal_was_transient \.\.\. ok') {
    throw 'The packaged V17 cancellation receipt is missing.'
}

. (Join-Path $PSScriptRoot 'interactive-video-qa-v2/Test-NexoraQaHost.ps1')
$hostRead = Invoke-NexoraQaHost -File $portableHost
if ($hostRead.workingSetBytes -le 0 -or $hostRead.privateBytes -le 0) {
    throw 'The Windows-owned Host did not supply measured memory counters.'
}
[ordered]@{
    sourceCommit = $PackageCommit; scope = 'private owned child; not persistent'
    positive = $hostRead; negative = Invoke-NexoraQaHost -File $portableHost -Negative
    physicalAcceptance = $false
} | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-owned-host-v11.json') -Encoding utf8
. (Join-Path $PSScriptRoot 'interactive-video-qa-v2/Test-NexoraRuntimeV12.ps1')
[ordered]@{
    sourceCommit = $PackageCommit; evidence = Invoke-NexoraRuntimeV12 -File $portableHost
    physicalAcceptance = $false
} | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-owned-runtime-v12.json') -Encoding utf8
$seriesRead = Invoke-NexoraQaChild -File $portableSeries -Arguments @('shared','5','500') -TimeoutMilliseconds 10000
if ($seriesRead.status -cne 'EXITED' -or $seriesRead.exitCode -ne 0 -or
    $seriesRead.stdout -notmatch "source=$PackageCommit" -or $seriesRead.stdout -notmatch 'outcome=series_finished samples=5') {
    throw 'The packaged telemetry sampler did not emit current-source Windows evidence.'
}
$seriesRead.stdout | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-telemetry-v12-hosted.tsv') -Encoding utf8
& (Join-Path $PSScriptRoot 'native-pilot-bench/Test-NexoraRuntimeV12Series.ps1') -File $portableHost `
    -ExpectedSha256 (Get-FileHash -LiteralPath $portableHost -Algorithm SHA256).Hash -SourceCommit $PackageCommit `
    -Output (Join-Path $LogDirectory 'native-runtime-series-v12.ndjson') -SampleCount 3 -IntervalMilliseconds 2000
$dll = Join-Path $portable "$triple/release/nexora_native_ffi.dll"
Run 'python' @('-B',(Join-Path $PSScriptRoot 'native-pilot-bench/v11/pe_imports.py'),$portableBench,$portableHost,$portableSeries,$portableGpu,$dll,
    '--output',(Join-Path $LogDirectory 'native-portable-pe-imports-v11.json'))
$sum = (Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash.ToLowerInvariant()
$hostHash = (Get-FileHash -LiteralPath $portableHost -Algorithm SHA256).Hash.ToLowerInvariant()
$gpu = Invoke-NexoraQaChild -File $portableGpu -TimeoutMilliseconds 10000
if ($gpu.status -ne 'EXITED' -or $gpu.exitCode -ne 0 -or $gpu.stderr.Trim()) { throw 'DXGI snapshot did not complete successfully.' }
$gpuRecord = $gpu.stdout | ConvertFrom-Json
if ($gpuRecord.schema -cne 'nexora.hardware-gpu.v13' -or $gpuRecord.source -cne $PackageCommit -or
    ($gpuRecord.status -cne 'MEASURED' -and $gpuRecord.status -cne 'NOT_RUN')) { throw 'DXGI evidence identity or result is invalid.' }
if ($gpuRecord.status -ceq 'MEASURED' -and
    ([string]::IsNullOrWhiteSpace($gpuRecord.model) -or $gpuRecord.model -match '^Microsoft Basic (Render Driver|Display Adapter)$')) {
    throw 'DXGI reported a software display fallback as an eligible GPU.'
}
$gpu.stdout.Trim() | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-gpu-v13-hosted.json') -Encoding utf8
$app = (Resolve-Path (Join-Path $PSScriptRoot '../src/Nexora.App/Nexora.App.csproj')).Path
$pilot = Join-Path $target 'studio'
Run 'dotnet' @('publish',$app,'-c','Release','--self-contained','false','-r','win-x64','-m:1','--disable-build-servers',
    "-p:NexoraNativePilotFile=$dll","-p:NexoraNativePilotSha256=$sum","-p:NexoraOwnedLabBuild=true",
    "-p:NexoraRuntimeHostFile=$portableHost","-p:NexoraRuntimeHostSha256=$hostHash","-p:SourceRevisionId=$PackageCommit",'-o',$pilot,'-warnaserror')
$installedDll = Join-Path $pilot 'native-pilot/nexora_native_ffi.dll'
# The separate app-local flavor is not substituted into prior results or their portable bundles.
$portablePreset=Join-Path $PSScriptRoot 'native-pilot-bench/Test-NexoraV18AppLocalTray.ps1'
& $portablePreset -Application $app -NativeHost $portableHost -NativeDll $dll -BuildParent $target `
    -PublishedNotices (Join-Path (Split-Path -Parent $LogDirectory) 'publish/notices') `
    -LogDirectory $LogDirectory -SourceCommit $PackageCommit -SourceTree (git rev-parse "$PackageCommit^{tree}").Trim()

if ((Get-FileHash -LiteralPath $installedDll -Algorithm SHA256).Hash.ToLowerInvariant() -cne $sum) { throw 'The optional managed pilot did not embed the tested Rust DLL.' }
$exe = Join-Path $pilot 'Nexora.exe'
$priorScanBench = $env:NEXORA_V15_SCAN_BENCH
try {
    $env:NEXORA_V15_SCAN_BENCH = 'hosted'
    $child = Start-Process -FilePath $exe -ArgumentList '--qa-native-v10' -PassThru -RedirectStandardOutput (Join-Path $LogDirectory 'native-pilot-stdout.log') -RedirectStandardError (Join-Path $LogDirectory 'native-pilot-stderr.log')
} finally { $env:NEXORA_V15_SCAN_BENCH = $priorScanBench }
try {
    $scanDeadline=if ($env:NEXORA_V16_LARGE_FIXTURE -ceq 'hosted') { 1200000 } else { 360000 }
    if (!$child.WaitForExit($scanDeadline)) { $child.Kill($true); throw 'Product scanner benchmark exceeded its bounded time budget.' }
    if ($child.ExitCode -ne 0) { throw "Managed-to-native Windows probe failed: $($child.ExitCode)" }
} finally { $child.Dispose() }
$scanMarker = 'NEXORA_V16_SCAN_BENCH '
$scanLine = @(Get-Content -LiteralPath (Join-Path $LogDirectory 'native-pilot-stdout.log') |
    Where-Object { $_.StartsWith($scanMarker,[StringComparison]::Ordinal) })
if ($scanLine.Count -ne 1) { throw 'Real product scanner plans did not emit unique evidence.' }
$record = $scanLine[0].Substring($scanMarker.Length) | ConvertFrom-Json
if ($record.schema -cne 'nexora.scanner-product-path.v16' -or $record.outcome -cne 'PASS' -or
    $record.physicalAcceptance -ne $false) { throw 'Incomplete product scan benchmark.' }
$expected = @{500=6; 520=6; 1000=6; 10000=4}
if (@($record.evidence | Where-Object { $_.count -eq 100000 }).Count) { $expected[100000]=2 }
elseif (@($record.notRun | Where-Object { $_.count -eq 100000 -and $_.reason }).Count -ne 1) { throw 'Missing 100k disposition.' }
if ($record.evidence.Count -ne ($expected.Values | Measure-Object -Sum).Sum) { throw 'Wrong scanner trial count.' }
foreach ($size in $expected.Keys) {
    $rows = @($record.evidence | Where-Object { $_.count -eq $size })
    if ($rows.Count -ne $expected[$size]) { throw 'Unexpected scenario repetitions.' }
    for ($i=0; $i -lt $rows.Count; $i++) {
        $r=$rows[$i]; $items=$size-$size/4; $order=if ($i%2) {'rust,csharp'} else {'csharp,rust'}
        if ($r.trial -ne $i -or $r.outcome -cne 'Match' -or $r.order -cne $order -or $r.logicalBytes -ne $items*64 -or
            $r.expectedFiles -ne $items -or $r.rust.Selected -ne $items -or $r.csharp.Selected -ne $items -or
            $r.rust.Ns -le 0 -or $r.csharp.Ns -le 0 -or $r.rust.Pages -le 0 -or $r.csharp.Pages -le 0 -or
            $r.rust.MaxPage -notin (1..64) -or $r.csharp.MaxPage -notin (1..64) -or
            [long]$r.rust.Pages*$r.rust.MaxPage -lt $items -or [long]$r.csharp.Pages*$r.csharp.MaxPage -lt $items) {
            throw 'Invalid, incomplete, duplicate, or unmatched scanner evidence.'
        }
    }
}
$record | Add-Member -NotePropertyName source -NotePropertyValue $PackageCommit
$record | Add-Member -NotePropertyName buildSha256 -NotePropertyValue $sum
$record | Add-Member -NotePropertyName studioSha256 -NotePropertyValue (Get-FileHash -LiteralPath (Join-Path $pilot 'Nexora.dll') -Algorithm SHA256).Hash.ToLowerInvariant()
$record | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $LogDirectory 'product-scanner-v16-hosted.json') -Encoding utf8

$installedHost = Join-Path $pilot 'native-runtime/nexora-host.exe'
if ((Get-FileHash -LiteralPath $installedHost -Algorithm SHA256).Hash.ToLowerInvariant() -cne $hostHash) {
    throw 'The packaged named Runtime is not the exact tested Host.'
}
$careV20=Invoke-NexoraQaChild -File $exe -Arguments @('--qa-v20-care-worker') -TimeoutMilliseconds 180000
$careV20.stdout | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-care-worker-v20.log') -Encoding utf8
if ($careV20.status -cne 'EXITED' -or $careV20.exitCode -ne 0 -or $careV20.stderr.Trim() -or
    $careV20.stdout.Trim() -cne 'NEXORA_V20_CARE Worker=standalone transport=stdio-v1 importedPng=1 excluded=3 selected=7500 visited=10000 preview=40 readOnly=true cancellation=after-first-batch unavailable=reported') {
    throw 'The packaged System Care Worker did not complete the exact read-only fixture.'
}
$typedLab=Invoke-NexoraQaChild -File $exe -Arguments @('--qa-v19-owned-diagnostics','--confirm-two-generated-files') -TimeoutMilliseconds 20000
$typedLab.stdout | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-owned-diagnostics-v19.log') -Encoding utf8
if ($typedLab.status -cne 'EXITED' -or $typedLab.exitCode -ne 0 -or $typedLab.stderr.Trim() -or
    $typedLab.stdout.Trim() -cnotmatch '(?m)^NEXORA_V19_OWNED_LAB selected=2 removed=2 preserved=1 emptyDirectoryRetained=1 logicalBytes=[1-9][0-9]{1,3}$') {
    throw 'The packaged System Care lab did not confirm both actual diagnostic dispositions.'
}

$named = Invoke-NexoraQaChild -File $exe -Arguments @('--qa-native-v13-runtime') -TimeoutMilliseconds 30000
$named.stdout | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-runtime-v13-stdout.log') -Encoding utf8
$named.stderr | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-runtime-v13-stderr.log') -Encoding utf8
if ($named.status -ne 'EXITED' -or $named.exitCode -ne 0 -or $named.stderr.Trim() -or
    $named.stdout.Trim() -cne 'NEXORA named Runtime V13 proof: authenticated local reconnect to same Host and bounded shutdown.') {
    throw "Named Runtime V13 smoke failed: $($named.status), exit $($named.exitCode)."
}
# Disposable packaged Host, separate generation proof; never target the user's session Runtime.
$crash17 = Invoke-NexoraQaChild -File $exe -Arguments @('--qa-native-v17-owned-host-crash') -TimeoutMilliseconds 45000 -CaptureProcessIdentity
$crash17.stdout | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-game-host-v17-recovery.json') -Encoding utf8
$crash17.stderr | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-game-host-v17-recovery.stderr.txt') -Encoding utf8
if ($crash17.status -cne 'EXITED' -or $crash17.exitCode -ne 0 -or $crash17.stderr.Trim()) { throw 'Owned V17 Host crash/replacement did not finish.' }
$c17 = $crash17.stdout | ConvertFrom-Json
if ($c17.schema -cne 'nexora.owned-host-recovery.v17' -or $c17.status -cne 'PASS' -or $c17.studioPid -ne $crash17.processId -or
    $c17.firstHost -le 0 -or $c17.replacementHost -le 0 -or $c17.firstHost -eq $c17.studioPid -or $c17.replacementHost -eq $c17.studioPid -or
    $c17.firstBorn -notmatch '^[1-9][0-9]+$' -or $c17.replacementBorn -notmatch '^[1-9][0-9]+$' -or
    ($c17.firstHost -eq $c17.replacementHost -and $c17.firstBorn -eq $c17.replacementBorn) -or $c17.abruptExit -eq 0 -or
    $c17.oldGenerationRejected -isnot [bool] -or !$c17.oldGenerationRejected -or $c17.ownedPriorityRestoredOnHostExit -isnot [bool] -or !$c17.ownedPriorityRestoredOnHostExit -or $c17.telemetryRestored -isnot [bool] -or !$c17.telemetryRestored -or $c17.replacementExit -ne 0 -or
    $c17.physicalAcceptance -ne $false -or $c17.ownedEcoQoS -cnotin @('verified','unsupported_os','existing_policy_preserved','query_unavailable','set_denied')) { throw 'Incorrect V17 crash or QoS receipt.' }
$wpfLifecycleArgs = @{
    DotNet=(Get-Command dotnet).Source; Application=(Join-Path $pilot 'Nexora.dll')
    ExpectedStudioSha256=(Get-FileHash -LiteralPath (Join-Path $pilot 'Nexora.dll') -Algorithm SHA256).Hash.ToLowerInvariant()
    ExpectedHostSha256=$hostHash; SourceCommit=$PackageCommit
    Output=(Join-Path $LogDirectory 'native-wpf-lifecycle-v13.json')
}
& (Join-Path $PSScriptRoot 'native-pilot-bench/Test-NexoraNamedRuntimeLifecycle.ps1') @wpfLifecycleArgs
$headlessArgs = @{
    DotNet=(Get-Command dotnet).Source; Application=(Join-Path $pilot 'Nexora.dll')
    ExpectedStudioSha256=$wpfLifecycleArgs.ExpectedStudioSha256
    ExpectedHostSha256=$hostHash; SourceCommit=$PackageCommit
    SourceTree=(git rev-parse "$PackageCommit^{tree}").Trim()
    Output=(Join-Path $LogDirectory 'native-runtime-v14-short-hosted.jsonl')
    ContractSmoke=$true
}
if ($LASTEXITCODE -ne 0 -or $headlessArgs.SourceTree -cnotmatch '^[a-f0-9]{40}$') { throw 'Verified V14 source tree unavailable.' }
# Regression from the fixed V15 physical baseline: capture real exit codes
# under Windows PowerShell 5.1, the owner's launcher environment.
$headlessCommand=@('-NoLogo','-NoProfile','-NonInteractive','-File',
    (Join-Path $PSScriptRoot 'native-pilot-bench/Test-NexoraRuntimeV14Soak.ps1'),
    '-DotNet',$headlessArgs.DotNet,'-Application',$headlessArgs.Application,
    '-ExpectedStudioSha256',$headlessArgs.ExpectedStudioSha256,'-ExpectedHostSha256',$headlessArgs.ExpectedHostSha256,
    '-SourceCommit',$headlessArgs.SourceCommit,'-SourceTree',$headlessArgs.SourceTree,'-Output',$headlessArgs.Output,'-ContractSmoke')
Run $inboxPowerShell $headlessCommand
# Negative regression: a rejected start's valid receipt is only a cleanup seed.
# An independent verdict must keep FAILED with zero samples and see the held Host exit.
$rejectOutput=Join-Path $LogDirectory 'native-runtime-v17-rejected-start.jsonl'
$rejectCommand=@($headlessCommand | ForEach-Object { if ($_ -ceq $headlessArgs.Output) { $rejectOutput } else { $_ } }) + @('-QaRejectOwnedStartReceipt')
$rejectChild=Invoke-NexoraQaChild -File $inboxPowerShell -Arguments $rejectCommand -TimeoutMilliseconds 85000 -MaximumCharacters 16384
if ($rejectChild.status -cne 'EXITED' -or $rejectChild.exitCode -ne 1 -or
    $rejectChild.stderr -notmatch 'deliberately\s+rejected\s+owned\s+start\s+receipt') { throw 'Missing deliberate external failure on the real fixture.' }
$rejectRows=@(Get-Content -LiteralPath $rejectOutput -Encoding UTF8 | ForEach-Object { $_ | ConvertFrom-Json })
$rejectCleanup=@($rejectRows | Where-Object event -CEQ 'failure_cleanup')
if ($rejectRows.Count -ne 3 -or $rejectRows[0].event -cne 'metadata' -or
    $rejectCleanup.Count -ne 1 -or $rejectCleanup[0].owned_host_stopped -ne $true -or
    $rejectCleanup[0].evidence.probe.host_exit_verified -ne $true -or $rejectCleanup[0].evidence.probe.phase -cne 'stop' -or
    $rejectRows[-1].event -cne 'outcome' -or $rejectRows[-1].status -cne 'FAILED' -or
    $rejectRows[-1].sample_count -ne 0 -or $rejectRows[-1].owned_host_stopped -ne $true) {
    throw 'Rejected start did not retain FAILED while cleaning up the test-owned Host.'
}
$headlessProof = & (Join-Path $PSScriptRoot 'native-pilot-bench/Read-NexoraRuntimeV14Transcript.ps1') -InputPath $headlessArgs.Output -ExpectedSourceCommit $PackageCommit -ExpectedSourceTree $headlessArgs.SourceTree -ExpectShortContract
if ($headlessProof.status -cne 'PASS' -or $headlessProof.hour_completed) { throw 'Independent V14 short transcript verification failed.' }
$headlessProof | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-runtime-v14-short-verified.json') -Encoding utf8
# Run the real packaged WPF client against its own isolated named Host. Not the older hour.
$activeFixture = Invoke-NexoraQaChild -File $exe -Arguments @('--qa-native-v16-active-runtime') -TimeoutMilliseconds 85000 -CaptureProcessIdentity
$activePath = Join-Path $LogDirectory 'native-runtime-v16-active.json'
$activeFixture.stdout | Set-Content -LiteralPath $activePath -Encoding utf8
$activeFixture.stderr | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-runtime-v16-active.stderr.txt') -Encoding utf8
if ($activeFixture.status -cne 'EXITED' -or $activeFixture.exitCode -ne 0 -or $activeFixture.stderr.Trim()) {
    throw "Active Runtime workload failed: $($activeFixture.status), exit $($activeFixture.exitCode)."
}
$activeProof = & (Join-Path $PSScriptRoot 'native-pilot-bench/Read-NexoraRuntimeV16Active.ps1') -InputPath $activePath -ExpectedStudioPid $activeFixture.processId
$activeProof.sourceCommit = $PackageCommit
$activeProof.tree = $headlessArgs.SourceTree
$activeProof.hostSha256 = $hostHash
$activeProof.studioSha256 = $wpfLifecycleArgs.ExpectedStudioSha256
$activeProof | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-runtime-v16-active-verdict.json') -Encoding utf8
# V17 short entry only. The physical or hour modes never run by implication.
$v17 = Invoke-NexoraQaChild -File $exe -Arguments @('--qa-native-v17-active-runtime') -TimeoutMilliseconds 110000 -CaptureProcessIdentity
$v17path = Join-Path $LogDirectory 'native-runtime-v17-active.jsonl'
$v17.stdout | Set-Content -LiteralPath $v17path -Encoding utf8 -NoNewline
$v17.stderr | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-runtime-v17-active.stderr.txt') -Encoding utf8
if ($v17.status -cne 'EXITED' -or $v17.exitCode -ne 0 -or $v17.stderr.Trim()) { throw 'V17 active Runtime did not exit cleanly.' }
$v17proof = & (Join-Path $PSScriptRoot 'native-pilot-bench/Read-NexoraRuntimeV17Active.ps1') -InputPath $v17path -ExpectedStudioPid $v17.processId -ExitCode $v17.exitCode
$v17reject=& (Join-Path $PSScriptRoot 'native-pilot-bench/Test-NexoraRuntimeV17TranscriptNegatives.ps1') -InputPath $v17path -ExpectedStudioPid $v17.processId
if ($v17reject.status -cne 'PASS' -or $v17reject.cases -ne 10) { throw 'V17 invalid traces not rejected.' }
$v17proof.checkerNegativeCases=$v17reject.cases
$v17proof.sourceCommit=$PackageCommit
$v17proof.tree=$headlessArgs.SourceTree
$v17proof.hostSha256=$hostHash
$v17proof.studioSha256=$wpfLifecycleArgs.ExpectedStudioSha256
$v17proof | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-runtime-v17-active-verdict.json') -Encoding utf8
# Only an actual hosted interactive shell can accept a real Shell_NotifyIcon fixture.
# The portably packaged headless lifecycle has its own independent proof above.
$tray = [ordered]@{status='NOT_RUN'; reason='No Explorer in the hosted test session'; source=$PackageCommit; scope='created shell icon and exact owned shutdown, not menu/reopen'}
$sessionId = [Diagnostics.Process]::GetCurrentProcess().SessionId
if (Get-Process explorer -ErrorAction SilentlyContinue | Where-Object SessionId -eq $sessionId) {
    $observed = Invoke-NexoraQaChild -File $exe -Arguments @('--qa-native-v14-tray') -TimeoutMilliseconds 26000
    $observed.stdout | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-runtime-v14-tray.stdout.txt') -Encoding utf8
    $observed.stderr | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-runtime-v14-tray.stderr.txt') -Encoding utf8
    $tray.status = 'FAILED'
    $tray.reason = "Hosted explorer was present; fixture result $($observed.status), exit $($observed.exitCode)."
    if ($observed.status -ceq 'EXITED' -and $observed.exitCode -eq 0 -and
        $observed.stdout.Trim() -ceq 'NEXORA V14 proof: registered a real local native tray and stopped the exact owned Runtime.') {
        $tray.status = 'PASS'
        $tray.reason = $null
    }
}
$tray | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-runtime-v14-tray.json') -Encoding utf8
$sessionTray = [ordered]@{
    status='NOT_RUN'; reason='No Explorer in the hosted test session'; source=$PackageCommit
    scope='persistent session OS tray registration, same Host reconnect and owned shutdown; not menu clicks, sleep or Explorer restart'
}
if (Get-Process explorer -ErrorAction SilentlyContinue | Where-Object SessionId -eq $sessionId) {
    $observed = Invoke-NexoraQaChild -File $exe -Arguments @('--qa-native-v15-session-tray') -TimeoutMilliseconds 30000
    $observed.stdout | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-runtime-v15-session-tray.stdout.txt') -Encoding utf8
    $observed.stderr | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-runtime-v15-session-tray.stderr.txt') -Encoding utf8
    $sessionTray.status = 'FAILED'
    $sessionTray.reason = "Hosted explorer was present; fixture result $($observed.status), exit $($observed.exitCode)."
    if ($observed.status -ceq 'EXITED' -and $observed.exitCode -eq 0 -and !$observed.stderr.Trim() -and
        $observed.stdout.Trim() -ceq 'NEXORA V15 proof: owned native session tray registered; same Host reconnect and clean stop.') {
        $sessionTray.status = 'PASS'
        $sessionTray.reason = $null
    }
}
$sessionTray | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-runtime-v15-session-tray.json') -Encoding utf8
if ($sessionTray.status -ceq 'FAILED') { throw $sessionTray.reason }
& (Join-Path $PSScriptRoot 'interactive-video-qa-v2/tests/Runner-V7-Fixtures.ps1') |
    Tee-Object -FilePath (Join-Path $LogDirectory 'runner-v7-contract-fixtures.log')
& (Join-Path $PSScriptRoot 'interactive-video-qa-v2/tests/Runner-V8-Transcript.ps1') |
    Tee-Object -FilePath (Join-Path $LogDirectory 'runner-v8-transcript-fixtures.log')

$benchProject = (Resolve-Path (Join-Path $PSScriptRoot 'native-pilot-bench/Nexora.NativePilotBench.csproj')).Path
$runnerProject = (Resolve-Path (Join-Path $PSScriptRoot 'interactive-video-qa-v2/VideoQaV2.csproj')).Path
$managedBench = Join-Path $target 'managed-benchmark'
$managedRunner = Join-Path $target 'managed-runner'
Run 'dotnet' @('build',$benchProject,'-c','Release','-m:1','--disable-build-servers',
    "-p:SourceRevisionId=$PackageCommit",'-o',$managedBench,'-warnaserror')
Run 'dotnet' @('build',$runnerProject,'-c','Release','-m:1','--disable-build-servers',"-p:NexoraAppProject=$app",
    "-p:SourceRevisionId=$PackageCommit",'-o',$managedRunner,'-warnaserror')
$managedCore = (Get-FileHash -LiteralPath (Join-Path $managedBench 'Nexora.Core.dll') -Algorithm SHA256).Hash
$runnerCore = (Get-FileHash -LiteralPath (Join-Path $managedRunner 'Nexora.Core.dll') -Algorithm SHA256).Hash
if ($managedCore -cne $runnerCore) { throw 'Bench and portable Runner did not share the exact C# Core.' }
& (Join-Path $PSScriptRoot 'native-pilot-bench/Run-Native-Pilot.ps1') -DotNet (Get-Command dotnet).Source -Managed (Join-Path $managedBench 'Nexora.NativePilotBench.dll') -Rust $portableBench -Corpus (Join-Path $nativeSource 'crates/nexora-cleanup/fixtures/diagnostic-parity.tsv') -Commit $PackageCommit -Output (Join-Path $LogDirectory 'native-pilot-benchmark-windows-hosted.json') -Operations 4096
$benchReport = Get-Content -LiteralPath (Join-Path $LogDirectory 'native-pilot-benchmark-windows-hosted.json') -Raw | ConvertFrom-Json
if ($benchReport.outcome -ne 'PASS') { throw 'The verified release validator comparison did not pass.' }
$v11BenchRoot = Join-Path $PSScriptRoot 'native-pilot-bench/v11'
$optimizedManaged = Join-Path $target 'managed-benchmark-stack'
Run 'dotnet' @('build',$benchProject,'-c','Release','-m:1','--disable-build-servers',
    "-p:SourceRevisionId=$PackageCommit",'-p:NexoraBenchmarkStackBuffers=true','-o',$optimizedManaged,'-warnaserror')
$optimizedCore = (Get-FileHash -LiteralPath (Join-Path $optimizedManaged 'Nexora.Core.dll') -Algorithm SHA256).Hash
if ($managedCore -ceq $optimizedCore -or
    (Get-FileHash -LiteralPath (Join-Path $managedBench 'Nexora.Core.dll') -Algorithm SHA256).Hash -cne $managedCore) {
    throw 'Baseline and optimized Core binaries must remain distinct and unchanged.'
}
$ltoBench = @{}
$priorTarget = $env:CARGO_TARGET_DIR
$priorLto = $env:CARGO_PROFILE_RELEASE_LTO
$priorFlags = $env:CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_RUSTFLAGS
try {
    $env:CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_RUSTFLAGS = '-C target-feature=+crt-static'
    foreach ($flavor in @('thin','fat')) {
        $env:CARGO_TARGET_DIR = Join-Path $target "bench-$flavor-lto"
        $env:CARGO_PROFILE_RELEASE_LTO = $flavor
        Run 'cargo' @("+$version",'build','--manifest-path',"$nativeSource/Cargo.toml",
            '--release','--offline','--locked','--package','nexora-bench','--target',$triple)
        $ltoBench[$flavor] = Join-Path $env:CARGO_TARGET_DIR "$triple/release/nexora-bench.exe"
    }
} finally {
    $env:CARGO_TARGET_DIR = $priorTarget
    $env:CARGO_PROFILE_RELEASE_LTO = $priorLto
    $env:CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_RUSTFLAGS = $priorFlags
}
$generatedCorpus = Join-Path $target 'validators-v11'
Run 'python' @('-B',(Join-Path $v11BenchRoot 'corpus.py'),$generatedCorpus)
Run 'python' @('-B',(Join-Path $v11BenchRoot 'compare.py'),'--dotnet',(Get-Command dotnet).Source,
    '--managed',(Join-Path $managedBench 'Nexora.NativePilotBench.dll'),'--rust',$portableBench,
    '--corpus',$generatedCorpus,'--ffi-library',$dll,'--output',(Join-Path $LogDirectory 'native-validators-v15-windows-hosted.json'),
    '--optimized-managed',(Join-Path $optimizedManaged 'Nexora.NativePilotBench.dll'),
    '--rust-thin',$ltoBench['thin'],'--rust-fat',$ltoBench['fat'],
    '--commit',$PackageCommit,'--environment','windows-hosted','--groups','mixed','--trials','20')

$transfer = Join-Path $LogDirectory 'native-pilot-binaries'
New-Item -ItemType Directory -Force -Path $transfer | Out-Null
Copy-Item -LiteralPath @($dll, $portableBench, $portableHost, $portableSeries, $portableGpu, $portableCleanup) -Destination $transfer
Copy-Item -LiteralPath $pilot -Destination (Join-Path $transfer 'managed-wpf-probe') -Recurse
foreach ($bundle in @(@{source=$managedBench; name='managed-bench'},@{source=$managedRunner; name='managed-runner'})) {
    $out = Join-Path $transfer $bundle.name
    New-Item -ItemType Directory -Force -Path $out | Out-Null
    Get-ChildItem -LiteralPath $bundle.source -File | Where-Object { $_.Extension -in @('.dll','.json') } |
        Copy-Item -Destination $out
}
[ordered]@{
    schemaVersion = 1; testedCommit = $SourceCommit; compiledCommit = $PackageCommit; rust = $version; target = $triple; abi = '0x00010000'
    test = 'success'; nativeSha256 = $sum; benchCRT = 'static'; ownerHardware = $false
    hostSha256 = $hostHash
    gpuSha256 = (Get-FileHash -LiteralPath $portableGpu -Algorithm SHA256).Hash.ToLowerInvariant()
    namedRuntimeV13 = $true
    namedRuntimeLifecycleV13 = $true
    namedRuntimeHeadlessV14 = $true
    seriesSha256 = (Get-FileHash -LiteralPath $portableSeries -Algorithm SHA256).Hash.ToLowerInvariant()
    studioSha256 = (Get-FileHash -LiteralPath (Join-Path $pilot 'Nexora.dll') -Algorithm SHA256).Hash.ToLowerInvariant()
} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-pilot-proof.json') -Encoding utf8

function Get-ProvenanceSha([string]$Path) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}
$builtFiles = @(
    Get-ChildItem -LiteralPath $transfer -Recurse -File |
        Sort-Object FullName | ForEach-Object {
            [ordered]@{
                path = [IO.Path]::GetRelativePath($transfer, $_.FullName).Replace('\', '/')
                bytes = $_.Length
                sha256 = Get-ProvenanceSha $_.FullName
            }
        }
)
$benchCorpus = Join-Path $nativeSource 'crates/nexora-cleanup/fixtures/diagnostic-parity.tsv'
[ordered]@{
    schemaVersion = 1
    source = $identity
    dotnetSdk = (& dotnet --version | Out-String).Trim()
    rustToolchain = $version
    rustTarget = $triple
    cargoLockSha256 = Get-ProvenanceSha (Join-Path $nativeSource 'Cargo.lock')
    rustToolchainTomlSha256 = Get-ProvenanceSha (Join-Path $nativeSource 'rust-toolchain.toml')
    corpusSha256 = Get-ProvenanceSha $benchCorpus
    mixed384CorpusSha256 = Get-ProvenanceSha (Join-Path $generatedCorpus 'mixed.tsv')
    buildConfig = [ordered]@{
        cargo = 'Release; offline; locked'
        standalone = 'nexora-bench.exe, nexora-host.exe, nexora_native_ffi.dll: +crt-static'
        wpf = 'Windows x64; Release; framework-dependent; optional build-pinned Rust DLL'
        managedRunner = 'Release; framework-dependent'
    }
    files = $builtFiles
    physicalAcceptance = $false
} | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $LogDirectory 'BUILD_PROVENANCE.json') -Encoding utf8
