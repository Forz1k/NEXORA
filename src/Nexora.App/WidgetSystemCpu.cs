using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private const string CpuUnavailable = "Нет данных";
    private readonly WidgetCpuObservation studioCpu = new();

    private void RenderSystemCpu()
    {
        if (safeMode || gaming)
        {
            studioCpu.Reset();
            WidgetCpu.Text = TranslateStudio(safeMode ? "Недоступно в безопасном режиме" : "На паузе в игровом режиме");
            return;
        }
        var usage = studioCpu.Observe(ReadOnlySystemCounters.Cpu());
        WidgetCpu.Text = usage.HasValue ? $"{usage.Value:F0} %" : TranslateStudio(CpuUnavailable);
    }
}
