using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private sealed class SmartFixtureClock : TimeProvider
    {
        private static readonly TimeZoneInfo Zone=TimeZoneInfo.CreateCustomTimeZone("SyntheticSmartModes",TimeSpan.FromHours(5),"SyntheticSmartModes","SyntheticSmartModes");
        internal int Hour {get;set;}=23;
        public override DateTimeOffset GetUtcNow()=>new DateTimeOffset(2026,12,27,Hour,0,0,TimeSpan.FromHours(5)).ToUniversalTime();
        public override TimeZoneInfo LocalTimeZone=>Zone;
    }

    // Actual WPF controls/resources, owned synthetic profile, clock and power.
    // No OS power/theme/lock mutation, desktop worker or personal profile.
    internal async Task VerifySmartModesHostedAsync(string root,Func<bool> guard)
    {
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true"||Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted"||
            Environment.GetEnvironmentVariable("RUNNER_OS")!="Windows"||safeMode||readOnly||desktopAllowed||desktopWidgetsReady||desktopWidgets is not null||
            !guard()||!string.Equals(Path.GetFullPath(root),store.DirectoryPath,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Owned hosted Smart Modes fixture required.");
        var checks=new List<string>();var contrast=new List<object>();var editorViews=new List<object>();
        var original=prefs;var savedClock=smartClock;var savedPower=smartHostedPower;
        var clock=new SmartFixtureClock();var power=SmartPower.Battery;
        bool keyboardFocus=false,logicalFocus=false;
        void Require(bool ok,string step){if(!guard()||!ok)throw new InvalidOperationException("Smart Modes hosted QA: "+step);checks.Add(step);}
        void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Modes(){ModesNav.IsChecked=true;UpdateLayout();}
        bool Inactive()=>smartSession is null&&smartWindowResources is null&&smartWindowAppearance is null&&!smartMinute.IsEnabled&&!smartTimeSubscribed&&!SmartModesBanner.IsVisible;
        void Editor(string preset,int trigger,string priority,string start="22:00",string end="06:00")
        {
            SmartModePreset.SelectedItem=SmartModePreset.Items.OfType<ComboBoxItem>().Single(x=>Equals(x.Tag,preset));
            SmartModeTrigger.SelectedIndex=trigger;SmartModePriority.Text=priority;SmartModeStart.Text=start;SmartModeEnd.Text=end;
        }
        // Compare every direct Application resource, especially every theme
        // brush. No global palette replacement is needed for transient restore.
        var appResources=System.Windows.Application.Current.Resources;
        Dictionary<object,object> Snapshot()=>appResources.Keys.Cast<object>().ToDictionary(key=>key,key=>appResources[key]);
        Dictionary<object,object> globals=[];Preferences baseline=original;byte[] settings=[];
        void CaptureBase(){baseline=prefs;settings=File.ReadAllBytes(store.FilePath);globals=Snapshot();}
        bool SameGlobals()=>appResources.Keys.Count==globals.Count&&globals.All(x=>appResources.Contains(x.Key)&&
            (x.Value is Freezable or System.Windows.Style ? ReferenceEquals(x.Value,appResources[x.Key]):Equals(x.Value,appResources[x.Key])));
        bool Untouched()=>prefs==baseline&&store.Load().Value==baseline&&File.ReadAllBytes(store.FilePath).SequenceEqual(settings)&&SameGlobals();
        Color Tone(string key)=>((SolidColorBrush)ResourceBrush(key)).Color;
        bool LocalPaint()=>smartWindowResources is not null&&Resources.MergedDictionaries.Contains(smartWindowResources)&&
            smartWindowResources.Contains("Ground")&&smartWindowResources.Contains("Accent")&&smartWindowResources.Contains("ShellHeader")&&
            ReferenceEquals(ResourceBrush("Ground"),smartWindowResources["Ground"])&&Background is SolidColorBrush windowBrush&&windowBrush.Color==Tone("Ground")&&
            !ReferenceEquals(ResourceBrush("Ground"),appResources["Ground"]);
        void Start(){Modes();Require(SmartModeEnable.IsEnabled,"real opt-in button enabled");Click(SmartModeEnable);UpdateLayout();}
        void Stop(){Click(SmartModesGlobalStop);UpdateLayout();Require(Inactive()&&Untouched()&&ReferenceEquals(ResourceBrush("Ground"),appResources["Ground"]),"global one-click restore exact base");}
        // Measure the actual scroll viewport, not IsVisible (which also holds
        // for offscreen WPF elements). Explicitly position the relevant card,
        // then reject a screenshot if its controls are clipped on any edge.
        FrameworkElement PositionSection(FrameworkElement anchor)
        {
            PageScroll.ApplyTemplate();UpdateLayout();
            var viewport=PageScroll.Template.FindName("PART_ScrollContentPresenter",PageScroll) as FrameworkElement
                ?? throw new InvalidOperationException("Actual Modes scroll viewport missing.");
            var first=anchor.TransformToAncestor(viewport).Transform(new Point(0,0));
            PageScroll.ScrollToVerticalOffset(Math.Clamp(PageScroll.VerticalOffset+first.Y-8,0,PageScroll.ScrollableHeight));UpdateLayout();
            return viewport;
        }
        static bool FullyInside(FrameworkElement viewport,FrameworkElement element)
        {
            if(!element.IsVisible||element.ActualWidth<=0||element.ActualHeight<=0)return false;
            var region=element.TransformToAncestor(viewport).TransformBounds(new Rect(new Point(),element.RenderSize));
            return region.Left>=-1&&region.Top>=-1&&region.Right<=viewport.ActualWidth+1&&region.Bottom<=viewport.ActualHeight+1;
        }
        double LabelContrast(TextBlock label)=>label.Foreground is SolidColorBrush brush
            ?new[]{Tone("Ground"),Tone("Panel"),Tone("Elevated")}.Min(bg=>StudioContrast(brush.Color,bg)):0;
        void CaptureEditor(string name,bool active)
        {
            Modes();SequenceCatalogPanel.IsExpanded=false;AuroraAppearancePanel.IsExpanded=false;UpdateLayout();
            SmartModeList.UpdateLayout();
            // Native ListBox still owns selection/focus. Inspect the actual
            // templated row surfaces and text, not the Style's intended values.
            if(SmartModeList.Items.Count!=3||SmartModeList.SelectedIndex<0)throw new InvalidOperationException("Expected three owned Smart Modes rules.");
            var items=Enumerable.Range(0,SmartModeList.Items.Count).Select(i=>SmartModeList.ItemContainerGenerator.ContainerFromIndex(i) as ListBoxItem
                ??throw new InvalidOperationException("Actual Smart Modes rule container missing.")).ToArray();
            var selectedItem=items[SmartModeList.SelectedIndex];bool selectedFocus=false;
            if(!active)
            {
                selectedItem.Focus();FocusManager.SetFocusedElement(FocusManager.GetFocusScope(selectedItem),selectedItem);
                selectedFocus=selectedItem.IsKeyboardFocusWithin||ReferenceEquals(FocusManager.GetFocusedElement(FocusManager.GetFocusScope(selectedItem)),selectedItem);
            }
            var viewport=PositionSection(SmartModesEditorCard);
            FrameworkElement[] controls=[SmartModesEditorHeading,SmartModeList,SmartModePreset,SmartModeTrigger,SmartModePriority,
                SmartModeStart,SmartModeEnd,SmartModeAdd,SmartModeUpdate,SmartModeRemove,SmartModeEnable,SmartModeStop,SmartModeStatus,SmartModeSources];
            bool whole=FullyInside(viewport,SmartModesEditorCard)&&controls.All(control=>FullyInside(viewport,control));
            if(!whole)throw new InvalidOperationException($"Smart Modes editor viewport {viewport.ActualWidth:F0}x{viewport.ActualHeight:F0}; card {SmartModesEditorCard.ActualWidth:F0}x{SmartModesEditorCard.ActualHeight:F0}; clipped owned controls: "+string.Join(",",controls.Where(x=>!FullyInside(viewport,x)).Select(x=>x.Name)));
            double titleRatio=LabelContrast(SmartModesEditorHeading);
            Require(whole&&titleRatio>=4.5&&SmartModesBanner.IsVisible==active&&
                (active?SmartModeStop.IsEnabled&&!SmartModeEnable.IsEnabled:SmartModeEnable.IsEnabled&&SmartModeAdd.IsEnabled&&!SmartModeStop.IsEnabled),
                name+" actual Smart Modes editor fully visible");
            var rowRatios=new List<double>();bool selectedDisabled=false;double selectedContrast=0;
            for(int i=0;i<items.Length;i++)
            {
                var item=items[i];item.ApplyTemplate();
                var chrome=item.Template.FindName("SmartModeRowChrome",item) as Border;
                var presenter=item.Template.FindName("SmartModeRowContent",item) as ContentPresenter;
                var label=presenter?.ContentTemplate?.FindName("SmartModeRowText",presenter) as TextBlock;
                if(chrome?.Background is not SolidColorBrush fill||chrome.BorderBrush is not SolidColorBrush edge||
                    label?.Foreground is not SolidColorBrush ink)throw new InvalidOperationException("Actual Smart Modes painted row missing.");
                bool selected=i==SmartModeList.SelectedIndex;
                double ratio=StudioContrast(ink.Color,fill.Color);
                bool surface=selected?(active?fill.Color==Tone("Elevated")&&ink.Color==Tone("Ink")&&edge.Color==Tone("Accent"):
                    fill.Color==Tone("Accent")&&ink.Color==Tone("OnAccent")):
                    (fill.Color==Tone("Ground")||!active&&fill.Color==Tone("Elevated"))&&ink.Color==Tone("Ink");
                if(!surface||ratio<4.5||item.IsSelected!=selected||item.IsEnabled==active||label.Text!=(string)SmartModeList.Items[i]||
                    item.Opacity!=1||chrome.Opacity!=1||label.Opacity!=1||!FullyInside(SmartModeList,item)||!FullyInside(item,label)||!item.Focusable)
                    throw new InvalidOperationException($"Smart Modes row {i} visual check failed: selected={selected}; active={active}; contrast={ratio:F2}; surface={surface}.");
                rowRatios.Add(ratio);
                if(selected){selectedDisabled=!item.IsEnabled;selectedContrast=ratio;}
            }
            Require(selectedDisabled==active&&rowRatios.Count==3&&selectedContrast>=4.5&&
                (active||selectedFocus),name+" actual three rule rows contrast and selected state");
            editorViews.Add(new{view=name,active,entireCard=whole,controls=controls.Length,headingContrast=titleRatio,
                viewportWidth=viewport.ActualWidth,viewportHeight=viewport.ActualHeight,cardHeight=SmartModesEditorCard.ActualHeight,
                rowCount=rowRatios.Count,rowContrasts=rowRatios.ToArray(),selectedContrast,selectedDisabled,selectedFocus});
            CaptureWindow(Path.Combine(root,"studio-smart-modes-editor-"+name+".png"));
        }
        void CheckModesContrast(string name)
        {
            Modes();SequenceCatalogPanel.IsExpanded=true;AuroraAppearancePanel.IsExpanded=true;UpdateLayout();AuroraAppearanceKey.ApplyTemplate();
            var labels=new[]{SequenceCatalogHeading,AuroraAppearancePortLabel,AuroraAppearanceKeyLabel,SmartReminderHeading,SmartDailyHeading};
            double labelMin=labels.Min(LabelContrast),catalogHeaderRatio=LabelContrast(SequenceCatalogHeading);
            double passwordRatio=AuroraAppearanceKey.Background is SolidColorBrush bg&&AuroraAppearanceKey.Foreground is SolidColorBrush fg?StudioContrast(bg.Color,fg.Color):0;
            var peer=UIElementAutomationPeer.CreatePeerForElement(AuroraAppearanceKey);
            Require(labelMin>=4.5&&passwordRatio>=4.5&&labels.All(l=>l.IsVisible)&&AuroraAppearanceKey.IsVisible&&AuroraAppearanceKey.IsEnabled&&
                AuroraAppearanceKey.Focusable&&AuroraAppearanceKey.IsTabStop&&peer?.IsPassword()==true&&AuroraAppearanceKey.PasswordChar!='\0',name+" actual Modes labels/password contrast masking and keyboard eligibility");
            AuroraAppearanceKey.Focus();keyboardFocus|=AuroraAppearanceKey.IsKeyboardFocused;
            FocusManager.SetFocusedElement(FocusManager.GetFocusScope(AuroraAppearanceKey),AuroraAppearanceKey);
            logicalFocus|=ReferenceEquals(FocusManager.GetFocusedElement(FocusManager.GetFocusScope(AuroraAppearanceKey)),AuroraAppearanceKey);
            Require(logicalFocus||keyboardFocus,name+" owned logical/keyboard focus");
            // No code, ticket, private data or actual connection in visual evidence.
            AuroraAppearanceKey.Clear();AuroraAppearancePort.Clear();
            using(var empty=AuroraAppearanceKey.SecurePassword)Require(empty.Length==0&&auroraAppearanceActive is null,name+" empty password/no transport");
            var viewport=PositionSection(SequenceCatalogHeading);
            FrameworkElement[] bridgeControls=[SequenceCatalogHeading,AuroraAppearancePortLabel,AuroraAppearancePort,
                AuroraAppearanceKeyLabel,AuroraAppearanceKey,AuroraAppearanceReceive,AuroraAppearanceCancel];
            bool bridgeVisible=bridgeControls.All(control=>FullyInside(viewport,control));
            if(!bridgeVisible)throw new InvalidOperationException($"Smart Modes bridge viewport {viewport.ActualWidth:F0}x{viewport.ActualHeight:F0}; clipped owned controls: "+string.Join(",",bridgeControls.Where(x=>!FullyInside(viewport,x)).Select(x=>x.Name)));
            Require(catalogHeaderRatio>=4.5&&bridgeVisible,name+" actual catalog header contrast and whole bridge input row visible");
            contrast.Add(new {theme=name,labelMinimum=labelMin,catalogHeader=catalogHeaderRatio,password=passwordRatio,
                wholeBridgeRow=bridgeVisible,keyboardFocus=AuroraAppearanceKey.IsKeyboardFocused});
            CaptureWindow(Path.Combine(root,"studio-smart-modes-"+name+".png"));
            CaptureEditor(name,active:true);
        }
        try
        {
            Modes();Require(Inactive()&&smartDraft.Count==1&&!smartTimeSubscribed,"off by default and no polling");
            Require(ReadSmartTime() is {} actual&&(actual-DateTimeOffset.Now).Duration()<TimeSpan.FromSeconds(5),"real clock source read only");
            smartClock=clock;smartHostedPower=()=>power;
            // Explicit existing control action sets the owned test baseline.
            ReduceMotionCheck.IsChecked=false;Require(!prefs.ReduceMotion,"explicit owned saved baseline");CaptureBase();
            Editor("night",0,"50","22:00","22:00");Click(SmartModeAdd);
            Require(smartDraft.Count==1&&Inactive()&&Untouched(),"equal interval rejected without effect");
            Editor("work",1,"90");Click(SmartModeAdd);Require(smartDraft.Count==2&&smartDraft[1].Trigger==ModeTrigger.OnBattery,"actual battery rule added");
            Editor("games",0,"90");Click(SmartModeAdd);Require(smartDraft.Count==3&&smartDraft[2].Priority==90,"actual overlapping time rule added");
            Editor("games",0,"91");Click(SmartModeUpdate);Require(smartDraft[2].Priority==91,"actual edit selected rule");
            Editor("games",0,"90");Click(SmartModeUpdate);Require(smartDraft[2].Priority==90,"actual equal-priority edit");
            Require(Untouched(),"editing rules never writes profile");CaptureEditor("draft",active:false);
            Start();Require(smartWinner?.ProfileId=="games"&&RenderedStudioAppearance is {Theme:"Dark",Accent:"#75D5FB",ReduceMotion:true}&&
                smartMinute.IsEnabled&&smartTimeSubscribed&&smartMinute.Interval>TimeSpan.Zero&&smartMinute.Interval<=TimeSpan.FromMinutes(1)&&
                !SmartModeAdd.IsEnabled&&!SmartModeUpdate.IsEnabled&&!SmartModeRemove.IsEnabled&&!StudioMotionAvailable&&LocalPaint()&&Untouched(),"actual dark overlay stable tie and one-minute demand");
            int count=smartDraft.Count;Click(SmartModeRemove);Require(smartDraft.Count==count,"disabled live editor cannot change rule set");
            CheckModesContrast("dark");
            clock.Hour=12;SmartMinuteElapsed(null,EventArgs.Empty);UpdateLayout();
            Require(smartWinner?.ProfileId=="work"&&RenderedStudioAppearance is {Theme:"Light",Accent:"#3D67B5"}&&Tone("Ground").R>145&&LocalPaint()&&Untouched(),"actual light battery winner after interval changes");
            CheckModesContrast("light");
            power=SmartPower.Ac;RefreshSmartModesPower();UpdateLayout();
            Require(smartSession is not null&&smartWinner is null&&smartWindowResources is null&&SmartModesBanner.IsVisible&&
                ReferenceEquals(ResourceBrush("Ground"),appResources["Ground"])&&Untouched(),"no match restores exact base while enabled");
            clock.Hour=23;power=SmartPower.NoBattery;SmartMinuteElapsed(null,EventArgs.Empty);UpdateLayout();
            Require(smartWinner?.ProfileId=="games"&&SmartModeSources.Text.Contains("батарея не обнаружена",StringComparison.Ordinal)&&LocalPaint()&&Untouched(),"confirmed no battery is false not guessed true");
            power=SmartPower.Unavailable;RefreshSmartModesPower();UpdateLayout();
            Require(Inactive()&&Untouched()&&SmartModeSources.Text.Contains("недоступно",StringComparison.Ordinal),"unknown source fails closed and clears overlay");
            power=SmartPower.Ac;Start();HomeNav.IsChecked=true;UpdateLayout();
            Require(SmartModesGlobalStop.IsVisible&&SmartModesGlobalStop.IsEnabled&&SmartModesGlobalStop.Focusable&&SmartModesGlobalStop.IsTabStop&&LocalPaint()&&Untouched(),"one-click stop remains visible on another page");Stop();
            Start();SetWallpaperSessionLocked(true);Require(Inactive()&&Untouched(),"lock cancels actual session");SetWallpaperSessionLocked(false);Require(Inactive(),"unlock never restarts");
            Start();SetDesktopSuspended(true);Require(Inactive()&&Untouched(),"suspend cancels actual session");SetDesktopSuspended(false);Require(Inactive(),"resume never restarts");
            Start();bool oldGaming=gaming;try{gaming=true;RefreshSequenceAvailability();Require(Inactive()&&Untouched(),"gaming guard cancels without starting game");}finally{gaming=oldGaming;RefreshSequenceAvailability();}Require(Inactive(),"gaming release never restarts");
            Start();WindowState=WindowState.Minimized;await Task.Delay(50);Require(Inactive()&&Untouched(),"owned minimize cancels actual session");WindowState=WindowState.Normal;UpdateLayout();Require(Inactive(),"restore never restarts");
            Start();Hide();Require(Inactive()&&Untouched(),"owned hide cancels actual session");Show();UpdateLayout();Require(Inactive(),"show never restarts");
            // Deliberate external modification of this owned synthetic profile.
            Start();var external=baseline with {Accent="#123456"};store.Save(external);byte[] concurrent=File.ReadAllBytes(store.FilePath);
            SmartMinuteElapsed(null,EventArgs.Empty);Require(Inactive()&&prefs==baseline&&File.ReadAllBytes(store.FilePath).SequenceEqual(concurrent)&&store.Load().Value==external&&SameGlobals(),"external profile conflict never overwritten");
            store.Save(baseline);CaptureBase();Start();
            // Actual manual preference event restores the overlay first, then
            // follows the pre-existing settings path; this is not automation.
            ReduceMotionCheck.IsChecked=true;Require(Inactive()&&prefs.ReduceMotion&&store.Load().Value==prefs,"explicit manual saved edit disarms overlay");CaptureBase();
            // Editor removal, battery-only runtime has no new timer/subscription.
            Modes();for(int i=smartDraft.Count-1;i>=0;i--)if(smartDraft[i].Trigger==ModeTrigger.LocalTime){SmartModeList.SelectedIndex=i;Click(SmartModeRemove);}
            Require(smartDraft.Count==1&&smartDraft[0].Trigger==ModeTrigger.OnBattery,"actual remove time rules");
            power=SmartPower.Battery;Start();Require(smartWinner?.ProfileId=="work"&&!smartMinute.IsEnabled&&!smartTimeSubscribed&&LocalPaint()&&Untouched(),"battery-only uses existing event not polling");
            power=SmartPower.Ac;RefreshSmartModesPower();Require(smartSession is not null&&smartWindowResources is null&&!smartMinute.IsEnabled&&Untouched(),"battery release restores baseline without polling");Stop();
        }
        finally
        {
            StopSmartModes("Автоматическое оформление отключено. Возвращён сохранённый вид.");smartClock=savedClock;smartHostedPower=savedPower;
            if(prefs!=original)Change(original);else if(store.Load().Value!=original)store.Save(original);
        }
        using var report=new FileStream(Path.Combine(root,"smart-modes-result.json"),FileMode.CreateNew);
        JsonSerializer.Serialize(report,new{physical=false,commit=Environment.GetEnvironmentVariable("GITHUB_SHA"),syntheticClockPower=true,realClockRead=true,
            actualWpfControls=true,windowResourceOverlay=true,appGlobalResourcesUnchanged=true,automaticWrites=false,keyboardFocus,logicalFocus,
            count=checks.Count,checks,contrast,editorViews,hostedOnly=true});
    }
}
