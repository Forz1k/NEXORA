using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Nexora.App;

// Reference 03, "Остров": theme, size, opacity, placement and opening. Studio writes five bounded
// numbers to one local file and says "read it again"; the native Island validates them itself.
public partial class MainWindow
{
    private sealed record IslandLook(int Theme = 0, int Scale = 100, int Opacity = 100, bool Edge = false, bool Click = false);
    private static readonly (string Id, string Name)[] IslandThemes = { ("aurora", "Aurora"), ("obsidian", "Obsidian"), ("ocean", "Ocean"), ("sakura", "Sakura"), ("pure", "Pure") };
    private const string IslandLookHead = "nexora-island-look 1";

    [DllImport("user32.dll", EntryPoint = "RegisterWindowMessageW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint RegisterIslandLookMessage(string name);
    [DllImport("user32.dll", EntryPoint = "PostMessageW", ExactSpelling = true)]
    private static extern bool PostIslandLookMessage(IntPtr window, uint message, IntPtr wide, IntPtr low);

    private IslandLook islandLook = new();
    private string islandFrame = "home";
    private Image? islandPreview;
    private Grid? islandStage;
    private Grid? islandColumns;
    private readonly List<Button> islandFramePills = new(), islandThemeTiles = new(), islandPlacements = new(), islandOpenings = new();
    private Slider? islandScale, islandOpacity;
    private TextBlock? islandScaleText, islandOpacityText, islandLookState;
    private bool islandLookFilling;
    private System.Windows.Threading.DispatcherTimer? islandLookSave;

    private string IslandLookPath => Path.Combine(store.DirectoryPath, "island-look.txt");

    private IslandLook ReadIslandLook()
    {
        try
        {
            var file = new FileInfo(IslandLookPath);
            if (!file.Exists || file.Length is < 2 or > 128 || (file.Attributes & FileAttributes.ReparsePoint) != 0) return new();
            string text = File.ReadAllText(file.FullName).Trim();
            if (!text.StartsWith(IslandLookHead + " ", StringComparison.Ordinal)) return new();
            var part = text[IslandLookHead.Length..].Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(v => int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : -1).ToArray();
            bool ok = part.Length == 5 && part[0] is >= 0 and <= 4 && part[1] is >= 80 and <= 120 && part[2] is >= 60 and <= 100 && part[3] is 0 or 1 && part[4] is 0 or 1;
            return ok ? new(part[0], part[1], part[2], part[3] == 1, part[4] == 1) : new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new(); }
    }

    private void SaveIslandLook()
    {
        islandLookSave?.Stop();
        if (safeMode || readOnly) return;
        string pending = IslandLookPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(store.DirectoryPath);
            File.WriteAllText(pending, string.Create(CultureInfo.InvariantCulture,
                $"{IslandLookHead} {islandLook.Theme} {islandLook.Scale} {islandLook.Opacity} {(islandLook.Edge ? 1 : 0)} {(islandLook.Click ? 1 : 0)}\n"));
            File.Move(pending, IslandLookPath, overwrite: true);
            // Broadcast carries no data: only a window that registered the same name reacts.
            uint message = RegisterIslandLookMessage("NEXORA.Island.Look.v1");
            if (message != 0) PostIslandLookMessage(new IntPtr(0xffff), message, IntPtr.Zero, IntPtr.Zero);
            if (islandLookState is not null) islandLookState.Text = TranslateStudio("Сохранено. Запущенный остров меняется сразу, иначе — при следующем запуске.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { if (islandLookState is not null) islandLookState.Text = TranslateStudio("Не удалось сохранить вид острова."); }
        finally
        {
            try { File.Delete(pending); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private void ChangeIslandLook(IslandLook next)
    {
        if (islandLookFilling || next == islandLook) return;
        islandLook = next;
        ShowIslandLook();
        // A dragged slider produces many values; only the last one is written.
        islandLookSave ??= new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(220), System.Windows.Threading.DispatcherPriority.Background, (_, _) => SaveIslandLook(), Dispatcher);
        islandLookSave.Stop();
        islandLookSave.Start();
    }

    private static BitmapImage IslandPicture(string name, int width = 0)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.UriSource = new Uri("pack://application:,,,/Nexora;component/Assets/" + name);
        image.CacheOption = BitmapCacheOption.OnLoad;
        if (width > 0) image.DecodePixelWidth = width;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private void BuildIslandLook()
    {
        // ---- preview: real frames of the native painter over the approved scene
        islandPreview = new Image { VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center, Stretch = Stretch.Fill, SnapsToDevicePixels = true };
        RenderOptions.SetBitmapScalingMode(islandPreview, BitmapScalingMode.HighQuality);
        AutomationProperties.SetName(islandPreview, "Снимок острова");
        islandStage = new Grid { Height = 372, ClipToBounds = true };
        islandStage.SizeChanged += (_, _) => FitIslandPreview();
        islandStage.Children.Add(islandPreview);
        var scene = new Border { CornerRadius = new CornerRadius(12), Child = islandStage };
        scene.SetResourceReference(Border.BackgroundProperty, "SceneHeroCover");
        var frames = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };
        foreach (var (id, name) in new[] { ("compact", "Компактный"), ("track", "С треком"), ("home", "Главная"), ("music", "Музыка"), ("timer", "Таймер"), ("pc", "ПК"), ("widgets", "Виджеты"), ("sound", "Звук") })
        {
            var pill = new Button { Content = name, Tag = id, Style = (Style)FindResource("StudioTab"), Margin = new Thickness(3, 0, 3, 0) };
            pill.Click += (_, _) => { islandFrame = id; ShowIslandLook(); };
            islandFramePills.Add(pill);
            frames.Children.Add(pill);
        }
        var note = Say("Снимки самого острова на тестовых данных. На рабочем столе он показывает твои.", 12, false, "HomeBannerInk", true);
        note.HorizontalAlignment = HorizontalAlignment.Center; note.TextAlignment = TextAlignment.Center; note.Margin = new Thickness(0, 9, 0, 0);
        var left = new StackPanel();
        left.Children.Add(scene); left.Children.Add(frames); left.Children.Add(note);

        // ---- settings
        TextBlock Caption(string text, double top) { var t = Say(text, 13.5, true); t.Margin = new Thickness(0, top, 0, 8); return t; }
        var right = new StackPanel();
        right.Children.Add(Say("Внешний вид", 18, true));
        right.Children.Add(Caption("Тема острова", 12));
        var themes = new UniformGrid { Columns = 5, Margin = new Thickness(-4, 0, -4, 0) };
        for (int i = 0; i < IslandThemes.Length; i++)
        {
            int index = i;
            var picture = new Border { Height = 46, CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(2), Background = new ImageBrush(IslandPicture("Aurora/" + IslandThemes[i].Id + ".png", 240)) { Stretch = Stretch.UniformToFill } };
            var name = Say(IslandThemes[i].Name, 12); name.HorizontalAlignment = HorizontalAlignment.Center; name.Margin = new Thickness(0, 6, 0, 0);
            var stack = new StackPanel(); stack.Children.Add(picture); stack.Children.Add(name);
            var tile = PlainChoice(stack, IslandThemes[i].Name, () => ChangeIslandLook(islandLook with { Theme = index }));
            tile.Tag = picture; tile.Margin = new Thickness(4, 0, 4, 0);
            islandThemeTiles.Add(tile);
            themes.Children.Add(tile);
        }
        right.Children.Add(themes);

        Slider Ruler(string caption, int low, out TextBlock value, int high, Action<int> change)
        {
            right.Children.Add(Caption(caption, 16));
            var row = new DockPanel();
            value = Say("", 13); value.Width = 52; value.TextAlignment = TextAlignment.Right; value.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(value, Dock.Right);
            var slider = new Slider { Minimum = low, Maximum = high, SmallChange = 1, LargeChange = 5, TickFrequency = 5, IsSnapToTickEnabled = true, Style = (Style)FindResource("StudioSlider") };
            AutomationProperties.SetName(slider, caption);
            slider.ValueChanged += (_, e) => change((int)Math.Round(e.NewValue));
            row.Children.Add(value); row.Children.Add(slider);
            right.Children.Add(row);
            return slider;
        }
        islandLookFilling = true;
        islandScale = Ruler("Размер острова", 80, out islandScaleText, 120, v => ChangeIslandLook(islandLook with { Scale = v }));
        islandOpacity = Ruler("Прозрачность", 60, out islandOpacityText, 100, v => ChangeIslandLook(islandLook with { Opacity = v }));
        islandLookFilling = false;

        right.Children.Add(Caption("Вид", 14));
        var places = new UniformGrid { Columns = 2, Margin = new Thickness(-5, 0, -5, 0) };
        foreach (var (edge, title, detail) in new[] { (true, "У края экрана", "Прижат к верхней кромке"), (false, "Плавающий", "Держится чуть ниже края") })
        {
            var screen = new Border { Height = 34, CornerRadius = new CornerRadius(6) };
            screen.SetResourceReference(Border.BackgroundProperty, "ShellNavSelected");
            screen.Child = new Border { Width = 42, Height = 10, CornerRadius = edge ? new CornerRadius(0, 0, 5, 5) : new CornerRadius(5), Background = new SolidColorBrush(Color.FromRgb(8, 7, 16)), VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, edge ? 0 : 6, 0, 0) };
            var stack = new StackPanel();
            var head = Say(title, 13, true); head.Margin = new Thickness(0, 7, 0, 1);
            stack.Children.Add(screen); stack.Children.Add(head); stack.Children.Add(Say(detail, 11.5, false, "HomeBannerInk"));
            var frame = new Border { CornerRadius = new CornerRadius(11), BorderThickness = new Thickness(2), Padding = new Thickness(8), Child = stack };
            frame.SetResourceReference(Border.BackgroundProperty, "HomeTilePaint");
            var tile = PlainChoice(frame, title, () => ChangeIslandLook(islandLook with { Edge = edge }));
            tile.Tag = frame; tile.Margin = new Thickness(5, 0, 5, 0); tile.DataContext = edge;
            islandPlacements.Add(tile);
            places.Children.Add(tile);
        }
        right.Children.Add(places);

        right.Children.Add(Caption("Раскрывать", 14));
        var openings = new WrapPanel();
        foreach (var (click, name) in new[] { (false, "Наведением"), (true, "Кликом") })
        {
            var pill = new Button { Content = name, DataContext = click, Style = (Style)FindResource("StudioTab"), Margin = new Thickness(0, 0, 8, 0) };
            pill.Click += (_, _) => ChangeIslandLook(islandLook with { Click = click });
            islandOpenings.Add(pill);
            openings.Children.Add(pill);
        }
        right.Children.Add(openings);
        islandLookState = Say("", 12, false, "HomeBannerInk", true); islandLookState.Margin = new Thickness(0, 10, 0, 0);
        AutomationProperties.SetLiveSetting(islandLookState, AutomationLiveSetting.Polite);
        right.Children.Add(islandLookState);

        islandColumns = new Grid { Margin = new Thickness(0, 0, 0, 14) };
        islandColumns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58, GridUnitType.Star) });
        islandColumns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42, GridUnitType.Star) });
        islandColumns.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        islandColumns.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        islandColumns.Children.Add(Glass(left, new Thickness(0, 0, 7, 0)));
        islandColumns.Children.Add(Glass(right, new Thickness(7, 0, 0, 0)));
        IslandReferencePage.Children.Insert(0, islandColumns);
        IslandReferencePage.Children.Insert(0, BuildIslandRun());
        islandLook = safeMode ? new() : ReadIslandLook();
        ShowIslandLook();
        LayoutIslandLook();
    }

    // Keeps the visible picture as the control itself; keyboard focus still draws the shell ring.
    private Button PlainChoice(FrameworkElement content, string name, Action choose)
    {
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        var root = new FrameworkElementFactory(typeof(Border));
        root.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        root.AppendChild(presenter);
        var button = new Button { Content = content, Template = new ControlTemplate(typeof(Button)) { VisualTree = root }, Cursor = System.Windows.Input.Cursors.Hand, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        if (TryFindResource("ShellKeyboardRing") is Style ring) button.FocusVisualStyle = ring;
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => choose();
        return button;
    }

    private void LayoutIslandLook()
    {
        if (islandColumns is null) return;
        bool wide = StudioClientWidth - Sidebar.Width >= 1000;
        var settings = (FrameworkElement)islandColumns.Children[1];
        var preview = (FrameworkElement)islandColumns.Children[0];
        Grid.SetColumnSpan(preview, wide ? 1 : 2); Grid.SetColumnSpan(settings, wide ? 1 : 2);
        Grid.SetColumn(settings, wide ? 1 : 0); Grid.SetRow(settings, wide ? 0 : 1);
        preview.Margin = new Thickness(0, 0, wide ? 7 : 0, 0);
        settings.Margin = wide ? new Thickness(7, 0, 0, 0) : new Thickness(0, 14, 0, 0);
        if (islandStage is not null) islandStage.Height = wide ? 372 : 300;
    }

    // The stage keeps room for the largest size, so moving the slider shows the real proportion.
    private void FitIslandPreview()
    {
        if (islandPreview is null || islandStage is null || islandStage.ActualWidth < 1 || !(islandPreview.Width > 0)) return;
        double fit = Math.Min((islandStage.ActualWidth - 16) / (850 * 1.2), (islandStage.ActualHeight - 24) / (islandPreview.Height * 1.2));
        if (islandPreview.Height < 60) fit = 1;
        fit = Math.Clamp(fit, .2, 1) * islandLook.Scale / 100;
        islandPreview.LayoutTransform = new ScaleTransform(fit, fit);
    }

    private void ShowIslandLook()
    {
        if (islandPreview is null || islandScale is null || islandOpacity is null || islandScaleText is null || islandOpacityText is null) return;
        // Only the Home frame was rendered in all five themes; the others are shown as Aurora draws them.
        var frame = islandFrame == "home" ? "home-" + IslandThemes[islandLook.Theme].Id : islandFrame;
        // Native dark panels use 226/255 per-pixel opacity only at nominal 100%.
        // At a custom opacity the existing whole-image slider is the only attenuation.
        bool smoked = islandLook.Opacity == 100 && !SystemParameters.HighContrast &&
            frame is not ("compact" or "track" or "home-pure");
        var picture = IslandPicture("Island/" + frame + (smoked ? "-smoked" : "") + ".png");
        islandPreview.Source = picture;
        islandPreview.Width = picture.PixelWidth; islandPreview.Height = picture.PixelHeight;
        FitIslandPreview();
        islandPreview.Opacity = islandLook.Opacity / 100.0;
        islandPreview.Margin = new Thickness(0, islandLook.Edge ? 0 : 14, 0, 0);
        islandLookFilling = true;
        islandScale.Value = islandLook.Scale; islandOpacity.Value = islandLook.Opacity;
        islandLookFilling = false;
        islandScaleText.Text = islandLook.Scale + "%"; islandOpacityText.Text = islandLook.Opacity + "%";
        void Mark(Button item, bool on) { StudioNavSelection.SetIsCurrent(item, on); item.SetResourceReference(BorderBrushProperty, on ? "Accent" : "Ground"); AutomationProperties.SetItemStatus(item, on ? TranslateStudio("Выбрано") : ""); }
        void Edge(Button item, bool on) { ((Border)item.Tag).SetResourceReference(Border.BorderBrushProperty, on ? "Accent" : "HomeCardEdge"); AutomationProperties.SetItemStatus(item, on ? TranslateStudio("Выбрано") : ""); }
        foreach (var pill in islandFramePills) Mark(pill, Equals(pill.Tag, islandFrame));
        for (int i = 0; i < islandThemeTiles.Count; i++) Edge(islandThemeTiles[i], i == islandLook.Theme);
        foreach (var item in islandPlacements) Edge(item, Equals(item.DataContext, islandLook.Edge));
        foreach (var item in islandOpenings) Mark(item, Equals(item.DataContext, islandLook.Click));
    }
}
