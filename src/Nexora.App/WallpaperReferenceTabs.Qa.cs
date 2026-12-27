using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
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
        async Task Shot(string name)
        {
            PageScroll.ScrollToTop();await Idle();
            Test(owned() && PresentationSource.FromVisual(StudioRoot)==PresentationSource.FromVisual(this) && StudioRoot.IsVisible,"owned frame "+name);
            CaptureStudioClient(Path.Combine(proof,name+".png"));
            var dpi=VisualTreeHelper.GetDpi(StudioRoot);
            if(!GetClientRect(hwnd,out var client)||!GetWindowRect(hwnd,out var window)||!IsWindowVisible(hwnd))throw new InvalidOperationException("Missing visible native client");
            var monitor=System.Windows.Forms.Screen.FromHandle(hwnd).Bounds;
            bool viewMatches=Math.Abs(StudioRoot.ActualWidth-requestedWidth)<0.51&&Math.Abs(StudioRoot.ActualHeight-requestedHeight)<0.51;
            frames.Add(new{name,requestedWidth,requestedHeight,viewportMatches=viewMatches,entireWindowOnMonitor=monitor.Contains(System.Drawing.Rectangle.FromLTRB(window.Left,window.Top,window.Right,window.Bottom)),nativeClientWidth=client.Right-client.Left,nativeClientHeight=client.Bottom-client.Top,width=StudioRoot.ActualWidth,height=StudioRoot.ActualHeight,pixelWidth=(int)Math.Ceiling(StudioRoot.ActualWidth*dpi.DpiScaleX),pixelHeight=(int)Math.Ceiling(StudioRoot.ActualHeight*dpi.DpiScaleY),dpiX=dpi.PixelsPerInchX,dpiY=dpi.PixelsPerInchY,referencePixelSizeMatch=viewMatches && Math.Abs(dpi.DpiScaleX-1)<0.001 && Math.Abs(dpi.DpiScaleY-1)<0.001});
        }
        await Viewport(1600,1296);Change(prefs with{Theme="Dark",Accent="#9D87FF",ReduceMotion=true});
        HomeNav.IsChecked=true;await Idle();await Shot("001_overview");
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
        for(int i=0;i<100 && wallpaperStudioCache.Count<6;i++)await Task.Delay(35);
        await Shot("003_wallpaper-collections");
        Click(OpenCollectionRename);CollectionRenameName.Text="Obsidian";Click(CommitCollectionRename);
        Test(CollectionRenameEditor.IsVisible && CollectionRenameError.Text.Length>0,"003 duplicate rename rejected");
        CollectionRenameName.Text="Aurora QA";Click(CommitCollectionRename);await Idle();
        Test(SelectedGalleryCollection=="Aurora QA" && CollectionTiles.Items.OfType<WallCollectionCard>().Any(x=>x.Name=="Aurora QA"),"003 rename round trip");
        Click(CollectionRemove);CancelCollectionEdit(this,new RoutedEventArgs());Test(SelectedGalleryCollection=="Aurora QA" && WallLibrary.List().Length==6,"003 cancel preserved membership");
        Click(CollectionRemove);CommitCollectionEdit(this,new RoutedEventArgs());Test(WallLibrary.List().Length==6 && CollectionTiles.Items.Count==5,"003 removal only unlinks membership");
        Click(AllMedia);GalleryCollection.SelectedIndex=0;await Idle();await Shot("002_wallpapers");
        Click(PlaylistTab);await Idle();Click(PlaylistNew);PlaylistName.Text="Вечерняя коллекция";PlaylistSeconds.Text="900";
        foreach(string title in titles.Take(4)){PlaylistMedia.SelectedItem=catalogItems.Single(x=>x.Title==title);Click(PlaylistAdd);}
        Test(playlistDraft.Count==4 && PlaylistItems.Items.OfType<PlaylistTile>().Select(x=>x.Order).SequenceEqual([1,2,3,4]),"004 four real ordered entries");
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
        await Viewport(720,720);Click(PlaylistTab);await Idle();
        Test(Grid.GetRow(PlaylistPlaybackCard)==1 && PlaylistStop.IsVisible,"004 narrow playback controls reflow instead of clipping");
        await Shot("004_compact");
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
        Test(!desktopAllowed && desktopWidgets==null && playlistRuns.Count==0,"no desktop attachment or hidden playback");
        File.WriteAllText(Path.Combine(proof,"result.json"),JsonSerializer.Serialize(new{commit=Environment.GetEnvironmentVariable("GITHUB_SHA"),
            nativeOwnedWindow=true,ownHwnd=new WindowInteropHelper(this).Handle.ToInt64(),capture="WPF RenderTargetBitmap of the live client of the visible owned HWND, no Viewbox, no root transform, no bitmap resize; not an OS screenshot",physical=false,desktopChanged=false,checks,frames}));
        }finally{SetWindowPos(hwnd,IntPtr.Zero,original.Left,original.Top,original.Right-original.Left,original.Bottom-original.Top,0x0014);}
    }
}
