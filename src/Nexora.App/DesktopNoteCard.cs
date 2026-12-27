using System;
using System.Windows;
using System.Windows.Controls;
using Nexora.Core;

namespace Nexora.App;

// Plain text only, on the same noninteractive desktop renderer as the other cards.
internal sealed class DesktopNoteCard : Border
{
    internal TextBlock Body { get; }
    internal TextBlock State { get; }

    internal DesktopNoteCard(int panel, int font)
    {
        double factor = font switch { 1 => .9, 2 => 1.12, _ => 1 };
        CornerRadius = new CornerRadius(14);
        Padding = new Thickness(14, 10, 14, 10);
        BorderThickness = new Thickness(1);
        BorderBrush = DesktopWidgetPalette.Divider;
        Background = DesktopWidgetPalette.Panel(panel);
        IsHitTestVisible = false;
        ClipToBounds = true;
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var title = new TextBlock { Text = "ЗАМЕТКА", Foreground = DesktopWidgetPalette.Accent,
            FontSize = 11 * factor, Margin = new Thickness(0, 0, 0, 7) };
        Body = new TextBlock { TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis,
            FontSize = 13 * factor, Foreground = DesktopWidgetPalette.Ink, ClipToBounds = true,
            VerticalAlignment = VerticalAlignment.Top };
        State = new TextBlock { FontSize = 10 * factor, Foreground = DesktopWidgetPalette.Muted,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 7, 0, 0) };
        grid.Children.Add(title);
        Grid.SetRow(Body, 1); grid.Children.Add(Body);
        Grid.SetRow(State, 2); grid.Children.Add(State);
        Child = grid;
        Update(new(DesktopNoteStatus.Hidden), (label, text) => label.Text = text);
    }

    internal void Update(DesktopNoteReading reading, Action<TextBlock, string> set)
    {
        // Do not put user content into translation caches, tooltip, Tag or accessibility metadata.
        set(Body, reading.Status == DesktopNoteStatus.Snapshot && reading.Data is { } data ? data.Text : "Текст скрыт");
        set(State, reading.Status switch
        {
            DesktopNoteStatus.Snapshot => "Локальный снимок · до 5 мин",
            DesktopNoteStatus.Stale => "Снимок завершён · Studio",
            DesktopNoteStatus.Unavailable => "Снимок недоступен",
            _ => "Опубликуй из Studio"
        });
    }
}
