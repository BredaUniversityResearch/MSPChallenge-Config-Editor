using MspConfig.Core.Json;

namespace MspConfig.Core.Documents;

/// <summary>A region of the snapshot; the values refer to it by position.</summary>
public sealed record SnapRegion(string Path, string Name);

/// <summary>
/// One region's value at a path. Same: it equals the saved generic's value there (not sent again); Json: the value
/// otherwise (null for a region that switches the value off). View: where it sits in the region's own view.
/// </summary>
public sealed record SnapValue(int Region, RegionValueKind Kind, bool Same, string? Json, string? View);

public sealed record SnapPath(string Path, List<SnapValue> Values);

/// <summary>
/// What an <see cref="OverrideIndex"/> shows to the editor, without the merged config of every region: the overrides
/// (At) and the values per path that the region columns list (Fields), values equal to the generic left out.
/// </summary>
public sealed record OverrideSnapshot(
    List<SnapRegion> Regions, List<SnapPath> At, List<SnapPath> Fields, int RegionsChecked, int RegionsRebuilt);

public sealed partial class OverrideIndex
{
    // paths above the layers (datamodel, datamodel/meta) are never listed per region
    private const int MinFieldDepth = 3;

    /// <summary>
    /// The snapshot against the saved generic. Fields holds the values of every overridden path and of its parents from
    /// MinFieldDepth on (a whole unit such as layer_type is one of them).
    /// </summary>
    public OverrideSnapshot ToSnapshot(JObject savedGeneric)
    {
        var regions = _regions.OrderBy(r => r.Entry.Path, StringComparer.Ordinal).ToList();
        var position = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < regions.Count; i++) position[regions[i].Entry.Path] = i;

        SnapValue Pack(string path, RegionValue v)
        {
            var same = v.Value != null && v.Kind != RegionValueKind.Null && Navigate(savedGeneric, path) is { } g
                && JsonWriter.Compact(g) == JsonWriter.Compact(v.Value);
            return new SnapValue(position[v.RegionPath], v.Kind, same, same || v.Value == null ? null : JsonWriter.Compact(v.Value), v.ViewPath);
        }

        var at = _at.OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => new SnapPath(kv.Key, kv.Value.Select(v => Pack(kv.Key, v)).ToList())).ToList();
        var wanted = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var key in _at.Keys)
        {
            var parts = key.Split('/');
            for (var n = Math.Min(MinFieldDepth, parts.Length); n <= parts.Length; n++) wanted.Add(string.Join("/", parts.Take(n)));
        }
        var fields = new List<SnapPath>();
        foreach (var path in wanted)
            if (ValuesAt(path) is { Count: > 0 } values) fields.Add(new SnapPath(path, values.Select(v => Pack(path, v)).ToList()));
        return new OverrideSnapshot(regions.Select(r => new SnapRegion(r.Entry.Path, r.Entry.Name)).ToList(), at, fields,
            RegionsChecked, RegionsRebuilt);
    }

    /// <summary>An index that answers from a snapshot. <paramref name="savedGeneric"/> is the same document it was made against.</summary>
    public static OverrideIndex FromSnapshot(OverrideSnapshot s, JObject savedGeneric)
    {
        var index = new OverrideIndex { _fields = new(StringComparer.Ordinal), RegionsChecked = s.RegionsChecked, RegionsRebuilt = s.RegionsRebuilt };

        RegionValue Unpack(string path, SnapValue v)
        {
            var region = s.Regions[v.Region];
            JNode? value = v.Same ? Navigate(savedGeneric, path) : v.Json == null ? null : JsonReader.Parse("{\"v\":" + v.Json + "}").Root.Get("v");
            return new RegionValue(region.Path, region.Name, value, v.Kind, v.View);
        }

        foreach (var p in s.At)
            foreach (var v in p.Values) index.Link(p.Path, Unpack(p.Path, v));
        foreach (var p in s.Fields) index._fields[p.Path] = p.Values.Select(v => Unpack(p.Path, v)).ToList();
        return index;
    }
}
