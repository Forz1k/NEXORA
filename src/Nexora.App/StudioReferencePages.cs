using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Forms = System.Windows.Forms;

namespace Nexora.App;

// Reference 01/02 compositions for the inner pages. Each block only arranges routes, switches and
// readings that already exist; an unavailable reading stays a dash.
public partial class MainWindow
{
    private const string CheckGlyph = "M4,12 L9,17 L20,6", DashGlyph = "M6,12 H18";
    private StudioArcGauge? systemGauge;
    private TextBlock? systemGaugeText, systemGaugeState;
    private readonly Dictionary<string, (Path Mark, TextBlock Value)> systemRows = new();
    private UniformGrid? systemTiles, deviceTiles, deviceList;
    private TextBlock? deviceState;
    private readonly Dictionary<string, (TextBlock Text, Border Pill)> automationStates = new();
    private CheckBox? automationSmart;
    private StackPanel? auroraWorkspace, auroraTalk;
    private TextBox? auroraInput;
    private WrapPanel? widgetPills;

    private static Geometry G(string data) => Geometry.Parse(data);

    private static TextBlock Say(string text, double size, bool strong = false, string ink = "Ink", bool wrap = false)
    {
        var block = new TextBlock
        {
            Text = text, FontSize = size, FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis
        };
        block.SetResourceReference(TextBlock.ForegroundProperty, ink);
        return block;
    }

