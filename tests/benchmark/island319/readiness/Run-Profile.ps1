# Windows PowerShell 5.1 / PowerShell 7. Offline, no installs, no elevation or ExecutionPolicy change.
[CmdletBinding()]param([switch]$IConsentToSyntheticProfile,[ValidateSet('numeric','counters')][string]$Mode='numeric')
$ErrorActionPreference='Stop'
if(!$IConsentToSyntheticProfile){throw 'No consent switch supplied. Nothing was started.'}
$binary=Join-Path $PSScriptRoot 'nexora-island-owned-profile.exe'
$pin=([IO.File]::ReadAllText((Join-Path $PSScriptRoot 'fixture.sha256'))).Trim()
$dir=[IO.DirectoryInfo]::new($PSScriptRoot);while($null -ne $dir){if(($dir.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0){throw 'Use a trusted local directory without reparse points'};$dir=$dir.Parent}
if(([IO.File]::GetAttributes($binary) -band [IO.FileAttributes]::ReparsePoint) -ne 0){throw 'Unexpected link'}
$held=[IO.File]::Open($binary,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read);$hash=[Security.Cryptography.SHA256]::Create()
try{
$actual=([BitConverter]::ToString($hash.ComputeHash($held))).Replace('-','').ToLowerInvariant()
if($pin -cnotmatch '^[0-9a-f]{64}$' -or $actual -cne $pin){throw 'Fixture integrity mismatch. Nothing was started.'}
$out=Join-Path ([IO.Path]::GetTempPath()) ('NX-Island-Profile-'+[guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $out -ErrorAction Stop)
Write-Host "Session: $out`nCancel: Ctrl+C, or create an empty file named CANCEL inside this folder."
$p=$null
try{
 $psi=New-Object Diagnostics.ProcessStartInfo; $psi.FileName=$binary; $psi.Arguments="--owned-synthetic-$Mode"; $psi.WorkingDirectory=$out; $psi.UseShellExecute=$false
 $p=[Diagnostics.Process]::Start($psi);$deadline=[Diagnostics.Stopwatch]::StartNew();
 while(!$p.WaitForExit(200)){if($deadline.Elapsed.TotalSeconds -ge 105){throw 'External bound reached. This session did not pass.'}}
 $code=$p.ExitCode;if($code -ne 0){throw "Profile incomplete: exit $code. No physical PASS. Session: $out"}
 $expected=@('COMPLETE.txt','presents.csv','resources.csv','scopes.csv','summary.csv');$present=@(Get-ChildItem -LiteralPath $out -Force);if($present.Count -ne 5 -or ($present|Measure-Object -Property Length -Sum).Sum -gt 1048576){throw 'Invalid output inventory'}
 foreach($f in $present){if($f.Name -cnotin $expected -or $f.Length -le 0 -or $f.PSIsContainer -or ($f.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0){throw 'Unexpected output'}}
 if(([IO.File]::ReadAllText((Join-Path $out 'COMPLETE.txt'))).Trim() -cne "FIXTURE_COMPLETE owned_hwnd_destroyed=1 cycles_each=3 mode=$Mode"){throw 'Invalid outcome marker'}
 $rr=@(Import-Csv -LiteralPath (Join-Path $out 'summary.csv'));$routes=@('pc_ready','pc_unavailable','widgets','aurora');if($rr.Count -ne 4){throw 'Incomplete routes'}
 for($i=0;$i -lt 4;$i++){$r=$rr[$i];if($r.phase -cne $routes[$i] -or [int]$r.cycles -ne 3 -or [int]$r.successes -lt 3 -or [int]$r.successes -ne [int]$r.attempts -or [int]$r.pc_unexpected_draws -ne 0 -or ($i -eq 0 -and [int]$r.pc_ready_draws -le 0) -or ($i -eq 1 -and ([int]$r.pc_missing_draws -le 0 -or [int]$r.pc_ready_draws -ne 0))){throw 'Invalid numeric output'}}
 [pscustomobject]@{session=$out;pid=$p.Id;exit_code=$code;seconds=$deadline.Elapsed.TotalSeconds;mode=$Mode}
}finally{
 if($null -ne $p){if(!$p.HasExited){try{[IO.File]::Open((Join-Path $out 'CANCEL'),'CreateNew','Write','None').Dispose()}catch{};if(!$p.WaitForExit(2000)){$p.Kill();[void]$p.WaitForExit(2000)}};$p.Dispose()}
}
}finally{$hash.Dispose();$held.Dispose()}
