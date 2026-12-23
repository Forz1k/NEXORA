# V7 fixture gates: this file is loaded only after package integrity passes.
function Invoke-NexoraV7TelemetrySmoke {
    param([string]$File, [string]$Source, [string]$ResultDirectory)
    $child = Invoke-NexoraQaChild -File $File -Arguments @('shared','3','250') -TimeoutMilliseconds 8000 -MaximumCharacters 16384
    $path = Join-Path $ResultDirectory 'telemetry-shared.tsv'
    $bytes = [Text.Encoding]::UTF8.GetBytes([string]$child.stdout)
    $stream = [IO.File]::Open($path,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::Read)
    try { $stream.Write($bytes,0,$bytes.Length) } finally { $stream.Dispose() }
    if ($child.status -ne 'EXITED' -or $child.exitCode -ne 0) { throw "Telemetry child failed: $($child.status) / $($child.exitCode)." }
    $lines = [IO.File]::ReadAllLines($path)
    if ($lines.Count -eq 1 -and $lines[0] -ceq "# outcome=NOT_RUN reason=requires_windows source=$Source") {
        return [ordered]@{status='NOT_RUN';reason='Windows telemetry unavailable.';evidence='telemetry-shared.tsv'}
    }
    if ($lines.Count -ne 7 -or $lines[0] -cne "# schema=nexora.runtime-snapshot-series.v12 source=$Source mode=shared interface_index=" -or
        $lines[1] -cnotmatch '^# outcome=started ' -or $lines[6] -cnotmatch '^# outcome=series_finished samples=3 elapsed_ms=[0-9]+$') {
        throw 'Telemetry sampler source, completion or mode mismatch.'
    }
    $columns = $lines[2].Split([char]9)
    $needed = @{sample=0;elapsed_ms=1;raw_counter_qpc_100ns=2;physical_total_bytes=6;physical_available_bytes=7;
                own_handles=12;own_working_set_bytes=13;own_private_bytes=15;interface_rx_bytes_per_second=18;interface_tx_bytes_per_second=19}
    if ($columns.Count -ne 20) { throw 'Unexpected telemetry columns.' }
    foreach ($field in $needed.Keys) {
        if ($columns[$needed[$field]] -cne $field) { throw "Missing or moved telemetry column: $field." }
    }
    $priorQpc = [uint64]0; $priorElapsed = [uint64]0
    for ($i=0; $i -lt 3; $i++) {
        $row = $lines[3+$i].Split([char]9)
        if ($row.Count -ne 20 -or $row[0] -cne [string]($i+1) -or $row[18] -cne '' -or $row[19] -cne '') {
            throw 'Unexpected sample order or unexpected network sampling.'
        }
        foreach ($index in @(1,2,6,7,12,13,15)) {
            if ($row[$index] -cnotmatch '^[0-9]+$') { throw 'Mandatory telemetry counter unavailable.' }
        }
        $qpc = [uint64]$row[2]; $elapsed = [uint64]$row[1]
        if ($qpc -le $priorQpc -or ($i -gt 0 -and $elapsed -le $priorElapsed) -or
            [uint64]$row[6] -eq 0 -or [uint64]$row[7] -gt [uint64]$row[6] -or
            [uint64]$row[12] -eq 0 -or [uint64]$row[13] -eq 0 -or [uint64]$row[15] -eq 0) {
            throw 'Telemetry counters inconsistent.'
        }
        $priorQpc = $qpc; $priorElapsed = $elapsed
    }
    return [ordered]@{status='PASS';reason=$null;evidence=[ordered]@{
        report='telemetry-shared.tsv';samples=3;scope='system memory/clock and owned sampler process only; no interface or GPU data'
    }}
}

