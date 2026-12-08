using System.Text;

namespace MspConfig.Core.Store;

/// <summary>In-memory store: tests, and the upload fallback (read only when canWrite is false).</summary>
public sealed class MemoryConfigStore(string name = "memory", bool canWrite = true) : IConfigStore
{
    private readonly object _gate = new();
    private readonly SortedDictionary<string, (byte[] Bytes, long Time)> _files = new(StringComparer.Ordinal);
    private long _clock = 1_000;

    public string Name { get; } = name;
    public StoreCapabilities Capabilities { get; } = new(canWrite, canWrite ? "In memory" : "In memory, read only");

    public MemoryConfigStore Add(string path, string text) => Add(path, new UTF8Encoding(false).GetBytes(text));

    public MemoryConfigStore Add(string path, byte[] bytes)
    {
        lock (_gate) _files[path] = (bytes, ++_clock);
        return this;
    }

    public Task<IReadOnlyList<FileInfoEntry>> ListAsync(CancellationToken ct = default)
    {
        lock (_gate)
            return Task.FromResult<IReadOnlyList<FileInfoEntry>>(_files.Where(f => StorePaths.IsConfigFile(f.Key))
                .Select(f => new FileInfoEntry(f.Key, f.Value.Bytes.Length, f.Value.Time)).ToList());
    }

    public Task<byte[]> ReadAsync(string path, CancellationToken ct = default)
    {
        lock (_gate)
            return _files.TryGetValue(path, out var f) ? Task.FromResult(f.Bytes) : throw new FileNotFoundException(path);
    }

    public Task<long> GetLastModifiedAsync(string path, CancellationToken ct = default)
    {
        lock (_gate)
            return _files.TryGetValue(path, out var f) ? Task.FromResult(f.Time) : throw new FileNotFoundException(path);
    }

    public Task<WriteResult> WriteAtomicAsync(string path, byte[] bytes, long? expectedLastModified, CancellationToken ct = default)
    {
        if (!Capabilities.CanWrite) return Task.FromResult(new WriteResult(WriteStatus.Failed, 0, "read only"));
        lock (_gate)
        {
            if (!_files.TryGetValue(path, out var f)) return Task.FromResult(new WriteResult(WriteStatus.NotFound));
            if (expectedLastModified != null && expectedLastModified != f.Time) return Task.FromResult(new WriteResult(WriteStatus.Conflict, f.Time));
            _files[path] = (bytes, ++_clock);
            return Task.FromResult(new WriteResult(WriteStatus.Ok, _clock));
        }
    }

    public Task<WriteResult> CreateAsync(string path, byte[] bytes, CancellationToken ct = default)
    {
        if (!Capabilities.CanWrite) return Task.FromResult(new WriteResult(WriteStatus.Failed, 0, "read only"));
        lock (_gate)
        {
            if (_files.ContainsKey(path)) return Task.FromResult(new WriteResult(WriteStatus.Exists));
            _files[path] = (bytes, ++_clock);
            return Task.FromResult(new WriteResult(WriteStatus.Ok, _clock));
        }
    }
}
