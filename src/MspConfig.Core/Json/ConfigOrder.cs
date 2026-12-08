namespace MspConfig.Core.Json;

/// <summary>Port of ConfigOrder.php: the key order of a final config, and whole floats as integers.</summary>
public static class ConfigOrder
{
    public static readonly string[] LayerKeyOrder =
    {
        "layer_name", "layer_geotype", "layer_entity_value_max", "layer_short", "layer_category",
        "layer_subcategory", "layer_download_from_geoserver", "layer_width", "layer_height", "layer_raster_material",
        "layer_raster_filter_mode", "layer_raster_color_interpolation", "layer_raster_pattern",
        "layer_raster_minimum_value_cutoff", "layer_active", "layer_selectable", "layer_editable",
        "layer_toggleable", "layer_active_on_start", "layer_green", "layer_tooltip", "layer_information",
        "layer_media", "layer_text_info", "layer_states", "layer_editing_type",
        "layer_special_entity_type", "layer_depth", "layer_property_as_type", "layer_type",
        "layer_info_properties", "layer_tags",
    };

    /// <summary>Digit-only keys first (numeric order), then ASCII-case-insensitive, then ordinal.</summary>
    public static int CompareKeys(string a, string b)
    {
        var an = IsDigits(a);
        var bn = IsDigits(b);
        if (an && bn)
        {
            // compare as numbers without overflow: strip leading zeros, then length, then text
            var x = a.TrimStart('0');
            var y = b.TrimStart('0');
            if (x.Length != y.Length) return x.Length < y.Length ? -1 : 1;
            return Math.Sign(string.CompareOrdinal(x, y));
        }
        if (an != bn) return an ? -1 : 1;
        var c = CompareAsciiFold(a, b);
        return c != 0 ? c : Math.Sign(string.CompareOrdinal(a, b));
    }

    private static bool IsDigits(string s) => s.Length > 0 && s.All(char.IsAsciiDigit);

    private static int CompareAsciiFold(string a, string b)
    {
        var n = Math.Min(a.Length, b.Length);
        for (var i = 0; i < n; i++)
        {
            int x = Fold(a[i]), y = Fold(b[i]);
            if (x != y) return x < y ? -1 : 1;
        }
        return a.Length.CompareTo(b.Length);
    }

    private static int Fold(char c) => c is >= 'A' and <= 'Z' ? c + 32 : c;

    /// <summary>A new, ordered copy. The input is not changed.</summary>
    public static JObject Config(JObject config) => (JObject)Value(config, "");

    public static JObject LayerKeys(JObject layer)
    {
        var keys = layer.Keys.ToList();
        var first = new List<string>();
        foreach (var k in new[] { "msp_config_generic_name" }.Concat(LayerKeyOrder))
            if (keys.Contains(k)) first.Add(k);
        var rest = keys.Except(first).ToList();
        rest.Sort(CompareKeys);
        var o = new JObject();
        foreach (var k in first.Concat(rest)) o.Set(k, layer.Get(k)!);
        return o;
    }

    private static JNode Value(JNode v, string path)
    {
        switch (v)
        {
            case JObject o:
            {
                var keys = o.Keys.ToList();
                keys.Sort(CompareKeys);
                // the top level starts with the header of the file
                if (path == "" && keys.Remove("metadata")) keys.Insert(0, "metadata");
                var r = new JObject();
                foreach (var k in keys) r.Set(k, Value(o.Get(k)!, path == "" ? k : path + "." + k));
                return r;
            }
            case JArray a:
            {
                var r = new JArray();
                foreach (var i in a.Items)
                    r.Add(path == "datamodel.meta" && i is JObject lo ? Layer(lo) : Value(i, path + "[]"));
                return r;
            }
            case JNumber n:
                return new JNumber(WholeFloatAsInt(n.Raw));
            default:
                return v.DeepClone();
        }
    }

    private static JObject Layer(JObject layer)
    {
        var keyed = LayerKeys(layer);
        var r = new JObject();
        foreach (var (k, v) in keyed.Items) r.Set(k, Value(v, "datamodel.meta[]." + k));
        return r;
    }

    private static string WholeFloatAsInt(string raw)
    {
        if (raw.AsSpan().IndexOfAny('.', 'e', 'E') < 0) return raw;
        if (double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d)
            && double.IsFinite(d) && Math.Floor(d) == d && Math.Abs(d) < 1e15)
            return ((long)d).ToString(System.Globalization.CultureInfo.InvariantCulture);
        // a number with a fraction is written as PHP does: shortest round-trip text (0.40 becomes 0.4)
        if (raw.AsSpan().IndexOfAny('e', 'E') < 0 && double.IsFinite(d0(raw)))
            return d0(raw).ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        return raw;
    }

    private static double d0(string raw) =>
        double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : double.NaN;
}
