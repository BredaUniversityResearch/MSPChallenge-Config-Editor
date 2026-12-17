using System.Text;
using MspConfig.Core.Json;
using MspConfig.Core.Merge;
using MspConfig.Core.Store;

namespace MspConfig.Core.Documents;

/// <summary>
/// The open root as a snapshot (design 5.1): one listing, then a lazy classification by content. Never reads
/// anything but the first 64 KB of a file that cannot be a config.
/// </summary>
public sealed class ConfigSet(IConfigStore store, long maxClassifySize = 8 * 1024 * 1024)
{
    private const int PrefilterBytes = 64 * 1024;
    private readonly Dictionary<string, FileEntry> _entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _names = new(StringComparer.Ordinal);

    public IConfigStore Store { get; } = store;

    /// <summary>The .json files, ordered by path (ordinal).</summary>
    public IReadOnlyList<FileEntry> Entries => _entries.Values.OrderBy(e => e.Path, StringComparer.Ordinal).ToList();

    public FileEntry? Find(string path) => _entries.GetValueOrDefault(path);

    public async Task ScanAsync(CancellationToken ct = default)
    {
        _entries.Clear();
        foreach (var f in await ListConfigsAsync(ct)) _entries[f.Path] = new FileEntry(f.Path, f.Size, f.LastModified);
        RebuildNames();
    }

    // a .json.scriban file is not a config and is not listed
    private async Task<List<FileInfoEntry>> ListConfigsAsync(CancellationToken ct) =>
        (await Store.ListAsync(ct))
        .Where(f => f.Path.EndsWith(".json", StringComparison.Ordinal) && !f.Path.EndsWith(".json.scriban", StringComparison.Ordinal))
        .ToList();

    private void RebuildNames()
    {
        _names.Clear();
        foreach (var e in _entries.Values.OrderBy(e => e.Path, StringComparer.Ordinal))
        {
            if (!_names.TryGetValue(e.Name, out var l)) _names[e.Name] = l = new List<string>();
            l.Add(e.Path);
        }
    }

    /// <summary>Lists the root again and compares it with the snapshot (size and modified time). Changes nothing.</summary>
    public async Task<DiskChanges> DetectChangesAsync(CancellationToken ct = default)
    {
        var now = (await ListConfigsAsync(ct)).ToDictionary(f => f.Path, StringComparer.Ordinal);
        var changed = _entries.Values.Where(e => now.TryGetValue(e.Path, out var f) && (f.Size != e.Size || f.LastModified != e.LastModified))
            .Select(e => e.Path).OrderBy(p => p, StringComparer.Ordinal).ToList();
        var added = now.Keys.Where(p => !_entries.ContainsKey(p)).OrderBy(p => p, StringComparer.Ordinal).ToList();
        var removed = _entries.Keys.Where(p => !now.ContainsKey(p)).OrderBy(p => p, StringComparer.Ordinal).ToList();
        return new DiskChanges(changed, added, removed, now);
    }

    /// <summary>
    /// Brings the snapshot up to date with what <see cref="DetectChangesAsync"/> found. Existing <see cref="FileEntry"/>
    /// objects stay (the UI holds them); touched and new files become Pending, so they are classified again.
    /// </summary>
    public void ApplyChanges(DiskChanges c)
    {
        foreach (var p in c.Removed) _entries.Remove(p);
        foreach (var p in c.Changed)
        {
            var e = _entries[p];
            e.Size = c.Listing[p].Size;
            e.LastModified = c.Listing[p].LastModified;
            e.Status = ClassifyStatus.Pending;
        }
        foreach (var p in c.Added) _entries[p] = new FileEntry(p, c.Listing[p].Size, c.Listing[p].LastModified);
        RebuildNames();
    }

    /// <summary>Names used by two or more files (a parent lookup by that name is ambiguous), with their paths.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Duplicates =>
        _names.Where(n => n.Value.Count > 1).ToDictionary(n => n.Key, n => (IReadOnlyList<string>)n.Value.ToList());

    public IReadOnlyList<string> PathsOf(string name) => _names.TryGetValue(name, out var l) ? l : Array.Empty<string>();

