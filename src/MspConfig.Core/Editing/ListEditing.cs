using MspConfig.Core.Documents;
using MspConfig.Core.Schema;
using MspConfig.Core.Json;
using MspConfig.Core.Merge;

namespace MspConfig.Core.Editing;

/// <summary>What a row of the view offers in the list menu.</summary>
public sealed record ListActions(
    bool IsList, bool IsItem, int Index, int Count, bool CanReset, bool IsInfoList, bool IsInfoItem, bool CanRemoveInfo,
    bool IsNameMap = false, bool IsNameEntry = false, bool IsRestriction = false, bool CanRemoveRestriction = false);

public sealed partial class EditSession
{
    private enum EditKind { Plain, List, Info, Restriction }

    // SEL keys whose layer references the merge rewrites (generic names become region layer names): not editable yet
    private static readonly string[] SelRefKeys =
        { "shipping_lane_layers", "port_layers", "restriction_layer_exceptions", "heatmap_settings", "risk_heatmap_settings" };

    /// <summary>How a path is edited: as a plain key, inside a list (the outermost list is replaced as a whole), or as an info property.</summary>
    private EditKind Classify(string[] steps, out string? why)
    {
        why = null;
        if (steps.Length >= 2 && steps[0] == "datamodel")
        {
            if (steps[1] == "restrictions") { why = RestrictionWhy(steps); return EditKind.Restriction; }
            // a generic has no merge to rewrite the references and no region items: its lists are plain lists
            if (!IsGeneric && steps.Length > 3 && steps[1] == "simulation_settings" && steps[2] == "SEL" && SelRefKeys.Contains(steps[3]))
            { why = "These simulation settings hold layer references and are not edited here yet."; return EditKind.Plain; }
            if (!IsGeneric && steps.Length >= 4 && steps[1] == "meta" && steps[3] == "layer_info_properties") return EditKind.Info;
            if (UnitLength(steps) > 0) return EditKind.List;
        }
        return EditKind.Plain;
    }

    /// <summary>Number of steps of the outermost list on the path (the unit that a region replaces as a whole), or -1.</summary>
    private int UnitLength(string[] steps)
    {
        if (steps.Length >= 2 && steps[1] == "dependencies") return 2; // the dependencies are replaced as one set
        for (var i = 1; i < steps.Length; i++)
        {
            if (steps[1] == "meta" && i < 3) continue; // datamodel/meta is the layers array itself and meta/<j> a layer: not units
            var node = Find(string.Join("/", steps[..(i + 1)]));
            if (node is { Children: null, Value: JArray }) return i + 1;
        }
        return -1;
    }

    // ---- lists --------------------------------------------------------------------------------------------

    private EditResult ListSetValue(string[] steps, JNode value) =>
        InUnit(steps, steps, "Set " + string.Join("/", steps), (root, inner) =>
        {
            var parent = NavigateInner(root, inner[..^1]);
            switch (parent)
            {
                case JObject o: o.Set(inner[^1], value.DeepClone()); return true;
                case JArray a when int.TryParse(inner[^1], out var i) && i >= 0 && i < a.Count:
                    var n = value.DeepClone(); n.Parent = a; a.Items[i] = n; return true;
                default: return false;
            }
        });

    /// <summary>Applies a change to a copy of the unit that holds the list (the region's own, else the generic's).</summary>
    private EditResult InUnit(string[] pathSteps, string[] target, string label, Func<JNode, string[], bool> mutate)
    {
        var len = UnitLength(pathSteps);
        if (len < 0) return EditResult.Fail("This is not a list.");
        var unit = pathSteps[..len];
        var current = KeyOp.Navigate(Document, unit) ?? PoolPaths.At(Pool, Document, unit);
        if (current == null) return EditResult.Fail("The list was not found.");
        var clone = current.DeepClone();
        if (!mutate(clone, target[len..])) return EditResult.Fail("The change does not fit the list.");
        var builder = new CommandBuilder(Document, Pool);
        var pool = PoolPaths.At(Pool, Document, unit);
        var path = string.Join("/", unit);
        // a list equal to the generic's is not an override (R-EDIT-3)
        var cmd = pool != null && JEquality.Same(pool, clone) ? builder.Remove(unit, label, path) : builder.Put(unit, clone, label, path);
        if (cmd == null) return KeyOp.Navigate(Document, unit) == null ? EditResult.Done : EditResult.Fail("The value cannot be written here.");
        return Run(cmd);
    }

