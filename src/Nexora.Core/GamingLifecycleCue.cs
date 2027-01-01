using System.Buffers.Binary;
namespace Nexora.Core;

// Locally scoped recognisable executable => fixed label in both products; never serialize a custom game name/path.
internal enum GamingCatalog : byte { Generic, Valorant }
internal enum GamingCuePhase : byte { Detected=2, Finished=3 }
internal enum GamingModeReceipt : byte { NotClaimed, Entered, Restored }
internal sealed record GamingMeasuredSpan(byte Windows,uint Frames,uint CoveredMs,ushort? Mean10,ushort? Peak10,ushort? Low10,ushort? Tail10,ushort? Dips)
{
    internal static readonly GamingMeasuredSpan Missing=new(0,0,0,null,null,null,null,null);
    internal static GamingMeasuredSpan From(Guid id,HubFrameReport? report){
        if(report==null||report.Session!=id||report.Windows is not {Length:>0 and <=HubFrameAnalysis.PerSession} windows||
            windows.Any(w=>!HubFrameAnalysis.Valid(w))||windows.Select(w=>w.Key).Distinct().Count()!=windows.Length)return Missing;
        ushort? Rate(double? f)=>f is >=.1 and <6553.45?(ushort)Math.Round(f.Value*10,MidpointRounding.AwayFromZero):null;
        var (mean,seconds)=HubFrameAnalysis.Weighted(windows);if(Rate(mean) is not {} avg)return Missing;
        var one=windows.Length==1?windows[0]:null;
        // A tail computed per capture cannot be pooled without the actual individual intervals.
        return new((byte)windows.Length,(uint)windows.Sum(w=>w.Frames),(uint)Math.Round(seconds*1000),avg,Rate(windows.Max(w=>w.Max1s)),
            Rate(one?.Low1),Rate(one?.Low01),(ushort)windows.Sum(w=>w.SlowRuns));
    }
}
internal sealed record GamingCue(GamingCuePhase Phase,GamingCatalog Catalog,GamingModeReceipt Receipt,uint SpanSeconds,uint FocusSeconds,
    ulong EventUptime,ushort DisplayMs,GamingMeasuredSpan Measurements);
