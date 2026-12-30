[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
# Focused direct-push proof only. No installer, no artifact upload, no desktop
# overlay, no profile access; existing installer/release gates remain mandatory.
if (!$IsWindows -or ![Environment]::Is64BitProcess -or
    $env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or
    $env:RUNNER_OS -cne 'Windows' -or $env:GITHUB_REPOSITORY -cne 'Forz1k/NEXORA' -or
    $env:GITHUB_EVENT_NAME -cne 'push' -or
    ($env:GITHUB_REF -cne 'refs/heads/feature/standby-v2a-qa' -and
     $env:GITHUB_REF -cne 'refs/heads/feature/standby-v2-combined-qa')) {
    throw 'Exact isolated hosted direct push required.'
}
$event=Get-Content -LiteralPath $env:GITHUB_EVENT_PATH -Raw | ConvertFrom-Json
if ($event.repository.full_name -cne $env:GITHUB_REPOSITORY -or $event.ref -cne $env:GITHUB_REF -or
    $event.after -cne $env:GITHUB_SHA -or $event.deleted -ne $false) { throw 'Unexpected event.' }
$repo=Split-Path -Parent $PSScriptRoot
$identity=& (Join-Path $PSScriptRoot 'Get-NexoraSourceIdentity.ps1') -RepositoryRoot $repo
if ($identity.sourceCommit -cne $env:GITHUB_SHA -or $identity.testedCommit -cne $env:GITHUB_SHA -or
    $identity.sourceRelationship -cne 'direct-checkout' -or !$identity.treesEquivalent -or !$identity.sourceTreeVerifiedByCheckout) {
    throw 'Exact clean checkout required.'
}
git merge-base --is-ancestor 3c9c74f1df8a933f6da6f3fdcced724574382342 HEAD
if ($LASTEXITCODE -ne 0) { throw 'Unexpected base of StandBy candidate.' }
# The existing P2A branch retains all original restrictions. Only the exact
# combined branch additionally admits a descendant of the independently
# reviewed P2A source; no native receipt/assertion is removed.
if ($env:GITHUB_REF -ceq 'refs/heads/feature/standby-v2-combined-qa') {
    git merge-base --is-ancestor 6bd64ae4e51654e75d457cba3ec9354996d961f1 HEAD
    if ($LASTEXITCODE -ne 0 -or
        (git rev-parse '6bd64ae4e51654e75d457cba3ec9354996d961f1^{tree}').Trim() -cne 'bbb9f4231e9983839dd58aeb95a9b5a2cf5757a2' -or
        $LASTEXITCODE -ne 0) { throw 'Combined candidate lacks exact P2A ancestry.' }
}

function Checked([string]$Tool,[string[]]$Argv) {
    & $Tool @Argv | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "$Tool failed: $LASTEXITCODE" }
}
function Digest([string]$Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }
foreach ($name in @('RUSTFLAGS','CARGO_ENCODED_RUSTFLAGS','CARGO_BUILD_RUSTFLAGS','CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_RUSTFLAGS','RUSTC','RUSTC_WRAPPER','RUSTC_WORKSPACE_WRAPPER','NEXORA_V18_APP_LOCAL_ARTIFACT')) {
    if ([Environment]::GetEnvironmentVariable($name)) { throw 'Unexpected compiler or artifact override.' }
}
$local=[Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
if ((Test-Path -LiteralPath (Join-Path $local 'NEXORA')) -or
    (Test-Path -LiteralPath (Join-Path $local 'Programs/NEXORA')) -or
    @(Get-Process -Name Nexora,nexora-host,Nexora.Connect -ErrorAction SilentlyContinue).Count) { throw 'Not an unused hosted profile.' }
$OutputDirectory=Join-Path $env:RUNNER_TEMP ('nexora-standby-p2a-'+[Guid]::NewGuid().ToString('N'))
if (Test-Path -LiteralPath $OutputDirectory) { throw 'Fresh owned scratch required.' }
[void](New-Item -ItemType Directory -Path $OutputDirectory)
$logs=Join-Path $OutputDirectory 'logs';[void](New-Item -ItemType Directory -Path $logs)
$project=Join-Path $repo 'src/Nexora.App/Nexora.App.csproj'
$publish=Join-Path $OutputDirectory 'notice-source'
$sourceCommit=$identity.sourceCommit;$sourceTree=$identity.sourceTree
$version='1.100.1';$triple='x86_64-pc-windows-msvc'
$cargoTarget=Join-Path $OutputDirectory 'cargo'
$env:NEXORA_SOURCE_COMMIT=$sourceCommit
Set-Location $repo
try {
    Checked rustup @('toolchain','install',$version,'--profile','minimal')
    Checked rustup @('component','add','--toolchain',$version,'rust-src')
    $compiler=(& rustc "+$version" -Vv | Out-String)
    if ($LASTEXITCODE -ne 0 -or $compiler -notmatch '(?m)^release: 1\.100\.1\s*$' -or
        $compiler -notmatch '(?m)^host: x86_64-pc-windows-msvc\s*$') { throw 'Unexpected Rust compiler.' }
    $sysroot=(& rustc "+$version" --print sysroot|Out-String).Trim()
    if ($LASTEXITCODE -ne 0 -or ![IO.Path]::IsPathFullyQualified($sysroot)) { throw 'Unexpected compiler sysroot.' }
    $common=@('--manifest-path',(Join-Path $repo 'native/Cargo.toml'),'--target-dir',$cargoTarget,'--target',$triple,
        '--release','--offline','--locked','--no-default-features','-p','nexora-host','-p','nexora-native-ffi')
    try {
        $env:CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_RUSTFLAGS='-C target-feature=+crt-static -D warnings'
        Checked cargo (@("+$version",'test')+$common)
        Checked cargo (@("+$version",'build')+$common)
    } finally { Remove-Item Env:CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_RUSTFLAGS -ErrorAction SilentlyContinue }
    $hostExe=Join-Path $cargoTarget "$triple/release/nexora-host.exe"
    $ffi=Join-Path $cargoTarget "$triple/release/nexora_native_ffi.dll"
    Checked python @('-B',(Join-Path $PSScriptRoot 'verify_product_ffi.py'),$ffi)
    $hostHash=Digest $hostExe;$ffiHash=Digest $ffi
    Write-Host "STANDBY_P2A_NATIVE_WINDOWS=PASS commit=$sourceCommit tree=$sourceTree host=$hostHash ffi=$ffiHash"
    # Same exact .NET runtime-pack legal-notice resolution as verify-windows.ps1.
    # This preliminary publish is temporary and never distributed.
    Checked dotnet @('publish',$project,'-c','Release','-r','win-x64','--self-contained','true',
        '--disable-build-servers','-m:1','-warnaserror','-o',$publish)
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
        $packRoot = $pack['PackageDirectory']
        if ([string]::IsNullOrWhiteSpace($packRoot)) {
            # For a bundled apphost, walk from its resolved file to its SDK pack root.
            $packRoot = $pack['Path']
            if ([string]::IsNullOrWhiteSpace($packRoot)) { throw "Cannot locate SDK pack $packId." }
            if ($pack['PathInPackage']) {
                foreach ($segment in ($pack['PathInPackage'] -split '[\\/]')) {
                    $packRoot = Split-Path -Parent $packRoot
                }
            }
        }
        $noticeTarget = Join-Path $notices "$packId-$($pack.NuGetPackageVersion)"
        New-Item -ItemType Directory -Path $noticeTarget -Force | Out-Null
        if ($packId -eq 'Microsoft.NETCore.App.Host.win-x64' -and !(Test-Path -LiteralPath (Join-Path $packRoot 'LICENSE.TXT') -PathType Leaf)) {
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
                    [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $noticeTarget $legalFile), $false)
                }
            } finally { $zip.Dispose() }
            continue
        }
        foreach ($file in $packs[$packId]) {
            $entry = Join-Path $packRoot $file
            if (!(Test-Path -LiteralPath $entry -PathType Leaf)) { throw "Required legal file '$file' not found in '$packId'." }
            Copy-Item -LiteralPath $entry -Destination $noticeTarget
        }
        foreach ($file in @(Get-ChildItem -LiteralPath $packRoot -File | Where-Object { $_.Name -match '^THIRD[ -]?PARTY[ -]?NOTICES(\.TXT)?$' })) {
            if ($file.Name -notin $packs[$packId]) { Copy-Item -LiteralPath $file.FullName -Destination $noticeTarget }
        }
    }
    Copy-Item -LiteralPath 'THIRD_PARTY_NOTICES.md' -Destination $notices


    Checked python @('-B',(Join-Path $PSScriptRoot 'stage_rust_notices.py'),$sysroot,(Join-Path $notices 'rust-1.100.1'))
    # Existing app-local two-pass publish, pinned manifest and exact owned-child
    # positive/negative, generation and terminal-exit checks. The added inert
    # StandBy transitions are now part of the exact native qa() function.
    & (Join-Path $PSScriptRoot 'native-pilot-bench/Test-NexoraV18AppLocalTray.ps1') -Application $project -NativeHost $hostExe -NativeDll $ffi -BuildParent $OutputDirectory -PublishedNotices $notices -LogDirectory $logs -SourceCommit $sourceCommit -SourceTree $sourceTree
    $transport=Get-Content -Raw -LiteralPath (Join-Path $logs 'native-v20-desktop-control.json') | ConvertFrom-Json
    $package=Get-Content -Raw -LiteralPath (Join-Path $logs 'native-v18-app-local-verdict.json') | ConvertFrom-Json
    $inventory=Get-Content -Raw -LiteralPath (Join-Path $logs 'native-v19-app-local-inventory.json') | ConvertFrom-Json
    $proof=Get-Content -Raw -LiteralPath (Join-Path $logs 'native-v18-app-local-positive.json') | ConvertFrom-Json
    if ($transport.status -cne 'WINDOWS_VM_QA_PASSED' -or $transport.sourceCommit -cne $sourceCommit -or
        $transport.sourceTree -cne $sourceTree -or !$transport.stop -or !$transport.eof -or !$transport.malformedFrameRejected -or
        !$transport.ownedJobRevocation -or $transport.physicalAcceptance -ne $false -or
        $package.status -cne 'WINDOWS_VM_QA_PASSED' -or $package.sourceCommit -cne $sourceCommit -or
        $package.sourceTree -cne $sourceTree -or $package.manifestSha256 -cnotmatch '^[a-f0-9]{64}$' -or
        $inventory.sourceCommit -cne $sourceCommit -or $inventory.sourceTree -cne $sourceTree -or
        $inventory.manifestSha256 -cne $package.manifestSha256 -or
        $inventory.files.'native-runtime/nexora-host.exe' -cne $hostHash -or
        $inventory.files.'native-pilot/nexora_native_ffi.dll' -cne $ffiHash -or
        $inventory.files.'Nexora.exe' -cne $package.appHostSha256 -or
        $inventory.files.'Nexora.dll' -cne $package.studioSha256 -or
        $proof.status -cne 'EXITED' -or $proof.exitCode -ne 0 -or $proof.stderr.Trim()) { throw 'Exact app-local receipt verification failed.' }
    if ((Digest $hostExe) -cne $hostHash -or (Digest $ffi) -cne $ffiHash -or
        @(Get-Process -Name Nexora,nexora-host,Nexora.Connect -ErrorAction SilentlyContinue).Count -or
        (Test-Path -LiteralPath (Join-Path $local 'NEXORA'))) { throw 'Fixture did not leave virgin profile and exact binary state.' }
    $again=& (Join-Path $PSScriptRoot 'Get-NexoraSourceIdentity.ps1') -RepositoryRoot $repo
    if ($again.sourceCommit -cne $sourceCommit -or $again.sourceTree -cne $sourceTree) { throw 'Source drift.' }
    Write-Host "STANDBY_P2A_OWNED_TRANSPORT=PASS commit=$sourceCommit tree=$sourceTree manifest=$($package.manifestSha256) host=$hostHash ffi=$ffiHash app=$($package.appHostSha256) studio=$($package.studioSha256) exit=0 tests=legacy,standby-arm-start,standby-disarm-apply,standby-stop,standby-apply-arm-denied"
    Write-Host 'STANDBY_P2A_LIVE_CLOSED_STUDIO=NOT_RUN STANDBY_P2A_PHYSICAL=NOT_RUN STANDBY_INSTALLER=NOT_RUN STANDBY_NOTIFICATION_LISTENER=NOT_RUN'
} finally {
    Remove-Item Env:NEXORA_SOURCE_COMMIT -ErrorAction SilentlyContinue
    # Only an owned, random scratch directory under the hosted runner temp.
    Remove-Item -LiteralPath $OutputDirectory -Recurse -Force
}
