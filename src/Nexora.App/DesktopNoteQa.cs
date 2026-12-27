using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Nexora.Core;
using Forms = System.Windows.Forms;

namespace Nexora.App;

internal static class DesktopNoteQa
{
    internal static async Task VerifyWorker(Window surface, string fixtureRoot)
    {
        string root=Path.Combine(fixtureRoot,"owned-note-worker-fixture");
        if(Directory.Exists(root))throw new InvalidOperationException("Expected unused note fixture.");
        Directory.CreateDirectory(root);
        var display=Forms.Screen.FromHandle(new WindowInteropHelper(surface).Handle).DeviceName;
        DesktopWidgetPlacement[] rows=[new("note",display,0,0,100,Panel:1,Font:2)];
        var bytes=DesktopTaskProgressStore.LayoutBytes(rows);
        var store=new DesktopNoteStore(root);
        string layout=Path.Combine(root,DesktopWorkerWidgetSettings.Layout),marker=Path.Combine(root,DesktopWorkerWidgetSettings.Marker);
        File.WriteAllBytes(layout,bytes);
        long utc=1_780_000_000_000,tick=10_000;int creates=0,reads=0,steps=0;long stableWrites=0;
        bool parentVisible=true;
        const string firstText="Synthetic note\nПроверить окно",secondText="Синтетический снимок";
        DesktopWidgetHost? renderer=null;IntPtr[] finalHandles=[];
        void Require(bool ok,string step){if(!ok)throw new InvalidOperationException("Note worker QA: "+step);steps++;}
        var prior=store.ReadForLayout(bytes);
        Require(prior.Status==DesktopNoteStatus.Hidden,"default no snapshot");
        store.Publish(bytes,firstText,utc-1,tick-1);
        using(var worker=new DesktopWorkerWidgets(root,(positions,retired)=>{
            creates++;
            return renderer=DesktopWidgetHost.CreateOwnedQaHost(surface,positions,retired,clock:()=>tick,
                utcClock:()=>utc,noteReader:()=>store.ReadForLayout(bytes),noteVisibleHost:()=>parentVisible);
        }))
        {
            Require(!worker.ApplyConfigured()&&creates==0,"no worker opt-in");
            DesktopWorkerWidgetSettings.Save(root,bytes);byte[] markerBytes=File.ReadAllBytes(marker);
            Require(worker.ApplyConfigured()&&renderer is not null,"actual opted-in owned child");var initial=renderer!;
            initial.VerifyNoteCard(surface,"Текст скрыт",requireVisible:true);
            Require(initial.NoteReads==1&&initial.NoteDelay==DesktopWidgetTickPolicy.QuietMs,"new renderer blocks old snapshot; quiet cadence");
            store.Publish(bytes,firstText,utc+1,tick+1);
            utc+=4999;tick+=4999;initial.TickOwnedMonthQa(surface);initial.VerifyNoteCard(surface,"Текст скрыт",true);
            Require(initial.NoteReads==1,"no per-tick reads");
            utc++;tick++;initial.TickOwnedMonthQa(surface);var card=initial.VerifyNoteCard(surface,firstText,true);
            var peer=UIElementAutomationPeer.CreatePeerForElement(card.Body);
            Require(initial.NoteReads==2&&card.Body.FontSize>13&&card.Background==DesktopWidgetPalette.Panel(1),"real body snapshot and chosen style");
            var baseline=initial.ReadCost();for(int i=0;i<20;i++)initial.TickOwnedMonthQa(surface);
            var stable=initial.ReadCost();stableWrites=stable.LabelWrites-baseline.LabelWrites;
            Require(initial.NoteReads==2&&stableWrites==0&&stable.SharedSystemRequests==0&&stable.GpuRequests==0&&stable.NetworkRequests==0&&
                !Directory.Exists(Path.Combine(root,"widgets")),"no board/sensor reads or repeated label writes");
            // Raster the exact visible owned WPF visual, never capture the desktop.
            card.UpdateLayout();var raster=new RenderTargetBitmap(240,192,96,96,PixelFormats.Pbgra32);
            raster.Render(card);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(raster));
            using(var output=new FileStream(Path.Combine(fixtureRoot,"note-owned-visual.png"),FileMode.CreateNew))encoder.Save(output);

            // Real hide/show message on the exact child; no Explorer or foreign HWND.
            var handle=initial.ReadOwnedMonthHandles(surface).Single();initial.HideShowNoteChildForQa(surface,handle,true);
            Require(card.Body.Text=="Текст скрыт"&&(peer?.GetName()??"")!=firstText,"own hidden HWND immediately clears retained text and automation");
            initial.HideShowNoteChildForQa(surface,handle,false);
            utc+=5000;tick+=5000;initial.TickOwnedMonthQa(surface);initial.VerifyNoteCard(surface,"Текст скрыт",true);
            Require(true,"same child show does not revive prior snapshot");
            store.Publish(bytes,secondText,utc+1,tick+1);utc+=5000;tick+=5000;initial.TickOwnedMonthQa(surface);
            initial.VerifyNoteCard(surface,secondText,true);
            parentVisible=false;initial.TickOwnedMonthQa(surface);Require(card.Body.Text=="Текст скрыт","parent visibility observation clears");
            parentVisible=true;initial.TickOwnedMonthQa(surface);initial.VerifyNoteCard(surface,"Текст скрыт",true);
            Require(true,"parent reshow requires fresh publication");
            store.Publish(bytes,firstText,utc+1,tick+1);utc+=5000;tick+=5000;initial.TickOwnedMonthQa(surface);initial.VerifyNoteCard(surface,firstText,true);
            store.Revoke();utc+=5000;tick+=5000;initial.TickOwnedMonthQa(surface);initial.VerifyNoteCard(surface,"Текст скрыт",true);
            Require(File.ReadAllBytes(Path.Combine(root,DesktopNoteStore.FileName)).SequenceEqual("disabled"u8.ToArray()),"explicit revoke clears payload and visible card");
            store.Publish(bytes,secondText,utc+1,tick+1);long issuedTick=tick+1,issuedUtc=utc+1;
            utc+=5000;tick+=5000;initial.TickOwnedMonthQa(surface);initial.VerifyNoteCard(surface,secondText,true);
            tick=issuedTick+299999;utc=issuedUtc+299999;initial.TickOwnedMonthQa(surface);
            initial.VerifyNoteCard(surface,secondText,true);Require(initial.NoteDelay==1,"expiry uses existing dispatcher deadline");
            tick++;utc++;initial.TickOwnedMonthQa(surface);initial.VerifyNoteCard(surface,"Текст скрыт",true);
            Require(true,"exact expiry observation");
            store.Publish(bytes,firstText,utc+1,tick+1);utc+=5000;tick+=5000;initial.TickOwnedMonthQa(surface);
            initial.VerifyNoteCard(surface,firstText,true);
            reads=initial.NoteReads;var oldHandles=initial.ReadOwnedMonthHandles(surface);
            worker.SetGaming(true);worker.SetHeld(true);worker.SetGaming(false);
            Require(!worker.Attached&&initial.VerifiedChildren()==0&&card.Body.Text=="Текст скрыт"&&DesktopWidgetHost.OwnedMonthHandlesGone(oldHandles)&&
                !worker.ApplyConfigured(),"independent hold disposal/redaction");
            worker.SetHeld(false);Require(worker.Attached&&creates==2&&renderer is not null&&!ReferenceEquals(renderer,initial),"new generation after final release");
            renderer!.VerifyNoteCard(surface,"Текст скрыт",true);
            store.Publish(bytes,secondText,utc+1,tick+1);utc+=5000;tick+=5000;renderer.TickOwnedMonthQa(surface);renderer.VerifyNoteCard(surface,secondText,true);
            Require(markerBytes.SequenceEqual(File.ReadAllBytes(marker))&&bytes.SequenceEqual(File.ReadAllBytes(layout))&&
                !DesktopWidgetHost.QaLayoutKinds([new("clock",display,0,0),new("cpu",display,0,20),new("ram",display,0,40),new("gpu",display,0,60),new("note",display,0,80)]),"no option writes or broadened physical scope");
            finalHandles=renderer.ReadOwnedMonthHandles(surface);
            await surface.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
        }
        Require(renderer?.VerifiedChildren()==0&&DesktopWidgetHost.OwnedMonthHandlesGone(finalHandles)&&surface.IsVisible,"owned worker cleanup");
        store.Revoke(); // explicit synthetic fixture cleanup only
        using var report=new FileStream(Path.Combine(fixtureRoot,"note-worker-result.json"),FileMode.CreateNew);
        JsonSerializer.Serialize(report,new{physical=false,commit=Environment.GetEnvironmentVariable("GITHUB_SHA"),ownedChildren=1,steps,reads,stableWrites,
            ownHide=true,parentHideSimulation=true,expiry=true,overlapHolds=true,newGeneration=true,disposed=true,workerReadOnly=true});
    }
}

