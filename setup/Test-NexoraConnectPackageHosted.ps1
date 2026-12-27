[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
# Actual ordinary app-local source package, distinct from private installer.
# Never publish binaries, issue certificates, change trust, bind LAN or use a
# real owner's profile. Both Studio runs are exact owned disposable fixtures.
if(!$IsWindows -or ![Environment]::Is64BitProcess -or $env:GITHUB_ACTIONS -cne 'true' -or
 $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:RUNNER_OS -cne 'Windows' -or
 $env:GITHUB_REPOSITORY -cne 'Forz1k/NEXORA' -or $env:GITHUB_EVENT_NAME -cne 'push' -or
 $env:GITHUB_REF -cnotin @('refs/heads/feature/nexora-connect-package','refs/heads/integration/intelligent-desktop-v53',
   'refs/heads/feature/nexora-integrated-app-local','refs/heads/integration/intelligent-desktop-v59','refs/heads/integration/intelligent-desktop-v61','refs/heads/integration/intelligent-desktop-rc','refs/heads/feature/nexora-connect-normal-monitor','refs/heads/design/liquid-reference-rc')){throw 'Exact isolated hosted direct push required.'}
$event=Get-Content -LiteralPath $env:GITHUB_EVENT_PATH -Raw | ConvertFrom-Json
if($event.repository.full_name -cne $env:GITHUB_REPOSITORY -or $event.ref -cne $env:GITHUB_REF -or $event.after -cne $env:GITHUB_SHA -or $event.deleted -ne $false){throw 'Wrong source event.'}
$integrated=$env:GITHUB_REF -cin @('refs/heads/feature/nexora-integrated-app-local','refs/heads/integration/intelligent-desktop-v59','refs/heads/integration/intelligent-desktop-v61','refs/heads/integration/intelligent-desktop-rc','refs/heads/feature/nexora-connect-normal-monitor')
$root=Split-Path -Parent $PSScriptRoot
$identity=& (Join-Path $PSScriptRoot 'Get-NexoraSourceIdentity.ps1') -RepositoryRoot $root
if($identity.sourceCommit -cne $env:GITHUB_SHA -or $identity.testedCommit -cne $env:GITHUB_SHA -or
 $identity.sourceRelationship -cne 'direct-checkout' -or !$identity.treesEquivalent -or !$identity.sourceTreeVerifiedByCheckout){throw 'Exact clean source required.'}
function Checked([string]$tool,[string[]]$argv){& $tool @argv | Out-Host;if($LASTEXITCODE -ne 0){throw "$tool failed: $LASTEXITCODE"}}
function Digest([string]$path){(Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()}
function RequirePlain([string]$path){
 if($integrated){
  if(![IO.Path]::IsPathFullyQualified($path) -or $path.StartsWith('\\')){throw 'Fixed local directory required.'}
  $drive=[IO.DriveInfo]::new([IO.Path]::GetPathRoot($path))
  if($drive.DriveType -ne [IO.DriveType]::Fixed -or $drive.DriveFormat -cne 'NTFS'){throw 'Fixed NTFS required.'}
 }
 for($p=[IO.DirectoryInfo]::new($path);$null -ne $p;$p=$p.Parent){
  if(!$p.Exists -or ($p.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Missing or redirected scratch ancestor.'}
 }
}
function RequireVirgin {
 $local=[Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
 $programs=[Environment]::GetFolderPath([Environment+SpecialFolder]::Programs)
 foreach($path in @((Join-Path $local 'NEXORA'),(Join-Path $local 'Programs/NEXORA'),(Join-Path $programs 'NEXORA.lnk'),
   'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\NEXORA-Desktop-PerUser_is1')){
  if(Test-Path -LiteralPath $path){throw 'Unexpected installed or profile state.'}
 }
 $key=[Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Software\Microsoft\Windows\CurrentVersion\Run')
 try{if($null -ne $key -and $key.GetValueNames() -icontains 'NEXORA'){throw 'Unexpected startup value.'}}
 finally{if($null -ne $key){$key.Dispose()}}
 if(@(Get-Process -Name Nexora,nexora-host,Nexora.Connect -ErrorAction SilentlyContinue).Count){throw 'Unexpected active product process.'}
}
RequireVirgin
$parent=[IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($env:RUNNER_TEMP))
RequirePlain $parent
$scratch=Join-Path $parent ('nexora-connect-package-'+[Guid]::NewGuid().ToString('N'))
if(Test-Path -LiteralPath $scratch){throw 'Fresh scratch required.'}
[void](New-Item -ItemType Directory -Path $scratch)
$evidence=Join-Path $scratch 'evidence'
[void](New-Item -ItemType Directory -Path $evidence)
$success=$false;$cleanup=$false
try {
 $source=$identity.sourceCommit;$tree=$identity.sourceTree
 $project=Join-Path $root 'src/Nexora.App/Nexora.App.csproj'
 # The older V53 gate retains its separate ordinary negative baseline;
 # the integrated lane qualifies exactly one normal app-local build.
 if(!$integrated){
  $unanchored=Join-Path $scratch 'ordinary'
  Checked dotnet @('publish',$project,'-c','Release','-r','win-x64','--self-contained','false','--disable-build-servers','-warnaserror','-m:1','-o',$unanchored)
  & (Join-Path $PSScriptRoot 'Test-NexoraConnectLaunchFixture.ps1') -StudioExe (Join-Path $unanchored 'Nexora.exe') -Packaged $false -Evidence (Join-Path $evidence 'ordinary')
 }
 $connect=Join-Path $scratch 'connect-stage'
 foreach($name in @('RUSTFLAGS','CARGO_ENCODED_RUSTFLAGS','CARGO_BUILD_RUSTFLAGS','CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_RUSTFLAGS','RUSTC','RUSTC_WRAPPER','RUSTC_WORKSPACE_WRAPPER',
   'NEXORA_V15_SCAN_BENCH','NEXORA_V16_LARGE_FIXTURE','NEXORA_V18_APP_LOCAL_ARTIFACT')){
  if([Environment]::GetEnvironmentVariable($name)){throw 'Unexpected overriding Rust compiler flags.'}
 }
 $ver='1.100.1';$triple='x86_64-pc-windows-msvc'
 Checked rustup @('toolchain','install',$ver,'--profile','minimal')
 Checked rustup @('component','add','--toolchain',$ver,'rust-src')
 $compiler=(& rustc "+$ver" -Vv|Out-String)
 if($LASTEXITCODE -ne 0 -or $compiler -notmatch '(?m)^release: 1\.100\.1\s*$' -or $compiler -notmatch '(?m)^host: x86_64-pc-windows-msvc\s*$'){throw 'Unexpected compiler.'}
 $sysroot=(& rustc "+$ver" --print sysroot|Out-String).Trim()
 if($LASTEXITCODE -ne 0 -or ![IO.Path]::IsPathFullyQualified($sysroot)){throw 'Unexpected compiler sysroot.'}
 $target=Join-Path $scratch 'cargo'
 $common=@('--manifest-path',(Join-Path $root 'native/Cargo.toml'),'--target-dir',$target,'--target',$triple,
    '--release','--offline','--locked','--no-default-features','-p','nexora-host','-p','nexora-native-ffi')
 try {
  $env:CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_RUSTFLAGS='-C target-feature=+crt-static'
  Checked cargo (@("+$ver",'build')+$common)
 } finally {$env:CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_RUSTFLAGS=$null}
 $hostExe=Join-Path $target "$triple/release/nexora-host.exe"
 $ffi=Join-Path $target "$triple/release/nexora_native_ffi.dll"
 Checked python @('-B',(Join-Path $PSScriptRoot 'verify_product_ffi.py'),$ffi)
 $hostHash=Digest $hostExe;$ffiHash=Digest $ffi
 & (Join-Path $PSScriptRoot 'Stage-NexoraConnectPackage.ps1') -OutputDirectory $connect -SourceCommit $source -ProductionHost $hostExe -HostSha256 $hostHash
 $connectHash=Digest (Join-Path $connect 'Nexora.Connect.exe')
 $first=Join-Path $scratch 'first';$final=Join-Path $scratch 'payload'
 $notices=Join-Path $scratch 'rust-notices'
 Checked python @('-B',(Join-Path $PSScriptRoot 'stage_rust_notices.py'),$sysroot,$notices)
 $publish=@('publish',$project,'-c','Release','-r','win-x64','--self-contained','true','--disable-build-servers','-m:1','-warnaserror',
  '-p:NexoraOwnedLabBuild=false','-p:PublishSingleFile=false','-p:DebugType=none','-p:DebugSymbols=false','-p:NexoraConnectPackage=true',
  "-p:SourceRevisionId=$source","-p:NexoraNativePilotFile=$ffi","-p:NexoraNativePilotSha256=$ffiHash",
  "-p:NexoraRuntimeHostFile=$hostExe","-p:NexoraRuntimeHostSha256=$hostHash")
 function CopyClosure([string]$dest){
  Copy-Item -LiteralPath $connect -Destination (Join-Path $dest 'connect') -Recurse
  $n=Join-Path $dest 'notices';[void](New-Item -ItemType Directory -Path $n)
  Copy-Item -LiteralPath $notices -Destination (Join-Path $n 'rust-1.100.1') -Recurse
 }
 $manifest=Join-Path $scratch 'nexora-app-local.sha256'
 $generator=Join-Path $PSScriptRoot 'native-pilot-bench/v18_app_local_manifest.py'
 Checked dotnet ($publish+@('-o',$first));CopyClosure $first
 Checked python @('-B',$generator,'write',$first,$manifest)
 $pin=Digest $manifest
 Checked dotnet ($publish+@('-o',$final,"-p:NexoraPortableRuntimeManifest=$manifest","-p:NexoraPortableRuntimeSha256=$pin"));CopyClosure $final
 Checked python @('-B',$generator,'verify',$final,$manifest)
 if((Digest (Join-Path $final 'nexora-app-local.sha256')) -cne $pin -or
  (Digest (Join-Path $final 'connect/Nexora.Connect.exe')) -cne $connectHash -or
  (Digest (Join-Path $final 'native-runtime/nexora-host.exe')) -cne $hostHash -or
  (Digest (Join-Path $final 'native-pilot/nexora_native_ffi.dll')) -cne $ffiHash){throw 'Closure identity differs.'}
 # Independent all-file inventory complements (does not replace) the native manifest.
 . (Join-Path $PSScriptRoot 'NexoraIntegratedPackageInventory.ps1')
 $before=$null
 if($integrated){$before=Get-NexoraIntegratedInventory $final}
 if($integrated){
  $monitorProof=& (Join-Path $PSScriptRoot 'Test-NexoraNormalMonitorAnchorHosted.ps1') -PayloadDirectory $final -HostSha256 $hostHash -ConnectSha256 $connectHash
  if(@($monitorProof).Count -ne 1 -or $monitorProof -cnotmatch '^NEXORA_NORMAL_SHARED_MONITOR_PROOF='){throw 'Missing exact normal shared monitor diagnostic.'}
  $monitorReceipt=$monitorProof.Substring('NEXORA_NORMAL_SHARED_MONITOR_PROOF='.Length)|ConvertFrom-Json
  if($monitorReceipt.schema -cne 'nexora.connect-normal-anchor.v1' -or $monitorReceipt.commit -cne $source -or $monitorReceipt.tree -cne $tree -or $monitorReceipt.hostSha256 -cne $hostHash -or
   $monitorReceipt.connectSha256 -cne $connectHash -or $monitorReceipt.actualNormalExe -ne $true -or $monitorReceipt.fixedSibling -ne $true -or
   $monitorReceipt.listener -ne $false -or $monitorReceipt.sampling -ne $false -or $monitorReceipt.deviceGrant -ne $false -or
   $monitorReceipt.ownerSetup -ne $false -or $monitorReceipt.physical -ne $false -or $monitorReceipt.negativeCopyCleaned -ne $true -or $monitorReceipt.directParentFenceDenied -ne $true -or $monitorReceipt.directParentFenceDenialCode -cnotin @(21,25,26,29,34,35,36,37,38,40,41) -or @($monitorReceipt.checks).Count -ne 6){throw 'Unexpected exact normal shared monitor diagnostic.'}
  $monitorReceipt|ConvertTo-Json -Depth 6|Set-Content -LiteralPath (Join-Path $evidence 'normal-monitor-anchor.json')
  Write-Output $monitorProof
 }
 & (Join-Path $PSScriptRoot 'Test-NexoraConnectLaunchFixture.ps1') -StudioExe (Join-Path $final 'Nexora.exe') -Packaged $true -Evidence (Join-Path $evidence 'packaged')
 if($integrated){
  & (Join-Path $PSScriptRoot 'Test-NexoraIntegratedPackageFixtures.ps1') -PayloadDirectory $final -EvidenceDirectory $evidence -SourceCommit $source -SourceTree $tree -ManifestSha256 $pin -StudioExeSha256 ($before.files['Nexora.exe'].sha256) -StudioAssemblySha256 ($before.files['Nexora.dll'].sha256)
  $after=Get-NexoraIntegratedInventory $final;Assert-NexoraIntegratedInventory $before $after
  $verified=& (Join-Path $PSScriptRoot 'Get-NexoraSourceIdentity.ps1') -RepositoryRoot $root
  if($verified.sourceCommit -cne $source -or $verified.testedCommit -cne $source -or $verified.sourceTree -cne $tree -or $verified.treesEquivalent -ne $true){throw 'Source changed during package fixtures.'}
  $metrics=Get-NexoraIntegratedManifestMetrics -Inventory $before -Manifest $manifest
  $inventory=[ordered]@{schema='nexora.integrated-package-inventory.v59';commit=$source;tree=$tree;manifestSha256=$pin;
   manifestedFiles=$metrics.manifestedFiles;manifestedBytes=$metrics.manifestedBytes;maxManifestedFileBytes=$metrics.maxManifestedFileBytes;manifestFileBytes=$metrics.manifestFileBytes;
   allFiles=$before.files.Count;allBytes=$before.bytes;directories=@($before.directories|Sort-Object);files=$before.files;
   sameAllBytesAfterFixtures=$true;physical=$false;installed=$false}
  $inventory|ConvertTo-Json -Depth 6|Set-Content -LiteralPath (Join-Path $evidence 'package-inventory.json')
 }
 Checked python @('-B',$generator,'verify',$final,$manifest)
 $connectFiles=@(Get-ChildItem -LiteralPath (Join-Path $final 'connect') -File -Recurse)
 $receipt=[ordered]@{commit=$source;tree=$tree;connectExeSha256=$connectHash;appManifestSha256=$pin;hostSha256=$hostHash;ffiSha256=$ffiHash;
    connectFiles=$connectFiles.Count;connectBytes=($connectFiles|Measure-Object -Property Length -Sum).Sum;normalSelfContained=$true;
    actualOwnedStudio=$true;actualNormalConnectChild=$true;normalHostedOwnerSetupRefused=$true;installed=$false;physical=$false;listener=$false;phone=$false}
 if($integrated){
  $receipt['schema']='nexora.integrated-app-local.v59';$receipt['repositoryPrivate']=[bool]$event.repository.private;$receipt['actualSamePackageNativeAndStudio']=$true
  $receipt['fullInventoryUnchanged']=$true;$receipt['manifestedFiles']=$inventory.manifestedFiles;$receipt['manifestedBytes']=$inventory.manifestedBytes
  $receipt['allFiles']=$inventory.allFiles;$receipt['allBytes']=$inventory.allBytes
  $receipt['normalSharedMonitorAnchorVerified']=$true;$receipt['normalMonitorOwnerGrantTested']=$false;
  $receipt['legacyAnchorFilesIncludedInInventory']=$true;$receipt['frameworkDependentBaselineBuilt']=$false
  $receipt['privateInstaller']='NOT_RUN_PRIVATE_EVENT_GUARD';$receipt['windows10Client']='NOT_RUN';$receipt['releaseApproved']=$false
 }
 $receipt|ConvertTo-Json -Compress|Set-Content -LiteralPath (Join-Path $evidence 'package-proof.json')
 Write-Output ('NEXORA_CONNECT_PACKAGE_PROOF='+($receipt|ConvertTo-Json -Compress))
 # Retain exclusively generated synthetic receipts and one owned WPF preview.
 $output=Join-Path $parent $(if($integrated){'nexora-integrated-package-evidence'}else{'nexora-connect-package-evidence'})
 if(Test-Path -LiteralPath $output){throw 'Evidence already exists.'}
 if($integrated){
  # The public-safe output is an exact allowlist of synthetic receipts/images,
  # including no package tree, executables, installers, raw profile or logs.
  $allow=@('package-proof.json','package-inventory.json','integration-proof.json','normal-monitor-anchor.json','packaged/connect-studio-result.json','packaged/connect-studio-synthetic.png',
   'smart-modes/smart-modes-result.json','smart-modes/studio-smart-modes-dark.png','smart-modes/studio-smart-modes-light.png','smart-modes/studio-smart-modes-editor-draft.png','smart-modes/studio-smart-modes-editor-dark.png','smart-modes/studio-smart-modes-editor-light.png',
   'playlist/playlist-worker-result.json','playlist/playlist-first.png','playlist/playlist-video.png','playlist/playlist-last.png',
   'workflow/workflow-result.json','workflow/studio-workflow-editor.png','workflow/studio-workflow-review.png','workflow/studio-workflow-result.png','workflow/workflow-reopen-result.json','workflow/studio-workflow-reopened.png')
  $proofTree=Get-NexoraIntegratedInventory $evidence
  if($proofTree.files.Count -ne $allow.Count -or @($proofTree.files.Keys|Where-Object {$_ -cnotin $allow}).Count -or
   !$proofTree.directories.SetEquals([string[]]@('packaged','smart-modes','playlist','workflow'))){throw 'Unexpected evidence set; no artifact copied.'}
  [void](New-Item -ItemType Directory -Path $output)
  foreach($relative in $allow){
   $file=Join-Path $evidence $relative;$destination=Join-Path $output $relative
   if($proofTree.files[$relative].bytes -gt 32MB){throw 'Evidence exceeds bounded synthetic size.'}
   $folder=Split-Path -Parent $destination
   if(!(Test-Path -LiteralPath $folder)){[void](New-Item -ItemType Directory -Path $folder)}
   RequirePlain $folder
   Copy-Item -LiteralPath $file -Destination $destination
   if((Digest $destination) -cne $proofTree.files[$relative].sha256){throw 'Evidence copy changed.'}
  }
  Assert-NexoraIntegratedInventory $proofTree (Get-NexoraIntegratedInventory $output)
 }else{Copy-Item -LiteralPath $evidence -Destination $output -Recurse}
 $success=$true
} finally {
 RequireVirgin
 RequirePlain $scratch
 $stack=[Collections.Generic.Stack[string]]::new();$stack.Push($scratch);$count=0
 while($stack.Count){
   foreach($item in Get-ChildItem -LiteralPath ($stack.Pop()) -Force){
    if(++$count -gt 100000 -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Refuse cleanup of redirected/oversized owned scratch.'}
    if($item.PSIsContainer){$stack.Push($item.FullName)}
   }
 }
 [IO.Directory]::Delete($scratch,$true)
 if(Test-Path -LiteralPath $scratch){throw 'Owned scratch remains.'}
 $cleanup=$true
 Write-Output 'NEXORA_CONNECT_PACKAGE_CLEANUP=VERIFIED;no_remaining_product_process_or_profile'
 if($integrated){Write-Output 'NEXORA_INTEGRATED_PACKAGE_CLEANUP=VERIFIED;normal_package_removed;no_remaining_product_process_or_profile'}
}
if(!$success -or !$cleanup){throw 'Incomplete app-local proof.'}
