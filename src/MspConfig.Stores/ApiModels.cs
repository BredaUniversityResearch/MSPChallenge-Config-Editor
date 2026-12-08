using System.Text.Json;
using System.Text.Json.Serialization;

namespace MspConfig.Stores;

/// <summary>A root offered by the folder service. Id is URL safe.</summary>
public sealed record RootInfo(string Id, string Name, bool CanWrite);

public static class ApiJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };
}
