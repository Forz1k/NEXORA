using System;
using System.Windows.Forms;
static class Program {
    [STAThread] static int Main(string[] args){
        if(args is not ["--disposable-held-window"] ||Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted"||
           Environment.GetEnvironmentVariable("GITHUB_REF")!="refs/heads/feature/gaming-hub-v8-lifecycle"||
           Environment.GetEnvironmentVariable("NEXORA_GAMING_LIFECYCLE_PAIRS")!="1")return 2;
        using var form=new Form{Text="NEXORA · synthetic foreground fixture",Width=500,Height=310,StartPosition=FormStartPosition.CenterScreen};
        int stage=0;using var stop=new Timer{Interval=11000};
        stop.Tick+=(_,_)=>{
            if(stage++==0){form.WindowState=FormWindowState.Minimized;stop.Interval=8500;}
            else if(stage==2){form.WindowState=FormWindowState.Normal;form.Activate();stop.Interval=9500;}
            else{stop.Stop();form.Close();}
        };
        form.Shown+=(_,_)=>{form.Activate();stop.Start();};Application.Run(form);return 0;
    }
}
