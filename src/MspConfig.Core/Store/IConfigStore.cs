namespace MspConfig.Core.Store;

/// <summary>A file under a store root. Path is relative, uses '/', never starts with '/'. LastModified is Unix ms.</summary>
public sealed record FileInfoEntry(string Path, long Size, long LastModified);

public enum WriteStatus { Ok, Conflict, Exists, NotFound, Failed }

public sealed record WriteResult(WriteStatus Status, long LastModified = 0, string? Message = null)
{
    public bool Ok => Status == WriteStatus.Ok;
}

public sealed record StoreCapabilities(bool CanWrite, string Description);

/// <summary>
/// One root folder of configs, wherever it lives (server folder, browser folder handle, upload). Paths are relative
/// to the root. Only *.json and *.json.scriban files are listed.
/// </summary>
public interface IConfigStore
{
    string Name { get; }
    StoreCapabilities Capabilities { get; }

    /// <summary>Recursive listing, no contents read.</summary>
    Task<IReadOnlyList<FileInfoEntry>> ListAsync(CancellationToken ct = default);

    Task<byte[]> ReadAsync(string path, CancellationToken ct = default);

    Task<long> GetLastModifiedAsync(string path, CancellationToken ct = default);

    /// <summary>Replaces an existing file; Conflict when its LastModified differs from expectedLastModified (when given).</summary>
    Task<WriteResult> WriteAtomicAsync(string path, byte[] bytes, long? expectedLastModified, CancellationToken ct = default);

    /// <summary>Creates a new file (and folders); Exists when it is already there.</summary>
    Task<WriteResult> CreateAsync(string path, byte[] bytes, CancellationToken ct = default);
}

public static class StorePaths
{
    public static bool IsConfigFile(string path) =>
        path.EndsWith(".json", StringComparison.Ordinal) || path.EndsWith(".json.scriban", StringComparison.Ordinal);

    /// <summary>Normalises to a safe relative '/' path; null when empty, rooted, or it contains '..' or '.' segments.</summary>
    public static string? Normalize(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        var p = path.Replace('\\', '/');
        if (p.StartsWith('/') || p.Contains(':') || p.Contains('\0')) return null;
        var parts = p.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Any(s => s is "." or ".." || s.Trim() != s)) return null;
        return string.Join('/', parts);
    }
}

/// <summary>A store whose folder service can check the regions of a generic itself (server folders).</summary>
public interface IRemoteChecks
{
    /// <summary>The classification of the files of the root, or null when the service does not know it.</summary>
    Task<IReadOnlyList<Documents.FileClass>?> GetClassesAsync(CancellationToken ct = default);

    /// <summary>The override snapshot of a generic, or null when the service does not know it.</summary>
    Task<Documents.OverrideSnapshot?> GetOverridesAsync(string genericPath, CancellationToken ct = default);

    /// <summary>The impact of <paramref name="after"/> (the edited generic) on its regions, or null when the service does not know it.</summary>
    Task<Editing.ImpactReportDto?> GetImpactAsync(string genericPath, string afterJson, CancellationToken ct = default);
}
