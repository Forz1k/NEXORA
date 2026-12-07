namespace Nexora.Core;

public static class WidgetLayout
{
    public static bool Fits(IEnumerable<WidgetTile> tiles, WidgetTile proposed)
    {
        if (proposed.Width is < 2 or > WidgetBoardStore.Columns || proposed.Height is < 1 or > WidgetBoardStore.Rows ||
            proposed.Column < 0 || proposed.Column > WidgetBoardStore.Columns - proposed.Width ||
            proposed.Row < 0 || proposed.Row > WidgetBoardStore.Rows - proposed.Height) return false;
        return !tiles.Any(t => t.Id != proposed.Id &&
            t.Column < proposed.Column + proposed.Width && proposed.Column < t.Column + t.Width &&
            t.Row < proposed.Row + proposed.Height && proposed.Row < t.Row + t.Height);
    }

    // Fill missing built-ins in memory. Respect every existing tile, including layouts from 0.3 previews.
    public static WidgetBoard Complete(WidgetBoard board, WidgetTile[] defaults)
    {
        var tiles = board.Tiles.ToList();
        if (tiles.Any(t => !defaults.Any(d => d.Id == t.Id && d.Kind == t.Kind)))
            throw new InvalidDataException("This board needs a different editor.");
        foreach (var item in defaults)
        {
            if (tiles.Any(t => t.Id == item.Id)) continue;
            WidgetTile candidate = item;
            if (!Fits(tiles, candidate))
            {
                var place = (from row in Enumerable.Range(0, WidgetBoardStore.Rows - item.Height + 1)
                             from column in Enumerable.Range(0, WidgetBoardStore.Columns - item.Width + 1)
                             let tile = item with { Row = row, Column = column }
                             where Fits(tiles, tile)
                             select tile).FirstOrDefault();
                candidate = place ?? throw new InvalidDataException("There is no space for a default widget.");
            }
            tiles.Add(candidate);
        }
        return new(board.Schema, tiles.ToArray());
    }
}
