using MspConfig.Core.Json;

namespace MspConfig.Core.Editing;

/// <summary>Applies a change to the document step by step and records it as KeyOps (so that undo is exact).</summary>
internal sealed class CommandBuilder(JObject doc, JObject pool)
{
    private readonly List<KeyOp> _ops = new();

    private void Do(KeyOp op)
    {
        op.Apply(doc);
        _ops.Add(op);
    }

    /// <summary>Writes a value at steps, creating the objects on the way. Null when the path crosses something that is no object.</summary>
    public EditCommand? Put(string[] steps, JNode value, string label, string path)
    {
        for (var i = 1; i < steps.Length; i++)
        {
            var parentPath = steps[..i];
            var cur = KeyOp.Navigate(doc, parentPath);
            if (cur == null)
            {
                if (IsArrayItem(parentPath)) return Abort(); // a layer entry must exist
                Do(new KeyOp(steps[..(i - 1)], steps[i - 1], -1, null, new JObject()));
            }
            else if (cur is not JObject && !IsMetaArray(parentPath)) return Abort();
        }
        var parent = steps[..^1];
        var key = steps[^1];
        var parentNode = steps.Length == 1 ? doc : KeyOp.Navigate(doc, parent) as JObject;
        if (parentNode == null) return Abort();
        var old = parentNode.Get(key);
        Do(new KeyOp(parent, key, old == null ? -1 : parentNode.IndexOf(key), old?.DeepClone(), value));
        return new EditCommand(label, path, _ops);
    }

    /// <summary>Removes a key and then the objects that became empty, as long as the pool has an object at that place.</summary>
    public EditCommand? Remove(string[] steps, string label, string path)
    {
        RemoveKey(steps);
        PruneEmpty(steps[..^1]);
        return _ops.Count == 0 ? null : new EditCommand(label, path, _ops);
    }

    /// <summary>Removes several keys (the pruning on save), each with its emptied parents.</summary>
    public EditCommand? RemoveMany(IEnumerable<string[]> all, string label)
    {
        foreach (var steps in all)
        {
            if (KeyOp.Navigate(doc, steps) == null) continue;
            RemoveKey(steps);
            PruneEmpty(steps[..^1]);
        }
        return _ops.Count == 0 ? null : new EditCommand(label, "", _ops);
    }

    private void RemoveKey(string[] steps)
    {
        var parent = steps[..^1];
        if ((steps.Length == 1 ? doc : KeyOp.Navigate(doc, parent) as JObject) is not JObject p || !p.Has(steps[^1])) return;
        Do(new KeyOp(parent, steps[^1], p.IndexOf(steps[^1]), p.Get(steps[^1])!.DeepClone(), null));
    }

    private void PruneEmpty(string[] path)
    {
        // never the top level (datamodel/metadata) and never a layer entry: it is the layer's membership
        while (path.Length > 1 && !IsArrayItem(path))
        {
            if (KeyOp.Navigate(doc, path) is not JObject { Count: 0 } empty) return;
            if (PoolPaths.At(pool, doc, path) is not JObject) return;
            var parent = path[..^1];
            var p = KeyOp.Navigate(doc, parent) as JObject;
            if (p == null) return;
            Do(new KeyOp(parent, path[^1], p.IndexOf(path[^1]), empty.DeepClone(), null));
            path = parent;
        }
    }

    private static bool IsMetaArray(string[] path) => path.Length == 2 && path[0] == "datamodel" && path[1] == "meta";

    private static bool IsArrayItem(string[] path) => path.Length == 3 && path[0] == "datamodel" && path[1] == "meta";

    private EditCommand? Abort()
    {
        for (var i = _ops.Count - 1; i >= 0; i--) _ops[i].Undo(doc);
        _ops.Clear();
        return null;
    }
}

/// <summary>The pool value at a path of the region document (the generic layer is found through the layer's generic name).</summary>
internal static class PoolPaths
{
    public static JNode? At(JObject pool, JObject doc, string[] steps)
    {
        JNode? cur = pool;
        for (var i = 0; i < steps.Length; i++)
        {
            if (i == 2 && steps[0] == "datamodel" && steps[1] == "meta")
            {
                if (!int.TryParse(steps[2], out var j)) return null;
                var name = (KeyOp.Navigate(doc, new[] { "datamodel", "meta", steps[2] }) as JObject)?.Get("msp_config_generic_name") as JString;
                if (name == null) return null;
                cur = (pool.GetObject("datamodel")?.GetArray("meta")?.Items ?? new())
                    .OfType<JObject>().FirstOrDefault(l => l.Get("msp_config_generic_name") is JString g && g.Value == name.Value);
            }
            else cur = (cur as JObject)?.Get(steps[i]);
            if (cur == null) return null;
        }
        return cur;
    }
}
