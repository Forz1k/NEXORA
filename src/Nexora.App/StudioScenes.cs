using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Nexora.Core;

namespace Nexora.App;

// A Studio scene is a local appearance preference, not a desktop/runtime command.
public partial class MainWindow
{
    private sealed record StudioScene(string Id, string Name, string Ground, string Panel,
        string Elevated, string Divider, string Accent, string LightSurface);
    private static readonly StudioScene[] Scenes = [
        new("aurora", "Liquid Aurora", "#0C0D17", "#151522", "#222032", "#383448", "#B18BEF", "#F5F2FA"),
        new("sakura", "Сакура", "#1A111B", "#251B26", "#372837", "#493849", "#E89DC1", "#FCF2F6"),
        new("abyss", "Бездна", "#09151F", "#10212D", "#19303C", "#304854", "#70D1D1", "#EDF7F8"),
        new("ember", "Угли", "#191415", "#251C1D", "#352929", "#4A3938", "#E9A465", "#FBF3EE")
    ];
    private StudioScene CurrentScene => Scenes.FirstOrDefault(x => x.Id == studioOptions.Scene) ?? Scenes[0];
    private readonly Dictionary<string, ImageBrush> sceneCovers = new(StringComparer.Ordinal);
    private sealed record StudioSessionNotice(string Action,string Subject,string Time,string Text,Geometry Glyph);
    private readonly Queue<StudioSessionNotice> sessionNotices=new();
    private readonly WidgetCpuObservation dashCpuObservation = new();
    private DispatcherTimer? dashTimer;
    private bool dashReadPending;
    private int dashGeneration;

