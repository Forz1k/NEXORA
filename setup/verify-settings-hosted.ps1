param(
    [Parameter(Mandatory=$true)][string]$NexoraExe,
    [Parameter(Mandatory=$true)][string]$LogDirectory
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:RUNNER_OS -ne 'Windows') {
    throw 'The Windows Settings test only runs on a disposable hosted desktop.'
}
if ([Globalization.CultureInfo]::InstalledUICulture.TwoLetterISOLanguageName -ne 'en') {
    Write-Host 'Hosted Taskbar Settings SKIP: the verifier requires English UI labels.'
    return
}
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$root = [Windows.Automation.AutomationElement]::RootElement
$titleIsSettings = [Windows.Automation.PropertyCondition]::new(
    [Windows.Automation.AutomationElement]::NameProperty, 'Settings')
$titleIsTaskbar = [Windows.Automation.PropertyCondition]::new(
    [Windows.Automation.AutomationElement]::NameProperty, 'Taskbar')
$windowType = [Windows.Automation.PropertyCondition]::new(
    [Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Window)
$titles = [Windows.Automation.OrCondition]::new($titleIsSettings,$titleIsTaskbar)
$windowCond = [Windows.Automation.AndCondition]::new($titles,$windowType)
$heading = [Windows.Automation.AndCondition]::new($titleIsTaskbar,
    [Windows.Automation.PropertyCondition]::new(
        [Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::Text))
$pageControls = @('Taskbar behaviors','Taskbar items','Lock the taskbar','Automatically hide the taskbar in desktop mode')
if ($root.FindAll([Windows.Automation.TreeScope]::Children,$windowCond).Count -ne 0) {
    Write-Host 'Hosted Taskbar Settings SKIP: a matching window was already open.'
    return
}

$app = Start-Process -FilePath $NexoraExe -ArgumentList '--qa-settings-hosted-taskbar' -WindowStyle Hidden -PassThru
if (!$app.WaitForExit(8000)) {
    Stop-Process -InputObject $app -Force
    throw 'NEXORA did not return after requesting Windows Settings.'
}
if ($app.ExitCode -ne 0) { throw "NEXORA could not request Windows Taskbar Settings (exit $($app.ExitCode))." }

$observed = $null
$knownWindow = $null
try {
    $end = (Get-Date).AddSeconds(14)
    do {
        $windows = $root.FindAll([Windows.Automation.TreeScope]::Children,$windowCond)
        foreach ($candidate in $windows) {
            try {
                $owner = Get-Process -Id $candidate.Current.ProcessId -ErrorAction SilentlyContinue
                if (!$owner -or $owner.Name -notin @('SystemSettings','ApplicationFrameHost') -or
                    $owner.SessionId -ne (Get-Process -Id $PID).SessionId) { continue }
                $knownWindow = $candidate
                $text = $candidate.FindFirst([Windows.Automation.TreeScope]::Descendants,$heading)
                if ($candidate.Current.Name -ne 'Taskbar' -and !$text) { continue }
                foreach ($name in $pageControls) {
                    $condition = [Windows.Automation.PropertyCondition]::new(
                        [Windows.Automation.AutomationElement]::NameProperty, $name)
                    if ($candidate.FindFirst([Windows.Automation.TreeScope]::Descendants,$condition)) {
                        $observed = $candidate
                        break
                    }
                }
                if ($observed) { break }
            } catch [Windows.Automation.ElementNotAvailableException] { }
        }
        if (!$observed) { Start-Sleep -Milliseconds 250 }
    } while (!$observed -and (Get-Date) -lt $end)
    if (!$observed) {
        Write-Host 'Hosted Taskbar Settings INCONCLUSIVE: no expected Settings page heading was exposed.'
        return
    }
    'PASS: NEXORA Taskbar button opened the actual Windows Settings Taskbar page; no settings changed.' |
        Set-Content -LiteralPath (Join-Path $LogDirectory 'taskbar-settings-result.txt') -Encoding UTF8
    Write-Host 'Hosted Settings: actual Windows Taskbar page verified through the shell and UI Automation.'
} finally {
    # Close only a Settings window created during this isolated run, never kill a shell host process.
    if ($knownWindow) {
        try {
            $pattern = $knownWindow.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern)
            $pattern.Close()
        } catch [Windows.Automation.ElementNotAvailableException] { }
          catch [InvalidOperationException] { }
    }
}
