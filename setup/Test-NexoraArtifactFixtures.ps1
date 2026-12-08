Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Join-Path ([IO.Path]::GetTempPath()) ('nexora-evidence-fixture-' + [guid]::NewGuid().ToString('N'))
$commit = '0123456789abcdef0123456789abcdef01234567'
$version = '0.9.0'
$name = "NEXORA-$version-win-x64-setup.exe"
$installer = Join-Path $root $name
$info = Join-Path $root 'build-info.json'
$sums = Join-Path $root 'SHA256SUMS.txt'
$script = Join-Path $PSScriptRoot 'Test-NexoraArtifact.ps1'
function Assert-Rejected([scriptblock]$run) {
    $rejected = $false
    try { & $run | Out-Null }
    catch { $rejected = $true }
    if (!$rejected) { throw 'Unexpected evidence was accepted.' }
}
New-Item -ItemType Directory -Path $root | Out-Null
try {
    [IO.File]::WriteAllText($installer, 'Hash-only fixture; not a Windows program.')
    $hash = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash.ToLowerInvariant()
    $good = [ordered]@{ sourceCommit = $commit; productVersion = $version; sdk = '10.0.404';
        target = 'win-x64'; automation = 'fixture'; installerSha256 = $hash; signed = $false } | ConvertTo-Json -Compress
    [IO.File]::WriteAllText($info, $good)
    [IO.File]::WriteAllText($sums, "$hash  $name")
    $result = & $script -PackageDirectory $root -ExpectedCommit $commit -ExpectedVersion $version
    if ($result.result -ne 'private-artifact-evidence-verified' -or $result.publicReleaseReady) {
        throw 'Valid private evidence did not pass or was declared public.'
    }
    Assert-Rejected { & $script -PackageDirectory $root -ExpectedCommit ('0' * 40) -ExpectedVersion $version }
    [IO.File]::WriteAllText($sums, "$hash  $name" + [Environment]::NewLine + "extra")
    Assert-Rejected { & $script -PackageDirectory $root -ExpectedCommit $commit -ExpectedVersion $version }
    [IO.File]::WriteAllText($sums, "$hash  $name")
    [IO.File]::WriteAllText($info, '{"sourceCommit":"' + $commit + '",' + $good.Substring(1))
    Assert-Rejected { & $script -PackageDirectory $root -ExpectedCommit $commit -ExpectedVersion $version }
    [IO.File]::WriteAllText($info, $good)
    [IO.File]::AppendAllText($installer, ' different bytes')
    Assert-Rejected { & $script -PackageDirectory $root -ExpectedCommit $commit -ExpectedVersion $version }
    Write-Host 'Artifact evidence fixtures passed: identity, digest, manifest and duplicate rejection.'
} finally {
    foreach ($file in @($installer, $sums, $info)) {
        if (Test-Path -LiteralPath $file -PathType Leaf) { Remove-Item -LiteralPath $file }
    }
    if ((Test-Path -LiteralPath $root -PathType Container) -and @(Get-ChildItem -LiteralPath $root -Force).Count -eq 0) {
        Remove-Item -LiteralPath $root
    }
}
