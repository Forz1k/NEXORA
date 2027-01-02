using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Linq;
using Nexora.Core;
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
internal static partial class ProcessLease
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
    [DllImport("kernel32.dll",SetLastError=true)] private static extern SafeProcessHandle OpenProcess(uint rights, bool inherit, int id);
    [DllImport("kernel32.dll")] private static extern bool DuplicateHandle(IntPtr self, SafeHandle handle, SafeProcessHandle dest, out IntPtr copy, uint access, bool inherit, uint options);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern uint GetPriorityClass(SafeProcessHandle handle);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern bool SetPriorityClass(SafeProcessHandle handle, uint priority);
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

    [DllImport("wintrust.dll",ExactSpelling=true)] private static extern IntPtr WTHelperProvDataFromStateData(IntPtr state);
    [DllImport("wintrust.dll",ExactSpelling=true)] private static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr data,uint index,bool counter,uint counterIndex);
    [DllImport("wintrust.dll",ExactSpelling=true)] private static extern IntPtr WTHelperGetProvCertFromChain(IntPtr signer,uint index);
    [DllImport("crypt32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern uint CertGetNameStringW(IntPtr cert,uint type,uint flags,[MarshalAs(UnmanagedType.LPStr)] string oid,StringBuilder? buffer,uint size);
    [StructLayout(LayoutKind.Sequential)] private struct ProviderCertPrefix { public uint Size; public IntPtr Certificate; }

    private static string? ExpectedImage(string name) => name switch
    {
        "chrome" => @"Google\Chrome\Application\chrome.exe",
        "msedge" => @"Microsoft\Edge\Application\msedge.exe",
        "firefox" => @"Mozilla Firefox\firefox.exe",
        "brave" => @"BraveSoftware\Brave-Browser\Application\brave.exe",
        "code" => @"Microsoft VS Code\Code.exe",
        "onedrive" => @"Microsoft OneDrive\OneDrive.exe",
        _ => null
    };

    internal static bool SupportedInstallation(string path)
    {
        string? expected=ExpectedImage(Path.GetFileNameWithoutExtension(path).ToLowerInvariant());
        if (expected==null) return false;
        bool Match(Environment.SpecialFolder folder)
        {
            string root=Environment.GetFolderPath(folder);
            return Path.IsPathFullyQualified(root) &&
                string.Equals(Path.Combine(root,expected),path,StringComparison.OrdinalIgnoreCase);
        }
        return Match(Environment.SpecialFolder.ProgramFiles) || Match(Environment.SpecialFolder.ProgramFilesX86);
    }

    private static bool TrustedImage(string path)
    {
        if (!SupportedInstallation(path)) return false;
        string name=Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
        WallpaperLibrary.RequireLocal(path); // refuse redirected or placeholder product installations
        using var stream=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        var file=new FileTrust { Size=(uint)Marshal.SizeOf<FileTrust>(),Path=path,Handle=stream.SafeFileHandle.DangerousGetHandle() };
        var ptr=Marshal.AllocHGlobal((int)file.Size);
        try
        {
            Marshal.StructureToPtr(file,ptr,false);
            var data=new TrustData { Size=(uint)Marshal.SizeOf<TrustData>(),Ui=2,Union=1,File=ptr,Flags=0x1000,Action=1 };
            var action=new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
            try
            {
                if (WinVerifyTrust(new IntPtr(-1),action,ref data)!=0 || data.State==IntPtr.Zero) return false;
                var provider=WTHelperProvDataFromStateData(data.State);
                var signer=provider==IntPtr.Zero?IntPtr.Zero:WTHelperGetProvSignerFromChain(provider,0,false,0);
                var cert=signer==IntPtr.Zero?IntPtr.Zero:WTHelperGetProvCertFromChain(signer,0);
                if (cert==IntPtr.Zero || Marshal.ReadInt32(cert)<Marshal.SizeOf<ProviderCertPrefix>()) return false;
                IntPtr leaf=Marshal.PtrToStructure<ProviderCertPrefix>(cert).Certificate;
                if (leaf==IntPtr.Zero) return false;
                // Subject organization on the leaf of the chain Windows actually validated, not
                // some other certificate merely present in the file. OID 2.5.4.10 = organization.
                uint n=CertGetNameStringW(leaf,3,0,"2.5.4.10",null,0);
                if (n is < 2 or > 256) return false;
                var text=new StringBuilder((int)n);
                return CertGetNameStringW(leaf,3,0,"2.5.4.10",text,n)==n &&
                    PriorityLeaseLedger.ExpectedPublisher(name,text.ToString());
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return false; }
            finally
            {
                if (data.State!=IntPtr.Zero) { data.Action=2; WinVerifyTrust(new IntPtr(-1),action,ref data); }
                GC.KeepAlive(stream);
            }
        }
        finally { Marshal.DestroyStructure<FileTrust>(ptr); Marshal.FreeHGlobal(ptr); }
    }

    // Diagnostic entry point: only read exact allowlisted installation paths; never start
    // browsers, access their profiles or modify a process. Missing products are not passes.
    internal static int CheckInstalledSigners()
    {
        int found=0,rejected=0;
        foreach (var name in new[]{"chrome","msedge","firefox","brave","code","onedrive"})
        {
            var rel=ExpectedImage(name)!;
            var roots=new[]{Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)};
            int count=0;
            foreach (var folder in roots.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!Path.IsPathFullyQualified(folder)) continue;
                var file=Path.Combine(folder,rel); if(!File.Exists(file)) continue;
                ++found; ++count; bool ok=false;
                try { ok=TrustedImage(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                    InvalidDataException or System.Security.SecurityException or NotSupportedException) { }
                Console.WriteLine($"{name} · {(ok ? "verified" : "denied")}"); if(!ok) ++rejected;
            }
            if(count==0) Console.WriteLine(name+" · not installed in supported directories");
        }
        Console.Out.Flush();
        return found==0 ? 3 : rejected==0 ? 0 : 1;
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

    internal static bool Allowed(string name) => PriorityLeaseLedger.Allowed(name.ToLowerInvariant());

    internal static PriorityObservation Observe(PriorityTicket ticket)
    {
        using var handle=OpenProcess(0x101000,false,ticket.Pid); // Query and synchronize only.
        if (handle.IsInvalid) return Marshal.GetLastPInvokeError()==87 ? PriorityObservation.TargetGone : PriorityObservation.Unknown;
        if (WaitForSingleObject(handle,0)==0) return PriorityObservation.TargetGone;
        var actual=Read(handle);
        if (actual is null) return PriorityObservation.Unknown;
        if (actual.Born!=ticket.Born || !string.Equals(Path.GetFileNameWithoutExtension(actual.Image),ticket.App,StringComparison.OrdinalIgnoreCase))
            return PriorityObservation.TargetGone;
        if (!SameUser(handle)) return PriorityObservation.Unknown;
        return GetPriorityClass(handle) switch { Normal => PriorityObservation.Original, Lower => PriorityObservation.Requested,
            0 => PriorityObservation.Unknown, _ => PriorityObservation.Independent };
    }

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

    internal static Process Start(Choice choice, SafeFileHandle liveGate)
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
            if (!DuplicateHandle(new IntPtr(-1),handle,child.SafeHandle,out var copy,0,false,2) ||
                !DuplicateHandle(new IntPtr(-1),liveGate,child.SafeHandle,out var gate,0,false,2))
                throw new InvalidOperationException();
            child.StandardInput.WriteLine($"{copy.ToInt64()} {choice.Id} {choice.Born} {gate.ToInt64()}");
            return child;
        }
        catch { child.StandardInput.Close(); child.Dispose(); throw; }
    }

    internal static int Guard()
    {
        try
        {
            var line = Task.Run(ReadControlLine).WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult()?.Split(' ');
            if (line is not [var raw,var pid,var created,var gate] || !long.TryParse(raw,out long value) || value<=0 ||
                !int.TryParse(pid,out int id) || !long.TryParse(created,out long born) ||
                !long.TryParse(gate,out long gateValue) || gateValue<=0 || gateValue==value) return 2;
            using var liveGate=new SafeFileHandle(new IntPtr(gateValue),true);
            using var handle=new SafeProcessHandle(new IntPtr(value),true);
            var choice=Read(handle);
            if (choice==null || choice.Id!=id || !SameUser(handle) || choice.Born!=born ||
                !Allowed(Path.GetFileNameWithoutExtension(choice.Image)) || !TrustedImage(choice.Image)) return 2;
            return AdjustAndRestore(handle,()=>Background(choice),TimeSpan.FromMinutes(30));
        }
        catch { return 4; }
    }

    private static string? ReadControlLine() => PriorityLeaseControl.ReadBoundedLine(Console.In);

    private static void Emit(string value) { Console.WriteLine(value); Console.Out.Flush(); }

    // Mutation only through a held kernel handle after the caller has verified its policy.
    // The test entry point below can only supply the fixture's *own* current-process handle.
    private static int AdjustAndRestore(SafeProcessHandle handle, Func<bool> eligible, TimeSpan maximum)
    {
        if (!eligible() || GetPriorityClass(handle)!=Normal) return 2;
        Emit("ready");
        // A game may have ended while Windows was validating the signed image. Do not apply a queued
        // request after the UI has already stopped or after this particular consent was cancelled.
        if (Task.Run(ReadControlLine).WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult()!="apply" ||
            WaitForSingleObject(handle,0)!=258 || !eligible() || GetPriorityClass(handle)!=Normal) return 2;
        var seen=new PriorityRestoreEvidence();
        bool ObserveHeldClass()
        {
            var live=WaitForSingleObject(handle,0);
            return seen.Sample(live,live==258 ? GetPriorityClass(handle) : 0);
        }
        int result=4;
        if (!SetPriorityClass(handle,Lower)) return 2;
        try
        {
            if (ObserveHeldClass())
            {
                Emit("active");
                var stop=Task.Run(ReadControlLine);
                var clock=Stopwatch.StartNew();
                while (clock.Elapsed<maximum && !stop.Wait(500))
                    if (!ObserveHeldClass() || !eligible()) break;
            }
        }
        finally
        {
            // A failed read is not an external edit or permission to write. A prior
            // observed independent edit remains terminal even if the class later matches again.
            if (!ObserveHeldClass()) result=seen.Outcome;
            else if (SetPriorityClass(handle,Normal) && GetPriorityClass(handle)==Normal) result=0;
        }
        return result;
    }

}

