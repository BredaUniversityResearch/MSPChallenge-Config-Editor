using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using MspConfig.Core.Json;

namespace MspConfig.Core.Schema;

/// <summary>
/// What the schema says about one field. Overridable ("x-overridable"): by design a region may give its own value.
/// OverridableForced ("x-overridable-forced"): not by design, but regions do override it in the data. It may stay overridden
/// (and be reset), but is not to be overridden anew. A field with neither flag is never overridden by a region.
/// Format comes from "x-format" (or "format"), Widget from "x-ui-widget".
/// </summary>
public sealed record FieldInfo(
    IReadOnlyList<string> Types, IReadOnlyList<JNode>? Enum, string? Format, string? Pattern,
    double? Minimum, double? Maximum, string? Widget, string? Description,
    IReadOnlyList<string>? EnumLabels = null, string? Reference = null, string? OptionsFile = null, string? UiLabel = null, string? ItemLabel = null,
    bool Overridable = false, bool OverridableForced = false)
{
    public bool IsInteger => Types.Contains("integer");
    public bool IsColor => Format == "color" || Widget == "color";
    public bool IsFlag => Widget == "checkbox";
}

/// <summary>
/// A reader for the subset of JSON Schema (draft 7) the config tools schema uses, to find what is known about a field:
/// properties, patternProperties, items (also the tuple form), local $ref, and oneOf for the leaf itself. Anything it does not
/// understand is ignored, so a newer schema never breaks the editor: such a field is simply edited by its value type.
/// </summary>
public sealed class FieldSchema
{
    private readonly JObject _root;

    private FieldSchema(JObject root, string hash) { _root = root; Hash = hash; }

    /// <summary>Short hash of the schema text (shown in the editor so it is clear which schema is in use).</summary>
    public string Hash { get; }
    public string? Title => _root.GetString("title");

