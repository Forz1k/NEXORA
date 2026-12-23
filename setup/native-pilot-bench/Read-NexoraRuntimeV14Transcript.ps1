[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$InputPath,
    [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedSourceCommit,
    [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedSourceTree,
    [ValidatePattern('^[a-f0-9]{64}$')][string]$ExpectedManifestSha256,
    [switch]$ExpectShortContract
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$item=Get-Item -LiteralPath $InputPath -Force
if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $item.Length -gt 8MB) {
    throw 'Only the bounded, regular owned QA JSONL file may be interpreted.'
}
$rows=@(Get-Content -LiteralPath $InputPath -Encoding UTF8 | ForEach-Object { $_ | ConvertFrom-Json })
if (!$rows.Count -or $rows[0].event -cne 'metadata' -or $rows[0].schema -cne 'nexora.runtime-v14-headless-soak.v1' -or
    $rows[0].source_commit -cne $ExpectedSourceCommit -or $rows[0].source_tree -cne $ExpectedSourceTree -or
    ($ExpectedManifestSha256 -and $rows[0].package_manifest_sha256 -cne $ExpectedManifestSha256) -or
    $rows[0].contract_smoke -ne $ExpectShortContract.IsPresent) {
    throw 'Unrecognized or mismatched Runtime transcript identity.'
}
$head=$rows[0]; $tail=$rows[-1]
$samples=@($rows | Where-Object event -CEQ 'sample')
$phases=@($rows | Where-Object event -CEQ 'phase')
if ($tail.event -cne 'outcome' -or $tail.status -cne 'PASS') {
    return [pscustomobject]@{
        status=$(if ($tail.event -ceq 'outcome') {'FAILED'} else {'INCOMPLETE'})
        observed_samples=$samples.Count; final_event_present=$tail.event -ceq 'outcome'; hardware_claim='none'; leak_verdict='NOT_EVALUATED'
    }
}
if ($tail.contract_smoke -ne $ExpectShortContract.IsPresent -or !$tail.owned_host_stopped -or
    $samples.Count -ne $tail.sample_count -or $samples.Count -lt 2 -or
    $phases.Count -ne ($tail.reconnect_count+2) -or $tail.reconnect_count -lt 1 -or
    $phases[0].phase -cne 'start' -or $phases[-1].phase -cne 'stop' -or
    @($rows | Where-Object event -CEQ 'outcome').Count -ne 1 -or @($rows | Where-Object event -CEQ 'metadata').Count -ne 1) {
    throw 'V14 transcript completion evidence is incomplete or inconsistent.'
}
$first=$phases[0].evidence.probe
[long]$wpfCreation=0
[uint64]$qpc=0
for ($i=0; $i -lt $phases.Count; $i++) {
    $expected=if ($i -eq 0) {'start'} elseif ($i -eq ($phases.Count-1)) {'stop'} else {'observe'}
    $r=$phases[$i].evidence.probe
    if ($phases[$i].phase -cne $expected -or $r.schema -cne 'nexora.named-v14-headless-phase.v1' -or $r.phase -cne $expected -or
        $phases[$i].evidence.process_exit_code -ne 0 -or $r.host_pid -ne $first.host_pid -or
        $r.host_created_filetime -cne $first.host_created_filetime -or [long]$r.wpf_created_filetime -le $wpfCreation -or
        [uint64]$r.monotonic_100ns -le $qpc -or $r.host_exit_verified -ne ($expected -ceq 'stop')) {
        throw 'Cross-client Host generation, WPF exit or sequence evidence is inconsistent.'
    }
    $wpfCreation=[long]$r.wpf_created_filetime
    $qpc=[uint64]$r.monotonic_100ns
}
[long]$largest=0
[long]$prevElapsed=-1
[long]$cpu=0
for ($i=0; $i -lt $samples.Count; $i++) {
    $s=$samples[$i]
    if ($s.sample_index -ne ($i+1) -or $s.host_pid -ne $first.host_pid -or
        $s.host_created_filetime -cne $first.host_created_filetime -or $s.elapsed_ms -le $prevElapsed -or
        $s.cpu_time_100ns -lt $cpu -or $s.working_set_bytes -le 0 -or $s.private_bytes -le 0 -or
        $s.handle_count -le 0 -or $s.thread_count -le 0) { throw 'Independent sample chronology/counters did not agree.' }
    if ($prevElapsed -ge 0) { $largest=[Math]::Max($largest,[long]$s.elapsed_ms-$prevElapsed) }
    $prevElapsed=[long]$s.elapsed_ms
    $cpu=[long]$s.cpu_time_100ns
}
$coverage=[long]$samples[-1].elapsed_ms-[long]$samples[0].elapsed_ms
if ($coverage -ne $tail.sampled_duration_ms -or $largest -ne $tail.largest_sample_gap_ms -or $coverage -lt $head.planned_ms -or
    ($ExpectShortContract -and $tail.hour_completed) -or
    (!$ExpectShortContract -and (!$tail.hour_completed -or $coverage -lt 3600000 -or $tail.reconnect_count -lt 30 -or
        $head.interval_ms -lt 1000 -or $head.interval_ms -gt 10000 -or
        $samples.Count -lt [Math]::Ceiling($head.planned_ms/($head.interval_ms+2500.0)) -or
        $largest -gt [Math]::Max(25000,$head.interval_ms*3)))) {
    throw 'Runtime transcript cannot prove the declared coverage.'
}
[pscustomobject]@{
    status='PASS'; hour_completed=!$ExpectShortContract.IsPresent; samples=$samples.Count; coverage_ms=$coverage
    max_gap_ms=$largest; reconnects=$tail.reconnect_count; host_exit_verified=$true; first_working_set_bytes=$samples[0].working_set_bytes
    last_working_set_bytes=$samples[-1].working_set_bytes; first_private_bytes=$samples[0].private_bytes
    last_private_bytes=$samples[-1].private_bytes; first_handles=$samples[0].handle_count; last_handles=$samples[-1].handle_count
    first_threads=$samples[0].thread_count; last_threads=$samples[-1].thread_count
    cpu_delta_100ns=([long]$samples[-1].cpu_time_100ns-[long]$samples[0].cpu_time_100ns)
    scope='owned headless Runtime only'; leak_verdict='NOT_EVALUATED'
}
