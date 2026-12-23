using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Nexora.Core;

namespace Nexora.App;

internal sealed partial class DockWindow : Window
{
    internal const int PreferredWidth = 480, PreferredHeight = 228;
    internal const int MinimumViewportWidth = 280, MinimumViewportHeight = 140;
    private readonly TextBox search = new() { MaxLength = 100, Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(6) };
    private readonly WrapPanel results = new();
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 7, 0, 0) };
    private readonly Func<string, bool> available;
    private readonly Func<string, bool> launch;
    private readonly Func<bool>? allowsStudioMotion;
    private Border? dockSurface;

    internal DockWindow(Func<string, bool>? available = null, Func<string, bool>? launch = null,
        DockOrderStore? orderStore = null, Func<bool>? allowsStudioMotion = null)
    {
        this.allowsStudioMotion = allowsStudioMotion;
        this.available = available ?? IsBuiltInAvailable;
        this.launch = launch ?? StartLocalApplication;
        Title = "Панель запуска NEXORA";
        Width = PreferredWidth;
        Height = PreferredHeight;
        WindowStyle = WindowStyle.ToolWindow;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ResizeMode = ResizeMode.NoResize;
        ShowActivated = false;
        ShowInTaskbar = false;
        Topmost = false;
        SetResourceReference(BackgroundProperty, "Ground");
        SetResourceReference(ForegroundProperty, "Ink");

        var shell = new StackPanel { Margin = new Thickness(12, 9, 12, 9) };
        var crest = new TextBlock
        {
            Text = "NEXORA · ПАНЕЛЬ ЗАПУСКА", FontWeight = FontWeights.SemiBold,
            FontSize = 10, Margin = new Thickness(1, 0, 0, 3)
        };
        crest.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        shell.Children.Add(crest);
        search.SetResourceReference(Control.ForegroundProperty, "Ink");
        search.SetResourceReference(Control.BackgroundProperty, "Ground");
        search.SetResourceReference(Control.BorderBrushProperty, "Divider");
        var label = new Label { Content = "Поиск приложений", Target = search, Padding = new Thickness(0, 0, 0, 4) };
        label.SetResourceReference(ForegroundProperty, "Ink");
        shell.Children.Add(label);
        shell.Children.Add(search);
        shell.Children.Add(results);
        status.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        System.Windows.Automation.AutomationProperties.SetLiveSetting(status, System.Windows.Automation.AutomationLiveSetting.Polite);
        shell.Children.Add(status);
        if (orderStore is not null) shell.Children.Add(CreateOrderEditor(orderStore));
        var content = new ScrollViewer
        {
            Content = shell, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        dockSurface = new Border
        {
            Child = content, CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1),
            Margin = new Thickness(7)
        };
        dockSurface.SetResourceReference(Border.BackgroundProperty, "Panel");
        dockSurface.SetResourceReference(Border.BorderBrushProperty, "Divider");
        Content = dockSurface;
        ContentRendered += WelcomeDock;
        IsVisibleChanged += (_, _) => { if (!IsVisible) ClearDockEntrance(); };

        results.PreviewKeyDown += NavigateResults;
        search.TextChanged += (_, _) => RenderResults();
        search.PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.None) return;
            if (e.Key is Key.Down or Key.Up)
            {
                e.Handled = FocusResult(e.Key == Key.Up);
                return;
            }
            if (e.Key == Key.Enter) e.Handled = SubmitSearch(e.IsRepeat);
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
                e.Handled = FocusSearch();
            else if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
            {
                e.Handled = true;
                CloseFromKeyboard();
            }
        };
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
        System.Windows.Automation.AutomationProperties.SetHelpText(search, "Стрелка вниз — к результатам. Влево и вправо — выбор приложения. Ctrl+F — вернуться к поиску.");
        RenderResults();
    }

    private void WelcomeDock(object? sender, EventArgs e)
    {
        ContentRendered -= WelcomeDock;
        if (dockSurface is not { } surface || !CanPlayDockMotion()) return;
        var offset = new TranslateTransform();
        surface.RenderTransform = offset;
        offset.BeginAnimation(TranslateTransform.YProperty, EaseDock(6, 0, 180));
        surface.BeginAnimation(OpacityProperty, EaseDock(0.82, 1, 165));
    }

    private bool CanPlayDockMotion() =>
        IsVisible && allowsStudioMotion?.Invoke() == true && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;

    private void ClearDockEntrance()
    {
        if (dockSurface is not { } surface) return;
        surface.BeginAnimation(OpacityProperty, null);
        surface.RenderTransform = Transform.Identity;
    }

    private static DoubleAnimation EaseDock(double from, double to, int milliseconds) =>
        new(from, to, new Duration(TimeSpan.FromMilliseconds(milliseconds)))
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };

    private void AddResultMotion(Button button)
    {
        if (allowsStudioMotion is null) return;
        var scale = new ScaleTransform();
        button.RenderTransformOrigin = new Point(0.5, 0.5);
        button.RenderTransform = scale;

        void Move(double target)
        {
            double from = scale.ScaleX;
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            if (!CanPlayDockMotion() || !button.IsEnabled) { scale.ScaleX = scale.ScaleY = 1; return; }
            scale.ScaleX = scale.ScaleY = target;
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, EaseDock(from, target, 125));
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, EaseDock(from, target, 125));
        }

        button.MouseEnter += (_, _) => Move(1.025);
        button.MouseLeave += (_, _) => Move(1);
        button.IsEnabledChanged += (_, _) => Move(1);
    }

    internal event EventHandler? ClosedWithEscape;

    internal bool FocusSearch() => search.Focus();

    private System.Collections.Generic.IEnumerable<Button> EnabledResults() =>
        results.Children.OfType<Button>().Where(button => button.IsEnabled);

    private bool FocusResult(bool last) =>
        (last ? EnabledResults().LastOrDefault() : EnabledResults().FirstOrDefault())?.Focus() == true;

    private bool SubmitSearch(bool repeated)
    {
        if (repeated) return true;
        var matches = EnabledResults().Take(2).ToArray();
        if (matches.Length != 1) return false;
        Launch((string)matches[0].Tag);
        return true;
    }

    private void NavigateResults(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None || e.OriginalSource is not Button current ||
            e.Key is not (Key.Left or Key.Right or Key.Home or Key.End)) return;
        var buttons = EnabledResults().ToArray();
        int index = Array.IndexOf(buttons, current);
        if (index < 0) return;
        int target = e.Key switch
        {
            Key.Home => 0,
            Key.End => buttons.Length - 1,
            Key.Left => Math.Max(0, index - 1),
            _ => Math.Min(buttons.Length - 1, index + 1)
        };
        e.Handled = buttons[target].Focus();
    }

    private void CloseFromKeyboard()
    {
        if (!IsActive) return;
        Close();
        ClosedWithEscape?.Invoke(this, EventArgs.Empty);
    }

    internal void ExerciseKeyboardFocus()
    {
        if (!IsActive || !search.IsKeyboardFocused)
            throw new InvalidOperationException("Explicit focus did not reach Dock search.");
        if (!FocusResult(last: false) || !EnabledResults().First().IsKeyboardFocused ||
            !FocusSearch() || !FocusResult(last: true) || !EnabledResults().Last().IsKeyboardFocused ||
            !FocusSearch() || !search.IsKeyboardFocused)
            throw new InvalidOperationException("Dock could not focus available results and return to search.");
        if (!FocusResult(last: false)) throw new InvalidOperationException("Dock first result unavailable.");
        var buttons = EnabledResults().ToArray();
        void Press(Key key, Button expected)
        {
            var current = buttons.Single(button => button.IsKeyboardFocused);
            var source = PresentationSource.FromVisual(current) ?? throw new InvalidOperationException("Missing Dock input source.");
            var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            current.RaiseEvent(args);
            if (!args.Handled || !expected.IsKeyboardFocused)
                throw new InvalidOperationException("Dock result navigation failed.");
        }
        Press(Key.Right, buttons[Math.Min(1, buttons.Length - 1)]);
        Press(Key.Left, buttons[0]);
        Press(Key.End, buttons[^1]);
        Press(Key.Home, buttons[0]);
        CloseFromKeyboard();
    }

    private void RenderResults()
    {
        results.Children.Clear();
        foreach (var item in DockCatalog.Search(search.Text, order))
        {
            var button = new Button { Content = item.Title, Tag = item.Id, IsEnabled = available(item.Id), Margin = new(0, 0, 6, 6) };
            if (!button.IsEnabled) button.ToolTip = "Нет в этой установке Windows";
            button.PreviewKeyDown += (_, e) =>
            {
                if (e.IsRepeat && e.Key is Key.Enter or Key.Space) e.Handled = true;
            };
            button.Click += (_, _) => Launch(item.Id);
            AddResultMotion(button);
            results.Children.Add(button);
        }
        status.Text = results.Children.Count == 0 ? "Совпадений нет." : "Панель не заменяет панель задач Windows.";
    }

    private void Launch(string id)
    {
        if (DockCatalog.Find(id) is null) return;
        if (!available(id))
        {
            RenderResults();
            status.Text = "Приложение недоступно в этой установке Windows.";
            return;
        }
        status.Text = launch(id) ? "Открытие приложения…" : "Не удалось открыть приложение.";
    }

    private static bool IsBuiltInAvailable(string id) => id == "calculator"
        ? WindowsCalculator.IsRegistered()
        : Resolve(id) is not null;

    internal static string? Resolve(string id)
    {
        if (DockCatalog.Find(id) is not { FileName: { } fileName } entry) return null;
        string folder = entry.InSystemDirectory ? Environment.SystemDirectory :
            Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!Path.IsPathFullyQualified(folder) || folder.StartsWith(@"\\", StringComparison.Ordinal)) return null;
        string path = Path.Combine(folder, fileName);
        return File.Exists(path) ? path : null;
    }

    private static bool StartLocalApplication(string id)
    {
        if (id == "calculator") return WindowsCalculator.TryActivate();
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
        bool started = false;
        var panel = new DockWindow(launch: selected => started = StartLocalApplication(selected));
        try
        {
            panel.search.Text = entry.Title;
            var button = panel.results.Children.OfType<Button>().SingleOrDefault(item => Equals(item.Tag, id));
            if (button is null) return 3;
            if (!button.IsEnabled) return 4;
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            return started ? 0 : 3;
        }
        finally { panel.Close(); }
    }

    internal void ExerciseEnterRepeat()
    {
        search.Text = "notepad";
        if (!SubmitSearch(repeated: false) || !SubmitSearch(repeated: true) || !SubmitSearch(repeated: true))
            throw new InvalidOperationException("Dock Enter handling did not consume the key.");
    }

    internal void ExerciseSearch(string allowedId)
    {
        search.Text = "notepad.exe /bogus";
        if (results.Children.Count != 0) throw new InvalidOperationException("Command text became a launch target.");
        search.Text = ",kjryjn";
        if (results.Children.OfType<Button>().SingleOrDefault()?.Tag as string != allowedId)
            throw new InvalidOperationException("Alternate keyboard layout did not find Notepad.");
        search.Text = "notepad";
        var button = results.Children.OfType<Button>().Single();
        if (!Equals(button.Tag, allowedId) || !button.IsEnabled)
            throw new InvalidOperationException("Dock search or availability is wrong.");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
}

