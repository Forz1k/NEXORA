using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Nexora.Core;

namespace Nexora.App;

internal sealed partial class DockWindow : Window
{
    private readonly TextBox search = new() { MaxLength = 100, Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(6) };
    private readonly WrapPanel results = new();
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 7, 0, 0) };
    private readonly Func<string, bool> available;
    private readonly Func<string, bool> launch;

    internal DockWindow(Func<string, bool>? available = null, Func<string, bool>? launch = null,
        DockOrderStore? orderStore = null)
    {
        this.available = available ?? (id => Resolve(id) is not null);
        this.launch = launch ?? StartLocalApplication;
        Title = "Панель запуска NEXORA";
        Width = 480;
        Height = 228;
        WindowStyle = WindowStyle.ToolWindow;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ResizeMode = ResizeMode.NoResize;
        ShowActivated = false;
        ShowInTaskbar = false;
        Topmost = false;
        SetResourceReference(BackgroundProperty, "Panel");

        var shell = new StackPanel { Margin = new Thickness(16, 10, 16, 10) };
        var label = new Label { Content = "Поиск приложений", Target = search, Padding = new Thickness(0, 0, 0, 4) };
        label.SetResourceReference(ForegroundProperty, "Ink");
        shell.Children.Add(label);
        shell.Children.Add(search);
        shell.Children.Add(results);
        status.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        System.Windows.Automation.AutomationProperties.SetLiveSetting(status, System.Windows.Automation.AutomationLiveSetting.Polite);
        shell.Children.Add(status);
        if (orderStore is not null) shell.Children.Add(CreateOrderEditor(orderStore));
        Content = new ScrollViewer { Content = shell, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        search.TextChanged += (_, _) => RenderResults();
        search.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            var matches = results.Children.OfType<Button>().Where(b => b.IsEnabled).Take(2).ToArray();
            if (matches.Length != 1) return;
            e.Handled = true;
            Launch((string)matches[0].Tag);
        };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        RenderResults();
    }

    private void RenderResults()
    {
        results.Children.Clear();
        foreach (var item in DockCatalog.Search(search.Text, order))
        {
            var button = new Button { Content = item.Title, Tag = item.Id, IsEnabled = available(item.Id), Margin = new(0, 0, 6, 6) };
            if (!button.IsEnabled) button.ToolTip = "Нет в этой установке Windows";
            button.Click += (_, _) => Launch(item.Id);
            results.Children.Add(button);
        }
        status.Text = results.Children.Count == 0 ? "Совпадений нет." : "Панель не заменяет панель задач Windows.";
    }

    private void Launch(string id)
    {
        if (DockCatalog.Find(id) is null || !available(id)) return;
        status.Text = launch(id) ? "Открытие приложения…" : "Не удалось открыть приложение.";
    }

    internal static string? Resolve(string id)
    {
        if (DockCatalog.Find(id) is not { } entry) return null;
        string folder = entry.InSystemDirectory ? Environment.SystemDirectory :
            Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!Path.IsPathFullyQualified(folder) || folder.StartsWith(@"\\", StringComparison.Ordinal)) return null;
        string path = Path.Combine(folder, entry.FileName);
        return File.Exists(path) ? path : null;
    }

    private static bool StartLocalApplication(string id)
    {
        using var process = StartBuiltInProcess(id);
        return process is not null;
    }

    internal static Process? StartBuiltInProcess(string id)
    {
        if (Resolve(id) is not { } path) return null;
        try
        {
            return Process.Start(new ProcessStartInfo(path)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(path)!
            });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        { return null; }
    }

    internal static int RequestBuiltInForHostedQa(string id)
    {
        if (!DockProcessQa.IsHostedWindowsRunner || id is not ("files" or "paint" or "calculator") ||
            DockCatalog.Find(id) is not { } entry) return 2;
        if (Resolve(id) is null) return 4;
        bool started = false;
        var panel = new DockWindow(launch: selected => started = StartLocalApplication(selected));
        try
        {
            panel.search.Text = entry.Title;
            var button = panel.results.Children.OfType<Button>().SingleOrDefault(item => Equals(item.Tag, id));
            if (button is not { IsEnabled: true }) return 3;
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            return started ? 0 : 3;
        }
        finally { panel.Close(); }
    }

    internal void ExerciseSearch(string allowedId)
    {
        search.Text = "notepad.exe /bogus";
        if (results.Children.Count != 0) throw new InvalidOperationException("Command text became a launch target.");
        search.Text = "notepad";
        var button = results.Children.OfType<Button>().Single();
        if (!Equals(button.Tag, allowedId) || !button.IsEnabled)
            throw new InvalidOperationException("Dock search or availability is wrong.");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
}
