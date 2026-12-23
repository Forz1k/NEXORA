# Test only the bundled, synthetic Tauri research page. This is not a
# screenshot of Explorer and has no access to the user's other windows.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Executable,
      [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{64}$')][string]$ExpectedSha256,
      [Parameter(Mandatory)][string]$OutputPng)
$ErrorActionPreference='Stop'
if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) { throw 'Windows WebView2 is required' }
. (Join-Path $PSScriptRoot 'native-pilot-bench/Invoke-NexoraQaChild.ps1')
# The V17 package verifier checks the complete staged candidate first. This
# standalone leaf check is an additional origin guard, not a way to trust an
# arbitrary directory, an unverified dependency or a user-supplied checksum.
function Assert-PlainLocalPath([IO.FileSystemInfo]$item) {
    $root=[IO.Path]::GetPathRoot($item.FullName)
    if ($root -notmatch '^[A-Za-z]:\\$' -or ([IO.DriveInfo]::new($root)).DriveType -ne [IO.DriveType]::Fixed) { throw 'Expected a local fixed drive' }
    while ($null -ne $item) {
        if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'Refusing a redirected candidate or output path' }
        $item=if($item -is [IO.FileInfo]){$item.Directory}else{$item.Parent}
    }
}
$exe=Get-Item -LiteralPath $Executable -ErrorAction Stop
Assert-PlainLocalPath $exe
if ($exe.Name -cne 'nexora-tauri-v14-research.exe' -or ($exe.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'Wrong research candidate'
}
$outPath=[IO.Path]::GetFullPath($OutputPng)
if ([IO.Path]::GetExtension($outPath) -ine '.png' -or [IO.File]::Exists($outPath)) {throw 'Expected a new PNG output'}
Assert-PlainLocalPath (Get-Item -LiteralPath ([IO.Path]::GetDirectoryName($outPath)) -ErrorAction Stop)
$exeLock=[IO.File]::Open($exe.FullName,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
try {
    if ((Get-NexoraQaSha256 $exe.FullName) -cne $ExpectedSha256) {throw 'Research executable does not match the candidate manifest'}
    $p=Invoke-NexoraQaChild -File $exe.FullName -Arguments @('--qa-owned-preview') -TimeoutMilliseconds 18000 -MaximumCharacters 262144 -BinaryOutput -CaptureProcessIdentity
} finally {$exeLock.Dispose()}
if ($p.status -cne 'EXITED' -or $p.exitCode -ne 0) {throw "WebView2 owned preview: $($p.status), exit $($p.exitCode). $($p.stderr)"}
[byte[]]$bytes=$p.stdoutBytes
if ($bytes.Length -gt 262144 -or $bytes.Length -lt 33 -or [BitConverter]::ToString($bytes,0,8) -cne '89-50-4E-47-0D-0A-1A-0A' -or
    [Text.Encoding]::ASCII.GetString($bytes,12,4) -cne 'IHDR') {throw 'Missing PNG header'}
function Read-UInt32BE([byte[]]$b,[int]$i) {
    [uint64]$b[$i]*16777216+[uint64]$b[$i+1]*65536+[uint64]$b[$i+2]*256+[uint64]$b[$i+3]
}
$w=Read-UInt32BE $bytes 16; $h=Read-UInt32BE $bytes 20
if ($w -lt 320 -or $w -gt 4096 -or $h -lt 300 -or $h -gt 3072) {throw 'Unsupported capture dimensions'}
Add-Type -AssemblyName System.Drawing
$stream=[IO.MemoryStream]::new($bytes,$false)
try {
    $bmp=[Drawing.Bitmap]::new($stream)
    try {
        if ($bmp.Width -ne $w -or $bmp.Height -ne $h) {throw 'PNG dimensions differ after decode'}
        $nav=0; $canvas=0; $panels=0; $ink=0
        for ($y=2;$y -lt $bmp.Height;$y+=4) {for ($x=2;$x -lt $bmp.Width;$x+=4) {
            $c=$bmp.GetPixel($x,$y)
            if ($c.A -ne 255) {continue}
            if ([Math]::Abs([int]$c.R-21) -le 3 -and [Math]::Abs([int]$c.G-25) -le 3 -and [Math]::Abs([int]$c.B-40) -le 3) {$nav++}
            elseif ([Math]::Abs([int]$c.R-16) -le 3 -and [Math]::Abs([int]$c.G-18) -le 3 -and [Math]::Abs([int]$c.B-28) -le 3) {$canvas++}
            elseif ([Math]::Abs([int]$c.R-26) -le 3 -and [Math]::Abs([int]$c.G-32) -le 3 -and [Math]::Abs([int]$c.B-48) -le 3) {$panels++}
            elseif ($c.R -gt 145 -and $c.G -gt 145 -and $c.B -gt 175) {$ink++}
        }}
        if ($nav -lt 100 -or $canvas -lt 150 -or $panels -lt 80 -or $ink -lt 15) {
            throw 'WebView2 returned pixels without the expected visible fixture regions; no screenshot accepted'
        }
    } finally {$bmp.Dispose()}
} finally {$stream.Dispose()}
# Never overwrite an existing screenshot. Validation precedes file creation.
$f=[IO.File]::Open($outPath,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
try {$f.Write($bytes,0,$bytes.Length)} finally {$f.Dispose()}
[pscustomobject]@{
  schema='nexora.owned-webview-preview.v17'; status='OWNED_WEBVIEW_PIXELS'; pid=$p.processId;
  method='ICoreWebView2.CapturePreview'; sourceExeSha256=$ExpectedSha256; sha256=Get-NexoraQaSha256 $outPath;
  width=$w; height=$h; bytes=$bytes.Length; navigationSamples=$nav; canvasSamples=$canvas; panelSamples=$panels; inkSamples=$ink;
  physicalAcceptance=$false; monitorVisible=$null; scope='Synthetic local WebView2 viewport, not compositor or monitor evidence.'
}