    private static JNode? NavigateInner(JNode root, string[] inner)
    {
        JNode? cur = root;
        foreach (var s in inner)
            cur = cur switch
            {
                JObject o => o.Get(s),
                JArray a when int.TryParse(s, out var i) && i >= 0 && i < a.Count => a.Items[i],
                _ => null,
            };
        return cur;
    }

    /// <summary>Adds an item at the end of the list. Without an item: a copy of the last one, or an empty text for an empty list.</summary>
    public EditResult ListAdd(string listPath, JNode? item = null)
    {
        var steps = Steps(listPath);
        if (IsRestrictionPath(steps)) return RestrictionAdd(steps);
        if (IsLayerList(steps) && item == null) return LayerAdd();
        if (Classify(steps, out var why) != EditKind.List) return EditResult.Fail(why ?? "This is not a list that can be edited.");
        return InUnit(steps, steps, "Add an item to " + listPath, (root, inner) =>
        {
            if (NavigateInner(root, inner) is not JArray a) return false;
            var add = item?.DeepClone() ?? (a.Count > 0 ? Blank(a.Items[^1]) : new JString(""));
            a.Add(add);
            return true;
        });
    }

    /// <summary>A new item shaped like an existing one: objects are copied, plain values start empty.</summary>
    private static JNode Blank(JNode like) => like switch
    {
        JNumber => new JNumber("0"),
        JBool => new JBool(false),
        JString => new JString(""),
        _ => like.DeepClone(),
    };

    public EditResult ListDuplicate(string listPath, int index) => IsRestrictionPath(Steps(listPath)) ? RestrictionDuplicate(Steps(listPath), index) : IsLayerList(Steps(listPath)) ? LayerDuplicate(index) : ListChange(listPath, index, "Duplicate item " + index + " of " + listPath, (a, i) =>
    {
        a.Items.Insert(i + 1, a.Items[i].DeepClone());
        a.Items[i + 1].Parent = a;
        return true;
    });

    public EditResult ListRemove(string listPath, int index) => IsRestrictionPath(Steps(listPath))
        ? RestrictionRemove(Steps(listPath), index)
        : IsLayerList(Steps(listPath))
        ? LayerChange(index, "Remove layer " + index, (a, i) => { a.Items.RemoveAt(i); return true; })
        : ListChange(listPath, index, "Remove item " + index + " of " + listPath, (a, i) =>
    {
        a.Items.RemoveAt(i);
        return true;
    });

    public EditResult ListMove(string listPath, int index, int delta) => IsLayerList(Steps(listPath))
        ? LayerChange(index, "Move layer " + index, (a, i) =>
        {
            var to = i + delta;
            if (to < 0 || to >= a.Count) return false;
            var n = a.Items[i];
            a.Items.RemoveAt(i);
            a.Items.Insert(to, n);
            return true;
        })
        : ListChange(listPath, index, "Move item " + index + " of " + listPath, (a, i) =>
    {
        var to = i + delta;
        if (to < 0 || to >= a.Count) return false;
        var n = a.Items[i];
        a.Items.RemoveAt(i);
        a.Items.Insert(to, n);
        return true;
    });

    private EditResult ListChange(string listPath, int index, string label, Func<JArray, int, bool> change)
    {
        var steps = Steps(listPath);
        if (Classify(steps, out var why) != EditKind.List) return EditResult.Fail(why ?? "This is not a list that can be edited.");
        return InUnit(steps, steps, label, (root, inner) =>
            NavigateInner(root, inner) is JArray a && index >= 0 && index < a.Count && change(a, index));
    }

    /// <summary>Drops the region's own copy of the list (and so every change made to it): the generic's list shows again.</summary>
    public EditResult ResetList(string viewPath)
    {
        var steps = Steps(viewPath);
        var len = UnitLength(steps);
        if (len < 0) return EditResult.Fail("This is not a list.");
        var unit = steps[..len];
        if (KeyOp.Navigate(Document, unit) == null) return EditResult.Done;
        var cmd = new CommandBuilder(Document, Pool).Remove(unit, "Reset " + string.Join("/", unit), string.Join("/", unit));
        return cmd == null ? EditResult.Done : Run(cmd);
    }

    /// <summary>True when a value at this path lives inside a list that the region replaces as a whole.</summary>
    public bool IsInList(string viewPath) => Classify(Steps(viewPath), out var why) == EditKind.List && why == null;

