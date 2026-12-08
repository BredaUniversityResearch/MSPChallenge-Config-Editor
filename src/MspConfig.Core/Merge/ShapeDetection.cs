using MspConfig.Core.Json;

namespace MspConfig.Core.Merge;

public enum ConfigShape { Invalid, Stripped, New, Old, Mixed, NoSimulations }

/// <summary>Detection of the shape (copilot task section 4) and the whole-config conversion.</summary>
public static partial class ShapeConverter
{
    public static ConfigShape Detect(JObject config)
    {
        if (IsStripped(config)) return ConfigShape.Stripped;
        var dm = config.GetObject("datamodel");
        if (dm == null) return ConfigShape.NoSimulations;
        var hasSettings = dm.Get("simulation_settings") is JObject;
        var hasLegacy = HasLegacyKeys(dm);
        if (hasSettings && !hasLegacy) return ConfigShape.New;
        if (!hasSettings && hasLegacy) return ConfigShape.Old;
        if (hasSettings && hasLegacy) return ConfigShape.Mixed;
        return ConfigShape.NoSimulations;
    }

    /// <summary>Converts a whole config (a copy); converted is true when it was in the old or mixed shape.</summary>
    public static JObject ToNewShape(JObject config, out bool converted)
    {
        var shape = Detect(config);
        converted = shape is ConfigShape.Old or ConfigShape.Mixed;
        var r = (JObject)config.DeepClone();
        if (converted && r.GetObject("datamodel") is { } dm) r.Set("datamodel", ToNewShape(dm));
        return r;
    }
}
