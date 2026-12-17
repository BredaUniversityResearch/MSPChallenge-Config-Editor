using MspConfig.Core.Documents;
using MspConfig.Core.Json;

namespace MspConfig.Core.Editing;

/// <summary>Values the schema marks "x-as-whole" in a region document, compared with the generic's as one unit.</summary>
internal static class WholeUnits
{
    // the units sit near the top: datamodel / meta / <layer> / <key>
    private const int MaxDepth = 5;

    /// <summary>
    /// The paths (of the region document) of the units that equal the generic's value in full: the region save removes
    /// them. <paramref name="generic"/> is the pool of the region, <paramref name="final"/> its merged config.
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
                if (inGeneric != null && ImpactChecker.At(generic, inGeneric) is { } g && JEquality.Same(child, g)) found.Add(p);
            }
        }

        Walk(doc, "", 0);
        return found;
    }
}
