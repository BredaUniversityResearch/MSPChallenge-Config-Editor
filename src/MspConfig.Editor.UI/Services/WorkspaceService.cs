using System.Diagnostics;
using MspConfig.Core.Json;
using MspConfig.Core.Merge;
using MspConfig.Core.Documents;
using MspConfig.Core.Store;
using MspConfig.Core.Editing;

namespace MspConfig.Editor.UI.Services;

/// <summary>One open root: its store, the scanned set and the state of the background classification.</summary>
public sealed class Workspace(IConfigStore store, string label)
{
    public IConfigStore Store { get; } = store;
    public ConfigSet Set { get; } = new(store);
    public string Label { get; } = label;
    /// <summary>The override index per generic file path; later builds only read the regions that changed.</summary>
    public Dictionary<string, OverrideIndex> OverrideCache { get; } = new(StringComparer.Ordinal);
    /// <summary>Checks that are still running, per generic file path.</summary>
    public Dictionary<string, Task<OverrideIndex>> OverrideBuilds { get; } = new(StringComparer.Ordinal);
    public TreeNode? Tree { get; internal set; }
    /// <summary>Files that differ on disk from what is listed (found when the browser tab got the focus again).</summary>
    public DiskChanges? Disk { get; internal set; }
    /// <summary>Completes when every file is classified.</summary>
    public Task Classifying { get; internal set; } = Task.CompletedTask;
    public bool Scanning { get; internal set; } = true;
    public int Done { get; internal set; }
    public int Total { get; internal set; }
    public string? Error { get; internal set; }
    /// <summary>Load timers (can be removed again): the listing, and the whole classification.</summary>
    public TimeSpan? ListedIn { get; internal set; }
    public TimeSpan? ClassifiedIn { get; internal set; }
    internal Stopwatch Clock { get; } = Stopwatch.StartNew();
    internal CancellationTokenSource Cancel { get; } = new();
}

/// <summary>The open roots, the selection, and the scan: list first, classify in the background without blocking.</summary>
public sealed class WorkspaceService
{
    private readonly List<Workspace> _all = new();
    private readonly HashSet<string> _collapsed = new(StringComparer.Ordinal);

    public IReadOnlyList<Workspace> Workspaces => _all;
    public Workspace? SelectedWorkspace { get; private set; }
    public FileEntry? SelectedFile { get; private set; }
    public event Action? Changed;

    /// <summary>The selected file opened read only (null until it is opened, or for files that cannot be opened).</summary>
    public OpenedConfig? Current => Edit?.Opened ?? _current;
    private OpenedConfig? _current;
    /// <summary>The edit session of the open region (null when the file cannot be edited).</summary>
    public EditSession? Edit { get; private set; }
    /// <summary>The text of the last "Copy value" (paste works inside the app even when the browser blocks the clipboard).</summary>
    public string? Clipboard { get; set; }
    /// <summary>The list item that is being dragged: the list path and the item index.</summary>
    public (string List, int Index)? Drag { get; set; }
    public bool Dirty => Edit?.Dirty == true;
    /// <summary>Why the open config cannot be edited (null when it can).</summary>
    public string? ReadOnlyWhy => ReadOnlyReason.For(Current, Edit != null, SelectedWorkspace?.Store.Capabilities.CanWrite == true);
    public bool CanEdit => Edit != null && SelectedWorkspace?.Store.Capabilities.CanWrite == true;
    public SaveResult? LastSave { get; private set; }

    /// <summary>The impact of the edited generic on the regions of the folder (null until computed, and after each edit).</summary>
    public ImpactReport? Impact { get; private set; }
    public bool ImpactBusy { get; private set; }
    public (int Done, int Total)? ImpactProgress { get; private set; }
    public string? ImpactError { get; private set; }
    /// <summary>An edit was made and the check starts after a short quiet time.</summary>
    public bool ImpactPending { get; private set; }
    private CancellationTokenSource? _impactDelay;
    private int _impactVersion;

    // ---- saving one region value from the generic's "Region values" column ----

