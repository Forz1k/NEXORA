using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Nexora.Core;
using Forms=System.Windows.Forms;

namespace Nexora.App;

internal static class DesktopTaskProgressQa
{
    internal static void VerifyWorker(Window surface,string fixtureRoot)
    {
        string root=Path.Combine(fixtureRoot,"v38-task-progress-worker-fixture");
        if(Directory.Exists(root))throw new InvalidOperationException("Expected unused task fixture.");
        Directory.CreateDirectory(root);
        var display=Forms.Screen.FromHandle(new WindowInteropHelper(surface).Handle).DeviceName;
        DesktopWidgetPlacement[] rows=[new("tasks",display,0,0,80),new("tasks",display,100,100,100,Slot:1,Panel:1)];
        var bytes=DesktopTaskProgressStore.LayoutBytes(rows);
        var store=new DesktopTaskProgressStore(root);
        string layout=Path.Combine(root,DesktopWorkerWidgetSettings.Layout),marker=Path.Combine(root,DesktopWorkerWidgetSettings.Marker);
        File.WriteAllBytes(layout,bytes);DesktopWorkerWidgetSettings.Save(root,bytes);
        var originalMarker=File.ReadAllBytes(marker);
        long utc=1_780_000_000_000,tick=10_000;int creates=0,reads=0,quiet=0;long stableWrites=0,extraSensorRequests=0;
        DesktopWidgetHost? renderer=null;IntPtr[] finalHandles=[];
        void Require(bool ok,string step){if(!ok)throw new InvalidOperationException("Task progress worker QA: "+step);}
        using(var worker=new DesktopWorkerWidgets(root,(positions,retired)=>{
            creates++;
            return renderer=DesktopWidgetHost.CreateOwnedQaHost(surface,positions,retired,clock:()=>tick,
                taskReader:()=>store.ReadForLayout(bytes),utcClock:()=>utc);
        }))
        {
            Require(worker.ApplyConfigured()&&renderer is not null,"configured exact owned worker");
            var first=renderer!;
            quiet=first.VerifyTaskProgressLabels(surface,"—","Нет снимка · Studio");
            Require(quiet==DesktopWidgetTickPolicy.QuietMs&&first.TaskProgressReadCount==1,"quiet cadence");
            store.Publish(bytes,2,6,utc,tick);utc+=4999;tick+=4999;first.TickOwnedMonthQa(surface);
            first.VerifyTaskProgressLabels(surface,"—","Нет снимка · Studio");
            Require(first.TaskProgressReadCount==1,"no new per-tick read");
            utc++;tick++;first.TickOwnedMonthQa(surface);first.VerifyTaskProgressLabels(surface,"2 / 6","Снимок ");
            var baseline=first.ReadCost();
            for(int i=0;i<20;i++)first.TickOwnedMonthQa(surface);
            var stable=first.ReadCost();
            stableWrites=stable.LabelWrites-baseline.LabelWrites;extraSensorRequests=stable.SharedSystemRequests+stable.GpuRequests+stable.NetworkRequests;
            Require(first.TaskProgressReadCount==2&&stable.LabelWrites==baseline.LabelWrites&&stable.SharedSystemRequests==0&&
                stable.GpuRequests==0&&stable.NetworkRequests==0&&!Directory.Exists(Path.Combine(root,"widgets")),"no extra sensors or board access");
            store.Revoke();utc+=5000;tick+=5000;first.TickOwnedMonthQa(surface);
            first.VerifyTaskProgressLabels(surface,"—","Нет снимка · Studio");
            store.Publish(bytes,4,6,utc,tick);utc+=5000;tick+=5000;first.TickOwnedMonthQa(surface);
            first.VerifyTaskProgressLabels(surface,"4 / 6","Снимок ");
            utc+=295000;tick+=295000;first.TickOwnedMonthQa(surface);
            first.VerifyTaskProgressLabels(surface,"—","Снимок устарел");
            reads=first.TaskProgressReadCount;var handles=first.ReadOwnedMonthHandles(surface);
            worker.SetGaming(true);worker.SetHeld(true);worker.SetGaming(false);
            Require(!worker.Attached&&first.VerifiedChildren()==0&&DesktopWidgetHost.OwnedMonthHandlesGone(handles)&&!worker.ApplyConfigured(),"held children removed");
            worker.SetHeld(false);Require(worker.Attached&&creates==2&&renderer is not null&&!ReferenceEquals(renderer,first),"fresh reattach");
            renderer!.VerifyTaskProgressLabels(surface,"—","Снимок устарел");finalHandles=renderer.ReadOwnedMonthHandles(surface);
            Require(originalMarker.SequenceEqual(File.ReadAllBytes(marker))&&bytes.SequenceEqual(File.ReadAllBytes(layout))&&
                !DesktopWidgetHost.QaLayoutKinds([new("clock",display,0,0),new("cpu",display,0,20),new("ram",display,0,40),new("gpu",display,0,60),new("tasks",display,0,80)]),"worker read-only and old physical gate unchanged");
        }
        Require(renderer?.VerifiedChildren()==0&&DesktopWidgetHost.OwnedMonthHandlesGone(finalHandles),"worker disposal");
        using var report=new FileStream(Path.Combine(fixtureRoot,"task-progress-worker-result.json"),FileMode.CreateNew);
        JsonSerializer.Serialize(report,new{physical=false,buildCommit=Environment.GetEnvironmentVariable("GITHUB_SHA"),actualChildren=2,quietMs=quiet,
            observations=reads,stableWrites,extraSensorRequests,revocation=true,expiry=true,held=true,restored=true,disposed=true,workerReadOnly=true});
    }
}
internal sealed partial class DesktopWidgetHost
{
    internal int TaskProgressReadCount=>taskProgress?.Reads??0;
    internal int VerifyTaskProgressLabels(Window surface,string value,string detailPrefix)
    {
        RequireOwnedMonthQa(surface);
        var taskLabels=labels.Where(x=>x.Kind=="tasks").ToArray();
        if(taskLabels.Length!=2||sources.Count!=2||VerifiedChildren()!=2||
            taskLabels.Any(x=>x.Value.Text!=value||!x.Detail.Text.StartsWith(detailPrefix,StringComparison.Ordinal)))
            throw new InvalidOperationException("Owned task progress visual text or native child flags differ.");
        foreach(var source in sources)
        {
            (source.RootVisual as FrameworkElement)?.UpdateLayout();
            if(!IsWindowVisible(source.Handle)||source.RootVisual is not Border card||card.ActualWidth<=0||card.ActualHeight<=0)
                throw new InvalidOperationException("Task card did not render inside owned visible child.");
        }
        return (int)timer.Interval.TotalMilliseconds;
    }
}

