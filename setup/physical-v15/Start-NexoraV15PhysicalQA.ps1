[CmdletBinding()]
param([switch]$RunSafe,[switch]$ConfirmRuntimeSoak)
$ErrorActionPreference = 'Stop'
if ($env:OS -cne 'Windows_NT' -or ![Environment]::Is64BitProcess) { throw 'Use ordinary-user 64-bit Windows PowerShell or PowerShell.' }
if ($ConfirmRuntimeSoak -and !$RunSafe) { throw 'An hour requires both -RunSafe and -ConfirmRuntimeSoak.' }
. (Join-Path $PSScriptRoot 'NexoraPhysicalPackage.ps1')

function Invoke-PhysicalChild([string]$File,[string[]]$Arguments,[string]$Prefix,[int]$Timeout) {
    $psi = [Diagnostics.ProcessStartInfo]::new()
    $psi.FileName=$File
    $psi.UseShellExecute=$false
    $psi.CreateNoWindow=$true
    $psi.RedirectStandardOutput=$true
    $psi.RedirectStandardError=$true
    $psi.Arguments=($Arguments | ForEach-Object {
        if ($_ -match '"|[\r\n]' -or $_.EndsWith('\')) { throw 'Invalid owned child argument.' }
        '"' + $_ + '"'
    }) -join ' '
    foreach ($name in @($psi.EnvironmentVariables.Keys)) {
        if ($name -match '^(DOTNET_|CORECLR_|COR_|COMPLUS_)') { $psi.EnvironmentVariables.Remove($name) }
    }
    $psi.EnvironmentVariables['DOTNET_ROOT']=$stage
    $psi.EnvironmentVariables['DOTNET_ROOT_X64']=$stage
    $psi.EnvironmentVariables['DOTNET_MULTILEVEL_LOOKUP']='0'
    $psi.EnvironmentVariables['DOTNET_CLI_TELEMETRY_OPTOUT']='1'
    $process = [Diagnostics.Process]::new()
    $process.StartInfo=$psi
    $owned=$false; $stdout=$null; $stderr=$null
    try {
        $stdout=[IO.File]::Open("$Prefix.stdout.txt",[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::Read)
        $stderr=[IO.File]::Open("$Prefix.stderr.txt",[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::Read)
        $owned=$process.Start()
        if (!$owned) { throw 'Owned QA child did not start.' }
        $outTask=$process.StandardOutput.BaseStream.CopyToAsync($stdout)
        $errTask=$process.StandardError.BaseStream.CopyToAsync($stderr)
        if (!$process.WaitForExit($Timeout)) { return [pscustomobject]@{status='TIMEOUT';exit_code=$null} }
        if (![Threading.Tasks.Task]::WaitAll([Threading.Tasks.Task[]]@($outTask,$errTask),3000)) {
            return [pscustomobject]@{status='INCOMPLETE';exit_code=$process.ExitCode}
        }
        $stdout.Flush($true); $stderr.Flush($true)
        return [pscustomobject]@{status='EXITED';exit_code=$process.ExitCode}
    } finally {
        if ($owned -and !$process.HasExited) {
            # Never enumerate or stop arbitrary processes. This is the original
            # owned shell handle; the separately owned Host has its own bounds.
            try { $process.Kill(); $null=$process.WaitForExit(2000) } catch { }
        }
        $process.Dispose()
        if ($stdout) { $stdout.Dispose() }
        if ($stderr) { $stderr.Dispose() }
    }
}

$pin=Read-PhysicalRunnerPin (Join-Path $PSScriptRoot 'EXPECTED_BUILD.json')
Test-NexoraPhysicalOuterFiles -Root $PSScriptRoot -Pin $pin
$zip=Join-Path $PSScriptRoot 'NEXORA_Interactive_QA_Runner_V8.zip'
$required=@(Get-Content -LiteralPath (Join-Path $PSScriptRoot 'RUNNER_REQUIRED.txt') -Encoding ascii)
if (!$RunSafe) {
    $verified=Test-NexoraPhysicalRunnerArchive -Zip $zip -Pin $pin -Required $required
    $verified | ConvertTo-Json
    Write-Host 'Integrity verified on the untouched Runner ZIP. Nothing extracted or started.'
    return
}

$temp=[IO.Path]::GetFullPath([IO.Path]::GetTempPath())
Assert-PhysicalRealPath $temp
$disk=[IO.DriveInfo]::new([IO.Path]::GetPathRoot($temp))
if ($disk.DriveType -ne [IO.DriveType]::Fixed -or $disk.DriveFormat -cne 'NTFS' -or $disk.AvailableFreeSpace -lt 2GB) {
    throw 'Physical tests require a local NTFS temporary folder with at least 2 GiB free.'
}
$dir=Join-Path $temp ('NEXORA-V15-Physical-'+[Guid]::NewGuid().ToString('N'))
if (Test-Path -LiteralPath $dir) { throw 'Run directory already exists.' }
$null=[IO.Directory]::CreateDirectory($dir)
$stage=Join-Path $dir 'runner'
$log=Join-Path $dir 'physical-dispatch.ndjson'
$utf8=[Text.UTF8Encoding]::new($false)
function Record($Entry) {
    $Entry.utc=[DateTimeOffset]::UtcNow.ToString('O')
    $bytes=$utf8.GetBytes(($Entry | ConvertTo-Json -Compress -Depth 8)+[Environment]::NewLine)
    $stream=[IO.File]::Open($log,[IO.FileMode]::Append,[IO.FileAccess]::Write,[IO.FileShare]::Read)
    try { $stream.Write($bytes,0,$bytes.Length); $stream.Flush($true) }
    finally { $stream.Dispose() }
}

$selected=@('native-scanner','native-host','ipc-negative','native-runtime-v14-smoke','native-gpu')
if ($ConfirmRuntimeSoak) { $selected += 'native-runtime-soak' }
Record ([ordered]@{kind='start';schema='nexora.physical.dispatch.v15';source=$pin.sourceCommit;tree=$pin.sourceTree
    inner_sha256=$pin.runnerZipSha256;manifest_sha256=$pin.runnerManifestSha256;selected=$selected;physical_acceptance=$false})
Write-Host "Live dispatch evidence: $log"
$known=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$results=[Collections.Generic.List[object]]::new()
try {
    $verified=Test-NexoraPhysicalRunnerArchive -Zip $zip -Pin $pin -Required $required -Stage $stage
    Record ([ordered]@{kind='zip_verified_and_staged';verification=$verified})
    $pre=Invoke-PhysicalChild (Join-Path $stage 'dotnet.exe') @('--list-runtimes') (Join-Path $dir 'bundled-runtime') 15000
    $runtimeFile=Join-Path $dir 'bundled-runtime.stdout.txt'
    if ($pre.status -cne 'EXITED' -or $pre.exit_code -ne 0 -or (Get-Item -LiteralPath $runtimeFile).Length -gt 16384) {
        throw 'Bundled .NET preflight could not complete.'
    }
    $lines=Get-Content -LiteralPath $runtimeFile
    foreach ($fx in @('Microsoft.NETCore.App','Microsoft.WindowsDesktop.App')) {
        $expected=Join-Path (Join-Path $stage 'shared') $fx
        if ($lines -cnotcontains "$fx 10.0.15 [$expected]") { throw "Required runtime not resolved from bundled directory: $fx" }
    }
    Record ([ordered]@{kind='bundled_runtime_verified';runtime='10.0.15';dependency='shipped binaries only'})
    $outside=@('tray-menu-reopen','posted-explorer-restart','dpi-monitor-topology','games-presentmon-a-b-c-d',
        'gui-candidate-performance','native-cleanup-executor','privileged-process-actions','system-network-changes')
    if (!$ConfirmRuntimeSoak) { $outside += 'native-runtime-soak' }
    foreach($name in $outside) {
        Record ([ordered]@{kind='not_run';scenario=$name;reason='Separate scope/authorization; this dispatcher does not launch it.'})
    }
    $engine=if($PSVersionTable.PSEdition -eq 'Core') { Join-Path $PSHOME 'pwsh.exe' } else { Join-Path $PSHOME 'powershell.exe' }
    $launcher=Join-Path $stage 'Run-Video-QA.ps1'
    $shortPassed=$false
    foreach ($name in $selected) {
        if ($name -ceq 'native-runtime-soak' -and !$shortPassed) {
            $result=[ordered]@{kind='scenario_finished';scenario=$name;status='NOT_RUN';reason='Exact bounded Runtime smoke not passed.'}
            Record $result; $results.Add($result); continue
        }
        Record ([ordered]@{kind='scenario_started';scenario=$name})
        Write-Host "Running $name; native evidence is in new NEXORA-QA-V5-* subfolders of $dir"
        $argsForCase=@('-NoLogo','-NoProfile','-NonInteractive','-File',$launcher,'-Scenario',$name)
        $deadline=120000
        if ($name -ceq 'native-runtime-soak') { $argsForCase += '-ConfirmRuntimeSoak'; $deadline=4080000 }
        $before=[DateTimeOffset]::UtcNow
        $child=Invoke-PhysicalChild $engine $argsForCase (Join-Path $dir $name) $deadline
        $after=[DateTimeOffset]::UtcNow
        $new=@(Get-ChildItem -LiteralPath $dir -Directory -Force -Filter 'NEXORA-QA-V5-*' | Where-Object { !$known.Contains($_.Name) })
        foreach($item in $new) { $null=$known.Add($item.Name) }
        $path=$null
        if ($child.status -cne 'EXITED') {
            $grade=[pscustomobject]@{status='INCOMPLETE'; reason="Owned Runner process: $($child.status)"}
        } elseif ($new.Count -gt 1) {
            $grade=[pscustomobject]@{status='INVALID_EVIDENCE'; reason='More than one new owned scenario report folder.'}
        } elseif ($new.Count -eq 1) {
            $path=Join-Path $new[0].FullName 'runner.v5.json'
            $grade=Get-NexoraPhysicalScenarioResult -Report $path -Scenario $name -Pin $pin -ExitCode $child.exit_code -NotBefore $before -NotAfter $after
        } else {
            $grade=[pscustomobject]@{status='INCOMPLETE'; reason='No new final Runner report, irrespective of process exit.'}
        }
        $result=[ordered]@{kind='scenario_finished';scenario=$name;status=$grade.status;exit_code=$child.exit_code;report=$path;reason=$grade.reason}
        Record $result; $results.Add($result)
        if ($name -ceq 'native-runtime-v14-smoke') { $shortPassed=$grade.status -ceq 'PASS' }
        Write-Host "$($grade.status): $name"
    }
    $status=if (@($results | Where-Object status -CNE 'PASS').Count) {'INCOMPLETE'} else {'SELECTED_SCOPE_PASSED'}
    Record ([ordered]@{kind='dispatcher_finished';status=$status;physical_acceptance=$false})
    if ($status -ceq 'INCOMPLETE') { exit 3 }
} catch {
    Record ([ordered]@{kind='dispatcher_stopped';status='INCOMPLETE';reason=$_.Exception.Message;physical_acceptance=$false})
    throw
} finally {
    try { Write-Host ('Result archive: ' + (Export-NexoraPhysicalEvidence -Root $dir)) }
    catch { Write-Warning ('Result archive unavailable; raw evidence kept at ' + $dir + ': ' + $_.Exception.Message) }
}
