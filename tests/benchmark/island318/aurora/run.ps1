# Exploratory G vs clip-only timing. No profile spans or 900-second soak.
$ErrorActionPreference='Stop'
$root=(Get-Location).Path;$head=$env:GITHUB_SHA
$g='d7c7b4d074635a962f19dc2be9710a4f44f0ee8d';$gt='07407dab4ea7e2c2f0ad1101dc2801248b37f2f5'
if($env:GITHUB_ACTIONS -cne 'true' -or $env:GITHUB_REPOSITORY -cne 'Forz1k/NEXORA' -or
   $env:GITHUB_REF -cne 'refs/heads/design/island-3-1-8-visual-performance' -or $env:GITHUB_EVENT_NAME -cne 'push' -or
   $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:RUNNER_OS -cne 'Windows' -or $env:RUNNER_ARCH -cne 'X64' -or
   $head -cnotmatch '^[0-9a-f]{40}$' -or (git rev-parse HEAD).Trim() -cne $head -or @(git status --porcelain=v1 --untracked-files=all).Count){throw 'Unexpected exact owned scope'}
foreach($k in 'RUSTFLAGS','CARGO_ENCODED_RUSTFLAGS','RUSTC_WRAPPER','RUSTC_WORKSPACE_WRAPPER','NEXORA_ISLAND_PROFILE_318'){if([Environment]::GetEnvironmentVariable($k)){throw "Unexpected instrumentation/compiler override: $k"}}
git merge-base --is-ancestor $g $head;if($LASTEXITCODE -or (git rev-parse "$g^{tree}").Trim() -cne $gt){throw 'Precise G ancestry missing'}
$export=Join-Path $env:RUNNER_TEMP 'nx318-aurora-timing-data';[void](New-Item -ItemType Directory -Path $export)
. (Join-Path $PSScriptRoot '../../island316/process.ps1')
$profile=$env:LOCALAPPDATA;if(!$profile){throw 'Missing driver profile'}
$source=Join-Path $env:RUNNER_TEMP 'nx318-aurora-source-g'
if(Test-Path -LiteralPath $source){throw 'Pristine new G worktree required'}
git -c core.autocrlf=false worktree add --detach $source $g;if($LASTEXITCODE){throw 'Exact baseline checkout failed'}
if((git -C $source rev-parse HEAD).Trim() -cne $g -or (git -C $source rev-parse 'HEAD^{tree}').Trim() -cne $gt -or @(git -C $source status --porcelain).Count){throw 'G worktree differs'}
$file='native/crates/nexora-host/src/tray/island/perf_qa.rs'
git -c core.autocrlf=false -C $source restore "--source=$head" --staged --worktree -- $file;if($LASTEXITCODE){throw 'Test-only overlay failed'}
$changed=@(git -C $source diff --cached --name-only HEAD)
if($changed.Count -ne 1 -or $changed[0] -cne $file -or (git -C $source rev-parse ":$file").Trim() -cne (git rev-parse "HEAD:$file").Trim()){throw 'Unexpected benchmark source overlay'}
git -C $source diff --quiet;if($LASTEXITCODE){throw 'Unstaged baseline changes'}
$staged=(git -C $source write-tree).Trim();if($LASTEXITCODE -or $staged -cnotmatch '^[0-9a-f]{40}$'){throw 'Cannot record exact overlay tree'}
$overlay=Join-Path $export 'overlay-g.patch';git -C $source diff --cached --binary --no-ext-diff "--output=$overlay" HEAD;if($LASTEXITCODE){throw 'Failed exact overlay export'}
$trees=@{g=$gt;clip=(git rev-parse 'HEAD^{tree}').Trim()};$commits=@{g=$g;clip=$head};$sources=@{g=$source;clip=$root}
$bins=@{};$exes=@{};$spec=@{g=$staged;clip=$trees.clip};$hash=@{g=(Get-FileHash $overlay -Algorithm SHA256).Hash.ToLowerInvariant();clip='NOT_APPLICABLE_CLEAN'}
Add-Type -AssemblyName System.Windows.Forms
$rect=[Windows.Forms.Screen]::PrimaryScreen.Bounds;$plan=(powercfg /getactivescheme|Out-String).Trim();if($LASTEXITCODE){$plan='UNAVAILABLE'}
@{candidate=$head;tree=$trees.clip;g=$g;g_tree=$gt;run=$env:GITHUB_RUN_ID;attempt=$env:GITHUB_RUN_ATTEMPT;runner_image=$env:ImageOS;image_version=$env:ImageVersion;compiler=(rustc +1.100.1 -Vv|Out-String).Trim();os=[Environment]::OSVersion.VersionString;power_plan=$plan;screen=@{width=$rect.Width;height=$rect.Height};order='AB/BA/BA/AB';cycles=20;warmup_cycles=1;capture='OFF';providers='OFF';profile_instrumentation='OFF';physical='NOT_RUN';scope='same actual Aurora timer/present loop, no broad ambient motion; local halo/approved art retained; exploratory only'}|ConvertTo-Json -Depth 4|Set-Content -Encoding utf8 -LiteralPath (Join-Path $export 'environment.json')
foreach($v in 'g','clip'){
 $target=Join-Path $env:RUNNER_TEMP "nx318-aurora-target-$v";if(Test-Path -LiteralPath $target){throw 'Fresh target required'}
 Push-Location -LiteralPath $sources[$v]
 try{
  $old=[Environment]::GetEnvironmentVariable('CARGO_INCREMENTAL','Process')
  try{$env:CARGO_INCREMENTAL='0';$messages=@(cargo +1.100.1 test --release --no-run --locked --offline --manifest-path native/media-experiment/Cargo.toml --bin nexora-host --target x86_64-pc-windows-msvc --target-dir $target --message-format=json --color never);$rc=$LASTEXITCODE}
  finally{[Environment]::SetEnvironmentVariable('CARGO_INCREMENTAL',$old,'Process')}
  if($rc){$messages|Out-Host;throw "Build failed $v"}
  $exe=Resolve-OwnedTestExecutable $messages $sources[$v] $target
  $bins[$v]=@{sha256=(Get-FileHash $exe.FullName -Algorithm SHA256).Hash.ToLowerInvariant();bytes=$exe.Length;commit=$commits[$v];tree=$trees[$v];staged_tree=$spec[$v];overlay_sha256=$hash[$v]};$exes[$v]=$exe
 }finally{Pop-Location}
}
$bins|ConvertTo-Json -Depth 4|Set-Content -Encoding utf8 -LiteralPath (Join-Path $export 'binaries.json')
$geometry=$null
foreach($pair in 'ab1','ba1','ba2','ab2'){
 $slot="aurora-$pair";$order=if($pair.StartsWith('ab')){'g','clip'}else{'clip','g'}
 foreach($v in $order){
  $local=Join-Path $env:RUNNER_TEMP "nx318-aurora-local-$slot-$v"
  $text=Invoke-OwnedPerfBinary $exes[$v] $sources[$v] $local $v $slot
  if($env:LOCALAPPDATA -cne $profile -or (Get-FileHash $exes[$v].FullName).Hash.ToLowerInvariant() -cne $bins[$v].sha256){throw 'Profile or executable changed'}
  if($text -cnotmatch "NX318_AURORA_SOURCE slot=$slot arm=$v head=$($commits[$v]) tree=$($trees[$v]) candidate=$head" -or
     $text -cnotmatch 'NX318_AURORA_EXPERIMENT_PASS cycles=20 presents=\d+ moving=\d+ own_window_closed=YES desktop=NOT_CAPTURED providers=OFF capture=OFF' -or
     $text -cnotmatch 'test result: ok\. 1 passed; 0 failed' -or $text -cnotmatch 'NX318_AURORA_GEOMETRY dpi=(\d+) compact=(\d+x\d+) expanded=(\d+x\d+)'){throw "Invalid Aurora arm $slot $v"}
  $now=$Matches[0];if($geometry -and $geometry -cne $now){throw 'Different effective DPI/viewport'};$geometry=$now
 }
}
python tests/benchmark/island318/aurora/reduce.py $export;if($LASTEXITCODE){throw 'Invalid exploratory raw timing'}
$meta=@(Get-ChildItem -LiteralPath $export -File -Recurse|ForEach-Object{@{name=[IO.Path]::GetRelativePath($export,$_.FullName).Replace('\','/');bytes=$_.Length;sha256=(Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()}})
@{candidate=$head;tree=$trees.clip;baseline=$g;baseline_tree=$gt;arms=8;pairs=4;profile='OFF';physical='NOT_RUN';files=$meta}|ConvertTo-Json -Depth 5|Set-Content -Encoding utf8 -LiteralPath (Join-Path $export 'manifest.json')
