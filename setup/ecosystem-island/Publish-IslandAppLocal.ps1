[CmdletBinding()]
param(
 [Parameter(Mandatory)][string]$Island,
 [Parameter(Mandatory)][string]$Runtime,
 [Parameter(Mandatory)][string]$First,
 [Parameter(Mandatory)][string]$Final,
 [Parameter(Mandatory)][string]$Manifest
)
$ErrorActionPreference='Stop'
function Checked([string]$Tool,[string[]]$Arguments){ & $Tool @Arguments; if($LASTEXITCODE){throw "$Tool exited $LASTEXITCODE"} }
$root=(Resolve-Path "$PSScriptRoot/../..").Path
$Island=(Resolve-Path $Island).Path
$Runtime=(Resolve-Path $Runtime).Path
foreach($path in $First,$Final,$Manifest){if(Test-Path -LiteralPath $path){throw "Expected clean output path: $path"}}
$sha=(Get-FileHash -LiteralPath $Island -Algorithm SHA256).Hash.ToLowerInvariant()
$runtimeSha=(Get-FileHash -LiteralPath $Runtime -Algorithm SHA256).Hash.ToLowerInvariant()
$publish=@('publish','-c','Release','-r','win-x64','--self-contained','true','-m:1','--disable-build-servers','-warnaserror','-p:DebugType=none','-p:DebugSymbols=false','-p:PublishSingleFile=false',"-p:NexoraIslandFile=$Island","-p:NexoraIslandSha256=$sha","-p:NexoraRuntimeHostFile=$Runtime","-p:NexoraRuntimeHostSha256=$runtimeSha","$root/src/Nexora.App/Nexora.App.csproj")
$generator="$root/setup/native-pilot-bench/v18_app_local_manifest.py"
Checked dotnet ($publish+@('-o',$First))
Checked python @($generator,'write',$First,$Manifest)
$pin=(Get-FileHash -LiteralPath $Manifest -Algorithm SHA256).Hash.ToLowerInvariant()
Checked dotnet ($publish+@('-o',$Final,"-p:NexoraPortableRuntimeManifest=$Manifest","-p:NexoraPortableRuntimeSha256=$pin"))
try { Checked python @($generator,'verify',$Final,$Manifest) } catch {
    $observed="$Manifest.final-observed"
    Checked python @($generator,'write',$Final,$observed)
    Compare-Object (Get-Content -LiteralPath $Manifest) (Get-Content -LiteralPath $observed) | ForEach-Object { Write-Host ('Closure difference '+$_.SideIndicator+' '+$_.InputObject) }
    throw
}
if((Get-FileHash -LiteralPath "$Final/nexora-app-local.sha256").Hash.ToLowerInvariant() -cne $pin -or
   (Get-FileHash -LiteralPath "$Final/island/nexora-host.exe").Hash.ToLowerInvariant() -cne $sha -or
   (Get-FileHash -LiteralPath "$Final/native-runtime/nexora-host.exe").Hash.ToLowerInvariant() -cne $runtimeSha){throw 'Final package pin drift'}
Write-Host "Island app-local manifest $pin; Island $sha; Runtime $runtimeSha"
