namespace Nexora.Core;

// Session-owned, appearance-only rules. No files, environment, clock reads,
// consent UI, scheduler or persistent changes live in this pure boundary.
internal enum SmartModeState { Waiting, Overlay, Unavailable, Conflict, Stopped }
internal readonly record struct SmartModeEvaluation(SmartModeState State, ModePreviewRule? Winner = null, Preferences? Appearance = null);
internal sealed class SmartModeSession
{
    internal const int MaximumRules = 8;
    private readonly ModePreviewRule[] rules;
    private readonly Preferences baseline;
    internal bool HasTime { get; }
    internal bool HasBattery { get; }
    internal bool Running { get; private set; } = true;
    private SmartModeSession(ModePreviewRule[] rules, Preferences baseline)
    {
        this.rules = rules;
        this.baseline = baseline;
        HasTime = rules.Any(x => x.Trigger == ModeTrigger.LocalTime);
        HasBattery = rules.Any(x => x.Trigger == ModeTrigger.OnBattery);
    }

    internal static bool ValidRule(ModePreviewRule rule)
    {
        if (ModePresetCatalog.Find(rule.ProfileId) is null || rule.Priority is < 0 or > 100) return false;
        return rule.Trigger switch
        {
            ModeTrigger.OnBattery => rule.StartsAt is null && rule.EndsAt is null,
            ModeTrigger.LocalTime => rule.StartsAt is TimeOnly start && rule.EndsAt is TimeOnly end && start != end &&
                start.Ticks % TimeSpan.TicksPerMinute == 0 && end.Ticks % TimeSpan.TicksPerMinute == 0,
            // Fullscreen's existing conservative playback hold is not a
            // reliable positive appearance trigger. Do not treat unknown as true.
            _ => false
        };
    }
    internal static SmartModeSession? Create(IReadOnlyCollection<ModePreviewRule> draft, Preferences baseline)
    {
        if (!Preferences.IsValid(baseline) || draft.Count is < 1 or > MaximumRules ||
            !draft.All(ValidRule) || draft.Distinct().Count() != draft.Count) return null;
        // ModeRulePreview already resolves equal priorities by ordinal profile
        // id. The extra stable ordering identifies an exact rule even when
        // multiple overlapping rules specify the very same profile.
        var rules = draft.OrderBy(x => x.ProfileId, StringComparer.Ordinal).ThenBy(x => x.Trigger)
            .ThenBy(x => x.StartsAt).ThenBy(x => x.EndsAt).ToArray();
        return new(rules, baseline);
    }
    internal void Stop() => Running = false;
    internal SmartModeEvaluation Evaluate(ModePreviewInputs input, Preferences current, bool profileUnchanged, bool permitted)
    {
        if (!Running) return new(SmartModeState.Stopped);
        if (!permitted) { Stop(); return new(SmartModeState.Stopped); }
        if (!profileUnchanged || current != baseline) { Stop(); return new(SmartModeState.Conflict); }
        // If any enabled source is missing, a higher-priority rule might be
        // active without our knowledge. Fail closed, never guess a winner.
        if (HasTime && input.LocalTime is null || HasBattery && input.OnBattery is null)
        { Stop(); return new(SmartModeState.Unavailable); }
        if (ModeRulePreview.SelectRule(rules, input) is not { } winner)
            return new(SmartModeState.Waiting);
        var appearance = ModePresetCatalog.Find(winner.ProfileId)!.PreviewOn(baseline)!;
        // Accessibility remains a floor: automation cannot relax the saved
        // reduced-motion preference, even if an opted-in preset allows motion.
        appearance = appearance with { ReduceMotion = baseline.ReduceMotion || appearance.ReduceMotion };
        return new(SmartModeState.Overlay, winner, appearance);
    }
}
