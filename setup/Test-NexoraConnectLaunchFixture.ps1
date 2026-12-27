[CmdletBinding()]
param([Parameter(Mandatory)][string]$StudioExe,[Parameter(Mandatory)][bool]$Packaged,[Parameter(Mandatory)][string]$Evidence)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
if($env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:RUNNER_OS -cne 'Windows' -or $env:GITHUB_REPOSITORY -cne 'Forz1k/NEXORA'){throw 'Exact isolated hosted fixture required.'}
$runner=[IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($env:RUNNER_TEMP))
$temp=[IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath([IO.Path]::GetTempPath()))
function RequirePlain([string]$path){
 for($p=[IO.DirectoryInfo]::new($path);$null -ne $p;$p=$p.Parent){
  if(!$p.Exists -or ($p.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Missing or redirected fixture ancestor.'}
 }
}
function RequireFile([string]$path){
 RequirePlain (Split-Path -Parent $path)
 if(!(Test-Path -LiteralPath $path -PathType Leaf) -or ((Get-Item -LiteralPath $path).Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Missing or redirected fixture file.'}
}
function RequireNoWorker {
 if(@(Get-Process -Name Nexora,nexora-host,Nexora.Connect -ErrorAction SilentlyContinue).Count){throw 'Unexpected product process; no broad process termination.'}
}
RequirePlain $runner; RequirePlain $temp; RequireNoWorker
$exe=[IO.Path]::GetFullPath($StudioExe)
$out=[IO.Path]::GetFullPath($Evidence)
if([IO.Path]::GetFileName($exe) -cne 'Nexora.exe' -or !$exe.StartsWith($runner+'\',[StringComparison]::OrdinalIgnoreCase) -or
   !$out.StartsWith($runner+'\',[StringComparison]::OrdinalIgnoreCase) -or (Test-Path -LiteralPath $out)){throw 'Expected exact owned executable/evidence path.'}
RequireFile $exe; RequirePlain (Split-Path -Parent $out)
[void](New-Item -ItemType Directory -Path $out)
$dir=Join-Path $temp ('NEXORA-connect-launch-'+[Guid]::NewGuid().ToString('N'))
if(Test-Path -LiteralPath $dir){throw 'Fixture already exists.'}
$child=Start-Process -FilePath $exe -ArgumentList @('--qa-connect-launch-hosted','--data-dir',('"'+$dir+'"')) -PassThru
try {
 if(!$child.WaitForExit(150000)){throw 'Owned Connect launch fixture timed out.'}
 $log=Join-Path $dir 'nexora.log'
 if(Test-Path -LiteralPath $log){RequireFile $log;Get-Content -LiteralPath $log | Out-Host}
 if($child.ExitCode -ne 0){
  $failure=Join-Path $dir 'connect-launch-error.txt'
  if(Test-Path -LiteralPath $failure){RequireFile $failure;Get-Content -LiteralPath $failure}
  throw "Connect launch fixture failed: $($child.ExitCode)"
 }
 if(!(Select-String -Quiet -LiteralPath $log -Pattern ' connect_launch_studio_hosted_verified$')){throw 'Missing actual Studio receipt.'}
 foreach($name in @('connect-studio-result.json','connect-studio-synthetic.png')){
  $file=Join-Path $dir $name;RequireFile $file;Copy-Item -LiteralPath $file -Destination $out
  Get-FileHash -LiteralPath $file -Algorithm SHA256
 }
 $r=Get-Content -LiteralPath (Join-Path $dir 'connect-studio-result.json') -Raw | ConvertFrom-Json
 if($r.commit -cne $env:GITHUB_SHA -or $r.packaged -ne $Packaged -or $r.actualNormalConnectChild -ne $Packaged -or
    $r.normalHostedOwnerSetupRefused -ne $Packaged -or $r.actualSuspendedJobForcedStop -ne $Packaged -or $r.actualOwnedNormalMonitorParentFence -ne $Packaged -or $r.localParentProofPipe -ne $Packaged -or $r.localParentWrongPeerDenied -ne $Packaged -or $r.actualWindowedNoConsoleProof -ne $Packaged -or $r.actualAttachedConsoleDenied -ne $Packaged -or $r.normalHostedWindowedSetupRefused -ne $Packaged -or !$r.actualOwnedStudioControls -or $r.certificate -or $r.listener -or $r.phone -or $r.physical){throw 'Unexpected actual fixture scope.'}
 Write-Output ('NEXORA_CONNECT_STUDIO_RESULT='+($r|ConvertTo-Json -Compress))
} finally {
 if(!$child.HasExited){$child.Kill();if(!$child.WaitForExit(5000)){throw 'Exact owned Studio still alive.'}}
 $child.Dispose();RequireNoWorker
 if(Test-Path -LiteralPath $dir){
  RequirePlain $dir
  $stack=[Collections.Generic.Stack[string]]::new();$stack.Push($dir);$count=0
  while($stack.Count){
   foreach($item in Get-ChildItem -LiteralPath ($stack.Pop()) -Force){
    if(++$count -gt 100000 -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Refuse cleanup of redirected/oversized owned fixture.'}
    if($item.PSIsContainer){$stack.Push($item.FullName)}
   }
  }
  [IO.Directory]::Delete($dir,$true)
 }
 if(Test-Path -LiteralPath $dir){throw 'Owned fixture remains.'}
 Write-Output 'NEXORA_CONNECT_STUDIO_CLEANUP=VERIFIED;exact_child;bounded_plain_scratch'
}
