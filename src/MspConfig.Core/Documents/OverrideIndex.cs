using MspConfig.Core.Json;
using MspConfig.Core.Merge;

namespace MspConfig.Core.Documents;

/// <summary>One region value that replaces a generic value (RegionPath is the region file).</summary>
public sealed record RegionOverride(string RegionPath, string RegionName, JNode? Value, bool IsNull, JNode? GenericValue);

/// <summary>
/// Which regions override which values of a generic config. Paths are "/" separated keys into the generic document
/// (datamodel/meta/3/layer_short); layers and info properties are matched by name, not by position.
/// </summary>
public sealed class OverrideIndex
{
    private readonly Dictionary<string, List<RegionOverride>> _at = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _below = new(StringComparer.Ordinal);

    public int RegionsChecked { get; private set; }

    public IReadOnlyList<RegionOverride> At(string path) =>
        _at.TryGetValue(path, out var l) ? l : Array.Empty<RegionOverride>();

    /// <summary>Overrides at this path or anywhere below it.</summary>
    public int CountBelow(string path) => _below.GetValueOrDefault(path);

    private void Add(string path, RegionOverride o)
    {
        if (!_at.TryGetValue(path, out var l)) _at[path] = l = new();
        l.Add(o);
        var p = "";
        foreach (var part in path.Split('/'))
        {
            p = p == "" ? part : p + "/" + part;
            _below[p] = _below.GetValueOrDefault(p) + 1;
        }
    }

    public static async Task<OverrideIndex> BuildAsync(ConfigSet set, FileEntry generic, JObject genericDoc,
        Action<int, int>? progress = null, CancellationToken ct = default)
    {
        var index = new OverrideIndex();
        var regions = set.UsedBy(generic.Name).Where(e => e.Kind == ConfigKind.Region).ToList();
        var gmeta = genericDoc.GetObject("datamodel")?.GetArray("meta")?.Items.OfType<JObject>().ToList() ?? new();
        var byName = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < gmeta.Count; i++)
            if (Php.IsSet(gmeta[i], "msp_config_generic_name")) byName.TryAdd(Php.Str(gmeta[i].Get("msp_config_generic_name")), i);

        for (var r = 0; r < regions.Count; r++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Invoke(r, regions.Count);
            await Task.Yield();
            OpenedConfig opened;
            try { opened = await ConfigOpener.OpenAsync(set, regions[r], ct); }
            catch (Exception e) when (e is not OperationCanceledException) { continue; }
            if (opened.View == null || !opened.ShowLabels) continue;
            index.RegionsChecked++;
            index.Collect(opened, regions[r], gmeta, byName);
        }
        progress?.Invoke(regions.Count, regions.Count);
        return index;
    }

    private void Collect(OpenedConfig opened, FileEntry region, List<JObject> gmeta, Dictionary<string, int> byName)
    {
        var dm = opened.View!.Find("datamodel");
        if (dm?.Children == null) return;
        var rmeta = opened.Document.GetObject("datamodel")?.GetArray("meta")?.Items.OfType<JObject>().ToList() ?? new();
        foreach (var child in dm.Children)
        {
            if (child.Key != "meta") { Walk(child, "datamodel/" + child.Key, null, region); continue; }
            foreach (var layer in child.Children ?? new())
            {
                if (!int.TryParse(layer.Key, out var j) || j >= rmeta.Count) continue;
                if (!Php.IsSet(rmeta[j], "msp_config_generic_name")) continue;
                if (!byName.TryGetValue(Php.Str(rmeta[j].Get("msp_config_generic_name")), out var gi)) continue;
                Walk(layer, "datamodel/meta/" + gi, gmeta[gi], region);
            }
        }
    }

    private void Walk(ViewNode n, string gpath, JObject? gLayer, FileEntry region)
    {
        if (n.Children == null)
        {
            if (n.Origin == Origin.Overridden && !n.SameAsInherited)
                Add(gpath, new RegionOverride(region.Path, region.Name, n.Value, false, n.Inherited));
            else if (n.Origin == Origin.None)
                Add(gpath, new RegionOverride(region.Path, region.Name, null, true, n.Inherited));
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
            Walk(c, gpath + "/" + key, gLayer, region);
        }
    }
}
