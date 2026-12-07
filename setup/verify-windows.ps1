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
$hostedSmokePassed = $false
New-Item -ItemType Directory -Path $logs, $artifacts | Out-Null
Start-Transcript -LiteralPath (Join-Path $logs 'verify.log') | Out-Null
Push-Location $root
try {
    $tokens = $null
    $parseErrors = $null
    [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot 'accept-customizer-client.ps1'), [ref]$tokens, [ref]$parseErrors) | Out-Null
    if ($parseErrors.Count -gt 0) { $parseErrors | Out-Host; throw 'Customizer client script did not parse.' }
    $tokens = $null
    $parseErrors = $null
    [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot 'observe-dock-shell-client.ps1'), [ref]$tokens, [ref]$parseErrors) | Out-Null
    if ($parseErrors.Count -gt 0) { $parseErrors | Out-Host; throw 'Customizer client shell observer did not parse.' }
    Write-Host 'Customizer client acceptance and shell scripts parsed; no client test was run on hosted Windows Server.'
    $project = 'src/Nexora.App/Nexora.App.csproj'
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
        (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant() |
            Set-Content -LiteralPath (Join-Path $logs 'installed-nexora-sha256.txt') -Encoding asciiNoBOM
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
        $liveDock = ($env:GITHUB_ACTIONS -eq 'true' -and $env:RUNNER_ENVIRONMENT -eq 'github-hosted' -and $env:RUNNER_OS -eq 'Windows')
        $dockSwitch = if ($liveDock) { ' --qa-dock-hosted-notepad' } else { '' }
        Invoke-CheckedProcess $exe "--smoke-test --data-dir `"$smokeData`"$dockSwitch" 45
        if ($liveDock) {
            $appLog = Join-Path $smokeData 'nexora.log'
            if (!(Select-String -Quiet -SimpleMatch -LiteralPath $appLog -Pattern 'dock_native_notepad_window_verified_and_closed')) {
                throw 'NEXORA did not verify the actual Notepad window on the hosted runner.'
            }
            if (!(Select-String -Quiet -SimpleMatch -LiteralPath $appLog -Pattern 'pointer_trail_native_timer_verified')) {
                throw 'NEXORA did not prove native pointer trail recovery on the hosted runner.'
            }
            Write-Host 'Hosted native Dock check launched the installed Notepad window and closed its own process.'
            Write-Host 'Hosted native mouse trail test waited for the ten-second timer and verified the original Windows setting.'
            & (Join-Path $PSScriptRoot 'observe-pointer-preview-client.ps1') -HostedReplay
            & (Join-Path $PSScriptRoot 'verify-dock-shell-hosted.ps1') -NexoraExe $exe -LogDirectory $logs
            foreach ($appearanceRoute in @('taskbar','start','colors','background','pointer')) {
                & (Join-Path $PSScriptRoot 'verify-settings-hosted.ps1') -NexoraExe $exe -LogDirectory $logs -Route $appearanceRoute
            }
            foreach ($builtIn in @('files','paint','calculator')) {
                & (Join-Path $PSScriptRoot 'verify-dock-apps-hosted.ps1') -NexoraExe $exe -LogDirectory $logs -Entry $builtIn
            }
            Add-Type -AssemblyName System.Windows.Forms
            if (@([Windows.Forms.Screen]::AllScreens).Count -eq 1 -and ![Windows.Forms.SystemInformation]::TerminalServerSession) {
                $one = Join-Path ([IO.Path]::GetTempPath()) "NEXORA-dock-qa-hosted-$([Guid]::NewGuid().ToString('N'))"
                Invoke-CheckedProcess $exe "--qa-dock-single-display --data-dir `"$one`"" 20
                $oneProof = Join-Path $one 'dock-result.txt'
                if ((Get-Content -LiteralPath $oneProof -Raw) -notmatch '^PASS: optional dock opened and closed on only local display \(single-display subset\);.*foreground unchanged; external application not launched') {
                    throw 'Hosted single-display evidence was not produced.'
                }
                Copy-Item -LiteralPath $oneProof -Destination (Join-Path $logs 'dock-single-display-result.txt')
                Write-Host 'Hosted Dock single-display subset passed; not client or secondary-monitor acceptance.'
            } else {
                Write-Host 'Hosted Dock single-display subset skipped: no one-display local session.'
            }
            $hostedSmokePassed = $true
        }
        $screenshot = Join-Path $smokeData 'smoke-window.png'
        if (!(Test-Path -LiteralPath $screenshot -PathType Leaf)) { throw 'WPF smoke produced no screenshot.' }
        $bytes = [IO.File]::ReadAllBytes($screenshot)
        if ($bytes.Length -lt 100 -or [Convert]::ToHexString([byte[]]$bytes[0..7]) -ne '89504E470D0A1A0A') {
            throw 'WPF smoke screenshot is not a valid PNG artifact.'
        }
        Write-Host 'Installed WPF smoke passed.'
    } finally {
        foreach ($name in @('smoke-window.png', 'nexora.log')) {
            $entry = Join-Path $smokeData $name
            if (Test-Path -LiteralPath $entry -PathType Leaf) { Copy-Item -LiteralPath $entry -Destination $logs }
        }
        $pending = $false
        $fixtureOwned = $false
        $fixtureRoot = Join-Path $env:LOCALAPPDATA 'NEXORA'
        $fixtureFolder = Join-Path $fixtureRoot 'customizer'
        $fixture = Join-Path $fixtureFolder 'pointer-trail-preview-v1.txt'
        try {
            if ($hostedSmokePassed) {
                if (Test-Path -LiteralPath $fixtureRoot) { throw 'Existing NEXORA profile: will not seed uninstall recovery.' }
                Add-Type -TypeDefinition @'
using System.Runtime.InteropServices;
public static class NexoraHostedPointerFixture
{
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", ExactSpelling = true)]
    private static extern bool ReadParameter(uint action, uint value, out int data, uint flags);
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", ExactSpelling = true)]
    private static extern bool WriteParameter(uint action, uint value, System.IntPtr data, uint flags);
    public static int Read() => ReadParameter(0x005E, 0, out int value, 0) ? value : -1;
    public static bool Write(int value) => value >= 0 && value <= 32 && WriteParameter(0x005D, (uint)value, System.IntPtr.Zero, 0);
    public static bool Same(int a, int b) => a == b || (a >= 0 && a < 2 && b >= 0 && b < 2);
}
'@
                $originalTrail = [NexoraHostedPointerFixture]::Read()
                if ($originalTrail -lt 0 -or $originalTrail -gt 32 -or $originalTrail -eq 4) {
                    throw 'No suitable hosted Windows baseline for pending uninstall recovery.'
                }
                New-Item -ItemType Directory -Path $fixtureFolder | Out-Null
                $fixtureOwned = $true
                [IO.File]::WriteAllText($fixture, ("v1:" + $originalTrail))
                $pending = $true
                if (![NexoraHostedPointerFixture]::Write(4) -or [NexoraHostedPointerFixture]::Read() -ne 4) {
                    throw 'Failed to seed a transient pending Windows mouse trail state.'
                }
                Invoke-CheckedProcess $exe '--qa-pointer-hosted-startup-recovery' 15
                if ((Test-Path -LiteralPath $fixture) -or
                    ![NexoraHostedPointerFixture]::Same($originalTrail,[NexoraHostedPointerFixture]::Read())) {
                    throw 'A new NEXORA process did not recover the original Windows setting on startup.'
                }
                Write-Host 'Hosted new-process startup restored an interrupted pointer preview.'
                [IO.File]::WriteAllText($fixture, ("v1:" + $originalTrail))
                if (![NexoraHostedPointerFixture]::Write(4) -or [NexoraHostedPointerFixture]::Read() -ne 4) {
                    throw 'Failed to seed the separate uninstall recovery fixture.'
                }
            }
            Invoke-CheckedProcess $uninstall "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=`"$uninstallLog`""
            if ($pending) {
                if ((Test-Path -LiteralPath $fixture) -or
                    ![NexoraHostedPointerFixture]::Same($originalTrail,[NexoraHostedPointerFixture]::Read())) {
                    throw 'Uninstall did not recover the original Windows mouse trail setting.'
                }
                $pending = $false
                Write-Host 'Hosted uninstall recovered a pending pointer preview before deleting NEXORA.'
            }
        } finally {
            if ($pending -and [NexoraHostedPointerFixture]::Read() -eq 4) {
                [void][NexoraHostedPointerFixture]::Write($originalTrail)
            }
            if ($fixtureOwned) {
                if (Test-Path -LiteralPath $fixture -PathType Leaf) { Remove-Item -LiteralPath $fixture }
                if (@(Get-ChildItem -LiteralPath $fixtureFolder -Force).Count -eq 0) { [IO.Directory]::Delete($fixtureFolder, $false) }
                if (@(Get-ChildItem -LiteralPath $fixtureRoot -Force).Count -eq 0) { [IO.Directory]::Delete($fixtureRoot, $false) }
            }
        }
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
} finally {
    Pop-Location
    Stop-Transcript | Out-Null
}
