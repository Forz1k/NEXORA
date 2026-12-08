using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private WidgetChecklistItem[] checklist = [];
    private bool checklistLoaded;
    private WidgetChecklistStore ChecklistStore => new(Path.Combine(store.DirectoryPath, "widgets"));

    private void OpenChecklist(object sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, ChecklistPanel) || safeMode || readOnly) return;
        try
        {
            checklist = ChecklistStore.Load();
            checklistLoaded = true;
            ChecklistStatus.Text = "";
            RenderChecklist();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            ClearChecklist();
            ChecklistStatus.Text = "Не удалось открыть список. Файл не изменён.";
        }
    }

    private void HideChecklist(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(e.Source, ChecklistPanel)) ClearChecklist();
    }

    private void ChecklistVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false && ChecklistPanel.IsExpanded) ChecklistPanel.IsExpanded = false;
    }

    private void ClearChecklist()
    {
        checklistLoaded = false;
        checklist = [];
        ChecklistItems.Children.Clear();
        ChecklistTitle.Clear();
        ChecklistStatus.Text = "";
        ChecklistTitle.IsEnabled = ChecklistAdd.IsEnabled = false;
    }

    private void RenderChecklist()
    {
        ChecklistItems.Children.Clear();
        foreach (var item in checklist)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var remove = new Button { Content = "Убрать", Margin = new Thickness(10, 0, 0, 0) };
            System.Windows.Automation.AutomationProperties.SetName(remove, "Убрать задачу: " + item.Title);
            remove.Click += (_, _) =>
            {
                bool hadFocus = remove.IsKeyboardFocusWithin;
                if (SaveChecklist(checklist.Where(t => t.Id != item.Id).ToArray()) && hadFocus)
                    ChecklistTitle.Focus();
            };
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            var mark = new CheckBox
            {
                Content = new TextBlock { Text = item.Title, TextWrapping = TextWrapping.Wrap },
                IsChecked = item.Done, VerticalAlignment = VerticalAlignment.Center
            };
            mark.Click += (_, _) =>
            {
                bool done = mark.IsChecked == true;
                var before = checklist.Single(t => t.Id == item.Id);
                if (!SaveChecklist(checklist.Select(t => t.Id == item.Id ? t with { Done = done } : t).ToArray(), redraw: false))
                    mark.IsChecked = before.Done;
            };
            row.Children.Add(mark);
            ChecklistItems.Children.Add(row);
        }
        ChecklistTitle.IsEnabled = ChecklistAdd.IsEnabled = checklist.Length < WidgetChecklistStore.Limit;
    }

    private void AddChecklistOnEnter(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        AddChecklist(sender, e);
    }

    private void AddChecklist(object sender, RoutedEventArgs e)
    {
        if (!checklistLoaded || !ChecklistAdd.IsEnabled) return;
        string title = ChecklistTitle.Text.Trim();
        if (!WidgetChecklistStore.IsValidTitle(title))
        {
            ChecklistStatus.Text = "Введи название задачи в одну строку (до 96 символов).";
            return;
        }
        if (SaveChecklist([.. checklist, new(Guid.NewGuid(), title, false)])) ChecklistTitle.Clear();
    }

    private bool SaveChecklist(WidgetChecklistItem[] next, bool redraw = true)
    {
        if (safeMode || readOnly || !checklistLoaded || !ChecklistPanel.IsExpanded) return false;
        try
        {
            if (!ChecklistStore.TrySave(checklist, next))
            {
                ChecklistStatus.Text = "Список изменился. Сверни и открой его заново.";
                return false;
            }
            checklist = next;
            if (redraw) RenderChecklist();
            ChecklistStatus.Text = $"Задачи: {checklist.Length} из {WidgetChecklistStore.Limit}. Сохранено на этом ПК.";
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            ChecklistStatus.Text = "Не удалось сохранить список. Изменение не применено.";
            return false;
        }
    }

    internal void RunWidgetChecklistQa()
    {
        ChecklistPanel.IsExpanded = true;
        ChecklistTitle.Text = "Синтетическая задача";
        ChecklistAdd.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var row = (DockPanel)ChecklistItems.Children[0];
        var mark = (CheckBox)row.Children[1];
        mark.IsChecked = true;
        mark.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (ChecklistStore.Load() is not [{ Title: "Синтетическая задача", Done: true }] ||
            !ReferenceEquals(row, ChecklistItems.Children[0]))
            throw new InvalidOperationException("Widget checklist did not persist completion.");
        ChecklistPanel.IsExpanded = false;
        if (ChecklistItems.Children.Count != 0 || checklistLoaded || ChecklistTitle.Text.Length != 0)
            throw new InvalidOperationException("Collapsed widget checklist did not clear UI data.");
        ChecklistPanel.IsExpanded = true;
        row = (DockPanel)ChecklistItems.Children[0];
        if (((CheckBox)row.Children[1]).IsChecked != true)
            throw new InvalidOperationException("Widget checklist did not reload.");
        ((Button)row.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (ChecklistStore.Load().Length != 0 || ChecklistItems.Children.Count != 0)
            throw new InvalidOperationException("Widget checklist deletion was not persisted.");
        ChecklistPanel.IsExpanded = false;
    }
}
