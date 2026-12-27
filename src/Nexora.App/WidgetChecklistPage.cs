using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private static readonly Guid ChecklistTileId = new("7a551d98-c2b4-4c12-8879-88c201b00414");
    private static WidgetTile ChecklistDefault() => new(ChecklistTileId,"checklist",0,13,12,5,Checklist:WidgetChecklist.Empty);
    private WidgetTile? ChecklistTile => board.Tiles.SingleOrDefault(t=>t.Id==ChecklistTileId);
    private bool checklistRevealed;
    private long checklistPrivacyEpoch;
    private sealed class ChecklistTaskLabel : TextBlock {}
    private Func<bool>? checklistHostedDeleteConsent;
    private bool ChecklistAvailable => ready && !safeMode && !readOnly && EditLayout.IsEnabled &&
        IsVisible && WindowState!=WindowState.Minimized && WidgetsPage.IsVisible && desktopNotificationsActive &&
        !desktopSessionLocked && !gaming;
    private bool CanEditChecklist => ChecklistAvailable && checklistRevealed && ChecklistTile?.Checklist is not null;

    private void InitializeChecklist()
    {
        WidgetsPage.IsVisibleChanged+=(_,_)=>RefreshChecklistProtection();
        IsVisibleChanged+=(_,_)=>RefreshChecklistProtection();
        StateChanged+=(_,_)=>RefreshChecklistProtection();
        Closed+=(_,_)=>{HideChecklist();DropPhotoDraft();DropDesktopNotePreview();};
        WidgetNote.TextChanged += (_,_)=>DesktopNoteEdited();
    }

    private void RefreshChecklistProtection()
    {
        RefreshPhotoProtection();
        RefreshDesktopNoteProtection();
        if(ChecklistCard is null)return;
        if(!ChecklistAvailable)taskProgressConsentGeneration++;
        if(!ChecklistAvailable || ChecklistTile is null) HideChecklist();
        AddChecklistWidget.Visibility=ChecklistTile is null?Visibility.Visible:Visibility.Collapsed;
        AddChecklistWidget.IsEnabled=ChecklistAvailable&&ChecklistTile is null;
        ChecklistPrivacy.IsEnabled=ChecklistAvailable;
        ChecklistEntries.IsEnabled=CanEditChecklist;
    }

    private void ClearChecklistRows()
    {
        // Clear even detached controls: an automation client may still hold their peers.
        foreach(var row in ChecklistRows.Children.OfType<DockPanel>())
            foreach(var element in row.Children)
            {
                if(element is TextBlock value){value.Text="";AutomationProperties.SetName(value,"");studioTranslationStates.Remove(value);}
                if(element is Button button){button.Content=null;button.Tag=null;AutomationProperties.SetName(button,"");button.Click-=ToggleChecklistTask;button.Click-=DeleteChecklistTask;}
            }
        ChecklistRows.Children.Clear();
    }

    private void HideChecklist()
    {
        if(checklistRevealed)checklistPrivacyEpoch++;
        checklistRevealed=false;
        if(ChecklistEntries is null)return;
        ChecklistEntries.Visibility=Visibility.Collapsed;ChecklistEntries.IsEnabled=false;
        ChecklistInput.IsUndoEnabled=false;ChecklistInput.Clear();
        ClearChecklistRows();ChecklistCount.Text="";ChecklistStatus.Text="";
        ChecklistPrivacy.Content=TranslateStudio("Показать задачи");
        ChecklistHidden.Visibility=Visibility.Visible;
    }

    private void RenderChecklist()
    {
        if(!CanEditChecklist){HideChecklist();return;}
        var list=ChecklistTile!.Checklist!;
        ClearChecklistRows();
        ChecklistPrivacy.Content=TranslateStudio("Скрыть задачи");
        ChecklistHidden.Visibility=Visibility.Collapsed;ChecklistEntries.IsEnabled=true;ChecklistEntries.Visibility=Visibility.Visible;
        ChecklistCount.Text=$"{list.Items.Count(t=>t.Completed)}/{list.Items.Count} · {WidgetChecklist.MaximumItems}";
        ChecklistInput.IsEnabled=ChecklistAdd.IsEnabled=list.Items.Count<WidgetChecklist.MaximumItems;
        foreach(var task in list.Items)
        {
            var row=new DockPanel{Margin=new Thickness(0,0,0,5),LastChildFill=true};
            var remove=new Button{Content=TranslateStudio("Удалить задачу"),Tag=task.Id,Margin=new Thickness(4,0,0,0)};
            var toggle=new Button{Content=TranslateStudio(task.Completed?"Вернуть задачу":"Отметить готовой"),Tag=task.Id};
            remove.Click+=DeleteChecklistTask;toggle.Click+=ToggleChecklistTask;
            DockPanel.SetDock(remove,Dock.Right);DockPanel.SetDock(toggle,Dock.Right);
            row.Children.Add(remove);row.Children.Add(toggle);
            var text=new ChecklistTaskLabel{Text=task.Text,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,6,0)};
            if(task.Completed)text.TextDecorations=TextDecorations.Strikethrough;
            row.Children.Add(text);ChecklistRows.Children.Add(row);
        }
    }

    private void AddChecklistClicked(object sender,RoutedEventArgs e)
    {
        if(!ChecklistAvailable||ChecklistTile is not null||board.Tiles.Length>=WidgetBoardStore.MaxTiles)return;
        var basis=ChecklistDefault();
        var tile=Enumerable.Range(0,WidgetBoardStore.Rows-basis.Height+1)
            .Select(row=>basis with{Row=row}).FirstOrDefault(candidate=>WidgetLayout.Fits(board.Tiles,candidate));
        if(tile is null){WidgetStatus.Text=TranslateStudio("Нет свободного места для списка задач.");return;}
        if(SaveBoard(new(board.Schema,[..board.Tiles,tile]),TranslateStudio("Список задач добавлен. Текст скрыт.")))
        {ClearTemplateUndo();HideChecklist();ChecklistCard.BringIntoView();}
    }

    private bool CheckCurrentTaskBoard()
    {
        try
        {
            if(WidgetStore.Load().Tiles.SequenceEqual(loadedBoard.Tiles))return true;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException){}
        HideChecklist();EditLayout.IsChecked=false;EditLayout.IsEnabled=WidgetSave.IsEnabled=false;RefreshChecklistProtection();
        WidgetStatus.Text=TranslateStudio("Доска изменилась или недоступна. Открой NEXORA заново; запись заблокирована.");
        return false;
    }

    private void ToggleChecklistPrivacy(object sender,RoutedEventArgs e)
    {
        if(checklistRevealed){HideChecklist();return;}
        if(!ChecklistAvailable||ChecklistTile is null||!CheckCurrentTaskBoard())return;
        checklistRevealed=true;ChecklistInput.IsUndoEnabled=false;RenderChecklist();
    }

    private bool SaveChecklist(WidgetChecklist? list)
    {
        if(!CanEditChecklist||list is null||!CheckCurrentTaskBoard())return false;
        var next=new WidgetBoard(board.Schema,board.Tiles.Select(t=>t.Id==ChecklistTileId?t with{Checklist=list}:t).ToArray());
        if(!SaveBoard(next,TranslateStudio("Список задач сохранён локально.")))return false;
        RenderChecklist();return true;
    }

    private void AddChecklistTask(object sender,RoutedEventArgs e)
    {
        if(!CanEditChecklist){HideChecklist();return;}
        var next=ChecklistTile!.Checklist!.Add(ChecklistInput.Text);
        if(next is null){ChecklistStatus.Text=TranslateStudio("Нужна непустая задача до 160 символов; максимум 12 задач.");return;}
        if(SaveChecklist(next)){ChecklistInput.Clear();ChecklistStatus.Text=TranslateStudio("Задача добавлена.");}
    }

    private void ToggleChecklistTask(object sender,RoutedEventArgs e)
    {
        if(!CanEditChecklist||sender is not Button {Tag:Guid id} || !ChecklistRows.Children.OfType<DockPanel>().Any(row=>row.Children.Contains((Button)sender)))return;
        if(SaveChecklist(ChecklistTile!.Checklist!.Toggle(id)))ChecklistStatus.Text=TranslateStudio("Статус задачи обновлён.");
    }

    private void DeleteChecklistTask(object sender,RoutedEventArgs e)
    {
        if(!CanEditChecklist||sender is not Button {Tag:Guid id} || !ChecklistRows.Children.OfType<DockPanel>().Any(row=>row.Children.Contains((Button)sender)))return;
        var before=ChecklistTile!;var epoch=checklistPrivacyEpoch;
        bool confirm=checklistHostedDeleteConsent?.Invoke()??MessageBox.Show(this,TranslateStudio("Удалить выбранную задачу из локального списка?"),
            TranslateStudio("Список задач"),MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
        if(confirm&&CanEditChecklist&&checklistPrivacyEpoch==epoch&&ChecklistTile==before&&SaveChecklist(before.Checklist!.Remove(id)))
            ChecklistStatus.Text=TranslateStudio("Задача удалена.");
    }
}
