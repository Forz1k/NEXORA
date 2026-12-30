[CmdletBinding()]
param([Parameter(Mandatory)][string]$BaselineSetup,[Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{64}$')][string]$BaselineSha256,
 [Parameter(Mandatory)][string]$ReleaseDirectory,[Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{64}$')][string]$ExpectedRcSha256,
 [Parameter(Mandatory)][string]$Evidence,[switch]$DisposableWin10Client)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT -or ![Environment]::Is64BitProcess){throw 'Windows x64 required.'}
$os=Get-CimInstance Win32_OperatingSystem -ErrorAction Stop
if ($DisposableWin10Client){
 $identity=[Security.Principal.WindowsIdentity]::GetCurrent()
 if ([int]$os.ProductType -ne 1 -or [int]$os.BuildNumber -ne 19045 -or ![Environment]::UserInteractive -or
  [Security.Principal.WindowsPrincipal]::new($identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){throw 'Only a disposable, interactive, unelevated Windows 10 22H2 x64 test account.'}
 $machine=(Get-CimInstance Win32_ComputerSystem -ErrorAction Stop)
 $eligibleVm=($machine.Manufacturer -eq 'Microsoft Corporation' -and $machine.Model -eq 'Virtual Machine') -or
  ($machine.Manufacturer -eq 'VMware, Inc.' -and $machine.Model -eq 'VMware Virtual Platform') -or
  ($machine.Manufacturer -in @('innotek GmbH','Oracle Corporation') -and $machine.Model -eq 'VirtualBox')
 $expectedLabAccount=[Environment]::MachineName+'\NexoraQALab'
 if (!$eligibleVm -or ![string]::Equals($identity.Name,$expectedLabAccount,[StringComparison]::OrdinalIgnoreCase)){throw 'Only a separately provisioned disposable VM using its local NexoraQALab account is supported. Never use an owner account.'}
 $kind='windows10-disposable-client'
} elseif ($env:GITHUB_ACTIONS -ceq 'true' -and $env:RUNNER_ENVIRONMENT -ceq 'github-hosted' -and $env:RUNNER_OS -ceq 'Windows') {
 . (Join-Path $PSScriptRoot 'NexoraPrivateInstallerEvent.ps1')
 Assert-NexoraPrivateInstallerEvent
 $kind='windows-hosted-server'
}
else {throw 'Never use the owner account. Provision a separate disposable client and explicitly select it.'}
. (Join-Path $PSScriptRoot 'NexoraPrivateProfileCheckpoint.ps1')
function Get-Digest([string]$p){(Get-FileHash -LiteralPath $p -Algorithm SHA256).Hash.ToLowerInvariant()}
$baseline=(Resolve-Path -LiteralPath $BaselineSetup).ProviderPath
$delivery=(Resolve-Path -LiteralPath $ReleaseDirectory).ProviderPath
$proof=Get-Content -Raw -LiteralPath (Join-Path $delivery 'BUILD_PROVENANCE.json')|ConvertFrom-Json
if ($proof.schema -cne 'nexora.per-user-installer.v23' -or $proof.nativeTarget -cne 'x86_64-pc-windows-msvc' -or @($proof.nativeFeatures).Count -ne 0 -or $proof.crtStatic -ne $true -or $proof.sourceCommit -cnotmatch '^[0-9a-f]{40}$' -or $proof.appLocalManifest -cnotmatch '^[0-9a-f]{64}$' -or $proof.sourceTree -cne $proof.testedMergeTree -or $proof.installer -cnotmatch '^NEXORA-[0-9]+\.[0-9]+\.[0-9]+-win-x64-setup\.exe$' -or $proof.payloadRelativeDirectory -cne ('packages/'+$proof.sourceCommit+'-'+$proof.appLocalManifest.Substring(0,12))){throw 'Malformed RC provenance.'}
if($kind -ceq 'windows-hosted-server' -and $env:GITHUB_REF -ceq 'refs/heads/feature/island2-private-installer' -and $proof.PSObject.Properties.Name -cnotcontains 'islandExeSha256'){throw 'Island proof required in exact private lane.'}
$setup=Join-Path $delivery $proof.installer
if ((Get-Digest $setup) -cne $ExpectedRcSha256 -or $proof.installerSha256 -cne $ExpectedRcSha256 -or (Get-Digest $baseline) -cne $BaselineSha256 -or $BaselineSha256 -ceq $ExpectedRcSha256){throw 'Both installers must be independently pinned and different.'}
$local=[Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData);if (![IO.Path]::IsPathRooted($local) -or [string]::IsNullOrWhiteSpace($local)){throw 'Unknown profile root.'}
$installed=[IO.Path]::GetFullPath((Join-Path $Evidence 'installed'));$profile=Join-Path $local 'NEXORA'
$reg='HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\NEXORA-Desktop-PerUser_is1'
$link=Join-Path ([Environment]::GetFolderPath('Programs')) 'NEXORA.lnk'
$startup='HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
function StartedAtLogin{
 $prop=Get-ItemProperty -LiteralPath $startup -ErrorAction SilentlyContinue
 return $null -ne $prop -and $prop.PSObject.Properties.Name -contains 'NEXORA'
}
foreach($p in @($reg,$link,$Evidence,$profile,(Join-Path $local 'Programs\NEXORA'))){if (Test-Path -LiteralPath $p){throw 'Refusing existing NEXORA state or reused evidence directory.'}}
if ((StartedAtLogin) -or @(Get-Process -Name Nexora,nexora-host,Nexora.Connect -ErrorAction SilentlyContinue).Count){throw 'Existing process or startup flag. No changes made.'}
[void](New-Item -ItemType Directory -Path $Evidence)
$receipt=[ordered]@{schema='nexora.installed-migration.v1';environment=$kind;osBuild=$os.BuildNumber;source=$proof.sourceCommit;tree=$proof.sourceTree;rcSetupSha256=$ExpectedRcSha256;baselineSetupSha256=$BaselineSha256;steps=[Collections.Generic.List[string]]::new();result='INCOMPLETE';physicalAcceptance=$false}
function Record-Step([string]$step){$receipt.steps.Add($step);$receipt|ConvertTo-Json -Depth 6|Set-Content -LiteralPath (Join-Path $Evidence 'migration.json') -Encoding UTF8}
function RunOwned([string]$exe,[string]$arguments,[string]$logName,[switch]$ExpectNonzero){
 $own=Start-Process -FilePath $exe -ArgumentList $arguments -PassThru
 try {
  if (!$own.WaitForExit(150000)){$own.Kill();throw ('Owned child timed out: '+$logName)}
  if (($own.ExitCode -ne 0) -ne $ExpectNonzero.IsPresent){throw ('Unexpected '+$logName+' exit code '+$own.ExitCode)}
 }finally{$own.Dispose()}
}
function AssertOwnedRegistration{
 $row=Get-ItemProperty -LiteralPath $reg
 if (![string]::Equals($row.InstallLocation.TrimEnd('\'),$installed,[StringComparison]::OrdinalIgnoreCase)){throw 'Installation not owned by disposable scenario.'}
}
function ShortcutTarget{
 $shell=New-Object -ComObject WScript.Shell
 try {$item=$shell.CreateShortcut($link);try{return $item.TargetPath}finally{[void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($item)}}
 finally{[void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell)}
}
function Install-One([string]$exe,[string]$name,[switch]$ExpectNonzero){
 $log=Join-Path $Evidence ($name+'.log')
 RunOwned $exe ('/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOCLOSEAPPLICATIONS /DIR="{0}" /LOG="{1}"' -f $installed,$log) $name -ExpectNonzero:$ExpectNonzero
 if ($ExpectNonzero -and !(Select-String -Quiet -SimpleMatch -LiteralPath $log -Pattern 'Install blocked: a NEXORA recovery record is still pending.')){throw 'Wrong rejection reason.'}
 AssertOwnedRegistration
}
function Remove-Owned([string]$name){
 AssertOwnedRegistration
 $un=Join-Path $installed 'unins000.exe';$log=Join-Path $Evidence ($name+'.log')
 RunOwned $un ('/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG="{0}"' -f $log) $name
 $deadline=[DateTime]::UtcNow.AddSeconds(25)
 while ((Test-Path -LiteralPath $installed) -and [DateTime]::UtcNow -lt $deadline){Start-Sleep -Milliseconds 250}
 if ((Test-Path -LiteralPath $reg) -or (Test-Path -LiteralPath $link) -or (Test-Path -LiteralPath $installed)){throw 'Uninstall left the installed program, registration or shortcut.'}
}
function Smoke([string]$target,[string]$name){
 $dir=Join-Path $Evidence $name
 RunOwned $target ('--smoke-test --data-dir "{0}"' -f $dir) $name
 $png=Join-Path $dir 'smoke-window.png'
 if (!(Test-Path -LiteralPath $png) -or [BitConverter]::ToString([IO.File]::ReadAllBytes($png),0,8) -cne '89-50-4E-47-0D-0A-1A-0A'){throw 'Installed WPF smoke receipt absent.'}
}
function CheckNoRuntime{
 if ((StartedAtLogin) -or @(Get-Process -Name Nexora,nexora-host,Nexora.Connect -ErrorAction SilentlyContinue).Count){throw 'Unexpected remaining NEXORA process or startup registration.'}
}
$legacy=Join-Path $installed 'Nexora.exe';$slot=Join-Path $installed $proof.payloadRelativeDirectory;$rcExe=Join-Path $slot 'Nexora.exe'
try {
 Record-Step 'preconditions'
 Install-One $baseline '01-baseline';$legacyHash=Get-Digest $legacy
 if ((ShortcutTarget) -ine $legacy){throw 'Incorrect baseline shortcut.'}
 CheckNoRuntime;Record-Step 'baseline-installed'
 [void](New-Item -ItemType Directory -Path $profile)
 $layout=Join-Path $profile 'desktop-widgets-v1.json'
 $v19='[{"Kind":"clock","Display":"test-QHD","X":11,"Y":47,"Scale":125,"Locked":true}]'
 [IO.File]::WriteAllText($layout,$v19)
 [IO.File]::WriteAllText((Join-Path $profile 'settings.json'),'{"schema":1,"theme":"Dark"}')
 $before=Get-RcProfileDigests $profile
 $saved=Join-Path $Evidence 'synthetic-baseline-profile';Save-RcProfileCheckpoint $profile $saved $before
 Record-Step 'nonempty-synthetic-checkpoint'
 $pendingDir=Join-Path $profile 'wallpaper-rollback';[void](New-Item -ItemType Directory -Path $pendingDir)
 $pending=Join-Path $pendingDir 'wallpaper-undo.json';[IO.File]::WriteAllText($pending,'synthetic pending marker')
 Install-One $setup '02-blocked-before-write' -ExpectNonzero
 if ((Get-Digest $legacy) -cne $legacyHash -or (ShortcutTarget) -ine $legacy -or !(Test-Path -LiteralPath $pending) -or (Test-Path -LiteralPath $slot)){throw 'Baseline changed on refused update.'}
 [IO.File]::Delete($pending);[IO.Directory]::Delete($pendingDir)
 if (!(Test-RcExactMap (Get-RcProfileDigests $profile) $before)){throw 'Refused update changed profile.'}
 Record-Step 'failed-precondition-left-old-install-and-data-intact'
 Install-One $setup '03-upgrade'
 if ((ShortcutTarget) -ine $rcExe -or (Get-Digest $rcExe) -cne $proof.files.'Nexora.exe' -or (Get-Digest (Join-Path $slot 'nexora-app-local.sha256')) -cne $proof.appLocalManifest){throw 'Installed shortcut or payload differs.'}
 $seen=@{}
 foreach($file in @(Get-ChildItem -LiteralPath $slot -Recurse -File)){
  $rel=$file.FullName.Substring($slot.Length+1).Replace('\','/')
  $expected=$proof.files.PSObject.Properties[$rel]
  if (!$expected -or (Get-Digest $file.FullName) -cne $expected.Value){throw 'Installed payload mismatch.'}
  $seen[$rel]=1
 }
 if ($seen.Count -ne @($proof.files.PSObject.Properties).Count){throw 'Installed payload incomplete.'}
 CheckNoRuntime
 if (!(Test-RcExactMap (Get-RcProfileDigests $profile) $before)){throw 'Updater edited settings or opt-ins.'}
 Smoke (ShortcutTarget) 'upgraded-wpf-smoke';CheckNoRuntime;Record-Step 'native-payload-and-wpf-verified'
 if($proof.PSObject.Properties.Name -contains 'connectExeSha256'){
  if($proof.connectAutoStarted -ne $false -or (Get-Digest (Join-Path $slot 'connect/Nexora.Connect.exe')) -cne $proof.connectExeSha256){throw 'Installed Connect identity mismatch.'}
  CheckNoRuntime;Record-Step 'connect-exact-installed-payload-no-autostart'
  if($kind -ceq 'windows-hosted-server'){
   & (Join-Path $PSScriptRoot 'Test-NexoraConnectLaunchFixture.ps1') -StudioExe $rcExe -Packaged $true -Evidence (Join-Path $Evidence 'installed-connect')
   CheckNoRuntime;Record-Step 'installed-connect-normal-hosted-owner-setup-refusal'
  }else{Record-Step 'installed-connect-interactive-owner-acceptance-not-run'}
 }


 # Separate genuine installed native Host, no WPF Studio running. Owned inherited pipe,
 # normal low-cadence subscription; EOF is the only requested stop.
 function Assert-RuntimeRefusal([string]$program,[string]$kind,[string]$relativeHost='native-runtime/nexora-host.exe',[string]$label='host'){
  $si=[Diagnostics.ProcessStartInfo]::new()
  $si.FileName=Join-Path $slot $relativeHost;$si.Arguments='--owned-runtime-v12'
  $si.UseShellExecute=$false;$si.RedirectStandardInput=$true;$si.RedirectStandardOutput=$true;$si.CreateNoWindow=$true
  $child=[Diagnostics.Process]::Start($si)
  try {
   $generation=$child.StartTime.ToUniversalTime().ToFileTimeUtc().ToString()
   $wire=[byte[]](78,88,49,50,1,0,1,0,1,0,0,0,0,0,0,0,78,88,49,50,1,0,2,0,2,0,0,0,4,0,0,0,2,0,0,0)
   $child.StandardInput.BaseStream.Write($wire,0,$wire.Length);$child.StandardInput.BaseStream.Flush()
   $log=Join-Path $Evidence ('runtime-block-'+$(if($label -ceq 'host'){''}else{$label+'-'})+$kind+'.log')
   $argsLine=if ($kind -eq 'installer') {'/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOCLOSEAPPLICATIONS /DIR="{0}" /LOG="{1}"' -f $installed,$log} else {'/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG="{0}"' -f $log}
   $guard=Start-Process -FilePath $program -ArgumentList $argsLine -PassThru
   try {if (!$guard.WaitForExit(12000)){throw 'Installer runtime guard did not return promptly.'}}
   finally {$guard.Dispose()}
   if ($child.HasExited -or !(Select-String -Quiet -SimpleMatch -LiteralPath $log -Pattern ('NEXORA runtime check blocked '+$kind+'.')) -or !(Test-Path -LiteralPath $rcExe)){throw 'Installed native process was terminated or installer refusal was not proven.'}
   $receipt[$label+'Probe'+$kind]=[ordered]@{pid=$child.Id;generationFileTime=$generation;imageSha256=(Get-Digest $si.FileName);liveAfterRefusal=$true;mode='owned-runtime-v12, no Studio; not an interactive tray observation'}
  } finally {
   try {$child.StandardInput.Close(); if (!$child.WaitForExit(5000) -or $child.ExitCode -ne 0){throw 'Owned native child did not exit naturally on EOF.'}} finally {$child.Dispose()}
  }
 }
 Assert-RuntimeRefusal $setup 'installer'
 Assert-RuntimeRefusal (Join-Path $installed 'unins000.exe') 'uninstaller'
 if($proof.PSObject.Properties.Name -contains 'islandExeSha256'){
  if($proof.islandAutoStarted -ne $false -or @($proof.islandFeatures).Count -ne 1 -or $proof.islandFeatures[0] -cne 'gsmtc-media' -or $proof.islandExeSha256 -ceq $proof.hostSha256 -or $proof.islandLockSha256 -cnotmatch '^[a-f0-9]{64}
 # Exact installed managed image while no Host exists and the normal Studio
 # mutex is not acquired. This inert, pre-apply fixture verifies the installer's
 # process identity rule, not a physical orphaned desktop/decoder lifecycle.
 function Assert-AppImageRefusal([string]$program,[string]$kind){
  CheckNoRuntime
  $si=[Diagnostics.ProcessStartInfo]::new()
  $si.FileName=$rcExe;$si.Arguments='--qa-priority-fixture'
  $si.UseShellExecute=$false;$si.RedirectStandardInput=$true;$si.RedirectStandardOutput=$true;$si.CreateNoWindow=$true
  $child=[Diagnostics.Process]::Start($si)
  try {
   $generation=$child.StartTime.ToUniversalTime().ToFileTimeUtc().ToString()
   function NextLine {
    $pending=$child.StandardOutput.ReadLineAsync()
    if (!$pending.Wait(5000)){throw 'Installed owned app image readiness timed out.'}
    $pending.Result
   }
   if ((NextLine) -notmatch '^fixture_baseline [0-9]+ 32$' -or (NextLine) -cne 'ready'){throw 'Expected exact inert managed image, not Studio or a running game.'}
   $log=Join-Path $Evidence ('app-image-block-'+$kind+'.log')
   $argsLine=if ($kind -eq 'installer') {'/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOCLOSEAPPLICATIONS /DIR="{0}" /LOG="{1}"' -f $installed,$log} else {'/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG="{0}"' -f $log}
   $guard=Start-Process -FilePath $program -ArgumentList $argsLine -PassThru
   try {
    if (!$guard.WaitForExit(7000)){throw 'Refusal was not observed in the fixture readiness window.'}
    # Inno's process exit alone is not the refusal contract: require its exact
    # logged decision, same live child and complete byte-identical installation.
    $guardExit=$guard.ExitCode
   } finally {$guard.Dispose()}
   if ($child.HasExited -or !(Select-String -Quiet -SimpleMatch -LiteralPath $log -Pattern ('NEXORA runtime check blocked '+$kind+'.'))){throw 'App image was not protected before modification.'}
   $receipt['appImageNoHost'+$kind]=[ordered]@{pid=$child.Id;generationFileTime=$generation;imageSha256=(Get-Digest $rcExe);liveAfterRefusal=$true;guardExit=$guardExit;mode='installed image, no Studio mutex or Host; not a desktop execution test'}
  } finally {
   # Close without ever sending APPLY. The exact child returns documented refusal.
   try {$child.StandardInput.Close();if (!$child.WaitForExit(5000) -or $child.ExitCode -ne 2){throw 'Owned image did not exit naturally before apply.'}} finally {$child.Dispose()}
  }
  AssertOwnedRegistration
  if (!(Test-RcExactMap (Get-RcProfileDigests $profile) $before) -or (ShortcutTarget) -ine $rcExe){throw 'Refused operation changed the install or configuration.'}
 }
 Assert-AppImageRefusal $setup 'installer'
 Assert-AppImageRefusal (Join-Path $installed 'unins000.exe') 'uninstaller'
 $afterSlot=@(Get-ChildItem -LiteralPath $slot -Recurse -File)
 if ($afterSlot.Count -ne @($proof.files.PSObject.Properties).Count){throw 'Refusal changed installed file count.'}
 foreach ($file in $afterSlot) {
  $rel=$file.FullName.Substring($slot.Length+1).Replace('\','/')
  $expected=$proof.files.PSObject.Properties[$rel]
  if (!$expected -or (Get-Digest $file.FullName) -cne $expected.Value){throw 'Refusal changed installed payload.'}
 }
 # The existing installed tray protocol validates a registered owned icon and reconnects
 # to exactly the same host. It does not claim that a person saw the menu.
 RunOwned $rcExe '--qa-native-v15-session-tray' 'installed-native-tray'
 CheckNoRuntime;Record-Step 'native-tray-and-live-host-install-uninstall-guards'

 # Nonempty modern profile, including duplicated widget type; this is a byte retention test, not a claim about UI acceptance.
 [IO.File]::Copy($layout,(Join-Path $profile 'desktop-widgets-v19-rollback.json'),$false)
 [IO.File]::WriteAllText($layout,'[{"Kind":"clock","Display":"test-QHD","X":11,"Y":47,"Slot":1,"Panel":2,"Font":1},{"Kind":"clock","Display":"test-QHD","X":35,"Y":14,"Slot":2}]')
 $modern=Get-RcProfileDigests $profile
 Install-One $setup '04-reinstall'
 if (!(Test-RcExactMap (Get-RcProfileDigests $profile) $modern)){throw 'Reinstall changed modern data.'}
 Remove-Owned '05-uninstall';CheckNoRuntime;Record-Step 'reinstall-and-uninstall-preserved-modern'
 Install-One $baseline '06-restore-baseline-installer'
 if ((Get-Digest $legacy) -cne $legacyHash -or (ShortcutTarget) -ine $legacy){throw 'Rollback did not restore the original installed exe.'}
 $kept=Join-Path $local ('NEXORA-retained-synthetic-'+[guid]::NewGuid().ToString('N'))
 Restore-RcFixtureWithoutLoss $profile $saved $kept $before $modern
 Smoke (ShortcutTarget) 'restored-wpf-smoke';Remove-Owned '07-uninstall-restored';CheckNoRuntime
 if (!(Test-RcExactMap (Get-RcProfileDigests $profile) $before) -or !(Test-RcExactMap (Get-RcProfileDigests $kept) $modern)){throw 'Original or modern user bytes changed.'}
 Record-Step 'prior-exe-and-original-layout-restored-modern-bytes-retained'
 # No recursive deletion of active paths. Preserve evidence and both synthetic states in the disposable account.
 $receipt.result='PASSED_ISOLATED_INSTALLER_SEQUENCE';Record-Step 'completed'
} catch {$receipt.result='FAILED';Record-Step 'failed';throw}
 -or (Get-Digest (Join-Path $slot 'island/nexora-host.exe')) -cne $proof.islandExeSha256 -or (Get-Digest (Join-Path $slot 'notices/island-media/LOCKED_MEDIA_DEPENDENCIES.json')) -cne $proof.islandNoticesSha256){throw 'Installed Island identity mismatch.'}
  CheckNoRuntime
  Assert-RuntimeRefusal $setup 'installer' 'island/nexora-host.exe' 'island'
  Assert-RuntimeRefusal (Join-Path $installed 'unins000.exe') 'uninstaller' 'island/nexora-host.exe' 'island'
  CheckNoRuntime;Record-Step 'island-exact-installed-image-no-autostart-and-live-install-uninstall-refusal'
 }
 # Exact installed managed image while no Host exists and the normal Studio
 # mutex is not acquired. This inert, pre-apply fixture verifies the installer's
 # process identity rule, not a physical orphaned desktop/decoder lifecycle.
 function Assert-AppImageRefusal([string]$program,[string]$kind){
  CheckNoRuntime
  $si=[Diagnostics.ProcessStartInfo]::new()
  $si.FileName=$rcExe;$si.Arguments='--qa-priority-fixture'
  $si.UseShellExecute=$false;$si.RedirectStandardInput=$true;$si.RedirectStandardOutput=$true;$si.CreateNoWindow=$true
  $child=[Diagnostics.Process]::Start($si)
  try {
   $generation=$child.StartTime.ToUniversalTime().ToFileTimeUtc().ToString()
   function NextLine {
    $pending=$child.StandardOutput.ReadLineAsync()
    if (!$pending.Wait(5000)){throw 'Installed owned app image readiness timed out.'}
    $pending.Result
   }
   if ((NextLine) -notmatch '^fixture_baseline [0-9]+ 32$' -or (NextLine) -cne 'ready'){throw 'Expected exact inert managed image, not Studio or a running game.'}
   $log=Join-Path $Evidence ('app-image-block-'+$kind+'.log')
   $argsLine=if ($kind -eq 'installer') {'/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOCLOSEAPPLICATIONS /DIR="{0}" /LOG="{1}"' -f $installed,$log} else {'/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG="{0}"' -f $log}
   $guard=Start-Process -FilePath $program -ArgumentList $argsLine -PassThru
   try {
    if (!$guard.WaitForExit(7000)){throw 'Refusal was not observed in the fixture readiness window.'}
    # Inno's process exit alone is not the refusal contract: require its exact
    # logged decision, same live child and complete byte-identical installation.
    $guardExit=$guard.ExitCode
   } finally {$guard.Dispose()}
   if ($child.HasExited -or !(Select-String -Quiet -SimpleMatch -LiteralPath $log -Pattern ('NEXORA runtime check blocked '+$kind+'.'))){throw 'App image was not protected before modification.'}
   $receipt['appImageNoHost'+$kind]=[ordered]@{pid=$child.Id;generationFileTime=$generation;imageSha256=(Get-Digest $rcExe);liveAfterRefusal=$true;guardExit=$guardExit;mode='installed image, no Studio mutex or Host; not a desktop execution test'}
  } finally {
   # Close without ever sending APPLY. The exact child returns documented refusal.
   try {$child.StandardInput.Close();if (!$child.WaitForExit(5000) -or $child.ExitCode -ne 2){throw 'Owned image did not exit naturally before apply.'}} finally {$child.Dispose()}
  }
  AssertOwnedRegistration
  if (!(Test-RcExactMap (Get-RcProfileDigests $profile) $before) -or (ShortcutTarget) -ine $rcExe){throw 'Refused operation changed the install or configuration.'}
 }
 Assert-AppImageRefusal $setup 'installer'
 Assert-AppImageRefusal (Join-Path $installed 'unins000.exe') 'uninstaller'
 $afterSlot=@(Get-ChildItem -LiteralPath $slot -Recurse -File)
 if ($afterSlot.Count -ne @($proof.files.PSObject.Properties).Count){throw 'Refusal changed installed file count.'}
 foreach ($file in $afterSlot) {
  $rel=$file.FullName.Substring($slot.Length+1).Replace('\','/')
  $expected=$proof.files.PSObject.Properties[$rel]
  if (!$expected -or (Get-Digest $file.FullName) -cne $expected.Value){throw 'Refusal changed installed payload.'}
 }
 # The existing installed tray protocol validates a registered owned icon and reconnects
 # to exactly the same host. It does not claim that a person saw the menu.
 RunOwned $rcExe '--qa-native-v15-session-tray' 'installed-native-tray'
 CheckNoRuntime;Record-Step 'native-tray-and-live-host-install-uninstall-guards'

 # Nonempty modern profile, including duplicated widget type; this is a byte retention test, not a claim about UI acceptance.
 [IO.File]::Copy($layout,(Join-Path $profile 'desktop-widgets-v19-rollback.json'),$false)
 [IO.File]::WriteAllText($layout,'[{"Kind":"clock","Display":"test-QHD","X":11,"Y":47,"Slot":1,"Panel":2,"Font":1},{"Kind":"clock","Display":"test-QHD","X":35,"Y":14,"Slot":2}]')
 $modern=Get-RcProfileDigests $profile
 Install-One $setup '04-reinstall'
 if (!(Test-RcExactMap (Get-RcProfileDigests $profile) $modern)){throw 'Reinstall changed modern data.'}
 Remove-Owned '05-uninstall';CheckNoRuntime;Record-Step 'reinstall-and-uninstall-preserved-modern'
 Install-One $baseline '06-restore-baseline-installer'
 if ((Get-Digest $legacy) -cne $legacyHash -or (ShortcutTarget) -ine $legacy){throw 'Rollback did not restore the original installed exe.'}
 $kept=Join-Path $local ('NEXORA-retained-synthetic-'+[guid]::NewGuid().ToString('N'))
 Restore-RcFixtureWithoutLoss $profile $saved $kept $before $modern
 Smoke (ShortcutTarget) 'restored-wpf-smoke';Remove-Owned '07-uninstall-restored';CheckNoRuntime
 if (!(Test-RcExactMap (Get-RcProfileDigests $profile) $before) -or !(Test-RcExactMap (Get-RcProfileDigests $kept) $modern)){throw 'Original or modern user bytes changed.'}
 Record-Step 'prior-exe-and-original-layout-restored-modern-bytes-retained'
 # No recursive deletion of active paths. Preserve evidence and both synthetic states in the disposable account.
 $receipt.result='PASSED_ISOLATED_INSTALLER_SEQUENCE';Record-Step 'completed'
} catch {$receipt.result='FAILED';Record-Step 'failed';throw}
