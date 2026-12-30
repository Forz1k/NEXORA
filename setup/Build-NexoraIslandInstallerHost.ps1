[CmdletBinding()]
param([Parameter(Mandatory)][string]$OutputDirectory)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
# No installer operation here: exact hosted build of the separate Island binary.
if(!$IsWindows -or ![Environment]::Is64BitProcess -or $env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:RUNNER_OS -cne 'Windows' -or $env:GITHUB_REPOSITORY -cne 'Forz1k/NEXORA'){throw 'Exact hosted Windows source required.'}
$root=Split-Path -Parent $PSScriptRoot
$identity=& (Join-Path $PSScriptRoot 'Get-NexoraSourceIdentity.ps1') -RepositoryRoot $root
if(!$identity.treesEquivalent -or $identity.testedCommit -cne $env:GITHUB_SHA){throw 'Exact source tree required.'}
$out=[IO.Path]::GetFullPath($OutputDirectory)
if(!$out.StartsWith(([IO.Path]::TrimEndingDirectorySeparator($env:RUNNER_TEMP)+'\'),[StringComparison]::OrdinalIgnoreCase) -or (Test-Path -LiteralPath $out)){throw 'Fresh runner-owned output required.'}
[void](New-Item -ItemType Directory -Path $out)
$v='1.100.1';$triple='x86_64-pc-windows-msvc'
$manifest=Join-Path $root 'native/media-experiment/Cargo.toml'
$lock=Join-Path $root 'native/media-experiment/Cargo.lock'
$target=Join-Path $out 'cargo'
function Checked([string]$Tool,[string[]]$Argv) {
 & $Tool @Argv | Out-Host
 if($LASTEXITCODE -ne 0){throw "$Tool failed: $LASTEXITCODE"}
}
if($env:RUSTFLAGS -or $env:CARGO_ENCODED_RUSTFLAGS -or $env:CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_RUSTFLAGS){throw 'Unexpected compiler overrides.'}
$info=(& rustc "+$v" -Vv | Out-String).Trim()
if($LASTEXITCODE -ne 0 -or $info -notmatch '(?m)^release: 1\.100\.1\s*$' -or $info -notmatch '(?m)^host: x86_64-pc-windows-msvc\s*$'){throw 'Unexpected media compiler.'}
# Cargo fetch authenticates each locked archive; actual build/tests are offline.
Checked cargo @("+$v",'fetch','--manifest-path',$manifest,'--target',$triple,'--locked')
$cargoHome=if($env:CARGO_HOME){$env:CARGO_HOME}else{Join-Path $env:USERPROFILE '.cargo'}
$notices=Join-Path $out 'notices'
Checked python @('-B',(Join-Path $PSScriptRoot 'stage_island_media_notices.py'),$lock,(Join-Path $cargoHome 'registry/cache'),$notices)
try {
 $env:CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_RUSTFLAGS='-C target-feature=+crt-static'
 $common=@('--manifest-path',$manifest,'--target-dir',$target,'--target',$triple,'--release','--offline','--locked','--no-default-features','--features','gsmtc-media','--bin','nexora-host')
 Checked cargo (@("+$v",'test')+$common)
 Checked cargo (@("+$v",'build')+$common)
}finally{Remove-Item Env:CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_RUSTFLAGS -ErrorAction SilentlyContinue}
$exe=Join-Path $target "$triple/release/nexora-host.exe"
if(!(Test-Path -LiteralPath $exe -PathType Leaf)){throw 'Separate media executable missing.'}
[ordered]@{file=$exe;sha256=(Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant();lockSha256=(Get-FileHash -LiteralPath $lock -Algorithm SHA256).Hash.ToLowerInvariant();notices=$notices;compiler=$info;features=@('gsmtc-media');source=$identity.sourceCommit;tree=$identity.sourceTree}
