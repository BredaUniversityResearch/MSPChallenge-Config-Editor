using MspConfig.Core.Json;
using MspConfig.Core.Merge;

namespace MspConfig.Core.Documents;

public enum RegionValueKind { Inherited, Overridden, Redundant, Null }

/// <summary>
/// The value of one region at a generic field (RegionPath is the region file). Redundant: the region sets the same
/// value as the generic (removed when the region is saved). Null: the region switches the value off.
/// ViewPath: where the value sits in the region's own column view (null for inherited values).
/// </summary>
public sealed record RegionValue(string RegionPath, string RegionName, JNode? Value, RegionValueKind Kind, string? ViewPath = null);

/// <summary>
/// Which regions override which values of a generic config. Paths are "/" separated keys into the generic document
/// (datamodel/meta/3/layer_short); layers and info properties are matched by name, not by position.
/// </summary>
public sealed partial class OverrideIndex
{
    private sealed record RegionData(FileEntry Entry, JObject Final, Dictionary<int, int> LayerIndex);

    /// <summary>What one region contributed; reused by a later build while the region file is unchanged.</summary>
    private sealed class Part(string stamp)
    {
        public string Stamp { get; } = stamp;
        public RegionData? Data { get; set; }
        public List<(string GPath, RegionValue Value)> Values { get; } = new();
    }

    private Dictionary<string, List<RegionValue>> _at = new(StringComparer.Ordinal);
    private Dictionary<string, int> _below = new(StringComparer.Ordinal);
    private Dictionary<string, int> _redundantBelow = new(StringComparer.Ordinal);
    private readonly List<RegionData> _regions = new();
    private readonly Dictionary<string, Part> _parts = new(StringComparer.Ordinal);
    private Part? _current;
    private string _genericsStamp = "";
    private List<JObject> _gmeta = new();
    // an index made from a snapshot (the server did the check): the values per path as they were sent
    private Dictionary<string, IReadOnlyList<RegionValue>>? _fields;

    public int RegionsChecked { get; private set; }
    /// <summary>How many regions of the last build were read again (the others came from the cache).</summary>
    public int RegionsRebuilt { get; private set; }

    private static string Stamp(FileEntry e) => $"{e.Path}|{e.LastModified}|{e.Size}";

    /// <summary>The regions that set something at this path (overridden, null or redundant).</summary>
    public IReadOnlyList<RegionValue> At(string path) =>
        _at.TryGetValue(path, out var l) ? l : Array.Empty<RegionValue>();

