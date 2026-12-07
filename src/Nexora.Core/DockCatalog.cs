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

    public static DockEntry[] Search(string input)
    {
        string filter = input.Trim();
        return Entries.Where(entry => entry.Title.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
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
