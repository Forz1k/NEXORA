[CmdletBinding()]
param(
    [switch]$Preflight,
    [ValidateSet('menu','video','network','presentmon','fixtures','care','gaming','recovery','wallpaper','widgets','performance','native-pilot','native-scanner','native-host','ipc-negative','native-runtime','native-telemetry','native-runtime-series','native-gpu','native-named-ipc','native-wpf-lifecycle','native-runtime-v14-smoke','native-runtime-soak','all-safe','integrity')][string]$Scenario = 'menu',
    [ValidateSet('single','secondary')][string]$Display = 'single',
    [ValidateRange(1,6)][int]$Repeats = 5,
    [switch]$ConfirmRuntimeSoak
)
$ErrorActionPreference = 'Stop'
# Bootstrap code must verify every shipped helper before it can load any of them.
# Keep this small function available even on Windows PowerShell with a missing hash cmdlet.
function Get-NexoraQaSha256 {
    param([Parameter(Mandatory)][string]$LiteralPath)
    $stream = [IO.File]::OpenRead($LiteralPath)
    try {
        $sha = [Security.Cryptography.SHA256]::Create()
        try {
            return [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '').ToLowerInvariant()
        } finally { $sha.Dispose() }
    } finally { $stream.Dispose() }
}
try {
    if ($env:OS -cne 'Windows_NT' -and ($Scenario -ne 'integrity' -or $Preflight)) { throw 'Windows x64 is required.' }
    if ($ConfirmRuntimeSoak -and ($Scenario -ne 'native-runtime-soak' -or $Preflight)) { throw 'Long-run confirmation applies only to native-runtime-soak.' }
    if ($Scenario -eq 'integrity' -and $Preflight) { throw 'Choose either integrity or preflight, not both.' }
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
        if ((Get-NexoraQaSha256 -LiteralPath $target) -cne $hash.ToLowerInvariant()) { throw "Hash mismatch: $rel" }
    }
    $required = @('BUILD_SOURCE.txt','dotnet.exe','Nexora.VideoQa.V3.dll','Nexora.VideoQa.V3.deps.json','Nexora.VideoQa.V3.runtimeconfig.json',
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
    if ($Scenario -eq 'integrity') { exit 0 }
    $action = if ($Preflight) {'preflight'} else {'run'}
    $dotnet = Join-Path $p 'dotnet.exe'
    $runner = Join-Path $p 'Nexora.VideoQa.V3.dll'
    $nativeFiles = @('Run-Native-Pilot.ps1','Nexora.NativePilotBench.dll','Nexora.NativePilotBench.deps.json',
        'Nexora.NativePilotBench.runtimeconfig.json','nexora-bench.exe','diagnostic-parity.tsv','Invoke-NexoraQaChild.ps1')
    $nativeReady = @($nativeFiles | Where-Object { !$seen.Contains($_) }).Count -eq 0
    $v5Ready = $seen.Contains('Run-NexoraQaSuite.ps1') -and $seen.Contains('Test-NexoraQaHost.ps1') -and
        $seen.Contains('Invoke-NexoraQaChild.ps1') -and $seen.Contains('BUILD_TREE.txt')
    $runtimeReady = $seen.Contains('RUNNER_EDITION.txt') -and $seen.Contains('Test-NexoraRuntimeV12.ps1') -and
        $seen.Contains('nexora-host.exe') -and $seen.Contains('NATIVE_SMOKE_PROOF.json')
    $v7Ready = $seen.Contains('Test-NexoraV7Fixtures.ps1') -and $seen.Contains('RUNNER_EDITION.txt') -and
        (Get-Content -LiteralPath (Join-Path $p 'RUNNER_EDITION.txt') -Raw).Trim() -cin @('7','8')
    if ($Scenario -eq 'menu' -and !$Preflight) {
        Write-Host "1. Video matrix  2. Passive Network QA  3. PresentMon synthetic capture (standard user)  4. All six isolated product fixtures"
        if ($nativeReady) { Write-Host "5. Offline C#/Rust native pilot QA (no elevation)" }
        if ($v5Ready) { Write-Host '6. Consecutive safe QA (no elevation or personal data)  7. Native Scanner QA  8. Host QA  9. IPC negative QA' }
        if ($v5Ready -and $runtimeReady) { Write-Host '10. Owned Native Runtime QA (temporary child only)' }
        if ($v7Ready) { Write-Host '11. Telemetry smoke  12. Short owned Host series  13. GPU adapter/probe memory  14. Named IPC/reconnect fixture (where verified)' }
        if ($v7Ready -and $seen.Contains('Test-NexoraNamedRuntimeLifecycle.ps1')) { Write-Host '15. Two distinct WPF processes / same Host lifecycle' }
        if ($v7Ready -and $seen.Contains('Test-NexoraRuntimeV14Soak.ps1')) { Write-Host '16. Short V14 owned headless contract (hour-long run is explicit CLI only)' }
        $Scenario = switch (Read-Host "Select a listed action, or Enter to cancel") {
            '1' {'video'} '2' {'network'} '3' {'presentmon'} '4' {'fixtures'}
            '5' { if ($nativeReady) { 'native-pilot' } else { exit 2 } }
            '6' { 'all-safe' } '7' { 'native-scanner' } '8' { 'native-host' } '9' { 'ipc-negative' }
            '10' { if ($v5Ready -and $runtimeReady) { 'native-runtime' } else { exit 2 } }
            '11' { if ($v7Ready) { 'native-telemetry' } else { exit 2 } }
            '12' { if ($v7Ready) { 'native-runtime-series' } else { exit 2 } }
            '13' { if ($v7Ready) { 'native-gpu' } else { exit 2 } }
            '14' { if ($v7Ready) { 'native-named-ipc' } else { exit 2 } }
            '15' { if ($v7Ready -and $seen.Contains('Test-NexoraNamedRuntimeLifecycle.ps1')) { 'native-wpf-lifecycle' } else { exit 2 } }
            '16' { if ($v7Ready -and $seen.Contains('Test-NexoraRuntimeV14Soak.ps1')) { 'native-runtime-v14-smoke' } else { exit 2 } }
            default {exit 2}
        }
    }
    if ($Scenario -in @('video','presentmon') -and !$PSBoundParameters.ContainsKey('Display') -and !$Preflight) {
        if ((Read-Host 'Use secondary monitor? Type 2 for dual displays or Enter for single') -eq '2') { $Display='secondary' }
    }
    if ($Preflight -or $Scenario -eq 'video') { & $dotnet $runner $action ($Display.ToLowerInvariant()) "$Repeats" }
    elseif ($Scenario -in @('fixtures','care','gaming','recovery','wallpaper','widgets','performance')) { & $dotnet $runner $Scenario }
    elseif ($Scenario -eq 'network') { & $dotnet $runner network }
    elseif ($Scenario -eq 'native-pilot') {
        if (!$nativeReady) { Write-Host 'NOT_RUN: V4 native-pilot dependencies are not in this verified package.'; exit 2 }
        $parent = Split-Path -LiteralPath $p
        $result = Join-Path $parent ('NEXORA-Pilot-QA-' + [Guid]::NewGuid().ToString('N') + '.json')
        & (Join-Path $p 'Run-Native-Pilot.ps1') -DotNet $dotnet -Managed (Join-Path $p 'Nexora.NativePilotBench.dll') `
            -Rust (Join-Path $p 'nexora-bench.exe') -Corpus (Join-Path $p 'diagnostic-parity.tsv') `
            -Commit ((Get-Content -LiteralPath (Join-Path $p 'BUILD_SOURCE.txt') -Raw).Trim()) `
            -ManifestSha (Get-NexoraQaSha256 -LiteralPath $manifest) -Output $result
        exit 0
    }
    elseif ($Scenario -in @('native-scanner','native-host','ipc-negative','native-runtime','native-telemetry','native-runtime-series','native-gpu','native-named-ipc','native-wpf-lifecycle','native-runtime-v14-smoke','native-runtime-soak','all-safe')) {
        if (!$v5Ready) { Write-Host 'NOT_RUN: V5 dependencies are not in this verified package.'; exit 2 }
        . (Join-Path $p 'Invoke-NexoraQaChild.ps1')
        . (Join-Path $p 'Run-NexoraQaSuite.ps1')
        . (Join-Path $p 'Test-NexoraQaHost.ps1')
        if ($runtimeReady) { . (Join-Path $p 'Test-NexoraRuntimeV12.ps1') }
        if ($v7Ready) { . (Join-Path $p 'Test-NexoraV7Fixtures.ps1') }
        $suiteExit = Invoke-NexoraQaSuite -Scenario $Scenario -PackageDirectory $p -Files $seen -NativeValidatorReady $nativeReady -ConfirmRuntimeSoak:$ConfirmRuntimeSoak
        exit $suiteExit
    }
    else {
        $pm = Join-Path $p 'pm261.exe'
        if (!$seen.Contains('pm261.exe') -or ((Get-NexoraQaSha256 -LiteralPath $pm) -cne '809c339627136cb618b1c702a330045614d90bed42a9a4c74f0d817d8142845a')) { throw 'Unrecognized PresentMon binary.' }
        $sig = Get-AuthenticodeSignature -LiteralPath $pm
        if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch '(?i)(CN|O)\s*=\s*"?Intel Corporation"?[,\s]') { throw 'Intel publisher signature is not verified; capture not started.' }
        & $dotnet $runner presentmon ($Display.ToLowerInvariant())
    }
    exit $LASTEXITCODE
}
catch {
    Write-Error -ErrorAction Continue $_
    exit 2
}
