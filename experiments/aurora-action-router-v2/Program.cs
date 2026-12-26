using Nexora.AuroraActionRouterV2;

Console.OutputEncoding = System.Text.Encoding.UTF8;
if (args is [] or ["--capabilities"])
{
    Console.WriteLine("NEXORA local action contract v2 (experimental, in-process only)");
    Console.WriteLine("Доступны после отдельного согласия: --preview-games, --preview-wallpaper-eco.");
    Console.WriteLine("Aurora Desktop/SDK v1/диалог/голос/текущее состояние/внешний транспорт: UNAVAILABLE.");
    return 0;
}
Capability? selected = args switch
{
    ["--preview-games"] => Capability.PreviewGamingAppearance,
    ["--preview-wallpaper-eco"] => Capability.PreviewEcoWallpaperLimits,
    _ => null
};
if (selected is not { } capability)
{
    Console.Error.WriteLine("UNKNOWN_CAPABILITY: разрешены только указанные в --capabilities действия.");
    return 2;
}
if (Console.IsInputRedirected || Console.IsOutputRedirected || Console.IsErrorRedirected)
{
    Console.Error.WriteLine("NOT_AUTHORIZED: нужен приватный интерактивный терминал.");
    return 2;
}
var action = new ActionRequest(Catalog.Version, capability);
var session = new LocalActionSession(TimeProvider.System);
if (session.Negotiate(action, out var pending) != Outcome.Ready)
{
    Console.Error.WriteLine("UNAVAILABLE");
    return 4;
}
using var cancel = new CancellationTokenSource();
ConsoleCancelEventHandler handler = (_, e) => { e.Cancel = true; cancel.Cancel(); };
Console.CancelKeyPress += handler;
try
{
    Console.WriteLine(Catalog.Describe(capability));
    Console.WriteLine("Только чтение встроенного каталога. Ничего не меняется. Y — разрешить один раз, любая другая клавиша — отменить (30 с). [Y/N]");
    while (session.InTime() && !cancel.IsCancellationRequested)
    {
        if (!Console.KeyAvailable)
        {
            await Task.Delay(50, cancel.Token);
            continue;
        }
        if (Console.ReadKey(intercept: true).Key != ConsoleKey.Y)
        {
            session.Cancel();
            Console.WriteLine("CANCELLED");
            return 3;
        }
        var approval = session.Approve(pending, out var grant);
        if (approval != Outcome.Ready)
        {
            Console.WriteLine(approval.ToString().ToUpperInvariant());
            return 3;
        }
        var result = session.Execute(action, grant, cancel.Token);
        if (result.Outcome != Outcome.Success)
        {
            Console.WriteLine(result.Outcome.ToString().ToUpperInvariant());
            return result.Outcome is Outcome.Cancelled or Outcome.Expired ? 3 : 4;
        }
        switch (result.Value)
        {
            case GamingAppearance p:
                Console.WriteLine($"Встроенный каталог NEXORA: {p.Name}, тема {p.Theme}, акцент {p.Accent}, сокращённые анимации: {(p.ReduceMotion ? "да" : "нет")}. Не применено.");
                break;
            case EcoWallpaperLimits p:
                Console.WriteLine($"Встроенный каталог NEXORA: Eco, до {p.LongSide}×{p.ShortSide}, видео {p.VideoFps} FPS, GIF {p.GifFps} FPS. Не применено.");
                break;
            default:
                Console.WriteLine("UNAVAILABLE");
                return 4;
        }
        Console.WriteLine("READ_ONLY_OK protocol=2 session=closed source=Nexora.Core");
        return 0;
    }
    Console.WriteLine(cancel.IsCancellationRequested ? "CANCELLED" : "EXPIRED");
    return 3;
}
catch (OperationCanceledException) { Console.WriteLine("CANCELLED"); return 3; }
catch (Exception e) when (e is InvalidOperationException or IOException) { Console.WriteLine("UNAVAILABLE"); return 4; }
finally { session.Cancel(); Console.CancelKeyPress -= handler; }