    /// <summary>A typed value that waits for Save or Discard (one at a time; null value = reset to the generic).</summary>
    public sealed record PendingRegionEdit(RegionValue Row, JNode? Value, string Shown, bool Whole = false);

    public PendingRegionEdit? PendingRegion { get; private set; }
    /// <summary>What the last region save said, and the undo of it while the region file is still as we wrote it.</summary>
    public string? RegionMessage { get; private set; }
    public bool RegionMessageOk { get; private set; }
    public QuickUndo? RegionUndo { get; private set; }
    public bool RegionBusy { get; private set; }

    public void StageRegionEdit(RegionValue row, JNode? value, string shown, bool whole = false)
    {
        if (RegionBusy) return;
        PendingRegion = new PendingRegionEdit(row, value, shown, whole);
        Changed?.Invoke();
    }

    public void DiscardRegionEdit() { PendingRegion = null; Changed?.Invoke(); }

    public void ClearRegionMessage() { RegionMessage = null; RegionUndo = null; Changed?.Invoke(); }

    public async Task ConfirmRegionEditAsync()
    {
        if (PendingRegion is not { } p || SelectedWorkspace is not { } w || RegionBusy) return;
        RegionBusy = true;
        Changed?.Invoke();
        QuickEditResult r;
        try { r = await RegionQuickEdit.SetAsync(w.Set, p.Row.RegionPath, p.Row.ViewPath!, p.Value, whole: p.Whole); }
        catch (Exception e) when (e is not OperationCanceledException) { r = new QuickEditResult(false, e.Message); }
        await FinishRegionWriteAsync(w, r, p.Row.RegionName);
    }

    public async Task UndoRegionEditAsync()
    {
        if (RegionUndo is not { } u || SelectedWorkspace is not { } w || RegionBusy) return;
        RegionBusy = true;
        Changed?.Invoke();
        QuickEditResult r;
        try { r = await RegionQuickEdit.UndoAsync(w.Set, u); }
        catch (Exception e) when (e is not OperationCanceledException) { r = new QuickEditResult(false, e.Message); }
        await FinishRegionWriteAsync(w, r, u.RegionName, undone: true);
    }

    private async Task FinishRegionWriteAsync(Workspace w, QuickEditResult r, string regionName, bool undone = false)
    {
        PendingRegion = null;
        PendingGeneric = null;
        RegionBusy = false;
        RegionMessageOk = r.Ok;
        RegionMessage = r.Message;
        // the undo belongs to the last write only: a new write replaces it, an undo or a failure ends it
        RegionUndo = r.Ok && !undone ? r.Undo : null;
        if (r.Ok && Current is { Entry.Kind: ConfigKind.Generic } cur && !cur.Entry.IsTemplate)
        {
            var doc = Edit != null ? (JObject)Edit.OriginalDocument.DeepClone() : cur.Document;
            await Task.Yield();
            await BuildOverridesAsync(w, cur, _openVersion, doc); // only the region that was written is read again
        }
        // a generic was written from the open region (or that is taken back): the region is merged again
        else if (r.Ok && Current is { Kind: ConfigKind.Region }) await ReloadCurrentAsync(w);
        Changed?.Invoke();
    }

    /// <summary>Starts the impact check when a generic with unsaved changes needs one (called while the save panel is shown).</summary>
    public void EnsureImpact()
    {
        if (Edit is not { IsGeneric: true } e || SelectedWorkspace is not { } w || Impact != null || ImpactBusy || ImpactError != null) return;
        _ = RunImpactAsync(e, w);
    }

