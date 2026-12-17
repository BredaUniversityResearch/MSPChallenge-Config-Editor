using MspConfig.Core.Documents;
using MspConfig.Core.Json;
using MspConfig.Core.Merge;

namespace MspConfig.Core.Editing;

/// <summary>
/// What a generic edit does to one region of the open folder. Changed: values of the final config that differ;
/// Paths: the first few of them; NewIssues: merge warnings that the region did not have before; Error: the region
/// can no longer be merged (blocks the save); Note: why the region was not compared.
/// </summary>
public sealed record RegionImpact(
    FileEntry Region, int Changed, IReadOnlyList<string> Paths, IReadOnlyList<string> NewIssues, string? Error, string? Note = null,
    IReadOnlyList<ImpactChange>? Changes = null)
{
    public bool Differs => Changed > 0 || NewIssues.Count > 0 || Error != null;
}

/// <summary>One value of a region that changes: GenericPath is where it sits in the generic (null when it cannot be told).</summary>
public sealed record ImpactChange(string? GenericPath, string RegionPath, string Old, string New, string? Note = null)
{
    /// <summary>Note of a whole value that the region keeps: its complete current value is written to the region file when the generic is saved.</summary>
    public const string KeptNote = "Kept: before is what the region file holds now, after is the complete value written to it when the generic is saved.";

    public bool IsKept => Note == KeptNote;
}

/// <summary>The same change in several regions: the field of the generic, and what it was and becomes.</summary>
public sealed record ImpactGroup(string? GenericPath, string Old, string New, IReadOnlyList<string> Regions);

/// <summary>
/// The impact of a generic edit on the regions of the folder. ChildGenerics: generics below it, not compared.
/// GenericChanges: what the edit changed in the generic itself.
/// </summary>
public sealed record ImpactReport(IReadOnlyList<RegionImpact> Regions, int ChildGenerics, IReadOnlyList<ImpactChange>? GenericChanges = null)
{
    public bool Blocks => Regions.Any(r => r.Error != null);
    public int Affected => Regions.Count(r => r.Differs);

    /// <summary>The value changes, the same change of a field in several regions together.</summary>
    public IReadOnlyList<ImpactGroup> Groups => Regions
        .SelectMany(r => (r.Changes ?? Array.Empty<ImpactChange>()).Select(c => (Region: r.Region.Name, Change: c)))
        .GroupBy(x => (Path: x.Change.GenericPath ?? x.Change.RegionPath, Generic: x.Change.GenericPath != null, x.Change.Old, x.Change.New))
        .Select(g => new ImpactGroup(g.Key.Generic ? g.Key.Path : null, g.Key.Old, g.Key.New,
            g.Select(x => x.Region).Distinct().OrderBy(n => n, StringComparer.Ordinal).ToList())
            )
        .OrderBy(g => g.GenericPath ?? "~", StringComparer.Ordinal)
        .ToList();
}

/// <summary>Impact check before a generic is saved (design 7A, R-PARENT-3): merges every region with the old and the new generic.</summary>
public static class ImpactChecker
{
    public const int MaxPaths = 5;
    public const int MaxChanges = 400;

    /// <summary>The value as text for a before/after table: a longer object or list indented, a scalar compact.</summary>
    private static string Text(JNode? v)
    {
        if (v == null) return "(not set)";
        var compact = JsonWriter.Compact(v);
        return v is JObject or JArray && compact.Length > 60 ? JsonWriter.Indented(v) : compact;
    }

