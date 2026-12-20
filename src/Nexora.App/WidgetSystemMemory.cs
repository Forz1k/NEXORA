using System;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private long nextMemoryUpdate;

    private void RenderSystemMemory(bool force = false)
    {
        if (safeMode || gaming)
        {
            nextMemoryUpdate = 0;
            WidgetMemory.Text = TranslateStudio(safeMode ? "Недоступно в безопасном режиме" : "На паузе в игровом режиме");
            return;
        }

        long now = Environment.TickCount64;
        if (!force && now < nextMemoryUpdate) return;
        nextMemoryUpdate = now + 5_000;
        WidgetMemory.Text = ReadOnlySystemCounters.Memory() is {} snapshot
            ? WidgetMemoryLabel.Format(snapshot.Total, snapshot.Available)
            : WidgetMemoryLabel.Unavailable;
    }
}
