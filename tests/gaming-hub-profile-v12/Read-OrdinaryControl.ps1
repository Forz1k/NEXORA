# Fresh hosted image only. No UI enumeration outside the one newly started Studio HWND.
[CmdletBinding()]param([string]$Studio,[string]$Target)
$ErrorActionPreference='Stop'
if($env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:GITHUB_REPOSITORY -cne 'Forz1k/NEXORA' -or $env:GITHUB_REF -cnotin @('refs/heads/feature/gaming-hub-v12-clean-prefix','refs/heads/feature/gaming-hub-v1-1-physical-visual') -or $env:GITHUB_EVENT_NAME -cne 'push'){throw 'Not a hosted E12 image'}
if($env:NEXORA_GAMING_PROFILE_LEASE_PROOF -or $env:NEXORA_ISOLATED_CLIPBOARD_QA -or $env:NexoraPresentMonLongQa){throw 'Ordinary UI must not inherit capture-fixture flags'}
if((Get-Item -LiteralPath $Studio).FullName -ine "$env:RUNNER_TEMP\gh10-final\Nexora.exe" -or (Get-Item -LiteralPath $Target).FullName -ine "$env:RUNNER_TEMP\NX-Gaming-Profile-QA\NexoraSyntheticPresent.exe"){throw 'Wrong paired image or synthetic target'}
$dir=Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'NEXORA'
if((Test-Path -LiteralPath $dir) -or @(Get-Process -Name Nexora -ErrorAction SilentlyContinue).Count){throw 'Ordinary image/profile not fresh, never touch it'}
[void][IO.Directory]::CreateDirectory($dir)
$data=@{Games=@(@{Name='E12 synthetic';Executable=$Target;Auto=$false;RecordSessions=$true});History=@()}
[IO.File]::WriteAllText((Join-Path $dir 'gaming-library-v1.json'),($data|ConvertTo-Json -Depth 5))
Add-Type -AssemblyName UIAutomationClient;Add-Type -AssemblyName UIAutomationTypes
$ui=[System.Windows.Automation.AutomationElement];$scope=[System.Windows.Automation.TreeScope]::Descendants
$s=Start-Process -FilePath $Studio -PassThru
function WithId($root,$name){
 $c=New-Object System.Windows.Automation.PropertyCondition($ui::AutomationIdProperty,$name)
 for($i=0;$i -lt 50;$i++){$e=$root.FindFirst($scope,$c);if($null -ne $e -and $e.Current.ProcessId -eq $s.Id){return $e};Start-Sleep -Milliseconds 100}
 throw "Missing own WPF element: $name"
}
try{
 for($i=0;$i -lt 120 -and !$s.HasExited;$i++){$s.Refresh();if($s.MainWindowHandle -ne 0){break};Start-Sleep -Milliseconds 100}
 if($s.HasExited -or !$s.MainWindowHandle -or $s.Path -ine $Studio){throw 'No exact ordinary Studio HWND'}
 $root=$ui::FromHandle($s.MainWindowHandle);if($root.Current.ProcessId -ne $s.Id){throw 'Changed owner'}
 $more=WithId $root 'NavMoreToggle';$more.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
 $nav=WithId $root 'GamingNav'
 $nav.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
 $hub=WithId $root 'GamingHubExpander';$hub.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
 $box=WithId $root 'GamingNextLaunchCapture';$value=$box.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState.ToString()
 $version=[Environment]::OSVersion.Version
 if($version.Build -eq 19045 -or $box.Current.IsEnabled -or $value -ne 'Off'){throw 'Unexpected product gate; this fixture never clicks a collection grant'}
 $r=@{os_major=$version.Major;os_build=$version.Build;actual_ordinary_studio=$true;owned_window_only=$true;saved_synthetic_profile=$true;toggle_enabled=$false;toggle_state=$value;clicked_start=$false;full_product_e2e='NOT_RUN_UNSUPPORTED_OS';provider_started_by_this_arm=$false}
 [IO.File]::WriteAllText("$env:RUNNER_TEMP/GamingHub-E12-ordinary-control.json",($r|ConvertTo-Json))
}finally{
 if(!$s.HasExited){[void]$s.CloseMainWindow();if(!$s.WaitForExit(2200)){$s.Kill();[void]$s.WaitForExit(2200)}};$s.Dispose()
}
