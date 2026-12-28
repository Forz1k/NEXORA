using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Nexora.Core;

namespace Nexora.App;

public partial class App
{
    private void StartDesktopPositionHostedQa(string supplied)
    {
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" || Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Environment.GetEnvironmentVariable("RUNNER_OS")!="Windows" || Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")!="Forz1k/NEXORA" ||
            Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME")!="push" || Environment.GetEnvironmentVariable("GITHUB_REF")!="refs/heads/design/liquid-reference-rc" ||
            Environment.GetEnvironmentVariable("GITHUB_SHA") is not {Length:40} sha || !sha.All(char.IsAsciiHexDigit) || RuntimeInformation.ProcessArchitecture!=Architecture.X64)
        { Stop(2); return; }
        LocalLog? receipt=null;
        Window? surface=null;
        try
        {
            string root=Path.GetFullPath(supplied),temp=Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
            const string prefix="NEXORA-clock-position-";
            string name=Path.GetFileName(root);
            var drive=new DriveInfo(Path.GetPathRoot(temp)!);
            if(!string.Equals(Path.GetDirectoryName(root),temp,StringComparison.OrdinalIgnoreCase)||!name.StartsWith(prefix,StringComparison.Ordinal)||
                !Guid.TryParseExact(name[prefix.Length..],"N",out _)||drive.DriveType!=DriveType.Fixed||!string.Equals(drive.DriveFormat,"NTFS",StringComparison.OrdinalIgnoreCase)||
                File.Exists(root)||Directory.Exists(root)) { Stop(2); return; }
            for(DirectoryInfo? part=new(temp);part is not null;part=part.Parent)
                if((part.Attributes&FileAttributes.ReparsePoint)!=0){Stop(2);return;}
            Directory.CreateDirectory(root);
            receipt=new LocalLog(root);
            var proof=receipt;
            surface=new Window{Title="NEXORA · synthetic owned clock position QA",ShowActivated=false,ShowInTaskbar=false,
                WindowStartupLocation=WindowStartupLocation.CenterScreen,Width=720,Height=480,ResizeMode=ResizeMode.NoResize,
                Background=Brushes.Black,Content=new TextBlock{Text="SYNTHETIC OWNED WINDOW · NO DESKTOP ATTACHMENT",Foreground=Brushes.Gray,Margin=new Thickness(10)}};
            var owned=surface;
            MainWindow=owned;
            owned.ContentRendered+=Start;
            owned.Show();
            void Start(object? sender,EventArgs e)
            {
                owned.ContentRendered-=Start;
                Dispatcher.BeginInvoke((Action)Run,DispatcherPriority.ApplicationIdle);
            }
            void Run()
            {
                int result=1;
                try
                {
                    DesktopWidgetHost.VerifyOwnedPositionEditing(owned,root,proof.Write);
                    proof.Write("desktop_widget_position_grip_owned_verified");
                    result=0;
                }
                catch(Exception ex)
                {
                    // Fixed assertion IDs only; do not dump arbitrary paths, HWNDs, or data.
                    string id=ex is InvalidOperationException && ex.Message.Length<=100 && ex.Message.All(c=>char.IsAsciiLetterOrDigit(c)||c=='_') ? ex.Message : ex.GetType().Name;
                    proof.Write("desktop_widget_position_grip_failed_"+id);
                }
                finally { owned.Close();Stop(result); }
            }
        }
        catch(Exception ex){receipt?.Write("desktop_widget_position_grip_setup_failed_"+ex.GetType().Name);surface?.Close();Stop(2);}
    }
}
