[CmdletBinding()]
param([Parameter(Mandatory)][string]$VerificationRoot,[switch]$WithIsland)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
# Same-job production of a private unsigned RC. Never installs on a user PC.
. (Join-Path $PSScriptRoot 'NexoraPrivateInstallerEvent.ps1')
Assert-NexoraPrivateInstallerEvent
if($WithIsland.IsPresent -ne ($env:GITHUB_REF -ceq 'refs/heads/feature/island2-private-installer')){throw 'Island installer build is scoped to its exact approved private branch.'}
$root=Split-Path -Parent $PSScriptRoot
function checked([string]$tool,[string[]]$argv) {
  & $tool @argv | Out-Host
  if ($LASTEXITCODE -ne 0) { throw "$([IO.Path]::GetFileName($tool)) failed: $LASTEXITCODE" }
}
function digest([string]$p){ (Get-FileHash -LiteralPath $p -Algorithm SHA256).Hash.ToLowerInvariant() }
function fresh([string]$p){if (Test-Path -LiteralPath $p){throw 'Fresh output required.'};[void](New-Item -ItemType Directory -Path $p)}
$verification=(Resolve-Path -LiteralPath $VerificationRoot).ProviderPath
if (!($verification.StartsWith(([IO.Path]::TrimEndingDirectorySeparator($env:RUNNER_TEMP)+'\'),[StringComparison]::OrdinalIgnoreCase))) {throw 'Expected same-job verification root.'}
$logs=Join-Path $verification 'logs'
$identity=Get-Content -Raw -LiteralPath (Join-Path $logs 'source-identity.json') | ConvertFrom-Json
$nativeProof=Get-Content -Raw -LiteralPath (Join-Path $logs 'native-pilot-proof.json') | ConvertFrom-Json
$source=[string]$identity.sourceCommit
$tree=[string]$identity.sourceTree
if ($source -cnotmatch '^[a-f0-9]{40}$' -or $tree -cnotmatch '^[a-f0-9]{40}$' -or !$identity.treesEquivalent -or $identity.testedTree -cne $tree -or $identity.testedCommit -cne $env:GITHUB_SHA -or $nativeProof.compiledCommit -cne $source -or $nativeProof.testedCommit -cne $identity.testedCommit -or $nativeProof.test -cne 'success') {throw 'Source tree or native proof mismatch.'}
$actualTree=(& git -C $root rev-parse 'HEAD^{tree}'|Out-String).Trim()
if ($LASTEXITCODE -ne 0 -or $actualTree -cne $tree){throw 'Different checked-out tree.'}
$out=Join-Path $verification 'private-rc'
fresh $out
# Pilot tests intentionally build an FFI with owned-lab enabled. Build a
# separate native product into a fresh output; never promote the pilot DLL.
$target=Join-Path $out 'cargo-production'
fresh $target
$versionPin='1.100.1'
$triple='x86_64-pc-windows-msvc'
$manifestPath=Join-Path $root 'native/Cargo.toml'
# rust-src supplies the compiler-builtins and libm license texts; never ship its full source.
# rustup validates the component against the official toolchain distribution manifest;
# the stager additionally pins every byte of the notices and does not access the network.
checked rustup @('component','add','--toolchain',$versionPin,'rust-src')
$rustSysroot=(& rustc "+$versionPin" --print sysroot | Out-String).Trim()
if ($LASTEXITCODE -ne 0 -or ![IO.Path]::IsPathFullyQualified($rustSysroot)){throw 'Invalid production compiler sysroot.'}
$legalStager=Join-Path $PSScriptRoot 'stage_rust_notices.py'
$priorFlags=$env:CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_RUSTFLAGS
try {
 if ($env:RUSTFLAGS -or $env:CARGO_ENCODED_RUSTFLAGS){throw 'Unexpected overriding Rust compiler flags.'}
 $env:CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_RUSTFLAGS='-C target-feature=+crt-static'
 $rustInfo=(& rustc "+$versionPin" -Vv | Out-String).Trim()
 if ($LASTEXITCODE -ne 0 -or $rustInfo -notmatch '(?m)^release: 1\.100\.1\s*$'){throw 'Production rustc version mismatch.'}
 $common=@('--manifest-path',$manifestPath,'--target-dir',$target,'--target',$triple,'--release','--offline','--locked','--no-default-features','-p','nexora-host','-p','nexora-native-ffi')
 checked cargo (@("+$versionPin",'test')+$common)
 checked cargo (@("+$versionPin",'build')+$common)
} finally { $env:CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_RUSTFLAGS=$priorFlags }
$hostExe=Join-Path $target "$triple/release/nexora-host.exe"
$ffi=Join-Path $target "$triple/release/nexora_native_ffi.dll"
checked python @('-B',(Join-Path $PSScriptRoot 'verify_product_ffi.py'),$ffi)
$productFfi=digest $ffi
$productHost=digest $hostExe
$island=$null
if($WithIsland){
  $island=& (Join-Path $PSScriptRoot 'Build-NexoraIslandInstallerHost.ps1') -OutputDirectory (Join-Path $out 'island-production')
  if($island.source -cne $source -or $island.tree -cne $tree -or $island.sha256 -ceq $productHost){throw 'Separate exact Island identity required.'}
}
$first=Join-Path $out 'first'
$final=Join-Path $out 'payload'
$delivery=Join-Path $out 'delivery'
fresh $delivery
$project=Join-Path $root 'src/Nexora.App/Nexora.App.csproj'
$notices=Join-Path $verification 'publish/notices'
$legal=@(Get-ChildItem -LiteralPath $notices)
if ($legal.Count -lt 4 -or !(Test-Path -LiteralPath (Join-Path $notices 'THIRD_PARTY_NOTICES.md'))) {throw 'Exact same-job legal notices missing.'}
# Use the actual product mode. Never install a NEXORA owned-lab build as the user build.
$publish=@('publish',$project,'-c','Release','-r','win-x64','--self-contained','true','--disable-build-servers','-m:1','-warnaserror','-p:NexoraOwnedLabBuild=false','-p:DebugType=none','-p:DebugSymbols=false',
 "-p:SourceRevisionId=$source","-p:NexoraNativePilotFile=$ffi","-p:NexoraNativePilotSha256=$productFfi","-p:NexoraRuntimeHostFile=$hostExe","-p:NexoraRuntimeHostSha256=$productHost",'-p:NexoraConnectPackage=true')
if($WithIsland){$publish+=@("-p:NexoraIslandFile=$($island.file)","-p:NexoraIslandSha256=$($island.sha256)")}
$connect=Join-Path $out 'connect-stage'
& (Join-Path $PSScriptRoot 'Stage-NexoraConnectPackage.ps1') -OutputDirectory $connect -SourceCommit $source -ProductionHost $hostExe -HostSha256 $productHost
$connectExe=digest (Join-Path $connect 'Nexora.Connect.exe')
$gen=Join-Path $PSScriptRoot 'native-pilot-bench/v18_app_local_manifest.py'
$manifest=Join-Path $out 'nexora-app-local.sha256'
checked dotnet ($publish + @('-o',$first))
Copy-Item -LiteralPath $connect -Destination (Join-Path $first 'connect') -Recurse
Copy-Item -LiteralPath $notices -Destination (Join-Path $first 'notices') -Recurse
checked python @('-B',$legalStager,$rustSysroot,(Join-Path $first 'notices/rust-1.100.1'))
if($WithIsland){
  Copy-Item -LiteralPath $island.notices -Destination (Join-Path $first 'notices/island-media') -Recurse
  if((digest (Join-Path $first 'island/nexora-host.exe')) -cne $island.sha256){throw 'First Island payload differs.'}
}
checked python @('-B',$gen,'write',$first,$manifest)
$pin=digest $manifest
checked dotnet ($publish + @('-o',$final,"-p:NexoraPortableRuntimeManifest=$manifest","-p:NexoraPortableRuntimeSha256=$pin"))
Copy-Item -LiteralPath $connect -Destination (Join-Path $final 'connect') -Recurse
Copy-Item -LiteralPath $notices -Destination (Join-Path $final 'notices') -Recurse
checked python @('-B',$legalStager,$rustSysroot,(Join-Path $final 'notices/rust-1.100.1'))
if($WithIsland){
  Copy-Item -LiteralPath $island.notices -Destination (Join-Path $final 'notices/island-media') -Recurse
  if((digest (Join-Path $final 'island/nexora-host.exe')) -cne $island.sha256){throw 'Final Island payload differs.'}
}
checked python @('-B',$gen,'verify',$final,$manifest)
$finalHost=Join-Path $final 'native-runtime/nexora-host.exe'
$finalFfi=Join-Path $final 'native-pilot/nexora_native_ffi.dll'
if ((digest $finalHost) -cne $productHost -or (digest $finalFfi) -cne $productFfi){throw 'Final native payload differs from the verified production build.'}
checked python @('-B',(Join-Path $PSScriptRoot 'verify_product_ffi.py'),$finalFfi)
if ((digest (Join-Path $final 'connect/Nexora.Connect.exe')) -cne $connectExe){throw 'Final Connect executable differs.'}
if ((digest (Join-Path $final 'nexora-app-local.sha256')) -cne $pin){throw 'Final embedded file disagrees.'}
$slot=$source+'-'+$pin.Substring(0,12)
$version=(& dotnet msbuild $project -nologo -getProperty:Version|Out-String).Trim()
if ($LASTEXITCODE -ne 0 -or $version -notmatch '^\d+\.\d+\.\d+$'){throw 'Invalid project file version.'}
$compiler=Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6/ISCC.exe'
checked $compiler @("/DBuildVersion=$version","/DRuntimeSlot=$slot","/DPublishDir=$final","/DOutputFolder=$delivery",(Join-Path $PSScriptRoot 'Nexora.iss'))
$setup=Join-Path $delivery "NEXORA-$version-win-x64-setup.exe"
# Inspect the built exe, not the signature of a bundled Microsoft dependency.
$signature=(Get-AuthenticodeSignature -FilePath $setup).Status.ToString()
$expected=@{}
foreach($file in @(Get-ChildItem -LiteralPath $final -File -Recurse)) {
  $expected[[IO.Path]::GetRelativePath($final,$file.FullName).Replace('\','/')]=digest $file.FullName
}
$receipt=[ordered]@{schema='nexora.per-user-installer.v23';sourceCommit=$source;sourceTree=$tree;testedMergeCommit=$identity.testedCommit;testedMergeTree=$identity.testedTree;appLocalManifest=$pin;connectExeSha256=$connectExe;connectAutoStarted=$false;hostSha256=$productHost;ffiSha256=$productFfi;nativeTarget=$triple;nativeCompiler=$rustInfo;nativeFeatures=@();crtStatic=$true;payloadRelativeDirectory=('packages/'+$slot);productVersion=$version;installer=(Split-Path -Leaf $setup);installerSha256=(digest $setup);authenticode=$signature;files=$expected;runtimeAutoEnabled=$false;windowsClientTested=$false;physicalAcceptance=$false;releaseApproved=$false}
if($WithIsland){
  $receipt.islandExeSha256=$island.sha256
  $receipt.islandLockSha256=$island.lockSha256
  $receipt.islandCompiler=$island.compiler
  $receipt.islandFeatures=@('gsmtc-media')
  $receipt.islandAutoStarted=$false
  $receipt.islandNoticesSha256=digest (Join-Path $final 'notices/island-media/LOCKED_MEDIA_DEPENDENCIES.json')
}
$receipt|ConvertTo-Json -Depth 6|Set-Content -LiteralPath (Join-Path $delivery 'BUILD_PROVENANCE.json') -Encoding utf8
("$($receipt.installerSha256)  $($receipt.installer)") | Set-Content -LiteralPath (Join-Path $delivery 'SHA256SUMS.txt') -Encoding ascii
