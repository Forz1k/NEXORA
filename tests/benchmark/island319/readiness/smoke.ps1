$ErrorActionPreference='Stop';$base='a84d269623e66b5f3d3337554234a2134628c004';$k='e474b119d70181064c284e8b1d03305121464fd9';$diag=$PSScriptRoot
$out=Join-Path $env:RUNNER_TEMP 'owned-profile-evidence';[void](mkdir $out);$pkg=Join-Path $out 'offline';[void](mkdir $pkg)
if($env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:RUNNER_OS -ne 'Windows' -or $env:GITHUB_REPOSITORY -cne 'Forz1k/NEXORA' -or (git rev-parse HEAD).Trim() -cne $env:GITHUB_SHA -or (git rev-parse "${base}^{tree}").Trim() -cne 'a4f35765f3b34fe74f345410d8d52e93145260ed'){throw 'Provenance rejection'}
foreach($p in 'native','src'){if((git rev-parse "HEAD:$p").Trim() -cne (git rev-parse "${k}:$p").Trim()){throw 'Product change'}}
foreach($path in (git diff --name-only $base HEAD)){if($path -cnotmatch '^(tests/benchmark/island319/readiness/|\.github/workflows/nexora-island-profile-readiness\.yml$)'){throw "Unexpected delta: $path"}}
function Check([string]$stage){if($LASTEXITCODE){throw "$stage failed: $LASTEXITCODE"}}
$src=Join-Path $env:RUNNER_TEMP 'owned-island-source';git worktree add --detach $src $base;Check worktree
$target=Join-Path $env:RUNNER_TEMP 'owned-release-target';$args1=@('+1.100.1','build','--release','--locked','--offline','--target','x86_64-pc-windows-msvc','--manifest-path',"$src/native/media-experiment/Cargo.toml",'--target-dir',$target)
cargo @args1;Check ordinary
$ordinary=Join-Path $out 'nexora-host-ordinary-media.exe';Copy-Item "$target/x86_64-pc-windows-msvc/release/nexora-host.exe" $ordinary
# True ordinary entry: known header-only identity and shutdown; no telemetry request, tray, or renderer.
$psi=[Diagnostics.ProcessStartInfo]::new($ordinary);$psi.UseShellExecute=$false;$psi.RedirectStandardInput=$true;$psi.RedirectStandardOutput=$true;$pr=[Diagnostics.Process]::Start($psi)
try{$wr=[IO.BinaryWriter]::new($pr.StandardInput.BaseStream);foreach($command in 1,3){$wr.Write([Text.Encoding]::ASCII.GetBytes('NX10'));$wr.Write([uint16]1);$wr.Write([uint16]$command);$wr.Write([uint32]$command);$wr.Write([uint32]0)};$wr.Flush();$pr.StandardInput.Close();if(!$pr.WaitForExit(5000) -or $pr.ExitCode -ne 0){throw 'ordinary EOF fail'};$br=[IO.BinaryReader]::new($pr.StandardOutput.BaseStream);foreach($cmd in 1,3){if([Text.Encoding]::ASCII.GetString($br.ReadBytes(4)) -cne 'NX10' -or $br.ReadUInt16() -ne 1 -or $br.ReadUInt16() -ne (32768+$cmd) -or $br.ReadUInt32() -ne $cmd -or $br.ReadUInt32() -ne 0){throw 'ordinary protocol mismatch'}}}finally{if(!$pr.HasExited){$pr.Kill()};$pr.Dispose()}
& $ordinary --owned-synthetic-numeric;if($LASTEXITCODE -ne 2){throw 'ordinary unexpected synthetic CLI'};Write-Host 'ORDINARY_IDENTITY_SHUTDOWN=PASS UNSUPPORTED_SYNTHETIC=EXIT2 ORDINARY_ROUTE_BENCH=NOT_RUN'
python "$diag/build_fixture.py" $src | Out-File "$out/generated-sources.json" -Encoding utf8;Check overlay
# Distinct target directory prevents incremental/fingerprint reuse of an ordinary binary.
$args1[-1]=Join-Path $env:RUNNER_TEMP 'owned-fixture-target';cargo @args1;Check diagnostic
$fixture=Join-Path $pkg 'nexora-island-owned-profile.exe';Copy-Item "$($args1[-1])/x86_64-pc-windows-msvc/release/nexora-host.exe" $fixture
(Get-FileHash $fixture).Hash.ToLowerInvariant() | Set-Content "$pkg/fixture.sha256" -Encoding ascii;Copy-Item "$diag/Run-Profile.ps1" $pkg
@{run_id=$env:GITHUB_RUN_ID;attempt=$env:GITHUB_RUN_ATTEMPT;source=$base;source_tree=(git rev-parse "${base}^{tree}");diag=$env:GITHUB_SHA;diag_tree=(git rev-parse 'HEAD^{tree}');target='x86_64-pc-windows-msvc';manifest='native/media-experiment/Cargo.toml';feature='gsmtc-media';rust=(rustc +1.100.1 -Vv);lock_sha256=(Get-FileHash "$src/native/media-experiment/Cargo.lock").Hash;ordinary_sha256=(Get-FileHash $ordinary).Hash;fixture_sha256=(Get-FileHash $fixture).Hash;ordinary_bytes=(Get-Item $ordinary).Length;fixture_bytes=(Get-Item $fixture).Length}|ConvertTo-Json -Depth 4|Set-Content "$out/provenance.json"
foreach($mode in 'counters','numeric'){$res=& "$pkg/Run-Profile.ps1" -IConsentToSyntheticProfile -Mode $mode;if(!$res -or $res.exit_code -ne 0){throw 'owner entry failed'};Copy-Item -LiteralPath $res.session -Destination "$out/$mode" -Recurse;python "$diag/validate.py" "$out/$mode" $mode "$out/$mode-reduced.json";Check numeric}
function New-Session{(New-Item -ItemType Directory -Path (Join-Path $env:RUNNER_TEMP ('NX-Island-Profile-'+[guid]::NewGuid().ToString('N')))).FullName}
function Start-Fixture($d,$arg){$ps=[Diagnostics.ProcessStartInfo]::new($fixture,$arg);$ps.UseShellExecute=$false;$ps.WorkingDirectory=$d;[Diagnostics.Process]::Start($ps)}
function Expect($p,$code,$dir){try{if(!$p.WaitForExit(12000) -or $p.ExitCode -ne $code -or (Test-Path "$dir/COMPLETE.txt")){throw "Expected $code; process $($p.Id) HasExited=$($p.HasExited) actual=$($p.ExitCode)"};Write-Host "CONTROL exit=$code closed_pid=$($p.Id) complete=false"}finally{if(!$p.HasExited){$p.Kill()};$p.Dispose()}}
$d=New-Session;$mutex=[Threading.Mutex]::new($false,'Local\NEXORA.IntelligentDesktop.Island.v1');try{Expect (Start-Fixture $d '--owned-synthetic-numeric') 23 $d}finally{$mutex.Dispose()}
$d=New-Session;Expect (Start-Fixture $d '--control-watchdog') 124 $d
$d=New-Session;$p=Start-Fixture $d '--owned-synthetic-numeric';$limit=[Diagnostics.Stopwatch]::StartNew();while(!(Test-Path "$d/resources.csv") -and $limit.ElapsedMilliseconds -lt 4000){Start-Sleep -Milliseconds 20};[IO.File]::Create("$d/CANCEL").Dispose();Expect $p 122 $d
$d=New-Session;$old=Get-Acl -LiteralPath $d;$acl=Get-Acl -LiteralPath $d;$sid=[Security.Principal.WindowsIdentity]::GetCurrent().User;$acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($sid,[Security.AccessControl.FileSystemRights]::CreateFiles,[Security.AccessControl.AccessControlType]::Deny));Set-Acl -LiteralPath $d -AclObject $acl
try{Expect (Start-Fixture $d '--owned-synthetic-numeric') 20 $d}finally{Set-Acl -LiteralPath $d -AclObject $old}
$d=New-Session;[IO.File]::WriteAllText("$d/marker",'preserve');Expect (Start-Fixture $d '--owned-synthetic-numeric') 20 $d;if((Get-Content "$d/marker") -cne 'preserve'){throw 'unrelated file modified'}
Write-Host 'CONTROLS=collision,hard-timeout,cancel,denied-output,nonfresh-output PASS; no external PID termination'
