namespace Nexora.Core;

public sealed record DockEntry(string Id, string Title, string FileName, bool InSystemDirectory, string SearchAlias);

public static class DockCatalog
{
    private static readonly DockEntry[] Entries =
    [
        new("files", "Проводник", "explorer.exe", false, "explorer folders"),
        new("note", "Блокнот", "notepad.exe", true, "notepad text"),
        new("paint", "Paint", "mspaint.exe", true, "рисование рисунок"),
        new("calculator", "Калькулятор", "calc.exe", true, "calculator calc")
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
        return sorted.Where(entry => entry.Title.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
            entry.SearchAlias.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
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
