using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Nexora.Core;
using Forms = System.Windows.Forms;

namespace Nexora.App;

public partial class MainWindow
{
    private void LoadMapDraft(DesktopWidgetPlacement[] rows)
    {
        mapSync = true;
        try
        {
            mapRows = [.. mapRows.Where(r => r.Slot == 0)];
            WidgetMapCopies.Children.Clear();
            widgetScales.Clear(); widgetPanels.Clear(); widgetFonts.Clear(); lockedWidgets.Clear();
            foreach (var r in mapRows) r.Enabled.IsChecked = false;
            foreach (var p in rows)
            {
                if (p.Slot != 0) AddWidgetCopy(p);
                else
                {
                    var r = mapRows.Single(x => x.Kind == p.Kind && x.Slot == 0);
                    r.Monitor.Tag = p.Display; r.Monitor.SelectedItem = p.Display;
                    r.X.Value = p.X; r.Y.Value = p.Y; r.Enabled.IsChecked = true;
                    SetDraftAppearance(r, p);
                }
            }
            WidgetMapTarget.ItemsSource = mapRows;
            WidgetMapTarget.SelectedItem = mapRows.FirstOrDefault(r => r.Enabled.IsChecked == true) ?? mapRows.First();
            WidgetMapAnchor.SelectedIndex = 0;
        }
        finally { mapSync = false; }
        RenderWidgetMap();
    }

    private void SetDraftAppearance(MapRow row, DesktopWidgetPlacement p)
    {
        widgetScales[row.Key] = p.Scale; widgetPanels[row.Key] = p.Panel; widgetFonts[row.Key] = p.Font;
        if (p.Locked) lockedWidgets.Add(row.Key);
    }

    private MapRow AddWidgetCopy(DesktopWidgetPlacement p)
    {
        var original = mapRows.First(r => p.Kind == r.Kind && r.Slot == 0);
        string title = original.ToString() + " · " + (p.Slot + 1);
        var on = new CheckBox { Content = title, IsChecked = true, Margin = new Thickness(0,0,8,2) };
        var monitor = new ComboBox { Width = 140, Margin = new Thickness(0,0,8,2), Tag = p.Display };
        RefreshDesktopWidgetMonitor(monitor, Forms.Screen.AllScreens.Select(x => x.DeviceName).ToArray());
        Slider Axis(int v, string name)
        {
            var axis = new Slider { Minimum=0, Maximum=100, Value=v, TickFrequency=1, IsSnapToTickEnabled=true,
                Width=110, Margin=new Thickness(0,0,8,2), ToolTip=name };
            System.Windows.Automation.AutomationProperties.SetName(axis, name);
            return axis;
        }
        System.Windows.Automation.AutomationProperties.SetName(monitor, "Монитор: " + title);
        var row = new MapRow(p.Kind, on, monitor, Axis(p.X, "По горизонтали: " + title),
            Axis(p.Y, "По вертикали: " + title), p.Slot);
        mapRows = [.. mapRows, row];
        var controls = new WrapPanel { Tag=row.Key, Margin=new Thickness(0,2,0,4) };
        controls.Children.Add(on); controls.Children.Add(monitor);
        controls.Children.Add(row.X); controls.Children.Add(row.Y);
        WidgetMapCopies.Children.Add(controls);
        SetDraftAppearance(row,p);
        WatchMapRow(row);
        return row;
    }

    private void CloneDesktopWidget(object sender, RoutedEventArgs e)
    {
        if (mapSync || WidgetMapTarget.SelectedItem is not MapRow row || row.Kind == "note" ||
            row.Monitor.SelectedItem is not string display ||
            mapRows.Count(r => r.Enabled.IsChecked == true) >= DesktopWidgetLayout.MaxCards ||
            mapRows.Count(r => r.Slot != 0) >= DesktopWidgetLayout.MaxCards - 1) return;
        int slot = Enumerable.Range(1, DesktopWidgetLayout.MaxCards - 1)
            .FirstOrDefault(n => mapRows.All(x => x.Kind != row.Kind || x.Slot != n));
        if (slot == 0) return;
        int x = (int)row.X.Value;
        var copy = new DesktopWidgetPlacement(row.Kind, display, x <= 88 ? x + 12 : x - 12, (int)row.Y.Value,
            WidgetScale(row.Key), false, slot, WidgetPanelStyle(row.Key), WidgetFontStyle(row.Key));
        mapSync = true;
        try
        {
            var added = AddWidgetCopy(copy);
            WidgetMapTarget.ItemsSource = mapRows;
            WidgetMapTarget.SelectedItem = added;
        }
        finally { mapSync = false; }
        RenderWidgetMap();
    }

