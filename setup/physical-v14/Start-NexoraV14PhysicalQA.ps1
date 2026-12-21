[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$RunnerDirectory,
    [switch]$RunSafe,
    [switch]$ConfirmRuntimeSoak
)
$ErrorActionPreference='Stop'
if ($env:OS -cne 'Windows_NT' -or ![Environment]::Is64BitProcess) { throw 'Use ordinary-user 64-bit Windows PowerShell / PowerShell.' }
if ($ConfirmRuntimeSoak -and !$RunSafe) { throw 'The extended hour requires both -RunSafe and -ConfirmRuntimeSoak.' }
$pin=Get-Content -LiteralPath (Join-Path $PSScriptRoot 'EXPECTED_BUILD.json') -Raw | ConvertFrom-Json
if ($pin.sourceCommit -cnotmatch '^[a-f0-9]{40}$' -or $pin.sourceTree -cnotmatch '^[a-f0-9]{40}$' -or $pin.runnerZipSha256 -cnotmatch '^[a-f0-9]{64}$') {
    throw 'Prepared archive is missing an exact source/tree and Runner ZIP pin.'
}
$root=(Resolve-Path -LiteralPath $RunnerDirectory).Path
if ((Get-Item -LiteralPath $root -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Do not use a linked Runner directory.' }
$items=@('BUILD_SOURCE.txt','BUILD_TREE.txt','RUNNER_EDITION.txt','Run-Video-QA.ps1')
foreach($part in $items) {
    $file=Get-Item -LiteralPath (Join-Path $root $part) -Force
    if ($file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Untrusted Runner entry $part." }
}
if ((Get-Content -LiteralPath (Join-Path $root 'BUILD_SOURCE.txt') -Raw).Trim() -cne $pin.sourceCommit -or
    (Get-Content -LiteralPath (Join-Path $root 'BUILD_TREE.txt') -Raw).Trim() -cne $pin.sourceTree -or
    (Get-Content -LiteralPath (Join-Path $root 'RUNNER_EDITION.txt') -Raw).Trim() -cne '8') { throw 'Runner source/tree/edition is not the prepared candidate.' }
$launcher=Join-Path $root 'Run-Video-QA.ps1'
if ((Get-FileHash -LiteralPath $launcher -Algorithm SHA256).Hash.ToLowerInvariant() -cne $pin.launcherSha256) {
    throw 'Prepared launcher hash differs. Do not execute.'
}
$dir=Join-Path ([IO.Path]::GetTempPath()) ('NEXORA-V14-Prepared-'+[guid]::NewGuid().ToString('N'))
$null=New-Item -ItemType Directory -Path $dir
$log=Join-Path $dir 'prepared-dispatch.ndjson'
$utf8=[Text.UTF8Encoding]::new($false)
function Record($Entry) {
    $Entry.utc=[DateTime]::UtcNow.ToString('O')
    $bytes=$utf8.GetBytes(($Entry | ConvertTo-Json -Compress -Depth 6)+"`n")
    $file=[IO.File]::Open($log,[IO.FileMode]::Append,[IO.FileAccess]::Write,[IO.FileShare]::Read)
    try { $file.Write($bytes,0,$bytes.Length); $file.Flush($true) }
    finally { $file.Dispose() }
}
Record ([ordered]@{kind='start';source=$pin.sourceCommit;tree=$pin.sourceTree;full_bundle=$false;windows_build=[Environment]::OSVersion.Version.Build})
'Prepared dispatch log: '+$log
$engine=if($PSVersionTable.PSEdition -eq 'Core') { Join-Path $PSHOME 'pwsh.exe' } else { Join-Path $PSHOME 'powershell.exe' }
$steps=[Collections.Generic.List[string]]::new()
$steps.Add('integrity')
if ($RunSafe) {
    if ($PSVersionTable.PSEdition -ne 'Core') { throw 'Use ordinary-user PowerShell 7 for the native scenarios; no SDK required.' }
    foreach($name in 'native-scanner','native-runtime-v14-smoke','native-gpu') { $steps.Add($name) }
}
if ($ConfirmRuntimeSoak) { $steps.Add('native-runtime-soak') }
$outside=@('tray-menu-reopen','posted-explorer-restart','dpi-monitor-topology','games-presentmon-a-b-c-d','gui-candidate-performance',
    'native-cleanup-executor','privileged-process-actions','system-network-changes')
foreach($name in $outside) {
    Record ([ordered]@{kind='not_run';scenario=$name;reason='Separate interactive and authorization scope; never silently run by the prepared dispatcher.'})
}
foreach($scenario in $steps) {
    Record ([ordered]@{kind='scenario_started';scenario=$scenario})
    $extra=if($scenario -eq 'native-runtime-soak') { @('-ConfirmRuntimeSoak') } else { @() }
    & $engine -NoProfile -File $launcher -Scenario $scenario @extra
    $code=$LASTEXITCODE
    Record ([ordered]@{kind='scenario_finished';scenario=$scenario;exit_code=$code;interpretation='Inspect the Runner scenario report; process exit alone does not establish a pass.'})
    if ($code -ne 0) { Record ([ordered]@{kind='dispatcher_stopped';reason='scenario_nonzero';scope_complete=$false}); exit $code }
}
Record ([ordered]@{kind='dispatcher_finished';scope_complete=$false;note='Selected steps returned exit zero. The separate physical acceptance matrix is not marked passed.'})
