using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private sealed record StudioOptions(bool Compact = false, int Motion = 2,
        bool Oled = false, bool English = false, bool SkipIntro = false,
        string? GameExecutable = null, bool GameAuto = false, string Scene = "aurora", bool PinDefaultAccent = false,
        bool GlassCards = false, int WorkspaceRadius = 12);
    private sealed record StudioCommand(string Label, string Keywords, RadioButton Route);
    private sealed record TranslationEntry(string Original, string Translated);
    private sealed class StudioTranslations
    {
        public readonly Dictionary<string, TranslationEntry> Entries = new();
    }

    private StudioOptions studioOptions = new();
    private bool lastStudioOptionsWriteSucceeded;
    private StudioCommand[] studioCommands = [];
    private readonly ConditionalWeakTable<DependencyObject, StudioTranslations> studioTranslationStates = new();
    private static readonly Lazy<Dictionary<string, string>> EnglishStudio = new(ReadEnglishStudio);
    public static readonly DependencyProperty StudioIconsOnlyProperty =
        DependencyProperty.Register(nameof(StudioIconsOnly), typeof(bool), typeof(MainWindow), new PropertyMetadata(false));
    public bool StudioIconsOnly => (bool)GetValue(StudioIconsOnlyProperty);

    private static StudioOptions ReadStudioOptions(string directory, bool protectedMode)
    {
        if (protectedMode) return new();
        try
        {
            string path = Path.Combine(directory, "studio-ui.json");
            var file = new FileInfo(path);
            if (!file.Exists || file.Length is < 2 or > 4096 || (file.Attributes & FileAttributes.ReparsePoint) != 0)
                return new();
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(stream.Length is <2 or >4096)return new();
            byte[] data=new byte[(int)stream.Length];stream.ReadExactly(data);
            if(stream.ReadByte()!=-1)return new();
            // The new optional fields cannot invalidate otherwise readable
            // older options. Preserve every other property and its order/type;
            // replace only a malformed exact new property with its default.
            using var json=JsonDocument.Parse(data);
            if(json.RootElement.ValueKind!=JsonValueKind.Object)return new();
            static bool BadNewOption(JsonProperty p)=>p.NameEquals("GlassCards")
                ?p.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
                :p.NameEquals("WorkspaceRadius")&&(p.Value.ValueKind!=JsonValueKind.Number||
                    !p.Value.TryGetInt32(out int radius)||radius is <4 or >20);
            if(json.RootElement.EnumerateObject().Any(BadNewOption))
            {
                using var buffer=new MemoryStream();
                using(var writer=new Utf8JsonWriter(buffer))
                {
                    writer.WriteStartObject();
                    foreach(var property in json.RootElement.EnumerateObject())
                    {
                        if(!BadNewOption(property))property.WriteTo(writer);
                        else if(property.NameEquals("GlassCards"))writer.WriteBoolean(property.Name,false);
                        else writer.WriteNumber(property.Name,12);
                    }
                    writer.WriteEndObject();
                }
                data=buffer.ToArray();
            }
            var value=JsonSerializer.Deserialize<StudioOptions>(data);
            return value?.Motion is >=0 and <=3?value:new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { return new(); }
    }

    private void UpdateStudioOptions(StudioOptions value)
    {
        if (safeMode || readOnly) return;
        CancelWorkflowForManualChange();
        StopSmartModes("Автоматическое оформление остановлено ручным изменением.");
        if (value == studioOptions) return;
        InvalidateAuroraProposal();
        studioOptions = value;
        lastStudioOptionsWriteSucceeded=false;
        string folder = store.DirectoryPath;
        string pending = Path.Combine(folder, $".studio-{Guid.NewGuid():N}.tmp");
        try
        {
            Directory.CreateDirectory(folder);
            using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, value);
                stream.Flush(flushToDisk: true);
            }
            File.Move(pending, Path.Combine(folder, "studio-ui.json"), overwrite: true);
            lastStudioOptionsWriteSucceeded=true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowNotice(TranslateStudio("Не удалось сохранить настройки. Изменения действуют до закрытия приложения."));
        }
        finally
        {
            try { File.Delete(pending); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        SyncStudioOptions();
    }

    private void InitializeStudioUi()
    {
        studioCommands = [
            new("Главная", "обзор home dashboard main monitor screen экран монитор рабочий стол", HomeNav),
            new("Оформление", "look appearance theme color тема цвет акцент OLED", LooksNav),
            new("Обои", "wallpaper gallery png gif mp4 картинка видео фон", WallpaperNav),
            new("Виджеты", "widgets timer note clock часы заметка таймер", WidgetsNav),
            new("Эффекты", "effects aurora snow rain дождь снег анимация звук", EffectsNav),
            new("Профили", "profile modes work night профиль", ModesNav),
            new("Игровой режим", "gaming boost game performance игры игровой режим производительность", GamingNav),
            new("Подсветка", "RGB lighting палитра", RgbNav),
            new("Мастерская", "workshop catalog каталог", WorkshopNav),
            new("Инструменты", "tools утилиты timer notes таймер заметки", ToolsNav),
            new("Панель запуска", "dock launcher программа", CustomizerNav),
            new("Очистка", "system care cleanup cache storage disk очистка кэш хранилище место диск", SystemCareNav),
            new("Настройки", "settings language motion язык движение", SettingsNav),
            new("Система", "мониторинг диагностика diagnostics cpu ram память ресурсы", DiagnosticsNav)
        ];
        SyncStudioOptions();
        PreviewKeyDown += StudioWindowKey;
        AttachStudioPointerMotion();
    }

    private void SyncStudioOptions()
    {
        bool wasSyncing = syncing;
        syncing = true;
        try
        {
            SetValue(StudioIconsOnlyProperty, studioOptions.Compact);
            StudioWordmark.Visibility = StudioIconsOnly ? Visibility.Collapsed : Visibility.Visible;
            StudioVersionStatus.Visibility = StudioIconsOnly ? Visibility.Collapsed : Visibility.Visible;
            StudioNavCompact.Content = StudioIconsOnly ? "›" : "‹";
            AutomationProperties.SetName(StudioNavCompact, TranslateStudio(StudioIconsOnly ? "Развернуть навигацию" : "Свернуть навигацию"));
            StudioMotionPreset.SelectedIndex = studioOptions.Motion;
            StudioLanguage.SelectedIndex = studioOptions.English ? 1 : 0;
            StudioIntroCheck.IsChecked = !studioOptions.SkipIntro;
            StudioMotionPreset.IsEnabled = StudioLanguage.IsEnabled = StudioIntroCheck.IsEnabled =
                StudioNavCompact.IsEnabled = !safeMode && !readOnly;
        }
        finally { syncing = wasSyncing; }
        if (ready)
        {
            ResizeLayout();
            ApplyStudioLanguage();
        }
    }

    private void ToggleStudioNavigation(object sender, RoutedEventArgs e) =>
        UpdateStudioOptions(studioOptions with { Compact = !studioOptions.Compact });

    private void ChangeStudioMotionPreset(object sender, SelectionChangedEventArgs e)
    {
        if (!ready || syncing || StudioMotionPreset.SelectedIndex < 0) return;
        UpdateStudioOptions(studioOptions with { Motion = StudioMotionPreset.SelectedIndex });
        StopStudioMotion();
    }

    private void ChangeStudioLanguage(object sender, SelectionChangedEventArgs e)
    {
        if (!ready || syncing || StudioLanguage.SelectedIndex < 0) return;
        UpdateStudioOptions(studioOptions with { English = StudioLanguage.SelectedIndex == 1 });
        if (smartInitialized) RefreshSmartRuleList(SmartModeList.SelectedIndex);
        if (workflowReady) RefreshWorkflowDraft(WorkflowDraftSteps.SelectedIndex);
        SyncControls();
        RefreshMonitors();
        RefreshStudioFacts();
        FindStudioCommands(StudioSearchBox, null!);
    }

    private void ChangeStudioIntro(object sender, RoutedEventArgs e)
    {
        if (ready && !syncing) UpdateStudioOptions(studioOptions with { SkipIntro = StudioIntroCheck.IsChecked != true });
    }

    private void EnableStudioOled(object sender, RoutedEventArgs e)
    {
        if (!ready || syncing || safeMode || readOnly) return;
        UpdateStudioOptions(studioOptions with { Oled = true });
        Change(prefs with { Theme = "Dark" });
        ApplyTheme();
        PlayStudioThemeChange();
    }

    private void ApplyStudioAccent(object sender, RoutedEventArgs e)
    {
        if(!ready||safeMode||readOnly)return;
        string entered = StudioAccentInput.Text.Trim().ToUpperInvariant();
        var next = prefs with { Accent = entered };
        if (!Preferences.IsValid(next))
        {
            StudioAccentStatus.Text = TranslateStudio("Введи цвет в формате #RRGGBB.");
            return;
        }
        SelectCustomStudioAccent(entered);
        StudioAccentStatus.Text = TranslateStudio("Акцент обновлён.");
    }

    private void ArrangeStudioBento()
    {
        bool sideBySide = StudioClientWidth >= 940 || (StudioIconsOnly && StudioClientWidth >= 800);
        StudioBentoAsideColumn.Width = sideBySide ? new GridLength(2, GridUnitType.Star) : new GridLength(0);
        Grid.SetRow(StudioBentoAside, sideBySide ? 0 : 1);
        Grid.SetColumn(StudioBentoAside, sideBySide ? 1 : 0);
        StudioBentoAside.Margin = sideBySide ? new Thickness(13, 0, 0, 0) : new Thickness(0, 12, 0, 0);
    }

    private void RefreshStudioFacts()
    {
        if (StudioWidgetSummary is null || StudioResourceSummary is null || !ready) return;
        StudioWidgetSummary.Text = studioOptions.English ?
            $"Widgets on the board: {board.Tiles.Count()}." : $"Виджетов на доске: {board.Tiles.Count()}.";
        RenderedThemeLabel.Text = StudioThemeLabel();
        RefreshBoardDiagram();
        RefreshWorkspaceSnapshot();
        using var current = Process.GetCurrentProcess();
        double memory = current.WorkingSet64 / (1024d * 1024d);
        StudioResourceSummary.Text = studioOptions.English ?
            $"Working set: {memory:0.0} MiB at last refresh." : $"Рабочий набор при открытии: {memory:0.0} МиБ.";
    }

    private void ChangeStudioDisplayZoom(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (StudioDisplayPreview is null) return;
        // A taller viewport, not a crop or a change to the Windows display mode.
        StudioDisplayPreview.Height = 140 + (Math.Clamp(e.NewValue, 100, 150) - 100) * 1.65;
    }

    private void OpenStudioWidgets(object sender, RoutedEventArgs e) => WidgetsNav.IsChecked = true;
    private void SelectBaseStudioRoute(RadioButton nav)
    {
        if(nav==ToolsNav && nav.IsChecked==true && toolRoute is 59 or 61){SelectToolRoute(53);return;}
        if(nav.IsChecked==true && ((nav==SettingsNav && (hubRoute!=0||referenceMenusOpen||islandReferenceOpen||settingsCategory!=0))||(nav==ModesNav && (automationRoute!=0||profileReferenceRoute is >=44 and <=46))))
            Navigate(nav,new RoutedEventArgs());
        else nav.IsChecked=true;
    }
    private void OpenStudioModes(object sender, RoutedEventArgs e) => SelectBaseStudioRoute(ModesNav);
    private void OpenStudioDiagnostics(object sender, RoutedEventArgs e) => DiagnosticsNav.IsChecked = true;

    private void OpenAuroraSettings(object sender, RoutedEventArgs e)
    {
        LeaveSettingsCategory();SettingsNav.IsChecked = true;
        LeaveIslandReference();LeaveReferenceMenus();if(hubRoute!=0)LeaveReferenceHub();
        auroraHistoryIndex = shellCursor;
        FocusAuroraSettings();
    }

    private void OpenModuleShortcut(object sender,RoutedEventArgs e)
    {
        LeaveSettingsCategory();LeaveIslandReference();LeaveReferenceMenus();if(hubRoute!=0)LeaveReferenceHub();
        if(sender==AuroraLink||sender==DeviceLink){SettingsNav.IsChecked=true;SetHubRoute(sender==AuroraLink?33:38);}
        else if(sender==WorkflowLink){ModesNav.IsChecked=true;SetAutomationRoute(47);}
        else if(sender==IslandLink){SelectBaseStudioRoute(SettingsNav);OpenIslandReference();}
        // These entries are visible themselves; their host route must not unfold the remaining sections.
        if(moreOpenedByRoute)ShowMoreNavigation(false);
    }

    private void OpenIslandPreview(object sender,RoutedEventArgs e)
    {
        HomeNav.IsChecked=true;PageScroll.ScrollToTop();
    }

    private void FocusAuroraSettings()
    {
        // Navigate to the availability notice only. Never expand, start a session, or submit a draft.
        Dispatcher.BeginInvoke(() =>
        {
            if (!SettingsPage.IsVisible || WindowState == WindowState.Minimized) return;
            PageScroll.UpdateLayout();
            AuroraSettingsHeading.Focus();
            PageScroll.UpdateLayout();
            var top = AuroraSettingsHeading.TranslatePoint(new Point(), PageScroll).Y;
            // Keep the entire Settings title when the collapsed card already fits.
            double fromStart = PageScroll.VerticalOffset + top;
            PageScroll.ScrollToVerticalOffset(fromStart + 130 <= PageScroll.ViewportHeight
                ? 0 : Math.Max(0, fromStart - 32));
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void StudioWindowKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.K && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            OpenStudioSearch(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && ActivityPanel.IsVisible && !StudioSearchPanel.IsVisible)
        { ActivityPanel.Visibility = Visibility.Collapsed; ActivityButton.Focus(); e.Handled = true; }
        else if (e.Key == Key.Escape && StudioSearchPanel.IsVisible)
        {
            CloseStudioSearch();
            e.Handled = true;
        }
    }

    private UIElement? searchReturnFocus;
    private void OpenStudioSearch(object sender, RoutedEventArgs e)
    {
        if (!StudioSearchPanel.IsVisible)
            searchReturnFocus = Keyboard.FocusedElement as UIElement;
        ActivityPanel.Visibility=Visibility.Collapsed;
        StudioSearchPanel.Visibility = Visibility.Visible;
        FindStudioCommands(StudioSearchBox, null!);
        StudioSearchBox.Focus();
        StudioSearchBox.SelectAll();
    }

    private void CloseStudioSearch()
    {
        StudioSearchPanel.Visibility = Visibility.Collapsed;
        var target = searchReturnFocus;
        searchReturnFocus = null;
        if (target is not { IsVisible: true, IsEnabled: true } || !target.Focus()) StudioSearchButton.Focus();
    }

    private void FindStudioCommands(object sender, TextChangedEventArgs e)
    {
        if (!ready || !StudioSearchPanel.IsVisible) return;
        string query = StudioSearchBox.Text.Trim();
        StudioCommands.ItemsSource = studioCommands.Where(command =>
            query.Length == 0 || (command.Label + " " + TranslateStudio(command.Label) + " " + command.Keywords)
                .Contains(query, StringComparison.OrdinalIgnoreCase))
            .Select(command => command with { Label = TranslateStudio(command.Label) }).ToArray();
        StudioCommands.SelectedIndex = StudioCommands.Items.Count == 0 ? -1 : 0;
        if (StudioCommands.SelectedItem is { } first) StudioCommands.ScrollIntoView(first);
        StudioCommandHint.Visibility = StudioCommands.Items.Count == 0 || StudioClientHeight >= 410
            ? Visibility.Visible : Visibility.Collapsed;
        StudioCommandHint.Text = TranslateStudio(StudioCommands.Items.Count == 0 ? "Команды не найдены." :
            "Стрелки для выбора, Enter для открытия, Esc для закрытия.");
    }

    private void StudioSearchKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { RunStudioCommand(); e.Handled = true; }
        else if (e.Key is Key.Down or Key.Up && ReferenceEquals(sender, StudioSearchBox) && StudioCommands.Items.Count > 0)
        {
            StudioCommands.SelectedIndex = e.Key == Key.Up ? StudioCommands.Items.Count - 1 : 0;
            StudioCommands.ScrollIntoView(StudioCommands.SelectedItem);
            StudioCommands.UpdateLayout();
            StudioCommands.Focus();
            if (StudioCommands.ItemContainerGenerator.ContainerFromIndex(Math.Max(0, StudioCommands.SelectedIndex)) is ListBoxItem item)
                item.Focus();
            e.Handled = true;
        }
    }

    private void RunStudioCommandOnClick(object sender, MouseButtonEventArgs e) => RunStudioCommand();

    private void RunStudioCommand()
    {
        if (StudioCommands.SelectedItem is not StudioCommand command || !command.Route.IsEnabled) return;
        CloseStudioSearch();
        SelectBaseStudioRoute(command.Route);
        command.Route.BringIntoView();
        command.Route.Focus();
    }

    private string TranslateStudio(string text) => studioOptions.English && EnglishStudio.Value.TryGetValue(text, out string? english)
        ? english : text;

    private static Dictionary<string, string> ReadEnglishStudio()
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Настройки"] = "Settings",
            ["Язык, плавность интерфейса и запуск приложения."] = "Language, interface motion and startup.",
            ["Движение и язык"] = "Motion and language",
            ["Анимации не блокируют управление. Системные ограничения имеют приоритет."] = "Motion never blocks controls. System accessibility settings take priority.",
            ["Свернуть"] = "Collapse", ["Поиск · Ctrl+K"] = "Search · Ctrl+K", ["СИСТЕМА"] = "SYSTEM",
            ["СТУДИЯ"] = "STUDIO", ["ИНСТРУМЕНТЫ"] = "TOOLS", ["ТВОЯ СТУДИЯ"] = "YOUR STUDIO", ["ПРЕДРЕЛИЗ"] = "PREVIEW",
            ["Твой стиль на экране"] = "Make it your desktop", ["Мои экраны"] = "My displays",
            ["Твоя персонализация Windows в одном месте."] = "All your Windows personalization in one place.",
            ["Обои, виджеты и эффекты. Всё можно сначала увидеть в предпросмотре."] = "Wallpapers, widgets and effects. Preview everything before applying.",
            ["Открыть эффекты"] = "Open effects", ["В рабочем пространстве"] = "In your workspace",
            ["Ресурсы NEXORA"] = "NEXORA resources", ["Экран"] = "Display", [" • основной"] = " • primary",
            ["Введи цвет в формате #RRGGBB."] = "Enter a color as #RRGGBB.", ["Акцент обновлён."] = "Accent updated.",
            ["Стрелки для выбора, Enter для открытия, Esc для закрытия."] = "Arrows to select, Enter to open, Esc to close.",
            ["Команды не найдены."] = "No matching commands.", ["Текущий акцент: "] = "Current accent: ",
            ["Короткое появление логотипа при запуске"] = "Brief logo reveal on startup"
        };
        const string logicalName="Nexora.App.LiquidAurora.en.tsv";
        var assembly=typeof(MainWindow).Assembly;
        Stream? resource=assembly.GetManifestResourceStream(logicalName);
        if(resource is null)
        {
            // SDK classifies .en.tsv as culture-specific. Its compatible, existing output
            // is en/Nexora.resources.dll, not a manifest in Nexora.dll. No path supplied by a user.
            try { resource=assembly.GetSatelliteAssembly(System.Globalization.CultureInfo.GetCultureInfo("en")).GetManifestResourceStream(logicalName); }
            catch(Exception ex) when(ex is FileNotFoundException or FileLoadException or BadImageFormatException)
            { return result; } // retain the built-in strings if this optional language pack is absent
        }
        if(resource is null) return result;
        using var reader = new StreamReader(resource, Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#') continue;
            int tab = line.IndexOf('\t');
            if (tab > 0 && tab < line.Length - 1) result.TryAdd(line[..tab], line[(tab + 1)..]);
        }
        return result;
    }

    private void ApplyStudioLanguage()
    {
        if (StudioRoot is null) return;
        if (!studioOptions.English && !EnglishStudio.IsValueCreated) return;
        var seen = new HashSet<DependencyObject>();
        void Visit(DependencyObject target)
        {
            if (!seen.Add(target) || target is ChecklistTaskLabel || ReferenceEquals(target,DesktopNotePreview) ||
                ReferenceEquals(target,AuroraWorkflowMatched) || ReferenceEquals(target,WorkflowPreviewText)) return; // Private/local recipe data is never localized or cached.
            if (target is TextBlock text) Convert("text", text.Text, v => text.SetCurrentValue(TextBlock.TextProperty, v));
            if (target is ContentControl { Content: string label } content)
                Convert("content", label, v => content.SetCurrentValue(ContentControl.ContentProperty, v));
            if (target is FrameworkElement element)
            {
                if (element.ToolTip is string tip && !System.Windows.Data.BindingOperations.IsDataBound(element, ToolTipProperty))
                    Convert("tip", tip, v => element.SetCurrentValue(ToolTipProperty, v));
                var accessible = AutomationProperties.GetName(element);
                if (!string.IsNullOrEmpty(accessible) &&
                    !System.Windows.Data.BindingOperations.IsDataBound(element, AutomationProperties.NameProperty))
                    Convert("automation", accessible, v => element.SetCurrentValue(AutomationProperties.NameProperty, v));
            }
            // The revealed rows carry owner names, not translatable static
            // copy. Translate the control's accessible label but never visit
            // or cache its private row data.
            if (ReferenceEquals(target,AutomationLocalNameRows)) return;
            foreach (var child in LogicalTreeHelper.GetChildren(target).OfType<DependencyObject>()) Visit(child);

            void Convert(string slot, string current, Action<string> write)
            {
                if (string.IsNullOrEmpty(current)) return;
                var state = studioTranslationStates.GetValue(target, static _ => new StudioTranslations()).Entries;
                string original = state.TryGetValue(slot, out var previous) && current == previous.Translated ? previous.Original : current;
                string translated = TranslateStudio(original);
                if (translated != current) write(translated);
                if (translated != original) state[slot] = new(original, translated);
                else state.Remove(slot);
            }
        }
        Visit(StudioRoot);
        if(checklistRevealed) RenderChecklist();
    }
}
