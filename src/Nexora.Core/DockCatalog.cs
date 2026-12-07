namespace Nexora.Core;

public sealed record DockEntry(string Id, string Title, string? FileName, bool InSystemDirectory, string SearchAlias);

public static class DockCatalog
{
    private static readonly DockEntry[] Entries =
    [
        new("files", "Проводник", "explorer.exe", false, "explorer folders"),
        new("note", "Блокнот", "notepad.exe", true, "notepad text"),
        new("paint", "Paint", "mspaint.exe", true, "рисование рисунок"),
        new("calculator", "Калькулятор", null, false, "calculator calc")
    ];

    public static DockEntry? Find(string id) => Array.Find(Entries, entry => entry.Id == id);

    public static string[] DefaultOrder() => Entries.Select(entry => entry.Id).ToArray();

    public static bool IsValidOrder(string[] order) => order.Length == Entries.Length &&
        order.Distinct(StringComparer.Ordinal).Count() == Entries.Length && order.All(id => Find(id) is not null);

    public static string[] Move(string[] order, string id, int direction)
    {
        if (!IsValidOrder(order)) throw new ArgumentException("Invalid order.", nameof(order));
        var result = order.ToArray();
        int from = Array.IndexOf(result, id);
        if (from < 0 || direction is not (-1 or 1) || from + direction < 0 || from + direction >= result.Length)
            return result;
        (result[from], result[from + direction]) = (result[from + direction], result[from]);
        return result;
    }

    public static DockEntry[] Search(string input, string[]? order = null)
    {
        string filter = input.Trim();
        var sorted = order is not null && IsValidOrder(order) ? order.Select(id => Find(id)!) : Entries;
        var matches = sorted.Where(entry => Matches(entry, filter)).ToArray();
        if (matches.Length > 0) return matches;

        // Only try the other keyboard layout when the literal query has no matches.
        const string english = "qwertyuiop[]asdfghjkl;'zxcvbnm,.`";
        const string russian = "йцукенгшщзхъфывапролджэячсмитьбюё";
        string keys = filter.ToLowerInvariant();
        string? alternate = TranslateKeys(keys, english, russian) ?? TranslateKeys(keys, russian, english);
        return alternate is null ? [] : sorted.Where(entry => Matches(entry, alternate)).ToArray();
    }

    private static bool Matches(DockEntry entry, string filter) =>
        entry.Title.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
        entry.SearchAlias.Contains(filter, StringComparison.OrdinalIgnoreCase);

    private static string? TranslateKeys(string keys, string from, string to)
    {
        var letters = keys.ToCharArray();
        for (int i = 0; i < letters.Length; i++)
        {
            if (letters[i] == ' ') continue;
            int index = from.IndexOf(letters[i]);
            if (index < 0) return null;
            letters[i] = to[index];
        }
        return new string(letters);
    }

    /// <summary>Fits the preferred panel to the work area, or rejects an unusably small surface.</summary>
    public static (int X, int Y, int Width, int Height)? FitPanel(
        int left, int top, int right, int bottom, int preferredWidth, int preferredHeight,
        int minWidth, int minHeight, int inset)
    {
        if (minWidth <= 0 || minHeight <= 0 || inset < 0 ||
            preferredWidth < minWidth || preferredHeight < minHeight) return null;
        long remainingWidth = (long)right - left - 2L * inset;
        long remainingHeight = (long)bottom - top - 2L * inset;
        if (remainingWidth < minWidth || remainingHeight < minHeight) return null;
        int width = (int)Math.Min(preferredWidth, remainingWidth);
        int height = (int)Math.Min(preferredHeight, remainingHeight);
        return Position(left, top, right, bottom, width, height, inset) is { } p
            ? (p.X, p.Y, width, height) : null;
    }

    public static (int X, int Y)? Position(int left, int top, int right, int bottom, int width, int height, int inset)
    {
        long areaWidth = (long)right - left;
        long areaHeight = (long)bottom - top;
        if (width <= 0 || height <= 0 || inset < 0 ||
            areaWidth < width + 2L * inset || areaHeight < height + 2L * inset) return null;
        return ((int)(left + (areaWidth - width) / 2), bottom - height - inset);
    }
}
