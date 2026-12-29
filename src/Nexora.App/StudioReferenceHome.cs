using System;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace Nexora.App;

// Reference 02 home composition. Proportions were measured on the 826x408 crop of the central window;
// see docs/design/REFERENCE_LOCK.md. Every reading comes from the existing dashboard sampler.
public partial class MainWindow
{
    // The approved character file is supplied by the owner. Its absence is a supported state:
    // the composition widens and no substitute portrait is drawn.
    private const string AuroraPortraitUri = "pack://application:,,,/Nexora;component/Assets/Character/aurora-portrait.png";
    private bool auroraPortraitReady;

    private void InitializeReferenceHome()
    {
        auroraPortraitReady = LoadAuroraPortrait();
        PageScroll.ScrollChanged += (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, PageScroll)) FadeHomeAtmosphere();
        };
        PageScroll.SizeChanged += (_, _) => { if (ready && OverviewPage.IsVisible) LayoutReferenceHome(); };
        OverviewPage.IsVisibleChanged += (_, _) => SyncHomeAtmosphere();
    }

    private bool LoadAuroraPortrait()
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri(AuroraPortraitUri);
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelHeight = 1400;
            image.EndInit();
            image.Freeze();
            HomeCharacter.Source = image;
            return true;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or FileFormatException)
        { return false; }
    }

    private void SyncHomeHeading(bool home)
    {
        var state = home ? Visibility.Collapsed : Visibility.Visible;
        PageKicker.Visibility = PageTitle.Visibility = PageSubtitle.Visibility = state;
        if (home) RefreshHomeGreeting();
    }

    private void SyncHomeAtmosphere()
    {
        bool home = OverviewPage.IsVisible && !SystemParameters.HighContrast;
        HomeAtmosphere.Visibility = home ? Visibility.Visible : Visibility.Collapsed;
        SceneHeader.SetResourceReference(Border.BackgroundProperty, home ? "HomeHeader" : "ShellHeader");
        FadeHomeAtmosphere();
    }

    private void FadeHomeAtmosphere() =>
        HomeAtmosphere.Opacity = Math.Clamp(1 - PageScroll.VerticalOffset / 220, 0, 1);

    private void RefreshHomeGreeting()
    {
        int hour = DateTime.Now.Hour;
        bool en = studioOptions.English;
        string greeting = hour switch
        {
            >= 5 and < 12 => en ? "Good morning" : "Доброе утро",
            >= 12 and < 18 => en ? "Good afternoon" : "Добрый день",
            >= 18 and < 23 => en ? "Good evening" : "Добрый вечер",
            _ => en ? "Good night" : "Доброй ночи"
        };
        string user = Environment.UserName.Trim();
        HomeGreeting.Text = user.Length == 0 ? greeting : greeting + ", " + user;
        HomeStatus.Text = TranslateStudio(safeMode ? "Безопасный режим: изменения не сохраняются"
            : readOnly ? "Настройки доступны только для чтения"
            : gaming ? "Игровой режим активен"
            : "Ваше рабочее пространство готово к работе");
        ShellUserName.Text = user.Length == 0 ? "NEXORA" : user;
        ShellUserInitial.Text = ShellUserName.Text[..1].ToUpperInvariant();
    }

    private void OpenHomeTile(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id }) return;
        switch (id)
        {
            case "island": OpenModuleShortcut(IslandLink, e); break;
            case "wallpaper": WallpaperNav.IsChecked = true; break;
            case "widgets": WidgetsNav.IsChecked = true; break;
            case "aurora": OpenModuleShortcut(AuroraLink, e); break;
            case "modes": SelectBaseStudioRoute(ModesNav); break;
        }
    }

    private void ShowHomeReading(ProgressBar source, double? value)
    {
        StudioArcGauge gauge;
        TextBlock label;
        string name;
        if (source == BarCpu) { gauge = HomeCpuGauge; label = HomeCpuText; name = "CPU"; }
        else if (source == BarGpu) { gauge = HomeGpuGauge; label = HomeGpuText; name = "GPU"; }
        else if (source == BarRam) { gauge = HomeRamGauge; label = HomeRamText; name = "RAM"; }
        else return;
        double previous = gauge.Reading;
        gauge.BeginAnimation(StudioArcGauge.ReadingProperty, null);
        gauge.Reading = value ?? double.NaN;
        label.Text = value is double shown ? $"{shown:F0}%" : "—";
        AutomationProperties.SetName(label, name + " " + (value.HasValue ? label.Text : TranslateStudio("Недоступно")));
        if (source == BarRam) HomeRamDetail.Text = value.HasValue ? DashRam.Text : "";
        // Animate between two real readings only.
        if (value is double next && !double.IsNaN(previous) && StudioMotionAvailable && Math.Abs(next - previous) >= 1)
            gauge.BeginAnimation(StudioArcGauge.ReadingProperty, StudioEase(previous, next, 240));
    }

    private void LayoutReferenceHome()
    {
        double client = StudioClientWidth;
        double available = Math.Max(1, client - Sidebar.Width - (client >= 900 ? 56 : 38));
        double view = PageScroll.ActualHeight > 0 ? PageScroll.ActualHeight : StudioClientHeight - 62;
        bool wide = available >= 780;
        bool character = auroraPortraitReady && client >= 1080 && StudioClientHeight >= 600;

        // Weather and the character share the right column: 21% of the client, as in the reference.
        double side = wide ? Math.Clamp(client * .205, 190, 420) : 0;
        HomeSideColumn.Width = new GridLength(side);
        int span = wide && character ? 1 : 2;
        Grid.SetColumnSpan(HomeGreetingBlock, span);
        Grid.SetColumnSpan(HomeBanner, span);
        Grid.SetColumnSpan(HomeTiles, span);
        Grid.SetColumnSpan(HomeTelemetry, wide ? 1 : 2);
        Grid.SetRow(HomeWeather, wide ? 3 : 4);
        Grid.SetColumn(HomeWeather, wide ? 1 : 0);
        Grid.SetColumnSpan(HomeWeather, wide ? 1 : 2);
        HomeWeather.Margin = wide ? new Thickness(14, 0, 0, 0) : new Thickness(0, 14, 0, 0);

        bool pair = available >= 520;
        HomeSystemColumn.Width = pair ? new GridLength(1.17, GridUnitType.Star) : new GridLength(0);
        Grid.SetRow(HomeSystem, pair ? 0 : 1);
        Grid.SetColumn(HomeSystem, pair ? 1 : 0);
        HomeSystem.Margin = pair ? new Thickness(14, 0, 0, 0) : new Thickness(0, 14, 0, 0);

        double tileArea = wide && character ? available - side : available;
        HomeTiles.Columns = tileArea >= 560 ? 5 : tileArea >= 330 ? 3 : 2;
        bool oneRow = HomeTiles.Columns == 5;

        // Vertical shares of the workspace: 24.7 / 19.8 / 27% in the reference, slightly taller here
        // because the desktop window is 1.6:1 rather than the 2:1 concept crop.
        double banner = Math.Clamp(view * .27, 126, 320);
        double tile = Math.Clamp(view * .205, 98, 220);
        double module = Math.Clamp(view * .285, 164, 320);
        HomeBanner.Height = banner;
        double tilePadding = tileArea / HomeTiles.Columns < 165 ? 11 : 16;
        foreach (Button child in HomeTiles.Children)
        {
            child.Padding = new Thickness(tilePadding, 8, tilePadding, 8);
            child.Height = oneRow ? tile : 104;
            child.Margin = oneRow ? new Thickness(6, 0, 6, 0) : new Thickness(6, 0, 6, 12);
        }
        HomeMusic.MinHeight = HomeSystem.MinHeight = module;
        HomeWeather.MinHeight = wide ? module * .86 : 112;
        HomeWeather.VerticalAlignment = wide ? VerticalAlignment.Bottom : VerticalAlignment.Stretch;
        HomeBannerCopy.Width = Math.Clamp((wide && character ? available - side : available) * .32, 170, 330);

        HomeGreeting.FontSize = client >= 1700 ? 40 : client >= 1200 ? 34 : client >= 700 ? 28 : 23;
        double gauge = Math.Clamp(Math.Min(module - 66, (HomeSystemWidth(available, side, pair) - 76) / 3), 58, 150);
        foreach (var ring in new[] { HomeCpuGauge, HomeGpuGauge, HomeRamGauge })
        {
            ring.Width = ring.Height = gauge;
            ring.Thickness = gauge >= 100 ? 6 : 5;
        }
        foreach (var text in new[] { HomeCpuText, HomeGpuText, HomeRamText }) text.FontSize = Math.Clamp(gauge * .21, 14, 27);
        HomeRamDetail.Visibility = gauge >= 104 ? Visibility.Visible : Visibility.Collapsed;

        // One screen first; the detailed dashboard starts below it.
        ReferenceHome.MinHeight = wide ? Math.Max(0, view - 42) : 0;

        HomeCharacter.Visibility = character ? Visibility.Visible : Visibility.Collapsed;
        HomeCharacter.MaxWidth = client * .32;
        HomeCharacter.Height = StudioClientHeight * .84;
        HomeGlow.Width = client * .62;
        HomeGlow.Height = StudioClientHeight * 1.1;
    }

    private static double HomeSystemWidth(double available, double side, bool pair) =>
        pair ? (available - side - 14) * 1.17 / 2.17 : available;
}
