using MspConfig.Core.Documents;
using MspConfig.Core.Json;

namespace MspConfig.Core.Editing;

/// <summary>Values the schema marks "x-as-whole" in a region document, compared with the generic's as one unit.</summary>
internal static class WholeUnits
{
    // the units sit near the top: datamodel / meta / <layer> / <key>
    private const int MaxDepth = 5;

    /// <summary>
    /// The paths (of the region document) of the units whose value in the merged config equals the generic's in full: the
    /// region save removes them (the region document may hold only a part of the unit; the rest is inherited).
    /// <paramref name="generic"/> is the pool of the region, <paramref name="final"/> its merged config.
    /// </summary>
    public static List<string> EqualToGeneric(JObject doc, JObject generic, JObject final)
    {
        var found = new List<string>();
        if (ConfigOpener.Schema is not { } schema) return found;

        void Walk(JNode node, string path, int depth)
        {
            if (depth > MaxDepth) return;
            var children = node switch
            {
                JObject o => o.Items.Select(kv => (kv.Key, kv.Value)).ToList(),
                JArray a => a.Items.Select((v, i) => (i.ToString(), v)).ToList(),
                _ => new List<(string, JNode)>(),
            };
            foreach (var (key, child) in children)
            {
                var p = path == "" ? key : path + "/" + key;
                if (p == "metadata") continue;
                if (!schema.IsWhole(p)) { Walk(child, p, depth + 1); continue; }
                var inGeneric = ImpactChecker.GenericPath(p, final, final, generic, doc);
                if (inGeneric != null && ImpactChecker.At(generic, inGeneric) is { } g && JEquality.Same(ImpactChecker.At(final, p), g)) found.Add(p);
            }
        }

        Walk(doc, "", 0);
        return found;
    }

    /// <summary>Sets the value at a path of a document whose parent is an object (a unit sits in a layer); false otherwise.</summary>
    public static bool Replace(JObject doc, string path, JNode value)
    {
        var cut = path.LastIndexOf('/');
        if (cut < 0 || ImpactChecker.At(doc, path[..cut]) is not JObject parent) return false;
        parent.Set(path[(cut + 1)..], value);
        return true;
    }
}