    private async Task RunImpactAsync(EditSession e, Workspace w)
    {
        var version = _impactVersion;
        var cts = _impactRun = new CancellationTokenSource(); // a newer edit stops this check (ResetImpact)
        ImpactBusy = true;
        ImpactProgress = null;
        await Task.Yield(); // not a redraw from inside the render that asked for the check
        Changed?.Invoke();
        ImpactReport? report = null;
        string? error = null;
        try
        {
            // a copy: the user may keep editing while the regions are merged
            var after = (JObject)e.Document.DeepClone();
            // a server folder: the service merges the regions next to the files
            if (w.Store is IRemoteChecks remote)
            {
                try { report = (await remote.GetImpactAsync(e.Entry.Path, JsonWriter.Compact(after), cts.Token))?.ToReport(w.Set); }
                catch (HttpRequestException) { /* an older service without the check: done here below */ }
            }
            report ??= await ImpactChecker.CheckAsync(w.Set, e.Entry, e.OriginalDocument, after,
                new Progress<(int Done, int Total)>(p => { if (version == _impactVersion) { ImpactProgress = p; Changed?.Invoke(); } }), cts.Token);
        }
        catch (OperationCanceledException) { /* replaced by a newer check */ }
        catch (Exception ex) { error = ex.Message; }
        ImpactBusy = false;
        if (version != _impactVersion) { Changed?.Invoke(); return; } // edited meanwhile: the edit scheduled a new check
        Impact = report;
        ImpactError = error;
        Changed?.Invoke();
    }

    /// <summary>Checks the regions again after the user has stopped editing a generic for a moment.</summary>
    /// <summary>The common-value warnings for the open document (also with unsaved changes), from the last region check.</summary>
    private void RefreshCommonIssues()
    {
        if (Current is not { Entry.Kind: ConfigKind.Generic } cur || cur.Entry.IsTemplate) return;
        if (SelectedWorkspace is not { } w || !w.OverrideCache.TryGetValue(cur.Entry.Path, out var index)) return;
        AddCommonValueIssues(cur, index, Edit?.Document ?? cur.Document);
    }

    private void ScheduleImpact()
    {
        if (Edit is not { IsGeneric: true, Dirty: true }) return;
        var cts = _impactDelay = new CancellationTokenSource();
        ImpactPending = true;
        _ = DelayedImpactAsync(cts.Token);
    }

    private async Task DelayedImpactAsync(CancellationToken ct)
    {
        try { await Task.Delay(1500, ct); }
        catch (TaskCanceledException) { return; }
        ImpactPending = false;
        RefreshCommonIssues(); // one check: the impact and the common values
        EnsureImpact();
        Changed?.Invoke();
    }

    /// <summary>The "check again" button of the impact tab.</summary>
    public void RecheckImpact()
    {
        ResetImpact();
        ScheduleImpact();
        Changed?.Invoke();
    }

    private CancellationTokenSource? _impactRun;

    private void ResetImpact()
    {
        _impactRun?.Cancel();
        _impactDelay?.Cancel();
        _impactDelay = null;
        ImpactPending = false;
        _impactVersion++;
        Impact = null;
        ImpactError = null;
        ImpactProgress = null;
    }
    public bool SaveBusy { get; private set; }
    /// <summary>A selection waiting for the user to decide about the unsaved changes.</summary>
    public PendingSelection? PendingSelect { get; private set; }
    public sealed record PendingSelection(Workspace Ws, FileEntry? File, string? Path);
    public ColumnState? Columns { get; private set; }
    public bool Opening { get; private set; }
    /// <summary>Progress text while the regions are checked for overrides of the open generic.</summary>
    public string? OverridesStatus { get; private set; }
    private int _openVersion;
    private string? _pendingPath;

    /// <summary>The folded folders of the file tree ("workspace label", a line feed, the folder path): kept between visits.</summary>
    public IReadOnlyCollection<string> Collapsed => _collapsed;
    public void LoadCollapsed(IEnumerable<string> keys) { _collapsed.Clear(); foreach (var k in keys) _collapsed.Add(k); }

    public bool IsExpanded(Workspace w, string folderPath) => !_collapsed.Contains(w.Label + "\n" + folderPath);

    public void Toggle(Workspace w, string folderPath)
    {
        var key = w.Label + "\n" + folderPath;
        if (!_collapsed.Remove(key)) _collapsed.Add(key);
        Changed?.Invoke();
    }

    /// <summary>Tells the views that the open columns changed (they re-render; the address bar follows).</summary>
    public void NotifyChanged() => Changed?.Invoke();

