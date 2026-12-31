# Read-only comparison, no Desktop or provider capture. Test binary selected from Cargo JSON.
param([switch]$CalibrationOnly)
$ErrorActionPreference='Stop'
$root=(Get-Location).Path
$head=$env:GITHUB_SHA
$base='25b894618c91e0d7d1cf550fcb721790522fc011'; $bt='320d91601e37085cab78522dc6be6b7921946133'
$d='ae9a36605872882a7965ae38da058c3ee2cb6fa0'; $dt='f7e861852fe1d38efe64cf43f717377d38c99c1c'
if ($env:GITHUB_ACTIONS -cne 'true' -or $env:GITHUB_REPOSITORY -cne 'Forz1k/NEXORA' -or
    $env:GITHUB_REF -cne 'refs/heads/design/island-3-1-6-final-readiness' -or
    $env:GITHUB_EVENT_NAME -cne 'push' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or
    $env:RUNNER_OS -cne 'Windows' -or $env:RUNNER_ARCH -cne 'X64' -or
    (git rev-parse HEAD).Trim() -cne $head -or @(git status --porcelain=v1 --untracked-files=all).Count) {throw 'Unexpected runner or tree'}
foreach ($k in 'RUSTFLAGS','CARGO_ENCODED_RUSTFLAGS','RUSTC_WRAPPER','RUSTC_WORKSPACE_WRAPPER'){if([Environment]::GetEnvironmentVariable($k)){throw "Unexpected compiler override: $k"}}
git merge-base --is-ancestor $base $d; if($LASTEXITCODE){throw 'V314 not ancestor of D'}
git merge-base --is-ancestor $d $head; if($LASTEXITCODE){throw 'D not candidate ancestor'}
if((git rev-parse "$base^{tree}").Trim() -cne $bt -or (git rev-parse "$d^{tree}").Trim() -cne $dt){throw 'Wrong anchor tree'}
$export=Join-Path $env:RUNNER_TEMP 'nx316-perf-data'
[void](New-Item -ItemType Directory -Path $export)
$dir='native/crates/nexora-host/src/tray/island'
$fixture="$dir/perf_qa.rs"; $scope="$dir/perf_316_scope.rs"; $module="$dir/mod.rs"; $layer="$dir/layer.rs"
$trees=@{v314=$base;d=$d;cand=$head}
$src=@{cand=$root}; $exes=@{}; $bins=@{}; $files=@{}; $geometry=$null
# The .rs below remains the same exact V315 workload; only its prelaunch provenance is extended.
$fixtureDiff=@(git diff --no-ext-diff --unified=0 $d $head -- $fixture)
if ($LASTEXITCODE -or @($fixtureDiff|Where-Object {$_ -cmatch '^-(?!--)'}).Count -or
    ((@($fixtureDiff|Where-Object {$_ -cmatch '^\+(?!\+\+)'} ) -join ' ').Replace(' ','') -cne
    '+#[path="perf_316_scope.rs"]+modscope316;+ifstd::env::var("GITHUB_REF").as_deref()==Ok(scope316::BRANCH){+returnscope316::output();+}')) {throw 'Timing workload differs from exact D outside dedicated scope'}
