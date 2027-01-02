[CmdletBinding()]param([string]$Exe,[ValidateSet('ordinary','instrumented')][string]$Mode)
$ErrorActionPreference='Stop'
if(!$IsWindows -or $env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted'){throw 'Hosted only'}
$dir=Join-Path ([IO.Path]::GetTempPath()) ('NEXORA-clipboard-island-'+[Guid]::NewGuid().ToString('N'))
$exe=(Resolve-Path -LiteralPath $Exe).Path
$ownIsland=Join-Path (Split-Path -Parent $exe) 'island/nexora-host.exe'
$studioSha=(Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
$islandSha=(Get-FileHash -LiteralPath $ownIsland -Algorithm SHA256).Hash
$p=Start-Process $exe -ArgumentList @('--qa-clipboard-island-package-hosted','--data-dir',('"'+$dir+'"')) -PassThru
$fixture=$null
try{
  if($env:NEXORA_GAMING_LIFECYCLE_PAIRS -ceq '1'){
    if($env:GITHUB_REF -cne 'refs/heads/feature/gaming-hub-v8-lifecycle' -or $env:GITHUB_REPOSITORY -cne 'Forz1k/NEXORA'){throw 'Invalid lifecycle branch'}
    $sw=[Diagnostics.Stopwatch]::StartNew()
    while(!(Test-Path -LiteralPath (Join-Path $dir 'gaming-lifecycle.ready'))-and !$p.HasExited -and $sw.Elapsed.TotalSeconds -lt 55){Start-Sleep -Milliseconds 150}
    if(!(Test-Path -LiteralPath (Join-Path $dir 'gaming-lifecycle.ready'))){throw 'Pair did not request fixture'}
    $fixture=Start-Process (Join-Path $env:RUNNER_TEMP 'gaming-life-own-bin/NexoraLifecycleFixture.exe') -ArgumentList '--disposable-held-window' -PassThru
    [void]$fixture.SafeHandle
  }
  $done=$p.WaitForExit(120000)
  $stage=Join-Path $dir 'gaming-link-stages.txt';$lines=@()
  if(Test-Path -LiteralPath $stage -PathType Leaf){
    $lines=@(Get-Content -LiteralPath $stage)
    if($lines.Count -gt 16 -or @($lines|Where-Object {$_ -cnotmatch '^(ANCHORED_FIXTURE_VALIDATED|BASELINE_LAUNCH_RETURNED|BASELINE_OWNED_EXIT|GAMING_PAIR_START|V2_AUTHENTICATED|V2_GENERATION_VERIFIED|V2_HWND_VERIFIED|ORDINARY_TRANSPORT_ALIVE|PRINT_TIMEOUT|PRINT_NO_RESULT|PRINT_SOLID|PRINT_DRAWN|PRINT_UNTOUCHED|BASELINE_PRINT|LIVE_PRINT_DENIED|SILENCE_RESTORED|REVOKE_RESTORED|V2_FIELDS_INDEPENDENTLY_EXPIRED|V9_BOARD_MISSING_ZERO_EXPIRY|V9_BOARD_ORDINARY_ALIVE|EOF_RESTORED)$'}).Count){throw 'Unexpected diagnostic code'}
  }
  [ordered]@{mode=$Mode;studio_sha256=$studioSha;island_sha256=$islandSha;completed=[bool]$done;exit_code=if($done){$p.ExitCode}else{$null};stages=$lines}|ConvertTo-Json |Set-Content (Join-Path $env:RUNNER_TEMP ("GamingHub-Pair-"+$Mode+".json"))
  if($env:NEXORA_GAMING_ICON_PAIR -ceq '1'){
    if($Mode -cne 'instrumented' -or $env:GITHUB_REPOSITORY -cne 'Forz1k/NEXORA' -or $env:GITHUB_EVENT_NAME -cne 'push' -or $env:GITHUB_REF -cne 'refs/heads/feature/gaming-hub-v1-1-physical-visual'){throw 'Invalid icon pair scope'}
    $iconMarker=Join-Path $dir 'gaming-icon-pair.txt'
    $expectedIcon=@('OWN_EXE_RESOURCE_EXTRACTED_NOT_GAME_NOT_SCREEN','OP2_PLAIN_ONLY','OP2_REVOKE','OP3_LIVE_ICON_AND_PRINT_DENY','ICON_TTL_WITH_CONTEXT_LIVE','PLAIN_CONTEXT_RETIRES_ICON','OP3_REVOKE','BOTH_EXACT_OWNED_ROUTES_EXIT')
    $actualIcon=if(Test-Path -LiteralPath $iconMarker -PathType Leaf){@(Get-Content -LiteralPath $iconMarker)}else{@()}
    if($actualIcon.Count -gt $expectedIcon.Count -or @($actualIcon|Where-Object {$_ -cnotin $expectedIcon}).Count){throw 'Unexpected icon proof marker'}
    [ordered]@{scope='OWNED_SYNTHETIC_RESOURCE_ONLY';mode=$Mode;studio_sha256=$studioSha;island_sha256=$islandSha;completed=[bool]$done;exit_code=if($done){$p.ExitCode}else{$null};markers=$actualIcon}|ConvertTo-Json|Set-Content (Join-Path $env:RUNNER_TEMP 'GamingHub-Icon-Pair.json')
    if(($actualIcon -join '|') -cne ($expectedIcon -join '|')){throw 'Missing exact icon pair proof'}
  }
  if(!$done -or $p.ExitCode -ne 0){throw 'Owned gaming-link Studio QA failed'}
  $proof=Get-Content (Join-Path $dir 'gaming-island-link.txt') -Raw
  $expected=if($Mode -eq 'ordinary'){'ORDINARY_VERIFIED_PAIR V2_HELLO OWNED_TRANSPORT_ALIVE OWNED_EXIT'}else{'INSTRUMENTED_VERIFIED_PAIR V2_HELLO APPLIED_PRINT_DENIED EXPIRED_RESTORED REVOKED_RESTORED EOF_RESTORED OWNED_EXIT'}
  if($Mode -eq 'instrumented' -and $env:GITHUB_REF -ceq 'refs/heads/feature/gaming-hub-v5-live-alerts' -and @($lines|Where-Object {$_ -ceq 'V2_FIELDS_INDEPENDENTLY_EXPIRED'}).Count -ne 1){throw 'Missing independent v2 field expiry'}
  if($env:GITHUB_REF -ceq 'refs/heads/feature/gaming-hub-v13-device-slots'){
    $marker=if($Mode -ceq 'ordinary'){'V9_BOARD_ORDINARY_ALIVE'}else{'V9_BOARD_MISSING_ZERO_EXPIRY'}
    if(@($lines|Where-Object {$_ -ceq $marker}).Count -ne 1){throw 'Missing verified board projection scope'}
  }
  if($proof -cne $expected){throw 'Missing exact receipt'}
  if($null-ne $fixture){
    if(!$fixture.WaitForExit(5000) -or $fixture.ExitCode -ne 0){throw 'The external fixture did not close naturally'}
    $record=Get-Content -Raw (Join-Path $dir 'gaming-life-observation.json')|ConvertFrom-Json
    if($record.schema -ne 1 -or !$record.temporary_background_same_session -or $record.packets.Count -ne 2 -or $record.packets[0].phase -cne 'Detected' -or $record.packets[1].phase -cne 'Finished' -or
       $record.packets[0].completed_windows -ne 0 -or $null -ne $record.packets[1].fps -or $record.instrumented_native_handler -ne ($Mode -eq 'instrumented')){throw 'Wrong lifecycle proof'}
    Copy-Item -LiteralPath (Join-Path $dir 'gaming-life-observation.json') -Destination (Join-Path $env:RUNNER_TEMP ("GamingHub-Real-Lifecycle-"+$Mode+".json")) -ErrorAction Stop
  }
  Write-Host $proof
}finally{if($null-ne $fixture){if(!$fixture.HasExited){$fixture.Kill();[void]$fixture.WaitForExit(5000)};$fixture.Dispose()};if(!$p.HasExited){$p.Kill();[void]$p.WaitForExit(5000)};$p.Dispose()}