public partial class MainWindow
{
    private readonly ComboBox backgroundChoice = new() { MinWidth=200, MaxWidth=360 };
    private readonly Button leaseButton = new() { Content="Снизить приоритет выбранного", IsEnabled=false };
    private readonly TextBlock leaseStatus = new() { TextWrapping=TextWrapping.Wrap, Margin=new(0,5,0,6) };
    private readonly StackPanel leaseRows = new();
    private sealed class RunningPriority(PriorityTicket ticket, string image)
    {
        internal readonly PriorityTicket Ticket = ticket;
        internal readonly string Image = image;
        internal Process? Guard;
        internal bool Ending;
    }
    private readonly Dictionary<Guid,RunningPriority> priorityGuards = [];
    private PriorityLeaseLedger LeaseLedger => new(store.DirectoryPath);
    private bool leaseClosing;

    private static bool LeaseError(Exception e) => e is InvalidOperationException or System.ComponentModel.Win32Exception or
        IOException or InvalidDataException or UnauthorizedAccessException or TimeoutException or ArgumentException or System.Security.SecurityException or
        NotSupportedException or System.Text.Json.JsonException;
    private static string Label(PriorityTicket t) => $"{t.App} · PID {t.Pid}";
    private void InitLease(StackPanel panel)
    {
        var card = new StackPanel();
        card.Children.Add(new TextBlock { Text="Фоновые приложения",FontSize=17,FontWeight=FontWeights.SemiBold });
        card.Children.Add(new TextBlock { Text="В игровом режиме можно по одному выбрать до четырёх фоновых процессов из поддерживаемых установок Program Files. Только выбранный PID: обычный → ниже обычного. Не выбирай приложение во время звонка, воспроизведения или важной загрузки. Если подключён отдельный Runtime, его выход также завершит это разрешение.",TextWrapping=TextWrapping.Wrap,Margin=new(0,5,0,8) });
        var row=new WrapPanel();
        var find=new Button { Content="Найти процессы", Margin=new(6,0,6,0), IsEnabled=!safeMode&&!readOnly };
        row.Children.Add(backgroundChoice);row.Children.Add(find);row.Children.Add(leaseButton);
        card.Children.Add(row);InstallSmartBoostEvidence(card,find);card.Children.Add(leaseStatus);card.Children.Add(leaseRows);
        var tile=new Border { Child=card,CornerRadius=new(12),Padding=new(14),Margin=new(0,10,0,6) };
        tile.SetResourceReference(Border.BackgroundProperty,"Ground"); panel.Children.Add(tile);
        find.Click+=(_,_)=>{
            if (safeMode||readOnly) return;
            backgroundChoice.Items.Clear();
            foreach (var p in Process.GetProcesses())
            {
                using (p)
                try
                {
                    if (backgroundChoice.Items.Count<256 && ProcessLease.Allowed(p.ProcessName) &&
                        ProcessLease.Inspect(p.Id) is {} choice && ProcessLease.SupportedInstallation(choice.Image) &&
                        !gameLibrary.ContainsExecutable(choice.Image))
                        backgroundChoice.Items.Add(choice);
                }
                catch (Exception ex) when (LeaseError(ex)) { }
            }
            leaseStatus.Text=backgroundChoice.Items.Count==0?"Нет доступных приложений.":"Выбери процесс. Перед изменением Windows проверит его подпись, путь, владельца и состояние.";
            RenderLeaseRows(reconcile:true); SyncLease();
        };
        backgroundChoice.SelectionChanged+=(_,_)=>{
            leaseStatus.Text=(backgroundChoice.SelectedItem as ProcessLease.Choice)?.Image ?? "";
            SyncLease();
        };
        leaseButton.Click+=async (_,_)=>{
            if (backgroundChoice.SelectedItem is ProcessLease.Choice choice && MayStart(choice))
                await RunPriorityLease(choice);
        };
        Closed+=(_,_)=>{ leaseClosing=true; EndLease(); };
        if (!safeMode&&!readOnly) RenderLeaseRows(reconcile:true);
    }