internal static partial class GamingIslandWire
{
    internal const int CueBytes=64,MaxCueAgeMs=60000;
    internal static byte[] EncodeCue(ulong sequence,ulong heartbeat,GamingCue cue){
        var m=cue.Measurements;const ushort no=ushort.MaxValue;
        if(sequence==0||cue.EventUptime==0||heartbeat<cue.EventUptime||heartbeat-cue.EventUptime>=MaxCueAgeMs||
            !Enum.IsDefined(cue.Phase)||!Enum.IsDefined(cue.Catalog)||!Enum.IsDefined(cue.Receipt)||
            cue.SpanSeconds>31_536_000||cue.FocusSeconds>cue.SpanSeconds||m==null||
            (cue.Phase==GamingCuePhase.Detected&&(cue.DisplayMs!=3000||cue.Receipt==GamingModeReceipt.Restored||m!=GamingMeasuredSpan.Missing))||
            (cue.Phase==GamingCuePhase.Finished&&(cue.DisplayMs is not(5000 or 10000 or 20000)||cue.Receipt==GamingModeReceipt.Entered))||
            m.Windows>4||m.Windows==0&&m!=GamingMeasuredSpan.Missing||
            m.Windows>0&&(m.Frames<2*m.Windows||m.Frames>65536*m.Windows||m.CoveredMs<1000*m.Windows||m.CoveredMs>60000*m.Windows||
                m.Mean10 is not (>0 and <no)||!CompatibleAverage(m.Frames,m.CoveredMs,m.Mean10.Value)||
                m.Peak10 is 0 or no||m.Low10 is 0 or no||m.Tail10 is 0 or no||m.Dips is null||m.Dips>20*m.Windows||
                m.Low10 is {} low&&(m.Windows!=1||m.Frames<300||low>m.Mean10+1)||m.Tail10 is {} tail&&(m.Windows!=1||m.Frames<5000||m.Low10==null||tail>m.Low10+1)))
            throw new ArgumentOutOfRangeException(nameof(cue));
        byte[] b=new byte[CueBytes];"NXG1"u8.CopyTo(b);b[4]=4;b[5]=(byte)cue.Phase;b[6]=(byte)cue.Catalog;b[7]=(byte)cue.Receipt;
        W64(8,sequence);W64(16,heartbeat);W32(24,cue.SpanSeconds);W32(28,cue.FocusSeconds);W64(32,cue.EventUptime);W16(40,cue.DisplayMs);b[42]=m.Windows;
        W32(44,m.Frames);W32(48,m.CoveredMs);W16(52,m.Mean10??no);W16(54,m.Peak10??no);W16(56,m.Low10??no);
        W16(58,m.Tail10??no);W16(60,m.Dips??no);return b;
        void W16(int i,ushort n)=>BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(i),n);
        void W32(int i,uint n)=>BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(i),n);
        void W64(int i,ulong n)=>BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(i),n);
    }
}
internal sealed class GamingLifecycleCues
{
    // One foreground projection; recording of other sessions/history remains independent.
    private sealed record Scope(Guid Id,string Image,GameProcessGeneration Generation,GamingCatalog Catalog);
    private Scope? seen;
    private GamingCue? cue;
    private long verified;
    private string? eventImage;
    internal void Revoke(){seen=null;cue=null;verified=0;eventImage=null;}
    internal static GamingCatalog Identify(string exe)=>string.Equals(exe.Split('\\','/')[^1],"VALORANT-Win64-Shipping.exe",StringComparison.OrdinalIgnoreCase)?GamingCatalog.Valorant:GamingCatalog.Generic;
    internal void Observe(HubLive[] before,HubLive[] live,HubRecord[] ended,HubRecord[] committed,HubFrameReport[] reports,
        long now,bool permitted,bool foreground,GameBoostAction ownAction,bool modeBefore,bool modeAfter,int resultMs,IReadOnlySet<string> allowed){
        if(!permitted||now<=0||resultMs is not(5000 or 10000 or 20000)){Revoke();return;}
        verified=now;
        if(eventImage is {} image&&!allowed.Contains(image)){Revoke();return;}
        if(seen!=null&&!allowed.Contains(seen.Image)){Revoke();return;}
        if(cue!=null&&now-(long)cue.EventUptime>=GamingIslandWire.MaxCueAgeMs){cue=null;eventImage=null;}
        if(live.Length>1){Revoke();return;}
        if(live.Length==1){
            var v=live[0];
            if(cue?.Phase==GamingCuePhase.Finished){cue=null;eventImage=null;}
            if(seen!=null&&(v.Id!=seen.Id||v.Generation!=seen.Generation)){seen=null;cue=null;eventImage=null;}
            if(v.Focus!=GameFocusState.Foreground||!foreground||v.MatchedExecutable is not {} path||!allowed.Contains(path)){
                cue=null;eventImage=null;return; // preserve the recorded identity during Alt+Tab, never keep its live cue
            }
            if(seen==null){
                seen=new(v.Id,path,v.Generation,Identify(path));
                // No replay on opt-in, attachment, consent renewal or Alt+Tab.
                if(before.Any(o=>o.Id==v.Id)||ended.Length!=0)return;
                eventImage=path;cue=new(GamingCuePhase.Detected,seen.Catalog,
                    ownAction==GameBoostAction.Enter&&!modeBefore&&modeAfter?GamingModeReceipt.Entered:GamingModeReceipt.NotClaimed,
                    (uint)v.ElapsedSeconds,(uint)v.ForegroundSeconds,(ulong)now,3000,GamingMeasuredSpan.Missing);
            }
            return;
        }
        if(seen is {} s){
            var candidate=ended.Length==1&&ended[0].Id==s.Id&&ended[0].End==HubEnd.NoLongerRunning?ended[0]:null;
            bool recorded=candidate!=null&&committed.Any(c=>c==candidate);
            if(recorded){
                var row=candidate!;
                cue=new(GamingCuePhase.Finished,s.Catalog,ownAction==GameBoostAction.Exit&&modeBefore&&!modeAfter?
                    GamingModeReceipt.Restored:GamingModeReceipt.NotClaimed,(uint)row.ElapsedSeconds,(uint)row.ForegroundSeconds,
                    (ulong)now,(ushort)resultMs,GamingMeasuredSpan.From(row.Id,reports.FirstOrDefault(x=>x.Session==row.Id)));
                eventImage=s.Image;
            }else{cue=null;eventImage=null;}
            seen=null;
        }else if(cue?.Phase==GamingCuePhase.Detected){cue=null;eventImage=null;}
    }
    internal GamingCue? Project(long now,bool permitted,bool names,bool isForeground,IReadOnlySet<string> allowed){
        if(!permitted||now<verified||now-verified>=GamingIslandWire.MaxAgeMs||cue==null||eventImage==null||!allowed.Contains(eventImage)||
            now<(long)cue.EventUptime||now-(long)cue.EventUptime>=GamingIslandWire.MaxCueAgeMs||
            cue.Phase==GamingCuePhase.Detected&&(!isForeground||now-(long)cue.EventUptime>=cue.DisplayMs))return null;
        return names?cue:cue with{Catalog=GamingCatalog.Generic};
    }
    internal bool OwnsEndingProfile(GameProfile p)=>seen!=null&&p.Paths().Contains(seen.Image,StringComparer.OrdinalIgnoreCase);
    internal ulong Heartbeat=>(ulong)Math.Max(0,verified);
}
