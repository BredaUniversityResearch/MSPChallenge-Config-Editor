using MspConfig.Core.Schema;

namespace MspConfig.Editor.UI.Services;

/// <summary>The field schema served by the folder service (api/schema); without it every field is edited by its value type.</summary>
public sealed class SchemaService
{
    public FieldSchema? Current { get; private set; }
    /// <summary>Where the server got the schema from (MSP_SCHEMA file or URL, or the built-in copy).</summary>
    public string? Source { get; private set; }
    public string? Error { get; private set; }
    public event Action? Changed;

    public FieldInfo? Lookup(string? path) => path == null ? null : Current?.Lookup(path);

    /// <summary>Loads the schema; a change shows after "refresh list" or a reload. Failure only means no field hints.</summary>
    public async Task LoadAsync(HttpClient http)
    {
        try
        {
            using var res = await http.GetAsync("api/schema");
            if (!res.IsSuccessStatusCode) { Current = null; Error = $"api/schema answered {(int)res.StatusCode}"; }
            else
            {
                var next = FieldSchema.Parse(await res.Content.ReadAsStringAsync());
                if (Current?.Hash != next.Hash) Current = next;
                Source = res.Headers.TryGetValues("X-Schema-Source", out var v) ? v.FirstOrDefault() : null;
                Error = null;
            }
        }
        catch (Exception e) when (e is HttpRequestException or Core.Json.JsonParseException or TaskCanceledException)
        {
            Current = null;
            Error = e.Message;
        }
        Changed?.Invoke();
    }
}
