using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Nexora.App;

public partial class MainWindow
{
    private static readonly string[] GamingGalleryNames=["Запуск игры","Компактный остров","Мониторинг","Alt + Tab","Просадка FPS",
        "Восстановление","Итоги сессии","Нет источника FPS","Сеть"];
    private void InstallGamingIslandPreview(StackPanel parent)
    {
        var open=new Button{Content="Посмотреть игровой остров",HorizontalAlignment=HorizontalAlignment.Left,Margin=new(0,8,0,4)};
        var caption=new TextBlock{Text="Демонстрационные состояния. Игру, мониторинг и настоящий остров запускать не нужно.",TextWrapping=TextWrapping.Wrap};
        var picker=new ComboBox{ItemsSource=GamingGalleryNames,SelectedIndex=1,MinWidth=185,HorizontalAlignment=HorizontalAlignment.Left,
            Visibility=Visibility.Collapsed,Margin=new(0,6,0,4)};
        var pict=new Image{MaxWidth=556,MaxHeight=306,Stretch=Stretch.Uniform,StretchDirection=StretchDirection.DownOnly,
            HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,SnapsToDevicePixels=true,Visibility=Visibility.Collapsed};
        var area=new StackPanel();foreach(UIElement x in new UIElement[]{open,caption,picker,pict})area.Children.Add(x);parent.Children.Add(area);
        CancellationTokenSource? active=null;BitmapSource[]? frames=null;int current=1,next=1,step=0;
        var motion=new DispatcherTimer(DispatcherPriority.Render,Dispatcher){Interval=TimeSpan.FromMilliseconds(24)};
        void Stop(){motion.Stop();step=0;}
        void Reset()
        {
            active?.Cancel();Stop();frames=null;pict.Source=null;pict.Visibility=Visibility.Collapsed;picker.Visibility=Visibility.Collapsed;
            open.IsEnabled=true;open.Content="Посмотреть игровой остров";current=1;picker.SelectedIndex=1;
        }
        motion.Tick+=(_,_)=>{
            if(frames==null || !area.IsVisible){Reset();return;}
            if(step>=8){Stop();current=next;pict.Source=frames[current];return;}
            pict.Source=frames[9+(next==2?step:7-step)];step++;
        };
        picker.SelectionChanged+=(_,_)=>{
            if(frames==null || picker.SelectedIndex<0)return;
            bool mid=motion.IsEnabled;Stop();next=picker.SelectedIndex;
            if(!mid && SystemParameters.ClientAreaAnimation && ((current==1&&next==2)||(current==2&&next==1))){motion.Start();return;}
            current=next;pict.Source=frames[next];
        };
        area.IsVisibleChanged+=(_,_)=>{if(!area.IsVisible)Reset();};
        Closed+=(_,_)=>Reset();
        open.Click+=async (_,_)=>{
            if(frames!=null){Reset();caption.Text="Предпросмотр закрыт.";return;}
            if(active!=null)return;
            if(safeMode || IslandDigest is not {} digest){caption.Text="Недоступно: эта сборка не содержит проверенного native-острова.";return;}
            using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(12));active=cancel;
            open.IsEnabled=false;caption.Text="Остров отрисовывает демонстрационные состояния…";
            try {
                var result=await Task.Run(()=>ReadGamingGallery(digest,cancel.Token));
                if(cancel.IsCancellationRequested || !area.IsVisible)return;
                frames=result;current=next=picker.SelectedIndex=1;picker.Visibility=Visibility.Visible;pict.Visibility=Visibility.Visible;
                pict.Source=frames[1];caption.Text="ДЕМО · числа вымышлены для проверки интерфейса. Выбери состояние.";
                open.Content="Закрыть предпросмотр";
            } catch(Exception e) when(e is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or Win32Exception or
                OperationCanceledException or NotSupportedException or ArgumentException or System.Security.SecurityException) {
                if(area.IsVisible)caption.Text="Предпросмотр недоступен. Источник или пакет не подтверждён; реальные метрики не подставлялись.";
            } finally {active=null;open.IsEnabled=true;}
        };
    }

    private static async Task<BitmapSource[]> ReadGamingGallery(string digest,CancellationToken cancel)
    {
        if(NamedRuntimePilot.HasIslandPortableAnchor)_=NamedRuntimePilot.IslandLaunchIdentity(); // never downgrade a declared anchor
        var info=new FileInfo(IslandFile);
        if(!info.Exists || info.Length is <=0 or >128*1024*1024 || (info.Attributes&FileAttributes.ReparsePoint)!=0 ||
            info.Directory is not {} dir || (dir.Attributes&FileAttributes.ReparsePoint)!=0 ||
            dir.EnumerateFiles().Any(f=>f.Extension.Equals(".dll",StringComparison.OrdinalIgnoreCase)))throw new InvalidDataException("island-package");
        using var pin=new FileStream(IslandFile,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(!Convert.ToHexString(await SHA256.HashDataAsync(pin,cancel)).Equals(digest,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("island-identity");
        cancel.ThrowIfCancellationRequested();
        var psi=new ProcessStartInfo(IslandFile){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,WorkingDirectory=Environment.SystemDirectory};
        psi.ArgumentList.Add("--gaming-hub-preview-v1");psi.Environment.Clear();psi.Environment["SystemRoot"]=Path.GetDirectoryName(Environment.SystemDirectory);
        psi.Environment["PATH"]=Environment.SystemDirectory;
        using var process=Process.Start(psi) ?? throw new InvalidDataException("island-start");
        try {
            var stream=process.StandardOutput.BaseStream;byte[] tag=new byte[8];await stream.ReadExactlyAsync(tag,cancel);
            if(!tag.SequenceEqual(new byte[]{78,88,71,80,1,17,0,0}))throw new InvalidDataException("gallery-header");
            var list=new List<BitmapSource>(17);long total=0;byte[] hdr=new byte[12],last=new byte[1];
            for(int i=0;i<17;i++){
                await stream.ReadExactlyAsync(hdr,cancel);int w=BinaryPrimitives.ReadUInt16LittleEndian(hdr.AsSpan(4,2));
                int h=BinaryPrimitives.ReadUInt16LittleEndian(hdr.AsSpan(6,2)),size=BinaryPrimitives.ReadInt32LittleEndian(hdr.AsSpan(8,4));
                if(hdr[0]!=i || hdr[1]!=1 || hdr[2]!=0 || hdr[3]!=0 || w is <360 or >556 || h is <64 or >306 ||
                    size!=w*h*4 || (total+=size)>16_000_000)throw new InvalidDataException("gallery-frame");
                byte[] pixels=new byte[size];await stream.ReadExactlyAsync(pixels,cancel);
                var b=BitmapSource.Create(w,h,96,96,PixelFormats.Bgr32,null,pixels,w*4);b.Freeze();list.Add(b);
            }
            if(await stream.ReadAsync(last,cancel)!=0)throw new InvalidDataException("gallery-trailing");
            await process.WaitForExitAsync(cancel);if(process.ExitCode!=0)throw new InvalidDataException("gallery-incomplete");return list.ToArray();
        } finally {if(!process.HasExited){process.Kill(false);if(!process.WaitForExit(2000))throw new InvalidDataException("gallery-stop");}}
    }
}