    private void RemoveDesktopWidgetCopy(object sender, RoutedEventArgs e)
    {
        if (mapSync || WidgetMapTarget.SelectedItem is not MapRow { Slot: > 0 } row) return;
        mapSync = true;
        try
        {
            mapRows = [.. mapRows.Where(x => x != row)];
            WidgetMapCopies.Children.Remove(WidgetMapCopies.Children.OfType<WrapPanel>().Single(x => Equals(x.Tag,row.Key)));
            widgetScales.Remove(row.Key); widgetPanels.Remove(row.Key); widgetFonts.Remove(row.Key); lockedWidgets.Remove(row.Key);
            WidgetMapTarget.ItemsSource = mapRows;
            WidgetMapTarget.SelectedItem = mapRows.First(x => x.Kind == row.Kind && x.Slot == 0);
        }
        finally { mapSync = false; }
        RenderWidgetMap();
    }

    private void WidgetMapAppearanceChanged(object sender, RoutedEventArgs e)
    {
        if (mapSync || WidgetMapTarget?.SelectedItem is not MapRow row ||
            WidgetMapPanel?.SelectedIndex is not (>= 0 and <= 2) ||
            WidgetMapFont?.SelectedIndex is not (>= 0 and <= 2)) return;
        widgetPanels[row.Key] = WidgetMapPanel.SelectedIndex;
        widgetFonts[row.Key] = WidgetMapFont.SelectedIndex;
        RenderWidgetMap();
    }

    private void WidgetMapAnchorChanged(object sender, RoutedEventArgs e)
    {
        if (mapSync || WidgetMapTarget?.SelectedItem is not MapRow row || IsWidgetPositionLocked(row.Key) ||
            WidgetMapAnchor?.SelectedIndex is not (>= 1 and <= 4)) return;
        int anchor = WidgetMapAnchor.SelectedIndex - 1;
        mapSync = true;
        try { row.X.Value = (anchor % 2) * 100; row.Y.Value = (anchor / 2) * 100; WidgetMapAnchor.SelectedIndex = 0; }
        finally { mapSync = false; }
        RenderWidgetMap();
    }

    private void ImportDesktopWidgetDraft(object sender, RoutedEventArgs e)
    {
        if (safeMode || readOnly) return;
        var dialog = new Microsoft.Win32.OpenFileDialog
            { Filter="Раскладка NEXORA|*.nexora-widgets.json", CheckFileExists=true, Multiselect=false };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var bytes = ReadWidgetLayoutBytes(dialog.FileName) ?? throw new InvalidDataException("A board is required.");
            var rows = DesktopWidgetLayout.Import(bytes);
            LoadMapDraft(rows);
            DesktopWidgetStatus.Text = TranslateStudio("Раскладка открыта для предпросмотра. Проверь выбранные мониторы и нажми «Применить к рабочему столу».");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or ArgumentException)
        { DesktopWidgetStatus.Text = TranslateStudio("Раскладка не открыта. Проверь размер файла и версию формата; текущие настройки не изменены."); }
    }

    private void ExportDesktopWidgetRollback(object sender, RoutedEventArgs e)
    {
        try
        {
            var copy = DesktopWidgetRollback.ReadExportCopy(store.DirectoryPath);
            if (copy is null)
            {
                DesktopWidgetStatus.Text = TranslateStudio("Совместимая копия V19 не найдена. Текущая раскладка не изменена.");
                return;
            }
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Filter="Раскладка рабочего стола V19|*.json", DefaultExt=".json",
                AddExtension=true, FileName="NEXORA-desktop-widgets-v19.json", CheckPathExists=true
            };
            if (dialog.ShowDialog(this) != true) return;
            DesktopWidgetRollback.ExportToNewFile(store.DirectoryPath,dialog.FileName,copy);
            DesktopWidgetStatus.Text = TranslateStudio(copy.Source == DesktopWidgetRollback.CopySource.FrozenRollback
                ? "Сохранена исходная раскладка V19. Текущая раскладка и фоновый режим не изменены."
                : "Сохранена совместимая текущая раскладка. Рабочий стол и фоновый режим не изменены.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        { DesktopWidgetStatus.Text = TranslateStudio("Копия V19 не сохранена. Выбери новый файл вне папки профиля NEXORA."); }
    }

    private void ExportDesktopWidgetDraft(object sender, RoutedEventArgs e)
    {
        if (safeMode || readOnly) return;
        try
        {
            byte[] data = DesktopWidgetLayout.Export(DesktopWidgetDraft());
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Filter="Раскладка NEXORA|*.nexora-widgets.json", DefaultExt=".nexora-widgets.json",
                AddExtension=true, FileName="NEXORA.nexora-widgets.json", CheckPathExists=true
            };
            if (dialog.ShowDialog(this) != true) return;
            // Do not overwrite any existing file, including the live profile.
            using var output = new FileStream(dialog.FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            output.Write(data); output.Flush(true);
            DesktopWidgetStatus.Text = TranslateStudio("Раскладка сохранена без личных заметок и системных показателей.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        { DesktopWidgetStatus.Text = TranslateStudio("Раскладка не записана. Проверь выбранные мониторы и задай новое имя файла."); }
    }
}
