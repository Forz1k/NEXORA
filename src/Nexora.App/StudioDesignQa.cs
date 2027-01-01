using System;
using System.IO;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Nexora.App;

public partial class MainWindow
{
    private void CaptureStudioClient(string file)
    {
        UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(StudioRoot);
        var image = new RenderTargetBitmap(
            (int)Math.Ceiling(StudioRoot.ActualWidth * dpi.DpiScaleX),
            (int)Math.Ceiling(StudioRoot.ActualHeight * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        image.Render(StudioRoot);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var output = new FileStream(file, FileMode.CreateNew);
        encoder.Save(output);
    }

    private async Task VerifyStudioEveryModule(string directory, Func<Task>? readyGallery=null)
    {
        foreach (var route in new (RadioButton Nav, FrameworkElement Page, string Name)[]
        {
            (WallpaperNav, WallpaperPage, "wallpapers"), (WidgetsNav, WidgetsPage, "widgets"),
            (EffectsNav, EffectsPage, "effects"), (LooksNav, LooksPage, "appearance"),
            (GamingNav, GamingPage, "gaming-boost"),
            (ModesNav, ModesPage, "profiles"), (RgbNav, RgbPage, "rgb"),
            (WorkshopNav, WorkshopPage, "workshop"), (CustomizerNav, CustomizerPage, "dock"),
            (SystemCareNav, SystemCarePage, "system-care"),
            (SettingsNav, SettingsPage, "settings"), (DiagnosticsNav, DiagnosticsPage, "diagnostics")
        })
        {
            route.Nav.IsChecked = true;
            UpdateLayout();
            if (!route.Page.IsVisible || string.IsNullOrWhiteSpace(PageTitle.Text))
                throw new InvalidOperationException($"Installed Studio route {route.Name} did not open.");
            if(route.Nav==WallpaperNav && readyGallery!=null) await readyGallery();
            CaptureStudioClient(Path.Combine(directory, "studio-page-" + route.Name + ".png"));
        }
    }

    private void CaptureAdvancedModulesCompact(string directory)
    {
        foreach (var route in new (RadioButton Nav, FrameworkElement Page, string Name)[]
        {
            (WallpaperNav, WallpaperPage, "wallpapers"), (WidgetsNav, WidgetsPage, "widgets"),
            (GamingNav, GamingPage, "gaming-boost"), (SystemCareNav, SystemCarePage, "system-care"),
            (DiagnosticsNav, DiagnosticsPage, "diagnostics")
        })
        {
            route.Nav.IsChecked = true;
            PageScroll.ScrollToTop();
            UpdateLayout();
            if (!route.Page.IsVisible || PageScroll.ViewportWidth <= 0 ||
                !double.IsFinite(PageScroll.ViewportHeight) || PageScroll.ViewportHeight <= 0)
                throw new InvalidOperationException($"Compact Studio route {route.Name} could not be rendered.");
            CaptureStudioClient(Path.Combine(directory, "studio-compact-" + route.Name + ".png"));
        }
    }

    private async Task RecordStudioMotionFramesAsync(string directory, Nexora.Core.Preferences starting)
    {
        if (SystemParameters.HighContrast) return;
        var folder = Path.Combine(directory, "studio-motion-frames");
        Directory.CreateDirectory(folder);
        var timeline = new List<string>();
        var timer = Stopwatch.StartNew();
        int frame = 0;
        var targets = new[] { HomeNav, EffectsNav, WallpaperNav, HomeNav };
        try
        {
            Change(starting with { ReduceMotion = false });
            foreach (var target in targets)
            {
                target.IsChecked = true;
                for (int i = 0; i < 7; i++)
                {
                    await Task.Delay(i == 0 ? 22 : 35);
                    string name = $"c-{frame++:D2}.png";
                    var pixels = new RenderTargetBitmap(720,
                        (int)Math.Ceiling(StudioRoot.ActualHeight * 720 / StudioRoot.ActualWidth),
                        96 * 720 / StudioRoot.ActualWidth, 96 * 720 / StudioRoot.ActualWidth, PixelFormats.Pbgra32);
                    pixels.Render(StudioRoot);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(pixels));
                    long elapsed = timer.ElapsedMilliseconds;
                    using (var stream = new FileStream(Path.Combine(folder, name), FileMode.CreateNew)) encoder.Save(stream);
                    timeline.Add(name + "\t" + elapsed.ToString(CultureInfo.InvariantCulture));
                }
                await Task.Delay(440);
            }
            File.WriteAllLines(Path.Combine(folder, "timing.tsv"), timeline);
        }
        finally { Change(starting); StopStudioMotion(); }
    }

    internal async Task VerifyStudioDesignAsync(string directory)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
            Environment.GetEnvironmentVariable("RUNNER_OS") != "Windows")
            throw new InvalidOperationException("Studio UI QA is hosted only.");