    /// <summary>The files of the regions that override (or switch off) something at this path or anywhere below it.</summary>
    /// <summary>
    /// With <paramref name="genericDoc"/>, a region whose value at the path equals the generic's is left out: the schema
    /// may allow the override, but nothing is overridden then.
    /// </summary>
    public IReadOnlySet<string> OverriddenRegions(string path, JObject? genericDoc = null)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        var below = path + "/";
        foreach (var (key, values) in _at)
            if (key == path || key.StartsWith(below, StringComparison.Ordinal))
                foreach (var v in values)
                    if (v.Kind is RegionValueKind.Overridden or RegionValueKind.Null) set.Add(v.RegionPath);
        if (genericDoc != null && set.Count > 0 && Navigate(genericDoc, path) is { } mine)
        {
            var own = JsonWriter.Compact(mine);
            set.ExceptWith(ValuesAt(path).Where(v => v.Value != null && JsonWriter.Compact(v.Value) == own).Select(v => v.RegionPath));
        }
        return set;
    }

    /// <summary>Real overrides (not redundant ones) at this path or anywhere below it.</summary>
    public int CountBelow(string path) => _below.GetValueOrDefault(path);

    /// <summary>Region values equal to the generic, at this path or below (not shown; the region save removes them).</summary>
    public int RedundantBelow(string path) => _redundantBelow.GetValueOrDefault(path);

    /// <summary>Every region that has this field, ordered by the path of its file; the ones that do not set it inherit.</summary>
    public IReadOnlyList<RegionValue> ValuesAt(string path)
    {
        if (_fields != null) return _fields.TryGetValue(path, out var sent) ? sent : Array.Empty<RegionValue>();
        var own = At(path).ToDictionary(o => o.RegionPath, StringComparer.Ordinal);
        var list = new List<RegionValue>();
        foreach (var r in _regions.OrderBy(r => r.Entry.Path, StringComparer.Ordinal))
        {
            // a value equal to the generic is not an override: it is listed like an inherited one
            if (own.TryGetValue(r.Entry.Path, out var o)) list.Add(o.Kind == RegionValueKind.Redundant ? o with { Kind = RegionValueKind.Inherited } : o);
            else if (ValueIn(r, path, out var view) is { } v) list.Add(new RegionValue(r.Entry.Path, r.Entry.Name, v, RegionValueKind.Inherited, view));
        }
        return list;
    }

    /// <summary>
    /// A value that more regions have than the generic: the generic could take it instead.
    /// Count regions have Value, GenericCount have the generic's value, Total have the field.
    /// </summary>
    public sealed record CommonValue(string Path, JNode Value, int Count, int GenericCount, int Total, string? Detail = null);

    /// <summary>
    /// The overridden paths where one other value (held by at least 2 regions) is held by more regions than the
    /// value of <paramref name="genericDoc"/> (the open document, so also with unsaved changes). The values are the
    /// ones the regions have now. A tie gives no suggestion, nor does switching a value off (null).
    /// </summary>
    public IReadOnlyList<CommonValue> CommonValues(JObject genericDoc, Schema.FieldSchema? schema = null)
    {
        var found = new List<CommonValue>();
        // a value the schema marks "x-as-whole" (a layer_type style) is compared as a whole, not field by field
        foreach (var path in _at.Keys.Select(k => schema?.WholeUnit(k) ?? k).Distinct().OrderBy(k => k, StringComparer.Ordinal))
        {
            var mine = Navigate(genericDoc, path);
            if (mine == null) continue;
            var own = JsonWriter.Compact(mine);
            var values = ValuesAt(path);
            var generic = values.Count(v => v.Value != null && JsonWriter.Compact(v.Value) == own);
            var best = values.Where(v => v.Value != null && v.Kind != RegionValueKind.Null)
                .GroupBy(v => JsonWriter.Compact(v.Value!)).Where(g => g.Key != own)
                .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
                .FirstOrDefault();
            if (best == null || best.Count() < 2 || best.Count() <= generic) continue;
            var value = best.First().Value!;
            string? detail = null;
            if (value is JObject vo && mine is JObject mo)
                detail = string.Join(", ", vo.Keys.Where(k => mo.Get(k) is not { } g || JsonWriter.Compact(g) != JsonWriter.Compact(vo.Get(k)!)).Take(6));
            found.Add(new CommonValue(path, value, best.Count(), generic, values.Count, detail));
        }
        return found;
    }

    private static JNode? Navigate(JNode root, string path)
    {
        JNode? cur = root;
        foreach (var part in path.Split('/'))
        {
            cur = cur switch
            {
                JObject o => o.Get(part),
                JArray a when int.TryParse(part, out var n) && n >= 0 && n < a.Count => a.Items[n],
                _ => null,
            };
            if (cur == null) return null;
        }
        return cur;
    }

    /// <summary>The value of a generic path in the final config of a region (layers and info properties are translated).</summary>
    private JNode? ValueIn(RegionData r, string gpath, out string? viewPath)
    {
        viewPath = null;
        var parts = gpath.Split('/');
        JObject? gLayer = null;
        if (parts.Length >= 3 && parts[0] == "datamodel" && parts[1] == "meta")
        {
            if (!int.TryParse(parts[2], out var gi) || gi >= _gmeta.Count || !r.LayerIndex.TryGetValue(gi, out var j)) return null;
            gLayer = _gmeta[gi];
            parts[2] = j.ToString();
        }
        JNode? cur = r.Final;
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            if (gLayer != null && i == 4 && parts[3] == "layer_info_properties" && int.TryParse(part, out var k))
            {
                // info properties are matched by property name
                var name = LayerReferences.PropertyName(gLayer.GetArray("layer_info_properties")?.Items.ElementAtOrDefault(k));
                var mine = (cur as JArray)?.Items.FindIndex(x => LayerReferences.PropertyName(x) == name) ?? -1;
                if (mine < 0) return null;
                part = mine.ToString();
            }
            cur = cur switch
            {
                JObject o => o.Get(part),
                JArray a when int.TryParse(part, out var n) && n >= 0 && n < a.Count => a.Items[n],
                _ => null,
            };
            parts[i] = part;
            if (cur == null) return null;
        }
        viewPath = string.Join("/", parts); // where the value sits in the region's own view
        return cur;
    }

    private void Add(string path, RegionValue o)
    {
        _current?.Values.Add((path, o));
        Link(path, o);
    }

    private void Link(string path, RegionValue o)
    {
        if (!_at.TryGetValue(path, out var l)) _at[path] = l = new();
        l.Add(o);
        var counts = o.Kind == RegionValueKind.Redundant ? _redundantBelow : _below;
        var p = "";
        foreach (var part in path.Split('/'))
        {
            p = p == "" ? part : p + "/" + part;
            counts[p] = counts.GetValueOrDefault(p) + 1;
        }
    }

    private static string GenericsStamp(ConfigSet set) =>
        string.Join(";", set.Entries.Where(e => e.Kind == ConfigKind.Generic).OrderBy(e => e.Path, StringComparer.Ordinal).Select(Stamp));

    /// <summary>True when nothing changed since this index was built (same generics, same regions, same file stamps): no rebuild needed.</summary>
    public bool IsCurrent(ConfigSet set, FileEntry generic) => WhyStale(set, generic) == null;

    /// <summary>Why this index no longer matches the folder (null when it does); shown while the regions are read again.</summary>
    public string? WhyStale(ConfigSet set, FileEntry generic)
    {
        var pending = set.Entries.Count(e => e.Status == ClassifyStatus.Pending);
        if (pending > 0) return $"{pending} files not classified yet";
        var now = GenericsStamp(set);
        if (_genericsStamp != now) return "a generic changed: " + FirstDiff(_genericsStamp.Split(';'), now.Split(';'));
        var regions = set.UsedBy(generic.Name).Where(e => e.Kind == ConfigKind.Region).ToList();
        if (regions.Count != _parts.Count) return $"{regions.Count} regions now, {_parts.Count} before";
        foreach (var r in regions)
            if (!_parts.TryGetValue(r.Path, out var p) || p.Stamp != Stamp(r)) return "changed: " + r.Path + " (" + p?.Stamp + " -> " + Stamp(r) + ")";
        return null;
    }

    private static string FirstDiff(string[] a, string[] b) => b.FirstOrDefault(x => !a.Contains(x)) ?? "removed file";

    /// <summary>
    /// Builds the index. With the index of an earlier build of the same generic as <paramref name="previous"/>, only
    /// the regions whose file changed since are read again; when any generic changed, everything is.
    /// </summary>
    public static async Task<OverrideIndex> BuildAsync(ConfigSet set, FileEntry generic, JObject genericDoc,
        Action<int, int>? progress = null, CancellationToken ct = default, OverrideIndex? previous = null)
    {
        var index = new OverrideIndex();
        var regions = set.UsedBy(generic.Name).Where(e => e.Kind == ConfigKind.Region).ToList();
        var gmeta = genericDoc.GetObject("datamodel")?.GetArray("meta")?.Items.OfType<JObject>().ToList() ?? new();
        index._gmeta = gmeta;
        index._genericsStamp = GenericsStamp(set);
        var reuse = previous != null && previous._genericsStamp == index._genericsStamp;
        var byName = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < gmeta.Count; i++)
            if (Php.IsSet(gmeta[i], "msp_config_generic_name")) byName.TryAdd(Php.Str(gmeta[i].Get("msp_config_generic_name")), i);

        var todo = regions.Where(r => !reuse || !previous!._parts.TryGetValue(r.Path, out var old) || old.Stamp != Stamp(r)).ToList();
        var done = 0;
        foreach (var region in regions)
        {
            ct.ThrowIfCancellationRequested();
            if (reuse && previous!._parts.TryGetValue(region.Path, out var old) && old.Stamp == Stamp(region))
            {
                index._parts[region.Path] = old;
                continue;
            }
            progress?.Invoke(done++, todo.Count);
            await Task.Yield();
            OpenedConfig opened;
            // the stamp is taken before the read: a change during it shows up as stale next time
            var part = new Part(Stamp(region));
            try { opened = await ConfigOpener.OpenAsync(set, region, ct, validate: false); }
            catch (Exception e) when (e is not OperationCanceledException) { index._parts[region.Path] = part; continue; }
            index.RegionsRebuilt++;
            index._parts[region.Path] = part;
            if (opened.View == null || !opened.ShowLabels) continue;
            index._current = part;
            index.Collect(opened, region, gmeta, byName);
            index._current = null;
        }
        progress?.Invoke(todo.Count, todo.Count);
        index.Assemble(regions);
        return index;
    }

    // the lookups are rebuilt from the parts (cheap), in the order of the region list
    private void Assemble(List<FileEntry> regions)
    {
        _at = new(StringComparer.Ordinal); _below = new(StringComparer.Ordinal); _redundantBelow = new(StringComparer.Ordinal);
        _regions.Clear();
        RegionsChecked = 0;
        foreach (var r in regions)
        {
            if (!_parts.TryGetValue(r.Path, out var part)) continue;
            if (part.Data != null) { _regions.Add(part.Data); RegionsChecked++; }
            foreach (var (gpath, value) in part.Values) Link(gpath, value);
        }
    }

    private void Collect(OpenedConfig opened, FileEntry region, List<JObject> gmeta, Dictionary<string, int> byName)
    {
        var dm = opened.View!.Find("datamodel");
        if (dm?.Children == null) return;
        var layerIndex = new Dictionary<int, int>();
        _current!.Data = new RegionData(region, opened.Final, layerIndex);
        var rmeta = opened.Document.GetObject("datamodel")?.GetArray("meta")?.Items.OfType<JObject>().ToList() ?? new();
        foreach (var child in dm.Children)
        {
            if (child.Key != "meta") { Walk(child, "datamodel/" + child.Key, null, region, "datamodel/" + child.Key); continue; }
            foreach (var layer in child.Children ?? new())
            {
                if (!int.TryParse(layer.Key, out var j) || j >= rmeta.Count) continue;
                if (!Php.IsSet(rmeta[j], "msp_config_generic_name")) continue;
                if (!byName.TryGetValue(Php.Str(rmeta[j].Get("msp_config_generic_name")), out var gi)) continue;
                layerIndex[gi] = j;
                Walk(layer, "datamodel/meta/" + gi, gmeta[gi], region, "datamodel/meta/" + layer.Key);
            }
        }
    }

    private void Walk(ViewNode n, string gpath, JObject? gLayer, FileEntry region, string rpath)
    {
        if (n.Children == null)
        {
            if (n.Origin == Origin.Overridden)
                Add(gpath, new RegionValue(region.Path, region.Name, n.Value, n.SameAsInherited ? RegionValueKind.Redundant : RegionValueKind.Overridden, rpath));
            else if (n.Origin == Origin.None)
                Add(gpath, new RegionValue(region.Path, region.Name, null, RegionValueKind.Null, rpath));
            return;
        }
        var info = n.Key == "layer_info_properties" ? gLayer?.GetArray("layer_info_properties") : null;
        foreach (var c in n.Children)
        {
            var key = c.Key;
            if (info != null)
            {
                // info properties are matched by property name
                var gi = info.Items.FindIndex(x => LayerReferences.PropertyName(x) == c.Note);
                if (gi < 0) continue;
                key = gi.ToString();
            }
            Walk(c, gpath + "/" + key, gLayer, region, rpath + "/" + c.Key);
        }
    }
}
