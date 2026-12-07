param(
    [Parameter(Mandatory=$true)][string]$NexoraExe,
    [Parameter(Mandatory=$true)][string]$LogDirectory
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:RUNNER_OS -ne 'Windows') {
    throw 'Explorer restart QA is restricted to the disposable hosted Windows runner.'
}
Add-Type -TypeDefinition @'
using System.Runtime.InteropServices;
public static class NexoraHostedShell
{
    [DllImport("user32.dll")] private static extern System.IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(System.IntPtr hwnd, out uint pid);
    public static uint Owner() {
        var hwnd = GetShellWindow();
        if (hwnd == System.IntPtr.Zero) return 0;
        return GetWindowThreadProcessId(hwnd, out uint pid) == 0 ? 0u : pid;
    }
}
'@
$shellOwner = [NexoraHostedShell]::Owner()
if ($shellOwner -eq 0) {
    Write-Host 'Hosted Explorer restart SKIP: the runner has no interactive desktop shell.'
    return
}
$explorerPath = Join-Path $env:windir 'explorer.exe'
$session = (Get-Process -Id $PID).SessionId
function Get-VerifiedShell([uint32]$owner) {
    if ($owner -eq 0) { return $null }
    $candidate = Get-Process -Id $owner -ErrorAction SilentlyContinue
    if (!$candidate -or $candidate.SessionId -ne $session -or $candidate.Path -ne $explorerPath) { return $null }
    return $candidate
}
$before = Get-VerifiedShell $shellOwner
if (!$before) {
    Write-Host 'Hosted Explorer restart SKIP: the desktop shell is not the expected same-session Explorer.'
    return
}

$watchRoot = Join-Path $env:RUNNER_TEMP ('NEXORA-shell-watch-' + [Guid]::NewGuid().ToString('N'))
$ready = Join-Path $watchRoot 'ready.txt'
$result = Join-Path $watchRoot 'result.txt'
$watch = $null
$requestedRestart = $false
try {
    $watch = Start-Process -FilePath $NexoraExe -ArgumentList "--qa-dock-hosted-shell-watch --data-dir `"$watchRoot`"" -WindowStyle Hidden -PassThru
    $until = (Get-Date).AddSeconds(10)
    while (!(Test-Path -LiteralPath $ready -PathType Leaf) -and !$watch.HasExited -and (Get-Date) -lt $until) {
        Start-Sleep -Milliseconds 150
    }
    if ($watch.HasExited -or !(Test-Path -LiteralPath $ready -PathType Leaf) -or
        (Get-Content -LiteralPath $ready -Raw) -ne [string]$shellOwner) {
        throw 'NEXORA did not prove its Dock and original Explorer were ready.'
    }
    if ([NexoraHostedShell]::Owner() -ne $shellOwner -or $before.HasExited) { throw 'Explorer changed before the isolated restart.' }

    # Exact shell process on this ephemeral test runner; never terminate Explorer by name.
    $requestedRestart = $true
    Stop-Process -InputObject $before -Force
    if (!$before.WaitForExit(5000)) { throw 'Hosted Explorer did not exit.' }
    $until = (Get-Date).AddSeconds(3)
    while ([NexoraHostedShell]::Owner() -eq 0 -and (Get-Date) -lt $until) { Start-Sleep -Milliseconds 150 }
    if ([NexoraHostedShell]::Owner() -eq 0) {
        Start-Process -FilePath $explorerPath -WindowStyle Hidden
    }
    $until = (Get-Date).AddSeconds(13)
    do {
        $replacement = Get-VerifiedShell ([NexoraHostedShell]::Owner())
        if ($replacement -and $replacement.Id -ne $shellOwner) { break }
        Start-Sleep -Milliseconds 150
    } while ((Get-Date) -lt $until)
    if (!$replacement -or $replacement.Id -eq $shellOwner) { throw 'A replacement Explorer shell was not confirmed.' }

    if (!$watch.WaitForExit(10000) -or $watch.ExitCode -ne 0 -or
        !(Test-Path -LiteralPath $result -PathType Leaf) -or
        (Get-Content -LiteralPath $result -Raw) -notmatch '^PASS: same Dock window survived') {
        throw 'NEXORA did not verify the same Dock window after Explorer was replaced.'
    }
    Copy-Item -LiteralPath $result -Destination (Join-Path $LogDirectory 'dock-shell-restart-result.txt')
    Write-Host 'Hosted Explorer restart changed the shell PID while the same NEXORA Dock survived and closed normally.'
} finally {
    if ($watch -and !$watch.HasExited) { Stop-Process -InputObject $watch -Force }
    if ($requestedRestart -and [NexoraHostedShell]::Owner() -eq 0) {
        Start-Process -FilePath $explorerPath -WindowStyle Hidden
    }
    $qaLog = Join-Path $watchRoot 'nexora.log'
    if (Test-Path -LiteralPath $qaLog -PathType Leaf) { Copy-Item -LiteralPath $qaLog -Destination (Join-Path $LogDirectory 'dock-shell-watch.log') }
}
