using System.Text.RegularExpressions;
using MspConfig.Core.Json;

namespace MspConfig.Core.Merge;

public enum ParentProblemCode { Missing, Ambiguous, Loop, TooDeep, NotGeneric, InvalidName, Required }

public sealed class ParentProblemException(ParentProblemCode code, string message, string? parent = null) : Exception(message)
{
    public ParentProblemCode Code { get; } = code;
    public string? Parent { get; } = parent;
}

/// <summary>Where the parents are: implemented by the open folder (files by name) or by tests.</summary>
public interface IParentSource
{
    /// <summary>Relative paths of every .json file whose name (without extension) is name.</summary>
    IReadOnlyList<string> PathsOf(string name);

    JObject Load(string path);
}

/// <summary>Port of ConfigParents.php and ParentLocator.php.</summary>
public static class ParentChain
{
    public const int MaxDepth = 8;
    private static readonly Regex NameRx = new("^[A-Za-z0-9_-]+$", RegexOptions.CultureInvariant);

    public static bool IsValidParentName(string name) => NameRx.IsMatch(name);

    /// <summary>Every layer has msp_config_generic_name and none has layer_name (or there are no layers).</summary>
    public static bool IsGeneric(JObject doc)
    {
        if (doc.GetObject("datamodel")?.Get("meta") is not JArray layers) return false;
        return layers.Items.All(l => l is JObject lo && Php.IsSet(lo, "msp_config_generic_name") && !Php.IsSet(lo, "layer_name"));
    }

    public static bool NeedsParent(JObject config) =>
        config.GetObject("datamodel")?.Get("meta") is JArray layers &&
        layers.Items.Any(l => l is JObject lo && Php.IsSet(lo, "msp_config_generic_name"));

    public static string? ParentOf(JObject config)
    {
        var p = config.GetObject("metadata")?.Get("parent");
        if (p is null or JNull) return null;
        if (p is not JString s || !IsValidParentName(s.Value))
            throw new ParentProblemException(ParentProblemCode.InvalidName,
                "metadata.parent has to be the name of a file without the extension, letters, digits, _ and - only: " + p,
                p is JString ps ? ps.Value : null);
        return s.Value;
    }

    /// <summary>The chain of generics, root first.</summary>
    public static List<JObject> Chain(IParentSource source, string name, string label = "the config")
    {
        var chain = new List<(string Name, JObject Doc)>();
        string? current = name;
        var from = label;
        while (current != null)
        {
            if (chain.Any(c => c.Name == current))
                throw new ParentProblemException(ParentProblemCode.Loop,
                    $"The parents of {label} loop: {string.Join(" -> ", chain.Select(c => c.Name).Append(current))}", current);
            if (chain.Count >= MaxDepth)
                throw new ParentProblemException(ParentProblemCode.TooDeep, $"{Cap(label)} has more than {MaxDepth} levels of parents.");
            var paths = source.PathsOf(current);
            if (paths.Count > 1)
            {
                var shown = paths.OrderBy(p => p, StringComparer.Ordinal).ToList();
                throw new ParentProblemException(ParentProblemCode.Ambiguous,
                    $"The parent \"{current}\" is ambiguous: {string.Join(" and ", shown)} have that name. The name of a file has to be unique in the tree.", current);
            }
            if (paths.Count == 0)
                throw new ParentProblemException(ParentProblemCode.Missing,
                    $"The parent \"{current}\" of {from} was not found: {current}.json is needed.", current);
            var doc = source.Load(paths[0]);
            AssertGeneric(current, doc);
            chain.Add((current, doc));
            from = "\"" + current + "\"";
            current = ParentOf(doc);
        }
        chain.Reverse();
        return chain.Select(c => c.Doc).ToList();
    }

    /// <summary>The pool of generic layers and sections of a config: its parents merged, root first.</summary>
    public static JObject PoolOf(IParentSource source, JObject config, string label = "the config")
    {
        var parent = ParentOf(config);
        if (parent == null)
        {
            if (NeedsParent(config))
                throw new ParentProblemException(ParentProblemCode.Required,
                    $"{Cap(label)} has layers that refer to a generic layer (msp_config_generic_name), but no metadata.parent that says which generic config has them.");
            return EmptyPool();
        }
        JObject? pool = null;
        foreach (var g in Chain(source, parent, label))
            pool = pool == null ? g : RegionMerger.MergeGeneric(pool, g);
        return pool ?? EmptyPool();
    }

    private static void AssertGeneric(string name, JObject generic)
    {
        if (generic.GetObject("datamodel")?.Get("meta") is not JArray layers) return;
        for (var i = 0; i < layers.Count; i++)
            if (layers.Items[i] is not JObject lo || !Php.IsSet(lo, "msp_config_generic_name"))
                throw new ParentProblemException(ParentProblemCode.NotGeneric,
                    $"\"{name}\" cannot be a parent: layer {i} has no msp_config_generic_name (a parent only holds generic layers).", name);
    }

    private static JObject EmptyPool()
    {
        var pool = new JObject();
        var dm = new JObject();
        dm.Set("meta", new JArray());
        pool.Set("datamodel", dm);
        return pool;
    }

    private static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}
