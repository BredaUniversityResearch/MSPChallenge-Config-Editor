using System.Text.RegularExpressions;
using MspConfig.Core.Store;
using MspConfig.Stores;

namespace MspConfig.Server;

/// <summary>
/// The roots the service offers, read again on every call so folders added under the parent folder show up without
/// a restart. MSP_ROOTS: "name=/path;name2=/path2". MSP_PARENT_DIR: every sub folder is a root. MSP_READ_ONLY=true.
/// </summary>
public sealed partial class RootRegistry(IConfiguration config)
{
    private bool ReadOnly => string.Equals(config["MSP_READ_ONLY"], "true", StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<(RootInfo Info, string Path)> List()
    {
        var found = new List<(string Name, string Path)>();
        foreach (var part in (config["MSP_ROOTS"] ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eq = part.IndexOf('=');
            var (n, p) = eq > 0 ? (part[..eq].Trim(), part[(eq + 1)..].Trim()) : (System.IO.Path.GetFileName(part.TrimEnd('/', '\\')), part);
            if (p.Length > 0 && Directory.Exists(p)) found.Add((n, p));
        }
        var parent = config["MSP_PARENT_DIR"];
        if (!string.IsNullOrWhiteSpace(parent) && Directory.Exists(parent))
            foreach (var d in Directory.GetDirectories(parent).OrderBy(d => d, StringComparer.Ordinal))
            {
                var n = System.IO.Path.GetFileName(d);
                if (!n.StartsWith('.')) found.Add((n, d));
            }

        var used = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<(RootInfo, string)>();
        foreach (var (name, path) in found)
        {
            var id = Unsafe().Replace(name, "_");
            if (id.Length == 0) id = "root";
            for (var i = 2; !used.Add(id); i++) id = Unsafe().Replace(name, "_") + "-" + i;
            result.Add((new RootInfo(id, name, !ReadOnly), path));
        }
        return result;
    }

    public (RootInfo Info, IConfigStore Store)? Open(string id)
    {
        foreach (var (info, path) in List())
            if (info.Id == id) return (info, new DirectoryConfigStore(info.Name, path, info.CanWrite));
        return null;
    }

    [GeneratedRegex("[^A-Za-z0-9._-]")]
    private static partial Regex Unsafe();
}
