using System.Text;
using MspConfig.Core.Json;
using MspConfig.Core.Merge;
using MspConfig.Core.Scriban;

namespace MspConfig.Core.Documents;

public enum IssueSeverity { Error, Warning, Info }

/// <summary>A finding about an open config. Path is "/" separated keys into the view ("" for the whole config).</summary>
public sealed record Issue(IssueSeverity Severity, string Code, string Path, string Message, JNode? Suggested = null);

/// <summary>A config opened read only: the document, its labelled final view, and what is wrong with it.</summary>
public sealed class OpenedConfig
{
    public required FileEntry Entry { get; init; }
    public ConfigKind Kind { get; init; }
    public JObject Document { get; init; } = new();
    /// <summary>The final config (region merged over its generics); the document itself for the other kinds.</summary>
    public JObject Final { get; init; } = new();
    /// <summary>Labelled tree of Final. Without a parent chain every node is Origin.Region.</summary>
    public ViewNode? View { get; init; }
    /// <summary>True when the provenance labels mean something (a region with a resolved parent chain).</summary>
    public bool ShowLabels { get; init; }
    /// <summary>File names of the generics, root first.</summary>
    public IReadOnlyList<string> Chain { get; init; } = Array.Empty<string>();
    public bool ConvertedFromLegacy { get; init; }
    /// <summary>The merge of the parent chain (regions only); what the editor compares edits against.</summary>
    public JObject? Pool { get; init; }
    public List<Issue> Issues { get; } = new();

    public bool IsAcknowledged(Issue i) => ConfigOpener.Acks.Contains(Entry.Path, i);
    /// <summary>The issues that are not acknowledged.</summary>
    public IEnumerable<Issue> Open => Issues.Where(i => !IsAcknowledged(i));

    /// <summary>Counts the issues that are not acknowledged.</summary>
    public int Count(IssueSeverity s) => Open.Count(i => i.Severity == s);
}

public static class ConfigOpener
{
    /// <summary>The schema the values are checked against when a config is opened or edited; null: no value checks.</summary>
    public static Core.Schema.FieldSchema? Schema { get; set; }

    /// <summary>The issues the user acknowledged.</summary>
    public static IssueAcks Acks { get; } = new();

    public static async Task<OpenedConfig> OpenAsync(ConfigSet set, FileEntry entry, CancellationToken ct = default, bool validate = true)
    {
        JObject doc;
        IParentSource source;
        try { (doc, source) = await set.LoadWithParentsAsync(entry.Path, ct); }
        catch (ParentProblemException e)
        {
            return Failed(entry, e.Message, "parent_" + e.Code.ToString().ToLowerInvariant(), ParentPath(e));
        }
        catch (JsonParseException e) { return Failed(entry, e.Message, "json_syntax"); }

        var issues = new List<Issue>();
        OpenedConfig result;
        switch (entry.Kind)
        {
            case ConfigKind.Region:
                result = OpenRegion(entry, doc, source, issues);
                break;
            case ConfigKind.Legacy:
            {
                var converted = ShapeConverter.ToNewShapeConfig(doc);
                issues.Add(new Issue(IssueSeverity.Info, "legacy_shape", "", "Old format: converted to the current format in memory; it is written that way when saved."));
                result = Plain(entry, converted, converted: true);
                break;
            }
            default:
                result = Plain(entry, doc, converted: false);
                break;
        }

        return Complete(result, entry, doc, issues, validate);
    }

    private static OpenedConfig Complete(OpenedConfig result, FileEntry entry, JObject doc, List<Issue> issues, bool validate = true)
    {
        if (entry.Kind is ConfigKind.Region or ConfigKind.Generic && ConfigSet.HasScribanKey(doc))
            issues.Add(new Issue(IssueSeverity.Error, "scriban_in_split", "", "A //scriban_ field in a region or generic config would reach the server through the split."));
        result.Issues.AddRange(issues);
        if (result.View != null) ViewIssues(result.View, "", result.Issues);
        // a region file is checked by its own values: a wrong value of a generic is the generic's problem
        if (validate && Schema is { } schema && result.View != null)
            result.Issues.AddRange(Core.Schema.SchemaValidator.Validate(schema, result.Kind == ConfigKind.Region ? result.Document : result.Final));
        return result;
    }

