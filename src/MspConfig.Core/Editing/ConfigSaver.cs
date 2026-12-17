using MspConfig.Core.Documents;
using MspConfig.Core.Json;
using MspConfig.Core.Merge;
using MspConfig.Core.Shape;
using MspConfig.Core.Store;

namespace MspConfig.Core.Editing;

public enum SaveStatus { Saved, Blocked, Conflict, Failed, VerificationFailed }

/// <summary>What a save did. RemovedPaths: overrides that now equal the generic and were taken out of the file.</summary>
public sealed record SaveResult(SaveStatus Status, string Message, IReadOnlyList<string> RemovedPaths, IReadOnlyList<Issue> Blocking)
{
    public bool Ok => Status == SaveStatus.Saved;
}

/// <summary>The save of one region (design 8.1): checks, pruning, metadata, atomic write, verification by re-reading.</summary>
public static class ConfigSaver
{
    /// <summary>Written to metadata.editor_version on save (the image version, from the server); null keeps what the file has.</summary>
    public static string? EditorVersion { get; set; }

    /// <summary>The overrides that equal the generic (or null where the generic has nothing): what the save removes.</summary>
    public static IReadOnlyList<string[]> PrunePlan(EditSession s)
    {
        if (s.IsGeneric || s.Opened.Pool is not { } pool) return new List<string[]>(); // a generic has no pool: nothing equals it
        var plan = PrunePlan(s.Opened.View).ToList();
        // a whole unit (x-as-whole) that equals the generic's is removed in one piece
        foreach (var unit in WholeUnits.EqualToGeneric(s.Document, pool, s.Opened.Final)) plan.Add(unit.Split('/'));
        return plan;
    }

    /// <summary>The same for the labelled view of a region.</summary>
    internal static IReadOnlyList<string[]> PrunePlan(ViewNode? view)
    {
        var plan = new List<string[]>();
        void Walk(ViewNode n, List<string> path)
        {
            foreach (var c in n.Children ?? new())
            {
                path.Add(c.Key);
                var steps = path.ToArray();
                var prunable = !EditSession.IsAlwaysRegion(steps) && !(steps[0] == "metadata") && IsDocumentPath(steps);
                if (prunable && c.Origin == Origin.Overridden && c.SameAsInherited) plan.Add(steps);
                else if (prunable && c.Origin == Origin.None && c.Inherited == null) plan.Add(steps);
                else if (c.Children != null) Walk(c, path);
                path.RemoveAt(path.Count - 1);
            }
        }
        if (view != null) Walk(view, new List<string>());
        return plan;
    }

    // items of lists are never removed, and layer entries are only walked through (the view path equals the document path)
    private static bool IsDocumentPath(string[] steps)
    {
        for (var i = 0; i < steps.Length; i++)
        {
            var layerIndex = i == 2 && steps[0] == "datamodel" && steps[1] == "meta";
            if (!layerIndex && int.TryParse(steps[i], out _)) return false;
            if (steps[i] == "layer_info_properties" || steps[i] == "restrictions") return false;
        }
        return true;
    }

