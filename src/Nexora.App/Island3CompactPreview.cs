using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Nexora.App;

// Isolated design preview, not a second real source of user activity. Native
// geometry and its exact logo raster bytes are shared; OS APIs are never called.
internal static class Island3CompactPreview
{
    internal readonly record struct Tokens(int Core,int Envelope,int Height,int Gap,int Left,int Right)
    {
        internal static Tokens Parse(string text)
        {
            var n=text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).Select(x=>int.Parse(x,CultureInfo.InvariantCulture)).ToArray();
            if(n.Length!=6||n[0] is <160 or >220||n[1]<n[0]||n[1]>650||n[2] is <30 or >38||n[3] is <6 or >10||n[4] is <52 or >220||n[5] is <44 or >180)
                throw new InvalidDataException("Invalid Island preview geometry.");
            return new(n[0],n[1],n[2],n[3],n[4],n[5]);
        }
    }
    internal readonly record struct Rects(Rect Core,Rect? Media,Rect? Activity);
    internal static Rects Layout(Tokens t,int width,bool media,bool activity,int? mediaWidth=null,int? activityWidth=null)
    {
        width=Math.Max(1,width);
        int core=Math.Min(width,t.Core),l=(width-core)/2,r=l+core;
        int left=Math.Min(Math.Clamp(l-t.Gap,0,t.Left),mediaWidth??t.Left),right=Math.Min(Math.Clamp(width-r-t.Gap,0,t.Right),activityWidth??t.Right);
        return new(new Rect(l,0,core,t.Height),media&&left>=52?new Rect(l-t.Gap-left,0,left,t.Height):null,
            activity&&right>=44?new Rect(r+t.Gap,0,right,t.Height):null);
    }
    private static Stream Resource(string name)=>
        Application.GetResourceStream(new Uri("pack://application:,,,/Nexora;component/Assets/Island3/"+name))?.Stream??
        throw new InvalidDataException("Island preview resource missing.");
    private static readonly Lazy<Tokens> Design=new(()=>{
        using var stream=Resource("geometry.tokens");using var text=new StreamReader(stream);return Tokens.Parse(text.ReadToEnd());
    });
    private static BitmapSource Icon(string name)
    {
        using var stream=Resource(name);var bytes=new byte[64*64*4];stream.ReadExactly(bytes);
        if(stream.ReadByte()!=-1)throw new InvalidDataException("Invalid icon size.");
        var img=BitmapSource.Create(64,64,96,96,PixelFormats.Bgra32,null,bytes,64*4);img.Freeze();return img;
    }
    private static readonly Lazy<BitmapSource> Brand=new(()=>Icon("nexora-mark-64.bgra"));
    private static readonly Lazy<BitmapSource> Discord=new(()=>Icon("discord-64.bgra"));
    private static readonly Lazy<BitmapSource> Telegram=new(()=>Icon("telegram-64.bgra"));
    internal static bool IsCompact(string frame)=>frame is "compact" or "track" or "timer-demo" or "media-timer-demo" or "discord-demo" or "telegram-demo" or "multi-demo";
    internal static DrawingImage Render(string frame,int theme)
    {
        var t=Design.Value;
        bool media=frame is "track" or "media-timer-demo" or "multi-demo";
        bool privacy=frame is "discord-demo" or "telegram-demo" or "multi-demo";
        bool timer=frame is "timer-demo" or "media-timer-demo" or "multi-demo";
        var a=Layout(t,t.Envelope,media,timer||privacy,Math.Clamp(100+8*"Тихий космос".Length,128,200),privacy?148:86);
        bool pure=theme==4;
        var ground=new SolidColorBrush(theme switch{1=>Color.FromRgb(16,16,20),2=>Color.FromRgb(9,21,27),3=>Color.FromRgb(27,16,25),4=>Color.FromRgb(240,240,246),_=>Color.FromRgb(9,9,14)});
        var ink=new SolidColorBrush(pure?Color.FromRgb(20,21,33):Color.FromRgb(243,242,250));
        var muted=new SolidColorBrush(pure?Color.FromRgb(78,82,105):Color.FromRgb(179,177,195));
        Color accent=theme switch{1=>Color.FromRgb(174,164,195),2=>Color.FromRgb(105,217,229),3=>Color.FromRgb(238,143,202),4=>Color.FromRgb(94,80,145),_=>Color.FromRgb(148,117,239)};
        var group=new DrawingGroup();using(var dc=group.Open()){
            dc.DrawRectangle(Brushes.Transparent,null,new Rect(0,0,t.Envelope,t.Height));
            void Shell(Rect r){
                dc.DrawRoundedRectangle(ground,new Pen(new SolidColorBrush(Color.FromArgb(116,accent.R,accent.G,accent.B)),1),r,t.Height/2.0,t.Height/2.0);
                if(!pure)dc.DrawRoundedRectangle(new LinearGradientBrush(Color.FromArgb(46,accent.R,accent.G,accent.B),Colors.Transparent,90),null,
                    new Rect(r.Left+3,r.Top+1,r.Width-6,Math.Min(12,r.Height-2)),t.Height/2.0,t.Height/2.0);
            }
            void Text(string value,Rect r,double size,Brush brush,bool bold=false,bool center=false){
                if(r.Width<=0)return;
                var f=new FormattedText(value,CultureInfo.GetCultureInfo("ru-RU"),FlowDirection.LeftToRight,new Typeface(StudioTypography.Current,FontStyles.Normal,bold?FontWeights.SemiBold:FontWeights.Normal,FontStretches.Normal),size,brush,1)
                {MaxTextWidth=r.Width,MaxTextHeight=r.Height,Trimming=TextTrimming.CharacterEllipsis,TextAlignment=center?TextAlignment.Center:TextAlignment.Left};
                dc.DrawText(f,new Point(r.Left,r.Top+Math.Max(0,(r.Height-f.Height)/2)));
            }
            void Outline(Rect r,Brush color,params double[][] paths){
                var pen=new Pen(color,Math.Max(1.15,r.Width/15.0)){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round,LineJoin=PenLineJoin.Round};
                foreach(var path in paths){
                    var shape=new StreamGeometry();using(var ctx=shape.Open()){
                        Point P(int i)=>new(r.Left+path[i]*r.Width/24,r.Top+path[i+1]*r.Height/24);
                        ctx.BeginFigure(P(0),false,false);
                        ctx.PolyLineTo(Enumerable.Range(1,path.Length/2-1).Select(i=>P(i*2)).ToArray(),true,false);
                    }
                    dc.DrawGeometry(null,pen,shape);
                }
            }
            Shell(a.Core);
            dc.DrawImage(Brand.Value,new Rect(a.Core.Left+12,8,20,20));
            Text("Ср, 30 дек. · 22:48",new Rect(a.Core.Left+38,0,a.Core.Width-47,t.Height),13,ink,true,true);
            if(a.Media is Rect left){
                Shell(left);Outline(new Rect(left.Left+11,(t.Height-16)/2.0,16,16),new SolidColorBrush(accent),
                    new double[]{7.5,17,7.5,6.3,19.5,3.8,19.5,15},
                    new double[]{7.5,9.5,19.5,7},
                    new double[]{7.5,16.5,5.5,16.2,3.7,17.2,3.2,18.8,4.3,20,6.1,19.9,7.5,18.6,7.5,16.5},
                    new double[]{19.5,14.5,17.5,14.2,15.7,15.2,15.2,16.8,16.3,18,18.1,17.9,19.5,16.6,19.5,14.5});
                bool wave=left.Width>=190;
                Text("Тихий космос",new Rect(left.Left+35,0,left.Width-(wave?93:70),t.Height),12,ink,true);
                if(wave){int[] halves={4,6,8,4,6};for(int i=0;i<halves.Length;i++)
                    dc.DrawRoundedRectangle(new SolidColorBrush(accent),null,new Rect(left.Right-36-4*i,18-halves[i],3,halves[i]*2),1.5,1.5);}
                dc.DrawRectangle(ink,null,new Rect(left.Right-19, (t.Height-10)/2.0,2,10));
                dc.DrawRectangle(ink,null,new Rect(left.Right-14, (t.Height-10)/2.0,2,10));
            }
            if(a.Activity is Rect right){
                Shell(right);
                if(privacy){
                    bool tg=frame=="telegram-demo";
                    var color=tg?Color.FromRgb(38,165,228):Color.FromRgb(88,101,242);
                    dc.DrawRoundedRectangle(new SolidColorBrush(color),null,new Rect(right.Left+6,6,24,24),9,9);
                    dc.DrawImage(tg?Telegram.Value:Discord.Value,new Rect(right.Left+10,10,16,16));
                    dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(255,154,77)),null,new Point(right.Right-9,16),4,4);
                    Text(tg?"Telegram":frame=="multi-demo"?"Discord +1":"Discord",new Rect(right.Left+37,2,right.Width-57,18),12,ink,true);
                    Text(timer?"Демо · микр. 05:00":"Демо · микрофон",new Rect(right.Left+37,18,right.Width-52,18),9,muted);
                }else{
                    var clockPen=new Pen(new SolidColorBrush(accent),1.2){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};
                    var center=new Point(right.Left+19,t.Height/2.0);
                    dc.DrawEllipse(null,clockPen,center,6.3,6.3);
                    dc.DrawLine(clockPen,center,new Point(center.X,center.Y-3.5));
                    dc.DrawLine(clockPen,center,new Point(center.X+2.7,center.Y+1.5));
                    Text("05:00",new Rect(right.Left+34,0,right.Width-43,t.Height),12,ink,true,true);
                }
            }
        }
        group.Freeze();var image=new DrawingImage(group);image.Freeze();return image;
    }
    private static void VerifyExpandedAssets()
    {
        using var manifest=Resource("snapshot-manifest.json");
        using var metadata=System.Text.Json.JsonDocument.Parse(manifest);
        var root=metadata.RootElement;
        if(root.GetProperty("commit").GetString()!="8ab8601cd7be1c83ddbcd227dfcfbb670dcbbeb5"||
            root.GetProperty("tree").GetString()!="cc09ec49d927c19f2461294290bfb404287af7b0"||
            root.GetProperty("run").GetInt64()!=52860466475L||root.GetProperty("artifact").GetInt64()!=18285023638L||
            root.GetProperty("artifact_sha256").GetString()!="21b2197aada47287f274a426be39c8bd42c84891c3dbd7ff2a5c90383d180e5c")
            throw new InvalidDataException("Unexpected expanded snapshot source.");
        var seen=new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
        foreach(var entry in root.GetProperty("images").EnumerateArray()){
            string asset=entry.GetProperty("asset").GetString()??throw new InvalidDataException("Missing snapshot name.");
            if(!seen.Add(asset)||!asset.EndsWith(".png",StringComparison.Ordinal)||asset.IndexOfAny(new[]{'/','\\'})>=0)
                throw new InvalidDataException("Unsafe snapshot name.");
            using var stream=Resource(asset);using var bytes=new MemoryStream();stream.CopyTo(bytes);
            if(!Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes.ToArray())).Equals(entry.GetProperty("sha256").GetString(),StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Expanded snapshot digest differs.");
            bytes.Position=0;
            var decoded=BitmapDecoder.Create(bytes,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
            if(decoded.Frames.Count!=1||decoded.Frames[0].PixelWidth!=entry.GetProperty("width").GetInt32()||decoded.Frames[0].PixelHeight!=entry.GetProperty("height").GetInt32())
                throw new InvalidDataException("Expanded snapshot dimensions differ.");
        }
        if(seen.Count!=15)throw new InvalidDataException("Incomplete native sample set.");
    }
    internal static void VerifyAndCapture(string directory)
    {
        if (!StudioTypography.PackagedFacesSelected)
            throw new InvalidOperationException("Expected the exact bundled Inter Regular/Medium/SemiBold/Bold faces.");
        VerifyExpandedAssets();
        var tokens=Design.Value;
        for(int width=1;width<=850;width++){
            var core=Layout(tokens,width,false,false).Core;
            foreach(bool media in new[]{false,true})foreach(bool activity in new[]{false,true}){
                var layout=Layout(tokens,width,media,activity);
                if(layout.Core!=core||Math.Abs(layout.Core.Left+layout.Core.Right-width)>1||
                   layout.Media is Rect m&&(m.Left<0||m.Right+tokens.Gap>core.Left)||
                   layout.Activity is Rect a&&(a.Right>width||core.Right+tokens.Gap>a.Left))
                    throw new InvalidOperationException("Island 3 shared geometry invalid.");
            }
        }
        var output=Path.Combine(directory,"island3-constructor-qa");
        Directory.CreateDirectory(output);
        foreach(var frame in new[]{"compact","track","timer-demo","media-timer-demo","discord-demo","telegram-demo","multi-demo"}){
            var picture=Render(frame,0);
            if(picture.Width<tokens.Envelope||picture.Height<tokens.Height||picture.Width>tokens.Envelope+2||picture.Height>tokens.Height+2)
                throw new InvalidOperationException("Island 3 preview bounds invalid.");
            var visual=new DrawingVisual();using(var dc=visual.RenderOpen()){
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(24,25,35)),null,new Rect(0,0,tokens.Envelope+40,86));
                dc.DrawImage(picture,new Rect(20,24,tokens.Envelope,tokens.Height));
            }
            var bitmap=new RenderTargetBitmap(tokens.Envelope+40,86,96,96,PixelFormats.Pbgra32);
            bitmap.Render(visual);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream=new FileStream(Path.Combine(output,frame+".png"),FileMode.CreateNew,FileAccess.Write,FileShare.None);
            encoder.Save(stream);
        }
    }

}
