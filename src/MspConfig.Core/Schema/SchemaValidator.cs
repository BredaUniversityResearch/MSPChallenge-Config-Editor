using System.Collections.Concurrent;
using System.Globalization;
using MspConfig.Core.Documents;
using MspConfig.Core.Json;

namespace MspConfig.Core.Schema;

/// <summary>
/// Checks the values of a document against the schema: enum, minimum, maximum and integer. It only looks at the values that
/// are there (no "required"), and at what the editor can show per field; the config tools do the complete check.
/// </summary>
public static class SchemaValidator
{
    // the field of a path with its list indexes taken out, per schema: a document has thousands of items with the same fields
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FieldSchema, ConcurrentDictionary<string, FieldInfo?>> Caches = new();

    public static List<Issue> Validate(FieldSchema schema, JObject doc)
    {
        var issues = new List<Issue>();
        var cache = Caches.GetOrCreateValue(schema);
        Walk(schema, cache, doc, "", "", issues);
        return issues;
    }

    private static void Walk(FieldSchema schema, ConcurrentDictionary<string, FieldInfo?> cache, JNode node, string path, string shape, List<Issue> into)
    {
        switch (node)
        {
            case JObject o:
                foreach (var (k, v) in o.Items)
                    Walk(schema, cache, v, path == "" ? k : path + "/" + k, shape == "" ? k : shape + "/" + k, into);
                break;
            case JArray a:
                for (var i = 0; i < a.Items.Count; i++)
                    Walk(schema, cache, a.Items[i], path + "/" + i.ToString(CultureInfo.InvariantCulture), shape + "/0", into);
                break;
            case JNull:
                break;
            default:
                var field = cache.GetOrAdd(shape, _ => schema.Lookup(path));
                if (field != null) Check(field, node, path, into);
                break;
        }
    }

    private static void Check(FieldInfo f, JNode v, string path, List<Issue> into)
    {
        void Err(string code, string msg) => into.Add(new Issue(IssueSeverity.Error, code, path, msg));
        if (v is JNumber n)
        {
            if (!double.TryParse(n.Raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return;
            if (f.IsInteger && !f.Types.Contains("number") && Math.Floor(d) != d) { Err("schema_integer", $"{n.Raw} is not a whole number."); return; }
            if (f.Minimum is { } lo && d < lo) Err("schema_minimum", $"{n.Raw} is below the minimum {Fmt(lo)}.");
            else if (f.Maximum is { } hi && d > hi) Err("schema_maximum", $"{n.Raw} is above the maximum {Fmt(hi)}.");
        }
        if (f.Enum is { Count: > 0 } allowed && !allowed.Any(a => JEquality.Same(a, v)))
        {
            var list = string.Join(", ", allowed.Select(a => a is JString s ? s.Value : a.ToString()));
            Err("schema_enum", $"\"{(v is JString js ? js.Value : v.ToString())}\" is not one of: {list}.");
        }
    }

    private static string Fmt(double d) => d.ToString("R", CultureInfo.InvariantCulture);
}