    /// <summary>Acknowledges an issue of the open file (or takes that back): it is hidden and no longer blocks a save.</summary>
    public void Acknowledge(Issue issue, bool acknowledged)
    {
        if (Current is not { } cur) return;
        ConfigOpener.Acks.Set(cur.Entry.Path, issue, acknowledged);
        Changed?.Invoke();
    }

    /// <summary>Selects a file and opens its columns along a path ("/" separated keys) once it is loaded.</summary>
    public void SelectAt(Workspace w, FileEntry file, string path)
    {
        if (Guard(w, file, path)) return;
        SelectCore(w, file);
        _pendingPath = path;
    }

    /// <summary>True when the open config is a region with a generic parent to jump to.</summary>
    public bool CanJumpToGeneric => Current is { Kind: ConfigKind.Region, Chain.Count: > 0 } && SelectedWorkspace != null;

    /// <summary>
    /// Opens the direct generic of the open region at the field of <paramref name="viewPath"/> (layers are matched by
    /// msp_config_generic_name). Returns an error text, or null when it went there.
    /// </summary>
    public async Task<string?> JumpToGenericAsync(string viewPath)
    {
        var (entry, path, error) = await ResolveGenericAsync(viewPath);
        if (entry == null || path == null) return error;
        SelectAt(SelectedWorkspace!, entry, path);
        return null;
    }

    /// <summary>The direct generic of the open region and the path of a region field in it.</summary>
    private async Task<(FileEntry? Entry, string? Path, string? Error)> ResolveGenericAsync(string viewPath)
    {
        if (Current is not { Kind: ConfigKind.Region, Chain.Count: > 0 } cur || SelectedWorkspace is not { } w) return (null, null, "There is no generic config.");
        var paths = w.Set.PathsOf(cur.Chain[^1]);
        if (paths.Count != 1 || w.Set.Find(paths[0]) is not { } entry) return (null, null, "The generic config \"" + cur.Chain[^1] + "\" is not found (or not unique).");
        var path = viewPath;
        var parts = viewPath.Split('/');
        if (parts.Length >= 3 && parts[0] == "datamodel" && parts[1] == "meta" && int.TryParse(parts[2], out var i))
        {
            var mine = (cur.Document.GetObject("datamodel")?.Get("meta") as JArray)?.Items.ElementAtOrDefault(i) as JObject;
            var name = mine?.GetString("msp_config_generic_name");
            if (string.IsNullOrEmpty(name)) return (null, null, "This layer is not in the generic config.");
            var (doc, _) = await w.Set.LoadWithParentsAsync(entry.Path);
            var meta = doc.GetObject("datamodel")?.Get("meta") as JArray;
            var at = meta?.Items.FindIndex(l => l is JObject o && o.GetString("msp_config_generic_name") == name) ?? -1;
            if (at < 0) return (null, null, "The layer \"" + name + "\" is not in the generic config.");
            parts[2] = at.ToString();
            path = string.Join('/', parts);
        }
        return (entry, path, null);
    }

    // ---- changing a value of the generic from a region ----

    /// <summary>A value typed on a field that comes from the generic; it waits for Save or Discard (path in the region's view).</summary>
    public sealed record PendingGenericEdit(string ViewPath, JNode Value, string Shown, string GenericName);

    public PendingGenericEdit? PendingGeneric { get; private set; }

    public void StageGenericEdit(string viewPath, JNode value, string shown)
    {
        if (RegionBusy || Current is not { Kind: ConfigKind.Region, Chain.Count: > 0 } cur) return;
        if (Dirty)
        {
            RegionMessageOk = false;
            RegionMessage = "This region has unsaved changes: save or undo them before changing the generic.";
            RegionUndo = null;
            Changed?.Invoke();
            return;
        }
        PendingGeneric = new PendingGenericEdit(viewPath, value, shown, cur.Chain[^1]);
        RegionMessage = null;
        Changed?.Invoke();
    }

    public void DiscardGenericEdit() { PendingGeneric = null; Changed?.Invoke(); }

