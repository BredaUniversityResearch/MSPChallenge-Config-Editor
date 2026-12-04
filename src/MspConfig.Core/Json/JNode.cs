using System.Text;

namespace MspConfig.Core.Json;

/// <summary>Mutable JSON DOM with ordered, ordinal (case-sensitive) keys and raw number text.</summary>
public abstract class JNode
{
    public JNode? Parent { get; internal set; }

    public abstract JNode DeepClone();

    public override string ToString() => JsonWriter.Compact(this);
}

public sealed class JObject : JNode
{
    private readonly List<string> _keys = new();
    private readonly Dictionary<string, JNode> _map = new(StringComparer.Ordinal);

    public IReadOnlyList<string> Keys => _keys;
    public int Count => _keys.Count;
    public IEnumerable<KeyValuePair<string, JNode>> Items => _keys.Select(k => new KeyValuePair<string, JNode>(k, _map[k]));

    public JNode? Get(string key) => _map.GetValueOrDefault(key);
    public bool Has(string key) => _map.ContainsKey(key);

    public JNode? this[string key] => Get(key);

    /// <summary>Keeps the position when the key exists, appends otherwise.</summary>
    public void Set(string key, JNode node)
    {
        if (_map.TryGetValue(key, out var old)) old.Parent = null; else _keys.Add(key);
        _map[key] = node;
        node.Parent = this;
    }

    public void Insert(int index, string key, JNode node)
    {
        if (_map.ContainsKey(key)) Remove(key);
        _keys.Insert(Math.Min(index, _keys.Count), key);
        _map[key] = node;
        node.Parent = this;
    }

    public bool Remove(string key)
    {
        if (!_map.Remove(key, out var old)) return false;
        old.Parent = null;
        _keys.Remove(key);
        return true;
    }

    public int IndexOf(string key) => _keys.IndexOf(key);

    public string? GetString(string key) => Get(key) is JString s ? s.Value : null;
    public JObject? GetObject(string key) => Get(key) as JObject;
    public JArray? GetArray(string key) => Get(key) as JArray;

    public override JNode DeepClone()
    {
        var o = new JObject();
        foreach (var (k, v) in Items) o.Set(k, v.DeepClone());
        return o;
    }
}

public sealed class JArray : JNode
{
    public List<JNode> Items { get; } = new();
    public int Count => Items.Count;

    public void Add(JNode n)
    {
        n.Parent = this;
        Items.Add(n);
    }

    public override JNode DeepClone()
    {
        var a = new JArray();
        foreach (var i in Items) a.Add(i.DeepClone());
        return a;
    }
}

public sealed class JString(string value) : JNode
{
    public string Value { get; } = value;
    public override JNode DeepClone() => new JString(Value);
}

public sealed class JNumber(string raw) : JNode
{
    /// <summary>The number exactly as read (or as typed).</summary>
    public string Raw { get; } = raw;

    public override JNode DeepClone() => new JNumber(Raw);

    /// <summary>
    /// Equality text: a whole number below 1e15 is its integer text (5 equals 5.0), others the shortest round-trip double.
    /// </summary>
    public string Canonical()
    {
        var plain = Raw.AsSpan().IndexOfAny('.', 'e', 'E') < 0;
        if (plain) return Raw == "-0" ? "0" : Raw;
        if (!double.TryParse(Raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d))
            return Raw;
        if (double.IsFinite(d) && Math.Floor(d) == d && Math.Abs(d) < 1e15)
            return ((long)d).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return d.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
    }
}

public sealed class JBool(bool value) : JNode
{
    public bool Value { get; } = value;
    public override JNode DeepClone() => new JBool(Value);
}

public sealed class JNull : JNode
{
    public static JNull Create() => new();
    public override JNode DeepClone() => new JNull();
}

public static class JEquality
{
    /// <summary>Structural equality: objects ignore key order, numbers compare canonically.</summary>
    public static bool Same(JNode? a, JNode? b)
    {
        switch (a, b)
        {
            case (null, null): return true;
            case (JNull, JNull): return true;
            case (JBool x, JBool y): return x.Value == y.Value;
            case (JString x, JString y): return x.Value == y.Value;
            case (JNumber x, JNumber y): return x.Canonical() == y.Canonical();
            case (JArray x, JArray y):
                return x.Count == y.Count && x.Items.Zip(y.Items).All(p => Same(p.First, p.Second));
            case (JObject x, JObject y):
                return x.Count == y.Count && x.Keys.All(k => y.Has(k) && Same(x.Get(k), y.Get(k)));
            default: return false;
        }
    }
}
