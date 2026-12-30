using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Nexora.App;

// Two optional live sources of the home page. Both start only after the owner's own click:
// the Windows media session (local) and Open-Meteo weather for a chosen city (network).
public partial class MainWindow
{
    private sealed record HomeSourceOptions(bool Media = false, string? City = null, double Latitude = 0, double Longitude = 0);
    private sealed record HomeCity(string Name, string Region, double Latitude, double Longitude);

    private HomeSourceOptions homeSources = new();
    private WindowsMediaReader? homeMedia;
    private WindowsMediaSnapshot? homeTrack;
    private PlaybackPeakSampler? homePeaks;
    private DispatcherTimer? homeWave;
    private DateTime homeWeatherRead = DateTime.MinValue;
    private int homeWeatherEpoch;
    private bool homeWeatherBusy;
    private static readonly Lazy<HttpClient> WeatherHttp = new(() => new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 128 * 1024 });

    private string HomeSourcesPath => Path.Combine(store.DirectoryPath, "home-sources.json");
    private bool HomeSourcesActive => ready && !safeMode && !gaming && !desktopSessionLocked && OverviewPage.IsVisible && WindowState != WindowState.Minimized;

    private void InitializeHomeSources()
    {
        homeSources = safeMode ? new() : ReadHomeSources();
        homeWave = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(100) };
        homeWave.Tick += (_, _) => HomeWave.Push(homePeaks?.Peak ?? 0);
        OverviewPage.IsVisibleChanged += (_, _) => SyncHomeSources();
        StateChanged += (_, _) => SyncHomeSources();
        Closed += (_, _) => StopHomeSources();
    }

    private HomeSourceOptions ReadHomeSources()
    {
        try
        {
            var file = new FileInfo(HomeSourcesPath);
            if (!file.Exists || file.Length is < 2 or > 2048 || (file.Attributes & FileAttributes.ReparsePoint) != 0) return new();
            var value = JsonSerializer.Deserialize<HomeSourceOptions>(File.ReadAllText(file.FullName));
            if (value is null) return new();
            bool city = value.City is { Length: > 0 and <= 80 } && value.Latitude is >= -90 and <= 90 && value.Longitude is >= -180 and <= 180;
            return city ? value : new HomeSourceOptions(value.Media);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    private void SaveHomeSources(HomeSourceOptions value)
    {
        homeSources = value;
        if (safeMode || readOnly) return;
        string pending = HomeSourcesPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(store.DirectoryPath);
            File.WriteAllText(pending, JsonSerializer.Serialize(value));
            File.Move(pending, HomeSourcesPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { ShowNotice(TranslateStudio("Не удалось сохранить настройки. Изменения действуют до закрытия приложения.")); }
        finally
        {
            try { File.Delete(pending); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private void SyncHomeSources()
    {
        if (HomeSourcesActive && homeSources.Media)
            homeMedia ??= new WindowsMediaReader(value => Dispatcher.BeginInvoke(() => { if (homeMedia is not null) { homeTrack = value; ShowHomeTrack(); } }));
        else StopHomeMedia();
        ShowHomeTrack();
        ShowHomeWeatherSetup();
        if (HomeSourcesActive) _ = RefreshHomeWeather();
    }

    private void StopHomeMedia()
    {
        homeMedia?.Dispose();
        homeMedia = null;
        homeTrack = null;
        StopHomeWave();
    }

    private void StopHomeWave()
    {
        homeWave?.Stop();
        homePeaks?.Cancel();
        homePeaks = null;
        HomeWave.Clear();
    }

    private void StopHomeSources()
    {
        ++homeWeatherEpoch;
        StopHomeMedia();
    }

    // ---- music

    private void ConnectHomeMedia(object sender, RoutedEventArgs e)
    {
        SaveHomeSources(homeSources with { Media = !homeSources.Media });
        SyncHomeSources();
    }

    private void ControlHomeMedia(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string id })
            homeMedia?.Send(id switch { "next" => WindowsMediaReader.Command.Next, "previous" => WindowsMediaReader.Command.Previous, _ => WindowsMediaReader.Command.Toggle });
    }

    private void ShowHomeTrack()
    {
        bool on = homeSources.Media, live = on && homeTrack is { Present: true };
        HomeMediaConnect.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        HomeMediaButtons.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
        HomeWave.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
        HomeTrackTitle.Text = live ? (homeTrack!.Title.Length > 0 ? homeTrack.Title : TranslateStudio("Без названия"))
            : TranslateStudio(on ? "Ничего не играет" : "Музыка не подключена");
        HomeTrackArtist.Text = live ? homeTrack!.Artist : TranslateStudio(on ? "Включи трек в любом плеере Windows" : "Показывать текущий трек Windows");
        HomeTrackState.Text = TranslateStudio(live && !homeTrack!.Playing ? "На паузе" : "Сейчас играет");
        bool playing = live && homeTrack!.Playing;
        HomePlayGlyph.Data = Geometry.Parse(playing ? "M7,5 H10 V19 H7 Z M14,5 H17 V19 H14 Z" : "M8,5 L19,12 L8,19 Z");
        string action = TranslateStudio(playing ? "Пауза" : "Воспроизвести");
        AutomationProperties.SetName(HomePlayButton, action);
        HomePlayButton.ToolTip = action;
        ImageSource? cover = live ? DecodeCover(homeTrack!.Cover) : null;
        HomeCover.Background = cover is null ? null : new ImageBrush(cover) { Stretch = Stretch.UniformToFill };
        HomeCoverGlyph.Visibility = cover is null ? Visibility.Visible : Visibility.Collapsed;
        if (playing && HomeSourcesActive)
        {
            homePeaks ??= new PlaybackPeakSampler();
            if (homeWave is { IsEnabled: false }) { homeWave.Interval = TimeSpan.FromMilliseconds(StudioMotionAvailable ? 100 : 500); homeWave.Start(); }
        }
        else StopHomeWave();
    }

    private static BitmapImage? DecodeCover(byte[]? data)
    {
        if (data is null) return null;
        try
        {
            using var memory = new MemoryStream(data, writable: false);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 260;
            image.StreamSource = memory;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or IOException or ArgumentException or OverflowException) { return null; }
    }

    // ---- weather

    private void ShowHomeWeatherSetup()
    {
        bool chosen = homeSources.City is not null;
        HomeWeatherChoose.Visibility = chosen ? Visibility.Collapsed : Visibility.Visible;
        HomeWeatherChange.Visibility = chosen ? Visibility.Visible : Visibility.Collapsed;
        HomeWeatherCity.Text = chosen ? homeSources.City! : TranslateStudio("Погода");
        if (!chosen)
        {
            HomeWeatherValue.Visibility = Visibility.Collapsed;
            HomeWeatherDetail.Visibility = Visibility.Collapsed;
            DrawWeather(3, true);
        }
    }

    private void OpenWeatherPicker(object sender, RoutedEventArgs e)
    {
        if (safeMode) return;
        WeatherRemove.Visibility = homeSources.City is null ? Visibility.Collapsed : Visibility.Visible;
        WeatherResults.ItemsSource = null;
        WeatherPickerStatus.Text = "";
        WeatherPicker.IsOpen = true;
        WeatherQuery.Focus();
        WeatherQuery.SelectAll();
    }

    private void WeatherQueryKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { WeatherPicker.IsOpen = false; e.Handled = true; }
        else if (e.Key == Key.Enter) { FindWeatherCity(sender, e); e.Handled = true; }
    }

    private async void FindWeatherCity(object sender, RoutedEventArgs e)
    {
        string query = WeatherQuery.Text.Trim();
        if (query.Length < 2 || homeWeatherBusy) return;
        homeWeatherBusy = true;
        WeatherPickerStatus.Text = TranslateStudio("Ищу город…");
        try
        {
            var cities = await SearchCities(query, studioOptions.English ? "en" : "ru");
            WeatherResults.ItemsSource = cities;
            WeatherPickerStatus.Text = cities.Length == 0 ? TranslateStudio("Город не найден") : "";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        { WeatherPickerStatus.Text = TranslateStudio("Сервис погоды не ответил"); }
        finally { homeWeatherBusy = false; }
    }

    private static async Task<HomeCity[]> SearchCities(string query, string language)
    {
        string url = "https://geocoding-api.open-meteo.com/v1/search?count=5&format=json&language=" + language + "&name=" + Uri.EscapeDataString(query.Length > 60 ? query[..60] : query);
        using var json = JsonDocument.Parse(await WeatherHttp.Value.GetStringAsync(url));
        if (!json.RootElement.TryGetProperty("results", out var rows)) return [];
        static string Field(JsonElement row, string name) => row.TryGetProperty(name, out var value) ? value.GetString() ?? "" : "";
        return rows.EnumerateArray().Take(5).Select(row => new HomeCity(Field(row, "name"),
            string.Join(", ", new[] { Field(row, "admin1"), Field(row, "country") }.Where(part => part.Length > 0)),
            Math.Round(row.GetProperty("latitude").GetDouble(), 2), Math.Round(row.GetProperty("longitude").GetDouble(), 2)))
            .Where(city => city.Name.Length is > 0 and <= 80).ToArray();
    }

    private void PickWeatherCity(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: HomeCity city }) return;
        WeatherPicker.IsOpen = false;
        UseWeatherCity(city);
    }

    private void UseWeatherCity(HomeCity city)
    {
        ++homeWeatherEpoch;
        homeWeatherRead = DateTime.MinValue;
        SaveHomeSources(homeSources with { City = city.Name, Latitude = city.Latitude, Longitude = city.Longitude });
        ShowHomeWeatherSetup();
        _ = RefreshHomeWeather();
    }

    private void RemoveWeatherCity(object sender, RoutedEventArgs e)
    {
        ++homeWeatherEpoch;
        WeatherPicker.IsOpen = false;
        SaveHomeSources(new HomeSourceOptions(homeSources.Media));
        ShareWeatherWithIsland(null);
        ShowHomeWeatherSetup();
    }

    // The native Island has no network access. It may show this one saved reading while it is fresh.
    private void ShareWeatherWithIsland(string? reading)
    {
        if (safeMode || readOnly) return;
        string path = Path.Combine(store.DirectoryPath, "island-weather.txt"), pending = path + ".tmp";
        try
        {
            if (reading is null) { File.Delete(path); return; }
            File.WriteAllText(pending, "nexora-island-weather 1 " + reading.ReplaceLineEndings(" ") + "\n");
            File.Move(pending, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // the Studio card itself is unaffected
    }

    private async Task RefreshHomeWeather()
    {
        if (homeSources.City is null || DateTime.UtcNow - homeWeatherRead < TimeSpan.FromMinutes(30)) return;
        homeWeatherRead = DateTime.UtcNow;
        int epoch = homeWeatherEpoch;
        try
        {
            string url = string.Create(CultureInfo.InvariantCulture,
                $"https://api.open-meteo.com/v1/forecast?latitude={homeSources.Latitude:0.##}&longitude={homeSources.Longitude:0.##}&current=temperature_2m,weather_code,is_day");
            using var json = JsonDocument.Parse(await WeatherHttp.Value.GetStringAsync(url));
            var now = json.RootElement.GetProperty("current");
            double degrees = now.GetProperty("temperature_2m").GetDouble();
            int code = now.GetProperty("weather_code").GetInt32();
            bool day = now.GetProperty("is_day").GetInt32() == 1;
            if (epoch != homeWeatherEpoch) return;
            int rounded = (int)Math.Round(degrees);
            HomeWeatherValue.Text = (rounded < 0 ? "−" : "") + Math.Abs(rounded) + "°";
            AutomationProperties.SetName(HomeWeatherValue, TranslateStudio("Температура") + " " + HomeWeatherValue.Text);
            HomeWeatherDetail.Text = TranslateStudio(DescribeWeather(code));
            HomeWeatherValue.Visibility = HomeWeatherDetail.Visibility = Visibility.Visible;
            DrawWeather(code, day);
            standbyWeather=(HomeWeatherValue.Text,HomeWeatherDetail.Text+" · сохранённые данные");
            standbyWeatherEpoch=epoch;standbyWeatherAt=DateTime.UtcNow;
            ShareWeatherWithIsland(string.Create(CultureInfo.InvariantCulture, $"{DateTimeOffset.UtcNow.ToUnixTimeSeconds()} {rounded} {code} {(day ? 1 : 0)} {homeSources.City}"));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            if (epoch != homeWeatherEpoch) return;
            homeWeatherRead = DateTime.UtcNow - TimeSpan.FromMinutes(27); // a short pause before the next attempt
            HomeWeatherValue.Visibility = Visibility.Collapsed;
            HomeWeatherDetail.Text = TranslateStudio("Нет связи с сервисом погоды");
            HomeWeatherDetail.Visibility = Visibility.Visible;
        }
    }

    // WMO weather interpretation codes, as documented by Open-Meteo.
    private static string DescribeWeather(int code) => code switch
    {
        0 => "Ясно",
        1 => "Малооблачно",
        2 => "Переменная облачность",
        3 => "Пасмурно",
        45 or 48 => "Туман",
        >= 51 and <= 57 => "Морось",
        >= 61 and <= 67 => "Дождь",
        >= 71 and <= 77 => "Снег",
        >= 80 and <= 82 => "Ливень",
        85 or 86 => "Снегопад",
        >= 95 => "Гроза",
        _ => "Нет данных"
    };

    // A disc with eight short rounded rays.
    private static readonly string SunShape = "M12,7 A5,5 0 1 1 11.99,7 Z" + string.Concat(Enumerable.Range(0, 8).Select(i =>
    {
        double a = i * Math.PI / 4, x = Math.Cos(a), y = Math.Sin(a);
        string P(double r, double side) => string.Create(CultureInfo.InvariantCulture, $"{12 + x * r - y * side:0.###},{12 + y * r + x * side:0.###}");
        return $" M{P(7.4, -.85)} L{P(10.4, -.85)} A0.85,0.85 0 0 1 {P(10.4, .85)} L{P(7.4, .85)} A0.85,0.85 0 0 1 {P(7.4, -.85)} Z";
    }));

    private void DrawWeather(int code, bool day)
    {
        const string cloud = "M7,18 H17.5 A4.2,4.2 0 0 0 18,9.6 A6.2,6.2 0 0 0 6.2,9.2 A4.5,4.5 0 0 0 7,18 Z";
        bool clear = code <= 1;
        HomeWeatherCloud.Data = Geometry.Parse(!clear ? cloud : day ? SunShape : "M19,14.5 A8,8 0 1 1 9.5,5 A6.4,6.4 0 0 0 19,14.5 Z");
        string extra = code switch
        {
            45 or 48 => "M4,1 H20 M7,4 H17",
            >= 51 and <= 67 or >= 80 and <= 82 => "M6,0 L4.5,4 M12,0 L10.5,4 M18,0 L16.5,4",
            >= 71 and <= 77 or 85 or 86 => "M5,1 V1.1 M11,3 V3.1 M17,1 V1.1 M8,5 V5.1 M14,5 V5.1",
            >= 95 => "M12,0 L9,3 H13 L10,6",
            _ => ""
        };
        if (clear && day && !SystemParameters.HighContrast) HomeWeatherCloud.Fill = new LinearGradientBrush(Color.FromRgb(255, 226, 160), Color.FromRgb(240, 160, 196), 60);
        else HomeWeatherCloud.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "HomeCloudPaint");
        HomeWeatherExtra.Data = extra.Length == 0 ? null : Geometry.Parse(extra);
        HomeWeatherExtra.Visibility = extra.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---- sidebar

    private void ToggleMoreNavigation(object sender, RoutedEventArgs e) => ShowMoreNavigation(NavMore.Visibility != Visibility.Visible);

    private bool moreOpenedByRoute;
    private void FollowMoreNavigation(RadioButton next)
    {
        // The Browser entry lives on the Appearance route; it must not stay lit on any other page.
        MarkBrowserSection(next == LooksNav && AppearanceBrowserPane.Visibility == Visibility.Visible);
        if (next.Parent == NavMore) { if (NavMore.Visibility != Visibility.Visible) { ShowMoreNavigation(true); moreOpenedByRoute = true; } }
        else if (moreOpenedByRoute) ShowMoreNavigation(false);
    }

    private void ShowMoreNavigation(bool open)
    {
        moreOpenedByRoute = false;
        bool changed = open != (NavMore.Visibility == Visibility.Visible);
        // Closing must not drop keyboard focus into nowhere.
        if (!open && NavMore.IsKeyboardFocusWithin) NavMoreToggle.Focus();
        NavMore.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        var turn = new RotateTransform(open ? 180 : 0);
        NavMoreToggle.RenderTransform = turn;
        AutomationProperties.SetName(NavMoreToggle, TranslateStudio(open ? "Свернуть остальные разделы" : "Показать остальные разделы"));
        LayoutPrimaryNavigation();
        if (!changed) return;
        if (open) Dispatcher.BeginInvoke(() => { if (NavMore.IsVisible) StudioNavScroll.ScrollToEnd(); }, DispatcherPriority.Loaded);
        if (!StudioMotionAvailable) return;
        turn.BeginAnimation(RotateTransform.AngleProperty, StudioEase(open ? 0 : 180, open ? 180 : 0, 180));
        if (!open) return;
        // The main list stays anchored; the extra entries settle in with a short stagger.
        int order = 0;
        foreach (var item in NavMore.Children.OfType<FrameworkElement>())
        {
            var shift = new TranslateTransform();
            item.RenderTransform = shift;
            int time = 140 + 18 * order++;
            shift.BeginAnimation(TranslateTransform.YProperty, StudioEase(-6, 0, time));
            item.BeginAnimation(OpacityProperty, StudioEase(0, 1, time));
        }
    }

    private void OpenBrowserSection(object sender, RoutedEventArgs e)
    {
        LooksNav.IsChecked = true;
        SelectAppearancePane(AppearanceBrowserTab, e);
    }

    private void MarkBrowserSection(bool active)
    {
        StudioNavSelection.SetOwnsSubroute(LooksNav, active);
        if (active) StudioNavSelection.SetIsCurrent(BrowserLink,true);
        else StudioNavSelection.SetIsCurrent(BrowserLink,false);
    }

    private void OpenProfileMenu(object sender, RoutedEventArgs e) => ProfileMenu.IsOpen = !ProfileMenu.IsOpen;

    private void RunProfileMenu(object sender, RoutedEventArgs e)
    {
        ProfileMenu.IsOpen = false;
        if (sender is not Button { Tag: Geometry, CommandParameter: string id }) return;
        switch (id)
        {
            case "settings": EnterSettingsCategory(65); break;
            case "profiles": SelectBaseStudioRoute(ModesNav); break;
            case "about": EnterSettingsCategory(83); break;
            case "compact": ToggleStudioNavigation(sender, e); break;
        }
    }
}
