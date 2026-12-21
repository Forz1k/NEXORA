[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ExactBuild,
    [Parameter(Mandatory)][string]$Output,
    [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedHead
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
if (!$IsWindows -or $env:GITHUB_ACTIONS -cne 'true' -or
    $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:RUNNER_OS -cne 'Windows') {
    throw 'Only an isolated GitHub Windows runner can run this benchmark.'
}
$p = Get-Content -LiteralPath (Join-Path $ExactBuild 'BUILD_PROVENANCE.json') -Raw | ConvertFrom-Json
$tested = (& git rev-parse HEAD).Trim()
if ($LASTEXITCODE) { throw 'Cannot read the tested checkout.' }
$tree = (& git rev-parse 'HEAD^{tree}').Trim()
if ($LASTEXITCODE -or $p.schemaVersion -ne 1 -or $p.source.sourceCommit -cne $ExpectedHead -or
    $p.source.testedCommit -cne $tested -or $p.source.sourceTree -cne $tree -or
    $p.source.testedTree -cne $tree -or $p.source.environment -cne 'github-hosted-windows' -or
    $p.source.treesEquivalent -ne $true -or $p.source.sourceTreeVerifiedByCheckout -ne $true -or
    $p.physicalAcceptance -ne $false) { throw 'The downloaded artifact is not the exact verified hosted build.' }

$bin = Join-Path $ExactBuild 'native-pilot-binaries'
$index = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($line in $p.files) {
    if ($line.path -cnotmatch '^(?:[\w.-]+/)*[\w.-]+$' -or $line.path -match '(?:^|/)\.{1,2}(?:/|$)' -or
        $line.sha256 -cnotmatch '^[a-f0-9]{64}$' -or $line.bytes -lt 0 -or !$index.TryAdd($line.path,$line.sha256)) {
        throw 'Invalid build provenance path.'
    }
    $item = Get-Item -LiteralPath (Join-Path $bin $line.path)
    if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        $item.Length -ne $line.bytes -or (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash.ToLowerInvariant() -cne $line.sha256) {
        throw 'A hosted build file differs from its manifest.'
    }
}
foreach ($item in Get-ChildItem -LiteralPath $bin -Force -Recurse) {
    if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or (!$item.PSIsContainer -and
        !$index.ContainsKey([IO.Path]::GetRelativePath($bin,$item.FullName).Replace('\','/')))) {
        throw 'The hosted artifact contains an unexpected entry.'
    }
}
$studio='managed-wpf-probe/Nexora.exe'
if (!$index.ContainsKey($studio)) { throw 'The verified apphost is not present.' }

$receipt=[ordered]@{
    schema='nexora.scanner-hosted-large-receipt.v16'
    source=$ExpectedHead; testedCommit=$tested; tree=$tree; appHostSha256=$index[$studio]
    scope='synthetic owned NTFS fixture only; no physical acceptance'
    status='INCOMPLETE'
}
$receiptPath=Join-Path $Output 'native-scanner-large-receipt.json'
$receipt | ConvertTo-Json | Set-Content -LiteralPath $receiptPath -Encoding utf8
$env:NEXORA_V15_SCAN_BENCH='hosted'
$env:NEXORA_V16_LARGE_FIXTURE='hosted'
$stdout=Join-Path $Output 'native-scanner-large.stdout.txt'
$stderr=Join-Path $Output 'native-scanner-large.stderr.txt'
$child=Start-Process -FilePath (Join-Path $bin $studio) -ArgumentList '--qa-native-v10' -PassThru `
  -RedirectStandardOutput $stdout -RedirectStandardError $stderr
try {
    if (!$child.WaitForExit(1200000)) {
        $child.Kill()
        $null=$child.WaitForExit(2000)
        throw 'Extended scanner fixture exceeded its 20 minute deadline.'
    }
    if ($child.ExitCode -ne 0) { throw "Extended scanner fixture failed, exit $($child.ExitCode)." }
} finally { $child.Dispose() }
$prefix='NEXORA_V16_SCAN_BENCH '
$line=@(Get-Content -LiteralPath $stdout | Where-Object { $_.StartsWith($prefix,[StringComparison]::Ordinal) })
if ($line.Count -ne 1) { throw 'Unique completed scanner receipt missing.' }
$proof=$line[0].Substring($prefix.Length) | ConvertFrom-Json
if ($proof.schema -cne 'nexora.scanner-product-path.v16' -or $proof.outcome -cne 'PASS' -or
    $proof.physicalAcceptance -ne $false) { throw 'Extended scanner receipt has an invalid or incomplete result.' }
$proof | Add-Member -NotePropertyName source -NotePropertyValue $ExpectedHead -Force
$proof | Add-Member -NotePropertyName sourceTree -NotePropertyValue $tree -Force
$proof | ConvertTo-Json -Depth 14 | Set-Content -LiteralPath (Join-Path $Output 'native-scanner-large-hosted-v16.json') -Encoding utf8
. (Join-Path $PSScriptRoot 'native-pilot-bench/Test-NexoraLargeScannerEvidence.ps1')
$grade=Get-NexoraLargeScannerEvidence $proof
$receipt.status=$grade.status
$receipt.grade=$grade
$receipt | ConvertTo-Json | Set-Content -LiteralPath $receiptPath -Encoding utf8

# Separate-process resource evidence for the same verified candidate. V16 above
# remains invariant; the V17 repeat is not a physical or cold-cache benchmark.
$sampleOutput = Join-Path $Output 'native-scanner-isolated-v17.stdout.txt'
$sampleError = Join-Path $Output 'native-scanner-isolated-v17.stderr.txt'
$sample = Start-Process -FilePath (Join-Path $bin $studio) -WindowStyle Hidden -ArgumentList '--qa-isolated-plan-v17','520','--confirm-synthetic-fixture' -PassThru `
  -RedirectStandardOutput $sampleOutput -RedirectStandardError $sampleError
try {
    if (!$sample.WaitForExit(600000)) {
        $sample.Kill($true)
        if (!$sample.WaitForExit(2000)) { throw 'V17 benchmark process exit unconfirmed.' }
        throw 'V17 separate-process benchmark timed out.'
    }
    if ($sample.ExitCode -ne 0 -or (Get-Item -LiteralPath $sampleError).Length -ne 0) { throw "V17 separate-process benchmark failed, exit $($sample.ExitCode)." }
} finally { $sample.Dispose() }

$v17prefix = 'NEXORA_V17_ISOLATED_PLAN '
$v17lines = @(Get-Content -LiteralPath $sampleOutput)
$v17complete = @($v17lines | Where-Object { $_ -ceq 'NEXORA_V17_ISOLATED_COMPLETE' })
$v17pairs = @($v17lines | Where-Object { $_.StartsWith($v17prefix,[StringComparison]::Ordinal) } |
    ForEach-Object { $_.Substring($v17prefix.Length) | ConvertFrom-Json })
if ($v17complete.Count -ne 1 -or $v17pairs.Count -ne 6) { throw 'Incomplete V17 benchmark evidence.' }
for ($i=0; $i -lt 6; $i++) {
    $q = $v17pairs[$i]
    $order = if ($i % 2 -eq 0) {'csharp,rust'} else {'rust,csharp'}
    if ($q.schema -cne 'nexora.scanner-isolated-pair.v17' -or $q.pair -ne $i -or $q.count -ne 520 -or $q.order -cne $order -or
        $q.csharp.Metrics.Selected -ne 390 -or $q.rustFfi.Metrics.Selected -ne 390 -or
        $q.csharp.Metrics.Excluded -ne 130 -or $q.rustFfi.Metrics.Excluded -ne 130 -or
        $q.csharp.Metrics.ExactPlanDigest -cnotmatch '^[A-F0-9]{64}$' -or
        $q.csharp.Metrics.ExactPlanDigest -cne $q.rustFfi.Metrics.ExactPlanDigest -or
        $q.csharp.Metrics.ExactPlanDigest -cne $v17pairs[0].csharp.Metrics.ExactPlanDigest -or
        $q.csharp.Metrics.ElapsedNs -le 0 -or $q.rustFfi.Metrics.ElapsedNs -le 0 -or
        $q.csharp.Metrics.ProcessPeakWorkingSet -le 0 -or $q.rustFfi.Metrics.ProcessPeakWorkingSet -le 0) {
        throw 'Invalid V17 separate-process benchmark evidence.'
    }
}
[ordered]@{
  schema='nexora.scanner-isolated-hosted.v17'; status='PASS'; source=$ExpectedHead; tree=$tree
  scope='Windows GitHub-hosted, warmed NTFS, separate fresh managed and Rust-through-FFI workers'
  physicalAcceptance=$false; pairs=$v17pairs
} | ConvertTo-Json -Depth 14 | Set-Content -LiteralPath (Join-Path $Output 'native-scanner-isolated-hosted-v17.json') -Encoding utf8

# V18 compares complete plan bytes across fresh managed, fresh FFI,
# fresh standalone Rust and a reused Host on the same owned fixture.
$worker = 'nexora-bench.exe'
$hostImage = 'nexora-host.exe'
if (!$index.ContainsKey($worker) -or !$index.ContainsKey($hostImage)) {
    throw 'The verified native worker or Host is missing.'
}
& python -B (Join-Path $PSScriptRoot 'native-pilot-bench/v18/plan-lanes.py') `
    --studio (Join-Path $bin $studio) --rust (Join-Path $bin $worker) `
    --host (Join-Path $bin $hostImage) --source $ExpectedHead --tree $tree `
    --output (Join-Path $Output 'native-scanner-four-lanes-v18.json')
if ($LASTEXITCODE -ne 0) { throw 'The V18 four-lane fixture failed.' }
