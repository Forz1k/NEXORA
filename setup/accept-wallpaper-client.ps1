[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$InstallerPath,
    [Parameter(Mandatory)][ValidatePattern('^[0-9A-Fa-f]{64}$')][string]$ExpectedSha256,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$SyntheticMp4Path,
    [ValidatePattern('^[0-9A-Fa-f]{64}$')][string]$ExpectedMp4Sha256,
    [switch]$VerifyForegroundPolicy,
    [ValidateRange(0,120)][int]$PerformanceSeconds = 0,
    [switch]$DisposableMachine
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($PerformanceSeconds -gt 0 -and $PerformanceSeconds -lt 15) { throw 'Use zero to skip, or 15 to 120 seconds per performance phase.' }
if (!$DisposableMachine) { throw 'Use an isolated, disposable Windows 10 client and pass -DisposableMachine.' }
if ($PSVersionTable.PSEdition -ne 'Desktop') { throw 'Run this harness using Windows PowerShell 5.1.' }
$os = Get-CimInstance Win32_OperatingSystem
if ([int]$os.ProductType -ne 1 -or [int]$os.BuildNumber -ne 19045 -or
    $env:PROCESSOR_ARCHITECTURE -ne 'AMD64' -or ![Environment]::UserInteractive) {
    throw 'Windows 10 22H2 x64 with an interactive desktop is required.'
}
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
if ([Security.Principal.WindowsPrincipal]::new($identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run as a standard, non-elevated user.'
}
$installer = (Resolve-Path -LiteralPath $InstallerPath).ProviderPath
if ((Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash -ne $ExpectedSha256) { throw 'Installer SHA-256 mismatch.' }
$video = $null
if ([bool]$SyntheticMp4Path -xor [bool]$ExpectedMp4Sha256) {
    throw 'Pass both the local synthetic H.264 path and its trusted SHA-256, or neither.'
}
if ($SyntheticMp4Path) {
    $video = (Resolve-Path -LiteralPath $SyntheticMp4Path).ProviderPath
    if (!(Test-Path -LiteralPath $video -PathType Leaf) -or [IO.Path]::GetExtension($video) -ne '.mp4' -or
        (Get-FileHash -LiteralPath $video -Algorithm SHA256).Hash -ne $ExpectedMp4Sha256) {
        throw 'The local synthetic MP4 does not match the expected file and SHA-256.'
    }
}
$root = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $root) { throw 'Output directory must not already exist.' }
$reg = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\NEXORA-Desktop-PerUser_is1'
$profilePath = Join-Path $env:LOCALAPPDATA 'NEXORA'
$defaultInstall = Join-Path $env:LOCALAPPDATA 'Programs\NEXORA'
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'NEXORA.lnk'
$startup = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name NEXORA -ErrorAction SilentlyContinue
if ((Test-Path -LiteralPath $reg) -or (Test-Path -LiteralPath $profilePath) -or
    (Test-Path -LiteralPath $shortcut) -or (Test-Path -LiteralPath $defaultInstall) -or
    ($null -ne $startup) -or (Get-Process Nexora -ErrorAction SilentlyContinue)) {
    throw 'A clean test account is required. Existing data was not touched.'
}

Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
# Native top-level owner enumeration is used only to find the test application's modal window.
# UI Automation's desktop tree can place a visible owned HWND outside its direct children.
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class NexoraQaModal {
    private delegate bool EnumCallback(IntPtr hwnd, IntPtr param);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect bounds);
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    public static bool BoundsMatch(IntPtr hwnd, int x, int y, int width, int height) {
        Rect bounds;
        return GetWindowRect(hwnd, out bounds) && bounds.Left == x && bounds.Top == y &&
            bounds.Right == x + width && bounds.Bottom == y + height;
    }
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumCallback callback, IntPtr param);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumCallback callback, IntPtr param);
    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int GetDlgCtrlID(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetDlgItem(IntPtr hwnd, int id);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint message, IntPtr wparam, string value,
        uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wparam, IntPtr lparam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int maximum);
    public static IntPtr Find(int processId, IntPtr owner) {
        IntPtr found = IntPtr.Zero;
        if (owner == IntPtr.Zero) return found;
        EnumWindows(delegate (IntPtr hwnd, IntPtr unused) {
            uint pid;
            if (hwnd == owner || !IsWindowVisible(hwnd)) return true;
            GetWindowThreadProcessId(hwnd, out pid);
            if (pid != (uint)processId) return true;
            var name = new StringBuilder(32);
            if (GetClassName(hwnd, name, name.Capacity) == 0 || name.ToString() != "#32770") return true;
            IntPtr parent = GetWindow(hwnd, 4); // GW_OWNER
            for (int i = 0; i < 8 && parent != IntPtr.Zero; i++, parent = GetWindow(parent, 4)) {
                if (parent == owner) { found = hwnd; return false; }
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }
    public static IntPtr FilenameEdit(IntPtr dialog) {
        IntPtr found = IntPtr.Zero;
        bool ambiguous = false;
        EnumChildWindows(dialog, delegate (IntPtr child, IntPtr unused) {
            var name = new StringBuilder(32);
            if (!IsWindowVisible(child) || !IsWindowEnabled(child) ||
                GetClassName(child, name, name.Capacity) == 0 || name.ToString() != "Edit") return true;
            bool filename = GetDlgCtrlID(child) == 1001;
            for (IntPtr parent = GetParent(child); !filename && parent != IntPtr.Zero && parent != dialog; parent = GetParent(parent))
                filename = GetDlgCtrlID(parent) == 1148; // native filename combo
            if (filename) {
                if (found != IntPtr.Zero) { ambiguous = true; return false; }
                found = child;
            }
            return true;
        }, IntPtr.Zero);
        if (ambiguous) throw new InvalidOperationException("The file picker exposes multiple matching filename edits.");
        return found;
    }
    public static void SetFilename(IntPtr edit, string path) {
        IntPtr result;
        if (SendMessageTimeout(edit, 0x000C, IntPtr.Zero, path, 0x22, 4000, out result) == IntPtr.Zero ||
            result == IntPtr.Zero) throw new InvalidOperationException("The native filename edit did not accept the path.");
    }
    public static bool PressOpen(IntPtr dialog) {
        IntPtr button = GetDlgItem(dialog, 1); // IDOK
        if (button == IntPtr.Zero || !IsWindowEnabled(button) || !IsWindowVisible(button)) return false;
        if (!PostMessage(button, 0x00F5, IntPtr.Zero, IntPtr.Zero))
            throw new InvalidOperationException("The native picker did not accept its Open button command.");
        return true;
    }
}
'@
New-Item -ItemType Directory -Path $root | Out-Null
$fixtureDir = Join-Path $root 'fixtures'
& (Join-Path $PSScriptRoot 'New-WallpaperFixtures.ps1') -OutputDirectory $fixtureDir
$installDir = Join-Path $root 'installed'
$exe = Join-Path $installDir 'Nexora.exe'
$uninstall = Join-Path $installDir 'unins000.exe'
$installLog = Join-Path $root 'install.log'
$uninstallLog = Join-Path $root 'uninstall.log'
$wallRoot = Join-Path $profilePath 'wallpapers'
$cache = Join-Path $profilePath 'mp4-preview-cache'
$videoVerified = $false
$foregroundPolicyVerified = $false
$performanceRecorded = $false
$app = $null
$journal = Join-Path $root 'checks.log'

function Wait-Until([string]$Label,[scriptblock]$Test,[int]$Seconds = 120) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do {
        $value = & $Test
        if ($value) { return $value }
        Start-Sleep -Milliseconds 400
    } while ($clock.Elapsed.TotalSeconds -lt $Seconds)
    throw "Timeout: $Label"
}

function Element($Scope,[string]$Id) {
    $condition = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty,$Id)
    $Scope.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$condition)
}
function Do-Invoke($Element) {
    $Element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}
