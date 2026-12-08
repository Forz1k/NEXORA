using System;
using System.Threading;
using System.Linq;
using System.Windows;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private CancellationTokenSource? rgbRequest;

    private void LeaveRgbPage()
    {
        rgbRequest?.Cancel();
        rgbRequest = null;
        if (ready)
        {
            RgbRefresh.IsEnabled = !safeMode && !readOnly;
            RgbDevices.ItemsSource = null;
            RgbStatus.Text = safeMode || readOnly ? "Проверка отключена в защищённом режиме." :
                "Не проверено. Подключение только по кнопке.";
        }
    }

    private async void CheckRgbControllers(object sender, RoutedEventArgs e)
    {
        if (!IsVisible || !RgbPage.IsVisible || safeMode || readOnly || rgbRequest is not null) return;
        using var request = new CancellationTokenSource();
        rgbRequest = request;
        RgbRefresh.IsEnabled = false;
        RgbDevices.ItemsSource = null;
        RgbStatus.Text = "Проверяю локальный OpenRGB…";
        try
        {
            var result = await OpenRgbLocalProbe.CheckAsync(request.Token);
            if (rgbRequest != request || !IsVisible || !RgbPage.IsVisible) return;
            RgbStatus.Text = result.Status switch
            {
                OpenRgbCheckStatus.Connected => FormatRgbStatus(result),
                OpenRgbCheckStatus.TimedOut => "Локальный OpenRGB не ответил вовремя. Подсветку не меняли.",
                OpenRgbCheckStatus.InvalidReply => "Локальный сервис ответил в неожиданном формате. Подсветку не меняли.",
                OpenRgbCheckStatus.Interrupted => "Проверка остановлена.",
                _ => "Локальный OpenRGB недоступен. Если он установлен, запусти его SDK-сервер вручную."
            };
            RgbDevices.ItemsSource = result.Summaries?.Select(FormatRgbDevice).ToArray();
        }
        finally
        {
            if (rgbRequest == request)
            {
                rgbRequest = null;
                RgbRefresh.IsEnabled = !safeMode && !readOnly;
            }
        }
    }

    private static string FormatRgbDevice(OpenRgbControllerSummary item)
    {
        string kind = item.Kind switch
        {
            OpenRgbControllerKind.Motherboard => "Материнская плата",
            OpenRgbControllerKind.Memory => "Оперативная память",
            OpenRgbControllerKind.Graphics => "Видеокарта",
            OpenRgbControllerKind.Cooler => "Охлаждение",
            OpenRgbControllerKind.Strip => "Светодиодная лента",
            OpenRgbControllerKind.Keyboard => "Клавиатура",
            OpenRgbControllerKind.Mouse => "Мышь",
            OpenRgbControllerKind.MouseMat => "Коврик",
            OpenRgbControllerKind.Headset => "Гарнитура",
            OpenRgbControllerKind.HeadsetStand => "Подставка для гарнитуры",
            OpenRgbControllerKind.Gamepad => "Геймпад",
            OpenRgbControllerKind.Light => "Светильник",
            OpenRgbControllerKind.Speakers => "Колонки",
            _ => "Тип не определён"
        };
        string label = string.IsNullOrEmpty(item.Vendor) ? item.Name : $"{item.Name} · {item.Vendor}";
        return $"{kind}: {label}";
    }

    private static string FormatRgbStatus(OpenRgbCheckResult result)
    {
        string count = $"Контроллеров в SDK: {result.ControllerCount}.";
        if (!result.ServerProtocol.HasValue) return count + " Версия SDK не подтверждена; доступно только количество.";
        string protocol = $" {count} Протокол SDK: {result.ServerProtocol}.";
        if (result.Summaries is null) return protocol.TrimStart() + " Список имён недоступен.";
        if (!result.SummariesComplete) return protocol.TrimStart() + $" Показано: {result.Summaries.Count}.";
        return protocol.TrimStart();
    }
}
