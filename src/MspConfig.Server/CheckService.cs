using System.Collections.Concurrent;
using MspConfig.Core.Documents;
using MspConfig.Core.Editing;
using MspConfig.Core.Json;
using MspConfig.Core.Merge;
using MspConfig.Core.Schema;

namespace MspConfig.Server;

/// <summary>
/// The checks of the regions of a generic (overrides, impact of an edit), done next to the folder: one snapshot of each root that is brought up to date
/// with the disk on every call, and the last index per generic, so a later check reads only the regions that changed.
/// One check at a time per root.
/// </summary>
public sealed class CheckService(RootRegistry roots, SchemaSource schema, ILogger<CheckService> log)
{
    private sealed class RootState
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public ConfigSet? Set { get; set; }
        public Dictionary<string, OverrideIndex> Cache { get; } = new(StringComparer.Ordinal);
    }

    private readonly ConcurrentDictionary<string, RootState> _roots = new(StringComparer.Ordinal);
    private string? _schemaTag;

    /// <summary>The snapshot for a generic of the root; null when the root or the generic does not exist.</summary>
    public async Task<OverrideSnapshot?> SnapshotAsync(string rootId, string genericPath, CancellationToken ct)
    {
        if (roots.Open(rootId) is not { } root) return null;
        var state = _roots.GetOrAdd(rootId, _ => new RootState());
        await state.Gate.WaitAsync(ct);
        try
        {
            var time = System.Diagnostics.Stopwatch.StartNew();
            await UseSchemaAsync(ct);
            await RefreshAsync(state, root.Store, ct);
            var set = state.Set!;
            if (set.Find(genericPath) is not { Kind: ConfigKind.Generic } entry) return null;
            var opened = await ConfigOpener.OpenAsync(set, entry, ct, validate: false);
            state.Cache.TryGetValue(genericPath, out var previous);
            var index = await OverrideIndex.BuildAsync(set, entry, opened.Document, null, ct, previous);
            state.Cache[genericPath] = index;
            var snapshot = index.ToSnapshot(opened.Document);
            log.LogInformation("Override check of {Path} in {Root}: {Checked} regions ({Rebuilt} read) in {Ms} ms",
                genericPath, rootId, index.RegionsChecked, index.RegionsRebuilt, time.ElapsedMilliseconds);
            return snapshot;
        }
        finally { state.Gate.Release(); }
    }

    /// <summary>The classification of every file of the root; null when the root does not exist.</summary>
    public async Task<IReadOnlyList<FileClass>?> ClassesAsync(string rootId, CancellationToken ct)
    {
        if (roots.Open(rootId) is not { } root) return null;
        var state = _roots.GetOrAdd(rootId, _ => new RootState());
        await state.Gate.WaitAsync(ct);
        try
        {
            await RefreshAsync(state, root.Store, ct);
            return state.Set!.Classes();
        }
        finally { state.Gate.Release(); }
    }

    /// <summary>What saving <paramref name="afterJson"/> as the generic would do to its regions; null when the generic is unknown.</summary>
    public async Task<ImpactReportDto?> ImpactAsync(string rootId, string genericPath, string afterJson, CancellationToken ct)
    {
        if (roots.Open(rootId) is not { } root) return null;
        var after = JsonReader.Parse(afterJson).Root;
        var state = _roots.GetOrAdd(rootId, _ => new RootState());
        await state.Gate.WaitAsync(ct);
        try
        {
            var time = System.Diagnostics.Stopwatch.StartNew();
            await UseSchemaAsync(ct);
            await RefreshAsync(state, root.Store, ct);
            var set = state.Set!;
            if (set.Find(genericPath) is not { Kind: ConfigKind.Generic } entry) return null;
            var before = (await ConfigOpener.OpenAsync(set, entry, ct, validate: false)).Document;
            var report = await ImpactChecker.CheckAsync(set, entry, before, after, null, ct);
            log.LogInformation("Impact check of {Path} in {Root}: {Regions} regions in {Ms} ms", genericPath, rootId, report.Regions.Count, time.ElapsedMilliseconds);
            return ImpactReportDto.From(report);
        }
        finally { state.Gate.Release(); }
    }

    private static async Task RefreshAsync(RootState state, Core.Store.IConfigStore store, CancellationToken ct)
    {
        if (state.Set == null)
        {
            state.Set = new ConfigSet(store);
            await state.Set.ScanAsync(ct);
        }
        else
        {
            var changes = await state.Set.DetectChangesAsync(ct);
            if (changes.Any) state.Set.ApplyChanges(changes);
        }
        await state.Set.ClassifyAllAsync(null, ct);
    }

    // the editor's rules (which values are one unit) come from the same schema the client is served
    private async Task UseSchemaAsync(CancellationToken ct)
    {
        var doc = await schema.GetAsync(ct);
        if (doc.ETag == _schemaTag && ConfigOpener.Schema != null) return;
        ConfigOpener.Schema = FieldSchema.Parse(doc.Json);
        _schemaTag = doc.ETag;
    }
}
