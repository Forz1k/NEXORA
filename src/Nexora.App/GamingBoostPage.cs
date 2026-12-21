using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using Nexora.Core;

namespace Nexora.App;

internal static class GameProcessProbe
{
    // Match only the user-selected executable path in our interactive Windows session.
    internal static GamePresence Observe(string executable)
    {
        Process[] candidates;
        try { candidates = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable)); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException)
        { return GamePresence.Unknown; }
        using var current = Process.GetCurrentProcess();
        bool uncertain = false;
        try
        {
            foreach (var candidate in candidates)
            {
                try
                {
                    if (candidate.HasExited || candidate.SessionId != current.SessionId) continue;
                    string? path = candidate.MainModule?.FileName;
                    if (path == null) { uncertain = true; continue; }
                    if (string.Equals(executable, path, StringComparison.OrdinalIgnoreCase)) return GamePresence.Running;
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
                {
                    // A process can exit or be protected. Do not treat unknown identity as a confirmed exit.
                    uncertain = true;
                }
            }
            return uncertain ? GamePresence.Unknown : GamePresence.NotRunning;
        }
        finally { foreach (var candidate in candidates) candidate.Dispose(); }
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
    private (string Name, DateTimeOffset StartedUtc, long Timestamp)? autoGameSession;
    private GameLibraryStore GameLibrary => new(store.DirectoryPath);
    private GameProfile? SelectedGame => GamePicker.SelectedItem as GameProfile;
    private bool CanEditGames => desktopAllowed && !gameLibraryReadOnly;
    private GameProfile[] ArmedGames => CanEditGames
        ? gameLibrary.Games.Where(game => game.Auto && GameProcessProbe.IsLocalGamePath(game.Executable)).ToArray()
        : [];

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
        gameProbeTimer.Tick += (_, _) => ProbeSelectedGame();
        Closed += (_, _) => { gameProbeTimer.Stop(); gameProbeRevision++; FinishGameHistory(); };
        SyncGameBoost();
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
            GameAuto.IsEnabled = CanEditGames && valid;
            GameAuto.IsChecked = valid && game?.Auto == true;
            GameSelection.Text = valid && game != null ? Path.GetFileName(game.Executable) : TranslateStudio("Игра не выбрана.");
            GameSelection.ToolTip = valid ? game?.Executable : null;
            GameHistory.ItemsSource = gameLibrary.History.Take(8)
                .Select(x => $"{x.StartedUtc.ToLocalTime():dd.MM HH:mm} · {x.Name} · {TimeSpan.FromSeconds(x.Seconds):hh\\:mm\\:ss}").ToArray();
        }
        finally { gameControlsSyncing = false; }

        if (ArmedGames.Length > 0)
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
        var previous = gameLibrary.Games.FirstOrDefault(x => string.Equals(x.Executable, dialog.FileName, StringComparison.OrdinalIgnoreCase));
        if (previous != null) { SyncGameBoost(previous.Executable); return; }
        ConfigureGameLibrary(gameLibrary.Put(new(hint?.Name ?? GameName(dialog.FileName), dialog.FileName)), dialog.FileName);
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
        ++gameProbeRevision;
        bool saved = SaveGameLibrary(next);
        SyncGameBoost(select);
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

    private void FinishGameHistory()
    {
        if (autoGameSession is not { } record) return;
        autoGameSession = null;
        int seconds = (int)Math.Clamp(Stopwatch.GetElapsedTime(record.Timestamp).TotalSeconds, 0, 31_536_000);
        if (SaveGameLibrary(gameLibrary.Record(new(record.Name, record.StartedUtc, seconds))) &&
            !Dispatcher.HasShutdownStarted && GamingPage.IsVisible)
            GameHistory.ItemsSource = gameLibrary.History.Take(8)
                .Select(x => $"{x.StartedUtc.ToLocalTime():dd.MM HH:mm} · {x.Name} · {TimeSpan.FromSeconds(x.Seconds):hh\\:mm\\:ss}").ToArray();
    }

    private async void ProbeSelectedGame()
    {
        if (gameProbeBusy) return;
        var watched = ArmedGames;
        if (watched.Length == 0) return;
        gameProbeBusy = true;
        int revision = gameProbeRevision;
        try
        {
            var observation = await Task.Run(() =>
            {
                var states = new GamePresence[watched.Length];
                for (int i = 0; i < watched.Length; i++)
                {
                    states[i] = GameProcessProbe.Observe(watched[i].Executable);
                    if (states[i] == GamePresence.Running) return (State: GamePresence.Running, Game: (GameProfile?)watched[i]);
                }
                return (State: GameLibraryData.MergePresence(states), Game: (GameProfile?)null);
            });
            if (revision != gameProbeRevision || ArmedGames.Length == 0 || Dispatcher.HasShutdownStarted) return;
            var action = gameBoost.Observe(observation.State, gaming);
            if (action == GameBoostAction.Enter && observation.Game is { } game)
            {
                SetGamingMode(true);
                if (gaming) autoGameSession = (game.Name, DateTimeOffset.UtcNow, Stopwatch.GetTimestamp());
            }
            else if (action == GameBoostAction.Exit) SetGamingMode(false);
            GameDetectionStatus.Text = observation.State switch
            {
                GamePresence.Running => $"Запущена игра: {observation.Game?.Name}.",
                GamePresence.NotRunning => "Ожидаем запуск игр с включённым авто-режимом.",
                _ => "Windows не подтвердила состояние одной или нескольких игр."
            };
        }
        finally { gameProbeBusy = false; }
    }
}
