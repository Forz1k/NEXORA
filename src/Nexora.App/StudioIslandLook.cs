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
    private sealed record IslandBehavior(bool AutoLeave = false, bool KeepOpen = false, int Border = 0, int Speed = 100,
        int Brightness = 75, int Glow = 40, int Thickness = 1, bool Reverse = false, bool Compact = true, bool Expanded = true, bool Reduced = false, int Magnet = 100);
    private sealed record IslandLiving(int Preset=0,int Outer=68,int Inner=48,int Ambient=55,int AmbientSpeed=85,int Cursor=35,bool Micro=true,bool Energy=false)
    {
        internal static IslandLiving For(int preset)=>preset switch
        {
            1=>new(1,28,24,22,75,22,true,false),
            2=>new(2,86,68,72,105,48,true,false),
            3=>new(3,60,50,62,100,40,true,false),
            4=>new(4,12,10,0,60,0,false,true),
            _=>new()
        };
    }
    private const string IslandLivingHead="nexora-island-living 1";
    private IslandLiving islandLiving=new();
    private string IslandLivingPath=>Path.Combine(store.DirectoryPath,"island-living-glass.txt");
    private System.Windows.Threading.DispatcherTimer? islandLivingSave;
    private readonly List<Button> islandLivingPresets=new(),islandLivingToggles=new();
    private Slider? islandLivingOuter,islandLivingInner,islandLivingAmbient,islandLivingSpeed,islandLivingCursor;
    private TextBlock? islandLivingOuterText,islandLivingInnerText,islandLivingAmbientText,islandLivingSpeedText,islandLivingCursorText;
    private const string IslandBehaviorHead = "nexora-island-behavior 1";
    private IslandBehavior islandBehavior = new();
    private System.Windows.Threading.DispatcherTimer? islandBehaviorSave;
    private readonly List<Button> islandBorderModes = new(), islandBehaviorToggles = new();
    private Slider? islandMagnet, islandBorderSpeed, islandBorderBrightness, islandBorderGlow, islandBorderThickness;
    private TextBlock? islandMagnetText, islandBorderSpeedText, islandBorderBrightnessText, islandBorderGlowText, islandBorderThicknessText;
    private string IslandBehaviorPath => Path.Combine(store.DirectoryPath, "island-behavior.txt");
    private static readonly (string Id, string Name)[] IslandThemes = { ("aurora", "Aurora"), ("obsidian", "Obsidian"), ("ocean", "Ocean"), ("sakura", "Sakura"), ("pure", "Pure") };
    private const string IslandLookHead = "nexora-island-look 1";

    [DllImport("user32.dll", EntryPoint = "RegisterWindowMessageW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint RegisterIslandLookMessage(string name);
    [DllImport("user32.dll", EntryPoint = "PostMessageW", ExactSpelling = true)]
    private static extern bool PostIslandLookMessage(IntPtr window, uint message, IntPtr wide, IntPtr low);

    private IslandLook islandLook = new();
    private string islandFrame = "compact";
    private Image? islandPreview;
    private Grid? islandStage;
    private WrapPanel? islandCompactFrames, islandExpandedFrames;
    private Button? islandCompactCategory, islandExpandedCategory;
    private DataTemplate? islandChipContentTemplate;
    private Grid? islandColumns;
    private readonly List<Button> islandFramePills = new(), islandThemeTiles = new(), islandPlacements = new(), islandOpenings = new();
    private Slider? islandScale, islandOpacity;
    private TextBlock? islandScaleText, islandOpacityText, islandLookState, islandPreviewNote;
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

    private IslandBehavior ReadIslandBehavior()
    {
        try
        {
            var file = new FileInfo(IslandBehaviorPath);
            if (!file.Exists || file.Length is < 2 or > 128 || (file.Attributes & FileAttributes.ReparsePoint) != 0) return new();
            string text = File.ReadAllText(file.FullName).Trim();
            if (!text.StartsWith(IslandBehaviorHead + " ", StringComparison.Ordinal)) return new();
            var p = text[IslandBehaviorHead.Length..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Select(v => int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : -1).ToArray();
            bool ok = (p.Length == 11 || p.Length == 12 && p[11] is >= 0 and <= 100) && new[] { 0, 1, 7, 8, 9, 10 }.All(i => p[i] is 0 or 1)
                && p[2] is >= 0 and <= 14 && p[3] is >= 25 and <= 200 && p[4] is >= 0 and <= 100
                && p[5] is >= 0 and <= 100 && p[6] is >= 1 and <= 3;
            return ok ? new(p[0] == 1, p[1] == 1, p[2], p[3], p[4], p[5], p[6], p[7] == 1,
                p[8] == 1, p[9] == 1, p[10] == 1, p.Length == 12 ? p[11] : 100) : new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new(); }
    }

    private IslandLiving ReadIslandLiving()
    {
        try
        {
            var f=new FileInfo(IslandLivingPath);
            if(!f.Exists||f.Length is <2 or >128||(f.Attributes&FileAttributes.ReparsePoint)!=0)return new();
            string text=File.ReadAllText(f.FullName).Trim();
            if(!text.StartsWith(IslandLivingHead+" ",StringComparison.Ordinal))return new();
            var p=text[IslandLivingHead.Length..].Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)
                .Select(v=>int.TryParse(v,NumberStyles.None,CultureInfo.InvariantCulture,out int n)?n:-1).ToArray();
            bool ok=p.Length==8&&p[0] is >=0 and <=4&&new[]{1,2,3,5}.All(i=>p[i] is >=0 and <=100)
                &&p[4] is >=25 and <=200&&p[6] is 0 or 1&&p[7] is 0 or 1;
            return ok?new(p[0],p[1],p[2],p[3],p[4],p[5],p[6]==1,p[7]==1):new();
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){return new();}
    }
    private void SaveIslandLiving()
    {
        islandLivingSave?.Stop();
        if(safeMode||readOnly)return;
        string pending=IslandLivingPath+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            Directory.CreateDirectory(store.DirectoryPath);var l=islandLiving;
            File.WriteAllText(pending,string.Create(CultureInfo.InvariantCulture,
                $"{IslandLivingHead} {l.Preset} {l.Outer} {l.Inner} {l.Ambient} {l.AmbientSpeed} {l.Cursor} {(l.Micro?1:0)} {(l.Energy?1:0)}\n"));
            File.Move(pending,IslandLivingPath,overwrite:true);
            uint msg=RegisterIslandLookMessage("NEXORA.Island.Look.v1");
            if(msg!=0)PostIslandLookMessage(new IntPtr(0xffff),msg,IntPtr.Zero,IntPtr.Zero);
            if(islandLookState is not null)islandLookState.Text=TranslateStudio("Living Glass сохранён. Проверь запущенный остров.");
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException)
        {if(islandLookState is not null)islandLookState.Text=TranslateStudio("Не удалось сохранить Living Glass.");}
        finally{try{File.Delete(pending);}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}}
    }
    private void ChangeIslandLiving(IslandLiving next)
    {
        if(islandLookFilling||next==islandLiving)return;
        islandLiving=next;ShowIslandLook();
        islandLivingSave??=new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(220),System.Windows.Threading.DispatcherPriority.Background,(_,_)=>SaveIslandLiving(),Dispatcher);
        islandLivingSave.Stop();islandLivingSave.Start();
    }
    private void SaveIslandBehavior()
    {
        islandBehaviorSave?.Stop();
        if (safeMode || readOnly) return;
        string pending = IslandBehaviorPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(store.DirectoryPath);
            var b = islandBehavior;
            File.WriteAllText(pending, string.Create(CultureInfo.InvariantCulture,
                $"{IslandBehaviorHead} {(b.AutoLeave ? 1 : 0)} {(b.KeepOpen ? 1 : 0)} {b.Border} {b.Speed} {b.Brightness} {b.Glow} {b.Thickness} {(b.Reverse ? 1 : 0)} {(b.Compact ? 1 : 0)} {(b.Expanded ? 1 : 0)} {(b.Reduced ? 1 : 0)} {b.Magnet}\n"));
            File.Move(pending, IslandBehaviorPath, overwrite: true);
            uint message = RegisterIslandLookMessage("NEXORA.Island.Look.v1");
            if (message != 0) PostIslandLookMessage(new IntPtr(0xffff), message, IntPtr.Zero, IntPtr.Zero);
            if (islandLookState is not null) islandLookState.Text = TranslateStudio("Поведение сохранено. Рамка обновится на запущенном острове.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { if (islandLookState is not null) islandLookState.Text = TranslateStudio("Не удалось сохранить поведение острова."); }
        finally
        {
            try { File.Delete(pending); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private void ChangeIslandBehavior(IslandBehavior next)
    {
        if (islandLookFilling || next == islandBehavior) return;
        islandBehavior = next;
        ShowIslandLook();
        islandBehaviorSave ??= new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(220), System.Windows.Threading.DispatcherPriority.Background, (_, _) => SaveIslandBehavior(), Dispatcher);
        islandBehaviorSave.Stop(); islandBehaviorSave.Start();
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
        var compactFrames = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
        var expandedFrames = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
        islandCompactFrames=compactFrames;islandExpandedFrames=expandedFrames;
        foreach (var (id, name) in new[] { ("compact", "Часы"), ("track", "Музыка"), ("timer-demo", "Таймер"), ("media-timer-demo", "Музыка + таймер"), ("discord-demo", "Discord · демо"), ("telegram-demo", "Telegram · демо"), ("multi-demo", "Несколько событий"), ("home", "Главная"), ("music", "Плеер"), ("timer", "Таймер · раскрытый"), ("pc", "ПК · демо"), ("widgets", "Виджеты"), ("sound", "Звук · демо"), ("aurora", "Аврора"), ("tools", "Инструменты"), ("privacy", "Микрофон · демо"), ("clipboard", "Буфер · недоступен") })
        {
            var pill = new Button { Content = name, Tag = id, Style = (Style)FindResource("StudioTab"), Margin = new Thickness(3, 0, 3, 0) };
            pill.Click += (_, _) => { islandFrame = id; ShowIslandLook(); };
            islandFramePills.Add(pill);
            (Island3CompactPreview.IsCompact(id) ? compactFrames : expandedFrames).Children.Add(pill);
        }
        islandPreviewNote = Say("", 12, false, "HomeBannerInk", true);
        islandPreviewNote.Margin = new Thickness(0, 9, 0, 0);
        var left = new StackPanel();
        left.Children.Add(Say("Предпросмотр острова", 18, true));
        var category = new WrapPanel { Margin = new Thickness(0,10,0,4) };
        islandCompactCategory=new Button { Content="Компактный",Style=(Style)FindResource("StudioTab"),Margin=new Thickness(0,0,6,0) };
        islandExpandedCategory=new Button { Content="Раскрытый · снимки",Style=(Style)FindResource("StudioTab") };
        islandCompactCategory.Click+=(_,_)=>{islandFrame="compact";ShowIslandLook();};
        islandExpandedCategory.Click+=(_,_)=>{islandFrame="home";ShowIslandLook();};
        category.Children.Add(islandCompactCategory);category.Children.Add(islandExpandedCategory);
        left.Children.Add(category);left.Children.Add(compactFrames);left.Children.Add(expandedFrames);
        scene.Margin = new Thickness(0, 12, 0, 0);
        left.Children.Add(scene); left.Children.Add(islandPreviewNote);
        var inspect = new Button { Content="Открыть в исходном размере",Style=(Style)FindResource("StudioTab"),
            HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,8,0,0) };
        inspect.Click+=(_,_)=>{var window=CreateIslandPreviewWindow();window?.ShowDialog();};
        left.Children.Add(inspect);

        // ---- settings
        TextBlock Caption(string text, double top) { var t = Say(text, 13.5, true); t.Margin = new Thickness(0, top, 0, 8); return t; }
        var right = new StackPanel();
        right.Children.Add(Say("Внешний вид", 18, true));
        right.Children.Add(Caption("Тема острова · проверенные снимки", 12));
        var themes = new UniformGrid { Columns = 5, Margin = new Thickness(-4, 0, -4, 0) };
        for (int i = 0; i < IslandThemes.Length; i++)
        {
            int index = i;
            var picture = new Border { Height = 46, CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(2), Background = new ImageBrush(IslandPicture("Island3/home-" + i + ".png", 240)) { Stretch = Stretch.UniformToFill } };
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
            var slider = new Slider { Minimum = low, Maximum = high, SmallChange = 1, LargeChange = 5, TickFrequency = high <= 3 ? 1 : 5, IsSnapToTickEnabled = true, Style = (Style)FindResource("StudioSlider") };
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
        islandLookFilling = true;
        islandMagnet = Ruler("Притяжение к курсору · 0 выключает", 0, out islandMagnetText, 100,
            v => ChangeIslandBehavior(islandBehavior with { Magnet = v }));
        islandLookFilling = false;
        right.Children.Add(Caption("Поведение", 14));
        var behaviorButtons = new WrapPanel();
        void Toggle(string name, int id, Func<IslandBehavior, IslandBehavior> change)
        {
            var pill = new Button { Content = name, Tag = id, Style = (Style)FindResource("StudioTab"), Margin = new Thickness(0, 0, 6, 5) };
            pill.Click += (_, _) => ChangeIslandBehavior(change(islandBehavior));
            islandBehaviorToggles.Add(pill); behaviorButtons.Children.Add(pill);
        }
        Toggle("Закрывать при уходе мыши", 0, b => b with { AutoLeave = !b.AutoLeave });
        Toggle("Закрепить", 1, b => b with { KeepOpen = !b.KeepOpen });
        Toggle("Уменьшить движение", 2, b => b with { Reduced = !b.Reduced });
        right.Children.Add(behaviorButtons);
        right.Children.Add(Say("Автозакрытие действует только после наведения; нажатие на элемент закрепляет текущую панель до явного сворачивания.", 11, false, "HomeBannerInk", true));
        right.Children.Add(Caption("RGB · рамка острова", 16));
        var modes = new WrapPanel();
        foreach (var (name, id) in new[] { ("Нет", 0), ("Aurora", 1), ("Sunset", 2), ("Ocean", 3),
            ("Neon", 4), ("Rainbow", 5), ("NEXORA Signature", 6), ("Breathing", 7), ("Comet", 8), ("Double Comet", 9), ("Wave", 10),
            ("Solar", 11), ("Arctic", 12), ("Static", 13), ("Album Colors", 14) })
        {
            var pill = new Button { Content = name, Tag = id, Style = (Style)FindResource("StudioTab"), Margin = new Thickness(0, 0, 6, 5) };
            pill.Click += (_, _) => ChangeIslandBehavior(islandBehavior with { Border = id });
            islandBorderModes.Add(pill); modes.Children.Add(pill);
        }
        right.Children.Add(modes);
        islandLookFilling = true;
        islandBorderSpeed = Ruler("Скорость переливания", 25, out islandBorderSpeedText, 200, v => ChangeIslandBehavior(islandBehavior with { Speed = v }));
        islandBorderBrightness = Ruler("Яркость рамки", 0, out islandBorderBrightnessText, 100, v => ChangeIslandBehavior(islandBehavior with { Brightness = v }));
        islandBorderGlow = Ruler("Свечение рамки", 0, out islandBorderGlowText, 100, v => ChangeIslandBehavior(islandBehavior with { Glow = v }));
        islandBorderThickness = Ruler("Толщина рамки", 1, out islandBorderThicknessText, 3, v => ChangeIslandBehavior(islandBehavior with { Thickness = v }));
        islandLookFilling = false;
        // Reuse the toggle host, now appended after the RGB settings as a separate row.
        behaviorButtons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        Toggle("Обратное направление", 3, b => b with { Reverse = !b.Reverse });
        Toggle("Компактный", 4, b => b with { Compact = !b.Compact });
        Toggle("Раскрытый", 5, b => b with { Expanded = !b.Expanded });
        right.Children.Add(behaviorButtons);
        right.Children.Add(Say("Предпросмотр RGB в самом запущенном острове. При скрытии, игровом режиме и уменьшенном движении переливание останавливается.", 11, false, "HomeBannerInk", true));
        right.Children.Add(Caption("Living Glass · раскрытая панель", 16));
        var livingPresets=new WrapPanel();
        foreach(var (name,id) in new[]{("Aurora Signature",0),("Obsidian",1),("Liquid RGB",2),("Adaptive",3),("Minimal",4)})
        {
            var pill=new Button{Content=name,Tag=id,Style=(Style)FindResource("StudioTab"),Margin=new Thickness(0,0,6,5)};
            pill.Click+=(_,_)=>ChangeIslandLiving(IslandLiving.For(id));
            islandLivingPresets.Add(pill);livingPresets.Children.Add(pill);
        }
        right.Children.Add(livingPresets);
        islandLookFilling=true;
        islandLivingOuter=Ruler("Свечение раскрытого контура",0,out islandLivingOuterText,100,v=>ChangeIslandLiving(islandLiving with{Outer=v}));
        islandLivingInner=Ruler("Внутренний краевой свет",0,out islandLivingInnerText,100,v=>ChangeIslandLiving(islandLiving with{Inner=v}));
        islandLivingAmbient=Ruler("Атмосферный свет",0,out islandLivingAmbientText,100,v=>ChangeIslandLiving(islandLiving with{Ambient=v}));
        islandLivingSpeed=Ruler("Скорость атмосферы",25,out islandLivingSpeedText,200,v=>ChangeIslandLiving(islandLiving with{AmbientSpeed=v}));
        islandLivingCursor=Ruler("Свет под курсором",0,out islandLivingCursorText,100,v=>ChangeIslandLiving(islandLiving with{Cursor=v}));
        islandLookFilling=false;
        var livingToggles=new WrapPanel{Margin=new Thickness(0,8,0,0)};
        void LivingToggle(string name,int id,Func<IslandLiving,IslandLiving> change){
            var pill=new Button{Content=name,Tag=id,Style=(Style)FindResource("StudioTab"),Margin=new Thickness(0,0,6,5)};
            pill.Click+=(_,_)=>ChangeIslandLiving(change(islandLiving));
            islandLivingToggles.Add(pill);livingToggles.Children.Add(pill);
        }
        LivingToggle("Микроанимации",0,l=>l with{Micro=!l.Micro});
        LivingToggle("Экономия энергии",1,l=>l with{Energy=!l.Energy});
        right.Children.Add(livingToggles);
        right.Children.Add(Say("Пресеты не меняют выбранный эффект RGB или размеры. Актуальная анимация видна в запущенном острове, а не в статическом снимке.",11,false,"HomeBannerInk",true));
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
        islandBehavior = safeMode ? new() : ReadIslandBehavior();
        islandLiving=safeMode?new():ReadIslandLiving();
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
        if (islandStage is not null) islandStage.Height = Island3CompactPreview.IsCompact(islandFrame) ? 175 : (wide ? 420 : 390);
    }

    // The stage keeps room for the largest size, so moving the slider shows the real proportion.
    private void FitIslandPreview()
    {
        if (islandPreview is null || islandStage is null || islandStage.ActualWidth < 1 || !(islandPreview.Width > 0)) return;
        double desired=islandLook.Scale/100.0;
        double fit = Math.Min((islandStage.ActualWidth - 16) / islandPreview.Width, (islandStage.ActualHeight - 24) / islandPreview.Height);
        fit = Math.Clamp(Math.Min(fit,desired),.15,1.2);
        islandPreview.LayoutTransform = new ScaleTransform(fit, fit);
        if(islandPreviewNote is not null)
        {
            string detail=Island3CompactPreview.IsCompact(islandFrame)
                ? "Интерактивный визуальный пример · тестовые события, общая геометрия с нативным островом."
                : islandFrame=="home" ? "Проверенный снимок нативной сборки · не живой экран."
                : "Проверенный снимок нативной сборки Aurora · тестовые данные.";
            islandPreviewNote.Text=TranslateStudio(detail)+" · "+Math.Round(fit*100).ToString(CultureInfo.CurrentCulture)+"%";
        }
    }

    // Explicit user-opened inspection, never starts or communicates with Native Host.
    private Window? CreateIslandPreviewWindow()
    {
        if(islandPreview?.Source is not ImageSource source)return null;
        double w=islandPreview.Width,h=islandPreview.Height;
        var actual=new Image{Source=source,Width=w,Height=h,Stretch=Stretch.Fill,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        if(!Island3CompactPreview.IsCompact(islandFrame))actual.Clip=new RectangleGeometry(new Rect(0,0,w,h),20,20);
        var scroll=new ScrollViewer{HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=actual};
        scroll.SetResourceReference(BackgroundProperty,"SceneHeroCover");
        var previewKind=TranslateStudio(Island3CompactPreview.IsCompact(islandFrame)?"Предпросмотр":"Проверенный снимок сборки");
        var caption=Say(previewKind+" · "+w.ToString("0",CultureInfo.InvariantCulture)+" × "+h.ToString("0",CultureInfo.InvariantCulture)+" · "+TranslateStudio("Исходный размер"),13,true);
        caption.Margin=new Thickness(12,10,12,10);
        var panel=new DockPanel();DockPanel.SetDock(caption,Dock.Top);panel.Children.Add(caption);panel.Children.Add(scroll);
        var window=new Window{Owner=this,Title="NEXORA Island · предпросмотр",Content=panel,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=Math.Min(w+48,SystemParameters.WorkArea.Width-30),Height=Math.Min(h+92,SystemParameters.WorkArea.Height-30),MinWidth=300,MinHeight=160,ShowInTaskbar=false};
        foreach(var key in new[]{"Ground","Ink","SceneHeroCover","HomeBannerInk"})if(TryFindResource(key) is Brush brush)window.Resources[key]=brush;
        window.SetResourceReference(BackgroundProperty,"Ground");window.SetResourceReference(ForegroundProperty,"Ink");
        window.KeyDown+=(_,e)=>{if(e.Key==System.Windows.Input.Key.Escape)window.Close();};
        return window;
    }

    private void ShowIslandLook()
    {
        if (islandPreview is null || islandScale is null || islandOpacity is null || islandScaleText is null || islandOpacityText is null) return;
        if(Island3CompactPreview.IsCompact(islandFrame))
        {
            var preview=Island3CompactPreview.Render(islandFrame,islandLook.Theme);
            islandPreview.Source=preview;islandPreview.Width=preview.Width;islandPreview.Height=preview.Height;islandPreview.Clip=null;
        }
        else
        {
            // Exact byte-for-byte pinned native hosted test snapshots. Expanded
            // states are read-only samples, not a second source of live data.
            var frame = islandFrame=="home" ? "home-"+islandLook.Theme : islandFrame;
            var picture=IslandPicture("Island3/"+frame+".png");
            islandPreview.Source=picture;islandPreview.Width=picture.PixelWidth;islandPreview.Height=picture.PixelHeight;
            // Captured original PNG remains untouched; only the preview uses the
            // native rounded outer surface, instead of displaying its rectangular buffer.
            islandPreview.Clip=new RectangleGeometry(new Rect(0,0,picture.PixelWidth,picture.PixelHeight),20,20);
        }
        bool compact=Island3CompactPreview.IsCompact(islandFrame);
        if(islandCompactFrames is not null)islandCompactFrames.Visibility=compact?Visibility.Visible:Visibility.Collapsed;
        if(islandExpandedFrames is not null)islandExpandedFrames.Visibility=compact?Visibility.Collapsed:Visibility.Visible;
        if(islandCompactCategory is not null)Mark(islandCompactCategory,compact);
        if(islandExpandedCategory is not null)Mark(islandExpandedCategory,!compact);
        LayoutIslandLook();
        FitIslandPreview();
        islandPreview.Opacity = islandLook.Opacity / 100.0;
        islandPreview.Margin = new Thickness(0, islandLook.Edge ? 0 : 14, 0, 0);
        islandLookFilling = true;
        islandScale.Value = islandLook.Scale; islandOpacity.Value = islandLook.Opacity;
        if (islandBorderSpeed is not null && islandBorderBrightness is not null && islandBorderGlow is not null && islandBorderThickness is not null)
        {
            islandMagnet!.Value = islandBehavior.Magnet; islandMagnetText!.Text = islandBehavior.Magnet + "%";
            islandBorderSpeed.Value = islandBehavior.Speed; islandBorderBrightness.Value = islandBehavior.Brightness;
            islandBorderGlow.Value = islandBehavior.Glow; islandBorderThickness.Value = islandBehavior.Thickness;
            islandBorderSpeedText!.Text = islandBehavior.Speed + "%"; islandBorderBrightnessText!.Text = islandBehavior.Brightness + "%";
            islandBorderGlowText!.Text = islandBehavior.Glow + "%"; islandBorderThicknessText!.Text = islandBehavior.Thickness + " px";
        }
        if(islandLivingOuter is not null&&islandLivingInner is not null&&islandLivingAmbient is not null&&islandLivingSpeed is not null&&islandLivingCursor is not null)
        {
            islandLivingOuter.Value=islandLiving.Outer;islandLivingInner.Value=islandLiving.Inner;
            islandLivingAmbient.Value=islandLiving.Ambient;islandLivingSpeed.Value=islandLiving.AmbientSpeed;islandLivingCursor.Value=islandLiving.Cursor;
            islandLivingOuterText!.Text=islandLiving.Outer+"%";islandLivingInnerText!.Text=islandLiving.Inner+"%";
            islandLivingAmbientText!.Text=islandLiving.Ambient+"%";islandLivingSpeedText!.Text=islandLiving.AmbientSpeed+"%";islandLivingCursorText!.Text=islandLiving.Cursor+"%";
        }
        islandLookFilling = false;
        islandScaleText.Text = islandLook.Scale + "%"; islandOpacityText.Text = islandLook.Opacity + "%";
        void Mark(Button item, bool on)
        {
            StudioNavSelection.SetIsCurrent(item,on);
            item.SetResourceReference(BorderBrushProperty,on?"Accent":"Ground");
            item.SetResourceReference(ForegroundProperty,on&&!SystemParameters.HighContrast?"SceneActionText":"Ink");
            // The application's implicit TextBlock style supplies Ink, overriding inherited
            // foreground. Bind the actual chip caption to its own Button, not broad theme styles.
            if(islandChipContentTemplate is null)
            {
                var caption=new FrameworkElementFactory(typeof(TextBlock));
                caption.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding());
                caption.SetBinding(TextBlock.ForegroundProperty,new System.Windows.Data.Binding("Foreground"){
                    RelativeSource=new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor,typeof(Button),1)});
                islandChipContentTemplate=new DataTemplate{VisualTree=caption};
            }
            item.ContentTemplate=islandChipContentTemplate;
            AutomationProperties.SetItemStatus(item,on?TranslateStudio("Выбрано"):"");
        }
        void Edge(Button item, bool on) { ((Border)item.Tag).SetResourceReference(Border.BorderBrushProperty, on ? "Accent" : "HomeCardEdge"); AutomationProperties.SetItemStatus(item, on ? TranslateStudio("Выбрано") : ""); }
        foreach (var pill in islandFramePills) Mark(pill, Equals(pill.Tag, islandFrame));
        for (int i = 0; i < islandThemeTiles.Count; i++) Edge(islandThemeTiles[i], i == islandLook.Theme);
        foreach (var item in islandPlacements) Edge(item, Equals(item.DataContext, islandLook.Edge));
        foreach (var item in islandOpenings) Mark(item, Equals(item.DataContext, islandLook.Click));
        foreach (var item in islandBorderModes) Mark(item, Equals(item.Tag, islandBehavior.Border));
        bool[] states = { islandBehavior.AutoLeave, islandBehavior.KeepOpen, islandBehavior.Reduced, islandBehavior.Reverse, islandBehavior.Compact, islandBehavior.Expanded };
        foreach (var item in islandBehaviorToggles) if (item.Tag is int i && i >= 0 && i < states.Length) Mark(item, states[i]);
        foreach(var item in islandLivingPresets)Mark(item,Equals(item.Tag,islandLiving.Preset));
        foreach(var item in islandLivingToggles)Mark(item,Equals(item.Tag,0)?islandLiving.Micro:islandLiving.Energy);
    }
}