if((git rev-parse "${base}:$layer").Trim() -cne 'ccbe5ddfde3656c0524c1020d7739fd90ddf331c' -or (git rev-parse "${d}:$layer").Trim() -cne '535ecea106b084d5518d6f21daeae68f7852034c'){throw 'Historical V314 timing hook changed'}
foreach ($v in 'v314','d') {
    $p=Join-Path $env:RUNNER_TEMP "nx316-source-$v"
    $rev=$trees[$v]
    if (Test-Path -LiteralPath $p){throw 'Fresh source required'}
    git -c core.autocrlf=false worktree add --detach $p $rev; if($LASTEXITCODE){throw 'Worktree failed'}
    if((git -C $p rev-parse HEAD).Trim() -cne $rev -or @(git -C $p status --porcelain).Count){throw 'Wrong worktree'}
    git -C $p restore "--source=$head" --staged --worktree -- $fixture $scope; if($LASTEXITCODE){throw 'Test entry overlay failed'}
    if ($v -ceq 'v314') {
        git -C $p restore "--source=$d" --staged --worktree -- $layer; if($LASTEXITCODE){throw 'Exact historical present hook failed'}
        $m=Join-Path $p $module
        if((git -C $p hash-object --no-filters -- $m).Trim() -cne (git -C $p rev-parse "HEAD:$module").Trim()){throw 'Module not exact'}
        $bytes=[IO.File]::ReadAllBytes($m)
        if(!$bytes.Length -or $bytes[-1] -ne 10){throw 'Unexpected module EOL'}
        $suffix=[Text.Encoding]::ASCII.GetBytes("`n#[cfg(all(test, feature = `"gsmtc-media`"))]`nmod perf_qa;`n")
        [IO.File]::WriteAllBytes($m,[byte[]]($bytes+$suffix))
        git -C $p -c core.autocrlf=false add -- $module; if($LASTEXITCODE){throw 'Could not stage declaration'}
    }
    $src[$v]=$p
    git -C $p diff --cached --binary --no-ext-diff --no-textconv "--output=$(Join-Path $export ("overlay-"+$v+".patch"))" HEAD; if($LASTEXITCODE){throw 'Cannot save overlay'}
}
. (Join-Path $PSScriptRoot 'process.ps1')
$envMeta=[ordered]@{
  candidate=$head;tree=(git rev-parse 'HEAD^{tree}').Trim();v314=$base;v314_tree=$bt;d=$d;d_tree=$dt
  branch=$env:GITHUB_REF;runner_id=$env:GITHUB_RUN_ID;attempt=$env:GITHUB_RUN_ATTEMPT
  runner_image=$env:ImageOS;image_version=$env:ImageVersion;os=[Environment]::OSVersion.VersionString
  compiler=(rustc +1.100.1 -Vv|Out-String).Trim();cargo=(cargo +1.100.1 -V)
  flags='cargo +1.100.1 test --release --no-run --locked --offline --manifest-path native/media-experiment/Cargo.toml --bin nexora-host --target x86_64-pc-windows-msvc; CARGO_INCREMENTAL=0'
  renderer='GDI UpdateLayeredWindow; owned HWND; no screen/pixel capture';fixtures='V315 exact workload, fixed synthetic text, no providers; no random PRNG'
  cadence='V315 existing timer unmodified';warmup='one full expand + close per fresh process'
  phase_counts=@{open_close=100;tabs=50;reversal=12};recording='own present timestamps, 500 ms resource samples, no pixels'
  physical='NOT_RUN';monitor='System.Windows.Forms.Screen.PrimaryScreen.Bounds';profile='fresh before launch; original compiler environment'
}
Add-Type -AssemblyName System.Windows.Forms
$rect=[Windows.Forms.Screen]::PrimaryScreen.Bounds
$envMeta.screen=@{width=$rect.Width;height=$rect.Height}
$envMeta.power_plan=(powercfg /getactivescheme|Out-String).Trim()
if($LASTEXITCODE){$envMeta.power_plan='UNAVAILABLE'}
$originalAppData=$env:LOCALAPPDATA
if(!$originalAppData){throw 'Missing hosted compiler profile'}
git diff --quiet $d $head -- native ":(exclude)$fixture" ":(exclude)$scope"
$code=$LASTEXITCODE; if($code -notin 0,1){throw 'Could not compare native sources'}
$hasCandidate=(-not $CalibrationOnly)
$envMeta.calibration_only=[bool]$CalibrationOnly
$envMeta.native_diff_beyond_fixture=($code -eq 1)
$envMeta.native_candidate_differs=$hasCandidate
$envMeta | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $export 'environment.json') -Encoding utf8
$variants=if($hasCandidate){@('v314','d','cand')}else{@('v314','d')}
foreach($v in $variants) {
    $target=Join-Path $env:RUNNER_TEMP "nx316-target-$v"
    if(Test-Path -LiteralPath $target){throw 'Fresh target required'}
    Push-Location -LiteralPath $src[$v]
    try{
        $old=[Environment]::GetEnvironmentVariable('CARGO_INCREMENTAL','Process')
        try{
            $env:CARGO_INCREMENTAL='0'
            $messages=@(cargo +1.100.1 test --release --no-run --locked --offline --manifest-path native/media-experiment/Cargo.toml --bin nexora-host --target x86_64-pc-windows-msvc --target-dir $target --message-format=json --color never)
            $rc=$LASTEXITCODE
        }finally{[Environment]::SetEnvironmentVariable('CARGO_INCREMENTAL',$old,'Process')}
        if($rc){$messages|Out-Host;throw "Build failed for $v"}
        $exe=Resolve-OwnedTestExecutable $messages $src[$v] $target
        $bins[$v]=@{sha256=(Get-FileHash $exe.FullName -Algorithm SHA256).Hash.ToLowerInvariant();bytes=$exe.Length;commit=$trees[$v]}
        $exes[$v]=$exe
    }finally{Pop-Location}
}
$bins | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $export 'binaries.json') -Encoding utf8
$groups=if($hasCandidate){@('anchor','final')}else{@('anchor')}
foreach($group in $groups) {
    $a,$b=if($group -ceq 'anchor'){'v314','d'}else{'d','cand'}
    foreach($pair in 'ab1','ba1','ba2','ab2') {
        $order=if($pair.StartsWith('ab')){$a,$b}else{$b,$a}
        foreach($v in $order) {
            $slot="$group-$pair"
            $profile=Join-Path $env:RUNNER_TEMP "nx316-profile-$slot-$v"
            $text=Invoke-OwnedPerfBinary $exes[$v] $src[$v] $profile $v $slot
            if($env:LOCALAPPDATA -cne $originalAppData -or (Get-FileHash $exes[$v].FullName).Hash.ToLowerInvariant() -cne $bins[$v].sha256){throw 'Driver profile or test executable changed'}
            if($text -cnotmatch "NX316_PERF_SOURCE slot=$slot variant=$v commit=$($trees[$v]) tree=[0-9a-f]{40} run_sha=$head" -or
               $text -cnotmatch 'NX315_PERF_PASS cycles=100 tabs=50 reversals=12 presents=\d+ desktop=NOT_CAPTURED providers=OFF capture=OFF' -or
               $text -cnotmatch 'test result: ok\. 1 passed; 0 failed' -or
               $text -cnotmatch 'NX315_PERF_GEOMETRY dpi=(\d+) compact=(\d+x\d+) expanded=(\d+x\d+)'){throw "Incomparable run $slot $v"}
            $now=$Matches[0]; if($geometry -and $geometry -cne $now){throw 'Viewport/DPI mismatch'}; $geometry=$now
        }
    }
}
python tests/benchmark/island316/analyze.py $export; if($LASTEXITCODE){throw 'Independent raw reduction failed'}
if($hasCandidate) {
    $timedExport=$export
    $export=Join-Path $env:RUNNER_TEMP 'nx316-soak-data'
    [void](New-Item -ItemType Directory -Path $export)
    $profile=Join-Path $env:RUNNER_TEMP 'nx316-soak-child'
    $hash=(Get-FileHash $exes['cand'].FullName).Hash.ToLowerInvariant()
    if($hash -cne $bins['cand'].sha256){throw 'Candidate binary changed before soak'}
    $text=Invoke-OwnedPerfBinary $exes['cand'] $root $profile 'cand' 'soak'
    $end=Get-Content -LiteralPath (Join-Path $export 'final.txt') -Raw
    if($end -cnotmatch '^NX316_SOAK_COMPLETE duration_ms=(\d+) cycles=30 layouts=10/10/10 presents=\d+ own_window_closed=YES capture=OFF providers=OFF\s*$' -or [long]$Matches[1] -lt 900000 -or [long]$Matches[1] -ge 913000 -or
       $text -cnotmatch 'test result: ok\. 1 passed; 0 failed'){throw 'Unfinished bounded soak'}
    if($env:LOCALAPPDATA -cne $originalAppData){throw 'Driver profile changed'}
    python tests/benchmark/island316/soak_summary.py $export; if($LASTEXITCODE){throw 'Invalid raw soak trace'}
    @{candidate=$head;tree=(git rev-parse 'HEAD^{tree}').Trim();exe_sha256=$hash;physical='NOT_RUN';scope='900 s synthetic hosted own Island; numeric only; not a long-term leak test'}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $export 'manifest.json') -Encoding utf8
    $export=$timedExport
}
