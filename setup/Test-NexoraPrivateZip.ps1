[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ArchivePath,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{64}$')][string]$ExpectedArchiveSha256,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{64}$')][string]$ExpectedInstallerSha256,
    [Parameter(Mandatory)][ValidatePattern('^\d{1,5}\.\d{1,5}\.\d{1,5}$')][string]$ExpectedVersion
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$file = Get-Item -LiteralPath $ArchivePath
if ($file -isnot [IO.FileInfo] -or $file.FullName.StartsWith('\\') -or
    ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'Expected a local regular ZIP.'
}
for ($part = $file.Directory; $null -ne $part; $part = $part.Parent) {
    if ($part.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked archive paths are not supported.' }
}
$name = "NEXORA-$ExpectedVersion-win-x64-setup.exe"
# Inspect the same opened bytes that were hashed, without extracting anything.
$inputStream = [IO.File]::Open($file.FullName, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
try {
    if ($inputStream.Length -lt 22 -or $inputStream.Length -gt 260MB) { throw 'Unexpected ZIP length.' }
    $zipHash = (Get-FileHash -InputStream $inputStream -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($zipHash -cne $ExpectedArchiveSha256.ToLowerInvariant()) { throw 'Archive SHA-256 mismatch.' }
    $inputStream.Position = 0
    $archive = [IO.Compression.ZipArchive]::new($inputStream, [IO.Compression.ZipArchiveMode]::Read, $true)
    try {
        $allowed = [Collections.Generic.Dictionary[string,long]]::new([StringComparer]::Ordinal)
        $allowed.Add($name, 256MB)
        $allowed.Add('build-info.json', 4096)
        $allowed.Add('SHA256SUMS.txt', 4096)
        $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        if ($archive.Entries.Count -ne $allowed.Count) { throw 'Unexpected archive entry count.' }
        foreach ($entry in $archive.Entries) {
            $entryName = $entry.FullName
            if (!$allowed.ContainsKey($entryName) -or !$seen.Add($entryName) -or
                $entry.Length -lt 1 -or $entry.Length -gt $allowed[$entryName] -or
                ($entry.ExternalAttributes -band 0x10) -or
                ((($entry.ExternalAttributes -shr 16) -band 0xF000) -notin @(0,0x8000))) {
                throw 'Unexpected archive entry.'
            }
        }
        $installerStream = $archive.GetEntry($name).Open()
        try {
            $hash = [Security.Cryptography.IncrementalHash]::CreateHash([Security.Cryptography.HashAlgorithmName]::SHA256)
            try {
                $block = [byte[]]::new(65536)
                $size = [long]0
                $limit = $archive.GetEntry($name).Length
                while (($length = $installerStream.Read($block, 0, $block.Length)) -gt 0) {
                    $size += $length
                    if ($size -gt $limit) { throw 'Installer expanded beyond its declared length.' }
                    $hash.AppendData($block, 0, $length)
                }
                if ($size -ne $limit) { throw 'Unexpected installer length.' }
                $installerHash = [Convert]::ToHexString($hash.GetHashAndReset()).ToLowerInvariant()
                if ($installerHash -cne $ExpectedInstallerSha256.ToLowerInvariant()) { throw 'Installer SHA-256 mismatch.' }
            } finally { $hash.Dispose() }
        } finally { $installerStream.Dispose() }
    } finally { $archive.Dispose() }
} finally { $inputStream.Dispose() }

[pscustomobject][ordered]@{
    result = 'private-zip-digests-verified'
    archiveSha256 = $zipHash
    installerSha256 = $installerHash
    productVersion = $ExpectedVersion
    extracted = $false
    sourceCommitVerified = $false
    signatureVerified = $false
    antivirusScanPerformed = $false
}
