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
    Run 'cargo' @("+$version",'build','--manifest-path',"$nativeSource/Cargo.toml",'--release','--offline','--locked','--package','nexora-bench','--package','nexora-host','--package','nexora-native-ffi','--target',$triple)
} finally {
    $env:CARGO_TARGET_DIR = $workspaceTarget
    $env:CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_RUSTFLAGS = $priorRustFlags
}
$portableBench = Join-Path $portable "$triple/release/nexora-bench.exe"
$portableHost = Join-Path $portable "$triple/release/nexora-host.exe"
foreach ($path in @($portableBench, $portableHost)) {
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing portable executable: $path" }
}
# Execute the exact static executable copies that a standalone Runner will ship.
. (Join-Path $PSScriptRoot 'native-pilot-bench/Invoke-NexoraQaChild.ps1')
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
$dll = Join-Path $portable "$triple/release/nexora_native_ffi.dll"
Run 'python' @('-B',(Join-Path $PSScriptRoot 'native-pilot-bench/v11/pe_imports.py'),$portableBench,$portableHost,$dll,
    '--output',(Join-Path $LogDirectory 'native-portable-pe-imports-v11.json'))
$sum = (Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash.ToLowerInvariant()
$app = (Resolve-Path (Join-Path $PSScriptRoot '../src/Nexora.App/Nexora.App.csproj')).Path
$pilot = Join-Path $target 'studio'
Run 'dotnet' @('publish',$app,'-c','Release','--self-contained','false','-r','win-x64','-m:1','--disable-build-servers',
    "-p:NexoraNativePilotFile=$dll","-p:NexoraNativePilotSha256=$sum","-p:SourceRevisionId=$PackageCommit",'-o',$pilot,'-warnaserror')
$installedDll = Join-Path $pilot 'native-pilot/nexora_native_ffi.dll'
if ((Get-FileHash -LiteralPath $installedDll -Algorithm SHA256).Hash.ToLowerInvariant() -cne $sum) { throw 'The optional managed pilot did not embed the tested Rust DLL.' }
$exe = Join-Path $pilot 'Nexora.exe'
$child = Start-Process -FilePath $exe -ArgumentList '--qa-native-v10' -PassThru -RedirectStandardOutput (Join-Path $LogDirectory 'native-pilot-stdout.log') -RedirectStandardError (Join-Path $LogDirectory 'native-pilot-stderr.log')
try {
    if (!$child.WaitForExit(30000)) { $child.Kill($true); throw 'Native pilot exceeded its bounded smoke window.' }
    if ($child.ExitCode -ne 0) { throw "Managed-to-native Windows probe failed: $($child.ExitCode)" }
} finally { $child.Dispose() }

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
$generatedCorpus = Join-Path $target 'validators-v11'
Run 'python' @('-B',(Join-Path $v11BenchRoot 'corpus.py'),$generatedCorpus)
Run 'python' @('-B',(Join-Path $v11BenchRoot 'compare.py'),'--dotnet',(Get-Command dotnet).Source,
    '--managed',(Join-Path $managedBench 'Nexora.NativePilotBench.dll'),'--rust',$portableBench,
    '--corpus',$generatedCorpus,'--output',(Join-Path $LogDirectory 'native-validators-v11-windows-hosted.json'),
    '--commit',$PackageCommit,'--environment','windows-hosted','--groups','mixed','--trials','20')

$transfer = Join-Path $LogDirectory 'native-pilot-binaries'
New-Item -ItemType Directory -Force -Path $transfer | Out-Null
Copy-Item -LiteralPath @($dll, $portableBench, $portableHost) -Destination $transfer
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
    hostSha256 = (Get-FileHash -LiteralPath $portableHost -Algorithm SHA256).Hash.ToLowerInvariant()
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
    buildConfig = [ordered]@{
        cargo = 'Release; offline; locked'
        standalone = 'nexora-bench.exe, nexora-host.exe, nexora_native_ffi.dll: +crt-static'
        wpf = 'Windows x64; Release; framework-dependent; optional build-pinned Rust DLL'
        managedRunner = 'Release; framework-dependent'
    }
    files = $builtFiles
    physicalAcceptance = $false
} | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $LogDirectory 'BUILD_PROVENANCE.json') -Encoding utf8
