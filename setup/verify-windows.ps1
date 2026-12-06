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
            # An AppHost already installed with the SDK can report a path but no NuGet identity.
            $appHost = [string]$resolvedMetadata.Properties.AppHostSourcePath
            if ($appHost -notmatch '(?i)[\\/]microsoft\.netcore\.app\.host\.win-x64[\\/](?<version>\d+\.\d+\.\d+)[\\/]runtimes[\\/]win-x64[\\/]native[\\/]apphost\.exe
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
            if ($null -ne (Get-ItemPropertyValue -Path $runKey -Name 'NEXORA' -ErrorAction SilentlyContinue)) {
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
        if ($seeded -and $null -ne (Get-ItemPropertyValue -Path $runKey -Name 'NEXORA' -ErrorAction SilentlyContinue)) {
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
 -or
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
            if ($null -ne (Get-ItemPropertyValue -Path $runKey -Name 'NEXORA' -ErrorAction SilentlyContinue)) {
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
        if ($seeded -and $null -ne (Get-ItemPropertyValue -Path $runKey -Name 'NEXORA' -ErrorAction SilentlyContinue)) {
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
