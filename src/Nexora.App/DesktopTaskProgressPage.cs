using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    // Only the guarded hosted synthetic checklist fixture can replace this dialog.
    private Func<bool>? taskProgressHostedConsent;
    private long taskProgressConsentGeneration;
    private bool TaskProgressUiAvailable => ready && !safeMode && !readOnly && IsVisible &&
        WindowState!=WindowState.Minimized && WidgetsPage.IsVisible;
    private void PublishTaskProgressClicked(object sender,RoutedEventArgs e)
    {
        if(!TaskProgressUiAvailable)return;
        try
        {
            if(!ChecklistAvailable||ChecklistTile?.Checklist is not {} list||!CheckCurrentTaskBoard()||
                desktopWidgetSnapshot is not {} layout||ReadDesktopWidgetFile()?.SequenceEqual(layout)!=true||
                JsonSerializer.Deserialize<DesktopWidgetPlacement[]>(layout,DesktopWidgetLayout.Json)?.Any(p=>p.Kind=="tasks")!=true)
            {DesktopWidgetStatus.Text=TranslateStudio("Нужны локальный список задач и сохранённая раскладка с карточкой прогресса.");return;}
            var generation=taskProgressConsentGeneration;
            int completed=list.Items.Count(t=>t.Completed),total=list.Items.Count;
            var text=TranslateStudio("Показать на рабочем столе только эти числа на срок до 5 минут? Названия задач не передаются.")+
                $"\n\n{completed} / {total}";
            bool consent=taskProgressHostedConsent?.Invoke()??MessageBox.Show(this,text,TranslateStudio("Прогресс задач"),
                MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
            if(!consent){DesktopWidgetStatus.Text=TranslateStudio("Новый снимок не передан. Прежний снимок не обновлён.");return;}
            if(!ChecklistAvailable||generation!=taskProgressConsentGeneration||!list.Equals(ChecklistTile?.Checklist)||!CheckCurrentTaskBoard()||
                desktopWidgetSnapshot?.SequenceEqual(layout)!=true||ReadDesktopWidgetFile()?.SequenceEqual(layout)!=true)
            {DesktopWidgetStatus.Text=TranslateStudio("Данные изменились. Новый снимок не передан.");return;}
            new DesktopTaskProgressStore(store.DirectoryPath).Publish(layout,completed,total,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),Environment.TickCount64);
            DesktopWidgetStatus.Text=TranslateStudio("Снимок передан на 5 минут. Видимые карточки обновятся при очередной тихой проверке.");
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {DesktopWidgetStatus.Text=TranslateStudio("Снимок не передан. Проверь локальный файл и раскладку.");}
    }

    private void RevokeTaskProgressClicked(object sender,RoutedEventArgs e)
    {
        if(!TaskProgressUiAvailable)return;
        try
        {
            new DesktopTaskProgressStore(store.DirectoryPath).Revoke();
            DesktopWidgetStatus.Text=TranslateStudio("Снимок отозван. Видимые карточки очистят цифры при очередной тихой проверке.");
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {DesktopWidgetStatus.Text=TranslateStudio("Не удалось отозвать снимок. Сними карточку или дождись истечения срока.");}
    }
}