    public async Task ConfirmGenericEditAsync()
    {
        if (PendingGeneric is not { } p || SelectedWorkspace is not { } w || RegionBusy) return;
        RegionBusy = true;
        Changed?.Invoke();
        QuickEditResult r;
        try
        {
            var (entry, path, error) = await ResolveGenericAsync(p.ViewPath);
            r = entry == null || path == null ? new QuickEditResult(false, error ?? "No generic config.")
                : await RegionQuickEdit.SetAsync(w.Set, entry.Path, path, p.Value);
        }
        catch (Exception e) when (e is not OperationCanceledException) { r = new QuickEditResult(false, e.Message); }
        await FinishRegionWriteAsync(w, r, p.GenericName);
    }

    /// <summary>Opens the selected file again (after a file it depends on was written), at the same place.</summary>
    private async Task ReloadCurrentAsync(Workspace w)
    {
        if (SelectedFile is not { } file) return;
        _pendingPath = Columns?.CurrentPath();
        await OpenCurrentAsync(w, file);
    }

    /// <summary>After a conflict: throws the unsaved changes away and reads the file as it is on disk now.</summary>
    public async Task ReloadDiscardAsync()
    {
        if (SelectedWorkspace is not { } w || SelectedFile is not { } file || SaveBusy) return;
        try
        {
            // the stamp of the file is the one of the disk now, so that the next save is not a conflict again
            await w.Set.RefreshAsync(file);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LastSave = new SaveResult(SaveStatus.Failed, "The file could not be read again: " + e.Message, Array.Empty<string>(), Array.Empty<Issue>());
            Changed?.Invoke();
            return;
        }
        await ResetAndReloadAsync(w);
    }

    private async Task ResetAndReloadAsync(Workspace w)
    {
        LastSave = null;
        Edit = null;
        PendingRegion = null;
        PendingGeneric = null;
        ResetImpact();
        await ReloadCurrentAsync(w);
    }

    /// <summary>Compares the open root with the disk (the browser tab has the focus again). Shows a banner when it differs.</summary>
    public async Task CheckDiskAsync()
    {
        if (SelectedWorkspace is not { Scanning: false, Error: null } w || SaveBusy || !w.Classifying.IsCompleted) return;
        DiskChanges c;
        try { c = await w.Set.DetectChangesAsync(w.Cancel.Token); }
        catch (Exception e) when (e is not OperationCanceledException) { return; } // a folder that cannot be listed now: no banner
        var before = w.Disk?.Count ?? 0;
        w.Disk = c.Any ? c : null;
        if ((w.Disk?.Count ?? 0) != before) Changed?.Invoke();
    }

    /// <summary>
    /// Takes over what changed on disk: list, tree and classification. The open file is read again unless it has unsaved
    /// changes; those are kept, and a save then reports the conflict (with "Reload and discard changes").
    /// </summary>
    public async Task ReloadDiskChangesAsync()
    {
        if (SelectedWorkspace is not { } w || w.Disk is not { } found) return;
        var file = SelectedFile;
        var current = file?.Path;
        var keep = Dirty && current != null && found.Touches(current);
        var c = keep ? found.Without(current!) : found;
        var currentChanged = current != null && c.Touches(current);
        w.Set.ApplyChanges(c);
        w.Tree = ConfigTree.Build(w.Set);
        w.Done = 0;
        w.Total = w.Set.PendingCount;
        w.Classifying = ClassifyInBackgroundAsync(w);
        await w.Classifying;
        w.Disk = null;
        if (currentChanged && current != null)
        {
            if (w.Set.Find(current) is { } now && now.Status == ClassifyStatus.Done && now.Kind != ConfigKind.Other)
                await ResetAndReloadAsync(w);
            else Select(w, w.Set.Find(current)); // removed or no longer a config
        }
        Changed?.Invoke();
        await CheckDiskAsync(); // the kept file still differs
    }

    public void Select(Workspace w, FileEntry? file)
    {
        if (Guard(w, file, null)) return;
        SelectCore(w, file);
    }

