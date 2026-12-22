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
    // Only the four shipped pack resources. No external URI, arbitrary path or desktop operation.
    private void AddBundledScene(object sender, RoutedEventArgs e)
    {
        if (sender is Button {Tag: string id}) _ = ImportBundledSceneAsync(id);
    }
    private async Task<bool> ImportBundledSceneAsync(string id)
    {
        if (!ready || safeMode || readOnly || gaming || importCancellation is not null || importInProgress || batchBusy ||
            Array.Find(Scenes, x => x.Id == id) is not { } scene) return false;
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
                if(f.PixelWidth!=1500 || f.PixelHeight!=844) throw new InvalidDataException();
                var enc=new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(f,PixelFormats.Bgr24,null,0),null,null,null));
                using var output=new MemoryStream(); enc.Save(output);
                return library.Import(scene.Name+".png",new(output.ToArray(),f.PixelWidth,f.PixelHeight));
            });
            if (!IsLoaded) return false;
            ReloadWallpapers(receipt.Entry);
            LoadGallery();
            BundledSceneStatus.Text=TranslateStudio(receipt.Added ? "Добавлено в библиотеку" : "Уже в библиотеке")+": "+TranslateStudio(scene.Name);
            RememberStudioNotice(BundledSceneStatus.Text);
            return true;
        }
        catch(Exception ex) when (IsWallpaperError(ex) || ex is System.Runtime.InteropServices.ExternalException or UriFormatException)
        { BundledSceneStatus.Text=TranslateStudio("Не удалось добавить изображение."); return false; }
        finally { importInProgress=false; WallSceneChoices.IsEnabled=!safeMode && !readOnly && !gaming; }
    }
}
