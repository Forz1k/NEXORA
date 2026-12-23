[CmdletBinding()]
param([Parameter(Mandatory)][string]$LogPath)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$local = Get-Item -LiteralPath $LogPath
if ($local -isnot [IO.FileInfo] -or $local.FullName.StartsWith('\\') -or
    ($local.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $local.Length -lt 2 -or $local.Length -gt 16384) {
    throw 'Expected a local bounded benchmark JSON file.'
}
for ($part = $local.Directory; $null -ne $part; $part = $part.Parent) {
    if ($part.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked benchmark paths are not supported.' }
}
$utf8 = [Text.UTF8Encoding]::new($false, $true)
$options = [Text.Json.JsonDocumentOptions]::new()
$options.MaxDepth = 5
$json = [Text.Json.JsonDocument]::Parse([IO.File]::ReadAllText($local.FullName, $utf8), $options)
function Assert-Unique([Text.Json.JsonElement]$element) {
    if ($element.ValueKind -eq [Text.Json.JsonValueKind]::Object) {
        $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        foreach ($field in $element.EnumerateObject()) {
            if (!$names.Add($field.Name)) { throw 'Duplicate benchmark field.' }
            Assert-Unique $field.Value
        }
    } elseif ($element.ValueKind -eq [Text.Json.JsonValueKind]::Array) {
        foreach ($value in $element.EnumerateArray()) { Assert-Unique $value }
    }
}

try {
    $root = $json.RootElement
    Assert-Unique $root
    if ($root.GetProperty('result').GetString() -cne 'measured-preview-process' -or
        $root.GetProperty('environment').GetString() -cne 'windows-client-secondary-monitor' -or
        $root.GetProperty('windowsBuild').GetInt32() -ne 19045 -or
        $root.GetProperty('scene').GetString() -cne 'winter-night' -or
        $root.GetProperty('sampleWindowSeconds').GetInt32() -ne 25 -or
        $root.GetProperty('playbackMeterUsed').GetBoolean()) {
        throw 'Evidence is not the extended Windows 10 secondary-screen preview.'
    }
    $logical = $root.GetProperty('logicalProcessors').GetInt32()
    if ($logical -lt 1 -or $logical -gt 256) { throw 'Unexpected logical processor count.' }
    $samples = $root.GetProperty('samples')
    if ($samples.GetArrayLength() -ne 4) { throw 'Expected four benchmark phases.' }

    $expectedModes = @('idle','economy','balanced','smooth')
    $expectedLimits = @(0,15,20,30)
    $summary = @()
    for ($i = 0; $i -lt 4; $i++) {
        $entry = $samples[$i]
        $mode = $entry.GetProperty('mode').GetString()
        $limit = $entry.GetProperty('updateLimit').GetInt32()
        $seconds = $entry.GetProperty('seconds').GetDouble()
        $updates = $entry.GetProperty('updates').GetInt32()
        $reportedRate = $entry.GetProperty('updatesPerSecond').GetDouble()
        if ($mode -cne $expectedModes[$i] -or $limit -ne $expectedLimits[$i] -or
            ![double]::IsFinite($seconds) -or $seconds -lt 24.9 -or $seconds -gt 40 -or
            ![double]::IsFinite($reportedRate) -or
            ($i -eq 0 -and $updates -ne 0) -or ($i -gt 0 -and ($updates -le 0 -or $updates -gt [math]::Ceiling($seconds * $limit) + 2)) -or
            [math]::Abs($reportedRate - ($updates / $seconds)) -gt 0.03) {
            throw 'Unexpected phase, duration, motion guard or rate.'
        }
        $cpuStatus = $entry.GetProperty('cpuStatus').GetString()
        $cpuElement = $entry.GetProperty('processCpuPercentAllLogicalCores')
        $cpuPct = $null
        if ($cpuStatus -cin @('process-time-and-cycle-progress', 'process-time-only')) {
            if ($cpuElement.ValueKind -ne [Text.Json.JsonValueKind]::Number) { throw 'Missing process CPU reading.' }
            $cpuPct = $cpuElement.GetDouble()
            $ticks = $entry.GetProperty('processCpuTimeTicks').GetInt64()
            if ($ticks -le 0 -or ![double]::IsFinite($cpuPct) -or $cpuPct -le 0 -or $cpuPct -gt 102 -or
                [math]::Abs($cpuPct - ($ticks / 10000000 / $seconds * 100 / $logical)) -gt 0.03) {
                throw 'Reported process CPU disagrees with observed time.'
            }
        } elseif ($cpuElement.ValueKind -ne [Text.Json.JsonValueKind]::Null) {
            throw 'Unreportable process CPU was incorrectly presented as a number.'
        }
        $summary += [pscustomobject][ordered]@{ mode = $mode; wallSeconds = $seconds;
            sceneUpdatesPerSecond = $reportedRate; processCpuAcrossLogicalProcessors = $cpuPct; cpuStatus = $cpuStatus }
    }

    [pscustomobject][ordered]@{
        result = 'client-preview-log-validation'
        windowsBuild = 19045
        phases = $summary
        gpuMeasured = $false
        displayFpsMeasured = $false
        gameOrDesktopLayerVerified = $false
        installerIdentityVerifiedByThisTool = $false
    }
} finally { $json.Dispose() }
