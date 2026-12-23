using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Nexora.Core;

namespace Nexora.App;

internal sealed partial class DockWindow
{
    private string[] order = DockCatalog.DefaultOrder();
    private DockOrderStore? orderPreferences;
    private readonly ComboBox orderChoice = new() { MinWidth = 155, Margin = new(0, 0, 8, 4) };
    private readonly Button orderEarlier = new() { Content = "Раньше", Margin = new(0, 0, 4, 4) };
    private readonly Button orderLater = new() { Content = "Позже", Margin = new(0, 0, 4, 4) };
    private readonly Button orderReset = new() { Content = "Сбросить порядок", Margin = new(0, 0, 4, 4) };

    private FrameworkElement CreateOrderEditor(DockOrderStore store)
    {
        var row = new WrapPanel { Margin = new(0, 6, 0, 0) };
        row.Children.Add(orderChoice);
        row.Children.Add(orderEarlier);
        row.Children.Add(orderLater);
        row.Children.Add(orderReset);
        System.Windows.Automation.AutomationProperties.SetName(orderChoice, "Приложение для изменения порядка");
        try { order = store.Load(); orderPreferences = store; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            row.IsEnabled = false;
            row.ToolTip = "Настройка недоступна. Сохранённый файл не изменён.";
        }

        orderChoice.SelectionChanged += (_, _) => UpdateOrderButtons();
        orderEarlier.Click += (_, _) => MoveChosen(-1);
        orderLater.Click += (_, _) => MoveChosen(1);
        orderReset.Click += (_, _) => SaveOrder(DockCatalog.DefaultOrder(), orderChoice.SelectedValue as string);
        SyncOrderChoice(null);
        return new Expander { Header = "Порядок кнопок", Margin = new(0, 8, 0, 0), Content = row };
    }

    private void SyncOrderChoice(string? selected)
    {
        orderChoice.DisplayMemberPath = nameof(DockEntry.Title);
        orderChoice.SelectedValuePath = nameof(DockEntry.Id);
        orderChoice.ItemsSource = order.Select(id => DockCatalog.Find(id)!).ToArray();
        orderChoice.SelectedValue = selected ?? order[0];
        UpdateOrderButtons();
    }

    private void UpdateOrderButtons()
    {
        int position = orderChoice.SelectedIndex;
        orderEarlier.IsEnabled = orderPreferences is not null && position > 0;
        orderLater.IsEnabled = orderPreferences is not null && position >= 0 && position < order.Length - 1;
        orderReset.IsEnabled = orderPreferences is not null && !order.SequenceEqual(DockCatalog.DefaultOrder());
    }

    private void MoveChosen(int direction)
    {
        if (orderChoice.SelectedValue is string id)
            SaveOrder(DockCatalog.Move(order, id, direction), id);
    }

    private void SaveOrder(string[] next, string? selected)
    {
        if (orderPreferences is null || order.SequenceEqual(next)) return;
        try
        {
            if (!orderPreferences.Load().SequenceEqual(order))
                throw new InvalidDataException("Preference changed while this panel was open.");
            orderPreferences.Save(next);
            order = next;
            SyncOrderChoice(selected);
            RenderResults();
            status.Text = "Порядок кнопок сохранён.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        { status.Text = "Порядок не сохранён. Закрой и заново открой панель."; }
    }

    internal void ExerciseOrder(bool reset = false)
    {
        search.Clear();
        if (reset) orderReset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        else
        {
            orderChoice.SelectedValue = "note";
            orderEarlier.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
    }

    internal bool IsFirstEntry(string id) =>
        results.Children.OfType<Button>().FirstOrDefault()?.Tag is string first && first == id;
}
