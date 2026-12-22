using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Nexora.Core;
using Path = System.IO.Path;

namespace Nexora.App;

public partial class MainWindow
{
    internal async Task VerifyStudioScenesAsync(string dir)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Environment.GetEnvironmentVariable("RUNNER_OS")!="Windows" || desktopAllowed || desktopWidgetsReady ||
            Directory.Exists(Path.Combine(dir,"design-evidence")))
            throw new InvalidOperationException("Needs a new isolated hosted fixture.");
        var proof=Path.Combine(dir,"design-evidence"); Directory.CreateDirectory(proof);
        // Actual window content, using the existing Studio controls. No screen scraping, no user desktop or installer.
        Width=1440; Height=900;
        Change(prefs with {Theme="Dark", Accent="#9D87FF", ReduceMotion=true});
        HomeNav.IsChecked=true; UpdateLayout();
        void Capture(string name) { PageScroll.ScrollToTop(); UpdateLayout(); CaptureStudioClient(Path.Combine(proof,name+".png")); }
        foreach(var scene in Scenes)
        {
            LooksNav.IsChecked=true;
            var choice=LooksScenes.Children.OfType<Button>().Single(x=>Equals(x.Tag,scene.Id));
            choice.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (CurrentScene.Id!=scene.Id || (scene!=Scenes[0] && ReadStudioOptions(dir,false).Scene!=scene.Id) ||
                !(ResourceBrush("SceneCover") is ImageBrush {ImageSource: not null}) ||
                StudioContrast(((SolidColorBrush)ResourceBrush("Ink")).Color,((SolidColorBrush)ResourceBrush("Ground")).Color)<4.5)
                throw new InvalidOperationException("Theme selection/persistence/contrast: "+scene.Id);
            HomeNav.IsChecked=true;
            await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Capture("overview-"+scene.Id);
        }
        DashScenes.Children.OfType<Button>().First().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        ActivityButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if(!ActivityPanel.IsVisible || !ActivityText.Text.Contains("Liquid Aurora",StringComparison.Ordinal))
            throw new InvalidOperationException("Session activity did not display selected theme.");
        Capture("activity"); ActivityButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        StudioSearchButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        StudioSearchBox.Text="wallpaper";
        if(!StudioSearchPanel.IsVisible || StudioCommands.Items.Count==0) throw new InvalidOperationException("Command palette.");
        Capture("command-palette"); CloseStudioSearch();
        WallpaperNav.IsChecked=true;
        foreach(var scene in Scenes)
            if(!await ImportBundledSceneAsync(scene.Id)) throw new InvalidOperationException("Pack import: "+scene.Id);
        if (!await ImportBundledSceneAsync("sakura") || WallLibrary.List().Length!=4 ||
            await ImportBundledSceneAsync("../x") || MediaGrid.Items.Count!=4)
            throw new InvalidOperationException("Local gallery inclusion or deduplication.");
        StudioSceneGallery.IsExpanded=false;
        MediaGrid.SelectedIndex=0;
        await WaitForGalleryPaint(false);
        VerifyStudioEveryModule(proof);
        HomeNav.IsChecked=true;
        foreach(var route in studioCommands)
        {
            route.Route.ApplyTemplate();
            if(route.Route.Template.FindName("ShellGlyph",route.Route) is not Viewbox {Child: Canvas canvas} ||
                canvas.Children.OfType<System.Windows.Shapes.Path>().Single().Data is not Geometry icon || icon.Bounds.IsEmpty || icon.Bounds.Left < -0.02 || icon.Bounds.Top < -0.02 || icon.Bounds.Right > 24.02 || icon.Bounds.Bottom > 24.02)
                throw new InvalidOperationException("Unconverted icon: "+route.Label);
        }
        async Task WaitForGalleryPaint(bool referenceSize)
        {
            PageScroll.ScrollToTop(); UpdateLayout();
            var timer=System.Diagnostics.Stopwatch.StartNew();
            int readable=0; double tileWidth=0, ctaTop=0; int columns=0;
            do
            {
                await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                UpdateLayout();
                var current=wallpaperStudioImages.Where(i=>i.IsLoaded && i.IsVisible &&
                    i.DataContext is GalleryCard { Item.Picture: {} entry } && Equals(i.Tag,entry) &&
                    i.Source is System.Windows.Media.Imaging.BitmapSource {PixelWidth: >0,PixelHeight: >0} &&
                    i.Parent is FrameworkElement tile && FindWallpaperStudioViewport(MediaGrid) is {} view && WallpaperStudioTileInView(tile,view))
                    .Select(i=>((GalleryCard)i.DataContext).Item.Key).Distinct().Count();
                readable=current;
                columns=FindGalleryGrid(MediaGrid)?.Columns ?? 0;
                tileWidth=(MediaGrid.Tag as GalleryTileSize)?.Width ?? 0;
                ctaTop=ApplyMedia.TranslatePoint(new Point(),Inspector).Y;
                if(current==4 && (MediaStill.Source is System.Windows.Media.Imaging.BitmapSource { PixelWidth: >0 }) &&
                   (!referenceSize || (columns is >=3 and <=4 && tileWidth>=205 && Inspector.ActualHeight>=560 &&
                     ApplyMedia.IsVisible && ctaTop>=0 && ctaTop+ApplyMedia.ActualHeight<=Inspector.ActualHeight)))
                {
                    File.WriteAllText(Path.Combine(proof,referenceSize ? "gallery-reference-ready.json" : "gallery-window-ready.json"),
                         JsonSerializer.Serialize(new{readable,columns,tileWidth,inspectorHeight=Inspector.ActualHeight,ctaTop,
                         ctaBottom=ctaTop+ApplyMedia.ActualHeight,elapsedMs=timer.ElapsedMilliseconds}));
                    return;
                }
                await Task.Delay(45);
            } while(timer.ElapsedMilliseconds<9000);
            throw new InvalidOperationException($"Gallery paint incomplete: wide={referenceSize}; decoded={readable}; columns={columns}; width={tileWidth}; inspector={Inspector.ActualHeight}; CTA={ctaTop}.");
        }
        // A TextBlock below Expander must not inherit the Windows black ControlText in dark styles.
        var inspectorContrast = new System.Collections.Generic.Dictionary<string,double>(StringComparer.Ordinal);
        var profileTitleContrast=new System.Collections.Generic.Dictionary<string,System.Collections.Generic.Dictionary<string,double>>(StringComparer.Ordinal);
        void CheckProfileTitles(string mode)
        {
            ModesNav.IsChecked=true; UpdateLayout();
            var sampled=new System.Collections.Generic.Dictionary<string,double>(StringComparer.Ordinal);
            foreach(var item in StudioModeCards.Items.OfType<ListBoxItem>().Where(x=>x.IsVisible))
            {
                string name=System.Windows.Automation.AutomationProperties.GetName(item);
                item.ApplyTemplate();
                if(item.Content is not StackPanel body || body.Children.OfType<TextBlock>().FirstOrDefault() is not {} title ||
                   !title.IsVisible || title.Text!=name ||
                   title.Foreground is not SolidColorBrush fg || ResourceBrush("Ink") is not SolidColorBrush ink || fg.Color!=ink.Color ||
                   item.Template.FindName("ProfileChrome",item) is not Border { Background: SolidColorBrush bg } ||
                   StudioContrast(fg.Color,bg.Color)<4.5) throw new InvalidOperationException($"Actual profile title contrast: {mode}/{name}.");
                sampled.Add(name,StudioContrast(fg.Color,bg.Color));
            }
            if(sampled.Count!=5) throw new InvalidOperationException("Five product preset labels must be measured.");
            profileTitleContrast.Add(mode,sampled);
            LooksNav.IsChecked=true;
        }
        void CheckInspector(string mode)
        {
            WidgetsNav.IsChecked=true; UpdateLayout();
            if (!StudioWidgetInspectorTitle.IsVisible || StudioWidgetInspectorTitle.Foreground is not SolidColorBrush fg ||
                ResourceBrush("Ink") is not SolidColorBrush intended || fg.Color != intended.Color ||
                ResourceBrush("Panel") is not SolidColorBrush panel || StudioContrast(fg.Color,panel.Color)<4.5)
                throw new InvalidOperationException("Widget inspector title contrast: "+mode);
            inspectorContrast.Add(mode,StudioContrast(fg.Color,panel.Color));
            CheckProfileTitles(mode);
            LooksNav.IsChecked=true;
        }
        CheckInspector("dark");
        LooksNav.IsChecked=true; LightTheme.IsChecked=true; Capture("appearance-light"); CheckInspector("light");
        OledTheme.IsChecked=true; Capture("appearance-oled"); CheckInspector("oled");
        SystemTheme.IsChecked=true; Capture("appearance-system");
        DarkTheme.IsChecked=true;
        LooksScenes.Children.OfType<Button>().Single(b=>Equals(b.Tag,"sakura")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        CheckProfileTitles("sakura-dark");
        LooksScenes.Children.OfType<Button>().First().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Width=760; Height=620; HomeNav.IsChecked=true; UpdateLayout(); Capture("overview-compact");
        if (PageScroll.ExtentWidth>PageScroll.ViewportWidth+1 || Grid.GetRow(SceneRail)!=1)
            throw new InvalidOperationException("Compact dashboard does not reflow.");
        StudioNavCompact.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Capture("overview-icon-rail");
        if (!StudioIconsOnly || Math.Abs(Sidebar.ActualWidth-62)>1) throw new InvalidOperationException("Icon rail.");
        // A narrow return must stack these panels without overlapping the source controls.
        GamingNav.IsChecked=true; UpdateLayout();
        if(Grid.GetRow(GameLibraryCard)!=1 || GameLibraryCard.TranslatePoint(new Point(),GamingPage).Y<=GamingHeroCard.ActualHeight-1)
            throw new InvalidOperationException("Compact gaming layout overlaps.");
        ModesNav.IsChecked=true; UpdateLayout();
        var compactItems=StudioModeCards.Items.OfType<ListBoxItem>().Where(x=>x.IsVisible).ToArray();
        if(compactItems.Length!=5 || compactItems.Any(x=>x.ActualWidth<110)) throw new InvalidOperationException("Compact profiles.");
        SystemCareNav.IsChecked=true; UpdateLayout();
        if(Grid.GetRow(CareShortcuts)!=1 || !CareReviewCategories.IsVisible) throw new InvalidOperationException("Compact care actions.");
        DiagnosticsNav.IsChecked=true; UpdateLayout();
        if(MonitoringCards.Columns!=1 || MonitoringCards.Children.Count!=4) throw new InvalidOperationException("Compact monitoring layout.");
        File.WriteAllText(Path.Combine(proof,"module-compact-layout.json"),JsonSerializer.Serialize(new{clientWidth=StudioRoot.ActualWidth,
            monitoringColumns=MonitoringCards.Columns,profiles=(int)StudioModeCards.Tag,careStacked=true,gamingStacked=true}));
        HomeNav.IsChecked=true;
        // The Actions VM often has only a 1024px monitor. Keep its actual client frames above.
        // Separately arrange the exact SAME loaded control tree at the reference's DIPs in a WPF Viewbox.
        // This is a true native layout render, not a physical 1672px monitor or a scaled bitmap.
        StudioNavCompact.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var referenceHost=new Viewbox { Stretch=Stretch.Uniform };
        Content=null; referenceHost.Child=StudioRoot; Content=referenceHost;
        try
        {
            StudioRoot.Width=1672; StudioRoot.Height=941;
            UpdateLayout(); ResizeLayout(); UpdateLayout();
            if(Math.Abs(StudioRoot.ActualWidth-1672)>0.1 || Math.Abs(StudioRoot.ActualHeight-941)>0.1 ||
                Grid.GetColumn(SceneRail)!=1 || Grid.GetRow(SceneRail)!=0 || SceneRail.ActualWidth<240)
                throw new InvalidOperationException("The reference-size client did not establish its native wide layout.");
            foreach(var scene in Scenes)
            {
                LooksNav.IsChecked=true;
                LooksScenes.Children.OfType<Button>().Single(b=>Equals(b.Tag,scene.Id)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                HomeNav.IsChecked=true; UpdateLayout();
                await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Capture("reference-layout-"+scene.Id);
            }
            LooksNav.IsChecked=true;
            LooksScenes.Children.OfType<Button>().First().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            HomeNav.IsChecked=true; UpdateLayout();
            object Rect(FrameworkElement element)
            {
                var point=element.TranslatePoint(new Point(),StudioRoot);
                return new {x=point.X,y=point.Y,width=element.ActualWidth,height=element.ActualHeight};
            }
            File.WriteAllText(Path.Combine(proof,"reference-geometry.json"),JsonSerializer.Serialize(new
            {
                unit="WPF client DIPs", type="Same loaded Studio visual tree laid out inside hosted Viewbox; not monitor capture",
                client=Rect(StudioRoot),sidebar=Rect(Sidebar),hero=Rect(StudioHero),rail=Rect(SceneRail),
                metrics=Rect(DashMetrics),actions=Rect(DashActions),covers=Rect(DashScenes)
            },new JsonSerializerOptions{WriteIndented=true}));
            WallpaperNav.IsChecked=true; await WaitForGalleryPaint(true); Capture("reference-layout-wallpapers");
            WidgetsNav.IsChecked=true; Capture("reference-layout-widgets");
            GamingNav.IsChecked=true; UpdateLayout();
            if(Grid.GetColumn(GameLibraryCard)!=1 || Grid.GetRow(GameLibraryCard)!=0 ||
                GamingHeroCard.ActualWidth<410 || GameLibraryCard.ActualWidth<330 || !GamingButton.IsVisible || !GameChoose.IsVisible)
                throw new InvalidOperationException("Wide gaming cards or existing game commands not visible.");
            Capture("reference-layout-gaming-boost");
            var gamingGeometry=new{hero=Rect(GamingHeroCard),library=Rect(GameLibraryCard),primary=Rect(GamingButton)};

            ModesNav.IsChecked=true; UpdateLayout();
            var cards=StudioModeCards.Items.OfType<ListBoxItem>().Where(x=>x.IsVisible).ToArray();
            if(cards.Length!=5 || cards.Any(x=>x.ActualWidth<230 || x.ActualHeight<100) ||
                Math.Abs(cards[0].TranslatePoint(new Point(),StudioModeCards).Y-cards[2].TranslatePoint(new Point(),StudioModeCards).Y)>1 ||
                cards[3].TranslatePoint(new Point(),StudioModeCards).Y<cards[0].ActualHeight-1)
                throw new InvalidOperationException("Expected 3 + 2 genuine preset cards.");
            var saved=prefs;
            StudioModeCards.SelectedIndex=3; UpdateLayout();
            if(ModePresetSelect.SelectedIndex!=3 || ModePreviewName.Text!="Ночь" || prefs!=saved)
                throw new InvalidOperationException("Profile selector must preview without applying.");
            StudioModeCards.SelectedIndex=0; UpdateLayout();
            Capture("reference-layout-profiles");
            var profileGeometry=cards.Select(x=>Rect(x)).ToArray();

            SystemCareNav.IsChecked=true; UpdateLayout();
            if(Grid.GetRow(CareShortcuts)!=0 || Grid.GetColumn(CareShortcuts)!=1 || !DeepAudit.IsVisible ||
                !GameAudit.IsVisible || !CareReviewCategories.IsVisible || !CacheAnalysis.IsVisible ||
                (CareCapacityPercent.Text=="—" && CareUsedArc.Data is not null))
                throw new InvalidOperationException("Capacity or safe actions inconsistent.");
            Capture("reference-layout-system-care");
            var careGeometry=new{volume=Rect(CareVolumeCard),audits=Rect(CareShortcuts),capacity=CareCapacityPercent.Text,
                ring=CareUsedArc.Data is not null, action=Rect(CareReviewCategories)};

            DiagnosticsNav.IsChecked=true; UpdateLayout();
            // The product timer, not a QA sampler, supplies up to 30 unique measurements.
            // NVML is optional, especially on hosted software GPUs. Real absence is rendered as absence.
            var watch=System.Diagnostics.Stopwatch.StartNew();
            while(watch.ElapsedMilliseconds<7200 && (MonitorRamLine.Points.Count<2 || MonitorCpuLine.Points.Count<2))
                await Task.Delay(150);
            if(MonitoringCards.Columns!=2 || MonitoringCards.Children.Count!=4 ||
                MonitoringCards.Children.OfType<Border>().Any(x=>x.ActualWidth<300 || x.ActualHeight<110) ||
                MonitorRamLine.Points.Count<2 || MonitorGpuValue.Text=="—" && MonitorGpuLine.Points.Count!=0 ||
                MonitorDiskValue.Text=="—" && MonitorDiskBar.IsVisible)
                throw new InvalidOperationException("Native monitoring layout, fresh RAM samples or unavailable policy failed.");
            Capture("reference-layout-monitoring");
            File.WriteAllText(Path.Combine(proof,"module-reference-layout.json"),JsonSerializer.Serialize(new{
                client=Rect(StudioRoot),gaming=gamingGeometry,profiles=profileGeometry,care=careGeometry,
                monitorCards=MonitoringCards.Children.OfType<Border>().Select(x=>Rect(x)).ToArray(),
                monitor=new{cpu=MonitorCpuValue.Text,cpuSamples=MonitorCpuLine.Points.Count,gpu=MonitorGpuValue.Text,
                    gpuSamples=MonitorGpuLine.Points.Count,ram=MonitorRamValue.Text,ramSamples=MonitorRamLine.Points.Count,
                    disk=MonitorDiskValue.Text, diskBar=MonitorDiskBar.IsVisible}},new JsonSerializerOptions{WriteIndented=true}));
        }
        finally
        {
            referenceHost.Child=null; Content=null;
            StudioRoot.ClearValue(WidthProperty); StudioRoot.ClearValue(HeightProperty); Content=StudioRoot;
            UpdateLayout(); ResizeLayout();
        }
        if(desktopWidgets!=null || desktopAllowed || TrayAvailable || File.Exists(DesktopWidgetFile))
            throw new InvalidOperationException("The design fixture must never activate the desktop.");
        File.WriteAllText(Path.Combine(proof,"render.json"),JsonSerializer.Serialize(new
        {
            schema="nexora.studio.liquid-aurora-2", execution="Windows hosted / real WPF window / RenderTargetBitmap",
            physical=false, inspectorContrast, profileTitleContrast, captures=Directory.GetFiles(proof,"*.png").Length, routes=studioCommands.Length,
            themes=Scenes.Select(x=>x.Id), imported=WallLibrary.List().Length, desktopApplied=false,
            buildCommit=Environment.GetEnvironmentVariable("GITHUB_SHA")
        },new JsonSerializerOptions{WriteIndented=true}));
    }
}
