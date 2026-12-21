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

    internal static (GamePresence State, GameProcessGeneration Generation) Observe(string executable)
    {
        Process[] candidates;
        try { candidates = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable)); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException)
        { return (GamePresence.Unknown, default); }
        bool uncertain = false;
        try
        {
            using var current = Process.GetCurrentProcess();
            using var identity = WindowsIdentity.GetCurrent();
            int session = current.SessionId;
            if (session == 0 || identity.User is not { } currentUser || candidates.Length > 128)
                return (GamePresence.Unknown, default);
            foreach (var candidate in candidates.OrderBy(p => p.Id))
            {
                try
                {
                    using var handle = OpenProcess(QueryAndSynchronize, false, candidate.Id);
                    if (handle.IsInvalid) { uncertain = true; continue; }
                    uint liveness = WaitForSingleObject(handle, 0);
                    if (liveness == 0) continue;
                    if (liveness != StillRunning) { uncertain = true; continue; }
                    if (candidate.SessionId != session) continue;
                    int length = 1024;
                    var image = new StringBuilder(length);
                    if (!QueryFullProcessImageNameW(handle, 0, image, ref length)) { uncertain = true; continue; }
                    if (!string.Equals(executable, image.ToString(), StringComparison.OrdinalIgnoreCase)) continue;
                    if (!GetProcessTimes(handle, out long born, out _, out _, out _) || born <= 0 ||
                        !OpenProcessToken(handle, TokenQuery, out var token))
                    { uncertain = true; continue; }
                    using (token)
                    using (var owner = new WindowsIdentity(token.DangerousGetHandle()))
                    {
                        if (owner.User is not { } targetUser) { uncertain = true; continue; }
                        if (!targetUser.Equals(currentUser)) continue;
                    }
                    // SessionId is queried through Process, so recheck the original kernel object before accepting.
                    liveness = WaitForSingleObject(handle, 0);
                    if (liveness == 0) continue;
                    if (liveness != StillRunning) { uncertain = true; continue; }
                    return (GamePresence.Running, new(candidate.Id, born));
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException or UnauthorizedAccessException or System.Security.SecurityException)
                { uncertain = true; }
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException or System.Security.SecurityException)
        { return (GamePresence.Unknown, default); }
        finally { foreach (var candidate in candidates) candidate.Dispose(); }
        return (uncertain ? GamePresence.Unknown : GamePresence.NotRunning, default);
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
        ? gameLibrary.Games.Where(game => game.Auto).ToArray()
        : [];

    private GameSessionRestrictions profileRestrictions;
    private readonly CheckBox pauseProfileSampler = new() {
        Content="Приостановить подробные замеры процессов",Margin=new(0,4,0,4) };
    private readonly CheckBox ownOnlyProfile = new() {
        Content="Только ресурсы NEXORA: не снижать приоритет фоновых приложений",Margin=new(0,4,0,4) };
    private void EditProfileRestrictions(object sender,RoutedEventArgs args)
    {
        if (gameControlsSyncing || !CanEditGames || SelectedGame is not {} game) return;
        ConfigureGameLibrary(gameLibrary.Put(game with {
            PauseDetailedSampler=pauseProfileSampler.IsChecked==true,
            OwnResourcesOnly=ownOnlyProfile.IsChecked==true
        }),game.Executable);
    }

    private void RefreshProfileRestrictions(bool syncConsumers=true)
    {
        var next=gameBoost.OwnsSession ? gameTimeline.Restrictions(gameLibrary) : default;
        if (profileRestrictions==next) return;
        var previous=profileRestrictions;
        profileRestrictions=next;
        if (!syncConsumers) return; // SetGamingMode will reconcile both on transition.
        if (previous.PauseDetailedSampler!=next.PauseDetailedSampler && monitor.IsChecked==true) SyncSampling();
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
        limits.Children.Add(pauseProfileSampler); limits.Children.Add(ownOnlyProfile);
        editor.Children.Insert(editor.Children.IndexOf(section)+1,new Expander { Header="Ограничения авто-режима",Content=limits,Margin=new(0,4,0,2) });
        pauseProfileSampler.Click+=EditProfileRestrictions; ownOnlyProfile.Click+=EditProfileRestrictions;
        chooseAlternateGame.Click+=(_,_)=>SetAlternateGame(false);
        clearAlternateGame.Click+=(_,_)=>SetAlternateGame(true);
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
            bool valid = GameProcessProbe.IsLocalGamePath(game?.Executable);
            GameChoose.IsEnabled = CanEditGames && gameLibrary.Games.Length < GameLibraryData.Limit;
            GameForget.IsEnabled = CanEditGames && game != null;
            LauncherScan.IsEnabled = GameChoose.IsEnabled && !launcherScanBusy;
            LauncherUse.IsEnabled = GameChoose.IsEnabled && LauncherHints.Items.Count > 0 && !launcherScanBusy;
            GameRename.IsEnabled = CanEditGames && game != null;
            GameProfileName.IsEnabled = CanEditGames && game != null;
            GameProfileName.Text = game?.Name ?? "";
            UpdateAlternateGameControls();
            pauseProfileSampler.IsEnabled=ownOnlyProfile.IsEnabled=CanEditGames && valid;
            pauseProfileSampler.IsChecked=game?.PauseDetailedSampler==true;
            ownOnlyProfile.IsChecked=game?.OwnResourcesOnly==true;
            alternateGamePath.Text=game?.AlternateExecutable is { } other ? Path.GetFileName(other) :
                "Для вариантов запуска одной игры (например, DX11 и DX12). Не добавляй общий лаунчер.";
            alternateGamePath.ToolTip=game?.AlternateExecutable;
            GameAuto.IsEnabled = CanEditGames && valid;
            GameAuto.IsChecked = valid && game?.Auto == true;
            GameSelection.Text = valid && game != null ? Path.GetFileName(game.Executable) : TranslateStudio("Игра не выбрана.");
            GameSelection.ToolTip = valid ? game?.Executable : null;
            GameHistory.ItemsSource = gameLibrary.History.Take(8)
                .Select(x => $"{x.StartedUtc.ToLocalTime():dd.MM HH:mm} · {x.Name} · {TimeSpan.FromSeconds(x.Seconds):hh\\:mm\\:ss}").ToArray();
        }
        finally { gameControlsSyncing = false; }

        bool hasArmed=ArmedGames.Length>0;
        RefreshProfileRestrictions(syncConsumers:hasArmed || !gameBoost.OwnsSession || !gaming);
        if (hasArmed)
        {
            if (!gameProbeTimer.IsEnabled)
            {
                GameDetectionStatus.Text = "Ожидаем запуск игр с включённым авто-режимом.";
                gameProbeTimer.Start();
            }
        }
        else
        {
            gameProbeTimer.Stop();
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
        if (!CanEditGames || launcherScanBusy || LauncherSource.SelectedIndex is < 0 or > 2) return;
        var launcher = (GameLauncher)LauncherSource.SelectedIndex;
        var folder = new OpenFolderDialog
        {
            DereferenceLinks = false,
            Title = launcher switch
            {
                GameLauncher.Steam => "Папка steamapps выбранной библиотеки",
                GameLauncher.Epic => "Папка Epic Manifests с файлами .item",
                _ => "Установленная папка игры GOG с файлом goggame-*.info"
            }
        };
        if (folder.ShowDialog(this) != true) return;
        launcherScanBusy = true;
        SyncGameBoost();
        LauncherImportStatus.Text = "Читаем локальные манифесты…";
        try
        {
            var results = await Task.Run(() => LauncherGameHints.Scan(folder.FolderName, launcher));
            LauncherHints.ItemsSource = results;
            LauncherHints.SelectedIndex = results.Length == 0 ? -1 : 0;
            LauncherImportStatus.Text = results.Length == 0
                ? "Подходящих манифестов нет. Можно выбрать EXE напрямую."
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
        if (hint?.Folder is { } folder && GameProcessProbe.IsLocalGamePath(Path.Combine(folder, "NexoraHint.exe")) && Directory.Exists(folder))
            dialog.InitialDirectory = folder;
        if (hint?.Executable is { } executable && GameProcessProbe.IsLocalGamePath(executable) && File.Exists(executable))
        {
            dialog.InitialDirectory = Path.GetDirectoryName(executable)!;
            dialog.FileName = Path.GetFileName(executable);
        }
        if (dialog.ShowDialog(this) != true) return;
        if (!GameProcessProbe.IsLocalGamePath(dialog.FileName) || !File.Exists(dialog.FileName))
        {
            GameDetectionStatus.Text = TranslateStudio("Выбери существующий EXE на локальном диске.");
            return;
        }
        var previous = gameLibrary.Games.FirstOrDefault(x => x.Paths().Contains(dialog.FileName,StringComparer.OrdinalIgnoreCase));
        if (previous != null) { SyncGameBoost(previous.Executable); return; }
        ConfigureGameLibrary(gameLibrary.Put(new(hint?.Name ?? GameName(dialog.FileName), dialog.FileName)), dialog.FileName);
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
        if (!GameProcessProbe.IsLocalGamePath(dialog.FileName) || !File.Exists(dialog.FileName) || gameLibrary.ContainsExecutable(dialog.FileName))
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
            var observation = await Task.Run(() =>
            {
                var observations = new GameProfileObservation[watched.Length];
                for (int i = 0; i < watched.Length; i++)
                {
                    if (Stopwatch.GetElapsedTime(started) >= TimeSpan.FromSeconds(4))
                    { observations[i]=new(watched[i],GamePresence.Unknown,default); continue; }
                    var state=GamePresence.NotRunning;
                    GameProcessGeneration generation=default;
                    foreach (var path in watched[i].Paths())
                    {
                        if (!GameProcessProbe.IsLocalGamePath(path)) { state=GamePresence.Unknown; continue; }
                        var probe=GameProcessProbe.Observe(path);
                        if (probe.State==GamePresence.Running) { state=GamePresence.Running; generation=probe.Generation; break; }
                        if (probe.State==GamePresence.Unknown) state=GamePresence.Unknown;
                    }
                    observations[i]=new(watched[i],state,generation);
                }
                return observations;
            });
            if (revision != gameProbeRevision || ArmedGames.Length == 0 || Dispatcher.HasShutdownStarted) return;
            bool fresh = Stopwatch.GetElapsedTime(started) <= TimeSpan.FromSeconds(4);
            bool consecutive = lastGameProbe is long prior && Stopwatch.GetElapsedTime(prior, started) <= TimeSpan.FromSeconds(9);
            lastGameProbe = started;
            if (!fresh) observation = observation.Select(o=>o with { Presence=GamePresence.Unknown,Generation=default }).ToArray();
            var state = GameLibraryData.MergePresence(observation.Select(o=>o.Presence));
            var generations = observation.Where(o=>o.Presence==GamePresence.Running).Select(o=>o.Generation).ToArray();
            var action = gameBoost.ObserveMany(state,gaming,generations,consecutive);
            bool activeAfter=action==GameBoostAction.Enter ||
                (gaming && action is not (GameBoostAction.Exit or GameBoostAction.ExitUnconfirmed));
            var timeline = gameTimeline.Advance(observation,activeAfter && gameBoost.OwnsSession,consecutive,
                DateTimeOffset.UtcNow,Stopwatch.GetTimestamp());
            RefreshProfileRestrictions(syncConsumers:activeAfter==gaming);
            if (action == GameBoostAction.Enter) SetGamingMode(true);
            else if (action is GameBoostAction.Exit or GameBoostAction.ExitUnconfirmed) SetGamingMode(false);

            SaveCompletedGameHistory(timeline.Finished);
            GameDetectionStatus.Text = action == GameBoostAction.ExitUnconfirmed
                ? "Авто-режим приостановлен: запуск игр больше не подтверждается."
                : timeline.Active.Length > 0
                    ? $"Подтверждённые игры ({timeline.Active.Length}): {string.Join(", ",timeline.Active.Take(4))}{(timeline.Active.Length > 4 ? "…" : "")}."
                    : state switch
                    {
                        GamePresence.Running => "Проверяем запуски игр повторным замером.",
                        GamePresence.NotRunning => "Ожидаем запуск игр с включённым авто-режимом.",
                        _ => "Windows не подтвердила состояние одной или нескольких игр."
                    };
        }
        finally { gameProbeBusy = false; }
    }
}
