# Windows PowerShell 5.1 / PowerShell 7. Offline, no installs, no elevation or ExecutionPolicy change.
[CmdletBinding()]param([switch]$IConsentToSyntheticProfile,[ValidateSet('numeric','counters')][string]$Mode='numeric')
$ErrorActionPreference='Stop'
if(!$IConsentToSyntheticProfile){throw 'No consent switch supplied. Nothing was started.'}
$binary=Join-Path $PSScriptRoot 'nexora-island-owned-profile.exe'
$pin=([IO.File]::ReadAllText((Join-Path $PSScriptRoot 'fixture.sha256'))).Trim()
if($pin -cnotmatch '^[0-9a-f]{64}$' -or (Get-FileHash -LiteralPath $binary -Algorithm SHA256).Hash -ine $pin){throw 'Fixture integrity mismatch. Nothing was started.'}
$out=Join-Path ([IO.Path]::GetTempPath()) ('NX-Island-Profile-'+[guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $out -ErrorAction Stop)
Write-Host "Session: $out`nCancel: Ctrl+C, or create an empty file named CANCEL inside this folder."
$p=$null
try{
 $psi=New-Object Diagnostics.ProcessStartInfo; $psi.FileName=$binary; $psi.Arguments="--owned-synthetic-$Mode"; $psi.WorkingDirectory=$out; $psi.UseShellExecute=$false
 $p=[Diagnostics.Process]::Start($psi);$deadline=[Diagnostics.Stopwatch]::StartNew();
 while(!$p.WaitForExit(200)){if($deadline.Elapsed.TotalSeconds -ge 105){throw 'External bound reached. This session did not pass.'}}
 $code=$p.ExitCode;if($code -ne 0){throw "Profile incomplete: exit $code. No physical PASS. Session: $out"}
 if(!(Test-Path -LiteralPath (Join-Path $out 'COMPLETE.txt') -PathType Leaf)){throw 'Missing completion marker'}
 [pscustomobject]@{session=$out;pid=$p.Id;exit_code=$code;seconds=$deadline.Elapsed.TotalSeconds;mode=$Mode}
}finally{
 if($null -ne $p){if(!$p.HasExited){try{[IO.File]::Open((Join-Path $out 'CANCEL'),'CreateNew','Write','None').Dispose()}catch{};if(!$p.WaitForExit(2000)){$p.Kill();[void]$p.WaitForExit(2000)}};$p.Dispose()}
}
