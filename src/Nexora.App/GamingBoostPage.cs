using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Nexora.Core;

namespace Nexora.App;

internal static class GameProcessProbe
{
    // Query-only access. Image, creation time and liveness come from the same pinned process.
    private const uint QueryAndSynchronize = 0x00101000, StillRunning = 258, TokenQuery = 8;
    [DllImport("kernel32.dll")]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(SafeProcessHandle handle, uint timeout);
    [DllImport("kernel32.dll")]
    private static extern bool GetProcessTimes(SafeProcessHandle handle, out long born, out long exit,
        out long kernel, out long user);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle handle, int flags, StringBuilder image, ref int length);
    [DllImport("advapi32.dll")]
    private static extern bool OpenProcessToken(SafeProcessHandle handle, uint access, out SafeAccessTokenHandle token);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr window,out uint processId);

    // No window title, input hook, or launch. A transient/secure/ambiguous window is
    // unknown; a known non-game foreground does not count as a game process exit.
    internal static (IntPtr Window,int Pid) Foreground()
    {
        var window=GetForegroundWindow();
        return window!=IntPtr.Zero && GetWindowThreadProcessId(window,out uint pid)!=0 &&
            pid is > 0 and <= int.MaxValue && GetForegroundWindow()==window ? (window,(int)pid) : default;
    }

    // Existing trusted profile observer supplies generation/path/user/session. Reconfirm the exact
    // foreground kernel object at both ends of a delayed device/global observation, without enumeration.
    internal static bool IsSameForegroundGeneration(GameProcessGeneration generation){
        var before=Foreground();if(!generation.IsVerified||before.Pid!=generation.Pid)return false;
        using var h=OpenProcess(QueryAndSynchronize,false,generation.Pid);
        return !h.IsInvalid&&GetProcessTimes(h,out long born,out _,out _,out _)&&born==generation.CreationFileTime&&
            WaitForSingleObject(h,0)==StillRunning&&Foreground()==before;
    }

    internal static (GamePresence State, GameProcessGeneration Generation) Observe(string executable)
    {
        var probe=Observe(executable,0);
        return (probe.State,probe.Generation);
    }

    private static bool IsPreferred(int pid,int preferredPid)=>preferredPid!=0 && pid==preferredPid;

    internal static (GamePresence State, GameProcessGeneration Generation, bool PreferredUnconfirmed) Observe(string executable,int preferredPid)
        =>Observe(executable,preferredPid,findAmbiguity:false,out _);
    private static (GamePresence State, GameProcessGeneration Generation, bool PreferredUnconfirmed) Observe(
        string executable,int preferredPid,bool findAmbiguity,out bool ambiguous)
    {
        ambiguous=false;
        (GamePresence State, GameProcessGeneration Generation, bool PreferredUnconfirmed)? first=null;
        Process[] candidates;
        try { candidates = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable)); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException)
        { return (GamePresence.Unknown, default, preferredPid!=0); }
        bool uncertain = false, preferredUnconfirmed=false;
        try
        {
            using var current = Process.GetCurrentProcess();
            using var identity = WindowsIdentity.GetCurrent();
            int session = current.SessionId;
            if (session == 0 || identity.User is not { } currentUser || candidates.Length > 128)
                return (GamePresence.Unknown, default, preferredPid!=0);
            foreach (var candidate in candidates.OrderBy(p => p.Id != preferredPid).ThenBy(p => p.Id))
            {
                try
                {
                    using var handle = OpenProcess(QueryAndSynchronize, false, candidate.Id);
                    if (handle.IsInvalid) { uncertain = true; preferredUnconfirmed|=IsPreferred(candidate.Id,preferredPid); continue; }
                    uint liveness = WaitForSingleObject(handle, 0);
                    if (liveness == 0) continue;
                    if (liveness != StillRunning) { uncertain = true; preferredUnconfirmed|=IsPreferred(candidate.Id,preferredPid); continue; }
                    if (candidate.SessionId != session) continue;
                    int length = 1024;
                    var image = new StringBuilder(length);
                    if (!QueryFullProcessImageNameW(handle, 0, image, ref length)) { uncertain = true; preferredUnconfirmed|=IsPreferred(candidate.Id,preferredPid); continue; }
                    if (!string.Equals(executable, image.ToString(), StringComparison.OrdinalIgnoreCase)) continue;
                    if (!GetProcessTimes(handle, out long born, out _, out _, out _) || born <= 0 ||
                        !OpenProcessToken(handle, TokenQuery, out var token))
                    { uncertain = true; preferredUnconfirmed|=IsPreferred(candidate.Id,preferredPid); continue; }
                    using (token)
                    using (var owner = new WindowsIdentity(token.DangerousGetHandle()))
                    {
                        if (owner.User is not { } targetUser) { uncertain = true; preferredUnconfirmed|=IsPreferred(candidate.Id,preferredPid); continue; }
                        if (!targetUser.Equals(currentUser)) continue;
                    }
                    // SessionId is queried through Process, so recheck the original kernel object before accepting.
                    liveness = WaitForSingleObject(handle, 0);
                    if (liveness == 0) continue;
                    if (liveness != StillRunning) { uncertain = true; preferredUnconfirmed|=IsPreferred(candidate.Id,preferredPid); continue; }
                    if(first!=null){ambiguous=true;return first.Value;}
                    first=(GamePresence.Running,new(candidate.Id,born),preferredUnconfirmed);
                    if(!findAmbiguity)return first.Value;
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException or UnauthorizedAccessException or System.Security.SecurityException)
                { uncertain = true; preferredUnconfirmed|=IsPreferred(candidate.Id,preferredPid); }
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException or System.Security.SecurityException)
        { return (GamePresence.Unknown, default, preferredPid!=0); }
        finally { foreach (var candidate in candidates) candidate.Dispose(); }
        ambiguous|=uncertain;
        return first ?? (uncertain ? GamePresence.Unknown : GamePresence.NotRunning, default, preferredUnconfirmed);
    }

    // Used by both Studio and the explicitly started desktop worker. No process mutation.
    internal static (GameProfileObservation[] Observations, (IntPtr Window, int Pid) Foreground) ReadBatch(
        GameProfile[] watched, long started,bool hub=false,Func<GameProfile,bool>? inHub=null)
    {
        bool observeFocus=watched.Any(game=>game.ForegroundOnly || (hub && game.RecordSessions && (inHub?.Invoke(game)??true)));
        var foreground=observeFocus?GameProcessProbe.Foreground():default;
        var observations = new GameProfileObservation[watched.Length];
        for (int i = 0; i < watched.Length; i++)
        {
            if (Stopwatch.GetElapsedTime(started) >= TimeSpan.FromSeconds(4))
            { observations[i]=new(watched[i],GamePresence.Unknown,default); continue; }
            var game=watched[i];
            var state=GamePresence.NotRunning;
            GameProcessGeneration generation=default;
            string? matched=null;
            int preferredPid=game.ForegroundOnly?foreground.Pid:0;
            bool preferredUnconfirmed=false,ambiguous=false,legacyComplete=false;
            bool inspectAll=hub && game.RecordSessions && (inHub?.Invoke(game)??true);
            GameProcessGeneration firstVerified=default;
            foreach (var path in game.Paths())
            {
                if (!GameProcessProbe.IsLocalGamePath(path))
                {
                    ambiguous=true;
                    if (state!=GamePresence.Running) state=GamePresence.Unknown;
                    continue;
                }
                var probe=Observe(path,preferredPid,inspectAll,out bool ambiguousPath);
                ambiguous|=ambiguousPath || probe.State==GamePresence.Unknown;
                if(probe.State==GamePresence.Running){
                    if(firstVerified.IsVerified && firstVerified!=probe.Generation)ambiguous=true;
                    firstVerified=probe.Generation;
                }
                if(legacyComplete)continue; // Extra Hub evidence must never change existing Boost selection.
                preferredUnconfirmed |= probe.PreferredUnconfirmed;
                if (probe.State==GamePresence.Running)
                {
                    state=GamePresence.Running;
                    generation=probe.Generation;matched=path;
                    // An alternate EXE, or a later instance of the same EXE,
                    // can own the foreground while the first is in the background.
                    if (preferredPid==0 || generation.Pid==preferredPid){
                        if(!inspectAll)break;
                        legacyComplete=true;
                    }
                }
                else if (probe.State==GamePresence.Unknown && state!=GamePresence.Running)
                    state=GamePresence.Unknown;
            }
            var focusPid=game.ForegroundOnly || (hub && game.RecordSessions && (inHub?.Invoke(game)??true)) ? foreground.Pid : 0;
            var focus=focusPid==0 ? GameFocusState.Unknown :
                generation.Pid==focusPid ? GameFocusState.Foreground :
                preferredUnconfirmed ? GameFocusState.Unknown : GameFocusState.Background;
            observations[i]=new(game,state,generation,focus,inspectAll && !ambiguous ? matched : null,inspectAll && ambiguous);
        }
        return (observations,foreground);
    }

    internal static void ValidateFreshness(GameProfileObservation[] observations,
        (IntPtr Window,int Pid) foreground,long started,bool hub=false,Func<GameProfile,bool>? inHub=null)
    {
        bool stale=Stopwatch.GetElapsedTime(started)>TimeSpan.FromSeconds(4);
        bool crossedFocus=observations.Any(item=>item.Profile.ForegroundOnly || (hub && item.Profile.RecordSessions && (inHub?.Invoke(item.Profile)??true))) &&
            (foreground.Pid==0 || Foreground()!=foreground);
        for (int i=0;i<observations.Length;i++)
        {
            if (stale) observations[i]=observations[i] with {
                Presence=GamePresence.Unknown,Generation=default,Focus=GameFocusState.Unknown,MatchedExecutable=null };
            else if (crossedFocus && (observations[i].Profile.ForegroundOnly || (hub && observations[i].Profile.RecordSessions && (inHub?.Invoke(observations[i].Profile)??true))))
                observations[i]=observations[i] with { Focus=GameFocusState.Unknown };
        }
    }

    // A manifest hint is advisory. Check every existing directory from the drive root down
    // before setting a shell dialog's initial directory or opening an executable resource.
    internal static bool IsLocalGameDirectory(string? folder)
    {
        if(string.IsNullOrWhiteSpace(folder))return false;
        try{
            var full=Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            if(!string.Equals(full,Path.TrimEndingDirectorySeparator(folder),StringComparison.OrdinalIgnoreCase)||
               !IsLocalGamePath(Path.Combine(full,"NexoraHint.exe")))return false;
            var root=Path.GetPathRoot(full)!;string current=root;
            static bool DirectoryOnly(string p){var a=File.GetAttributes(p);return (a&(FileAttributes.Directory|FileAttributes.ReparsePoint))==FileAttributes.Directory;}
            if(!DirectoryOnly(root))return false;
            var rel=Path.GetRelativePath(root,full);
            if(rel!=".")foreach(var part in rel.Split(Path.DirectorySeparatorChar)){
                if(part is "" or "." or "..")return false;
                current=Path.Combine(current,part);if(!DirectoryOnly(current))return false;
            }
            return true;
        }catch(Exception ex) when(ex is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException){return false;}
    }
    internal static bool IsLocalGamePath(string? path)
    {
        if (string.IsNullOrEmpty(path) || path.Length is < 7 or > 350 || !Path.IsPathFullyQualified(path) ||
            !string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase) ||
            path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != Path.DirectorySeparatorChar ||
            path.AsSpan(2).Contains(':') || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            return false;
        try
        {
            return string.Equals(path, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase) &&
                new DriveInfo(Path.GetPathRoot(path)!).DriveType == DriveType.Fixed;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        { return false; }
    }
}

