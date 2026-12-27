[CmdletBinding()]
param([Parameter(Mandatory)][string]$OutputDirectory,[string]$SourceCommit)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
# Same normal product source used by the private installer and the disposable
# source-only package proof. No hosted monitor/preview build can enter this output.
if($env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:RUNNER_OS -cne 'Windows' -or $env:GITHUB_REPOSITORY -cne 'Forz1k/NEXORA'){throw 'Exact isolated hosted build required.'}
$root=Split-Path -Parent $PSScriptRoot
$target=[IO.Path]::GetFullPath($OutputDirectory)
$temp=[IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($env:RUNNER_TEMP))
if(!$target.StartsWith($temp+'\',[StringComparison]::OrdinalIgnoreCase) -or (Test-Path -LiteralPath $target)){throw 'Fresh hosted Connect staging directory required.'}
for($p=[IO.DirectoryInfo]::new((Split-Path -Parent $target));$null -ne $p;$p=$p.Parent){
 if(!$p.Exists -or ($p.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Missing or redirected staging parent.'}
}
$project=Join-Path $root 'src/Nexora.Connect/Nexora.Connect.csproj'
$source=(& git -C $root rev-parse HEAD | Out-String).Trim()
if($LASTEXITCODE -ne 0 -or $source -cne $env:GITHUB_SHA){throw 'Exact hosted source checkout required.'}
if($SourceCommit){
 if($SourceCommit -cnotmatch '^[a-f0-9]{40}$'){throw 'Invalid source commit.'}
 $wanted=(& git -C $root rev-parse "$SourceCommit^{tree}" | Out-String).Trim()
 if($LASTEXITCODE -ne 0 -or $wanted -cne (& git -C $root rev-parse 'HEAD^{tree}'|Out-String).Trim()){throw 'Connect source tree disagrees.'}
 $source=$SourceCommit
}
& dotnet publish $project -c Release -r win-x64 --self-contained true --disable-build-servers -warnaserror -m:1 -p:PublishSingleFile=false -p:NexoraConnectHostedMonitorBuild=false -p:NexoraConnectHostedPreviewBuild=false -p:DebugType=none -p:DebugSymbols=false "-p:SourceRevisionId=$source" -o $target | Out-Host
if($LASTEXITCODE -ne 0){throw 'Normal Connect build failed.'}
foreach($name in @('Nexora.Connect.exe','Nexora.Connect.dll','Nexora.Connect.deps.json','Nexora.Connect.runtimeconfig.json','hostfxr.dll','hostpolicy.dll','coreclr.dll','QR_LICENSE.txt')){
 if(!(Test-Path -LiteralPath (Join-Path $target $name) -PathType Leaf)){throw 'Incomplete ordinary Connect package.'}
}
if(Test-Path -LiteralPath (Join-Path $target 'native-runtime')){throw 'Unexpected hosted monitor payload.'}
Write-Output 'CONNECT_STAGE=normal_self_contained_win_x64;no_hosted_lab;offline_owner_setup'
