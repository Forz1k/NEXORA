namespace Nexora.Core;

public enum ModeTrigger { Fullscreen, OnBattery, LocalTime }
public readonly record struct ModePreviewInputs(bool? Fullscreen, bool? OnBattery, TimeOnly? LocalTime);
public readonly record struct ModePreviewRule(string ProfileId, ModeTrigger Trigger, int Priority,
    TimeOnly? StartsAt = null, TimeOnly? EndsAt = null);

/// <summary>Pure rule evaluation. Does not read the environment or apply a selection.</summary>
public static class ModeRulePreview
{
    private static readonly HashSet<string> Presets = new(StringComparer.Ordinal)
        { "games", "work", "stream", "night", "music" };

    public static string? Select(IReadOnlyCollection<ModePreviewRule> rules, ModePreviewInputs input) => SelectRule(rules, input)?.ProfileId;

    internal static ModePreviewRule? SelectRule(IReadOnlyCollection<ModePreviewRule> rules, ModePreviewInputs input)
    {
        if (rules.Count is 0 or > 16) return null;
        ModePreviewRule? winner = null;
        foreach (var rule in rules)
        {
            if (rule.ProfileId is null || !Presets.Contains(rule.ProfileId) || rule.Priority is < 0 or > 100)
                return null;
            bool matched;
            switch (rule.Trigger)
            {
                case ModeTrigger.Fullscreen when rule.StartsAt is null && rule.EndsAt is null:
                    matched = input.Fullscreen == true;
                    break;
                case ModeTrigger.OnBattery when rule.StartsAt is null && rule.EndsAt is null:
                    matched = input.OnBattery == true;
                    break;
                case ModeTrigger.LocalTime when rule.StartsAt is TimeOnly start && rule.EndsAt is TimeOnly end && start != end:
                    matched = input.LocalTime is TimeOnly time && InWindow(time, start, end);
                    break;
                default:
                    return null;
            }
            if (matched && (winner is null || rule.Priority > winner.Value.Priority ||
                (rule.Priority == winner.Value.Priority && string.CompareOrdinal(rule.ProfileId, winner.Value.ProfileId) < 0)))
                winner = rule;
        }
        return winner;
    }

    private static bool InWindow(TimeOnly time, TimeOnly start, TimeOnly end) =>
        start < end ? time >= start && time < end : time >= start || time < end;
}
