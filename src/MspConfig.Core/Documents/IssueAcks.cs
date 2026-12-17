namespace MspConfig.Core.Documents;

/// <summary>
/// Issues the user has acknowledged ("known, will not be fixed"). An issue is identified by the workspace (Scope), the file,
/// its code, path and message, so it comes back when the problem changes. Acknowledged issues do not block a save.
/// </summary>
public sealed class IssueAcks
{
    private readonly HashSet<string> _keys = new(StringComparer.Ordinal);

    /// <summary>The workspace the open file belongs to; part of every key.</summary>
    public string Scope { get; set; } = "";
    public event Action? Changed;

    public IReadOnlyCollection<string> Keys => _keys;

    private string KeyOf(string file, Issue i) => string.Join("\n", Scope, file, i.Code, i.Path, i.Message);

    public bool Contains(string file, Issue i) => _keys.Count > 0 && _keys.Contains(KeyOf(file, i));

    public void Set(string file, Issue i, bool acknowledged)
    {
        if (acknowledged ? _keys.Add(KeyOf(file, i)) : _keys.Remove(KeyOf(file, i))) Changed?.Invoke();
    }

    /// <summary>Replaces the set (the stored keys); does not raise Changed.</summary>
    public void Load(IEnumerable<string> keys) { _keys.Clear(); foreach (var k in keys) _keys.Add(k); }
}
