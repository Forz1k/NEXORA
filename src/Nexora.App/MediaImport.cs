using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private async void AddGalleryFiles(object sender, RoutedEventArgs e)
    {
        if (safeMode || readOnly || gaming || importCancellation != null) return;
        var dialog = new OpenFileDialog
        {
            Filter = "PNG, JPEG, WebP, BMP, GIF, MP4|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif;*.mp4",
            CheckFileExists = true, Multiselect = true, DereferenceLinks = false
        };
        if (dialog.ShowDialog(this) == true) await ImportGalleryFilesAsync(dialog.FileNames);
    }

    private async void DropGallery(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        if (ImportPanel.IsVisible) StagePendingWallFiles(files);
        else await ImportGalleryFilesAsync(files);
    }

    private sealed record GalleryImportReceipt(int Added, int Duplicates, int Failed, int Unsupported, int WebpUnavailable, bool Cancelled);

    // Shared by real Add/drop actions and isolated hosted WPF QA of those same imports.
    private async Task<GalleryImportReceipt?> ImportGalleryFilesAsync(string[] paths,string? destination=null,object? stageToken=null)
    {
        if (safeMode || readOnly || gaming || importCancellation != null || importInProgress) return null;
        if (paths.Length > MaxPngsPerImport) { BackgroundStatus.Text = "До 96 файлов за раз."; return null; }
        bool staged=stageToken!=null;
        if(staged && !StagedScopeIsCurrent(stageToken))return null;
        if(destination!=null && (!staged || !WallpaperCollections.Names(catalogItems,choices).Contains(destination,StringComparer.Ordinal)))return null;
        var basis=destination==null?null:new Dictionary<string,StudioChoice>(choices);
        var addedKeys=new List<string>();
        bool assignmentConflict=false;
        using var cancel = new CancellationTokenSource();
        importCancellation = cancel;
        GalleryTab(AddMedia, new());
        GalleryAdd.IsEnabled = ImportProjects.IsEnabled = false;
        CancelProjects.IsEnabled = true;
        int added = 0, duplicates = 0, failed = 0, unsupported = 0, webpUnavailable = 0;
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
                    string? key=null;
                    bool NewStill(WallpaperImportOutcome result){if(result.Added)key=result.Entry.FileName;return result.Added;}
                    bool ok = await Task.Run(() =>
                    {
                        switch (Path.GetExtension(path).ToLowerInvariant())
                        {
                            case ".mp4":
                                var status = videos.ImportVideo(path, cancel.Token,out key);
                                if (status == "библиотека заполнена") throw new InvalidDataException();
                                return status != "дубликат";
                            case ".gif": return gifs.AddGif(path, source => DecodeGif(source, cancel.Token),out key);
                            case ".jpg": case ".jpeg":
                                return NewStill(library.Import(path, ConvertJpeg(path)));
                            case ".webp": case ".bmp":
                                var normalized = StillWallpaperImport.Normalize(path, cancel.Token);
                                cancel.Token.ThrowIfCancellationRequested();
                                return NewStill(library.Import(path, normalized));
                            case ".png":
                                var png = WallpaperLibrary.ReadPng(path);
                                _ = DecodeWallpaper(png);
                                return NewStill(library.Import(path, png));
                            default: throw new InvalidDataException();
                        }
                    });
                    if (ok){added++;if(key!=null)addedKeys.Add(key);}else duplicates++;
                }
                catch (StillWallpaperCodecUnavailableException) { failed++; webpUnavailable++; }
                catch (UnsupportedStillWallpaperException) { failed++; unsupported++; }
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
                $"{TranslateStudio("Добавлено")} {added}   ·   {TranslateStudio("Дубликаты")} {duplicates}   ·   {TranslateStudio("Ошибки")} {failed}" +
                (unsupported == 0 ? "" : $"   ·   {TranslateStudio("Неподдерживаемый вариант изображения")} {unsupported}") +
                (webpUnavailable == 0 ? "" : $"   ·   {TranslateStudio("WebP: кодек WIC недоступен")} {webpUnavailable}");
            if(destination!=null && basis!=null && addedKeys.Count>0 && !cancel.IsCancellationRequested && failed==0 && StagedScopeIsCurrent(stageToken))
            {
                try{
                    // CAS against the exact choice state the owner saw, never update duplicate/previous media.
                    var next=new Dictionary<string,StudioChoice>(basis);
                    foreach(var key in addedKeys){
                        if(basis.ContainsKey(key)){assignmentConflict=true;break;}
                        next.Add(key,new StudioChoice(Collection:destination));
                    }
                    assignmentConflict=assignmentConflict || addedKeys.Count!=added || !Catalog.TrySaveChoices(basis,next);
                }catch(Exception ex) when(IsWallpaperError(ex)||ex is System.Text.Json.JsonException){assignmentConflict=true;}
                if(assignmentConflict)ProjectReport.Text+=" · "+TranslateStudio("Обои добавлены без назначения: коллекция изменилась или недоступна.");
            }
            else if(destination!=null && added>0)
                ProjectReport.Text+=" · "+TranslateStudio("Добавленные файлы оставлены без коллекции.");
            ReloadWallpapers();
            RefreshVideos();
            LoadGallery();
            if (failed == 0 && !assignmentConflict && !cancel.IsCancellationRequested && (!staged||StagedScopeIsCurrent(stageToken)))
            {
                MediaQuery.Clear();
                MediaType.SelectedIndex = 0;
                GalleryCollection.SelectedIndex = 0;
                GalleryTab(AllMedia, new());
            }
        }
        return new(added, duplicates, failed, unsupported, webpUnavailable, cancel.IsCancellationRequested);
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