    /// <summary>What the row at this path offers: list actions on a list or on one of its items, or the info property actions.</summary>
    public ListActions? ListActionsFor(string viewPath)
    {
        var steps = Steps(viewPath);
        if (IsNameMap(viewPath) && Find(viewPath) != null) return new ListActions(false, false, 0, 0, false, false, false, false, IsNameMap: true);
        if (IsNameMapEntry(viewPath) && Find(viewPath) != null) return new ListActions(false, false, 0, 0, false, false, false, false, IsNameEntry: true);
        if (steps.Length < 2 || steps[0] != "datamodel") return null;
        var node = Find(viewPath);
        if (node == null) return null;
        if (steps[1] == "restrictions") return RestrictionActions(steps);
        if (IsLayerList(steps)) return new ListActions(true, false, 0, OwnLayers?.Count ?? 0, false, false, false, false);
        if (IsLayerItem(steps)) return new ListActions(false, true, int.Parse(steps[2]), OwnLayers?.Count ?? 0, false, false, false, false);

        if (!IsGeneric && steps.Length >= 4 && steps[1] == "meta" && steps[3] == "layer_info_properties")
        {
            if (steps.Length == 4) return new ListActions(false, false, 0, 0, false, true, false, false);
            if (steps.Length == 5 && int.TryParse(steps[4], out var k) && node.Note != null)
                return new ListActions(false, false, k, 0, false, false, true, !PoolHasProperty(steps[..4], node.Note));
            return null;
        }
        if (Classify(steps, out var why) != EditKind.List || why != null) return null;
        var parent = Find(string.Join("/", steps[..^1]));
        var isItem = parent is { Children: null, Value: JArray } && int.TryParse(steps[^1], out _);
        var isList = node is { Children: null, Value: JArray };
        if (!isItem && !isList) return null;
        var canReset = !IsGeneric && KeyOp.Navigate(Document, steps[..UnitLength(steps)]) != null;
        var index = isItem ? int.Parse(steps[^1]) : 0;
        var count = isItem ? ((JArray)parent!.Value!).Count : ((JArray)node.Value!).Count;
        return new ListActions(isList, isItem, index, count, canReset, false, false, false);
    }

    // ---- layer info properties ----------------------------------------------------------------------------

    private bool PoolHasProperty(string[] infoSteps, string name) =>
        PoolPaths.At(Pool, Document, infoSteps) is JArray a && a.Items.Any(i => LayerReferences.PropertyName(i) == name);

    /// <summary>Sets (or, without a value, resets) one field of a layer info property: only that field is written to the region.</summary>
    private EditResult InfoSet(string[] steps, JNode? value)
    {
        var name = Find(string.Join("/", steps[..5]))?.Note;
        if (name == null) return EditResult.Fail("The property was not found.");
        var infoSteps = steps[..4];
        var field = steps[5];
        var poolItem = (PoolPaths.At(Pool, Document, infoSteps) as JArray)?.Items.OfType<JObject>()
            .FirstOrDefault(i => LayerReferences.PropertyName(i) == name);
        var arr = (KeyOp.Navigate(Document, infoSteps) as JArray)?.DeepClone() as JArray ?? new JArray();
        var item = arr.Items.OfType<JObject>().FirstOrDefault(i => LayerReferences.PropertyName(i) == name);
        var label = (value == null ? "Reset " : "Set ") + string.Join("/", steps);

        if (value == null || (poolItem?.Get(field) is { } inherited && JEquality.Same(inherited, value)))
        {
            if (item == null) return EditResult.Done; // nothing of its own
            item.Remove(field);
        }
        else
        {
            if (item == null)
            {
                item = new JObject();
                item.Set("property_name", new JString(name));
                arr.Add(item);
            }
            item.Set(field, value.DeepClone());
        }
        return CommitInfo(arr, poolItem != null, infoSteps, label);
    }

    private EditResult CommitInfo(JArray arr, bool nameInPool, string[] infoSteps, string label)
    {
        // an item that only names a generic property changes nothing: drop it; no items left: drop the whole key
        for (var i = arr.Count - 1; i >= 0; i--)
            if (arr.Items[i] is JObject o && o.Count == 1 && o.Has("property_name") && PoolHasProperty(infoSteps, LayerReferences.PropertyName(o) ?? ""))
                arr.Items.RemoveAt(i);
        var builder = new CommandBuilder(Document, Pool);
        var path = string.Join("/", infoSteps);
        var cmd = arr.Count == 0 ? builder.Remove(infoSteps, label, path) : builder.Put(infoSteps, arr, label, path);
        if (cmd == null) return EditResult.Done;
        return Run(cmd);
    }

