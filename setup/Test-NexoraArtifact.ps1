[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PackageDirectory,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{40}$')][string]$ExpectedCommit,
    [Parameter(Mandatory)][ValidatePattern('^\d{1,5}\.\d{1,5}\.\d{1,5}$')][string]$ExpectedVersion,
    [switch]$CheckWindowsSignature
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$root = Get-Item -LiteralPath $PackageDirectory
if ($root -isnot [IO.DirectoryInfo] -or $root.FullName.StartsWith('\\')) { throw 'Evidence requires a local directory.' }
for ($part = $root; $null -ne $part; $part = $part.Parent) {
    if ($part.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked package paths are not supported.' }
}
function Read-OwnedLeaf([string]$name, [long]$maximum) {
    $file = Get-Item -LiteralPath (Join-Path $root.FullName $name)
    if ($file -isnot [IO.FileInfo] -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        $file.Length -lt 1 -or $file.Length -gt $maximum) { throw 'Package leaf is invalid.' }
    return $file
}

$utf8 = [Text.UTF8Encoding]::new($false, $true)
$meta = Read-OwnedLeaf 'build-info.json' 4096
$manifest = Read-OwnedLeaf 'SHA256SUMS.txt' 4096
$name = "NEXORA-$ExpectedVersion-win-x64-setup.exe"
$installer = Read-OwnedLeaf $name (256MB)

$parsed = [Text.Json.JsonDocument]::Parse([IO.File]::ReadAllText($meta.FullName, $utf8), [Text.Json.JsonDocumentOptions]::new())
try {
    if ($parsed.RootElement.ValueKind -ne [Text.Json.JsonValueKind]::Object) { throw 'Build metadata is not an object.' }
    $values = [Collections.Generic.Dictionary[string,Text.Json.JsonElement]]::new([StringComparer]::Ordinal)
    $keys = @('sourceCommit','productVersion','sdk','target','automation','installerSha256','signed')
    foreach ($field in $parsed.RootElement.EnumerateObject()) {
        if ($field.Name -cnotin $keys -or !$values.TryAdd($field.Name, $field.Value)) {
            throw 'Unexpected or duplicate build metadata field.'
        }
    }
    if ($values.Count -ne $keys.Count) { throw 'Build metadata is incomplete.' }
    if ($values['sourceCommit'].GetString() -cne $ExpectedCommit -or
        $values['productVersion'].GetString() -cne $ExpectedVersion -or
        $values['target'].GetString() -cne 'win-x64' -or
        $values['sdk'].GetString() -cnotmatch '^\d{1,5}\.\d{1,5}\.\d{1,5}$' -or
        [string]::IsNullOrWhiteSpace($values['automation'].GetString())) {
        throw 'Package identity disagrees with expected source, version or target.'
    }
    $expectedHash = $values['installerSha256'].GetString()
    if ($expectedHash -cnotmatch '^[0-9a-f]{64}$') { throw 'Invalid installer digest.' }
    $metadataSigned = $values['signed'].GetBoolean()
} finally { $parsed.Dispose() }

$line = [IO.File]::ReadAllText($manifest.FullName, $utf8).TrimEnd([char[]]@(13, 10))
if ($line -cne "$expectedHash  $name") { throw 'Checksum listing differs from build metadata or contains other entries.' }
$hash = (Get-FileHash -LiteralPath $installer.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
if ($hash -cne $expectedHash) { throw 'Installer digest mismatch.' }

$signature = 'Unchecked'
if ($CheckWindowsSignature) {
    $signature = [string](Get-AuthenticodeSignature -LiteralPath $installer.FullName).Status
    if (($metadataSigned -and $signature -ne 'Valid') -or (!$metadataSigned -and $signature -ne 'NotSigned')) {
        throw 'Actual Windows signature status disagrees with build metadata.'
    }
}
[pscustomobject][ordered]@{
    result = 'private-artifact-evidence-verified'
    sourceCommit = $ExpectedCommit
    productVersion = $ExpectedVersion
    installerSha256 = $hash
    windowsSignature = $signature
    publicReleaseReady = $false
}
