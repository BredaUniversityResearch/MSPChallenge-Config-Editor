using MspConfig.Core.Json;
using MspConfig.Core.Merge;

namespace MspConfig.Core.Documents;

/// <summary>Builds view nodes for documents without provenance, and opens one level of a value on demand.</summary>
public static class ViewTree
{
    /// <summary>The top level of a document: one node per key, each as an unexpanded value (Origin.Region).</summary>
    public static ViewNode Root(JObject doc)
    {
        var root = new ViewNode { Key = "", Origin = Origin.Container, Value = doc, Children = new() };
        foreach (var (k, v) in doc.Items) root.Children.Add(new ViewNode { Key = k, Value = v, Origin = Origin.Region });
        return root;
    }

    public static bool CanOpen(ViewNode n) =>
        n.Children != null || n.Value is JObject { Count: > 0 } || n.Value is JArray { Count: > 0 };

    /// <summary>
    /// The rows of the next column for a node: its labelled children, or for a value the view did not break up
    /// (an object or list), one row per entry carrying the node's own label.
    /// </summary>
    public static IReadOnlyList<ViewNode> Rows(ViewNode n)
    {
        if (n.Children != null) return n.Children;
        var list = new List<ViewNode>();
        if (n.Value is JObject o)
            foreach (var (k, v) in o.Items) list.Add(Child(n, k, v));
        else if (n.Value is JArray a)
            for (var i = 0; i < a.Count; i++) list.Add(Child(n, i.ToString(), a.Items[i]));
        return list;
    }

    private static ViewNode Child(ViewNode parent, string key, JNode value) => new()
    {
        Key = key, Value = value,
        // inside a value the label of the whole value applies; None and Container have no meaning below it
        Origin = parent.Origin is Origin.None or Origin.Container ? Origin.Region : parent.Origin,
    };

    /// <summary>A short caption for a row: the layer name, property name, ... of an object, else the key.</summary>
    public static string Caption(ViewNode n, string? labelKey = null)
    {
        // the field the schema names for the items of this list (x-ui-item-label), then the general guesses
        if (labelKey != null && n.Value is JObject lo && lo.Get(labelKey) is { } lv and (JString or JNumber))
        {
            var t = lv is JString ls ? ls.Value : ((JNumber)lv).Raw;
            if (t.Length > 0) return n.Key + "  " + t;
        }
        if (n.Value is JObject o)
            foreach (var k in CaptionKeys)
                if (o.Get(k) is JString s && s.Value.Length > 0) return n.Key + "  " + s.Value;
        if (n.Note != null && n.Value is JObject) return n.Key + "  " + n.Note;
        return n.Key;
    }

    private static readonly string[] CaptionKeys =
        { "layer_name", "property_name", "displayName", "name", "msp_config_generic_name", "region", "id" };

    /// <summary>A one line text for a value: scalars as written, containers as a count.</summary>
    public static string Summary(JNode? v) => v switch
    {
        null => "",
        JString s => s.Value,
        JNumber n => n.Raw,
        JBool b => b.Value ? "true" : "false",
        JNull => "null",
        JObject o => o.Count == 1 ? "1 key" : o.Count + " keys",
        JArray a => a.Count == 1 ? "1 item" : a.Count + " items",
        _ => "",
    };

    public static bool IsScribanKey(string key) => key.StartsWith("//scriban_", StringComparison.Ordinal);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<JNode, object> ScribanCache = new();
    private static readonly object Yes = new(), No = new();

    /// <summary>True when a //scriban_ key sits anywhere below the node (its own key does not count).</summary>
    public static bool HasScribanBelow(ViewNode n)
    {
        if (n.Value != null) return Contains(n.Value);
        return n.Children?.Any(c => IsScribanKey(c.Key) || HasScribanBelow(c)) == true;
    }

    private static bool Contains(JNode v)
    {
        if (v is not (JObject or JArray)) return false;
        if (ScribanCache.TryGetValue(v, out var known)) return known == Yes;
        var found = v switch
        {
            JObject o => o.Items.Any(kv => IsScribanKey(kv.Key) || Contains(kv.Value)),
            JArray a => a.Items.Any(Contains),
            _ => false,
        };
        ScribanCache.Add(v, found ? Yes : No);
        return found;
    }
}
