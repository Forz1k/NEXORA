# Native fixed geometry + pinned RGB, synthetic own HWND on exact F/candidate.
# No user/OS setup, no public executable upload. Test-only anchor overlay.
$ErrorActionPreference='Stop'
$root=(Get-Location).Path;$candidate=$env:GITHUB_SHA
$f='209b5d015b7a6e231658c9d0a91253891e5d94cf';$ft='29840dc00f0619136f404a124f953dd90235c77c'
if($env:GITHUB_ACTIONS -cne 'true' -or $env:GITHUB_EVENT_NAME -cne 'push' -or
   $env:GITHUB_REPOSITORY -cne 'Forz1k/NEXORA' -or $env:GITHUB_REF -cne 'refs/heads/design/island-3-1-8-visual-performance' -or
   $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:RUNNER_OS -cne 'Windows' -or $env:RUNNER_ARCH -cne 'X64' -or
   $candidate -cnotmatch '^[0-9a-f]{40}$' -or (git rev-parse HEAD).Trim() -cne $candidate -or
   @(git status --porcelain=v1 --untracked-files=all).Count){throw 'Exact owned hosted V318 scope required'}
foreach($k in 'RUSTFLAGS','CARGO_ENCODED_RUSTFLAGS','RUSTC_WRAPPER','RUSTC_WORKSPACE_WRAPPER'){if([Environment]::GetEnvironmentVariable($k)){throw "Unexpected compiler override $k"}}
git merge-base --is-ancestor $f HEAD
if($LASTEXITCODE -or (git rev-parse "$f^{tree}").Trim() -cne $ft){throw 'Incorrect F anchor'}
$anchor=Join-Path $env:RUNNER_TEMP 'nx318-handoff-anchor'
$out=Join-Path $env:RUNNER_TEMP 'nx318-handoff-raw'
foreach($p in $anchor,$out){if(Test-Path -LiteralPath $p){throw 'Fresh fixture paths required'}}
[void](New-Item -ItemType Directory -Path $out)
git -c core.autocrlf=false worktree add --detach $anchor $f
if($LASTEXITCODE -or (git -C $anchor rev-parse HEAD).Trim() -cne $f -or @(git -C $anchor status --porcelain).Count){throw 'Pristine F anchor required'}
$prefix='native/crates/nexora-host/src/tray/island'
$qa="$prefix/handoff_318_qa.rs"
# Decode the committed Git blob byte-for-byte, never a CRLF-converted checkout
# or a PowerShell text pipeline. This also pins the exact overlay provenance.
$hookRel='tests/qa/island318/baseline-handoff-hooks.patch'
$hookPatch=Join-Path $env:RUNNER_TEMP 'nx318-handoff-anchor-hooks.patch'
if(Test-Path -LiteralPath $hookPatch){throw 'Fresh exact patch required'}
$gitInfo=[Diagnostics.ProcessStartInfo]::new()
$gitInfo.FileName=(Get-Command git -CommandType Application | Select-Object -First 1).Source
$gitInfo.WorkingDirectory=$root;$gitInfo.UseShellExecute=$false
$gitInfo.RedirectStandardOutput=$true
foreach($arg in 'cat-file','blob',"${candidate}:$hookRel"){$gitInfo.ArgumentList.Add($arg)}
$gitProc=[Diagnostics.Process]::new();$gitProc.StartInfo=$gitInfo
try{
  if(!$gitProc.Start()){throw 'Cannot materialize exact committed patch'}
  $stream=[IO.File]::Open($hookPatch,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write)
  try{$gitProc.StandardOutput.BaseStream.CopyTo($stream)}finally{$stream.Dispose()}
  if(!$gitProc.WaitForExit(30000)){ $gitProc.Kill($true);throw 'Exact git blob read exceeded deadline'}
  if($gitProc.ExitCode -ne 0){throw 'Exact git blob read failed'}
}finally{$gitProc.Dispose()}
if((git hash-object --no-filters $hookPatch).Trim() -cne (git rev-parse "${candidate}:$hookRel").Trim()){throw 'Committed overlay bytes changed'}
git -C $anchor -c core.autocrlf=false apply --check --index $hookPatch
if($LASTEXITCODE){throw 'Test-only hook overlay not applicable to exact F'}
git -C $anchor -c core.autocrlf=false apply --index $hookPatch
if($LASTEXITCODE){throw 'Hook overlay failed'}
git -C $anchor restore "--source=$candidate" --staged --worktree -- $qa
if($LASTEXITCODE){throw 'Test fixture overlay failed'}
$changed=@(git -C $anchor diff --cached --name-status HEAD)
$required=@("A`t$qa","M`t$prefix/liquid_qa.rs","M`t$prefix/mod.rs")
if(($changed -join "`n") -cne ($required -join "`n") -or
   (git -C $anchor rev-parse ":$qa").Trim() -cne (git rev-parse "${candidate}:$qa").Trim()){throw 'Unexpected baseline test overlay inventory or source bytes'}