    // with unsaved changes another file waits for the user's answer; the same file only moves inside the columns
    private bool Guard(Workspace w, FileEntry? file, string? path)
    {
        if (!Dirty) return false;
        if (w == SelectedWorkspace && file == SelectedFile)
        {
            if (path != null) { Columns?.OpenPath(path); Changed?.Invoke(); }
            return true;
        }
        PendingSelect = new PendingSelection(w, file, path);
        Changed?.Invoke();
        return true;
    }

    public void CancelPending() { PendingSelect = null; Changed?.Invoke(); }

    public void DiscardPending()
    {
        if (PendingSelect is not { } p) return;
        Edit = null; // drops the changes
        if (p.Path != null && p.File != null) SelectAt(p.Ws, p.File, p.Path); else Select(p.Ws, p.File);
    }

    public async Task SaveThenContinueAsync()
    {
        if (PendingSelect is not { } p) return;
        await SaveAsync(false);
        if (Dirty) return; // not saved: stay, the message says why
        if (p.Path != null && p.File != null) SelectAt(p.Ws, p.File, p.Path); else Select(p.Ws, p.File);
    }

    private void SelectCore(Workspace w, FileEntry? file)
    {
        ConfigOpener.Acks.Scope = w.Label;
        _pendingPath = null;
        PendingSelect = null;
        LastSave = null;
        Edit = null;
        PendingRegion = null;
        PendingGeneric = null;
        RegionMessage = null;
        RegionUndo = null;
        ResetImpact();
        SelectedWorkspace = w;
        SelectedFile = file;
        _current = null;
        Columns = null;
        Changed?.Invoke();
        if (file != null && file.Status == ClassifyStatus.Done && file.Kind != ConfigKind.Other) _ = OpenCurrentAsync(w, file);
    }

    private async Task OpenCurrentAsync(Workspace w, FileEntry file)
    {
        var version = ++_openVersion;
        Opening = true;
        Changed?.Invoke();
        await Task.Yield();
        OpenedConfig? opened = null;
        try { opened = await ConfigOpener.OpenAsync(w.Set, file); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            opened = new OpenedConfig { Entry = file, Kind = file.Kind };
            opened.Issues.Add(new Issue(IssueSeverity.Error, "open_failed", "", e.Message));
        }
        if (version != _openVersion) return; // another file was selected meanwhile
        _current = opened;
        Edit = EditSession.Open(opened);
        Columns = new ColumnState(opened);
        if (_pendingPath != null) { Columns.OpenPath(_pendingPath); _pendingPath = null; }
        Opening = false;
        OverridesStatus = null;
        // nothing changed since the last check of this generic: use it at once
        if (opened.Entry.Kind == ConfigKind.Generic && w.OverrideCache.TryGetValue(opened.Entry.Path, out var hit) && hit.IsCurrent(w.Set, opened.Entry))
        {
            Columns.SetOverrides(hit);
            Changed?.Invoke();
            return;
        }
        Changed?.Invoke();
        if (opened.Entry.Kind == ConfigKind.Generic && !opened.Entry.IsTemplate) await BuildOverridesAsync(w, opened, version);
    }

    /// <summary>Runs an edit command, then redraws the columns from the re-merged config.</summary>
    public EditResult Apply(Func<EditSession, EditResult> command)
    {
        if (Edit == null || !CanEdit) return EditResult.Fail("This file cannot be edited.");
        var r = command(Edit);
        if (r.Ok) { LastSave = null; Rebind(); }
        return r;
    }

    public void ClearSave() { LastSave = null; Changed?.Invoke(); }

    /// <summary>The Apply button of a common-value issue: the generic takes the suggested value (unsaved until Save).</summary>
    public void ApplySuggestion(Issue issue)
    {
        if (Edit is not { IsGeneric: true } || issue.Suggested == null) return;
        if (Edit.ApplyValue(issue.Path, issue.Suggested) is { Ok: true }) { LastSave = null; Rebind(); }
        else Changed?.Invoke();
    }

