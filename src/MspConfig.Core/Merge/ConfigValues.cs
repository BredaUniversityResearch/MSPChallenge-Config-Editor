using MspConfig.Core.Json;

namespace MspConfig.Core.Merge;

/// <summary>Helpers with PHP semantics (isset, ??, (string) casts) so that the ports read like the originals.</summary>
internal static class Php
{
    /// <summary>isset($o->key): present and not null.</summary>
    public static bool IsSet(JObject o, string key) => o.Get(key) is { } v && v is not JNull;

    /// <summary>(string)$value for the values a layer reference can have.</summary>
    public static string Str(JNode? n) => n switch
    {
        JString s => s.Value,
        JNumber num => num.Raw,
        JBool b => b.Value ? "1" : "",
        _ => "",
    };

    public static JNode? Clone(JNode? n) => n?.DeepClone();
}

public sealed class MergeException(string message) : Exception(message);

public static class LayerReferences
{
    public static readonly string[] SelAdditive = { "shipping_lane_layers", "port_layers", "restriction_layer_exceptions" };

    /// <summary>"NS_Wind_Farms_Implemented|0" gives "NS_Wind_Farms_Implemented".</summary>
    public static string Base(string reference)
    {
        var i = reference.IndexOf('|');
        return i < 0 ? reference : reference[..i];
    }

    public static string? PropertyName(JNode? item) =>
        item is JObject o && o.Get("property_name") is JString s ? s.Value : null;

    /// <summary>Applies translate to every layer reference in the SEL object, in place.</summary>
    public static void MapSel(JObject sel, Func<string, string> translate)
    {
        if (sel.Get("shipping_lane_layers") is JArray lanes)
            Replace(lanes, translate);
        if (sel.Get("country_border_layer") is JString cb)
            sel.Set("country_border_layer", new JString(translate(cb.Value)));
        foreach (var key in new[] { "port_layers", "restriction_layer_exceptions", "heatmap_settings" })
        {
            if (sel.Get(key) is not JArray items) continue;
            foreach (var item in items.Items)
                if (item is JObject io && io.Get("layer_name") is JString ln)
                    io.Set("layer_name", new JString(translate(ln.Value)));
        }
        if (sel.Get("risk_heatmap_settings") is JObject risk && risk.Get("restriction_layer_exceptions") is JArray ex)
            Replace(ex, translate);
    }

    private static void Replace(JArray a, Func<string, string> translate)
    {
        for (var i = 0; i < a.Count; i++)
            if (a.Items[i] is JString s)
            {
                var n = new JString(translate(s.Value));
                n.Parent = a;
                a.Items[i] = n;
            }
    }

    public static string? AdditiveItemReference(JNode item) => item switch
    {
        JString s => s.Value,
        JObject o when o.Get("layer_name") is JString ln => ln.Value,
        _ => null,
    };

    public static JArray FilterPresent(JArray items, ISet<string> present)
    {
        var r = new JArray();
        foreach (var item in items.Items)
        {
            var reference = AdditiveItemReference(item);
            if (reference == null || present.Contains(Base(reference))) r.Add(item.DeepClone());
        }
        return r;
    }

    public static List<JObject> FlattenRestrictions(JNode? restrictions)
    {
        var entries = new List<JObject>();
        if (restrictions is JObject o)
            foreach (var (_, list) in o.Items)
                if (list is JArray a)
                    entries.AddRange(a.Items.OfType<JObject>());
        return entries;
    }

    public static JObject GroupRestrictions(IEnumerable<JObject> entries)
    {
        var order = new List<string>();
        var groups = new Dictionary<string, JArray>(StringComparer.Ordinal);
        foreach (var e in entries)
        {
            var key = (e.Get("startlayer") is JNull or null ? "" : Php.Str(e.Get("startlayer"))) + "|" +
                      (e.Get("endlayer") is JNull or null ? "" : Php.Str(e.Get("endlayer")));
            if (!groups.TryGetValue(key, out var list)) { list = new JArray(); groups[key] = list; order.Add(key); }
            list.Add(e);
        }
        var o = new JObject();
        foreach (var k in order) o.Set(k, groups[k]);
        return o;
    }
}