git -C $anchor diff --cached --binary --no-ext-diff "--output=$(Join-Path $out 'overlay-f.patch')" HEAD
if($LASTEXITCODE){throw 'Cannot materialize test-only F overlay'}
. (Join-Path $PSScriptRoot '../../benchmark/island316/process.ps1')
$originalLocal=$env:LOCALAPPDATA
if(!$originalLocal){throw 'Missing compiler profile'}
$bins=@{}
foreach($arm in 'f','candidate'){
    $source=if($arm -ceq 'f'){$anchor}else{$root}
    $target=Join-Path $env:RUNNER_TEMP "nx318-handoff-target-$arm"
    $profile=Join-Path $env:RUNNER_TEMP "nx318-handoff-profile-$arm"
    foreach($p in $target,$profile){if(Test-Path -LiteralPath $p){throw 'Fresh target/profile required'}}
    Push-Location -LiteralPath $source
    try{
       $old=[Environment]::GetEnvironmentVariable('CARGO_INCREMENTAL','Process')
       try{
         $env:CARGO_INCREMENTAL='0'
         $messages=@(cargo +1.100.1 test --release --no-run --locked --offline --manifest-path native/media-experiment/Cargo.toml --bin nexora-host --target x86_64-pc-windows-msvc --target-dir $target --message-format=json --color never)
         $rc=$LASTEXITCODE
       }finally{[Environment]::SetEnvironmentVariable('CARGO_INCREMENTAL',$old,'Process')}
       if($rc){$messages|Out-Host;throw "Handoff exact test binary build $arm failed"}
       $exe=Resolve-OwnedTestExecutable $messages $source $target
    }finally{Pop-Location}
    $hash=(Get-FileHash -LiteralPath $exe.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $bins[$arm]=@{commit=(git -C $source rev-parse HEAD).Trim();tree=(git -C $source rev-parse 'HEAD^{tree}').Trim();sha256=$hash;bytes=$exe.Length}
    if($env:LOCALAPPDATA -cne $originalLocal){throw 'Compiler profile changed'}
    $info=[Diagnostics.ProcessStartInfo]::new()
    $info.FileName=$exe.FullName;$info.WorkingDirectory=$source;$info.UseShellExecute=$false
    $info.RedirectStandardOutput=$true;$info.RedirectStandardError=$true
    foreach($arg in 'tray::island::liquid_qa::handoff318::owned_handoff_matrix','--exact','--ignored','--test-threads=1','--nocapture'){$info.ArgumentList.Add($arg)}
    $info.Environment['LOCALAPPDATA']=$profile
    $info.Environment['NEXORA_ISLAND_HOSTED_HWND']='1'
    $info.Environment['NEXORA_V318_VISUAL_ARM']=$arm
    [void](New-Item -ItemType Directory -Path $profile)
    $profileDir=Get-Item -LiteralPath $profile -Force
    if(!$profileDir.PSIsContainer -or ($profileDir.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
       @(Get-ChildItem -LiteralPath $profileDir.FullName -Force).Count){throw 'Profile unexpectedly populated or redirected'}
    $proc=[Diagnostics.Process]::new();$proc.StartInfo=$info
    try{
      if(!$proc.Start()){throw 'Exact synthetic fixture process could not start'}
      $stdout=$proc.StandardOutput.ReadToEndAsync();$stderr=$proc.StandardError.ReadToEndAsync()
      $timedOut=!$proc.WaitForExit(360000)
      if($timedOut){$proc.Kill($true);$proc.WaitForExit()}
      $text=$stdout.GetAwaiter().GetResult();$err=$stderr.GetAwaiter().GetResult();$text|Out-Host;if($err){$err|Out-Host}
      @{arm=$arm;stdout=$text;stderr=$err;exit_code=$proc.ExitCode;timed_out=$timedOut}|ConvertTo-Json|Set-Content -Encoding utf8 -LiteralPath (Join-Path $out "process-$arm.json")
      if($timedOut -or $proc.ExitCode -ne 0 -or $text -cnotmatch "NX318_HANDOFF_SOURCE arm=$arm head=$($bins[$arm].commit) tree=$($bins[$arm].tree) candidate=$candidate providers=OFF desktop=NOT_CAPTURED" -or
         $text -cnotmatch 'NX318_HANDOFF_DONE fixed=240 rgb=180 restrictions=4 reentrant=4 providers=OFF desktop=NOT_CAPTURED OS_DPI=96 controlled_only' -or
         $text -cnotmatch 'test result: ok\. 1 passed; 0 failed'){throw "Incomplete exact synthetic fixture $arm"}
    }finally{$proc.Dispose()}
    if($hash -cne (Get-FileHash -LiteralPath $exe.FullName -Algorithm SHA256).Hash.ToLowerInvariant() -or $env:LOCALAPPDATA -cne $originalLocal){throw 'Driver/binary changed'}
}
$expected=@('home','music-cover','music-split','music-lyrics','pc-available','pc-unavailable','tools','widgets','aurora','timer','volume','power',
 'home-340-120-pure','cover-480-144-ocean','split-340-168-sakura','lyrics-480-192-obsidian','restrictions','reentrant-resize')
foreach($theme in 0..4){foreach($mode in 0,6,7,8,9,13){$expected+=('rgb-t{0}-m{1:00}' -f $theme,$mode)}}
$files=@()
foreach($arm in 'f','candidate'){
  $base=Join-Path $out $arm
  $actual=@(Get-ChildItem -LiteralPath $base -Force)
  if($actual.Count -ne $expected.Count -or @(Compare-Object ($expected|Sort-Object) ($actual.Name|Sort-Object) -CaseSensitive).Count){throw 'Unsafe fixture inventory'}
  $total=0L
  foreach($d in $actual){
    if(!$d.PSIsContainer -or ($d.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Invalid scenario directory'}
    $entries=@(Get-ChildItem -LiteralPath $d.FullName -Force)
    if($entries.Count -ne 2 -or (@($entries.Name|Sort-Object) -join ',') -cne 'frames.csv,motion.nxframes'){throw 'Invalid exact native scenario files'}
    foreach($entry in $entries){
      $cap=if($entry.Name -ceq 'motion.nxframes'){64MB+12}else{1MB}
      if($entry.PSIsContainer -or ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $entry.Length -gt $cap -or $entry.Length -le 12){throw 'Invalid bounded native data'}
      $total+=$entry.Length;if($total -gt 512MB){throw 'Synthetic fixture artifact exceeds cap'}
      $files+=@{name="$arm/$($d.Name)/$($entry.Name)";bytes=$entry.Length;sha256=(Get-FileHash -LiteralPath $entry.FullName -Algorithm SHA256).Hash.ToLowerInvariant()}
    }
  }
}
foreach($name in 'overlay-f.patch','process-f.json','process-candidate.json'){
 $p=Get-Item -LiteralPath (Join-Path $out $name)
 if($p.PSIsContainer -or ($p.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $p.Length -gt 1MB){throw 'Invalid manifest input'}
 $files+=@{name=$name;bytes=$p.Length;sha256=(Get-FileHash -LiteralPath $p.FullName -Algorithm SHA256).Hash.ToLowerInvariant()}
}
@{candidate=$candidate;tree=(git rev-parse 'HEAD^{tree}').Trim();anchor=$f;anchor_tree=$ft;run=$env:GITHUB_RUN_ID;attempt=$env:GITHUB_RUN_ATTEMPT;
  renderer='owned HWND, pure synthetic fixed metadata, phase pinned test-only; desktop NOT_CAPTURED';physical='NOT_RUN';os_dpi=96;fixed=240;rgb=180;restrictions=4;reentrant=4;
  bins=$bins;compiler=(rustc +1.100.1 -Vv|Out-String).Trim();files=$files}|ConvertTo-Json -Depth 6|Set-Content -LiteralPath (Join-Path $out 'manifest.json') -Encoding utf8

# Candidate-only material clip on/off comparison using the already verified
# candidate release test exe; separate evidence from the exact F/candidate arms.
$clipProfile=Join-Path $env:RUNNER_TEMP 'nx318-aurora-clip-profile'
$clipOut=Join-Path $env:RUNNER_TEMP 'nx318-aurora-clip-raw'
foreach($p in $clipProfile,$clipOut){if(Test-Path -LiteralPath $p){throw 'Fresh clip fixture paths required'}}
if($hash -cne $bins['candidate'].sha256 -or $hash -cne (Get-FileHash -LiteralPath $exe.FullName -Algorithm SHA256).Hash.ToLowerInvariant()){throw 'Exact candidate test executable changed'}
$ci=[Diagnostics.ProcessStartInfo]::new()
$ci.FileName=$exe.FullName;$ci.WorkingDirectory=$root;$ci.UseShellExecute=$false
$ci.RedirectStandardOutput=$true;$ci.RedirectStandardError=$true
foreach($arg in 'tray::island::liquid_qa::aurora_clip318::owned_aurora_clip_parity','--exact','--ignored','--test-threads=1','--nocapture'){$ci.ArgumentList.Add($arg)}
$ci.Environment['LOCALAPPDATA']=$clipProfile
$ci.Environment['NEXORA_ISLAND_HOSTED_HWND']='1'
$ci.Environment['NEXORA_V318_AURORA_CLIP']='1'
[void](New-Item -ItemType Directory -Path $clipProfile)
$pd=Get-Item -LiteralPath $clipProfile -Force
if(!$pd.PSIsContainer -or ($pd.Attributes -band [IO.FileAttributes]::ReparsePoint) -or @(Get-ChildItem -LiteralPath $pd.FullName -Force).Count){throw 'Unsafe clip fixture profile'}
$cp=[Diagnostics.Process]::new();$cp.StartInfo=$ci
try{
  if(!$cp.Start()){throw 'Exact material-clip fixture failed to launch'}
  $stdout=$cp.StandardOutput.ReadToEndAsync();$stderr=$cp.StandardError.ReadToEndAsync()
  $timeout=!$cp.WaitForExit(360000)
  if($timeout){$cp.Kill($true);$cp.WaitForExit()}
  $result=$stdout.GetAwaiter().GetResult();$errorText=$stderr.GetAwaiter().GetResult()
  $result|Out-Host;if($errorText){$errorText|Out-Host}
  if(!(Test-Path -LiteralPath $clipOut)){[void](New-Item -ItemType Directory -Path $clipOut)}
  @{stdout=$result;stderr=$errorText;exit_code=$cp.ExitCode;timed_out=$timeout}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $clipOut 'process.json') -Encoding utf8
  $clipPass=!$timeout -and $cp.ExitCode -eq 0 -and $result -cmatch "NX318_AURORA_CLIP_SOURCE head=$candidate tree=$($bins['candidate'].tree) providers=OFF desktop=NOT_CAPTURED" -and
     $result -cmatch 'NX318_AURORA_CLIP_PARITY pairs=116 differing=0 providers=OFF desktop=NOT_CAPTURED OS_DPI=96 controlled_only' -and
     $result -cmatch 'test result: ok\. 1 passed; 0 failed'
}finally{$cp.Dispose()}
if($hash -cne (Get-FileHash -LiteralPath $exe.FullName -Algorithm SHA256).Hash.ToLowerInvariant() -or $env:LOCALAPPDATA -cne $originalLocal){throw 'Exact clip test binary/driver environment changed'}
$clipCases=@('default96-ready','340-96-unavailable','340-120-ready','640-144-unavailable','340-168-ready','640-192-unavailable','640-96-pure','controlled-hcm','controlled-reduced')
$allowedClip=@('results.csv','process.json')
foreach($case in $clipCases){foreach($arm in 'clip-on','clip-off'){foreach($name in 'motion.nxframes','frames.csv'){$allowedClip+="$case/$arm/$name"}}}
$actual=@(Get-ChildItem -LiteralPath $clipOut -Force -Recurse)
if(@($actual | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }).Count){throw 'Redirected clip evidence'}
$clipFiles=@();$total=0L
foreach($entry in $actual | Where-Object { !$_.PSIsContainer }){
    $name=[IO.Path]::GetRelativePath($clipOut,$entry.FullName).Replace('\','/')
    $cap=if($entry.Name -ceq 'motion.nxframes'){64MB+12}else{1MB}
    if($allowedClip -cnotcontains $name -or $entry.Length -gt $cap -or $entry.Length -le 0){throw 'Invalid bounded clip evidence'}
    $total+=$entry.Length;if($total -gt 512MB){throw 'Synthetic material clip artifact exceeds cap'}
    $clipFiles+=@{name=$name;bytes=$entry.Length;sha256=(Get-FileHash -LiteralPath $entry.FullName -Algorithm SHA256).Hash.ToLowerInvariant()}
}
if($clipPass -and ($clipFiles.Count -ne $allowedClip.Count -or @(Compare-Object ($allowedClip|Sort-Object) ($clipFiles.name|Sort-Object) -CaseSensitive).Count)){throw 'Incomplete material clip evidence'}
@{candidate=$candidate;tree=$bins['candidate'].tree;run=$env:GITHUB_RUN_ID;attempt=$env:GITHUB_RUN_ATTEMPT;bin=$bins['candidate'];physical='NOT_RUN';pass=$clipPass;
  source='same exact owned HWND release test process, synthetic clip on/off, no external desktop or providers; controlled DPI/HCM only';files=$clipFiles}|ConvertTo-Json -Depth 6|Set-Content -LiteralPath (Join-Path $clipOut 'manifest.json') -Encoding utf8
if(!$clipPass){throw 'Actual candidate Aurora clip parity failed; preserve raw evidence'}
