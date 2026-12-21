using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private void AddGalleryFiles(object sender, RoutedEventArgs e)
    {
        if (safeMode || readOnly || gaming || importCancellation != null) return;
        var dialog = new OpenFileDialog
        {
            Filter = "PNG, JPEG, GIF, MP4|*.png;*.jpg;*.jpeg;*.gif;*.mp4",
            CheckFileExists = true, Multiselect = true, DereferenceLinks = false
        };
        if (dialog.ShowDialog(this) == true) ImportGalleryFiles(dialog.FileNames);
    }

    private void DropGallery(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files) ImportGalleryFiles(files);
    }

    private async void ImportGalleryFiles(string[] paths)
    {
        if (safeMode || readOnly || gaming || importCancellation != null || importInProgress) return;
        if (paths.Length > MaxPngsPerImport) { BackgroundStatus.Text = "До 96 файлов за раз."; return; }
        using var cancel = new CancellationTokenSource();
        importCancellation = cancel;
        GalleryTab(AddMedia, new());
        GalleryAdd.IsEnabled = ImportProjects.IsEnabled = false;
        CancelProjects.IsEnabled = true;
        int added = 0, duplicates = 0, failed = 0;
        var library = WallLibrary;
        var gifs = Catalog;
        var videos = Projects;
        try
        {
            foreach (var path in paths)
            {
                if (cancel.IsCancellationRequested) break;
                ProjectReport.Text = $"{added + duplicates + failed + 1} / {paths.Length}   ·   {Path.GetFileName(path)}";
                try
                {
                    bool ok = await Task.Run(() =>
                    {
                        switch (Path.GetExtension(path).ToLowerInvariant())
                        {
                            case ".mp4":
                                var status = videos.ImportVideo(path, cancel.Token);
                                if (status == "библиотека заполнена") throw new InvalidDataException();
                                return status != "дубликат";
                            case ".gif": return gifs.AddGif(path, source => DecodeGif(source, cancel.Token));
                            case ".jpg": case ".jpeg":
                                return library.Import(path, ConvertJpeg(path)).Added;
                            case ".png":
                                var png = WallpaperLibrary.ReadPng(path);
                                _ = DecodeWallpaper(png);
                                return library.Import(path, png).Added;
                            default: throw new InvalidDataException();
                        }
                    });
                    if (ok) added++; else duplicates++;
                }
                catch (Exception ex) when (IsWallpaperError(ex) || ex is System.Runtime.InteropServices.ExternalException) { failed++; }
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            importCancellation = null;
            CancelProjects.IsEnabled = false;
            GalleryAdd.IsEnabled = ImportProjects.IsEnabled = !gaming;
            ProjectReport.Text = (cancel.IsCancellationRequested ? TranslateStudio("Остановлено") + " · " : "") +
                $"{TranslateStudio("Добавлено")} {added}   ·   {TranslateStudio("Дубликаты")} {duplicates}   ·   {TranslateStudio("Ошибки")} {failed}";
            ReloadWallpapers();
            RefreshVideos();
            LoadGallery();
            if (failed == 0 && !cancel.IsCancellationRequested)
            {
                MediaQuery.Clear();
                MediaType.SelectedIndex = 0;
                GalleryCollection.SelectedIndex = 0;
                GalleryTab(AllMedia, new());
            }
        }
    }

    private static WallpaperPng ConvertJpeg(string path)
    {
        using var input = WallpaperProjects.OpenLocalVideo(path);
        if (input.Length is < 4 or > WallpaperLibrary.MaxFileBytes || input.ReadByte() != 255 || input.ReadByte() != 216)
            throw new InvalidDataException();
        input.Position = 0;
        var decoder = new JpegBitmapDecoder(input, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnDemand);
        var frame = decoder.Frames[0];
        if (frame.PixelWidth > 8192 || frame.PixelHeight > 8192 || (long)frame.PixelWidth * frame.PixelHeight > 16777216)
            throw new InvalidDataException();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(new System.Windows.Media.Imaging.FormatConvertedBitmap(frame,
            System.Windows.Media.PixelFormats.Bgr24, null, 0), null, null, null));
        using var result = new MemoryStream();
        encoder.Save(result);
        return new(result.ToArray(), frame.PixelWidth, frame.PixelHeight);
    }
}
