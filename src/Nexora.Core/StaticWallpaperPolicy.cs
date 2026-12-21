namespace Nexora.Core;

/// <summary>For one explicit PNG assignment, never a global setting or an experimental playback switch.</summary>
public static class StaticWallpaperPolicy
{
    public static bool AllowsContext(bool desktopReady, bool safeMode, bool readOnly, bool gaming, bool held, bool remote)
        => desktopReady && !safeMode && !readOnly && !gaming && !held && !remote;

    public static bool AllowsTarget(string selected, IEnumerable<string> activeIds)
    {
        if (string.IsNullOrWhiteSpace(selected) || selected.Length > 512 || selected.Any(char.IsControl)) return false;
        string[] ids = activeIds.Take(9).ToArray();
        return ids.Length is >= 1 and <= 8 && ids.All(id => !string.IsNullOrWhiteSpace(id)) &&
            ids.Distinct(StringComparer.Ordinal).Count() == ids.Length && ids.Contains(selected, StringComparer.Ordinal);
    }

    // DSS_ENABLED, not slideshow, disabled, or remote. Position 5 is DWPOS_SPAN.
    public static bool AllowsStaticMode(int position, uint status) => position is >= 0 and < 5 && status == 1;
}
