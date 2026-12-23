[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Output,
    [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{64}$')][string]$ManifestSha256,
    [ValidateRange(4,100)][int]$Pairs = 20,
    [ValidateRange(8,512)][int]$Operations = 128
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($env:OS -cne 'Windows_NT') { throw 'This suite is for Windows. No physical claim on a cloud runner.' }
if ($Pairs % 2 -ne 0) { throw 'Use an even pair count to balance trial order.' }

function Get-BenchmarkSha([string]$Path) {
    $hasher = [Security.Cryptography.SHA256]::Create()
    try {
        $stream = [IO.File]::OpenRead($Path)
        try { ([BitConverter]::ToString($hasher.ComputeHash($stream))).Replace('-', '').ToLowerInvariant() }
        finally { $stream.Dispose() }
    } finally { $hasher.Dispose() }
}

# Open only a previously validated portable package. Recheck the exact manifest
# and every used input; paths are fixed and cannot come from an argument.
$Root = $PSScriptRoot
$required = @('Measure-NexoraValidatorPhysical.ps1','Run-Video-QA.ps1','Invoke-NexoraQaChild.ps1','BUILD_SOURCE.txt','BUILD_TREE.txt',
    'dotnet.exe','Nexora.NativePilotBench.dll','Nexora.NativePilotBench.deps.json','Nexora.NativePilotBench.runtimeconfig.json',
    'Nexora.Core.dll','nexora-bench.exe','physical-mixed-384.tsv')
$manifest = Join-Path $Root 'SHA256SUMS.txt'
if ((Get-BenchmarkSha $manifest) -cne $ManifestSha256) { throw 'The benchmark package manifest does not match the delivered SHA-256.' }
$hashes = @{}
foreach ($line in [IO.File]::ReadAllLines($manifest)) {
    if ($line -cnotmatch '^([a-f0-9]{64})  ([A-Za-z0-9._ -]+(?:/[A-Za-z0-9._ -]+)*)$') { throw 'Invalid manifest line.' }
    $name = $Matches[2]; $hash = $Matches[1]
    if ($name.Split('/') -contains '.' -or $name.Split('/') -contains '..' -or $hashes.ContainsKey($name)) { throw 'Invalid manifest path.' }
    $hashes[$name] = $hash
}
foreach ($name in $required) {
    $path = Join-Path $Root $name
    if (!$hashes.ContainsKey($name) -or ([IO.File]::GetAttributes($path) -band [IO.FileAttributes]::ReparsePoint) -or
        (Get-BenchmarkSha $path) -cne $hashes[$name]) { throw "Required benchmark input is absent, unverified or a link: $name" }
}
$source = [IO.File]::ReadAllText((Join-Path $Root 'BUILD_SOURCE.txt')).Trim()
$tree = [IO.File]::ReadAllText((Join-Path $Root 'BUILD_TREE.txt')).Trim()
if ($source -cnotmatch '^[a-f0-9]{40}$' -or $tree -cnotmatch '^[a-f0-9]{40}$') { throw 'An exact source/tree is required.' }
. (Join-Path $Root 'Invoke-NexoraQaChild.ps1')
function Assert-FullPackageIntegrity {
    $shellProcess = [Diagnostics.Process]::GetCurrentProcess()
    try { $shellExecutable = $shellProcess.MainModule.FileName }
    finally { $shellProcess.Dispose() }
    $probe = Invoke-NexoraQaChild -File $shellExecutable -Arguments @(
        '-NoLogo','-NoProfile','-NonInteractive','-File',(Join-Path $Root 'Run-Video-QA.ps1'),
        '-Scenario','integrity') -TimeoutMilliseconds 45000
    if ($probe.status -cne 'EXITED' -or $probe.exitCode -ne 0 -or
        $probe.stdout -notmatch 'files match manifest') {
        throw 'Full V6 archive validation failed: bundled runtime or supporting files are not verified.'
    }
}
Assert-FullPackageIntegrity

$mainInputs = @('Nexora.NativePilotBench.dll','nexora-bench.exe','physical-mixed-384.tsv')
$corpus = Join-Path $Root 'physical-mixed-384.tsv'
$out = [IO.File]::Open($Output,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::Read)
$started = [DateTimeOffset]::UtcNow
$result = 'FAILED'
$failure = $null
$rows = [Collections.Generic.List[object]]::new()
try {
    for ($i=0; $i -lt $Pairs; $i++) {
        $order = if ($i % 2 -eq 0) { @('csharp','rust') } else { @('rust','csharp') }
        foreach ($engine in $order) {
            $argsForLeg = @($corpus, [string]$Operations, '1')
            $leg = if ($engine -eq 'csharp') {
                Invoke-NexoraQaChild -File (Join-Path $Root 'dotnet.exe') -Arguments (@((Join-Path $Root 'Nexora.NativePilotBench.dll')) + $argsForLeg) -TimeoutMilliseconds 20000
            } else {
                Invoke-NexoraQaChild -File (Join-Path $Root 'nexora-bench.exe') -Arguments $argsForLeg -TimeoutMilliseconds 20000
            }
            if ($leg.status -cne 'EXITED' -or $leg.exitCode -ne 0) { throw "Pair $($i+1), ${engine}: $($leg.status) / $($leg.exitCode)" }
            $data = $leg.stdout | ConvertFrom-Json
            $sample = @($data.elapsed_ns)
            if ($data.schema -cne 'nexora.native-pilot.leg.v1' -or $data.engine -cne $engine -or $data.source -cne $source -or
                $data.cases -ne 384 -or $data.accepted -ne 192 -or $data.repeats -ne $Operations -or $sample.Count -ne 1 -or
                ($sample[0] -isnot [int] -and $sample[0] -isnot [long]) -or $sample[0] -le 0) { throw "Benchmark contract mismatch for $engine." }
            $rows.Add([ordered]@{
                pair = $i + 1; order = ($order -join '-'); engine = $engine; cases = $data.cases; accepted = $data.accepted
                childWallMs = $leg.elapsedMilliseconds; timedBatchNs = $sample[0]; nsPerCase = [double]$sample[0] / (384 * $Operations)
            })
        }
    }
    foreach ($name in $required) {
        if ((Get-BenchmarkSha (Join-Path $Root $name)) -cne $hashes[$name]) { throw 'A benchmark input changed during use.' }
    }
    if ((Get-BenchmarkSha $manifest) -cne $ManifestSha256) { throw 'Package manifest changed during measurement.' }
    Assert-FullPackageIntegrity
    $result = 'PASS'
}
catch { $failure = $_.Exception.Message }
finally {
    function Summarize([string]$Engine) {
        $items = @($rows | Where-Object { $_.engine -ceq $Engine } | ForEach-Object { $_.nsPerCase } | Sort-Object)
        $n = $items.Count
        if (!$n) { return $null }
        $middle = [int][Math]::Floor($n / 2)
        $median = if ($n % 2 -eq 0) { ($items[$middle - 1] + $items[$middle]) / 2 } else { $items[$middle] }
        [ordered]@{ independentProcesses = $n; medianNsPerCase = $median
            p95NearestRank = if ($n -ge 20) { $items[[int][Math]::Ceiling($n * 0.95) - 1] } else { $null }
            p99NearestRank = if ($n -ge 100) { $items[[int][Math]::Ceiling($n * 0.99) - 1] } else { $null }
        }
    }
    $data = [ordered]@{
        schema = 'nexora.validator.physical-ready.v12'; outcome = $result; failure = $failure
        source = $source; tree = $tree; manifestSHA256 = $ManifestSha256
        osVersion = [Environment]::OSVersion.Version.ToString(); x64Process = [Environment]::Is64BitProcess
        started = $started.ToString('O'); ended = [DateTimeOffset]::UtcNow.ToString('O')
        pairs = $Pairs; repetitions = $Operations; measured = 'same in-memory validators; one batch mean per fresh process; wall includes startup and warmup'
        excluded = @('scanner','runtime idle','CPU and GPU telemetry','whole app','FPS','native AOT')
        inputs = [ordered]@{ csharp=$hashes[$mainInputs[0]]; rust=$hashes[$mainInputs[1]]; corpus=$hashes[$mainInputs[2]] }
        summary = [ordered]@{ csharp = Summarize 'csharp'; rust = Summarize 'rust' }
        trials = @($rows.ToArray())
    }
    try {
        $bytes = [Text.Encoding]::UTF8.GetBytes(($data | ConvertTo-Json -Depth 8))
        $out.Write($bytes,0,$bytes.Length)
    } finally { $out.Dispose() }
}
if ($result -cne 'PASS') { throw "Physical comparator did not pass: $failure" }
Write-Host "PASS : $Output"
