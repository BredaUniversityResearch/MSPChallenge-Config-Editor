using MspConfig.Core.Store;

namespace MspConfig.Core.Documents;

/// <summary>What differs between a <see cref="ConfigSet"/> snapshot and the disk now (paths, ordinal order).</summary>
public sealed record DiskChanges(
    IReadOnlyList<string> Changed, IReadOnlyList<string> Added, IReadOnlyList<string> Removed,
    IReadOnlyDictionary<string, FileInfoEntry> Listing)
{
    public int Count => Changed.Count + Added.Count + Removed.Count;
    public bool Any => Count > 0;
    /// <summary>The same without one path (a file with unsaved edits keeps its old stamp, so a save still sees the conflict).</summary>
    public DiskChanges Without(string path) =>
        new(Changed.Where(p => p != path).ToList(), Added, Removed.Where(p => p != path).ToList(), Listing);

    public bool Touches(string path) => Changed.Contains(path) || Removed.Contains(path);
}
