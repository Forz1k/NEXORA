using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Nexora.App;

public partial class MainWindow
{
    private FrameworkElement? studioMovingPage;
    private TranslateTransform? studioPageOffset;
    private TranslateTransform? studioArtOffset;
    private int studioMotionGeneration;
    private bool studioMotionQa;

    private bool StudioMotionAvailable => !gaming && !safeMode && !readOnly && !RenderedStudioAppearance.ReduceMotion && studioOptions.Motion > 0 &&
        !SystemParameters.HighContrast && (SystemParameters.ClientAreaAnimation || studioMotionQa);

    private void UpdateStudioLayout()
    {
        bool wide = StudioClientWidth >= 790 && !SystemParameters.HighContrast;
        StudioArt.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
        PreviewShade.Visibility = StudioArt.Visibility;
        WorkspaceCaption.Text = studioOptions.English ? "Schematic preview" : "Схематический предпросмотр";
        PreviewSystem.Visibility = wide && StudioClientWidth >= 960 ? Visibility.Visible : Visibility.Collapsed;
        WorkspaceClock.SetResourceReference(ForegroundProperty, wide ? "SceneTitle" : "Ink");
        WorkspaceDay.SetResourceReference(ForegroundProperty, wide ? "SceneTitle" : "Ink");
        StudioHeroCopy.Margin = new Thickness(StudioClientWidth >= 900 ? 51 : 14, 12, 12, wide ? Math.Min(204,WorkspacePreview.Height*.45) : 12);
        WorkspaceClock.FontSize = StudioClientWidth >= 1280 ? 68 : StudioClientWidth >= 790 ? 40 : 34;
        PageTitle.FontSize = StudioClientWidth >= 900 ? 32 : StudioClientWidth >= 630 ? 28 : 23;
        if (!wide && studioArtOffset is not null) StopStudioMotion();
    }

    private void RevealStudioOnFirstRender(object? sender, EventArgs e)
    {
        ContentRendered -= RevealStudioOnFirstRender;
        if (HomeNav.IsChecked == true)
        {
            PlayStudioTransition(OverviewPage);
            if (!studioOptions.SkipIntro && StudioMotionAvailable && ShowActivated && studioOptions.Motion >= 2)
                StudioWordmark.BeginAnimation(OpacityProperty, StudioEase(0.55, 1, 455));
        }
    }

    private void PlayStudioTransition(FrameworkElement page)
    {
        StopStudioMotion();
        if (!IsLoaded || !IsVisible || WindowState == WindowState.Minimized ||
            !(ShowActivated || studioMotionQa) || !StudioMotionAvailable) return;

        int generation = studioMotionGeneration;
        studioMovingPage = page;
        studioPageOffset = new TranslateTransform();
        page.RenderTransform = studioPageOffset;
        int speed = studioOptions.Motion == 1 ? 145 : 245;
        double lift = studioOptions.Motion == 1 ? 4 : 10;
        studioPageOffset.BeginAnimation(TranslateTransform.YProperty, StudioEase(lift, 0, speed));
        page.BeginAnimation(OpacityProperty, StudioEase(studioOptions.Motion == 1 ? 0.9 : 0.78, 1, Math.Min(speed, 200)));
        PageTitle.BeginAnimation(OpacityProperty, StudioEase(0.78, 1, Math.Min(speed, 180)));

        bool art = studioOptions.Motion >= 2 && ReferenceEquals(page, OverviewPage) && StudioArt.Visibility == Visibility.Visible;
        if (art)
        {
            studioArtOffset = new TranslateTransform();
            StudioArt.RenderTransform = studioArtOffset;
            var drift = StudioEase(studioOptions.Motion == 3 ? 24 : 14, 0, studioOptions.Motion == 3 ? 540 : 440);
            drift.Completed += (_, _) => { if (studioMotionGeneration == generation) StopStudioMotion(); };
            studioArtOffset.BeginAnimation(TranslateTransform.XProperty, drift);
        }
        else
        {
            // This clock also owns the others and is replaced on rapid navigation.
            var settle = StudioEase(lift, 0, speed);
            settle.Completed += (_, _) => { if (studioMotionGeneration == generation) StopStudioMotion(); };
            studioPageOffset.BeginAnimation(TranslateTransform.YProperty, settle);
        }
    }

    private void StopStudioMotion()
    {
        studioMotionGeneration++;
        studioMovingPage?.BeginAnimation(OpacityProperty, null);
        studioPageOffset?.BeginAnimation(TranslateTransform.YProperty, null);
        studioArtOffset?.BeginAnimation(TranslateTransform.XProperty, null);
        PageTitle.BeginAnimation(OpacityProperty, null);
        StudioRoot.BeginAnimation(OpacityProperty, null);
        StudioWordmark.BeginAnimation(OpacityProperty, null);
        StopStudioPointerMotion();
        studioMovingPage = null;
        studioPageOffset = studioArtOffset = null;
    }

    private static DoubleAnimation StudioEase(double from, double to, int milliseconds) =>
        new(from, to, new Duration(TimeSpan.FromMilliseconds(milliseconds)))
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };

    private static double StudioContrast(Color first, Color second)
    {
        static double Linear(byte channel)
        {
            double value = channel / 255d;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
        static double Luminance(Color color) => 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
        double a = Luminance(first), b = Luminance(second);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }
}
