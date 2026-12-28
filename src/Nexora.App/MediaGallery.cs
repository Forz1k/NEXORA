using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Nexora.Core;
using Forms = System.Windows.Forms;

namespace Nexora.App;

public partial class MainWindow
{
    private sealed record GalleryCard(StudioItem Item, string Mark, bool CanFavorite=false)
    {
        public string Title => Item.Title;
        public string Kind => Item.Kind;
        public string Size => Item.Bytes < 1048576 ? $"{Item.Bytes/1024d:0.#} KiB" : $"{Item.Bytes/1048576d:0.##} MiB";
        public bool IsActive => Mark.Contains('●');
        public bool IsFavorite => Mark.Contains('★');
        public string FavoriteGlyph => IsFavorite ? "♥" : "♡";
        public string Metadata => $"{Kind}   ·   {Size}";
    }

    private StudioLibrary Catalog => new(store.DirectoryPath);
    private Dictionary<string, StudioChoice> choices = [];
    private StudioItem[] catalogItems = [];
    private bool starsOnly, galleryLoading, editingMedia, preferencesLocked;
    private int mediaVersion;
    private bool narrowGallery, narrowInspectorOpen, wideInspectorHidden;
    private double? wideInspectorWidth; // null: responsive default; retain any explicit splitter choice
    private StudioItem? SelectedMedia => (MediaGrid.SelectedItem as GalleryCard)?.Item;
    private StudioChoice Choice(string key) => choices.GetValueOrDefault(key) ?? new();
    private string ScreenName => (GalleryScreen.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
    private string FitKey(StudioItem item) => item.Key + "|" + ScreenName;
    private Stretch MediaStretch => MediaFit.SelectedIndex switch { 1 => Stretch.Uniform, 2 => Stretch.Fill, _ => Stretch.UniformToFill };

    private void FitGallery()
    {
        if (GalleryWorkspace == null) return;
        GalleryWorkspace.Height = Math.Max(550, StudioClientHeight - 215);
        ResizeGallery(null!, null!);
    }

    private void ResizeGallery(object sender, SizeChangedEventArgs e)
    {
        if (GalleryBody == null || GalleryWorkspace.ActualWidth == 0) return;
        double width = GalleryWorkspace.ActualWidth;
        int columns = Math.Clamp((int)(width/165),1,6);
        CollectionTiles.Tag = Math.Max(62,(width-48)/columns);
        bool stackPlaylist=width<780;
        Grid.SetRow(PlaylistPlaybackCard,stackPlaylist?1:0);
        Grid.SetColumn(PlaylistPlaybackCard,stackPlaylist?0:2);
        PlaylistLayout.ColumnDefinitions[1].Width=new GridLength(stackPlaylist?0:14);
        PlaylistLayout.ColumnDefinitions[2].Width=new GridLength(stackPlaylist?0:1,stackPlaylist?GridUnitType.Pixel:GridUnitType.Star);
        PlaylistPlaybackCard.Margin=new Thickness(0,stackPlaylist?12:0,0,0);
        InspectorToggle.Visibility=GalleryBody.Visibility;
        bool narrow = width < 660;
        if (narrow != narrowGallery) narrowInspectorOpen = false;
        narrowGallery = narrow;
        bool hide = narrow ? !narrowInspectorOpen : wideInspectorHidden;
        bool wasVisible = Inspector.Visibility == Visibility.Visible;
        // The small hosted client and normal small windows retain a usable above-fold primary action.
        // Keep the 179 DIP reference-size preview; never compress the actual image or hide the action.
        GalleryPreviewFrame.Height=StudioClientHeight<785 || width<930 ? 102 : 179;
        GalleryLeft.Visibility = narrow && !hide ? Visibility.Collapsed : Visibility.Visible;
        var col = GalleryBody.ColumnDefinitions[2];
        // Keep the full monitor identifier and fit value readable next to their labels.
        // Narrow single-pane mode still uses the entire viewport.
        const double inspectorMinimum = 310;
        col.MinWidth = hide || narrow ? 0 : inspectorMinimum;
        col.MaxWidth = hide ? 0 : narrow ? double.PositiveInfinity : Math.Min(440, width - 305);
        col.Width = hide ? new GridLength(0) : narrow ? new GridLength(1, GridUnitType.Star) :
            new GridLength(Math.Clamp(wideInspectorWidth ?? (width-14)/3.1, inspectorMinimum, col.MaxWidth));
        GalleryBody.ColumnDefinitions[0].Width = new GridLength(narrow && !hide ? 0 : 1, GridUnitType.Star);
        GalleryBody.ColumnDefinitions[1].Width = new GridLength(hide || narrow ? 0 : 14);
        InspectorSplitter.Visibility = hide || narrow ? Visibility.Collapsed : Visibility.Visible;
        bool library = GalleryBody.Visibility == Visibility.Visible;
        bool stack = width < 800;
        Grid.SetColumn(FilterStrip,stack ? 0 : 1);
        Grid.SetRow(FilterStrip,stack ? 1 : 0);
        FilterStrip.Margin = new Thickness(0,stack ? 8 : 0,0,0);
        MediaType.Width = stack ? 136 : 195;
        MediaSort.Width = 117;
        Inspector.Width = Math.Max(0,hide ? 0 : narrow ? width : col.Width.Value);

        // A genuine ultra-narrow client still uses every original picker and handler.
        foreach(var picker in new[]{GalleryScreen,MediaFit})
            if(picker.Parent is DockPanel row&&row.Children[0] is TextBlock heading){
                bool stackLabels=StudioClientWidth<560;DockPanel.SetDock(heading,stackLabels?Dock.Top:Dock.Left);
                heading.Margin=stackLabels?new Thickness(0,0,0,6):new Thickness(0,0,8,0);
                picker.HorizontalAlignment=stackLabels?HorizontalAlignment.Left:HorizontalAlignment.Right;
            }
        ApplyMedia.Margin = new Thickness(0);
        GalleryLeft.Margin = new Thickness(0,0,-12,0);
        Inspector.Visibility = hide || !library ? Visibility.Collapsed : Visibility.Visible;
        InspectorToggle.Content = TranslateStudio(narrow && !hide ? "Назад к обоям" :
            hide ? "Показать параметры" : "Скрыть параметры");
        if (hide && wasVisible && AnimateMedia != null)
        {
            PauseGif();
            PauseVideo();
            AnimateMedia.Content = TranslateStudio("Просмотр");
        }
    }

    private void InspectNarrowTile(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (narrowGallery && !narrowInspectorOpen && e.OriginalSource is DependencyObject node &&
            ItemsControl.ContainerFromElement(MediaGrid, node) is ListBoxItem { IsSelected: true })
            OpenInspector(sender, e);
    }

    private void PickContextTile(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject node && ItemsControl.ContainerFromElement(MediaGrid, node) is ListBoxItem tile)
            tile.IsSelected = true;
        else e.Handled = true;
    }