    private bool MayStart(ProcessLease.Choice choice) => !leaseClosing && gaming && !profileRestrictions.OwnResourcesOnly && !safeMode && !readOnly &&
        priorityGuards.Count<PriorityLeaseLedger.Limit &&
        !priorityGuards.Values.Any(x=>x.Ticket.Pid==choice.Id && x.Ticket.Born==choice.Born) &&
        !gameLibrary.ContainsExecutable(choice.Image);

    private async Task RunPriorityLease(ProcessLease.Choice choice)
    {
        if (!MayStart(choice) || ProcessLease.ForegroundUnavailable())
        { leaseStatus.Text="Не удалось подтвердить фоновое состояние. Приоритет не изменён."; return; }
        RunningPriority? item=null; PriorityLeaseLedger.LiveIntent? intent=null; PriorityPhase outcome=PriorityPhase.Unverified;
        try
        {
            // Commit intent before starting a guard that can mutate Windows. Fail closed if storage is unavailable.
            intent=LeaseLedger.Acquire(choice.Id,choice.Born,Path.GetFileNameWithoutExtension(choice.Image).ToLowerInvariant());
            var ticket=intent.Ticket;
            item=new(ticket,choice.Image); priorityGuards.Add(ticket.Operation,item);
            var hostLifetime=NamedRuntimePilot.SelectedHostLifetime;
            if (hostLifetime.IsCancellationRequested) { outcome=PriorityPhase.NotApplied; return; }
            using var stopOnHostExit=hostLifetime.Register(() => {
                // The Dispatcher alone owns UI/guard state. No native call or arbitrary process access.
                if (!Dispatcher.HasShutdownStarted) _=Dispatcher.InvokeAsync(() => {
                    if (!leaseClosing && priorityGuards.TryGetValue(ticket.Operation,out var stillActive) && !stillActive.Ending)
                        RequestEnd(stillActive);
                });
            });
            using var guard=ProcessLease.Start(choice,intent.Gate.SafeFileHandle);
            item.Guard=guard; RenderLeaseRows(); SyncLease();
            try
            {
                var response=await guard.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10));
                if (response=="ready" && !hostLifetime.IsCancellationRequested && gaming && !profileRestrictions.OwnResourcesOnly && !leaseClosing && !item.Ending &&
                    !gameLibrary.ContainsExecutable(choice.Image))
                {
                    await guard.StandardInput.WriteLineAsync("apply");
                    await guard.StandardInput.FlushAsync();
                    response=await guard.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8));
                }
                else RequestEnd(item);
                if (response=="active")
                {
                    LeaseLedger.Receipt(ticket.Operation,PriorityPhase.Active);
                    log.Write("gaming_priority_normal_to_below_manual");
                    leaseStatus.Text=Label(ticket)+" · ниже обычного";
                    RenderLeaseRows();
                }
            }
            catch (Exception ex) when (LeaseError(ex))
            { RequestEnd(item); }
            await guard.WaitForExitAsync();
            outcome=guard.ExitCode switch { 0=>PriorityPhase.Restored, 2=>PriorityPhase.NotApplied, 3=>PriorityPhase.Exited,
                5=>PriorityPhase.ExternalChange, _=>PriorityPhase.Unverified };
            log.Write("gaming_priority_end_"+guard.ExitCode);
        }
        catch (Exception ex) when (LeaseError(ex))
        { leaseStatus.Text="Не удалось начать или подтвердить действие. Проверь фокус, подпись, права и журнал восстановления."; log.Write("gaming_priority_unknown"); }
        finally
        {
            if (item!=null)
            {
                priorityGuards.Remove(item.Ticket.Operation);
                try { LeaseLedger.Receipt(item.Ticket.Operation,outcome); }
                catch (Exception ex) when (LeaseError(ex)) { log.Write("gaming_priority_receipt_pending"); }
            }
            intent?.Dispose();
            if (!leaseClosing) { RenderLeaseRows(reconcile:true); SyncLease(); }
        }
    }

    private void RenderLeaseRows(bool reconcile=false)
    {
        if (safeMode || readOnly || leaseClosing) return;
        leaseRows.Children.Clear();
        try
        {
            var all=LeaseLedger.Snapshot();
            if (reconcile)
            {
                foreach (var ticket in all.Where(t=>t.Pending && !priorityGuards.ContainsKey(t.Operation)))
                    LeaseLedger.Reconcile(ticket.Operation,ProcessLease.Observe);
                all=LeaseLedger.Snapshot();
            }
            if (all.Length==0) return;
            foreach (var ticket in all.Where(t=>t.Pending).Concat(all.Where(t=>!t.Pending).Take(4)))
            {
                string state = ticket.Phase switch {
                    PriorityPhase.Restored => "обычный приоритет восстановлен",
                    PriorityPhase.OriginalObserved => "сейчас обычный; повторное изменение не выполнялось",
                    PriorityPhase.Exited => "исходный процесс завершился",
                    PriorityPhase.ExternalChange => "стороннее изменение сохранено",
                    PriorityPhase.NotApplied => "приоритет не изменён",
                    _ => priorityGuards.TryGetValue(ticket.Operation,out var running)
                        ? running.Ending ? "ожидаем восстановления" : ticket.Phase==PriorityPhase.Active ? "ниже обычного" : "проверка"
                        : "восстановление не подтверждено; проверь приоритет в Диспетчере задач" };
                var line=new WrapPanel { Margin=new(0,3,0,1) };
                line.Children.Add(new TextBlock { Text=Label(ticket)+" · "+state,TextWrapping=TextWrapping.Wrap,
                    VerticalAlignment=VerticalAlignment.Center,MaxWidth=440,Margin=new(0,0,8,0) });
                if (priorityGuards.TryGetValue(ticket.Operation,out var item) && !item.Ending)
                {
                    var restore=new Button { Content="Восстановить" };
                    restore.Click+=(_,_)=>{ RequestEnd(item); RenderLeaseRows(); };
                    line.Children.Add(restore);
                }
                leaseRows.Children.Add(line);
            }
        }
        catch (Exception ex) when (LeaseError(ex))
        { leaseStatus.Text="Журнал восстановления недоступен. Новые изменения без сохранённого намерения не выполняются."; }
    }
    private const string ProfileLeaseMessage="Авто-профиль разрешает только ресурсы NEXORA. Новые внешние изменения заблокированы; активным наблюдателям отправлена команда возврата.";
    private void SyncLease()
    {
        UpdateAlternateGameControls();
        bool updated=false;
        foreach (var item in priorityGuards.Values)
        {
            if (item.Ending || (!profileRestrictions.OwnResourcesOnly && !gameLibrary.ContainsExecutable(item.Image))) continue;
            RequestEnd(item); updated=true;
        }
        if (updated) RenderLeaseRows();
        if (profileRestrictions.OwnResourcesOnly)
            leaseStatus.Text=ProfileLeaseMessage;
        else if (leaseStatus.Text==ProfileLeaseMessage)
            leaseStatus.Text="Ограничение авто-профиля снято. Снижение приоритета требует нового выбора процесса.";
        backgroundChoice.IsEnabled=!safeMode&&!readOnly&&!profileRestrictions.OwnResourcesOnly;
        leaseButton.IsEnabled=backgroundChoice.SelectedItem is ProcessLease.Choice choice && MayStart(choice);
        SyncSmartBoostEvidence();
    }
    private void RequestEnd(RunningPriority item)
    {
        item.Ending=true;
        try { item.Guard?.StandardInput.Close(); }
        catch (Exception e) when (e is IOException or InvalidOperationException) { log.Write("gaming_priority_pipe_closed"); }
    }
    private void EndLease()
    { ClearSmartBoostEvidence(); foreach (var item in priorityGuards.Values.ToArray()) RequestEnd(item); if (!leaseClosing) RenderLeaseRows(); }
}
