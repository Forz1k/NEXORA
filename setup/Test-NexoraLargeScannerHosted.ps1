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
