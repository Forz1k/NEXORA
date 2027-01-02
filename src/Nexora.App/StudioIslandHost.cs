using System;
using System.ComponentModel;
using System.Buffers.Binary;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Nexora.App;

// Starts and closes the Island bundled with this build, only after the owner's click. The file must
// carry the digest compiled into Studio and stays locked against replacement while it is started.
public partial class MainWindow
{
    [DllImport("user32.dll", EntryPoint = "FindWindowW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr FindIslandWindow(string kind, string? title);

    private const string IslandWindowClass = "NEXORA.IntelligentDesktop.Island.1";
    private static readonly string? IslandDigest = typeof(MainWindow).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .SingleOrDefault(x => x.Key == "NexoraIslandSha256")?.Value;
    private static string IslandFile => Path.Combine(AppContext.BaseDirectory, "island", "nexora-host.exe");
    private static IntPtr IslandWindow => FindIslandWindow(IslandWindowClass, null);

    private Button? islandRun;
    private TextBlock? islandRunState;
    private DispatcherTimer? islandWatch;
    private bool islandStarting;
    private bool islandUiClosed;
    private int startedIslandPid;
    private long startedIslandGeneration;
    private bool startedIslandAuthenticated;

    [DllImport("user32.dll", EntryPoint = "GetWindowThreadProcessId", ExactSpelling = true)]
    private static extern uint IslandWindowOwnerProcess(IntPtr window, out uint pid);

    private FrameworkElement BuildIslandRun()
    {
        islandRun = new Button { Style = (Style)FindResource("StudioPrimary"), MinWidth = 168, MinHeight = 38, VerticalAlignment = VerticalAlignment.Center };
        islandRun.Click += (_, _) => ToggleIsland();
        islandRunState = Say("", 13, false, "HomeBannerInk", true);
        islandRunState.VerticalAlignment = VerticalAlignment.Center;
        islandRunState.Margin = new Thickness(0, 0, 16, 0);
        AutomationProperties.SetLiveSetting(islandRunState, AutomationLiveSetting.Polite);
        var row = new DockPanel();
        DockPanel.SetDock(islandRun, Dock.Right);
        row.Children.Add(islandRun); row.Children.Add(islandRunState);
        islandWatch = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(1.5) };
        islandWatch.Tick += (_, _) => ShowIslandRun();
        IslandReferencePage.IsVisibleChanged += (_, _) =>
        {
            if (IslandReferencePage.IsVisible) { ShowIslandRun(); islandWatch.Start(); } else islandWatch.Stop();
        };
        Closed += (_, _) => { islandUiClosed = true; islandWatch.Stop(); };
        return Glass(row, new Thickness(0, 0, 0, 14));
    }

    private void ShowIslandRun(string? problem = null)
    {
        if (islandUiClosed || islandRun is null || islandRunState is null) return;
        IntPtr observed = IslandWindow;
        bool on = observed != IntPtr.Zero, here = IslandDigest is not null && File.Exists(IslandFile);
        bool own = on && IsOwnIslandWindow(observed);
        string action = TranslateStudio(on ? own ? "Закрыть остров" : "Остров уже запущен" : "Запустить остров");
        if (!Equals(islandRun.Content, action)) islandRun.Content = action;
        islandRun.IsEnabled = !islandStarting && (on ? own : here && !safeMode);
        string state = TranslateStudio(problem ?? (on ? own ? "Остров на экране: вверху по центру. Правая кнопка мыши открывает его меню." : "Другой экземпляр острова. Закрой его через собственное меню."
            : safeMode ? "Безопасный профиль: запуск недоступен, предпросмотр работает отдельно." : here ? "Остров не запущен." : "Нативный модуль не входит в эту сборку. Предпросмотр доступен."));
        if (islandRunState.Text != state) islandRunState.Text = state;
    }

    private async void ToggleIsland()
    {
        if (islandStarting || islandUiClosed) return;
        IntPtr window = IslandWindow;
        if (window != IntPtr.Zero)
        {
            if (!TryCloseOwnIsland(window)) ShowIslandRun("Не удалось подтвердить этот экземпляр. Закрой остров через его меню.");
        }
        else
        {
            islandStarting = true;
            ShowIslandRun("Запуск острова…");
            string? problem = null;
            try { problem = await StartIslandAsync(); }
            finally { islandStarting = false; if(!islandUiClosed) ShowIslandRun(problem); }
            if(problem is not null)return;
        }
        if (!islandUiClosed && !Dispatcher.HasShutdownStarted) _ = Dispatcher.BeginInvoke(() => ShowIslandRun(), DispatcherPriority.Background);
    }

    // A class name is discovery, never authority to post WM_CLOSE. The
    // process generation is recorded only after this Studio's digest-checked
    // launch (and authenticated package handshake when available).
    private bool IsOwnIslandWindow(IntPtr window)
    {
        if(window==IntPtr.Zero || startedIslandPid<=0 || startedIslandGeneration<=0 ||
            IslandWindowOwnerProcess(window,out uint owner)==0 || owner!=(uint)startedIslandPid)return false;
        try
        {
            using var process=Process.GetProcessById(startedIslandPid);
            return !process.HasExited && process.StartTime.ToFileTimeUtc()==startedIslandGeneration &&
                string.Equals(process.MainModule?.FileName,IslandFile,StringComparison.OrdinalIgnoreCase) &&
                IslandWindowOwnerProcess(window,out uint current)!=0 && current==owner;
        }
        catch(Exception ex) when(ex is Win32Exception or InvalidOperationException or ArgumentException or NotSupportedException){return false;}
    }
    private bool TryCloseOwnIsland(IntPtr window)
    {
        if (!IsOwnIslandWindow(window)) return false;
        try
        {
            using var file = new FileStream(IslandFile, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (IslandDigest is null || !Convert.ToHexString(SHA256.HashData(file)).Equals(IslandDigest,StringComparison.OrdinalIgnoreCase) ||
                !IsOwnIslandWindow(window)) return false;
            return PostIslandLookMessage(window,0x0010,IntPtr.Zero,IntPtr.Zero);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){return false;}
    }

    private readonly record struct IslandStartResult(string? Problem, int Pid, long Generation, bool Authenticated,GamingWriteLink? Link=null);
    private async Task<string?> StartIslandAsync()
    {
        startedIslandPid = 0; startedIslandGeneration = 0; startedIslandAuthenticated = false;
        if (safeMode || IslandDigest is null) return "В этой сборке нет острова.";
        string digest = IslandDigest;
        bool anchored = NamedRuntimePilot.HasIslandPortableAnchor;
        bool gamingLink=anchored && CanEditGames && shareHubIsland.IsChecked==true;
        bool iconLink=gamingLink&&IconLaunchRequested;
        IslandStartResult result = await Task.Run(() => LaunchIslandAsync(digest, anchored,gamingLink,iconLink));
        hubLink?.Dispose();hubLink=result.Link;
        if(islandUiClosed){hubLink?.Dispose();hubLink=null;}
        PublishGamingIslandContext();
        startedIslandPid = result.Pid;
        startedIslandGeneration = result.Generation;
        startedIslandAuthenticated = result.Authenticated;
        return result.Problem;
    }

    private static byte[] IslandHello(byte op, uint owner, ulong parent, ulong child, byte[] nonce)
    {
        var frame = new byte[48];
        "NXIS"u8.CopyTo(frame);
        frame[4] = 1; frame[5] = op;
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(8), owner);
        BinaryPrimitives.WriteUInt64LittleEndian(frame.AsSpan(16), parent);
        BinaryPrimitives.WriteUInt64LittleEndian(frame.AsSpan(24), child);
        nonce.CopyTo(frame, 32);
        return frame;
    }
    private static async Task<IslandStartResult> LaunchIslandAsync(string expectedDigest, bool anchored,bool gamingLink,bool iconLink=false)
    {
        if(iconLink&&(!anchored||!gamingLink))return new("Для значка нужен защищённый игровой канал.",0,0,false);
        Process? launched = null;
        try
        {
            using var file = new FileStream(IslandFile, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!Convert.ToHexString(SHA256.HashData(file)).Equals(expectedDigest, StringComparison.OrdinalIgnoreCase))
                return new("Файл острова изменён. Запуск остановлен.",0,0,false);
            var info = new ProcessStartInfo(IslandFile) { UseShellExecute = false, CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(IslandFile)! };
            if (anchored)
            {
                // A declared package anchor must validate; do not downgrade
                // corrupted authenticated package to ordinary standalone.
                string identity = NamedRuntimePilot.IslandLaunchIdentity();
                info.ArgumentList.Add(iconLink?"--owned-island-gaming-session-v10":
                    gamingLink?"--owned-island-gaming-session-v1":"--owned-island-session-v1");
                info.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
                info.ArgumentList.Add(identity);
                info.RedirectStandardInput = true; info.RedirectStandardOutput = true;
            }
            else info.ArgumentList.Add("--island-session"); // unchanged fallback; no clipboard factory
            launched = Process.Start(info);
            if (launched is null) return new("Не удалось запустить остров.",0,0,false);
            int pid = launched.Id;
            long created = launched.StartTime.ToFileTimeUtc();
            if (anchored)
            {
                using var parent = Process.GetCurrentProcess();
                byte[] nonce = RandomNumberGenerator.GetBytes(16);
                var hello = IslandHello(1,(uint)Environment.ProcessId,
                    (ulong)parent.StartTime.ToFileTimeUtc(),(ulong)created,nonce);
                if(iconLink)hello[5]=3;else if(gamingLink)hello[5]=2; // must receive mode-specific response, no legacy downgrade
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
                await launched.StandardInput.BaseStream.WriteAsync(hello.AsMemory(), timeout.Token).AsTask().WaitAsync(timeout.Token).ConfigureAwait(false);
                await launched.StandardInput.BaseStream.FlushAsync(timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false);
                byte[] reply = new byte[48];
                await launched.StandardOutput.BaseStream.ReadExactlyAsync(reply.AsMemory(), timeout.Token).AsTask().WaitAsync(timeout.Token).ConfigureAwait(false);
                hello[5] = iconLink?(byte)0x83:gamingLink?(byte)0x82:(byte)0x81;
                if(!CryptographicOperations.FixedTimeEquals(hello,reply) || launched.HasExited)
                    throw new InvalidDataException("Unexpected verified Island handshake.");
            }
            if(gamingLink){
                var link=new GamingWriteLink(launched,launched.StandardInput.BaseStream,iconLink);
                launched=null;return new(null,pid,created,true,link);
            }
            return new(null,pid,created,anchored);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or Win32Exception or InvalidOperationException or OperationCanceledException or NotSupportedException or FormatException)
        {
            // Kill only the original process object this launch started, never
            // an arbitrary PID. No fallback when authenticated proof fails.
            if (anchored && launched is not null)
            {
                try { if(!launched.HasExited) { launched.Kill(); launched.WaitForExit(3000); } }
                catch (Exception stop) when (stop is Win32Exception or InvalidOperationException) { }
            }
            return new(anchored?"Не удалось запустить проверенный остров.":"Не удалось запустить остров.",0,0,false);
        }
        finally { launched?.Dispose(); }
    }

    internal async Task VerifyClipboardIslandLaunchHostedAsync(string fixtureDirectory)
    {
        if (Environment.GetEnvironmentVariable("NEXORA_ISOLATED_CLIPBOARD_QA")!="1" ||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" || IslandWindow!=IntPtr.Zero)
            throw new InvalidOperationException("Owned hosted Island fixture required.");
        bool expect = Environment.GetEnvironmentVariable("NEXORA_ISLAND_PACKAGE_EXPECT_AUTH")=="1";
        if (expect!=NamedRuntimePilot.HasIslandPortableAnchor)
            throw new InvalidOperationException("Expected package anchor state differs.");
        bool gamingFixture=Environment.GetEnvironmentVariable("NEXORA_GAMING_ISLAND_LINK_QA")=="1";
        if(gamingFixture)File.WriteAllText(Path.Combine(fixtureDirectory,"gaming-link-stages.txt"),"ANCHORED_FIXTURE_VALIDATED\n");
        string? failure = await StartIslandAsync();
        if(gamingFixture && failure==null)File.AppendAllText(Path.Combine(fixtureDirectory,"gaming-link-stages.txt"),"BASELINE_LAUNCH_RETURNED\n");
        if (Environment.GetEnvironmentVariable("NEXORA_ISLAND_PACKAGE_EXPECT_REJECT")=="1")
        {
            if(!expect || failure is null || startedIslandPid!=0 || IslandWindow!=IntPtr.Zero)throw new InvalidOperationException("Tampered anchored package did not reject.");
            File.WriteAllText(Path.Combine(fixtureDirectory,"clipboard-island-package-route.txt"),"TAMPERED_ANCHORED_PACKAGE_REJECTED_NO_FALLBACK");
            return;
        }
        if(failure is not null || startedIslandPid<=0 || startedIslandAuthenticated!=expect)
            throw new InvalidOperationException("Island launch proof unavailable.");
        using var exact = Process.GetProcessById(startedIslandPid);
        if(exact.StartTime.ToFileTimeUtc()!=startedIslandGeneration)
            throw new InvalidOperationException("Island process generation changed.");
        try
        {
            IntPtr w = IntPtr.Zero;
            for(int i=0;i<80;i++){w=IslandWindow;if(w!=IntPtr.Zero)break;await Task.Delay(100);}
            if(w==IntPtr.Zero || IslandWindowOwnerProcess(w,out uint owner)==0 || owner!=(uint)startedIslandPid)
                throw new InvalidOperationException("Exact owned Island window not observed.");
            // Same actual HWND, but unknown and mismatched generations must
            // reject rather than sending close solely because its class matches.
            long recorded = startedIslandGeneration;
            startedIslandGeneration = 0;
            if(TryCloseOwnIsland(w) || exact.HasExited)throw new InvalidOperationException("Unknown Island generation accepted.");
            startedIslandGeneration = recorded+1;
            if(TryCloseOwnIsland(w) || exact.HasExited)throw new InvalidOperationException("Wrong Island generation accepted.");
            startedIslandGeneration = recorded;
            if(!TryCloseOwnIsland(w))throw new InvalidOperationException("Exact Island generation close rejected.");
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(8));
            await exact.WaitForExitAsync(timeout.Token);
            if(exact.ExitCode!=0)throw new InvalidOperationException("Unexpected Island close exit.");
        }
        finally
        {
            // QA process only, exact handle once verified above.
            if(!exact.HasExited){exact.Kill();exact.WaitForExit(3000);}
        }
        if(expect && gamingFixture){
            File.AppendAllText(Path.Combine(fixtureDirectory,"gaming-link-stages.txt"),"BASELINE_OWNED_EXIT\n");
            await VerifyGamingIslandSourceHosted(fixtureDirectory);
            await VerifyGamingIconPairForHosted(fixtureDirectory);
        }
        File.WriteAllText(Path.Combine(fixtureDirectory,"clipboard-island-package-route.txt"),
            expect?"AUTHENTICATED_PACKAGE_ISLAND_STARTED_AND_CLOSED":"LEGACY_UNAUTHENTICATED_ISLAND_STARTED_AND_CLOSED");
        File.WriteAllText(Path.Combine(fixtureDirectory,"clipboard-island-close-identity.txt"),"UNKNOWN_AND_WRONG_GENERATION_CLOSE_REJECTED");
    }
}
