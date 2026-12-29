using System;
using System.ComponentModel;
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
        Closed += (_, _) => islandWatch.Stop();
        return Glass(row, new Thickness(0, 0, 0, 14));
    }

    private void ShowIslandRun(string? problem = null)
    {
        if (islandRun is null || islandRunState is null) return;
        bool on = IslandWindow != IntPtr.Zero, here = IslandDigest is not null && File.Exists(IslandFile);
        string action = TranslateStudio(on ? "Закрыть остров" : "Запустить остров");
        if (!Equals(islandRun.Content, action)) islandRun.Content = action;
        islandRun.IsEnabled = on || here && !safeMode;
        string state = TranslateStudio(problem ?? (on ? "Остров на экране: вверху по центру. Правая кнопка мыши открывает его меню."
            : here ? "Остров не запущен." : "В этой сборке нет острова."));
        if (islandRunState.Text != state) islandRunState.Text = state;
    }

    private void ToggleIsland()
    {
        IntPtr window = IslandWindow;
        if (window != IntPtr.Zero) PostIslandLookMessage(window, 0x0010, IntPtr.Zero, IntPtr.Zero); // WM_CLOSE: the ordinary close
        else
        {
            string? problem = StartIsland();
            if (problem is not null) { ShowIslandRun(problem); return; }
        }
        // The window appears or leaves a moment later; the page timer shows the result.
        Dispatcher.BeginInvoke(() => ShowIslandRun(), DispatcherPriority.Background);
    }

    private string? StartIsland()
    {
        if (safeMode || IslandDigest is null) return "В этой сборке нет острова.";
        try
        {
            using var file = new FileStream(IslandFile, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!Convert.ToHexString(SHA256.HashData(file)).Equals(IslandDigest, StringComparison.OrdinalIgnoreCase))
                return "Файл острова изменён. Запуск остановлен.";
            var info = new ProcessStartInfo(IslandFile) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(IslandFile)! };
            info.ArgumentList.Add("--island-session");
            using var process = Process.Start(info);
            return process is null ? "Не удалось запустить остров." : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException) { return "Не удалось запустить остров."; }
    }
}
