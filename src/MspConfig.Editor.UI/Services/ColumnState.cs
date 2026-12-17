using MspConfig.Core.Documents;
using MspConfig.Core.Merge;
using MspConfig.Core.Json;

namespace MspConfig.Editor.UI.Services;

/// <summary>The open columns of one config: selecting a row opens its content in the next column and drops the later ones.</summary>
public sealed class ColumnState
{
    public sealed class Column(string title, string prefix, IReadOnlyList<ViewNode> rows, IReadOnlyList<RegionValue>? overrides = null)
    {
        public string Title { get; } = title;
        /// <summary>The path of the node this column opens ("" for the first column).</summary>
        public string Prefix { get; } = prefix;
        public IReadOnlyList<ViewNode> Rows { get; } = rows;
        /// <summary>Set for the column that lists the value of every region at the selected generic field.</summary>
        public IReadOnlyList<RegionValue>? Overrides { get; } = overrides;
        public string? Selected { get; internal set; }
        /// <summary>Text typed in the column's filter box (matches the field name and its caption).</summary>
        public string Filter { get; set; } = "";
    }

    public ColumnState(OpenedConfig config)
    {
        Config = config;
        if (config.View?.Children is not { } top) return;
        Columns.Add(new Column(config.Entry.Name, "", top));
        // start where the work is: the datamodel
        if (top.FirstOrDefault(r => r.Key == "datamodel") is { } dm) Select(0, dm);
    }

    public OpenedConfig Config { get; private set; }

    /// <summary>Rebuilds the columns from a re-merged config (after an edit), keeping the selection and the filters.</summary>
    public void Rebind(OpenedConfig config)
    {
        var keys = CurrentPath();
        var filters = Columns.Select(c => c.Filter).ToList();
        Config = config;
        Columns.Clear();
        if (config.View?.Children is not { } top) return;
        Columns.Add(new Column(config.Entry.Name, "", top));
        if (keys != "") OpenPath(keys);
        for (var i = 0; i < Columns.Count && i < filters.Count; i++) Columns[i].Filter = filters[i];
    }
    public List<Column> Columns { get; } = new();
    /// <summary>For a generic config: the regions that override its values (null until it is computed).</summary>
    public OverrideIndex? Overrides { get; private set; }

    /// <summary>The "/" separated keys selected in the open columns (the value the user is looking at).</summary>
    public string CurrentPath() => string.Join("/", Columns.Where(c => c.Overrides == null && c.Selected != null).Select(c => c.Selected!));

    public string PathOf(Column c, ViewNode row) => c.Prefix == "" ? row.Key : c.Prefix + "/" + row.Key;

    public void Select(int column, ViewNode row)
    {
        if (column < 0 || column >= Columns.Count) return;
        Columns.RemoveRange(column + 1, Columns.Count - column - 1);
        var col = Columns[column];
        col.Selected = row.Key;
        var path = PathOf(col, row);
        if (ViewTree.CanOpen(row))
        {
            Columns.Add(new Column(row.Key, path, ViewTree.Rows(row)));
            // a style is compared between the regions as a whole: its region values open next to its fields
            if (Overrides != null && IsWhole(path) && Overrides.CountBelow(path) > 0)
                Columns.Add(new Column("Region values", path, Array.Empty<ViewNode>(), Overrides.ValuesAt(path)));
            // an entry inside such a unit: the regions' versions of the entry next to its fields
            else if (Overrides != null && InWhole(path) && Overrides.CountBelow(path) > 0)
                Columns.Add(new Column("Region files: " + ViewTree.Caption(row, Schema?.Lookup(col.Prefix)?.ItemLabel), path,
                    Array.Empty<ViewNode>(), Overrides.ValuesAt(path)));
        }
        else if (!InWhole(path) && Overrides?.At(path).Any(o => o.Kind is RegionValueKind.Overridden or RegionValueKind.Null) == true) Columns.Add(new Column("Region values", path, Array.Empty<ViewNode>(), Overrides.ValuesAt(path)));
    }

    /// <summary>A value the schema marks "x-as-whole" (a layer_type style): compared between the regions as one unit.</summary>
    private static MspConfig.Core.Schema.FieldSchema? Schema => MspConfig.Core.Documents.ConfigOpener.Schema;

    /// <summary>
    /// Opens the entry of one region (a key of a value marked "x-as-whole") in a column to the right of the column
    /// that lists the entries of every region.
    /// </summary>
    public void ShowRegionEntry(int column, RegionValue region, string key)
    {
        if (column < 0 || column >= Columns.Count || Overrides == null) return;
        var col = Columns[column];
        var entryPath = col.Prefix + "/" + key;
        var entry = Overrides.ValuesAt(entryPath).FirstOrDefault(v => v.RegionPath == region.RegionPath);
        if (entry == null) return;
        Columns.RemoveRange(column + 1, Columns.Count - column - 1);
        col.Selected = region.RegionPath + "|" + key;
        Columns.Add(new Column("Region files: " + EntryLabel(col.Prefix, key, entry.Value), entryPath, Array.Empty<ViewNode>(), new[] { entry }));
    }

    /// <summary>"0  Ferry": the key and the label field the schema names for the entries (x-ui-item-label).</summary>
    public static string EntryLabel(string prefix, string key, JNode? value)
    {
        var field = Schema?.Lookup(prefix)?.ItemLabel;
        var name = field != null && value is JObject o && o.Get(field) is JString s ? s.Value : null;
        return name == null ? key : key + "  " + name;
    }

    /// <summary>The path is a value marked "x-as-whole" or lies inside one: its fields get no override badges.</summary>
    public static bool InWhole(string path) => MspConfig.Core.Documents.ConfigOpener.Schema?.WholeUnit(path) != null;

    public static bool IsWhole(string path) => MspConfig.Core.Documents.ConfigOpener.Schema?.IsWhole(path) == true;

    /// <summary>Shows the region values of a row that regions override as a whole (an object or list) instead of its content.</summary>
    public void ShowRegionValues(int column, ViewNode row)
    {
        if (column < 0 || column >= Columns.Count) return;
        var col = Columns[column];
        var path = PathOf(col, row);
        var whole = Overrides != null && IsWhole(path) && Overrides.CountBelow(path) > 0;
        if (!whole && Overrides?.At(path).Any(o => o.Kind is RegionValueKind.Overridden or RegionValueKind.Null) != true) return;
        Columns.RemoveRange(column + 1, Columns.Count - column - 1);
        col.Selected = row.Key;
        Columns.Add(new Column("Region values", path, Array.Empty<ViewNode>(), Overrides!.ValuesAt(path)));
    }

    /// <summary>Opens the columns along a "/" separated path of keys; false when a key is not found (the rest is skipped).</summary>
    public bool OpenPath(string path)
    {
        if (Columns.Count == 0) return false;
        Columns.RemoveRange(1, Columns.Count - 1);
        Columns[0].Selected = null;
        foreach (var key in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var col = Columns.Count - 1;
            var row = Columns[col].Rows.FirstOrDefault(r => r.Key == key);
            if (row == null) return false;
            Select(col, row);
        }
        return true;
    }

    /// <summary>Hands over the computed overrides and reopens the current selection so its override column appears.</summary>
    public void SetOverrides(OverrideIndex index)
    {
        Overrides = index;
        var keys = Columns.Where(c => c.Overrides == null && c.Selected != null).Select(c => c.Selected!).ToList();
        if (keys.Count > 0) OpenPath(string.Join("/", keys));
    }
}
