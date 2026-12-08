[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$FfmpegPath
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -eq 'Core' -and !$IsWindows) { throw 'Use this fixture generator on Windows.' }
$root = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $root) { throw 'Use a new fixture directory. Nothing will be overwritten.' }
if ($FfmpegPath) {
    $ffmpeg = (Resolve-Path -LiteralPath $FfmpegPath).ProviderPath
    if (!(Test-Path -LiteralPath $ffmpeg -PathType Leaf) -or [IO.Path]::GetExtension($ffmpeg) -ne '.exe') {
        throw 'Pass the local path of a verified ffmpeg.exe.'
    }
}
New-Item -ItemType Directory -Path $root | Out-Null
Add-Type -AssemblyName System.Drawing

function New-FixturePng([string]$Name,[int]$Width,[int]$Height) {
    $bitmap = [Drawing.Bitmap]::new($Width,$Height)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    try {
        $graphics.Clear([Drawing.Color]::FromArgb(20,35,90))
        $graphics.FillRectangle([Drawing.Brushes]::Gold,0,0,[int]($Width/3),$Height)
        $graphics.FillRectangle([Drawing.Brushes]::MediumTurquoise,[int]($Width/3),[int]($Height/2),[int]($Width/4),[int]($Height/4))
        $graphics.FillEllipse([Drawing.Brushes]::White,[int]($Width/2),[int]($Height/6),[int]($Width/4),[int]($Height/3))
        $bitmap.Save((Join-Path $root $Name),[Drawing.Imaging.ImageFormat]::Png)
    } finally {
        $graphics.Dispose()
        $bitmap.Dispose()
    }
}
New-FixturePng 'landscape.png' 320 180
New-FixturePng 'portrait.png' 120 214
[byte[]]$gif = @(
    71,73,70,56,57,97,1,0,1,0,128,0,0,0,0,0,255,255,255,
    33,249,4,0,0,0,0,0,44,0,0,0,0,1,0,1,0,0,2,2,68,1,0,
    33,249,4,0,5,0,0,0,44,0,0,0,0,1,0,1,0,0,2,2,76,1,0,59)
[IO.File]::WriteAllBytes((Join-Path $root 'two-frames.gif'),$gif)
[IO.File]::WriteAllBytes((Join-Path $root 'invalid.png'),[Text.Encoding]::ASCII.GetBytes('not a PNG'))
if ($FfmpegPath) {
    $video = Join-Path $root 'silent-avc-25fps.mp4'
    & $ffmpeg -hide_banner -loglevel error -n -f lavfi -i 'testsrc2=size=320x180:rate=25' -t 2 -map_metadata -1 -an -c:v libx264 -pix_fmt yuv420p -g 25 -movflags '+faststart' $video
    if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $video -PathType Leaf)) { throw 'The verified local ffmpeg could not generate the H.264 fixture.' }
}

$hashes = @(Get-ChildItem -LiteralPath $root -File | Sort-Object Name | ForEach-Object {
    [ordered]@{name=$_.Name;bytes=$_.Length;sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()}
})
[ordered]@{generated=$true;source='NEXORA synthetic QA';mp4Generated=[bool]$FfmpegPath;files=$hashes} |
    ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $root 'manifest.json') -Encoding UTF8
