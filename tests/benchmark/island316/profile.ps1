# Separate, fixed diagnostic build on exact D. No instrumented measurements enter the A/B set.
$ErrorActionPreference='Stop'
$root=(Get-Location).Path; $head=$env:GITHUB_SHA
$src=Join-Path $env:RUNNER_TEMP 'nx316-profile-D-src'
$profile=Join-Path $env:RUNNER_TEMP 'nx316-profile-D-child'
$target=Join-Path $env:RUNNER_TEMP 'nx316-profile-D-target'
$export=Join-Path $env:RUNNER_TEMP 'nx316-probe-results'
$d='ae9a36605872882a7965ae38da058c3ee2cb6fa0'
if($env:GITHUB_ACTIONS -cne 'true' -or $env:GITHUB_REPOSITORY -cne 'Forz1k/NEXORA' -or $env:GITHUB_REF -cne 'refs/heads/design/island-3-1-6-final-readiness' -or
   $env:GITHUB_EVENT_NAME -cne 'push' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:RUNNER_OS -cne 'Windows' -or $env:RUNNER_ARCH -cne 'X64' -or
   (git rev-parse HEAD).Trim() -cne $head -or @(git status --porcelain --untracked-files=all).Count){throw 'Unexpected runner or source'}
foreach($n in 'RUSTFLAGS','CARGO_ENCODED_RUSTFLAGS','RUSTC_WRAPPER','RUSTC_WORKSPACE_WRAPPER','NX316_PROBE_TREE'){if([Environment]::GetEnvironmentVariable($n)){throw 'Unexpected override'}}
foreach($p in $src,$profile,$target,$export){if(Test-Path -LiteralPath $p){throw 'Fresh paths required'}}
[void](New-Item -ItemType Directory -Path $export)
. (Join-Path $PSScriptRoot 'process.ps1')
git -c core.autocrlf=false worktree add --detach $src $d; if($LASTEXITCODE){throw 'Cannot materialize D'}
if((git -C $src rev-parse 'HEAD^{tree}').Trim() -cne 'f7e861852fe1d38efe64cf43f717377d38c99c1c' -or @(git -C $src status --porcelain).Count){throw 'Wrong D source'}
# PowerShell's native stdout redirection is byte-preserving starting at 7.4.
if($PSVersionTable.PSVersion -lt [Version]'7.4'){throw 'Native byte-preserving redirection required'}
$patch=Join-Path $export 'profile-D.patch'
git cat-file blob "${head}:tests/benchmark/island316/profile-D.patch" > $patch
if($LASTEXITCODE -or (Get-FileHash $patch).Hash.ToLowerInvariant() -cne '29444e44d0e06e177bb8fcf51b9ad3e9e7d414150b297c004562c81416bb3bd6'){throw 'Wrong diagnostic overlay'}
git -C $src -c core.autocrlf=false apply --check --index $patch; if($LASTEXITCODE){throw 'Inapplicable diagnostic'}
git -C $src -c core.autocrlf=false apply --index $patch; if($LASTEXITCODE){throw 'Diagnostic overlay failed'}
$index=(git -C $src write-tree).Trim()
if($LASTEXITCODE -or $index -cne '158ca171b5e7a9f620cec7e2b7e255bb82a5b3cd'){throw 'Unexpected staged diagnostic tree'}
$env:NX316_PROBE_TREE=$index
Push-Location -LiteralPath $src
try{
    $old=[Environment]::GetEnvironmentVariable('CARGO_INCREMENTAL','Process')
    try{
        $env:CARGO_INCREMENTAL='0'
        $messages=@(cargo +1.100.1 test --release --no-run --locked --offline --manifest-path native/media-experiment/Cargo.toml --bin nexora-host --target x86_64-pc-windows-msvc --target-dir $target --message-format=json --color never)
        $rc=$LASTEXITCODE
    }finally{[Environment]::SetEnvironmentVariable('CARGO_INCREMENTAL',$old,'Process')}
    if($rc){$messages|Out-Host;throw 'Probe build failed'}
    $exe=Resolve-OwnedTestExecutable $messages $src $target
    $binHash=(Get-FileHash $exe.FullName).Hash.ToLowerInvariant()
    $raw=Invoke-OwnedPerfBinary $exe $src $profile 'd' 'profile'
    if($raw -cnotmatch "NX316_PROBE_SCOPE exact=D staged_tree=$index capture=OFF" -or $raw -cnotmatch 'test result: ok\. 1 passed; 0 failed' -or
       $raw -cnotmatch 'NX315_PERF_PASS cycles=100 tabs=50 reversals=12 presents=\d+ desktop=NOT_CAPTURED providers=OFF capture=OFF'){throw 'Incomplete separate diagnostic'}
    $probe=Join-Path $export 'probe'
    $items=@(Get-ChildItem -LiteralPath $probe -File -Force)
    if((($items.Name|Sort-Object) -join ',') -cne 'presents.csv,probe-frames.csv,probe.csv,resources.csv' -or @($items|Where-Object {$_.Length -le 12 -or $_.Length -gt 7MB -or ($_.Attributes -band [IO.FileAttributes]::ReparsePoint)}).Count){throw 'Unexpected probe results'}
    @{exact_D=$d;staged_diagnostic_tree=$index;trigger_head=$head;exe_sha256=$binHash;method='inclusive nested wall ns; per-phase and per-owned-successful-present call counts, not exclusive CPU. Calls versus pixels never mixed with ordinary timing results';physical='NOT_RUN'}|ConvertTo-Json|Set-Content -Encoding utf8 -LiteralPath (Join-Path $export 'manifest.json')
}finally{Pop-Location}
