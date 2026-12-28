using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Nexora.Core;
using Forms=System.Windows.Forms;

namespace Nexora.App;

internal static class DesktopPhotoQa
{
    internal static void VerifyWorker(Window surface,string fixtureRoot,WallpaperPng png)
    {
        string root=Path.Combine(fixtureRoot,"v40-photo-worker-fixture");
        if(Directory.Exists(root))throw new InvalidOperationException("Photo fixture occupied.");
        Directory.CreateDirectory(root);
        var display=Forms.Screen.FromHandle(new WindowInteropHelper(surface).Handle).DeviceName;
        DesktopWidgetPlacement[] rows=[new("photo",display,0,0,80),new("photo",display,100,100,100,Slot:1,Panel:1)];
        byte[] bytes=DesktopTaskProgressStore.LayoutBytes(rows);
        var store=new DesktopPhotoStore(root);
        var referenceBitmap=MainWindow.DecodeWallpaper(png,original:true);
        int referenceStride=checked(referenceBitmap.PixelWidth*4);
        var referencePixels=new byte[referenceStride*referenceBitmap.PixelHeight];
        new FormatConvertedBitmap(referenceBitmap,PixelFormats.Bgra32,null,0).CopyPixels(referencePixels,referenceStride,0);
        string layout=Path.Combine(root,DesktopWorkerWidgetSettings.Layout);
        File.WriteAllBytes(layout,bytes);
        long tick=1000;int creates=0,loads=0,checks=0,quiet=0;
        DesktopWidgetHost? renderer=null;IntPtr[] finalHandles=[];
        void Require(bool ok,string step){if(!ok)throw new InvalidOperationException("Photo worker QA: "+step);}
        using(var worker=new DesktopWorkerWidgets(root,(positions,retired)=>{
            creates++;
            return renderer=DesktopWidgetHost.CreateOwnedQaHost(surface,positions,retired,clock:()=>tick,
                photoSource:DesktopPhotoBinding.Create(root,positions));
        }))
        {
            Require(!worker.ApplyConfigured()&&creates==0,"no implicit worker opt-in");
            DesktopWorkerWidgetSettings.Save(root,bytes);store.Publish(bytes,png);
            Require(worker.ApplyConfigured()&&renderer is not null,"actual owned worker attach");
            var first=renderer!;
            quiet=first.VerifyPhotoCards(surface,png,referencePixels);
            Require(first.PhotoLoads==1&&first.PhotoHeaderChecks==1&&quiet==DesktopWidgetTickPolicy.QuietMs,"one normalized load, quiet board");
            var children=first.ReadOwnedMonthHandles(surface);
            tick+=4999;first.TickOwnedMonthQa(surface);
            Require(first.PhotoLoads==1&&first.PhotoHeaderChecks==1,"no new selected image load on tick");
            tick++;first.TickOwnedMonthQa(surface);
            Require(first.PhotoLoads==1&&first.PhotoHeaderChecks==2,"header check only");
            var stable=first.ReadCost();
            Require(stable.SharedSystemRequests==0&&stable.GpuRequests==0&&stable.NetworkRequests==0,"no extra sensors");
            store.Publish(bytes,png);tick+=5000;first.TickOwnedMonthQa(surface);
            first.VerifyPhotoCards(surface,null);Require(first.PhotoLoads==1,"new epoch clears, no automatic decode");
            Require(worker.ApplyConfigured()&&ReferenceEquals(renderer,first)&&first.PhotoLoads==2&&
                first.ReadOwnedMonthHandles(surface).SequenceEqual(children),"reload without duplicate children");
            first.VerifyPhotoCards(surface,png,referencePixels);
            store.Revoke();tick+=5000;first.TickOwnedMonthQa(surface);first.VerifyPhotoCards(surface,null);
            Require(first.PhotoLoads==2,"revoke clears cached pixels without decode");
            checks=first.PhotoHeaderChecks;tick+=5000;first.TickOwnedMonthQa(surface);
            Require(first.PhotoHeaderChecks==checks,"no polling absent photo");
            store.Publish(bytes,png);Require(worker.ApplyConfigured(),"explicit re-publish reload");first.VerifyPhotoCards(surface,png,referencePixels);
            string file=Path.Combine(root,DesktopPhotoStore.FileName);
            byte[] damaged=File.ReadAllBytes(file);damaged[^1]^=1;File.WriteAllBytes(file,damaged);
            Require(worker.ApplyConfigured(),"corrupt snapshot does not discard other layout");first.VerifyPhotoCards(surface,null);
            store.Publish(bytes,png);worker.ApplyConfigured();first.VerifyPhotoCards(surface,png,referencePixels);
            File.WriteAllBytes(layout,"[]"u8.ToArray());tick+=5000;first.TickOwnedMonthQa(surface);first.VerifyPhotoCards(surface,null);
            File.WriteAllBytes(layout,bytes);tick+=5000;first.TickOwnedMonthQa(surface);first.VerifyPhotoCards(surface,null);
            store.Publish(bytes,png);worker.ApplyConfigured();first.VerifyPhotoCards(surface,png,referencePixels);
            loads=first.PhotoLoads;checks=first.PhotoHeaderChecks;var heldCards=first.ReadOwnedPhotoCards(surface);
            worker.SetGaming(true);worker.SetHeld(true);worker.SetGaming(false);
            Require(!worker.Attached&&first.VerifiedChildren()==0&&DesktopWidgetHost.OwnedMonthHandlesGone(children)&&first.NoRetainedPhotos()&&heldCards.All(c=>c.Photo.Source is null)&&!worker.ApplyConfigured(),"protected disposal");
            worker.SetHeld(false);Require(worker.Attached&&renderer is not null&&creates==2&&renderer.PhotoLoads==1,"fresh attach one decode");
            renderer!.VerifyPhotoCards(surface,png,referencePixels);finalHandles=renderer.ReadOwnedMonthHandles(surface);
            Require(!DesktopWidgetHost.QaLayoutKinds([new("clock",display,0,0),new("cpu",display,0,20),new("ram",display,0,40),new("gpu",display,0,60),new("photo",display,0,80)]),"old physical gate not widened");
        }
        Require(renderer?.VerifiedChildren()==0&&renderer.NoRetainedPhotos()&&DesktopWidgetHost.OwnedMonthHandlesGone(finalHandles),"worker cleanup");
        using var report=new FileStream(Path.Combine(fixtureRoot,"photo-worker-result.json"),FileMode.CreateNew);
        JsonSerializer.Serialize(report,new{physical=false,buildCommit=Environment.GetEnvironmentVariable("GITHUB_SHA"),actualChildren=2,
            quietMs=quiet,loads,headerChecks=checks,noDecodeOnTick=true,explicitReload=true,revocation=true,corrupt=true,layoutChange=true,holds=true,disposed=true,sharedFrozenBitmap=true});
    }
}
internal sealed partial class DesktopWidgetHost
{
    internal bool NoRetainedPhotos()=>photoStamp is null&&photoCards.All(c=>c.Photo.Source is null);
    internal DesktopPhotoCard[] ReadOwnedPhotoCards(Window surface){RequireOwnedMonthQa(surface);return photoCards.ToArray();}
    internal int VerifyPhotoCards(Window surface,WallpaperPng? expected,byte[]? reference=null)
    {
        RequireOwnedMonthQa(surface);
        if(photoCards.Count!=2||sources.Count!=2||VerifiedChildren()!=2)throw new InvalidOperationException("Owned photo child count.");
        foreach(var source in sources)
        {
            (source.RootVisual as FrameworkElement)?.UpdateLayout();
            if(!IsWindowVisible(source.Handle)||source.RootVisual is not DesktopPhotoCard card||card.ActualWidth<=0||card.ActualHeight<=0)
                throw new InvalidOperationException("Photo card has no real visible owned layout.");
        }
        if(expected is null)
        {
            if(photoCards.Any(c=>c.Photo.Source is not null||c.Status.Visibility!=Visibility.Visible))
                throw new InvalidOperationException("Private bitmap retained after revoke or missing snapshot.");
        }
        else
        {
            if(photoCards[0].Photo.Source is not BitmapSource bitmap||!bitmap.IsFrozen||bitmap.PixelWidth!=expected.Width||bitmap.PixelHeight!=expected.Height||
                photoCards.Any(c=>!ReferenceEquals(c.Photo.Source,bitmap)||c.Status.Visibility!=Visibility.Collapsed))
                throw new InvalidOperationException("Actual WPF children did not share the verified bounded frozen photo.");
            // Real decoded pixels must match the prepared local PNG, not a placeholder.
            int stride=checked(bitmap.PixelWidth*4);var observed=new byte[stride*bitmap.PixelHeight];
            new FormatConvertedBitmap(bitmap,PixelFormats.Bgra32,null,0).CopyPixels(observed,stride,0);
            if(reference is null||!observed.SequenceEqual(reference))throw new InvalidOperationException("Photo pixels are not the approved copy.");
        }
        return (int)timer.Interval.TotalMilliseconds;
    }
}

