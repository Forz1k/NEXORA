# Private installer acceptance: operations are allowed ONLY on self-created synthetic profiles.
# These routines never enumerate or copy a real user's profile.
Set-StrictMode -Version Latest
$script:RcLeaves=@('settings.json','desktop-widgets-v1.json','desktop-widgets-v19-rollback.json','widget-board.json')
function Assert-RcDirectory([string]$path){
  $node=Get-Item -LiteralPath $path -Force -ErrorAction Stop
  if (!$node.PSIsContainer -or ($node.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Not a plain directory.'}
}
function Get-RcProfileDigests([string]$root){
  Assert-RcDirectory $root
  $seen=@{}
  foreach($node in @(Get-ChildItem -LiteralPath $root -Force)){
    if ($script:RcLeaves -cnotcontains $node.Name -or $node.PSIsContainer -or ($node.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $node.Length -gt 262144){throw 'Refusing unrecognized contents in disposable fixture.'}
    $seen[$node.Name]=(Get-FileHash -LiteralPath $node.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
  }
  if (!$seen.ContainsKey('desktop-widgets-v1.json')){throw 'An existing nonempty fixture layout is required.'}
  return $seen
}
function Test-RcExactMap($a,$b){
  if ($a.Count -ne $b.Count){return $false}
  foreach($key in $a.Keys){ if (!$b.ContainsKey($key) -or $b[$key] -cne $a[$key]){return $false} }
  return $true
}
function Save-RcProfileCheckpoint([string]$source,[string]$newDirectory,$expected){
  if (!(Test-RcExactMap (Get-RcProfileDigests $source) $expected)){throw 'The original synthetic profile changed.'}
  if (Test-Path -LiteralPath $newDirectory){throw 'Snapshot destination already exists.'}
  $parent=[IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($newDirectory));Assert-RcDirectory $parent
  $staged=Join-Path $parent ('.nexora-owned-checkpoint-'+[guid]::NewGuid().ToString('N'))
  [void](New-Item -ItemType Directory -Path $staged -ErrorAction Stop)
  # No overwrite; publish only once every copied byte is validated. Preserve incomplete stage on failure.
  foreach($leaf in $expected.Keys){[IO.File]::Copy((Join-Path $source $leaf),(Join-Path $staged $leaf),$false)}
  if (!(Test-RcExactMap (Get-RcProfileDigests $staged) $expected) -or !(Test-RcExactMap (Get-RcProfileDigests $source) $expected)){throw 'Profile checkpoint did not match its original.'}
  [IO.Directory]::Move($staged,$newDirectory)
}
function Restore-RcFixtureWithoutLoss([string]$active,[string]$saved,[string]$keepModern,$oldMap,$modernMap){
  if (!(Test-RcExactMap (Get-RcProfileDigests $saved) $oldMap) -or !(Test-RcExactMap (Get-RcProfileDigests $active) $modernMap)){
    throw 'The profile or baseline was independently changed; nothing restored.'
  }
  if (Test-Path -LiteralPath $keepModern){throw 'Prior history already exists; choose a fresh retained path.'}
  $parent=[IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($active));Assert-RcDirectory $parent
  $moveTo=[IO.Path]::GetFullPath($keepModern)
  if (![string]::Equals($parent,[IO.Path]::GetDirectoryName($moveTo),[StringComparison]::OrdinalIgnoreCase)){throw 'Retain the modern profile by an atomic same-parent rename.'}
  $next=Join-Path $parent ('.nexora-owned-restore-'+[guid]::NewGuid().ToString('N'))
  Save-RcProfileCheckpoint $saved $next $oldMap
  if (!(Test-RcExactMap (Get-RcProfileDigests $active) $modernMap)){throw 'Active synthetic profile changed.'}
  # No clobber: never overwrite newer user data. Previous active state and saved originals both survive.
  [IO.Directory]::Move($active,$moveTo)
  try {[IO.Directory]::Move($next,$active)} catch {
    if (!(Test-Path -LiteralPath $active)){[IO.Directory]::Move($moveTo,$active)}
    throw
  }
  if (!(Test-RcExactMap (Get-RcProfileDigests $active) $oldMap) -or !(Test-RcExactMap (Get-RcProfileDigests $moveTo) $modernMap)){throw 'Post-restore content mismatch.'}
}