    /// <summary>Merges and labels a region document again after an edit (same result as opening it).</summary>
    public static OpenedConfig Rebuild(FileEntry entry, JObject doc, JObject pool, IReadOnlyList<string> chain)
    {
        var issues = new List<Issue>();
        return Complete(BuildRegion(entry, doc, pool, chain, issues), entry, doc, issues);
    }

    /// <summary>Opens a document without parent again after an edit (a generic): the same as opening it.</summary>
    public static OpenedConfig RebuildPlain(FileEntry entry, JObject doc)
    {
        var issues = new List<Issue>();
        return Complete(Plain(entry, doc, converted: false), entry, doc, issues);
    }

    private static OpenedConfig OpenRegion(FileEntry entry, JObject doc, IParentSource source, List<Issue> issues)
    {
        JObject pool;
        try { pool = ParentChain.PoolOf(source, doc, entry.Path); }
        catch (ParentProblemException e)
        {
            issues.Add(new Issue(IssueSeverity.Error, "parent_" + e.Code.ToString().ToLowerInvariant(), ParentPath(e), e.Message));
            return Plain(entry, doc, converted: false, kind: ConfigKind.Region);
        }
        var chain = new List<string>();
        var name = ParentChain.ParentOf(doc);
        for (var i = 0; name != null && i < ParentChain.MaxDepth; i++)
        {
            chain.Insert(0, name);
            var p = source.PathsOf(name);
            name = p.Count == 1 ? ParentChain.ParentOf(source.Load(p[0])) : null;
        }
        return BuildRegion(entry, doc, pool, chain, issues);
    }

    private static OpenedConfig BuildRegion(FileEntry entry, JObject doc, JObject pool, IReadOnlyList<string> chain, List<Issue> issues)
    {
        var warnings = new List<string>();
        JObject merged;
        try { merged = RegionMerger.Merge(pool, doc, warnings); }
        catch (MergeException e)
        {
            issues.Add(new Issue(IssueSeverity.Error, "merge", "", e.Message));
            return Plain(entry, doc, converted: false, kind: ConfigKind.Region, pool: pool);
        }
        foreach (var w in warnings) issues.Add(new Issue(IssueSeverity.Warning, "unresolved_reference", "", w));
        return new OpenedConfig
        {
            Entry = entry, Kind = ConfigKind.Region, Document = doc, Final = merged, Pool = pool,
            View = ProvenanceBuilder.Build(pool, doc, merged), ShowLabels = true, Chain = chain,
        };
    }

    private static OpenedConfig Plain(FileEntry entry, JObject doc, bool converted, ConfigKind? kind = null, JObject? pool = null) => new()
    {
        Pool = pool,
        Entry = entry, Kind = kind ?? entry.Kind, Document = doc, Final = doc, View = ViewTree.Root(doc), ShowLabels = false,
        ConvertedFromLegacy = converted,
    };

    /// <summary>Where a parent problem lives: the parent field, or the metadata when the field is missing.</summary>
    private static string ParentPath(ParentProblemException e) =>
        e.Code == ParentProblemCode.Required ? "metadata" : "metadata/parent";

    private static OpenedConfig Failed(FileEntry entry, string message, string code, string path = "")
    {
        var o = new OpenedConfig { Entry = entry, Kind = entry.Kind };
        o.Issues.Add(new Issue(IssueSeverity.Error, code, path, message));
        return o;
    }

    /// <summary>Info items that the save would clean up.</summary>
    private static void ViewIssues(ViewNode n, string path, List<Issue> into)
    {
        foreach (var c in n.Children ?? new())
        {
            var p = path == "" ? c.Key : path + "/" + c.Key;
            if (c.Origin == Origin.Overridden && c.SameAsInherited)
                into.Add(new Issue(IssueSeverity.Info, "same_as_generic", p, "Equals the generic value; removed from the region file when saved."));
            else if (c.Origin == Origin.None && c.Inherited == null)
                into.Add(new Issue(IssueSeverity.Info, "null_without_generic", p, "null, and the generic has nothing here; not stored when saved."));
            if (c.Children != null) ViewIssues(c, p, into);
        }
    }
}