    public void Undo() { if (Edit?.Undo() == true) { LastSave = null; Rebind(); } }
    public void Redo() { if (Edit?.Redo() == true) { LastSave = null; Rebind(); } }

    private void Rebind()
    {
        ResetImpact();
        ScheduleImpact();
        if (Edit is not { Dirty: true }) RefreshCommonIssues();
        if (Edit != null) Columns?.Rebind(Edit.Opened);
        Changed?.Invoke();
    }

    public async Task SaveAsync(bool overwrite)
    {
        var w = SelectedWorkspace;
        if (Edit == null || w == null || SaveBusy) return;
        SaveBusy = true;
        Changed?.Invoke();
        try { LastSave = await ConfigSaver.SaveAsync(Edit, w.Set, overwrite, impact: Impact); }
        catch (Exception e) when (e is not OperationCanceledException) { LastSave = new SaveResult(SaveStatus.Failed, e.Message, Array.Empty<string>(), Array.Empty<Issue>()); }
        SaveBusy = false;
        // a save that did not happen changed nothing: no new check of the regions, only the message
        if (LastSave is { Ok: true }) Rebind(); else Changed?.Invoke();
    }

    private async Task<OverrideIndex> RunOverrideBuildAsync(Workspace w, OpenedConfig opened, JObject? doc = null)
    {
        var path = opened.Entry.Path;
        try
        {
            w.OverrideCache.TryGetValue(path, out var cached);
            var why = cached == null ? "no earlier check" : cached.WhyStale(w.Set, opened.Entry);
            // a server folder: the service checks the regions next to the files and sends the result
            if (w.Store is IRemoteChecks remote)
            {
                OverridesStatus = "Checking regions for overrides on the server…";
                Changed?.Invoke();
                var saved = doc ?? opened.Document;
                try
                {
                    if (await remote.GetOverridesAsync(path, w.Cancel.Token) is { } snapshot)
                        return w.OverrideCache[path] = OverrideIndex.FromSnapshot(snapshot, saved);
                }
                catch (HttpRequestException) { /* an older service without the check: done here below */ }
            }
            var index = await OverrideIndex.BuildAsync(w.Set, opened.Entry, doc ?? opened.Document, (done, total) =>
            {
                if (SelectedFile?.Path != path) return; // progress is only shown while this generic is open
                OverridesStatus = total == 0 ? null : $"Checking regions for overrides {done}/{total} ({why})";
                Changed?.Invoke();
            }, default, cached);
            w.OverrideCache[path] = index; // kept even if the user moved on meanwhile
            return index;
        }
        finally { w.OverrideBuilds.Remove(path); }
    }

    /// <summary>A warning for each value that most regions set differently from the generic.</summary>
    private static void AddCommonValueIssues(OpenedConfig opened, OverrideIndex index, JObject doc)
    {
        opened.Issues.RemoveAll(i => i.Code == "common_override");
        foreach (var c in index.CommonValues(doc, ConfigOpener.Schema))
        {
            // only a single value or a style: not a whole section or a list (regions add to those), nor a layer name
            // (every region has its own layers)
            var isWhole = ConfigOpener.Schema?.IsWhole(c.Path) == true;
            if (!isWhole && c.Value is JObject or JArray) continue;
            if (ConfigOpener.Schema?.Lookup(c.Path) is { Reference: not null }) continue;
            string what;
            if (c.Detail != null) what = $"the same values here ({c.Detail})";
            else
            {
                var text = JsonWriter.Compact(c.Value);
                what = text.Length > 60 ? text[..57] + "..." : text;
            }
            opened.Issues.Add(new Issue(IssueSeverity.Warning, "common_override", c.Path,
                $"{c.Count} of {c.Total} regions have {what}, {c.GenericCount} have the generic value: consider making it the generic value.", c.Value));
        }
    }