    public static async Task<SaveResult> SaveAsync(EditSession s, ConfigSet set, bool overwrite = false,
        DateTime? now = null, CancellationToken ct = default, ImpactReport? impact = null, bool prune = true)
    {
        var none = Array.Empty<string>();
        var errors = s.Opened.Issues.Where(i => i.Severity == IssueSeverity.Error).ToList();
        if (errors.Count > 0)
            return new SaveResult(SaveStatus.Blocked, $"{errors.Count} error(s) must be fixed before saving.", none, errors);

        var store = set.Store;
        long? expected = overwrite ? null : s.Entry.LastModified;
        if (expected != null && await store.GetLastModifiedAsync(s.Entry.Path, ct) != expected)
            return new SaveResult(SaveStatus.Conflict, "The file changed on disk since it was opened.", none, Array.Empty<Issue>());

        // a generic: no region may get a merge error from the change
        if (s.IsGeneric)
        {
            impact ??= await ImpactChecker.CheckAsync(set, s.Entry, s.OriginalDocument, s.Document, null, ct);
            if (impact.Blocks)
            {
                var bad = impact.Regions.Where(r => r.Error != null).ToList();
                return new SaveResult(SaveStatus.Blocked, $"{bad.Count} region(s) could not be merged with this change.", none,
                    bad.Select(r => new Issue(IssueSeverity.Error, "region_merge", r.Region.Path, r.Error!)).ToList());
            }
        }

        // regions that keep a whole value (layer_type) get its complete current value first: no region changes meanwhile
        var keptCount = 0;
        if (s.IsGeneric && impact != null)
            foreach (var region in impact.Regions)
                foreach (var change in (region.Changes ?? Array.Empty<ImpactChange>()).Where(c => c.IsKept))
                {
                    var value = JsonReader.Parse("{\"v\":" + change.Old + "}").Root.Get("v")!;
                    var kept = await RegionQuickEdit.KeepAsync(set, region.Region.Path, change.RegionPath, value, ct);
                    if (!kept.Ok)
                        return new SaveResult(SaveStatus.Failed, $"{region.Region.Name}.json could not keep {change.RegionPath}: {kept.Message}", none,
                            kept.Blocking ?? Array.Empty<Issue>());
                    keptCount++;
                }

        // the values that moved to the generic leave the file
        var removed = new List<string>();
        var plan = prune ? PrunePlan(s) : Array.Empty<string[]>();
        if (plan.Count > 0)
        {
            removed.AddRange(plan.Select(p => string.Join("/", p)));
            var cmd = new CommandBuilder(s.Document, s.Pool).RemoveMany(plan, $"Remove {plan.Count} value(s) equal to the generic");
            if (cmd != null) s.Push(cmd);
        }

        MetadataStamper.Stamp(s.Document, now ?? DateTime.Now, EditorVersion);
        var bytes = new System.Text.UTF8Encoding(false).GetBytes(JsonWriter.Pretty(s.Document));
        var written = await store.WriteAtomicAsync(s.Entry.Path, bytes, expected, ct);
        if (written.Status == WriteStatus.Conflict)
            return new SaveResult(SaveStatus.Conflict, "The file changed on disk since it was opened.", removed, Array.Empty<Issue>());
        if (!written.Ok)
            return new SaveResult(SaveStatus.Failed, written.Message ?? "The file could not be written.", removed, Array.Empty<Issue>());

        // read it back and compare with what is in memory
        try
        {
            var back = JsonReader.Parse(await store.ReadAsync(s.Entry.Path, ct)).Root;
            if (!JEquality.Same(back, s.Document))
                return new SaveResult(SaveStatus.VerificationFailed, "The saved file differs from the edited config.", removed, Array.Empty<Issue>());
        }
        catch (Exception e) when (e is JsonParseException or System.Text.DecoderFallbackException)
        {
            return new SaveResult(SaveStatus.VerificationFailed, "The saved file cannot be read back: " + e.Message, removed, Array.Empty<Issue>());
        }

        s.Entry.LastModified = written.LastModified;
        s.Entry.Size = bytes.Length;
        s.MarkSaved();
        s.Refresh(); // the metadata was stamped on the document: the view shows it too
        if (s.IsGeneric)
            return new SaveResult(SaveStatus.Saved, (impact is { Regions.Count: > 0 } i ? $"Saved. {i.Affected} of {i.Regions.Count} region(s) change." : "Saved.")
                + (keptCount > 0 ? $" {keptCount} region value(s) were kept." : ""), removed, Array.Empty<Issue>());
        return new SaveResult(SaveStatus.Saved, removed.Count == 0 ? "Saved." : $"Saved. {removed.Count} value(s) now equal to the generic were removed from the file.", removed, Array.Empty<Issue>());
    }
}