    private Path Glyph(string data, double size, string ink = "HomeGlyphInk") => Glyph(G(data), size, ink);
    private Path Glyph(Geometry data, double size, string ink = "HomeGlyphInk")
    {
        var path = new Path { Data = data, Style = (Style)FindResource("HomeTileGlyph"), Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        path.SetResourceReference(Shape.StrokeProperty, ink);
        return path;
    }

    private ContentControl Glass(UIElement content, Thickness margin, string? paint = null)
    {
        var card = new ContentControl { Content = content, Style = (Style)FindResource("HomeGlass"), Margin = margin };
        if (paint is not null) card.SetResourceReference(BackgroundProperty, paint);
        return card;
    }

    private Button GlassTile(string title, string detail, Geometry glyph, RoutedEventHandler click, bool centred = false)
    {
        var copy = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var icon = Glyph(glyph, 26);
        var head = Say(title, 15, true);
        head.Margin = new Thickness(0, 10, 0, 2);
        var sub = Say(detail, 12, false, "HomeBannerInk");
        if (centred) icon.HorizontalAlignment = head.HorizontalAlignment = sub.HorizontalAlignment = HorizontalAlignment.Center;
        copy.Children.Add(icon); copy.Children.Add(head); copy.Children.Add(sub);
        var tile = new Button { Content = copy, Style = (Style)FindResource("HomeTile"), Height = 118 };
        AutomationProperties.SetName(tile, title);
        tile.Click += click;
        return tile;
    }

    private void InitializeReferencePages()
    {
        BuildSystemOverview();
        BuildDeviceOverview();
        BuildAutomationOverview();
        BuildAuroraWorkspace();
        BuildWidgetPills();
        BuildIslandLook();
        TintProfileCards();
        DiagnosticsPage.IsVisibleChanged += (_, _) => RefreshSystemOverview();
        AutomationHub.IsVisibleChanged += (_, _) => RefreshAutomationOverview();
        ReferenceHub.IsVisibleChanged += (_, _) => RefreshHubOverview();
    }

    // Reference 02: every profile card carries its own hue and one symbol beside the name.
    private void TintProfileCards()
    {
        var symbols = new Dictionary<string, (string Tint, Geometry Data)>
        {
            ["games"] = ("Games", (Geometry)FindResource("IconGamingNav")),
            ["work"] = ("Work", G("M4,8 H20 V19 H4 Z M9,8 V5 H15 V8 M4,13 H20")),
            ["stream"] = ("Stream", G("M12,10 A2,2 0 1 1 11.99,10 M8,16 A6,6 0 0 1 8,8 M16,8 A6,6 0 0 1 16,16 M5,19 A10,10 0 0 1 5,5 M19,5 A10,10 0 0 1 19,19")),
            ["night"] = ("Night", G("M19,14.5 A8,8 0 1 1 9.5,5 A6.4,6.4 0 0 0 19,14.5 Z")),
            ["music"] = ("Music", G("M9,18 V6 L19,4 V16 M9,18 A2.5,2.5 0 1 1 8.99,17 M19,16 A2.5,2.5 0 1 1 18.99,15"))
        };
        foreach (var card in StudioModeCards.Items.OfType<ListBoxItem>())
        {
            if (card.Tag is not string id || !symbols.TryGetValue(id, out var symbol) || card.Content is not StackPanel body || body.Children[0] is not TextBlock title) continue;
            card.SetResourceReference(BackgroundProperty, "ProfileTint" + symbol.Tint);
            body.Children.RemoveAt(0);
            title.Margin = new Thickness(11, 0, 0, 0); title.VerticalAlignment = VerticalAlignment.Center;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
            row.Children.Add(Glyph(symbol.Data, 22, "Ink")); row.Children.Add(title);
            body.Children.Insert(0, row);
        }
    }

    private void LayoutReferencePages()
    {
        if (systemTiles is null || deviceTiles is null || deviceList is null) return;
        double width = StudioClientWidth - Sidebar.Width - 56;
        systemTiles.Columns = width >= 760 ? 4 : 2;
        deviceList.Columns = width >= 760 ? 4 : 2;
        deviceTiles.Columns = width >= 700 ? 3 : 1;
        LayoutIslandLook();
    }

    // ---- System

    private void BuildSystemOverview()
    {
        systemGauge = new StudioArcGauge { Width = 212, Height = 212, Thickness = 11 };
        systemGauge.SetResourceReference(StudioArcGauge.TrackProperty, "HomeGaugeTrack");
        systemGauge.SetResourceReference(StudioArcGauge.FillProperty, "HomeGaugeFill");
        systemGaugeText = Say("—", 44, true); systemGaugeText.HorizontalAlignment = HorizontalAlignment.Center;
        var caption = Say("Загрузка процессора", 13, false, "HomeBannerInk"); caption.HorizontalAlignment = HorizontalAlignment.Center;
        systemGaugeState = Say("", 13, true, "Positive"); systemGaugeState.HorizontalAlignment = HorizontalAlignment.Center; systemGaugeState.Margin = new Thickness(0, 3, 0, 0);
        var centre = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        centre.Children.Add(systemGaugeText); centre.Children.Add(caption); centre.Children.Add(systemGaugeState);
        var dial = new Grid { Margin = new Thickness(18, 4, 34, 0) };
        dial.Children.Add(systemGauge); dial.Children.Add(centre);

        var list = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        foreach (var (id, name) in new[] { ("gpu", "Видеокарта"), ("ram", "Память"), ("vram", "Видеопамять"), ("disk", "Место на диске профиля"), ("game", "Игровой режим") })
        {
            var mark = Glyph(DashGlyph, 15, "HomeBannerInk");
            var value = Say("—", 14, true); value.HorizontalAlignment = HorizontalAlignment.Right;
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 0), MinHeight = 38 };
            DockPanel.SetDock(mark, Dock.Left); DockPanel.SetDock(value, Dock.Right);
            mark.Margin = new Thickness(0, 0, 14, 0); value.VerticalAlignment = VerticalAlignment.Center;
            var label = Say(name, 14.5); label.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(mark); row.Children.Add(value); row.Children.Add(label);
            list.Children.Add(row);
            systemRows[id] = (mark, value);
        }
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition());
        body.RowDefinitions.Add(new RowDefinition());
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetColumn(list, 1);
        list.Margin = new Thickness(0, 0, 14, 0);
        var scan = new Button { Content = "Проверить, что можно очистить", Style = (Style)FindResource("StudioPrimary"), MinHeight = 42, FontSize = 14.5, Margin = new Thickness(0, 14, 0, 2), Tag = "care-analysis" };
        scan.Click += OpenSceneRoute;
        Grid.SetRow(scan, 1); Grid.SetColumnSpan(scan, 2);
        body.Children.Add(dial); body.Children.Add(list); body.Children.Add(scan);

        systemTiles = new UniformGrid { Columns = 4, Margin = new Thickness(-6, 14, -6, 16) };
        systemTiles.Children.Add(GlassTile("Очистка", "Анализ и удаление", (Geometry)FindResource("IconSystemCareNav"), (_, _) => SystemCareNav.IsChecked = true, true));
        systemTiles.Children.Add(GlassTile("Процессы", "Снимок по запросу", G("M4,6 H20 M4,12 H20 M4,18 H14"), (_, e) => SelectMonitorReference(MonitorRouteProcesses, e), true));
        systemTiles.Children.Add(GlassTile("Сеть", "Диагностика", G("M2,8.5 A15,15 0 0 1 22,8.5 M5.5,12.5 A10,10 0 0 1 18.5,12.5 M9,16.3 A5,5 0 0 1 15,16.3 M12,20 V20.1"), (_, e) => SelectMonitorReference(MonitorRouteNetwork, e), true));
        systemTiles.Children.Add(GlassTile("Игровой режим", "Профили игр", (Geometry)FindResource("IconGamingNav"), (_, _) => GamingNav.IsChecked = true, true));

        MonitorOverviewPane.Children.Insert(0, Glass(body, new Thickness(0)));
        MonitorOverviewPane.Children.Insert(1, systemTiles);
        MonitorTopTiles.Visibility = Visibility.Collapsed; // the same four readings are in the dial, the list and the graphs below
        foreach (var source in new[] { MonitorCpuValue, MonitorGpuValue, MonitorRamValue, MonitorVramValue })
            DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock)).AddValueChanged(source, (_, _) => RefreshSystemOverview());
    }

    private static double? ReadPercent(string text)
    {
        var match = Regex.Match(text, @"^\s*(\d{1,3}(?:[.,]\d+)?)\s*%", RegexOptions.CultureInvariant);
        return match.Success && double.TryParse(match.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && value <= 100 ? value : null;
    }

    private void RefreshSystemOverview()
    {
        if (systemGauge is null || systemGaugeText is null || systemGaugeState is null || !DiagnosticsPage.IsVisible) return;
        double? cpu = ReadPercent(MonitorCpuValue.Text);
        systemGauge.Reading = cpu ?? double.NaN;
        systemGaugeText.Text = cpu is double load ? $"{load:F0}%" : "—";
        systemGaugeState.Text = TranslateStudio(cpu switch { null => "Жду измерение", < 60 => "Спокойно", < 85 => "Под нагрузкой", _ => "Высокая нагрузка" });
        systemGaugeState.SetResourceReference(TextBlock.ForegroundProperty, cpu is null ? "HomeBannerInk" : cpu < 60 ? "Positive" : "RoleWarmInk");
        void Row(string id, string value, bool known)
        {
            var (mark, text) = systemRows[id];
            text.Text = known ? value : "—";
            mark.Data = G(known ? CheckGlyph : DashGlyph);
            mark.SetResourceReference(Shape.StrokeProperty, known ? "Positive" : "HomeBannerInk");
        }
        Row("gpu", MonitorGpuValue.Text, MonitorGpuValue.Text != "—");
        Row("ram", MonitorRamValue.Text, MonitorRamValue.Text != "—");
        Row("vram", MonitorVramValue.Text, MonitorVramValue.Text != "—");
        ReadCapacity();
        Row("disk", CareCapacity.Text, CareCapacity.Text.Any(char.IsDigit));
        Row("game", TranslateStudio(gaming ? "Включён" : "Выключен"), true);
    }

    // ---- Devices

    private void BuildDeviceOverview()
    {
        // A neutral outline of a phone. It never claims a model, a charge or a connection.
        var phone = new Grid { Width = 104, Height = 196, Margin = new Thickness(8, 2, 30, 2) };
        var shell = new Border { CornerRadius = new CornerRadius(20), BorderThickness = new Thickness(2.4), Padding = new Thickness(4) };
        shell.SetResourceReference(Border.BorderBrushProperty, "ShellSelectedEdge");
        shell.SetResourceReference(Border.BackgroundProperty, "Ground");
        var screen = new Border { CornerRadius = new CornerRadius(14) };
        screen.SetResourceReference(Border.BackgroundProperty, "ShellNavSelected");
        screen.Child = Glyph("M9,8 L5,12 L9,16 M15,8 L19,12 L15,16", 30, "Ink");
        ((Path)screen.Child).HorizontalAlignment = HorizontalAlignment.Center;
        shell.Child = screen;
        phone.Children.Add(shell);
        phone.Children.Add(new Border { Width = 30, Height = 7, CornerRadius = new CornerRadius(4), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 12, 0, 0), Background = Brushes.Black });

        deviceState = Say("", 13, false, "HomeBannerInk", true); deviceState.Margin = new Thickness(0, 4, 0, 14);
        deviceTiles = new UniformGrid { Columns = 3, Margin = new Thickness(-6, 0, -6, 0) };
        deviceTiles.Children.Add(GlassTile("Сопряжение", "QR и код", G("M4,4 H10 V10 H4 Z M14,4 H20 V10 H14 Z M4,14 H10 V20 H4 Z M14,14 H17 V17 M20,14 V20 H14"), (_, _) => SetHubRoute(39), true));
        deviceTiles.Children.Add(GlassTile("Запросы", "Входящие", G("M4,6 H20 V18 H4 Z M4,7 L12,13 L20,7"), (_, _) => SetHubRoute(42), true));
        deviceTiles.Children.Add(GlassTile("Настройки", "NEXORA Connect", (Geometry)FindResource("IconSettingsNav"), (_, _) => EnterSettingsCategory(76), true));
        foreach (Button tile in deviceTiles.Children) tile.Height = 104;
        var side = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        side.Children.Add(Say("Телефон", 21, true)); side.Children.Add(deviceState); side.Children.Add(deviceTiles);
        var body = new DockPanel();
        DockPanel.SetDock(phone, Dock.Left);
        body.Children.Add(phone); body.Children.Add(side);

        deviceList = new UniformGrid { Columns = 4, Margin = new Thickness(-6, 0, -6, 16) };
        var panel = new StackPanel { Visibility = Visibility.Collapsed };
        panel.Children.Add(Glass(body, new Thickness(0, 0, 0, 16)));
        var heading = Say("Мониторы этого компьютера", 16, true); heading.Margin = new Thickness(0, 0, 0, 10);
        panel.Children.Add(heading); panel.Children.Add(deviceList);
        ReferenceHub.Children.Insert(1, panel);
        deviceOverview = panel;
    }
    private StackPanel? deviceOverview;

    private void RefreshHubOverview()
    {
        if (deviceOverview is null || deviceState is null || deviceList is null || auroraWorkspace is null) return;
        deviceOverview.Visibility = hubRoute == 38 && ReferenceHub.IsVisible ? Visibility.Visible : Visibility.Collapsed;
        auroraWorkspace.Visibility = hubRoute == 33 && ReferenceHub.IsVisible ? Visibility.Visible : Visibility.Collapsed;
        if (deviceOverview.Visibility != Visibility.Visible) return;
        deviceState.Text = ConnectAvailability.Text;
        deviceList.Children.Clear();
        int index = 0;
        foreach (var display in Forms.Screen.AllScreens.Take(4))
        {
            index++;
            var copy = new StackPanel();
            copy.Children.Add(Glyph("M3,4 H21 V16 H3 Z M12,16 V20 M8,20 H16", 30));
            var name = Say(TranslateStudio("Монитор") + " " + index, 14.5, true); name.Margin = new Thickness(0, 11, 0, 2);
            copy.Children.Add(name);
            copy.Children.Add(Say($"{display.Bounds.Width} × {display.Bounds.Height}", 12, false, "HomeBannerInk"));
            var state = Say(TranslateStudio(display.Primary ? "Основной" : "Подключён"), 12, false, "Positive"); state.Margin = new Thickness(0, 5, 0, 0);
            copy.Children.Add(state);
            deviceList.Children.Add(Glass(copy, new Thickness(6, 0, 6, 0), "HomeTilePaint"));
        }
        var add = GlassTile("Добавить", "Сопрячь телефон", G("M12,5 V19 M5,12 H19"), (_, _) => SetHubRoute(39), true);
        add.Height = double.NaN;
        deviceList.Children.Add(add);
    }

    // ---- Automations

    private void BuildAutomationOverview()
    {
        automationOverview = new StackPanel { Visibility = Visibility.Collapsed };
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var create = new Button { Content = "+  Новый сценарий", Style = (Style)FindResource("StudioPrimary") };
        create.Click += (_, _) => SetAutomationRoute(48);
        DockPanel.SetDock(create, Dock.Right);
        head.Children.Add(create); head.Children.Add(Say("Когда → Если → Выполнить", 14, false, "HomeBannerInk"));
        ((TextBlock)head.Children[1]).VerticalAlignment = VerticalAlignment.Center;
        automationOverview.Children.Add(head);

        void Row(string id, string title, string detail, Geometry glyph, RoutedEventHandler open)
        {
            var badge = new Border { Width = 46, Height = 46, CornerRadius = new CornerRadius(12), Margin = new Thickness(0, 0, 16, 0) };
            badge.SetResourceReference(Border.BackgroundProperty, "ShellNavSelected");
            var icon = Glyph(glyph, 23, "Ink"); icon.HorizontalAlignment = HorizontalAlignment.Center; badge.Child = icon;
            var copy = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            copy.Children.Add(Say(title, 16, true)); copy.Children.Add(Say(detail, 12.5, false, "HomeBannerInk"));
            var line = new DockPanel();
            DockPanel.SetDock(badge, Dock.Left); line.Children.Add(badge);
            if (id == "smart")
            {
                automationSmart = new CheckBox { Style = (Style)FindResource("StudioSwitch"), VerticalAlignment = VerticalAlignment.Center, Focusable = true };
                AutomationProperties.SetName(automationSmart, title);
                automationSmart.Click += ToggleSmartFromOverview;
                DockPanel.SetDock(automationSmart, Dock.Right); line.Children.Add(automationSmart);
            }
            else
            {
                var text = Say("", 12, true);
                var pill = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 5, 12, 5), VerticalAlignment = VerticalAlignment.Center, Child = text };
                DockPanel.SetDock(pill, Dock.Right); line.Children.Add(pill);
                automationStates[id] = (text, pill);
            }
            line.Children.Add(copy);
            var card = new Button { Content = line, Style = (Style)FindResource("HomeTile"), Margin = new Thickness(0, 0, 0, 10), Padding = new Thickness(16, 13, 18, 13), HorizontalContentAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetName(card, title);
            card.Click += open;
            automationOverview.Children.Add(card);
        }
        Row("game", "Игровой режим", "Снижает нагрузку NEXORA, пока открыта выбранная игра", (Geometry)FindResource("IconGamingNav"), (_, _) => GamingNav.IsChecked = true);
        Row("smart", "Автоматическое оформление", "Меняет профиль Studio по времени и питанию", G("M19,14.5 A8,8 0 1 1 9.5,5 A6.4,6.4 0 0 0 19,14.5 Z"), (_, e) => { if (!ReferenceEquals(e.OriginalSource, automationSmart)) SelectBaseStudioRoute(ModesNav); });
        Row("remind", "Напоминания оформления", "Разовый и ежедневный предпросмотр сценария", G("M18,8 A6,6 0 0 0 6,8 C6,15 3,15 3,17 H21 C21,15 18,15 18,8 M10,20 A2,2 0 0 0 14,20"), (_, _) => SetAutomationRoute(49));
        Row("local", "Локальные команды", "Шаги NEXORA по сохранённой фразе", G("M4,5 L10,12 L4,19 M12,19 H20"), (_, _) => SetAutomationRoute(48));
        AutomationHub.Children.Insert(1, automationOverview);
    }
    private StackPanel? automationOverview;

    private void ToggleSmartFromOverview(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (automationSmart?.IsChecked == true) SmartModeEnable.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        else StopSmartModes("Автоматическое оформление остановлено.");
        RefreshAutomationOverview();
    }

    private void RefreshAutomationOverview()
    {
        if (automationOverview is null || automationSmart is null) return;
        automationOverview.Visibility = automationRoute == 47 && AutomationHub.IsVisible ? Visibility.Visible : Visibility.Collapsed;
        if (automationOverview.Visibility != Visibility.Visible) return;
        void State(string id, string text, bool active)
        {
            var (label, pill) = automationStates[id];
            label.Text = TranslateStudio(text);
            label.SetResourceReference(TextBlock.ForegroundProperty, active ? "Positive" : "HomeBannerInk");
            pill.SetResourceReference(Border.BackgroundProperty, "Ground");
        }
        State("game", gaming ? "Включён" : studioOptions.GameAuto ? "Ждёт игру" : "Выключен", gaming);
        State("remind", sequenceCatalogSnapshot is null ? "Открыть" : "Каталог открыт", false);
        State("local", workflowBook is null ? "Открыть" : TranslateStudio("Сценариев") + ": " + workflowBook.Entries.Count, workflowBook?.Entries.Count > 0);
        automationSmart.IsChecked = smartSession is not null;
        automationSmart.IsEnabled = smartSession is not null || CanEditSmartModes && smartDraft.Count > 0;
    }

    // ---- Aurora

    private void BuildAuroraWorkspace()
    {
        auroraWorkspace = new StackPanel { Visibility = Visibility.Collapsed };
        var card = new StackPanel();
        auroraTalk = new StackPanel();
        AddAuroraLine("Чем могу помочь?", false);
        card.Children.Add(auroraTalk);
        foreach (var (label, route) in new (string, Func<RadioButton>)[] { ("Открыть библиотеку игр", () => GamingNav), ("Настроить оформление", () => LooksNav),
            ("Показать системную информацию", () => DiagnosticsNav), ("Выбрать обои", () => WallpaperNav), ("Разместить виджеты", () => WidgetsNav) })
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            var mark = Glyph(CheckGlyph, 14, "Positive"); mark.Margin = new Thickness(0, 0, 14, 0);
            line.Children.Add(mark); line.Children.Add(Say(label, 14.5));
            var row = new Button { Content = line, Style = (Style)FindResource("SidebarShortcutPlain"), Margin = new Thickness(0, 1, 0, 1) };
            AutomationProperties.SetName(row, label);
            row.Click += (_, _) => SelectBaseStudioRoute(route());
            card.Children.Add(row);
        }
        auroraWorkspace.Children.Add(Glass(card, new Thickness(0, 0, 0, 12)));

        auroraInput = new TextBox { MaxLength = 120, BorderThickness = new Thickness(0), Background = Brushes.Transparent, FontSize = 14.5, VerticalContentAlignment = VerticalAlignment.Center, MinHeight = 38 };
        auroraInput.SetResourceReference(ForegroundProperty, "Ink");
        auroraInput.SetResourceReference(TextBoxBase.CaretBrushProperty, "Ink");
        AutomationProperties.SetName(auroraInput, "Команда для Studio");
        auroraInput.KeyDown += (_, e) => { if (e.Key == Key.Enter) { AskAurora(); e.Handled = true; } };
        var hint = Say("Напиши команду, например «обои»", 14.5, false, "HomeBannerInk");
        hint.IsHitTestVisible = false; hint.VerticalAlignment = VerticalAlignment.Center; hint.Margin = new Thickness(4, 0, 0, 0);
        auroraInput.TextChanged += (_, _) => hint.Visibility = auroraInput.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var send = new Button { Style = (Style)FindResource("HomeRound"), Width = 40, Height = 40, Content = Glyph("M5,12 H19 M13,6 L19,12 L13,18", 17, "Ink") };
        send.SetResourceReference(BackgroundProperty, "SceneAction");
        AutomationProperties.SetName(send, "Выполнить команду");
        send.Click += (_, _) => AskAurora();
        var field = new Grid(); field.Children.Add(hint); field.Children.Add(auroraInput);
        var bar = new DockPanel();
        DockPanel.SetDock(send, Dock.Right);
        bar.Children.Add(send); bar.Children.Add(field);
        var holder = Glass(bar, new Thickness(0, 0, 0, 14), "HomeTilePaint"); holder.Padding = new Thickness(16, 7, 8, 7);
        auroraWorkspace.Children.Add(holder);
        ReferenceHub.Children.Insert(1, auroraWorkspace);
    }

    private void AddAuroraLine(string text, bool mine)
    {
        if (auroraTalk is null) return;
        while (auroraTalk.Children.Count >= 6) auroraTalk.Children.RemoveAt(1);
        var bubble = new Border
        {
            CornerRadius = mine ? new CornerRadius(14, 14, 4, 14) : new CornerRadius(14, 14, 14, 4), Padding = new Thickness(15, 9, 15, 9), Margin = new Thickness(0, 0, 0, 10),
            HorizontalAlignment = mine ? HorizontalAlignment.Right : HorizontalAlignment.Left, MaxWidth = 430, Child = Say(text, 14.5, !mine, "Ink", true)
        };
        bubble.SetResourceReference(Border.BackgroundProperty, mine ? "Elevated" : "ShellNavSelected");
        auroraTalk.Children.Add(bubble);
    }

    private bool AnswersCommand(StudioCommand command, string query)
    {
        string[] keys = (command.Label + " " + TranslateStudio(command.Label) + " " + command.Keywords).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (string word in query.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (word.Length < 3) continue;
            foreach (string key in keys)
            {
                // A short stem covers Russian endings: «виджеты», «виджет», «виджетов».
                string stem = key.Length > 4 ? key[..^1] : key;
                if (key.StartsWith(word, StringComparison.CurrentCultureIgnoreCase) || stem.Length > 2 && word.StartsWith(stem, StringComparison.CurrentCultureIgnoreCase)) return true;
            }
        }
        return false;
    }

    // Local command lookup only. Nothing is sent, and a saved recipe still needs its own review.
    private void AskAurora()
    {
        if (auroraInput is null) return;
        string query = auroraInput.Text.Trim();
        if (query.Length < 2) return;
        auroraInput.Text = "";
        AddAuroraLine(query, true);
        if (workflowBook?.Match(query) is not null)
        {
            AddAuroraLine(TranslateStudio("Это сохранённый сценарий. Открой «Команды», чтобы проверить шаги перед запуском."), false);
            return;
        }
        var command = studioCommands.FirstOrDefault(c => c.Route.IsEnabled && AnswersCommand(c, query));
        if (command is null)
        {
            AddAuroraLine(TranslateStudio("Такой команды в Studio нет. Свободный диалог идёт через Aurora Desktop, ниже на этой странице."), false);
            return;
        }
        AddAuroraLine(TranslateStudio("Открываю") + ": " + TranslateStudio(command.Label), false);
        SelectBaseStudioRoute(command.Route);
    }

    // ---- Widgets

    private void BuildWidgetPills()
    {
        widgetPills = new WrapPanel { Margin = new Thickness(0, 0, 0, 14) };
        foreach (ComboBoxItem item in WidgetCatalogFilter.Items)
        {
            var pill = new Button { Content = item.Content, Tag = item, Style = (Style)FindResource("StudioTab"), Margin = new Thickness(0, 0, 8, 0) };
            pill.Click += (_, _) => { WidgetCatalogFilter.SelectedItem = item; MarkWidgetPills(); };
            widgetPills.Children.Add(pill);
        }
        WidgetCatalogPage.Children.Insert(0, widgetPills);
        WidgetCatalogFilter.Visibility = Visibility.Collapsed;
        MarkWidgetPills();
    }

    private void MarkWidgetPills()
    {
        if (widgetPills is null) return;
        foreach (Button pill in widgetPills.Children)
        {
            bool on = ReferenceEquals(pill.Tag, WidgetCatalogFilter.SelectedItem);
            StudioNavSelection.SetIsCurrent(pill, on);
            pill.SetResourceReference(BorderBrushProperty, on ? "Accent" : "Ground");
        }
    }

    // Faces close to the desktop card itself. Values come from the same draft readings; private kinds stay redacted.
    private FrameworkElement ReferenceWidgetFace(string kind, string sample)
    {
        var culture = CultureInfo.GetCultureInfo(studioOptions.English ? "en-US" : "ru-RU");
        var now = DateTime.Now;
        StackPanel Stack(params UIElement[] parts) { var s = new StackPanel { VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false }; foreach (var part in parts) s.Children.Add(part); return s; }
        switch (kind)
        {
            case "clock": return Stack(Say(now.ToString("HH:mm", culture), 40), Say(now.ToString("ddd, d MMM", culture), 14, false, "HomeBannerInk"));
            case "calendar": return Stack(Say(now.Day.ToString(culture), 40, true, "HomeGlyphInk"), Say(now.ToString("MMMM, dddd", culture), 13, false, "HomeBannerInk"));
            case "month":
            {
                var days = new UniformGrid { Columns = 7, IsHitTestVisible = false };
                var first = new DateTime(now.Year, now.Month, 1);
                int offset = ((int)first.DayOfWeek + 6) % 7;
                for (int i = 0; i < offset; i++) days.Children.Add(new Border());
                for (int day = 1; day <= DateTime.DaysInMonth(now.Year, now.Month); day++)
                {
                    var number = Say(day.ToString(culture), 10, day == now.Day); number.HorizontalAlignment = HorizontalAlignment.Center; number.VerticalAlignment = VerticalAlignment.Center;
                    var cell = new Border { CornerRadius = new CornerRadius(6), Child = number };
                    if (day == now.Day) cell.SetResourceReference(Border.BackgroundProperty, "SceneAction");
                    days.Children.Add(cell);
                }
                return days;
            }
            case "cpu" or "gpu" or "ram" or "vram" or "disk":
            {
                double? part = ReadPercent(sample);
                var ring = new StudioArcGauge { Width = 92, Height = 92, Thickness = 6, Reading = part ?? double.NaN };
                ring.SetResourceReference(StudioArcGauge.TrackProperty, "HomeGaugeTrack"); ring.SetResourceReference(StudioArcGauge.FillProperty, "HomeGaugeFill");
                var text = Say(part is double v ? $"{v:F0}%" : "—", 18, true); text.HorizontalAlignment = HorizontalAlignment.Center;
                var name = Say(kind.ToUpperInvariant(), 10.5, false, "HomeBannerInk"); name.HorizontalAlignment = HorizontalAlignment.Center;
                var face = new Grid { IsHitTestVisible = false }; face.Children.Add(ring); face.Children.Add(Stack(text, name));
                return face;
            }
            case "photo":
            {
                var picture = new Border { CornerRadius = new CornerRadius(9), IsHitTestVisible = false, Margin = new Thickness(-6) };
                picture.SetResourceReference(Border.BackgroundProperty, "ProfileSample");
                return picture;
            }
            case "note" or "tasks":
            {
                var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
                foreach (double width in new[] { 120d, 92, 108 })
                {
                    var bar = new Border { Height = 7, Width = width, CornerRadius = new CornerRadius(4), Opacity = .55, VerticalAlignment = VerticalAlignment.Center };
                    bar.SetResourceReference(Border.BackgroundProperty, "HomeGlyphInk");
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 5, 0, 5) };
                    if (kind == "tasks") { var mark = Glyph(CheckGlyph, 12, "Positive"); mark.Margin = new Thickness(0, 0, 10, 0); row.Children.Add(mark); }
                    row.Children.Add(bar); lines.Children.Add(row);
                }
                lines.Children.Add(Say(sample, 11, false, "HomeBannerInk"));
                return lines;
            }
            default: return Stack(Say(sample, 22, true));
        }
    }
}
