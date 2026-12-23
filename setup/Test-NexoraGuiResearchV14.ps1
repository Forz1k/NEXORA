[CmdletBinding()]
param([Parameter(Mandatory)][string]$LogDirectory,
      [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{40}$')][string]$Commit)
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:RUNNER_OS -ne 'Windows') {
    throw 'GUI research harness is restricted to the isolated Windows Actions desktop.'
}
. (Join-Path $PSScriptRoot 'native-pilot-bench/Invoke-NexoraQaChild.ps1')
$repo = Split-Path -Parent $PSScriptRoot
$research = Join-Path $repo 'prototypes/gui-v14'
$fixture = Join-Path $research 'fixture/dashboard.json'
$target = Join-Path (Split-Path -Parent $LogDirectory) 'gui-research-v14'
$null = New-Item -ItemType Directory -Path $target
$oldTarget = $env:CARGO_TARGET_DIR
$env:CARGO_TARGET_DIR = $target
$proofPath = Join-Path $LogDirectory 'gui-research-v15.json'
$identity = Get-Content -LiteralPath (Join-Path $LogDirectory 'source-identity.json') -Raw | ConvertFrom-Json
if ($identity.sourceCommit -cne $Commit -or $identity.treesEquivalent -ne $true -or
    $identity.sourceTreeVerifiedByCheckout -ne $true -or $identity.testedTree -cne $identity.sourceTree) {
    throw 'GUI research source tree is not the verified exact candidate.'
}
$report = [ordered]@{
  schema='nexora.gui-hosted-comparison.v15'; source=$Commit; testedSource=$identity.testedCommit; tree=$identity.testedTree; physicalAcceptance=$false
  fixtureSha256=Get-NexoraQaSha256 -LiteralPath $fixture
  scope='three research shells with identical synthetic UI input; existing Studio is tested separately by installed WPF QA'
  modes=[ordered]@{}; timingsScope='no FPS, visual fidelity or hardware latency conclusion'
}
$expected=@('overview','system-care','gaming-boost','processes','widgets','settings')
function Test-GuiMode([string]$Kind,[string]$Manifest,[string]$Executable,[string]$Argument) {
    $record=[ordered]@{status='BLOCKED'; launch=$null; screenshot='NOT_RUN'; launchObservations=@(); reason=$null}
    $report.modes[$Kind]=$record
    $phase=Join-Path $LogDirectory ("gui-v14-$Kind-build.log")
    try {
        $build=[Diagnostics.Stopwatch]::StartNew()
        if ($Kind -eq 'wpf') {
            & dotnet publish $Manifest '-c' 'Release' '-r' 'win-x64' '--self-contained' 'false' '-m:1' "-p:SourceRevisionId=$Commit" '-warnaserror' '-o' (Split-Path -Parent $Executable) 2>&1 |
                Tee-Object -FilePath $phase | Out-Host
        } else {
            & cargo '+1.100.1' 'build' '--manifest-path' $Manifest '--release' '--locked' '--target' 'x86_64-pc-windows-msvc' 2>&1 |
                Tee-Object -FilePath $phase | Out-Host
        }
        if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $Executable -PathType Leaf)) { throw "exact $Kind build failed" }
        $record.buildMilliseconds=$build.ElapsedMilliseconds
        $record.executableSha256=Get-NexoraQaSha256 -LiteralPath $Executable
        $record.executableBytes=(Get-Item -LiteralPath $Executable).Length
        $record.status='FAILED'
        $qa=Invoke-NexoraQaChild -File $Executable -Arguments @($Argument) -TimeoutMilliseconds 18000 -MaximumCharacters 16384
        [IO.File]::WriteAllText((Join-Path $LogDirectory "gui-v14-$Kind.stdout.txt"),$qa.stdout)
        [IO.File]::WriteAllText((Join-Path $LogDirectory "gui-v14-$Kind.stderr.txt"),$qa.stderr)
        if ($qa.status -ne 'EXITED' -or $qa.exitCode -ne 0 -or [string]::IsNullOrWhiteSpace($qa.stdout)) {
            throw "$Kind interactive fixture did not pass ($($qa.status), exit $($qa.exitCode))"
        }
        $render = $qa.stdout.Trim() | ConvertFrom-Json
        $resultField = if ($Kind -eq 'tauri') { $render.result } else { $render.outcome }
        if ($resultField -cne 'PASS' -or ($render.pages -join ',') -cne ($expected -join ',') -or
            ($Kind -eq 'tauri' -and ($render.provider -cne 'WebView2' -or [string]::IsNullOrWhiteSpace($render.engineVersion)))) {
            throw "$Kind returned incompatible UI evidence"
        }
        $record.launch=$render
        $record.contractWallMilliseconds=$qa.elapsedMilliseconds
        $record.status='WINDOWS_VM_QA_PASSED'
        if ($null -eq ('NexoraV14OwnedWindow' -as [type])) {
            Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class NexoraV14OwnedWindow {
  [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left,Top,Right,Bottom; }
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);
  [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] public static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int cx,int cy,uint flags);
  [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] public static extern bool SetForegroundWindow(IntPtr hwnd);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
  [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] public static extern bool GetWindowRect(IntPtr hwnd,out Rect rect);
}
'@
        }
        Add-Type -AssemblyName System.Drawing
        foreach ($attempt in 1,2) {
            $p=$null
            try {
                $readyLog=Join-Path $LogDirectory ("gui-v15-$Kind-$attempt-ready.txt")
                $guiError=Join-Path $LogDirectory ("gui-v15-$Kind-$attempt-stderr.txt")
                $marker="NEXORA_GUI_READY v15 $Kind"
                $clock=[Diagnostics.Stopwatch]::StartNew()
                $p=Start-Process -FilePath $Executable -PassThru -RedirectStandardOutput $readyLog -RedirectStandardError $guiError
                $windowTime=$null
                $readyTime=$null
                do {
                    Start-Sleep -Milliseconds 40
                    $p.Refresh()
                    $wnd=$p.MainWindowHandle
                    if ($null -eq $windowTime -and $wnd -ne [IntPtr]::Zero) { $windowTime=$clock.ElapsedMilliseconds }
                    if ($null -eq $readyTime -and [IO.File]::Exists($readyLog) -and
                        (Get-Content -LiteralPath $readyLog -Raw -ErrorAction SilentlyContinue) -cmatch ("(?m)^"+[regex]::Escape($marker)+"\r?$")) {
                        $readyTime=$clock.ElapsedMilliseconds
                    }
                } while (!$p.HasExited -and ($null -eq $readyTime -or $wnd -eq [IntPtr]::Zero) -and $clock.ElapsedMilliseconds -lt 14000)
                if ($p.HasExited -or $wnd -eq [IntPtr]::Zero -or $null -eq $readyTime) {
                    $record.launchObservations+= [ordered]@{run=$attempt; startToMainWindowMilliseconds=$windowTime; startToFirstViewReadyMilliseconds=$readyTime; status='NOT_RUN'}
                    continue
                }
                $ids=[Collections.Generic.HashSet[int]]::new()
                $frontier=@($p.Id)
                $null=$ids.Add($p.Id)
                for ($depth=0;$depth -lt 4 -and $frontier.Count;$depth++) {
                    $next=@()
                    foreach ($parent in $frontier) {
                        foreach ($child in @(Get-CimInstance Win32_Process -Filter "ParentProcessId = $parent")) {
                            if ($ids.Count -gt 32) { throw 'research process tree exceeds cap' }
                            if ($child.CreationDate.ToUniversalTime() -ge $p.StartTime.ToUniversalTime() -and $ids.Add([int]$child.ProcessId)) {
                                $next+= [int]$child.ProcessId
                            }
                        }
                    }
                    $frontier=$next
                }
                $owned=@(Get-Process -Id @($ids) -ErrorAction SilentlyContinue)
                $record.launchObservations+= [ordered]@{
                    run=$attempt; startToMainWindowMilliseconds=$windowTime
                    startToFirstViewReadyMilliseconds=$readyTime; status='MEASURED'
                    scope='app-side first view readiness after callbacks; not proof of compositor or product readiness; bounded observed process tree'
                    processCount=$owned.Count; missingProcessCount=$ids.Count-$owned.Count
                    workingSetBytes=($owned | Measure-Object WorkingSet64 -Sum).Sum
                    privateBytes=($owned | Measure-Object PrivateMemorySize64 -Sum).Sum
                }
                $owner=[uint32]0
                $null=[NexoraV14OwnedWindow]::GetWindowThreadProcessId($wnd,[ref]$owner)
                if ($attempt -eq 1 -and $owner -eq $p.Id) {
                    # Timing above is before painting; the independent hosted crop waits
                    # for the owned research window without manipulating any other window.
                    # Resize/reposition only this owned research HWND to fit the
                    # hosted primary display; never photograph another app.
                    $screenWidth = [NexoraV14OwnedWindow]::GetSystemMetrics(0)
                    $screenHeight = [NexoraV14OwnedWindow]::GetSystemMetrics(1)
                    if ($screenWidth -ge 400 -and $screenHeight -ge 420) {
                        $null = [NexoraV14OwnedWindow]::SetWindowPos($wnd,[IntPtr]::Zero,8,8,
                            [Math]::Min(1024,$screenWidth-16),[Math]::Min(720,$screenHeight-48),0x0044)
                    }
                    $null = [NexoraV14OwnedWindow]::SetForegroundWindow($wnd)
                    Start-Sleep -Milliseconds 1400
                    $rect=[NexoraV14OwnedWindow+Rect]::new()
                    if ([NexoraV14OwnedWindow]::GetWindowRect($wnd,[ref]$rect)) {
                        $width=$rect.Right-$rect.Left; $height=$rect.Bottom-$rect.Top
                        if ($width -ge 300 -and $width -le 1600 -and $height -ge 300 -and $height -le 1200) {
                            $image=[Drawing.Bitmap]::new($width,$height)
                            $gfx=[Drawing.Graphics]::FromImage($image)
                            try {
                                $ownerNow=[uint32]0
                                $null=[NexoraV14OwnedWindow]::GetWindowThreadProcessId($wnd,[ref]$ownerNow)
                                $capture='NOT_RUN'
                                if (!$p.HasExited -and $ownerNow -eq $p.Id -and
                                    [NexoraV14OwnedWindow]::GetForegroundWindow() -eq $wnd -and
                                    $rect.Left -ge 0 -and $rect.Top -ge 0 -and $rect.Right -le $screenWidth -and $rect.Bottom -le $screenHeight) {
                                    $gfx.CopyFromScreen($rect.Left,$rect.Top,0,0,$image.Size)
                                    if ([NexoraV14OwnedWindow]::GetForegroundWindow() -eq $wnd) { $capture='OWNED_WINDOW_CROP' }
                                }
                                $colors=[Collections.Generic.HashSet[int]]::new()
                                for($x=44; $x -lt $width-44; $x+=11) {
                                    for($y=132; $y -lt $height-55; $y+=11) {
                                        $null=$colors.Add($image.GetPixel($x,$y).ToArgb())
                                    }
                                }
                                if ($capture -ne 'NOT_RUN' -and $colors.Count -ge 7) {
                                    $image.Save((Join-Path $LogDirectory "gui-v14-$Kind.png"),[Drawing.Imaging.ImageFormat]::Png)
                                    $record.screenshot=$capture
                                } else { $record.screenshot='BLOCKED_EMPTY_CAPTURE' }
                            } finally {$gfx.Dispose(); $image.Dispose()}
                        }
                    }
                }
            } finally {
                if ($null -ne $p) {
                    if (!$p.HasExited) { $null=$p.CloseMainWindow(); if (!$p.WaitForExit(3000)) { $p.Kill(); $null=$p.WaitForExit(2000) } }
                    $p.Dispose()
                }
            }
        }
        if ($Kind -eq 'tauri') {
            # Same executable, second launch. Diagnose the two independent paths;
            # never promote WebView pixels to screen/physical evidence.
            $record.ownedPreview = $null
            try {
                $record.ownedPreview = & (Join-Path $PSScriptRoot 'Test-NexoraOwnedWebviewPreviewV17.ps1') `
                    -Executable $Executable -ExpectedSha256 $record.executableSha256 -OutputPng (Join-Path $LogDirectory 'gui-v17-tauri-owned.png')
                $record.pixelDiagnosis = if ($record.screenshot -eq 'OWNED_WINDOW_CROP') {
                    'VIEWPORT_AND_SCREEN_CROP_AVAILABLE'
                } else { 'VIEWPORT_AVAILABLE_SCREEN_CROP_UNVERIFIED' }
            } catch {
                $record.pixelDiagnosis = 'OWNED_PREVIEW_BLOCKED'
                $record.ownedPreviewReason = $_.Exception.Message
            }
        }
        $transfer = Join-Path $LogDirectory ("gui-candidate-binaries/" + $Kind)
        New-Item -ItemType Directory -Force -Path $transfer | Out-Null
        $candidateFiles = if ($Kind -eq 'wpf') {
            @(Get-ChildItem -LiteralPath (Split-Path -Parent $Executable) -File | Where-Object Extension -in @('.exe','.dll','.json'))
        } else { @(Get-Item -LiteralPath $Executable) }
        $record.transfer = @(
            foreach ($binary in $candidateFiles) {
                Copy-Item -LiteralPath $binary.FullName -Destination $transfer
                [ordered]@{ name=$binary.Name; bytes=$binary.Length; sha256=Get-NexoraQaSha256 -LiteralPath $binary.FullName }
            }
        )
    } catch {
        if ($record.status -eq 'WINDOWS_VM_QA_PASSED') { $record.screenshot='BLOCKED'; $record.presentationReason=$_.Exception.Message }
        else { $record.reason=$_.Exception.Message }
    }
}
try {
    Test-GuiMode 'wpf' (Join-Path $research 'wpf/GuiResearchWpf.csproj') (Join-Path $target 'wpf/GuiResearchWpf.exe') '--qa-wpf'
    Test-GuiMode 'egui' (Join-Path $research 'eframe/Cargo.toml') (Join-Path $target 'x86_64-pc-windows-msvc/release/nexora-egui-v14-research.exe') '--qa-native'
    Test-GuiMode 'tauri' (Join-Path $research 'tauri/Cargo.toml') (Join-Path $target 'x86_64-pc-windows-msvc/release/nexora-tauri-v14-research.exe') '--qa-webview'
} finally {
    $env:CARGO_TARGET_DIR=$oldTarget
    $report | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $proofPath -Encoding utf8
}
