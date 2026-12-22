using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Nexora.Core;
using Path = System.IO.Path;

namespace Nexora.App;

public partial class MainWindow
{
    internal async Task VerifyStudioScenesAsync(string dir)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Environment.GetEnvironmentVariable("RUNNER_OS")!="Windows" || desktopAllowed || desktopWidgetsReady ||
            Directory.Exists(Path.Combine(dir,"design-evidence")))
            throw new InvalidOperationException("Needs a new isolated hosted fixture.");
        var proof=Path.Combine(dir,"design-evidence"); Directory.CreateDirectory(proof);
        // Actual window content, using the existing Studio controls. No screen scraping, no user desktop or installer.
        Width=1440; Height=900;
        Change(prefs with {Theme="Dark", Accent="#9D87FF", ReduceMotion=true});
        HomeNav.IsChecked=true; UpdateLayout();
        void Capture(string name) { PageScroll.ScrollToTop(); UpdateLayout(); CaptureStudioClient(Path.Combine(proof,name+".png")); }
        foreach(var scene in Scenes)
        {
            LooksNav.IsChecked=true;
            var choice=LooksScenes.Children.OfType<Button>().Single(x=>Equals(x.Tag,scene.Id));
            choice.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (CurrentScene.Id!=scene.Id || (scene!=Scenes[0] && ReadStudioOptions(dir,false).Scene!=scene.Id) ||
                !(ResourceBrush("SceneCover") is ImageBrush {ImageSource: not null}) ||
                StudioContrast(((SolidColorBrush)ResourceBrush("Ink")).Color,((SolidColorBrush)ResourceBrush("Ground")).Color)<4.5)
                throw new InvalidOperationException("Theme selection/persistence/contrast: "+scene.Id);
            HomeNav.IsChecked=true;
            await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Capture("overview-"+scene.Id);
        }
        DashScenes.Children.OfType<Button>().First().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        ActivityButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if(!ActivityPanel.IsVisible || !ActivityText.Text.Contains("Liquid Aurora",StringComparison.Ordinal))
            throw new InvalidOperationException("Session activity did not display selected theme.");
        Capture("activity"); ActivityButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        StudioSearchButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        StudioSearchBox.Text="wallpaper";
        if(!StudioSearchPanel.IsVisible || StudioCommands.Items.Count==0) throw new InvalidOperationException("Command palette.");
        Capture("command-palette"); CloseStudioSearch();
        WallpaperNav.IsChecked=true;
        foreach(var scene in Scenes)
            if(!await ImportBundledSceneAsync(scene.Id)) throw new InvalidOperationException("Pack import: "+scene.Id);
        if (!await ImportBundledSceneAsync("sakura") || WallLibrary.List().Length!=4 ||
            await ImportBundledSceneAsync("../x") || MediaGrid.Items.Count!=4)
            throw new InvalidOperationException("Local gallery inclusion or deduplication.");
        StudioSceneGallery.IsExpanded=false;
        MediaGrid.SelectedIndex=0;
        VerifyStudioEveryModule(proof);
        HomeNav.IsChecked=true;
        foreach(var route in studioCommands)
        {
            route.Route.ApplyTemplate();
            if(route.Route.Template.FindName("ShellGlyph",route.Route) is not Viewbox {Child: Canvas canvas} ||
                canvas.Children.OfType<System.Windows.Shapes.Path>().Single().Data is not Geometry icon || icon.Bounds.IsEmpty)
                throw new InvalidOperationException("Unconverted icon: "+route.Label);
        }
        LooksNav.IsChecked=true; LightTheme.IsChecked=true; Capture("appearance-light");
        OledTheme.IsChecked=true; Capture("appearance-oled");
        SystemTheme.IsChecked=true; Capture("appearance-system");
        DarkTheme.IsChecked=true;
        Width=760; Height=620; HomeNav.IsChecked=true; UpdateLayout(); Capture("overview-compact");
        if (PageScroll.ExtentWidth>PageScroll.ViewportWidth+1 || Grid.GetRow(SceneRail)!=1)
            throw new InvalidOperationException("Compact dashboard does not reflow.");
        StudioNavCompact.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Capture("overview-icon-rail");
        if (!StudioIconsOnly || Math.Abs(Sidebar.ActualWidth-62)>1) throw new InvalidOperationException("Icon rail.");
        if(desktopWidgets!=null || desktopAllowed || TrayAvailable || File.Exists(DesktopWidgetFile))
            throw new InvalidOperationException("The design fixture must never activate the desktop.");
        File.WriteAllText(Path.Combine(proof,"render.json"),JsonSerializer.Serialize(new
        {
            schema="nexora.studio.liquid-aurora-2", execution="Windows hosted / real WPF window / RenderTargetBitmap",
            physical=false, captures=Directory.GetFiles(proof,"*.png").Length, routes=studioCommands.Length,
            themes=Scenes.Select(x=>x.Id), imported=WallLibrary.List().Length, desktopApplied=false,
            buildCommit=Environment.GetEnvironmentVariable("GITHUB_SHA")
        },new JsonSerializerOptions{WriteIndented=true}));
    }
}
