# Synthetic file/manifest checks against the same diagnostic inventory code.
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'NexoraIntegratedPackageInventory.ps1')
$root=Join-Path ([IO.Path]::GetTempPath()) ('nexora-inventory-fixture-'+[Guid]::NewGuid().ToString('N'))
if(Test-Path -LiteralPath $root){throw 'Fresh fixture required.'}
[void](New-Item -ItemType Directory -Path $root)
function Check([bool]$ok,[string]$name){if(!$ok){throw "Integrated inventory fixture: $name"}}
function Deny([scriptblock]$action,[string]$name){$blocked=$false;try{& $action|Out-Null}catch{$blocked=$true};Check $blocked $name}
try{
 foreach($name in @('Nexora.exe','Nexora.dll','Nexora.Core.dll','Nexora.deps.json','Nexora.runtimeconfig.json')){[IO.File]::WriteAllText((Join-Path $root $name),$name)}
 $folder=Join-Path $root 'connect';[void](New-Item -ItemType Directory -Path $folder)
 $media=Join-Path $folder 'Nexora.Connect.exe';[IO.File]::WriteAllText($media,'synthetic-file-not-an-exe')
 $runtime=Join-Path $root 'coreclr.dll';[IO.File]::WriteAllText($runtime,'synthetic-runtime-not-a-dll')
 $manifest=Join-Path $root 'nexora-app-local.sha256'
 $rows="NEXORA-APP-LOCAL-V1`n"+((Get-FileHash $media).Hash.ToLowerInvariant()+"  connect/Nexora.Connect.exe`n")+((Get-FileHash $runtime).Hash.ToLowerInvariant()+"  coreclr.dll`n")
 [IO.File]::WriteAllText($manifest,$rows,[Text.Encoding]::ASCII)
 $before=Get-NexoraIntegratedInventory $root;$metrics=Get-NexoraIntegratedManifestMetrics $before $manifest
 Check ($before.files.Count -eq 8 -and $metrics.manifestedFiles -eq 2 -and $metrics.manifestedBytes -eq (Get-Item $media).Length+(Get-Item $runtime).Length) 'all circular anchors and manifest members included'
 Assert-NexoraIntegratedInventory $before (Get-NexoraIntegratedInventory $root)
 $legacy=Join-Path $root 'Nexora.dll';$old=[IO.File]::ReadAllBytes($legacy);[IO.File]::WriteAllText($legacy,'changed anchor')
 Deny {Assert-NexoraIntegratedInventory $before (Get-NexoraIntegratedInventory $root)} 'circular-excluded anchor drift rejected';[IO.File]::WriteAllBytes($legacy,$old)
 $old=[IO.File]::ReadAllBytes($media);[IO.File]::WriteAllText($media,'changed payload')
 Deny {Get-NexoraIntegratedManifestMetrics (Get-NexoraIntegratedInventory $root) $manifest} 'manifested content drift rejected';[IO.File]::WriteAllBytes($media,$old)
 $extra=Join-Path $root 'inert-extra.txt';[IO.File]::WriteAllText($extra,'owned')
 Deny {Get-NexoraIntegratedManifestMetrics (Get-NexoraIntegratedInventory $root) $manifest} 'unlisted leaf rejected'
 Deny {Assert-NexoraIntegratedInventory $before (Get-NexoraIntegratedInventory $root)} 'complete map notices extra leaf';[IO.File]::Delete($extra)
 $old=[IO.File]::ReadAllBytes($runtime);[IO.File]::Delete($runtime)
 Deny {Get-NexoraIntegratedManifestMetrics (Get-NexoraIntegratedInventory $root) $manifest} 'missing member rejected';[IO.File]::WriteAllBytes($runtime,$old)
 [IO.File]::WriteAllText($manifest,$rows.Replace('NEXORA-APP-LOCAL-V1','NEXORA-APP-LOCAL-V2'),[Text.Encoding]::ASCII)
 Deny {Get-NexoraIntegratedManifestMetrics (Get-NexoraIntegratedInventory $root) $manifest} 'invalid manifest header rejected'
 [IO.File]::WriteAllText($manifest,$rows,[Text.Encoding]::ASCII)
 Assert-NexoraIntegratedInventory $before (Get-NexoraIntegratedInventory $root)
 Check ((Get-NexoraIntegratedManifestMetrics (Get-NexoraIntegratedInventory $root) $manifest).manifestedFiles -eq 2) 'exact restore'
}finally{
 # This pure fixture creates only eight ordinary fixed files and one directory.
 # Refuse any unexpected redirect before deleting ONLY this owned GUID root.
 $stack=[Collections.Generic.Stack[string]]::new();$stack.Push($root);$n=0
 while($stack.Count){foreach($item in Get-ChildItem -LiteralPath ($stack.Pop()) -Force){
  if(++$n -gt 16 -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Unexpected inventory fixture; refuse cleanup.'}
  if($item.PSIsContainer){$stack.Push($item.FullName)}
 }}
 [IO.Directory]::Delete($root,$true)
 if(Test-Path -LiteralPath $root){throw 'Inventory fixture remains.'}
}
Write-Output 'NEXORA_INTEGRATED_INVENTORY_TEST=8/8;exact_byte_map_and_manifest;synthetic_only'
