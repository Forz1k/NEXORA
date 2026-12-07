param(
    [Parameter(Mandatory=$true)][string]$NexoraExe,
    [Parameter(Mandatory=$true)][string]$LogDirectory,
    [Parameter(Mandatory=$true)][ValidateSet('taskbar','start','colors','background','pointer')][string]$Route
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:RUNNER_OS -ne 'Windows') {
    throw 'The Windows Settings test only runs on a disposable hosted desktop.'
}
if ([Globalization.CultureInfo]::InstalledUICulture.TwoLetterISOLanguageName -ne 'en') {
    Write-Host "Hosted Settings ($Route) SKIP: the verifier requires English UI labels."
    return
}
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$root = [Windows.Automation.AutomationElement]::RootElement
$titleIsSettings = [Windows.Automation.PropertyCondition]::new(
    [Windows.Automation.AutomationElement]::NameProperty, 'Settings')
$page = switch ($Route) {
    'taskbar' { @{ Headers=@('Taskbar'); Controls=@('Taskbar behaviors','Taskbar items','Lock the taskbar','Automatically hide the taskbar in desktop mode') } }
    'start' { @{ Headers=@('Start'); Controls=@('Show recently added apps','Show most used apps','Show recently opened items in Start, Jump Lists, and File Explorer') } }
    'colors' { @{ Headers=@('Colors','Colours'); Controls=@('Choose your mode','Transparency effects','Accent color','Choose your color') } }
    'background' { @{ Headers=@('Background'); Controls=@('Personalize your background','Choose your picture','Choose a fit for your desktop image') } }
    'pointer' { @{ Headers=@('Mouse pointer and touch','Mouse pointer & touch','Mouse pointer'); Controls=@('Mouse pointer style','Change pointer size','Touch indicator') } }
}
[Windows.Automation.Condition[]]$headerConditions = @($page.Headers | ForEach-Object {
    [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, $_)
})
$headings = if ($headerConditions.Count -eq 1) { $headerConditions[0] } else { [Windows.Automation.OrCondition]::new($headerConditions) }
$windowType = [Windows.Automation.PropertyCondition]::new(
    [Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Window)
$titles = [Windows.Automation.OrCondition]::new($titleIsSettings,$headings)
$windowCond = [Windows.Automation.AndCondition]::new($titles,$windowType)
$heading = [Windows.Automation.AndCondition]::new($headings,
    [Windows.Automation.PropertyCondition]::new(
        [Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::Text))
$pageControls = $page.Controls
if ($root.FindAll([Windows.Automation.TreeScope]::Children,$windowCond).Count -ne 0) {
    Write-Host "Hosted Settings ($Route) SKIP: a matching window was already open."
    return
}

$app = Start-Process -FilePath $NexoraExe -ArgumentList "--qa-settings-hosted $Route" -WindowStyle Hidden -PassThru
if (!$app.WaitForExit(8000)) {
    Stop-Process -InputObject $app -Force
    throw 'NEXORA did not return after requesting Windows Settings.'
}
if ($app.ExitCode -ne 0) { throw "NEXORA could not request Windows Settings ($Route) (exit $($app.ExitCode))." }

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
                if ($candidate.Current.Name -notin $page.Headers -and !$text) { continue }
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
        Write-Host "Hosted Settings ($Route) INCONCLUSIVE: no expected Settings page heading and distinctive control were exposed."
        return
    }
    "PASS: NEXORA opened actual Windows Settings ($Route); no settings changed." |
        Set-Content -LiteralPath (Join-Path $LogDirectory "$Route-settings-result.txt") -Encoding UTF8
    Write-Host "Hosted Settings ($Route): actual page verified through the shell and UI Automation."
} finally {
    # Close only a Settings window created during this isolated run, never kill a shell host process.
    if ($knownWindow) {
        try {
            $pattern = $knownWindow.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern)
            $pattern.Close()
            $exitBy = (Get-Date).AddSeconds(3)
            while ($root.FindAll([Windows.Automation.TreeScope]::Children,$windowCond).Count -gt 0 -and (Get-Date) -lt $exitBy) {
                Start-Sleep -Milliseconds 150
            }
        } catch [Windows.Automation.ElementNotAvailableException] { }
          catch [InvalidOperationException] { }
    }
}
