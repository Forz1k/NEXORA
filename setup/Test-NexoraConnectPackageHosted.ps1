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
 $env:GITHUB_REF -cnotin @('refs/heads/feature/nexora-connect-package','refs/heads/integration/intelligent-desktop-v53')){throw 'Exact isolated hosted direct push required.'}
$event=Get-Content -LiteralPath $env:GITHUB_EVENT_PATH -Raw | ConvertFrom-Json
if($event.repository.full_name -cne $env:GITHUB_REPOSITORY -or $event.ref -cne $env:GITHUB_REF -or $event.after -cne $env:GITHUB_SHA -or $event.deleted -ne $false){throw 'Wrong source event.'}
$root=Split-Path -Parent $PSScriptRoot
$identity=& (Join-Path $PSScriptRoot 'Get-NexoraSourceIdentity.ps1') -RepositoryRoot $root
if($identity.sourceCommit -cne $env:GITHUB_SHA -or $identity.testedCommit -cne $env:GITHUB_SHA -or
 $identity.sourceRelationship -cne 'direct-checkout' -or !$identity.treesEquivalent -or !$identity.sourceTreeVerifiedByCheckout){throw 'Exact clean source required.'}
function Checked([string]$tool,[string[]]$argv){& $tool @argv | Out-Host;if($LASTEXITCODE -ne 0){throw "$tool failed: $LASTEXITCODE"}}
function Digest([string]$path){(Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()}
function RequirePlain([string]$path){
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
 $unanchored=Join-Path $scratch 'ordinary'
 Checked dotnet @('publish',$project,'-c','Release','-r','win-x64','--self-contained','false','--disable-build-servers','-warnaserror','-m:1','-o',$unanchored)
 & (Join-Path $PSScriptRoot 'Test-NexoraConnectLaunchFixture.ps1') -StudioExe (Join-Path $unanchored 'Nexora.exe') -Packaged $false -Evidence (Join-Path $evidence 'ordinary')
 $connect=Join-Path $scratch 'connect-stage'
 & (Join-Path $PSScriptRoot 'Stage-NexoraConnectPackage.ps1') -OutputDirectory $connect -SourceCommit $source
 $connectHash=Digest (Join-Path $connect 'Nexora.Connect.exe')
 foreach($name in @('RUSTFLAGS','CARGO_ENCODED_RUSTFLAGS','CARGO_BUILD_RUSTFLAGS','CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_RUSTFLAGS','RUSTC','RUSTC_WRAPPER','RUSTC_WORKSPACE_WRAPPER')){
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
 $first=Join-Path $scratch 'first';$final=Join-Path $scratch 'payload'
 $notices=Join-Path $scratch 'rust-notices'
 Checked python @('-B',(Join-Path $PSScriptRoot 'stage_rust_notices.py'),$sysroot,$notices)
 $publish=@('publish',$project,'-c','Release','-r','win-x64','--self-contained','true','--disable-build-servers','-m:1','-warnaserror',
  '-p:NexoraOwnedLabBuild=false','-p:DebugType=none','-p:DebugSymbols=false','-p:NexoraConnectPackage=true',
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
 & (Join-Path $PSScriptRoot 'Test-NexoraConnectLaunchFixture.ps1') -StudioExe (Join-Path $final 'Nexora.exe') -Packaged $true -Evidence (Join-Path $evidence 'packaged')
 Checked python @('-B',$generator,'verify',$final,$manifest)
 $connectFiles=@(Get-ChildItem -LiteralPath (Join-Path $final 'connect') -File -Recurse)
 $receipt=[ordered]@{commit=$source;tree=$tree;connectExeSha256=$connectHash;appManifestSha256=$pin;hostSha256=$hostHash;ffiSha256=$ffiHash;
    connectFiles=$connectFiles.Count;connectBytes=($connectFiles|Measure-Object -Property Length -Sum).Sum;normalSelfContained=$true;
    actualOwnedStudio=$true;actualNormalConnectChild=$true;normalHostedOwnerSetupRefused=$true;installed=$false;physical=$false;listener=$false;phone=$false}
 $receipt|ConvertTo-Json -Compress|Set-Content -LiteralPath (Join-Path $evidence 'package-proof.json')
 Write-Output ('NEXORA_CONNECT_PACKAGE_PROOF='+($receipt|ConvertTo-Json -Compress))
 # Retain exclusively generated synthetic receipts and one owned WPF preview.
 $output=Join-Path $parent 'nexora-connect-package-evidence'
 if(Test-Path -LiteralPath $output){throw 'Evidence already exists.'}
 Copy-Item -LiteralPath $evidence -Destination $output -Recurse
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
}
if(!$success -or !$cleanup){throw 'Incomplete app-local proof.'}
