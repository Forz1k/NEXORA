using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private sealed record MapRow(string Kind, CheckBox Enabled, ComboBox Monitor, Slider X, Slider Y, int Slot = 0)
    {
        public string Key => Slot == 0 ? Kind : Kind + ":" + Slot.ToString(System.Globalization.CultureInfo.InvariantCulture);
        public override string ToString() => Enabled.Content?.ToString() ?? Key;
    }
    private MapRow[] mapRows = [];
    private readonly Dictionary<string,int> widgetScales = new(StringComparer.Ordinal);
    private readonly Dictionary<string,int> widgetPanels = new(StringComparer.Ordinal);
    private readonly Dictionary<string,int> widgetFonts = new(StringComparer.Ordinal);
    private readonly HashSet<string> lockedWidgets = new(StringComparer.Ordinal);
    private bool IsWidgetPositionLocked(string key) => lockedWidgets.Contains(key);
    private bool mapSync;
    private int WidgetScale(string key) => widgetScales.GetValueOrDefault(key, 100);
    private int WidgetPanelStyle(string key) => widgetPanels.GetValueOrDefault(key);
    private int WidgetFontStyle(string key) => widgetFonts.GetValueOrDefault(key);

    private void InitializeWidgetMap(DesktopWidgetPlacement[] saved)
    {
        mapRows = [
            new("clock",DesktopClockCheck,DesktopClockMonitor,DesktopClockX,DesktopClockY),
            new("calendar",DesktopCalendarCheck,DesktopCalendarMonitor,DesktopCalendarX,DesktopCalendarY),
            new("month",DesktopMonthCheck,DesktopMonthMonitor,DesktopMonthX,DesktopMonthY),
            new("disk",DesktopDiskCheck,DesktopDiskMonitor,DesktopDiskX,DesktopDiskY),
            new("cpu",DesktopCpuCheck,DesktopCpuMonitor,DesktopCpuX,DesktopCpuY),
            new("ram",DesktopRamCheck,DesktopRamMonitor,DesktopRamX,DesktopRamY),
            new("uptime",DesktopUptimeCheck,DesktopUptimeMonitor,DesktopUptimeX,DesktopUptimeY),
            new("summary",DesktopSummaryCheck,DesktopSummaryMonitor,DesktopSummaryX,DesktopSummaryY),
            new("gpu",DesktopGpuCheck,DesktopGpuMonitor,DesktopGpuX,DesktopGpuY),
            new("vram",DesktopVramCheck,DesktopVramMonitor,DesktopVramX,DesktopVramY),
            new("network",DesktopNetworkCheck,DesktopNetworkMonitor,DesktopNetworkX,DesktopNetworkY),
            new("power",DesktopPowerCheck,DesktopPowerMonitor,DesktopPowerX,DesktopPowerY),
            new("tasks",DesktopTaskProgressCheck,DesktopTaskProgressMonitor,DesktopTaskProgressX,DesktopTaskProgressY),
            new("photo",DesktopPhotoCheck,DesktopPhotoMonitor,DesktopPhotoX,DesktopPhotoY),
            new("note",DesktopNoteCheck,DesktopNoteMonitor,DesktopNoteX,DesktopNoteY)
        ];
        foreach (var r in mapRows) WatchMapRow(r);
        foreach (var row in mapRows)
        {
            string glyph=row.Kind switch {
                "clock"=>"M12 2a10 10 0 1 1-0.01 0 M12 6v6l4 2", "calendar"=>"M3 5h18v16H3z M6 2v5 M18 2v5 M3 10h18", "month"=>"M3 5h18v16H3z M7 2v5 M17 2v5 M3 10h18 M8 13v1 M12 13v1 M16 13v1 M8 17v1 M12 17v1 M16 17v1",
                "disk"=>"M5 4h14l3 11v4H2v-4z M2 15h20 M16 17h1",
                "cpu"=>"M5 5h14v14H5z M9 9h6v6H9z M8 2v3 M12 2v3 M16 2v3 M2 8h3 M2 12h3 M2 16h3",
                "ram"=>"M2 7h20v10H2z M6 10v4 M10 10v4 M14 10v4 M18 10v4",
                "uptime"=>"M5 5l4 1-1 4 M5 6a9 9 0 1 1-2 7 M12 7v5l3 2",
                "summary"=>"M2 3h20v17H2z M4 14h4l2-5 4 7 3-4h3",
                "gpu"=>"M2 5h20v12H2z M9 17v3 M14 17v3 M17 8a3 3 0 1 1-6 0a3 3 0 1 1 6 0",
                "vram"=>"M3 5h18v12H3z M6 9h4v4H6z M14 9h4v4h-4z M8 17v3 M15 17v3",
                "power"=>"M2 6h18v12H2z M20 10h2v4h-2 M6 12h10",
                "tasks"=>"M3 5l2 2 4-4 M3 12l2 2 4-4 M12 5h9 M12 12h9 M12 19h9",
                "photo"=>"M2 4h20v16H2z M5 17l5-6 4 5 3-3 3 4 M17 8h1v1h-1z",
                "note"=>"M4 3h16v13l-5 5H4z M15 21v-5h5 M7 7h10 M7 11h10",
                _=>"M2 3h8v6H2z M14 15h8v6h-8z M6 9v7h6 M10 6h8v9"};
            var button=new Button{Content=row,Tag=Geometry.Parse(glyph),ContentTemplate=(DataTemplate)FindResource("WidgetLibraryEntry"),
                Margin=new Thickness(0,0,0,4),Padding=new Thickness(3,5,3,5),MinHeight=53,
                HorizontalContentAlignment=HorizontalAlignment.Stretch,
                ToolTip="Выбрать в редакторе без применения к рабочему столу"};
            System.Windows.Automation.AutomationProperties.SetName(button,row.ToString());
            button.SetResourceReference(BackgroundProperty,"ShellSoft");
            button.Click+=(_,_)=>SelectDraftItem(row);
            WidgetStripItems.Children.Add(button);
        }
        InitializeMapGestures();
        InitializeWidgetCreator();
        LoadMapDraft(saved);
    }

    private bool expandedWidgetLibrary;

    private void SelectWidgetPane(object sender, RoutedEventArgs e)
    {
        if (noteConfirmationOpen) return;
        if(noteReferenceOpen)LeaveNoteReference();
        InvalidateMapDrag();
        if (notePreview != null && sender != PrivacyTab) DropDesktopNotePreview();
        bool privacy = sender == PrivacyTab;
        bool desktopPosition = sender == DesktopPositionTab;
        if(!privacy && PrivacyContent.IsVisible)DropPhotoDraft();
        if(sender!=BoardTab && BoardContent.IsVisible && checklistRevealed)HideChecklist();
        bool boardOnly = sender == BoardTab;
        bool templates=sender==TemplatesTab;
        bool creator=sender==WidgetCreatorTab;
        if(creator&&WidgetCreatorPage.IsVisible)ClearWidgetCreatorDraft();
        if(sender==WidgetTemplateEdit)sender=EditorTab;
        expandedWidgetLibrary = sender == LibraryTab || sender == AllWidgets;
        foreach (var b in new[] { DesktopPositionTab, EditorTab, LibraryTab, TemplatesTab, WidgetCreatorTab, PrivacyTab, BoardTab })
        {
            bool current = b == sender || (b == LibraryTab && expandedWidgetLibrary);
            if (current) b.SetResourceReference(BorderBrushProperty,"Accent"); else b.BorderBrush=Brushes.Transparent;
            b.SetResourceReference(ForegroundProperty,current ? "Ink" : "Muted");
            b.FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal;
        }
        bool editor=!desktopPosition&&!privacy&&!boardOnly&&!templates&&!creator&&!expandedWidgetLibrary;
        DesktopPositionPage.Visibility=desktopPosition?Visibility.Visible:Visibility.Collapsed;
        DesktopWidgetStatus.Visibility=desktopPosition?Visibility.Collapsed:Visibility.Visible;
        WidgetMapEditor.Visibility = editor ? Visibility.Visible : Visibility.Collapsed;
        WidgetIndependentControls.Visibility=WidgetRollbackExport.Visibility=editor?Visibility.Visible:Visibility.Collapsed;
        WidgetCatalogPage.Visibility=expandedWidgetLibrary?Visibility.Visible:Visibility.Collapsed;
        WidgetTemplatePage.Visibility=templates?Visibility.Visible:Visibility.Collapsed;
        WidgetCreatorPage.Visibility=creator?Visibility.Visible:Visibility.Collapsed;
        RefreshWidgetCreatorProtection();UpdateClockTimer();
        if(expandedWidgetLibrary) RenderWidgetReferenceCatalog();
        if(templates) RenderWidgetReferenceTemplates();
        var heading=desktopPosition?("Виджеты рабочего стола","Включай, настраивай и закрепляй виджеты без обязательного холста."):
            expandedWidgetLibrary?("Библиотека виджетов","Встроенные виджеты и доступные источники."):
            templates?("Шаблоны размещения","Готовые композиции с предпросмотром."):
            creator?("Создание виджета","Встроенный источник, оформление и свойства одного нового элемента."):
            privacy?("Личные виджеты","Заметки, список задач и фото с явным согласием."):
            boardOnly?("Доска Studio","Локальные карточки и заметки в Studio."):
            ("Виджеты","Настрой виджеты на рабочем столе.");
        PageTitle.Text=TranslateStudio(heading.Item1);PageSubtitle.Text=TranslateStudio(heading.Item2);
        WidgetMapEditor.IsExpanded = true;
        MapToolbar.Visibility = WidgetCanvasFrame.Visibility = StudioWidgetInspector.Visibility =
            expandedWidgetLibrary ? Visibility.Collapsed : Visibility.Visible;
        AllWidgets.Visibility = expandedWidgetLibrary ? Visibility.Collapsed : Visibility.Visible;
        LibraryHeading.Text = TranslateStudio(expandedWidgetLibrary ? "Библиотека виджетов" : "Элементы");
        ExactPosition.Visibility = editor ? Visibility.Visible : Visibility.Collapsed;
        PrivacyContent.Visibility = privacy ? Visibility.Visible : Visibility.Collapsed;
        BoardContent.Visibility = boardOnly ? Visibility.Visible : Visibility.Collapsed;
        RefreshDesktopNoteProtection();RefreshPhotoProtection();
        LayoutWidgetLibrary(StudioClientWidth >= 1190);
        RefreshDesktopPositionStudio();
        PageScroll.ScrollToTop();

    }

    private void SelectDraftItem(MapRow row)
    {
        if (!WidgetMapTarget.Items.Contains(row) || !DesktopWidgetControls.IsEnabled || !WidgetsPage.IsVisible) return;
        if (expandedWidgetLibrary) SelectWidgetPane(EditorTab,new RoutedEventArgs());
        WidgetMapTarget.SelectedItem=row;
        if (readOnly || safeMode || !row.Enabled.IsEnabled || row.Enabled.IsChecked == true) return;
        if (row.Monitor.SelectedItem == null || mapRows.Count(x=>x.Enabled.IsChecked==true) >= DesktopWidgetLayout.MaxCards)
        {
            DesktopWidgetStatus.Text=TranslateStudio("Проверь монитор и лимит виджетов.");
            return;
        }
        row.Enabled.IsChecked=true;
    }

    private void ChooseMapScreen(object sender, SelectionChangedEventArgs e)
    {
        if (mapSync || !MapScreen.IsEnabled || WidgetMapTarget.SelectedItem is not MapRow active ||
            IsWidgetPositionLocked(active.Key) || MapScreen.SelectedItem is not string display ||
            !active.Monitor.Items.Contains(display)) return;
        active.Monitor.SelectedItem=display;
    }

    private void MapCoordinate(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (mapSync || sender is not Slider { IsEnabled:true } slider ||
            WidgetMapTarget?.SelectedItem is not MapRow active || IsWidgetPositionLocked(active.Key)) return;
        var axis = slider == MapX ? active.X : active.Y;
        if (axis.IsEnabled) axis.Value=e.NewValue;
    }

    private void WatchMapRow(MapRow row)
    {
        row.Enabled.Checked += WidgetMapChanged;
        row.Enabled.Unchecked += WidgetMapChanged;
        row.Monitor.SelectionChanged += WidgetMapChanged;
        row.X.ValueChanged += WidgetMapChanged;
        row.Y.ValueChanged += WidgetMapChanged;
    }

    // Hosted acceptance uses an isolated profile and the application's actual controls.
    // It never enables Apply or creates an Explorer child.
    internal async Task VerifyV9StudioWorkflows(string directory)
    {
        if (safeMode || readOnly || desktopWidgetsReady || desktopWidgets != null || File.Exists(DesktopWidgetFile))
            throw new InvalidOperationException("V9 Studio QA requires an isolated writable profile.");
        WidgetsNav.IsChecked=true;SelectWidgetPane(EditorTab,new RoutedEventArgs());
        WidgetMapEditor.IsExpanded=true;
        WidgetMapEditor.BringIntoView();
        UpdateLayout();
        var summary=mapRows.Single(r => r.Key=="summary");
        WidgetMapTarget.SelectedItem=summary;
        summary.Enabled.IsChecked=true;
        WidgetMapScale.SelectedIndex=2;
        summary.X.Value=35;
        summary.Y.Value=65;
        UpdateLayout();
        if (WidgetScale("summary")!=125 || DesktopWidgetApply.IsEnabled || WidgetMap.Children.OfType<Thumb>().Count()!=1 ||
            File.Exists(DesktopWidgetFile) || desktopWidgets!=null)
            throw new InvalidOperationException("Widget preview did not remain isolated.");
        var tile = WidgetMap.Children.OfType<Border>().Single();
        if (tile.Child is not DraftWidgetView view || view.Title.Text != "CPU + RAM" || !view.Value.Text.Contains("RAM",StringComparison.Ordinal) ||
            view.Title.Foreground is not SolidColorBrush ink || tile.Background is not SolidColorBrush panel ||
            StudioContrast(ink.Color, panel.Color) < 4.5)
            throw new InvalidOperationException("Widget preview text is not legible on its tile.");
        CaptureWindow(Path.Combine(directory,"studio-v9-widget-editor.png"));
        WidgetMapScale.SelectedIndex=1;
        summary.Enabled.IsChecked=false;
        var network=mapRows.Single(r => r.Key=="network");
        WidgetMapTarget.SelectedItem=network;
        network.Enabled.IsChecked=true;
        UpdateLayout();
        var networkTile = WidgetMap.Children.OfType<Border>().Single();
        if (networkTile.Child is not DraftWidgetView networkView || networkView.Title.Text != TranslateStudio("Сеть") || networkView.Value.Text != "—" ||
            DesktopWidgetApply.IsEnabled || DesktopWidgetHide.IsEnabled || desktopWidgets!=null)
            throw new InvalidOperationException("V10 Network card could not preview on an isolated desktop map.");
        CaptureWindow(Path.Combine(directory,"studio-v10-network-widget.png"));
        network.Enabled.IsChecked=false;
        var power = mapRows.Single(r => r.Key == "power");
        WidgetMapTarget.SelectedItem = power;
        power.Enabled.IsChecked = true;
        draftReadout.Remove("power");
        RenderWidgetMap(); UpdateLayout();
        var powerTile = WidgetMap.Children.OfType<Border>().Single();
        if (powerTile.Child is not DraftWidgetView powerView || powerView.Title.Text != TranslateStudio("Питание") ||
            powerView.Value.Text != "—" || DesktopWidgetApply.IsEnabled || desktopWidgets != null)
            throw new InvalidOperationException("Power card preview manufactured a sample or applied to Explorer.");
        KeepDraftReading("power", "63 %");
        RenderWidgetMap(); UpdateLayout();
        if (WidgetMap.Children.OfType<Border>().Single().Child is not DraftWidgetView sampled || sampled.Value.Text != "63 %")
            throw new InvalidOperationException("Power preview did not reuse the synthetic cached reading.");
        WidgetMapClone.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (WidgetMapTarget.SelectedItem is not MapRow powerCopy || powerCopy.Kind != "power" || powerCopy.Slot != 1 ||
            DesktopWidgetLayout.Import(DesktopWidgetLayout.Export(DesktopWidgetDraft())).Count(x => x.Kind == "power") != 2 ||
            File.Exists(DesktopWidgetFile) || DesktopWidgetApply.IsEnabled || desktopWidgets != null)
            throw new InvalidOperationException("Power copy or read-only preview failed.");
        WidgetMapRemove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        CaptureWindow(Path.Combine(directory,"studio-power-widget.png"));
        power.Enabled.IsChecked = false;
        draftReadout.Remove("power");
        var gpu = mapRows.Single(r => r.Key == "gpu");
        var vram = mapRows.Single(r => r.Key == "vram");
        WidgetMapTarget.SelectedItem = gpu;
        gpu.Enabled.IsChecked = true;
        vram.Enabled.IsChecked = true;
        WidgetMapPositionLock.IsChecked = true;
        UpdateLayout();
        if (gpu.X.IsEnabled || gpu.Y.IsEnabled || gpu.Monitor.IsEnabled || WidgetMapScale.IsEnabled ||
            WidgetMap.Children.OfType<Thumb>().Any() || !vram.X.IsEnabled || desktopWidgets != null)
            throw new InvalidOperationException("GPU card lock moved, disabled a sibling or applied to Explorer.");
        WidgetMapPositionLock.IsChecked = false;
        UpdateLayout();
        if (!gpu.X.IsEnabled || !gpu.Y.IsEnabled || !WidgetMapScale.IsEnabled ||
            WidgetMap.Children.OfType<Thumb>().Count() != 1)
            throw new InvalidOperationException("Editor did not restore the GPU control handles.");
        WidgetMapPanel.SelectedIndex = 1;
        WidgetMapFont.SelectedIndex = 2;
        WidgetMapClone.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (WidgetMapTarget.SelectedItem is not MapRow copy || copy.Kind != "gpu" || copy.Slot != 1 ||
            WidgetPanelStyle(copy.Key) != 1 || WidgetFontStyle(copy.Key) != 2 || copy.X.Value == gpu.X.Value)
            throw new InvalidOperationException("Widget copy did not preserve independently editable appearance and placement.");
        WidgetMapAnchor.SelectedIndex = 4;
        if (copy.X.Value != 100 || copy.Y.Value != 100 ||
            DesktopWidgetLayout.Import(DesktopWidgetLayout.Export(DesktopWidgetDraft())).Count(x => x.Kind == "gpu") != 2 ||
            DesktopWidgetApply.IsEnabled || desktopWidgets != null || File.Exists(DesktopWidgetFile))
            throw new InvalidOperationException("Imported template shape, anchors or preview isolation failed.");
        WidgetMapRemove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (mapRows.Any(r => r.Slot > 0) || WidgetPanelStyle(gpu.Key) != 1 || WidgetFontStyle(gpu.Key) != 2)
            throw new InvalidOperationException("Removing a copy changed the base widget or retained duplicate state.");
        WidgetMapPanel.SelectedIndex = WidgetMapFont.SelectedIndex = 0;
        gpu.Enabled.IsChecked = false;
        vram.Enabled.IsChecked = false;
        WidgetMapEditor.IsExpanded=false;
        WallpaperNav.IsChecked=true;
        var previous=catalogItems;
        var oldChoices=choices;
        var savedChoices=Catalog.ReadChoices();
        if (savedChoices.Count!=0 || previous.Length!=0) throw new InvalidOperationException("Nonempty QA catalog.");
        var imported = new List<WallpaperEntry>();
        try
        {
            foreach (var (title, offset) in new[] {("Образец А",0),("Образец Б",100)})
            {
                const int w=128,h=80;
                byte[] pixels=new byte[w*h*4];
                for(int y=0;y<h;y++) for(int x=0;x<w;x++)
                {
                    int i=(y*w+x)*4;
                    pixels[i]=(byte)(100+x);
                    pixels[i+1]=(byte)(40+y);
                    pixels[i+2]=(byte)(75+offset+x/2);
                    pixels[i+3]=255;
                }
                var bmp=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,pixels,w*4);
                var encoder=new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bmp));
                using var output=new MemoryStream();
                encoder.Save(output);
                var row=WallLibrary.Import(title+".png",new WallpaperPng(output.ToArray(),w,h));
                if (!row.Added) throw new InvalidOperationException("A fresh fixture collided with an imported image.");
                imported.Add(row.Entry);
            }
            ReloadWallpapers();
            LoadGallery();
            MediaGrid.SelectedIndex=0;
            MediaCollectionName.Text="Проверка";
            SaveMediaCollection.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            GalleryCollection.SelectedIndex=1;
            if (Catalog.ReadChoices().Values.Count(c=>c.Collection=="Проверка")!=1 || MediaGrid.Items.Count!=1 ||
                SelectedMedia?.Key!=imported[0].FileName) throw new InvalidOperationException("Collection assignment/filter failed.");
            for(int i=0;i<20 && MediaStill.Source==null;i++) await Task.Delay(50);
            if(MediaStill.Source==null) throw new InvalidOperationException("New collection did not display its real imported PNG.");
            UpdateLayout();
            CaptureWindow(Path.Combine(directory,"studio-v9-wallpaper-collection.png"));

            // Rename through the visible UI; preserve both the filtered selection and the imported assets.
            CollectionsTab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));UpdateLayout();
            CollectionTiles.SelectedItem=CollectionTiles.Items.OfType<WallCollectionCard>().Single(x=>x.Name=="Проверка");
            if (!CollectionTiles.IsVisible || !OpenCollectionRename.IsVisible || !OpenCollectionRename.IsEnabled) throw new InvalidOperationException("V10 collection rename was not offered.");
            OpenCollectionRename.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            CollectionRenameName.Text="../unsafe";
            CommitCollectionRename.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (string.IsNullOrEmpty(CollectionRenameError.Text) ||
                Catalog.ReadChoices().GetValueOrDefault(imported[0].FileName)?.Collection != "Проверка")
                throw new InvalidOperationException("An invalid collection rename reached storage.");
            CollectionRenameName.Text="Архив проверки";
            CommitCollectionRename.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!CollectionTiles.Items.OfType<WallCollectionCard>().Any(x=>x.Name=="Архив проверки"))
                throw new InvalidOperationException("The real collection card was not renamed.");
            GalleryTab(AllMedia,new RoutedEventArgs());UpdateLayout();
            if (SelectedGalleryCollection != "Архив проверки" || MediaGrid.Items.Count != 1 ||
                SelectedMedia?.Key != imported[0].FileName || Catalog.ReadChoices().GetValueOrDefault(imported[0].FileName)?.Collection != "Архив проверки" ||
                CollectionRenameEditor.Visibility != Visibility.Collapsed || imported.Any(row => WallLibrary.Read(row).Bytes.Length == 0))
                throw new InvalidOperationException("Collection rename changed the selection, asset or committed metadata.");
            UpdateLayout();
            CaptureWindow(Path.Combine(directory,"studio-v10-wallpaper-rename.png"));

            // Add through the same collection button as the editor, without writing the draft.
            OpenPlaylistPanel(PlaylistTab, new RoutedEventArgs());
            NewPlaylist(PlaylistNew, new RoutedEventArgs());
            PlaylistName.Text="Черновик проверки";
            PlaylistCollection.SelectedItem="Архив проверки";
            if (!PlaylistAddCollection.IsEnabled) throw new InvalidOperationException("Collection fill was not offered.");
            PlaylistAddCollection.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PlaylistAddCollection.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            GalleryTab(AllMedia, new RoutedEventArgs());
            OpenPlaylistPanel(PlaylistTab, new RoutedEventArgs());
            if (!playlistDraft.SequenceEqual(new[] { imported[0].FileName }) ||
                PlaylistName.Text!="Черновик проверки" || PlaylistStart.IsEnabled || playlistRuns.Count!=0 ||
                File.Exists(Path.Combine(store.DirectoryPath,"wallpaper-playlists-v1.json")))
                throw new InvalidOperationException("Collection fill did not stay unique and unsaved while switching tabs.");
            UpdateLayout();
            CaptureWindow(Path.Combine(directory,"studio-v12-wallpaper-playlist.png"));
            LoadPlaylistEditor(null);
            GalleryTab(AllMedia, new RoutedEventArgs());
        }
        finally
        {
            foreach (var row in imported) WallLibrary.Remove(row);
            ReloadWallpapers();
            Catalog.SaveChoices(savedChoices);
            choices=oldChoices;
            catalogItems=previous;
            RefreshGalleryCollections();
            FilterGallery();
        }
    }

    private void WidgetMapChanged(object sender, RoutedEventArgs e) => RenderWidgetMap();
    private void WidgetScaleChanged(object sender, RoutedEventArgs e)
    {
        if (mapSync || WidgetMapTarget?.SelectedItem is not MapRow row || WidgetMapScale.SelectedIndex < 0 || IsWidgetPositionLocked(row.Key)) return;
        widgetScales[row.Key] = WidgetMapScale.SelectedIndex switch { 0 => 80, 2 => 125, _ => 100 };
        RenderWidgetMap();
    }

    private void WidgetLockChanged(object sender, RoutedEventArgs e)
    {
        if (mapSync || WidgetMapTarget?.SelectedItem is not MapRow active) return;
        if (WidgetMapPositionLock.IsChecked == true) lockedWidgets.Add(active.Key);
        else lockedWidgets.Remove(active.Key);
        RenderWidgetMap();
    }

    private void RenderWidgetMap()
    {
        if (mapSync || WidgetMap == null || WidgetMapTarget?.SelectedItem is not MapRow active) return;
        // A rebuild is a new presentation, not a continuation of an older drag.
        // Preserve focus only for the same selected card or an explicit canvas click.
        bool restoreFocus=ReferenceEquals(mapFocusRequested,active)||
            (mapActiveThumb?.IsKeyboardFocused==true&&ReferenceEquals(mapActiveThumb.Tag,active));
        mapFocusRequested=null;
        InvalidateMapDrag();
        mapActiveThumb=null;
        mapSync = true;
        try
        {
            foreach (var r in mapRows)
            {
                bool edit = !IsWidgetPositionLocked(r.Key);
                r.X.IsEnabled = r.Y.IsEnabled = r.Monitor.IsEnabled = edit;
            }
            MapScreen.ItemsSource = active.Monitor.ItemsSource;
            MapScreen.SelectedItem = active.Monitor.SelectedItem;
            MapScreen.IsEnabled = MapX.IsEnabled = MapY.IsEnabled = !IsWidgetPositionLocked(active.Key);
            MapX.Value = active.X.Value;
            MapY.Value = active.Y.Value;
            MapPosition.Text = $"{active.X.Value:0}% / {active.Y.Value:0}%";
            StudioWidgetInspectorTitle.Text = TranslateStudio("Свойства") + " · " + active;
            WidgetMapPositionLock.IsChecked = IsWidgetPositionLocked(active.Key);
            WidgetMapScale.IsEnabled = !IsWidgetPositionLocked(active.Key);
            WidgetMapScale.SelectedIndex = WidgetScale(active.Key) switch { 80 => 0, 125 => 2, _ => 1 };
            WidgetMapPanel.SelectedIndex = WidgetPanelStyle(active.Key);
            WidgetMapFont.SelectedIndex = WidgetFontStyle(active.Key);
            WidgetMapClone.IsEnabled = active.Kind != "note" && mapRows.Count(r => r.Enabled.IsChecked == true) < DesktopWidgetLayout.MaxCards &&
                mapRows.Count(r => r.Slot != 0) < DesktopWidgetLayout.MaxCards - 1 &&
                active.Monitor.SelectedItem is string;
            WidgetMapRemove.IsEnabled = active.Slot != 0;
            WidgetMapAnchor.IsEnabled = !IsWidgetPositionLocked(active.Key);
            foreach (var item in WidgetMapCopies.Children.OfType<WrapPanel>())
                item.Visibility = Equals(item.Tag, active.Key) ? Visibility.Visible : Visibility.Collapsed;
            string? screen = active.Monitor.SelectedItem as string;
            WidgetMapCaption.Text = screen == null ? TranslateStudio("Монитор не подключён.") :
                screen + "   ·   " + TranslateStudio("Схема размещения, без применения");
            foreach(var button in WidgetStripItems.Children.OfType<Button>())
            {
                bool selected=button.Content is MapRow option && option.Kind==active.Kind;
                button.SetResourceReference(BackgroundProperty,selected?"ShellNavSelected":"ShellSoft");
                button.SetResourceReference(BorderBrushProperty,selected?"Accent":"ShellEdge");
                button.FontWeight=selected?FontWeights.SemiBold:FontWeights.Normal;
            }
            WidgetMap.Children.Clear();
            if (screen == null || WidgetMap.ActualWidth <= 0) return;
            foreach (var r in mapRows.Where(r => r != active && r.Enabled.IsChecked == true && Equals(r.Monitor.SelectedItem,screen)).Append(active))
            {
                double factor = WidgetScale(r.Key)/100d;
                var size=DesktopWidgetLayout.CardSize(r.Kind);
                double w=Math.Min(WidgetMap.ActualWidth, Math.Clamp(WidgetMap.ActualWidth*.35,149,223)*factor*(size.Width/210d)),
                    h=Math.Min(WidgetMap.ActualHeight,82*factor*(size.Height/98d));
                string fullName = TranslateStudio(r.ToString());
                string shortName = (r.Slot == 0 ? r.Kind : string.Empty) switch
                {
                    "disk" => TranslateStudio("Диск"),
                    "uptime" => TranslateStudio("Аптайм"),
                    "summary" => "CPU + RAM",
                    "network" => TranslateStudio("Сеть"),
                    _ => fullName
                };
                var draft=BuildWidgetDraft(r,shortName,factor,w);
                var tile = new Border { Child=draft, Width=w, Height=h, BorderThickness=new Thickness(r==active ? 1.5 : 1),
                    CornerRadius=new CornerRadius(10), ToolTip=fullName };
                if(r.Kind=="clock"&&draft is DraftWidgetView clockView)
                {
                    var full=System.Windows.Automation.AutomationProperties.GetName(clockView.Source);
                    tile.ToolTip=fullName+" · "+full;
                    System.Windows.Automation.AutomationProperties.SetName(tile,fullName+" · "+full);
                }
                if (WidgetPanelStyle(r.Key) == 0) tile.SetResourceReference(Border.BackgroundProperty,"Panel");
                else tile.Background = DesktopWidgetPalette.Panel(WidgetPanelStyle(r.Key));
                tile.SetResourceReference(Border.BorderBrushProperty,r==active ? "Accent" : "Divider");
                double x=(WidgetMap.ActualWidth-w)*r.X.Value/100, y=(WidgetMap.ActualHeight-h)*r.Y.Value/100;
                void Position(UIElement element,double left,double top) { Canvas.SetLeft(element,left); Canvas.SetTop(element,top); }
                WidgetMap.Children.Add(tile); Position(tile,x,y);
                // Clicking an already-enabled visible sibling selects only that
                // draft. It does not enable, apply or reorder saved placements.
                if(r!=active)
                {
                    tile.Cursor=Cursors.Hand;
                    tile.MouseLeftButtonDown+=(_,ev)=>SelectMapCard(r,tile,screen,ev);
                    continue;
                }
                if(IsWidgetPositionLocked(r.Key))continue;
                var thumb=AddMapGesture(r,tile,screen,w,h,x,y,fullName);
                mapActiveThumb=thumb;
                if(restoreFocus&&thumb.IsEnabled)thumb.Focus();
            }
        }
        finally { mapSync=false; RefreshDesktopPositionStudio(); }
    }
}
