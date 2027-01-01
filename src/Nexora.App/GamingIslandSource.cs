using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Nexora.Core;

namespace Nexora.App;
public partial class MainWindow
{
    private readonly CheckBox shareHubIsland=new(){Content="Передавать игровой контекст в свой остров"};
    private readonly TextBlock shareHubState=new(){TextWrapping=TextWrapping.Wrap};
    private GamingWriteLink? hubLink;
    private void InstallGamingIslandSource(StackPanel panel)
    {
        shareHubIsland.SetResourceReference(StyleProperty,"StudioSettingSwitchRow");
        panel.Children.Add(shareHubIsland);panel.Children.Add(shareHubState);
        shareHubIsland.IsEnabled=CanEditGames && NamedRuntimePilot.HasIslandPortableAnchor;
        shareHubIsland.Click+=(_,_)=>PublishGamingIslandContext();
        Closed+=(_,_)=>{hubLink?.Dispose();hubLink=null;};
        PublishGamingIslandContext();
    }
    private void PublishGamingIslandContext()
    {
        var link=hubLink;
        // Live FPS uses only a separate opted-in callback, never a post-capture receipt, sensor, or estimated FPS.
        var active=activeHub.Where(s=>s.Focus==GameFocusState.Foreground && s.MatchedExecutable!=null).Take(2).ToArray();
        bool allow=CanEditGames && !gameWindowClosed && shareHubIsland.IsChecked==true && !hubHistoryDamaged;
        long age=active.Length==1 ? (long)Stopwatch.GetElapsedTime(active[0].LastConfirmedTick).TotalMilliseconds : long.MaxValue;
        bool fresh=active.Length==1 && age is >=0 and <GamingIslandWire.MaxAgeMs;
        int? sec=null;
        if(allow && fresh && GameProcessProbe.Foreground().Pid==active[0].Generation.Pid)sec=active[0].ElapsedSeconds;
        ushort? fps=null;
        if(sec!=null && liveFrameOpt.IsChecked==true && visibleFrames is {} v && v.Choice==measuring &&
            active[0].Id==v.Choice.Session && active[0].Generation==v.Choice.Generation &&
            v.View?.Current is {} current && FrameChoiceIsCurrent(v.Choice)){
            long ms=(long)Math.Ceiling(Stopwatch.GetElapsedTime(current.EndQpc).TotalMilliseconds);
            if(ms is >=0 and <2000 && double.IsFinite(current.PresentFps) && current.PresentFps is >0 and <6553.45){
                fps=checked((ushort)Math.Round(current.PresentFps*10,MidpointRounding.AwayFromZero));
                // The receiver's shared 6s TTL must never extend 2s FPS source freshness.
                age=Math.Max(age,GamingIslandWire.MaxAgeMs-2000+ms);
            }
        }
        string state=!shareHubIsland.IsEnabled?"Игровой канал недоступен в этой сборке." : !allow?"Передача выключена.":
            link==null || link.Closed ? "Канал не подключён. После включения открой свой остров в NEXORA." :
            sec==null?"Игровой контекст не подтверждён." : fps!=null?"В острове: измеренные Present FPS · окно ≈1 с.":"В острове: время подтверждённой сессии. Свежего измерения FPS нет.";
        shareHubState.Text=state;
        link?.Publish(sec,sec!=null?age:0,fps);
    }

    private sealed partial class GamingWriteLink(Process owned, Stream stream) : IDisposable
    {
        private readonly object gate=new();
        private bool closed,writing,cleared;
        private byte[]? pending;
        private ulong sequence;
        internal bool Closed { get{lock(gate)return closed;} }
        internal void Publish(int? elapsed,long age,ushort? fps=null)
        {
            lock(gate)
            {
                if(closed || (elapsed==null && cleared))return;
                var stamp=Math.Max(0,Environment.TickCount64-age);cleared=elapsed==null;
                pending=GamingIslandWire.Encode(++sequence,(ulong)stamp,elapsed,fps); // one latest, no growing backlog
                if(writing)return;writing=true;
            }
            _=Task.Run(Pump);
        }
        private void Pump()
        {
            try{
                while(true){
                    byte[] next;
                    lock(gate){
                        if(closed || pending==null){writing=false;return;}
                        next=pending;pending=null;
                    }
                    stream.Write(next);stream.Flush(); // never the Dispatcher, no async-void write
                }
            }catch(Exception e) when(e is IOException or ObjectDisposedException or InvalidOperationException or UnauthorizedAccessException){Dispose();}
        }
        public void Dispose()
        {
            lock(gate){if(closed)return;closed=true;pending=null;}
            _=Task.Run(()=>{try{stream.Dispose();}catch(IOException){}finally{owned.Dispose();}});
        }
    }
}
