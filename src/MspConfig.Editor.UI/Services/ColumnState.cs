using MspConfig.Core.Documents;
using MspConfig.Core.Merge;

namespace MspConfig.Editor.UI.Services;

/// <summary>The open columns of one config: selecting a row opens its content in the next column and drops the later ones.</summary>
public sealed class ColumnState
{
    public sealed class Column(string title, IReadOnlyList<ViewNode> rows)
    {
        public string Title { get; } = title;
        public IReadOnlyList<ViewNode> Rows { get; } = rows;
        public string? Selected { get; internal set; }
    }

    public ColumnState(OpenedConfig config)
    {
        Config = config;
        if (config.View?.Children is not { } top) return;
        Columns.Add(new Column(config.Entry.Name, top));
        // start where the work is: the datamodel
        if (top.FirstOrDefault(r => r.Key == "datamodel") is { } dm) Select(0, dm);
    }

    public OpenedConfig Config { get; }
    public List<Column> Columns { get; } = new();

    public void Select(int column, ViewNode row)
    {
        if (column < 0 || column >= Columns.Count) return;
        Columns.RemoveRange(column + 1, Columns.Count - column - 1);
        Columns[column].Selected = row.Key;
        if (ViewTree.CanOpen(row)) Columns.Add(new Column(row.Key, ViewTree.Rows(row)));
    }

    /// <summary>Opens the columns along a "/" separated path of keys; false when a key is not found (the rest is skipped).</summary>
    public bool OpenPath(string path)
    {
        if (Columns.Count == 0) return false;
        Columns.RemoveRange(1, Columns.Count - 1);
        foreach (var key in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var col = Columns.Count - 1;
            var row = Columns[col].Rows.FirstOrDefault(r => r.Key == key);
            if (row == null) return false;
            Select(col, row);
        }
        return true;
    }
}
