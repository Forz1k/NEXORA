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
        panel.Children.Add(shareHubIsland);panel.Children.Add(shareHubState);InstallLifecycleSettings(panel);
        shareHubIsland.IsEnabled=CanEditGames && NamedRuntimePilot.HasIslandPortableAnchor;InstallBoardGrant(panel);InstallGameIconGrant(panel);
        shareHubIsland.Click+=(_,_)=>{if(shareHubIsland.IsChecked!=true){shareLifecycle.IsChecked=false;shareCatalogue.IsChecked=false;RevokeIslandLifecycle();}RefreshLifecycleControls();PublishGamingIslandContext();};
        RefreshLifecycleControls();
        Closed+=(_,_)=>{hubLink?.Dispose();hubLink=null;};
        PublishGamingIslandContext();
    }
    private void PublishGamingIslandContext()
    {
        var link=hubLink;FenceLifecycleOwner(link);
        // Live FPS uses only a separate opted-in callback, never a post-capture receipt, sensor, or estimated FPS.
        var active=activeHub.Where(s=>s.Focus==GameFocusState.Foreground && s.MatchedExecutable!=null).Take(2).ToArray();
        bool allow=CanEditGames && !gameWindowClosed && shareHubIsland.IsChecked==true && !hubHistoryDamaged;
        long age=active.Length==1 ? (long)Stopwatch.GetElapsedTime(active[0].LastConfirmedTick).TotalMilliseconds : long.MaxValue;
        bool fresh=active.Length==1 && age is >=0 and <GamingIslandWire.MaxAgeMs;
        int? sec=null;
        if(allow && fresh && GameProcessProbe.IsSameForegroundGeneration(active[0].Generation))sec=active[0].ElapsedSeconds;
        var profiles=sec!=null?ArmedGames.Where(p=>p.RecordSessions&&p.Paths().Contains(active[0].MatchedExecutable!,StringComparer.OrdinalIgnoreCase)).Take(2).ToArray():[];
        var profile=profiles.Length==1?profiles[0]:null;
        var visibility=DecideHud(profile,sec!=null?active[0]:null,allow&&link is {Closed:false}&&profile!=null&&(!profile.HideGamingContext||profile.HudVisibility==2));
        bool hideOwned=visibility.Reason==GamingOverlayReason.ExplicitHidden;
        if(profile==null||profile.HideGamingContext||visibility.Action!=GamingOverlayAction.AllowPrivateLane)sec=null;
        GamingWireMeter? meter=null;GamingWireAlert? alert=null;GamingWireChart? chart=null;
        if(sec!=null && liveFrameOpt.IsChecked==true && visibleFrames is {} v && v.Choice==measuring && v.Capture==frameEpoch && measureToken is {IsCancellationRequested:false} &&
            active[0].Id==v.Choice.Session && active[0].Generation==v.Choice.Generation &&
            v.View is {Active:true} view && FrameChoiceIsCurrent(v.Choice)){
            long qpc=Stopwatch.GetTimestamp(),uptime=Environment.TickCount64;
            ulong? Stamp(long end,int ttl){
                if(end<=0 || end>qpc)return null;
                long ageMs=(long)Math.Ceiling(Stopwatch.GetElapsedTime(end,qpc).TotalMilliseconds);
                return ageMs<ttl && uptime>ageMs?(ulong)(uptime-ageMs):null;
            }
            if(view.Current is {} cur && Stamp(cur.EndQpc,2000) is ulong mt &&
               cur.PresentFps is >=0.1 and <6553.45 && cur.MeanMs is >=0.01 and <=1250)
                meter=new(mt,(ushort)Math.Round(cur.PresentFps*10,MidpointRounding.AwayFromZero),
                    (uint)Math.Round(cur.MeanMs*100,MidpointRounding.AwayFromZero));
            if(meter!=null && shareFrameChart.IsChecked==true && chartLease is {IsCancellationRequested:false})
                chart=GamingIslandWire.MakeChart(view,Stopwatch.Frequency,runningProfileLease!=null);
            if(frameAdvisories.IsChecked==true && advisoryLease is {IsCancellationRequested:false} &&
               view.Alert is {} n && Stamp(n.SourceTick,4000) is ulong et && Stamp(view.SourceQpc,2000)!=null &&
               n.BaselineMs is >=0.1 and <6553.45 && n.ObservedMs is >=0.1 and <6553.45)
                alert=new(et,n.Kind,(ushort)Math.Round(n.BaselineMs*10,MidpointRounding.AwayFromZero),
                    (ushort)Math.Round(n.ObservedMs*10,MidpointRounding.AwayFromZero));
        }
        long now=Environment.TickCount64;
        var cue=hubLifecycle.Project(now,allow&&!hideOwned&&LifecyclePermitted,shareCatalogue.IsChecked==true,sec!=null,IslandGamePaths());
        if(cue?.Phase==GamingCuePhase.Finished&&activeHub.Length!=0)cue=null;
        ushort requested=sec!=null&&profile!=null?GamingNetworkFallback.Requested(profile):(ushort)0;
        var board=GamingDeviceSlots.Valid(requested)?BoardForDisplay(active[0],requested,now):null;
        ushort resolved=sec!=null&&profile!=null?GamingNetworkFallback.Effective(profile,board):(ushort)0;
        ushort priority=GamingDeviceSlots.Base(resolved),order=GamingDeviceSlots.Valid(resolved)?resolved:(ushort)0;
        string state=!shareHubIsland.IsEnabled?"Игровой канал недоступен в этой сборке." : !allow?"Передача выключена.":
            link==null || link.Closed ? "Канал не подключён. После включения открой свой остров в NEXORA." :
            hudDecision.Length!=0?hudDecision:cue?.Phase==GamingCuePhase.Detected?"В острове: подтверждённое обнаружение игры.":cue?.Phase==GamingCuePhase.Finished?"Завершённая сессия доступна в острове.":
            sec==null?"Игровой контекст не подтверждён." : order!=0?(
                shareBoardReadings.IsChecked!=true?"Профиль применён. Передача датчиков видеоплаты выключена; их значения заменены прочерками.":
                board==null?"Профиль применён. Свежих показаний выбранных датчиков платы NVIDIA #0 нет.":
                "Профиль применён. Передаются только доступные выбранные показатели всей платы NVIDIA #0."):
            meter!=null?"В острове: измеренные Present FPS · окно ≈1 с.":"В острове: время подтверждённой сессии. Свежего измерения FPS нет.";
        shareHubState.Text=state;
        var scope=profileRestrictions.SamplerScope(gaming);
        var memory=sec!=null&&deviceAlertOpt.IsChecked==true&&scope!=GameSamplerScope.Paused?gamingMemoryPressure.Current(active[0].Id,active[0].Generation,now):null;
        if(memory?.Pool==GameMemoryPool.BoardVram&&scope!=GameSamplerScope.Full)memory=null;
        var icon=ProjectIcon(link,activeHub.Length==1&&sec!=null?active[0]:null,profile,
            sec!=null&&!hideOwned&&cue?.Phase!=GamingCuePhase.Finished);
        link?.Publish(sec,sec!=null||hideOwned?age:0,null,meter!=null || alert!=null?new(meter,alert):null,chart,cue,cue!=null?hubLifecycle.Heartbeat:null,priority,hideOwned,memory,order,board,icon);
    }

    private sealed partial class GamingWriteLink(Process owned, Stream stream,bool iconCapable=false) : IDisposable
    {
        private readonly object gate=new();
        private bool closed,writing,cleared;
        private byte[]? pending;
        private ulong sequence,lastIconAuthorization;
        private byte[]? lastIconTile;
        internal bool IconCapable=>iconCapable;
        internal void RetirePendingIcon(){
            lock(gate){
                lastIconTile=null;
                if(pending is not {Length:>GamingIconWire.Header} p||p[4]!=10)return;
                int length=System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(p.AsSpan(8));
                pending=p.AsSpan(GamingIconWire.Header,length).ToArray();
            }
        }
        internal bool Closed { get{lock(gate)return closed;} }
        internal void Publish(int? elapsed,long age,ushort? fps=null,GamingWireDetails? detail=null,GamingWireChart? chart=null,GamingCue? cue=null,ulong? heartbeat=null,ushort priority=0,bool hideOwned=false,MemoryEvidence? memory=null,ushort deviceOrder=0,GameBoardSample? board=null,GamingIconAttachment? icon=null)
        {
            lock(gate)
            {
                if(closed || (elapsed==null && cue==null && !hideOwned && cleared))return;
                var stamp=Math.Max(0,Environment.TickCount64-age);cleared=elapsed==null&&cue==null&&!hideOwned;
                ulong next=++sequence;
                try{pending=hideOwned?GamingHudPreference.Suppress(next,(ulong)stamp):cue!=null&&heartbeat!=null?GamingIslandWire.EncodeCue(next,heartbeat.Value,cue):elapsed is {} e && detail is {} d ? chart is {} c ? GamingIslandWire.EncodeChart(next,(ulong)stamp,e,d,c):
                    GamingIslandWire.EncodeDetails(next,(ulong)stamp,e,d):GamingIslandWire.Encode(next,(ulong)stamp,elapsed,fps);
                    if(memory is {} n&&elapsed!=null&&cue==null&&!hideOwned)pending=GamingMemoryWire.Attach(pending,priority,n);
                    if(deviceOrder!=0&&elapsed!=null&&cue==null&&!hideOwned)pending=GamingDeviceSlots.Wrap(pending,deviceOrder,board);
                    else if(memory==null&&priority!=0&&elapsed!=null&&cue==null)pending=GamingCompactProfile.Wrap(pending,priority);
                    if(iconCapable&&icon is {} attachment&&elapsed!=null&&!hideOwned&&cue?.Phase!=GamingCuePhase.Finished&&
                        (attachment.AuthorizedAt>lastIconAuthorization||attachment.AuthorizedAt==lastIconAuthorization&&ReferenceEquals(lastIconTile,attachment.Tile))&&GamingIconWire.TryWrap(pending,attachment,(ulong)Environment.TickCount64,out byte[] packet)){
                        pending=packet;lastIconAuthorization=attachment.AuthorizedAt;lastIconTile=attachment.Tile;
                    }else lastIconTile=null;
                }
                catch(ArgumentOutOfRangeException){lastIconTile=null;pending=GamingIslandWire.Encode(next,(ulong)stamp,null);} // one latest, no growing backlog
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
            lock(gate){if(closed)return;closed=true;pending=null;lastIconTile=null;}
            _=Task.Run(()=>{try{stream.Dispose();}catch(IOException){}finally{owned.Dispose();}});
        }
    }
}