    public bool IsDuplicate(FileEntry e) => PathsOf(e.Name).Count > 1;

    public int PendingCount => _entries.Values.Count(e => e.Status == ClassifyStatus.Pending);

    /// <summary>Classifies every pending entry in path order; reports (done, total) after each.</summary>
    public async Task ClassifyAllAsync(IProgress<(int Done, int Total)>? progress = null, CancellationToken ct = default)
    {
        var todo = Entries.Where(e => e.Status == ClassifyStatus.Pending).ToList();
        var done = 0;
        foreach (var e in todo)
        {
            ct.ThrowIfCancellationRequested();
            await ClassifyAsync(e, ct);
            progress?.Report((++done, todo.Count));
        }
    }

    /// <summary>The classification of every file that has one.</summary>
    public IReadOnlyList<FileClass> Classes() => Entries.Where(e => e.Status != ClassifyStatus.Pending).Select(FileClass.From).ToList();

    /// <summary>
    /// Takes over a classification made elsewhere (the folder service). Only for pending files that still have the size and
    /// modified time it was made for; the others stay pending and are classified here. Returns how many were taken.
    /// </summary>
    public int ApplyClasses(IEnumerable<FileClass> classes)
    {
        var taken = 0;
        foreach (var c in classes)
        {
            if (_entries.GetValueOrDefault(c.Path) is not { Status: ClassifyStatus.Pending } e || c.Status == ClassifyStatus.Pending
                || e.Size != c.Size || e.LastModified != c.LastModified) continue;
            e.Status = c.Status;
            e.Kind = c.Kind;
            e.Message = c.Message;
            e.Parent = c.Parent;
            e.HasScribanFields = c.HasScribanFields;
            taken++;
        }
        return taken;
    }

    /// <summary>Reads the file's stamp (size, modified time) and its kind again, after it changed outside the editor.</summary>
    public async Task RefreshAsync(FileEntry e, CancellationToken ct = default)
    {
        e.Size = (await Store.ReadAsync(e.Path, ct)).Length;
        e.LastModified = await Store.GetLastModifiedAsync(e.Path, ct);
        e.Status = ClassifyStatus.Pending;
        await ClassifyAsync(e, ct);
    }

    public async Task ClassifyAsync(FileEntry e, CancellationToken ct = default)
    {
        e.Message = "";
        if (e.Size > maxClassifySize)
        {
            e.Status = ClassifyStatus.TooLarge;
            e.Message = $"Not classified: larger than {maxClassifySize / (1024 * 1024)} MB.";
            return;
        }
        byte[] bytes;
        try { bytes = await Store.ReadAsync(e.Path, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            e.Status = ClassifyStatus.Invalid;
            e.Message = "Cannot be read: " + ex.Message;
            return;
        }

        // Cheap test first: a config has both words in its first or last 64 KB (a final config writes datamodel
        // first and metadata last).
        var head = Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, PrefilterBytes));
        var tail = bytes.Length > PrefilterBytes
            ? Encoding.UTF8.GetString(bytes, bytes.Length - PrefilterBytes, PrefilterBytes)
            : "";
        var both = head + "\n" + tail;
        var maybeConfig = both.Contains("\"metadata\"", StringComparison.Ordinal) && both.Contains("\"datamodel\"", StringComparison.Ordinal);
        if (!maybeConfig && bytes.Length > PrefilterBytes)
        {
            // Large and no config words at the start: not worth a full parse.
            if (head.TrimStart('\uFEFF', ' ', '\t', '\r', '\n').StartsWith('{'))
            {
                e.Status = ClassifyStatus.Done;
                e.Kind = ConfigKind.Other;
                e.Message = "No metadata and datamodel at the start or end of the file; never touched.";
            }
            else
            {
                e.Status = ClassifyStatus.Invalid;
                e.Message = "Not a JSON object.";
            }
            return;
        }

        JObject doc;
        try { doc = JsonReader.Parse(Encoding.UTF8.GetString(bytes)).Root; }
        catch (JsonParseException ex)
        {
            e.Status = ClassifyStatus.Invalid;
            e.Message = ex.Message;
            return;
        }

