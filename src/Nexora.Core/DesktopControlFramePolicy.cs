namespace Nexora.Core;

// Version-1 fixed frame schema. New bits are additive, role-specific and
// rejected by old receivers. Generation, exact parent and order stay in
// DesktopControlV20; this policy does not grant transport authority.
internal static class DesktopControlFramePolicy
{
    internal const ushort Reload=1, Power=2, Suspended=4, ManualOn=8, ManualOff=16, Topology=32, StandbyArm=64, StandbyDisarm=128;
    internal static bool ValidPower(ushort flags)=>(flags&Suspended)==0||(flags&Power)!=0;
    internal static bool Opening(ushort flags)=>ValidPower(flags)&&(flags&~(Power|Suspended|StandbyArm))==0&&
        (flags&(Suspended|StandbyArm))!=(Suspended|StandbyArm);
    internal static bool Applying(ushort flags)=>flags!=0&&ValidPower(flags)&&
        (flags&~(Reload|Power|Suspended|ManualOn|ManualOff|Topology|StandbyDisarm))==0&&
        (flags&(ManualOn|ManualOff))!=(ManualOn|ManualOff);
}
