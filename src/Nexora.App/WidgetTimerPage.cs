using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
        if (safeMode || readOnly || sender is not Button { Tag: string value } ||
            !int.TryParse(value, out int minutes)) return;
        countdown.SelectMinutes(minutes);
        TimerInputStatus.Text = string.Empty;
        RenderWidgetTimer();
    }

    private void ApplyCustomTimer(object sender, RoutedEventArgs e) => SetCustomTimer();

    private void CustomTimerKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        SetCustomTimer();
    }

    private void SetCustomTimer()
    {
        if (safeMode || readOnly) return;
        if (!countdown.TrySetCustomMinutes(TimerCustomMinutes.Text))
        {
            TimerInputStatus.Text = countdown.IsRunning || countdown.IsPaused
                ? "Сначала сбрось текущий отсчёт."
                : "Введи целое число от 1 до 120.";
            return;
        }
        TimerInputStatus.Text = "Длительность задана. Нажми «Старт».";
        RenderWidgetTimer();
    }

    private void ToggleTimer(object sender, RoutedEventArgs e)
    {
        if (safeMode || readOnly) return;
        countdown.Toggle(Environment.TickCount64);
        RenderWidgetTimer();
    }

    private void ResetTimer(object sender, RoutedEventArgs e)
    {
        if (safeMode || readOnly) return;
        countdown.Reset();
        TimerInputStatus.Text = string.Empty;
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

        TimerCustomMinutes.Text = "42";
        var inputSource = PresentationSource.FromVisual(this) ??
            throw new InvalidOperationException("The installed timer has no input source.");
        var enter = new KeyEventArgs(Keyboard.PrimaryDevice, inputSource, Environment.TickCount, Key.Enter)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        TimerCustomMinutes.RaiseEvent(enter);
        if (!enter.Handled || TimerValue.Text != "42:00" || countdown.IsRunning)
            throw new InvalidOperationException("Custom duration not armed without auto-start.");
        TimerCustomMinutes.Text = "121";
        TimerApplyCustom.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (TimerValue.Text != "42:00" || !TimerInputStatus.Text.Contains("120", StringComparison.Ordinal))
            throw new InvalidOperationException("Invalid custom duration changed the timer.");
        TimerToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        TimerCustomMinutes.Text = "50";
        TimerApplyCustom.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!countdown.IsRunning || countdown.Minutes != 42)
            throw new InvalidOperationException("Custom duration interrupted a running timer.");
        TimerReset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
}
