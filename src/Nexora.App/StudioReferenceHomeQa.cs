using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Nexora.App;

// Hosted renders of the real Studio tree in an empty profile. No desktop capture, no invented readings.
public partial class MainWindow
{
    private static IEnumerable<TextBlock> HomeTexts(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is TextBlock text) yield return text;
            foreach (var nested in HomeTexts(child)) yield return nested;
        }
    }

    internal async Task VerifyReferenceHomeAsync(string directory)
    {
        string views = Directory.CreateDirectory(Path.Combine(directory, "views")).FullName;
        var frames = new List<object>();
        var problems = new List<string>();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        // Share of one logical processor used by this process, software rendering included.
        async Task<double> Load()
        {
            using var self = System.Diagnostics.Process.GetCurrentProcess();
            var before = self.TotalProcessorTime; var watch = System.Diagnostics.Stopwatch.StartNew();
            await Task.Delay(5000);
            self.Refresh();
            return Math.Round(100 * (self.TotalProcessorTime - before).TotalMilliseconds / watch.Elapsed.TotalMilliseconds, 1);
        }
        var host = new Canvas { ClipToBounds = true };
        Content = null;
        host.Children.Add(StudioRoot);
        Content = host;
        async Task Idle() { await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle); UpdateLayout(); }
        async Task Size(int width, int height)
        {
            StudioRoot.Width = width;
            StudioRoot.Height = height;
            await Idle(); ResizeLayout(); await Idle(); ResizeLayout(); await Idle();
        }
        Rect Bounds(FrameworkElement element) => new(element.TranslatePoint(new Point(), StudioRoot), element.RenderSize);
        void Save(string name, double scale)
        {
            var image = new RenderTargetBitmap((int)Math.Ceiling(StudioRoot.ActualWidth * scale), (int)Math.Ceiling(StudioRoot.ActualHeight * scale),
                96 * scale, 96 * scale, PixelFormats.Pbgra32);
            image.Render(StudioRoot);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var output = new FileStream(Path.Combine(views, name + ".png"), FileMode.CreateNew);
            encoder.Save(output);
            frames.Add(new { name, atSeconds = Math.Round(clock.Elapsed.TotalSeconds, 1), width = StudioRoot.ActualWidth, height = StudioRoot.ActualHeight, scale });
        }

        Change(prefs with { Theme = "Dark", Accent = "#9D87FF", ReduceMotion = true });
        HomeNav.IsChecked = true;
        await Size(1500, 800);
        // The hosted job plays its own labelled test track in a browser; the city is a public place name, not a user's.
        SaveHomeSources(homeSources with { Media = true });
        SyncHomeSources();
        string weather = "not requested";
        try
        {
            var cities = await SearchCities("Челябинск", "ru");
            if (cities.Length > 0) { UseWeatherCity(cities[0]); await Task.Delay(2500); weather = HomeWeatherCity.Text + " " + HomeWeatherValue.Text + " " + HomeWeatherDetail.Text; }
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or JsonException) { weather = ex.GetType().Name; }
        double loudest = 0;
        for (int i = 0; i < 60 && (homeTrack is not { Present: true, Playing: true, Cover: not null } || i < 40); i++) { await Task.Delay(150); loudest = Math.Max(loudest, homePeaks?.Peak ?? 0); }
        var media = new { homeTrack?.Present, homeTrack?.Title, homeTrack?.Artist, homeTrack?.Playing, cover = homeTrack?.Cover?.Length, loudest };
        // Let the ordinary five-second sampler supply its own values.
        for (int i = 0; i < 40 && double.IsNaN(HomeCpuGauge.Reading); i++) await Task.Delay(300);

        foreach (var (width, height, scale) in new[] { (1500, 800, 1d), (1400, 870, 1d), (1280, 720, 1d), (1920, 1080, 1d), (2560, 1440, 1d),
            (1024, 720, 1d), (760, 620, 1d), (1920, 1080, 1.25), (1280, 720, 1.5) })
        {
            await Size(width, height);
            PageScroll.ScrollToTop();
            await Idle();
            string name = $"home-{width}x{height}" + (scale == 1 ? "" : $"@{scale * 100:F0}");
            bool wide = Grid.GetColumn(HomeWeather) == 1;
            if (width >= 1280)
            {
                if (HomeCharacterLayer.Visibility != Visibility.Visible || HomeCharacter.ActualHeight < height * .7) problems.Add(name + ": character");
                if (Bounds(HomeWeather).Bottom > height || Bounds(HomeSystem).Bottom > height) problems.Add(name + ": first screen overflow");
                if (Bounds(HomeTiles).Right > Bounds(HomeWeather).Right) problems.Add(name + ": tiles");
            }
            if (PageScroll.ExtentWidth > PageScroll.ViewportWidth + 1) problems.Add(name + ": horizontal overflow");
            foreach (var text in HomeTexts(ReferenceHome).Where(t => t.IsVisible && t.TextWrapping == TextWrapping.NoWrap && t.Text.Length > 0))
            {
                var need = new FormattedText(text.Text, System.Globalization.CultureInfo.CurrentUICulture, text.FlowDirection,
                    new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch), text.FontSize, Brushes.Black, 1).WidthIncludingTrailingWhitespace;
                if (need > text.ActualWidth + 1.5) problems.Add($"{name}: trimmed '{(text == HomeGreeting ? "greeting" : text.Text)}'");
            }
            Save(name, scale);
            frames.Add(new { name = name + ":geometry", wide, banner = Bounds(HomeBanner).ToString(), tiles = Bounds(HomeTiles).ToString(),
                system = Bounds(HomeSystem).ToString(), weather = Bounds(HomeWeather).ToString(), character = Bounds(HomeCharacter).ToString(),
                search = Bounds(StudioSearchButton).ToString() });
        }

        await Size(1500, 800);
        await Idle();
        double loadPlaying = await Load();
        homeMedia?.Send(WindowsMediaReader.Command.Toggle);
        for (int i = 0; i < 25 && homeTrack is { Playing: true }; i++) await Task.Delay(200);
        bool paused = homeTrack is { Present: true, Playing: false };
        await Idle(); double loadPaused = await Load(); Save("home-paused", 1);
        ShowMoreNavigation(true); await Idle(); Save("home-more", 1); ShowMoreNavigation(false);
        StudioNavCompact.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); await Idle(); await Idle(); Save("home-rail", 1);
        StudioNavCompact.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); await Idle(); await Idle();
        PageScroll.ScrollToVerticalOffset(700); await Idle(); await Idle(); Save("home-details", 1); PageScroll.ScrollToTop();
        foreach (var (route, name) in new[] { (LooksNav, "appearance"), (WallpaperNav, "wallpapers"), (WidgetsNav, "widgets"), (ModesNav, "profiles"),
            (DiagnosticsNav, "system"), (SystemCareNav, "cleanup"), (GamingNav, "games"), (SettingsNav, "settings"), (ToolsNav, "tools") })
        {
            route.IsChecked = true;
            await Idle(); await Task.Delay(250); await Idle();
            Save("page-" + name, 1);
        }
        ShowMoreNavigation(false); StudioNavScroll.ScrollToTop();
        foreach (var (link, name) in new[] { (AuroraLink, "aurora"), (DeviceLink, "devices"), (WorkflowLink, "automations"), (IslandLink, "island"), (BrowserLink, "browser") })
        {
            if (link == BrowserLink) OpenBrowserSection(link, new RoutedEventArgs()); else OpenModuleShortcut(link, new RoutedEventArgs());
            await Idle(); await Task.Delay(250); await Idle();
            Save("page-" + name, 1);
            if (link == IslandLink)
            {
                var before = islandLook;
                string originalFrame=islandFrame;islandFrame="home";ShowIslandLook();
                if (before.Theme == 0 && before.Opacity == 100 && islandFrame == "home")
                {
                    string expected = SystemParameters.HighContrast ? "home-aurora.png" : "home-aurora-smoked.png";
                    if (islandPreview?.Source is not BitmapImage preview || !preview.UriSource.ToString().EndsWith(expected, StringComparison.Ordinal) || islandPreview.Opacity != 1)
                        problems.Add("island nominal preview alpha variant");
                }
                ChangeIslandLook(before with { Theme = 3, Scale = 115, Opacity = 90, Edge = true, Click = true });
                await Task.Delay(400); await Idle(); Save("page-island-sakura", 1);
                if (islandFrame == "home" && (islandPreview?.Source is not BitmapImage custom || !custom.UriSource.ToString().EndsWith("home-sakura.png", StringComparison.Ordinal) || Math.Abs(islandPreview.Opacity - .9) > .001))
                    problems.Add("island custom opacity preview double attenuation");
                if (ReadIslandLook() != islandLook) problems.Add("island look was not stored");
                var beforeBehavior = islandBehavior;
                if (beforeBehavior != new IslandBehavior()) problems.Add("island behavior default" );
                ChangeIslandBehavior(beforeBehavior with { Border = 5, Speed = 150, Brightness = 80, Glow = 60, Thickness = 2, Reverse = true, AutoLeave = true, KeepOpen = true, Reduced = true });
                await Task.Delay(400); await Idle();
                if (ReadIslandBehavior() != islandBehavior || ReadIslandLook() != islandLook) problems.Add("island behavior was not stored separately");
                PageScroll.ScrollToVerticalOffset(350); await Idle(); Save("page-island-rgb", 1); PageScroll.ScrollToTop();
                ChangeIslandBehavior(beforeBehavior); await Task.Delay(400); await Idle();
                if (ReadIslandBehavior() != beforeBehavior) problems.Add("island behavior restore");
                if (IslandDigest is null) problems.Add("no bundled island");
                else
                {
                    ToggleIsland(); for (int i = 0; i < 40 && IslandWindow == IntPtr.Zero; i++) await Task.Delay(100);
                    if (IslandWindow == IntPtr.Zero) problems.Add("island did not start from Studio");
                    ShowIslandRun(); await Idle(); Save("page-island-running", 1);
                    ToggleIsland(); for (int i = 0; i < 40 && IslandWindow != IntPtr.Zero; i++) await Task.Delay(100);
                    if (IslandWindow != IntPtr.Zero) problems.Add("island did not close from Studio");
                }
                islandFrame=originalFrame;ChangeIslandLook(before);ShowIslandLook();await Task.Delay(400);await Idle();
            }
            if (link == AuroraLink && auroraInput is not null)
            {
                auroraInput.Text = "расскажи анекдот"; AskAurora(); await Idle(); Save("page-aurora-reply", 1);
            }
        }
        HomeNav.IsChecked = true;
        Change(prefs with { Theme = "Light" }); await Idle(); await Idle(); Save("home-light", 1);
        File.WriteAllText(Path.Combine(views, "result.json"), JsonSerializer.Serialize(new { commit = Environment.GetEnvironmentVariable("GITHUB_SHA"), weather, media, paused, loadPlaying, loadPaused, tier = RenderCapability.Tier >> 16, frames, problems },
            new JsonSerializerOptions { WriteIndented = true }));
    }
}