internal sealed partial class DesktopWidgetHost
{
    internal int NoteReads=>notePoller?.Reads??0;
    internal int NoteDelay=>(int)timer.Interval.TotalMilliseconds;
    internal DesktopNoteCard VerifyNoteCard(Window surface,string expected,bool requireVisible)
    {
        RequireOwnedMonthQa(surface);
        if(noteCard is not {} card||sources.Count!=1||VerifiedChildren()!=1||!ReferenceEquals(sources[0].RootVisual,card)||
            card.Body.Text!=expected||(requireVisible&&!IsWindowVisible(sources[0].Handle)))
            throw new InvalidOperationException("Actual owned note visual text or native child flags differ.");
        card.UpdateLayout();
        if(card.ActualWidth<=0||card.ActualHeight<=0||card.IsHitTestVisible)
            throw new InvalidOperationException("Owned note child has no rendered extent or intercepts input.");
        return card;
    }
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd,int command);
    internal void HideShowNoteChildForQa(Window surface,IntPtr hwnd,bool hide)
    {
        RequireOwnedMonthQa(surface);
        if(noteCard is null||sources.Count!=1||sources[0].Handle!=hwnd)throw new InvalidOperationException("Wrong note child.");
        VerifyChild(sources[0]);
        _=ShowWindow(hwnd,hide?0:4); // explicit only on the already owned test child
        if(IsWindowVisible(hwnd)==hide)throw new InvalidOperationException("Own child visibility transition failed.");
        VerifyChild(sources[0]);
    }
}

