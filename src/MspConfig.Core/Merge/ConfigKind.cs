using MspConfig.Core.Json;

namespace MspConfig.Core.Merge;

public enum ConfigKind { Other, Generic, Region, Complete, Legacy }

/// <summary>Classification by content (design 5.1, copilot task section 4) and the conversion of the old shape.</summary>
public static partial class ShapeConverter
{
    public static readonly string[] LegacyKeys = { "CEL", "REL", "SEL", "MEL" };

    public static ConfigKind Classify(JObject doc)
    {
        if (doc.Get("metadata") is not JObject || doc.GetObject("datamodel")?.Get("meta") is not JArray layers) return ConfigKind.Other;
        if (ParentChain.IsGeneric(doc)) return ConfigKind.Generic;
        if (IsStripped(doc)) return ConfigKind.Region;
        return HasLegacyKeys(doc.GetObject("datamodel")!) ? ConfigKind.Legacy : ConfigKind.Complete;
    }

    /// <summary>metadata.parent exists (any value), or any layer has msp_config_generic_name.</summary>
    public static bool IsStripped(JObject doc) =>
        doc.GetObject("metadata")?.Has("parent") == true ||
        doc.GetObject("datamodel")?.Get("meta") is JArray l && l.Items.Any(x => x is JObject o && o.Has("msp_config_generic_name"));

    public static bool HasLegacyKeys(JObject datamodel) => LegacyKeys.Any(datamodel.Has);

    /// <summary>
    /// Old and mixed shape to the new one, in place on a copy: the four keys move into simulation_settings at the place of
    /// the first of them; an old-style value replaces the same key in simulation_settings as a whole. Nothing is invented.
    /// </summary>
    public static JObject ToNewShape(JObject datamodel)
    {
        if (!HasLegacyKeys(datamodel)) return (JObject)datamodel.DeepClone();
        var settings = datamodel.Get("simulation_settings") is JObject s ? (JObject)s.DeepClone() : new JObject();
        var result = new JObject();
        var placed = datamodel.Has("simulation_settings");
        foreach (var (key, value) in datamodel.Items)
        {
            if (key == "simulation_settings") result.Set(key, settings);
            else if (LegacyKeys.Contains(key))
            {
                settings.Set(key, value.DeepClone());
                if (!placed) { result.Set("simulation_settings", settings); placed = true; }
            }
            else result.Set(key, value.DeepClone());
        }
        return result;
    }

    /// <summary>A copy of the whole config with its datamodel in the new shape.</summary>
    public static JObject ToNewShapeConfig(JObject config)
    {
        var copy = (JObject)config.DeepClone();
        if (copy.Get("datamodel") is JObject dm) copy.Set("datamodel", ToNewShape(dm));
        return copy;
    }

    /// <summary>The reasons a config in the new shape is not valid for simulations (copilot task 8), empty when fine.</summary>
    public static IEnumerable<string> SimulationProblems(JObject config)
    {
        var settings = config.GetObject("datamodel")?.Get("simulation_settings");
        if (settings is not JObject so)
        {
            yield return "datamodel.simulation_settings is missing.";
            yield break;
        }
        foreach (var name in new[] { "CEL", "SEL", "MEL" })
        {
            var v = so.Get(name);
            if (v == null) yield return $"datamodel.simulation_settings.{name} is missing.";
            else if (name == "CEL" && v is not JObject) yield return "datamodel.simulation_settings.CEL has to be an object.";
            else if (v is not (JObject or JNull)) yield return $"datamodel.simulation_settings.{name} has to be an object or null.";
        }
    }
}
