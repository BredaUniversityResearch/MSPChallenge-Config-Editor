using System.Text;

namespace MspConfig.Core.Json;

/// <summary>Two writers on the same DOM: the PHP-style one for files and the compact/indented Newtonsoft-style one.</summary>
public static class JsonWriter
{
    /// <summary>Port of ConfigDirectory::encode: 2 spaces, LF, final newline, "/" and non-ASCII unescaped, U+2028/9 escaped.</summary>
    public static string Pretty(JNode node)
    {
        var sb = new StringBuilder();
        Write(sb, node, 2, 0, phpStyle: true);
        sb.Append('\n');
        return sb.ToString();
    }

    /// <summary>Newtonsoft compact form: no whitespace, minimal escaping, numbers as Newtonsoft writes them.</summary>
    public static string Compact(JNode node)
    {
        var sb = new StringBuilder();
        Write(sb, node, null, 0, phpStyle: false);
        return sb.ToString();
    }

    /// <summary>Newtonsoft Formatting.Indented with the given indent width.</summary>
    public static string Indented(JNode node, int indent = 2)
    {
        var sb = new StringBuilder();
        Write(sb, node, indent, 0, phpStyle: false);
        return sb.ToString();
    }

    private static void Write(StringBuilder sb, JNode n, int? ind, int lvl, bool phpStyle)
    {
        switch (n)
        {
            case JNumber num: sb.Append(phpStyle ? num.Raw : NewtonsoftNumber(num.Raw)); break;
            case JBool b: sb.Append(b.Value ? "true" : "false"); break;
            case JNull: sb.Append("null"); break;
            case JString s: Str(sb, s.Value, phpStyle); break;
            case JObject o:
                if (o.Count == 0) { sb.Append("{}"); break; }
                sb.Append('{');
                var first = true;
                foreach (var (k, v) in o.Items)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    NewLine(sb, ind, lvl + 1);
                    Str(sb, k, phpStyle);
                    sb.Append(ind is null ? ":" : ": ");
                    Write(sb, v, ind, lvl + 1, phpStyle);
                }
                NewLine(sb, ind, lvl);
                sb.Append('}');
                break;
            case JArray a:
                if (a.Count == 0) { sb.Append("[]"); break; }
                sb.Append('[');
                for (var i = 0; i < a.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    NewLine(sb, ind, lvl + 1);
                    Write(sb, a.Items[i], ind, lvl + 1, phpStyle);
                }
                NewLine(sb, ind, lvl);
                sb.Append(']');
                break;
        }
    }

    /// <summary>
    /// How Newtonsoft writes a number it has parsed as long or double: integers as is, floats as the shortest round-trip
    /// text with a ".0" when whole (1.50 becomes 1.5, 0.0 stays 0.0). Used by the compact/indented writers only.
    /// </summary>
    public static string NewtonsoftNumber(string raw)
    {
        if (raw.AsSpan().IndexOfAny('.', 'e', 'E') < 0) return raw == "-0" ? "0" : raw;
        if (!double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d)
            || !double.IsFinite(d)) return raw;
        var t = d.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        return t.AsSpan().IndexOfAny('.', 'E') < 0 ? t + ".0" : t;
    }

    private static void NewLine(StringBuilder sb, int? ind, int lvl)
    {
        if (ind is null) return;
        sb.Append('\n').Append(' ', ind.Value * lvl);
    }

    private static void Str(StringBuilder sb, string s, bool phpStyle)
    {
        sb.Append('"');
        foreach (var c in s)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '\u2028' when phpStyle: sb.Append("\\u2028"); break;
                case '\u2029' when phpStyle: sb.Append("\\u2029"); break;
                default:
                    if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                    else sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
    }
}
