param(
    [Parameter(Mandatory)][string]$DotNet,
    [Parameter(Mandatory)][string]$Managed,
    [Parameter(Mandatory)][string]$Rust,
    [Parameter(Mandatory)][string]$Corpus,
    [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{40}$')][string]$Commit,
    [Parameter(Mandatory)][string]$Output,
    [ValidatePattern('^[a-f0-9]{64}$')][string]$ManifestSha,
    [ValidateRange(1,16384)][int]$Operations = 512,
    [ValidateRange(1,16)][int]$Samples = 5,
    [ValidateRange(2,8)][int]$Pairs = 4
)

$ErrorActionPreference = 'Stop'
# Managed and native binaries must come from the same exact source build, as must the input corpus.
# The packaged launcher verifies all these file hashes before invoking this offline comparison.
$baseline = @{
    managed = (Get-FileHash -LiteralPath $Managed -Algorithm SHA256).Hash.ToLowerInvariant()
    rust = (Get-FileHash -LiteralPath $Rust -Algorithm SHA256).Hash.ToLowerInvariant()
    corpus = (Get-FileHash -LiteralPath $Corpus -Algorithm SHA256).Hash.ToLowerInvariant()
}
$records = @()
$common = $null
$started = [DateTimeOffset]::UtcNow
$outcome = 'FAIL'
try {
    for ($pair=0; $pair -lt $Pairs; $pair++) {
        $order = if ($pair % 2 -eq 0) {@('csharp','rust')} else {@('rust','csharp')}
        foreach ($engine in $order) {
            # Fresh process per leg; each child warms its parser before returning measured samples.
            if ($engine -eq 'csharp') { $raw = & $DotNet $Managed $Corpus $Operations $Samples }
            else { $raw = & $Rust $Corpus $Operations $Samples }
            if ($LASTEXITCODE -ne 0) { throw "Parity or execution failed for $engine (exit $LASTEXITCODE)." }
            $leg = ($raw -join [Environment]::NewLine) | ConvertFrom-Json
            if ($leg.schema -cne 'nexora.native-pilot.leg.v1' -or
                $leg.engine -cne $engine -or $leg.source -cne $Commit -or
                $leg.repeats -ne $Operations -or $leg.elapsed_ns.Count -ne $Samples -or
                $leg.cases -lt 4 -or $leg.cases -gt 512 -or $leg.accepted -lt 1 -or $leg.accepted -ge $leg.cases -or
                @($leg.elapsed_ns | Where-Object { !$_.GetType().IsPrimitive -or $_ -le 0 }).Count -ne 0) {
                throw "Source, parity or measurement contract mismatch for $engine."
            }
            $fingerprint = "$($leg.cases):$($leg.accepted)"
            if ($null -ne $common -and $fingerprint -ne $common) { throw 'Corpus acceptance differs between engines.' }
            $common = $fingerprint
            $rawNs = @($leg.elapsed_ns)
            $nsPerCase = @($rawNs | ForEach-Object { [double]$_ / ($Operations * $leg.cases) })
            $records += [ordered]@{
                pair = $pair + 1; order = ($order -join '-'); engine = $engine
                cases = $leg.cases; accepted = $leg.accepted; repetitions = $Operations
                elapsed_ns = $rawNs; ns_per_case = $nsPerCase
            }
        }
    }
    foreach ($entry in @(@('managed',$Managed),@('rust',$Rust),@('corpus',$Corpus))) {
        if ((Get-FileHash -LiteralPath $entry[1] -Algorithm SHA256).Hash.ToLowerInvariant() -cne $baseline[$entry[0]]) {
            throw 'A benchmark input changed during measurement.'
        }
    }
    $outcome = 'PASS'
}
finally {
    function Stat([string]$engine) {
        $sorted = @($records | Where-Object { $_.engine -ceq $engine } | ForEach-Object { $_.ns_per_case } | Sort-Object)
        if (!$sorted.Count) { return $null }
        return [ordered]@{
            samples = $sorted.Count
            p50_batch_mean_ns_per_case = $sorted[[int][Math]::Ceiling($sorted.Count * 0.50)-1]
            p95_batch_mean_ns_per_case = $sorted[[int][Math]::Ceiling($sorted.Count * 0.95)-1]
        }
    }
    $report = [ordered]@{
        schema = 'nexora.native-pilot.comparison.v1'; source_commit = $Commit; package_manifest_sha256 = $ManifestSha
        input_sha256 = $baseline; outcome = $outcome; started_at = $started.ToString('O'); ended_at = [DateTimeOffset]::UtcNow.ToString('O')
        architecture = [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString()
        os = [Runtime.InteropServices.RuntimeInformation]::OSDescription
        scope = 'CPU-bound actual C# and Rust diagnostic validators over the same preloaded synthetic bytes; time distributions of batch means, not request latency'
        exclusions = @('startup', 'filesystem I/O and decompression', 'managed/native DLL overhead', 'inventory collection', 'memory benchmarks', 'game FPS or loaded network measurements')
        summaries = [ordered]@{csharp = Stat 'csharp'; rust = Stat 'rust'}; measurements = $records
    }
    $json = [Text.Encoding]::UTF8.GetBytes(($report | ConvertTo-Json -Depth 8))
    # Refuse to overwrite any existing evidence.
    $outFile = [IO.File]::Open($Output, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    try { $outFile.Write($json,0,$json.Length) }
    finally { $outFile.Dispose() }
    Write-Host "$outcome : $Output"
}
