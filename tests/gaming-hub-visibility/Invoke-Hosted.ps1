[CmdletBinding()]param([Parameter(Mandatory)][string]$Studio)
$ErrorActionPreference='Stop'
if(!$IsWindows -or $env:GITHUB_REPOSITORY -cne 'Forz1k/NEXORA' -or $env:GITHUB_REF -cne 'refs/heads/feature/gaming-hub-v10-foreground-lease' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:GITHUB_EVENT_NAME -cne 'push' -or $env:RUSTFLAGS -or $env:NEXORA_GAMING_ISLAND_LOCAL_PRINT_QA){throw 'Wrong scope; ordinary hosted package only'}
$dir=Join-Path ([IO.Path]::GetTempPath()) ('NEXORA-clipboard-island-'+[Guid]::NewGuid().ToString('N'))
$exe=(Get-Item -LiteralPath $Studio).FullName
if((Split-Path -Leaf $exe) -cne 'Nexora.exe' -or !(Test-Path -LiteralPath (Join-Path (Split-Path -Parent $exe) 'island/nexora-host.exe'))){throw 'Exact Studio package absent'}
$psi=[Diagnostics.ProcessStartInfo]::new($exe);$psi.UseShellExecute=$false
foreach($k in 'NEXORA_ISOLATED_CLIPBOARD_QA','NEXORA_ISLAND_PACKAGE_EXPECT_AUTH','NEXORA_GAMING_ISLAND_LINK_QA','NEXORA_GAMING_FOREGROUND_PROOF'){$psi.Environment[$k]='1'}
foreach($a in @('--qa-clipboard-island-package-hosted','--data-dir',$dir)){[void]$psi.ArgumentList.Add($a)}
$p=[Diagnostics.Process]::Start($psi)
try{
 $done=$p.WaitForExit(65000);$src=Join-Path $dir 'gaming-hud-own.json'
 if(Test-Path -LiteralPath $src -PathType Leaf){$f=Get-Item -LiteralPath $src;if($f.Length -le 0 -or $f.Length -gt 8192 -or ($f.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Invalid receipt'};Copy-Item -LiteralPath $src "$env:RUNNER_TEMP/GamingHub-Foreground-Visibility.json"}
 if(!$done -or $p.ExitCode -ne 0){throw 'Actual owned visibility/geometry qualification failed; see typed stage if available'}
 $r=Get-Content -Raw -LiteralPath $src|ConvertFrom-Json
 $expected=@('EXACT_WINDOWED_WRONG_GENERATION_REFUSED','REAL_REGISTER_CONFLICT_RELEASE','OWN_MONITOR_COVERED_NO_EXCLUSIVE_CLAIM','OWN_ISLAND_VISIBLE','AUTHENTICATED_OWN_HIDE','EXPLICIT_CLEAR_RESTORED','ORIGINAL_DEADLINE_RESTORED_NO_FOCUS_LOSS')
 if(($r.steps -join '|') -cne ($expected -join '|') -or $r.physical_game -or $r.physical_key -or $r.observed_hide_ms -lt 5500 -or $r.observed_hide_ms -gt 10000){throw 'Unexpected receipt'}
 if((Get-Content -Raw -LiteralPath (Join-Path $dir 'gaming-island-link.txt')).Trim() -cne 'ORDINARY_VERIFIED_PAIR V2_HELLO OWNED_TRANSPORT_ALIVE OWNED_EXIT'){throw 'Normal verified pair did not close cleanly'}
}finally{if(!$p.HasExited){$p.Kill($false);[void]$p.WaitForExit(4000)};$p.Dispose()}