    public static FieldSchema Parse(string json) =>
        new(JsonReader.Parse(json).Root, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)))[..10].ToLowerInvariant());

    /// <summary>The names of the properties the schema lists for the object at a path (empty when it knows none).</summary>
    public IReadOnlyList<string> PropertyNames(string path)
    {
        var node = Resolve(_root);
        foreach (var step in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            node = node == null ? null : Resolve(Step(node, step));
            if (node == null) return Array.Empty<string>();
        }
        return node!.GetObject("properties")?.Keys.ToList() ?? (IReadOnlyList<string>)Array.Empty<string>();
    }

    /// <summary>The field at a path of keys in the final config ("datamodel/meta/0/layer_geotype"); null when the schema does not know it.</summary>
    public FieldInfo? Lookup(string path)
    {
        var node = Resolve(_root);
        bool overridable = false, forced = false;
        foreach (var step in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            node = node == null ? null : Resolve(Step(node, step));
            if (node == null) return null;
            // the flags on a field count for everything below it; the nearest one wins
            if (node.Get("x-overridable") is JBool o) { overridable = o.Value; forced = false; }
            if (node.Get("x-overridable-forced") is JBool f) { forced = f.Value; overridable = false; }
        }
        return Describe(node!) with { Overridable = overridable, OverridableForced = forced };
    }

    /// <summary>
    /// The outermost value on a path that the schema marks as one unit ("x-as-whole": regions' versions of it are compared
    /// and suggested as a whole, never field by field), as a path; null when no value on the path is marked.
    /// </summary>
    public string? WholeUnit(string path)
    {
        var steps = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var node = Resolve(_root);
        for (var i = 0; i < steps.Length; i++)
        {
            node = node == null ? null : Resolve(Step(node, steps[i]));
            if (node == null) return null;
            if (node.Get("x-as-whole") is JBool { Value: true }) return string.Join("/", steps[..(i + 1)]);
        }
        return null;
    }

    /// <summary>True when the value at this path is itself the marked unit (not something inside it).</summary>
    public bool IsWhole(string path) => WholeUnit(path) is { } unit && unit == string.Join("/", path.Split('/', StringSplitOptions.RemoveEmptyEntries));


    /// <summary>
    /// The display order and sections of the keys of the object at <paramref name="parentPath"/>. Order comes from
    /// x-ui-section / x-ui-after on its properties and x-ui-sections on the object (like SQL "ALTER TABLE ... AFTER"):
    /// sections in the listed order (unlisted ones after, alphabetically), unsectioned fields first, within a section the
    /// fields without a valid "after" alphabetically, each followed by the fields placed after it. A field with
    /// x-ui-after but no section takes the section of its anchor; x-ui-first puts a field at the head of its section. Keys the schema does not know come with the
    /// unsectioned fields. Without any x-ui keyword on the object the order of <paramref name="keys"/> is kept.
    /// </summary>
    public IReadOnlyList<(string Key, string? Section)> Layout(string parentPath, IReadOnlyList<string> keys)
    {
        var node = Resolve(_root);
        foreach (var step in parentPath.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            node = node == null ? null : Resolve(Step(node, step));
            if (node == null) break;
        }
        var props = node?.GetObject("properties");
        var listed = node?.GetArray("x-ui-sections")?.Items.OfType<JString>().Select(x => x.Value).ToList() ?? new List<string>();
        bool any = props != null && props.Items.Any(p => p.Value is JObject o && (o.Get("x-ui-section") != null || o.Get("x-ui-after") != null || o.Get("x-ui-first") != null));
        if (!any && listed.Count == 0) return keys.Select(k => (k, (string?)null)).ToList();

        string? SectionOfKey(string k, int hops = 0)
        {
            if (props?.Get(k) is not JObject o || hops > 32) return null;
            if (o.GetString("x-ui-section") is { } sec) return sec;
            return o.GetString("x-ui-after") is { } a ? SectionOfKey(a, hops + 1) : null;
        }
        // all schema properties and the unknown keys, so an "after" anchor that is not present still places its followers
        var all = (props?.Items.Select(p => p.Key) ?? Enumerable.Empty<string>()).Concat(keys.Where(k => props?.Get(k) == null)).Distinct().ToList();
        string? AfterOf(string k) =>
            props?.Get(k) is JObject o && o.GetString("x-ui-after") is { } a && a != k && all.Contains(a) && SectionOfKey(a) == SectionOfKey(k) ? a : null;

        var sections = all.Select(SectionOfKey).Distinct().OrderBy(x => x == null ? -1 : listed.IndexOf(x) is var i and >= 0 ? i : listed.Count)
            .ThenBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        var present = new HashSet<string>(keys);
        var result = new List<(string, string?)>();
        foreach (var sec in sections)
        {
            var inSec = all.Where(k => SectionOfKey(k) == sec).ToList();
            var placed = new HashSet<string>();
            void Place(string k)
            {
                if (!placed.Add(k)) return;
                if (present.Contains(k)) result.Add((k, sec));
                foreach (var c in inSec.Where(c => AfterOf(c) == k).OrderBy(c => c, StringComparer.OrdinalIgnoreCase)) Place(c);
            }
            // x-ui-first fields head the section, then the other fields without an anchor
            bool First(string k) => props?.Get(k) is JObject o && o.Get("x-ui-first") is JBool { Value: true };
            foreach (var r in inSec.Where(k => AfterOf(k) == null).OrderBy(k => First(k) ? 0 : 1).ThenBy(k => k, StringComparer.OrdinalIgnoreCase)) Place(r);
            // a cycle of "after" fields has no root: keep them, alphabetically
            foreach (var r in inSec.Where(k => !placed.Contains(k)).OrderBy(k => k, StringComparer.OrdinalIgnoreCase)) Place(r);
        }
        return result;
    }

    private JObject? Step(JObject n, string step)
    {
        if (n.GetObject("properties")?.GetObject(step) is { } p) return p;
        if (n.GetObject("patternProperties") is { } pp)
            foreach (var (pattern, schema) in pp.Items)
                if (schema is JObject so && SafeMatch(pattern, step)) return so;
        if (int.TryParse(step, NumberStyles.None, CultureInfo.InvariantCulture, out var i))
        {
            if (n.Get("items") is JObject all) return all;
            if (n.Get("items") is JArray tuple && i < tuple.Count) return tuple.Items[i] as JObject;
        }
        return n.Get("additionalProperties") as JObject;
    }

    private static bool SafeMatch(string pattern, string text)
    {
        try { return Regex.IsMatch(text, pattern, RegexOptions.None, TimeSpan.FromMilliseconds(50)); }
        catch (ArgumentException) { return false; }
        catch (RegexMatchTimeoutException) { return false; }
    }

    /// <summary>Follows a local "$ref" ("#/properties/...") a few times.</summary>
    private JObject? Resolve(JObject? n)
    {
        for (var hops = 0; n != null && n.GetString("$ref") is { } r && hops < 8; hops++)
        {
            if (!r.StartsWith("#/", StringComparison.Ordinal)) return null;
            JNode? cur = _root;
            foreach (var part in r[2..].Split('/')) cur = (cur as JObject)?.Get(part.Replace("~1", "/").Replace("~0", "~"));
            n = cur as JObject;
        }
        return n;
    }

    private FieldInfo Describe(JObject n)
    {
        var types = new List<string>();
        List<JNode>? values = null;
        double? min = n.Get("minimum") is JNumber mn ? Num(mn) : null, max = n.Get("maximum") is JNumber mx ? Num(mx) : null;
        // a oneOf / anyOf at the leaf lists the accepted kinds (e.g. an integer or a name)
        foreach (var alt in new[] { n }.Concat(Alternatives(n)))
        {
            AddTypes(alt, types);
            if (alt.GetArray("enum") is { } e) (values ??= new()).AddRange(e.Items);
            if (alt != n) { min ??= alt.Get("minimum") is JNumber a ? Num(a) : null; max ??= alt.Get("maximum") is JNumber b ? Num(b) : null; }
        }
        return new FieldInfo(
            types, values, n.GetString("x-format") ?? n.GetString("format"), n.GetString("pattern"),
            min, max, n.GetString("x-ui-widget"), n.GetString("description") ?? n.GetString("title"),
            n.GetArray("x-enum-labels")?.Items.OfType<JString>().Select(x => x.Value).ToList(),
            n.GetString("x-reference"), n.GetString("x-options-file") ?? ItemsString(n, "x-options-file"), n.GetString("x-ui-label"), n.GetString("x-ui-item-label")); 
    }

    private JObject? ItemsOf(JObject n) => Resolve(n.Get("items") as JObject);
    private string? ItemsString(JObject n, string key) => ItemsOf(n)?.GetString(key);

    private IEnumerable<JObject> Alternatives(JObject n) =>
        new[] { "oneOf", "anyOf" }.SelectMany(k => n.GetArray(k)?.Items.OfType<JObject>().Select(a => Resolve(a) ?? a) ?? Enumerable.Empty<JObject>());

    private static void AddTypes(JObject n, List<string> types)
    {
        if (n.Get("type") is JString s) { if (!types.Contains(s.Value)) types.Add(s.Value); }
        else if (n.Get("type") is JArray a) foreach (var t in a.Items.OfType<JString>()) if (!types.Contains(t.Value)) types.Add(t.Value);
    }

    private static double Num(JNumber n) => double.TryParse(n.Raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0;
}
