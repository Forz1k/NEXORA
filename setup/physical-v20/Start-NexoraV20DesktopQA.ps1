# Verify or stage only the separately pinned V20 deployment; do not start binaries or touch Explorer.
# The private v19 stage/profile naming remains an implementation contract, not its release identity.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ProgramsZip,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{64}$')][string]$ExpectedZipSha256,
    [Parameter(Mandatory)][ValidateRange(1,805306368)][long]$ExpectedZipBytes,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{64}$')][string]$ExpectedManifestSha256,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{40}$')][string]$ExpectedCommit,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{40}$')][string]$ExpectedTree,
    [ValidateSet('Verify','Stage')][string]$Mode='Verify',
    [switch]$ConfirmStage,
    [switch]$ConfirmOwnSurfaceCapture
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
if ($ConfirmStage.IsPresent -ne ($Mode -ceq 'Stage') -or ($ConfirmOwnSurfaceCapture -and !$ConfirmStage)) {
    throw 'Select Stage explicitly; surface capture opt-in is valid only when staging the synthetic profile.'
}
$helper=Join-Path $PSScriptRoot 'NexoraPhysicalPackage.ps1'
if (!(Test-Path -LiteralPath $helper -PathType Leaf)) {
    $helper=Join-Path $PSScriptRoot '../physical-v15/NexoraPhysicalPackage.ps1'
}
. $helper
$required=@(
    'app-local/Nexora.exe','app-local/Nexora.dll','app-local/Nexora.Core.dll',
    'app-local/Nexora.deps.json','app-local/Nexora.runtimeconfig.json','app-local/nexora-app-local.sha256',
    'app-local/hostfxr.dll','app-local/hostpolicy.dll','app-local/coreclr.dll','app-local/PresentationFramework.dll',
    'app-local/native-runtime/nexora-host.exe','app-local/native-pilot/nexora_native_ffi.dll',
    'fixtures/nexora-test-pattern.mp4','fixtures/nexora-test-still.png','fixtures/SYNTHETIC_MEDIA.json',
    'BUILD_SOURCE.txt','BUILD_TREE.txt','RUNNER_EDITION.txt','BUILD_PROVENANCE.json'
)
$pin=[pscustomobject]@{
    sourceCommit=$ExpectedCommit; sourceTree=$ExpectedTree; runnerEdition=20
    runnerZipSha256=$ExpectedZipSha256; runnerManifestSha256=$ExpectedManifestSha256; runnerBytes=$ExpectedZipBytes
}
$argsMap=@{Zip=$ProgramsZip; Pin=$pin; Required=$required}
$stage=$null
if ($Mode -ceq 'Stage') {
    if ($env:OS -cne 'Windows_NT' -or ![Environment]::Is64BitProcess) { throw 'Staging requires x64 Windows.' }
    $self=[Security.Principal.WindowsIdentity]::GetCurrent()
    try {
        if ([Security.Principal.WindowsPrincipal]::new($self).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
            throw 'Open Windows PowerShell with ordinary user rights.'
        }
    } finally { $self.Dispose() }
    $tmp=[IO.Path]::GetFullPath([IO.Path]::GetTempPath())
    Assert-PhysicalRealPath $tmp
    $disk=[IO.DriveInfo]::new([IO.Path]::GetPathRoot($tmp))
    if ($disk.DriveType -ne 'Fixed' -or $disk.DriveFormat -cne 'NTFS' -or $disk.AvailableFreeSpace -lt 3GB) {
        throw 'Staging requires local fixed NTFS with 3 GiB free.'
    }
    $stage=Join-Path $tmp ('NEXORA-v19-desktop-'+[Guid]::NewGuid().ToString('N'))
    $argsMap['Stage']=$stage
}
$receipt=Test-NexoraPhysicalRunnerArchive @argsMap
if ($stage) {
    $profile=Join-Path $stage 'profile'
    if (Test-Path -LiteralPath $profile) { throw 'Package must not contain profile data.' }
    $null=[IO.Directory]::CreateDirectory($profile)
    Assert-PhysicalRealPath $profile
    function Write-OwnedFixture([string]$Name,[byte[]]$Bytes) {
        $file=[IO.File]::Open((Join-Path $profile $Name),'CreateNew','Write','None')
        try { $file.Write($Bytes,0,$Bytes.Length); $file.Flush($true) }
        finally { $file.Dispose() }
    }
    $pattern=Join-Path $stage 'fixtures/nexora-test-pattern.mp4'
    Assert-PhysicalRealPath $pattern
    $media=[IO.File]::Open($pattern,'Open','Read','Read')
    try {
        if ($media.Length -ne 2787255 -or (Get-PhysicalStreamSha $media) -cne
            '9ff82c912b22f7c610061ed32c5fa0de33e993eb30da6654a8fd13675348148f') {
            throw 'The bundled video is not the fixed synthetic V19 fixture.'
        }
        $media.Position=0
        $copy=[IO.File]::Open((Join-Path $profile 'v19-synthetic.mp4'),'CreateNew','Write','None')
        try { $media.CopyTo($copy); $copy.Flush($true) } finally { $copy.Dispose() }
    } finally { $media.Dispose() }
    $ascii=[Text.Encoding]::ASCII
    if ($ConfirmOwnSurfaceCapture) {
        Write-OwnedFixture 'v19-capture-own-surface.scope' ($ascii.GetBytes('NEXORA-V19-SYNTHETIC-SURFACE'))
    }
    # Emit an independent V20 run identity immediately before enabling the inherited profile marker.
    Write-OwnedFixture 'v20-stage-id.txt' ($ascii.GetBytes(($stage -split '\\')[-1].Substring('NEXORA-v19-desktop-'.Length)))
    Write-OwnedFixture 'v19-desktop-qa.scope' ($ascii.GetBytes('V19-SYNTHETIC-SECONDARY'))
}
[pscustomobject]@{
    schema='nexora.physical.v20.desktop-preflight'
    mode=$Mode
    status=if ($stage) {'VERIFIED_AND_STAGED'} else {'VERIFIED_NOT_STARTED'}
    sourceCommit=$receipt.source
    sourceTree=$receipt.tree
    zipSha256=$receipt.inner_sha256
    manifestSha256=$receipt.manifest_sha256
    filesVerified=$receipt.files
    binaryStarted=$false
    physicalAcceptance=$false
    ownSurfaceOptIn=[bool]$ConfirmOwnSurfaceCapture
    runId=if ($stage) { ($stage -split '\\')[-1].Substring('NEXORA-v19-desktop-'.Length) } else { $null }
    localStage=$stage
} | ConvertTo-Json -Compress