        VerifyHostedProcessTransfers(directory);
        var starting = prefs;
        double originalWidth = Width;
        double originalHeight = Height;
        try
        {
            studioMotionQa = true;
            HomeNav.IsChecked = true;
            Width = Math.Min(1040, SystemParameters.WorkArea.Width);
            UpdateLayout();
            VerifyStudioFrame(wide: StudioClientWidth >= 790 && !SystemParameters.HighContrast);
            var accent = ((SolidColorBrush)ResourceBrush("Accent")).Color;
            var panel = ((SolidColorBrush)ResourceBrush("Panel")).Color;
            if (!SystemParameters.HighContrast && StudioContrast(accent, panel) < 4.5)
                throw new InvalidOperationException("The selected accent does not contrast with Studio panels.");
            CaptureStudioClient(Path.Combine(directory, "studio-dark.png"));

            Change(starting with { Theme = "Light", ReduceMotion = true });
            CaptureStudioClient(Path.Combine(directory, "studio-light.png"));

            // Match the editable Light compact board in client DIPs, excluding window chrome.
            Width = 900 + ActualWidth - StudioRoot.ActualWidth;
            Height = 690 + ActualHeight - StudioRoot.ActualHeight;
            StudioNavCompact.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UpdateLayout();
            VerifyIconNavigation();
            CaptureStudioClient(Path.Combine(directory, "studio-icons.png"));
            CustomizerNav.IsChecked = true;
            UpdateLayout();
            if (!CustomizerPage.IsVisible || !StudioIconsOnly)
                throw new InvalidOperationException("The compact Dock route did not open.");
            HomeNav.IsChecked = true;

            Width = Math.Min(610, SystemParameters.WorkArea.Width);
            Height = Math.Min(515, SystemParameters.WorkArea.Height);
            UpdateLayout();
            VerifyIconNavigation();
            StudioNavScroll.ScrollToEnd();
            await Task.Delay(70);
            UpdateLayout();
            var lastIcon = SettingsNav.TranslatePoint(new Point(), StudioNavScroll);
            if (lastIcon.Y < -1 || lastIcon.Y + SettingsNav.ActualHeight > StudioNavScroll.ViewportHeight + 1)
                throw new InvalidOperationException("Settings is clipped in the short icon rail.");
            CaptureStudioClient(Path.Combine(directory, "studio-icons-short.png"));
            StudioNavScroll.ScrollToTop();
            // The compact toggle is hidden under 700 DIP. Restore the user's
            // choice where the toggle is visible, then verify both thresholds.
            Width = 740 + ActualWidth - StudioRoot.ActualWidth;
            UpdateLayout();
            VerifyIconNavigation();
            StudioNavCompact.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UpdateLayout();
            if (StudioIconsOnly || !StudioWordmark.IsVisible)
                throw new InvalidOperationException("Expanded Studio navigation was not restored.");
            Width = 650 + ActualWidth - StudioRoot.ActualWidth;
            UpdateLayout();
            VerifyIconNavigation();
            Width = 740 + ActualWidth - StudioRoot.ActualWidth;
            UpdateLayout();
            if (StudioIconsOnly || !StudioWordmark.IsVisible)
                throw new InvalidOperationException("Temporary collapse persisted after widening.");
            VerifyStudioFrame(wide: false);
            if (StudioHeroTitle.ActualHeight > 120 || PageScroll.ViewportWidth <= 0 ||
                PageScroll.ExtentWidth > PageScroll.ViewportWidth + 1)
                throw new InvalidOperationException("The compact Studio clipped horizontally.");
            CaptureStudioClient(Path.Combine(directory, "studio-compact.png"));
            StudioNavScroll.ScrollToEnd();
            await Task.Delay(70);
            UpdateLayout();
            var lastPosition = SettingsNav.TranslatePoint(new Point(), StudioNavScroll);
            if (StudioNavScroll.ScrollableHeight <= 0 || lastPosition.Y < 0 ||
                lastPosition.Y + SettingsNav.ActualHeight > StudioNavScroll.ViewportHeight + 2)
                throw new InvalidOperationException("The last navigation item cannot be reached in the compact viewport.");
            DiagnosticsNav.BringIntoView();
            await Task.Delay(70);
            UpdateLayout();
            var diagnostics = DiagnosticsNav.TranslatePoint(new Point(), StudioNavScroll);
            if (diagnostics.Y < -1 || diagnostics.Y + DiagnosticsNav.ActualHeight > StudioNavScroll.ViewportHeight + 2)
                throw new InvalidOperationException("The regrouped monitoring route cannot be reached.");
            StudioNavScroll.ScrollToTop();
            CaptureAdvancedModulesCompact(directory);
            HomeNav.IsChecked = true;

            Width = originalWidth;
            Height = originalHeight;
            UpdateLayout();
            Change(starting with { ReduceMotion = false });
            StudioSecondaryActions.IsExpanded=true;UpdateLayout();
            StudioEffectsShortcut.BringIntoView();UpdateLayout();
            if(!StudioEffectsShortcut.IsVisible||!StudioEffectsShortcut.IsEnabled)throw new InvalidOperationException("HERO_ACTION_UNREACHABLE");
            StudioEffectsShortcut.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!EffectsPage.IsVisible || EffectRunning)
                throw new InvalidOperationException("The Studio shortcut did not navigate, or started an effect.");
            if (!SystemParameters.HighContrast && (studioMovingPage != EffectsPage || studioPageOffset is null))
                throw new InvalidOperationException("The installed page transition did not run.");
            HomeNav.IsChecked = true;
            if (!SystemParameters.HighContrast && studioMovingPage != OverviewPage)
                throw new InvalidOperationException("Rapid navigation did not cancel the old animation.");
            await Task.Delay(65);
            CaptureStudioClient(Path.Combine(directory, "studio-transition.png"));
            await Task.Delay(520);
            if (studioMovingPage is not null || OverviewPage.Opacity != 1 || PageTitle.Opacity != 1)
                throw new InvalidOperationException("Studio animations did not return to a stable state.");

