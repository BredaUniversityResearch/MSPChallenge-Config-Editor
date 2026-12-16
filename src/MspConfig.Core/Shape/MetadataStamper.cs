using System.Security.Cryptography;
using System.Text;
using MspConfig.Core.Json;

namespace MspConfig.Core.Shape;

/// <summary>The metadata the editor writes on save (design 8.3).</summary>
public static class MetadataStamper
{
    public static string DataModelHash(JObject config)
    {
        var dm = config.Get("datamodel") ?? new JObject();
        var bytes = new UTF8Encoding(false).GetBytes(JsonWriter.Pretty(dm));
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    /// <summary>Sets date_modified, editor_version, data_model_hash and errors; config_version and the rest stay as they are.</summary>
    public static void Stamp(JObject config, DateTime now, string? editorVersion)
    {
        var md = config.GetObject("metadata");
        if (md == null) { md = new JObject(); config.Set("metadata", md); }
        md.Set("date_modified", new JString(now.ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture)));
        if (!string.IsNullOrWhiteSpace(editorVersion)) md.Set("editor_version", new JString(editorVersion));
        md.Set("data_model_hash", new JString(DataModelHash(config)));
        md.Set("errors", new JNumber("0"));
    }
}
