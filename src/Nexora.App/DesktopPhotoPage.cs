using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Nexora.Core;

namespace Nexora.App;

internal sealed record PreparedDesktopPhoto(WallpaperPng Png,BitmapSource Preview);
internal static class DesktopPhotoImport
{
    internal static PreparedDesktopPhoto Prepare(string path,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var input=WallpaperLibrary.ReadPhotoPng(path);
        token.ThrowIfCancellationRequested();
        var scaled=MainWindow.DecodeWallpaper(input,maximumPreviewSide:512);
        var clean=StillWallpaperImport.EncodeCleanBitmap(scaled,DesktopPhotoStore.MaxPngBytes,token);
        var parsed=WallpaperLibrary.ParsePhotoSnapshot(clean.Bytes);
        token.ThrowIfCancellationRequested();
        var bitmap=MainWindow.DecodeWallpaper(parsed,original:true);
        if(bitmap.PixelWidth!=parsed.Width||bitmap.PixelHeight!=parsed.Height)
            throw new InvalidDataException("Normalized photo dimensions disagree.");
        return new(parsed,bitmap);
    }
}

public partial class MainWindow
{
    private PreparedDesktopPhoto? photoDraft;
    private CancellationTokenSource? photoDecode;
    private long photoSelectionGeneration;
    private Func<bool>? photoHostedPublishConsent;
    // Private QA chooser only; the same path selection and preview handler runs in the isolated hosted fixture.
    private Func<string?>? photoHostedPicker;
    private bool PhotoUiAvailable=>ready&&!safeMode&&!readOnly&&IsVisible&&WindowState!=WindowState.Minimized&&
        WidgetsPage.IsVisible&&!gaming&&desktopNotificationsActive&&!desktopSessionLocked&&DesktopWidgetControls.IsEnabled;

    private void DropPhotoDraft()
    {
        photoSelectionGeneration++;
        photoDecode?.Cancel();photoDraft=null;
        if(DesktopPhotoPreview is null)return;
        DesktopPhotoPreview.Source=null;DesktopPhotoPreview.Visibility=Visibility.Collapsed;
        DesktopPhotoPublish.IsEnabled=false;
    }

    private void RefreshPhotoProtection()
    {
        if(DesktopPhotoPreview is null)return;
        if(!PhotoUiAvailable)DropPhotoDraft();
        DesktopPhotoChoose.IsEnabled=PhotoUiAvailable&&photoDecode is null;
        DesktopPhotoPublish.IsEnabled=PhotoUiAvailable&&photoDraft is not null;
    }

    private static OpenFileDialog CreateDesktopPhotoDialog()=>new()
    {
        Filter="PNG image|*.png",CheckFileExists=true,CheckPathExists=true,Multiselect=false,
        AddToRecent=false,DereferenceLinks=false
    };

    private async void ChooseDesktopPhotoClicked(object sender,RoutedEventArgs e)
    {
        if(!PhotoUiAvailable||photoDecode is not null)return;
        long generation=photoSelectionGeneration;
        string? selected;
        if(photoHostedPicker is {} picker)selected=picker();
        else
        {
            var dialog=CreateDesktopPhotoDialog();
            selected=dialog.ShowDialog(this)==true?dialog.FileName:null;
        }
        if(selected is null||!PhotoUiAvailable||generation!=photoSelectionGeneration)return;
        await PrepareDesktopPhotoAsync(selected);
    }

    private async Task PrepareDesktopPhotoAsync(string path)
    {
        if(!PhotoUiAvailable||photoDecode is not null)return;
        DropPhotoDraft();long generation=photoSelectionGeneration;
        using var cancel=new CancellationTokenSource();photoDecode=cancel;RefreshPhotoProtection();
        try
        {
            var result=await Task.Run(()=>DesktopPhotoImport.Prepare(path,cancel.Token));
            if(!PhotoUiAvailable||generation!=photoSelectionGeneration||cancel.IsCancellationRequested)return;
            photoDraft=result;DesktopPhotoPreview.Source=result.Preview;DesktopPhotoPreview.Visibility=Visibility.Visible;
            DesktopWidgetStatus.Text=TranslateStudio("Фото готово к предпросмотру. На рабочем столе ничего не изменено.");
        }
        catch(OperationCanceledException){}
        catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException or
            ArgumentException or FormatException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {if(PhotoUiAvailable&&generation==photoSelectionGeneration)DesktopWidgetStatus.Text=TranslateStudio("Фото не открыто. Нужен локальный чистый PNG RGB/RGBA до 2048 пикселей и 4 МБ.");}
        finally{photoDecode=null;RefreshPhotoProtection();}
    }

    private void PublishDesktopPhotoClicked(object sender,RoutedEventArgs e)
    {
        if(!PhotoUiAvailable||photoDraft is not {} draft)return;
        try
        {
            if(desktopWidgetSnapshot is not {} layout||ReadDesktopWidgetFile()?.SequenceEqual(layout)!=true||
                JsonSerializer.Deserialize<DesktopWidgetPlacement[]>(layout,DesktopWidgetLayout.Json)?.Any(p=>p.Kind=="photo")!=true)
            {DesktopWidgetStatus.Text=TranslateStudio("Сначала сохрани раскладку с фотокарточкой.");return;}
            long generation=photoSelectionGeneration;
            bool confirm=photoHostedPublishConsent?.Invoke()??MessageBox.Show(this,TranslateStudio("Показать выбранное фото на рабочем столе? Сохранится отдельная локальная копия без исходного пути и метаданных."),
                TranslateStudio("Фотокарточка"),MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
            if(!confirm)return;
            if(!PhotoUiAvailable||generation!=photoSelectionGeneration||!ReferenceEquals(draft,photoDraft)||
                desktopWidgetSnapshot?.SequenceEqual(layout)!=true||ReadDesktopWidgetFile()?.SequenceEqual(layout)!=true)
            {DesktopWidgetStatus.Text=TranslateStudio("Состояние изменилось. Фото не передано.");return;}
            new DesktopPhotoStore(store.DirectoryPath).Publish(layout,draft.Png);
            (desktopWidgets as DesktopWidgetHost)?.ReloadPhoto();DropPhotoDraft();
            DesktopWidgetStatus.Text=TranslateStudio("Фото передано локально. Для фонового Runtime перечитай настройки рабочего стола в трее.");
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {DesktopWidgetStatus.Text=TranslateStudio("Не удалось передать фото. Исходный файл не изменён.");}
    }

    private void RevokeDesktopPhotoClicked(object sender,RoutedEventArgs e)
    {
        if(!ready||safeMode||readOnly||!IsVisible||!WidgetsPage.IsVisible)return;
        DropPhotoDraft();
        try
        {
            new DesktopPhotoStore(store.DirectoryPath).Revoke();
            (desktopWidgets as DesktopWidgetHost)?.ReloadPhoto();
            DesktopWidgetStatus.Text=TranslateStudio("Фото отозвано. Фоновая карточка очистится при ближайшей проверке.");
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {DesktopWidgetStatus.Text=TranslateStudio("Не удалось отозвать фото. Убери карточку или останови рабочий стол в трее.");}
    }
}