public partial class MainWindow
{
    private readonly GameBoostAutomation gameBoost = new();
    private readonly DispatcherTimer gameProbeTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(4) };
    private GameLibraryData gameLibrary = new([], []);
    private bool gameProbeBusy, gameControlsSyncing, gameLibraryReadOnly, launcherScanBusy;
    private int gameProbeRevision;
    private long? lastGameProbe;
    private readonly GameProfileTimeline gameTimeline = new();
    private readonly GameHistoryOutbox gameHistoryOutbox = new();
    private readonly DispatcherTimer gameHistoryRetryTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(15) };
    private readonly TextBlock gameHistoryWriteStatus = new() { Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap, Margin = new(0,4,0,4) };
    private bool gameWindowClosed;
    private GameLibraryStore GameLibrary => new(store.DirectoryPath);
    private GameProfile? SelectedGame => GamePicker.SelectedItem as GameProfile;
    private bool CanEditGames => desktopAllowed && !gameLibraryReadOnly;
    private GameProfile[] ArmedGames => CanEditGames
        ? gameLibrary.Games.Where(game => GamingHubSessions.IsSupported(game) && (game.Auto || (game.RecordSessions && game.WorkerGrant==Guid.Empty))).ToArray()
        : [];

    private GameSessionRestrictions profileRestrictions;
    private readonly CheckBox pauseProfileSampler = new() {
        Content="Приостановить подробные замеры процессов",Margin=new(0,4,0,4) };
    private readonly CheckBox ownOnlyProfile = new() {
        Content="Только ресурсы NEXORA: не снижать приоритет фоновых приложений",Margin=new(0,4,0,4) };
    private readonly CheckBox foregroundOnlyProfile = new() {
        Content="Авто-режим только когда окно игры активно",Margin=new(0,4,0,4) };
    private readonly CheckBox cpuRamProfile = new() {
        Content="В игре оставлять только сводку CPU/RAM",Margin=new(0,4,0,4),
        ToolTip="Без списка процессов, дисковых, сетевых и GPU-счётчиков. Не включает выключенный мониторинг. Полная пауза имеет приоритет."
    };
    private void EditProfileRestrictions(object sender,RoutedEventArgs args)
    {
        if (gameControlsSyncing || !CanEditGames || SelectedGame is not {} game) return;
        ConfigureGameLibrary(gameLibrary.Put(game with {
            PauseDetailedSampler=pauseProfileSampler.IsChecked==true,
            OwnResourcesOnly=ownOnlyProfile.IsChecked==true,
            ForegroundOnly=foregroundOnlyProfile.IsChecked==true,
            CpuRamSummary=cpuRamProfile.IsChecked==true
        }),game.Executable);
    }

    private void RefreshProfileRestrictions(bool syncConsumers=true)
    {
        var next=gameBoost.OwnsSession ? gameTimeline.Restrictions(gameLibrary) : default;
        if (profileRestrictions==next) return;
        var previous=profileRestrictions;
        profileRestrictions=next;
        if (!syncConsumers) return; // SetGamingMode will reconcile both on transition.
        if (previous.SamplerScope(gaming)!=next.SamplerScope(gaming) && monitor.IsChecked==true) SyncSampling();
        if (previous.OwnResourcesOnly!=next.OwnResourcesOnly) SyncLease();
    }

    private readonly TextBlock alternateGamePath = new() { TextWrapping=TextWrapping.Wrap,Margin=new(0,5,0,4) };
    private readonly Button chooseAlternateGame = new() { Content="Выбрать второй EXE…",Margin=new(0,0,6,0) };
    private readonly Button clearAlternateGame = new() { Content="Убрать второй EXE" };
    private void InitializeGamingBoost()
    {
        if (!safeMode && !readOnly)
        {
            try
            {
                var old = studioOptions.GameExecutable;
                gameLibrary = GameLibrary.Load() ??
                    (GameProcessProbe.IsLocalGamePath(old)
                        ? new([new(GameName(old!), old!, studioOptions.GameAuto)], []) : new([], []));
            }
            catch (Exception ex) when (IsWallpaperError(ex) || ex is System.Text.Json.JsonException)
            {
                gameLibraryReadOnly = true;
                log.Write("gaming_library_unavailable");
            }
        }
        var altPanel=new StackPanel();
        altPanel.Children.Add(alternateGamePath);
        var buttons=new WrapPanel(); buttons.Children.Add(chooseAlternateGame); buttons.Children.Add(clearAlternateGame);
        altPanel.Children.Add(buttons);
        InstallNativeGameInspector(altPanel);
        var section=new Expander { Header="Другой исполняемый файл этой игры",Content=altPanel,Margin=new(0,6,0,2) };
        var editor=(StackPanel)GameAuto.Parent; editor.Children.Insert(editor.Children.IndexOf(GameAuto)+1,section);
        var limits=new StackPanel();
        limits.Children.Add(new TextBlock { Text="Действует при подтверждённом автозапуске. Пока идут несколько игр, сохраняются ограничения каждой. После игры мониторинг вернётся, только если он всё ещё включён.", TextWrapping=TextWrapping.Wrap });
        foreach(var rule in new[]{pauseProfileSampler,ownOnlyProfile,foregroundOnlyProfile,cpuRamProfile})rule.SetResourceReference(StyleProperty,"StudioSettingSwitchRow");
        limits.Children.Add(pauseProfileSampler); limits.Children.Add(ownOnlyProfile);
        limits.Children.Add(foregroundOnlyProfile); limits.Children.Add(cpuRamProfile);
        limits.Children.Add(new TextBlock { Text="Отпускание фокуса подтверждается повторным замером, поэтому переключение окна не меняет режим сразу. Другие игры с авто-режимом могут удерживать режим.", TextWrapping=TextWrapping.Wrap });
        GameRuleContents.Children.Add(limits);
        InstallCpuScheduler(GameRuleContents);
        InstallAdaptivePower(GameRuleContents);
        pauseProfileSampler.Click+=EditProfileRestrictions; ownOnlyProfile.Click+=EditProfileRestrictions; foregroundOnlyProfile.Click+=EditProfileRestrictions; cpuRamProfile.Click+=EditProfileRestrictions;
        chooseAlternateGame.Click+=(_,_)=>SetAlternateGame(false);
        clearAlternateGame.Click+=(_,_)=>SetAlternateGame(true);
        InitializeGameIdentityEditor(editor);
        InitializeGamingHub();
        var historyPanel = (StackPanel)GameHistory.Parent;
        historyPanel.Children.Insert(historyPanel.Children.IndexOf(GameHistory),gameHistoryWriteStatus);
        gameProbeTimer.Tick += (_, _) => ProbeSelectedGame();
        gameHistoryRetryTimer.Tick += (_, _) => FlushCompletedGameHistory();
        Closed += (_, _) =>
        {
            gameWindowClosed = true;
            gameProbeTimer.Stop();
            gameHistoryRetryTimer.Stop();
            gameProbeRevision++;
            var ended=hubSessions.Stop();activeHub=[];SyncFrameCaptureTargets();RefreshHubHardware();
            AppendHubSessions(ended);SyncEndpointBatch(force:true);
            FinishGameHistory();
            FlushCompletedGameHistory();
        };
        SyncGameBoost();
        FlushCompletedGameHistory(); // Replay a previously staged batch even when no games are armed.
    }

    private static string GameName(string path)
    {
        string clean = new(Path.GetFileNameWithoutExtension(path).Where(c => !char.IsControl(c)).Take(120).ToArray());
        return string.IsNullOrWhiteSpace(clean) ? "Игра" : clean;
    }

    private void SyncGameBoost(string? select = null)
    {
        select ??= SelectedGame?.Executable;
        gameControlsSyncing = true;
        try
        {
            if (!ReferenceEquals(GamePicker.ItemsSource, gameLibrary.Games)) GamePicker.ItemsSource = gameLibrary.Games;
            GamePicker.SelectedItem = gameLibrary.Games.FirstOrDefault(x =>
                string.Equals(x.Executable, select, StringComparison.OrdinalIgnoreCase)) ?? gameLibrary.Games.FirstOrDefault();
            var game = SelectedGame;
            GameRuleProfileName.Text=game?.Name??TranslateStudio("Игра не выбрана.");
            bool valid = GameProcessProbe.IsLocalGamePath(game?.Executable);
            GameChoose.IsEnabled = CanEditGames && gameLibrary.Games.Length < GameLibraryData.Limit;
            GameForget.IsEnabled = CanEditGames && game != null;
            LauncherScan.IsEnabled = GameChoose.IsEnabled && !launcherScanBusy;
            LauncherUse.IsEnabled = GameChoose.IsEnabled && LauncherHints.Items.Count > 0 && !launcherScanBusy;
            GameRename.IsEnabled = CanEditGames && game != null;
            GameProfileName.IsEnabled = CanEditGames && game != null;
            GameProfileName.Text = game?.Name ?? "";
            UpdateAlternateGameControls();
            SyncGameIdentityEditor(game);
            SyncCpuScheduler();
            SyncAdaptivePower();
            pauseProfileSampler.IsEnabled=ownOnlyProfile.IsEnabled=foregroundOnlyProfile.IsEnabled=cpuRamProfile.IsEnabled=CanEditGames && valid;
            pauseProfileSampler.IsChecked=game?.PauseDetailedSampler==true;
            ownOnlyProfile.IsChecked=game?.OwnResourcesOnly==true;
            foregroundOnlyProfile.IsChecked=game?.ForegroundOnly==true;
            cpuRamProfile.IsChecked=game?.CpuRamSummary==true;
            alternateGamePath.Text=game?.AlternateExecutable is { } other ? Path.GetFileName(other) :
                "Для вариантов запуска одной игры (например, DX11 и DX12). Не добавляй общий лаунчер.";
            alternateGamePath.ToolTip=game?.AlternateExecutable;
            GameAuto.IsEnabled = CanEditGames && valid && game!=null && GamingHubSessions.IsSupported(game);
            GameAuto.IsChecked = valid && game?.Auto == true;
            GameSelection.Text = valid && game != null ? Path.GetFileName(game.Executable) : TranslateStudio("Игра не выбрана.");
            GameSelection.ToolTip = valid ? game?.Executable : null;
            GameHistory.ItemsSource = gameLibrary.History.Take(8)
                .Select(x => $"{x.StartedUtc.ToLocalTime():dd.MM HH:mm} · {x.Name} · {TimeSpan.FromSeconds(x.Seconds):hh\\:mm\\:ss}").ToArray();
        }
        finally { gameControlsSyncing = false; }

        RefreshGamingHubControls();
        RenderGameCards();
        var armed=ArmedGames;
        var retained=hubSessions.Retain(armed.Where(g=>g.WorkerGrant==Guid.Empty)); // Synchronous revoke on edit, not on the next timer.
        activeHub=activeHub.Where(s=>retained.Contains(s.Id)).ToArray();RetainWindows(retained);ReconcileHardware();SyncEndpointBatch(checkGrant:true);SyncFrameCaptureTargets();RenderHubLive();RefreshHubHardware();
        bool hasArmed=armed.Length>0,hasAuto=armed.Any(g=>g.Auto);
        if(!hasAuto && hasArmed){
            SaveCompletedGameHistory(gameTimeline.Advance([],false,false,DateTimeOffset.UtcNow,Stopwatch.GetTimestamp()).Finished);
            if(gameBoost.Disarm(gaming)==GameBoostAction.Exit)SetGamingMode(false);
        }
        RefreshProfileRestrictions(syncConsumers:hasArmed || !gameBoost.OwnsSession || !gaming);
        if (hasArmed)
        {
            if (!gameProbeTimer.IsEnabled)
            {
                GameDetectionStatus.Text = hasAuto ? "Ожидаем запуск игр с включённым авто-режимом." : "Gaming Hub ожидает игру. Авто-режим выключен.";
                gameProbeTimer.Start();
            }
        }
        else
        {
            gameProbeTimer.Stop();
            ObserveHub([],false,Stopwatch.GetTimestamp());
            SaveCompletedGameHistory(gameTimeline.Advance([],false,false,DateTimeOffset.UtcNow,Stopwatch.GetTimestamp()).Finished);
            if (gameBoost.Disarm(gaming) == GameBoostAction.Exit) SetGamingMode(false);
            GameDetectionStatus.Text = gameLibraryReadOnly
                ? "Не удалось прочитать библиотеку игр. Исходный файл не изменён."
                : TranslateStudio("Автоматический режим выключен.");
        }
    }

    private void ChangeSelectedGame(object sender, SelectionChangedEventArgs e)
    {
        if (!gameControlsSyncing && GameHistory != null) SyncGameBoost();
    }

    private void ChooseGameExecutable(object sender, RoutedEventArgs e) => ChooseGameFile(null);

    private void UseLauncherGame(object sender, RoutedEventArgs e)
    {
        if (LauncherHints.SelectedItem is LauncherGameHint hint) ChooseGameFile(hint);
    }

    private async void ScanLauncherGames(object sender, RoutedEventArgs e)
    {
        if (!CanEditGames || launcherScanBusy || !Enum.IsDefined((GameLauncher)LauncherSource.SelectedIndex)) return;
        var launcher = (GameLauncher)LauncherSource.SelectedIndex;
        var folder = new OpenFolderDialog
        {
            DereferenceLinks = false,
            Title = launcher switch
            {
                GameLauncher.Steam => "Папка steamapps выбранной библиотеки",
                GameLauncher.Epic => "Папка Epic Manifests с файлами .item",
                GameLauncher.Gog => "Установленная папка игры GOG с файлом goggame-*.info",
                GameLauncher.Xbox => "Доступная папка игры Xbox с MicrosoftGame.config",
                GameLauncher.Riot => "Папка VALORANT (live), содержащая ShooterGame",
                _ => "Выбери папку с EXE самой игры (без поиска во вложенных папках)"
            }
        };
        if (folder.ShowDialog(this) != true) return;
        launcherScanBusy = true;
        SyncGameBoost();
        LauncherImportStatus.Text = "Проверяем выбранную локальную папку…";
        try
        {
            var results = await Task.Run(() => LauncherGameHints.Scan(folder.FolderName, launcher));
            LauncherHints.ItemsSource = results;
            LauncherHints.SelectedIndex = results.Length == 0 ? -1 : 0;
            LauncherImportStatus.Text = results.Length == 0
                ? "Подсказок нет. Можно выбрать EXE напрямую, не меняя права доступа к папкам."
                : $"Подсказок: {results.Length}. Выбери игру и подтверди её EXE.";
        }
        catch (Exception ex) when (IsWallpaperError(ex))
        { LauncherImportStatus.Text = "Папка манифестов недоступна."; }
        finally { launcherScanBusy = false; SyncGameBoost(); }
    }

    private void ChooseGameFile(LauncherGameHint? hint)
    {
        if (!CanEditGames || gameLibrary.Games.Length >= GameLibraryData.Limit) return;
        var dialog = new OpenFileDialog
        {
            Title = TranslateStudio("Выбрать исполняемый файл игры"),
            Filter = "Windows executable (*.exe)|*.exe",
            CheckFileExists = true,
            Multiselect = false,
            DereferenceLinks = false
        };
        if (hint?.Folder is { } folder && GameProcessProbe.IsLocalGameDirectory(folder))
            dialog.InitialDirectory = folder;
        if (hint?.Executable is { } executable && SafeChosenGame(executable))
        {
            dialog.InitialDirectory = Path.GetDirectoryName(executable)!;
            dialog.FileName = Path.GetFileName(executable);
        }
        if (dialog.ShowDialog(this) != true) return;
        if (!SafeChosenGame(dialog.FileName))
        {
            GameDetectionStatus.Text = TranslateStudio("Выбери локальный EXE самой игры, не лаунчер, установщик или античит.");
            return;
        }
        var previous = gameLibrary.Games.FirstOrDefault(x => x.Paths().Contains(dialog.FileName,StringComparer.OrdinalIgnoreCase));
        if (previous != null) { SyncGameBoost(previous.Executable); return; }
        string name=hint!=null && (hint.Executable!=null?string.Equals(hint.Executable,dialog.FileName,StringComparison.OrdinalIgnoreCase):
            hint.Folder!=null&&dialog.FileName.StartsWith(hint.Folder.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            ?hint.Name:GameName(dialog.FileName);
        ConfigureGameLibrary(gameLibrary.Put(new(name, dialog.FileName)), dialog.FileName);
    }

    private static bool SafeChosenGame(string path){
        if(!GameProcessProbe.IsLocalGamePath(path)||GamingExecutableCatalog.IsInfrastructure(path)||!GameProcessProbe.IsLocalGameDirectory(Path.GetDirectoryName(path)))return false;
        try{var a=File.GetAttributes(path);return (a&(FileAttributes.Directory|FileAttributes.ReparsePoint))==0;}
        catch(Exception ex) when(IsWallpaperError(ex)){return false;}
    }
    private void UpdateAlternateGameControls()
    {
        var game=SelectedGame;
        chooseAlternateGame.IsEnabled=CanEditGames && game!=null && !gaming;
        clearAlternateGame.IsEnabled=chooseAlternateGame.IsEnabled && game?.AlternateExecutable!=null;
    }

    private void SetAlternateGame(bool clear)
    {
        if (gaming || !CanEditGames || SelectedGame is not {} game) return;
        if(clear) { ConfigureGameLibrary(gameLibrary.Put(game with {AlternateExecutable=null}),game.Executable); return; }
        var dialog=new OpenFileDialog { Title="Выбери второй EXE этой игры, не общий лаунчер",
            Filter="Windows executable (*.exe)|*.exe",CheckFileExists=true,Multiselect=false,DereferenceLinks=false };
        if(dialog.ShowDialog(this)!=true || gaming || SelectedGame!=game) return;
        if (!SafeChosenGame(dialog.FileName) || gameLibrary.ContainsExecutable(dialog.FileName))
        { GameDetectionStatus.Text="Этот EXE уже входит в профиль или недоступен на локальном диске."; return; }
        ConfigureGameLibrary(gameLibrary.Put(game with { AlternateExecutable=dialog.FileName }),game.Executable);
    }

    private void ForgetGameExecutable(object sender, RoutedEventArgs e)
    {
        if (CanEditGames && SelectedGame is { } game) ConfigureGameLibrary(gameLibrary.Remove(game.Executable));
    }

    private void RenameGame(object sender, RoutedEventArgs e)
    {
        if (!CanEditGames || SelectedGame is not { } game) return;
        string name = GameProfileName.Text.Trim();
        if (name.Length == 0 || name.Any(char.IsControl)) return;
        ConfigureGameLibrary(gameLibrary.Put(game with { Name = name }), game.Executable);
    }

    private void ChangeGameAuto(object sender, RoutedEventArgs e)
    {
        if (gameControlsSyncing || !CanEditGames || SelectedGame is not { } game ||
            !GameProcessProbe.IsLocalGamePath(game.Executable)) return;
        ConfigureGameLibrary(gameLibrary.Put(game with { Auto = GameAuto.IsChecked == true }), game.Executable);
    }

    private void ConfigureGameLibrary(GameLibraryData next, string? select = null)
    {
        InvalidateGameProbe();
        bool saved = SaveGameLibrary(next);
        if (saved && gameHistoryOutbox.NeedsFlush) FlushCompletedGameHistory();
        SyncGameBoost(select);
        if (saved) SyncLease(); // An executable added to a game profile must never keep a background lease.
        if (!saved) GameDetectionStatus.Text = "Не удалось сохранить игровые профили.";
        if (ArmedGames.Length != 0) ProbeSelectedGame();
    }

    private bool SaveGameLibrary(GameLibraryData next)
    {
        if (!CanEditGames) return false;
        try { GameLibrary.Save(next); gameLibrary = next; return true; }
        catch (Exception ex) when (IsWallpaperError(ex))
        { log.Write("gaming_library_save_failed"); return false; }
    }

    private void FinishGameHistory() => SaveCompletedGameHistory(gameTimeline.Finish(Stopwatch.GetTimestamp()));

    private void SaveCompletedGameHistory(GameSessionEntry[] records)
    {
        if (records.Length == 0) return;
        gameHistoryOutbox.Enqueue(records);
        if (!gameWindowClosed) FlushCompletedGameHistory();
    }

    private void FlushCompletedGameHistory()
    {
        if (!CanEditGames || !gameHistoryOutbox.NeedsFlush) return;
        bool saved = false, journalInvalid = false;
        try { saved = gameHistoryOutbox.TryFlush(GameLibrary,gameLibrary,SaveGameLibrary); }
        catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException)
        { journalInvalid = true; log.Write("gaming_history_journal_preserved"); }
        catch (Exception ex) when (IsWallpaperError(ex))
        { log.Write("gaming_history_journal_unavailable"); }
        if (gameWindowClosed || Dispatcher.HasShutdownStarted) return;
        if (!saved)
        {
            gameHistoryWriteStatus.Text = journalInvalid
                ? "Журнал игровой истории повреждён или создан более новой версией. Оставили его без изменений."
                : "Не удалось записать историю. Повторим, пока NEXORA открыта.";
            gameHistoryWriteStatus.Visibility = Visibility.Visible;
            if (journalInvalid) gameHistoryRetryTimer.Stop();
            else gameHistoryRetryTimer.Start();
            return;
        }
        gameHistoryRetryTimer.Stop();
        gameHistoryWriteStatus.Visibility = Visibility.Collapsed;
        if (GamingPage.IsVisible)
            GameHistory.ItemsSource = gameLibrary.History.Take(8)
                .Select(x => $"{x.StartedUtc.ToLocalTime():dd.MM HH:mm} · {x.Name} · {TimeSpan.FromSeconds(x.Seconds):hh\\:mm\\:ss}").ToArray();
    }

    private void InvalidateGameProbe()
    {
        ++gameProbeRevision;
        lastGameProbe = null;
        gameBoost.ResetEvidence();
    }

    private async void ProbeSelectedGame()
    {
        if (gameProbeBusy) return;
        var watched = ArmedGames;
        if (watched.Length == 0) return;
        gameProbeBusy = true;
        int revision = gameProbeRevision;
        long started = Stopwatch.GetTimestamp();
        try
        {
            bool observeFocus=watched.Any(game=>game.ForegroundOnly);
            var (observation,focusSample)=await Task.Run(()=>GameProcessProbe.ReadBatch(watched,started,hub:true,inHub:p=>p.WorkerGrant==Guid.Empty));
            if (revision != gameProbeRevision || ArmedGames.Length == 0 || Dispatcher.HasShutdownStarted) return;
            bool consecutive = lastGameProbe is long prior && Stopwatch.GetElapsedTime(prior, started) <= TimeSpan.FromSeconds(9);
            lastGameProbe = started;
            GameProcessProbe.ValidateFreshness(observation,focusSample,started,hub:true,inHub:p=>p.WorkerGrant==Guid.Empty);
            var previousHub=activeHub;bool modeBefore=gaming;var endedHub=ObserveHub(observation,consecutive,started);
            observation=observation.Where(o=>o.Profile.Auto).ToArray();
            if(observation.Length==0){CompleteIslandLifecycle(previousHub,endedHub,GameBoostAction.Nothing,modeBefore);GameDetectionStatus.Text="Авто-режим выключен. Наблюдение Gaming Hub не включает Boost.";return;}
            var actualState=GameLibraryData.MergePresence(observation.Select(o=>o.Presence));
            var state=GameLibraryData.MergePresence(observation.Select(o=>o.Eligible));
            var generations=observation.Where(o=>o.Eligible==GamePresence.Running).Select(o=>o.Generation).ToArray();
            var action=gameBoost.ObserveMany(state,gaming,generations,consecutive,actualState);
            bool activeAfter=action==GameBoostAction.Enter ||
                (gaming && action is not (GameBoostAction.Exit or GameBoostAction.ExitUnconfirmed));
            var timeline = gameTimeline.Advance(observation,activeAfter && gameBoost.OwnsSession,consecutive,
                DateTimeOffset.UtcNow,Stopwatch.GetTimestamp());
            RefreshProfileRestrictions(syncConsumers:activeAfter==gaming);
            if (action == GameBoostAction.Enter) SetGamingMode(true);
            else if (action is GameBoostAction.Exit or GameBoostAction.ExitUnconfirmed) SetGamingMode(false);

            var corroborated=action switch{
                GameBoostAction.Enter when activeHub.Length==1&&observation.Count(x=>x.Eligible==GamePresence.Running)==1&&observation.Any(x=>x.Eligible==GamePresence.Running&&x.Generation==activeHub[0].Generation)=>action,
                GameBoostAction.Exit when observation.Length==1&&observation[0].Presence==GamePresence.NotRunning&&CardOwnsEndingCue(observation[0].Profile)=>action,
                _=>GameBoostAction.Nothing};
            CompleteIslandLifecycle(previousHub,endedHub,corroborated,modeBefore);
            SaveCompletedGameHistory(timeline.Finished);
            GameDetectionStatus.Text = action == GameBoostAction.ExitUnconfirmed
                ? "Авто-режим приостановлен: запуск игр больше не подтверждается."
                : timeline.Active.Length > 0
                    ? $"Подтверждённые игры ({timeline.Active.Length}): {string.Join(", ",timeline.Active.Take(4))}{(timeline.Active.Length > 4 ? "…" : "")}."
                    : state switch
                    {
                        GamePresence.Running => "Проверяем запуски игр повторным замером.",
                        GamePresence.NotRunning => actualState==GamePresence.Running && observeFocus
                            ? "Авто-режим ждёт активного окна игры."
                            : "Ожидаем запуск игр с включённым авто-режимом.",
                        _ => "Windows не подтвердила состояние одной или нескольких игр."
                    };
        }
        finally { gameProbeBusy = false; }
    }
}
