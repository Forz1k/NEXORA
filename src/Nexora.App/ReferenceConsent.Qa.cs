using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    // Invoked only after VerifyReferenceTabsAsync has established an empty isolated branch fixture.
    // Never call a Windows restore adapter or elevate desktop authority to make this fixture pass.
    private async Task VerifyReferenceConsentWindowsAsync(string root,string proof,Func<bool> owned,Action<bool,string> check)
    {
        if(!owned()||desktopAllowed||desktopWidgets!=null||new WindowInteropHelper(this).Handle==IntPtr.Zero||
            !StringComparer.OrdinalIgnoreCase.Equals(Path.GetFullPath(root),store.DirectoryPath)||
            !StringComparer.OrdinalIgnoreCase.Equals(proof,Path.Combine(root,"views"))||Environment.GetEnvironmentVariable("GITHUB_REF")!="refs/heads/design/liquid-reference-rc")throw new InvalidOperationException("Consent fixture scope");
        static void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Task Idle()=>Dispatcher.InvokeAsync(()=>UpdateLayout(),DispatcherPriority.ApplicationIdle).Task;
        static bool TextContains(DependencyObject node,string value){if(node is TextBlock t&&t.Text.Contains(value,StringComparison.Ordinal))return true;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)if(TextContains(VisualTreeHelper.GetChild(node,i),value))return true;return false;}
        void Modal(Action open,Func<StudioNoteConsentWindow?> find,Action<StudioNoteConsentWindow> answer,string content,string? safeFile=null)
        {
            Exception? failure=null;bool inspected=false;
            var op=Dispatcher.BeginInvoke((Action)(()=>{var d=find();try{
                if(!owned()||d?.Owner!=this||new WindowInteropHelper(d).Handle==IntPtr.Zero||!d.IsVisible||!d.Refuse.IsDefault||!d.Refuse.IsCancel||d.Confirm.IsDefault||
                    !TextContains(d.Surface,content)||TextContains(d.Surface,"PRIVATE_TASK_SHOULD_NOT_APPEAR"))throw new InvalidOperationException("Scope or default refusal");
                d.UpdateLayout();if(safeFile!=null){if(safeFile is not ("108-restore-dialog-only.png" or "109-remove-copy-own.png" or "112-task-counts-own.png"))throw new InvalidOperationException("Unlisted view");
                    var dpi=VisualTreeHelper.GetDpi(d.Surface);int w=(int)Math.Ceiling(d.Surface.ActualWidth*dpi.DpiScaleX),h=(int)Math.Ceiling(d.Surface.ActualHeight*dpi.DpiScaleY);
                    if(safeFile=="112-task-counts-own.png"&&!TextContains(d.Surface,"до отзыва или замены"))throw new InvalidOperationException("Missing snapshot retention disclosure");
                    if(w is <120 or >1800||h is <100 or >1600)throw new InvalidOperationException("Unexpected dialog size");
                    var raster=new RenderTargetBitmap(w,h,dpi.PixelsPerInchX,dpi.PixelsPerInchY,PixelFormats.Pbgra32);raster.Render(d.Surface);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(raster));
                    using var file=new FileStream(Path.Combine(proof,safeFile),FileMode.CreateNew);encoder.Save(file);}
                inspected=true;answer(d);
            }catch(Exception e){failure=e;}finally{if(d?.IsVisible==true)d.Close();}}),DispatcherPriority.ApplicationIdle);
            try{open();}finally{if(op.Status==DispatcherOperationStatus.Pending)op.Abort();}
            if(failure!=null)throw new InvalidOperationException("Scoped dialog verification",failure);
            check(inspected&&referenceOperationDialog==null,"real owned default-refuse dialog: "+content);
        }
        static void Escape(Window d)=>d.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(d),Environment.TickCount,Key.Escape){RoutedEvent=Keyboard.PreviewKeyDownEvent});
        // 108 verifies the real modal template only. The actual Restore button must stay guarded in hosted mode.
        check(!StaticWallpaperContext&&DesktopUndo.Read()==null,"108 actual restore denied without a verified desktop and undo record");
        StudioNoteConsentWindow? illustration=null;bool accepted=false;
        Modal(()=>{illustration=new(this,()=>false,TranslateStudio,StudioConsentKind.RestoreStaticWallpaper);accepted=illustration.ShowDialog()==true;},()=>illustration,Escape,"сохранённый снимок одного экрана","108-restore-dialog-only.png");
        check(!accepted&&DesktopUndo.Read()==null&&!StaticWallpaperContext,"108 Escape, UI-only, no OS desktop access or journal");
        // 109 goes through the real visible Remove handler. Exact source survives decline, lock and confirmed removal.
        WallpaperNav.IsChecked=true;Click(AllMedia);LegacyMedia.IsExpanded=true;await Idle();var entry=WallLibrary.List().Single(x=>x.Title=="Synthetic copper tile");
        string source=Path.Combine(root,"Synthetic copper tile.png");var bytes=File.ReadAllBytes(source);ReloadWallpapers(entry);await Idle();
        check(Equals(WallpaperList.SelectedItem,entry)&&WallpaperRemove.IsVisible&&WallpaperRemove.IsEnabled,"109 actual managed fixture selected");
        Modal(()=>Click(WallpaperRemove),()=>referenceOperationDialog,Escape,"Synthetic copper tile","109-remove-copy-own.png");
        check(WallLibrary.List().Contains(entry)&&bytes.SequenceEqual(File.ReadAllBytes(source)),"109 Escape leaves managed and original copies intact");
        Modal(()=>Click(WallpaperRemove),()=>referenceOperationDialog,_=>{SetWallpaperSessionLocked(true);SetWallpaperSessionLocked(false);},"Synthetic copper tile");
        check(WallLibrary.List().Contains(entry)&&bytes.SequenceEqual(File.ReadAllBytes(source)),"109 lock roundtrip revoked without removing anything");
        Modal(()=>Click(WallpaperRemove),()=>referenceOperationDialog,d=>Click(d.Confirm),"Synthetic copper tile");
        check(!WallLibrary.List().Contains(entry)&&bytes.SequenceEqual(File.ReadAllBytes(source)),"109 Yes removed only isolated managed PNG, not its original");
        // 112 uses the actual checklist save / publish / revoke flow, with the original title confined to an owned synthetic fixture.
        WidgetsNav.IsChecked=true;Click(BoardTab);await Idle();if(ChecklistTile==null)Click(AddChecklistWidget);
        if(!checklistRevealed)Click(ChecklistPrivacy);ChecklistInput.Text="PRIVATE_TASK_SHOULD_NOT_APPEAR";Click(ChecklistAdd);
        var list=ChecklistTile?.Checklist??throw new InvalidOperationException("No owned checklist");check(list.Items.Any(t=>t.Text=="PRIVATE_TASK_SHOULD_NOT_APPEAR"),"112 original title present only inside isolated board");
        Click(PrivacyTab);await Idle();check(!File.Exists(DesktopWidgetFile)&&!desktopAllowed,"112 isolated layout has no real worker");
        LoadDesktopWidgetLayout();SaveDesktopWidgetLayout([new("tasks","Synthetic display",0,0)]);var exact=File.ReadAllBytes(DesktopWidgetFile);
        var data=new DesktopTaskProgressStore(root);string marker=Path.Combine(root,DesktopTaskProgressStore.FileName);string count=$"{list.Items.Count(t=>t.Completed)} / {list.Items.Count}";
        check(TaskProgressPublish.IsVisible&&TaskProgressPublish.IsEnabled&&!File.Exists(marker),"112 real action, no publication on page entry");
        Modal(()=>Click(TaskProgressPublish),()=>referenceOperationDialog,Escape,count,"112-task-counts-own.png");check(!File.Exists(marker),"112 Escape did not publish");
        Modal(()=>Click(TaskProgressPublish),()=>referenceOperationDialog,_=>{SetWallpaperSessionLocked(true);SetWallpaperSessionLocked(false);},count);check(!File.Exists(marker),"112 lock roundtrip did not grant");
        Modal(()=>Click(TaskProgressPublish),()=>referenceOperationDialog,d=>Click(d.Confirm),count);
        check(data.ReadForLayout(exact).Data is {} actual&&actual.Total==list.Items.Count&&actual.Completed==list.Items.Count(t=>t.Completed)&&!File.ReadAllText(marker).Contains("PRIVATE_TASK_SHOULD_NOT_APPEAR",StringComparison.Ordinal),"112 Yes wrote only counters, no task title");
        Click(TaskProgressRevoke);check(data.ReadForLayout(exact).Status==TaskProgressStatus.Missing&&desktopWidgets==null&&!DesktopWorkerWidgetSettings.HasMarker(root),"112 revoked; worker never activated");
    }
}
