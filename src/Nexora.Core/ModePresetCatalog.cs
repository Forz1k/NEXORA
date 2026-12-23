namespace Nexora.Core;

public static class ModePresetCatalog
{
    public static ModeProfile? Find(string? preset) => preset switch
    {
        "games" => new() { Name = "Игра", Theme = "Dark", Accent = "#75D5FB", ReduceMotion = true },
        "work" => new() { Name = "Работа", Theme = "Light", Accent = "#3D67B5", ReduceMotion = true },
        "stream" => new() { Name = "Стрим", Theme = "Dark", Accent = "#D99CFF", ReduceMotion = true },
        "night" => new() { Name = "Ночь", Theme = "Dark", Accent = "#F2B574", ReduceMotion = true },
        "music" => new() { Name = "Музыка", Theme = "System", Accent = "#79E2CC", ReduceMotion = false },
        _ => null
    };

    private static readonly ModePreviewRule[] Rules =
    [
        new("games", ModeTrigger.Fullscreen, 90),
        new("night", ModeTrigger.LocalTime, 50, new(22, 0), new(6, 0)),
        new("work", ModeTrigger.OnBattery, 20)
    ];

    public static ModeProfile? Simulate(ModePreviewInputs input) => Find(ModeRulePreview.Select(Rules, input));
}
