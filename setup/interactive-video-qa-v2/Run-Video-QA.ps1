[CmdletBinding()]
param(
    [switch]$Preflight,
    [ValidateSet('single','secondary')][string]$Display = 'single',
    [ValidateRange(1,5)][int]$Repeats = 5
)
$ErrorActionPreference = 'Stop'
try {
    if ($env:OS -cne 'Windows_NT') { throw 'Windows x64 is required.' }
    $p = $PSScriptRoot
    $manifest = Join-Path $p 'SHA256SUMS.txt'
    foreach ($item in @($p,$manifest)) {
        if ((Get-Item -LiteralPath $item -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw 'Package root and manifest must not be links.'
        }
    }
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($line in Get-Content -LiteralPath $manifest -Encoding UTF8) {
        if ($line -notmatch '^([a-fA-F0-9]{64})  ([A-Za-z0-9._ -]+(?:/[A-Za-z0-9._ -]+)*)$') { throw 'Invalid manifest line.' }
        $hash = $Matches[1]; $rel = $Matches[2]; $target = $p
        if (!$seen.Add($rel)) { throw 'Duplicate manifest entry.' }
        foreach ($part in $rel.Split('/')) {
            if ($part -in @('.','..') -or $part.EndsWith('.') -or $part.EndsWith(' ')) { throw 'Unsafe manifest path.' }
            $target = Join-Path $target $part
            if ((Get-Item -LiteralPath $target -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw 'Links in a package are not allowed.'
            }
        }
        if ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne $hash) { throw "Hash mismatch: $rel" }
    }
    $required = @('dotnet.exe','Nexora.VideoQa.V2.dll','Nexora.VideoQa.V2.deps.json','Nexora.VideoQa.V2.runtimeconfig.json',
        'Nexora.dll','Nexora.Core.dll','1920x1080-30.mp4','1920x1080-60.mp4','2560x1440-30.mp4','2560x1440-60.mp4')
    foreach ($urgent in $required) {
        if (!$seen.Contains($urgent)) { throw "Missing package file: $urgent" }
    }
    foreach ($sub in @('host/fxr/','shared/Microsoft.NETCore.App/','shared/Microsoft.WindowsDesktop.App/')) {
        if (!@($seen | Where-Object { $_.StartsWith($sub,[StringComparison]::OrdinalIgnoreCase) }).Count) {
            throw "Bundled runtime incomplete: $sub"
        }
    }
    foreach ($file in Get-ChildItem -LiteralPath $p -File -Recurse -Force) {
        $rel = $file.FullName.Substring($p.TrimEnd([char]92).Length + 1).Replace([char]92,[char]47)
        if ($rel -ne 'SHA256SUMS.txt' -and !$seen.Contains($rel)) { throw "Unlisted file: $rel" }
    }
    Write-Host "$($seen.Count) files match manifest. No files are installed."
    $action = if ($Preflight) {'preflight'} else {'run'}
    $dotnet = Join-Path $p 'dotnet.exe'
    $runner = Join-Path $p 'Nexora.VideoQa.V2.dll'
    & $dotnet $runner $action ($Display.ToLowerInvariant()) "$Repeats"
    exit $LASTEXITCODE
}
catch {
    Write-Error -ErrorAction Continue $_
    exit 2
}
