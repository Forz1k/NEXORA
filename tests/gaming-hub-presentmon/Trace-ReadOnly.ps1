if(!$IsWindows -or $env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:GITHUB_REPOSITORY -cne 'Forz1k/NEXORA'){throw 'Hosted x64 trace oracle only'}
if(!('NexoraHostedQA.ReadOnlyEtw' -as [type])){Add-Type -TypeDefinition (Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'EtwReadOnly.cs.txt')) -ErrorAction Stop}
function Get-ProjectLoggers{
 $proc=[IO.Path]::Combine($env:SystemRoot,'System32','logman.exe')
 $codes=@()
 for($i=0;$i -lt 3;$i++){
  $sessionList=& $proc query -ets 2>&1
  $code=[int]$LASTEXITCODE;$codes+=$code
  if($code -eq 0){
   $match=@($sessionList|Select-String 'NEXORA-(?:GH|LIVE)-[a-fA-F0-9]{32}').Count
   return @{success=$true;source='logman';codes=$codes;project_count=$match}
  }
  Start-Sleep -Milliseconds 150
 }
 # QueryAllTraces returns sessions this token may query. Require the ephemeral runner's observed
 # administrator role for this fallback; no permission/policy/elevation is requested or changed.
 $admin=([Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
 if(!$admin){return @{success=$false;source='logman';codes=$codes;reason='enumeration-incomplete'}}
 $stats=[NexoraHostedQA.ReadOnlyEtw]::Inventory()
 return @{success=($stats[0] -eq 0);source='QueryAllTracesW';codes=$codes;query_code=$stats[0];visible_count=$stats[1];project_count=$stats[2]}
}
function Get-ExactTraceProof([string]$name,[uint32]$wanted){
 if($wanted -notin @(0,4201)){throw 'Invalid trace query expected status'}
 $codes=@()
 for($i=0;$i -lt 6;$i++){
  # Literal operation 0 in private DllImport. There is deliberately no stop/update/control entry point here.
  $rc=[NexoraHostedQA.ReadOnlyEtw]::Exact($name);$codes+=$rc
  if($rc -eq $wanted){return @{success=$true;source='ControlTraceW/QUERY';codes=$codes;expected=$wanted}}
  if($rc -notin @(0,4201,234)){break} # access denied or unexpected numeric error remains a failed check
  Start-Sleep -Milliseconds 150
 }
 return @{success=$false;source='ControlTraceW/QUERY';codes=$codes;expected=$wanted}
}
