using MspConfig.Core.Merge;

namespace MspConfig.Core.Documents;

public enum ClassifyStatus { Pending, Done, Invalid, TooLarge, Skipped }

/// <summary>One .json file of the open root. Kind and the flags are filled by ConfigSet.ClassifyAsync.</summary>
public sealed class FileEntry
{
    public FileEntry(string path, long size, long lastModified)
    {
        Path = path;
        Size = size;
        LastModified = lastModified;
        var file = path[(path.LastIndexOf('/') + 1)..];
        Name = file[..^".json".Length];
    }

    public string Path { get; }
    /// <summary>File name without the .json extension; what metadata.parent refers to.</summary>
    public string Name { get; }
    public long Size { get; }
    public long LastModified { get; }

    public ClassifyStatus Status { get; internal set; } = ClassifyStatus.Pending;
    public ConfigKind Kind { get; internal set; } = ConfigKind.Other;
    /// <summary>Why a file is Invalid, TooLarge or Other (empty otherwise).</summary>
    public string Message { get; internal set; } = "";
    /// <summary>metadata.parent when it is a valid name (Region, and child generics).</summary>
    public string? Parent { get; internal set; }
    /// <summary>Any "//scriban_" key found while parsing.</summary>
    public bool HasScribanFields { get; internal set; }
    /// <summary>A file "name.json.scriban" lies next to it.</summary>
    public bool HasSidecar { get; internal set; }
    /// <summary>Template config: Scriban fields or a sidecar (design 8A). Never a parent or a region.</summary>
    public bool IsTemplate => HasScribanFields || HasSidecar;

    public override string ToString() => $"{Path} [{Status}/{Kind}]";
}
