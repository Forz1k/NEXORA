namespace Nexora.Core;

public sealed record WindowsAppearanceLink(string Id, string Title, string Uri);

public static class WindowsAppearanceLinks
{
    // https://learn.microsoft.com/windows/apps/develop/launch/launch-settings
    private static readonly WindowsAppearanceLink[] Items =
    [
        new("taskbar", "Панель задач", "ms-settings:taskbar"),
        new("start", "Меню «Пуск»", "ms-settings:personalization-start"),
        new("colors", "Цвета", "ms-settings:colors"),
        new("background", "Фон рабочего стола", "ms-settings:personalization-background"),
        new("pointer", "Указатель мыши", "ms-settings:easeofaccess-mousepointer")
    ];

    public static IReadOnlyList<WindowsAppearanceLink> All { get; } = Array.AsReadOnly(Items);

    public static WindowsAppearanceLink? Find(string? id) =>
        Array.Find(Items, entry => string.Equals(entry.Id, id, StringComparison.Ordinal));
}
