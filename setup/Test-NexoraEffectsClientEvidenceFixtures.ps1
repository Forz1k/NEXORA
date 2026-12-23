Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$reader = Join-Path $PSScriptRoot 'Read-NexoraEffectsClientEvidence.ps1'
$data = [ordered]@{
    result = 'measured-preview-process'; environment = 'windows-client-secondary-monitor'; windowsBuild = 19045
    scene = 'winter-night'; sampleWindowSeconds = 25; playbackMeterUsed = $false; logicalProcessors = 24
    samples = @(
        @{ mode = 'idle'; updateLimit = 0; seconds = 25; updates = 0; updatesPerSecond = 0; cpuStatus = 'cycles-without-reported-time'; processCpuPercentAllLogicalCores = $null },
        @{ mode = 'economy'; updateLimit = 15; seconds = 25; updates = 375; updatesPerSecond = 15; cpuStatus = 'process-time-and-cycle-progress'; processCpuTimeTicks = 12000000; processCpuPercentAllLogicalCores = 0.2 },
        @{ mode = 'balanced'; updateLimit = 20; seconds = 25; updates = 500; updatesPerSecond = 20; cpuStatus = 'process-time-and-cycle-progress'; processCpuTimeTicks = 24000000; processCpuPercentAllLogicalCores = 0.4 },
        @{ mode = 'smooth'; updateLimit = 30; seconds = 25; updates = 750; updatesPerSecond = 30; cpuStatus = 'process-time-and-cycle-progress'; processCpuTimeTicks = 36000000; processCpuPercentAllLogicalCores = 0.6 }
    )
}
$path = Join-Path ([IO.Path]::GetTempPath()) ('nexora-effect-evidence-' + [guid]::NewGuid().ToString('N') + '.json')
function Write-Fixture { $data | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $path -Encoding utf8 }
function Assert-Rejected {
    $failed = $false
    try { & $reader -LogPath $path | Out-Null }
    catch { $failed = $true }
    if (!$failed) { throw 'Invalid client benchmark was accepted.' }
}
try {
    Write-Fixture
    $checked = & $reader -LogPath $path
    if ($checked.phases.Count -ne 4 -or $null -ne $checked.phases[0].processCpuAcrossLogicalProcessors -or
        $checked.gpuMeasured -or $checked.displayFpsMeasured -or $checked.installerIdentityVerifiedByThisTool) {
        throw 'Validated CPU reading was incorrectly promoted to broader evidence.'
    }
    $data.environment = 'windows-server-ci'
    Write-Fixture
    Assert-Rejected
    $data.environment = 'windows-client-secondary-monitor'
    $data.samples[2].updatesPerSecond = 50
    Write-Fixture
    Assert-Rejected
    $data.samples[2].updatesPerSecond = 20
    $data.samples[0].processCpuPercentAllLogicalCores = 0
    Write-Fixture
    Assert-Rejected
    Write-Host 'Client benchmark evidence fixtures passed: client-only identity, rate, and unreported CPU validation.'
} finally {
    if (Test-Path -LiteralPath $path -PathType Leaf) { Remove-Item -LiteralPath $path }
}
