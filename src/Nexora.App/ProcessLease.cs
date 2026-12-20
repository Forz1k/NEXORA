using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32.SafeHandles;

namespace Nexora.App;

// A separate unprivileged process holds a duplicate of the selected kernel object.
// No PID-based reopen or unconditional recovery after an independent edit.
internal static class ProcessLease
{
    internal sealed record Choice(int Id, long Born, string Image)
    {
        public override string ToString() => $"{Path.GetFileName(Image)}   ·   PID {Id}";
    }

    [DllImport("advapi32.dll")] private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);

    private static bool SameUser(SafeProcessHandle handle)
    {
        if (!OpenProcessToken(handle,8,out var token)) return false;
        using (token)
        using (var owner = new WindowsIdentity(token.DangerousGetHandle()))
        using (var current = WindowsIdentity.GetCurrent())
            return owner.User is {} sid && current.User is {} mine && sid.Equals(mine);
    }

    private const uint Normal = 32, Lower = 16384;
    [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(uint rights, bool inherit, int id);
    [DllImport("kernel32.dll")] private static extern bool DuplicateHandle(IntPtr self, SafeProcessHandle handle, SafeProcessHandle dest, out IntPtr copy, uint access, bool inherit, uint options);
    [DllImport("kernel32.dll")] private static extern uint GetPriorityClass(SafeProcessHandle handle);
    [DllImport("kernel32.dll")] private static extern bool SetPriorityClass(SafeProcessHandle handle, uint priority);
    [DllImport("kernel32.dll")] private static extern uint GetProcessId(SafeProcessHandle handle);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(SafeProcessHandle handle, uint ms);
    [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(SafeProcessHandle handle, out long born, out long exit, out long kernel, out long user);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] private static extern bool QueryFullProcessImageNameW(SafeProcessHandle handle, int flags, StringBuilder image, ref int length);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window,out uint pid);

    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    private struct FileTrust
    {
        public uint Size;
        public string Path;
        public IntPtr Handle, Subject;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        public uint Size;
        public IntPtr Policy, Client;
        public uint Ui, Revocation, Union;
        public IntPtr File;
        public uint Action;
        public IntPtr State, Url;
        public uint Flags, Context;
        public IntPtr Settings;
    }
    [DllImport("wintrust.dll", ExactSpelling=true)]
    private static extern int WinVerifyTrust(IntPtr window, in Guid action, ref TrustData data);

    private static bool TrustedImage(string path)
    {
        // Only machine-wide installations, offline Authenticode validation, no user-writable apphosts.
        var expected = Path.GetFileName(path).ToLowerInvariant() switch
        {
            "chrome.exe" => @"Google\Chrome\Application\chrome.exe",
            "msedge.exe" => @"Microsoft\Edge\Application\msedge.exe",
            "firefox.exe" => @"Mozilla Firefox\firefox.exe",
            "brave.exe" => @"BraveSoftware\Brave-Browser\Application\brave.exe",
            "code.exe" => @"Microsoft VS Code\Code.exe",
            "onedrive.exe" => @"Microsoft OneDrive\OneDrive.exe",
            _ => null
        };
        if (expected==null) return false;
        bool Match(Environment.SpecialFolder folder) =>
            string.Equals(Path.Combine(Environment.GetFolderPath(folder),expected),path,StringComparison.OrdinalIgnoreCase);
        if (!Match(Environment.SpecialFolder.ProgramFiles) && !Match(Environment.SpecialFolder.ProgramFilesX86)) return false;
        using var stream=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        var file=new FileTrust { Size=(uint)Marshal.SizeOf<FileTrust>(),Path=path,Handle=stream.SafeFileHandle.DangerousGetHandle() };
        var ptr=Marshal.AllocHGlobal((int)file.Size);
        try
        {
            Marshal.StructureToPtr(file,ptr,false);
            var data=new TrustData { Size=(uint)Marshal.SizeOf<TrustData>(),Ui=2,Union=1,File=ptr,Flags=0x1000 };
            return WinVerifyTrust(new IntPtr(-1),new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"),ref data)==0;
        }
        finally { Marshal.DestroyStructure<FileTrust>(ptr); Marshal.FreeHGlobal(ptr); }
    }

    internal static bool ForegroundUnavailable() => GetForegroundWindow()==IntPtr.Zero;

    private static bool Background(Choice choice)
    {
        var hwnd=GetForegroundWindow();
        if (hwnd==IntPtr.Zero || GetWindowThreadProcessId(hwnd,out uint pid)==0 ||
            pid==0 || pid==choice.Id) return false;
        using var owner = OpenProcess(0x101000,false,(int)pid);
        var active = Read(owner);
        return active != null && !string.Equals(Path.GetFileName(active.Image),
            Path.GetFileName(choice.Image),StringComparison.OrdinalIgnoreCase) && GetForegroundWindow()==hwnd;
    }

    internal static bool Allowed(string name) => name.ToLowerInvariant() is
        "code" or "onedrive" or "chrome" or "msedge" or "firefox" or "brave";

    internal static Choice? Inspect(int id)
    {
        using var handle = OpenProcess(0x101000,false,id);
        return Read(handle);
    }

    private static Choice? Read(SafeProcessHandle handle)
    {
        if (handle.IsInvalid || GetProcessId(handle)==0 || WaitForSingleObject(handle,0)!=258 ||
            !GetProcessTimes(handle,out long born,out _,out _,out _)) return null;
        int n=1024;
        var path=new StringBuilder(n);
        if (!QueryFullProcessImageNameW(handle,0,path,ref n)) return null;
        return new((int)GetProcessId(handle),born,path.ToString());
    }

    internal static Process Start(Choice choice)
    {
        using var handle = OpenProcess(0x101200,false,choice.Id);
        if (!Background(choice) || !TrustedImage(choice.Image) || Read(handle)!=choice || !SameUser(handle) || GetPriorityClass(handle)!=Normal ||
            !Allowed(Path.GetFileNameWithoutExtension(choice.Image))) throw new InvalidOperationException();
        using var target = Process.GetProcessById(choice.Id);
        using var self = Process.GetCurrentProcess();
        if (target.SessionId!=self.SessionId || self.SessionId==0 ||
            !string.Equals(Path.GetFileName(Environment.ProcessPath),"Nexora.exe",StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException();
        var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--priority-guard")
        {
            UseShellExecute=false, CreateNoWindow=true, RedirectStandardInput=true, RedirectStandardOutput=true
        }) ?? throw new InvalidOperationException();
        try
        {
            if (!DuplicateHandle(new IntPtr(-1),handle,child.SafeHandle,out var copy,0,false,2))
                throw new InvalidOperationException();
            child.StandardInput.WriteLine($"{copy.ToInt64()} {choice.Id} {choice.Born}");
            return child;
        }
        catch { child.StandardInput.Close(); child.Dispose(); throw; }
    }

    internal static int Guard()
    {
        try
        {
            var line = Task.Run(Console.ReadLine).WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult()?.Split(' ');
            if (line is not [var raw,var pid,var created] || !long.TryParse(raw,out long value) || value<=0 ||
                !int.TryParse(pid,out int id) || !long.TryParse(created,out long born)) return 2;
            using var handle=new SafeProcessHandle(new IntPtr(value),false);
            var choice=Read(handle);
            if (choice==null || choice.Id!=id || !SameUser(handle) || choice.Born!=born ||
                !Allowed(Path.GetFileNameWithoutExtension(choice.Image))) return 2;
            if (!TrustedImage(choice.Image) || !Background(choice) || GetPriorityClass(handle)!=Normal || !SetPriorityClass(handle,Lower)) return 2;
            int result=4;
            try
            {
                if (GetPriorityClass(handle)==Lower)
                {
                    Console.WriteLine("active");
                    Console.Out.Flush();
                    var stop=Task.Run(Console.ReadLine);
                    var clock=Stopwatch.StartNew();
                    while (clock.Elapsed<TimeSpan.FromMinutes(30) && !stop.Wait(500))
                    {
                        if (!Background(choice) || WaitForSingleObject(handle,0)!=258 || GetPriorityClass(handle)!=Lower) break;
                    }
                }
            }
            finally
            {
                if (WaitForSingleObject(handle,0)==0) result=3;
                else if (GetPriorityClass(handle)!=Lower) result=5;
                else if (SetPriorityClass(handle,Normal) && GetPriorityClass(handle)==Normal) result=0;
            }
            return result;
        }
        catch { return 4; }
    }
}

public partial class MainWindow
{
    private readonly ComboBox backgroundChoice = new() { MinWidth=200, MaxWidth=360 };
    private readonly Button leaseButton = new() { Content="Снизить на эту сессию", IsEnabled=false };
    private readonly TextBlock leaseStatus = new() { TextWrapping=TextWrapping.Wrap, Margin=new(0,5,0,6) };
    private Process? priorityGuard;

    private void InitLease(StackPanel panel)
    {
        var card = new StackPanel();
        card.Children.Add(new TextBlock { Text="Фоновые приложения",FontSize=17,FontWeight=FontWeights.SemiBold });
        card.Children.Add(new TextBlock { Text="Выбери один процесс в игровом режиме. Обычный → ниже обычного до выхода, возврата фокуса или 30 минут. При сбое обоих процессов проверь приоритет вручную.", TextWrapping=TextWrapping.Wrap,Margin=new(0,5,0,8) });
        var row=new WrapPanel();
        var find=new Button { Content="Найти", Margin=new(6,0,6,0), IsEnabled=!safeMode&&!readOnly };
        row.Children.Add(backgroundChoice);row.Children.Add(find);row.Children.Add(leaseButton);
        card.Children.Add(row);card.Children.Add(leaseStatus);
        var tile=new Border { Child=card,CornerRadius=new(12),Padding=new(14),Margin=new(0,10,0,6) };
        tile.SetResourceReference(Border.BackgroundProperty,"Ground");
        panel.Children.Add(tile);
        find.Click+=(_,_)=>{
            if (safeMode||readOnly||priorityGuard!=null) return;
            backgroundChoice.Items.Clear();
            foreach (var p in Process.GetProcesses())
            {
                using (p)
                try
                {
                    if (ProcessLease.Allowed(p.ProcessName) && ProcessLease.Inspect(p.Id) is {} choice)
                        backgroundChoice.Items.Add(choice);
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
            }
            leaseStatus.Text=backgroundChoice.Items.Count==0?"Нет доступных приложений.":"Выбери PID и проверь путь приложения.";
        };
        backgroundChoice.SelectionChanged+=(_,_)=>{
            leaseStatus.Text=(backgroundChoice.SelectedItem as ProcessLease.Choice)?.Image ?? "";
            SyncLease();
        };
        leaseButton.Click+=async (_,_)=>{
            if (priorityGuard!=null) { EndLease(); return; }
            if (ProcessLease.ForegroundUnavailable())
            {
                leaseStatus.Text="Не удалось проверить активное окно. Приоритет не изменён.";
                return;
            }
            if (!gaming||safeMode||readOnly||backgroundChoice.SelectedItem is not ProcessLease.Choice choice ||
                System.Linq.Enumerable.Any(gameLibrary.Games,g=>string.Equals(g.Executable,choice.Image,StringComparison.OrdinalIgnoreCase))) return;
            try
            {
                using var guard=priorityGuard=ProcessLease.Start(choice);
                SyncLease();
                string? response;
                try { response=await guard.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10)); }
                catch { EndLease(); throw; }
                if (response=="active")
                {
                    leaseStatus.Text=$"{choice} · ниже обычного";
                    log.Write("gaming_priority_normal_to_below_manual");
                }
                await guard.WaitForExitAsync();
                leaseStatus.Text=guard.ExitCode switch
                {
                    0=>"Восстановлен обычный приоритет.", 3=>"Процесс завершён.",
                    5=>"Приоритет изменён извне. Оставлен без изменений.",
                    2=>"Проверь фокус, права и исходный приоритет.",
                    _=>"Восстановление не подтверждено. Проверь приоритет."
                };
                log.Write("gaming_priority_end_"+guard.ExitCode);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException or TimeoutException or ArgumentException or System.Security.SecurityException or UnauthorizedAccessException)
            { leaseStatus.Text="Проверь системную установку, подпись, фокус и приоритет приложения."; log.Write("gaming_priority_unknown"); }
            finally { priorityGuard=null; SyncLease(); }
        };
        Closed+=(_,_)=>EndLease();
    }
    private void SyncLease()
    {
        backgroundChoice.IsEnabled=priorityGuard==null;
        leaseButton.IsEnabled=priorityGuard!=null || gaming && backgroundChoice.SelectedItem!=null && !safeMode && !readOnly;
        leaseButton.Content=priorityGuard==null?"Снизить на эту сессию":"Восстановить";
    }
    private void EndLease()
    {
        try { priorityGuard?.StandardInput.Close(); }
        catch (Exception e) when (e is IOException or InvalidOperationException) { log.Write("gaming_priority_pipe_closed"); }
    }
}