public partial class MainWindow
{
    internal void VerifyTaskProgressHosted(string fixtureRoot,Func<bool> guard)
    {
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true"||Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted"||
            Environment.GetEnvironmentVariable("RUNNER_OS")!="Windows"||safeMode||readOnly||desktopAllowed||desktopWidgetsReady||desktopWidgets is not null||
            !guard()||!string.Equals(Path.GetFullPath(fixtureRoot),store.DirectoryPath,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Expected existing isolated hosted board fixture.");
        void Require(bool ok,string step){if(!guard()||!ok)throw new InvalidOperationException("Task progress Studio QA: "+step);}
        void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WidgetsNav.IsChecked=true;widgetNoteOpened=false;OpenWidgets();Click(EditorTab);UpdateLayout();
        Require(ChecklistAvailable&&ChecklistTile?.Checklist is not null&&!File.Exists(DesktopWidgetFile),"reloaded synthetic checklist");
        var list=ChecklistTile!.Checklist!;var before=File.ReadAllBytes(Path.Combine(fixtureRoot,"widgets","widget-board.json"));
        var data=new DesktopTaskProgressStore(fixtureRoot);var file=Path.Combine(fixtureRoot,DesktopTaskProgressStore.FileName);
        Require(!File.Exists(file),"nothing published implicitly");
        WidgetMapEditor.IsExpanded=true;foreach(var row in mapRows)row.Enabled.IsChecked=false;
        var entry=mapRows.Single(r=>r.Key=="tasks");
        WidgetMapTarget.SelectedItem=entry;entry.Enabled.IsChecked=true;
        RenderWidgetMap();UpdateLayout();
        var rows=DesktopWidgetDraft();
        Require(rows is [{Kind:"tasks"}]&&WidgetMap.Children.OfType<Border>().Single().Child is DraftWidgetView draft&&draft.Value.Text=="—"&&
            !DesktopWidgetApply.IsEnabled&&!File.Exists(DesktopWidgetFile)&&!File.Exists(file),"actual draft, no data or desktop side effect");
        WidgetMapEditor.BringIntoView();UpdateLayout();CaptureWindow(Path.Combine(fixtureRoot,"studio-task-progress-synthetic.png"));
        // Directly call the actual guarded local layout publication, not the disabled real-desktop Apply.
        LoadDesktopWidgetLayout();SaveDesktopWidgetLayout(rows);
        byte[] exact=File.ReadAllBytes(DesktopWidgetFile);
        var oldConsent=taskProgressHostedConsent;
        try
        {
            Click(PrivacyTab);UpdateLayout();Require(TaskProgressPublish.IsVisible&&TaskProgressRevoke.IsVisible&&!BoardContent.IsVisible,"visible scoped privacy controls");
            taskProgressHostedConsent=()=>false;Click(TaskProgressPublish);Require(!File.Exists(file),"declined sharing");
            taskProgressHostedConsent=()=>{
                SetWallpaperSessionLocked(true);SetWallpaperSessionLocked(false);return true;
            };
            Click(TaskProgressPublish);Require(!File.Exists(file),"consent invalidated by a session hold");
            taskProgressHostedConsent=()=>true;Click(TaskProgressPublish);
            Require(data.ReadForLayout(exact).Data is {} s&&s.Total==list.Items.Count&&s.Completed==list.Items.Count(t=>t.Completed)&&
                !File.ReadAllText(file).Contains("External",StringComparison.Ordinal)&&before.SequenceEqual(File.ReadAllBytes(Path.Combine(fixtureRoot,"widgets","widget-board.json"))),"only confirmed counts, original task data unchanged");
            SaveDesktopWidgetLayout([]);SaveDesktopWidgetLayout(rows);
            Require(exact.SequenceEqual(File.ReadAllBytes(DesktopWidgetFile))&&data.ReadForLayout(exact).Status==TaskProgressStatus.Missing,"old exact layout cannot revive snapshot");
            Click(TaskProgressPublish);Require(data.ReadForLayout(exact).Status==TaskProgressStatus.Snapshot,"explicit republish");
            Click(TaskProgressRevoke);Require(data.ReadForLayout(exact).Status==TaskProgressStatus.Missing,"explicit revoke");
            Require(desktopWidgets is null&&!desktopWidgetsReady&&!DesktopWorkerWidgetSettings.HasMarker(fixtureRoot),"no real worker activation");
        }
        finally {taskProgressHostedConsent=oldConsent;entry.Enabled.IsChecked=false;data.Revoke();File.Delete(DesktopWidgetFile);LoadDesktopWidgetLayout();}
        DesktopTaskProgressQa.VerifyWorker(this,fixtureRoot);
    }
}