function Evidence([string]$Text) {
    $Text | Add-Content -LiteralPath $journal -Encoding UTF8
}
function Run-Installer([string]$Path,[string]$Arguments) {
    $process = Start-Process -FilePath $Path -ArgumentList $Arguments -PassThru
    try {
        if (!$process.WaitForExit(180000)) { Stop-Process -Id $process.Id -Force; throw 'Installer timed out.' }
        if ($process.ExitCode -ne 0) { throw "Installer exit code: $($process.ExitCode)" }
    } finally { $process.Dispose() }
}

# A native foreground window must be proven independently of NEXORA's pause state.
# Only this temporary child window is observed; no titles or content of other apps are collected.
function Verify-GifForegroundPause($Window,[bool]$Fullscreen) {
    Add-Type -AssemblyName System.Windows.Forms
    $appHandle = [IntPtr]$Window.Current.NativeWindowHandle
    $screen = [System.Windows.Forms.Screen]::FromHandle($appHandle)
    $bounds = $screen.Bounds
    $tag = 'fullscreen'
    # UTF-8 repository script remains ASCII-compatible with PowerShell 5.1.
    $expectedReason = -join ([char[]]@(0x41f,0x43e,0x43b,0x43d,0x43e,0x44d,0x43a,0x440,0x430,0x43d,0x43d,0x43e,0x435,0x20,0x43e,0x43a,0x43d,0x43e))
    if (!$Fullscreen) {
        $area = $screen.WorkingArea
        if ($area.Width -lt 320 -or $area.Height -lt 240) { throw 'VM desktop is too small for the ordinary focus fixture.' }
        $bounds = [Drawing.Rectangle]::new(
            ($area.Left + [int]($area.Width / 4)), ($area.Top + [int]($area.Height / 4)),
            ([int]($area.Width / 2)), ([int]($area.Height / 2)))
        $tag = 'ordinary'
        $expectedReason = 'NEXORA '
    }
    $Window.SetFocus()
    Wait-Until ('app owns foreground before ' + $tag) { [NexoraQaModal]::GetForegroundWindow() -eq $appHandle } 15 | Out-Null
    Do-Invoke (Element $Window 'GifPlay')
    Wait-Until ('GIF playing before ' + $tag) {
        $pause = Element $Window 'GifPause'
        $pause -and $pause.Current.IsEnabled
    } 12 | Out-Null
    Evidence ("START: {0} foreground fixture at x={1}, y={2}, width={3}, height={4}." -f
        $tag,$bounds.Left,$bounds.Top,$bounds.Width,$bounds.Height)

    $fixtureCode = @'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
$form = New-Object System.Windows.Forms.Form
$form.AutoScaleMode = [Windows.Forms.AutoScaleMode]::None
$form.FormBorderStyle = [Windows.Forms.FormBorderStyle]::None
$form.StartPosition = [Windows.Forms.FormStartPosition]::Manual
$form.Bounds = [Drawing.Rectangle]::new({0},{1},{2},{3})
$form.BackColor = [Drawing.Color]::MidnightBlue
$form.Text = 'NEXORA Synthetic Foreground Fixture'
$form.ShowInTaskbar = $true
$form.Add_Shown({{ $form.Activate() }})
$timer = New-Object System.Windows.Forms.Timer
$timer.Interval = 45000
$timer.Add_Tick({{ $form.Close() }})
$timer.Start()
try {{ [Windows.Forms.Application]::Run($form) }} finally {{ $timer.Dispose(); $form.Dispose() }}
'@
    $fixtureCode = $fixtureCode -f $bounds.Left,$bounds.Top,$bounds.Width,$bounds.Height
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($fixtureCode))
    $fixture = Start-Process -FilePath (Join-Path $PSHOME 'powershell.exe') -ArgumentList "-NoProfile -NonInteractive -STA -WindowStyle Hidden -EncodedCommand $encoded" -PassThru
    try {
        $childHandle = Wait-Until ('observed exact ' + $tag + ' foreground HWND and bounds; activate the fixture in the VM if needed') {
            $fixture.Refresh()
            if ($fixture.HasExited) { throw 'The synthetic window process exited before foreground was established.' }
            $handle = $fixture.MainWindowHandle
            if ($handle -ne [IntPtr]::Zero -and [NexoraQaModal]::GetForegroundWindow() -eq $handle -and
                [NexoraQaModal]::BoundsMatch($handle,$bounds.Left,$bounds.Top,$bounds.Width,$bounds.Height)) { $handle }
        } 25
        Evidence ("OBSERVED: {0} synthetic process owns foreground with the expected bounds." -f $tag)
        Wait-Until ('GIF paused with the distinct ' + $tag + ' reason') {
            $pause = Element $Window 'GifPause'
            $status = Element $Window 'MotionPolicyStatus'
            [NexoraQaModal]::GetForegroundWindow() -eq $childHandle -and $pause -and
                !$pause.Current.IsEnabled -and $status -and
                $status.Current.Name.StartsWith($expectedReason,[StringComparison]::Ordinal)
        } 8 | Out-Null
    } finally {
        if (!$fixture.HasExited) {
            [void]$fixture.CloseMainWindow()
            if (!$fixture.WaitForExit(3000)) { $fixture.Kill(); [void]$fixture.WaitForExit(3000) }
        }
        $fixture.Dispose()
    }
    $Window.SetFocus()
    Wait-Until 'app regained foreground after closing the fixture' { [NexoraQaModal]::GetForegroundWindow() -eq $appHandle } 15 | Out-Null
    Start-Sleep -Milliseconds 1200
    $paused = Element $Window 'GifPause'
    if ([NexoraQaModal]::GetForegroundWindow() -ne $appHandle -or !$paused -or $paused.Current.IsEnabled) {
        throw 'Expected GIF to stay paused after genuine foreground recovery.'
    }
    Evidence ("PASS: {0} window paused the GIF with the expected reason; GIF did not resume when app regained focus." -f $tag)
}

