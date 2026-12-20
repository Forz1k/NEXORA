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
$proofPath = Join-Path $LogDirectory 'gui-research-v14.json'
$report = [ordered]@{
  schema='nexora.gui-hosted-comparison.v14'; source=$Commit; physicalAcceptance=$false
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
  [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] public static extern bool SetForegroundWindow(IntPtr hwnd);
  [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] public static extern bool PrintWindow(IntPtr hwnd,IntPtr hdc,uint flags);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
  [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] public static extern bool GetWindowRect(IntPtr hwnd,out Rect rect);
}
'@
        }
        Add-Type -AssemblyName System.Drawing
        foreach ($attempt in 1,2) {
            $p=$null
            try {
                $clock=[Diagnostics.Stopwatch]::StartNew()
                $p=Start-Process -FilePath $Executable -PassThru
                do { Start-Sleep -Milliseconds 40; $p.Refresh(); $wnd=$p.MainWindowHandle }
                while (!$p.HasExited -and $wnd -eq [IntPtr]::Zero -and $clock.ElapsedMilliseconds -lt 10000)
                if ($p.HasExited -or $wnd -eq [IntPtr]::Zero) { continue }
                $windowTime=$clock.ElapsedMilliseconds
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
                    scope='main HWND detection, not a fully painted readiness marker; bounded owned process tree snapshot'
                    processCount=$owned.Count; missingProcessCount=$ids.Count-$owned.Count
                    workingSetBytes=($owned | Measure-Object WorkingSet64 -Sum).Sum
                    privateBytes=($owned | Measure-Object PrivateMemorySize64 -Sum).Sum
                }
                $owner=[uint32]0
                $null=[NexoraV14OwnedWindow]::GetWindowThreadProcessId($wnd,[ref]$owner)
                if ($attempt -eq 1 -and $owner -eq $p.Id) {
                    # Timing above is before painting; the independent hosted crop waits
                    # for the owned research window without manipulating any other window.
                    $null = [NexoraV14OwnedWindow]::SetForegroundWindow($wnd)
                    Start-Sleep -Milliseconds 1000
                    $rect=[NexoraV14OwnedWindow+Rect]::new()
                    if ([NexoraV14OwnedWindow]::GetWindowRect($wnd,[ref]$rect)) {
                        $width=$rect.Right-$rect.Left; $height=$rect.Bottom-$rect.Top
                        if ($width -ge 300 -and $width -le 1600 -and $height -ge 300 -and $height -le 1200) {
                            $image=[Drawing.Bitmap]::new($width,$height)
                            $gfx=[Drawing.Graphics]::FromImage($image)
                            try {
                                if ([NexoraV14OwnedWindow]::GetForegroundWindow() -eq $wnd) {
                                    $gfx.CopyFromScreen($rect.Left,$rect.Top,0,0,$image.Size)
                                    $capture='OWNED_WINDOW_CROP'
                                } else {
                                    $hdc=$gfx.GetHdc()
                                    try { $painted=[NexoraV14OwnedWindow]::PrintWindow($wnd,$hdc,2) }
                                    finally { $gfx.ReleaseHdc($hdc) }
                                    $capture=if($painted){'OWNED_PRINTWINDOW'}else{'NOT_RUN'}
                                }
                                $colors=[Collections.Generic.HashSet[int]]::new()
                                for($x=20; $x -lt $width-20; $x+=19) {
                                    for($y=55; $y -lt $height-20; $y+=17) {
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
