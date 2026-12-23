using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    // This is an allowlist of shipped JPEG resources, not a path/URL supplied by a user.
    // Studio appearance and wallpaper library membership are independent.
    private sealed record BundledArtwork(string Id,string Name,int Width=1500,int Height=844);
    private static readonly BundledArtwork[] ShippedWallArt=[
        new("aurora","Liquid Aurora"),new("sakura","Сакура"),new("abyss","Бездна"),new("ember","Угли"),
        new("neon-rain","Неоновый дождь",768,512),new("forest-light","Лесной свет",768,512),
        new("northern-lights","Северное сияние",768,512),new("sakura-moon","Лунная сакура",768,512)
    ];
    private bool sceneCollectionBusy;
    private async void AddSceneCollection(object sender,RoutedEventArgs e)
    {
        if(sceneCollectionBusy || !ready || safeMode || readOnly || gaming || importCancellation is not null || importInProgress || batchBusy) return;
        sceneCollectionBusy=true; AddArtCollection.IsEnabled=WallSceneChoices.IsEnabled=false;
        try
        {
            int imported=0;
            foreach(var art in ShippedWallArt)
            {
                if(!IsLoaded || !await ImportBundledSceneAsync(art.Id,true)) break;
                imported++;
            }
            if(IsLoaded)
            {
                ReloadWallpapers();LoadGallery();
                BundledSceneStatus.Text=TranslateStudio("Коллекция в библиотеке")+": "+imported+" / "+ShippedWallArt.Length;
                RememberStudioNotice(BundledSceneStatus.Text);
            }
        }
        finally { sceneCollectionBusy=false; AddArtCollection.IsEnabled=WallSceneChoices.IsEnabled=!safeMode && !readOnly && !gaming; }
    }
    private void AddBundledScene(object sender, RoutedEventArgs e)
    {
        if (sender is Button {Tag: string id}) _ = ImportBundledSceneAsync(id);
    }
    private async Task<bool> ImportBundledSceneAsync(string id,bool fromCollection=false)
    {
        if (!ready || safeMode || readOnly || gaming || importCancellation is not null || importInProgress || batchBusy ||
            sceneCollectionBusy!=fromCollection || Array.Find(ShippedWallArt, x => x.Id == id) is not { } scene) return false;
        importInProgress=true;
        WallSceneChoices.IsEnabled=false;
        var library=WallLibrary;
        try
        {
            var uri=new Uri($"pack://application:,,,/Nexora;component/Assets/StudioScenes/{scene.Id}.jpg");
            using var stream=Application.GetResourceStream(uri)?.Stream ?? throw new InvalidDataException();
            if (stream.CanSeek && stream.Length>1024*1024) throw new InvalidDataException();
            using var bytes=new MemoryStream(); stream.CopyTo(bytes);
            byte[] data=bytes.ToArray();
            if(data.Length is 0 or >1024*1024) throw new InvalidDataException();
            var receipt=await Task.Run(() =>
            {
                using var input=new MemoryStream(data,false);
                var dec=new JpegBitmapDecoder(input, BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnLoad);
                var f=dec.Frames[0];
                if(f.PixelWidth!=scene.Width || f.PixelHeight!=scene.Height) throw new InvalidDataException();
                var enc=new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(f,PixelFormats.Bgr24,null,0),null,null,null));
                using var output=new MemoryStream(); enc.Save(output);
                return library.Import(scene.Name+".png",new(output.ToArray(),f.PixelWidth,f.PixelHeight));
            });
            if (!IsLoaded) return false;
            if(!fromCollection) { ReloadWallpapers(receipt.Entry); LoadGallery(); }
            BundledSceneStatus.Text=TranslateStudio(receipt.Added ? "Добавлено в библиотеку" : "Уже в библиотеке")+": "+TranslateStudio(scene.Name);
            if(!fromCollection) RememberStudioNotice(BundledSceneStatus.Text);
            return true;
        }
        catch(Exception ex) when (IsWallpaperError(ex) || ex is System.Runtime.InteropServices.ExternalException or UriFormatException)
        { BundledSceneStatus.Text=TranslateStudio("Не удалось добавить изображение."); return false; }
        finally { importInProgress=false; WallSceneChoices.IsEnabled=!sceneCollectionBusy && !safeMode && !readOnly && !gaming; }
    }
}
