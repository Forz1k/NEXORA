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
        if(shellTrail.Count!=1 || shellTrail[0]!=HomeNav || shellCursor!=0 || HeaderBack.IsEnabled || HeaderForward.IsEnabled)
            throw new InvalidOperationException("Initial shell history must contain exactly Overview.");
        void Capture(string name) { PageScroll.ScrollToTop(); UpdateLayout(); CaptureStudioClient(Path.Combine(proof,name+".png")); }
        var signatureReceipts=new System.Collections.Generic.Dictionary<string,object>(StringComparer.Ordinal);
        foreach(var scene in Scenes)
        {
            LooksNav.IsChecked=true;
            var choice=LooksScenes.Children.OfType<Button>().Single(x=>Equals(x.Tag,scene.Id));
            choice.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));AppearanceApplyScene.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (CurrentScene.Id!=scene.Id || (scene!=Scenes[0] && ReadStudioOptions(dir,false).Scene!=scene.Id) ||
                !(ResourceBrush("SceneCover") is ImageBrush {ImageSource: not null}) ||
                StudioContrast(((SolidColorBrush)ResourceBrush("Ink")).Color,((SolidColorBrush)ResourceBrush("Ground")).Color)<4.5)
                throw new InvalidOperationException("Theme selection/persistence/contrast: "+scene.Id);
            if(ResourceBrush("SceneSignature") is not DrawingBrush {IsFrozen:true,Drawing:DrawingGroup signature} ||
               signature.Children.Count<4 || ResourceBrush("SceneBloom") is not RadialGradientBrush {IsFrozen:true})
                throw new InvalidOperationException("The selected signature is missing, animated, or not rendered natively.");
            var roleCoverage=new System.Collections.Generic.Dictionary<string,double>(StringComparer.Ordinal);
            foreach(string role in new[]{"RoleCpu","RoleGpu","RoleRam","RoleDisk","RoleWarm"})
            {
                if(ResourceBrush(role+"Ink") is not SolidColorBrush fg ||
                   ResourceBrush(role+"Surface") is not LinearGradientBrush {IsFrozen:true} material)
                    throw new InvalidOperationException("Missing native channel material: "+role);
                double worst=material.GradientStops.Min(x=>StudioContrast(fg.Color,x.Color));
                if(worst<4.5) throw new InvalidOperationException($"Insufficient contrast: {scene.Id} / {role} / {worst:F2}");
                roleCoverage.Add(role,worst);
            }
            signatureReceipts.Add(scene.Id,new{nativeDrawingCount=signature.Children.Count,functionalInkMin=roleCoverage});
            HomeNav.IsChecked=true;
            await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Capture("overview-"+scene.Id);
        }
        File.WriteAllText(Path.Combine(proof,"signature-materials.json"),JsonSerializer.Serialize(signatureReceipts));
        LooksNav.IsChecked=true;LooksScenes.Children.OfType<Button>().First().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));AppearanceApplyScene.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        HomeNav.IsChecked=true;
        var preRecommendation=cachedWallpaperEntries.Length;
        DashScenes.Children.OfType<Button>().First().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if(!WallpaperPage.IsVisible || selectedRecommendation!="aurora" || cachedWallpaperEntries.Length!=preRecommendation)
            throw new InvalidOperationException("Recommended artwork must navigate without importing or applying.");
        StudioSceneGallery.IsExpanded=false;HomeNav.IsChecked=true;
        ActivityButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if(!ActivityPanel.IsVisible || ActivityRows.Items.OfType<StudioSessionNotice>().All(x=>!x.Text.Contains("Liquid Aurora",StringComparison.Ordinal)) || ActivityRows.Items.Count!=sessionNotices.Count)
            throw new InvalidOperationException("Session activity did not display selected theme.");
        Capture("activity"); ActivityButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        StudioSearchButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        StudioSearchBox.Text="wallpaper";
        if(!StudioSearchPanel.IsVisible || StudioCommands.Items.Count==0) throw new InvalidOperationException("Command palette.");
        Capture("command-palette");
        // Exercise the real WPF routed keyboard entry point without sending keys to Windows or another app.
        var keySource=PresentationSource.FromVisual(StudioSearchBox) ?? throw new InvalidOperationException("No WPF input source.");
        var enter=new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,keySource,0,System.Windows.Input.Key.Enter)
            {RoutedEvent=System.Windows.Input.Keyboard.KeyDownEvent};
        StudioSearchBox.RaiseEvent(enter);
        if(!enter.Handled || StudioSearchPanel.IsVisible || !WallpaperPage.IsVisible || StudioSearchButton.FocusVisualStyle==null)
            throw new InvalidOperationException("Keyboard search selection, focus treatment or close failed.");

        WallpaperNav.IsChecked=true;
        foreach(var scene in Scenes)
            if(!await ImportBundledSceneAsync(scene.Id)) throw new InvalidOperationException("Pack import: "+scene.Id);
        if (!await ImportBundledSceneAsync("sakura") || WallLibrary.List().Length!=4 ||
            await ImportBundledSceneAsync("../x") || MediaGrid.Items.Count!=4)
            throw new InvalidOperationException("Local gallery inclusion or deduplication.");
        // Original four scene imports above retain their individual validation. Expand using exactly
        // the product's optional collection button, then exercise a second duplicate import.
        async Task RunCollection()
        {
            AddArtCollection.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var watch=System.Diagnostics.Stopwatch.StartNew();
            while(sceneCollectionBusy && watch.ElapsedMilliseconds<20000) await Task.Delay(35);
            if(sceneCollectionBusy || WallLibrary.List().Length!=8 || MediaGrid.Items.Count!=8 || desktopAllowed ||
               !BundledSceneStatus.Text.EndsWith("8 / 8",StringComparison.Ordinal))
                throw new InvalidOperationException("The product collection did not import eight unique local pictures.");
        }
        await RunCollection(); await RunCollection();
        var dims=WallLibrary.List().Select(entry=>{
            var png=WallLibrary.Read(entry);
            var expected=ShippedWallArt.Single(x=>x.Name==entry.Title);
            if(png.Width!=expected.Width || png.Height!=expected.Height || entry.Length<=0) throw new InvalidOperationException("Wrong imported artwork size.");
            return new{title=entry.Title,png.Width,png.Height,bytes=entry.Length};
        }).ToArray();
        File.WriteAllText(Path.Combine(proof,"collection-import.json"),JsonSerializer.Serialize(dims));
        StudioSceneGallery.IsExpanded=false;
        MediaGrid.SelectedIndex=0;
        await WaitForGalleryPaint(false);
        var selected=MediaGrid.SelectedItem as GalleryCard ?? throw new InvalidOperationException("Missing selected gallery card.");
        var tile=MediaGrid.ItemContainerGenerator.ContainerFromItem(selected) as ListBoxItem ?? throw new InvalidOperationException("No gallery tile.");
        var star=FindFavorite(tile) ?? throw new InvalidOperationException("Card favorite unavailable.");
        star.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if(!Choice(selected.Item.Key).Favorite || !Catalog.ReadChoices()[selected.Item.Key].Favorite) throw new InvalidOperationException("Favorite was not persisted.");
        StarMedia.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if(MediaGrid.Items.Count!=1 || SelectedMedia?.Key!=selected.Item.Key) throw new InvalidOperationException("Favorites filter failed.");
        AllMedia.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if(MediaGrid.Items.Count!=8) throw new InvalidOperationException("Library filter failed.");
        static Button? FindFavorite(DependencyObject node)
        {
            if(node is Button { DataContext: GalleryCard } candidate && candidate.ToolTip as string=="Добавить или убрать из избранного") return candidate;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++) if(FindFavorite(VisualTreeHelper.GetChild(node,i)) is {} b) return b;
            return null;
        }
        await VerifyStudioEveryModule(proof,()=>WaitForGalleryPaint(false));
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
            var rows=MediaGrid.Items.OfType<GalleryCard>().ToArray();
            if(rows.Length!=8) throw new InvalidOperationException("Expected 8 genuine records.");
            System.Collections.Generic.HashSet<string> ReadyKeys() => wallpaperStudioImages.Where(i=>i.IsLoaded && i.IsVisible &&
                i.DataContext is GalleryCard {Item.Picture: {} entry} && Equals(i.Tag,entry) &&
                i.Source is System.Windows.Media.Imaging.BitmapSource {PixelWidth: >0,PixelHeight: >0} &&
                i.Parent is FrameworkElement tile && FindWallpaperStudioViewport(MediaGrid) is {} view && WallpaperStudioTileInView(tile,view))
                .Select(i=>((GalleryCard)i.DataContext).Item.Key).ToHashSet(StringComparer.Ordinal);
            var decoded=new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
            foreach(var row in rows)
            {
                if(decoded.Contains(row.Item.Key)) continue;
                MediaGrid.ScrollIntoView(row); UpdateLayout();
                var t=System.Diagnostics.Stopwatch.StartNew();
                do
                {
                    await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    decoded.UnionWith(ReadyKeys());
                    if(decoded.Contains(row.Item.Key)) break;
                    await Task.Delay(35);
                } while(t.ElapsedMilliseconds<4500);
                if(!decoded.Contains(row.Item.Key)) throw new InvalidOperationException("Visible row did not decode: "+row.Title);
            }
            FindGalleryGrid(MediaGrid)?.SetVerticalOffset(0); MediaGrid.ScrollIntoView(rows[0]); UpdateLayout();
            do
            {
                await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                UpdateLayout();
                readable=ReadyKeys().Count;
                columns=FindGalleryGrid(MediaGrid)?.Columns ?? 0;
                tileWidth=(MediaGrid.Tag as GalleryTileSize)?.Width ?? 0;
                ctaTop=ApplyMedia.TranslatePoint(new Point(),Inspector).Y;
                if(decoded.Count==8 && readable>=4 && MediaStill.Source is System.Windows.Media.Imaging.BitmapSource { PixelWidth: >0 } &&
                   ApplyMedia.IsVisible && ctaTop>=0 && ctaTop+ApplyMedia.ActualHeight<=Inspector.ActualHeight &&
                   (!referenceSize || (columns==3 && tileWidth>=205 && Inspector.ActualHeight>=560)) &&
                   (referenceSize || StudioClientWidth is <900 or >=1200 || narrowGallery || (columns==2 && tileWidth>=185)))
                {
                    File.WriteAllText(Path.Combine(proof,referenceSize ? "gallery-reference-ready.json" : "gallery-window-ready.json"),
                         JsonSerializer.Serialize(new{readable=decoded.Count,visibleDecoded=readable,columns,tileWidth,inspectorHeight=Inspector.ActualHeight,ctaTop,
                         ctaBottom=ctaTop+ApplyMedia.ActualHeight,elapsedMs=timer.ElapsedMilliseconds}));
                    return;
                }
                await Task.Delay(45);
            } while(timer.ElapsedMilliseconds<16000);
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
            if(sampled.Count!=(ModeImportedOption.Visibility==Visibility.Visible?7:6)||!sampled.ContainsKey("Новый профиль")||
               StudioModeCards.Items.OfType<ListBoxItem>().Where(c=>c.IsVisible&&c!=ProfileCreateItem&&c!=ProfileImportedItem)
                   .Select(ProfileSelectorKey).SequenceEqual(new[]{"games","work","stream","night","music"})==false)
                throw new InvalidOperationException("Five product preset labels, independent create action, and a real imported card only when present must be measured.");
            profileTitleContrast.Add(mode,sampled);
            LooksNav.IsChecked=true;
        }
        void CheckInspector(string mode)
        {
            WidgetsNav.IsChecked=true;SelectWidgetPane(EditorTab,new RoutedEventArgs()); UpdateLayout();
            if (!StudioWidgetInspectorTitle.IsVisible || StudioWidgetInspectorTitle.Foreground is not SolidColorBrush fg ||
                ResourceBrush("Ink") is not SolidColorBrush intended || fg.Color != intended.Color ||
                ResourceBrush("Panel") is not SolidColorBrush panel || StudioContrast(fg.Color,panel.Color)<4.5)
                throw new InvalidOperationException("Widget inspector title contrast: "+mode);
            inspectorContrast.Add(mode,StudioContrast(fg.Color,panel.Color));
            CheckProfileTitles(mode);
            LooksNav.IsChecked=true;
        }
        HomeNav.IsChecked=true; SettingsNav.IsChecked=true; WidgetsNav.IsChecked=true;SelectWidgetPane(EditorTab,new RoutedEventArgs());
        HeaderBack.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if(!SettingsPage.IsVisible || !HeaderForward.IsEnabled) throw new InvalidOperationException("Back did not restore Settings.");
        HeaderForward.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if(!WidgetsPage.IsVisible) throw new InvalidOperationException("Forward did not restore Widgets.");
        var stripButton=WidgetStripItems.Children.OfType<Button>().FirstOrDefault(x=>x.Content is MapRow {Kind:"cpu"});
        if(stripButton==null) throw new InvalidOperationException("Missing real CPU draft selector.");
        stripButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if(WidgetMapTarget.SelectedItem is not MapRow {Kind:"cpu"} || desktopWidgets!=null || (studioCommands.Any(c=>c.Route.IsKeyboardFocused) && !WidgetsNav.IsKeyboardFocused))
            throw new InvalidOperationException("Widget preview selector changed the wrong scope.");
        CheckInspector("dark");
        LooksNav.IsChecked=true; LightTheme.IsChecked=true; Capture("appearance-light"); CheckInspector("light");
        OledTheme.IsChecked=true; Capture("appearance-oled"); CheckInspector("oled");
        SystemTheme.IsChecked=true; Capture("appearance-system");
        DarkTheme.IsChecked=true;
        LooksScenes.Children.OfType<Button>().Single(b=>Equals(b.Tag,"sakura")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));AppearanceApplyScene.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        CheckProfileTitles("sakura-dark");
        LooksScenes.Children.OfType<Button>().First().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));AppearanceApplyScene.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Width=760; Height=620; HomeNav.IsChecked=true; UpdateLayout(); Capture("overview-compact");
        if (PageScroll.ExtentWidth>PageScroll.ViewportWidth+1 || Grid.GetRow(SceneRail)!=1)
            throw new InvalidOperationException("Compact dashboard does not reflow.");
        StudioNavCompact.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Capture("overview-icon-rail");
        if (!StudioIconsOnly || Math.Abs(Sidebar.ActualWidth-62)>1) throw new InvalidOperationException("Icon rail.");
        // A narrow return must stack these panels without overlapping the source controls.
        GamingNav.IsChecked=true; UpdateLayout();
        GameTab26.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));GameShowSettings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));PageScroll.ScrollToTop();UpdateLayout();
        if(Grid.GetRow(GameLibraryCard)!=1 || GameLibraryCard.TranslatePoint(new Point(),GamingPage).Y<=GamingHeroCard.ActualHeight-1)
            throw new InvalidOperationException("Compact gaming layout overlaps.");
        ModesNav.IsChecked=true; UpdateLayout();
        var compactItems=StudioModeCards.Items.OfType<ListBoxItem>().Where(x=>x.IsVisible).ToArray();
        if(compactItems.Length!=(ModeImportedOption.Visibility==Visibility.Visible?7:6)||compactItems[5]!=ProfileCreateItem||
            compactItems.Any(x=>x.ActualWidth<110)||!ProfileCreateDraft.IsVisible) throw new InvalidOperationException("Compact profiles and real create action.");
        SystemCareNav.IsChecked=true; UpdateLayout();
        if (careOptions.Parent != CarePlanOptionsHost || careAdvancedGroup.Parent != CarePlanOptionsHost ||
            CarePlanOptionsHost.Children.Contains(CacheAnalysis) || !CareExternalToolsHost.Children.Contains(nativeStorage) ||
            PermitCache.IsChecked==true || QuickClean.IsEnabled)
            throw new InvalidOperationException("System Care plan inputs, action and consent must stay separate.");
        if(Grid.GetRow(CareShortcuts)!=1 || !CareReviewCategories.IsVisible) throw new InvalidOperationException("Compact care actions.");
        DiagnosticsNav.IsChecked=true; UpdateLayout();
        if(MonitoringCards.Columns!=1 || MonitoringCards.Children.Count!=4) throw new InvalidOperationException("Compact monitoring layout.");
        File.WriteAllText(Path.Combine(proof,"module-compact-layout.json"),JsonSerializer.Serialize(new{clientWidth=StudioRoot.ActualWidth,
            monitoringColumns=MonitoringCards.Columns,profiles=(int)StudioModeCards.Tag,careStacked=true,gamingStacked=true}));
        HomeNav.IsChecked=true;
        // The Actions VM often has only a 1024px monitor. Keep its actual client frames above.
        // Separately arrange the same loaded WPF control tree, unscaled, inside a clipped Canvas.
        // This is a true native layout render, not a physical 1672px monitor or a scaled bitmap.
        StudioNavCompact.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var referenceHost=new Canvas { ClipToBounds=true };
        Content=null; referenceHost.Children.Add(StudioRoot); Content=referenceHost; Canvas.SetLeft(StudioRoot,0);Canvas.SetTop(StudioRoot,0);
        try
        {
            var languageLayouts=new System.Collections.Generic.List<object>();
            string[] verifiedEnglishTitles=["Overview","Appearance","Wallpapers","Widgets","Effects","Profiles","Gaming mode",
                "Lighting","Workshop","Launch panel","Cleanup","Settings","Monitoring"];
            foreach(int viewport in new[]{960,1280})
            {
                StudioRoot.Width=viewport; StudioRoot.Height=850; UpdateLayout(); ResizeLayout();
                foreach(int lang in new[]{1,0})
                {
                    StudioLanguage.SelectedIndex=lang;
                    await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.DataBind);
                    UpdateLayout();
                    var actualTitles=new System.Collections.Generic.List<string>();
                    int checkedLabels=0;double worstRoom=double.MaxValue;

                    foreach(var item in studioCommands)
                    {
                        item.Route.ApplyTemplate();
                        if(item.Route.Template.FindName("ShellNavLabel",item.Route) is not TextBlock label || string.IsNullOrWhiteSpace(label.Text) ||
                           label.ActualWidth<48 || label.ActualHeight<10 || label.ActualHeight>item.Route.ActualHeight+1)
                            throw new InvalidOperationException($"Navigation label at {viewport} / {lang}: {item.Label}");
                        string expected=lang==1?verifiedEnglishTitles[checkedLabels]:item.Label;
                        if(label.Text!=expected || !Equals(item.Route.Content,expected))
                            throw new InvalidOperationException($"Actual translation {viewport}/{lang}/{item.Label}: expected {expected}, displayed {label.Text}");
                        actualTitles.Add(label.Text);
                        var size=new FormattedText(label.Text,System.Globalization.CultureInfo.CurrentUICulture,label.FlowDirection,
                            new Typeface(label.FontFamily,label.FontStyle,label.FontWeight,label.FontStretch),label.FontSize,Brushes.Black,VisualTreeHelper.GetDpi(label).PixelsPerDip);
                        double room=label.ActualWidth-size.WidthIncludingTrailingWhitespace;worstRoom=Math.Min(worstRoom,room);
                        if(label.TextWrapping!=TextWrapping.NoWrap || room < -1.5)
                            throw new InvalidOperationException($"Navigation label would wrap or trim at {viewport}: {label.Text} ({room:F1}).");
                        checkedLabels++;
                    }
                    languageLayouts.Add(new{width=viewport,language=lang==0?"ru":"en",checkedLabels,actualTitles,worstRoom,searchWidth=StudioSearchButton.ActualWidth});
                }
            }
            File.WriteAllText(Path.Combine(proof,"responsive-labels.json"),JsonSerializer.Serialize(languageLayouts));
            StudioRoot.Width=1672; StudioRoot.Height=941;
            UpdateLayout(); ResizeLayout(); UpdateLayout();
            if(Math.Abs(StudioRoot.ActualWidth-1672)>0.1 || Math.Abs(StudioRoot.ActualHeight-941)>0.1 ||
                Grid.GetColumn(SceneRail)!=1 || Grid.GetRow(SceneRail)!=0 || SceneRail.ActualWidth<240)
                throw new InvalidOperationException("The reference-size client did not establish its native wide layout.");
            HomeNav.IsChecked=true; UpdateLayout();
            // The product's normal visible-only sampler supplies these values. Wait for observed points
            // rather than fabricating a pretty trend; return to Overview after explicitly selecting each theme.
            var wait=System.Diagnostics.Stopwatch.StartNew();
            while(TrendCpu.Points.Count<3 && wait.ElapsedMilliseconds<18000) await Task.Delay(180);
            foreach(var scene in Scenes)
            {
                LooksNav.IsChecked=true;UpdateLayout();
                LooksScenes.Children.OfType<Button>().Single(b=>Equals(b.Tag,scene.Id)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));AppearanceApplyScene.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(CurrentScene.Id!=scene.Id)throw new InvalidOperationException("Staged scene was not committed: "+scene.Id);
                HomeNav.IsChecked=true;UpdateLayout();await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Capture("reference-layout-"+scene.Id);
            }
            if(PageTitle.FontSize!=34 || StudioHeroTitle.FontSize!=18 || HomeNav.ActualHeight!=40 || HeaderShortcut.Visibility!=Visibility.Visible ||
               !(StudioArt.Background is ImageBrush {ImageSource: not null}) || RailThemePreview.ActualHeight<85 ||
               WidgetStripItems.Children.Count<5 || TrendCpu.Points.Count>24 ||
               (TrendCpu.Points.Count>=2 && FillCpu.Points.Count!=TrendCpu.Points.Count+2))
                throw new InvalidOperationException("Reference shell, artwork, actual widget selection or measured trend failed.");
            File.WriteAllText(Path.Combine(proof,"reference-style.json"),JsonSerializer.Serialize(new{navRow=HomeNav.ActualHeight,
                navText=HomeNav.FontSize,heroTitle=StudioHeroTitle.FontSize,primaryCta=WallpaperShortcut.ActualHeight,
                rightThemeCard=RailThemePreview.ActualHeight,widgetChoices=WidgetStripItems.Children.Count,
                cpuPoints=TrendCpu.Points.Count,ramPoints=TrendRam.Points.Count,gpuPoints=TrendGpu.Points.Count,
                source="Existing visible WPF product sampler; no pre-seeded history."}));
            LooksNav.IsChecked=true;
            LooksScenes.Children.OfType<Button>().First().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));AppearanceApplyScene.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            HomeNav.IsChecked=true; UpdateLayout();
            object Rect(FrameworkElement element)
            {
                var point=element.TranslatePoint(new Point(),StudioRoot);
                return new {x=point.X,y=point.Y,width=element.ActualWidth,height=element.ActualHeight};
            }
            File.WriteAllText(Path.Combine(proof,"reference-geometry.json"),JsonSerializer.Serialize(new
            {
                unit="WPF client DIPs", type="Same loaded Studio visual tree laid out inside unscaled clipped Canvas; not monitor capture",
                client=Rect(StudioRoot),sidebar=Rect(Sidebar),hero=Rect(StudioHero),rail=Rect(SceneRail),
                metrics=Rect(DashMetrics),actions=Rect(DashActions),covers=Rect(DashScenes),
                primary=Rect(WallpaperShortcut),secondary=Rect(StudioEffectsShortcut),nav=Rect(HomeNav),search=Rect(StudioSearchButton),
                header=Rect(SceneHeader),firstMetric=Rect((FrameworkElement)DashMetrics.Children[0]),firstAction=Rect((FrameworkElement)DashActions.Children[0]),firstCover=Rect((FrameworkElement)DashScenes.Children[0]),feature=Rect(RailFeatureButton)

            },new JsonSerializerOptions{WriteIndented=true}));
            static bool Matches(double actual,double target,double tolerance)=>Math.Abs(actual-target)<=tolerance;
            double T(FrameworkElement el)=>el.TranslatePoint(new Point(),StudioRoot).Y;
            // Design V1 replaces the 2.0 promotional banner with a sample and a separate action rail.
            // Text widths depend on the Segoe UI fallback. Measure containment and spacing in DIPs.
            double X(FrameworkElement el)=>el.TranslatePoint(new Point(),StudioRoot).X;
            if (!Matches(Sidebar.ActualWidth,224,1) || !Matches(HomeNav.ActualHeight,40,1) ||
                !Matches(StudioSearchButton.ActualWidth,480,1) || !Matches(StudioSearchButton.ActualHeight,40,1) ||
                !Matches(WallpaperShortcut.ActualHeight,40,1) || !Matches(StudioEffectsShortcut.ActualHeight,40,1) ||
                WallpaperShortcut.ActualWidth<100 || StudioEffectsShortcut.ActualWidth<74 ||
                !Matches(X(StudioEffectsShortcut)-X(WallpaperShortcut)-WallpaperShortcut.ActualWidth,8,1) ||
                !Matches(X(StudioHero),252,1) || !Matches(X(SceneRail)-X(StudioHero)-StudioHero.ActualWidth,16,1))
                throw new InvalidOperationException("Wide Studio workspace dimensions changed.");
            var firstMetric=(FrameworkElement)DashMetrics.Children[0];
            var firstAction=(FrameworkElement)DashActions.Children[0];
            var firstCover=(FrameworkElement)DashScenes.Children[0];
            if (!Matches(T(WallpaperShortcut)-T(WorkspacePreview)-WorkspacePreview.ActualHeight,12,1) ||
                !Matches(T(firstMetric)-T(StudioHero)-StudioHero.ActualHeight,73,4) ||
                !Matches(T(firstAction)-T(DashQuickHeading)-DashQuickHeading.ActualHeight,12,1) ||
                !Matches(T(firstCover)-T(DashCoversHeading)-DashCoversHeading.ActualHeight,15,1) ||
                !Matches(T(SceneRail),T(StudioHero),1) || !Matches(T(RailFeatureButton)-T(SceneRail),53,3) ||
                T(DashScenes)<T(SceneRail)+SceneRail.ActualHeight || X(DashActions)<X(SceneRail) ||
                DashScenes.Children.OfType<Button>().All(b=>b.BorderThickness.Left!=3) ||
                NavPerformanceSection.Text!=TranslateStudio("СИСТЕМА"))
                throw new InvalidOperationException("Workspace preview, metric, action or collection alignment changed.");
            // Sample the capture itself, not resource declarations; colour coordinates follow real control
            // layout and avoid text, focus rings and antialiased corners. The original reference RGB is read
            // from the owner's artwork during independent packaging, never embedded as an image of the UI.
            var raw=System.Windows.Media.Imaging.BitmapFrame.Create(new Uri(System.IO.Path.Combine(proof,"reference-layout-aurora.png")),
                System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
            var pixelFrame=new System.Windows.Media.Imaging.FormatConvertedBitmap(raw,PixelFormats.Bgra32,null,0);
            object CheckPixel(string role,FrameworkElement element,double fx,double fy,byte rr,byte gg,byte bb,int tolerance)
            {
                var point=element.TranslatePoint(new Point(element.ActualWidth*fx,element.ActualHeight*fy),StudioRoot);
                int x=(int)Math.Round(point.X*pixelFrame.PixelWidth/StudioRoot.ActualWidth);
                int y=(int)Math.Round(point.Y*pixelFrame.PixelHeight/StudioRoot.ActualHeight);
                byte[] data=new byte[4];pixelFrame.CopyPixels(new Int32Rect(x,y,1,1),data,4,0);
                if(Math.Max(Math.Abs(data[2]-rr),Math.Max(Math.Abs(data[1]-gg),Math.Abs(data[0]-bb)))>tolerance)
                    throw new InvalidOperationException($"Rendered {role} at {x},{y}: {data[2]},{data[1]},{data[0]}.");
                return new{role,x,y,rgb=new[]{(int)data[2],data[1],data[0]},target=new[]{rr,(int)gg,bb},tolerance};
            }
            var rasterAudit=new[]{CheckPixel("primary-left",WallpaperShortcut,.08,.28,157,135,255,12),
                CheckPixel("primary-right",WallpaperShortcut,.91,.27,157,135,255,12),
                CheckPixel("secondary",StudioEffectsShortcut,.88,.25,29,34,51,12),
                CheckPixel("rail",SceneRail,.98,.015,20,24,36,12),
                CheckPixel("search",StudioSearchButton,.61,.41,20,24,36,12)};
            File.WriteAllText(Path.Combine(proof,"reference-control-pixels.json"),JsonSerializer.Serialize(rasterAudit));
            WallpaperNav.IsChecked=true; await WaitForGalleryPaint(true); Capture("reference-layout-wallpapers");
            if(Inspector.TranslatePoint(new Point(),StudioRoot).Y>WallTitle.TranslatePoint(new Point(),StudioRoot).Y+10 ||
                ApplyMedia.TranslatePoint(new Point(),Inspector).Y<Inspector.ActualHeight*.72)
                throw new InvalidOperationException("Wide inspector does not begin at heading or action is not pinned.");
            if(!Matches(T(Inspector),105,3) || !Matches(Inspector.ActualHeight,787,3) || !Matches(ApplyMedia.ActualWidth,271,1) ||
                !Matches(T(ApplyMedia),805,4) || !Matches(T(MediaGrid),349,5))
                throw new InvalidOperationException($"Reference gallery bounds: inspector {T(Inspector):F1}/{Inspector.ActualHeight:F1}, action {ApplyMedia.ActualWidth:F1}/{T(ApplyMedia):F1}, grid {T(MediaGrid):F1}.");
            File.WriteAllText(Path.Combine(proof,"reference-library-bounds.json"),JsonSerializer.Serialize(new{inspector=Rect(Inspector),
                title=Rect(WallTitle),selectedTab=Rect(AllMedia),import=Rect(GalleryAdd),apply=Rect(ApplyMedia),grid=Rect(MediaGrid)}));
            WidgetsNav.IsChecked=true;SelectWidgetPane(EditorTab,new RoutedEventArgs());UpdateLayout();
            // The product editor is used for two drafts only, not for launching any desktop widget.
            var clockRow=mapRows.Single(r=>r.Kind=="clock" && r.Slot==0);
            var summaryRow=mapRows.Single(r=>r.Kind=="summary" && r.Slot==0);
            var previousTarget=WidgetMapTarget.SelectedItem;var previousEnabled=summaryRow.Enabled.IsChecked;
            var originalClock=(clockRow.X.Value,clockRow.Y.Value);var originalSummary=(summaryRow.X.Value,summaryRow.Y.Value);
            var originalMonitor=summaryRow.Monitor.SelectedItem;double clockTileWidth=0,clockTileHeight=0;int testedDraftKinds=0;
            try
            {
                foreach(var option in mapRows.Where(r=>r.Slot==0))
                {
                    WidgetMapTarget.SelectedItem=option;UpdateLayout();
                    if(WidgetMap.Children.OfType<Border>().LastOrDefault()?.Child is not DraftWidgetView d ||
                       string.IsNullOrWhiteSpace(d.Title.Text) || string.IsNullOrWhiteSpace(d.Value.Text) || string.IsNullOrWhiteSpace(d.Source.Text) ||
                       d.Value.FontSize<=d.Source.FontSize || DesktopWidgetApply.IsEnabled || desktopWidgets!=null)
                        throw new InvalidOperationException("Missing actual draft rendering: "+option.Kind);
                    testedDraftKinds++;
                }
                summaryRow.Monitor.SelectedItem=clockRow.Monitor.SelectedItem;
                summaryRow.X.Value=80;summaryRow.Y.Value=65;summaryRow.Enabled.IsChecked=true;
                clockRow.X.Value=12;clockRow.Y.Value=23;WidgetMapTarget.SelectedItem=clockRow;UpdateLayout();
                var tiles=WidgetMap.Children.OfType<Border>().ToArray();
                var clockTile=tiles.Last();
                if(tiles.Length<2 || clockTile.Child is not DraftWidgetView clockView ||
                   !TimeOnly.TryParseExact(clockView.Value.Text,"HH:mm",System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None,out _) ||
                   !tiles.Any(t=>t.Child is DraftWidgetView v && v.Title.Text=="CPU + RAM" &&
                        v.Value.Text.Contains("CPU",StringComparison.Ordinal) && v.Value.Text.Contains("RAM",StringComparison.Ordinal)) ||
                   clockTile.ActualWidth<145 || clockTile.ActualHeight<63 || DesktopWidgetApply.IsEnabled || desktopWidgets!=null)
                    throw new InvalidOperationException("Clock, resource summary or drag scope missing from the actual isolated draft.");
                clockTileWidth=clockTile.ActualWidth;clockTileHeight=clockTile.ActualHeight;
                Capture("reference-layout-widgets");
            }
            finally
            {
                summaryRow.Enabled.IsChecked=previousEnabled;summaryRow.Monitor.SelectedItem=originalMonitor;
                (clockRow.X.Value,clockRow.Y.Value)=originalClock;(summaryRow.X.Value,summaryRow.Y.Value)=originalSummary;
                WidgetMapTarget.SelectedItem=previousTarget;
            }
            GamingNav.IsChecked=true; UpdateLayout();
            GameTab26.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));GameShowSettings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));PageScroll.ScrollToTop();UpdateLayout();
            if(Grid.GetColumn(GameLibraryCard)!=1 || Grid.GetRow(GameLibraryCard)!=0 ||
                GamingHeroCard.ActualWidth<410 || GameLibraryCard.ActualWidth<330 || !GamingButton.IsVisible || !GameChoose.IsVisible)
                throw new InvalidOperationException("Wide gaming cards or existing game commands not visible.");
            if(ResourceBrush("GameKeyArt") is not ImageBrush {ImageSource: System.Windows.Media.Imaging.BitmapSource gameArt} ||
               gameArt.PixelWidth<900 || GamingPoster.ActualHeight<180 || GamingStatus.ActualHeight<=0)
                throw new InvalidOperationException("Missing actual game key art or real operation status.");
            Capture("reference-layout-gaming-boost");
            var gamingGeometry=new{hero=Rect(GamingHeroCard),library=Rect(GameLibraryCard),primary=Rect(GamingButton)};

            ModesNav.IsChecked=true; UpdateLayout();
            var cards=StudioModeCards.Items.OfType<ListBoxItem>().Where(x=>x.IsVisible).ToArray();
            if(cards.Length!=(ModeImportedOption.Visibility==Visibility.Visible?7:6)||cards[5]!=ProfileCreateItem ||
                (ModeImportedOption.Visibility==Visibility.Visible&&cards[6]!=ProfileImportedItem)|| !ProfileCreateDraft.IsVisible || cards.Any(x=>x.ActualWidth<230 || x.ActualHeight<100) ||
                Math.Abs(cards[0].TranslatePoint(new Point(),StudioModeCards).Y-cards[2].TranslatePoint(new Point(),StudioModeCards).Y)>1 ||
                cards[3].TranslatePoint(new Point(),StudioModeCards).Y<cards[0].ActualHeight-1)
                throw new InvalidOperationException("Expected 3 + 2 genuine preset cards and one independent new draft action.");
            var saved=prefs;
            StudioModeCards.SelectedIndex=3; UpdateLayout();
            if(ModePresetSelect.SelectedIndex!=3 || ModePreviewName.Text!="Ночь" || prefs!=saved)
                throw new InvalidOperationException("Profile selector must preview without applying.");
            StudioModeCards.SelectedIndex=0; UpdateLayout();
            Capture("reference-layout-profiles");
            var profileGeometry=cards.Select(x=>Rect(x)).ToArray();
            var profileTitles=cards.Select(x=>new {name=System.Windows.Automation.AutomationProperties.GetName(x),
                bounds=Rect(((StackPanel)x.Content).Children.OfType<TextBlock>().First())}).ToArray();

            SystemCareNav.IsChecked=true; UpdateLayout();
            if(Grid.GetRow(CareShortcuts)!=0 || Grid.GetColumn(CareShortcuts)!=1 || !DeepAudit.IsVisible ||
                !GameAudit.IsVisible || !CareReviewCategories.IsVisible || !CareTab30.IsVisible ||
                Math.Abs(DeepAudit.TranslatePoint(new Point(),CareShortcuts).Y-GameAudit.TranslatePoint(new Point(),CareShortcuts).Y)>1 ||
                CareVolumeCard.VerticalAlignment!=VerticalAlignment.Top ||
                (CareCapacityPercent.Text=="—" && CareVolumeBar.IsVisible))
                throw new InvalidOperationException("Capacity or safe actions inconsistent.");
            Capture("reference-layout-system-care");
            var careGeometry=new{volume=Rect(CareVolumeCard),audits=Rect(CareShortcuts),capacity=CareCapacityPercent.Text,
                capacityBar=CareVolumeBar.IsVisible, action=Rect(CareReviewCategories)};
            CareTab30.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));UpdateLayout();
            if(!CacheAnalysis.IsVisible || !CarePlanOptionsHost.IsVisible || QuickClean.IsVisible || PermitCache.IsChecked==true)throw new InvalidOperationException("Analysis controls must be reachable without file consent.");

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
            foreach(var pair in new[]{(MonitorCpuLine,MonitorCpuArea),(MonitorGpuLine,MonitorGpuArea),(MonitorRamLine,MonitorRamArea)})
            {
                int n=pair.Item1.Points.Count;
                if(pair.Item2.Points.Count!=(n==0?0:n+2) || (n>0 && !pair.Item1.Points.SequenceEqual(pair.Item2.Points.Skip(1).Take(n))))
                    throw new InvalidOperationException("The graph area may only follow actual visible measurements.");
            }
            Capture("reference-layout-monitoring");
            File.WriteAllText(Path.Combine(proof,"module-reference-layout.json"),JsonSerializer.Serialize(new{
                client=Rect(StudioRoot),gaming=gamingGeometry,profiles=profileGeometry,profileTitles,care=careGeometry,
                monitorCards=MonitoringCards.Children.OfType<Border>().Select(x=>Rect(x)).ToArray(),
                monitor=new{cpu=MonitorCpuValue.Text,cpuSamples=MonitorCpuLine.Points.Count,gpu=MonitorGpuValue.Text,
                    gpuSamples=MonitorGpuLine.Points.Count,ram=MonitorRamValue.Text,ramSamples=MonitorRamLine.Points.Count,
                    disk=MonitorDiskValue.Text, diskBar=MonitorDiskBar.IsVisible}},new JsonSerializerOptions{WriteIndented=true}));
            LooksNav.IsChecked=true; UpdateLayout();
            if(Grid.GetColumn(AppearanceRight)!=1 || AppearancePreview.ActualWidth<300 || AppearancePreview.ActualHeight<180 || LooksScenes.Columns!=6 ||
                AppearanceModeTiles.Columns!=4 || new[]{DarkTheme,LightTheme,SystemTheme,OledTheme}.Any(t=>!t.IsVisible || t.ActualWidth<64) ||
                AppearanceGuides.Content is not ReferencePreview guide || !TimeOnly.TryParseExact(guide.Clock,"HH:mm",System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out _))
                throw new InvalidOperationException("The selected palette must have a separate real wide preview.");
            var appearanceBounds=Rect(AppearancePreview);
            double minModeTileWidth=new[]{DarkTheme,LightTheme,SystemTheme,OledTheme}.Min(t=>t.ActualWidth);
            Capture("reference-layout-appearance");
            SettingsNav.IsChecked=true;UpdateLayout();
            if(Grid.GetColumn(SettingsColumnsRight)!=1 || !StudioLanguage.IsVisible || !ReduceMotionCheck.IsVisible)
                throw new InvalidOperationException("Missing actual settings controls or about rail.");
            ReduceMotionCheck.ApplyTemplate();
            if(ReduceMotionCheck.Template.FindName("SwitchRail",ReduceMotionCheck) is not Border || !ReduceMotionCheck.Focusable)
                throw new InvalidOperationException("The binary preference lost its native control or custom track.");
            Capture("reference-layout-settings");
            HomeNav.IsChecked=true; UpdateLayout();
            var before=StudioHero.TranslatePoint(new Point(),StudioRoot);
            ActivityButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));UpdateLayout();
            if(!ActivityPanel.IsVisible || ActivityRows.Items.Count==0 || ActivityPanel.ActualWidth<MainContent.ActualWidth*.85 ||
                ActivityStatus.ActualWidth<220 || Grid.GetColumn(ActivityStatus)!=1 || StudioHero.TranslatePoint(new Point(),StudioRoot)!=before)
                throw new InvalidOperationException("Session center moved the underlying page or has no actual events.");
            var activityBounds=Rect(ActivityPanel);var activityStatusBounds=Rect(ActivityStatus);
            Capture("reference-layout-activity");CloseActivityButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            StudioSearchButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));StudioSearchBox.Text="";UpdateLayout();
            if(!StudioSearchPanel.IsVisible || StudioCommands.Items.Count!=14 || !studioCommands.Any(c=>c.Route==ToolsNav))throw new InvalidOperationException("Search must expose all actual routes.");
            Capture("reference-layout-search");CloseStudioSearch();
            foreach(var (route,file) in new[]{(CustomizerNav,"dock"),(WorkshopNav,"workshop"),(EffectsNav,"effects"),(RgbNav,"rgb")})
            {route.IsChecked=true;UpdateLayout();Capture("reference-layout-"+file);}
            WidgetsNav.IsChecked=true;SelectWidgetPane(EditorTab,new RoutedEventArgs());UpdateLayout();
            if(Grid.GetColumn(WidgetLibrary)!=0 || Grid.GetColumn(WidgetCanvasFrame)!=1 || Grid.GetColumn(StudioWidgetInspector)!=2 ||
                WidgetStripItems.Children.Count!=15 || WidgetStripItems.Columns!=2 || WidgetCanvasFrame.ActualWidth<=260 || StudioWidgetInspector.ActualWidth<=180)
                throw new InvalidOperationException("Three separate bands, eleven actual editor types and inspector required.");
            var elementProof=new{galleryAllRoutesAwaitDecoded=true,widgetTypes=WidgetStripItems.Children.Count,widgetPalette=Rect(WidgetLibrary),
                widgetCanvas=Rect(WidgetCanvasFrame),widgetInspector=Rect(StudioWidgetInspector),appearance=appearanceBounds,minModeTileWidth,activity=activityBounds,activityStatus=activityStatusBounds,testedDraftKinds,clockTileWidth,clockTileHeight,activityMovedUnderlying=false};
            File.WriteAllText(Path.Combine(proof,"element-audit.json"),JsonSerializer.Serialize(elementProof));
        }
        finally
        {
            referenceHost.Children.Remove(StudioRoot); Content=null;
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
