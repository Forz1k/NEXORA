# Independent diagnostic inventory of one already owned publish/evidence tree.
# Runtime file pins/embedded identity and the original manifest generator are
# still authoritative. No path-based inventory is an OS-atomic security CAS.
function Get-NexoraIntegratedInventory {
 param([Parameter(Mandatory)][string]$Directory)
 if(![IO.Path]::IsPathFullyQualified($Directory)){throw 'Fully qualified owned package directory required.'}
 $directory=[IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($Directory))
 if($IsWindows){
  if($directory.StartsWith('\\')){throw 'Local package directory required.'}
  $drive=[IO.DriveInfo]::new([IO.Path]::GetPathRoot($directory))
  if($drive.DriveType -ne [IO.DriveType]::Fixed -or $drive.DriveFormat -cne 'NTFS'){throw 'Fixed NTFS required.'}
 }
 for($p=[IO.DirectoryInfo]::new($directory);$null -ne $p;$p=$p.Parent){
  if(!$p.Exists -or ($p.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Missing or redirected inventory ancestor.'}
 }
 $pending=[Collections.Generic.Stack[string]]::new();$pending.Push($directory)
 $files=[Collections.Generic.Dictionary[string,object]]::new([StringComparer]::Ordinal)
 $dirs=[Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
 [long]$total=0;$count=0
 while($pending.Count){foreach($item in Get-ChildItem -LiteralPath ($pending.Pop()) -Force){
  if(++$count -gt 1200 -or ($item.Attributes -band ([IO.FileAttributes]::ReparsePoint -bor [IO.FileAttributes]::Offline -bor [IO.FileAttributes]::Device))){throw 'Unexpected owned package object.'}
  $name=[IO.Path]::GetRelativePath($directory,$item.FullName).Replace('\','/')
  if($item.PSIsContainer){if(!$dirs.Add($name)){throw 'Duplicate directory.'};$pending.Push($item.FullName)}
  else{
   if($item.Length -le 0 -or $item.Length -gt 64MB -or $files.ContainsKey($name)){throw 'Unexpected package file bound or identity.'}
   $digest=(Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
   $files.Add($name,[ordered]@{bytes=$item.Length;sha256=$digest});$total+=$item.Length
   if($total -gt 768MB){throw 'Unexpected entire diagnostic inventory bound.'}
  }
 }}
 return [pscustomobject]@{files=$files;directories=$dirs;bytes=$total}
}
function Assert-NexoraIntegratedInventory($Before,$After){
 if($Before.files.Count -ne $After.files.Count -or $Before.directories.Count -ne $After.directories.Count -or $Before.bytes -ne $After.bytes -or !$Before.directories.SetEquals($After.directories)){throw 'Package tree changed during exact qualification.'}
 foreach($name in $Before.files.Keys){if(!$After.files.ContainsKey($name) -or $Before.files[$name].bytes -ne $After.files[$name].bytes -or
  $Before.files[$name].sha256 -cne $After.files[$name].sha256){throw 'Package bytes changed during exact qualification.'}}
}
function Get-NexoraIntegratedManifestMetrics {
 param([Parameter(Mandatory)]$Inventory,[Parameter(Mandatory)][string]$Manifest)
 # This independently checks the original bounded manifest against the full
 # diagnostic map, including the six exclusions that native pinning anchors
 # separately (five circular Studio leaves plus the manifest file itself).
 $excluded=@('Nexora.exe','Nexora.dll','Nexora.Core.dll','Nexora.deps.json','Nexora.runtimeconfig.json','nexora-app-local.sha256')
 foreach($name in $excluded){if(!$Inventory.files.ContainsKey($name)){throw 'Missing independently inventoried circular anchor file.'}}
 $item=Get-Item -LiteralPath $Manifest -Force
 if($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $item.Length -le 0 -or $item.Length -gt 256KB){throw 'Unexpected bounded manifest.'}
 $raw=[IO.File]::ReadAllBytes($item.FullName)
 if($raw.Length -ne $item.Length -or $raw[-1] -ne 10 -or @($raw|Where-Object {$_ -gt 127 -or $_ -eq 13}).Count){throw 'Noncanonical manifest bytes.'}
 if((Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash.ToLowerInvariant() -cne $Inventory.files['nexora-app-local.sha256'].sha256 -or $raw.Length -ne $Inventory.files['nexora-app-local.sha256'].bytes){throw 'External and payload manifest differ.'}
 $lines=[Text.Encoding]::ASCII.GetString($raw).Split("`n")
 if($lines.Length -lt 3 -or $lines[0] -cne 'NEXORA-APP-LOCAL-V1' -or $lines[-1].Length -ne 0){throw 'Invalid manifest header.'}
 $known=[Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
 [long]$bytes=0;[long]$maxLeaf=0;$previous=''
 foreach($line in $lines[1..($lines.Length-2)]){
  if($line -cnotmatch '^([a-f0-9]{64})  (\S+)$'){throw 'Invalid manifest row.'}
  $hash=$Matches[1];$name=$Matches[2]
  if($name -cin $excluded -or !$known.Add($name) -or [string]::CompareOrdinal($name,$previous) -le 0 -or !$Inventory.files.ContainsKey($name) -or
   $Inventory.files[$name].sha256 -cne $hash){throw 'Manifest row did not match exact file inventory.'}
  $previous=$name;$length=[long]$Inventory.files[$name].bytes
  if($length -le 0 -or $length -gt 64MB){throw 'Original per-file manifest bound exceeded.'}
  $bytes+=$length;$maxLeaf=[Math]::Max($maxLeaf,$length)
 }
 if($known.Count -ne $Inventory.files.Count-$excluded.Count -or $known.Count -gt 1024 -or $bytes -gt 384MB){throw 'Original manifest membership or aggregate bound not met.'}
 return [pscustomobject]@{manifestedFiles=$known.Count;manifestedBytes=$bytes;maxManifestedFileBytes=$maxLeaf;manifestFileBytes=$raw.Length}
}