public partial class MainWindow
{
    internal void VerifyDesktopNoteHosted(string fixtureRoot,Func<bool> guard)
    {
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true"||Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted"||
            Environment.GetEnvironmentVariable("RUNNER_OS")!="Windows"||safeMode||readOnly||desktopAllowed||desktopWidgetsReady||desktopWidgets is not null||
            !guard()||!string.Equals(Path.GetFullPath(fixtureRoot),store.DirectoryPath,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Expected isolated hosted Studio note fixture.");
        noteHostedQa=true;
        RefreshDesktopNoteProtection();
        int checks=0;
        void Require(bool ok,string step){if(!guard()||!ok)throw new InvalidOperationException("Note Studio QA: "+step);checks++;}
        void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        string file=Path.Combine(fixtureRoot,DesktopNoteStore.FileName),profile=store.FilePath;
        byte[] preferences=File.ReadAllBytes(profile);
        const string synthetic="Список задач"; // actual translation key; must remain exact as private content
        void Pane(Button tab){Click(tab);UpdateLayout();}
        WidgetsNav.IsChecked=true;Pane(BoardTab);
        Require(widgetNoteAvailable&&!File.Exists(file)&&!File.Exists(DesktopWidgetFile)&&!DesktopNotePreviewFrame.IsVisible,"default no publish or preview");
        if(widgetNoteHidden)Click(WidgetNotePrivacy);
        WidgetNote.Text=synthetic;Click(WidgetSave);
        Require(WidgetStore.Load().Tiles.Single(t=>t.Id==NoteTileId).Note==synthetic,"actual existing local note save");
        var unchanged=File.ReadAllBytes(Path.Combine(fixtureRoot,"widgets","widget-board.json"));
        Pane(EditorTab);WidgetMapEditor.IsExpanded=true;
        foreach(var row in mapRows)row.Enabled.IsChecked=false;
        var entry=mapRows.Single(r=>r.Kind=="note");var palette=WidgetStripItems.Children.OfType<Button>().Single(b=>b.Content is MapRow {Kind:"note"});
        Click(palette);entry.Enabled.IsChecked=true;WidgetMapPanel.SelectedIndex=1;WidgetMapFont.SelectedIndex=2;WidgetMapScale.SelectedIndex=0;
        RenderWidgetMap();UpdateLayout();var rows=DesktopWidgetDraft();
        Require(rows is [{Kind:"note",Scale:80,Panel:1,Font:2}]&&WidgetMap.Children.OfType<Border>().Single().Child is Viewbox{Child:DesktopNoteCard card}&&
            card.Body.Text=="Текст скрыт"&&!WidgetMapClone.IsEnabled&&!DesktopWidgetApply.IsEnabled,"real note draft remains private, one card and no real apply");
        Click(WidgetMapClone);Require(DesktopWidgetDraft().SequenceEqual(rows),"forged clone denied");
        Require(!System.Text.Encoding.UTF8.GetString(DesktopWidgetLayout.Export(rows)).Contains(synthetic,StringComparison.Ordinal),"layout export contains no note text");
        LoadDesktopWidgetLayout();SaveDesktopWidgetLayout(rows);byte[] exact=File.ReadAllBytes(DesktopWidgetFile);
        var oldConsent=noteHostedConsent;var options=studioOptions;
        bool exportReference=Environment.GetEnvironmentVariable("NEXORA_DESIGN_NOTE_SURFACES")=="1"&&
            Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")=="Forz1k/NEXORA"&&Environment.GetEnvironmentVariable("GITHUB_REF")=="refs/heads/design/liquid-reference-rc"&&
            Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME")=="push"&&Environment.GetEnvironmentVariable("GITHUB_SHA") is{Length:40} sha&&sha.All(char.IsAsciiHexDigit);
        static void SaveOwnSurface(FrameworkElement surface,string path,bool fullOpaque=false)
        {
            if(!surface.IsVisible||PresentationSource.FromVisual(surface) is not HwndSource source||source.Handle==IntPtr.Zero)throw new InvalidOperationException("Expected owned visible WPF surface");
            var dpi=VisualTreeHelper.GetDpi(surface);int width=(int)Math.Ceiling(surface.ActualWidth*dpi.DpiScaleX),height=(int)Math.Ceiling(surface.ActualHeight*dpi.DpiScaleY);
            if(width is <=0 or >4096||height is <=0 or >3000)throw new InvalidOperationException("Invalid bounded surface");
            var raster=new RenderTargetBitmap(width,height,dpi.PixelsPerInchX,dpi.PixelsPerInchY,PixelFormats.Pbgra32);raster.Render(surface);
            if(fullOpaque){
                byte[] pixel=new byte[4];
                foreach(var (x,y) in new[]{(width-8,height-8),(width-8,height/2),(width/2,height-8)}){
                    raster.CopyPixels(new Int32Rect(x,y,1,1),pixel,4,0);
                    if(pixel[3]!=255||(pixel[0]|pixel[1]|pixel[2])==0)throw new InvalidOperationException("Expected full opaque non-black reference layout");
                }
            }
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(raster));using var fs=new FileStream(path,FileMode.CreateNew);encoder.Save(fs);
        }
        void ActualModal(bool yes,bool capture=false,bool revoke=false)
        {
            noteHostedConsent=null;bool inspected=false;Exception? failure=null;
            var operation=Dispatcher.BeginInvoke((Action)(()=>{
                StudioNoteConsentWindow? w=noteConsentWindow;
                try{
                    if(w==null||w.Owner!=this||new WindowInteropHelper(w).Handle==IntPtr.Zero||!w.IsVisible||!noteConfirmationOpen||!w.Refuse.IsDefault||!w.Refuse.IsCancel||w.Confirm.IsDefault)throw new InvalidOperationException("Actual default-refuse owner modal missing");
                    w.UpdateLayout();
                    static bool ContainsText(DependencyObject node,string value){
                        if(node is TextBlock t&&t.Text.Contains(value,StringComparison.Ordinal))return true;
                        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)if(ContainsText(VisualTreeHelper.GetChild(node,i),value))return true;return false;}
                    if(ContainsText(w.Surface,synthetic)||!ContainsText(w.Surface,"5 минут")||!ContainsText(w.Surface,"незашифрованная"))throw new InvalidOperationException("Invalid fixed privacy copy");
                    if(capture&&exportReference)SaveOwnSurface(w.Surface,Path.Combine(fixtureRoot,"130-note-modal-own.png"));inspected=true;
                    if(revoke){SetWallpaperSessionLocked(true);SetWallpaperSessionLocked(false);}
                    else Click(yes?w.Confirm:w.Refuse);
                }catch(Exception ex){failure=ex;}finally{if(w?.IsVisible==true)w.Close();}
            }),DispatcherPriority.ApplicationIdle);
            try{Click(DesktopNotePublish);}finally{if(operation.Status==DispatcherOperationStatus.Pending)operation.Abort();}
            if(failure!=null)throw new InvalidOperationException("Synthetic modal could not be verified.",failure);
            Require(inspected&&noteConsentWindow==null&&!noteConfirmationOpen,"actual single-use owned modal closed");
        }
        Canvas? noteClipHost=null;double originalRootWidth=StudioRoot.Width,originalRootHeight=StudioRoot.Height;
        try
        {
            // Detach only before the synthetic note is prepared. Never detach, retain or duplicate user text.
            if(exportReference){
                double clientW=StudioRoot.ActualWidth,clientH=StudioRoot.ActualHeight;noteClipHost=new Canvas{ClipToBounds=true};
                Content=null;noteClipHost.Children.Add(StudioRoot);Content=noteClipHost;Canvas.SetLeft(StudioRoot,0);Canvas.SetTop(StudioRoot,0);
                StudioRoot.Width=clientW;StudioRoot.Height=clientH;UpdateLayout();ResizeLayout();UpdateLayout();
            }
            Pane(BoardTab);Click(WidgetNotePrivacy);Pane(PrivacyTab);Click(DesktopNotePrepare);Click(DesktopNotePublish);
            Require(!File.Exists(file)&&DesktopNotePreview.Text.Length==0&&!DesktopNotePrepare.IsEnabled,"hidden note cannot preview or publish");
            Pane(BoardTab);Click(WidgetNotePrivacy);WidgetNote.Text="Unsaved synthetic draft";Pane(PrivacyTab);Click(DesktopNotePrepare);
            Require(!File.Exists(file)&&DesktopNotePreview.Text.Length==0,"draft never shared");
            Pane(BoardTab);WidgetNote.Text=synthetic;Pane(PrivacyTab);
            Click(DesktopNotePrepare);Require(DesktopNotePreviewFrame.IsVisible&&DesktopNotePreview.Text==synthetic&&!File.Exists(file),"explicit exact saved preview only");
            studioOptions=studioOptions with{English=true};ApplyStudioLanguage();
            Require(DesktopNotePreview.Text==synthetic&&!studioTranslationStates.TryGetValue(DesktopNotePreview,out _),"private preview unaffected by localization");
            studioOptions=options;ApplyStudioLanguage();
            Click(DesktopNoteCancel);
            Require(!File.Exists(file)&&DesktopNotePreview.Text.Length==0&&!DesktopNotePublish.IsEnabled,"explicit preview cancel writes nothing");
            Click(DesktopNotePrepare);
            var peer=UIElementAutomationPeer.CreatePeerForElement(DesktopNotePreview);
            noteHostedConsent=()=>false;Click(DesktopNotePublish);
            Require(!File.Exists(file)&&DesktopNotePreview.Text.Length==0&&!DesktopNotePublish.IsEnabled&&
                (peer?.GetName()??"")!=synthetic,"decline clears retained preview and peer");
            Click(DesktopNotePrepare);HomeNav.IsChecked=true;UpdateLayout();WidgetsNav.IsChecked=true;Pane(PrivacyTab);
            Require(DesktopNotePreview.Text.Length==0&&!DesktopNotePublish.IsEnabled,"navigation drops preview");
            Click(DesktopNotePrepare);noteHostedConsent=()=>{ SetWallpaperSessionLocked(true);SetWallpaperSessionLocked(false);return true; };Click(DesktopNotePublish);
            Require(!File.Exists(file)&&DesktopNotePreview.Text.Length==0,"lock during modal invalidates consent");
            Click(DesktopNotePrepare);noteHostedConsent=()=>{WidgetNote.Text="Changed synthetic draft";return true;};Click(DesktopNotePublish);
            Require(!File.Exists(file)&&DesktopNotePreview.Text.Length==0,"changed editor during modal denied");WidgetNote.Text=synthetic;
            Click(DesktopNotePrepare);noteHostedConsent=()=>{File.WriteAllText(DesktopWidgetFile,"[]");return true;};Click(DesktopNotePublish);
            Require(!File.Exists(file),"changed layout during modal denied");File.WriteAllBytes(DesktopWidgetFile,exact);
            Click(OpenAdvancedNotePreview);UpdateLayout();Require(noteReferenceOpen&&NoteReferenceInspector.IsVisible&&DesktopNotePreview.Text==""&&!File.Exists(file),"129 opens guidance only, no prepare or write");
            Click(DesktopNotePrepare);UpdateLayout();Require(DesktopNotePreviewFrame.IsVisible&&DesktopNotePreview.Text==synthetic,"129 existing exact private preview");PageScroll.ScrollToTop();UpdateLayout();
            if(exportReference){
                // One genuine native-client-sized render; an explicitly separate fixed-DIP unscaled layout for the exact reference size.
                void VisibleInFirstFold(FrameworkElement element)
                {
                    var r=element.TransformToAncestor(StudioRoot).TransformBounds(new Rect(element.RenderSize));
                    Require(element.IsVisible&&r.Width>0&&r.Height>0&&r.Left>=0&&r.Top>=0&&r.Right<=StudioRoot.ActualWidth+1&&r.Bottom<=StudioRoot.ActualHeight+1,"129 visible prepared section fully in viewport");
                }
                PageScroll.ScrollToTop();UpdateLayout();VisibleInFirstFold(DesktopNotePreview);
                SaveOwnSurface(StudioRoot,Path.Combine(fixtureRoot,"129-note-own.png"));double oldW=StudioRoot.Width,oldH=StudioRoot.Height;
                try{
                    StudioRoot.Width=1600;StudioRoot.Height=1000;UpdateLayout();ResizeLayout();LayoutNoteReference();PageScroll.ScrollToTop();UpdateLayout();
                    var unit=StudioRoot.TransformToAncestor(noteClipHost!);
                    var p0=unit.Transform(new Point(0,0));var p1=unit.Transform(new Point(1,1));
                    Require(Math.Abs(StudioRoot.ActualWidth-1600)<.01&&Math.Abs(StudioRoot.ActualHeight-1000)<.01&&Math.Abs(p1.X-p0.X-1)<.00001&&Math.Abs(p1.Y-p0.Y-1)<.00001&&PresentationSource.FromVisual(StudioRoot)==PresentationSource.FromVisual(this),"129 exact unscaled rooted layout");
                    VisibleInFirstFold(DesktopNotePreview);VisibleInFirstFold(NoteReferenceInspector);
                    Require(DesktopNotePreview.Text==synthetic&&notePreview!=null&&!File.Exists(file),"129 single explicit synthetic text in genuine prepared state");
                    SaveOwnSurface(StudioRoot,Path.Combine(fixtureRoot,"129-note-layout.png"),true);
                }
                finally{StudioRoot.Width=oldW;StudioRoot.Height=oldH;UpdateLayout();ResizeLayout();LayoutNoteReference();UpdateLayout();}
            }
            ActualModal(false,true);Require(!File.Exists(file)&&notePreview==null,"130 actual default-deny path writes nothing");
            Click(DesktopNotePrepare);ActualModal(false,revoke:true);Require(!File.Exists(file)&&notePreview==null,"130 real modal lock dismissed; unlock grants nothing");
            Click(DesktopNotePrepare);DesktopNotePreviewFrame.BringIntoView();UpdateLayout();CaptureWindow(Path.Combine(fixtureRoot,"studio-note-preview-synthetic.png"));
            ActualModal(true);noteHostedConsent=()=>true;
            Require(NoteSnapshotStore.ReadForLayout(exact).Data?.Text==synthetic&&DesktopNotePreview.Text.Length==0,"actual exact approved publication");
            byte[] published=File.ReadAllBytes(file);Click(DesktopNotePrepare);Click(DesktopNoteCancel);
            Require(File.ReadAllBytes(file).SequenceEqual(published),"cancel preserves already authorized snapshot");
            Pane(BoardTab);WidgetNote.Text="Edited after publishing";
            Require(NoteSnapshotStore.ReadForLayout(exact).Status==Nexora.Core.DesktopNoteStatus.Hidden,"editing revokes published snapshot");WidgetNote.Text=synthetic;
            Pane(PrivacyTab);Click(DesktopNotePrepare);Click(DesktopNotePublish);Pane(BoardTab);Click(WidgetNotePrivacy);
            Require(NoteSnapshotStore.ReadForLayout(exact).Status==Nexora.Core.DesktopNoteStatus.Hidden,"explicit privacy hide revokes snapshot");Click(WidgetNotePrivacy);Pane(PrivacyTab);
            Click(DesktopNotePrepare);Click(DesktopNotePublish);SaveDesktopWidgetLayout([]);SaveDesktopWidgetLayout(rows);
            Require(NoteSnapshotStore.ReadForLayout(exact).Status==Nexora.Core.DesktopNoteStatus.Hidden,"exact old layout cannot revive");
            Click(DesktopNotePrepare);Click(DesktopNotePublish);Click(DesktopNoteRevoke);
            Require(NoteSnapshotStore.ReadForLayout(exact).Status==Nexora.Core.DesktopNoteStatus.Hidden&&File.ReadAllBytes(file).SequenceEqual("disabled"u8.ToArray()),"explicit revoke replaces text payload");
            Require(File.ReadAllBytes(profile).SequenceEqual(preferences)&&File.ReadAllBytes(Path.Combine(fixtureRoot,"widgets","widget-board.json")).SequenceEqual(unchanged)&&
                desktopWidgets is null&&!DesktopWorkerWidgetSettings.HasMarker(fixtureRoot),"original note/profile untouched and no desktop activation");
        }
        finally {noteHostedQa=false;noteHostedConsent=oldConsent;studioOptions=options;DropDesktopNotePreview();NoteSnapshotStore.Revoke();RefreshDesktopNoteProtection();
            if(noteClipHost!=null){Content=null;noteClipHost.Children.Remove(StudioRoot);StudioRoot.Width=originalRootWidth;StudioRoot.Height=originalRootHeight;Content=StudioRoot;UpdateLayout();}
        }
        using var report=new FileStream(Path.Combine(fixtureRoot,"note-studio-result.json"),FileMode.CreateNew);
        JsonSerializer.Serialize(report,new{physical=false,commit=Environment.GetEnvironmentVariable("GITHUB_SHA"),checks,preview=true,defaultHidden=true,plainText=true,localConsent=true,actualOwnedModal=true,modalDefaultCancel=true,modalContainsPrivateText=false,syntheticReference=exportReference,
            editRevoke=true,hideRevoke=true,layoutRevoke=true,profileUntouched=true});
    }
}
