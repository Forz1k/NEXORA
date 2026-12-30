# Disposable hosted runner only. Starts the bundled Island, reads its own window from the runner's
# screen over a test picture, and proves that a Studio look change reaches the running process.
param([Parameter(Mandatory)][string]$Exe,[Parameter(Mandatory)][string]$Out,[Parameter(Mandatory)][string]$Picture)
$ErrorActionPreference='Stop'
if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted'){throw 'Hosted runner only.'}
Add-Type -AssemblyName System.Drawing,System.Windows.Forms
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class Live {
 [StructLayout(LayoutKind.Sequential)] public struct R { public int L,T,Rt,B; }
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern IntPtr FindWindowW(string c,string n);
 [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr w,out R r);
 [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr w,out uint pid);
 [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr w,uint m,IntPtr a,IntPtr b);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern uint RegisterWindowMessageW(string n);
 [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);
 [DllImport("user32.dll")] public static extern bool SetCursorPos(int x,int y);
 [DllImport("user32.dll")] public static extern int GetGuiResources(IntPtr p,int f);
 [DllImport("user32.dll",EntryPoint="SystemParametersInfoW")] public static extern bool Param(uint a,uint b,IntPtr c,uint d);
 [DllImport("user32.dll",EntryPoint="SystemParametersInfoW")] public static extern bool Read(uint a,uint b,out int c,uint d);
}
'@
[void][Live]::SetThreadDpiAwarenessContext([IntPtr]-4)
# The disposable server image has window animation off; the owner's Windows normally has it on.
$was=0;[void][Live]::Read(0x1042,0,[ref]$was,0);[void][Live]::Param(0x1043,0,[IntPtr]1,2)
$now=0;[void][Live]::Read(0x1042,0,[ref]$now,0);Write-Host "Client animation: $was -> $now"
[void][Live]::SetCursorPos(6,700) # a pointer over the panel would keep it open by hover
$form=New-Object Windows.Forms.Form
$form.FormBorderStyle='None';$form.StartPosition='Manual';$form.Location='0,0';$form.Size='1010,640'
$form.BackgroundImage=[Drawing.Image]::FromFile((Resolve-Path $Picture).Path);$form.BackgroundImageLayout='Stretch'
$form.Show();[Windows.Forms.Application]::DoEvents()
$script:pumpUntil=$null
function Pause-Live([int]$ms){$t=[Diagnostics.Stopwatch]::StartNew();while($t.ElapsedMilliseconds -lt $ms){[Windows.Forms.Application]::DoEvents();Start-Sleep -Milliseconds 10}}
function Assert-Owned { [uint32]$ownerPid=0;if([Live]::GetWindowThreadProcessId($script:w,[ref]$ownerPid) -eq 0 -or $ownerPid -ne $p.Id){throw 'Live window is not the owned Island process'} }
function Bounds{Assert-Owned;$r=New-Object Live+R;if(![Live]::GetWindowRect($script:w,[ref]$r)){throw 'Window gone'};$r}
function Shot([string]$name){
  Assert-Owned
  $b=New-Object Drawing.Bitmap 1010,640;$g=[Drawing.Graphics]::FromImage($b)
  $g.CopyFromScreen(0,0,0,0,$b.Size);$g.Dispose();$b.Save((Join-Path $Out "$name.png"),[Drawing.Imaging.ImageFormat]::Png);$b.Dispose()
}
function Click([int]$x,[int]$y){Assert-Owned;$point=[IntPtr](($y -shl 16) -bor $x);if(-not [Live]::PostMessageW($script:w,0x201,[IntPtr]1,$point)){throw 'Owned button-down failed'};Assert-Owned;if(-not [Live]::PostMessageW($script:w,0x202,[IntPtr]::Zero,$point)){throw 'Owned button-up failed'}}
function Load([Diagnostics.Process]$p){$p.Refresh();$a=$p.TotalProcessorTime;Pause-Live 5000;$p.Refresh();[Math]::Round(($p.TotalProcessorTime-$a).TotalMilliseconds/50,2)}
$look=Join-Path $env:LOCALAPPDATA 'NEXORA\island-look.txt'
$behavior=Join-Path $env:LOCALAPPDATA 'NEXORA\island-behavior.txt'
$priorBehavior=if(Test-Path $behavior){[IO.File]::ReadAllBytes($behavior)}else{$null}
function Set-Behavior([string]$text){
  [void](New-Item -ItemType Directory -Force (Split-Path $behavior))
  [IO.File]::WriteAllText($behavior,$text)
  [void][Live]::PostMessageW([IntPtr]0xffff,[Live]::RegisterWindowMessageW('NEXORA.Island.Look.v1'),[IntPtr]::Zero,[IntPtr]::Zero)
}
function Restore-Behavior {
  if($null -eq $priorBehavior){Remove-Item $behavior -ErrorAction SilentlyContinue}
  else{[IO.File]::WriteAllBytes($behavior,$priorBehavior)}
  [void][Live]::PostMessageW([IntPtr]0xffff,[Live]::RegisterWindowMessageW('NEXORA.Island.Look.v1'),[IntPtr]::Zero,[IntPtr]::Zero)
}
Remove-Item $look -ErrorAction SilentlyContinue
$info=New-Object Diagnostics.ProcessStartInfo $Exe,'--island-session';$info.CreateNoWindow=$true;$info.UseShellExecute=$false
$p=[Diagnostics.Process]::Start($info)
try{
  $script:w=[IntPtr]::Zero
  for($i=0;$i -lt 200 -and $script:w -eq [IntPtr]::Zero;$i++){Pause-Live 50;$script:w=[Live]::FindWindowW('NEXORA.IntelligentDesktop.Island.1',[NullString]::Value)}
  if($script:w -eq [IntPtr]::Zero){throw 'Island window did not appear.'}
  Pause-Live 700;Shot 'live-1-compact'
  $a=Bounds;$compactLoad=Load $p
  Click 60 20;$steps=@();$samples=@();$t=[Diagnostics.Stopwatch]::StartNew()
  while($t.ElapsedMilliseconds -lt 420){[Windows.Forms.Application]::DoEvents();$r=Bounds;$k="$($r.Rt-$r.L)";if($steps -notcontains $k){$steps+=$k;$samples+=@{ms=$t.ElapsedMilliseconds;width=[int]$k;height=$r.B-$r.T};if($steps.Count -eq 3){Shot 'live-2-motion'}elseif($steps.Count -eq 6){Shot 'live-2-reveal'}};Start-Sleep -Milliseconds 5}
  Write-Host "Opening widths: $($steps -join ' ')"
  Pause-Live 1800;Shot 'live-3-open'
  @{window_ms=420;minimum_distinct_widths=4;client_animation=$now;samples=$samples;settled=(Bounds)} | ConvertTo-Json -Depth 4 | Set-Content -Encoding UTF8 (Join-Path $Out 'island-opening-timing.json')
  if($now -and $steps.Count -lt 4){throw 'No visible opening motion.'}
  $b=Bounds;if($b.Rt-$b.L -le $a.Rt-$a.L){throw 'Island did not open.'}
  $openLoad=Load $p
  $p.Refresh();$openMemory=[Math]::Round($p.WorkingSet64/1MB,1);$openGdi=[Live]::GetGuiResources($p.Handle,0)
  # Same own window, same synthetic background and Home state; opt-in only. Restore exact prior file.
  Set-Behavior "nexora-island-behavior 1 0 0 1 100 85 40 2 0 1 1 0`n"
  Pause-Live 450;Shot 'live-rgb-1';Pause-Live 180;Shot 'live-rgb-2'
  $rgbLoad=Load $p;$p.Refresh();$rgbMemory=[Math]::Round($p.WorkingSet64/1MB,1);$rgbGdi=[Live]::GetGuiResources($p.Handle,0)
  Write-Host "ISLAND_RGB_LOAD=OBSERVED;hosted_synthetic;sample_seconds=5;off_cpu_core_percent=$openLoad;on_cpu_core_percent=$rgbLoad;off_working_set_mib=$openMemory;on_working_set_mib=$rgbMemory;off_gdi=$openGdi;on_gdi=$rgbGdi;gpu=UNAVAILABLE;fps=NOT_MEASURED"
  @{scope='hosted_synthetic';sample_seconds=5;off_cpu_core_percent=$openLoad;on_cpu_core_percent=$rgbLoad;off_working_set_mib=$openMemory;on_working_set_mib=$rgbMemory;off_gdi=$openGdi;on_gdi=$rgbGdi;gpu='UNAVAILABLE';fps='NOT_MEASURED'} | ConvertTo-Json | Set-Content -Encoding UTF8 (Join-Path $Out 'island-rgb-load.json')
  Restore-Behavior;Pause-Live 450
  # Separate actual-frame recording; strictly after both timed load samples and before
  # subsequent music interaction. No interpolation, no claimed capture/frame rate.
  $recordDir=New-Item -ItemType Directory -Path (Join-Path $Out 'island-motion-recording')
  $recordClock=[Diagnostics.Stopwatch]::StartNew()
  $recordFrames=[Collections.Generic.List[object]]::new();$recordEvents=[Collections.Generic.List[object]]::new()
  function Record-Frame([string]$phase){
    Assert-Owned;$r=Bounds;$name=('{0:D3}.jpg' -f $recordFrames.Count);$at=$recordClock.ElapsedMilliseconds
    $b=New-Object Drawing.Bitmap 1010,640;$g=[Drawing.Graphics]::FromImage($b)
    try{$g.CopyFromScreen(0,0,0,0,$b.Size);$b.Save((Join-Path $recordDir $name),[Drawing.Imaging.ImageFormat]::Jpeg)}finally{$g.Dispose();$b.Dispose()}
    $recordFrames.Add(@{file=$name;phase=$phase;capture_ms=$at;save_completed_ms=$recordClock.ElapsedMilliseconds;width=$r.Rt-$r.L;height=$r.B-$r.T})
  }
  function Record-Span([string]$phase,[int]$duration){
    $t=[Diagnostics.Stopwatch]::StartNew();$n=0
    do{Record-Frame $phase;$n++;Pause-Live 30}while($t.ElapsedMilliseconds -lt $duration -and $n -lt 30)
  }
  $r=Bounds;Click (($r.Rt-$r.L)/2) 20;Pause-Live 500
  Record-Frame 'compact';$r=Bounds;$recordEvents.Add(@{action='expand';ms=$recordClock.ElapsedMilliseconds});Click (($r.Rt-$r.L)/2) 20
  Record-Span 'expand' 650
  $r=Bounds;$recordEvents.Add(@{action='collapse';ms=$recordClock.ElapsedMilliseconds});Click (($r.Rt-$r.L)/2) 20
  Record-Span 'collapse' 600
  Set-Behavior "nexora-island-behavior 1 0 0 1 100 85 40 2 0 1 1 0`n";Pause-Live 150
  Record-Span 'rgb-compact' 500
  $r=Bounds;$recordEvents.Add(@{action='expand-rgb';ms=$recordClock.ElapsedMilliseconds});Click (($r.Rt-$r.L)/2) 20;Pause-Live 450
  Record-Span 'rgb-expanded' 650
  $recordStatus=if($recordFrames.Count -ge 12 -and ($recordFrames|Where-Object width -ge 800).Count -gt 0 -and ($recordFrames|Where-Object width -le 250).Count -gt 0){'CAPTURED'}else{'PARTIAL'}
  @{scope='hosted_synthetic_owned_window_backdrop';status=$recordStatus;commit=$env:GITHUB_SHA;owned_pid=$p.Id;capture_fps='NOT_MEASURED';interpolated_frames=0;events=$recordEvents;frames=$recordFrames} | ConvertTo-Json -Depth 5 | Set-Content -Encoding UTF8 (Join-Path $recordDir 'manifest.json')
  Restore-Behavior;Pause-Live 450
  # The runner's browser plays a labelled synthetic track: opt in, look at the page, play or pause it from the Music transport, then collapse to the track pill.
  Click 218 82;Pause-Live 500;Click 230 333;Pause-Live 2500;Shot 'live-5-music'
  $musicBounds=Bounds;$mw=$musicBounds.Rt-$musicBounds.L;$center=if($mw -ge 620){[int]([Math]::Floor((16+[Math]::Floor($mw*54/100)-7)/2))}else{[int]($mw/2)};Click $center 331;Pause-Live 1500;Shot 'live-6-toggled';$musicLoad=Load $p
  Click 80 82;Pause-Live 600;Click 380 20;Pause-Live 900;Shot 'live-7-track';$d=Bounds;$pillLoad=Load $p
  Click 60 20;Pause-Live 900
  [void](New-Item -ItemType Directory -Force (Split-Path $look))
  [IO.File]::WriteAllText($look,"nexora-island-look 1 3 110 88 1 1`n")
  [void][Live]::PostMessageW([IntPtr]0xffff,[Live]::RegisterWindowMessageW('NEXORA.Island.Look.v1'),[IntPtr]::Zero,[IntPtr]::Zero)
  Pause-Live 1200;Shot 'live-4-look';$c=Bounds
  $expected=[Math]::Round(($b.Rt-$b.L)*1.1)
  if([Math]::Abs(($c.Rt-$c.L)-$expected) -gt 8){throw "Size did not follow the saved look: $($c.Rt-$c.L), expected $expected"}
  if($c.T -ne 0){throw "Edge placement expected top 0, got $($c.T)"}
  $gdi=[Live]::GetGuiResources($p.Handle,0);$p.Refresh();$memory=[Math]::Round($p.WorkingSet64/1MB,1)
  [void][Live]::PostMessageW($script:w,0x10,[IntPtr]::Zero,[IntPtr]::Zero)
  if(!$p.WaitForExit(5000)){throw 'Island did not close.'}
  if($p.ExitCode -ne 0){throw "Island exited $($p.ExitCode)"}
  $required=@('live-1-compact.png','live-3-open.png','live-rgb-1.png','live-rgb-2.png','live-5-music.png','live-6-toggled.png','live-7-track.png','live-4-look.png','island-opening-timing.json','island-rgb-load.json','island-motion-recording/manifest.json')
  if($now){$required+='live-2-motion.png'}
  foreach($name in $required){
    $path=Join-Path $Out $name;if(!(Test-Path $path -PathType Leaf) -or (Get-Item $path).Length -le 0){throw "Missing live receipt: $name"}
    if($name.EndsWith('.png')){$image=[Drawing.Image]::FromFile($path);try{if($image.Width -ne 1010 -or $image.Height -ne 640){throw "Bad live frame: $name"}}finally{$image.Dispose()}}
  }
  @{status='PASS';terminal='ISLAND_LIVE=PASS';commit=$env:GITHUB_SHA;scope='hosted_synthetic_backdrop';owned_pid=$p.Id;opening_distinct_widths=$steps.Count;opening_window_ms=420;opening_samples=$samples;client_animation=$now;compact=@{width=$a.Rt-$a.L;height=$a.B-$a.T};expanded=@{width=$b.Rt-$b.L;height=$b.B-$b.T};exit=$p.ExitCode;required_files=$required;recording_status=$recordStatus;recording_frames=$recordFrames.Count;rgb_load=@{off_cpu_core_percent=$openLoad;on_cpu_core_percent=$rgbLoad;off_working_set_mib=$openMemory;on_working_set_mib=$rgbMemory;off_gdi=$openGdi;on_gdi=$rgbGdi;sample_seconds=5};fps='NOT_MEASURED';gpu='UNAVAILABLE'} | ConvertTo-Json -Depth 5 | Set-Content -Encoding UTF8 (Join-Path $Out 'island-live-result.json')
  Write-Host ("ISLAND_LIVE=PASS;compact={0}x{1};open={2}x{3};look={4}x{5};cpu_core_percent_compact={6};open_home={7};working_set_mb={8};gdi={9};exit={10};music_page={11};track_pill={12}x{13};track_pill_load={14}" -f ($a.Rt-$a.L),($a.B-$a.T),($b.Rt-$b.L),($b.B-$b.T),($c.Rt-$c.L),($c.B-$c.T),$compactLoad,$openLoad,$memory,$gdi,$p.ExitCode,$musicLoad,($d.Rt-$d.L),($d.B-$d.T),$pillLoad)
}finally{
  if(!$p.HasExited){$p.Kill()}
  Restore-Behavior;Remove-Item $look -ErrorAction SilentlyContinue;$form.Close()
}