        e.Kind = ShapeConverter.Classify(doc);
        e.Status = ClassifyStatus.Done;
        e.HasScribanFields = HasScribanKey(doc);
        e.Parent = null;
        try { e.Parent = ParentChain.ParentOf(doc); }
        catch (ParentProblemException ex) { e.Message = ex.Message; }
        if (e.Kind == ConfigKind.Other) e.Message = "No metadata object or no datamodel.meta array; never touched.";
        if (e.IsTemplate && e.Kind is ConfigKind.Generic or ConfigKind.Region)
            e.Message = "A template config cannot be a generic or a region.";
    }

    public static bool HasScribanKey(JNode n)
    {
        switch (n)
        {
            case JObject o:
                foreach (var kv in o.Items)
                    if (kv.Key.StartsWith("//scriban_", StringComparison.Ordinal) || HasScribanKey(kv.Value)) return true;
                return false;
            case JArray a:
                return a.Items.Any(HasScribanKey);
            default:
                return false;
        }
    }

    /// <summary>
    /// Regions (and child generics) that need the generic called name, directly or through a chain of generics.
    /// Only classified entries are considered; an ambiguous parent name matches nothing.
    /// </summary>
    public IReadOnlyList<FileEntry> UsedBy(string genericName)
    {
        var result = new List<FileEntry>();
        foreach (var e in Entries)
        {
            if (e.Status != ClassifyStatus.Done || e.Kind is not (ConfigKind.Region or ConfigKind.Generic) || e.IsTemplate) continue;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var cur = e.Parent;
            for (var depth = 0; cur != null && depth < ParentChain.MaxDepth && seen.Add(cur); depth++)
            {
                if (cur == genericName) { result.Add(e); break; }
                var paths = PathsOf(cur);
                cur = paths.Count == 1 ? Find(paths[0])?.Parent : null;
            }
        }
        return result;
    }

    /// <summary>Loads the file at path and every generic of its chain, ready for ParentChain (which is synchronous).</summary>
    public async Task<(JObject Document, IParentSource Source)> LoadWithParentsAsync(string path, CancellationToken ct = default)
    {
        var cache = new PreloadedSource();
        var doc = await ParseAsync(path, ct);
        var name = ParentChain.ParentOf(doc);
        for (var depth = 0; name != null && depth <= ParentChain.MaxDepth; depth++)
        {
            var paths = PathsOf(name);
            foreach (var p in paths) if (!cache.Has(p)) cache.Add(p, await ParseParentAsync(p, ct));
            name = paths.Count == 1 ? ParentChain.ParentOf(cache.Get(paths[0])) : null;
        }
        return (doc, cache);
    }

    // Parents (generics) are parsed once while their file stamp stays the same: a check of many regions would otherwise read
    // and parse the same big generic for each. Merging copies what it takes from a parent, so sharing it is safe.
    private readonly Dictionary<string, (long Size, long Time, JObject Doc)> _parents = new(StringComparer.Ordinal);

    private async Task<JObject> ParseParentAsync(string path, CancellationToken ct)
    {
        var entry = Find(path);
        if (entry != null && _parents.TryGetValue(path, out var hit) && hit.Size == entry.Size && hit.Time == entry.LastModified) return hit.Doc;
        var doc = await ParseAsync(path, ct);
        if (entry != null) _parents[path] = (entry.Size, entry.LastModified, doc);
        return doc;
    }

    private async Task<JObject> ParseAsync(string path, CancellationToken ct) =>
        JsonReader.Parse(Encoding.UTF8.GetString(await Store.ReadAsync(path, ct))).Root;

    private sealed class PreloadedSource : IParentSource
    {
        private readonly Dictionary<string, JObject> _docs = new(StringComparer.Ordinal);
        public bool Has(string p) => _docs.ContainsKey(p);
        public JObject Get(string p) => _docs[p];
        public void Add(string p, JObject d) => _docs[p] = d;
        public IReadOnlyList<string> PathsOf(string name) =>
            _docs.Keys.Where(k => System.IO.Path.GetFileNameWithoutExtension(k) == name).OrderBy(k => k, StringComparer.Ordinal).ToList();
        public JObject Load(string path) => _docs[path];
    }
}
