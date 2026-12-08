using MspConfig.Core.Json;

namespace MspConfig.Core.Merge;

/// <summary>The final config as the server's merge writes it (golden run: whole floats are integers).</summary>
public static class FinalConfigWriter
{
    public static string Write(JObject merged) => JsonWriter.Pretty(ConfigOrder.Config(merged));
}
