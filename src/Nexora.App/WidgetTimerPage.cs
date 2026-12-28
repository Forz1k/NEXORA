using System;
using System.Windows;
using System.Windows.Controls;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private readonly WidgetCountdown countdown = new();

    private void RenderWidgetTimer()
    {
        if (safeMode || readOnly) return;
        int seconds = countdown.SecondsRemaining(Environment.TickCount64);
        TimerValue.Text = $"{seconds / 60:00}:{seconds % 60:00}";
        TimerToggle.Content = countdown.IsRunning ? "Пауза" : countdown.IsPaused ? "Продолжить" : "Старт";
        TimerState.Text = countdown.IsRunning ? "Идёт отсчёт" : countdown.IsFinished ? "Время вышло" :
            countdown.IsPaused ? "На паузе" : "Готов к запуску";
    }

    private void OnTimerPreset(object sender, RoutedEventArgs e)
    {
        if (safeMode || readOnly || (toolRoute==59&&!MayUseTool) || sender is not Button { Tag: string value } ||
            !int.TryParse(value, out int minutes)) return;
        countdown.SelectMinutes(minutes);
        RenderWidgetTimer();
    }

    private void ToggleTimer(object sender, RoutedEventArgs e)
    {
        if (safeMode || readOnly || (toolRoute==59&&!MayUseTool)) return;
        countdown.Toggle(Environment.TickCount64);
        RenderWidgetTimer();
    }

    private void ResetTimer(object sender, RoutedEventArgs e)
    {
        if (safeMode || readOnly || (toolRoute==59&&!MayUseTool)) return;
        countdown.Reset();
        RenderWidgetTimer();
    }

    internal void RunWidgetTimerQa()
    {
        if (TimerCard.Visibility != Visibility.Visible)
            throw new InvalidOperationException("Timer card is missing from the default board.");
        TimerOneMinute.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (TimerValue.Text != "01:00") throw new InvalidOperationException("Timer preset not applied.");
        TimerToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!countdown.IsRunning || !Equals(TimerToggle.Content, "Пауза"))
            throw new InvalidOperationException("Timer did not start.");
        TimerToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (countdown.IsRunning) throw new InvalidOperationException("Timer did not pause.");
        TimerReset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (TimerValue.Text != "01:00" || !Equals(TimerToggle.Content, "Старт"))
            throw new InvalidOperationException("Timer did not reset.");
    }
}
