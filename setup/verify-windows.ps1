[CmdletBinding()]
param([Parameter(Mandatory)][string]$OutputDirectory)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'This verification requires Windows x64, PowerShell 7, .NET 10 and Inno Setup 6.' }

function Invoke-Tool {
    param([string]$Program, [string[]]$Arguments)
    & $Program @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Program exited with code $LASTEXITCODE" }
}

function Get-NexoraStartupRegistration {
    $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Software\Microsoft\Windows\CurrentVersion\Run')
    if ($null -eq $key) { return $null }
    try { return $key.GetValue('NEXORA', $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames) }
    finally { $key.Dispose() }
}

function Invoke-CheckedProcess {
    param([string]$Program, [string]$CommandLine, [int]$TimeoutSeconds = 120)
    $process = Start-Process -FilePath $Program -ArgumentList $CommandLine -PassThru
    try {
        if (!$process.WaitForExit($TimeoutSeconds * 1000)) {
            $process.Kill($true)
            throw "$Program did not complete within $TimeoutSeconds seconds."
        }
        if ($process.ExitCode -ne 0) { throw "$Program exited with code $($process.ExitCode)." }
    } finally { $process.Dispose() }
}

$root = Split-Path -Parent $PSScriptRoot
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $OutputDirectory) { throw "Use a fresh output directory: $OutputDirectory" }
$logs = Join-Path $OutputDirectory 'logs'
$artifacts = Join-Path $OutputDirectory 'artifacts'
$publish = Join-Path $OutputDirectory 'publish'
$install = Join-Path $OutputDirectory 'installed'
$smokeData = Join-Path $OutputDirectory 'smoke-data'
New-Item -ItemType Directory -Path $logs, $artifacts | Out-Null
Start-Transcript -LiteralPath (Join-Path $logs 'verify.log') | Out-Null
Push-Location $root
try {
    $project = 'src/Nexora.App/Nexora.App.csproj'
    if ($env:GITHUB_ACTIONS -eq 'true') {
        & (Join-Path $PSScriptRoot 'Test-NexoraSourceIdentity.ps1')
    }
    $sourceIdentity = & (Join-Path $PSScriptRoot 'Get-NexoraSourceIdentity.ps1') -RepositoryRoot $root
    $checkedOutCommit = $sourceIdentity.testedCommit
    $sourceHead = $sourceIdentity.sourceCommit
    $sourceIdentity | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $logs 'source-identity.json') -Encoding utf8
    $testProject = 'tests/Nexora.Foundation.Tests/Nexora.Foundation.Tests.csproj'
    $version = (dotnet msbuild $project -nologo -getProperty:Version | Out-String).Trim()
    if ($LASTEXITCODE -ne 0 -or $version -notmatch '^\d+\.\d+\.\d+$') {
        throw 'Project version does not match major.minor.patch.'
    }

    Invoke-Tool dotnet @('restore', $project, '-r', 'win-x64', '-p:SelfContained=true', '-p:NuGetAudit=true', '-p:NuGetAuditMode=all', '-warnaserror')
    Invoke-Tool dotnet @('build', $project, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '--no-restore', '-warnaserror')
    Invoke-Tool dotnet @('restore', $testProject, '-p:NuGetAudit=true', '-p:NuGetAuditMode=all', '-warnaserror')
    Invoke-Tool dotnet @('build', $testProject, '-c', 'Release', '--no-restore', '-warnaserror')
    Invoke-Tool dotnet @('run', '--project', $testProject, '-c', 'Release', '--no-build')
    if ($env:GITHUB_ACTIONS -eq 'true' -and $env:RUNNER_ENVIRONMENT -eq 'github-hosted' -and $env:RUNNER_OS -eq 'Windows') {
        # The harness creates a synthetic, loopback-only browser profile within hosted runner temp.
        $env:NEXORA_DISPOSABLE_BROWSER_QA = '1'
        try {
            foreach ($browser in @('Chrome', 'Edge')) {
                $browserReport = Join-Path $logs ('browser-v9-' + $browser.ToLowerInvariant() + '.json')
                & python 'tests/system-care/real-browser.py' --browser $browser --out $browserReport
                $browserExit = $LASTEXITCODE
                if (!(Test-Path -LiteralPath $browserReport -PathType Leaf)) { throw "No disposable $browser evidence." }
                $outcome = (Get-Content -LiteralPath $browserReport -Raw | ConvertFrom-Json).status
                if ($browserExit -eq 2 -and $outcome -ceq 'BLOCKED') {
                    Write-Host "Disposable $browser lifecycle was not available; see the report."
                } elseif ($browserExit -ne 0 -or $outcome -cne 'WINDOWS_VM_QA_PASSED') {
                    throw "Disposable $browser cache lifecycle did not pass."
                }
                $ownedBlockfileReport = Join-Path $logs ('browser-v12-blockfile-' + $browser.ToLowerInvariant() + '.json')
                & python -B 'tests/system-care/real-browser.py' --browser $browser --out $ownedBlockfileReport --owned-blockfile-fixture
                $ownedBlockfileExit = $LASTEXITCODE
                if (!(Test-Path -LiteralPath $ownedBlockfileReport -PathType Leaf)) { throw "No disposable Blockfile evidence for $browser." }
                $ownedBlockfileOutcome = (Get-Content -LiteralPath $ownedBlockfileReport -Raw | ConvertFrom-Json).status
                if ($ownedBlockfileExit -eq 2 -and $ownedBlockfileOutcome -ceq 'BLOCKED') {
                    Write-Host "Disposable $browser Blockfile test was not available; see the report."
                } elseif ($ownedBlockfileExit -ne 0 -or $ownedBlockfileOutcome -cne 'WINDOWS_VM_BLOCKFILE_FIXTURE_PASSED') {
                    throw "Disposable $browser Blockfile isolation did not pass."
                }
            }
        } finally { Remove-Item Env:NEXORA_DISPOSABLE_BROWSER_QA }
    }
    Invoke-Tool dotnet @('publish', $project, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '--no-restore', '-o', $publish, '-warnaserror')


    # Resolve exact runtime-pack paths from the same SDK that performed publish.
    $resolvedText = dotnet msbuild $project -nologo -verbosity:quiet -p:RuntimeIdentifier=win-x64 -p:SelfContained=true -target:ResolveFrameworkReferences '-getItem:ResolvedRuntimePack,ResolvedAppHostPack' '-getProperty:AppHostSourcePath'
    if ($LASTEXITCODE -ne 0) { throw 'Could not resolve runtime package notices.' }
    $resolvedMetadata = $resolvedText | Out-String | ConvertFrom-Json -AsHashtable
    $resolved = $resolvedMetadata.Items
    $manifest = Get-Content -Raw -LiteralPath (Join-Path $publish 'Nexora.deps.json') | ConvertFrom-Json -AsHashtable
    $packs = [ordered]@{
        'Microsoft.NETCore.App.Runtime.win-x64' = @('LICENSE.TXT', 'THIRD-PARTY-NOTICES.TXT')
        'Microsoft.WindowsDesktop.App.Runtime.win-x64' = @('LICENSE')
        'Microsoft.NETCore.App.Host.win-x64' = @('LICENSE.TXT', 'THIRD-PARTY-NOTICES.TXT')
    }
    $runtimeIds = @($manifest.libraries.Keys | Where-Object { $_ -like 'runtimepack.*' } | ForEach-Object { ($_ -split '/', 2)[0].Substring('runtimepack.'.Length) })
    if ($runtimeIds.Count -ne 2 -or 'Microsoft.NETCore.App.Runtime.win-x64' -notin $runtimeIds -or 'Microsoft.WindowsDesktop.App.Runtime.win-x64' -notin $runtimeIds) {
        throw 'Published runtime list changed; update the legal files before packaging.'
    }
    $items = @($resolved.ResolvedRuntimePack) + @($resolved.ResolvedAppHostPack)
    $notices = Join-Path $publish 'notices'
    foreach ($packId in $packs.Keys) {
        $resolvedPack = @($items | Where-Object { $_['NuGetPackageId'] -eq $packId })
        if ($packId -eq 'Microsoft.NETCore.App.Host.win-x64' -and $resolvedPack.Count -eq 0) {
            # SDK-installed AppHost can have a resolved path without NuGet identity metadata.
            $appHost = [string]$resolvedMetadata.Properties.AppHostSourcePath
            if ($appHost -notmatch '(?i)[\\/]microsoft\.netcore\.app\.host\.win-x64[\\/](?<version>\d+\.\d+\.\d+)[\\/]runtimes[\\/]win-x64[\\/]native[\\/]apphost\.exe$' -or
                !(Test-Path -LiteralPath $appHost -PathType Leaf)) { throw 'Cannot identify the selected x64 AppHost.' }
            $hostVersion = $Matches.version
            $hostRoot = $appHost
            for ($i = 0; $i -lt 4; $i++) { $hostRoot = Split-Path -Parent $hostRoot }
            $resolvedPack = @(@{NuGetPackageVersion = $hostVersion; PackageDirectory = $hostRoot})
        }
        if ($resolvedPack.Count -ne 1) { throw "Cannot resolve exact SDK pack $packId." }
        $pack = $resolvedPack[0]
        if ($pack.NuGetPackageVersion -notmatch '^\d+\.\d+\.\d+$') { throw 'Unexpected SDK pack version.' }
        $source = $pack['PackageDirectory']
        if ([string]::IsNullOrWhiteSpace($source)) {
            # For a bundled apphost, walk from its resolved file to its SDK pack root.
            $source = $pack['Path']
            if ([string]::IsNullOrWhiteSpace($source)) { throw "Cannot locate SDK pack $packId." }
            if ($pack['PathInPackage']) {
                foreach ($segment in ($pack['PathInPackage'] -split '[\\/]')) {
                    $source = Split-Path -Parent $source
                }
            }
        }
        $target = Join-Path $notices "$packId-$($pack.NuGetPackageVersion)"
        New-Item -ItemType Directory -Path $target -Force | Out-Null
        if ($packId -eq 'Microsoft.NETCore.App.Host.win-x64' -and !(Test-Path -LiteralPath (Join-Path $source 'LICENSE.TXT') -PathType Leaf)) {
            # The installed SDK can omit legal files from its AppHost pack directory.
            # Read them from the official same-version NuGet package only if its AppHost bytes match.
            $packageName = $packId.ToLowerInvariant()
            $packageVersion = [string]$pack.NuGetPackageVersion
            $package = Join-Path $OutputDirectory 'apphost-notices.nupkg'
            $packageUrl = "https://api.nuget.org/v3-flatcontainer/$packageName/$packageVersion/$packageName.$packageVersion.nupkg"
            Invoke-WebRequest -Uri $packageUrl -OutFile $package -TimeoutSec 60
            $zip = [IO.Compression.ZipFile]::OpenRead($package)
            try {
                $native = $zip.GetEntry('runtimes/win-x64/native/apphost.exe')
                if ($null -eq $native) { throw 'NuGet AppHost template is missing.' }
                $inputStream = $native.Open()
                try { $packageHash = (Get-FileHash -InputStream $inputStream -Algorithm SHA256).Hash }
                finally { $inputStream.Dispose() }
                $selectedHost = [string]$resolvedMetadata.Properties.AppHostSourcePath
                if ($packageHash -ne (Get-FileHash -LiteralPath $selectedHost -Algorithm SHA256).Hash) {
                    throw 'The downloaded AppHost package does not match the template selected by the SDK.'
                }
                foreach ($legalFile in $packs[$packId]) {
                    $entry = $zip.GetEntry($legalFile)
                    if ($null -eq $entry -or $entry.Length -gt 1048576) { throw "Missing or oversized AppHost legal file: $legalFile" }
                    [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $target $legalFile), $false)
                }
            } finally { $zip.Dispose() }
            continue
        }
        foreach ($file in $packs[$packId]) {
            $entry = Join-Path $source $file
            if (!(Test-Path -LiteralPath $entry -PathType Leaf)) { throw "Required legal file '$file' not found in '$packId'." }
            Copy-Item -LiteralPath $entry -Destination $target
        }
        foreach ($file in @(Get-ChildItem -LiteralPath $source -File | Where-Object { $_.Name -match '^THIRD[ -]?PARTY[ -]?NOTICES(\.TXT)?$' })) {
            if ($file.Name -notin $packs[$packId]) { Copy-Item -LiteralPath $file.FullName -Destination $target }
        }
    }
    Copy-Item -LiteralPath 'THIRD_PARTY_NOTICES.md' -Destination $notices

    $compiler = Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'
    Invoke-Tool $compiler @("/DBuildVersion=$version", "/DPublishDir=$publish", "/DOutputFolder=$artifacts", (Join-Path $PSScriptRoot 'Nexora.iss'))
    $setup = Join-Path $artifacts "NEXORA-$version-win-x64-setup.exe"
    $registration = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\NEXORA-Desktop-PerUser_is1'
    if (Test-Path -LiteralPath $registration) {
        throw 'Verification must run under a disposable account without an existing NEXORA installation.'
    }
    $startMenuLink = Join-Path ([Environment]::GetFolderPath('Programs')) 'NEXORA.lnk'
    if (Test-Path -LiteralPath $startMenuLink) { throw 'A conflicting Start menu shortcut already exists.' }
    $runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
    $canSeedRunValue = $env:GITHUB_ACTIONS -eq 'true' -and $env:RUNNER_ENVIRONMENT -eq 'github-hosted'
    $seeded = $false
    $installLog = Join-Path $logs 'install.log'
    Invoke-CheckedProcess $setup "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /DIR=`"$install`" /LOG=`"$installLog`""
    $exe = Join-Path $install 'Nexora.exe'
    if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'Installer did not lay down the application executable.' }
    $uninstall = Join-Path $install 'unins000.exe'
    $uninstallLog = Join-Path $logs 'uninstall.log'
    try {
        if (!(Test-Path -LiteralPath $registration)) { throw 'Per-user uninstall registration is missing.' }
        if (!(Test-Path -LiteralPath $startMenuLink)) { throw 'The Start menu shortcut is missing.' }
        if ($canSeedRunValue) {
            if ($null -ne (Get-NexoraStartupRegistration)) {
                throw 'Autostart unexpectedly enabled by installation.'
            }
            if (!(Test-Path -LiteralPath $runKey)) { New-Item -Path $runKey | Out-Null }
            New-ItemProperty -Path $runKey -Name 'NEXORA' -PropertyType String -Value ('"' + $exe + '" --tray') | Out-Null
            $seeded = $true
        }
        Invoke-CheckedProcess $exe "--smoke-test --data-dir `"$smokeData`"" 45
        $screenshot = Join-Path $smokeData 'smoke-window.png'
        if (!(Test-Path -LiteralPath $screenshot -PathType Leaf)) { throw 'WPF smoke produced no screenshot.' }
        $bytes = [IO.File]::ReadAllBytes($screenshot)
        if ($bytes.Length -lt 100 -or [Convert]::ToHexString([byte[]]$bytes[0..7]) -ne '89504E470D0A1A0A') {
            throw 'WPF smoke screenshot is not a valid PNG artifact.'
        }
        Write-Host 'Installed WPF smoke passed.'
        if ($env:GITHUB_ACTIONS -eq 'true' -and $env:RUNNER_ENVIRONMENT -eq 'github-hosted' -and $env:RUNNER_OS -eq 'Windows') {
            $localFixture = Join-Path ([IO.Path]::GetTempPath()) ('NEXORA-local-features-' + [Guid]::NewGuid().ToString('N'))
            try {
                # This aggregate installed UI suite is not a 35-second performance benchmark.
                # E6 run 53274456496 completed appearance-sequence at ~34 s and was killed
                # before the remaining checklist/task/photo/browser/RGB scenarios. Keep every
                # receipt and exit-code assertion, with a bounded 75 s aggregate deadline.
                $localFeaturesWatch = [System.Diagnostics.Stopwatch]::StartNew()
                try {
                    Invoke-CheckedProcess $exe ('--qa-local-features-hosted --data-dir "{0}"' -f $localFixture) 75
                } finally {
                    $localFeaturesWatch.Stop()
                    Write-Host ("Installed local features elapsed: {0:F2} seconds (deadline 75 s)." -f $localFeaturesWatch.Elapsed.TotalSeconds)
                }
                $localLog = Join-Path $localFixture 'nexora.log'
                if (!(Select-String -Quiet -LiteralPath $localLog -Pattern ' gaming_profile_restrictions_hosted_verified$')) {
                    throw 'No installed per-game sampler and external action gate proof.'
                }
                if (!(Select-String -Quiet -LiteralPath $localLog -Pattern ' local_features_hosted_verified$')) {
                    throw 'No installed local profile and Workshop proof.'
                }
                if (!(Select-String -Quiet -LiteralPath $localLog -Pattern ' browser_appearance_import_preview_hosted_verified$')) {
                    throw 'No installed Browser appearance fixture preview proof.'
                }
                if (!(Select-String -Quiet -LiteralPath $localLog -Pattern ' rgb_hosted_readonly_verified$')) {
                    throw 'No installed read-only RGB loopback proof.'
                }
                if (!(Select-String -Quiet -LiteralPath $localLog -Pattern ' desktop_widget_layout_verified$')) {
                    throw 'Installed desktop widget layout validation did not complete.'
                }
                if (!(Select-String -Quiet -LiteralPath $localLog -Pattern ' studio_design_hosted_verified$')) {
                    throw 'No installed studio layout and motion proof.'
                }
                if (!(Select-String -Quiet -LiteralPath $localLog -Pattern ' appearance_sequence_hosted_verified$')) {
                    throw 'No installed owned-profile appearance sequence proof.'
                }
                if (!(Select-String -Quiet -LiteralPath $localLog -Pattern ' native_process_io_hosted_verified$')) {
                    throw 'No installed native process I/O counter proof.'
                }
                $widgetCost = Join-Path $localFixture 'v20-widget-cost-hosted.json'
                if (!(Test-Path -LiteralPath $widgetCost -PathType Leaf) -or
                    (Get-Item -LiteralPath $widgetCost).Length -gt 8192) { throw 'No installed owned-widget resource counters.' }
                $w = Get-Content -Raw -LiteralPath $widgetCost | ConvertFrom-Json
                if ($w.schema -cne 'nexora.widget-cost.v20' -or $w.mode -cne 'hosted-owned-hwnd' -or
                    $w.physical -ne $false -or $w.after.Children -ne 5 -or $w.after.PixelArea -le 0 -or
                    ($w.after.Ticks - $w.before.Ticks) -ne 25 -or ($w.after.SampleCycles - $w.before.SampleCycles) -ne 25 -or
                    ($w.after.ReusedLabelPairs - $w.before.ReusedLabelPairs) -ne 75 -or
                    $w.after.LabelWrites -ne $w.before.LabelWrites -or $w.after.WorkAreaReads -ne $w.before.WorkAreaReads -or
                    $w.after.SharedSystemRequests -ne 0 -or $w.after.GpuRequests -ne 0 -or $w.after.NetworkRequests -ne 0) {
                    throw 'Owned widget cadence/label counters did not verify.'
                }
                Copy-Item -LiteralPath $widgetCost -Destination $logs
                $networkProof = @(Get-Content -LiteralPath $localLog | Where-Object { $_ -match ' network_monitor_v9_hosted_(verified|unavailable)$' })
                if ($networkProof.Count -ne 1) { throw 'No distinct installed network monitoring outcome.' }
                $networkImage = if ($networkProof[0].EndsWith('_verified')) { 'network-v9-monitor.png' } else { 'network-v9-adapter-unavailable.png' }
                Write-Host ('Hosted network monitor: ' + $networkProof[0])
                if (!(Select-String -Quiet -LiteralPath $localLog -Pattern ' studio_v10_rename_network_editor_verified$')) {
                    throw 'No installed collection rename and network widget editor proof.'
                }
                foreach ($image in @($networkImage,'studio-v10-network-widget.png','studio-power-widget.png','studio-appearance-sequence.png','studio-v10-wallpaper-rename.png','studio-v9-widget-editor.png','studio-v9-wallpaper-collection.png','studio-dark.png','studio-light.png','studio-compact.png','studio-icons.png','studio-icons-short.png','studio-transition.png')) {
                    $frame = Join-Path $localFixture $image
                    if (!(Test-Path -LiteralPath $frame -PathType Leaf) -or (Get-Item -LiteralPath $frame).Length -lt 1000) {
                        throw "No installed Studio screenshot: $image."
                    }
                    Copy-Item -LiteralPath $frame -Destination $logs
                }
                foreach ($name in @('wallpapers','widgets','effects','appearance','gaming-boost','profiles','rgb','workshop','dock','system-care','settings','diagnostics')) {
                    $frame = Join-Path $localFixture ('studio-page-' + $name + '.png')
                    if (!(Test-Path -LiteralPath $frame -PathType Leaf) -or (Get-Item -LiteralPath $frame).Length -lt 1000) {
                        throw "No installed Studio module screenshot: $name."
                    }
                    Copy-Item -LiteralPath $frame -Destination $logs
                }
                foreach ($name in @('wallpapers','widgets','gaming-boost','system-care','diagnostics')) {
                    $frame = Join-Path $localFixture ('studio-compact-' + $name + '.png')
                    if (!(Test-Path -LiteralPath $frame -PathType Leaf) -or (Get-Item -LiteralPath $frame).Length -lt 1000) {
                        throw "No installed Studio compact module screenshot: $name."
                    }
                    Copy-Item -LiteralPath $frame -Destination $logs
                }
                $studioFrames = Join-Path $localFixture 'studio-motion-frames'
                if (Test-Path -LiteralPath $studioFrames -PathType Container) {
                    $frameCount = @(Get-ChildItem -LiteralPath $studioFrames -File -Filter 'c-*.png').Count
                    if ($frameCount -ne 28 -or !(Test-Path -LiteralPath (Join-Path $studioFrames 'timing.tsv') -PathType Leaf)) {
                        throw 'Installed Studio motion sequence incomplete.'
                    }
                    $savedFrames = Join-Path $logs 'studio-motion-frames'
                    New-Item -ItemType Directory -Path $savedFrames | Out-Null
                    Get-ChildItem -LiteralPath $studioFrames -File | ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $savedFrames }
                }
                Write-Host 'Installed Studio design verified: dark, light, compact, navigation and reduced motion.'
                Write-Host 'Installed local profile preview, apply, undo, conflict protection and offline Workshop passed.'
                Write-Host 'Installed RGB inventory used only approved read commands, then cancelled its request when leaving.'
            } finally {
                $localLog = Join-Path $localFixture 'nexora.log'
                if (Test-Path -LiteralPath $localLog -PathType Leaf) {
                    Copy-Item -LiteralPath $localLog -Destination (Join-Path $logs 'local-features.log')
                }
            }
            foreach ($case in @('backup', 'future')) {
                $fixture = Join-Path ([IO.Path]::GetTempPath()) ('NEXORA-profile-recovery-' + [Guid]::NewGuid().ToString('N'))
                try {
                    Invoke-CheckedProcess $exe ('--qa-profile-recovery-hosted {0} --data-dir "{1}"' -f $case, $fixture) 25
                    $evidence = Join-Path $fixture 'nexora.log'
                    if (!(Select-String -Quiet -LiteralPath $evidence -Pattern (' profile_recovery_' + $case + '_verified$'))) {
                        throw "No installed profile recovery proof: $case."
                    }
                } finally {
                    $evidence = Join-Path $fixture 'nexora.log'
                    if (Test-Path -LiteralPath $evidence -PathType Leaf) {
                        Copy-Item -LiteralPath $evidence -Destination (Join-Path $logs ('profile-recovery-' + $case + '.log'))
                    }
                }
            }
            Write-Host 'Installed profile recovery verified: corrupt primary, retained backup, and newer schema protection.'
            & (Join-Path $PSScriptRoot 'Test-NexoraOwnedProfileCrash.ps1') -InstalledExe $exe -LogDirectory $logs
            $motion = Join-Path $OutputDirectory 'effects-motion-data'
            $motionLog = Join-Path $motion 'nexora.log'
            try {
                Invoke-CheckedProcess $exe ('--smoke-test --qa-effects-motion --data-dir "{0}"' -f $motion) 105
            } finally {
                # Fixed phase/status vocabulary only, including failed installed invocations.
                # Never export arbitrary exception text, paths or an unrelated user's log.
                if (Test-Path -LiteralPath $motionLog -PathType Leaf) {
                    $phaseRows=@(Get-Content -LiteralPath $motionLog | ForEach-Object {
                        if ($_ -cmatch '^\d{4}-\d{2}-\d{2}T[0-9:.+-]+(?:Z)? (?<stage>effects_pointer_(?:return_failed|return_pass|trail_default_failed|trail_render_failed);x=-?\d{1,4};y=-?\d{1,4};tx=-?\d{1,4};ty=-?\d{1,4};elapsed=\d{1,4};frames=\d{1,4};moves=\d{1,4};leaves=\d{1,4};glows=\d{1,4};ticks=\d{1,4};timer=[01];eligible=[01];visible=[01];interval=\d{1,4};due=\d{1,4};pulses=\d{1,4};posts=\d{1,4};pending=[01];uiops=\d{1,4}|effects_probe_phase_(?:start|schedule|economy|quality_change|motion|pointer_input|pointer_leave|trail|audio_fixture|palette|snow|rain|reduced_motion_exit|audio_endpoint|benchmark)|effects_motion_hosted_verified|effects_endpoint_(?:verified|unavailable|not_quiet)|effects_benchmark_hosted_verified|smoke_(?:passed|failed_[A-Za-z0-9_]{1,60}))$') { $Matches['stage'] }
                    } | Select-Object -Last 24)
                    if ($phaseRows.Count -gt 0) {
                        $phaseRows | Set-Content -LiteralPath (Join-Path $logs 'effects-motion-stages.log') -Encoding utf8
                        Write-Host ('Installed Effects final stage receipt: ' + $phaseRows[-1])
                    }
                }
            }
            if (!(Select-String -Quiet -SimpleMatch -LiteralPath $motionLog -Pattern 'effects_motion_hosted_verified')) {
                throw 'No installed Effects movement/pause proof.'
            }
            $nativeAudioResult = @(Get-Content -LiteralPath $motionLog | Where-Object { $_ -match ' effects_endpoint_(verified|unavailable|not_quiet)$' })
            if ($nativeAudioResult.Count -ne 1) { throw 'No distinct native audio meter result.' }
            Write-Host ('Hosted audio meter: ' + $nativeAudioResult[0])
            foreach ($scene in @('effects-twilight.png','effects-lagoon.png','effects-ember.png','effects-winter-night.png','effects-holiday-garland.png','effects-rain-on-glass.png')) {
                $sample = Join-Path $motion $scene
                if (!(Test-Path -LiteralPath $sample -PathType Leaf) -or (Get-Item -LiteralPath $sample).Length -lt 1000) {
                    throw "No rendered Effects sample: $scene"
                }
                Copy-Item -LiteralPath $sample -Destination $logs
            }
            Copy-Item -LiteralPath $motionLog -Destination (Join-Path $logs 'effects-motion.log')
            $bench = Join-Path $motion 'effects-performance.json'
            if (!(Test-Path -LiteralPath $bench -PathType Leaf)) { throw 'No Effects benchmark evidence.' }
            Copy-Item -LiteralPath $bench -Destination $logs
            Write-Host ('Effects performance: ' + (Get-Content -LiteralPath $bench -Raw))
            $ab = Join-Path $motion 'effects-winter-ab.json'
            if (!(Test-Path -LiteralPath $ab -PathType Leaf)) { throw 'No Effects same-run comparison evidence.' }
            Write-Host ('Effects winter ABBA: ' + (Get-Content -LiteralPath $ab -Raw))
            Write-Host 'Installed Effects motion ran, switched palettes, stopped on reduced motion and page exit, and rendered six samples.'
            $widgetFixture = Join-Path ([IO.Path]::GetTempPath()) ('NEXORA-widget-qa-' + [Guid]::NewGuid().ToString('N'))
            Invoke-CheckedProcess $exe "--qa-widget-layout --data-dir `"$widgetFixture`"" 45
            Copy-Item -LiteralPath (Join-Path $widgetFixture 'widget-layout.png') -Destination $logs
            Write-Host 'Installed widget layout editing and draft-note isolation passed.'
        }

        if ($env:GITHUB_ACTIONS -eq 'true' -and $env:RUNNER_ENVIRONMENT -eq 'github-hosted' -and $env:RUNNER_OS -eq 'Windows') {
            $priorityLog = Join-Path $logs 'process-priority-v15-owned.txt'
            $owned = Start-Process -FilePath $exe -ArgumentList '--qa-priority-owned' -PassThru -RedirectStandardOutput $priorityLog
            try {
                if (!$owned.WaitForExit(80000)) { $owned.Kill($true); throw 'Owned priority fixture timed out.' }
                $priorityProof = Get-Content -LiteralPath $priorityLog
                if ($owned.ExitCode -ne 0) {
                    throw "Owned Windows priority fixture exited $($owned.ExitCode): $($priorityProof -join '; ')"
                }
                foreach ($case in @('explicit_stop','controller_eof','expiry','external_edit','cancel_before_apply','invalid_command')) {
                    if ("gaming_priority_owned_${case}_pass" -cnotin $priorityProof) {
                        throw "Owned Windows priority fixture did not verify ${case}; see the exact-build diagnostic."
                    }
                }
                if ('gaming_priority_owned_fixture_verified' -cnotin $priorityProof) {
                    throw 'Owned Windows priority fixture has no completion receipt.'
                }
            } finally { $owned.Dispose() }
            $sign = Start-Process -FilePath $exe -ArgumentList '--qa-game-signatures' -PassThru -RedirectStandardOutput (Join-Path $logs 'process-signatures-v9-apps.txt')
            try {
                if (!$sign.WaitForExit(20000)) { $sign.Kill($true); throw 'Read-only signer probe timed out.' }
                $signatureStatus = switch ($sign.ExitCode) {
                    0 { 'supported-installed-signatures-verified' }
                    1 { 'at-least-one-installed-image-rejected-by-policy' }
                    3 { 'not-available' }
                    default { throw "Unknown signer probe exit: $($sign.ExitCode)" }
                }
                $signatureStatus | Set-Content -LiteralPath (Join-Path $logs 'process-signatures-v9.txt') -Encoding ascii
            } finally { $sign.Dispose() }
            & (Join-Path $PSScriptRoot 'Test-NexoraPendingRecoveryInstall.ps1') -SetupPath $setup -UninstallPath $uninstall -InstalledExe $exe -LogDirectory $logs
        }
    } finally {
        foreach ($name in @('smoke-window.png', 'nexora.log')) {
            $entry = Join-Path $smokeData $name
            if (Test-Path -LiteralPath $entry -PathType Leaf) { Copy-Item -LiteralPath $entry -Destination $logs }
        }
        Invoke-CheckedProcess $uninstall "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=`"$uninstallLog`""
        $deadline = (Get-Date).AddSeconds(15)
        while ((Test-Path -LiteralPath $exe) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 250 }
        if (Test-Path -LiteralPath $exe) { throw 'Uninstall left the installed application executable behind.' }
        if (Test-Path -LiteralPath $registration) { throw 'Uninstall left its per-user registration behind.' }
        if (Test-Path -LiteralPath $startMenuLink) { throw 'Uninstall left its Start menu shortcut behind.' }
        if ($seeded -and $null -ne (Get-NexoraStartupRegistration)) {
            Select-String -LiteralPath $uninstallLog -Pattern 'startup value' | ForEach-Object { Write-Host $_.Line }
            throw 'Uninstall left its matching autostart entry behind.'
        }
    }

    $sha = (Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash.ToLowerInvariant()
    "$sha  $(Split-Path -Leaf $setup)" | Set-Content -Encoding ascii (Join-Path $artifacts 'SHA256SUMS.txt')
    $commit = (git rev-parse HEAD | Out-String).Trim()
    if ($LASTEXITCODE -ne 0) { throw 'Could not identify source revision.' }
    $sdk = (dotnet --version | Out-String).Trim()
    if ($LASTEXITCODE -ne 0) { throw 'Could not identify SDK version.' }
    [ordered]@{
        sourceCommit = $commit
        productVersion = $version
        sdk = $sdk
        target = 'win-x64'
        automation = 'Build, foundation tests, installed WPF smoke, uninstall'
        installerSha256 = $sha
        signed = $false
    } | ConvertTo-Json | Set-Content -Encoding utf8 (Join-Path $artifacts 'build-info.json')

    & (Join-Path $PSScriptRoot 'Test-NexoraArtifactFixtures.ps1')
    & (Join-Path $PSScriptRoot 'Test-NexoraEffectsClientEvidenceFixtures.ps1')
    & (Join-Path $PSScriptRoot 'Test-NexoraClientPreflightFixtures.ps1')
    $expectedSource = $commit
    if ($env:GITHUB_ACTIONS -eq 'true') {
        if ($env:GITHUB_SHA -cnotmatch '^[0-9a-f]{40}$' -or $env:GITHUB_SHA -cne $commit) {
            throw 'Runner source SHA does not match the extracted Git commit.'
        }
        $expectedSource = $env:GITHUB_SHA
    }
    if ($env:GITHUB_ACTIONS -eq 'true' -and $env:RUNNER_ENVIRONMENT -eq 'github-hosted' -and $env:RUNNER_OS -eq 'Windows') {
        & (Join-Path $PSScriptRoot 'Test-NativeWidgetOffscreen.ps1') -LogDirectory $logs
    }
    $evidence = & (Join-Path $PSScriptRoot 'Test-NexoraArtifact.ps1') -PackageDirectory $artifacts -ExpectedCommit $expectedSource -ExpectedVersion $version -CheckWindowsSignature
    $evidence | ConvertTo-Json | Set-Content -Encoding utf8 (Join-Path $logs 'artifact-evidence.json')
    # Run after installer evidence: framework-dependent Runner restore must not replace the publish project's RID assets.
    $qaProject = 'setup/interactive-video-qa-v2/VideoQaV2.csproj'
    $qaTests = 'setup/interactive-video-qa-v2/tests/VideoQa.Contracts.Tests.csproj'
    $qaAppProject = (Resolve-Path -LiteralPath $project).Path
    Invoke-Tool dotnet @('build', $qaProject, '-c', 'Release', '-m:1', '--disable-build-servers', "-p:NexoraAppProject=$qaAppProject", "-p:SourceRevisionId=$checkedOutCommit", '-warnaserror')
    Invoke-Tool dotnet @('run', '--project', $qaTests, '-c', 'Release')

    if ($env:GITHUB_ACTIONS -eq 'true' -and $env:RUNNER_ENVIRONMENT -eq 'github-hosted' -and $env:RUNNER_OS -eq 'Windows') {
        & (Join-Path $PSScriptRoot 'Test-NexoraNativePilot.ps1') -LogDirectory $logs -SourceCommit $checkedOutCommit -PackageCommit $sourceHead
        # Alternative shells are archived research, not a V18 product gate.
        # An explicit hosted run may still reproduce that archived experiment.
        if ($env:NEXORA_RUN_GUI_RESEARCH -ceq '1') {
            & (Join-Path $PSScriptRoot 'Test-NexoraGuiResearchV14.ps1') -LogDirectory $logs -Commit $sourceHead
        }
    }
    Write-Host ('Private package evidence: ' + ($evidence | ConvertTo-Json -Compress))
} finally {
    Pop-Location
    Stop-Transcript | Out-Null
}
