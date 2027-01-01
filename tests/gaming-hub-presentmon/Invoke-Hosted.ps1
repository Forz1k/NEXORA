# Only disposable GitHub-hosted runner; never install/alter a dependency on someone's PC.
[CmdletBinding()]param([switch]$LongQualification,[switch]$GuardedQualification,[switch]$V2MetricsQualification)
$ErrorActionPreference='Stop'
if(!$IsWindows -or $env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or [string]::IsNullOrWhiteSpace($env:RUNNER_TEMP)){throw 'Hosted Windows only'}
$root=(Resolve-Path "$PSScriptRoot/../..").Path
$work=Join-Path $env:RUNNER_TEMP ('nexora-gaming-dxgi-'+[guid]::NewGuid().ToString('N'))
$folder=Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'NEXORA-PresentMon'
$asset='PresentMon-2.6.1-x64.exe'
$sha='809c339627136cb618b1c702a330045614d90bed42a9a4c74f0d817d8142845a'
$expected=Join-Path $folder $asset
$owned=$false
function ConfirmExact($path) {
  $f=Get-Item -LiteralPath $path
  return $f.Length -eq 980320 -and !($f.Attributes -band [IO.FileAttributes]::ReparsePoint) -and (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ieq $sha
}
. (Join-Path $PSScriptRoot 'Trace-ReadOnly.ps1')
function AssertNoCollectors {
  $ps=@(Get-Process -Name 'PresentMon-2.6.1-x64' -ErrorAction SilentlyContinue)
  if($ps.Count){throw 'A collector is already active or did not terminate. No foreign process was killed.'}
  $audit=Get-ProjectLoggers
  if(!$audit.success -or $audit.project_count -ne 0){throw ("Unconfirmed global visible logger pre/postcondition: "+($audit|ConvertTo-Json -Compress))}
}
[void][IO.Directory]::CreateDirectory($work)
if(Test-Path -LiteralPath $folder){throw 'Tool directory already exists; no files modified.'}
AssertNoCollectors
try {
  $vendor=Join-Path $work $asset
  Invoke-WebRequest "https://github.com/GameTechDev/PresentMon/releases/download/v2.6.1/$asset" -OutFile $vendor -TimeoutSec 45
  if(!(ConfirmExact $vendor)){throw 'Official upstream bytes do not match pin'}
  # The runner image provides this protected location. No group membership, global ACL, OS policy,
  # signing policy, or product token is changed to force a datapoint. Scope is ephemeral.
  [void](New-Item -ItemType Directory -Path $folder);$owned=$true
  # Provision only this newly-created directory as an administrator-owned optional tool folder.
  # Preserve inherited permissions; never grant a permission, change its parent or modify an existing directory.
  $acl=Get-Acl -LiteralPath $folder
  $acl.SetOwner([System.Security.Principal.SecurityIdentifier]::new('S-1-5-32-544'))
  Set-Acl -LiteralPath $folder -AclObject $acl
  Copy-Item -LiteralPath $vendor -Destination $expected
  if(!(ConfirmExact $expected)){throw 'Private provisioning failed'}
  $signature=Get-AuthenticodeSignature -LiteralPath $expected
  Write-Host "Provider SHA256=$sha bytes=980320; Authenticode=$($signature.Status); signer=$($signature.SignerCertificate.Subject)"
  $vswhere=Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
  $vs=& $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
  if(!$vs){throw 'MSVC not available'}
  $vc=Join-Path $vs 'VC/Auxiliary/Build/vcvars64.bat'
  $cpp=Join-Path $PSScriptRoot 'renderer.cpp';$renderer=Join-Path $work 'NexoraSyntheticPresent.exe'
  $bat=Join-Path $work 'compile.cmd'
  $extra=if($V2MetricsQualification){'/DNX_GH_V2_OWN_QA'}else{''}
  "@echo off`r`ncall `"$vc`" >nul || exit /b 1`r`ncl /nologo /W4 /WX /O2 /EHsc /std:c++17 /DUNICODE /D_UNICODE $extra `"$cpp`" /Fe:`"$renderer`" /link /SUBSYSTEM:WINDOWS d3d11.lib user32.lib dxgi.lib" | Set-Content -Encoding ascii -LiteralPath $bat
  Push-Location $work
  try {& $env:ComSpec /d /c $bat;if($LASTEXITCODE -ne 0){throw 'Synthetic D3D11 renderer compilation failed'}}finally{Pop-Location}
  if($V2MetricsQualification){
    if($LongQualification -or $GuardedQualification){throw 'Ambiguous fixture scope'}
    & (Join-Path $PSScriptRoot '../gaming-hub-source-metrics-v2/Invoke-V2Metrics.ps1') -Renderer $renderer -Signature ($signature.Status.ToString())
    return
  }
  if($GuardedQualification){if($LongQualification){throw "Ambiguous scope"};& (Join-Path $PSScriptRoot 'Invoke-OrdinaryGuard.ps1') -Renderer $renderer;return}
  if($LongQualification){& (Join-Path $PSScriptRoot 'Invoke-LongScope.ps1') -Renderer $renderer;return}
  $project=Join-Path $PSScriptRoot 'HubFrameProbe.csproj'
  dotnet build $project -c Release --nologo -warnaserror
  if($LASTEXITCODE -ne 0){throw 'Hosted adapter probe compilation failed'}
  dotnet run --no-build -c Release --project $project -- $work
  $code=$LASTEXITCODE
  $report=Join-Path $work 'receipt.json'
  if(Test-Path -LiteralPath $report){
    # Receipt contains only numbers/status from owned synthetic HWND. Never publish an EXE or desktop image.
    $receipt=Get-Content -Raw -LiteralPath $report | ConvertFrom-Json
    $receipt | Add-Member -NotePropertyName provider_identity -NotePropertyValue ([ordered]@{
      sha256=$sha;bytes=980320;authenticode_status=$signature.Status.ToString();signer=$signature.SignerCertificate.Subject
    })
    $receipt | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $report -Encoding utf8
    Get-Content -Raw -LiteralPath $report | Write-Host
    Copy-Item -LiteralPath $report -Destination (Join-Path $env:RUNNER_TEMP 'GamingHub-Hosted-PresentMon.json')
  }
  $raw=Join-Path $work 'intervals.json'
  if(Test-Path -LiteralPath $raw){
    $f=Get-Item -LiteralPath $raw
    if($f.Length -le 0 -or $f.Length -gt 6MB -or ($f.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Invalid receipt size or type'}
    Copy-Item -LiteralPath $raw -Destination (Join-Path $env:RUNNER_TEMP 'GamingHub-Hosted-Intervals.json')
  }
  if($code -ne 0){throw "Hosted ETW/WARP measurement NOT QUALIFIED (exit $code)"}
  python -B (Join-Path $PSScriptRoot 'verify_receipt.py') $report $raw
  if($LASTEXITCODE -ne 0){throw "Raw accepted interval reconciliation failed"}
} finally {
  if($owned -and (Test-Path -LiteralPath $expected) -and (ConfirmExact $expected)){[IO.File]::Delete($expected)}
  if($owned -and @(Get-ChildItem -LiteralPath $folder -Force).Count -eq 0){[IO.Directory]::Delete($folder,$false)}
  # Do not delete unknown contents or traverse recursively in a system directory.
  AssertNoCollectors
}
