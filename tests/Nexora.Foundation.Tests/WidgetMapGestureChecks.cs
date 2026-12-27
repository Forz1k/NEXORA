using Nexora.Core;

internal static class WidgetMapGestureChecks
{
    internal static readonly (string Name,Action<string> Run)[] All=[
        ("Desktop canvas keyboard moves to real grid boundaries, preserves untouched axes and clamps",Keyboard),
        ("Desktop canvas drag uses the fixed origin, shared grid and exact bounded geometry",Pointer),
        ("Desktop canvas size changes use only existing presets; normalized draft roundtrips without migration",Sizes)
    ];
    private static void Check(bool ok,string detail){if(!ok)throw new InvalidOperationException(detail);}
    private static void Keyboard(string dir)
    {
        Check(WidgetMapGeometry.Move(12,1,true,300,100)==15&&WidgetMapGeometry.Move(12,-1,true,300,100)==10,"off-grid next or preceding");
        Check(WidgetMapGeometry.Move(20,1,true,300,100)==25&&WidgetMapGeometry.Move(20,-1,true,300,100)==15,"aligned grid step");
        Check(WidgetMapGeometry.Move(12,1,false,300,100)==13&&WidgetMapGeometry.Move(12,-1,false,300,100)==11&&
            WidgetMapGeometry.Move(12,0,true,300,100)==12,"fine or untouched coordinate");
        for(int p=0;p<=100;p++)
        {
            foreach(bool snap in new[]{true,false})
                foreach(int dirn in new[]{-1,0,1})
                {
                    var q=WidgetMapGeometry.Move(p,dirn,snap,300,100);
                    Check(q is >=0 and <=100&&(dirn==0?q==p:dirn>0?q>=p:q<=p),"bounded monotonic keyboard movement");
                    if(snap&&dirn!=0)Check(q%5==0,"not on grid");
                }
            Check(WidgetMapGeometry.Move(p,1,true,100,100)==p,"no visual travel must preserve coordinate");
        }
        Check(WidgetMapGeometry.Move(-1,1,true,300,100)==null&&WidgetMapGeometry.Move(101,1,true,300,100)==null&&
            WidgetMapGeometry.Move(10,2,true,300,100)==null&&WidgetMapGeometry.Move(10,1,true,double.NaN,100)==null&&
            WidgetMapGeometry.Move(10,1,true,100,101)==null,"invalid axis/percent rejected");
    }
    private static void Pointer(string dir)
    {
        Check(WidgetMapGeometry.Drag(12,0,300,100,true)==12,"click/untouched axis quantized");
        Check(WidgetMapGeometry.Drag(12,34,300,100,true)==30&&WidgetMapGeometry.Drag(12,34,300,100,false)==29,"fixed origin grid/fine");
        Check(WidgetMapGeometry.Drag(23,-300,300,100,true)==0&&WidgetMapGeometry.Drag(23,300,300,100,true)==100,"bounded drag");
        Check(WidgetMapGeometry.Drag(50,5,100,100,true)==50&&
            WidgetMapGeometry.Drag(50,double.NaN,300,100,true)==null&&WidgetMapGeometry.Drag(50,100,double.PositiveInfinity,100,true)==null&&
            WidgetMapGeometry.Drag(50,100,100,101,true)==null,"no travel/invalid gesture");
        Check(WidgetMapGeometry.Percent(double.Epsilon,double.Epsilon*2,double.Epsilon,false)==100,"tiny valid geometry overflow");
        for(int start=0;start<=100;start++)
            for(int target=0;target<=100;target+=5)
            {
                double d=2*(target-start);
                int expected=d==0?start:target;
                Check(WidgetMapGeometry.Drag(start,d,300,100,true)==expected,"gesture did not reach target grid");
            }
    }
    private static void Sizes(string dir)
    {
        Check(WidgetMapGeometry.Scale(80,-1)==80&&WidgetMapGeometry.Scale(80,1)==100&&
            WidgetMapGeometry.Scale(100,-1)==80&&WidgetMapGeometry.Scale(100,1)==125&&
            WidgetMapGeometry.Scale(125,1)==125&&WidgetMapGeometry.Scale(125,-1)==100&&
            WidgetMapGeometry.Scale(101,1)==null&&WidgetMapGeometry.Scale(100,2)==null,"scale bounds");
        var prior=new[]{new DesktopWidgetPlacement("clock","fixture",12,23,100,Panel:1,Font:2),
            new DesktopWidgetPlacement("calendar","fixture",80,90,80,Locked:true)};
        var next=new[]{prior[0] with {X=WidgetMapGeometry.Move(12,1,true,300,100)!.Value,
            Scale=WidgetMapGeometry.Scale(100,1)!.Value},prior[1]};
        Check(DesktopWidgetLayout.Import(DesktopWidgetLayout.Export(next)).SequenceEqual(next)&&prior[0].X==12&&
            next[0] is {X:15,Y:23,Scale:125,Panel:1,Font:2}&&next[1]==prior[1],"existing layout roundtrip/other card preserved");
        Check(DesktopWidgetLayout.Import(DesktopWidgetLayout.Export(prior)).SequenceEqual(prior),"previous layout unchanged");
    }
}
