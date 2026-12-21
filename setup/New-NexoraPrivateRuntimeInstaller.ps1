[CmdletBinding()]
param([Parameter(Mandatory)][string]$VerificationRoot)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
# Same-job production of a private unsigned RC. Never installs on a user PC.
if ($env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:RUNNER_OS -cne 'Windows' -or $env:GITHUB_REPOSITORY -cne 'Forz1k/NEXORA') { throw 'Private Windows build job required.' }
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
$native=Join-Path $logs 'native-pilot-binaries/managed-wpf-probe'
$hostExe=Join-Path $native 'native-runtime/nexora-host.exe'
$ffi=Join-Path $native 'native-pilot/nexora_native_ffi.dll'
if ((digest $hostExe) -cne $nativeProof.hostSha256 -or (digest $ffi) -cne $nativeProof.nativeSha256){throw 'Native binaries disagree with hosted proof.'}
$out=Join-Path $verification 'private-rc'
fresh $out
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
 "-p:SourceRevisionId=$source","-p:NexoraNativePilotFile=$ffi","-p:NexoraNativePilotSha256=$($nativeProof.nativeSha256)","-p:NexoraRuntimeHostFile=$hostExe","-p:NexoraRuntimeHostSha256=$($nativeProof.hostSha256)")
$gen=Join-Path $PSScriptRoot 'native-pilot-bench/v18_app_local_manifest.py'
$manifest=Join-Path $out 'nexora-app-local.sha256'
checked dotnet ($publish + @('-o',$first))
Copy-Item -LiteralPath $notices -Destination (Join-Path $first 'notices') -Recurse
checked python @('-B',$gen,'write',$first,$manifest)
$pin=digest $manifest
checked dotnet ($publish + @('-o',$final,"-p:NexoraPortableRuntimeManifest=$manifest","-p:NexoraPortableRuntimeSha256=$pin"))
Copy-Item -LiteralPath $notices -Destination (Join-Path $final 'notices') -Recurse
checked python @('-B',$gen,'verify',$final,$manifest)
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
$receipt=[ordered]@{schema='nexora.per-user-installer.v22.1';sourceCommit=$source;sourceTree=$tree;testedMergeCommit=$identity.testedCommit;testedMergeTree=$identity.testedTree;appLocalManifest=$pin;hostSha256=$nativeProof.hostSha256;ffiSha256=$nativeProof.nativeSha256;payloadRelativeDirectory=('packages/'+$slot);productVersion=$version;installer=(Split-Path -Leaf $setup);installerSha256=(digest $setup);authenticode=$signature;files=$expected;runtimeAutoEnabled=$false;windowsClientTested=$false;physicalAcceptance=$false;releaseApproved=$false}
$receipt|ConvertTo-Json -Depth 6|Set-Content -LiteralPath (Join-Path $delivery 'BUILD_PROVENANCE.json') -Encoding utf8
("$($receipt.installerSha256)  $($receipt.installer)") | Set-Content -LiteralPath (Join-Path $delivery 'SHA256SUMS.txt') -Encoding ascii