            Change(starting with { ReduceMotion = true });
            StudioSecondaryActions.IsExpanded=true;UpdateLayout();
            WallpaperShortcut.BringIntoView();UpdateLayout();
            if(!WallpaperShortcut.IsVisible||!WallpaperShortcut.IsEnabled)throw new InvalidOperationException("HERO_ACTION_UNREACHABLE");
            WallpaperShortcut.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!WallpaperPage.IsVisible || WallpaperPage.Opacity != 1 || studioMovingPage is not null)
                throw new InvalidOperationException("Reduced motion did not take immediate effect.");
            await VerifyStudioEveryModule(directory);
            await RecordStudioMotionFramesAsync(directory, starting);
        }
        finally
        {
            studioMotionQa = false;
            StopStudioMotion();
            Width = originalWidth;
            Height = originalHeight;
            Change(starting);
            HomeNav.IsChecked = true;
        }

        void VerifyIconNavigation()
        {
            if (!StudioIconsOnly || Math.Abs(Sidebar.ActualWidth - 62) > 1 || StudioWordmark.IsVisible)
                throw new InvalidOperationException("Studio did not switch to the 62 DIP icon rail.");
            // The product intentionally groups secondary modules under «Ещё». Exercise the
            // real disclosure in the compact rail, then keep every original per-route assertion.
            if (!NavMoreToggle.IsVisible || !NavMoreToggle.IsEnabled ||
                string.IsNullOrWhiteSpace(NavMoreToggle.ToolTip?.ToString()) ||
                string.IsNullOrWhiteSpace(System.Windows.Automation.AutomationProperties.GetName(NavMoreToggle)))
                throw new InvalidOperationException("ICON_RAIL_DISCLOSURE");
            if (NavMore.IsVisible) NavMoreToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UpdateLayout();
            if (NavMore.IsVisible) throw new InvalidOperationException("ICON_RAIL_DISCLOSURE");
            foreach (var command in studioCommands)
                if (command.Route.IsVisible == (command.Route.Parent == NavMore))
                    throw new InvalidOperationException("ICON_RAIL_DISCLOSURE");
            NavMoreToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UpdateLayout();
            if (!NavMore.IsVisible || !GamingNav.IsVisible || !WallpaperNav.IsVisible)
                throw new InvalidOperationException("ICON_RAIL_DISCLOSURE");
            foreach (var command in studioCommands)
            {
                var route = command.Route;
                if (route.Template.FindName("ShellGlyph", route) is not Viewbox glyph ||
                    !glyph.IsVisible || string.IsNullOrWhiteSpace(route.ToolTip?.ToString()) ||
                    route.Template.FindName("ShellNavLabel", route) is not TextBlock label || label.IsVisible)
                    throw new InvalidOperationException("ICON_RAIL_CONTENT:" + route.Name);
                var center = glyph.TranslatePoint(new Point(glyph.ActualWidth / 2, 0), route);
                if (glyph.ActualWidth < 16 || Math.Abs(center.X - route.ActualWidth / 2) > 1)
                    throw new InvalidOperationException("ICON_RAIL_ALIGNMENT:" + route.Name);
            }
        }

        void VerifyStudioFrame(bool wide)
        {
            if (!OverviewPage.IsVisible || !StudioHero.IsVisible || !Inside(EditBoard,StudioHero))
                throw new InvalidOperationException("HERO_LAYOUT: edit action outside workspace preview card.");
            if ((StudioArt.Visibility == Visibility.Visible) != wide)
                throw new InvalidOperationException("HERO_ART: responsive artwork state disagrees.");
            // The approved dashboard puts these commands in the expandable monitor/tools panel,
            // not inside the hero. Exercise the visible disclosure and both genuine owners.
            StudioSecondaryActions.IsExpanded=true;UpdateLayout();
            try {
                if(!Inside(WallpaperShortcut,HeroExtraButtons)||!Inside(StudioEffectsShortcut,HeroExtraButtons)||
                    !Inside(HeroExtraButtons,StudioSecondaryActions))
                    throw new InvalidOperationException("HERO_ACTIONS: buttons escaped their expanded tools card.");
            } finally {StudioSecondaryActions.IsExpanded=false;UpdateLayout();}
        }

        static bool Inside(FrameworkElement child,FrameworkElement owner)
        {
            if (!child.IsVisible || !owner.IsVisible || !owner.IsAncestorOf(child) || child.ActualWidth <= 10 || child.ActualHeight <= 10) return false;
            var point = child.TranslatePoint(new Point(), owner);
            return point.X >= -1 && point.Y >= -1 &&
                point.X + child.ActualWidth <= owner.ActualWidth + 1 &&
                point.Y + child.ActualHeight <= owner.ActualHeight + 1;
        }
    }
}
