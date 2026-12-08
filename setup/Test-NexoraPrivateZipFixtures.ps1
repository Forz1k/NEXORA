Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Join-Path ([IO.Path]::GetTempPath()) ('nexora-zip-fixtures-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($root)
$archivePath = Join-Path $root 'fixture.zip'
$checker = Join-Path $PSScriptRoot 'Test-NexoraPrivateZip.ps1'
$name = 'NEXORA-1.0.0-win-x64-setup.exe'
$installer = [Text.Encoding]::ASCII.GetBytes('Synthetic non-executable installer bytes.')
$installerHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($installer)).ToLowerInvariant()
function Write-Fixture([string[]]$Names) {
    $stream = [IO.File]::Open($archivePath, [IO.FileMode]::Create)
    try {
        $archive = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create, $true)
        try {
            foreach ($leaf in $Names) {
                $entry = $archive.CreateEntry($leaf)
                $entryStream = $entry.Open()
                try { $entryStream.Write($installer, 0, $installer.Length) } finally { $entryStream.Dispose() }
            }
        } finally { $archive.Dispose() }
    } finally { $stream.Dispose() }
    return (Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash
}
function Assert-Rejected([scriptblock]$Action, [string]$Message) {
    try { & $Action | Out-Null } catch { if ($_.Exception.Message -like ($Message + '*')) { return }; throw }
    throw 'Expected ZIP fixture to be rejected.'
}
try {
    $sha = Write-Fixture @('SHA256SUMS.txt', $name, 'build-info.json')
    $result = & $checker -ArchivePath $archivePath -ExpectedArchiveSha256 $sha -ExpectedInstallerSha256 $installerHash -ExpectedVersion '1.0.0'
    if ($result.result -cne 'private-zip-digests-verified' -or $result.installerSha256 -cne $installerHash -or
        $result.extracted -or $result.sourceCommitVerified -or $result.signatureVerified -or $result.antivirusScanPerformed -or
        @(Get-ChildItem -LiteralPath $root -Force).Count -ne 1) { throw 'Unexpected ZIP verification result.' }
    $badHash = '0' * 64
    Assert-Rejected { & $checker $archivePath $badHash $installerHash '1.0.0' } 'Archive SHA-256 mismatch'
    Assert-Rejected { & $checker $archivePath $sha $badHash '1.0.0' } 'Installer SHA-256 mismatch'
    $extra = Write-Fixture @('SHA256SUMS.txt', $name, 'extra.txt')
    Assert-Rejected { & $checker $archivePath $extra $installerHash '1.0.0' } 'Unexpected archive entry'
    $duplicate = Write-Fixture @($name, $name, 'SHA256SUMS.txt')
    Assert-Rejected { & $checker $archivePath $duplicate $installerHash '1.0.0' } 'Unexpected archive entry'
    Write-Output 'Private ZIP fixtures passed.'
} finally {
    [IO.File]::Delete($archivePath)
    [IO.Directory]::Delete($root)
}
