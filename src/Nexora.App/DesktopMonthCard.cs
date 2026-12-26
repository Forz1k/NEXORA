using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Nexora.Core;

namespace Nexora.App;

// A real shared WPF calendar surface, used both by Desktop Worker and the isolated map draft.
// No timer, input, event subscription, persisted data, or independent telemetry.
internal sealed class DesktopMonthCard : Border
{
    internal readonly TextBlock MonthText = new(), TodayText = new();
    internal readonly TextBlock[] WeekText = new TextBlock[7], DayText = new TextBlock[42];
    internal readonly Border[] DayTiles = new Border[42];
    internal DesktopMonthCalendar? Reading { get; private set; }
    private int selected = -1;

    internal DesktopMonthCard(int panelStyle, int fontStyle)
    {
        double font = fontStyle switch { 1 => .9, 2 => 1.12, _ => 1 };
        CornerRadius = new CornerRadius(14);
        BorderThickness = new Thickness(1);
        BorderBrush = DesktopWidgetPalette.Divider;
        Background = DesktopWidgetPalette.Panel(panelStyle);
        Padding = new Thickness(12, 9, 12, 8);
        IsHitTestVisible = false;
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        MonthText.FontSize = 17 * font; MonthText.FontWeight = FontWeights.SemiBold;
        MonthText.Foreground = DesktopWidgetPalette.Ink; MonthText.TextTrimming = TextTrimming.CharacterEllipsis;
        MonthText.Margin = new Thickness(1, 0, 0, 4); grid.Children.Add(MonthText);
        var headings = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Columns = 7, Margin = new Thickness(0, 0, 0, 2) };
        Grid.SetRow(headings, 1); grid.Children.Add(headings);
        for (int i = 0; i < 7; i++)
        {
            var label = CenterLabel(10 * font, DesktopWidgetPalette.Muted);
            WeekText[i] = label; headings.Children.Add(label);
        }
        var dates = new System.Windows.Controls.Primitives.UniformGrid { Rows = 6, Columns = 7 };
        Grid.SetRow(dates, 2); grid.Children.Add(dates);
        for (int i = 0; i < 42; i++)
        {
            var label = CenterLabel(12 * font, (i % 7) >= 5 ? DesktopWidgetPalette.Muted : DesktopWidgetPalette.Ink);
            var tile = new Border { CornerRadius = new CornerRadius(6), Margin = new Thickness(1), Child = label };
            DayTiles[i] = tile; DayText[i] = label; dates.Children.Add(tile);
        }
        TodayText.FontSize = 10 * font; TodayText.Foreground = DesktopWidgetPalette.Muted;
        TodayText.TextTrimming = TextTrimming.CharacterEllipsis; TodayText.Margin = new Thickness(1, 3, 0, 0);
        Grid.SetRow(TodayText, 3); grid.Children.Add(TodayText);
        Child = grid;
    }

    private static TextBlock CenterLabel(double size, Brush brush) => new()
    {
        FontSize = size, Foreground = brush, HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis
    };

    internal void Update(DesktopMonthCalendar month, Action<TextBlock, string> set)
    {
        if (Reading?.Date == month.Date) return;
        set(MonthText, month.Month); set(TodayText, month.Today);
        for (int i = 0; i < 7; i++) set(WeekText[i], month.Weekdays[i]);
        for (int i = 0; i < 42; i++) set(DayText[i], month.Days[i] == 0 ? "" : month.Days[i].ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (selected >= 0)
        {
            DayTiles[selected].Background = null;
            DayText[selected].Foreground = selected % 7 >= 5 ? DesktopWidgetPalette.Muted : DesktopWidgetPalette.Ink;
            DayText[selected].FontWeight = FontWeights.Normal;
        }
        selected = month.TodayIndex;
        DayTiles[selected].Background = SystemParameters.HighContrast ? SystemColors.HighlightBrush : DesktopWidgetPalette.Accent;
        DayText[selected].Foreground = SystemParameters.HighContrast ? SystemColors.HighlightTextBrush : DesktopWidgetPalette.Panel(2);
        DayText[selected].FontWeight = FontWeights.SemiBold;
        Reading = month;
    }
}
