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
    FileEntry Region, int Changed, IReadOnlyList<string> Paths, IReadOnlyList<string> NewIssues, string? Error, string? Note = null)
{
    public bool Differs => Changed > 0 || NewIssues.Count > 0 || Error != null;
}

/// <summary>The impact of a generic edit on the regions of the folder. ChildGenerics: generics below it, not compared.</summary>
public sealed record ImpactReport(IReadOnlyList<RegionImpact> Regions, int ChildGenerics)
{
    public bool Blocks => Regions.Any(r => r.Error != null);
    public int Affected => Regions.Count(r => r.Differs);
}

/// <summary>Impact check before a generic is saved (design 7A, R-PARENT-3): merges every region with the old and the new generic.</summary>
public static class ImpactChecker
{
    public const int MaxPaths = 5;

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
        }
        return new ImpactReport(result, users.Count - regions.Count);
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

        var (oldFinal, oldWarn, oldErr) = Merged(source, doc, region.Path, genericPath, before);
        var (newFinal, newWarn, newErr) = Merged(source, doc, region.Path, genericPath, after);
        if (newFinal == null)
            return oldFinal == null
                ? new RegionImpact(region, 0, none, none, null, "Not compared: it cannot be merged now either (" + oldErr + ")")
                : new RegionImpact(region, 0, none, none, newErr);

        var issues = newWarn.Except(oldWarn, StringComparer.Ordinal).ToList();
        if (oldFinal == null) return new RegionImpact(region, 0, none, issues, null, "It could not be merged before: " + oldErr);
        var changed = new List<string>();
        EditSession.Diff(oldFinal, newFinal, "", changed);
        return new RegionImpact(region, changed.Count, changed.Take(MaxPaths).ToList(), issues, null);
    }

    private static (JObject? Final, List<string> Warnings, string? Error) Merged(
        IParentSource source, JObject doc, string regionPath, string genericPath, JObject generic)
    {
        var warnings = new List<string>();
        try
        {
            var pool = ParentChain.PoolOf(new Replacing(source, genericPath, generic), doc, regionPath);
            return (RegionMerger.Merge(pool, doc, warnings), warnings, null);
        }
        catch (Exception e) when (e is MergeException or ParentProblemException) { return (null, warnings, e.Message); }
    }

    /// <summary>A parent source that serves another document for one file.</summary>
    private sealed class Replacing(IParentSource inner, string path, JObject doc) : IParentSource
    {
        public IReadOnlyList<string> PathsOf(string name) => inner.PathsOf(name);
        public JObject Load(string p) => p == path ? doc : inner.Load(p);
    }
}