    private void OpenInspector(object sender, RoutedEventArgs e)
    {
        if (narrowGallery) narrowInspectorOpen = true;
        else wideInspectorHidden = false;
        ResizeGallery(null!, null!);
        if (narrowGallery) InspectorToggle.Focus();
    }

    private void ResetGallerySettings(object sender, RoutedEventArgs e)
    {
        if (SelectedMedia is not { } item || ScreenName.Length == 0) return;
        SaveChoice(FitKey(item), new());
        UpdateMediaControls();
    }

    private void ToggleInspector(object sender, RoutedEventArgs e)
    {
        if (ImportPanel.IsVisible)
        {
            GalleryTab(AllMedia, e);
            OpenInspector(sender, e);
        }
        else if (narrowGallery && narrowInspectorOpen) ReturnToGallery();
        else if (narrowGallery || wideInspectorHidden) OpenInspector(sender, e);
        else
        {
            wideInspectorHidden = true;
            ResizeGallery(null!, null!);
        }
    }

    private void InspectSelectedMediaKey(object sender, KeyEventArgs e)
    {
        if ((e.Key is Key.Up or Key.Down) && Keyboard.Modifiers == ModifierKeys.None &&
            FindGalleryGrid(MediaGrid) is { } grid && MediaGrid.Items.Count > 0)
        {
            int index = MediaGrid.SelectedIndex;
            int destination = index < 0 ? 0 : Math.Clamp(index + (e.Key == Key.Up ? -grid.Columns : grid.Columns), 0, MediaGrid.Items.Count - 1);
            MediaGrid.SelectedIndex = destination;
            MediaGrid.ScrollIntoView(MediaGrid.Items[destination]);
            if (MediaGrid.IsKeyboardFocusWithin &&
                MediaGrid.ItemContainerGenerator.ContainerFromIndex(destination) is ListBoxItem next) next.Focus();
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Enter || !narrowGallery || narrowInspectorOpen || SelectedMedia == null) return;
        e.Handled = true;
        OpenInspector(sender, e);
    }

