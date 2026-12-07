using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Nexora.Core;
using Forms = System.Windows.Forms;

namespace Nexora.App;

internal sealed class FloatingClockWindow : Window
{
    private readonly TextBlock time = new() { FontSize = 34, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock date = new() { TextWrapping = TextWrapping.Wrap };
    private readonly DispatcherTimer timer = new(DispatcherPriority.Background);

    internal FloatingClockWindow()
    {
        Title = "Часы NEXORA";
        Width = 260;
        Height = 146;
        WindowStyle = WindowStyle.ToolWindow;
        ResizeMode = ResizeMode.NoResize;
        ShowActivated = false;
        ShowInTaskbar = false;
        Topmost = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        UseLayoutRounding = true;
        SetResourceReference(BackgroundProperty, "Panel");
        time.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        date.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var content = new StackPanel { Margin = new Thickness(18, 12, 18, 10) };
        content.Children.Add(time);
        content.Children.Add(date);
        Content = content;

        timer.Tick += (_, _) => RenderTime();
        IsVisibleChanged += (_, _) => UpdateTimer();
        StateChanged += (_, _) => UpdateTimer();
        Closed += (_, _) => timer.Stop();
    }

    private void UpdateTimer()
    {
        if (IsVisible && WindowState != WindowState.Minimized)
        {
            RenderTime();
            timer.Start();
        }
        else timer.Stop();
    }

    private void RenderTime()
    {
        var now = DateTime.Now;
        (time.Text, date.Text) = Nexora.Core.WidgetClockLabel.Format(now);
        // Minute display: no reason to wake every second.
        timer.Interval = TimeSpan.FromMilliseconds(Math.Max(100, 60000 - now.Second * 1000 - now.Millisecond));
    }

    internal bool IsShowingClock => IsVisible && time.Text.Length == 5 && date.Text.Length > 0;
}

public partial class MainWindow
{
    private FloatingClockWindow? floatingClock;
    private string? floatingClockDisplay;

    private void ToggleFloatingClock(object sender, RoutedEventArgs e)
    {
        if (safeMode || readOnly) return;
        if (floatingClock is { } current)
        {
            current.Close();
            return;
        }

        var main = new WindowInteropHelper(this).Handle;
        if (main == IntPtr.Zero) return;
        var clock = new FloatingClockWindow();
        floatingClockDisplay = Forms.Screen.FromHandle(main).DeviceName;
        floatingClock = clock;
        clock.Closed += (_, _) =>
        {
            if (ReferenceEquals(floatingClock, clock))
            {
                floatingClock = null;
                floatingClockDisplay = null;
                FloatingClockToggle.Content = "Открыть часы отдельно";
            }
        };
        clock.DpiChanged += (_, _) => Dispatcher.BeginInvoke((Action)(() =>
        {
            if (ReferenceEquals(floatingClock, clock) && clock.IsVisible)
                RefreshFloatingClock();
        }));
        try
        {
            _ = new WindowInteropHelper(clock).EnsureHandle();
            if (!FitFloatingClock(clock))
            {
                clock.Close();
                WidgetStatus.Text = "Не удалось разместить часы на текущем экране.";
                return;
            }
            clock.Show();
            if (!FitFloatingClock(clock))
            {
                clock.Close();
                WidgetStatus.Text = "Не удалось разместить часы на текущем экране.";
                return;
            }
            FloatingClockToggle.Content = "Закрыть отдельные часы";
        }
        catch (InvalidOperationException)
        {
            if (ReferenceEquals(floatingClock, clock)) clock.Close();
            WidgetStatus.Text = "Отдельные часы не открылись.";
        }
    }

    private void RefreshFloatingClock()
    {
        if (floatingClock is { } clock && !FitFloatingClock(clock))
            clock.Close(); // No surprise jump to another screen after a disconnect.
    }

    private bool FitFloatingClock(FloatingClockWindow clock)
    {
        var screen = Forms.Screen.AllScreens.FirstOrDefault(s => s.DeviceName == floatingClockDisplay);
        var hwnd = new WindowInteropHelper(clock).Handle;
        if (screen is null || hwnd == IntPtr.Zero) return false;
        var area = screen.WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(clock);
        int width = (int)Math.Ceiling(clock.Width * dpi.DpiScaleX);
        int height = (int)Math.Ceiling(clock.Height * dpi.DpiScaleY);
        var position = WidgetClockPlacement.Fit(clockCorner, area.Left, area.Top, area.Right, area.Bottom, width, height, 12);
        return position is { } p && SetWindowPos(hwnd, IntPtr.Zero, p.X, p.Y, width, height, 0x0014);
    }

    internal void RunFloatingClockQa(bool secondary = false)
    {
        var main = new WindowInteropHelper(this).Handle;
        FloatingClockToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var clock = floatingClock ?? throw new InvalidOperationException("The clock window did not appear.");
        var hwnd = new WindowInteropHelper(clock).Handle;
        var mainScreen = Forms.Screen.FromHandle(main);
        var area = mainScreen.WorkingArea;
        if (!clock.IsShowingClock || clock.Topmost || clock.ShowInTaskbar || clock.ShowActivated ||
            !GetWindowRect(hwnd, out var r) ||
            Forms.Screen.FromHandle(hwnd).DeviceName != mainScreen.DeviceName ||
            r.Left < area.Left || r.Top < area.Top || r.Right > area.Right || r.Bottom > area.Bottom ||
            (secondary && !OnSecondaryWithoutFocus(hwnd)))
            throw new InvalidOperationException("Clock visibility, placement or activation guard failed.");
        foreach (var corner in Enum.GetValues<WidgetClockCorner>())
        {
            FloatingClockCorner.SelectedValue = corner.ToString();
            if (ClockCornerStore.Load() != corner || !GetWindowRect(hwnd, out var actual) ||
                (corner is WidgetClockCorner.TopLeft or WidgetClockCorner.BottomLeft
                    ? Math.Abs(actual.Left - area.Left - 12) > 1 : Math.Abs(area.Right - actual.Right - 12) > 1) ||
                (corner is WidgetClockCorner.BottomLeft or WidgetClockCorner.BottomRight
                    ? Math.Abs(area.Bottom - actual.Bottom - 12) > 1 : Math.Abs(actual.Top - area.Top - 12) > 1) ||
                (secondary && !OnSecondaryWithoutFocus(hwnd)))
                throw new InvalidOperationException("Clock corner did not persist or fit without activation.");
        }
        FloatingClockToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (floatingClock is not null || clock.IsVisible ||
            (secondary && !OnSecondaryWithoutFocus(main)))
            throw new InvalidOperationException("Closing the independent clock did not restore its idle state.");
    }
}