    private async Task BuildOverridesAsync(Workspace w, OpenedConfig opened, int version, JObject? doc = null)
    {
        try
        {
            // UsedBy needs every file classified
            while (w.Set.Entries.Any(e => e.Status == ClassifyStatus.Pending))
            {
                OverridesStatus = "Waiting for the folder to be read…";
                Changed?.Invoke();
                await Task.Delay(300);
                if (version != _openVersion) return;
            }
            var path = opened.Entry.Path;
            // coming back while the first check still runs joins it instead of starting a second one
            if (!w.OverrideBuilds.TryGetValue(path, out var task))
                w.OverrideBuilds[path] = task = RunOverrideBuildAsync(w, opened, doc);
            if (task.IsCompleted) w.OverrideBuilds.Remove(path); // finished synchronously (no regions)
            var index = await task;
            if (version != _openVersion) return;
            AddCommonValueIssues(opened, index, Edit?.Document ?? opened.Document);
            Columns?.SetOverrides(index);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            if (version == _openVersion) opened.Issues.Add(new Issue(IssueSeverity.Warning, "overrides_failed", "", "Could not check the regions: " + e.Message));
        }
        if (version != _openVersion) return;
        OverridesStatus = null;
        Changed?.Invoke();
    }

    /// <summary>Opens a root. Returns when the listing is shown; classification continues in the background.</summary>
    public async Task OpenAsync(IConfigStore store, string? label = null)
    {
        var w = new Workspace(store, label ?? store.Name);
        _all.Add(w);
        Changed?.Invoke();
        try
        {
            await w.Set.ScanAsync(w.Cancel.Token);
            w.Tree = ConfigTree.Build(w.Set);
            w.Total = w.Set.PendingCount;
            w.Scanning = false;
            w.ListedIn = w.Clock.Elapsed;
            Changed?.Invoke();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            w.Error = e.Message;
            w.Scanning = false;
            Changed?.Invoke();
            return;
        }
        w.Classifying = ClassifyInBackgroundAsync(w);
        if (store is IRemoteChecks) _ = WatchDiskAsync(w);
    }

    /// <summary>
    /// A server folder is compared with the disk every few seconds (one small listing). A browser folder is checked when
    /// the tab gets the focus again instead: listing it goes through the page itself.
    /// </summary>
    private async Task WatchDiskAsync(Workspace w)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        try
        {
            while (await timer.WaitForNextTickAsync(w.Cancel.Token))
                if (SelectedWorkspace == w) await CheckDiskAsync();
        }
        catch (OperationCanceledException) { /* the root was closed */ }
    }

    /// <summary>Selects a file at a path once the folder is classified (a file may need its parents classified).</summary>
    public async Task RestoreAsync(Workspace w, string? file, string at)
    {
        await w.Classifying;
        if (!_all.Contains(w)) return;
        if (file != null && w.Set.Find(file) is { } f) SelectAt(w, f, at);
    }

    private async Task ClassifyInBackgroundAsync(Workspace w)
    {
        try
        {
            // a server folder is classified by the service in one go; what it did not (or not for this version) is done below
            if (w.Store is IRemoteChecks remote && w.Set.PendingCount > 0)
            {
                try
                {
                    if (await remote.GetClassesAsync(w.Cancel.Token) is { } classes) w.Set.ApplyClasses(classes);
                }
                catch (HttpRequestException) { /* an older service: every file is classified here */ }
                w.Done = w.Total - w.Set.PendingCount;
                Changed?.Invoke();
            }
            foreach (var e in w.Set.Entries.Where(e => e.Status == ClassifyStatus.Pending).ToList())
            {
                w.Cancel.Token.ThrowIfCancellationRequested();
                await w.Set.ClassifyAsync(e, w.Cancel.Token);
                w.Done++;
                if (w.Done % 10 == 0 || w.Done == w.Total)
                {
                    Changed?.Invoke();
                    await Task.Delay(1); // let the browser paint between batches
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { w.Error = e.Message; }
        w.ClassifiedIn = w.Clock.Elapsed;
        Changed?.Invoke();
    }

    public void Close(Workspace w)
    {
        w.Cancel.Cancel();
        _all.Remove(w);
        if (SelectedWorkspace == w) { SelectedWorkspace = null; SelectedFile = null; _current = null; Edit = null; Columns = null; }
        Changed?.Invoke();
    }
}
