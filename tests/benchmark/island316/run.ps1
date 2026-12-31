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
function Resolve-OwnedTestExecutable([object[]]$messages,[string]$source,[string]$target) {
  $records = @($messages | ForEach-Object { ConvertFrom-Json -InputObject $_ -ErrorAction Stop })
  $finished = @($records | Where-Object { $_.reason -ceq 'build-finished' -and $_.success -eq $true })
  $artifacts = @($records | Where-Object {
    $_.reason -ceq 'compiler-artifact' -and $_.target.name -ceq 'nexora-host' -and
    ($_.target.kind -join ',') -ceq 'bin' -and ($_.target.crate_types -join ',') -ceq 'bin' -and
    $_.profile.test -eq $true -and $_.profile.opt_level -ceq '3' -and
    $_.features -ccontains 'gsmtc-media' -and $_.executable
  })
  if ($finished.Count -ne 1 -or $artifacts.Count -ne 1) { throw 'Expected exactly one successful release test artifact' }
  $artifact = $artifacts[0]
  $comparison = [StringComparison]::OrdinalIgnoreCase
  $expectedManifest = [IO.Path]::GetFullPath((Join-Path $source 'native/media-experiment/Cargo.toml'))
  $expectedMain = [IO.Path]::GetFullPath((Join-Path $source 'native/crates/nexora-host/src/main.rs'))
  if (![IO.Path]::IsPathFullyQualified([string]$artifact.manifest_path) -or
      ![IO.Path]::IsPathFullyQualified([string]$artifact.target.src_path) -or
      ![IO.Path]::IsPathFullyQualified([string]$artifact.executable) -or
      ![string]::Equals([IO.Path]::GetFullPath($artifact.manifest_path),$expectedManifest,$comparison) -or
      ![string]::Equals([IO.Path]::GetFullPath($artifact.target.src_path),$expectedMain,$comparison) -or
      @($artifact.filenames | Where-Object { [string]::Equals($_,$artifact.executable,$comparison) }).Count -ne 1) {
    throw 'Test executable does not belong to the expected source/manifest'
  }
  $targetDir = Get-Item -LiteralPath $target -Force
  if (!$targetDir.PSIsContainer -or ($targetDir.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'Unsafe build output directory'
  }
  $releaseDir = [IO.Path]::GetFullPath((Join-Path $targetDir.FullName 'x86_64-pc-windows-msvc/release'))
  $exePath = [IO.Path]::GetFullPath($artifact.executable)
  if (!$exePath.StartsWith($releaseDir + [IO.Path]::DirectorySeparatorChar,$comparison)) {
    throw 'Test executable escaped the exact Windows release target'
  }
  $exe = Get-Item -LiteralPath $exePath -Force
  if ($exe.PSIsContainer -or ($exe.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
      $exe.Name -cnotmatch '^nexora[_-]host-[0-9a-f]{16}\.exe$' -or $exe.Length -le 0) {
    throw 'Unexpected test executable file'
  }
  # No redirected path component between the selected executable and the fresh target root.
  for ($parent = $exe.Directory; $null -ne $parent; $parent = $parent.Parent) {
    if ($parent.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Reparse point in test build path' }
    if ([string]::Equals($parent.FullName,$targetDir.FullName,$comparison)) { return $exe }
  }
  throw 'Test executable escaped its fresh target directory'
}

# Only this compiled test binary receives the fresh LOCALAPPDATA and fixture flags.
# The driver and compiler retain the original environment. No fake hosted identity.
function Invoke-OwnedPerfBinary([IO.FileInfo]$exe,[string]$source,[string]$profile,[string]$variant,[string]$slot) {
  if (Test-Path -LiteralPath $profile) { throw 'Fresh test profile must not exist before launch' }
  $info = [Diagnostics.ProcessStartInfo]::new()
  $info.FileName = $exe.FullName
  $info.WorkingDirectory = $source
  $info.UseShellExecute = $false
  $info.RedirectStandardOutput = $true
  $info.RedirectStandardError = $true
  foreach ($arg in 'tray::island::perf_qa::hosted_owned_performance','--exact','--ignored','--test-threads=1','--nocapture') {
    $info.ArgumentList.Add($arg)
  }
  $info.Environment['LOCALAPPDATA'] = $profile
  $info.Environment['NEXORA_ISLAND_HOSTED_HWND'] = '1'
  $info.Environment['NEXORA_ISLAND_PERF_VARIANT'] = $variant
  $info.Environment['NEXORA_ISLAND_PERF_SLOT'] = $slot
  $proc = [Diagnostics.Process]::new()
  $proc.StartInfo = $info
  try {
    # Do this immediately before process creation, after all Cargo/VS work.
    [void](New-Item -ItemType Directory -Path $profile)
    $profileDir = Get-Item -LiteralPath $profile -Force
    if (!$profileDir.PSIsContainer -or ($profileDir.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        @(Get-ChildItem -LiteralPath $profileDir.FullName -Force).Count) {
      throw 'Fresh test profile guard failed before direct exec'
    }
    if (!$proc.Start()) { throw 'Exact test process could not start' }
    $stdout = $proc.StandardOutput.ReadToEndAsync()
    $stderr = $proc.StandardError.ReadToEndAsync()
    $timedOut = !$proc.WaitForExit(210000)
    if ($timedOut) {
      $proc.Kill($true) # disposable own test subtree only; no other process
      $proc.WaitForExit()
    }
    $text = $stdout.GetAwaiter().GetResult()
    $err = $stderr.GetAwaiter().GetResult()
    $record = [ordered]@{slot=$slot;arm=$variant;exit_code=$proc.ExitCode;timed_out=$timedOut;stdout=$text;stderr=$err}
    $record | ConvertTo-Json | Set-Content -Encoding utf8 -LiteralPath (Join-Path $export "$slot-$variant-process.json")
    $text | Out-Host
    if ($err) { $err | Out-Host }
    if ($timedOut) { throw 'Exact owned test subprocess exceeded 210s watchdog' }
    if ($proc.ExitCode -ne 0) {
      Write-Host "NX315_PERF_PROFILE_AFTER variant=$variant entries=$(@(Get-ChildItem -LiteralPath $profile -Force).Count)"
      throw "Exact owned test process failed: $variant ($($proc.ExitCode))"
    }
    return $text
  } finally {
    $proc.Dispose()
  }
}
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
