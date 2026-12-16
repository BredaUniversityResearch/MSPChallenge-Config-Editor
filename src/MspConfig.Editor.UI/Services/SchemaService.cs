using System.Net.Http.Json;
using MspConfig.Core.Schema;

namespace MspConfig.Editor.UI.Services;

/// <summary>The field schema served by the folder service (api/schema); without it every field is edited by its value type.</summary>
public sealed class SchemaService
{
    public FieldSchema? Current
    {
        get => _current;
        private set { _current = value; MspConfig.Core.Documents.ConfigOpener.Schema = value; }
    }
    private FieldSchema? _current;
    /// <summary>Where the server got the schema from (MSP_SCHEMA file or URL, or the built-in copy).</summary>
    public string? Source { get; private set; }
    public string? Error { get; private set; }
    public event Action? Changed;
    private HttpClient? _http;
    private readonly Dictionary<string, IReadOnlyList<string>> _options = new();

    /// <summary>
    /// The lines of an option file (x-options-file, served by api/options/{name}: non-empty, distinct, sorted), or null when it
    /// cannot be read; a failure is not remembered, so it is tried again later.
    /// </summary>
    public async ValueTask<IReadOnlyList<string>?> OptionsAsync(string name)
    {
        if (_options.TryGetValue(name, out var cached)) return cached;
        if (_http == null) return null;
        try
        {
            var list = await _http.GetFromJsonAsync<List<string>>("api/options/" + Uri.EscapeDataString(name));
            if (list == null) return null;
            return _options[name] = list;
        }
        catch (Exception e) when (e is HttpRequestException or System.Text.Json.JsonException or TaskCanceledException) { return null; }
    }

    public FieldInfo? Lookup(string? path) => path == null ? null : Current?.Lookup(path);

    /// <summary>Display order and sections of the keys of the object at the path; the given order without a schema.</summary>
    public IReadOnlyList<(string Key, string? Section)> Layout(string parentPath, IReadOnlyList<string> keys) =>
        Current?.Layout(parentPath, keys) ?? keys.Select(k => (k, (string?)null)).ToList();

    /// <summary>Loads the schema; a change shows after "refresh list" or a reload. Failure only means no field hints.</summary>
    public async Task LoadAsync(HttpClient http)
    {
        _http = http;
        _options.Clear();
        try
        {
            var v = await http.GetFromJsonAsync<VersionInfo>("api/version");
            MspConfig.Core.Editing.ConfigSaver.EditorVersion = v?.Version;
        }
        catch (Exception e) when (e is HttpRequestException or System.Text.Json.JsonException or TaskCanceledException) { }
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

public sealed record VersionInfo(string? Version);
