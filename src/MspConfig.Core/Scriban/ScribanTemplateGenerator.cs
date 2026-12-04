using System.Text;
using System.Text.RegularExpressions;
using MspConfig.Core.Json;

namespace MspConfig.Core.Scriban;

/// <summary>
/// Port of Unity's ScribanDataManager.GenerateScribanTemplateFromJson. Pure function, no I/O. The quirks of the original
/// are kept on purpose (design 8A.4, decision D15). Oracle: scriban_reference.py.
/// </summary>
public static class ScribanTemplateGenerator
{
    private const string ArrayKey = "//scriban_for_loop_array_name";
    private const string ElementKey = "//scriban_for_loop_element_name";
    private const string LoopsKey = "//scriban_for_loops";
    private const string IncludeKey = "//scriban_include_file";
    private const string EndLine = "\n{{ if !for.last }},{{ end }}{{- end }}\n";

    private sealed class Rec(string search, string replace)
    {
        public string Search = search;
        public string Replace = replace;
    }

    private sealed class PathNode
    {
        public Rec? Value;
        public readonly Dictionary<string, PathNode> Children = new(); // insertion ordered, like .NET's Dictionary without removals
        public PathNode? Parent;
    }

    /// <summary>
    /// Returns the text of the .json.scriban file, or null when the document has no for-loop (Unity writes no file then).
    /// </summary>
    /// <param name="doc">The complete config (template).</param>
    /// <param name="includeText">Text of the include file, or null (missing or not named).</param>
    public static string? Generate(JObject doc, string? includeText)
    {
        var data = JsonWriter.Compact(doc);
        var reps = new List<KeyValuePair<string, Rec>>();
        Collect(doc, reps, "");
        if (reps.Count == 0) return null;

        var root = new PathNode();
        foreach (var (path, rec) in reps)
        {
            var cur = root;
            foreach (var part in path.Split('.'))
            {
                if (!cur.Children.TryGetValue(part, out var child))
                {
                    child = new PathNode { Parent = cur };
                    cur.Children[part] = child;
                }
                cur = child;
            }
            cur.Value = rec;
        }

        foreach (var leaf in Leaves(root))
        {
            for (var node = leaf; node != null; node = node.Parent)
            {
                if (node.Value == null) continue;
                var v = node.Value;
                data = data.Replace(v.Search, v.Replace, StringComparison.Ordinal);
                for (var p = node.Parent; p != null; p = p.Parent)
                {
                    if (p.Value == null) continue;
                    p.Value.Search = p.Value.Search.Replace(v.Search, v.Replace, StringComparison.Ordinal);
                    p.Value.Replace = p.Value.Replace.Replace(v.Search, v.Replace, StringComparison.Ordinal);
                    break;
                }
            }
        }

        if (!string.IsNullOrEmpty(includeText)) data = includeText + data;
        data = CountriesHeader(FindEezLayer(doc)) + data;
        return RemoveInputLines(data);
    }

    /// <summary>The name of the include file (root field), or null.</summary>
    public static string? IncludeFileName(JObject doc)
    {
        var dm = doc.GetObject("datamodel");
        var n = dm?.GetString(IncludeKey) ?? doc.GetString(IncludeKey);
        return string.IsNullOrEmpty(n) ? null : n;
    }

    /// <summary>The first layer tagged both Polygon and EEZ, or null.</summary>
    public static JObject? FindEezLayer(JObject doc)
    {
        var meta = doc.GetObject("datamodel")?.GetArray("meta");
        if (meta == null) return null;
        foreach (var l in meta.Items)
        {
            if (l is not JObject lo || lo.GetArray("layer_tags") is not { } tags) continue;
            var names = tags.Items.OfType<JString>().Select(t => t.Value).ToHashSet();
            if (names.Contains("Polygon") && names.Contains("EEZ")) return lo;
        }
        return null;
    }

    private static string CountriesHeader(JObject? eez)
    {
        if (eez == null) return "";
        var arr = new JArray();
        if (eez.Get("layer_type") is JObject types)
        {
            foreach (var (_, t) in types.Items)
            {
                if (t is not JObject to || to.Get("countryCode") is not { } code || code is JNull) continue;
                var c = new JObject();
                c.Set("Code", code.DeepClone());
                c.Set("Name", to.Get("displayName")?.DeepClone() ?? JNull.Create());
                c.Set("Id", to.Get("value")?.DeepClone() ?? JNull.Create());
                arr.Add(c);
            }
        }
        return "{{-\n_Countries = " + JsonWriter.Compact(arr) + "\n-}}\n";
    }

    private static List<PathNode> Leaves(PathNode n)
    {
        var l = new List<PathNode>();
        if (n.Children.Count == 0) l.Add(n);
        else foreach (var c in n.Children.Values) l.AddRange(Leaves(c));
        return l;
    }


    private static Rec MakeRec(JNode item, string element, string array) =>
        new(JsonWriter.Compact(item), $"\n{{{{- for {element} in {array} }}}}\n" + JsonWriter.Indented(item) + EndLine);

    private static void Collect(JObject obj, List<KeyValuePair<string, Rec>> reps, string path)
    {
        var b = path + (path.Length > 0 ? "." : "");
        foreach (var (key, value) in obj.Items.ToList())
        {
            if (key == LoopsKey && value is JObject loops)
            {
                foreach (var (lk, lv) in loops.Items)
                {
                    if (!obj.Has(lk) || lv is not JObject lf) continue;
                    if (lf.GetString(ArrayKey) is not { } arr || lf.GetString(ElementKey) is not { } el) continue;
                    if (obj.Get(lk) is JArray items && items.Count > 0)
                        reps.Add(new(b + lk, MakeRec(items.Items[0], el, arr)));
                }
            }

            if (value is not JArray list)
            {
                if (value is JObject o) Collect(o, reps, b + key);
                continue;
            }
            for (var i = 0; i < list.Count; i++)
            {
                if (list.Items[i] is not JObject f) continue;
                if (!f.Has(ArrayKey) || !f.Has(ElementKey))
                {
                    Collect(f, reps, b + key + "." + i);
                    continue;
                }
                if (f.GetString(ArrayKey) is not { } a || f.GetString(ElementKey) is not { } e) continue;
                reps.Add(new(b + key + "." + i, MakeRec(f, e, a)));
            }
        }
    }

    private static readonly Regex ArrayRx = new(
        @",\s*""//scriban_for_loop_array_name"":\s*"".*?""(?:,\s*""//scriban_for_loop_element_name"":\s*"".*?"")?");
    private static readonly Regex LoopsRx = new(
        @",\s*""//scriban_for_loops"":\s*\{(?>[^{}]+|\{(?<depth>)|\}(?<-depth>))*(?(depth)(?!))\}");
    private static readonly Regex IncludeRx = new(@",\s*""//scriban_include_file"":\s*""[^""]*""");

    public static string RemoveInputLines(string s) =>
        IncludeRx.Replace(LoopsRx.Replace(ArrayRx.Replace(s, ""), ""), "");

    /// <summary>UTF-8 without BOM, as Unity's File.WriteAllText writes it.</summary>
    public static byte[] ToBytes(string text) => new UTF8Encoding(false).GetBytes(text);
}
