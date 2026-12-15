using MspConfig.Core.Json;

namespace MspConfig.Core.Editing;

/// <summary>
/// One change to one key of one object of a document: the whole edit model is a list of these, so undo is exact
/// (the key comes back at its old position). A step of ParentPath is an object key, or an index into an array.
/// </summary>
public sealed record KeyOp(string[] ParentPath, string Key, int OldIndex, JNode? Old, JNode? New)
{
    public void Apply(JObject root) => Set(root, New, Old);

    public void Undo(JObject root) => Set(root, Old, New);

    private void Set(JObject root, JNode? target, JNode? current)
    {
        var parent = Navigate(root, ParentPath) as JObject
            ?? throw new InvalidOperationException("Edit path no longer exists: " + string.Join("/", ParentPath));
        if (target == null) parent.Remove(Key);
        else if (parent.Has(Key)) parent.Set(Key, target);
        else if (current == null && OldIndex < 0) parent.Set(Key, target);
        else parent.Insert(OldIndex < 0 ? parent.Count : OldIndex, Key, target);
    }

    public static JNode? Navigate(JNode root, IEnumerable<string> steps)
    {
        var cur = root;
        foreach (var s in steps)
        {
            cur = cur switch
            {
                JObject o => o.Get(s) ?? null!,
                JArray a when int.TryParse(s, out var i) && i >= 0 && i < a.Count => a.Items[i],
                _ => null!,
            };
            if (cur == null) return null;
        }
        return cur;
    }
}

public sealed record EditCommand(string Label, string Path, IReadOnlyList<KeyOp> Ops);
