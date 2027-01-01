namespace Nexora.Core;

// There is no qualified game RTT source. Resolve presentation only, on the Studio side before
// V5/V9 encoding; no network number is ever encoded in the place of duration or a GPU sensor.
internal static class GamingNetworkFallback
{
    internal static bool Valid(GameProfile p)=>p.NetworkSlot<=3 && p.NetworkFallback is 0 or 3 or 5 or 6 or 7 &&
        (p.NetworkSlot==0?p.NetworkFallback==0:
            Count(p)<3 && p.NetworkSlot<=Count(p)+1 && (Count(p)>0 || p.NetworkFallback==3));
    private static int Count(GameProfile p)=>GamingCompactProfile.Slots(p.DeviceCompactPriority!=0?p.DeviceCompactPriority:p.CompactPriority).Count(x=>x!=0);
    // The existing source only samples explicitly selected GPU metrics; include the precise
    // requested fallback in that allowlist while still requiring the original separate board grant.
    internal static ushort Requested(GameProfile p)=>Order(p,null,planning:true);
    internal static ushort Effective(GameProfile p,GameBoardSample? fresh)=>Order(p,fresh,planning:false);
    private static ushort Order(GameProfile p,GameBoardSample? s,bool planning){
        ushort original=p.DeviceCompactPriority!=0?p.DeviceCompactPriority:p.CompactPriority;
        if(p.NetworkSlot==0 || !Valid(p))return original;
        var ids=GamingCompactProfile.Slots(original).Where(x=>x!=0).ToList();
        bool available=p.NetworkFallback switch{3=>true,5=>s?.TempC!=null,6=>s?.BusyPct!=null,7=>s?.Capacity>0,_=>false};
        int f=p.NetworkFallback;
        if(f!=0 && (planning||available)){
            int at=Math.Min(p.NetworkSlot-1,ids.Count),before=ids.IndexOf(f);
            if(before<0)ids.Insert(at,f);else if(before>at){ids.RemoveAt(before);ids.Insert(at,f);}
        }
        return GamingDeviceSlots.Pack(ids.Take(3));
    }
}
