[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$DotNet,
    [Parameter(Mandatory)][string]$Application,
    [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{64}$')][string]$ExpectedStudioSha256,
    [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{64}$')][string]$ExpectedHostSha256,
    [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{40}$')][string]$SourceCommit,
    [Parameter(Mandatory)][string]$Output
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
if ($env:OS -cne 'Windows_NT') { throw 'Named Runtime WPF lifecycle requires Windows.' }
function Get-FixtureDigest([string]$Path) {
    $stream=[IO.File]::OpenRead($Path)
    try {
        $sha=[Security.Cryptography.SHA256]::Create()
        try { ([BitConverter]::ToString($sha.ComputeHash($stream))).Replace('-','').ToLowerInvariant() }
        finally { $sha.Dispose() }
    } finally { $stream.Dispose() }
}
if (![IO.Path]::IsPathRooted($DotNet) -or ![IO.File]::Exists($DotNet) -or
    ![IO.Path]::IsPathRooted($Application) -or ![IO.Path]::IsPathRooted($Output) -or
    [IO.Path]::GetFileName($Application) -cne 'Nexora.dll') { throw 'Exact absolute launch paths required.' }
$hostExe = Join-Path (Split-Path -LiteralPath $Application) 'native-runtime/nexora-host.exe'
if ((Get-FixtureDigest $Application) -cne $ExpectedStudioSha256 -or (Get-FixtureDigest $hostExe) -cne $ExpectedHostSha256) {
    throw 'Studio or embedded named Host did not match trusted fixture SHA.'
}
$ticket=[guid]::NewGuid().ToString('N')
$scratch=Join-Path (Split-Path -LiteralPath $Output) ('NEXORA-WPF-lifecycle-'+[guid]::NewGuid().ToString('N'))
if ((Test-Path -LiteralPath $scratch) -or (Test-Path -LiteralPath $Output)) { throw 'Fixture output already exists.' }
$null=[IO.Directory]::CreateDirectory($scratch)

function Invoke-WpfPhase([string]$Phase,[string]$Suffix) {
    $out=Join-Path $scratch "$Phase.stdout.txt"
    $err=Join-Path $scratch "$Phase.stderr.txt"
    $arg='"'+$Application+'" --qa-native-v13-lifecycle '+$Phase+' '+$ticket+$Suffix
    $p=Start-Process -FilePath $DotNet -ArgumentList $arg -WorkingDirectory (Split-Path -LiteralPath $Application) -WindowStyle Hidden -PassThru -RedirectStandardOutput $out -RedirectStandardError $err
    try {
        $id=$p.Id
        $creation=$p.StartTime.ToUniversalTime().ToFileTimeUtc().ToString([Globalization.CultureInfo]::InvariantCulture)
        if (!$p.WaitForExit(30000)) {
            $p.Kill()
            $null=$p.WaitForExit(2000)
            throw "Owned WPF phase $Phase exceeded its deadline."
        }
        $ended=[DateTime]::UtcNow.ToString('O')
        if ($p.ExitCode -ne 0) { throw "Owned WPF phase $Phase returned $($p.ExitCode)." }
        if ([IO.File]::ReadAllText($err).Trim()) { throw "Owned WPF phase $Phase emitted stderr." }
        $j=[IO.File]::ReadAllText($out) | ConvertFrom-Json
        if ($j.schema -cne 'nexora.named-wpf-phase.v13' -or $j.phase -cne $Phase -or
            $j.wpf_pid -ne $id -or $j.wpf_created_filetime -cne $creation -or $j.host_pid -le 0 -or $j.host_pid -eq $id -or
            $j.host_created_filetime -cnotmatch '^[1-9][0-9]{1,18}$' -or $j.monotonic_100ns -cnotmatch '^[1-9][0-9]{0,19}$' -or
            $j.host_working_set_bytes -le 0 -or $j.host_exit_verified -isnot [bool]) {
            throw "Owned WPF phase $Phase did not prove its process identity/counters."
        }
        return [ordered]@{probe=$j; process_exit_code=$p.ExitCode; process_exit_observed_utc=$ended}
    } finally { $p.Dispose() }
}

# Open the result with CreateNew before either process. A failure still keeps
# the first valid stage, the raw logs and a nonzero result, never a generic PASS.
$opened=[IO.File]::Open($Output,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::Read)
$report=[ordered]@{
    schema='nexora.named-wpf-lifecycle.v13'; source_commit=$SourceCommit
    app_sha256=$ExpectedStudioSha256; host_sha256=$ExpectedHostSha256
    outcome='FAIL'; first=$null; between_clients=$null; second=$null; failure_type=$null;
    started_utc=[DateTime]::UtcNow.ToString('O'); ended_utc=$null;
    scope='two separate headless WPF startup processes, one authenticated temporary Host; no tray, desktop, persistent production runtime or user profile'
}
try {
    $report.first=Invoke-WpfPhase 'start' ''
    $a=$report.first.probe
    if ($a.host_exit_verified -or [long]$a.host_created_filetime -lt [long]$a.wpf_created_filetime) {
        throw 'Initial WPF phase did not prove a newly started Host.'
    }
    # The first owned WPF process has exited. Verify the exact Host generation is
    # still alive before any second WPF process is launched.
    $stillRunning=[Diagnostics.Process]::GetProcessById([int]$a.host_pid)
    try {
        $when=$stillRunning.StartTime.ToUniversalTime().ToFileTimeUtc().ToString([Globalization.CultureInfo]::InvariantCulture)
        if ($stillRunning.HasExited -or $when -cne $a.host_created_filetime -or
            ![string]::Equals($stillRunning.MainModule.FileName,$hostExe,[StringComparison]::OrdinalIgnoreCase)) {
            throw 'The verified named Host generation did not survive the first WPF exit.'
        }
        $report.between_clients=[ordered]@{host_pid=$a.host_pid;host_created_filetime=$when;host_alive_after_first_exit=$true;observed_utc=[DateTime]::UtcNow.ToString('O')}
    } finally { $stillRunning.Dispose() }
    # Expire the shared 300 ms telemetry cache before asserting a fresh sample.
    Start-Sleep -Milliseconds 350
    $report.second=Invoke-WpfPhase 'reconnect' (' '+[string]$a.host_pid+' '+$a.host_created_filetime)
    $b=$report.second.probe
    if ($b.wpf_pid -eq $a.wpf_pid -or [long]$b.wpf_created_filetime -le [long]$a.wpf_created_filetime -or
        $b.host_pid -ne $a.host_pid -or $b.host_created_filetime -cne $a.host_created_filetime -or
        [uint64]$b.monotonic_100ns -le [uint64]$a.monotonic_100ns -or !$b.host_exit_verified) {
        throw 'The second WPF process did not reconnect and observe shutdown of the exact Host.'
    }
    $report.outcome='PASS'
} catch {
    $report.failure_type=$_.Exception.GetType().Name
    throw
} finally {
    $report.ended_utc=[DateTime]::UtcNow.ToString('O')
    $bytes=[Text.Encoding]::UTF8.GetBytes(($report|ConvertTo-Json -Depth 10))
    try { $opened.Write($bytes,0,$bytes.Length) } finally { $opened.Dispose() }
}
Write-Host 'PASS: two distinct WPF processes; verified same Host survived first exit and shut down after reconnect.'
