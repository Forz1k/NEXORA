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
# GitHub can test a temporary PR merge. Embed the proposed head only if its tree
# is the exact tree compiled by this job. Never stamp divergent source as equivalent.
if ($PackageCommit -cne $SourceCommit) {
    Run 'git' @('fetch','--no-tags','--depth=1','origin',$PackageCommit)
    $checkedTree = (git rev-parse "${SourceCommit}^{tree}").Trim()
    if ($LASTEXITCODE -ne 0) { throw 'Unable to identify tested tree.' }
    $sourceTree = (git rev-parse "${PackageCommit}^{tree}").Trim()
    if ($LASTEXITCODE -ne 0 -or $sourceTree -cne $checkedTree) { throw 'Cannot package a different source tree.' }
}
Run 'rustup' @('toolchain','install',$version,'--profile','minimal','--component','rustfmt','--component','clippy')
Run 'rustc' @("+$version",'-vV')
Run 'cargo' @("+$version",'fmt','--manifest-path',"$nativeSource/Cargo.toml",'--all','--','--check')
Run 'cargo' @("+$version",'clippy','--manifest-path',"$nativeSource/Cargo.toml",'--workspace','--all-targets','--offline','--locked','--target',$triple,'--','-D','warnings')
Run 'cargo' @("+$version",'test','--manifest-path',"$nativeSource/Cargo.toml",'--workspace','--offline','--locked','--target',$triple)
Run 'cargo' @("+$version",'build','--manifest-path',"$nativeSource/Cargo.toml",'--release','--offline','--locked','--workspace','--target',$triple)
$bin = Join-Path $env:CARGO_TARGET_DIR "$triple/release"
# The portable benchmark requires no separately installed Visual C++ redistributable.
# Compile only that executable with static CRT; the managed pilot DLL keeps its tested workspace profile.
$workspaceTarget = $env:CARGO_TARGET_DIR
$portable = Join-Path $target 'portable-cargo'
$env:CARGO_TARGET_DIR = $portable
$priorRustFlags = $env:CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_RUSTFLAGS
try {
    $env:CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_RUSTFLAGS = '-C target-feature=+crt-static'
    Run 'cargo' @("+$version",'build','--manifest-path',"$nativeSource/Cargo.toml",'--release','--offline','--locked','--package','nexora-bench','--target',$triple)
} finally {
    $env:CARGO_TARGET_DIR = $workspaceTarget
    $env:CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_RUSTFLAGS = $priorRustFlags
}
$portableBench = Join-Path $portable "$triple/release/nexora-bench.exe"
if (!(Test-Path -LiteralPath $portableBench -PathType Leaf)) { throw 'No standalone Rust bench executable.' }
$dll = Join-Path $bin 'nexora_native_ffi.dll'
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

$transfer = Join-Path $LogDirectory 'native-pilot-binaries'
New-Item -ItemType Directory -Force -Path $transfer | Out-Null
foreach ($file in @('nexora_native_ffi.dll','nexora-host.exe')) {
    $item = Join-Path $bin $file
    if (Test-Path -LiteralPath $item -PathType Leaf) { Copy-Item -LiteralPath $item -Destination $transfer }
}
Copy-Item -LiteralPath $portableBench -Destination $transfer
foreach ($bundle in @(@{source=$managedBench; name='managed-bench'},@{source=$managedRunner; name='managed-runner'})) {
    $out = Join-Path $transfer $bundle.name
    New-Item -ItemType Directory -Force -Path $out | Out-Null
    Get-ChildItem -LiteralPath $bundle.source -File | Where-Object { $_.Extension -in @('.dll','.json') } |
        Copy-Item -Destination $out
}
[ordered]@{
    schemaVersion = 1; testedCommit = $SourceCommit; compiledCommit = $PackageCommit; rust = $version; target = $triple; abi = '0x00010000'
    test = 'success'; nativeSha256 = $sum; benchCRT = 'static'; ownerHardware = $false
} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-pilot-proof.json') -Encoding utf8