function Invoke-NexoraV7OwnedSeries {
    param([string]$Script, [string]$File, [string]$Source, [string]$HostSha, [string]$ResultDirectory)
    $output = Join-Path $ResultDirectory 'owned-runtime-short.jsonl'
    & $Script -File $File -ExpectedSha256 $HostSha -SourceCommit $Source -Output $output -SampleCount 4 -IntervalMilliseconds 2000
    $rows = @(Get-Content -LiteralPath $output -Encoding UTF8 | ForEach-Object { $_ | ConvertFrom-Json })
    if ($rows.Count -ne 6 -or $rows[0].event -cne 'metadata' -or $rows[0].protocol -cne 'NX12/1' -or
        $rows[0].declaredSourceCommit -cne $Source -or $rows[0].hostSha256 -cne $HostSha -or
        $rows[5].event -cne 'outcome' -or $rows[5].status -cne 'COMPLETED' -or $rows[5].completedSamples -ne 4 -or
        $rows[5].ownedChild -cne 'GRACEFUL' -or $rows[5].hostExitCode -ne 0) {
        throw 'Owned Runtime raw series identity/count/completion mismatch.'
    }
    for ($i=1; $i -le 4; $i++) {
        if ($rows[$i].event -cne 'sample' -or $rows[$i].sampleIndex -ne $i -or
            ($i -gt 1 -and [uint64]$rows[$i].hostSequence -le [uint64]$rows[$i-1].hostSequence)) {
            throw 'Owned Runtime series sample order mismatch.'
        }
    }
    if ($rows[0].target -ne 'windows') {
        return [ordered]@{status='NOT_RUN';reason='Transport check alone is not Windows resource evidence.';evidence='owned-runtime-short.jsonl'}
    }
    $memorySamples = @($rows[1..4] | Where-Object { $null -ne $_.hostWorkingSetBytes -and $null -ne $_.hostPrivateBytes })
    if ($memorySamples.Count -ne 4) {
        return [ordered]@{status='NOT_RUN';reason='Required owned Host memory fields unavailable.';evidence='owned-runtime-short.jsonl'}
    }
    return [ordered]@{status='PASS';reason=$null;evidence=[ordered]@{
        report='owned-runtime-short.jsonl';samples=4;scope='owned Runtime only; not WPF/Studio idle or a leak verdict'
    }}
}

function Invoke-NexoraV7GpuSmoke {
    param([string]$File, [string]$Source, [string]$ResultDirectory)
    $child = Invoke-NexoraQaChild -File $File -TimeoutMilliseconds 10000 -MaximumCharacters 16384
    $path = Join-Path $ResultDirectory 'gpu-snapshot.json'
    $bytes = [Text.Encoding]::UTF8.GetBytes([string]$child.stdout)
    $stream = [IO.File]::Open($path,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::Read)
    try { $stream.Write($bytes,0,$bytes.Length) } finally { $stream.Dispose() }
    if ($child.status -ne 'EXITED' -or $child.exitCode -ne 0) { throw "GPU probe failed: $($child.status) / $($child.exitCode)." }
    $json = [IO.File]::ReadAllText($path) | ConvertFrom-Json
    if ($json.schema -cne 'nexora.hardware-gpu.v13' -or $json.source -cne $Source -or
        $json.status -cnotin @('MEASURED','NOT_RUN') -or $json.scope -isnot [string] -or !$json.scope.Trim()) {
        throw 'GPU probe schema, scope or source mismatch.'
    }
    if ($json.status -ceq 'NOT_RUN') { return [ordered]@{status='NOT_RUN';reason=$json.reason;evidence='gpu-snapshot.json'} }
    if ($json.model -isnot [string] -or !$json.model.Trim() -or
        $null -eq $json.dedicated_video_bytes -or [string]$json.dedicated_video_bytes -cnotmatch '^[0-9]+$' -or
        ($null -ne $json.process_local_current_bytes -and [string]$json.process_local_current_bytes -cnotmatch '^[0-9]+$') -or
        ($null -ne $json.process_local_budget_bytes -and [string]$json.process_local_budget_bytes -cnotmatch '^[0-9]+$')) {
        throw 'GPU measurements did not match the typed contract.'
    }
    if ($null -eq $json.process_local_current_bytes -or $null -eq $json.process_local_budget_bytes) {
        return [ordered]@{status='NOT_RUN';reason='Adapter metadata available; per-process local memory counters unavailable.';evidence='gpu-snapshot.json'}
    }
    return [ordered]@{status='PASS';reason=$null;evidence=[ordered]@{report='gpu-snapshot.json';scope='DXGI adapter metadata and local memory of the probe only; not total or game VRAM'}}
}
