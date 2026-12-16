using MspConfig.Core.Documents;
using MspConfig.Core.Json;
using MspConfig.Core.Merge;

namespace MspConfig.Core.Editing;

/// <summary>
/// Restrictions: the entries a file holds itself. The view groups the entries of the final config under
/// startlayer|endlayer (generic entries first), so an entry is found again as the k-th own entry of its group, and a
/// change rewrites the file's whole restrictions object (regrouped under the keys of its entries).
/// </summary>
public sealed partial class EditSession
{
    private static bool IsRestrictionPath(string[] steps) => steps.Length >= 2 && steps[0] == "datamodel" && steps[1] == "restrictions";

    private string? RestrictionWhy(string[] steps)
    {
        if (steps.Length < 4) return null;
        var entry = Find(string.Join("/", steps[..4]));
        if (entry == null) return "There is no such restriction.";
        return !IsGeneric && entry.Origin != Origin.Region ? "This restriction comes from the generic: edit it there, or duplicate it." : null;
    }

    private ListActions? RestrictionActions(string[] steps)
    {
        if (steps.Length > 4 || Find(string.Join("/", steps)) is not { } node) return null;
        if (steps.Length < 4) return new ListActions(true, false, 0, 0, false, false, false, false, IsRestriction: true);
        var parent = Find(string.Join("/", steps[..3]));
        if (parent == null || !int.TryParse(steps[3], out var i)) return null;
        return new ListActions(false, true, i, ViewTree.Rows(parent).Count, false, false, false, false,
            IsRestriction: true, CanRemoveRestriction: RestrictionWhy(steps) == null);
    }

    private EditResult RestrictionChange(string label, string path, Func<List<JObject>, bool> mutate)
    {
        var at = new[] { "datamodel", "restrictions" };
        var clone = (KeyOp.Navigate(Document, at) as JObject)?.DeepClone() as JObject ?? new JObject();
        var flat = LayerReferences.FlattenRestrictions(clone);
        if (!mutate(flat)) return EditResult.Fail("The restriction was not found.");
        var cmd = new CommandBuilder(Document, Pool).Put(at, LayerReferences.GroupRestrictions(flat), label, path);
        return Run(cmd);
    }

    /// <summary>Position in the file's own entries of the view entry (group, index in the group), or -1.</summary>
    private int RestrictionIndex(List<JObject> flat, string group, int viewIndex)
    {
        if (Find("datamodel/restrictions/" + group) is not { } node) return -1;
        var rows = ViewTree.Rows(node);
        if (viewIndex < 0 || viewIndex >= rows.Count) return -1;
        var k = 0;
        for (var j = 0; j < viewIndex; j++)
            if (IsGeneric || rows[j].Origin == Origin.Region) k++;
        var names = IsGeneric ? null : ProvenanceBuilder.LayerNames(Document.GetObject("datamodel") ?? new JObject());
        var seen = 0;
        for (var f = 0; f < flat.Count; f++)
            if (ProvenanceBuilder.RestrictionKey(flat[f], names) == group && seen++ == k) return f;
        return -1;
    }

    private EditResult RestrictionSet(string[] steps, JNode value)
    {
        if (steps.Length != 5 || !int.TryParse(steps[3], out var vi)) return EditResult.Fail("Only the fields of a restriction can be edited.");
        var path = string.Join("/", steps);
        return RestrictionChange("Set " + path, path, flat =>
        {
            var at = RestrictionIndex(flat, steps[2], vi);
            if (at < 0) return false;
            flat[at].Set(steps[4], value.DeepClone());
            return true;
        });
    }

    /// <summary>A new restriction: a copy of the last one of the group, or (without a group) one between the first layers.</summary>
    public EditResult RestrictionAdd(string[] steps)
    {
        if (steps.Length > 3) return EditResult.Fail("Not a restriction list.");
        JObject entry;
        var group = steps.Length == 3 ? Find(string.Join("/", steps)) : null;
        if (group != null && ViewTree.Rows(group).LastOrDefault()?.Value is JObject last) entry = InFileOrder(last);
        else
        {
            var layer = LayerNames().FirstOrDefault() ?? "";
            entry = new JObject();
            entry.Set("message", new JString(""));
            entry.Set("value", new JNumber("0"));
            entry.Set("type", new JString("WARNING"));
            entry.Set("startlayer", new JString(layer));
            entry.Set("starttype", new JString(""));
            entry.Set("endlayer", new JString(layer));
            entry.Set("endtype", new JString(""));
            entry.Set("sort", new JString("Inclusion"));
        }
        return RestrictionChange("Add a restriction", string.Join("/", steps), flat => { flat.Add(entry); return true; });
    }

    private static readonly string[] EntryKeys =
        { "message", "value", "type", "startlayer", "starttype", "endlayer", "endtype", "sort" };

    /// <summary>A copy with the keys in the order the files have them (the view's copy is sorted).</summary>
    private static JObject InFileOrder(JObject e)
    {
        var r = new JObject();
        foreach (var k in EntryKeys) if (e.Get(k) is { } v) r.Set(k, v.DeepClone());
        foreach (var (k, v) in e.Items) if (!r.Has(k)) r.Set(k, v.DeepClone());
        return r;
    }

    /// <summary>A copy of an entry (also of one from the generic) as the file's own entry.</summary>
    public EditResult RestrictionDuplicate(string[] group, int index)
    {
        if (group.Length != 3 || Find(string.Join("/", group)) is not { } node) return EditResult.Fail("Not a restriction group.");
        var rows = ViewTree.Rows(node);
        if (index < 0 || index >= rows.Count || rows[index].Value is not JObject src) return EditResult.Fail("The restriction was not found.");
        return RestrictionChange("Duplicate a restriction", string.Join("/", group), flat => { flat.Add(InFileOrder(src)); return true; });
    }

    public EditResult RestrictionRemove(string[] group, int index)
    {
        if (group.Length != 3) return EditResult.Fail("Not a restriction group.");
        if (RestrictionWhy(group.Append(index.ToString()).ToArray()) is { } why) return EditResult.Fail(why);
        return RestrictionChange("Remove a restriction", string.Join("/", group), flat =>
        {
            var at = RestrictionIndex(flat, group[2], index);
            if (at < 0) return false;
            flat.RemoveAt(at);
            return true;
        });
    }
}
