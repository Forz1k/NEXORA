using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private const int WallpaperStudioThumbnailSide = 320;
    private const int WallpaperStudioCacheEntries = 64;
    private readonly HashSet<Image> wallpaperStudioImages = new();
    private readonly Dictionary<WallpaperEntry, BitmapSource?> wallpaperStudioCache = new();
    private readonly Queue<WallpaperEntry> wallpaperStudioCacheOrder = new();
    private bool wallpaperStudioRefreshQueued;
    private bool wallpaperStudioDecodeInFlight;

    private void WallpaperStudioThumbnailLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Image image) return;
        if (wallpaperStudioImages.Add(image))
        {
            image.Unloaded += WallpaperStudioThumbnailUnloaded;
            image.DataContextChanged += WallpaperStudioThumbnailContextChanged;
            image.IsVisibleChanged += WallpaperStudioThumbnailContextChanged;
        }
        BindCachedStudioTile(image);
        QueueWallpaperStudioThumbnails();
    }

    private void BindCachedStudioTile(Image image)
    {
        var entry=image.DataContext switch{GalleryCard g=>g.Item.Picture,WallCollectionCard c=>c.Cover,_=>null};
        var owner=image.DataContext is WallCollectionCard?(FrameworkElement)CollectionTools:MediaGrid;
        if(safeMode || !image.IsLoaded || !image.IsVisible || entry==null || !owner.IsVisible ||
            image.Parent is not FrameworkElement container || !wallpaperStudioCache.TryGetValue(entry,out var decoded) || decoded==null ||
            FindWallpaperStudioViewport(owner) is not {} viewport || !WallpaperStudioTileInView(container,viewport))return;
        // Only previously validated, frozen PNGs. No file reads in a layout, visibility or recycle callback.
        image.Source=decoded; image.Tag=entry;
    }

    private void WallpaperStudioThumbnailUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Image image) return;
        wallpaperStudioImages.Remove(image);
        image.Unloaded -= WallpaperStudioThumbnailUnloaded;
        image.DataContextChanged -= WallpaperStudioThumbnailContextChanged;
        image.IsVisibleChanged -= WallpaperStudioThumbnailContextChanged;
        image.Source = null;
        image.Tag = null;
    }

    private void WallpaperStudioThumbnailContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is Image image && e.Property == DataContextProperty)
        {
            image.Source = null;
            image.Tag = null;
        }
        if (sender is Image current) BindCachedStudioTile(current);
        QueueWallpaperStudioThumbnails();
    }

    private void WallpaperStudioGalleryScrolled(object sender, ScrollChangedEventArgs e) =>
        QueueWallpaperStudioThumbnails();

    private void QueueWallpaperStudioThumbnails()
    {
        if (wallpaperStudioRefreshQueued || Dispatcher.HasShutdownStarted || WallpaperList is null) return;
        wallpaperStudioRefreshQueued = true;
        Dispatcher.BeginInvoke(new Action(RefreshWallpaperStudioThumbnails), DispatcherPriority.Background);
    }

    private async void RefreshWallpaperStudioThumbnails()
    {
        wallpaperStudioRefreshQueued = false;
        // Releasing offscreen image references keeps the live tile working set bounded. The cache
        // itself holds only small frozen thumbnails and reuses them when scrolling back.
        var viewport = WallpaperPage.IsVisible && !safeMode && WallpaperListViewToggle.IsChecked != true
            ? FindWallpaperStudioViewport(WallpaperList) : null;
        var collectionViewport = CollectionTiles.IsVisible && !safeMode ? FindWallpaperStudioViewport(CollectionTools) : null;
        var mediaViewport = MediaGrid.IsVisible && !safeMode ? FindWallpaperStudioViewport(MediaGrid) : null;
        WallpaperEntry? pending = null;
        foreach (var image in wallpaperStudioImages.ToArray())
        {
            var card = image.DataContext as GalleryCard;
            var collection = image.DataContext as WallCollectionCard;
            var target = collection != null ? collectionViewport : card == null ? viewport : mediaViewport;
            var entry = collection?.Cover ?? card?.Item.Picture ?? image.DataContext as WallpaperEntry;
            if (card != null && entry == null)
            {
                if (!Equals(image.Tag, card.Item.Key))
                {
                    image.Source = null;
                    image.Tag = card.Item.Key;
                }
                if (target != null && image.Parent is FrameworkElement tile && WallpaperStudioTileInView(tile, target))
                {
                    if (card.Item.Animation != null) await LoadGifTile(image, card);
                    else if (card.Item.Video != null) _ = LoadVideoPoster(image, card);
                }
                else image.Source = null;
                continue;
            }
            if (target is null || entry == null || !WallpaperStudioTileInView((card!=null || collection!=null) && image.Parent is FrameworkElement container ? container : image, target))
            {
                if (card != null && target != null && image.Tag is WallpaperEntry retained && retained == entry && wallpaperStudioCache.ContainsKey(retained)) continue;
                if (image.Source is not null) image.Source = null;
                if (image.Tag is not null) image.Tag = null;
                continue;
            }

            if (image.Tag is string || image.Tag is WallpaperEntry rendered && rendered != entry)
            {
                image.Source = null;
                image.Tag = null;
            }
            if (image.Tag is WallpaperEntry && (image.Source is not null ||
                wallpaperStudioCache.TryGetValue(entry,out var prior) && prior is null)) continue;
            if (wallpaperStudioCache.TryGetValue(entry, out var cached))
            {
                image.Source = cached;
                image.Tag = entry;
            }
            else pending ??= entry;
        }

        if (pending is null || wallpaperStudioDecodeInFlight || Dispatcher.HasShutdownStarted) return;
        wallpaperStudioDecodeInFlight = true;
        var source = pending;
        try
        {
            var library = WallLibrary;
            BitmapSource? thumbnail = await Task.Run(() => ReadWallpaperStudioThumbnail(library, source));
            if (wallpaperStudioCache.Count >= WallpaperStudioCacheEntries)
                wallpaperStudioCache.Remove(wallpaperStudioCacheOrder.Dequeue());
            wallpaperStudioCache[source] = thumbnail;
            wallpaperStudioCacheOrder.Enqueue(source);
        }
        finally
        {
            wallpaperStudioDecodeInFlight = false;
            QueueWallpaperStudioThumbnails();
        }
    }

    private static BitmapSource? ReadWallpaperStudioThumbnail(WallpaperLibrary library, WallpaperEntry entry)
    {
        try
        {
            // Validate path, size, PNG encoding, dimensions and content hash with the existing
            // library before passing local data to WPF. Do not retain source bytes in the gallery.
            var png = library.Read(entry);
            using var stream = new MemoryStream(png.Bytes, writable: false);
            var scaled = new BitmapImage();
            scaled.BeginInit();
            scaled.CacheOption = BitmapCacheOption.OnLoad;
            scaled.StreamSource = stream;
            if (png.Width >= png.Height)
                scaled.DecodePixelWidth = Math.Min(png.Width, WallpaperStudioThumbnailSide);
            else
                scaled.DecodePixelHeight = Math.Min(png.Height, WallpaperStudioThumbnailSide);
            scaled.EndInit();
            if (scaled.PixelWidth > WallpaperStudioThumbnailSide || scaled.PixelHeight > WallpaperStudioThumbnailSide)
                return null;
            scaled.Freeze();
            return scaled;
        }
        catch (Exception ex) when (IsWallpaperError(ex) || ex is InvalidOperationException ||
            ex is System.Runtime.InteropServices.COMException || ex is ArgumentException || ex is FormatException)
        {
            return null; // An invalid/corrupt copy keeps its truthful PNG placeholder in the gallery.
        }
    }

    private static ScrollContentPresenter? FindWallpaperStudioViewport(DependencyObject node)
    {
        if (node is ScrollContentPresenter viewport) return viewport;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            if (FindWallpaperStudioViewport(VisualTreeHelper.GetChild(node, i)) is { } result) return result;
        }
        return null;
    }

    private static bool WallpaperStudioTileInView(FrameworkElement image, FrameworkElement viewport)
    {
        if (!image.IsLoaded || !image.IsVisible || image.ActualWidth <= 0 || image.ActualHeight <= 0 ||
            viewport.ActualWidth <= 0 || viewport.ActualHeight <= 0) return false;
        try
        {
            Rect bounds = image.TransformToAncestor(viewport).TransformBounds(
                new Rect(0, 0, image.ActualWidth, image.ActualHeight));
            return bounds.IntersectsWith(new Rect(0, -180, viewport.ActualWidth, viewport.ActualHeight + 360));
        }
        catch (InvalidOperationException)
        {
            return false; // Tile was recycled while the gallery was being measured.
        }
    }
}
