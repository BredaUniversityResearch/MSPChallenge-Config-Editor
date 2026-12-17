using MspConfig.Core.Documents;
using MspConfig.Core.Json;
using MspConfig.Core.Merge;

namespace MspConfig.Core.Editing;

/// <summary>What Undo needs to take a saved quick edit back: the change itself and the file's stamp right after our write.</summary>
public sealed record QuickUndo(string RegionPath, string RegionName, string ViewPath, EditCommand Command, long LastModified);

public sealed record QuickEditResult(bool Ok, string Message, QuickUndo? Undo = null, IReadOnlyList<Issue>? Blocking = null);

/// <summary>
/// Changes one value of a region file and saves it at once (used from the generic's "Region values" column).
/// Only that value is touched: no pruning of other values. The usual checks apply: errors block, the file must not
/// have changed on disk, and the written file is read back.
/// </summary>
public static class RegionQuickEdit
{
    /// <summary>
    /// Sets the value at a view path of the region; without a value the region's own value is removed (reset), with
    /// <paramref name="whole"/> also when it is an object or a list.
    /// </summary>
    public static async Task<QuickEditResult> SetAsync(ConfigSet set, string regionPath, string viewPath, JNode? value, CancellationToken ct = default,
        bool whole = false)
    {
        var session = await OpenSessionAsync(set, regionPath, ct);
        if (session.Error != null) return new QuickEditResult(false, session.Error);
        var s = session.Session!;
        var r = value != null ? s.Set(viewPath, value) : whole ? s.ResetWhole(viewPath) : s.Reset(viewPath);
        if (!r.Ok) return new QuickEditResult(false, r.Error ?? "The value cannot be changed.");
        if (!s.Dirty || s.LastCommand is not { } cmd) return new QuickEditResult(true, "Nothing changed.");
        var saved = await Save(set, s, ct);
        if (!saved.Ok) return saved;
        return new QuickEditResult(true, $"Saved to {s.Entry.Name}.json.",
            new QuickUndo(regionPath, s.Entry.Name, viewPath, Copy(cmd), s.Entry.LastModified));
    }

    /// <summary>Writes a complete whole value (x-as-whole) into the region file, so that the region keeps it whatever the generic has.</summary>
    public static async Task<QuickEditResult> KeepAsync(ConfigSet set, string regionPath, string unitPath, JNode value, CancellationToken ct = default)
    {
        var session = await OpenSessionAsync(set, regionPath, ct);
        if (session.Error != null) return new QuickEditResult(false, session.Error);
        var s = session.Session!;
        var r = s.SetWhole(unitPath, value);
        if (!r.Ok) return new QuickEditResult(false, r.Error ?? "The value cannot be written.");
        if (!s.Dirty) return new QuickEditResult(true, "Nothing changed.");
        return await Save(set, s, ct);
    }

    /// <summary>Takes a quick edit back, as long as the file is still the one we wrote.</summary>
    public static async Task<QuickEditResult> UndoAsync(ConfigSet set, QuickUndo undo, CancellationToken ct = default)
    {
        if (set.Find(undo.RegionPath) == null) return new QuickEditResult(false, "The file is no longer in the folder.");
        if (await set.Store.GetLastModifiedAsync(undo.RegionPath, ct) != undo.LastModified)
            return new QuickEditResult(false, $"{undo.RegionName}.json changed after it was saved here: it cannot be undone.");
        var session = await OpenSessionAsync(set, undo.RegionPath, ct);
        if (session.Error != null) return new QuickEditResult(false, session.Error);
        var s = session.Session!;
        try { s.ApplyInverseOf(Copy(undo.Command)); }
        catch (InvalidOperationException e) { return new QuickEditResult(false, "The change cannot be taken back: " + e.Message); }
        var saved = await Save(set, s, ct);
        return saved.Ok ? new QuickEditResult(true, $"Restored the previous value in {s.Entry.Name}.json.") : saved;
    }

    private static async Task<(EditSession? Session, string? Error)> OpenSessionAsync(ConfigSet set, string path, CancellationToken ct)
    {
        if (set.Find(path) is not { } entry) return (null, "The file is no longer in the folder.");
        var opened = await ConfigOpener.OpenAsync(set, entry, ct);
        var s = EditSession.Open(opened);
        if (s != null) return (s, null);
        var why = opened.Issues.FirstOrDefault(i => i.Severity == IssueSeverity.Error)?.Message ?? "it has no edit session";
        return (null, $"{entry.Name}.json cannot be edited: {why}");
    }

    private static async Task<QuickEditResult> Save(ConfigSet set, EditSession s, CancellationToken ct)
    {
        var r = await ConfigSaver.SaveAsync(s, set, ct: ct, prune: false);
        return r.Ok ? new QuickEditResult(true, r.Message) : new QuickEditResult(false, $"{r.Status}: {r.Message}", null, r.Blocking);
    }

    // the nodes of the recorded ops belong to the session that made them: keep our own copies
    private static EditCommand Copy(EditCommand c) =>
        new(c.Label, c.Path, c.Ops.Select(o => o with { Old = o.Old?.DeepClone(), New = o.New?.DeepClone() }).ToList());
}
