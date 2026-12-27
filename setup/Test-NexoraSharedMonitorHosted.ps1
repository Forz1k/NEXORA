Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
# Separate hosted-only sibling test binary; same read-only/Pairing/owner
# panel paths. Never normal guided owner entry, installed profile or LAN.
if(!$IsWindows -or ![Environment]::Is64BitProcess -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or
   $env:GITHUB_EVENT_NAME -cne 'push' -or $env:GITHUB_REPOSITORY -cne 'Forz1k/NEXORA' -or
   $env:GITHUB_REF -cnotin @('refs/heads/feature/nexora-connect-normal-monitor','refs/heads/integration/intelligent-desktop-v61','refs/heads/integration/intelligent-desktop-rc')){throw 'Exact owned hosted scope required.'}
$event=Get-Content -LiteralPath $env:GITHUB_EVENT_PATH -Raw|ConvertFrom-Json
if($event.after -cne $env:GITHUB_SHA -or $event.ref -cne $env:GITHUB_REF -or $event.repository.full_name -cne $env:GITHUB_REPOSITORY -or $event.deleted -ne $false){throw 'Wrong source event.'}
$repo=Split-Path -Parent $PSScriptRoot
$source=& (Join-Path $PSScriptRoot 'Get-NexoraSourceIdentity.ps1') -RepositoryRoot $repo
if(!$source.treesEquivalent -or $source.sourceRelationship -cne 'direct-checkout'){throw 'Exact source tree required.'}
$root=[IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($env:RUNNER_TEMP))
for($p=[IO.DirectoryInfo]::new($root);$null -ne $p;$p=$p.Parent){
 if(!$p.Exists -or ($p.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Invalid fixture ancestor.'}
}
$dir=Join-Path $root ('nexora-connect-monitor-proof-'+[Guid]::NewGuid().ToString('N'))
if(Test-Path -LiteralPath $dir){throw 'Fresh fixture required.'}
if(@(Get-Process -Name Nexora,nexora-host,Nexora.Connect -ErrorAction SilentlyContinue).Count){throw 'Unexpected existing product process.'}
[void](New-Item -ItemType Directory -Path $dir)
function Checked([string]$exe,[string[]]$argv){& $exe @argv|Out-Host;if($LASTEXITCODE -ne 0){throw "$exe failed."}}
function Digest([string]$path){(Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()}
try {
 foreach($name in @('RUSTFLAGS','CARGO_ENCODED_RUSTFLAGS','CARGO_BUILD_RUSTFLAGS','CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_RUSTFLAGS','RUSTC','RUSTC_WRAPPER','RUSTC_WORKSPACE_WRAPPER')){
   if([Environment]::GetEnvironmentVariable($name)){throw 'Unexpected overriding Rust compiler flags.'}
 }
 Checked rustup @('toolchain','install','1.100.1','--profile','minimal')
 $info=(& rustc '+1.100.1' -Vv|Out-String)
 if($LASTEXITCODE -ne 0 -or $info -notmatch '(?m)^release: 1\.100\.1\s*$' -or $info -notmatch '(?m)^host: x86_64-pc-windows-msvc\s*$'){throw 'Exact compiler required.'}
 $cargo=Join-Path $dir 'cargo'
 try{
   $env:CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_RUSTFLAGS='-C target-feature=+crt-static'
   Checked cargo @('+1.100.1','build','--manifest-path',(Join-Path $repo 'native/Cargo.toml'),'--target-dir',$cargo,'--target','x86_64-pc-windows-msvc','--release','--offline','--locked','--no-default-features','-p','nexora-host')
 }finally{$env:CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_RUSTFLAGS=$null}
 $hostExe=Join-Path $cargo 'x86_64-pc-windows-msvc/release/nexora-host.exe';$sha=Digest $hostExe
 $payload=Join-Path $dir 'payload';$connect=Join-Path $payload 'connect';$runtime=Join-Path $payload 'native-runtime'
 [void](New-Item -ItemType Directory -Path $payload)
 [void](New-Item -ItemType Directory -Path $runtime)
 Copy-Item -LiteralPath $hostExe -Destination (Join-Path $runtime 'nexora-host.exe')
 $project=Join-Path $repo 'src/Nexora.Connect/Nexora.Connect.csproj'
 Checked dotnet @('publish',$project,'-c','Release','-r','win-x64','--self-contained','true','--disable-build-servers','-warnaserror','-m:1',
   '-p:PublishSingleFile=false','-p:NexoraConnectHostedSharedMonitor=true','-p:NexoraConnectNormalSharedMonitor=false',
   '-p:NexoraConnectHostedMonitorBuild=false','-p:NexoraConnectHostedPreviewBuild=false',"-p:NexoraConnectSharedHostSha256=$sha","-p:SourceRevisionId=$env:GITHUB_SHA",'-o',$connect)
 $exe=Join-Path $connect 'Nexora.Connect.exe'
 if((Digest (Join-Path $runtime 'nexora-host.exe')) -cne $sha -or (Test-Path -LiteralPath (Join-Path $connect 'native-runtime'))){throw 'Exact shared Host closure required.'}
 $labDigest=Digest $exe
 $lines=@(& python -B (Join-Path $repo 'tests/Connect/monitor_smoke.py') --shared-exe $exe --host-sha $sha)
 $lines|Out-Host
 if($LASTEXITCODE -ne 0 -or @($lines|Where-Object {$_ -ceq 'SHARED_MONITOR_HOSTED_QA_PASS;actual_owned_sibling_host;synthetic_tls_loopback;actual_owner_panel;normal_owner_NOT_RUN;no_metrics_logged;physical_NOT_RUN;lan_NOT_RUN;phone_NOT_RUN'}).Count -ne 1){throw 'Actual shared sibling TLS/owner proof missing.'}
 foreach($case in @('actual owner button grants only selected synthetic device','actual owner monitor-only revoke preserves other grant','actual owner panel exit preserves exact established other grant',
   'actual first observation RAM and unknown CPU','actual paired CPU and RAM projected only','stale generation cannot read replacement','actual 120-second separate grant expires without disconnect or replay','owned Host cleanup')){
   if($lines -cnotcontains ('PASS '+$case)){throw 'Missing mandatory synthetic actual monitor check.'}
 }
 $retiredMarker='PASS expired grant requires fresh explicit owner qualification on new generation'
 $sameMarker='PASS expired grant requires fresh explicit owner qualification on same live generation'
 if(($lines -ccontains $retiredMarker) -eq ($lines -ccontains $sameMarker)){throw 'Missing unique observed post-expiry Host generation outcome.'}
 $hostLeaseOutcome='same_live_explicit_grant'
 if($lines -ccontains $retiredMarker){
  foreach($required in @('exact owned idle Host signaled normal exit zero','expired grant denies requalification without existing Host','explicit fixture Host restart cannot revive expired grant')){
   if($lines -cnotcontains ('PASS '+$required)){throw 'Missing exact idle Host exit/restart denial evidence.'}
  }
  $hostLeaseOutcome='retired_zero_then_explicit_new_host_and_grant'
 }
 if((Digest $exe) -cne $labDigest -or (Digest (Join-Path $runtime 'nexora-host.exe')) -cne $sha){throw 'Exact synthetic anchor bytes changed.'}
 # Separate markerless ordinary output, no Host and no capability.
 $unanchored=Join-Path $dir 'markerless'
 Checked dotnet @('publish',$project,'-c','Release','-r','win-x64','--self-contained','true','--disable-build-servers','-warnaserror','-m:1',
   '-p:PublishSingleFile=false','-p:NexoraConnectNormalSharedMonitor=false','-p:NexoraConnectHostedSharedMonitor=false','-p:NexoraConnectHostedMonitorBuild=false','-p:NexoraConnectHostedPreviewBuild=false','-o',$unanchored)
 $deny=@(& python -B (Join-Path $repo 'tests/Connect/monitor_anchor_negative.py') --exe (Join-Path $unanchored 'Nexora.Connect.exe'))
 $deny|Out-Host
 if($LASTEXITCODE -ne 0 -or $deny -cnotcontains 'PASS markerless normal shared monitor/anchor diagnostic denied without listener'){throw 'Markerless normal deny missing.'}
 $after=& (Join-Path $PSScriptRoot 'Get-NexoraSourceIdentity.ps1') -RepositoryRoot $repo
 if($after.sourceCommit -cne $source.sourceCommit -or $after.sourceTree -cne $source.sourceTree){throw 'Source changed.'}
 Write-Output ('NEXORA_SHARED_MONITOR_SYNTHETIC_PROOF='+([ordered]@{commit=$source.sourceCommit;tree=$source.sourceTree;hostSha256=$sha;syntheticConnectSha256=$labDigest;actualOwnedHost=$true;actualOwnerPanel=$true;syntheticTls=$true;postExpiryHostOutcome=$hostLeaseOutcome;normalOwnerGrant=$false;physical=$false;lan=$false;phone=$false;markerlessDenied=$true}|ConvertTo-Json -Compress))
}finally{
 if(@(Get-Process -Name Nexora,nexora-host,Nexora.Connect -ErrorAction SilentlyContinue).Count){throw 'Unexpected product process; refuse broad termination/cleanup.'}
 if((Get-Item -LiteralPath $dir -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Refuse redirected scratch.'}
 $stack=[Collections.Generic.Stack[string]]::new();$stack.Push($dir);$count=0
 while($stack.Count){foreach($item in Get-ChildItem -LiteralPath ($stack.Pop()) -Force){
   if(++$count -gt 100000 -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Refuse unexpected scratch.'}
   if($item.PSIsContainer){$stack.Push($item.FullName)}
 }}
 [IO.Directory]::Delete($dir,$true)
 if(Test-Path -LiteralPath $dir){throw 'Owned scratch remains.'}
 Write-Output 'NEXORA_SHARED_MONITOR_SYNTHETIC_CLEANUP=VERIFIED;no_processes;owned_scratch_removed'
}