    /// <summary>
    /// The changed paths with every path inside a value that the schema marks "x-as-whole" folded into that value's path:
    /// the unit is compared as one.
    /// </summary>
    private static List<string> Folded(List<string> paths)
    {
        var schema = ConfigOpener.Schema;
        return schema == null ? paths : paths.Select(p => schema.WholeUnit(p) ?? p).Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>What an edit changed in the generic itself (the same fold into whole units).</summary>
    private static List<ImpactChange> GenericDiff(JObject before, JObject after)
    {
        var changed = new List<string>();
        EditSession.Diff(before, after, "", changed);
        return Folded(changed).Take(MaxChanges).Select(p => new ImpactChange(p, p, Text(At(before, p)), Text(At(after, p)))).ToList();
    }

    internal static JNode? At(JNode? root, string path)
    {
        var cur = root;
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

    private static string? LayerKey(JNode? layer) =>
        layer is JObject o && o.Get("msp_config_generic_name") is { } k and not JNull ? Php.Str(k) : null;

    /// <summary>The old and new value of a changed path of a region, and where the field sits in the generic.</summary>
    private static ImpactChange Describe(string path, JObject oldFinal, JObject newFinal, JObject generic, JObject regionDoc)
    {
        return new ImpactChange(GenericPath(path, newFinal, oldFinal, generic, regionDoc), path, Text(At(oldFinal, path)), Text(At(newFinal, path)));
    }

    // datamodel/meta/<region layer>/... becomes datamodel/meta/<generic layer>/... (layers and properties matched by name)
    internal static string? GenericPath(string path, JObject newFinal, JObject oldFinal, JObject generic, JObject regionDoc)
    {
        var parts = path.Split('/');
        if (parts.Length < 3 || parts[0] != "datamodel" || parts[1] != "meta") return path.StartsWith("datamodel/meta", StringComparison.Ordinal) ? null : path;
        if (!int.TryParse(parts[2], out var j)) return null;
        // the layers of the final config are in the order of the region file, which names the generic layer
        var final = At(newFinal, "datamodel/meta/" + j) ?? At(oldFinal, "datamodel/meta/" + j);
        var key = (At(regionDoc, "datamodel/meta/" + j) as JObject)?.Get("msp_config_generic_name") is { } gk0 and not JNull ? Php.Str(gk0) : null;
        var gmeta = generic.GetObject("datamodel")?.GetArray("meta")?.Items;
        if (key == null || gmeta == null) return null;
        var gi = gmeta.FindIndex(l => LayerKey(l) == key);
        if (gi < 0) return null;
        parts[2] = gi.ToString();
        if (parts.Length > 4 && parts[3] == "layer_info_properties" && int.TryParse(parts[4], out var k))
        {
            var name = LayerReferences.PropertyName((At(final, "layer_info_properties") as JArray)?.Items.ElementAtOrDefault(k));
            var gprops = (gmeta[gi] as JObject)?.GetArray("layer_info_properties")?.Items;
            var gk = gprops?.FindIndex(x => LayerReferences.PropertyName(x) == name) ?? -1;
            if (gk < 0) return null;
            parts[4] = gk.ToString();
        }
        return string.Join("/", parts);
    }

    public static async Task<ImpactReport> CheckAsync(ConfigSet set, FileEntry generic, JObject before, JObject after,
        IProgress<(int Done, int Total)>? progress = null, CancellationToken ct = default)
    {
        var users = set.UsedBy(generic.Name);
        var regions = users.Where(e => e.Kind == ConfigKind.Region).ToList();
        var result = new List<RegionImpact>();
        foreach (var region in regions)
        {
            ct.ThrowIfCancellationRequested();
            result.Add(await CheckRegionAsync(set, region, generic.Path, before, after, ct));
            progress?.Report((result.Count, regions.Count));
            await Task.Yield(); // in the browser the page is drawn between two regions
        }
        return new ImpactReport(result, users.Count - regions.Count, GenericDiff(before, after));
    }

    private static async Task<RegionImpact> CheckRegionAsync(ConfigSet set, FileEntry region, string genericPath,
        JObject before, JObject after, CancellationToken ct)
    {
        var none = Array.Empty<string>();
        JObject doc;
        IParentSource source;
        try { (doc, source) = await set.LoadWithParentsAsync(region.Path, ct); }
        catch (Exception e) when (e is ParentProblemException or JsonParseException)
        {
            return new RegionImpact(region, 0, none, none, null, "Not compared: " + e.Message);
        }

        var (oldFinal, oldWarn, oldErr, oldPool) = Merged(source, doc, region.Path, genericPath, before);
        var (newFinal, newWarn, newErr, newPool) = Merged(source, doc, region.Path, genericPath, after);
        if (newFinal == null)
            return oldFinal == null
                ? new RegionImpact(region, 0, none, none, null, "Not compared: it cannot be merged now either (" + oldErr + ")")
                : new RegionImpact(region, 0, none, none, newErr);

        var issues = newWarn.Except(oldWarn, StringComparer.Ordinal).ToList();
        if (oldFinal == null) return new RegionImpact(region, 0, none, issues, null, "It could not be merged before: " + oldErr);
        var changed = new List<string>();
        EditSession.Diff(oldFinal, newFinal, "", changed);
        changed = Folded(changed);
        // a whole value (layer_type) that the region has its own part of keeps what it has: it is written to the region on save
        var kept = KeptUnits(changed, doc, oldFinal, source, region.Path, genericPath, after);
        var changes = changed.Where(p => !kept.Contains(p)).Take(MaxChanges).Select(p => Describe(p, oldFinal, newFinal, after, doc)).ToList();
        changes.AddRange(kept.Select(p => new ImpactChange(GenericPath(p, newFinal, oldFinal, after, doc), p, Text(At(doc, p)), Text(At(oldFinal, p)),
            ImpactChange.KeptNote)));
        // values of the region that now equal the generic: the region save removes them (no change of the final config)
        var stripped = Stripped(doc, oldFinal, newFinal, oldPool!, newPool!, after);
        changes.AddRange(stripped);
        return new RegionImpact(region, changed.Count + stripped.Count, changed.Take(MaxPaths).ToList(), issues, null, null, changes);
    }

    private static (JObject? Final, List<string> Warnings, string? Error, JObject? Pool) Merged(
        IParentSource source, JObject doc, string regionPath, string genericPath, JObject generic)
    {
        var warnings = new List<string>();
        try
        {
            var pool = ParentChain.PoolOf(new Replacing(source, genericPath, generic), doc, regionPath);
            return (RegionMerger.Merge(pool, doc, warnings), warnings, null, pool);
        }
        catch (Exception e) when (e is MergeException or ParentProblemException) { return (null, warnings, e.Message, null); }
    }

    /// <summary>
    /// The changed whole units (x-as-whole) of which the region document has a part itself, and that stay what they were when
    /// the region document holds the complete current value: checked by merging that document with the edited generic.
    /// </summary>
    private static List<string> KeptUnits(List<string> changed, JObject doc, JObject oldFinal, IParentSource source,
        string regionPath, string genericPath, JObject after)
    {
        var kept = new List<string>();
        foreach (var p in changed)
        {
            if (ConfigOpener.Schema?.IsWhole(p) != true || At(doc, p) == null || At(oldFinal, p) is not { } current) continue;
            var copy = (JObject)doc.DeepClone();
            if (!WholeUnits.Replace(copy, p, current.DeepClone())) continue;
            var (final, _, _, _) = Merged(source, copy, regionPath, genericPath, after);
            if (final != null && JEquality.Same(At(final, p), current)) kept.Add(p);
        }
        return kept;
    }

    /// <summary>
    /// The region's own values that the edit makes equal to the generic's (or that the generic no longer has, for a null):
    /// the save of the region removes them, so they are shown as a change to nothing. A whole unit (x-as-whole) counts when
    /// all of it equals the generic's.
    /// </summary>
    private static List<ImpactChange> Stripped(JObject doc, JObject oldFinal, JObject newFinal, JObject oldPool, JObject newPool, JObject generic)
    {
        var rows = new List<ImpactChange>();
        var wasEqual = WholeUnits.EqualToGeneric(doc, oldPool, oldFinal).ToHashSet(StringComparer.Ordinal);
        foreach (var unit in WholeUnits.EqualToGeneric(doc, newPool, newFinal))
            if (!wasEqual.Contains(unit))
                rows.Add(new ImpactChange(GenericPath(unit, newFinal, oldFinal, generic, doc), unit, Text(At(oldFinal, unit)), ""));

        var before = ConfigSaver.PrunePlan(ProvenanceBuilder.Build(oldPool, doc, oldFinal)).Select(p => string.Join("/", p)).ToHashSet(StringComparer.Ordinal);
        foreach (var steps in ConfigSaver.PrunePlan(ProvenanceBuilder.Build(newPool, doc, newFinal)))
        {
            var path = string.Join("/", steps);
            if (before.Contains(path) || ConfigOpener.Schema?.WholeUnit(path) != null) continue; // a unit is judged as a whole above
            rows.Add(new ImpactChange(GenericPath(path, newFinal, oldFinal, generic, doc), path, Text(At(doc, path)), ""));
        }
        return rows;
    }

    /// <summary>A parent source that serves another document for one file.</summary>
    private sealed class Replacing(IParentSource inner, string path, JObject doc) : IParentSource
    {
        public IReadOnlyList<string> PathsOf(string name) => inner.PathsOf(name);
        public JObject Load(string p) => p == path ? doc : inner.Load(p);
    }
}
