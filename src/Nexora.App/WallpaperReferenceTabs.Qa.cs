using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    internal async Task VerifyReferenceTabsAsync(string dir,Func<bool> owned)
    {
        if(desktopAllowed || desktopWidgetsReady || desktopWidgets!=null || !owned() ||
            new WindowInteropHelper(this).Handle==IntPtr.Zero || WallLibrary.List().Length!=0 ||
            Directory.Exists(Path.Combine(dir,"views"))) throw new InvalidOperationException("Requires empty isolated actual WPF window.");
        var proof=Directory.CreateDirectory(Path.Combine(dir,"views")).FullName;
        var checks=new List<string>();var frames=new List<object>();
        var hwnd=new WindowInteropHelper(this).Handle;
        if(!GetWindowRect(hwnd,out var original))throw new InvalidOperationException("No own window bounds");
        int requestedWidth=0,requestedHeight=0;
        // Canvas measures children with unbounded constraints. Native client dimensions are bound
        // normally, except for a separately identified 1:1-DIP full layout render; no scaling.
        var clipHost=new Canvas{ClipToBounds=true};
        void NativeExtent(){StudioRoot.Width=Math.Max(1,clipHost.ActualWidth);StudioRoot.Height=Math.Max(1,clipHost.ActualHeight);}
        bool exactLayout=false;
        clipHost.SizeChanged+=(_,_)=>{if(!exactLayout)NativeExtent();};
        Content=null;clipHost.Children.Add(StudioRoot);Content=clipHost;
        Canvas.SetLeft(StudioRoot,0);Canvas.SetTop(StudioRoot,0);UpdateLayout();NativeExtent();
        try{
        async Task Viewport(int width,int height)
        {
            requestedWidth=width;requestedHeight=height;
            for(int i=0;i<3;i++)
            {
                if(!GetWindowRect(hwnd,out var frame)||!GetClientRect(hwnd,out var client)||!IsWindowVisible(hwnd))throw new InvalidOperationException("No visible owned client");
                var dpi=VisualTreeHelper.GetDpi(StudioRoot);
                int extraW=(frame.Right-frame.Left)-(client.Right-client.Left),extraH=(frame.Bottom-frame.Top)-(client.Bottom-client.Top);
                // Size only our isolated HWND, without moving, activating, changing z-order or modifying the monitor.
                if(!SetWindowPos(hwnd,IntPtr.Zero,0,0,(int)Math.Round(width*dpi.DpiScaleX)+extraW,(int)Math.Round(height*dpi.DpiScaleY)+extraH,0x0016))
                    throw new InvalidOperationException("Owned window could not be resized");
                await Idle();ResizeLayout();await Idle();
                if(Math.Abs(StudioRoot.ActualWidth-width)<0.51 && Math.Abs(StudioRoot.ActualHeight-height)<0.51)break;
            }
        }
        void Test(bool ok,string id){if(!ok)throw new InvalidOperationException(id);checks.Add(id);}
        static void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        async Task Idle(){await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);UpdateLayout();}
        void CheckColorSamples(string label)
        {
            var swatches=ReferenceAccentSwatches.Children.OfType<Button>().ToArray();
            Test(swatches.Select(x=>(string)x.Tag).SequenceEqual(new[]{"#9D87FF","#73E3C5","#81BBF9","#EC7CAB","#F7A986","#F3CF69","#537CE3"})&&
                swatches.All(b=>b.ActualWidth==36&&b.ActualHeight==36&&b.Focusable&&b.IsTabStop&&b.FocusVisualStyle!=null&&
                    !string.IsNullOrEmpty(System.Windows.Automation.AutomationProperties.GetName(b))&&
                    b.Template.FindName("SwatchFill",b) is System.Windows.Shapes.Ellipse {Fill:SolidColorBrush fill}&&
                    fill.Color==(Color)ColorConverter.ConvertFromString((string)b.Tag)),
                "W26 real seven existing swatches, 36 DIP, raw selected color and accessible names "+label);
            Test(AccentPrimarySample.IsHitTestVisible==false&&AccentSecondarySample.IsHitTestVisible==false&&
                !AccentDisabledSample.IsEnabled&&!AccentDisabledSample.IsTabStop&&AccentContrastBar.ActualHeight>=42,
                "W26 static sample states and genuinely disabled sample are not product actions "+label);
            if(!SystemParameters.HighContrast)
            {
                Test(AccentPrimarySample.Background is SolidColorBrush pb&&AccentPrimarySampleText.Foreground is SolidColorBrush pf&&
                    AccentSecondarySample.Background is SolidColorBrush sb&&AccentSecondarySampleText.Foreground is SolidColorBrush sf&&
                    AccentContrastBar.Background is SolidColorBrush cb&&AccentContrastSampleText.Foreground is SolidColorBrush cf&&
                    StudioContrast(pb.Color,pf.Color)>=4.5&&StudioContrast(sb.Color,sf.Color)>=4.5&&StudioContrast(cb.Color,cf.Color)>=4.5,
                    "W26 actual primary/secondary/contrast-row text contrast >=4.5 "+label);
            }
            if(StudioClientWidth>=900)
            {
                double fieldRight=StudioAccentInput.TranslatePoint(new Point(StudioAccentInput.ActualWidth,0),AppearanceHexRow).X;
                Test(Grid.GetColumn(StudioAccentInput)==1&&Grid.GetRow(StudioAccentInput)==0&&Math.Abs(StudioAccentInput.ActualWidth-227)<1&&
                    Math.Abs(fieldRight-AppearanceHexRow.ActualWidth)<1&&Math.Abs(AccentPrimarySample.TranslatePoint(new Point(),AccentSampleRow).Y-AccentDisabledSample.TranslatePoint(new Point(),AccentSampleRow).Y)<1&&
                    Math.Abs(AccentPrimarySample.TranslatePoint(new Point(),AccentSampleRow).Y-AccentSecondarySample.TranslatePoint(new Point(),AccentSampleRow).Y)<1,
                    "W26 wide real HEX right-aligned 227 DIP and three samples same row "+label);
            }else Test(Grid.GetRow(StudioAccentInput)==1&&StudioAccentInput.ActualWidth>=120,
                "W26 compact HEX stacks without clipping "+label);
        }
        void CheckArtLayout(string name,string kind)
        {
            string label=name+" "+kind;
            if(name is "007_wallpaper-preview" or "013_appearance" or "044_profile-edit") {
                ContentControl panel=name=="007_wallpaper-preview"?StillGuides:name=="013_appearance"?AppearanceGuides:ProfileGuides;
                Test(panel.Content is ReferencePreview scene&&scene.Metrics.Length==3&&scene.Metrics.All(m=>m.Width is >=0 and <=288)&&
                    scene.Metrics.Where(m=>m.Text.EndsWith("—",StringComparison.Ordinal)).All(m=>m.Width==0)&&
                    panel.ActualWidth>200&&panel.ActualHeight>=150&&VisualDescendants<TextBlock>(panel).Any(m=>m.Text==scene.Clock),
                    "W22 genuine preview diagram and missing data policy "+label);
            } else if(name=="043_profiles"){
                foreach(var tile in StudioModeCards.Items.OfType<ListBoxItem>().Where(x=>x.IsVisible).Take(5)){
                    var art=VisualDescendants<Border>(tile).First(b=>b.Child is Image);
                    Test(Math.Abs(art.ActualHeight-Math.Clamp(art.ActualWidth*.435,82,210))<=1&&
                        VisualDescendants<Button>(tile).Count()==2,"W22 original profile cards with proportional cover and actual actions "+label);
                }
            } else if(name=="021_monitor-processes"){
                Test(ProcessListFilter.ActualWidth>280&&Math.Abs(ProcessListFilter.TranslatePoint(new Point(),MonitorProcessesPane).Y-ProcessListScope.TranslatePoint(new Point(),MonitorProcessesPane).Y)<=4&&
                    ProcessListFilter.TranslatePoint(new Point(),MonitorProcessesPane).Y<ProcessReferenceTable.TranslatePoint(new Point(),MonitorProcessesPane).Y,
                    "W22 independent process search row "+label);
            } else if(name=="022_monitor-network"){
                Test(networkAdapter.IsVisible&&networkAdapter.TranslatePoint(new Point(),MonitorNetworkPane).Y<NetworkReferenceCharts.TranslatePoint(new Point(),MonitorNetworkPane).Y,
                    "W22 actual adapter above both graphs "+label);
            } else if(name is "014_appearance-colors" or "014-colors-compact" or "014-material-glass"){
                CheckColorSamples(label);
                Test(StudioClientWidth>=900?Grid.GetColumn(StudioMaterialChoices)==1&&Grid.GetRow(StudioMaterialChoices)==0&&
                    Grid.GetColumn(StudioMaterialRadiusControls)==1&&Grid.GetRow(StudioMaterialRadiusControls)==0:
                    Grid.GetColumn(StudioMaterialChoices)==0&&Grid.GetRow(StudioMaterialChoices)==1&&
                    Grid.GetColumn(StudioMaterialRadiusControls)==0&&Grid.GetRow(StudioMaterialRadiusControls)==1,
                    "W28 material radios and radius actual responsive row "+label);
                if(name=="014-material-glass")Test(studioOptions.GlassCards&&studioOptions.WorkspaceRadius==18&&materialSavedGlass&&
                    !StudioMaterialDraftActive&&AppearanceAccentBox.Background is LinearGradientBrush real&&real.GradientStops.All(x=>x.Color.A is >0 and <255)&&
                    AppearanceAccentBox.CornerRadius==new CornerRadius(18)&&AppearanceSampleBox.CornerRadius==new CornerRadius(18),
                    "W28 exact saved real translucent own-Studio cards and resolved radius "+label);
            } else if(name=="061_tool-notes"){
                Test(WidgetNote.MinHeight>=120&&PortableNoteActions.Children.Contains(WidgetSave)&&PortableNoteActions.Children.Contains(WidgetNotePrivacy)&&PortableNoteActions.Children.Contains(ToolNoteToPreview),
                    "W22 same editor with grouped explicit privacy and save controls "+label);
            } else if(name=="002_wallpapers") {
                Test(Inspector.IsVisible&&MediaFit.IsVisible&&GalleryScreen.IsVisible&&MediaFit.ActualWidth>=115&&GalleryScreen.ActualWidth>=145,
                    "W21 real picker widths "+label+" "+MediaFit.ActualWidth.ToString("F1")+"/"+GalleryScreen.ActualWidth.ToString("F1"));
            } else if(name=="008_widgets") {
                var parent=(DockPanel)WidgetMapTarget.Parent;
                var heading=(TextBlock)parent.Children[0];
                Test(WidgetMapTarget.IsVisible&&WidgetMapTarget.ActualWidth>=150&&
                    heading.TranslatePoint(new Point(heading.ActualWidth,0),parent).X+4<=WidgetMapTarget.TranslatePoint(new Point(),parent).X,
                    "W21 editor label and value separated "+label);
                Test(MapX.Style==FindResource("StudioSlider")&&MapY.Style==FindResource("StudioSlider")&&MapX.Focusable&&MapY.Focusable,
                    "W21 themed keyboard sliders "+label);
                foreach(var tile in WidgetStripItems.Children.OfType<Button>().Where(b=>b.IsVisible&&b.Content is MapRow {Kind:"disk" or "month"})) {
                    Test(VisualDescendants<TextBlock>(tile).Any(t=>t.TextWrapping==TextWrapping.Wrap&&t.TextTrimming==TextTrimming.None&&t.ActualWidth>0)&&
                        !string.IsNullOrEmpty(System.Windows.Automation.AutomationProperties.GetName(tile)),"W21 complete widget element name "+((MapRow)tile.Content).Kind+" "+label);
                }
                if(WidgetMap.Children.OfType<Border>().FirstOrDefault(t=>t.Child is DraftWidgetView d && d.Value.Text.Contains(':')) is {Child:DraftWidgetView clockCard} clockTile) {
                    var complete=System.Windows.Automation.AutomationProperties.GetName(clockCard.Source);
                    Test(complete.Length>0&&clockTile.ToolTip is string hint&&hint.Contains(complete,StringComparison.Ordinal)&&
                        System.Windows.Automation.AutomationProperties.GetName(clockTile).Contains(complete,StringComparison.Ordinal),"W21 full date available on clock draft "+label);
                }
                if(WidgetPaletteDisclosure.IsVisible)
                    Test(WidgetStrip.ScrollableHeight<1&&WidgetStripItems.Children.Cast<UIElement>().Count(c=>c.Visibility==Visibility.Visible)==WidgetStripItems.Columns*2,
                        "W21 two complete element rows without inner scrolling "+label);
            } else if(name=="011_widget-creator") {
                Test(CreatorPreview.Content is Viewbox {Child:Border {Child:DraftWidgetView}}&&CreatorCanvas.ActualHeight>=250&&CreatorSources.Children.Count==6&&CreatorAdd.IsEnabled,
                    "W25 actual single built-in card snapshot and real creator action "+label);
                if(StudioClientWidth>=1190)
                {
                    double leftEnd=CreatorSourcesCard.TranslatePoint(new Point(CreatorSourcesCard.ActualWidth,0),WidgetCreatorPage).X;
                    double canvasStart=CreatorCanvasCard.TranslatePoint(new Point(),WidgetCreatorPage).X;
                    double canvasEnd=CreatorCanvasCard.TranslatePoint(new Point(CreatorCanvasCard.ActualWidth,0),WidgetCreatorPage).X;
                    double rightStart=CreatorPropertiesCard.TranslatePoint(new Point(),WidgetCreatorPage).X;
                    Test(Grid.GetRow(CreatorSourcesCard)==0&&Grid.GetRow(CreatorCanvasCard)==0&&Grid.GetRow(CreatorPropertiesCard)==0&&
                        Math.Abs(CreatorSourcesCard.ActualWidth-244)<2&&Math.Abs(CreatorPropertiesCard.ActualWidth-317)<2&&
                        Math.Abs(CreatorCanvasCard.ActualWidth-(WidgetCreatorPage.ActualWidth-258-317-14))<2&&
                        Math.Abs(canvasStart-leftEnd-14)<2&&Math.Abs(rightStart-canvasEnd-14)<2,
                        "W25 exact three-column creator proportions and 14 DIP gaps "+label);
                }
                else if(StudioClientWidth>=900){
                    double x=CreatorSourcesCard.TranslatePoint(new Point(CreatorSourcesCard.ActualWidth,0),WidgetCreatorPage).X;
                    double canvas=CreatorCanvasCard.TranslatePoint(new Point(),WidgetCreatorPage).X;
                    var preview=CreatorPreview.TranslatePoint(new Point(),StudioRoot);
                    Test(Grid.GetRow(CreatorCanvasCard)==0&&Grid.GetRow(CreatorPropertiesCard)==1&&Grid.GetColumnSpan(CreatorPropertiesCard)==2&&
                        Math.Abs(canvas-x-14)<2&&CreatorCanvasCard.ActualWidth>=290&&preview.Y+CreatorPreview.ActualHeight<=StudioRoot.ActualHeight+1,
                        "W27 medium owned creator shows real preview beside accessible source rows "+label);
                }else Test(Grid.GetRow(CreatorCanvasCard)==1&&Grid.GetRow(CreatorPropertiesCard)==2,"W25 extreme stacked creator "+label);
            } else if(name is "047_automation" or "047-automation-revealed") {
                var catalogs=AutomationSummaryRows.Items.OfType<AutomationCatalogRow>().ToArray();
                Test(catalogs.Length==2&&catalogs[0].Detail==(workflowBook?.Entries.Count.ToString()??"—")&&
                    catalogs[1].Detail==(sequenceCatalogSnapshot?.Entries.Count.ToString()??"—")&&!WorkflowPanel.IsVisible&&!workflowExecuting,
                    "W27 actual loaded-count table, unknown remains unknown "+label);
                Test(AutomationNamesTable.IsVisible==(name=="047-automation-revealed")&&
                    AutomationLocalNameRows.Items.Count==(name=="047-automation-revealed"?1:0),
                    "W27 explicit local data display only after action "+label);
                if(StudioClientWidth>=650){
                    var header=VisualDescendants<TextBlock>(AutomationCatalogHeader).ToArray();
                    var columns=VisualDescendants<TextBlock>(AutomationSummaryRows).Where(t=>t.Name=="Detail").ToArray();
                    Test(AutomationCatalogHeader.IsVisible&&header.Length==3&&columns.Length==2&&columns.All(t=>
                        Math.Abs(t.TranslatePoint(new Point(),AutomationCatalogContents).X-header[1].TranslatePoint(new Point(),AutomationCatalogContents).X)<1),
                        "W27 actual catalog table aligned with header "+label);
                }
            } else if(name=="048_automation-editor"){
                var rows=WorkflowDraftSteps.Items.OfType<WorkflowStepPresentation>().ToArray();
                Test(rows.Select(r=>r.Index).SequenceEqual([1,2,3])&&rows.Select(r=>r.Label).SequenceEqual(workflowDraft.Select(WorkflowLabel))&&
                    WorkflowDraftSteps.MaxHeight==double.PositiveInfinity&&WorkflowCheckHeading.IsVisible&&WorkflowSave.IsEnabled&&
                    rows.All(r=>r.Text.Length>2)&&workflowTicket==null&&!workflowExecuting,
                    "W27 actual numbered typed steps and genuine validation "+label);
                bool wide=StudioClientWidth>=1190,inline=StudioClientWidth>=900;
                Test(Grid.GetRow(WorkflowCheckCard)==(wide?0:1)&&Grid.GetColumn(WorkflowCheckCard)==(wide?1:0),
                    "W27 responsive original workflow verification card "+label);
                var steps=VisualDescendants<Border>(WorkflowDraftSteps).Where(b=>b.Name=="WorkflowRow").ToArray();
                Test(!WorkflowCatalogDisclosure.IsExpanded&&WorkflowCatalogDisclosure.IsVisible&&!WorkflowSaved.IsVisible&&
                    WorkflowPhrase.IsVisible&&WorkflowPowerSelect.IsVisible&&Grid.GetRow(WorkflowPowerField)==(inline?0:1)&&
                    Grid.GetColumn(WorkflowPowerField)==(inline?1:0)&&steps.Length==3&&steps.All(b=>Math.Abs(b.MinHeight-(wide?74:58))<1)&&
                    steps[0].TranslatePoint(new Point(0,steps[0].ActualHeight),StudioRoot).Y<StudioRoot.ActualHeight,
                    "W29 actual workflow fields and first typed row visible without catalogue clutter "+label);
                if(inline)Test(Math.Abs(WorkflowPhrase.TranslatePoint(new Point(),WorkflowDraftFields).Y-WorkflowPowerSelect.TranslatePoint(new Point(),WorkflowDraftFields).Y)<1,
                    "W29 phrase and power controls align in one row "+label);
            } else if(name=="049_automation-reminder"){
                bool wide=StudioClientWidth>=1190,inline=StudioClientWidth>=900;
                Test(!AutomationSummary.IsVisible&&SequenceCatalogPanel.IsVisible&&SequenceCatalogPanel.IsExpanded&&ReminderRouteIntro.IsVisible&&
                    ReminderPickerLabel.IsVisible&&SequenceCatalogList.IsVisible&&Grid.GetColumn(SequenceCatalogList)==(inline?1:0)&&Grid.GetRow(SequenceCatalogList)==(inline?0:1)&&
                    Grid.GetColumn(ReminderDailyCard)==(wide?1:0)&&Grid.GetRow(ReminderDailyCard)==(wide?0:1)&&
                    ReminderOnceCard.IsVisible&&ReminderDailyCard.IsVisible&&!SequencePreviewCard.IsVisible&&!SequenceApply.IsEnabled&&
                    appearanceReminder==null&&!DailyHasRule&&sequenceOffer==null,
                    "W29 one schedule surface, both real schedules visible without arming "+label);
                double onceEnd=ReminderOnceCard.TranslatePoint(wide?new Point(ReminderOnceCard.ActualWidth,0):new Point(0,ReminderOnceCard.ActualHeight),ReminderScheduleCards).X;
                double dailyStart=ReminderDailyCard.TranslatePoint(new Point(),ReminderScheduleCards).X;
                if(wide)Test(Math.Abs(dailyStart-onceEnd-14)<1,"W29 natural schedule column gap "+label);
                else Test(Math.Abs(ReminderDailyCard.TranslatePoint(new Point(),ReminderScheduleCards).Y-
                    ReminderOnceCard.TranslatePoint(new Point(0,ReminderOnceCard.ActualHeight),ReminderScheduleCards).Y-14)<1,"W29 natural schedule stack gap "+label);
            } else if(name is "049-reminder-preview" or "049-daily-preview"){
                var before=SequencePreviewCard.TransformToAncestor(StudioRoot).TransformBounds(new Rect(new Point(),SequencePreviewCard.RenderSize));
                var apply=SequenceApply.TransformToAncestor(StudioRoot).TransformBounds(new Rect(new Point(),SequenceApply.RenderSize));
                Test(automationRoute==49&&SequencePreviewCard.IsVisible&&SequencePreviewText.IsVisible&&sequenceOffer!=null&&SequenceApply.IsEnabled&&
                    before.Top>=0&&before.Bottom<=StudioRoot.ActualHeight+1&&apply.Top>=0&&apply.Bottom<=StudioRoot.ActualHeight+1&&
                    (name=="049-reminder-preview"?reminderPreviewOrigin is {State:ReminderState.Reviewed}:dailyPreviewOrigin is {State:ReminderState.Reviewed}),
                    "W29 complete genuine before/steps/after and separate Apply actually in owned client "+label);
            } else if(name=="050_automation-log"){
                var back=AutomationHistoryBack.TranslatePoint(new Point(AutomationHistoryBack.ActualWidth/2,0),AutomationEmptyState);
                Test(AutomationEmptyState.ActualHeight>=212&&Math.Abs(back.X-AutomationEmptyState.ActualWidth/2)<1&&
                    AutomationNoHistory.IsVisible&&AutomationHistoryBack.IsVisible&&AutomationHistoryBack.IsEnabled&&!AutomationRealHistory.IsVisible&&
                    workflowHistory.Count==0&&sequenceHistory.Count==0,
                    "W27 real current-session empty journal and centered list action "+label);
            } else if(name=="012_widget-privacy") {
                var cards=PrivacyContent.Children.OfType<Border>().Where(c=>c.IsVisible).ToArray();
                Test(cards.Length==3&&PrivacyContent.RowDefinitions.Cast<RowDefinition>().All(r=>r.Height.IsAuto),
                    "W21 natural privacy rows "+label);
                if(PrivacyContent.ColumnDefinitions.Count==1) {
                    var top=cards[0].TranslatePoint(new Point(0,cards[0].ActualHeight),PrivacyContent).Y;
                    var next=cards[1].TranslatePoint(new Point(),PrivacyContent).Y;
                    Test(next>=top&&next-top<=15,"W21 adjacent privacy cards "+label+" gap="+(next-top).ToString("F1"));
                }
            } else if(name=="079_settings-privacy"&&SettingsCategoryRail.IsVisible) {
                Test(CategoryRailList.Children.OfType<Button>().All(b=>b.Content is DockPanel row &&
                    row.Children.OfType<TextBlock>().Single() is {TextWrapping:TextWrapping.Wrap,TextTrimming:TextTrimming.None} &&
                    !string.IsNullOrEmpty(System.Windows.Automation.AutomationProperties.GetName(b))),
                    "W21 rail full labels "+label);
            } else if(name=="031_cleanup-files") {
                Test(CachePlanItems.SelectionMode==SelectionMode.Multiple&&CachePlanItems.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem item &&
                    item.Style==FindResource("ReferenceListRow")&&VisualDescendants<Border>(item).Any(b=>b.Name=="ExclusionMark"&&b.ActualWidth>=20),
                    "W21 accessible exclusion rows "+label);
            }
        }
        async Task Shot(string name)
        {
            async Task Ready()
            {
                Keyboard.ClearFocus();
                if(name is "002-minimum-focused-inspector" or "002-extreme-focused-inspector")MediaFit.BringIntoView();
                else if(name is "049-reminder-preview" or "049-daily-preview"){SequencePreviewCard.BringIntoView();SequenceApply.BringIntoView();}
                else PageScroll.ScrollToTop();
                if(PlaylistPanel.IsVisible)PlaylistPanel.ScrollToTop();if(CollectionTools.IsVisible)CollectionTools.ScrollToTop();
                await Idle();await Task.Delay(45);await Idle();
                if(name.StartsWith("003_",StringComparison.Ordinal) || name.StartsWith("002_",StringComparison.Ordinal))
                {
                    bool ImagesReady()=>name.StartsWith("003_",StringComparison.Ordinal)?
                        wallpaperStudioImages.Where(x=>x.IsVisible&&x.DataContext is WallCollectionCard {Cover:not null} c && Equals(x.Tag,c.Cover)&&x.Source is BitmapSource {PixelWidth:>0}).Select(x=>x.Tag).Distinct().Count()==6 :
                        SelectedMedia?.Picture!=null&&MediaTitle.Text==SelectedMedia.Title&&MediaStill.Source is BitmapSource {PixelWidth:>0}&&wallpaperStudioImages.Any(x=>x.IsVisible&&x.DataContext is GalleryCard { Item.Picture:not null } g && Equals(x.Tag,g.Item.Picture)&&x.Source is BitmapSource { PixelWidth:>0 });
                    for(int i=0;i<150&&!ImagesReady();i++){QueueWallpaperStudioThumbnails();await Task.Delay(40);}
                    Test(ImagesReady(),"selected actual images ready "+name+(exactLayout?" layout":" window"));
                }
            }
            await Ready();CheckArtLayout(name,"actual client");
            Test(owned() && PresentationSource.FromVisual(StudioRoot)==PresentationSource.FromVisual(this) && StudioRoot.IsVisible,"owned frame "+name);
            CaptureStudioClient(Path.Combine(proof,name+".png"));
            var dpi=VisualTreeHelper.GetDpi(StudioRoot);
            if(!GetClientRect(hwnd,out var client)||!GetWindowRect(hwnd,out var window)||!IsWindowVisible(hwnd))throw new InvalidOperationException("Missing visible native client");
            var monitor=System.Windows.Forms.Screen.FromHandle(hwnd).Bounds;
            bool viewMatches=Math.Abs(StudioRoot.ActualWidth-requestedWidth)<0.51&&Math.Abs(StudioRoot.ActualHeight-requestedHeight)<0.51;
            frames.Add(new{name,requestedWidth,requestedHeight,viewportMatches=viewMatches,entireWindowOnMonitor=monitor.Contains(System.Drawing.Rectangle.FromLTRB(window.Left,window.Top,window.Right,window.Bottom)),nativeClientWidth=client.Right-client.Left,nativeClientHeight=client.Bottom-client.Top,width=StudioRoot.ActualWidth,height=StudioRoot.ActualHeight,pixelWidth=(int)Math.Ceiling(StudioRoot.ActualWidth*dpi.DpiScaleX),pixelHeight=(int)Math.Ceiling(StudioRoot.ActualHeight*dpi.DpiScaleY),dpiX=dpi.PixelsPerInchX,dpiY=dpi.PixelsPerInchY,referencePixelSizeMatch=viewMatches && Math.Abs(dpi.DpiScaleX-1)<0.001 && Math.Abs(dpi.DpiScaleY-1)<0.001});
            if(requestedWidth>=1500)
            {
                exactLayout=true;
                try{
                    StudioRoot.Width=requestedWidth;StudioRoot.Height=requestedHeight;
                    await Idle();ResizeLayout();await Ready();CheckArtLayout(name,"full layout");
                    var unit=StudioRoot.TransformToAncestor(clipHost);
                    var p0=unit.Transform(new Point(0,0));var p1=unit.Transform(new Point(1,1));
                    Test(Math.Abs(StudioRoot.ActualWidth-requestedWidth)<.01 && Math.Abs(StudioRoot.ActualHeight-requestedHeight)<.01 &&
                        Math.Abs(p1.X-p0.X-1)<.00001 && Math.Abs(p1.Y-p0.Y-1)<.00001,
                        "unscaled WPF layout "+name);
                    string logical="layout-"+name;
                    CaptureStudioClient(Path.Combine(proof,logical+".png"));
                    using var saved=File.OpenRead(Path.Combine(proof,logical+".png"));
                    var pixels=BitmapDecoder.Create(saved,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];
                    byte[] corner=new byte[4];new FormatConvertedBitmap(pixels,PixelFormats.Bgra32,null,0).CopyPixels(new Int32Rect(pixels.PixelWidth-8,pixels.PixelHeight-8,1,1),corner,4,0);
                    Test(corner[3]==255,"full far corner rendered "+logical);
                    frames.Add(new{name=logical,source="independent full WPF layout, clipped on hosted screen; not an HWND-sized screen capture",
                        requestedWidth,requestedHeight,width=StudioRoot.ActualWidth,height=StudioRoot.ActualHeight,pixelWidth=pixels.PixelWidth,pixelHeight=pixels.PixelHeight,
                        dpiX=dpi.PixelsPerInchX,dpiY=dpi.PixelsPerInchY,viewportMatches=true,actualHwndViewportMatches=viewMatches,referencePixelSizeMatch=pixels.PixelWidth==requestedWidth&&pixels.PixelHeight==requestedHeight});
                } finally{exactLayout=false;NativeExtent();await Idle();ResizeLayout();await Idle();}
            }
        }
        await Viewport(1600,1296);Change(prefs with{Theme="Dark",Accent="#9D87FF",ReduceMotion=true});
        HomeNav.IsChecked=true;await Idle();
        // Wait on the normal demand-driven 5s sampler, never seed points to decorate a screenshot.
        for(int tick=0;tick<36 && TrendRam.Points.Count<3;tick++)await Task.Delay(350);
        Test(TrendRam.Points.Count<=24 && (BarRam.Visibility!=Visibility.Visible || TrendRam.Points.Count>=2),"001 bounded genuine active samples; unavailable stays empty");
        Test(BarRam.Visibility!=Visibility.Visible || DashRam.Text.Contains(" / ",StringComparison.Ordinal),"001 RAM reports used and total memory only from the same real reading");
        Test(DashVram.Text!="—" || TrendVram.Points.Count==0,"001 unavailable device VRAM has no manufactured trend");
        Test(TrendCpu.Stroke is SolidColorBrush&&TrendRam.Stroke is SolidColorBrush&&TrendVram.Stroke is SolidColorBrush,"001 real metric roles resolve to theme-aware brushes");
        Test(DashActions.Children.OfType<Button>().Select(x=>x.Tag as string).SequenceEqual(["gaming","care-analysis","local-timer","widget-map"]),"001 four reference actions, no substitution with hidden operations");
        await Shot("001_overview");
        Button Quick(string id)=>DashActions.Children.OfType<Button>().Single(x=>Equals(x.Tag,id));
        Click(Quick("care-analysis"));await Idle();Test(careRoute==30&&CacheAnalysis.IsVisible&&!cacheCareBusy&&diskScan==null&&!PermitCache.IsChecked.GetValueOrDefault(),"001 Analysis opens plan builder, not a scan or delete");
        HomeNav.IsChecked=true;await Idle();Click(Quick("local-timer"));await Idle();Test(toolRoute==59&&!countdown.IsRunning,"001 timer opens paused-ready without starting");HomeNav.IsChecked=true;await Idle();
        Click(Quick("widget-map"));await Idle();Test(WidgetsPage.IsVisible&&DesktopPositionPage.IsVisible&&!WidgetMapEditor.IsVisible&&!desktopAllowed&&desktopWidgets==null,"001 Widgets opens direct controls, optional canvas, no desktop apply");HomeNav.IsChecked=true;await Idle();
        SetWallpaperSessionLocked(true);Test(dashTimer?.IsEnabled!=true&&TrendVram.Points.Count==0&&DashRam.Text=="—","001 lock stops dashboard polling and clears measurement history");SetWallpaperSessionLocked(false);

        await Viewport(1600,1000);WallpaperNav.IsChecked=true;Click(CollectionsTab);await Idle();
        Test(CollectionTools.IsVisible && !GalleryBody.IsVisible && !MediaTools.IsVisible && CollectionEmpty.IsVisible &&
            !CollectionCreate.IsEnabled && WallLibrary.List().Length==0,"003 empty collection profile is truthful");
        // Use only embedded project-owned artwork. No real user folders, filenames or screen capture.
        string[] ids=["aurora","obsidian","ocean","sakura","pure","ember"];
        string[] titles=["Liquid Aurora","Obsidian","Ocean","Sakura","Pure","Ember"];
        for(int i=0;i<ids.Length;i++)
        {
            using var resource=Application.GetResourceStream(new Uri($"pack://application:,,,/Nexora;component/Assets/Aurora/{ids[i]}.png"))!.Stream;
            string file=Path.Combine(dir,titles[i]+".png");using(var dst=File.Create(file))resource.CopyTo(dst);
            var receipt=await ImportGalleryFilesAsync([file]);
            Test(receipt is {Added:1,Failed:0},"real import "+ids[i]);
            Click(CollectionsTab);await Idle();Click(CollectionCreate);
            CollectionMember.SelectedItem=catalogItems.Single(x=>x.Title==titles[i]);
            CollectionDraftName.Text=titles[i];
            CommitCollectionEdit(this,new RoutedEventArgs());
            Test(Catalog.ReadChoices()[catalogItems.Single(x=>x.Title==titles[i]).Key].Collection==titles[i],"persist collection "+ids[i]);
        }
        Click(CollectionsTab);await Idle();
        Test(CollectionTiles.Items.Count==6 && !CollectionEmpty.IsVisible && !GalleryBody.IsVisible,"003 six actual tiles without duplicate gallery");
        CollectionTiles.SelectedItem=CollectionTiles.Items.OfType<WallCollectionCard>().Single(x=>x.Name==titles[0]);
        await Shot("003_wallpaper-collections");
        Click(OpenCollectionRename);CollectionRenameName.Text="Obsidian";Click(CommitCollectionRename);
        Test(CollectionRenameEditor.IsVisible && CollectionRenameError.Text.Length>0,"003 duplicate rename rejected");
        CollectionRenameName.Text="Aurora QA";Click(CommitCollectionRename);await Idle();
        Test(SelectedGalleryCollection=="Aurora QA" && CollectionTiles.Items.OfType<WallCollectionCard>().Any(x=>x.Name=="Aurora QA"),"003 rename round trip");
        Click(CollectionRemove);CancelCollectionEdit(this,new RoutedEventArgs());Test(SelectedGalleryCollection=="Aurora QA" && WallLibrary.List().Length==6,"003 cancel preserved membership");
        Click(CollectionRemove);CommitCollectionEdit(this,new RoutedEventArgs());Test(WallLibrary.List().Length==6 && CollectionTiles.Items.Count==5,"003 removal only unlinks membership");
        Click(AllMedia);GalleryCollection.SelectedIndex=0;await Idle();await Shot("002_wallpapers");
        await Viewport(1600,1150);Click(ReviewImage);await Idle();
        Test(StillReview.IsVisible && !GalleryWorkspace.IsVisible && StillMonitorHeading.Text.Contains("×",StringComparison.Ordinal) &&
            StillGuideLayer.IsVisible && StillGuides.Content is ReferencePreview stillGuide&&stillGuide.Metrics.Length==3&&stillGuide.Metrics[0].Text.StartsWith("CPU ",StringComparison.Ordinal),"007 selected still and true display resolution");
        Test(ReferencePreviewBarWidth("45 %",System.Globalization.CultureInfo.InvariantCulture)==45*2.88&&
            ReferencePreviewBarWidth("—",System.Globalization.CultureInfo.InvariantCulture)==0&&ReferencePreviewBarWidth("101 %",System.Globalization.CultureInfo.InvariantCulture)==0,
            "W22 preview bars are only bounded actual percent readings");
        await Shot("007_wallpaper-preview");StillGuideToggle.IsChecked=false;
        Test(!StillGuideLayer.IsVisible && MediaStill.Source!=null,"007 optional overlay hides without touching actual image");
        StillGuideToggle.IsChecked=true;Click(StillToInspector);await Idle();Test(!StillReview.IsVisible&&Inspector.IsVisible&&wallpaperSessions.Snapshot().Length==0,"007 return to real monitor settings never applies");
        await Viewport(1600,1000);Click(PlaylistTab);await Idle();Click(PlaylistNew);PlaylistName.Text="Вечерняя коллекция";PlaylistSeconds.Text="900";
        foreach(string title in titles.Take(4)){PlaylistMedia.SelectedItem=catalogItems.Single(x=>x.Title==title);Click(PlaylistAdd);}
        Test(playlistDraft.Count==4 && PlaylistItems.Items.OfType<PlaylistTile>().All(x=>x.IntervalLabel=="15:00") && PlaylistItems.Items.OfType<PlaylistTile>().Select(x=>x.Order).SequenceEqual([1,2,3,4]),"004 four real ordered entries");
        PlaylistItems.SelectedIndex=3;Click(PlaylistUp);Click(PlaylistSave);
        Test(PlaylistStore.Load().Lists.Any(x=>x.Name=="Вечерняя коллекция" && x.Keys.SequenceEqual(playlistDraft)) && playlistRuns.Count==0,"004 saved order; no playback");
        await Shot("004_wallpaper-playlists");
        Click(AddMedia);await Idle();
        Test(ImportPanel.IsVisible && !GalleryBody.IsVisible && !PlaylistPanel.IsVisible && !CommitWallFiles.IsEnabled,"005 standalone import empty");
        await Shot("005_wallpaper-import");
        StagePendingWallFiles([Path.Combine(dir,titles[0]+".png")]);
        Test(pendingWallFiles.Length==1 && CommitWallFiles.IsEnabled && WallLibrary.List().Length==6,"005 staging never imported");
        Click(ClearWallFiles);Test(pendingWallFiles.Length==0 && !CommitWallFiles.IsEnabled && WallLibrary.List().Length==6,"005 cancellation cleared ephemeral choice");
        StagePendingWallFiles([Path.Combine(dir,titles[0]+".png")]);Click(CommitWallFiles);
        for(int i=0;i<150 && importCancellation!=null;i++)await Task.Delay(40);
        Test(importCancellation==null && WallLibrary.List().Length==6 && pendingWallFiles.Length==0,"005 existing validator deduplicated staged PNG");
        Click(AddMedia);StagePendingWallFiles([Path.Combine(dir,"unknown.dat")]);Click(CommitWallFiles);
        for(int i=0;i<150 && importCancellation!=null;i++)await Task.Delay(40);
        Test(ImportPanel.IsVisible && WallLibrary.List().Length==6 && ProjectReport.Text.Contains("1",StringComparison.Ordinal),"005 invalid extension rejected without mutation");
        Click(AddMedia);var oldScope=stagedImportGeneration;Click(CollectionsTab);Click(AddMedia);await Idle();
        Test(!StagedScopeIsCurrent(oldScope) && await ImportGalleryFilesAsync([Path.Combine(dir,titles[0]+".png")],titles[1],oldScope)==null,"005 revisiting import cannot revive an earlier intent");
        var png=Path.Combine(dir,"Synthetic copper tile.png");
        using(var file=File.Create(png)){var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(BitmapSource.Create(2,2,96,96,PixelFormats.Bgr32,null,new byte[]{9,20,110,0,6,40,130,0,1,55,142,0,4,50,125,0},8)));enc.Save(file);}
        void PickDestination()=>WallImportCollection.SelectedItem=WallImportCollection.Items.OfType<ComboBoxItem>().Single(x=>Equals(x.Tag,titles[1]));
        PickDestination();StagePendingWallFiles([png]);Click(CommitWallFiles);
        for(int i=0;i<220&&stagedImportInFlight;i++)await Task.Delay(30);
        var copper=catalogItems.Single(x=>x.Title=="Synthetic copper tile");
        Test(WallLibrary.List().Length==7 && Catalog.ReadChoices()[copper.Key].Collection==titles[1],"005 true imported identity linked only to selected collection");
        Click(AddMedia);PickDestination();var savedChoices=Catalog.ReadChoices();StagePendingWallFiles([Path.Combine(dir,titles[0]+".png")]);Click(CommitWallFiles);
        for(int i=0;i<220&&stagedImportInFlight;i++)await Task.Delay(30);
        var nowChoices=Catalog.ReadChoices();Test(savedChoices.Count==nowChoices.Count&&savedChoices.All(e=>nowChoices.TryGetValue(e.Key,out var next)&&e.Value==next),"005 duplicate cannot assign an existing wallpaper");
        WidgetsNav.IsChecked=true;Click(EditorTab);await Idle();Test(WidgetMapEditor.IsVisible&&StudioWidgetInspector.IsVisible,"008 real editor and properties");await Shot("008_widgets");
        if(WidgetPaletteDisclosure.IsVisible)
        {
            Click(WidgetPaletteDisclosure);await Idle();
            Test(WidgetStripItems.Children.Cast<UIElement>().Count(e=>e.IsVisible)==mapRows.Length&&WidgetStrip.ScrollableHeight<1,"W21 keyboard-operable disclosure exposes every genuine element");
            Click(WidgetPaletteDisclosure);await Idle();
        }
        Click(LibraryTab);await Idle();
        Test(WidgetCatalogPage.IsVisible && !BoardContent.IsVisible && WidgetCatalogTiles.Children.Count==mapRows.Count(r=>r.Slot==0),"009 catalog lists real available base widget rows");
        await Shot("009_widget-library");
        WidgetCatalogFilter.SelectedIndex=3;WidgetCatalogQuery.Text="note";await Idle();
        Test(WidgetCatalogTiles.Children.Count==1 && WidgetCatalogTiles.Children[0] is Button {Tag:"note"},"009 category plus query selects only private note draft");
        Click((Button)WidgetCatalogTiles.Children[0]);await Idle();
        Test(WidgetMapEditor.IsVisible && WidgetMapTarget.SelectedItem is MapRow {Kind:"note"}&&!File.Exists(DesktopWidgetFile),"009 actual selected draft never published");
        WidgetCatalogQuery.Clear();WidgetCatalogFilter.SelectedIndex=0;
        await Viewport(1600,1285);Click(TemplatesTab);await Idle();var priorDraft=DesktopWidgetDraft();
        foreach(var pick in WidgetTemplateChoices.Children.OfType<Button>()){
            Click(pick);await Idle();Test(widgetStageArtId==pick.Tag as string && WidgetTemplateCanvas.Children.OfType<Canvas>().Single().Children.Count==currentLayoutChoice.Places.Length,
                "010 actual independent template placements "+pick.Tag);
        }
        Click(WidgetTemplateChoices.Children.OfType<Button>().First());await Idle();await Shot("010_widget-templates");
        Test(WidgetTemplateUse.IsEnabled&&WidgetTemplateUse.IsVisible,"010 draft button available");
        Click(WidgetTemplateUse);Test(MatchesAppliedTemplate&&!File.Exists(DesktopWidgetFile),"010 changed only current draft");
        Click(WidgetTemplateUse);Click(WidgetTemplateUndo);Test(SameLayout(priorDraft,DesktopWidgetDraft()) && !File.Exists(DesktopWidgetFile),"010 repeated apply then undo gives original draft");
        var other=new DesktopWidgetPlacement("clock","Synthetic other display",11,22,125,true,0,2,2);
        var merged=MergeReferenceLayout([other],"Synthetic target",LayoutChoices[0]);
        Test(merged!=null && merged.Contains(other) && merged.Any(p=>p.Display=="Synthetic target"&&p.Kind=="clock"&&p.Slot==1),"010 pure policy kept other monitor and allocated free slot");
        await Viewport(1600,1000);Click(WidgetCreatorTab);await Idle();
        var creatorInitialDraft=DesktopWidgetDraft();
        string creatorDisplay=(string)CreatorScreen.SelectedItem;
        Test(WidgetCreatorPage.IsVisible&&!WidgetMapEditor.IsVisible&&!WidgetTemplatePage.IsVisible&&creatorHasContext&&CreatorAdd.IsEnabled&&
            CreatorSource.Items.OfType<ComboBoxItem>().Select(c=>(string)c.Tag).SequenceEqual(CreatorKinds)&&!widgetClockTimer.IsEnabled,
            "W25 six genuine non-private supported sources; no creator telemetry timer");
        var clockPreview=(DraftWidgetView)((Border)((Viewbox)CreatorPreview.Content).Child).Child;
        Test(CreatorKind=="clock"&&DateTime.TryParseExact(clockPreview.Value.Text,"HH:mm",System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None,out _)&&DesktopWidgetDraft().SequenceEqual(creatorInitialDraft),
            "W25 actual local clock snapshot, unchanged map before adding");
        await Shot("011_widget-creator");
        var hadCpu=draftReadout.TryGetValue("cpu",out var savedCpu);KeepDraftReading("cpu",null);
        try{
            CreatorSource.SelectedItem=CreatorSource.Items.OfType<ComboBoxItem>().Single(c=>Equals(c.Tag,"cpu"));await Idle();
            Test(((DraftWidgetView)((Border)((Viewbox)CreatorPreview.Content).Child).Child).Value.Text=="—"&&!widgetClockTimer.IsEnabled,
                "W25 missing CPU snapshot remains unavailable, no substitute zero or subscription");
        }finally{if(hadCpu)draftReadout["cpu"]=savedCpu;else draftReadout.Remove("cpu");}
        var clockPick=VisualDescendants<Button>(CreatorSources).Single(b=>Equals(b.Tag,"clock"));
        Click(clockPick);CreatorPanel.SelectedIndex=2;CreatorFont.Value=2;CreatorScale.SelectedIndex=2;await Idle();
        var customPreview=(Border)((Viewbox)CreatorPreview.Content).Child;
        Test(CreatorKind=="clock"&&CreatorFontStyle==2&&CreatorScaleValue==125&&customPreview.Width==262.5&&
            customPreview.Child is DraftWidgetView cv&&cv.Value.FontSize>40,
            "W25 actual source button and validated font/panel/size update only preview");
        await Viewport(440,300);CreatorAdd.BringIntoView();await Idle();Reach(CreatorAdd,"W25 creator at 440×300");
        Test(Grid.GetRow(CreatorCanvasCard)==1&&Grid.GetRow(CreatorPropertiesCard)==2,"W25 narrow creator uses page scrolling, not clipped inspector");
        Click(CreatorCancel);await Idle();Click(CreatorAdd);
        Test(WidgetMapEditor.IsVisible&&CreatorPreview.Content==null&&DesktopWidgetDraft().SequenceEqual(creatorInitialDraft)&&!File.Exists(DesktopWidgetFile),
            "W25 cancel and stale action after leaving preserve exact draft and no file");
        await Viewport(1024,720);Click(WidgetCreatorTab);await Idle();
        CreatorScreen.ItemsSource=new[]{"Synthetic disconnected monitor"};CreatorScreen.SelectedItem="Synthetic disconnected monitor";await Idle();
        Test(!CreatorAdd.IsEnabled,"W25 forged missing monitor disables actual draft action");Click(CreatorAdd);
        Test(DesktopWidgetDraft().SequenceEqual(creatorInitialDraft),"W25 missing monitor never adds");
        Click(WidgetCreatorTab);await Idle();Test(CreatorScreen.SelectedItem is string d&&CurrentMapDisplay(d),"W25 explicit re-entry rebuilds current monitor choices");
        SetWallpaperSessionLocked(true);await Idle();Click(CreatorAdd);
        Test(!CreatorAdd.IsEnabled&&CreatorPreview.Content==null&&DesktopWidgetDraft().SequenceEqual(creatorInitialDraft),"W25 locked creator clears preview and cannot add");
        SetWallpaperSessionLocked(false);await Idle();
        Test(CreatorAdd.IsEnabled&&CreatorKind=="clock"&&DesktopWidgetDraft().SequenceEqual(creatorInitialDraft),"W25 unlock starts fresh configuration, never auto-adds");
        CreatorPanel.SelectedIndex=-1;await Idle();Click(CreatorAdd);
        Test(!CreatorAdd.IsEnabled&&DesktopWidgetDraft().SequenceEqual(creatorInitialDraft),"W25 invalid style denied");
        Click(CreatorCancel);Click(WidgetCreatorTab);await Idle();
        Test(CreatorAdd.IsEnabled&&!File.Exists(DesktopWidgetFile),"W25 fresh empty persisted layout before synthetic stale-file case");
        byte[] staleLayout=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
            new[]{new DesktopWidgetPlacement("clock",creatorDisplay,15,20)},DesktopWidgetLayout.Json);
        using(var stale=new FileStream(DesktopWidgetFile,FileMode.CreateNew,FileAccess.Write,FileShare.None)){stale.Write(staleLayout);}
        try{
            Click(CreatorAdd);await Idle();
            Test(!CreatorAdd.IsEnabled&&DesktopWidgetDraft().SequenceEqual(creatorInitialDraft)&&File.ReadAllBytes(DesktopWidgetFile).SequenceEqual(staleLayout),
                "W25 exact newer synthetic persisted file denies draft action, bytes untouched");
        }finally{if(File.ReadAllBytes(DesktopWidgetFile).SequenceEqual(staleLayout))File.Delete(DesktopWidgetFile);}
        Click(CreatorCancel);
        var lockedClock=new DesktopWidgetPlacement("clock",creatorDisplay,90,9,100,true,0,1,1);
        var sibling=new DesktopWidgetPlacement("disk",creatorDisplay,10,55,80,false,0,0,0);
        LoadMapDraft([lockedClock,sibling]);widgetFonts["ram"]=2;widgetPanels["ram"]=1;
        Click(WidgetCreatorTab);await Idle();CreatorPanel.SelectedIndex=2;CreatorFont.Value=2;CreatorScale.SelectedIndex=2;await Idle();
        var expectedCreated=BuildCreatedWidgetPlacement();
        Test(expectedCreated is {Kind:"clock",Slot:1,Panel:2,Font:2,Scale:125,Locked:false}&&CreatorAdd.IsEnabled&&CreatorAdd.Focusable&&CreatorAdd.IsTabStop&&
            new System.Windows.Automation.Peers.ButtonAutomationPeer(CreatorAdd).GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)!=null,
            "W25 protected existing lock allocates independent typed slot with actual keyboard/UIA action");
        Click(CreatorAdd);await Idle();var createdRows=DesktopWidgetDraft();Click(CreatorAdd);
        Test(WidgetMapEditor.IsVisible&&WidgetMapTarget.SelectedItem is MapRow {Kind:"clock",Slot:1}&&createdRows.Length==3&&
            createdRows.Contains(lockedClock)&&createdRows.Contains(sibling)&&createdRows.Contains(expectedCreated!)&&DesktopWidgetDraft().SequenceEqual(createdRows)&&
            widgetFonts["ram"]==2&&widgetPanels["ram"]==1&&!File.Exists(DesktopWidgetFile)&&!DesktopWidgetApply.IsEnabled&&desktopWidgets==null,
            "W25 one explicit action adds unique real instance, preserves all other and inactive styles, no apply/write/replay");
        var fullKinds=new[]{"clock","calendar","month","disk","cpu","ram","uptime","summary","gpu","vram"};
        var full=fullKinds.Select(k=>new DesktopWidgetPlacement(k,creatorDisplay,50,50)).ToArray();LoadMapDraft(full);
        Click(WidgetCreatorTab);await Idle();Click(CreatorAdd);
        Test(!CreatorAdd.IsEnabled&&SameLayout(full,DesktopWidgetDraft()),"W25 ten-card capacity fails closed without truncation");
        Click(CreatorCancel);LoadMapDraft(creatorInitialDraft);
        Test(SameLayout(creatorInitialDraft,DesktopWidgetDraft())&&!File.Exists(DesktopWidgetFile)&&desktopWidgets==null,
            "W25 restores isolated fixture and retains original editor/010 state");
        await Viewport(1600,1000);Click(PrivacyTab);await Idle();
        Test(PrivacyContent.IsVisible&&PrivacyContent.Children.Count==3&&PrivacyTasksBoard.IsVisible&&PrivacyNoteBoard.IsVisible&&DesktopPhotoChoose.IsVisible&&
            !BoardContent.IsVisible&&DesktopNotePreview.Text==""&&DesktopPhotoPreview.Source==null,"012 three isolated permission cards with no private content");
        await Shot("012_widget-privacy");bool savedVisibility=widgetNoteHidden;Click(PrivacyNoteBoard);await Idle();
        Test(BoardContent.IsVisible&&!PrivacyContent.IsVisible&&widgetNoteHidden==savedVisibility&&!File.Exists(Path.Combine(dir,DesktopNoteStore.FileName)),"012 board link cannot change note visibility or publish");
        await Viewport(1600,1129);LooksNav.IsChecked=true;await Idle();
        Test(AppearanceThemesPane.IsVisible&&LooksScenes.Children.OfType<Button>().Count()==6&&!AppearanceApplyScene.IsEnabled,"013 six real local Studio themes in a single active panel");
        await Shot("013_appearance");
        var preScene=studioOptions.Scene;Click(LooksScenes.Children.OfType<Button>().Single(b=>Equals(b.Tag,"obsidian")));
        Test(CurrentScene.Id==preScene && AppearanceApplyScene.IsEnabled && stagedTheme=="obsidian","013 selection changes the visual draft only");
        Click(AppearanceColorsTab);Click(AppearanceThemesTab);
        Test(stagedTheme==null&&!AppearanceApplyScene.IsEnabled&&studioOptions.Scene==preScene,"013 tab exit cancels uncommitted theme");
        Click(LooksScenes.Children.OfType<Button>().Single(b=>Equals(b.Tag,"pure")));
        SetDesktopSuspended(true);SetDesktopSuspended(false);Click(AppearanceApplyScene);
        Test(stagedTheme==null&&CurrentScene.Id==preScene,"013 unlock cannot revive a discarded theme draft");
        Click(LooksScenes.Children.OfType<Button>().Single(b=>Equals(b.Tag,"pure")));Click(AppearanceApplyScene);
        Test(CurrentScene.Id=="pure" && ReadStudioOptions(dir,false).Scene=="pure" && !desktopAllowed,"013 apply persists only the Studio theme");
        Click(LooksScenes.Children.OfType<Button>().Single(b=>Equals(b.Tag,preScene)));Click(AppearanceApplyScene);
        await Viewport(1600,1000);Click(AppearanceColorsTab);await Idle();
        Test(AppearanceColorsPane.IsVisible&&!AppearanceThemesPane.IsVisible&&StudioAccentInput.IsVisible&&ReferenceAccentSwatches.Children.Count==7&&Grid.GetRow(AppearanceSampleBox)==1,"014 seven named choices, real hex, stacked sample");await Shot("014_appearance-colors");
        string accentBefore=prefs.Accent;StudioAccentInput.Text="error";Click(StudioApplyAccent);
        Test(prefs.Accent==accentBefore&&StudioAccentStatus.Text.Length>0,"014 bad hex leaves preferences untouched");StudioAccentInput.Text=StudioAccentChoice;
        var beforeColorsPrefs=prefs;var beforeColorsOptions=studioOptions;byte[] beforeColorBytes=File.ReadAllBytes(store.FilePath);
        int colorsWidth=requestedWidth,colorsHeight=requestedHeight;
        try{
            var mint=ReferenceAccentSwatches.Children.OfType<Button>().Single(b=>Equals(b.Tag,"#73E3C5"));
            Test(mint.IsEnabled&&new System.Windows.Automation.Peers.ButtonAutomationPeer(mint).GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)!=null,
                "W26 actual keyboard-accessible swatch retains invoke behavior");
            Click(mint);await Idle();
            Test(prefs.Accent=="#73E3C5"&&Equals(mint.BorderThickness,new Thickness(2)),"W26 actual selected swatch updates existing accent preference and selection ring");
            StudioAccentInput.Text="#8066CC";Click(StudioApplyAccent);await Idle();
            Test(prefs.Accent=="#8066CC","W26 actual HEX action uses original validated color path");CheckColorSamples("custom dark");
            Change(prefs with{Theme="Light"});await Idle();CheckColorSamples("light");
            UpdateStudioOptions(studioOptions with{Oled=true});Change(prefs with{Theme="Dark"});await Idle();CheckColorSamples("OLED");
            Click(StudioUseSceneAccent);await Idle();
            Test(prefs.Accent=="#9D87FF"&&!studioOptions.PinDefaultAccent,"W26 actual scene accent reset retains original behavior");
            await Viewport(760,720);await Shot("014-colors-compact");
            await Viewport(440,300);StudioAccentInput.BringIntoView();await Idle();CheckColorSamples("440 × 300");
            var hexBounds=StudioAccentInput.TransformToAncestor(StudioRoot).TransformBounds(new Rect(new Point(),StudioAccentInput.RenderSize));
            Test(hexBounds.Left>=0&&hexBounds.Right<=StudioRoot.ActualWidth+1&&StudioAccentInput.IsVisible,"W26 extreme HEX entirely reachable");
            StudioApplyAccent.BringIntoView();await Idle();Reach(StudioApplyAccent,"W26 extreme HEX action");
        }finally{
            Keyboard.ClearFocus();UpdateStudioOptions(beforeColorsOptions);Change(beforeColorsPrefs);SyncControls();ApplyTheme();
            await Viewport(colorsWidth,colorsHeight);
        }
        Test(prefs==beforeColorsPrefs&&studioOptions==beforeColorsOptions&&File.ReadAllBytes(store.FilePath).SequenceEqual(beforeColorBytes),
            "W26 exact original isolated appearance restored, reference viewport retained");
        // W28 uses a distinct already-owned Studio UI options document, never
        // the desktop/core profile. Test migration in a fresh synthetic child.
        string migration=Path.Combine(dir,"material-options-"+Guid.NewGuid().ToString("N"));
        Test(!Directory.Exists(migration),"W28 fresh synthetic options migration directory");
        Directory.CreateDirectory(migration);
        string migrationFile=Path.Combine(migration,"studio-ui.json");
        try{
            StudioOptions ReadSyntheticOptions(string text,string label)
            {
                File.WriteAllText(migrationFile,text);
                byte[] original=File.ReadAllBytes(migrationFile);
                var value=ReadStudioOptions(migration,false);
                Test(File.ReadAllBytes(migrationFile).SequenceEqual(original),"W28 migration read never writes "+label);
                return value;
            }
            var old=ReadSyntheticOptions("{\"Compact\":true,\"Motion\":1,\"English\":true,\"Scene\":\"ember\"}","legacy");
            Test(old.Compact&&old.Motion==1&&old.English&&old.Scene=="ember"&&!old.GlassCards&&old.WorkspaceRadius==12,
                "W28 old options retain values and exact opaque 12 DIP defaults");
            var invalid=ReadSyntheticOptions("{\"Compact\":true,\"Motion\":1,\"Scene\":\"ember\",\"GlassCards\":true,\"WorkspaceRadius\":99}","range");
            Test(invalid.Compact&&invalid.Scene=="ember"&&invalid.GlassCards&&invalid.WorkspaceRadius==12&&ReadStudioOptions(migration,true)==new StudioOptions(),
                "W28 invalid new radius normalizes without losing earlier valid preferences; protected read defaults");
            const string earlier="\"Compact\":true,\"Motion\":1,\"English\":true,\"Scene\":\"ember\"";
            bool OlderPreserved(StudioOptions value)=>value.Compact&&value.Motion==1&&value.English&&value.Scene=="ember";
            foreach(string badGlass in new[]{"\"yes\"","null","3","{}"})
            {
                var repaired=ReadSyntheticOptions("{"+earlier+",\"GlassCards\":"+badGlass+",\"WorkspaceRadius\":18}","invalid material type");
                Test(OlderPreserved(repaired)&&!repaired.GlassCards&&repaired.WorkspaceRadius==18,
                    "W28 invalid material type defaults only that option, valid radius and legacy values retained");
            }
            foreach(string badRadius in new[]{"\"18\"","null","12.5","{}"})
            {
                var repaired=ReadSyntheticOptions("{"+earlier+",\"GlassCards\":true,\"WorkspaceRadius\":"+badRadius+"}","invalid radius type");
                Test(OlderPreserved(repaired)&&repaired.GlassCards&&repaired.WorkspaceRadius==12,
                    "W28 invalid radius type defaults only that option, valid glass and legacy values retained");
            }
            var both=ReadSyntheticOptions("{"+earlier+",\"GlassCards\":null,\"WorkspaceRadius\":null}","both null");
            Test(OlderPreserved(both)&&!both.GlassCards&&both.WorkspaceRadius==12,"W28 both malformed optional fields preserve earlier options");
            Test(ReadSyntheticOptions("{"+earlier+",\"Motion\":\"bad\"}","malformed old option")==new StudioOptions(),
                "W28 malformed earlier option keeps established whole-profile fallback");
            Test(ReadSyntheticOptions("{broken","invalid JSON")==new StudioOptions(),"W28 malformed options use established safe defaults");
        }finally{if(File.Exists(migrationFile))File.Delete(migrationFile);Directory.Delete(migration);}
        string studioMaterialFile=Path.Combine(dir,"studio-ui.json");
        byte[] materialBefore=File.ReadAllBytes(studioMaterialFile);var optionsBefore=studioOptions;var materialPrefsBefore=prefs;
        int materialWidth=requestedWidth,materialHeight=requestedHeight;
        bool MaterialFilesUntouched()=>File.ReadAllBytes(studioMaterialFile).SequenceEqual(materialBefore)&&
            File.ReadAllBytes(store.FilePath).SequenceEqual(beforeColorBytes)&&prefs==materialPrefsBefore&&!desktopAllowed&&desktopWidgets==null;
        static bool ActualButtonRadius(Button button,int radius)
        {
            button.ApplyTemplate();
            return button.Template.FindName("Chrome",button) is Border chrome&&chrome.CornerRadius==new CornerRadius(radius);
        }
        bool ValidActualGlass(Brush value)
        {
            if(value is not LinearGradientBrush {IsFrozen:true} brush||brush.GradientStops.Count!=2||
                brush.GradientStops.Any(x=>x.Color.A is 0 or 255)||brush.GradientStops[0].Color.A!=brush.GradientStops[1].Color.A)return false;
            var bounds=GlassPaintBounds(brush.GradientStops[0].Color,brush.GradientStops[1].Color,brush.GradientStops[0].Color.A);
            var inks=workspaceInkKeys.Select(ResourceBrush).OfType<SolidColorBrush>().Select(b=>b.Color).ToArray();
            return inks.Length==workspaceInkKeys.Length&&MaterialTextContrast(bounds.Low,bounds.High,inks);
        }
        try{
            Test(MayEditStudioMaterial&&!StudioMaterialDraftActive&&!studioOptions.GlassCards&&studioOptions.WorkspaceRadius==12&&
                AppearanceAccentBox.CornerRadius==new CornerRadius(12)&&AppearanceAccentBox.Background is SolidColorBrush baseCard&&
                ResourceBrush("Panel") is SolidColorBrush basePanel&&baseCard.Color==basePanel.Color&&
                ((CornerRadius)MainContent.Resources["StudioActionRadius"])==new CornerRadius(11)&&
                ActualButtonRadius(StudioApplyAccent,11)&&ActualButtonRadius(AccentDisabledSample,11)&&ActualButtonRadius(CaptionMinimize,11)&&
                StudioMaterialOpaque.IsChecked==true&&!StudioSaveMaterial.IsEnabled&&MaterialFilesUntouched(),
                "W28 original default material, radius and persisted profile exactly unchanged");
            var select=new System.Windows.Automation.Peers.RadioButtonAutomationPeer(StudioMaterialGlass)
                .GetPattern(System.Windows.Automation.Peers.PatternInterface.SelectionItem) as System.Windows.Automation.Provider.ISelectionItemProvider
                ??throw new InvalidOperationException("W28 radio selection provider absent");
            var range=new System.Windows.Automation.Peers.SliderAutomationPeer(StudioMaterialRadius)
                .GetPattern(System.Windows.Automation.Peers.PatternInterface.RangeValue) as System.Windows.Automation.Provider.IRangeValueProvider
                ??throw new InvalidOperationException("W28 slider range provider absent");
            Test(StudioMaterialGlass.Focusable&&StudioMaterialRadius.Focusable&&StudioSaveMaterial.Focusable&&StudioSaveMaterial.IsTabStop&&
                range.Minimum==4&&range.Maximum==20,
                "W28 actual mutually exclusive material selection and keyboard/UIA bounded radius slider");
            select.Select();range.SetValue(18);await Idle();
            Test(StudioMaterialDraftActive&&StudioSaveMaterial.IsEnabled&&ValidActualGlass(AppearanceSampleBox.Background)&&
                AppearanceSampleBox.CornerRadius==new CornerRadius(18)&&AccentPrimarySample.CornerRadius==new CornerRadius(15)&&
                AppearanceAccentBox.Background is SolidColorBrush&&AppearanceAccentBox.CornerRadius==new CornerRadius(12)&&
                ActualButtonRadius(StudioApplyAccent,11)&&ActualButtonRadius(AccentDisabledSample,17)&&ActualButtonRadius(CaptionMinimize,11)&&MaterialFilesUntouched(),
                "W28 real translucent frozen sample-only draft; no Studio or profile write");
            Click(StudioCancelMaterial);await Idle();
            Test(!StudioMaterialDraftActive&&AppearanceSampleBox.Background is SolidColorBrush&&AppearanceSampleBox.CornerRadius==new CornerRadius(12)&&MaterialFilesUntouched(),
                "W28 actual cancel restores sample only with exact original bytes");
            StudioMaterialGlass.IsChecked=true;StudioMaterialRadius.Value=17;await Idle();
            Test(StudioMaterialDraftActive,"W28 genuine dirty owner draft before lock");
            SetWallpaperSessionLocked(true);Click(StudioSaveMaterial);await Idle();
            Test(!StudioMaterialDraftActive&&!StudioSaveMaterial.IsEnabled&&MaterialFilesUntouched(),"W28 lock cancels draft and direct Save is refused");
            SetWallpaperSessionLocked(false);await Idle();
            StudioMaterialGlass.IsChecked=true;StudioMaterialRadius.Value=17;await Idle();Hide();await Idle();Show();await Idle();
            Test(!StudioMaterialDraftActive&&!StudioSaveMaterial.IsEnabled&&MaterialFilesUntouched(),"W28 hide clears draft and no apply on return");
            StudioMaterialGlass.IsChecked=true;StudioMaterialRadius.Value=18;await Idle();
            Click(AppearanceColorsTab);await Idle();
            Test(!StudioMaterialDraftActive&&StudioMaterialRadius.Value==12&&MaterialFilesUntouched(),"W28 same-route reselection revokes unsaved material");
            StudioMaterialGlass.IsChecked=true;StudioMaterialRadius.Value=18;await Idle();
            await Viewport(440,300);StudioSaveMaterial.BringIntoView();await Idle();
            Test(Grid.GetRow(StudioMaterialChoices)==1&&Grid.GetRow(StudioMaterialRadiusControls)==1&&StudioMaterialDraftActive,
                "W28 extreme layout stacks actual material controls, retains only pending sample");
            Reach(StudioSaveMaterial,"W28 actual Save at 440×300");
            await Viewport(1600,1000);Click(StudioSaveMaterial);await Idle();
            var committed=studioOptions;
            byte[] saved=File.ReadAllBytes(studioMaterialFile);
            Test(lastStudioOptionsWriteSucceeded&&committed.GlassCards&&committed.WorkspaceRadius==18&&ReadStudioOptions(dir,false)==committed&&
                !saved.SequenceEqual(materialBefore)&&!StudioMaterialDraftActive&&ValidActualGlass(AppearanceAccentBox.Background)&&
                AppearanceAccentBox.CornerRadius==new CornerRadius(18)&&AppearanceSampleBox.CornerRadius==new CornerRadius(18)&&
                ((CornerRadius)MainContent.Resources["StudioActionRadius"])==new CornerRadius(17)&&
                ActualButtonRadius(StudioApplyAccent,17)&&ActualButtonRadius(AccentDisabledSample,17)&&ActualButtonRadius(CaptionMinimize,11)&&
                File.ReadAllBytes(store.FilePath).SequenceEqual(beforeColorBytes)&&prefs==materialPrefsBefore&&!desktopAllowed&&desktopWidgets==null,
                "W28 one actual explicit save persists only Studio options and applies real workspace appearance");
            await Shot("014-material-glass");
            HomeNav.IsChecked=true;await Idle();
            var liveCards=VisualDescendants<Border>(OverviewPage).Where(b=>b.Style==FindResource("WorkspaceCard")&&
                b.ReadLocalValue(Border.BackgroundProperty)==DependencyProperty.UnsetValue).ToArray();
            Test(liveCards.Length>0&&liveCards.Any(b=>ValidActualGlass(b.Background)&&b.CornerRadius==new CornerRadius(18))&&
                ResourceBrush("Panel") is SolidColorBrush&&ResourceBrush("StudioWorkspaceCardPaint") is SolidColorBrush&&
                ((CornerRadius)FindResource("StudioActionRadius"))==new CornerRadius(11),
                "W28 genuine Overview cards change, global outside workspace material and radius remain original");
            LooksNav.IsChecked=true;Click(AppearanceColorsTab);await Idle();
            int actualGlassCases=0;
            foreach(var scene in Scenes)foreach(string theme in new[]{"Dark","Light","OLED"})
            {
                studioOptions=committed with{Scene=scene.Id,Oled=theme=="OLED"};
                prefs=materialPrefsBefore with{Theme=theme=="OLED"?"Dark":theme,Accent="#9D87FF"};
                ApplyTheme();await Idle();
                Test(AppearanceAccentBox.CornerRadius==new CornerRadius(18)&&
                    (materialSavedGlass?ValidActualGlass(AppearanceAccentBox.Background):AppearanceAccentBox.Background is SolidColorBrush&&
                        StudioMaterialStatus.Text.Contains("непрозрачный",StringComparison.Ordinal))&&
                    File.ReadAllBytes(studioMaterialFile).SequenceEqual(saved)&&File.ReadAllBytes(store.FilePath).SequenceEqual(beforeColorBytes),
                    "W28 actual resolved scene/theme contrast or opaque fallback without extra writes "+scene.Id+" "+theme);
                if(materialSavedGlass)actualGlassCases++;
            }
            Test(actualGlassCases>0,"W28 actual material capability not a permanent opaque substitute");
            studioOptions=committed;prefs=materialPrefsBefore with{Theme="Dark",Accent="#777777"};ApplyTheme();await Idle();
            Test(materialSavedGlass?ValidActualGlass(AppearanceAccentBox.Background):AppearanceAccentBox.Background is SolidColorBrush,
                "W28 actual custom accent has conservative contrast or honest fallback");
            var hc=BuildStudioMaterial(ResourceBrush("Panel"),Colors.Black,Colors.Black,Colors.White,[Colors.White],true,18,true);
            var fallback=BuildStudioMaterial(ResourceBrush("Panel"),Colors.Black,Colors.Black,Colors.White,[Color.FromRgb(25,25,25)],true,18,false);
            Test(!hc.Glass&&hc.Radius==12&&!fallback.Glass&&fallback.Radius==18&&hc.Surface is SolidColorBrush&&fallback.Surface is SolidColorBrush,
                "W28 deterministic HC and insufficient-contrast opaque fallback (no OS high-contrast change)");
            studioOptions=committed;prefs=materialPrefsBefore;ApplyTheme();await Idle();
            Test(ReadStudioOptions(dir,false)==committed&&File.ReadAllBytes(studioMaterialFile).SequenceEqual(saved),"W28 theme transitions preserve explicitly saved local record");
            // The held file is exclusively this owned fixture's existing
            // studio-ui.json. Windows cannot replace it without share-delete.
            using(var held=new FileStream(studioMaterialFile,FileMode.Open,FileAccess.Read,FileShare.Read)){
                StudioMaterialRadius.Value=17;await Idle();Click(StudioSaveMaterial);await Idle();
                Test(!lastStudioOptionsWriteSucceeded&&studioOptions.WorkspaceRadius==17&&ReadStudioOptions(dir,false)==committed&&
                    File.ReadAllBytes(studioMaterialFile).SequenceEqual(saved)&&File.ReadAllBytes(store.FilePath).SequenceEqual(beforeColorBytes)&&
                    StudioMaterialStatus.Text.Contains("Файл не сохранён",StringComparison.Ordinal)&&!Directory.EnumerateFiles(dir,".studio-*.tmp").Any(),
                    "W28 held synthetic options file rejects replacement, session-only status and exact disk bytes");
            }
        }finally{
            // The original record has been explicitly committed in this
            // isolated profile before W28; restore it through the same writer.
            studioOptions=ReadStudioOptions(dir,false);UpdateStudioOptions(optionsBefore);prefs=materialPrefsBefore;
            SyncControls();ApplyTheme();await Viewport(materialWidth,materialHeight);
        }
        Test(studioOptions==optionsBefore&&ReadStudioOptions(dir,false)==optionsBefore&&MaterialFilesUntouched()&&
            !StudioMaterialDraftActive&&AppearanceAccentBox.Background is SolidColorBrush&&AppearanceAccentBox.CornerRadius==new CornerRadius(12)&&
            ActualButtonRadius(StudioApplyAccent,11)&&ActualButtonRadius(AccentDisabledSample,11)&&ActualButtonRadius(CaptionMinimize,11),
            "W28 exact original isolated Studio/core bytes and real button geometry restored, reference viewport retained");
        var preLocalPane=prefs;Click(AppearanceWindowsTab);await Idle();
        var systemLinks=SystemReferenceButtons(WindowsReferenceRows).ToArray();
        Test(AppearanceWindowsPane.IsVisible&&systemLinks.Length==3&&systemLinks.All(x=>!x.IsEnabled&&WindowsAppearanceLinks.Find(x.Tag as string)!=null),"015 three allowlisted system routes, external handoff blocked in isolated QA");await Shot("015_appearance-windows");
        foreach(var x in systemLinks)Click(x);Test(StudioWindowsResult.Text==""&&prefs==preLocalPane,"015 no external launch or appearance write in isolated profile");
        Click(AppearanceSoundsTab);await Idle();var soundButtons=SystemReferenceButtons(SoundReferenceRows).ToArray();
        Test(AppearanceSoundsPane.IsVisible&&soundButtons.Length==4&&soundButtons.All(x=>!x.IsEnabled&&ReferenceSignal((string)x.Tag)!=null)&&ReferenceSignal("unknown")==null,"016 four fixed sound preview routes; no automatic signal");await Shot("016_appearance-sounds");
        foreach(var x in soundButtons)Click(x);Test(StudioSoundsResult.Text==""&&prefs==preLocalPane,"016 isolated run silent, no mixer or preference write");
        Click(AppearanceBrowserTab);await Idle();Test(AppearanceBrowserPane.IsVisible&&AppearanceOpenImport.IsEnabled&&AppearanceOpenExport.IsEnabled&&AppearanceBrowserPreset.Items.Count>=5,"017 typed export and preview-only import");
        await Shot("017_appearance-browser");
        var consent=appearancePickerScope;var exchange=CurrentBrowserExchangeProfile()!;
        string transfer=System.IO.Path.Combine(dir,"synthetic-mode-exchange.json"),denied=System.IO.Path.Combine(dir,"stale-picker.json");
        var beforeExchange=File.ReadAllBytes(store.FilePath);
        FinishAppearanceExport(consent,transfer,exchange);Test(ModeProfileFiles.Import(transfer)==exchange&&File.ReadAllBytes(store.FilePath).SequenceEqual(beforeExchange),"017 schema round-trip without applying preferences");
        var identity=File.ReadAllBytes(transfer);FinishAppearanceExport(consent,transfer,exchange);
        Test(AppearanceExportStatus.Text.Contains("не сохранён",StringComparison.Ordinal)&&File.ReadAllBytes(transfer).SequenceEqual(identity),"017 refused overwrite");
        Click(AppearanceThemesTab);Click(AppearanceBrowserTab);FinishAppearanceExport(consent,denied,exchange);
        Test(!File.Exists(denied),"017 reopened pane cannot revive stale picker");
        FinishAppearanceImport(appearancePickerScope,transfer);
        Test(ModesPage.IsVisible&&SelectedMode()==exchange&&File.ReadAllBytes(store.FilePath).SequenceEqual(beforeExchange),"017 supported file opened established preview; no auto apply or browser launch");
        EffectsNav.IsChecked=true;await Idle();Test(EffectSceneGallery.Items.Count==6&&EffectSurface.IsVisible&&!EffectRunning&&EffectSceneGallery.Items.OfType<ListBoxItem>().All(item=>item.Content is StackPanel sp&&sp.Children[0] is Border{Child:Image {Source:BitmapSource {PixelWidth:256,PixelHeight:112,IsFrozen:true}}}),"018 six accessible real effects with separate non-playing inspector");
        EffectSceneGallery.SelectedIndex=3;await Idle();Test(EffectPreset.SelectedIndex==3&&!EffectRunning,"018 choosing a scene cannot start the compositor");
        await Shot("018_effects");EffectSceneGallery.SelectedIndex=0;
        await Viewport(1600,1302);CustomizerNav.IsChecked=true;await Idle();
        Test(ReferenceDockItems.Items.Count==4&&ReferenceDockSymbols.Children.Count==4&&dock==null,"019 actual ordered built-in catalog without opening a desktop window");await Shot("019_dock");
        bool ThemedRow(ItemsControl list,int index,string templatePart)
        {
            if(list.ItemContainerGenerator.ContainerFromIndex(index) is not Control item)return false;
            item.ApplyTemplate();if(item.Template.FindName(templatePart,item) is not Border {Background:SolidColorBrush fill}||item.Foreground is not SolidColorBrush ink)return false;
            return StudioContrast(fill.Color,ink.Color)>=4.5;
        }
        Test(ReferenceDockItems.Background is SolidColorBrush dw&&dw.Color==((SolidColorBrush)ResourceBrush("Ground")).Color&&ThemedRow(ReferenceDockItems,0,"Surface"),"019 actual list background, row and text follow palette");
        var dockStart=studioDockOriginal!.ToArray();ReferenceDockItems.SelectedIndex=1;Click(DockEarlier);
        Test(!studioDockDraft!.SequenceEqual(dockStart)&&StudioDockOrderStore().Load().SequenceEqual(dockStart)&&dock==null,"019 draft does not publish or launch");
        Click(DockSaveOrder);Test(StudioDockOrderStore().Load().SequenceEqual(studioDockDraft!)&&!studioDockOriginal!.SequenceEqual(dockStart),"019 real saved id order");
        Click(DockLater);Click(DockSaveOrder);Test(StudioDockOrderStore().Load().SequenceEqual(dockStart),"019 restored isolated order");
        ReferenceDockItems.SelectedIndex=1;Click(DockEarlier);
        var externallyChanged=DockCatalog.Move(dockStart,dockStart[2],1);StudioDockOrderStore().Save(externallyChanged);
        Click(DockSaveOrder);Test(StudioDockOrderStore().Load().SequenceEqual(externallyChanged)&&studioDockDraft!.SequenceEqual(externallyChanged),"019 divergent on-disk order refused, no stale overwrite");
        StudioDockOrderStore().Save(dockStart);ReloadStudioDockOrder(null,null);
        await Viewport(1600,1018);DiagnosticsNav.IsChecked=true;await Idle();
        for(int i=0;i<80&&MonitorRamLine.Points.Count<2;i++)await Task.Delay(100);
        Test(MonitorOverviewPane.IsVisible&&MonitorRamLine.Points.Count>=2&&MonitorVramLine.Points.Count<=30&&
            !(MonitorVramValue.Text=="—"&&MonitorVramLine.Points.Count>0)&&!canMeasureNetwork,"020 actual RAM and distinct NVML VRAM availability");await Shot("020_monitoring");
        await Viewport(1600,1000);Click(MonitorRouteProcesses);await Idle();Test(visibleProcessRows.Count==0&&ProcessListScope.SelectedIndex==0,"021 no automatic process enumeration");
        ProcessListScope.SelectedIndex=1;Test(visibleProcessRows.Count==0&&activeProcessCapture==null,"021 choosing a broader scope is not a request");ProcessListScope.SelectedIndex=0;
        Click(ProcessListCapture);for(int i=0;i<100&&activeProcessCapture!=null;i++)await Task.Delay(50);
        Test(visibleProcessRows.Count==1&&visibleProcessRows[0].Pid==Environment.ProcessId&&visibleProcessRows[0].Ram>0,"021 default self-only uses a real owned process");await Shot("021_monitor-processes");Test(ProcessReferenceTable.Background is SolidColorBrush tableBase&&tableBase.Color==((SolidColorBrush)ResourceBrush("Ground")).Color&&ThemedRow(ProcessReferenceTable,0,"Surface"),"021 themed actual row has readable contrast");ProcessListFilter.Text="no-match-synthetic";Test(ProcessReferenceTable.Items.Count==0,"021 local text filter");ProcessListFilter.Clear();
        SetWallpaperSessionLocked(true);SetWallpaperSessionLocked(false);Test(visibleProcessRows.Count==0&&ProcessListScope.SelectedIndex==0&&ProcessListCapture.IsEnabled,"021 locking clears own snapshot, unlock reads nothing");

        Click(ProcessListCapture);Test(activeProcessCapture!=null,"021 second owned snapshot started before navigation");
        Click(MonitorRouteNetwork);await Idle();Test(visibleProcessRows.Count==0&&canMeasureNetwork&&monitoring==null&&tcpRead==null&&networkMeasurement==null&&bitsRead==null&&NetworkRxCurve.Points.Count==0&&NetworkTxCurve.Points.Count==0&&NetworkRxReadout.Text=="Нет измерения","022 entering network clears process rows and sends no packets");await Shot("022_monitor-network");
        for(int i=0;i<30&&activeProcessCapture!=null;i++)await Task.Delay(50);Test(activeProcessCapture==null&&visibleProcessRows.Count==0,"021 leaving cancels the future result");
        Click(MonitorRouteSelf);await Idle();Test(MonitorSelfPane.IsVisible&&DiagnosticsValue.Text.Length>0&&MonitorStudioWorkingSet.Text.Length>0&&!canMeasureNetwork&&!MonitorActiveProbe.IsExpanded&&!MonitorNetworkDetails.IsExpanded,"023 Studio counters separated from adapter and total device");await Shot("023_monitor-nexora");
        Click(MonitorRouteHistory);await Idle();Test(savedMonitorSnapshots.Count==0&&!MonitorClearReadings.IsEnabled,"024 honest unsaved state");await Shot("024_monitor-history");
        for(int i=0;i<60&&!MonitorKeepReading.IsEnabled;i++)await Task.Delay(100);
        Click(MonitorKeepReading);Test(savedMonitorSnapshots.Count==1&&MonitorClearReadings.IsEnabled,"024 explicit local in-memory snapshot");Click(MonitorClearReadings);Test(savedMonitorSnapshots.Count==0,"024 clear session snapshots");
        var originalGames=gameLibrary;
        try
        {
            gameLibrary=new([new("Тестовая игра A",Path.Combine(dir,"SyntheticA.exe")),new("Тестовая игра B",Path.Combine(dir,"SyntheticB.exe")),new("Тестовая игра C",Path.Combine(dir,"SyntheticC.exe"))],[]);
            GamingNav.IsChecked=true;await Idle();
            Test(GameCardList.Items.Count==3&&!GameCardsAdd.IsEnabled&&!gaming&&!gameProbeTimer.IsEnabled,"025 three explicitly synthetic manual profiles; no discovery, process start or auto mode");
            Test(!GameProfilePane.IsVisible&&!GameGlobalRestore.IsVisible,"025 library excludes unused profile panels and cannot stop a nonexistent session");await Shot("025_gaming");
            GameCardSearch.Text="игра B";await Idle();
            Test(GameCardList.Items.Count==1&&!GameCardsEmpty.IsVisible,"025 real title filter");
            static Button? CardButton(DependencyObject node)
            {
                if(node is Button b)return b;
                for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)if(CardButton(VisualTreeHelper.GetChild(node,i)) is{} found)return found;
                return null;
            }
            var button=CardButton(GameCardList.ItemContainerGenerator.ContainerFromIndex(0));
            Test(button is {IsVisible:true,IsEnabled:true},"025 realized profile configuration action");
            Click(button!);Test(SelectedGame==gameLibrary.Games[1]&&!gaming&&!gameProbeTimer.IsEnabled,"025 selects that same saved profile without activating it");
            await Idle();Test(GameProfilePane.IsVisible&&!GameCollectionPane.IsVisible&&!GameAdditionalOptions.IsExpanded&&GameRuleProfileName.Text==gameLibrary.Games[1].Name&&!pauseProfileSampler.IsEnabled&&new[]{pauseProfileSampler,ownOnlyProfile,foregroundOnlyProfile,cpuRamProfile}.All(x=>x.Style==FindResource("StudioSettingSwitchRow")),"026 saved identity and real rule controls, no arm in isolated preview");await Shot("026_game-profile");
            Click(GameShowSettings);await Idle();Test(GameAdditionalOptions.IsExpanded&&GamePicker.IsVisible&&GameAuto.IsChecked!=true&&!gaming,"026 real profile editor opens without running the saved game");
            Click(GameTab25);await Idle();Test(!GameAdditionalOptions.IsExpanded&&GameCardSearch.Text=="игра B","025 return preserves filter and closes details");
            GameCardSearch.Text="no-match";Test(GameCardList.Items.Count==0&&GameCardsEmpty.IsVisible,"025 truthful no-matches state");
        }
        finally{gameLibrary=originalGames;GameCardSearch.Clear();SyncGameBoost();}
        SystemCareNav.IsChecked=true;await Idle();
        Test(CareLatestResult.Text.Length>0&&CareCapacityPercent.Text.Length>0&&(CareVolumeBar.IsVisible==(CareCapacityPercent.Text!="—"))&&PermitCache.IsChecked!=true,"029 real aggregate history, volume value or unavailable; no permission");
        await Shot("029_cleanup");Click(CareHistoryLink);await Idle();
        Test(CareHistoryDetails.IsExpanded&&cacheCareOperation==null&&diskScan==null&&PermitCache.IsChecked!=true,"029 history does not start a scan or authorize deletion");await Shot("032_cleanup-result");
        Test(CareHistoryPane.IsVisible && !QuickClean.IsVisible && !PermitCache.IsEnabled && CareHistoryBytes.Text=="—" && CareHistoryRemoved.Text=="—","032 empty aggregate history has no invented reclaimed bytes");
        Click(CareTab30);await Idle();Test(CareAnalysisPane.IsVisible && CacheAnalysis.IsVisible && careOptions.IsVisible && !QuickClean.IsVisible && cachePlan==null && cacheCareOperation==null,"030 navigation does not scan or grant deletion");await Shot("030_cleanup-not-run");
        Click(CareInspectFiles);await Idle();Test(CareFilesPane.IsVisible && CachePlanItems.Items.Count==0 && CareFilesEmpty.IsVisible && !PermitCache.IsEnabled && !QuickClean.IsEnabled,"031 empty review never grants deletion");
        Click(QuickClean);Test(cacheCareOperation==null && cachePlan==null,"031 disabled cleanup refuses an empty plan");
        // Exercise the product's owned-cache-only planner in the isolated hosted profile, not real folders.
        var cacheRoot=Path.Combine(store.DirectoryPath,"mp4-preview-cache");
        if(!owned() || !string.Equals(Path.GetFullPath(dir),Path.GetFullPath(store.DirectoryPath),StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Unexpected cache fixture");
        Directory.CreateDirectory(cacheRoot);WallpaperLibrary.RequireLocal(cacheRoot);
        byte[] fixtureMedia=Convert.FromBase64String(PlaylistQaMp4);
        var fixtureHash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(fixtureMedia));
        var fixtureLeaves=Enumerable.Range(0,2).Select(_=>Path.Combine(cacheRoot,"preview-"+Guid.NewGuid().ToString("N")+"-"+fixtureHash+".mp4")).ToArray();
        foreach(var path in fixtureLeaves){using(var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){f.Write(fixtureMedia);}File.SetLastWriteTimeUtc(path,DateTime.UtcNow.AddDays(-12));}
        Click(CareTab30);Test(careOptions.Children.OfType<Border>().Select(x=>x.Child).OfType<CheckBox>().Where(x=>x.IsChecked==true).All(x=>Equals(x.Tag,0))&&!careAdvanced.Children.OfType<Border>().Select(x=>x.Child).OfType<CheckBox>().Any(x=>x.IsChecked==true),"030 planner limited to fixture category");
        Click(CacheAnalysis);
        for(int i=0;i<100 && cacheCareBusy;i++)await Task.Delay(50);
        Test(!cacheCareBusy&&cachePlan?.Count==2&&fixtureLeaves.All(File.Exists)&&PermitCache.IsChecked!=true,"030 actual read-only plan for two owned fixture files");Test(CareCategoryBreakdown.IsVisible&&CareCategoryBreakdown.Items.Count==1&&cachePlan!.LogicalBytes==fixtureMedia.LongLength*2,"030 category summary matches measured logical bytes, not reclaimed space");await Shot("030_cleanup-scan");Click(CareInspectFiles);await Idle();
        Test(CareFilesPane.IsVisible&&CachePlanItems.Items.Count==2&&CachePlanItems.Items.Cast<PlanRow>().All(row=>row.Category!="—"&&row.DisplayName!=row.Name&&row.Bytes==fixtureMedia.LongLength)&&PermitCache.IsEnabled,"031 actual review binds two candidates");await Shot("031_cleanup-files");
        PermitCache.ApplyTemplate();
        var glyph=PermitCache.Template.FindName("SquareMark",PermitCache) as Border;
        Test(PermitCache.IsChecked==false&&glyph is {ActualWidth:>=18}&&new System.Windows.Automation.Peers.CheckBoxAutomationPeer(PermitCache).GetPattern(System.Windows.Automation.Peers.PatternInterface.Toggle)!=null,
            "W23 real square native consent remains unchecked and UIA toggle");
        var consentToggle=(System.Windows.Automation.Provider.IToggleProvider)new System.Windows.Automation.Peers.CheckBoxAutomationPeer(PermitCache).GetPattern(System.Windows.Automation.Peers.PatternInterface.Toggle)!;
        consentToggle.Toggle();await Idle();Test(PermitCache.IsChecked==true&&PermitCache.Template.FindName("SquareTick",PermitCache) is System.Windows.Shapes.Path {Visibility:Visibility.Visible},"W23 visible checked mark without deleting");
        CachePlanItems.SelectedIndex=0;
        Test(CareFileDetails.Template.FindName("DisclosureHeader",CareFileDetails) is System.Windows.Controls.Primitives.ToggleButton&&
            new System.Windows.Automation.Peers.ExpanderAutomationPeer(CareFileDetails).GetPattern(System.Windows.Automation.Peers.PatternInterface.ExpandCollapse)!=null,
            "W23 genuine expandable details retain UIA expand collapse");

        Test(PermitCache.IsChecked!=true&&!QuickClean.IsEnabled&&fixtureLeaves.All(File.Exists),"031 changing exclusions invalidates prior consent");
        CareFileDetails.IsExpanded=true;Test(CareFileDetailValue.Text==((PlanRow)CachePlanItems.SelectedItem).Name&&!QuickClean.IsEnabled,"031 local explicit detail retains opaque exclusion key, grants nothing");CareFileDetails.IsExpanded=false;Test(CareFileDetailValue.Text=="","031 detail collapse erases full name");
        PermitCache.IsChecked=true;Click(CareTab32);Test(PermitCache.IsChecked!=true&&!QuickClean.IsEnabled,"032 history revokes file consent");
        Click(CareTab31);PermitCache.IsChecked=true;SetWallpaperSessionLocked(true);SetWallpaperSessionLocked(false);
        Test(cachePlan==null&&!QuickClean.IsEnabled&&CachePlanItems.Items.Count==0&&fixtureLeaves.All(File.Exists),"031 lock discards real plan and preserves fixture files");
        Click(CareTab30);Click(CareTab29);Test(!CareFilesPane.IsVisible && PermitCache.IsChecked!=true,"029 leaving review clears any permission");
        ModesNav.IsChecked=true;await Idle();var originalPrefs=prefs;int beforeMode=StudioModeCards.SelectedIndex;
        var presetKeys=new[]{"games","work","stream","night","music"};
        var builtIns=StudioModeCards.Items.OfType<ListBoxItem>().Where(x=>x.IsVisible&&x!=ProfileCreateItem&&x!=ProfileImportedItem).ToArray();
        Test(builtIns.Select(ProfileSelectorKey).SequenceEqual(presetKeys)&&builtIns.Select(c=>ProfileChoiceForKey(ProfileSelectorKey(c))?.Tag as string).SequenceEqual(presetKeys),
            "043 five exact built-in visible and selectable preset keys");
        Test(importedMode==exchange&&ModeImportedOption.Visibility==Visibility.Visible&&ProfileImportedItem.IsVisible&&
            StudioModeCards.Items.IndexOf(ProfileImportedItem)==6&&ProfileChoiceForKey(ProfileSelectorKey(ProfileImportedItem))==ModeImportedOption,
            "W24.1 real screen017 imported profile adds a distinct seventh card, after the new action");
        Test(StudioModeCards.Items.IndexOf(ProfileCreateItem)==5&&ProfileCreateDraft.IsVisible&&ProfileCreateDraft.IsEnabled,
            $"W24.1 new action is the sixth visible card, enabled={ProfileCreateDraft.IsEnabled} route={profileReferenceRoute}");
        StudioModeCards.SelectedItem=ProfileImportedItem;await Idle();
        Test(ModePresetSelect.SelectedItem==ModeImportedOption&&SelectedMode()==exchange&&prefs==originalPrefs,
            "W24.1 imported card maps by actual key, not action-shifted index");
        StudioModeCards.SelectedIndex=0;await Idle();
        Test(ModePresetSelect.SelectedIndex==0&&ProfileSelectorKey(StudioModeCards.SelectedItem)=="games"&&SelectedMode()==ModePresetCatalog.Find("games"),
            $"W24.1 selecting builtin remains exact: selector={ModePresetSelect.SelectedIndex} card={StudioModeCards.SelectedIndex}");
        await Shot("043_profiles");
        int actualPreset=ModePresetSelect.SelectedIndex;
        StudioModeCards.SelectedItem=ProfileCreateItem;await Idle();
        Test(ProfileSelectorKey(StudioModeCards.SelectedItem)==ProfileSelectorKey(ModePresetSelect.SelectedItem)&&ModePresetSelect.SelectedIndex==actualPreset&&profileReferenceRoute==43&&prefs==originalPrefs,
            "W24 create tile cannot replace actual preset selection");
        Test(ProfileCreateDraft.Focusable&&ProfileCreateDraft.IsTabStop&&new System.Windows.Automation.Peers.ButtonAutomationPeer(ProfileCreateDraft).GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)!=null,
            "W24 actual keyboard-visible create action supports UIA Invoke");
        Click(ProfileCreateDraft);await Idle();
        Test(ProfileEditorRef.IsVisible&&ProfileDraftName.Text==TranslateStudio("Новый профиль")&&draftOrigin==SelectedMode()&&ProfileSaveDraft.IsEnabled&&prefs==originalPrefs&&ModePresetSelect.SelectedIndex==actualPreset,
            "W24 creates new typed file draft without applying or changing selected preset");
        Click(ProfileTab43);await Idle();SetWallpaperSessionLocked(true);
        Test(!ProfileCreateDraft.IsEnabled&&profileReferenceRoute==43,"W24 creation action disabled while session locked");
        Click(ProfileCreateDraft);Test(profileReferenceRoute==43&&draftOrigin==null&&prefs==originalPrefs,"W24 direct disabled action cannot create draft");
        SetWallpaperSessionLocked(false);await Idle();
        var actionTile=(ListBoxItem)StudioModeCards.Items[0];
        var previewAction=VisualDescendants<Button>(actionTile).Last();Click(previewAction);await Idle();
        Test(profileReferenceRoute==43&&prefs==originalPrefs&&ModePresetSelect.SelectedIndex==0,"W22 real card preview is selection only");
        var editAction=VisualDescendants<Button>(actionTile).First();Click(editAction);await Idle();
        Test(ProfileEditorRef.IsVisible&&draftOrigin==SelectedMode()&&prefs==originalPrefs,"W22 real card open routes to typed draft without applying");
        Click(ProfileTab43);await Idle();StudioModeCards.SelectedIndex=3;await Idle();
        Test(ModePresetSelect.SelectedIndex==3&&prefs==originalPrefs&&!gaming,"043 choosing a preset does not apply or launch");StudioModeCards.SelectedIndex=beforeMode;
        var beforeProfileEdit=File.ReadAllBytes(store.FilePath);
        Click(ProfileTab44);await Idle();
        Test(ProfileEditorRef.IsVisible&&draftOrigin==SelectedMode()&&ProfileSaveDraft.IsEnabled&&!StudioModeCards.IsVisible,"044 dedicated typed draft starts from saved selection");
        ProfileDraftName.Text="Образец";ProfileDraftAccent.Text="#865CCD";ProfileDraftTheme.SelectedIndex=1;ProfileDraftMotion.IsChecked=true;await Idle();
        Test(ReadProfileDraft() is {Name:"Образец",Accent:"#865CCD",Theme:"Dark",ReduceMotion:true}&&ProfileSampleName.Text=="Образец"&&prefs==originalPrefs,"044 live draft does not change installed preferences");
        await Shot("044_profile-edit");
        var saveScope=profilePickerScope;var edited=ReadProfileDraft()!;var editedFile=Path.Combine(dir,"edited-profile-qa.json");
        ProfileDraftAccent.Text="broken";Test(!ProfileSaveDraft.IsEnabled&&ReadProfileDraft()==null,"044 invalid HEX rejects file");
        FinishDraftFile(saveScope,edited,editedFile);Test(!File.Exists(editedFile),"044 old picker invalid after editing");
        ProfileDraftAccent.Text="#865CCD";FinishDraftFile(profilePickerScope,edited,editedFile);Test(ModeProfileFiles.Import(editedFile)==edited,"044 creates bounded typed JSON");
        var firstDraftBytes=File.ReadAllBytes(editedFile);ProfileDraftName.Text="Второй пример";
        FinishDraftFile(profilePickerScope,ReadProfileDraft()!,editedFile);Test(File.ReadAllBytes(editedFile).SequenceEqual(firstDraftBytes),"044 new file only never overwrites existing profile");
        Click(ProfileResetDraft);Test(ReadProfileDraft()==SelectedMode(),"044 reset restores original draft");
        Click(ProfileTab45);await Idle();Test(SequenceCard.IsVisible&&!ProfileEditorRef.IsVisible&&!WorkflowCard.IsVisible&&sequenceOffer==null,"045 original sequence editor with no pending authorization");
        Click(SequenceNew);SequenceName.Text="Вечернее оформление";
        SequenceKind.SelectedIndex=1;SequenceValue.SelectedIndex=0;Click(SequenceAdd);
        SequenceKind.SelectedIndex=2;SequenceAccent.Text="#9D87FF";Click(SequenceAdd);
        SequenceKind.SelectedIndex=3;SequenceValue.SelectedIndex=0;Click(SequenceAdd);await Idle();
        Test(sequenceDraft.Count==3&&SequenceSteps.Items.Count==3&&sequenceOffer==null&&!SequenceApply.IsEnabled&&prefs==originalPrefs,
            "W23 three genuine synthetic typed steps staged, not applied");
        await Shot("045_profile-sequences");Click(SequenceNew);

        Click(ProfileTab46);await Idle();Test(ProfileFileRef.IsVisible&&ProfileExportSource.Items.Count>=5&&!SequenceCard.IsVisible,"046 typed exchange separate from application");await Shot("046_profile-import");
        var exchangeScope=profilePickerScope;var oldExport=(ModeProfile)ProfileExportSource.SelectedItem;var noExport=Path.Combine(dir,"stale-profile-export.json");
        Click(ProfileTab43);Click(ProfileTab46);FinishProfileExchangeExport(exchangeScope,oldExport,noExport);Test(!File.Exists(noExport),"046 tab re-entry cannot resurrect an open picker");FinishProfileExchangeImport(profilePickerScope,editedFile);
        Test(SelectedMode()==edited&&StudioModeCards.SelectedItem==ProfileImportedItem&&ModePresetSelect.SelectedItem==ModeImportedOption&&ProfileFileRef.IsVisible&&prefs==originalPrefs&&File.ReadAllBytes(store.FilePath).SequenceEqual(beforeProfileEdit),"046 import only stages exact profile card preview; no preference writes");
        Click(ProfileTab44);await Idle();var lockScope=profilePickerScope;var deniedPath=Path.Combine(dir,"locked-profile-draft.json");SetWallpaperSessionLocked(true);
        Test(ProfileDraftName.Text==""&&!ProfileSaveDraft.IsEnabled,"044 lock clears private draft and disables export");SetWallpaperSessionLocked(false);
        FinishDraftFile(lockScope,edited,deniedPath);Test(!File.Exists(deniedPath),"044 unlock cannot revive stale export");
        Click(ProfileTab43);await Idle();Test(StudioModeCards.IsVisible&&!ProfileEditorRef.IsVisible&&prefs==originalPrefs,"043 original selection and apply/undo surfaces restored");
        WorkshopNav.IsChecked=true;await Idle();
        Test(WorkshopShortcuts.Children.OfType<Button>().Count(x=>x.Content is StackPanel sp && sp.Children.OfType<System.Windows.Shapes.Path>().Any(g=>g.Data!=null))==4,"051 four actual local destinations");await Shot("051_workshop");
        Test(!WorkshopExamplesExpand.IsExpanded&&!WorkshopQuery.IsVisible,"051 local samples optional");WorkshopExamplesExpand.IsExpanded=true;await Idle();
        Test(WorkshopQuery.IsVisible&&WorkshopItems.Items.Count>0,"051 real offline catalogue remains reachable");WorkshopExamplesExpand.IsExpanded=false;
        foreach(var link in WorkshopShortcuts.Children.OfType<Button>())
        {
            Click(link);await Idle();
            Test((link.Tag switch{"media"=>WallpaperPage.IsVisible,"widgets"=>WidgetsPage.IsVisible,"themes"=>LooksPage.IsVisible,"effects"=>EffectsPage.IsVisible,_=>false})&&!EffectRunning&&wallpaperSessions.Snapshot().Length==0,"051 local navigation only: "+link.Tag);
            WorkshopNav.IsChecked=true;await Idle();
        }
        Button HubTab(int id)=>HubTabs.Children.OfType<Button>().Single(b=>Equals(b.Tag,id));
        Button AutomationTab(int id)=>AutomationHubTabs.Children.OfType<Button>().Single(b=>Equals(b.Tag,id));
        static bool OwnerBeacon(RadioButton b){b.ApplyTemplate();return b.Template.FindName("ShellNavChrome",b) is Border chrome&&chrome.Background!=System.Windows.Media.Brushes.Transparent;}
        var ecoPrefs=prefs;
        Click(DeviceLink);await Idle();Test(SettingsPage.IsVisible&&SettingsNav.IsChecked==true&&!OwnerBeacon(SettingsNav)&&hubRoute==38&&ConnectPanel.IsExpanded&&ConnectPanel.IsVisible&&connectWindow==null&&!connectOpening&&HubFormSlot.Content==ConnectSettingsCard&&!SettingsColumnsLeft.Children.Contains(ConnectSettingsCard),"038 original Connect controls mounted; no paired phone asserted");await Shot("038_connect");
        Click(HubTab(39));await Idle();Test(ConnectPanel.IsVisible&&!ConnectStart.IsEnabled&&connectWindow==null&&!connectOpening,"039 isolated source cannot start Connect or generate pairing");await Shot("039_connect-pair");
        Click(HubTab(42));await Idle();Test(!ConnectPanel.IsVisible&&!ConnectPanel.IsExpanded&&connectWindow==null&&HubDescription.Text.Contains("недоступно",StringComparison.Ordinal)&&HubFormSlot.Content==null&&SettingsColumnsLeft.Children.Contains(ConnectSettingsCard),"042 unknown pending count, original Connect restored, no auto approval");await Shot("042_connect-requests");
        Click(AuroraLink);await Idle();Test(hubRoute==33&&SettingsNav.IsChecked==true&&!OwnerBeacon(SettingsNav)&&AuroraSettingsHeading.IsVisible&&!AuroraProposalPanel.IsExpanded&&auroraProposalActive==null&&HubFormSlot.Content==AuroraSettingsCard&&!SettingsColumnsRight.Children.Contains(AuroraSettingsCard),"033 actual guarded proposal mounted in reference surface, no automatic transfer");await Shot("033_aurora");
        Click(HubTab(36));await Idle();Test(HubPhrase.IsVisible&&!AuroraProposalPanel.IsVisible&&auroraProposalActive==null&&SettingsColumnsRight.Children.Contains(AuroraSettingsCard)&&HubLocalNameRows.Items.Count==0&&!HubRevealedCommands.IsVisible,"036 exact local comparison only, original form restored and names hidden");await Shot("036_aurora-commands");
        HubPhrase.Text="Нет такого тестового сценария";Click(HubMatch);Test(HubMatchText.Text.Length>0&&workflowTicket==null,"036 no-match did not create an execution ticket");
        SetWallpaperSessionLocked(true);SetWallpaperSessionLocked(false);Test(HubPhrase.Text==""&&HubMatchText.Text=="","036 lock discards phrase and result before unlock");
        int hubPreviousWidth=requestedWidth,hubPreviousHeight=requestedHeight;
        try{
            await Viewport(440,300);HubPhrase.BringIntoView();await Idle();
            var phraseBounds=HubPhrase.TransformToAncestor(StudioRoot).TransformBounds(new Rect(new Point(),HubPhrase.RenderSize));
            Test(HubPhrase.ActualWidth>=160&&phraseBounds.Left>=0&&phraseBounds.Right<=StudioRoot.ActualWidth+1&&Grid.GetRow(HubMatch)==1,
                "W24 extreme owned command viewport stacks actual input and action");
            HubMatch.BringIntoView();await Idle();Reach(HubMatch,"exact local command at 440×300");
        }finally{
            // The owned HWND can be monitor-limited, but the original requested
            // reference size must survive an isolated min-size scenario.
            await Viewport(hubPreviousWidth,hubPreviousHeight);
        }
        Test(requestedWidth==hubPreviousWidth&&requestedHeight==hubPreviousHeight,
            "W24.2 extreme check restores exact prior reference request");
        Click(HubTab(37));await Idle();Test(!HubSearchPanel.IsVisible&&!AuroraProposalPanel.IsExpanded&&HubRows.Items.Count==3,"037 real scope, no invented permission toggles");await Shot("037_aurora-permissions");
        Click(HubAction);await Idle();Test(hubRoute==33&&SettingsNav.IsChecked==true&&!OwnerBeacon(SettingsNav)&&AuroraSettingsHeading.IsVisible&&!AuroraProposalPanel.IsExpanded,"037 return cannot send or open private entry");
        Click(HubAction);await Idle();Test(AuroraProposalPanel.IsExpanded,"033 explicit private editor opens");
        AuroraProposalPort.Text="1";AuroraProposalInput.Text="same-route-fixture";Click(HubTab(33));await Idle();
        Test(HubFormSlot.Content==AuroraSettingsCard&&!AuroraProposalPanel.IsExpanded&&AuroraProposalPort.Text==""&&AuroraProposalInput.Text==""&&auroraPreview==null,
            "W24 same-route reselection revokes staged proposal and mounts same original control");
        Click(HubAction);await Idle();AuroraProposalPort.Text="1";AuroraProposalInput.Text="island-fixture";await Idle();
        Test(AuroraProposalPreviewButton.IsEnabled,"085 synthetic proposal can be previewed only after explicit entry");Click(AuroraProposalPreviewButton);await Idle();
        Test(auroraPreview!=null&&AuroraProposalPreviewPanel.IsVisible&&auroraProposalActive==null&&!AuroraProposalSend.IsEnabled,"085 staged real preview is not permission to transmit");
        Click(IslandLink);await Idle();
        Test(islandReferenceOpen&&!OwnerBeacon(SettingsNav)&&hubRoute==0&&auroraPreview==null&&!AuroraProposalPanel.IsExpanded&&!AuroraProposalPreviewPanel.IsVisible&&AuroraProposalInput.Text==""&&AuroraProposalPort.Text==""&&AuroraProposalPreviewText.Text==""&&!AuroraProposalSend.IsEnabled&&auroraProposalActive==null&&connectWindow==null&&!connectOpening,"085 crossing to Island clears staged proposal and stops hidden submission");
        Click(AuroraLink);await Idle();Test(!islandReferenceOpen&&hubRoute==33&&!AuroraProposalPanel.IsExpanded&&auroraPreview==null&&AuroraProposalInput.Text==""&&auroraProposalActive==null,"085 returning to Aurora cannot revive the private entry");
        Click(HubAction);await Idle();
        AuroraProposalPort.Text="1";AuroraProposalInput.Text="fixture";Click(HeaderSettings);await Idle();
        Test(hubRoute==0&&SettingsPage.IsVisible&&!ReferenceHub.IsVisible&&!AuroraProposalPanel.IsExpanded&&AuroraProposalInput.Text==""&&AuroraProposalPort.Text==""&&auroraProposalActive==null,"033 ordinary Settings link revokes private entry without transport");
        Click(CategoryBackStudio);await Idle();Click(AuroraLink);Click(HubTab(36));HubPhrase.Text="fixture";WindowState=WindowState.Minimized;await Idle();WindowState=WindowState.Normal;await Idle();
        Test(HubPhrase.Text==""&&HubMatchText.Text==""&&auroraProposalActive==null,"036 minimize clears phrase and never resumes private transfer");
        Test(new[]{"КАТАЛОГ","СЦЕНАРИИ","СОСТОЯНИЕ","НАЗВАНИЕ","ШАГИ","Открытые локальные каталоги","Явно показанные имена сценариев",
            "В открытых каталогах нет имён.","По умолчанию имена скрыты. Сведения только из открытых каталогов.",
            "Каталог открыт","Не загружен или недоступен","Имена показаны до скрытия, выхода или блокировки. До 8 на каталог.",
            "События отображаются только после реального действия.","Перейти к сценариям","ДЕЙСТВИЕ","Проверка"}.All(k=>
            EnglishStudio.Value.TryGetValue(k,out string? en)&&en.Length>0&&en!=k),"W27 all new static automation labels have English resource entries");
        Click(WorkflowLink);await Idle();
        Test(automationRoute==47&&ModesNav.IsChecked==true&&!OwnerBeacon(ModesNav)&&AutomationSummaryRows.Items.Count==2&&!workflowExecuting&&!WorkflowPanel.IsVisible&&
            !AutomationNamesTable.IsVisible&&AutomationLocalNameRows.Items.Count==0,"047 separated local catalogs, names hidden");
        await Shot("047_automation");
        Click(AutomationRevealNames);await Idle();
        Test(automationNamesRevealed&&AutomationNamesTable.IsVisible&&AutomationNamesEmpty.IsVisible&&AutomationLocalNameRows.Items.Count==0,
            "W27 empty opened catalogs shown only on explicit reveal");
        Click(AutomationTab(47));await Idle();
        Test(!automationNamesRevealed&&!AutomationNamesTable.IsVisible&&AutomationLocalNameRows.Items.Count==0,"W27 same-route selection revokes explicit reveal");
        int catalogWidth=requestedWidth,catalogHeight=requestedHeight;
        try{
            await Viewport(440,300);AutomationRevealNames.BringIntoView();await Idle();
            Test(!AutomationCatalogHeader.IsVisible&&AutomationSummaryRows.Tag is true&&AutomationLocalNameRows.Items.Count==0,
                "W27 extreme catalog rows stack without automatic name disclosure");
            Reach(AutomationRevealNames,"W27 real name consent at 440×300");
            AutomationAction.BringIntoView();await Idle();Reach(AutomationAction,"W27 actual editor navigation at 440×300");
        }finally{await Viewport(catalogWidth,catalogHeight);}
        Click(AutomationAction);await Idle();
        Test(automationRoute==48&&ModesPage.IsVisible&&WorkflowPanel.IsExpanded&&WorkflowPanel.IsVisible&&!workflowExecuting&&
            workflowDraft.Count==0&&WorkflowPhrase.Text.Length==0,"048 original editor with explicit review and execution, empty owned draft");
        string workflowFixtureFile=Path.Combine(dir,WorkflowCatalog.FileName);
        Test(!File.Exists(workflowFixtureFile),"W27 isolated catalog absent before visual draft");
        WorkflowPhrase.Text="Синтетический сценарий";
        foreach(var step in new[]{WorkflowStep.Wait3,WorkflowStep.Overview,WorkflowStep.PreviewNight}){
            WorkflowStepChoice.SelectedItem=WorkflowStepChoice.Items.OfType<ComboBoxItem>().Single(x=>Equals(x.Tag,step.ToString()));Click(WorkflowAdd);
        }
        WorkflowDraftSteps.SelectedIndex=1;Click(WorkflowUp);await Idle();
        Test(workflowDraft.SequenceEqual([WorkflowStep.Overview,WorkflowStep.Wait3,WorkflowStep.PreviewNight])&&WorkflowSave.IsEnabled&&
            WorkflowDraftSteps.Items.OfType<WorkflowStepPresentation>().Select(r=>r.Index).SequenceEqual([1,2,3])&&
            !File.Exists(workflowFixtureFile)&&prefs==ecoPrefs&&workflowTicket==null,"W27 actual edit and reorder without save or run");
        await Shot("048_automation-editor");
        var cataloguePeer=new System.Windows.Automation.Peers.ExpanderAutomationPeer(WorkflowCatalogDisclosure);
        var disclosureProvider=cataloguePeer.GetPattern(System.Windows.Automation.Peers.PatternInterface.ExpandCollapse) as System.Windows.Automation.Provider.IExpandCollapseProvider;
        Test(disclosureProvider!=null,"W29 actual catalogue disclosure supports UIA ExpandCollapse");
        disclosureProvider!.Expand();await Idle();
        Test(WorkflowSaved.IsVisible&&WorkflowReload.IsVisible&&WorkflowOpen.IsVisible&&WorkflowNew.IsVisible&&WorkflowDelete.IsVisible&&
            WorkflowDraftSteps.Items.Count==3&&!File.Exists(workflowFixtureFile),"W29 explicit disclosure restores all real catalogue actions without changing draft or disk");
        disclosureProvider.Collapse();await Idle();
        Test(!WorkflowSaved.IsVisible&&WorkflowDraftSteps.Items.Count==3&&WorkflowSave.IsEnabled&&workflowTicket==null,"W29 catalogue collapse preserves actual chain");
        int automationWidth=requestedWidth,automationHeight=requestedHeight;
        try{
            await Viewport(440,300);WorkflowSave.BringIntoView();await Idle();
            Test(Grid.GetRow(WorkflowCheckCard)==1&&Grid.GetColumn(WorkflowCheckCard)==0&&WorkflowDraftSteps.Items.Count==3&&WorkflowSave.IsEnabled,
                "W27 extreme owned verification stacks and preserves same typed draft");
            Reach(WorkflowSave,"W27 real save control at 440×300 (not invoked)");
            Test(Grid.GetRow(WorkflowPowerField)==1&&Grid.GetColumn(WorkflowPowerField)==0,"W29 extreme phrase/power controls stack");
            disclosureProvider.Expand();WorkflowReload.BringIntoView();await Idle();Reach(WorkflowReload,"W29 disclosed catalogue reload at 440×300 (not invoked)");
            disclosureProvider.Collapse();await Idle();
        }finally{await Viewport(automationWidth,automationHeight);}
        for(int i=0;i<LocalWorkflow.MaximumSteps&&workflowDraft.Count>0;i++){WorkflowDraftSteps.SelectedIndex=workflowDraft.Count-1;Click(WorkflowRemove);}
        WorkflowPhrase.Clear();await Idle();
        Test(workflowDraft.Count==0&&!WorkflowSave.IsEnabled&&!File.Exists(workflowFixtureFile)&&workflowTicket==null&&!workflowExecuting,
            "W27 real draft removal restores empty editor with no writes");
        Click(AutomationTab(49));await Idle();Test(SequenceCatalogPanel.IsExpanded&&SequenceReminderDate.IsVisible&&SequenceDailyTime.IsVisible&&SequenceApply.IsVisible&&SequenceUndo.IsVisible&&!WorkflowPanel.IsVisible,"049 real scheduling controls with accessible review/apply/undo");await Shot("049_automation-reminder");
        Click(AutomationTab(50));await Idle();Test(AutomationHistoryContents.IsVisible&&AutomationNoHistory.IsVisible&&!workflowExecuting&&!WorkflowPanel.IsExpanded&&prefs==ecoPrefs,"050 reading empty current-session history cannot apply or execute");await Shot("050_automation-log");
        Click(AutomationHistoryBack);await Idle();
        Test(automationRoute==47&&!AutomationNamesTable.IsVisible&&!WorkflowPanel.IsExpanded&&!workflowExecuting&&workflowTicket==null&&prefs==ecoPrefs,
            "W27 actual centered journal action reaches catalog list only");
        Click(AutomationTab(48));await Idle();
        ModesNav.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));await Idle();
        Test(automationRoute==0&&OwnerBeacon(ModesNav)&&!AutomationHub.IsVisible&&ModesPage.IsVisible&&!WorkflowPanel.IsExpanded&&workflowTicket==null,"048 ordinary Profiles navigation clears review");
        RgbNav.IsChecked=true;await Idle();Test(RgbPage.IsVisible&&RgbReferenceSwatches.Children.Count==5&&RgbDevices.Items.Count==0&&rgbRequest==null,"052 unqueried RGB inventory and five real palettes");
        if(RgbReferenceSwatches.Children[2] is not Button rgbSunset)throw new InvalidOperationException("052 palette not reachable");
        Click(rgbSunset);await Idle();Test(RgbPreviewPreset.SelectedIndex==2&&RgbKeyboardText.Text==RgbPalettePreview.Get(RgbPreviewProfile.Sunset,RgbPreviewGroup.All,RgbPreviewZone.Keyboard,(int)Math.Round(RgbPreviewBrightness.Value)).Color.Hex&&rgbRequest==null,"052 selects actual offline swatch without opening OpenRGB");await Viewport(1600,1000);await Shot("052_rgb");
        SetWallpaperSessionLocked(true);Test(!RgbRefresh.IsEnabled&&RgbDevices.Items.Count==0&&rgbRequest==null,"052 lock prevents RGB reading");SetWallpaperSessionLocked(false);Test(RgbRefresh.IsEnabled&&rgbRequest==null,"052 unlock does not open a probe");
        Click(IslandLink);await Idle();Test(SettingsPage.IsVisible&&islandReferenceOpen&&IslandReferenceGrid.Children.Count==4&&!SettingsColumnsGrid.IsVisible&&connectWindow==null&&auroraProposalActive==null,"085 WPF guides only, no Host launch or connection");await Viewport(1600,1000);await Shot("085_island");
        Click(IslandGuideAccess);await Idle();Test(!islandReferenceOpen&&SettingsPage.IsVisible&&IslandGuide.IsExpanded&&IslandGuide.IsVisible,"sidebar Island reaches original tray instructions only");
        Click(MenuReferenceLink);await Idle();Test(referenceMenusOpen&&MenuReferencePage.IsVisible&&ReferenceMenuGrid.Children.Count==4&&!SettingsColumnsGrid.IsVisible&&connectWindow==null&&auroraProposalActive==null,"124 four real Studio information and navigation areas, no host/Connect start");
        MenuReferenceQuery.Text="обои";await Idle();Test(MenuReferenceRows.Items.Count is >0 and <=3,"124 searches actual enabled Studio routes");await Viewport(1600,1000);await Shot("124_component-menus");
        Click(MenuOpenFullSearch);await Idle();Test(StudioSearchPanel.IsVisible,"124 opens actual global command palette");CloseStudioSearch();Click(MenuActivity);await Idle();Test(ActivityPanel.IsVisible,"124 opens actual current-session activity panel");Click(CloseActivityButton);
        SetWallpaperSessionLocked(true);SetWallpaperSessionLocked(false);Test(MenuReferenceQuery.Text==""&&MenuReferenceQuery.IsEnabled&&MenuReferenceRows.Items.Count is >0 and <=3,"124 session lock clears search text");
        Click(MenuIslandDetails);await Idle();Test(!referenceMenusOpen&&SettingsColumnsGrid.IsVisible&&IslandGuide.IsExpanded&&connectWindow==null,"124 information link opens original Island settings only");
        Click(HeaderSettings);await Idle();Test(settingsCategory==65&&SettingsCategoryBody.IsVisible&&(!StudioNavScroll.IsVisible||SettingsCategoryCompact.IsVisible)&&!SettingsColumnsGrid.IsVisible&&connectWindow==null&&auroraProposalActive==null,"065 real settings rail, private legacy inputs closed");
        static IEnumerable<T> VisualDescendants<T>(DependencyObject root) where T:DependencyObject
        {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){var child=VisualTreeHelper.GetChild(root,i);if(child is T typed)yield return typed;foreach(var inner in VisualDescendants<T>(child))yield return inner;}
        }
        var originalIntro=StudioIntroCheck.IsChecked;
        var introSetting=VisualDescendants<CheckBox>(SettingsCategoryBody).Single(c=>System.Windows.Automation.AutomationProperties.GetName(c)==TranslateStudio("Логотип при запуске"));
        var toggler=(System.Windows.Automation.Provider.IToggleProvider)new System.Windows.Automation.Peers.ToggleButtonAutomationPeer(introSetting).GetPattern(System.Windows.Automation.Peers.PatternInterface.Toggle)!;
        Test(introSetting.IsEnabled&&introSetting.IsVisible,"065 original intro preference available");toggler.Toggle();await Idle();Test(StudioIntroCheck.IsChecked!=originalIntro&&studioOptions.SkipIntro==(StudioIntroCheck.IsChecked!=true),"065 actual accessible switch updates only existing Studio intro setting");toggler.Toggle();await Idle();Test(StudioIntroCheck.IsChecked==originalIntro,"065 restored fixture preference");
        Button Area(int id)=>CategoryRailList.Children.OfType<Button>().Single(b=>Equals(b.Tag,id));
        await Viewport(1600,1000);await Shot("065_settings-general");
        var settingsOriginal=prefs;var settingsScene=CurrentScene.Id;
        foreach(var (id,name,height) in new[]{(66,"066_settings-appearance",1000),(67,"067_settings-island",1196),(69,"069_settings-season",1000),(70,"070_settings-desktop",1386),(73,"073_settings-games",1000),(75,"075_settings-aurora",1000),(76,"076_settings-connect",1000),(77,"077_settings-automation",1000),(78,"078_settings-performance",1000),(79,"079_settings-privacy",1000),(80,"080_settings-hotkeys",1000),(81,"081_settings-data",1000),(82,"082_settings-diagnostics",1000),(83,"083_settings-about",1000)}){
            Click(Area(id));await Idle();Test(settingsCategory==id&&SettingsCategoryBody.IsVisible&&prefs==settingsOriginal&&CurrentScene.Id==settingsScene&&auroraProposalActive==null&&connectWindow==null&&!workflowExecuting&&!EffectRunning&&wallpaperSessions.Snapshot().Length==0,"Category navigation has no hidden actions "+id);
            if(id is 67 or 70){
                var schema=VisualDescendants<Border>(SettingsCategoryBody).Single(x=>Equals(x.Tag,id==67?"category-island-diagram":"category-desktop-diagram"));
                Test(schema.IsVisible&&schema.Child is Grid g&&g.Children.Count==(id==67?1:3)&&desktopWidgets==null,"Owned WPF schematic only "+id);
                if(id==70&&schema.ActualWidth>2)Test(schema.Child is Grid diagram&&Math.Abs(diagram.ActualHeight-Math.Clamp((schema.ActualWidth-2)*9d/16d,140,680))<2,"070 real-width uncropped 16:9 schematic within bounded maximum");
            }
            if(id==69){
                var tiles=VisualDescendants<Button>(SettingsCategoryBody).Where(b=>b.Tag is int).ToArray();
                Test(tiles.Length==6&&tiles.All(b=>VisualDescendants<Image>(b).Any(img=>img.Source is BitmapSource {PixelWidth:256,PixelHeight:112}))&&!EffectRunning,"069 six actual cached compositor stills, no scheduler");
            }
            if(id==82){
                var snapshot=VisualDescendants<Button>(SettingsCategoryBody).Single(b=>Equals(b.Tag,"local-studio-snapshot"));
                Test(VisualDescendants<TextBlock>(SettingsCategoryBody).Any(t=>Equals(t.Text,TranslateStudio("Нет измерения"))),"082 no auto sample");
                Click(snapshot);await Idle();Test(VisualDescendants<TextBlock>(SettingsCategoryBody).Any(t=>t.Text.EndsWith(studioOptions.English?" MiB":" МиБ",StringComparison.Ordinal)),"082 explicit one-shot current process resident memory only");
            }
            await Viewport(1600,height);await Shot(name);
        }
        var notice=VisualDescendants<Button>(SettingsCategoryBody).Single(b=>Equals(b.Content,TranslateStudio("Просмотреть")));Click(notice);await Idle();
        Test(VisualDescendants<TextBox>(SettingsCategoryBody).Any(t=>t.IsVisible&&t.IsReadOnly&&t.Text.Contains("Lucide",StringComparison.OrdinalIgnoreCase)),"083 actual bounded embedded notices, no file chooser or external URL");
        SetWallpaperSessionLocked(true);Test(!SettingsCategoryBody.IsEnabled&&connectWindow==null,"Settings lock prevents editing and external actions");SetWallpaperSessionLocked(false);
        Click(Area(69));await Idle();var staticWinter=VisualDescendants<Button>(SettingsCategoryBody).Single(b=>Equals(b.Tag,3));Click(staticWinter);await Idle();
        Test(EffectsPage.IsVisible&&EffectPreset.SelectedIndex==3&&!EffectRunning,"069 opens actual winter scene, never starts animation or desktop");
        Click(HeaderSettings);await Idle();Click(Area(73));await Idle();var rules=VisualDescendants<Button>(SettingsCategoryBody).Single(b=>Equals(b.Content,TranslateStudio("Открыть профиль")));Click(rules);await Idle();
        Test(GameProfilePane.IsVisible&&!gaming,"073 real selected profile and recovery UI without activation");
        Click(HeaderSettings);await Idle();Click(Area(78));await Idle();
        var quality=VisualDescendants<ComboBox>(SettingsCategoryBody).Single(b=>System.Windows.Automation.AutomationProperties.GetName(b)==TranslateStudio("Качество предпросмотра эффектов"));
        int qualityBefore=EffectQualitySelection.SelectedIndex;quality.SelectedIndex=(qualityBefore+1)%3;await Idle();Test(EffectQualitySelection.SelectedIndex==quality.SelectedIndex&&!EffectRunning,"078 explicit quality selection changes only existing preview budget");quality.SelectedIndex=qualityBefore;
        Click(Area(80));await Idle();var hotkey=VisualDescendants<Button>(SettingsCategoryBody).Single(b=>Equals(b.Content,"Ctrl+K"));Click(hotkey);Test(StudioSearchPanel.IsVisible,"080 actual command palette");CloseStudioSearch();
        Click(Area(66));var themePick=VisualDescendants<Button>(SettingsCategoryBody).Single(b=>System.Windows.Automation.AutomationProperties.GetName(b).EndsWith("Obsidian",StringComparison.Ordinal));Click(themePick);await Idle();
        Test(settingsCategory==0&&AppearanceThemesPane.IsVisible&&stagedTheme=="obsidian"&&CurrentScene.Id==settingsScene,"066 theme opens actual existing draft, no apply");
        Click(HeaderSettings);await Idle();await Viewport(720,720);await Idle();Test(SettingsCategoryCompact.IsVisible&&CategoryPicker.IsVisible&&StudioNavScroll.IsVisible,"065 narrow compact selector and real Studio shortcuts remain accessible");
        CategoryPicker.SelectedItem=CategoryPicker.Items.OfType<ComboBoxItem>().Single(x=>Equals(x.Tag,79));await Idle();Test(settingsCategory==79&&SettingsCategoryBody.IsVisible,"079 compact native category selector");
        var privacy=VisualDescendants<Button>(SettingsCategoryBody).Single(b=>Equals(b.Content,TranslateStudio("Разрешения")));Click(privacy);await Idle();
        Test(settingsCategory==0&&PrivacyContent.IsVisible&&DesktopNotePreview.Text==""&&DesktopPhotoPreview.Source==null,"079 real privacy page, no implicit publication");await Viewport(1600,1296);
        // A tools route is not permission to read the clipboard, start the native Island, publish
        // a note, or arm capture. Exercise only an empty disposable note and one synthetic edit.
        ToolsNav.IsChecked=true;await Idle();await Viewport(1600,1086);
        Button Tool(int id)=>VisualDescendants<Button>(ToolCatalogue).Single(b=>Equals(b.Tag,id));
        Test(toolRoute==53&&ToolsPage.IsVisible&&ToolCatalogue.Children.Count==4&&ToolNoteSlot.Content==null&&notePreview==null&&!widgetClockTimer.IsEnabled,"053 catalogue has four working local destinations, no implicit note read or timer sampling");await Shot("053_tools");
        Click(Tool(59));await Viewport(1600,1000);await Idle();Click(ToolTimerFive);
        Test(toolRoute==59&&TimerValue.Text=="05:00"&&!countdown.IsRunning&&ToolTimerToggle.IsEnabled&&widgetClockTimer.IsEnabled,"059 real shared five-minute silent countdown, not auto-started");await Shot("059_tool-timer");
        Click(ToolTimerToggle);await Task.Delay(1100);Click(ToolTimerToggle);
        Test(countdown.IsPaused&&!countdown.IsRunning&&countdown.SecondsRemaining(Environment.TickCount64) is >0 and <300,"059 original monotonic timer runs and pauses");
        var oldWindowState=WindowState;try{WindowState=WindowState.Minimized;await Idle();Test(!widgetClockTimer.IsEnabled&&countdown.IsPaused,"059 minimizing stops display sampling without resetting the paused clock");}
        finally{WindowState=oldWindowState;await Idle();}
        Click(ToolCatalogueBack);Test(!widgetClockTimer.IsEnabled,"053 leaving timer stops sampling");Click(Tool(59));Test(countdown.IsPaused,"059 returning preserves paused session");
        Click(ToolTimerReset);Click(ToolCatalogueBack);Click(Tool(61));await Idle();
        Test(toolRoute==61&&ToolNoteSlot.Content==null&&!WidgetNote.IsVisible&&DesktopNotePreview.Text==""&&notePreview==null,"061 note landing does not read into a new control or publish");
        Click(ToolNoteOpen);await Idle();Test(ToolNoteSlot.Content==PortableNoteEditor&&BoardNoteSlot.Content==null,"061 exact original note editor moved only by click");
        if(widgetNoteHidden)Click(WidgetNotePrivacy);
        const string fixtureNote="Синтетическая заметка Studio";WidgetNote.Text=fixtureNote;Click(WidgetSave);await Idle();
        Test(WidgetNote.IsVisible&&WidgetStore.Load().Tiles.Single(t=>t.Id==NoteTileId).Note==fixtureNote&&notePreview==null,"061 actual bounded save through original store, no desktop apply");await Shot("061_tool-notes");
        bool priorToolLock=desktopSessionLocked;try{SetWallpaperSessionLocked(true);Test(ToolNoteSlot.Content==null&&BoardNoteSlot.Content==PortableNoteEditor&&!WidgetNote.IsVisible,"061 lock removes live editor from this pane");}
        finally{SetWallpaperSessionLocked(priorToolLock);}
        Test(ToolNoteSlot.Content==null,"061 unlock does not reveal prior note");Click(ToolNoteToPreview);await Idle();
        Test(noteReferenceOpen&&ToolNoteSlot.Content==null&&notePreview==null&&DesktopNotePreview.Text.Length==0,"061 desktop link enters actual 129 without preparing private text or opening confirmation");
        ToolsNav.IsChecked=true;await Idle();Click(Tool(1));await Idle();Test(BoardContent.IsVisible&&CalendarCard.IsVisible,"053 calendar is a real board destination");
        ToolsNav.IsChecked=true;await Idle();Click(Tool(2));await Idle();Test(PrivacyContent.IsVisible&&!checklistRevealed,"053 checklist entry opens actual privacy controls without revealing text");
        var shellTheme=prefs.Theme;bool shellOled=studioOptions.Oled;
        LooksNav.IsChecked=true;LightTheme.IsChecked=true;HomeNav.IsChecked=true;await Viewport(1600,1296);await Idle();Test(prefs.Theme=="Light"&&!studioOptions.Oled&&OverviewPage.IsVisible,"125 actual light Studio theme");await Shot("125_shell-light");
        SystemCareNav.IsChecked=true;Click(CareTab31);await Viewport(1024,720);await Idle();
        Test(!PermitCache.IsEnabled&&PermitCache.IsChecked==false&&PermitCache.Template.FindName("SquareMark",PermitCache) is Border,
            "W23 light theme native disabled consent, no active plan");await Shot("031-consent-disabled-light");
        LooksNav.IsChecked=true;OledTheme.IsChecked=true;HomeNav.IsChecked=true;await Viewport(1600,1296);await Idle();Test(prefs.Theme=="Dark"&&studioOptions.Oled&&ResourceBrush("Ground") is SolidColorBrush {Color:{R:0,G:0,B:0}},"126 real OLED black surface");await Shot("126_shell-oled");
        SystemCareNav.IsChecked=true;Click(CareTab31);await Viewport(1024,720);await Idle();
        Test(!PermitCache.IsEnabled&&PermitCache.IsChecked==false&&PermitCache.Template.FindName("SquareMark",PermitCache) is Border,
            "W23 OLED theme native disabled consent, no active plan");await Shot("031-consent-disabled-oled");
        await Viewport(1600,1296);LooksNav.IsChecked=true;if(shellOled)OledTheme.IsChecked=true;else if(shellTheme=="Dark")DarkTheme.IsChecked=true;else if(shellTheme=="Light")LightTheme.IsChecked=true;else SystemTheme.IsChecked=true;
        HomeNav.IsChecked=true;bool priorIcons=StudioIconsOnly;if(!priorIcons)Click(StudioNavCompact);await Viewport(1600,1370);await Idle();Test(StudioIconsOnly&&Math.Abs(Sidebar.ActualWidth-62)<1,"128 actual compact rail with available routes");await Shot("128_shell-compact");
        if(!priorIcons)Click(StudioNavCompact);await Idle();Test(prefs.Theme==shellTheme&&studioOptions.Oled==shellOled&&StudioIconsOnly==priorIcons,"125/126/128 restored fixture theme and rail");
        WallpaperNav.IsChecked=true;await Viewport(720,720);Click(PlaylistTab);await Idle();
        Test(Grid.GetRow(PlaylistPlaybackCard)==1 && PlaylistStop.IsVisible,"004 narrow playback controls reflow instead of clipping");
        await Shot("004_compact");
        Click(AllMedia);await Idle();if(!Inspector.IsVisible){Click(InspectorToggle);await Idle();}
        CheckArtLayout("002_wallpapers","720 DIP compact inspector");
        await Shot("002-compact-inspector");
        await Viewport(650,460);await Idle();
        if(!Inspector.IsVisible){Click(InspectorToggle);await Idle();}
        CheckArtLayout("002_wallpapers","650 DIP compact inspector");
        MediaFit.BringIntoView();await Idle();
        await Shot("002-minimum-focused-inspector");
        await Viewport(440,300);await Idle();
        if(!Inspector.IsVisible){Click(InspectorToggle);await Idle();}
        Test(Math.Abs(StudioRoot.ActualWidth-440)<1&&Math.Abs(StudioRoot.ActualHeight-300)<1,"W23 genuine extreme native client size");
        MediaFit.BringIntoView();await Idle();
        var extreme=MediaFit.TransformToAncestor(StudioRoot).TransformBounds(new Rect(new Point(),MediaFit.RenderSize));
        Test(MediaFit.IsVisible&&extreme.Left>=0&&extreme.Right<=StudioRoot.ActualWidth+1&&extreme.Top>=0&&extreme.Bottom<=StudioRoot.ActualHeight+1,
            "W23 scroll reaches genuine fill field in extreme native window");
        foreach(var cap in new[]{CaptionMinimize,CaptionMaximize,CaptionClose}){
            var bounds=cap.TransformToAncestor(StudioRoot).TransformBounds(new Rect(new Point(),cap.RenderSize));
            Test(cap.Focusable&&cap.IsVisible&&cap.IsEnabled&&bounds.Left>=0&&bounds.Right<=StudioRoot.ActualWidth+1&&bounds.Top>=0&&bounds.Bottom<=StudioRoot.ActualHeight+1,
                "W23 all native caption actions inside extreme client "+cap.Name);
        }
        await Shot("002-extreme-focused-inspector");
        await Viewport(720,720);await Idle();
        Click(PlaylistTab);await Idle();
        foreach(var cap in new[]{CaptionMinimize,CaptionMaximize,CaptionClose})
        {
            var bounds=cap.TransformToAncestor(StudioRoot).TransformBounds(new Rect(new Point(),cap.RenderSize));
            Test(cap.Focusable&&cap.IsVisible&&cap.IsEnabled&&bounds.Left>=0&&bounds.Right<=StudioRoot.ActualWidth+1&&bounds.Top>=0,"caption keyboard action inside compact client "+cap.Name);
        }
        Click(CaptionMaximize);await Task.Delay(200);await Idle();Test(WindowState==WindowState.Maximized,"own native maximize");
        Click(CaptionMaximize);await Task.Delay(200);await Idle();Test(WindowState==WindowState.Normal,"own native restore");
        string target=ScreenName;
        Test(target.Length>0, "synthetic fixture has selected hosted display");
        foreach(var tab in new[]{CollectionsTab,AddMedia,PlaylistTab})
        {
            // Reserve a token with no surface, using the same store as the existing two-monitor smoke.
            var ticket=new WallpaperSession{Status="Тестовый сеанс"};
            Test(wallpaperSessions.TryAdd(target,ticket),"reserve isolated token "+tab.Name);
            try{
                Click(tab);RefreshWallpaperSessionControls();PageScroll.ScrollToTop();await Idle();
                var rect=StopDesktopVideo.TransformToAncestor(StudioRoot).TransformBounds(new Rect(new Point(),StopDesktopVideo.RenderSize));
                Test(StopDesktopVideo.IsVisible && StopDesktopVideo.IsEnabled && StopDesktopVideo.Focusable &&
                    rect.Left>=0 && rect.Right<=StudioRoot.ActualWidth+1 && rect.Top>=0 && rect.Bottom<=StudioRoot.ActualHeight+1,"global wallpaper stop visible and reachable "+tab.Name);
                Click(StopDesktopVideo);
                Test(wallpaperSessions.Get(target)==null&&!StopDesktopVideo.IsEnabled,"real Stop releases only the synthetic reservation "+tab.Name);
            }finally{if(wallpaperSessions.IsCurrent(target,ticket)) EndBackground(target,ticket,"",closing:true);}
        }
        void Reach(Button action,string key){
            var r=action.TransformToAncestor(StudioRoot).TransformBounds(new Rect(new Point(),action.RenderSize));
            Test(action.IsVisible&&action.IsEnabled&&action.Focusable&&action.IsTabStop&&r.Left>=0&&r.Top>=0&&r.Right<=StudioRoot.ActualWidth+1&&r.Bottom<=StudioRoot.ActualHeight+1,"active stop inside client "+key);
            var focus=FocusManager.GetFocusScope(action);FocusManager.SetFocusedElement(focus,action);Test(FocusManager.GetFocusedElement(focus)==action,"logical keyboard focus "+key);
        }
        byte[] baseProfile=File.ReadAllBytes(store.FilePath);
        var originalConfirm=workflowHostedConsent;workflowHostedConsent=_=>true;
        try{
            Click(WorkflowLink);await Idle();Click(AutomationAction);await Idle();WorkflowPhrase.Text="Синтетическая пауза";
            foreach(var step in new[]{WorkflowStep.Overview,WorkflowStep.Wait5,WorkflowStep.Appearance})
            {
                WorkflowStepChoice.SelectedItem=WorkflowStepChoice.Items.OfType<ComboBoxItem>().Single(x=>Equals(x.Tag,step.ToString()));Click(WorkflowAdd);
            }
            Test(WorkflowSave.IsEnabled,"typed bounded fixture recipe");Click(WorkflowSave);
            await Viewport(1024,720);Click(AutomationTab(47));await Idle();
            var shownBasis=workflowBook;Test(shownBasis is {Entries.Count:1}&&!AutomationNamesTable.IsVisible&&AutomationLocalNameRows.Items.Count==0,
                "W27 genuinely saved fixture name hidden by default");
            byte[] workflowFixtureBytes=File.ReadAllBytes(workflowFixtureFile);
            Click(AutomationRevealNames);await Idle();
            Test(ReferenceEquals(workflowBook,shownBasis)&&AutomationNamesTable.IsVisible&&AutomationLocalNameRows.Items.OfType<AutomationCatalogRow>().Single() is
                {Title:"Синтетическая пауза",State:"3"}&&workflowTicket==null&&!workflowExecuting&&File.ReadAllBytes(workflowFixtureFile).SequenceEqual(workflowFixtureBytes),
                "W27 explicit real name reveal uses only already-open snapshot and no execution/write");
            await Shot("047-automation-revealed");
            Click(AutomationRevealNames);await Idle();Test(!AutomationNamesTable.IsVisible&&AutomationLocalNameRows.Items.Count==0,"W27 manual hide clears names");
            Click(AutomationRevealNames);await Idle();Hide();await Idle();Show();await Idle();
            Test(!AutomationNamesTable.IsVisible&&AutomationLocalNameRows.Items.Count==0,"W27 hide clears names");
            Click(AutomationRevealNames);await Idle();SetWallpaperSessionLocked(true);Click(AutomationRevealNames);await Idle();
            Test(!AutomationRevealNames.IsEnabled&&!AutomationNamesTable.IsVisible&&AutomationLocalNameRows.Items.Count==0,"W27 locked direct action cannot reveal names");
            SetWallpaperSessionLocked(false);await Idle();
            Test(!AutomationNamesTable.IsVisible&&AutomationLocalNameRows.Items.Count==0,"W27 lock clears names without revival on unlock");
            Click(AutomationRevealNames);await Idle();LoadWorkflowCatalog();await Idle();
            Test(!ReferenceEquals(workflowBook,shownBasis)&&!AutomationNamesTable.IsVisible&&AutomationLocalNameRows.Items.Count==0&&
                File.ReadAllBytes(workflowFixtureFile).SequenceEqual(workflowFixtureBytes),"W27 existing catalog refresh revokes stale displayed snapshot");
            Click(AutomationRevealNames);await Idle();WindowState=WindowState.Minimized;await Idle();WindowState=WindowState.Normal;await Idle();
            Test(!AutomationNamesTable.IsVisible&&AutomationLocalNameRows.Items.Count==0,"W27 minimize clears names");
            Click(AutomationRevealNames);await Idle();Click(AuroraLink);Click(HubTab(36));await Idle();
            Test(!AutomationNamesTable.IsVisible&&AutomationLocalNameRows.Items.Count==0,"W27 route exit clears names before Aurora");

            Test(HubLocalNameRows.Items.Count==0&&HubLocalNames.IsEnabled&&!HubRevealedCommands.IsVisible&&HubNamesCaption.Text==TranslateStudio("По умолчанию имена скрыты."),
                "W24 catalog name reveal is explicit");
            Click(HubLocalNames);await Idle();
            Test(HubRevealedCommands.IsVisible&&HubLocalNameRows.Items.OfType<RevealedHubCommand>().Any(x=>x.Phrase=="Синтетическая пауза"),"W24 exact saved synthetic identity visible only after reveal");
            await Shot("036-commands-revealed");
            var reviewButton=VisualDescendants<Button>(HubLocalNameRows).Single(b=>b.Tag is RevealedHubCommand row&&row.Phrase=="Синтетическая пауза");
            var phraseCell=VisualDescendants<TextBlock>(HubLocalNameRows).Single(x=>x.Name=="HubCommandPhraseValue");
            var summaryCell=VisualDescendants<TextBlock>(HubLocalNameRows).Single(x=>x.Name=="HubCommandSummaryValue");
            double headerX=HubCommandSummaryHeader.TranslatePoint(new Point(),HubRevealedCommands).X, valueX=summaryCell.TranslatePoint(new Point(),HubRevealedCommands).X;
            Test(HubNamesCaption.Text==TranslateStudio("Имена показаны до скрытия, выхода или блокировки.")&&Math.Abs(headerX-valueX)<1,
                "W26 revealed state caption truthful and actual scenario column aligned with row");
            int revealedWidth=requestedWidth,revealedHeight=requestedHeight;
            try{
                await Viewport(440,300);reviewButton.BringIntoView();await Idle();
                Test(!HubCommandHeader.IsVisible&&Grid.GetRow(phraseCell)==0&&Grid.GetRow(summaryCell)==1&&Grid.GetRow(reviewButton)==2,
                    "W26 compact revealed row stacks actual cells without losing privacy or action");
                Reach(reviewButton,"W26 actual revealed review at 440×300");
            }finally{await Viewport(revealedWidth,revealedHeight);}
            Click(HubLocalNames);await Idle();Click(reviewButton);
            Test(HubLocalNameRows.Items.Count==0&&workflowTicket==null&&!workflowExecuting&&HubNamesCaption.Text==TranslateStudio("По умолчанию имена скрыты."),
                "W24 hidden rows cannot resurrect review");
            Click(HubLocalNames);await Idle();Click(reviewButton);await Idle();
            Test(HubRevealedCommands.IsVisible&&workflowTicket==null&&!workflowExecuting,"W24 detached row remains revoked even after explicit re-reveal of same revision");
            Hide();await Idle();Show();await Idle();
            Test(HubLocalNameRows.Items.Count==0&&!HubRevealedCommands.IsVisible&&workflowTicket==null&&HubNamesCaption.Text==TranslateStudio("По умолчанию имена скрыты."),
                "W24 hide revokes names before showing same route again");
            Click(HubLocalNames);await Idle();
            SetWallpaperSessionLocked(true);SetWallpaperSessionLocked(false);await Idle();
            Test(HubLocalNameRows.Items.Count==0&&!HubRevealedCommands.IsVisible&&workflowTicket==null&&HubNamesCaption.Text==TranslateStudio("По умолчанию имена скрыты."),
                "W24 lock clears visible local command names without review");
            Click(HubLocalNames);await Idle();
            reviewButton=VisualDescendants<Button>(HubLocalNameRows).Single(b=>b.Tag is RevealedHubCommand row&&row.Phrase=="Синтетическая пауза");
            Click(reviewButton);await Idle();
            Test(workflowTicket is {} staged&&staged.State==WorkflowState.Review&&staged.Recipe.Phrase=="Синтетическая пауза"&&!workflowExecuting&&HubLocalNameRows.Items.Count==0&&File.ReadAllBytes(store.FilePath).SequenceEqual(baseProfile),
                "W24 explicit revealed command opens original bounded review only; clears names and does not apply or launch");
            HomeNav.IsChecked=true;await Idle();Test(workflowTicket==null&&!workflowExecuting,"W24 leaving review cancels original ticket");
            foreach(int width in new[]{900,700})
            {
                await Viewport(width,720);Test(Math.Abs(StudioRoot.ActualWidth-width)<1,"actual responsive safety width "+width);
                ModesNav.IsChecked=true;await Idle();Click(SmartModeEnable);HomeNav.IsChecked=true;await Idle();
                Test(smartSession!=null,"real smart rules active "+width);Reach(SmartModesGlobalStop,"smart "+width);Click(SmartModesGlobalStop);
                Test(smartSession==null&&File.ReadAllBytes(store.FilePath).SequenceEqual(baseProfile),"smart stop restored untouched profile "+width);
                Click(WorkflowLink);await Idle();Click(AutomationAction);await Idle();WorkflowCommandInput.Text="Синтетическая пауза";Click(WorkflowReview);Click(WorkflowExecute);await Idle();
                Test(workflowExecuting,"real closed workflow executing "+width);Reach(WorkflowGlobalCancel,"workflow "+width);Click(WorkflowGlobalCancel);
                for(int i=0;i<60&&workflowExecuting;i++)await Task.Delay(20);
                Test(!workflowExecuting&&workflowTicket==null&&!LooksPage.IsVisible&&File.ReadAllBytes(store.FilePath).SequenceEqual(baseProfile),"real cancellation prevented later appearance step "+width);
            }
            int observedHistory=workflowHistory.Count;
            Click(WorkflowLink);await Idle();Click(AutomationTab(50));await Idle();
            Test(observedHistory>0&&workflowHistory.Count==observedHistory&&WorkflowHistory.Text.Length>0&&AutomationRealHistory.IsVisible&&!AutomationEmptyState.IsVisible&&
                workflowTicket==null&&!workflowExecuting&&File.ReadAllBytes(store.FilePath).SequenceEqual(baseProfile),
                "W27 existing real history appears after execution/cancellation, viewing does not create events or apply");
        }finally{workflowHostedConsent=originalConfirm;}
        await Viewport(1024,720);
        // Independent, fresh synthetic recipe only; real Studio reminder handlers,
        // the existing private fixture clocks and original consent path. Never arm
        // on navigation, alter Windows, start a process or apply an appearance.
        var oldReminderClock=reminderClock;var oldDailyClock=dailyClock;var oldSequenceConfirm=sequenceHostedConsent;
        var reminderFixtureClock=new ReminderFixtureClock();var dailyFixtureClock=new DailyFixtureClock();
        string reminderFixturePath=Path.Combine(dir,AppearanceSequenceCatalog.FileName);
        var reminderPrefs=prefs;byte[] reminderProfile=File.ReadAllBytes(store.FilePath);
        bool UntouchedReminderProfile()=>prefs==reminderPrefs&&File.ReadAllBytes(store.FilePath).SequenceEqual(reminderProfile);
        try{
            HomeNav.IsChecked=true;await Idle();ModesNav.IsChecked=true;await Idle();
            SequenceCatalogPanel.IsExpanded=true;await Idle();
            Test(appearanceReminder==null&&!DailyHasRule&&sequenceCatalogSnapshot is {Entries.Count:0}&&sequenceOffer==null&&
                !reminderWake.IsEnabled&&!dailyWake.IsEnabled&&UntouchedReminderProfile(),"W29 isolated ordinary Profiles starts with no schedule or active preview");
            reminderClock=reminderFixtureClock;dailyClock=dailyFixtureClock;
            Click(SequenceNew);SequenceName.Text="Синтетическое напоминание";SequenceKind.SelectedIndex=2;
            SequenceAccent.Text=prefs.Accent=="#667799"?"#778899":"#667799";Click(SequenceAdd);Click(SequenceCatalogSave);await Idle();
            Test(SelectedCatalogChoice!=null&&File.Exists(reminderFixturePath)&&UntouchedReminderProfile(),"W29 genuine saved synthetic sequence only");
            byte[] catalogBefore=File.ReadAllBytes(reminderFixturePath);
            bool CatalogUntouched(byte[] b)=>File.ReadAllBytes(reminderFixturePath).SequenceEqual(b);
            Click(WorkflowLink);await Idle();Click(AutomationTab(49));await Idle();
            Test(automationRoute==49&&SequenceCatalogList.IsVisible&&SequenceReminderArm.IsEnabled&&SequenceDailyArm.IsEnabled&&
                appearanceReminder==null&&!DailyHasRule&&!SequencePreviewCard.IsVisible&&!SequenceApply.IsEnabled&&CatalogUntouched(catalogBefore)&&UntouchedReminderProfile(),
                "W29 opening actual saved selector does not arm or write");
            void ArmOnce(){
                var next=reminderFixtureClock.GetUtcNow().AddMinutes(1);
                SequenceReminderDate.Text=next.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture);
                SequenceReminderTime.Text=next.ToString("HH:mm",System.Globalization.CultureInfo.InvariantCulture);
                Click(SequenceReminderArm);
                Test(appearanceReminder is {State:ReminderState.Waiting},"W29.1 genuine one-time arm entered Waiting");
                Test(reminderWake.IsEnabled&&!SequenceReminderArm.IsEnabled&&!SequenceReminderDate.IsEnabled&&!SequenceReminderTime.IsEnabled,
                    "W29.1 one-time wake and own immediate control state");
                Test(!SequenceDailyArm.IsEnabled&&!SequenceDailyTime.IsEnabled,"W29.1 immediate daily arm and time disabled while one-time live");
                var originalReminder=appearanceReminder;Click(SequenceDailyArm);
                Test(ReferenceEquals(originalReminder,appearanceReminder)&&!DailyHasRule&&!dailyWake.IsEnabled&&CatalogUntouched(catalogBefore)&&UntouchedReminderProfile(),
                    "W29.1 forged competing daily action cannot arm or modify exact files");
            }
            void DueOnce(){
                reminderFixtureClock.Advance(appearanceReminder!.Due-reminderFixtureClock.GetUtcNow());ReminderDeadline(this,EventArgs.Empty);
                Test(appearanceReminder?.State==ReminderState.Ready&&ReminderHeaderButton.IsVisible&&sequenceOffer==null&&UntouchedReminderProfile(),
                    "W29 genuine ready notification does not prepare or apply");
            }
            void AssertPrepared(string step,byte[] before){
                Test(automationRoute==49&&SequenceCatalogPanel.IsExpanded&&SequencePreviewCard.IsVisible&&SequencePreviewText.IsVisible&&
                    SequencePreviewText.Text.Contains(TranslateStudio("До:"),StringComparison.Ordinal)&&SequencePreviewText.Text.Contains(TranslateStudio("Итог:"),StringComparison.Ordinal)&&
                    sequenceOffer is {Stages.Count:1} offer&&offer.Before==reminderPrefs&&offer.After.Accent==SequenceAccent.Text&&SequenceApply.IsEnabled&&
                    CatalogUntouched(before)&&UntouchedReminderProfile(),"W29 actual one-step before/after visible; no review write "+step);
            }
            int declines=0;sequenceHostedConsent=_=>{declines++;return false;};
            foreach(int route in new[]{47,48,50}){
                ArmOnce();var waiting=appearanceReminder;Click(AutomationTab(route));await Idle();
                Test(ReferenceEquals(appearanceReminder,waiting)&&waiting?.State==ReminderState.Waiting&&CatalogUntouched(catalogBefore)&&!SequenceCard.IsVisible,
                    "W29 armed one-time schedule preserved while navigating "+route);
                DueOnce();
                if(route==48){
                    // Current actual workflow modal ownership guard denies opening
                    // another subroute; this synthetic flag does not create a modal.
                    workflowConfirming=true;
                    try{Click(ReminderHeaderButton);await Idle();Test(automationRoute==48&&appearanceReminder?.State==ReminderState.Ready&&
                        sequenceOffer==null&&!SequenceCard.IsVisible&&CatalogUntouched(catalogBefore),"W29 guarded hidden landing cannot prepare a review");}
                    finally{workflowConfirming=false;}
                }
                Click(ReminderHeaderButton);await Idle();AssertPrepared("header from "+route,catalogBefore);
                Test(reminderPreviewOrigin==waiting&&appearanceReminder?.State==ReminderState.Reviewed,"W29 original one-time review identity preserved "+route);
                if(route==47){
                    await Shot("049-reminder-preview");
                    int savedWidth=requestedWidth,savedHeight=requestedHeight;
                    try{
                        await Viewport(440,300);SequenceApply.BringIntoView();await Idle();
                        Test(SequencePreviewCard.IsVisible&&Grid.GetRow(SequenceCatalogList)==1&&Grid.GetRow(ReminderDailyCard)==1,"W29 extreme real schedule and review stack without hidden controls");
                        Reach(SequenceApply,"W29 real separate Apply at 440×300 (not invoked)");
                    }finally{await Viewport(savedWidth,savedHeight);}
                    int before=declines;Click(SequenceApply);await Idle();
                    Test(declines==before+1&&appearanceReminder?.State==ReminderState.Cancelled&&!SequenceApply.IsEnabled&&!SequencePreviewCard.IsVisible&&
                        SequenceDailyArm.IsEnabled&&SequenceDailyTime.IsEnabled&&CatalogUntouched(catalogBefore)&&UntouchedReminderProfile(),"W29 explicit Apply refusal leaves original bytes and removes review");
                }else if(route==48){
                    Click(SequenceReminderCancel);await Idle();
                    Test(appearanceReminder?.State==ReminderState.Cancelled&&!SequencePreviewCard.IsVisible&&sequenceOffer==null&&
                        !reminderWake.IsEnabled&&SequenceDailyArm.IsEnabled&&SequenceDailyTime.IsEnabled&&UntouchedReminderProfile()&&CatalogUntouched(catalogBefore),"W29 real cancel clears only prepared one-time review");
                }else{
                    Click(AutomationTab(47));await Idle();
                    Test(appearanceReminder?.State==ReminderState.Cancelled&&sequenceOffer==null&&!SequenceApply.IsEnabled&&CatalogUntouched(catalogBefore)&&
                        UntouchedReminderProfile(),"W29 leaving prepared review revokes it without modifying catalog");
                    Click(AutomationTab(49));await Idle();
                }
            }
            Test(SequenceReminderArm.IsEnabled&&SequenceDailyArm.IsEnabled&&SequenceDailyTime.IsEnabled,"W29.1 navigation after cancelled review restores both valid choices");
            ArmOnce();DueOnce();Click(SequenceReminderReview);await Idle();AssertPrepared("same reminder route",catalogBefore);
            reminderFixtureClock.Advance(TimeSpan.FromMinutes(3));ReminderDeadline(this,EventArgs.Empty);await Idle();
            Test(appearanceReminder?.State==ReminderState.Expired&&!SequencePreviewCard.IsVisible&&!SequenceApply.IsEnabled&&
                SequenceDailyArm.IsEnabled&&SequenceDailyTime.IsEnabled&&CatalogUntouched(catalogBefore)&&UntouchedReminderProfile(),"W29 monotonic expiry removes actual review; no catch-up");
            ArmOnce();DueOnce();Click(SequenceReminderReview);await Idle();AssertPrepared("before hide",catalogBefore);
            Hide();await Idle();Show();await Idle();
            Test(!SequencePreviewCard.IsVisible&&!SequenceApply.IsEnabled&&sequenceOffer==null&&!reminderWake.IsEnabled&&
                appearanceReminder?.State==ReminderState.Cancelled&&SequenceDailyArm.IsEnabled&&SequenceDailyTime.IsEnabled&&CatalogUntouched(catalogBefore)&&UntouchedReminderProfile(),"W29 hide invalidates prepared one-time review");
            // Daily activation uses the real explicit durable opt-in; its claim
            // is expected catalog state. Capture bytes AFTER the actual claim.
            sequenceHostedConsent=_=>true;SequenceDailyTime.Text="12:00";Click(SequenceDailyArm);await Idle();
            Test(DailyHasRule&&dailyOccurrence?.State==ReminderState.Waiting&&!SequenceReminderArm.IsEnabled&&
                !SequenceDailyArm.IsEnabled&&SequenceDailyRevoke.IsEnabled&&UntouchedReminderProfile(),"W29 actual daily opt-in blocks competing one-time schedule");
            byte[] dailyOptInBytes=File.ReadAllBytes(reminderFixturePath);var priorOneTime=appearanceReminder;Click(SequenceReminderArm);
            Test(ReferenceEquals(appearanceReminder,priorOneTime)&&appearanceReminder?.Live!=true&&
                !SequenceReminderDate.IsEnabled&&!SequenceReminderTime.IsEnabled&&CatalogUntouched(dailyOptInBytes)&&UntouchedReminderProfile(),"W29.1 forged competing one-time action cannot arm or modify exact files");
            Click(AutomationTab(50));await Idle();
            dailyFixtureClock.Step(dailyOccurrence!.Due-dailyFixtureClock.Wall);DailyDeadline(this,EventArgs.Empty);await Idle();
            Test(dailyClaimed&&dailyOccurrence?.State==ReminderState.Ready&&DailyHeaderButton.IsVisible&&sequenceOffer==null&&UntouchedReminderProfile(),"W29 real daily claim from another tab, no hidden review");
            byte[] claimedBytes=File.ReadAllBytes(reminderFixturePath);sequenceHostedConsent=_=>{declines++;return false;};
            Click(DailyHeaderButton);await Idle();AssertPrepared("daily header",claimedBytes);
            Test(dailyPreviewOrigin?.State==ReminderState.Reviewed,"W29 original daily review identity preserved");
            await Shot("049-daily-preview");int dailyDeclines=declines;Click(SequenceApply);await Idle();
            Test(declines==dailyDeclines+1&&dailyPreviewOrigin==null&&dailyOccurrence?.State==ReminderState.Waiting&&DailyHasRule&&
                !SequencePreviewCard.IsVisible&&!SequenceApply.IsEnabled&&CatalogUntouched(claimedBytes)&&UntouchedReminderProfile(),"W29 refusing daily Apply keeps legitimate rule and no appearance change");
            Click(SequenceDailyRevoke);await Idle();
            Test(!DailyHasRule&&!dailyWake.IsEnabled&&!dailyTimeWatching&&sequenceCatalogSnapshot is {Entries.Count:1}&&
                SequenceReminderArm.IsEnabled&&SequenceDailyArm.IsEnabled&&SequenceReminderDate.IsEnabled&&SequenceReminderTime.IsEnabled&&
                UntouchedReminderProfile(),"W29 explicit revoke only removes synthetic reminder rule");
        }finally{
            sequenceHostedConsent=oldSequenceConfirm;reminderWake.Stop();appearanceReminder?.Cancel();reminderPreviewOrigin=null;appearanceReminder=null;
            StopDailyOccurrence();reminderClock=oldReminderClock;dailyClock=oldDailyClock;ClearSequenceOfferAndRefresh();
        }
        await VerifyReferenceFramePumpAsync(owned,Test);
        await Viewport(1024,720);await VerifyDesktopPositionStudioAsync(dir,owned,Test,Shot);
        await Viewport(950,720);await VerifyReferenceConsentWindowsAsync(dir,proof,owned,Test);
        Test(!desktopAllowed && desktopWidgets==null && playlistRuns.Count==0,"no desktop attachment or hidden playback");
        File.WriteAllText(Path.Combine(proof,"result.json"),JsonSerializer.Serialize(new{commit=Environment.GetEnvironmentVariable("GITHUB_SHA"),
            nativeOwnedWindow=true,ownHwnd=new WindowInteropHelper(this).Handle.ToInt64(),capture="WPF RenderTargetBitmap of the live client of the visible owned HWND, no Viewbox, no root transform, no bitmap resize; not an OS screenshot",physical=false,desktopChanged=false,checks,frames}));
        }finally{exactLayout=true;Content=null;clipHost.Children.Remove(StudioRoot);StudioRoot.ClearValue(WidthProperty);StudioRoot.ClearValue(HeightProperty);Content=StudioRoot;SetWindowPos(hwnd,IntPtr.Zero,original.Left,original.Top,original.Right-original.Left,original.Bottom-original.Top,0x0014);}
    }
}
