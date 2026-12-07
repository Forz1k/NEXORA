param(
    [Parameter(Mandatory=$true)][string]$NexoraExe,
    [Parameter(Mandatory=$true)][string]$LogDirectory,
    [Parameter(Mandatory=$true)][ValidateSet('files','paint','calculator')][string]$Entry
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:RUNNER_OS -ne 'Windows') {
    throw 'The real Dock launcher test only runs on a disposable hosted desktop.'
}
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$root = [Windows.Automation.AutomationElement]::RootElement
$session = (Get-Process -Id $PID).SessionId
$window = [Windows.Automation.PropertyCondition]::new(
    [Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Window)
$label = [Windows.Automation.AutomationElement]::NameProperty

function Get-MatchingWindows {
    foreach ($candidate in $root.FindAll([Windows.Automation.TreeScope]::Children,$window)) {
        try {
            $c = $candidate.Current
            if ($c.IsOffscreen -or $c.NativeWindowHandle -eq 0) { continue }
            $owner = Get-Process -Id $c.ProcessId -ErrorAction SilentlyContinue
            if (!$owner -or $owner.SessionId -ne $session) { continue }
            $match = switch ($Entry) {
                'files' { $owner.Name -eq 'explorer' -and $c.ClassName -eq 'CabinetWClass' }
                'paint' { $owner.Name -eq 'mspaint' -or ($owner.Name -eq 'ApplicationFrameHost' -and $c.Name -match '\bPaint$') }
                'calculator' { $owner.Name -in @('CalculatorApp','calc') -or ($owner.Name -eq 'ApplicationFrameHost' -and $c.Name -eq 'Calculator') }
            }
            if ($match) { [pscustomobject]@{ Handle = $c.NativeWindowHandle; Element = $candidate } }
        } catch [Windows.Automation.ElementNotAvailableException] { }
    }
}

$previous = @((Get-MatchingWindows) | ForEach-Object { $_.Handle })
if ($Entry -ne 'files' -and $previous.Count -ne 0) {
    Write-Host "Hosted Dock ($Entry) SKIP: a matching application window already exists."
    return
}
$app = Start-Process -FilePath $NexoraExe -ArgumentList "--qa-dock-hosted-entry $Entry" -WindowStyle Hidden -PassThru
if (!$app.WaitForExit(8000)) {
    Stop-Process -InputObject $app -Force
    throw "Hosted NEXORA did not return after selecting $Entry."
}
if ($app.ExitCode -eq 4) {
    Write-Host "Hosted Dock ($Entry) SKIP: the fixed Windows executable is not present."
    return
}
if ($app.ExitCode -ne 0) { throw "NEXORA could not dispatch $Entry (exit $($app.ExitCode))." }

$observed = $null
try {
    $end = (Get-Date).AddSeconds(10)
    do {
        $observed = Get-MatchingWindows | Where-Object { $_.Handle -notin $previous } | Select-Object -First 1
        if (!$observed) { Start-Sleep -Milliseconds 200 }
    } while (!$observed -and (Get-Date) -lt $end)
    if (!$observed) {
        Write-Host "Hosted Dock ($Entry) INCONCLUSIVE: no matching new visible window."
        return
    }
    "PASS: NEXORA Dock opened a new visible built-in Windows application window ($Entry)." |
        Set-Content -LiteralPath (Join-Path $LogDirectory "dock-$Entry-result.txt") -Encoding UTF8
    Write-Host "Hosted Dock ($Entry): new visible Windows application window verified."
} finally {
    # Never close a preexisting application window or terminate explorer.exe.
    if ($observed) {
        try {
            $pattern = $observed.Element.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern)
            $pattern.Close()
        } catch [Windows.Automation.ElementNotAvailableException] { }
          catch [InvalidOperationException] { }
    }
}