    private string StudioAccentChoice => prefs.Accent == "#9D87FF" && !studioOptions.PinDefaultAccent ? CurrentScene.Accent : prefs.Accent;
    private void SelectCustomStudioAccent(string hex)
    {
        UpdateStudioOptions(studioOptions with { PinDefaultAccent=hex=="#9D87FF" });
        Change(prefs with { Accent=hex }); SyncControls(); ApplyTheme();
    }
    private void UseStudioPalette(object sender,RoutedEventArgs e)
    {
        if(!ready || safeMode || readOnly) return;
        UpdateStudioOptions(studioOptions with { PinDefaultAccent=false });
        Change(prefs with { Accent="#9D87FF" }); SyncControls(); ApplyTheme();
    }
    private ImageBrush SceneCover(StudioScene s)
    {
        if (sceneCovers.TryGetValue(s.Id, out var cached)) return cached;
        var image = new BitmapImage();
        image.BeginInit();
        image.UriSource = new Uri($"pack://application:,,,/Nexora;component/Assets/StudioScenes/{s.Id}.jpg");
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = 1200;
        image.EndInit();
        image.Freeze();
        var brush = new ImageBrush(image) { Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Center };
        brush.Freeze();
        sceneCovers.Clear(); // Only the active full-resolution cover remains strongly held.
        sceneCovers.Add(s.Id, brush);
        return brush;
    }
    private void PaintStudioScene(StudioScene scene)
    {
        bool high = SystemParameters.HighContrast;
        var resources = StudioThemeResources;
        Brush cover = high ? SystemColors.WindowBrush : SceneCover(scene);
        resources["SceneCover"] = cover;
        var tint = ((SolidColorBrush)ResourceBrush("Accent")).Color;
        Color rainbow=scene.Id switch {"aurora"=>C("#D4A3E6"),"sakura"=>C("#F2BEC4"),"abyss"=>C("#8EDCE7"),_=>C("#FFD29E")};
        resources["SceneBrand"]= high ? SystemColors.WindowTextBrush : new LinearGradientBrush(tint,rainbow,20);
        Color dark=Color.FromRgb((byte)(tint.R*.58),(byte)(tint.G*.48),(byte)(tint.B*.67));
        while(StudioContrast(dark,Colors.White)<4.8)
            dark=Color.FromRgb((byte)(dark.R*.93),(byte)(dark.G*.93),(byte)(dark.B*.93));
        resources["SceneAction"]=high ? SystemColors.HighlightBrush : new LinearGradientBrush(
            dark,Color.FromRgb((byte)(dark.R*.78),(byte)(dark.G*.74),(byte)(dark.B*.88)),12);
        resources["SceneActionText"]=high ? SystemColors.HighlightTextBrush : Brushes.White;
        resources["SceneNavFill"] = high ? SystemColors.ControlBrush : new SolidColorBrush(Color.FromArgb(42,tint.R,tint.G,tint.B));
        resources["SceneCanvas"] = high ? SystemColors.ControlBrush : cover;
        resources["SceneVeil"] = high ? SystemColors.WindowBrush : new LinearGradientBrush(
            new GradientStopCollection { new(C("#ED11101B"),0), new(C("#C91A1526"),.37), new(C("#60251A30"),.65), new(C("#08151026"),1) },
            new Point(0,.5),new Point(1,.5));
        resources["SceneTitle"] = high ? SystemColors.WindowTextBrush : Brushes.White;
        resources["SceneOverline"] = high ? SystemColors.WindowTextBrush : new SolidColorBrush(C(scene.Accent));
        SceneLabel.Text = TranslateStudio(scene.Name);
        RefreshRecommendations();
        foreach (var panel in new[] { LooksScenes })
            foreach (Button button in panel.Children)
            {
                bool selected = Equals(button.Tag, scene.Id);
                button.SetResourceReference(BorderBrushProperty, selected ? "Accent" : "Divider");
                button.BorderThickness = new Thickness(selected ? 2 : 1);
                button.IsEnabled = !safeMode && !readOnly;
                if (button.Content is StackPanel p && p.Children.OfType<Image>().FirstOrDefault() is { } img)
                    img.Visibility = high ? Visibility.Collapsed : Visibility.Visible;
            }
        UpdateNativeCaption();
    }
    // A recommendation is a library preview, never a request to apply or import into Windows.
    private string? selectedRecommendation;
    private void RefreshRecommendations()
    {
        if(DashScenes is null) return;
        foreach(Button b in DashScenes.Children)
        {
            bool chosen=Equals(b.Tag,selectedRecommendation);
            b.SetResourceReference(BorderBrushProperty,chosen?"RecommendedSelectionEdge":"ShellEdge");
            b.BorderThickness=new Thickness(chosen?3:1);
            if(b.Content is not Grid g || g.Children.Count!=3) continue;
            g.Children[0].Visibility=SystemParameters.HighContrast?Visibility.Collapsed:Visibility.Visible;
            g.Children[1].Visibility=chosen?Visibility.Visible:Visibility.Collapsed;
            g.Children[2].Visibility=SystemParameters.HighContrast?Visibility.Visible:Visibility.Collapsed;
        }
    }
    private void OpenRecommendedArtwork(object sender,RoutedEventArgs e)
    {
        if(!ready || sender is not Button {Tag:string id} || Array.Find(ShippedWallArt,a=>a.Id==id) is not {} art) return;
        selectedRecommendation=id;RefreshRecommendations();
        WallpaperNav.IsChecked=true;GalleryTab(AllMedia,e);
        // Select an unambiguous exact match among the current visible library rows. Do not silently
        // change a user's filter, import a new file, pick a same-named duplicate or apply a background.
        var matches=MediaGrid.Items.OfType<GalleryCard>().Where(c=>c.Item.Kind=="PNG" &&
            string.Equals(c.Title,art.Name,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if(matches.Length==1) { MediaGrid.SelectedItem=matches[0];MediaGrid.ScrollIntoView(matches[0]);OpenInspector(sender,e); }
        else {StudioSceneGallery.IsExpanded=true;WallSceneChoices.Children.OfType<Button>().FirstOrDefault(b=>Equals(b.Tag,id))?.Focus();}
    }
    private void ChooseStudioScene(object sender, RoutedEventArgs e)
    {
        if (!ready || syncing || safeMode || readOnly || sender is not Button { Tag: string id } ||
            Scenes.FirstOrDefault(x => x.Id == id) is not { } target) return;
        UpdateStudioOptions(studioOptions with { Scene = id });
        ApplyTheme();
        SyncControls();
        RememberStudioNotice(TranslateStudio("Оформление") + ": " + TranslateStudio(target.Name));
        PlayStudioThemeChange();
    }
    private void LayoutSceneDashboard()
    {
        bool wide = StudioClientWidth >= 1120;
        bool roomy=wide && StudioClientHeight>=720;
        SceneHeader.MinHeight=roomy ? 69 : 0;
        StudioHero.MinHeight = wide ? Math.Clamp(StudioClientHeight * (roomy ? .35 : .33),225,335) : StudioClientWidth>=790 ? 192 : 0;
        DashMetrics.MinHeight=roomy ? 124 : 0;
        DashActions.MinHeight=roomy ? 80 : 0;
        DashQuickHeading.Margin=DashCoversHeading.Margin=roomy ? new Thickness(2,17,0,9) : new Thickness(3,18,0,6);
        bool reference=StudioClientWidth>=1460 && StudioClientHeight>=820;
        StudioHero.Margin=new Thickness(0,0,0,reference?16:7);
        if(reference) DashCoversHeading.Margin=new Thickness(2,29,0,9);
        SceneRail.MinHeight=reference?Math.Max(0,StudioClientHeight-88):0;
        // The reference rail continues below its feature tile: fill the column but do not move the feature to the bottom.
        RailFeatureButton.Margin=reference?new Thickness(-1,8,-17,49):new Thickness(0,8,0,0);
        SceneRailColumn.Width = wide ? new GridLength(StudioClientWidth>=1460?1.074:1, GridUnitType.Star) : new GridLength(0);
        Grid.SetRow(SceneRail,wide ? 0 : 1);
        Grid.SetColumn(SceneRail,wide ? 1 : 0);
        SceneRail.Margin = wide ? new Thickness(StudioClientWidth>=1460?16:12,StudioClientWidth>=1460?-9:0,0,0) : new Thickness(0,10,0,0);
        int columns = StudioClientWidth >= 900 ? 4 : StudioClientWidth >= 600 ? 2 : 1;
        DashMetrics.Columns = DashScenes.Columns = LooksScenes.Columns = DashActions.Columns = WallSceneChoices.Columns = columns;
    }
    private void OpenSceneRoute(object sender, RoutedEventArgs e)
    {
        if (sender is Button {Tag: string id})
        {
            var route = id switch { "gaming" => GamingNav,"system-care" => SystemCareNav,"modes" => ModesNav,"widgets" => WidgetsNav,_ => null };
            if (route is not null) route.IsChecked = true;
        }
    }
    private void ToggleActivityPanel(object sender, RoutedEventArgs e)
    {
        ActivityPanel.Visibility = ActivityPanel.IsVisible ? Visibility.Collapsed : Visibility.Visible;
        if(ActivityPanel.IsVisible){StudioSearchPanel.Visibility=Visibility.Collapsed;CloseActivityButton.Focus();}
        else ActivityButton.Focus();
    }
    private void RememberStudioNotice(string text)
    {
        if (sessionNotices.LastOrDefault()?.Text != text)
        {
            if (sessionNotices.Count == 5) sessionNotices.Dequeue();
            int colon=text.IndexOf(':');
            sessionNotices.Enqueue(new(colon<0?text:text[..colon].Trim(),colon<0?"":text[(colon+1)..].Trim(),
                DateTimeOffset.Now.ToString("HH:mm"),text,
                (Geometry)FindResource(text.StartsWith(TranslateStudio("Оформление"),StringComparison.Ordinal)?"IconLooksNav":text.Contains(TranslateStudio("библиотек"),StringComparison.OrdinalIgnoreCase)?"IconWallpaperNav":"IconDiagnosticsNav")));
        }
        DashRecent.Visibility=sessionNotices.Count==0?Visibility.Visible:Visibility.Collapsed;
        DashRecentRows.ItemsSource=sessionNotices.Reverse().Take(4).ToArray();
        ActivityRows.ItemsSource=sessionNotices.Reverse().ToArray();
        ActivityText.Text=TranslateStudio("События сессии")+": "+sessionNotices.Count;
    }
    private void InitializeDashboard()
    {
        SourceInitialized += (_,_) => UpdateNativeCaption();
        var t = dashTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(5) };
        t.Tick += (_,_) => ReadDashboard();
        OverviewPage.IsVisibleChanged += (_,_) => SyncDashboardSubscription();
        StateChanged += (_,_) => SyncDashboardSubscription();
        Closed += (_,_) => { ++dashGeneration; t.Stop(); };
    }
    private bool DashboardVisible => ready && !safeMode && !readOnly && !gaming && IsVisible &&
        WindowState != WindowState.Minimized && OverviewPage.IsVisible;
    private void SyncDashboardSubscription()
    {
        if (dashTimer is null) return;
        ++dashGeneration;
        dashTimer.Stop();
        DashMode.Text=TranslateStudio(gaming ? "Игровой режим" : "Обычный режим");
        dashCpuObservation.Reset();
        if (!DashboardVisible)
        {
            foreach (var (label,bar) in new[]{ (DashCpu,BarCpu), (DashGpu,BarGpu), (DashRam,BarRam), (DashDisk,BarDisk) })
                SetGauge(label,bar,null);
            return;
        }
        ReadDashboard();
        dashTimer.Start();
    }
    private void SetGauge(TextBlock text, ProgressBar bar, double? value, string? description=null)
    {
        bool valid = value is >=0 and <=100;
        text.Text = valid ? description ?? $"{value:F0} %" : "—";
        // Do not turn a route change into a reading or erase its recent snapshot.
        if(DashboardVisible) KeepDraftReading(bar==BarCpu?"cpu":bar==BarGpu?"gpu":bar==BarRam?"ram":"disk",valid?text.Text:null);
        bar.Visibility = valid ? Visibility.Visible : Visibility.Hidden;
        bar.Value = valid ? value!.Value : 0;
        var line = bar == BarCpu ? TrendCpu : bar == BarGpu ? TrendGpu : bar == BarRam ? TrendRam : TrendDisk;
        if (line.Tag is not Queue<double> history) line.Tag = history = new();
        var fill=bar==BarCpu?FillCpu:bar==BarGpu?FillGpu:bar==BarRam?FillRam:null;
        fill?.Points.Clear();
        if (!valid) { history.Clear(); line.Points.Clear(); return; }
        if(history.Count==24) history.Dequeue();
        history.Enqueue(value!.Value);
        line.Points.Clear();
        if (history.Count<2) return;
        int i=0;
        foreach(double observation in history)
            line.Points.Add(new Point(i++*115d/(history.Count-1),14d-observation*.13));
        if(fill is not null)
        {
            fill.Points.Add(new Point(0,15)); foreach(var p in line.Points)fill.Points.Add(p);
            fill.Points.Add(new Point(115,15));
        }
    }
    private void ReadCapacity()
    {
        string? path = Path.GetPathRoot(store.DirectoryPath);
        double? pct=null, available=null;
        if (path is { Length:3 } && char.IsAsciiLetter(path[0]) && path[1]==':')
        {
            try
            {
                var volume = new DriveInfo(path);
                if (volume.DriveType==DriveType.Fixed && volume.IsReady && volume.TotalSize>0)
                {
                    long free=volume.AvailableFreeSpace, size=volume.TotalSize;
                    if (free>=0 && free<=size) { pct=(size-free)*100.0/size; available=free/1073741824d; }
                }
            }
            catch(Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        SetGauge(DashDisk,BarDisk,pct);
        CareCapacity.Text = available is double gb ?
            (studioOptions.English ? $"{gb:F1} GiB free" : $"{gb:F1} ГиБ свободно") : TranslateStudio("Недоступно");
        CareCapacityPercent.Text = pct is double p ? $"{p:F0}%" : "—";
        CareUsedArc.Data=CapacityArc(pct);
        CareCapacityPercent.ToolTip=TranslateStudio("Использовано");
    }
    private async void ReadDashboard()
    {
        if (!DashboardVisible) { if (dashTimer?.IsEnabled==true) SyncDashboardSubscription(); return; }
        DashMode.Text = TranslateStudio(gaming ? "Игровой режим" : "Обычный режим");
        DashDisplays.Text = studioOptions.English ? $"Displays: {MonitorList.Children.Count}" : $"Мониторы: {MonitorList.Children.Count}";
        DashWidgetCount.Text=StudioWidgetSummary.Text;
        // The dashboard consumes existing demand brokers only. It never enumerates processes or user files.
        var shared=NamedRuntimePilot.ReadV14SystemOnDemand();
        SetGauge(DashCpu,BarCpu,dashCpuObservation.Observe(ReadOnlySystemCounters.Cpu(shared)));
        var ram=ReadOnlySystemCounters.Memory(shared);
        SetGauge(DashRam,BarRam,ram is { } m ? 100.0*(m.Total-m.Available)/m.Total : null);
        ReadCapacity();
        if (dashReadPending) return;
        int epoch=dashGeneration;
        dashReadPending=true;
        try
        {
            var gpu=await ProcessLoad.SharedGpu.Read();
            if (DashboardVisible && epoch==dashGeneration)
            {
                SetGauge(DashGpu,BarGpu,gpu.Value.Usage);
                KeepDraftReading("vram",gpu.Value.UsedBytes is ulong bytes && gpu.Value.CapacityBytes is ulong cap && cap>0 && bytes<=cap
                    ? $"{bytes/1073741824d:F1} GiB" : null);
            }
        }
        catch(Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
        { if (DashboardVisible && epoch==dashGeneration) { SetGauge(DashGpu,BarGpu,null); KeepDraftReading("vram",null); } }
        finally { dashReadPending=false; }
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll", ExactSpelling=true)]
    [System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref int value,int bytes);

    private void UpdateNativeCaption()
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if(hwnd==IntPtr.Zero || !OperatingSystem.IsWindowsVersionAtLeast(10,0,19041)) return;
        // Retain genuine system buttons, snap, system menu, keyboard and accessibility.
        int dark = !SystemParameters.HighContrast && (RenderedStudioAppearance.Theme=="Dark" || RenderedStudioAppearance.Theme=="System" && !WindowsIntegration.IsLight()) ? 1:0;
        _=DwmSetWindowAttribute(hwnd,20,ref dark,sizeof(int));
    }
}
