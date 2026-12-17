using MspConfig.Core.Documents;
using MspConfig.Core.Json;
using MspConfig.Core.Merge;

namespace MspConfig.Core.Editing;

public sealed record EditResult(bool Ok, string? Error = null)
{
    public static readonly EditResult Done = new(true);
    public static EditResult Fail(string why) => new(false, why);
}

/// <summary>
/// The editing state of one open region or generic (design 7): commands on the document with undo/redo, and the
/// re-merged, labelled view after each of them. Edits go to the open document only; the pool is read only.
/// A generic without parent has an empty pool: all its values are its own, and its view carries no labels.
/// </summary>
public sealed partial class EditSession
{
    private readonly List<EditCommand> _stack = new();
    private int _pos, _savedPos;
    private JObject _original;

    private readonly JObject _emptyPool = new();

    private EditSession(OpenedConfig opened)
    {
        Opened = opened;
        _original = (JObject)opened.Document.DeepClone();
    }

    /// <summary>Starts a session for a region whose parent chain resolved, or a generic without parent; null otherwise.</summary>
    public static EditSession? Open(OpenedConfig opened)
    {
        if (opened is { Kind: ConfigKind.Region, Pool: not null, ShowLabels: true }) return new EditSession(opened);
        if (opened is { Kind: ConfigKind.Generic, ShowLabels: false, Entry.IsTemplate: false } && !HasParent(opened.Document))
            return new EditSession(opened);
        return null;
    }

    private static bool HasParent(JObject doc)
    {
        try { return ParentChain.ParentOf(doc) != null; }
        catch (ParentProblemException) { return true; }
    }

    /// <summary>True for a generic: the pool is empty and every value of the document is its own.</summary>
    public bool IsGeneric => Opened.Kind == ConfigKind.Generic;

    public OpenedConfig Opened { get; private set; }
    public FileEntry Entry => Opened.Entry;
    public JObject Document => Opened.Document;
    public JObject Pool => Opened.Pool ?? _emptyPool;
    /// <summary>The document as it was opened (what the impact check compares against).</summary>
    public JObject OriginalDocument => _original;

    /// <summary>
    /// The layer names a field with x-reference "layer" can point to: the layers of this config (in a generic their
    /// msp_config_generic_name, otherwise layer_name), in file order and without doubles.
    /// </summary>
    public IReadOnlyList<string> LayerNames()
    {
        var key = IsGeneric ? "msp_config_generic_name" : "layer_name";
        var names = new List<string>();
        if (Document.GetObject("datamodel")?.Get("meta") is JArray meta)
            foreach (var layer in meta.Items)
                if (layer is JObject o && o.GetString(key) is { Length: > 0 } name && !names.Contains(name)) names.Add(name);
        return names;
    }
    /// <summary>The generic layer names a region layer can be linked to (msp_config_generic_name of the layers of its parents).</summary>
    public IReadOnlyList<string> GenericLayerNames()
    {
        var names = new List<string>();
        if (!IsGeneric && Pool.GetObject("datamodel")?.Get("meta") is JArray meta)
            foreach (var layer in meta.Items)
                if (layer is JObject o && o.GetString("msp_config_generic_name") is { Length: > 0 } name && !names.Contains(name)) names.Add(name);
        return names;
    }
    public bool Dirty => _pos != _savedPos;
    public bool CanUndo => _pos > 0;
    public bool CanRedo => _pos < _stack.Count;
    public string? UndoLabel => CanUndo ? _stack[_pos - 1].Label : null;
    public string? RedoLabel => CanRedo ? _stack[_pos].Label : null;

    /// <summary>Paths of the document that differ from what was opened (metadata excluded), for the changes list.</summary>
    public IReadOnlyList<string> ChangedPaths()
    {
        var list = new List<string>();
        Diff(_original, Document, "", list);
        return list;
    }