public partial class MainWindow
{
    internal async Task VerifyDesktopPhotoHostedAsync(string fixtureRoot,Func<bool> guard)
    {
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true"||Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted"||
            Environment.GetEnvironmentVariable("RUNNER_OS")!="Windows"||safeMode||readOnly||desktopAllowed||desktopWidgetsReady||desktopWidgets is not null||
            !guard()||!string.Equals(Path.GetFullPath(fixtureRoot),store.DirectoryPath,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Expected isolated hosted photo fixture.");
        void Require(bool ok,string step){if(!ok||!guard())throw new InvalidOperationException("Photo Studio QA: "+step);}
        void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WidgetsNav.IsChecked=true;Click(EditorTab);UpdateLayout();
        Require(PhotoUiAvailable&&!File.Exists(DesktopWidgetFile),"inactive editor");
        var chooser=CreateDesktopPhotoDialog();
        Require(!chooser.AddToRecent&&!chooser.DereferenceLinks&&!chooser.Multiselect&&chooser.CheckFileExists&&chooser.CheckPathExists,
            "actual chooser suppresses Recent Documents and shortcut dereference");
        var data=new DesktopPhotoStore(fixtureRoot);string active=Path.Combine(fixtureRoot,DesktopPhotoStore.FileName);
        Require(!File.Exists(active)&&DesktopPhotoPreview.Source is null,"no automatic display");
        WidgetMapEditor.IsExpanded=true;foreach(var row in mapRows)row.Enabled.IsChecked=false;
        var entry=mapRows.Single(r=>r.Key=="photo");WidgetMapTarget.SelectedItem=entry;entry.Enabled.IsChecked=true;
        RenderWidgetMap();UpdateLayout();var rows=DesktopWidgetDraft();
        Require(rows is [{Kind:"photo"}]&&!DesktopWidgetApply.IsEnabled&&WidgetMap.Children.OfType<Border>().Single().Child is DraftWidgetView draft&&draft.Value.Text=="—"&&!File.Exists(active),"isolated map card");
        LoadDesktopWidgetLayout();SaveDesktopWidgetLayout(rows);byte[] exact=File.ReadAllBytes(DesktopWidgetFile);
        var path=Path.Combine(fixtureRoot,"synthetic-photo-source.png");
        const int width=640,height=360;byte[] pixels=new byte[width*height*4];
        for(int y=0;y<height;y++)for(int x=0;x<width;x++){int i=(y*width+x)*4;pixels[i]=(byte)(x%256);pixels[i+1]=(byte)(y%256);pixels[i+2]=180;pixels[i+3]=255;}
        var source=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,pixels,width*4);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(source,null,null,null));
        using(var file=new FileStream(path,FileMode.CreateNew))encoder.Save(file);
        byte[] original=File.ReadAllBytes(path);
        string bad=Path.Combine(fixtureRoot,"invalid-photo.png");File.WriteAllText(bad,"not a PNG");
        var oldPicker=photoHostedPicker;var oldConsent=photoHostedPublishConsent;
        async Task Select(string? selected)
        {
            photoHostedPicker=()=>selected;Click(DesktopPhotoChoose);
            var sw=Stopwatch.StartNew();
            while(photoDecode is not null&&sw.ElapsedMilliseconds<8000)await Task.Delay(20);
            Require(photoDecode is null,"bounded explicit photo preparation");
        }
        try
        {
            Click(PrivacyTab);UpdateLayout();Require(DesktopPhotoChoose.IsVisible&&!BoardContent.IsVisible,"scope is the visible privacy pane");
            await Select(null);Require(photoDraft is null&&!File.Exists(active),"picker cancellation");
            await Select(bad);Require(photoDraft is null&&DesktopPhotoPreview.Source is null&&!File.Exists(active),"invalid source");
            await Select(path);
            Require(photoDraft is {Png.Width:512}&&DesktopPhotoPreview.Source is BitmapSource&&DesktopPhotoPreview.IsVisible&&
                !File.Exists(active)&&original.SequenceEqual(File.ReadAllBytes(path)),"real WIC normalization/preview, original untouched");
            var normalized=photoDraft!.Png;
            DesktopPhotoPreview.BringIntoView();UpdateLayout();CaptureWindow(Path.Combine(fixtureRoot,"studio-photo-synthetic.png"));
            photoHostedPublishConsent=()=>false;Click(DesktopPhotoPublish);Require(!File.Exists(active),"declined publication");
            photoHostedPublishConsent=()=>{SetWallpaperSessionLocked(true);SetWallpaperSessionLocked(false);return true;};
            Click(DesktopPhotoPublish);Require(photoDraft is null&&DesktopPhotoPreview.Source is null&&!File.Exists(active),"held private draft invalidated");
            await Select(path);photoHostedPublishConsent=()=>true;Click(DesktopPhotoPublish);
            Require(data.Load(exact) is {} published&&published.Png.Bytes.SequenceEqual(normalized.Bytes)&&photoDraft is null&&
                DesktopPhotoPreview.Source is null&&original.SequenceEqual(File.ReadAllBytes(path)),"confirmed normalized local copy, no retained preview");
            SaveDesktopWidgetLayout([]);SaveDesktopWidgetLayout(rows);
            Require(exact.SequenceEqual(File.ReadAllBytes(DesktopWidgetFile))&&data.Load(exact)==null,"exact old layout cannot revive photo");
            await Select(path);HomeNav.IsChecked=true;UpdateLayout();Require(DesktopPhotoPreview.Source is null&&photoDraft is null,"navigation clears private preview");
            WidgetsNav.IsChecked=true;Click(PrivacyTab);UpdateLayout();await Select(path);Click(DesktopPhotoPublish);Require(data.Load(exact)!=null,"explicit second publication");
            Click(DesktopPhotoClear);Require(data.Load(exact)==null&&File.ReadAllBytes(active).SequenceEqual("disabled"u8.ToArray())&&
                original.SequenceEqual(File.ReadAllBytes(path))&&desktopWidgets is null&&!DesktopWorkerWidgetSettings.HasMarker(fixtureRoot),"clear only owned copy, no real activation");
            DesktopPhotoQa.VerifyWorker(this,fixtureRoot,normalized);
        }
        finally{photoHostedPicker=oldPicker;photoHostedPublishConsent=oldConsent;DropPhotoDraft();entry.Enabled.IsChecked=false;data.Revoke();File.Delete(DesktopWidgetFile);LoadDesktopWidgetLayout();}
    }
}
