[CmdletBinding()]
param([string]$ScratchParent = [IO.Path]::GetTempPath())
$ErrorActionPreference='Stop'
$runnerDir=Split-Path -LiteralPath $PSScriptRoot
. (Join-Path $runnerDir 'Test-NexoraV7Fixtures.ps1')
$root=Join-Path $ScratchParent ('NEXORA-v7-contract-'+[guid]::NewGuid().ToString('N'))
if (Test-Path -LiteralPath $root) { throw 'Fixture directory already exists.' }
$null=[IO.Directory]::CreateDirectory($root)
$source='aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa'
$tab=[char]9
$header='sample,elapsed_ms,raw_counter_qpc_100ns,monotonic_uptime_ms,sample_cost_ns,process_cpu_100ns,physical_total_bytes,physical_available_bytes,system_commit_bytes,system_commit_limit_bytes,system_process_count,system_thread_count,own_handles,own_working_set_bytes,own_peak_working_set_bytes,own_private_bytes,own_read_transfer_bytes,own_write_transfer_bytes,interface_rx_bytes_per_second,interface_tx_bytes_per_second'.Replace(',',$tab)
$lines=@(
    "# schema=nexora.runtime-snapshot-series.v12 source=$source mode=shared interface_index=",
    '# outcome=started private_bytes_ws_handles_cpu_are_sampler_only; completed trailer required',
    $header
)
foreach ($i in 1..3) {
    $lines+=([string[]]@($i,($i*250),($i*2500000),100,1,1,8192,4096,1000,2000,1,1,3,111,120,99,0,0,'','') -join $tab)
}
$lines+='# outcome=series_finished samples=3 elapsed_ms=750'

# Test doubles only: this exercises presentation/parsing of evidence, not OS sensors.
function Invoke-NexoraQaChild {
    param($File,$Arguments,$TimeoutMilliseconds,$MaximumCharacters)
    [pscustomobject]@{status='EXITED';exitCode=0;stdout=$fixtureOutput}
}
function New-TestDirectory {
    [IO.Directory]::CreateDirectory((Join-Path $root ([guid]::NewGuid().ToString('N')))).FullName
}
function Require-Status($received,[string]$want) {
    if ($received.status -cne $want) { throw "Expected $want, got $($received.status)." }
}
$fixtureOutput=$lines -join [Environment]::NewLine
Require-Status (Invoke-NexoraV7TelemetrySmoke -File 'fixture' -Source $source -ResultDirectory (New-TestDirectory)) 'PASS'
$bad=$lines.Clone(); $bad[3]+='99'
$fixtureOutput=$bad -join [Environment]::NewLine
$failed=$false
try { $null=Invoke-NexoraV7TelemetrySmoke -File 'fixture' -Source $source -ResultDirectory (New-TestDirectory) }
catch { $failed=$_.Exception.Message -like '*unexpected network sampling*' }
if (!$failed) { throw 'Unexpected network value was accepted.' }
$fixtureOutput="# outcome=NOT_RUN reason=requires_windows source=$source"
Require-Status (Invoke-NexoraV7TelemetrySmoke -File 'fixture' -Source $source -ResultDirectory (New-TestDirectory)) 'NOT_RUN'

$gpu=[ordered]@{schema='nexora.hardware-gpu.v13';source=$source;status='MEASURED';model='fixture';
    dedicated_video_bytes=123;process_local_current_bytes=0;process_local_budget_bytes=999;scope='fixture only'}
$fixtureOutput=$gpu|ConvertTo-Json -Compress
Require-Status (Invoke-NexoraV7GpuSmoke -File 'fixture' -Source $source -ResultDirectory (New-TestDirectory)) 'PASS'
$gpu.process_local_current_bytes=$null
$fixtureOutput=$gpu|ConvertTo-Json -Compress
Require-Status (Invoke-NexoraV7GpuSmoke -File 'fixture' -Source $source -ResultDirectory (New-TestDirectory)) 'NOT_RUN'
$gpu.source='bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb'
$fixtureOutput=$gpu|ConvertTo-Json -Compress
$failed=$false
try { $null=Invoke-NexoraV7GpuSmoke -File 'fixture' -Source $source -ResultDirectory (New-TestDirectory) }
catch { $failed=$_.Exception.Message -like '*source mismatch*' }
if (!$failed) { throw 'Unexpected GPU source was accepted.' }

Write-Host 'PASS: six V7 parser contract checks (synthetic data; no Windows/physical/sensor claim).'
Write-Host "Disposable contract fixtures retained in: $root"
