using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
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
    private readonly DispatcherTimer gameProbeTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(3) };
    private bool gameProbeBusy, gameControlsSyncing;
    private int gameProbeRevision;

    private bool ValidateGameAutomation() =>
        desktopAllowed && studioOptions.GameAuto && GameProcessProbe.IsLocalGamePath(studioOptions.GameExecutable);

    private void InitializeGamingBoost()
    {
        gameProbeTimer.Tick += (_, _) => ProbeSelectedGame();
        Closed += (_, _) => { gameProbeTimer.Stop(); gameProbeRevision++; };
        SyncGameBoost();
    }

    private void SyncGameBoost()
    {
        var path = studioOptions.GameExecutable;
        bool validPath = GameProcessProbe.IsLocalGamePath(path);
        gameControlsSyncing = true;
        try
        {
            GameChoose.IsEnabled = desktopAllowed;
            GameForget.IsEnabled = desktopAllowed && validPath;
            GameAuto.IsEnabled = desktopAllowed && validPath;
            GameAuto.IsChecked = ValidateGameAutomation();
            GameSelection.Text = validPath ? Path.GetFileName(path) : TranslateStudio("Игра не выбрана.");
            GameSelection.ToolTip = validPath ? path : null;
        }
        finally { gameControlsSyncing = false; }

        if (ValidateGameAutomation())
        {
            if (!gameProbeTimer.IsEnabled)
            {
                GameDetectionStatus.Text = TranslateStudio("Ожидаем запуск выбранной игры.");
                gameProbeTimer.Start();
            }
        }
        else
        {
            gameProbeTimer.Stop();
            if (gameBoost.Disarm(gaming) == GameBoostAction.Exit) SetGamingMode(false);
            GameDetectionStatus.Text = TranslateStudio("Автоматический режим выключен.");
        }
    }

    private void ChooseGameExecutable(object sender, RoutedEventArgs e)
    {
        if (!desktopAllowed) return;
        var dialog = new OpenFileDialog
        {
            Title = TranslateStudio("Выбрать исполняемый файл игры"),
            Filter = "Windows executable (*.exe)|*.exe",
            CheckFileExists = true,
            Multiselect = false,
            DereferenceLinks = false
        };
        if (dialog.ShowDialog(this) != true) return;
        if (!GameProcessProbe.IsLocalGamePath(dialog.FileName) || !File.Exists(dialog.FileName))
        {
            GameDetectionStatus.Text = TranslateStudio("Выбери существующий EXE на локальном диске.");
            return;
        }
        ConfigureGame(studioOptions with { GameExecutable = dialog.FileName, GameAuto = false });
    }

    private void ForgetGameExecutable(object sender, RoutedEventArgs e)
    {
        if (desktopAllowed) ConfigureGame(studioOptions with { GameExecutable = null, GameAuto = false });
    }

    private void ChangeGameAuto(object sender, RoutedEventArgs e)
    {
        if (gameControlsSyncing || !desktopAllowed || !GameProcessProbe.IsLocalGamePath(studioOptions.GameExecutable)) return;
        ConfigureGame(studioOptions with { GameAuto = GameAuto.IsChecked == true });
    }

    private void ConfigureGame(StudioOptions value)
    {
        ++gameProbeRevision;
        if (gameBoost.Disarm(gaming) == GameBoostAction.Exit) SetGamingMode(false);
        UpdateStudioOptions(value);
        SyncGameBoost();
        if (ValidateGameAutomation()) ProbeSelectedGame();
    }

    private async void ProbeSelectedGame()
    {
        if (gameProbeBusy || !ValidateGameAutomation()) return;
        gameProbeBusy = true;
        var executable = studioOptions.GameExecutable!;
        int revision = gameProbeRevision;
        try
        {
            var presence = await Task.Run(() => GameProcessProbe.Observe(executable));
            if (revision != gameProbeRevision || !ValidateGameAutomation() || Dispatcher.HasShutdownStarted) return;
            var action = gameBoost.Observe(presence, gaming);
            if (action == GameBoostAction.Enter) SetGamingMode(true);
            else if (action == GameBoostAction.Exit) SetGamingMode(false);
            GameDetectionStatus.Text = TranslateStudio(presence switch
            {
                GamePresence.Running => "Выбранная игра запущена.",
                GamePresence.NotRunning => "Ожидаем запуск выбранной игры.",
                _ => "Windows не подтвердила состояние игры."
            });
        }
        finally { gameProbeBusy = false; }
    }
}