    internal static void Diff(JNode? a, JNode? b, string path, List<string> into)
    {
        if (a is JObject x && b is JObject y)
        {
            foreach (var k in x.Keys.Concat(y.Keys).Distinct())
            {
                if (path == "" && k == "metadata") continue;
                Diff(x.Get(k), y.Get(k), path == "" ? k : path + "/" + k, into);
            }
        }
        else if (a is JArray p && b is JArray q && p.Count == q.Count)
        {
            for (var i = 0; i < p.Count; i++) Diff(p.Items[i], q.Items[i], path + "/" + i, into);
        }
        else if (!JEquality.Same(a, b)) into.Add(path);
    }

    // ---- what can be edited -------------------------------------------------------------------------------

    /// <summary>Finds the node of a view path: through the labelled tree, and one level at a time into plain values.</summary>
    public ViewNode? Find(string viewPath)
    {
        var node = Opened.View;
        foreach (var step in Steps(viewPath))
        {
            node = node == null ? null : ViewTree.Rows(node).FirstOrDefault(c => c.Key == step);
            if (node == null) return null;
        }
        return node;
    }

    private static string[] Steps(string path) => path.Split('/', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Why a view path cannot be edited (null when it can): single values, also inside lists, not in metadata.</summary>
    public string? WhyNotEditable(string viewPath)
    {
        var steps = Steps(viewPath);
        if (steps.Length == 0 || steps[0] == "metadata") return "The metadata is not edited here.";
        var kind = Classify(steps, out var why);
        if (why != null) return why;
        if (kind == EditKind.Plain)
            for (var i = 1; i < steps.Length; i++)
            {
                var isLayerIndex = i == 2 && steps[0] == "datamodel" && steps[1] == "meta";
                // a number is a plain key in an object (like layer_type/0); only a list that is not editable blocks
                if (!isLayerIndex && int.TryParse(steps[i], out _) && Find(string.Join("/", steps[..i]))?.Value is JArray)
                    return "This list cannot be edited here yet.";
            }
        var node = Find(viewPath);
        if (node == null) return "There is no such value.";
        if (node.Children != null || node.Value is JObject or JArray) return "Only single values can be edited.";
        if (kind == EditKind.Info && steps.Length != 6) return "Only the fields of a layer info property can be edited.";
        if (kind == EditKind.Restriction && steps.Length != 5) return "Only the fields of a restriction can be edited.";
        return null;
    }

    // ---- commands -----------------------------------------------------------------------------------------

    /// <summary>Sets a value. Typing the inherited value removes the override instead (R-EDIT-3).</summary>
    public EditResult Set(string viewPath, JNode value, string? label = null)
    {
        if (WhyNotEditable(viewPath) is { } why) return EditResult.Fail(why);
        var steps = Steps(viewPath);
        var kind = Classify(steps, out _);
        if (kind == EditKind.Info) return InfoSet(steps, value);
        if (kind == EditKind.Restriction) return RestrictionSet(steps, value);
        if (kind == EditKind.List) return ListSetValue(steps, value);
        var node = Find(viewPath)!;
        // what the generic has here: the labelled value, or the value itself when it is not overridden
        var inherited = node.Inherited ?? (node.Origin == Origin.Generic ? node.Value : null);
        if (inherited != null && JEquality.Same(inherited, value) && !IsAlwaysRegion(steps)) return Reset(viewPath);
        if (JEquality.Same(node.Value, value) && node.Origin != Origin.Generic && node.Origin != Origin.None) return EditResult.Done;
        return Run(new CommandBuilder(Document, Pool).Put(steps, value, label ?? "Set " + viewPath, viewPath));
    }

    /// <summary>Makes a generic value (also a whole object such as a layer_type style) the given one, e.g. a suggestion.</summary>
    public EditResult ApplyValue(string path, JNode value) =>
        IsGeneric ? SetWhole(path, value, "Apply common value at " + path) : EditResult.Fail("Only a generic config takes a suggested value.");

    /// <summary>Sets an object or list (a value marked x-as-whole) in one piece, in a generic or a region.</summary>
    public EditResult SetWhole(string path, JNode value, string? label = null)
    {
        var steps = Steps(path);
        if (steps.Length == 0 || steps[0] == "metadata") return EditResult.Fail("The metadata is not edited here.");
        return Run(new CommandBuilder(Document, Pool).Put(steps, value.DeepClone(), label ?? "Set " + path, path));
    }

    public EditResult SetNone(string viewPath) => Set(viewPath, JNull.Create(), "Set " + viewPath + " to NULL");

    /// <summary>Removes the region's own value so that the inherited one shows again.</summary>
    public EditResult Reset(string viewPath)
    {
        if (WhyNotEditable(viewPath) is { } why) return EditResult.Fail(why);
        var steps = Steps(viewPath);
        var kind = Classify(steps, out _);
        if (IsGeneric) return EditResult.Fail("A generic has nothing to reset to.");
        if (kind == EditKind.Restriction) return EditResult.Fail("A restriction has no generic value to reset to.");
        if (kind == EditKind.Info) return InfoSet(steps, null);
        if (kind == EditKind.List) return ResetList(viewPath);
        if (KeyOp.Navigate(Document, steps) == null) return EditResult.Done; // nothing of its own
        return Run(new CommandBuilder(Document, Pool).Remove(steps, "Reset " + viewPath, viewPath));
    }

    /// <summary>Removes everything the region has at this path, also an object or list (a value marked x-as-whole).</summary>
    public EditResult ResetWhole(string viewPath)
    {
        if (IsGeneric) return EditResult.Fail("A generic has nothing to reset to.");
        var steps = Steps(viewPath);
        if (steps.Length == 0 || steps[0] == "metadata") return EditResult.Fail("The metadata is not edited here.");
        if (KeyOp.Navigate(Document, steps) == null) return EditResult.Done; // nothing of its own
        return Run(new CommandBuilder(Document, Pool).Remove(steps, "Reset " + viewPath, viewPath));
    }

    public static bool IsAlwaysRegion(string[] steps) =>
        steps.Length == 4 && steps[0] == "datamodel" && steps[1] == "meta" && ProvenanceBuilder.AlwaysRegionLayerKeys.Contains(steps[3]);

    private EditResult Run(EditCommand? cmd)
    {
        if (cmd == null) return EditResult.Fail("The value cannot be written here.");
        Push(cmd);
        return EditResult.Done;
    }

    internal void Push(EditCommand cmd)
    {
        if (_pos < _stack.Count) _stack.RemoveRange(_pos, _stack.Count - _pos);
        if (_savedPos > _pos) _savedPos = -1; // the saved state can no longer be reached by undo/redo
        _stack.Add(cmd);
        _pos++;
        Remerge();
    }

    public bool Undo()
    {
        if (!CanUndo) return false;
        var cmd = _stack[--_pos];
        for (var i = cmd.Ops.Count - 1; i >= 0; i--) cmd.Ops[i].Undo(Document);
        Remerge();
        return true;
    }

    public bool Redo()
    {
        if (!CanRedo) return false;
        foreach (var op in _stack[_pos++].Ops) op.Apply(Document);
        Remerge();
        return true;
    }

    internal EditCommand? LastCommand => _pos > 0 ? _stack[_pos - 1] : null;

    /// <summary>Takes back a command made in another session (the undo of a saved quick edit); one step on this stack.</summary>
    internal void ApplyInverseOf(EditCommand cmd)
    {
        for (var i = cmd.Ops.Count - 1; i >= 0; i--) cmd.Ops[i].Undo(Document);
        Push(new EditCommand("Undo " + cmd.Label, cmd.Path, Array.Empty<KeyOp>()));
    }

    internal void MarkSaved()
    {
        _savedPos = _pos;
        _original = (JObject)Document.DeepClone(); // later changes are counted from what is on disk now
    }

    /// <summary>Builds the view again from the document (after a save changed the metadata).</summary>
    internal void Refresh() => Remerge();

    private void Remerge() => Opened = IsGeneric
        ? ConfigOpener.RebuildPlain(Entry, Document)
        : ConfigOpener.Rebuild(Entry, Document, Pool, Opened.Chain);
}
