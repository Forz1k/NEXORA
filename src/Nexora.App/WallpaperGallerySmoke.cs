using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private void VerifyGalleryVirtualizationSmoke()
    {
        if (!safeMode || MediaGrid.Items.Count != 0)
            throw new InvalidOperationException("Gallery scale smoke requires an empty isolated library.");
        var previous = MediaGrid.ItemsSource;
        var previousCatalog = catalogItems;
        var previousRows = galleryRows;
        int previousSort = MediaSort.SelectedIndex;
        string previousQuery = MediaQuery.Text;
        galleryLoading = true; // Geometry-only fixtures have no paths and never request previews.
        try
        {
            WallpaperNav.IsChecked = true;
            UpdateLayout();
            foreach (int total in new[] { 100, 500, 1000, 5000 })
            {
                var entries = new ObservableCollection<GalleryCard>(Enumerable.Range(0, total)
                    .Select(i => new GalleryCard(new StudioItem($"gallery-probe-{i}", $"Карточка {i}", "PNG", 1), "")));
                MediaGrid.ItemsSource = entries;
                MediaGrid.UpdateLayout();
                var panel = FindGalleryGrid(MediaGrid) ?? throw new InvalidOperationException("Gallery items panel missing.");
                panel.SetVerticalOffset(0);
                MediaGrid.UpdateLayout();
                int count = VisualTreeHelper.GetChildrenCount(panel);
                if (panel.ScrollOwner == null || panel.ViewportHeight <= 0 || count == 0 || count > 70 || count >= total ||
                    MediaGrid.ItemContainerGenerator.ContainerFromIndex(0) == null ||
                    MediaGrid.ItemContainerGenerator.ContainerFromIndex(total - 1) != null)
                    throw new InvalidOperationException("Gallery instantiated offscreen items.");

                var last = entries[^1];
                MediaGrid.SelectedItem = last;
                MediaGrid.ScrollIntoView(last);
                MediaGrid.UpdateLayout();
                if (MediaGrid.ItemContainerGenerator.ContainerFromItem(last) == null || panel.VerticalOffset <= 0 ||
                    VisualTreeHelper.GetChildrenCount(panel) > 70)
                    throw new InvalidOperationException("Gallery did not scroll to the distant selection.");
                entries.Move(total - 1, total - 2);
                entries.RemoveAt(total - 1);
                entries[total - 3] = entries[total - 3] with { Mark = "★" };
                MediaGrid.ScrollIntoView(last);
                MediaGrid.UpdateLayout();
                if (!ReferenceEquals(MediaGrid.SelectedItem, last) ||
                    MediaGrid.ItemContainerGenerator.ContainerFromItem(last) == null)
                    throw new InvalidOperationException("Gallery lost selection after sorting or removing other items.");
                panel.SetVerticalOffset(0);
                MediaGrid.UpdateLayout();
                if (MediaGrid.ItemContainerGenerator.ContainerFromIndex(0) == null ||
                    MediaGrid.ItemContainerGenerator.ContainerFromItem(last) != null)
                    throw new InvalidOperationException("Gallery kept distant containers after scrolling back.");
                entries.Clear();
                MediaGrid.UpdateLayout();
                if (VisualTreeHelper.GetChildrenCount(panel) != 0 || panel.VerticalOffset != 0)
                    throw new InvalidOperationException("Empty gallery retained its containers or scroll offset.");
                log.Write($"wallpaper_gallery_virtualized_{total}_{count}");
            }

            // Use the real search/sort controls on metadata fixtures. No media paths are populated.
            catalogItems = Enumerable.Range(0, 5000)
                .Select(i => new StudioItem($"gallery-probe-{i}", $"Карточка {i:D4}", "PNG", i + 1)).ToArray();
            MediaGrid.ItemsSource = galleryRows;
            FilterGallery();
            MediaGrid.UpdateLayout();
            MediaGrid.SelectedIndex = 0;
            var key = SelectedMedia?.Key;
            MediaSort.SelectedIndex = 1;
            MediaGrid.UpdateLayout();
            if (MediaGrid.Items.Count != 5000 || SelectedMedia?.Key != key ||
                (MediaGrid.Items[0] as GalleryCard)?.Item.Bytes != 5000)
                throw new InvalidOperationException("Large gallery sort changed selection or item order.");
            MediaQuery.Text = "Карточка 4321";
            MediaGrid.UpdateLayout();
            if (MediaGrid.Items.Count != 1 || SelectedMedia?.Key != "gallery-probe-4321")
                throw new InvalidOperationException("Large gallery search did not select the filtered item.");
            log.Write("wallpaper_gallery_large_search_and_sort_passed");
        }
        finally
        {
            catalogItems = previousCatalog;
            MediaQuery.Text = previousQuery;
            MediaSort.SelectedIndex = previousSort;
            galleryRows = previousRows;
            MediaGrid.ItemsSource = previous;
            galleryLoading = false;
        }
    }

    private static VirtualWallpaperGrid? FindGalleryGrid(DependencyObject root)
    {
        if (root is VirtualWallpaperGrid panel) return panel;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindGalleryGrid(VisualTreeHelper.GetChild(root, i)) is { } child) return child;
        return null;
    }
}
