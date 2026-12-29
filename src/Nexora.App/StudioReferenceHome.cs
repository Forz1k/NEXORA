using System;
using System.IO;
using System.Linq;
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
    private bool auroraPortraitReady;
    private BitmapSource? auroraPortraitSoft;

    private static BitmapImage ReadPortrait(string file)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.UriSource = new Uri("pack://application:,,,/Nexora;component/Assets/Character/" + file);
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private void InitializeReferenceHome()
    {
        auroraPortraitReady = LoadAuroraPortrait();
        PageScroll.ScrollChanged += (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, PageScroll)) { FadeHomeAtmosphere(); PlaceHomeCharacter(); }
        };
        HomeSystem.SizeChanged += (_, _) => PlaceHomeCharacter();
        HomeWeather.SizeChanged += (_, _) => PlaceHomeCharacter();
        HomeCharacter.SizeChanged += (_, _) => PlaceHomeCharacter();
        PageScroll.SizeChanged += (_, _) => { if (ready && OverviewPage.IsVisible) LayoutReferenceHome(); };
        OverviewPage.IsVisibleChanged += (_, _) =>
        {
            SyncHomeAtmosphere();
            if (ready && OverviewPage.IsVisible) LayoutReferenceHome();
        };
    }

    private bool LoadAuroraPortrait()
    {
        try
        {
            HomeCharacter.Source = ReadPortrait("aurora-portrait.png");
            auroraPortraitSoft = ReadPortrait("aurora-portrait-soft.png");
            ShellAvatar.Fill = new ImageBrush(ReadPortrait("aurora-avatar.png")) { Stretch = Stretch.UniformToFill };
            return true;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or FileFormatException)
        { return false; }
    }

    private void SyncHomeHeading(bool home)
    {
        var state = home ? Visibility.Collapsed : Visibility.Visible;
        PageTitle.Visibility = PageSubtitle.Visibility = state; // no caption above the title: the lit menu entry already names the place
        if (home) RefreshHomeGreeting();
    }

    private void SyncHomeAtmosphere()
    {
        bool home = (OverviewPage.IsVisible || AuroraRoute) && !SystemParameters.HighContrast;
        HomeAtmosphere.Visibility = home ? Visibility.Visible : Visibility.Collapsed;
        bool contrast = SystemParameters.HighContrast;
        if (home || contrast) SceneHeader.SetResourceReference(Border.BackgroundProperty, home ? "HomeHeader" : "ShellHeader");
        else SceneHeader.Background = Brushes.Transparent; // still a hit target for dragging the window
        SceneHeader.BorderThickness = new Thickness(0, 0, 0, contrast ? 1 : 0);
        HomeCharacterLayer.Visibility = HomeCharacterShown ? Visibility.Visible : Visibility.Collapsed;
        ArrangeHomeHeader();
        FadeHomeAtmosphere();
    }

    // Her own workspace keeps the same large portrait. Text and forms stay in the free left part.
    private void SyncAuroraWorkspace()
    {
        bool shown = AuroraRoute && HomeCharacterShown;
        PageScroll.Padding = new Thickness(0, 0, shown ? HomePortraitWidth() * (1 - PortraitOverhang) - 10 : 0, 0);
        SizeHomeCharacter();
        SyncHomeAtmosphere();
        LayoutStudioFidelity();
        LayoutPrimaryNavigation();
        PlaceHomeCharacter();
    }

    private const double PortraitOverhang = .16; // the far shoulder leaves the frame, as in the reference
    private double homeScale = 1;

    private void SizeHomeCharacter()
    {
        double portrait = HomePortraitWidth();
        HomeCharacter.Width = portrait;
        HomeCharacter.Margin = new Thickness(0, 0, -portrait * PortraitOverhang, 0);
        HomeGlow.Width = StudioClientWidth * .62;
        HomeGlow.Height = StudioClientHeight * 1.1;
    }

    private void FadeHomeAtmosphere() =>
        HomeAtmosphere.Opacity = HomeCharacterLayer.Opacity = AuroraRoute ? 1 : Math.Clamp(1 - PageScroll.VerticalOffset / 260, 0, 1);

    private bool AuroraRoute => hubRoute is 33 or 36 or 37 && ReferenceHub.IsVisible;
    private bool HomeCharacterShown => auroraPortraitReady && (OverviewPage.IsVisible || AuroraRoute) && !SystemParameters.HighContrast &&
        StudioClientWidth >= 1080 && StudioClientHeight >= 600;

    // Follows the page, stays behind the lower cards and feeds the matching soft copy to the weather glass.
    private void PlaceHomeCharacter()
    {
        if (AuroraRoute) { HomeCharacter.RenderTransform = Transform.Identity; HomeCharacterLayer.Clip = null; return; }
        if (!HomeCharacterShown || HomeCharacter.ActualWidth < 1 || !HomeWeather.IsVisible) return;
        double offset = PageScroll.VerticalOffset;
        HomeCharacter.RenderTransform = new TranslateTransform(0, -offset);
        Rect Card(FrameworkElement card) => card.TransformToAncestor(StudioRoot).TransformBounds(new Rect(card.RenderSize));
        Rect weather = Card(HomeWeather), system = Card(HomeSystem);
        var cards = new GeometryGroup { FillRule = FillRule.Nonzero };
        cards.Children.Add(new RectangleGeometry(weather, 14 * homeScale, 14 * homeScale));
        cards.Children.Add(new RectangleGeometry(system, 14 * homeScale, 14 * homeScale));
        var clip = new CombinedGeometry(GeometryCombineMode.Exclude,
            new RectangleGeometry(new Rect(0, 0, StudioRoot.ActualWidth, StudioRoot.ActualHeight)), cards);
        clip.Freeze();
        HomeCharacterLayer.Clip = clip;
        if (auroraPortraitSoft is null) return;
        double left = StudioRoot.ActualWidth - HomeCharacter.Margin.Right - HomeCharacter.ActualWidth;
        var frost = new ImageBrush(auroraPortraitSoft)
        {
            Stretch = Stretch.Fill, ViewportUnits = BrushMappingMode.Absolute, Opacity = .85,
            Viewport = new Rect((left - weather.X) / homeScale, (-offset - weather.Y) / homeScale, HomeCharacter.ActualWidth / homeScale, HomeCharacter.ActualHeight / homeScale)
        };
        frost.Freeze();
        HomeWeatherFrost.Background = frost;
    }

    // Reference 02 gives the main destinations most of the rail height. Extra modules stay compact below.
    private void LayoutPrimaryNavigation()
    {
        bool roomy = Sidebar.Width >= 250;
        double rail = Sidebar.Width;
        double free = StudioClientHeight - 62 - 26 - 100 - 34;
        double height = StudioIconsOnly ? 36 : Math.Clamp(free / 10 - 4, 34, 54);
        double glyph = StudioIconsOnly ? 20 : rail >= 270 ? 23 : roomy ? 21 : 19;
        double gap = rail >= 270 ? 20 : roomy ? 17 : 12;
        foreach (Control item in new Control[] { HomeNav, LooksNav, IslandLink, WidgetsNav, ModesNav,
            AuroraLink, WorkflowLink, DeviceLink, BrowserLink, DiagnosticsNav })
        {
            item.Height = height;
            item.Margin = new Thickness(0, 2, 0, 2);
            item.FontSize = rail >= 270 ? 16.5 : roomy ? 15.5 : 13.5;
            item.Padding = StudioIconsOnly ? new Thickness(2, 6, 2, 6) : new Thickness(rail >= 270 ? 18 : roomy ? 15 : 10, 5, 6, 5);
            StudioNavSelection.SetGlyphSize(item, glyph);
            StudioNavSelection.SetGlyphGap(item, new Thickness(0, 0, gap, 0));
        }
        // The extra sections share the two columns of the list above them, one step quieter.
        double inset = StudioIconsOnly ? 2 : rail >= 270 ? 18 : roomy ? 15 : 10;
        foreach (var item in NavMore.Children.OfType<Control>())
        {
            item.Height = StudioIconsOnly ? 36 : 40;
            item.Margin = new Thickness(0, 1, 0, 1);
            item.FontSize = rail >= 270 ? 15 : roomy ? 14.5 : 13;
            item.Padding = new Thickness(StudioIconsOnly ? 2 : inset + 1.5, 5, StudioIconsOnly ? 2 : 6, 5);
            StudioNavSelection.SetGlyphSize(item, glyph - 3);
            StudioNavSelection.SetGlyphGap(item, new Thickness(0, 0, gap + 1.5, 0));
        }
        NavList.Width = Math.Max(1, rail - Sidebar.Padding.Left - Sidebar.Padding.Right - 1); // the scroll bar lives in the margin
        // The mark and the name stand exactly over the symbols and the labels of the list.
        double left = SceneHeader.Padding.Left, lead = 14 + 1 + (rail >= 270 ? 18 : roomy ? 15 : 10);
        ShellBrand.Margin = StudioIconsOnly ? new Thickness(13 - left, 0, 0, 0) : new Thickness(lead + glyph / 2 - 18 - left, 0, 0, 0);
        StudioWordmark.Margin = new Thickness(Math.Max(6, gap + glyph / 2 - 18), 0, 0, 0);
        ProfileAvatarFrame.Width = ProfileAvatarFrame.Height = roomy ? 46 : 38;
        ArrangeHomeHeader(); // the shared header pass above restored its page defaults
        LayoutReferencePages();
    }

    // The search and the two header actions end where her hair begins; the caption buttons stay in the corner.
    private void ArrangeHomeHeader()
    {
        bool shown = HomeCharacterShown;
        double width = HomePortraitWidth();
        double hair = StudioClientWidth - width * (.71 - PortraitOverhang);
        double gap = shown ? Math.Clamp(StudioClientWidth - hair - 118, 5, 420) : 5;
        HeaderRule.Margin = new Thickness(gap, 0, 5, 0);
        HeaderRule.Opacity = shown ? 0 : 1;
        if (!shown && !OverviewPage.IsVisible) return;
        HeaderCrumb.Visibility = BrandStudio.Visibility = Visibility.Collapsed;
        // The reference header holds search, notifications and settings only. History and the rail switch return on other pages.
        if (OverviewPage.IsVisible) HeaderBack.Visibility = HeaderForward.Visibility = StudioNavCompact.Visibility = Visibility.Collapsed;
        if (shown) StudioSearchButton.Width = Math.Clamp(StudioClientWidth * .282, 220, 480);
    }

    private double HomePortraitWidth()
    {
        const double ratio = 450d / 590;
        return Math.Min(StudioClientHeight * .96 * ratio, StudioClientWidth * .37);
    }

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
        double view = PageScroll.ActualHeight > 0 ? PageScroll.ActualHeight : StudioClientHeight - 62;
        // Large windows enlarge the vector composition itself instead of stretching empty glass.
        homeScale = Math.Clamp(Math.Min(StudioClientWidth / 1400, view / 808), 1, 1.75);
        ReferenceHome.LayoutTransform = homeScale > 1.01 ? new ScaleTransform(homeScale, homeScale) : Transform.Identity;
        if (homeScale <= 1.01) homeScale = 1;
        double available = Math.Max(1, StudioClientWidth - Sidebar.Width - (StudioClientWidth >= 900 ? 56 : 38)) / homeScale;
        double client = StudioClientWidth / homeScale;
        view /= homeScale;
        bool wide = available >= 780;
        bool character = HomeCharacterShown;

        // Weather and the character share the right column. With her the main column ends near 73%, as in the reference.
        double side = !wide ? 0 : character ? client * .25 : Math.Clamp(client * .205, 190, 420);
        HomeSideColumn.Width = new GridLength(side);
        int span = wide && character ? 1 : 2;
        Grid.SetColumnSpan(HomeGreetingBlock, span);
        Grid.SetColumnSpan(HomeBanner, span);
        Grid.SetColumnSpan(HomeTiles, span);
        Grid.SetColumnSpan(HomeTelemetry, wide ? 1 : 2);
        Grid.SetRow(HomeWeather, wide ? 3 : 4);
        Grid.SetColumn(HomeWeather, wide ? 1 : 0);
        Grid.SetColumnSpan(HomeWeather, wide ? 1 : 2);
        HomeWeather.Margin = wide ? new Thickness(character ? Math.Max(14, side - client * .205) : 14, 0, 0, 0) : new Thickness(0, 14, 0, 0);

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
        double module = Math.Clamp(view * .30, 164, 320);
        HomeBanner.Height = banner;
        double tileWidth = tileArea / HomeTiles.Columns;
        double hairLeft = StudioClientWidth - HomePortraitWidth() * (.97 - PortraitOverhang);
        double hairOverlap = character ? Math.Max(0, (Sidebar.Width + 28) / homeScale + tileArea - hairLeft / homeScale) + 6 : 0;
        HomeBannerCopy.Margin = new Thickness(0, 0, 20 + hairOverlap * .7, 0);
        double tilePadding = tileWidth < 145 ? 9 : tileWidth < 182 ? 11 : 16;
        foreach (Button child in HomeTiles.Children)
        {
            bool covered = character && oneRow && ReferenceEquals(child, HomeTiles.Children[^1]);
            child.Padding = new Thickness(tilePadding, 8, covered ? Math.Max(tilePadding, hairOverlap) : tilePadding, 8);
            if (child.Content is StackPanel { Children.Count: 3 } copy && copy.Children[2] is TextBlock detail) 
            {
                detail.FontSize = tileWidth < 145 ? 11 : tileWidth < 158 ? 12 : 13;
                // The reference gives the symbol and the name most of the tile's light.
                if (copy.Children[0] is System.Windows.Shapes.Path symbol) symbol.Width = symbol.Height = oneRow ? Math.Clamp(tile * .21, 25, 38) : 25;
                if (copy.Children[1] is TextBlock name) name.FontSize = tileWidth < 145 ? 15 : 17;
                detail.TextWrapping = covered || tileWidth < 145 ? TextWrapping.Wrap : TextWrapping.NoWrap; // two lines beside her hair, as in the reference
            }
            child.Height = oneRow ? tile : 104;
            child.Margin = oneRow ? new Thickness(6, 0, 6, 0) : new Thickness(6, 0, 6, 12);
        }
        HomeMusic.MinHeight = HomeSystem.MinHeight = module;
        HomeWeather.MinHeight = wide ? module * .86 : 112;
        HomeWeather.VerticalAlignment = wide ? VerticalAlignment.Bottom : VerticalAlignment.Stretch;
        HomeBannerCopy.Width = Math.Clamp((wide && character ? available - side : available) * .32, 170, 330);

        HomeGreeting.FontSize = client >= 1200 ? 34 : client >= 700 ? 28 : 23;
        double gauge = Math.Clamp(Math.Min(module - 66, (HomeSystemWidth(available, side, pair) - 76) / 3), 58, 150);
        foreach (var ring in new[] { HomeCpuGauge, HomeGpuGauge, HomeRamGauge })
        {
            ring.Width = ring.Height = gauge;
            ring.Thickness = gauge >= 100 ? 7 : 6;
        }
        foreach (var text in new[] { HomeCpuText, HomeGpuText, HomeRamText }) text.FontSize = Math.Clamp(gauge * .235, 15, 32);
        HomeWeatherValue.FontSize = Math.Clamp(module * .255, 32, 66);
        HomeCoverFrame.Width = HomeCoverFrame.Height = Math.Clamp(module - 96, 72, 170);
        HomeWeatherCloud.Width = Math.Clamp(module * .42, 48, 104);
        HomeWeatherCloud.Height = HomeWeatherCloud.Width * .76;
        HomeRamDetail.Visibility = gauge >= 104 ? Visibility.Visible : Visibility.Collapsed;

        // One screen first; the detailed dashboard starts below it.
        ReferenceHome.MinHeight = wide ? Math.Max(0, view - 42) : 0;

        HomeCharacterLayer.Visibility = character ? Visibility.Visible : Visibility.Collapsed;
        SizeHomeCharacter();
        if (!character) HomeWeatherFrost.Background = null;
        ArrangeHomeHeader();
    }

    private static double HomeSystemWidth(double available, double side, bool pair) =>
        pair ? (available - side - 14) * 1.17 / 2.17 : available;
}
