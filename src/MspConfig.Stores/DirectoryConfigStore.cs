using MspConfig.Core.Store;

namespace MspConfig.Stores;

/// <summary>
/// A folder on disk (the server side of a volume mapping). Every path is checked to stay inside the root, also
/// through symbolic links; links are neither listed nor followed.
/// </summary>
public sealed class DirectoryConfigStore : IConfigStore
{
    private static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase) { "node_modules", "vendor" };
    private readonly string _root;

    public DirectoryConfigStore(string name, string rootPath, bool canWrite = true)
    {
        Name = name;
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
        Capabilities = new StoreCapabilities(canWrite, canWrite ? "Server folder" : "Server folder, read only");
    }

    public string Name { get; }
    public StoreCapabilities Capabilities { get; }

    public Task<IReadOnlyList<FileInfoEntry>> ListAsync(CancellationToken ct = default)
    {
        var list = new List<FileInfoEntry>();
        Walk(new DirectoryInfo(_root), "", list, ct);
        list.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
        return Task.FromResult<IReadOnlyList<FileInfoEntry>>(list);
    }

    private static void Walk(DirectoryInfo dir, string prefix, List<FileInfoEntry> into, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        IEnumerable<FileSystemInfo> children;
        try { children = dir.EnumerateFileSystemInfos(); }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException) { return; }
        foreach (var c in children)
        {
            if (c.LinkTarget != null || c.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            if (c is DirectoryInfo d)
            {
                if (d.Name.StartsWith('.') || SkipDirs.Contains(d.Name)) continue;
                Walk(d, prefix + d.Name + "/", into, ct);
            }
            else if (c is FileInfo f && StorePaths.IsConfigFile(f.Name))
                into.Add(new FileInfoEntry(prefix + f.Name, f.Length, Millis(f.LastWriteTimeUtc)));
        }
    }

    public async Task<byte[]> ReadAsync(string path, CancellationToken ct = default) =>
        await File.ReadAllBytesAsync(Resolve(path, mustExist: true), ct);

    public Task<long> GetLastModifiedAsync(string path, CancellationToken ct = default) =>
        Task.FromResult(Millis(File.GetLastWriteTimeUtc(Resolve(path, mustExist: true))));

    public async Task<WriteResult> WriteAtomicAsync(string path, byte[] bytes, long? expectedLastModified, CancellationToken ct = default)
    {
        if (!Capabilities.CanWrite) return new WriteResult(WriteStatus.Failed, 0, "This folder is read only.");
        string full;
        try { full = Resolve(path, mustExist: false); } catch (UnauthorizedAccessException e) { return new WriteResult(WriteStatus.Failed, 0, e.Message); }
        if (!File.Exists(full)) return new WriteResult(WriteStatus.NotFound);
        var current = Millis(File.GetLastWriteTimeUtc(full));
        if (expectedLastModified != null && expectedLastModified != current) return new WriteResult(WriteStatus.Conflict, current, "Changed on disk.");
        await ReplaceAsync(full, bytes, ct);
        return new WriteResult(WriteStatus.Ok, Millis(File.GetLastWriteTimeUtc(full)));
    }

    public async Task<WriteResult> CreateAsync(string path, byte[] bytes, CancellationToken ct = default)
    {
        if (!Capabilities.CanWrite) return new WriteResult(WriteStatus.Failed, 0, "This folder is read only.");
        string full;
        try { full = Resolve(path, mustExist: false); } catch (UnauthorizedAccessException e) { return new WriteResult(WriteStatus.Failed, 0, e.Message); }
        if (File.Exists(full)) return new WriteResult(WriteStatus.Exists);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        await ReplaceAsync(full, bytes, ct);
        return new WriteResult(WriteStatus.Ok, Millis(File.GetLastWriteTimeUtc(full)));
    }

    /// <summary>Temp file in the same folder, then a move over the target: readers never see half a file.</summary>
    private static async Task ReplaceAsync(string full, byte[] bytes, CancellationToken ct)
    {
        var tmp = Path.Combine(Path.GetDirectoryName(full)!, "." + Path.GetFileName(full) + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp");
        try
        {
            await File.WriteAllBytesAsync(tmp, bytes, ct);
            File.Move(tmp, full, overwrite: true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    /// <summary>Full path inside the root; throws UnauthorizedAccessException for anything that leaves it.</summary>
    private string Resolve(string path, bool mustExist)
    {
        var rel = StorePaths.Normalize(path) ?? throw new UnauthorizedAccessException("Invalid path.");
        if (!StorePaths.IsConfigFile(rel)) throw new UnauthorizedAccessException("Only .json and .json.scriban files.");
        var full = Path.GetFullPath(Path.Combine(_root, rel));
        if (!full.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.Ordinal)) throw new UnauthorizedAccessException("Outside the root.");
        // no segment may be a link (checked on what exists)
        var cur = _root;
        foreach (var seg in rel.Split('/'))
        {
            cur = Path.Combine(cur, seg);
            var info = Directory.Exists(cur) ? new DirectoryInfo(cur) : (FileSystemInfo)new FileInfo(cur);
            if (info.Exists && (info.LinkTarget != null || info.Attributes.HasFlag(FileAttributes.ReparsePoint)))
                throw new UnauthorizedAccessException("Links are not followed.");
        }
        if (mustExist && !File.Exists(full)) throw new FileNotFoundException(rel);
        return full;
    }

    private static long Millis(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
}