    private void InspectorEscape(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || !narrowGallery || !narrowInspectorOpen) return;
        e.Handled = true;
        ReturnToGallery();
    }

    private void ReturnToGallery()
    {
        narrowInspectorOpen = false;
        ResizeGallery(null!, null!);
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!MediaGrid.IsVisible || narrowInspectorOpen) return;
            if (MediaGrid.SelectedItem is { } selected)
            {
                MediaGrid.ScrollIntoView(selected);
                MediaGrid.UpdateLayout();
                if (MediaGrid.ItemContainerGenerator.ContainerFromItem(selected) is ListBoxItem row && row.Focus()) return;
            }
            MediaGrid.Focus();
        }), DispatcherPriority.Loaded);
    }

    private void SaveInspectorDrag(object sender, DragCompletedEventArgs e)
    {
        if (!e.Canceled) SaveInspectorWidth();
    }

    private void SaveInspectorKey(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right) SaveInspectorWidth();
    }

    private void SaveInspectorWidth()
    {
        if (narrowGallery || wideInspectorHidden || !Inspector.IsVisible) return;
        var width = GalleryBody.ColumnDefinitions[2].Width;
        if (width.IsAbsolute && width.Value is >= 225 and <= 440) { wideInspectorWidth = width.Value; ResizeGallery(null!,null!); }
    }

    public sealed record GalleryTileSize(double Width, double Height, double RowHeight);

    private void ResizeTiles(object sender, RoutedEventArgs e)
    {
        if (ThumbSize == null || MediaGrid == null) return;
        // Reserve the scrollbar even for a short gallery: vertically overflowing six large
        // covers can otherwise measure at a two-column width but wrap into a single column.
        double space = Math.Max(115, GalleryLeft.ActualWidth - Math.Max(19,SystemParameters.VerticalScrollBarWidth+2));
        // The middle of the existing density slider denotes the default layout. A larger
        // physical viewport shows larger covers, not seven postage stamps. Manual zoom remains relative.
        bool compactBeside = StudioClientWidth is >= 900 and < 1200 && !narrowGallery &&
            Inspector.Visibility == Visibility.Visible;
        double defaultWidth = StudioClientWidth >= 1200 ? Math.Clamp(space / 3.0, 212, 355) :
            compactBeside ? Math.Clamp(space / 2.0, 185, 285) : 165;
        double targetWidth = defaultWidth * ThumbSize.Value / 165.0;
        double width = Math.Floor(space / Math.Clamp(Math.Round(space / targetWidth), 1, 7));
        var height = Math.Max(66, (width - 17) * (StudioClientWidth >= 1200 || compactBeside ? .617 : .6));
        var dimensions = new GalleryTileSize(width, height, height + 70);
        if (!Equals(MediaGrid.Tag, dimensions)) MediaGrid.Tag = dimensions;
        QueueWallpaperStudioThumbnails();
    }

    private void RoundTile(object sender, SizeChangedEventArgs e)
    {
        if (sender is FrameworkElement image)
        {
            var radius=image is Border b ? b.CornerRadius.TopLeft : 7;
            image.Clip = new RectangleGeometry(new Rect(e.NewSize),radius,radius);
        }
    }

    private void ShowStillReview(object sender, RoutedEventArgs e)
    {
        if (SelectedMedia?.Kind != "PNG" || MediaStill.Source is null || !ReviewImage.IsEnabled) return;
        RefreshWorkspaceSnapshot();
        LayoutStillSurface(GalleryWorkspace.ActualWidth);
        StillReview.Visibility = Visibility.Visible;
        GalleryWorkspace.Visibility = Visibility.Collapsed;
        PageTitle.Text = TranslateStudio("Предпросмотр обоев");
        PageSubtitle.Text = TranslateStudio("Проверка выбранного дисплея перед применением.");
        PageScroll.ScrollToTop();
        StillGuides.Content=PreviewSnapshot();

        ChangeStillGuides(this,new RoutedEventArgs());StillMonitorHeading.Focus();PageScroll.ScrollToTop();
    }

    private void LayoutStillSurface(double width)
    {
        FullPreviewFrame.Height=Math.Clamp((width-38)/1.8,205,810);

    }

    private void ChangeStillGuides(object sender,RoutedEventArgs e)
    {
        if(StillGuideLayer!=null)StillGuideLayer.Visibility=StillGuideToggle?.IsChecked==true?Visibility.Visible:Visibility.Collapsed;
    }

    private void OpenStillApplySettings(object sender,RoutedEventArgs e)
    {
        if(!StillReview.IsVisible)return;
        HideStillReview(sender,e);UpdateLayout();
        if(narrowGallery)narrowInspectorOpen=true;else wideInspectorHidden=false;
        ResizeGallery(null!,null!);UpdateLayout();
        GalleryScreen.BringIntoView();GalleryScreen.Focus(); // just review the target; never apply from the preview
    }

    private void HideStillReview(object sender, RoutedEventArgs e)
    {
        StillReview.Visibility = Visibility.Collapsed;
        GalleryWorkspace.Visibility = Visibility.Visible;
        PageTitle.Text = TranslateStudio("Обои");
        PageSubtitle.Text = TranslateStudio("Локальная библиотека и назначение по мониторам.");
        ReviewImage.Focus();
    }

    private void StillReviewKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Escape) return;
        HideStillReview(sender,e);
        e.Handled = true;
    }

    private void GalleryTab(object sender, RoutedEventArgs e)
    {
        bool importing = sender == AddMedia;
        bool viewingPlaylists = sender == PlaylistTab;
        bool collections = sender == CollectionsTab;
        if(importing && ImportPanel.Visibility!=Visibility.Visible && !importInProgress && importCancellation==null) ProjectReport.Text="";
        if(!importing)LeaveStagedImport();else if(!stagedImportInFlight)RefreshImportDestinations();
        if(!collections) CloseCollectionEdit();
        SetWallpaperPageHeading(sender);
        ImportPanel.Visibility = importing ? Visibility.Visible : Visibility.Collapsed;
        PlaylistPanel.Visibility = viewingPlaylists ? Visibility.Visible : Visibility.Collapsed;
        GalleryBody.Visibility = importing || viewingPlaylists || collections ? Visibility.Collapsed : Visibility.Visible;
        CollectionTools.Visibility = sender == CollectionsTab ? Visibility.Visible : Visibility.Collapsed;
        MediaTools.Visibility = GalleryBody.Visibility;
        RefreshWallpaperBarVisibility();
        foreach (var button in new[] { AllMedia, CollectionsTab, StarMedia, AddMedia, PlaylistTab })
        {
            button.SetResourceReference(ForegroundProperty, sender == button ? "Ink" : "Muted");

            if(sender==button) button.SetResourceReference(BorderBrushProperty,"Accent"); else button.BorderBrush=Brushes.Transparent;
            button.FontWeight = sender == button ? FontWeights.SemiBold : FontWeights.Normal;
        }
        ResizeGallery(null!,null!);
        if (collections) RebuildCollectionCards();
        if (importing || viewingPlaylists || collections) { ++mediaVersion; ClearGif(); ClearVideo(); AnimateMedia.Content = TranslateStudio("Просмотр"); return; }
        starsOnly = sender == StarMedia;
        if (narrowGallery) { narrowInspectorOpen = false; ResizeGallery(null!, null!); }
        FilterGallery();
    }

    private void LoadGallery()
    {
        FitGallery();
        if (safeMode) { EmptyMedia.Text = "Безопасный режим"; return; }
        RefreshGalleryScreens();
        try
        {
            catalogItems = Catalog.List(cachedWallpaperEntries, Projects.List());
            choices = Catalog.ReadChoices();
            preferencesLocked = false;
        }
        catch (Exception ex) when (IsWallpaperError(ex) || ex is System.Text.Json.JsonException)
        {
            preferencesLocked = true; RevokeStagedImport();
            BackgroundStatus.Text = "Не удалось прочитать библиотеку. Настройки защищены от записи.";
        }
        ResizeGallery(null!, null!);
        RefreshGalleryCollections();
        FilterGallery();
    }

    private string? preferredGalleryDisplay;
    private void RefreshGalleryScreens()
    {
        string selected = ScreenName;
        string? intended = preferredGalleryDisplay ?? (selected.Length > 0 ? selected : null);
        editingMedia = true;
        GalleryScreen.Items.Clear();
        int i = 0;
        foreach (var s in Forms.Screen.AllScreens.OrderByDescending(x => x.Primary))
        {
            var row = new ComboBoxItem { Tag = s.DeviceName, Content = $"{++i}   ·   {s.Bounds.Width} × {s.Bounds.Height}", ToolTip = s.DeviceName };
            GalleryScreen.Items.Add(row);
            if (s.DeviceName == intended || (intended == null && s.Primary)) GalleryScreen.SelectedItem = row;
        }
        if (GalleryScreen.SelectedIndex < 0 && intended == null && GalleryScreen.Items.Count > 0) GalleryScreen.SelectedIndex = 0;
        // An unplugged target must not silently redirect a future Apply to the primary screen.
        if (GalleryScreen.SelectedIndex < 0 && intended != null)
            BackgroundStatus.Text = TranslateStudio("Выбранный монитор отключён. Подключи его или выбери другой.");
        editingMedia = false;
        if (selected != ScreenName && ScreenName.Length > 0) ChangeScreen(this, new RoutedEventArgs());
        else UpdateMediaControls();
    }

    private bool rebuildingCollections;
    private string? SelectedGalleryCollection => (GalleryCollection?.SelectedItem as ComboBoxItem)?.Tag as string;
    private bool CanRenameCollection => !readOnly && !safeMode && !preferencesLocked &&
        SelectedGalleryCollection is { Length: > 0 };

    private void CollectionFilterChanged(object sender, RoutedEventArgs e)
    {
        if (!rebuildingCollections && GalleryCollection?.IsLoaded == true)
        {
            ClearCollectionRename();
            CloseCollectionEdit();
            SyncCollectionCardSelection();
            MediaFilter(sender, e);
        }
    }

    private void RefreshGalleryCollections(string? selectedName = null)
    {
        if (GalleryCollection == null) return;
        var current = selectedName ?? SelectedGalleryCollection ?? "";
        var names = WallpaperCollections.Names(catalogItems, choices);
        rebuildingCollections = true;
        try
        {
            GalleryCollection.Items.Clear();
            GalleryCollection.Items.Add(new ComboBoxItem { Content = TranslateStudio("Все коллекции"), Tag = "" });
            GalleryCollection.SelectedIndex = 0;
            foreach (var name in names)
            {
                var row = new ComboBoxItem { Content = name, Tag = name };
                GalleryCollection.Items.Add(row);
                if (string.Equals(name, current, StringComparison.OrdinalIgnoreCase)) GalleryCollection.SelectedItem = row;
            }
        }
        finally { rebuildingCollections = false; }
        ClearCollectionRename();
        if (CollectionTools.Visibility==Visibility.Visible) RebuildCollectionCards();
    }

    private void ClearCollectionRename()
    {
        if (OpenCollectionRename == null || CollectionRenameEditor == null) return;
        CollectionRenameEditor.Visibility = Visibility.Collapsed;
        CollectionRenameError.Text = "";
        OpenCollectionRename.IsEnabled = CanRenameCollection;
    }

    private void ShowCollectionRename(object sender, RoutedEventArgs e)
    {
        if (!CanRenameCollection) return;
        CloseCollectionEdit();
        CollectionRenameName.Text = SelectedGalleryCollection!;
        CollectionRenameError.Text = "";
        CollectionRenameEditor.Visibility = Visibility.Visible;
        CollectionRenameName.Focus();
        CollectionRenameName.SelectAll();
    }

    private void CancelCollectionRename(object sender, RoutedEventArgs e)
    {
        ClearCollectionRename();
        OpenCollectionRename.Focus();
    }

    private void CollectionRenameKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; RenameCollection(sender, e); }
        else if (e.Key == Key.Escape) { e.Handled = true; CancelCollectionRename(sender, e); }
    }

    private void RenameCollection(object sender, RoutedEventArgs e)
    {
        if (!CanRenameCollection || CollectionRenameEditor.Visibility != Visibility.Visible ||
            SelectedGalleryCollection is not { } current) return;
        try
        {
            var next = WallpaperCollections.Rename(choices, current, CollectionRenameName.Text, out string renamed);
            if (next is null)
            {
                CollectionRenameError.Text = TranslateStudio("Укажи новое свободное название коллекции.");
                return;
            }
            if (!Catalog.TrySaveChoices(choices, next))
            {
                CollectionRenameError.Text = TranslateStudio("Библиотека изменилась вне Studio. Открой её заново.");
                return;
            }
            choices = next;
            RefreshGalleryCollections(renamed);
            FilterGallery();
            if (SelectedMedia is { } item) MediaCollectionName.Text = Choice(item.Key).Collection;
            OpenCollectionRename.Focus();
        }
        catch (Exception ex) when (IsWallpaperError(ex) || ex is System.Text.Json.JsonException)
        {
            CollectionRenameError.Text = TranslateStudio("Не удалось переименовать коллекцию.");
        }
    }

    private void AssignGalleryCollection(object sender, RoutedEventArgs e)
    {
        if (SelectedMedia is not { } item || readOnly || safeMode || preferencesLocked) return;
        if (!WallpaperCollections.TryNormalize(MediaCollectionName.Text, out string name))
        {
            BackgroundStatus.Text = TranslateStudio("Название: до 32 букв, цифр, пробелов, дефисов или подчёркиваний.");
            return;
        }
        SaveChoice(item.Key, Choice(item.Key) with { Collection = name });
        if (Choice(item.Key).Collection != name) return;
        RefreshGalleryCollections();
        FilterGallery();
    }

    private void MediaFilter(object sender, RoutedEventArgs e)
    {
        if (MediaGrid == null || MediaCount == null || EmptyMedia == null) return;
        FilterGallery();
    }

    private System.Collections.ObjectModel.ObservableCollection<GalleryCard> galleryRows = [];

    private void FilterGallery()
    {
        string? key = SelectedMedia?.Key;
        MediaGrid.ContextMenu.IsEnabled = !safeMode && !readOnly;
        MediaHint.Visibility = MediaQuery.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        string? kind = MediaType.SelectedIndex > 0 ? (MediaType.SelectedItem as ComboBoxItem)?.Content.ToString() : null;
        string? collection = (GalleryCollection.SelectedItem as ComboBoxItem)?.Tag as string;
        var visible = catalogItems.Where(x => !Choice(x.Key).Hidden && (!starsOnly || Choice(x.Key).Favorite) &&
            (kind == null || kind == x.Kind) && WallpaperCollections.Includes(x, Choice(x.Key), collection, MediaQuery.Text));
        var sorted = MediaSort.SelectedIndex switch
        {
            1 => visible.OrderByDescending(x => x.Bytes),
            2 => visible.OrderBy(x => x.Kind).ThenBy(x => x.Title),
            _ => visible.OrderBy(x => x.Title, StringComparer.CurrentCultureIgnoreCase)
        };
        var activeKeys = wallpaperSessions.Snapshot().Select(pair => pair.Value.Key).OfType<string>().ToHashSet();
        var cards = sorted.Select(x => new GalleryCard(x, (activeKeys.Contains(x.Key) ? "● " : "") + (Choice(x.Key).Favorite ? "★" : ""), !readOnly && !safeMode && !preferencesLocked)).ToArray();
        galleryLoading = true;
        MediaGrid.ItemsSource ??= galleryRows;
        // A large reordering uses one reset instead of thousands of observable Move events.
        bool bulk = Math.Max(cards.Length, galleryRows.Count) > 128 &&
            (cards.Length != galleryRows.Count || cards.Where((card, i) => card.Item.Key != galleryRows[i].Item.Key).Take(9).Count() > 8);
        var previousTile = MediaGrid.SelectedItem is { } selected ? MediaGrid.ItemContainerGenerator.ContainerFromItem(selected) as ListBoxItem : null;
        bool reveal = bulk && previousTile != null && FindWallpaperStudioViewport(MediaGrid) is { } viewport &&
            WallpaperStudioTileInView(previousTile, viewport);
        if (bulk)
        {
            galleryRows = new System.Collections.ObjectModel.ObservableCollection<GalleryCard>(cards);
            MediaGrid.ItemsSource = galleryRows;
        }
        else ReconcileGalleryRows(cards);
        MediaGrid.SelectedItem = galleryRows.FirstOrDefault(c => c.Item.Key == key) ?? galleryRows.FirstOrDefault();
        if (reveal && MediaGrid.SelectedItem is GalleryCard restored && restored.Item.Key == key) MediaGrid.ScrollIntoView(restored);
        galleryLoading = false;
        EmptyMedia.Visibility = cards.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyMedia.Text = TranslateStudio(catalogItems.Length == 0 ? "Перетащи сюда обои или добавь файлы с диска" : "Нет подходящих обоев");
        MediaCount.Text = $"{TranslateStudio("Обои")}   {cards.Length} / {catalogItems.Length}";
        ResizeTiles(null!, null!);
        if (key != SelectedMedia?.Key || key == null || (GalleryBody.Visibility==Visibility.Visible && SelectedMedia?.Picture!=null && MediaStill.Source==null) || (SelectedMedia?.Video != null && videoPreview == null && !videoOpening) || (SelectedMedia?.Animation != null && gifClip == null)) ShowGallerySelection();
        else UpdateMediaControls();
        QueueWallpaperStudioThumbnails();
    }

    private void ReconcileGalleryRows(GalleryCard[] cards)
    {
        var keys = cards.Select(c => c.Item.Key).ToHashSet();
        for (int i = galleryRows.Count - 1; i >= 0; i--)
            if (!keys.Contains(galleryRows[i].Item.Key)) galleryRows.RemoveAt(i);
        for (int i = 0; i < cards.Length; i++)
        {
            if (i == galleryRows.Count) { galleryRows.Add(cards[i]); continue; }
            if (galleryRows[i].Item.Key != cards[i].Item.Key)
            {
                int found = i + 1;
                while (found < galleryRows.Count && galleryRows[found].Item.Key != cards[i].Item.Key) found++;
                if (found < galleryRows.Count) galleryRows.Move(found, i);
                else galleryRows.Insert(i, cards[i]);
            }
            if (galleryRows[i] != cards[i]) galleryRows[i] = cards[i];
        }
    }

    private void SelectMedia(object sender, SelectionChangedEventArgs e)
    {
        if (galleryLoading) return;
        ShowGallerySelection();
    }

    private async void ShowGallerySelection()
    {
        int version = ++mediaVersion;
        ClearGif();
        ClearVideo();
        ReviewImage.IsEnabled = false;
        MediaStill.Source = null;
        UpdateMediaControls();
        AnimateMedia.Content = TranslateStudio("Просмотр");
        var item = SelectedMedia;
        MediaTitle.Text = item?.Title ?? TranslateStudio("Выбери обои");
        MediaDetails.Text = item?.Description ?? "";
        MediaCollectionName.Text = item == null ? "" : Choice(item.Key).Collection;
        string size = item == null ? "" : item.Bytes < 1048576 ? $"{item.Bytes / 1024d:0.#} KiB" : $"{item.Bytes / 1048576d:0.##} MiB";
        MediaInfo.Text = item == null ? "" : $"{item.Kind}   ·   {size}   {item.Author}";
        if (item == null || GalleryBody.Visibility!=Visibility.Visible) return;
        try
        {
            var library = WallLibrary;
            await previewGate.WaitAsync();
            try
            {
                if (version != mediaVersion || WallpaperPage.Visibility != Visibility.Visible || GalleryBody.Visibility!=Visibility.Visible) return;
                if (item.Picture != null)
                {
                    var result = await Task.Run(() =>
                    {
                        var png = library.Read(item.Picture);
                        return (Image: DecodeWallpaper(png), png.Width, png.Height);
                    });
                    if (version == mediaVersion)
                    {
                        MediaStill.Source = result.Image;
                        ReviewImage.IsEnabled = result.Image != null && item.Kind == "PNG";
                        MediaInfo.Text += $"   ·   {result.Width} × {result.Height}";
                    }
                }
                else if (item.Animation != null && !gaming)
                {
                    var clip = await Task.Run(() => DecodeGif(StudioLibrary.ReadAnimation(item.Animation)));
                    if (version != mediaVersion || gaming || !WallpaperPage.IsVisible || GalleryBody.Visibility!=Visibility.Visible) return;
                    gifClip = clip;
                    gifElapsed.Reset();
                    GifSurface.Source = clip.Frames[0];
                    GifPlay.IsEnabled = clip.Frames.Length > 1;
                }
                else if (item.Video != null && !gaming)
                {
                    galleryLoading = true;
                    ProjectVideos.SelectedItem = item.Video;
                    galleryLoading = false;
                    await LoadVideo(item.Video.Path);
                    if (version == mediaVersion && videoPreview == null) MediaDetails.Text = VideoStatus.Text;
                }
                if (version == mediaVersion) UpdateMediaControls();
            }
            finally { previewGate.Release(); }
        }
        catch (Exception ex) when (IsWallpaperError(ex) || ex is System.Runtime.InteropServices.ExternalException)
        {
            if (version == mediaVersion) MediaDetails.Text = TranslateStudio("Файл повреждён или недоступен");
        }
    }

    private void UpdateMediaControls()
    {
        if (MediaSpeed == null || StopDesktopVideo == null || PauseDesktop == null || GalleryScreen == null) return;
        var item = SelectedMedia;
        editingMedia = true;
        var choice = item == null ? new StudioChoice() : Choice(FitKey(item));
        MediaFit.SelectedIndex = choice.Fit;
        MediaSpeed.Value = choice.Speed;
        MarkFavorite.Content = item != null && Choice(item.Key).Favorite ? "★" : "☆";
        MarkFavorite.IsEnabled = HideMedia.IsEnabled = item != null && !readOnly && !safeMode && !preferencesLocked;
        SaveMediaCollection.IsEnabled = MediaCollectionName.IsEnabled = MarkFavorite.IsEnabled;
        SpeedPanel.Visibility = item?.Video != null ? Visibility.Visible : Visibility.Collapsed;
        AnimateMedia.Visibility = item?.Video != null || item?.Animation != null ? Visibility.Visible : Visibility.Collapsed;
        RefreshWallpaperSessionControls();
        PrepareWindowsLayer.IsEnabled = desktopAllowed && !gaming && !desktopSessionLocked && shellPreparation is null &&
            ScreenName.Length > 0 && wallpaperSessions.Snapshot().Length == 0;
        ApplyMedia.IsEnabled = CanStartWallpaper && item != null &&
            (item.Video == null || (!videoOpening && videoPreview != null));
        ApplyMedia.ToolTip = desktopAllowed ? TranslateStudio("После остановки NEXORA обновит ту же картинку Windows, если фон не менялся.") :
            TranslateStudio("Доступно в обычном сеансе Windows 10 22H2");
        MediaFit.IsEnabled = MediaSpeed.IsEnabled = MarkFavorite.IsEnabled && ScreenName.Length > 0;
        RefreshQualityControls(item, choice);
        RenderPlaylistControls();
        editingMedia = false;
        PreviewFit();
    }

    private void PreviewFit()
    {
        MediaStill.Stretch = GifSurface.Stretch = MediaStretch;
        if (videoPreview != null) { videoPreview.Stretch = MediaStretch; videoPreview.SpeedRatio = MediaSpeed.Value; }
    }

    private void ChangeScreen(object sender, RoutedEventArgs e)
    {
        if (editingMedia || BackgroundStatus == null) return;
        if (ScreenName.Length != 0) preferredGalleryDisplay = ScreenName;
        BackgroundStatus.Text = SelectedWallpaperSession?.Status ?? TranslateStudio("На выбранном мониторе обои NEXORA не запущены.");
        UpdateMediaControls();
    }

    private void EditMedia(object sender, RoutedEventArgs e)
    {
        if (editingMedia || MediaGrid == null || MediaSpeed == null || SelectedMedia is not { } item) return;
        SaveChoice(FitKey(item), Choice(FitKey(item)) with { Fit = MediaFit.SelectedIndex, Speed = MediaSpeed.Value });
        PreviewFit();
    }

    private void SaveChoice(string key, StudioChoice value)
    {
        if (readOnly || safeMode || preferencesLocked) return;
        var next = new Dictionary<string, StudioChoice>(choices) { [key] = value };
        CommitChoices(next);
    }

    private void CommitChoices(Dictionary<string, StudioChoice> next)
    {
        if (readOnly || safeMode || preferencesLocked) return;
        try
        {
            if (Catalog.TrySaveChoices(choices, next)) choices = next;
            else BackgroundStatus.Text = TranslateStudio("Библиотека изменилась вне Studio. Открой её заново.");
        }
        catch (Exception ex) when (IsWallpaperError(ex) || ex is System.Text.Json.JsonException)
        { BackgroundStatus.Text = TranslateStudio("Не удалось сохранить параметры."); }
    }

    private void FavoriteTile(object sender,RoutedEventArgs e)
    {
        // Use the existing guarded preference writer, not a new unvalidated filesystem operation.
        if(sender is not Button {DataContext: GalleryCard card} || safeMode || readOnly || preferencesLocked) return;
        var current=Choice(card.Item.Key);
        SaveChoice(card.Item.Key,current with {Favorite=!current.Favorite});
        FilterGallery();
        e.Handled=true;
    }
    private void FavoriteGallery(object sender, RoutedEventArgs e)
    {
        if (SelectedMedia is not { } item) return;
        var old = Choice(item.Key);
        SaveChoice(item.Key, old with { Favorite = !old.Favorite });
        FilterGallery();
    }

    private void HideGallery(object sender, RoutedEventArgs e)
    {
        if (SelectedMedia is not { } item) return;
        SaveChoice(item.Key, Choice(item.Key) with { Hidden = true });
        RefreshGalleryCollections();
        FilterGallery();
    }

    private void RestoreGallery(object sender, RoutedEventArgs e)
    {
        CommitChoices(choices.ToDictionary(x => x.Key, x => x.Value with { Hidden = false }));
        RefreshGalleryCollections();
        FilterGallery();
    }

    private void AnimateGallery(object sender, RoutedEventArgs e)
    {
        if (gaming) return;
        if (VideoPause.IsEnabled || GifPause.IsEnabled) { PauseGif(); PauseVideo(); }
        else if (SelectedMedia?.Video != null) PlayVideo(sender, e);
        else if (GifPlay.IsEnabled) PlayGif(sender, e);
        AnimateMedia.Content = TranslateStudio(VideoPause.IsEnabled || GifPause.IsEnabled ? "Пауза" : "Просмотр");
    }

    private void ApplyGallery(object sender, RoutedEventArgs e)
    {
        if (SelectedMedia?.Video is { } video)
        {
            if (ProjectVideos.SelectedItem is ImportedVideo active && video == active)
                StartBackground(sender, e);
            else ShowGallerySelection();
        }
        else StartPicture();
    }

    private bool posterBusy;
    private readonly Dictionary<string, BitmapSource?> posters = [];

    private bool WantsVideoPoster(Image image, GalleryCard card) =>
        !gaming && IsVisible && WindowState != WindowState.Minimized && !VideoPause.IsEnabled &&
        MediaGrid.IsVisible && ReferenceEquals(image.DataContext, card) &&
        image.Parent is FrameworkElement tile && FindWallpaperStudioViewport(MediaGrid) is { } viewport &&
        WallpaperStudioTileInView(tile, viewport);

    private async Task LoadVideoPoster(Image image, GalleryCard card)
    {
        if (card.Item.Video is not { } video || !WantsVideoPoster(image, card)) return;
        if (posters.TryGetValue(card.Item.Key, out var cached)) { image.Source = cached; return; }
        if (posterBusy) return;
        posterBusy = true;
        bool permanentFailure = false;
        var player = new MediaPlayer { IsMuted = true, Volume = 0, ScrubbingEnabled = true };
        try
        {
            using var guard = await Task.Run(() => Mp4PreviewProbe.OpenVerified(video.Path));
            if (!WantsVideoPoster(image, card)) return;
            var opened = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            player.MediaOpened += (_, _) => opened.TrySetResult(true);
            player.MediaFailed += (_, _) => opened.TrySetResult(false);
            player.Open(new Uri(video.Path));
            bool loaded = await opened.Task.WaitAsync(TimeSpan.FromSeconds(4));
            if (!WantsVideoPoster(image, card)) return;
            if (!loaded || player.NaturalVideoWidth < 1 || player.NaturalVideoHeight < 1 ||
                (long)player.NaturalVideoWidth * player.NaturalVideoHeight > 8294400)
            {
                permanentFailure = true;
                return;
            }
            player.Pause();
            player.Position = TimeSpan.FromMilliseconds(100);
            await Task.Delay(180);
            if (!WantsVideoPoster(image, card)) return;
            double scale = 256d / Math.Max(player.NaturalVideoWidth, player.NaturalVideoHeight);
            var frame = new RenderTargetBitmap(Math.Max(1, (int)(player.NaturalVideoWidth * scale)),
                Math.Max(1, (int)(player.NaturalVideoHeight * scale)), 96, 96, PixelFormats.Pbgra32);
            var visual = new DrawingVisual();
            using (var context = visual.RenderOpen())
                context.DrawVideo(player, new Rect(0, 0, frame.PixelWidth, frame.PixelHeight));
            frame.Render(visual);
            frame.Freeze();
            posters[card.Item.Key] = frame;
            image.Source = frame;
        }
        catch (Exception ex) when (IsWallpaperError(ex) || ex is TimeoutException)
        {
            // A scrolled-away/recycled item, navigation or active playback is not a decoder failure.
            permanentFailure = WantsVideoPoster(image, card);
        }
        finally
        {
            player.Close();
            if (permanentFailure) posters.TryAdd(card.Item.Key, null);
            posterBusy = false;
            QueueWallpaperStudioThumbnails();
        }
    }

    private readonly HashSet<string> loadingAnimations = [];
    private async Task LoadGifTile(Image image, GalleryCard card)
    {
        if (image.Source != null || card.Item.Animation is not { } path || !loadingAnimations.Add(path)) return;
        try
        {
            var frame = await Task.Run(() =>
            {
                var source = StudioLibrary.ReadAnimation(path);
                using var data = new MemoryStream(source.Bytes);
                var bmp = new BitmapImage();
                bmp.BeginInit(); bmp.CacheOption = BitmapCacheOption.OnLoad;
                if (source.Width >= source.Height) bmp.DecodePixelWidth = Math.Min(224, source.Width);
                else bmp.DecodePixelHeight = Math.Min(224, source.Height);
                bmp.StreamSource = data;
                bmp.EndInit(); bmp.Freeze();
                return bmp;
            });
            if (ReferenceEquals(image.DataContext, card)) image.Source = frame;
        }
        catch (Exception ex) when (IsWallpaperError(ex)) { }
        finally { loadingAnimations.Remove(path); }
    }
}
