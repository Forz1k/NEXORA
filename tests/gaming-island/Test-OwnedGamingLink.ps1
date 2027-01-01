[CmdletBinding()]param([string]$Exe,[ValidateSet('ordinary','instrumented')][string]$Mode)
$ErrorActionPreference='Stop'
if(!$IsWindows -or $env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted'){throw 'Hosted only'}
$dir=Join-Path ([IO.Path]::GetTempPath()) ('NEXORA-clipboard-island-'+[Guid]::NewGuid().ToString('N'))
$exe=(Resolve-Path -LiteralPath $Exe).Path
$ownIsland=Join-Path (Split-Path -Parent $exe) 'island/nexora-host.exe'
$studioSha=(Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
$islandSha=(Get-FileHash -LiteralPath $ownIsland -Algorithm SHA256).Hash
$p=Start-Process $exe -ArgumentList @('--qa-clipboard-island-package-hosted','--data-dir',('"'+$dir+'"')) -PassThru
try{
  $done=$p.WaitForExit(120000)
  $stage=Join-Path $dir 'gaming-link-stages.txt';$lines=@()
  if(Test-Path -LiteralPath $stage -PathType Leaf){
    $lines=@(Get-Content -LiteralPath $stage)
    if($lines.Count -gt 16 -or @($lines|Where-Object {$_ -cnotmatch '^(ANCHORED_FIXTURE_VALIDATED|BASELINE_LAUNCH_RETURNED|BASELINE_OWNED_EXIT|GAMING_PAIR_START|V2_AUTHENTICATED|V2_GENERATION_VERIFIED|V2_HWND_VERIFIED|ORDINARY_TRANSPORT_ALIVE|PRINT_TIMEOUT|PRINT_NO_RESULT|PRINT_SOLID|PRINT_DRAWN|PRINT_UNTOUCHED|BASELINE_PRINT|LIVE_PRINT_DENIED|SILENCE_RESTORED|REVOKE_RESTORED|V2_FIELDS_INDEPENDENTLY_EXPIRED|EOF_RESTORED)$'}).Count){throw 'Unexpected diagnostic code'}
  }
  [ordered]@{mode=$Mode;studio_sha256=$studioSha;island_sha256=$islandSha;completed=[bool]$done;exit_code=if($done){$p.ExitCode}else{$null};stages=$lines}|ConvertTo-Json |Set-Content (Join-Path $env:RUNNER_TEMP ("GamingHub-Pair-"+$Mode+".json"))
  if(!$done -or $p.ExitCode -ne 0){throw 'Owned gaming-link Studio QA failed'}
  $proof=Get-Content (Join-Path $dir 'gaming-island-link.txt') -Raw
  $expected=if($Mode -eq 'ordinary'){'ORDINARY_VERIFIED_PAIR V2_HELLO OWNED_TRANSPORT_ALIVE OWNED_EXIT'}else{'INSTRUMENTED_VERIFIED_PAIR V2_HELLO APPLIED_PRINT_DENIED EXPIRED_RESTORED REVOKED_RESTORED EOF_RESTORED OWNED_EXIT'}
  if($Mode -eq 'instrumented' -and $env:GITHUB_REF -ceq 'refs/heads/feature/gaming-hub-v5-live-alerts' -and @($lines|Where-Object {$_ -ceq 'V2_FIELDS_INDEPENDENTLY_EXPIRED'}).Count -ne 1){throw 'Missing independent v2 field expiry'}
  if($proof -cne $expected){throw 'Missing exact receipt'}
  Write-Host $proof
}finally{if(!$p.HasExited){$p.Kill();[void]$p.WaitForExit(5000)};$p.Dispose()}