    /// <summary>Adds a property that only this region has: a copy of the layer's last property under a new name.</summary>
    public EditResult InfoAdd(string layerPath, string name)
    {
        var layer = Steps(layerPath);
        if (layer.Length != 3 || layer[1] != "meta") return EditResult.Fail("Not a layer.");
        name = name.Trim();
        if (name == "") return EditResult.Fail("The property needs a name.");
        var infoSteps = layer.Append("layer_info_properties").ToArray();
        var merged = KeyOp.Navigate(Opened.Final, infoSteps) as JArray;
        if (merged != null && merged.Items.Any(i => LayerReferences.PropertyName(i) == name)) return EditResult.Fail("This layer already has a property named " + name + ".");
        var arr = (KeyOp.Navigate(Document, infoSteps) as JArray)?.DeepClone() as JArray ?? new JArray();
        var template = merged is { Count: > 0 } ? merged.Items[^1].DeepClone() as JObject : null;
        var item = new JObject();
        item.Set("property_name", new JString(name));
        if (template != null) foreach (var (k, v) in template.Items) if (k != "property_name") item.Set(k, v);
        arr.Add(item);
        var cmd = new CommandBuilder(Document, Pool).Put(infoSteps, arr, "Add property " + name, string.Join("/", infoSteps));
        return cmd == null ? EditResult.Fail("The value cannot be written here.") : Run(cmd);
    }

    /// <summary>Removes a property that only this region has (the generic's properties cannot be removed).</summary>
    public EditResult InfoRemove(string propertyPath)
    {
        var steps = Steps(propertyPath);
        if (steps.Length != 5 || steps[3] != "layer_info_properties") return EditResult.Fail("Not a layer info property.");
        var name = Find(propertyPath)?.Note;
        var infoSteps = steps[..4];
        if (name == null || PoolHasProperty(infoSteps, name)) return EditResult.Fail("A property of the generic cannot be removed.");
        var arr = (KeyOp.Navigate(Document, infoSteps) as JArray)?.DeepClone() as JArray;
        var at = arr?.Items.FindIndex(i => LayerReferences.PropertyName(i) == name) ?? -1;
        if (arr == null || at < 0) return EditResult.Fail("The property was not found.");
        arr.Items.RemoveAt(at);
        return CommitInfo(arr, false, infoSteps, "Remove property " + name);
    }

    // ---- fields the object does not have yet ------------------------------------------------------------------

    /// <summary>The schema fields of the object at this path that it does not hold yet (and that may be set here).</summary>
    public IReadOnlyList<string> MissingFields(string objectPath)
    {
        if (ConfigOpener.Schema is not { } schema || Find(objectPath) is not { } node) return Array.Empty<string>();
        if (node.Children == null && node.Value is not JObject) return Array.Empty<string>();
        var steps = Steps(objectPath);
        if (steps.Length == 0 || steps[0] == "metadata" || Classify(steps, out var why) is var k && why != null) return Array.Empty<string>();
        if (k == EditKind.Info && steps.Length != 5) return Array.Empty<string>();
        if (k == EditKind.Restriction && steps.Length != 4) return Array.Empty<string>();
        var have = ViewTree.Rows(node).Select(r => r.Key).ToHashSet(StringComparer.Ordinal);
        return schema.PropertyNames(objectPath)
            .Where(n => !have.Contains(n) && !n.StartsWith("//", StringComparison.Ordinal))
            .Where(n => IsGeneric || k == EditKind.Restriction || schema.Lookup(objectPath + "/" + n) is { } f && (f.Overridable || f.OverridableForced))
            .ToList();
    }

    /// <summary>Adds a field the object does not hold yet, with a starting value that fits the schema.</summary>
    public EditResult AddField(string objectPath, string field)
    {
        if (!MissingFields(objectPath).Contains(field)) return EditResult.Fail("This field cannot be added here.");
        var info = ConfigOpener.Schema!.Lookup(objectPath + "/" + field);
        var value = StartValue(info);
        var steps = Steps(objectPath).Append(field).ToArray();
        var kind = Classify(steps, out _);
        if (kind == EditKind.Info) return InfoSet(steps, value);
        if (kind == EditKind.Restriction) return RestrictionSet(steps, value);
        if (kind == EditKind.List) return ListSetValue(steps, value);
        return Run(new CommandBuilder(Document, Pool).Put(steps, value, "Add " + string.Join("/", steps), string.Join("/", steps)));
    }

    private static JNode StartValue(FieldInfo? f)
    {
        if (f?.Enum is { Count: > 0 } e) return e[0].DeepClone();
        if (f == null) return new JString("");
        if (f.Types.Contains("boolean")) return new JBool(false);
        if (f.Types.Contains("integer") || f.Types.Contains("number"))
            return new JNumber((f.Minimum ?? 0).ToString("R", System.Globalization.CultureInfo.InvariantCulture));
        return new JString("");
    }
}
