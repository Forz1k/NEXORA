using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private sealed record WallCollectionCard(string Name,string Kind,WallpaperEntry? Cover);
    private string[] pendingWallFiles=[];
    private string? collectionEditSource;
    private bool syncingCollectionTiles,stagedImportInFlight;
    private object stagedImportGeneration=new();
    private void RevokeStagedImport()
    {
        stagedImportGeneration=new();
        if(stagedImportInFlight)importCancellation?.Cancel();
        ClearPendingWallFiles();
    }
    private bool StagedScopeIsCurrent(object? expected)=>ReferenceEquals(expected,stagedImportGeneration) &&
        ImportPanel.IsVisible && !safeMode && !readOnly && !preferencesLocked && !desktopSessionLocked && !gaming;
    private void RefreshImportDestinations()
    {
        if(WallImportCollection==null)return;
        string? selected=(WallImportCollection.SelectedItem as ComboBoxItem)?.Tag as string;
        WallImportCollection.Items.Clear();WallImportCollection.Items.Add(new ComboBoxItem{Content=TranslateStudio("Без коллекции")});
        WallImportCollection.SelectedIndex=0;
        foreach(var name in WallpaperCollections.Names(catalogItems,choices)){
            var row=new ComboBoxItem{Content=name,Tag=name};WallImportCollection.Items.Add(row);
            if(name==selected)WallImportCollection.SelectedItem=row;
        }
    }
    private void LeaveStagedImport()
    {
        RevokeStagedImport();
        if(WallImportCollection!=null)WallImportCollection.SelectedIndex=0;
    }

    private void SetWallpaperPageHeading(object tab)
    {
        (string title,string subtitle)=tab==CollectionsTab?("Коллекции обоев","Организация локальной библиотеки."):
            tab==PlaylistTab?("Плейлисты","Настрой порядок и условия смены обоев."):
            tab==AddMedia?("Импорт обоев","Выбор источника и проверка совместимости."):
            tab==StarMedia?("Избранное","Обои, которые ты отметил."):
            ("Обои","Локальная библиотека и назначение по мониторам.");
        PageTitle.Text=TranslateStudio(title);PageSubtitle.Text=TranslateStudio(subtitle);
    }

    private void SyncCollectionCardSelection()
    {
        if(CollectionTiles==null || syncingCollectionTiles) return;
        syncingCollectionTiles=true;
        try { CollectionTiles.SelectedItem=CollectionTiles.Items.OfType<WallCollectionCard>().FirstOrDefault(c=>
            string.Equals(c.Name,SelectedGalleryCollection,StringComparison.OrdinalIgnoreCase)); }
        finally {syncingCollectionTiles=false;}
        CollectionBrowse.IsEnabled=!string.IsNullOrEmpty(SelectedGalleryCollection);
        CollectionRemove.IsEnabled=CanRenameCollection;
    }

    // Labels and thumbnails belong to actual catalog entries; a pristine profile never gains sample content.
    private void RebuildCollectionCards()
    {
        var groups=catalogItems.Where(x=>!Choice(x.Key).Hidden && Choice(x.Key).Collection.Length>0)
            .GroupBy(x=>Choice(x.Key).Collection,StringComparer.OrdinalIgnoreCase)
            .OrderBy(x=>x.Key,StringComparer.CurrentCultureIgnoreCase)
            .Select(g=>new WallCollectionCard(g.Key,g.First().Kind,g.Select(x=>x.Picture).FirstOrDefault(p=>p!=null))).ToArray();
        syncingCollectionTiles=true;
        try { CollectionTiles.ItemsSource=groups; } finally {syncingCollectionTiles=false;}
        CollectionEmpty.Visibility=groups.Length==0?Visibility.Visible:Visibility.Collapsed;
        CollectionCreate.IsEnabled=CanEditReferenceCollection && catalogItems.Any(x=>!Choice(x.Key).Hidden && Choice(x.Key).Collection.Length==0);
        SyncCollectionCardSelection();
        QueueWallpaperStudioThumbnails();
    }

    private bool CanEditReferenceCollection=>!readOnly && !safeMode && !preferencesLocked;
    private void PickCollectionTile(object sender,SelectionChangedEventArgs e)
    {
        if(syncingCollectionTiles || CollectionTiles.SelectedItem is not WallCollectionCard card) return;
        var option=GalleryCollection.Items.OfType<ComboBoxItem>().FirstOrDefault(x=>string.Equals(x.Tag as string,card.Name,StringComparison.OrdinalIgnoreCase));
        if(option!=null) GalleryCollection.SelectedItem=option;
    }

    private void OpenCollectionInGallery(object sender,RoutedEventArgs e)
    {
        if(!string.IsNullOrEmpty(SelectedGalleryCollection)) GalleryTab(AllMedia,e);
    }
    private void BeginCollectionCreate(object sender,RoutedEventArgs e)=>BeginCollectionEdit(null);
    private void BeginCollectionRemove(object sender,RoutedEventArgs e)
    {
        if(SelectedGalleryCollection is {Length:>0} name) BeginCollectionEdit(name);
    }
    private void BeginCollectionEdit(string? source)
    {
        if(!CanEditReferenceCollection)return;
        ClearCollectionRename();
        collectionEditSource=source;
        var eligible=catalogItems.Where(x=>!Choice(x.Key).Hidden && string.Equals(Choice(x.Key).Collection,source??"",StringComparison.OrdinalIgnoreCase))
            .OrderBy(x=>x.Title,StringComparer.CurrentCultureIgnoreCase).ToArray();
        CollectionMember.ItemsSource=eligible;CollectionMember.SelectedIndex=eligible.Length>0?0:-1;
        CollectionEditHint.Text=TranslateStudio(source==null?"Выбери первые обои и назови коллекцию.":"Выбери обои для исключения. Сам файл останется в библиотеке.");
        CollectionDraftName.Text="";CollectionDraftName.Visibility=source==null?Visibility.Visible:Visibility.Collapsed;
        CollectionStatus.Text="";CollectionEdit.Visibility=Visibility.Visible;CollectionMember.Focus();
    }
    private void CloseCollectionEdit()
    {
        if(CollectionEdit==null)return;
        CollectionEdit.Visibility=Visibility.Collapsed;CollectionMember.ItemsSource=null;
        CollectionDraftName.Clear();collectionEditSource=null;
    }
    private void CancelCollectionEdit(object sender,RoutedEventArgs e){CloseCollectionEdit();CollectionTiles.Focus();}
    private void CommitCollectionEdit(object sender,RoutedEventArgs e)
    {
        if(!CanEditReferenceCollection || !CollectionEdit.IsVisible || CollectionMember.SelectedItem is not StudioItem item ||
            !catalogItems.Contains(item) || Choice(item.Key).Hidden)return;
        string name="";
        if(collectionEditSource==null && (!WallpaperCollections.TryNormalize(CollectionDraftName.Text,out name) || name.Length==0 ||
            choices.Values.Any(x=>string.Equals(x.Collection,name,StringComparison.OrdinalIgnoreCase))))
        {CollectionStatus.Text=TranslateStudio("Укажи новое свободное название коллекции.");return;}
        if(!string.Equals(Choice(item.Key).Collection,collectionEditSource??"",StringComparison.OrdinalIgnoreCase))return;
        var next=new Dictionary<string,StudioChoice>(choices){[item.Key]=Choice(item.Key) with {Collection=name}};
        CommitChoices(next);
        if(!ReferenceEquals(choices,next)){CollectionStatus.Text=BackgroundStatus.Text;return;}
        string? selected=name.Length>0?name:collectionEditSource;
        CloseCollectionEdit();RefreshGalleryCollections(selected);FilterGallery();CollectionTiles.Focus();
    }

    private bool MayStageWallFiles=>!safeMode && !readOnly && !preferencesLocked && !desktopSessionLocked && !gaming && !importInProgress && importCancellation==null;
    private void StagePendingWallFiles(string[] files)
    {
        ClearPendingWallFiles();
        if(!MayStageWallFiles || files.Length==0)return;
        if(files.Length>MaxPngsPerImport){WallImportSummary.Text=TranslateStudio("До 96 файлов за раз.");return;}
        pendingWallFiles=(string[])files.Clone(); // ephemeral, not logged or persisted
        WallImportSummary.Text=TranslateStudio("Выбрано файлов")+": "+files.Length;
        CommitWallFiles.IsEnabled=ClearWallFiles.IsEnabled=true;
    }
    private void PickPendingWallFiles(object sender,RoutedEventArgs e)
    {
        if(!MayStageWallFiles)return;
        var picker=new OpenFileDialog{Filter="PNG, JPEG, BMP, WebP, GIF, MP4|*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.gif;*.mp4",
            CheckFileExists=true,Multiselect=true,DereferenceLinks=false,AddToRecent=false};
        if(picker.ShowDialog(this)==true) StagePendingWallFiles(picker.FileNames);
    }
    private void ClearPendingWallFiles()
    {
        pendingWallFiles=[];
        if(WallImportSummary==null)return;
        WallImportSummary.Text=TranslateStudio("Формат и размер проверяются до добавления в библиотеку.");
        CommitWallFiles.IsEnabled=ClearWallFiles.IsEnabled=false;
        StageWallFiles.IsEnabled=MayStageWallFiles;
    }
    private void ClearPendingWallAction(object sender,RoutedEventArgs e)=>ClearPendingWallFiles();
    private async void CommitPendingWallFiles(object sender,RoutedEventArgs e)
    {
        if(!ImportPanel.IsVisible || !MayStageWallFiles || pendingWallFiles.Length==0)return;
        var paths=pendingWallFiles;
        string? destination=(WallImportCollection.SelectedItem as ComboBoxItem)?.Tag as string;
        ClearPendingWallFiles();StageWallFiles.IsEnabled=WallImportCollection.IsEnabled=false;stagedImportInFlight=true;
        try{await ImportGalleryFilesAsync(paths,destination,stagedImportGeneration);}
        finally{stagedImportInFlight=false;StageWallFiles.IsEnabled=WallImportCollection.IsEnabled=MayStageWallFiles;}
    }
}