# Diagnose only app-process CPU and memory in this VM; no GPU or rendered-frame claims.
function Measure-AppPhase([string]$Label,$Process,$Window,[bool]$Playing) {
    $expectedHandle = [IntPtr]$Window.Current.NativeWindowHandle
    $initialProcessStart = $Process.StartTime.ToUniversalTime().Ticks
    Start-Sleep -Seconds 3
    $Process.Refresh()
    if ($Process.HasExited) { throw 'Application exited before performance sampling.' }
    $startCpu = $Process.TotalProcessorTime.TotalSeconds
    $samples = [Collections.Generic.List[object]]::new()
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do {
        $Process.Refresh()
        if ($Process.HasExited -or $Process.StartTime.ToUniversalTime().Ticks -ne $initialProcessStart) {
            throw 'The original process did not survive the performance phase.'
        }
        if ([NexoraQaModal]::GetForegroundWindow() -ne $expectedHandle) {
            throw 'NEXORA was not foreground throughout performance sampling.'
        }
        $pause = Element $Window 'GifPause'
        if ($Label -eq 'overview-after-close') {
            $shortcut = Element $Window 'WallpaperShortcut'
            if (!$shortcut -or $shortcut.Current.IsOffscreen -or ($pause -and !$pause.Current.IsOffscreen)) {
                throw 'NEXORA was not on the overview after closing the preview.'
            }
        } elseif (!$pause -or $pause.Current.IsEnabled -ne $Playing) {
            throw 'The requested GIF playback state changed during sampling.'
        } elseif (!$Playing) {
            $play = Element $Window 'GifPlay'
            if (!$play -or !$play.Current.IsEnabled) { throw 'The expected paused GIF is no longer loaded.' }
        }
        $samples.Add([ordered]@{
            elapsedSeconds = [Math]::Round($clock.Elapsed.TotalSeconds, 3)
            processCpuSeconds = [Math]::Round(($Process.TotalProcessorTime.TotalSeconds - $startCpu), 4)
            processWorkingSetBytes = $Process.WorkingSet64
            processPrivateBytes = $Process.PrivateMemorySize64
        })
        if ($samples[$samples.Count - 1].elapsedSeconds -lt $PerformanceSeconds) { Start-Sleep -Seconds 1 }
    } while ($samples[$samples.Count - 1].elapsedSeconds -lt $PerformanceSeconds)
    $clock.Stop()
    $last = $samples[$samples.Count - 1]
    [ordered]@{
        phase = $Label
        requestedSeconds = $PerformanceSeconds
        elapsedSeconds = $last.elapsedSeconds
        processCpuPercentOfVm = [Math]::Round((100 * $last.processCpuSeconds /
            ($last.elapsedSeconds * [Environment]::ProcessorCount)), 3)
        peakSampledWorkingSetBytes = ($samples | ForEach-Object { $_.processWorkingSetBytes } | Measure-Object -Maximum).Maximum
        peakSampledPrivateBytes = ($samples | ForEach-Object { $_.processPrivateBytes } | Measure-Object -Maximum).Maximum
        samples = $samples.ToArray()
    }
}

# Invoke runs in a separate worker because a native open-file dialog can block the UIA provider.
function Open-Fixture($Window,[int]$AppId,[string]$ButtonId,[string]$Path) {
    if (!(Test-Path -LiteralPath $Path -PathType Leaf)) { throw 'Synthetic input is missing.' }
    $button = Wait-Until $ButtonId { Element $Window $ButtonId }
    if (!$button.Current.IsEnabled) { throw "Disabled control: $ButtonId" }
    $job = Start-Job -ScriptBlock {
        param([int]$OwnerId,[string]$ControlId)
        Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
        $proc = Get-Process -Id $OwnerId -ErrorAction Stop
        $owner = [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
        $condition = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty,$ControlId)
        $control = $owner.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$condition)
        $control.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    } -ArgumentList $AppId,$ButtonId
    try {
        $ownerHandle = [IntPtr]$Window.Current.NativeWindowHandle
        $dialog = Wait-Until 'app-owned open file dialog' {
            if ($job.State -eq 'Failed') { Receive-Job -Job $job -ErrorAction Stop | Out-Null; throw 'Picker invocation failed.' }
            $handle = [NexoraQaModal]::Find($AppId, $ownerHandle)
            if ($handle -ne [IntPtr]::Zero) { $handle }
        } 240
        $file = Wait-Until 'file dialog editable filename' {
            $edit = [NexoraQaModal]::FilenameEdit($dialog)
            if ($edit -ne [IntPtr]::Zero) { $edit }
        }
        [NexoraQaModal]::SetFilename($file, $Path)
        Wait-Until 'app-owned file dialog open button' { [NexoraQaModal]::PressOpen($dialog) } | Out-Null
        Wait-Job -Job $job -Timeout 120 | Out-Null
        if ($job.State -ne 'Completed') { throw 'Native file dialog did not close.' }
        Receive-Job -Job $job -ErrorAction Stop | Out-Null
    } finally {
        if ($job.State -eq 'Running') { Stop-Job -Job $job }
        Remove-Job -Job $job -Force
    }
}
try {
    Run-Installer $installer "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /DIR=`"$installDir`" /LOG=`"$installLog`""
    $app = Start-Process -FilePath $exe -PassThru
    $window = Wait-Until 'installed application window' {
        $app.Refresh()
        if ($app.HasExited) { throw 'NEXORA exited before opening a window.' }
        if ($app.MainWindowHandle -ne [IntPtr]::Zero) {
            [System.Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle)
        }
    }
    Do-Invoke (Wait-Until 'wallpaper shortcut' { Element $window 'WallpaperShortcut' })
    $apply = Element $window 'WallpaperApply'
    if ($apply -and !$apply.Current.IsOffscreen) { throw 'Experimental wallpaper controls were visible by default.' }
    $png = Join-Path $fixtureDir 'landscape.png'
    $pngSha = (Get-FileHash -LiteralPath $png -Algorithm SHA256).Hash
    Open-Fixture $window $app.Id 'WallpaperImport' $png
    Wait-Until 'PNG local copy and preview' {
        $dimensions = Element $window 'WallpaperDimensions'
        if ((Test-Path -LiteralPath $wallRoot) -and $dimensions -and $dimensions.Current.Name -match '320\s*\xD7\s*180') {
            $items = @(Get-ChildItem -LiteralPath $wallRoot -Filter '*.png' -ErrorAction Stop)
            $items.Count -eq 1 -and (Get-FileHash -LiteralPath $items[0].FullName -Algorithm SHA256).Hash -eq $pngSha
        }
    } | Out-Null
    Evidence 'PASS: actual UI accepted PNG, rendered native dimensions and made a byte-identical copy.'
    Open-Fixture $window $app.Id 'WallpaperImport' (Join-Path $fixtureDir 'invalid.png')
    Wait-Until 'invalid PNG rejection' {
        $status = Element $window 'WallpaperStatus'
        # Match the advertised format token without requiring a Cyrillic source-file encoding.
        $status -and $status.Current.Name -match 'PNG' -and $status.Current.Name -notmatch '320'
    } | Out-Null
    if (@(Get-ChildItem -LiteralPath $wallRoot -Filter '*.png').Count -ne 1 -or
        (Get-FileHash -LiteralPath $png -Algorithm SHA256).Hash -ne $pngSha) {
        throw 'Import modified the source or stored invalid media.'
    }
    Evidence 'PASS: damaged PNG was not added and original stayed identical.'

    Open-Fixture $window $app.Id 'GifChoose' (Join-Path $fixtureDir 'two-frames.gif')
    $play = Wait-Until 'GIF decoded and play button ready' {
        $control = Element $window 'GifPlay'
        if ($control -and $control.Current.IsEnabled) { $control }
    }
    $window.SetFocus()
    Do-Invoke $play
    $pause = Wait-Until 'GIF playing' {
        $control = Element $window 'GifPause'
        if ($control -and $control.Current.IsEnabled) { $control }
    }
    Do-Invoke $pause
    Wait-Until 'GIF paused' {
        $control = Element $window 'GifPause'
        $control -and !$control.Current.IsEnabled
    } | Out-Null
    Evidence 'PASS: generated GIF was decoded through the real file picker and played/paused.'

    if ($VerifyForegroundPolicy) {
        Verify-GifForegroundPause $window $false
        Verify-GifForegroundPause $window $true
        $foregroundPolicyVerified = $true
    } else {
        Evidence 'SKIP: no foreground-policy request; fullscreen and ordinary focus transfer not tested by this run.'
    }

    if ($PerformanceSeconds -gt 0) {
        $perfGifPath = Join-Path $fixtureDir 'two-frames.gif'
        $perfPath = Join-Path $root 'gif-process-measurement.json'
        $phases = [Collections.Generic.List[object]]::new()
        $Window.SetFocus()
        Wait-Until 'app foreground before performance sampling' { [NexoraQaModal]::GetForegroundWindow() -eq $app.MainWindowHandle } 15 | Out-Null
        Evidence 'START: GIF preview performance sampling. Partial phases in checks.log are not a completed performance report.'
        $phases.Add((Measure-AppPhase 'loaded-paused' $app $window $false))
        Evidence 'SAMPLE: loaded GIF paused phase complete.'
        Do-Invoke (Element $window 'GifPlay')
        Wait-Until 'GIF playback before performance sampling' {
            $button = Element $window 'GifPause'
            $button -and $button.Current.IsEnabled
        } 12 | Out-Null
        $phases.Add((Measure-AppPhase 'playing' $app $window $true))
        Evidence 'SAMPLE: GIF playing phase complete.'
        Do-Invoke (Element $window 'WallpaperBack')
        Wait-Until 'overview after leaving GIF preview' {
            $button = Element $window 'WallpaperShortcut'
            $button -and !$button.Current.IsOffscreen
        } 12 | Out-Null
        $phases.Add((Measure-AppPhase 'overview-after-close' $app $window $false))
        [ordered]@{
            scope = 'NEXORA process only in Windows 10 client VM; two-frame 1x1 synthetic GIF preview'
            nativeBuild = $os.BuildNumber
            installerSha256 = $ExpectedSha256.ToLowerInvariant()
            gifSha256 = (Get-FileHash -LiteralPath $perfGifPath -Algorithm SHA256).Hash.ToLowerInvariant()
            logicalVmProcessors = [Environment]::ProcessorCount
            processId = $app.Id
            processStartedUtc = $app.StartTime.ToUniversalTime().ToString('o')
            completedUtc = [DateTime]::UtcNow.ToString('o')
            phases = $phases.ToArray()
        } | ConvertTo-Json -Depth 7 | Set-Content -LiteralPath $perfPath -Encoding UTF8
        $performanceRecorded = $true
        Evidence 'RECORDED: process CPU, sampled working set and private bytes for all three phases.'
        if ($video) {
            Do-Invoke (Wait-Until 'reopen wallpaper after performance sampling' { Element $window 'WallpaperShortcut' })
        }
    } else {
        Evidence 'SKIP: GIF process performance sampling was not requested.'
    }

    if ($video) {
        Open-Fixture $window $app.Id 'VideoChoose' $video
        Wait-Until 'verified MP4 copied and ready' {
            $control = Element $window 'VideoPlay'
            if (!$control -or !$control.Current.IsEnabled -or !(Test-Path -LiteralPath $cache)) { return }
            $copies = @(Get-ChildItem -LiteralPath $cache -File -Filter 'preview-*.mp4')
            if ($copies.Count -ne 1) { return }
            if ((Get-FileHash -LiteralPath $copies[0].FullName -Algorithm SHA256).Hash -ne $ExpectedMp4Sha256) {
                throw 'NEXORA copied different MP4 bytes.'
            }
            $control
        } | Out-Null
        $window.SetFocus()
        Do-Invoke (Element $window 'VideoPlay')
        Wait-Until 'Windows decoder announced the expected native video dimensions' {
            $status = Element $window 'VideoStatus'
            $status -and $status.Current.Name -match '320\s*\xD7\s*180'
        } 30 | Out-Null
        Wait-Until 'MP4 reached its end through the native player' {
            $playAgain = Element $window 'VideoPlay'
            $pauseVideo = Element $window 'VideoPause'
            $playAgain -and $playAgain.Current.IsEnabled -and $pauseVideo -and !$pauseVideo.Current.IsEnabled
        } 30 | Out-Null
        if ((Get-FileHash -LiteralPath $video -Algorithm SHA256).Hash -ne $ExpectedMp4Sha256) {
            throw 'The original MP4 changed.'
        }
        Evidence 'PASS: native Windows decoder reported 320x180 and reached end; source bytes unchanged.'
        Do-Invoke (Wait-Until 'back to overview button' { Element $window 'WallpaperBack' })
        Wait-Until 'temporary MP4 removed when leaving the library' {
            !(Test-Path -LiteralPath $cache) -or @(Get-ChildItem -LiteralPath $cache -File -Filter 'preview-*.mp4').Count -eq 0
        } 30 | Out-Null
        $videoVerified = $true
        Evidence 'PASS: navigating back to Overview removed the temporary MP4 copy.'
    } else {
        Evidence 'SKIP: no verified synthetic H.264 fixture supplied; native MP4 decoding not tested.'
    }
} catch {
    Evidence ("FAIL: " + $_.Exception.Message)
    Evidence $_.ScriptStackTrace
    throw
} finally {
    if ($null -ne $app) {
        if (!$app.HasExited) { Stop-Process -Id $app.Id -Force; [void]$app.WaitForExit(10000) }
        $app.Dispose()
    }
    if (Test-Path -LiteralPath $uninstall -PathType Leaf) {
        Run-Installer $uninstall "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=`"$uninstallLog`""
    }
}
Wait-Until 'clean application uninstall' {
    !(Test-Path -LiteralPath $exe) -and !(Test-Path -LiteralPath $reg) -and !(Test-Path -LiteralPath $shortcut)
} 30 | Out-Null
[ordered]@{status='interactive-wallpaper-preview-passed';build=$os.BuildNumber;artifactSha256=$ExpectedSha256.ToLowerInvariant();nativeMp4Decoded=$videoVerified;foregroundPolicyVerified=$foregroundPolicyVerified;gifPerformanceRecorded=$performanceRecorded;checks=@(Get-Content -LiteralPath $journal)} |
    ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $root 'result.json') -Encoding UTF8
