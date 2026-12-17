using System.Net;
using System.Net.Http.Json;
using MspConfig.Core.Store;

namespace MspConfig.Stores;

/// <summary>Client of the folder service (MspConfig.Server): one root of it. Base address ends at the site root.</summary>
public sealed class HttpConfigStore(HttpClient http, RootInfo root) : IConfigStore, IRemoteChecks
{
    private string Url(string tail, string? path = null, long? expected = null)
    {
        var u = $"api/roots/{Uri.EscapeDataString(root.Id)}/{tail}";
        var q = new List<string>();
        if (path != null) q.Add("path=" + Uri.EscapeDataString(path));
        if (expected != null) q.Add("expected=" + expected);
        return q.Count == 0 ? u : u + "?" + string.Join('&', q);
    }

    public string Name => root.Name;
    public StoreCapabilities Capabilities { get; } = new(root.CanWrite, root.CanWrite ? "Server folder" : "Server folder, read only");

    public static async Task<IReadOnlyList<RootInfo>> ListRootsAsync(HttpClient http, CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<RootInfo>>("api/roots", ApiJson.Options, ct) ?? new List<RootInfo>();

    public async Task<IReadOnlyList<FileInfoEntry>> ListAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<FileInfoEntry>>(Url("files"), ApiJson.Options, ct) ?? new List<FileInfoEntry>();

    public async Task<IReadOnlyList<Core.Documents.FileClass>?> GetClassesAsync(CancellationToken ct = default)
    {
        using var r = await http.GetAsync(Url("classes"), ct);
        if (r.StatusCode == HttpStatusCode.NotFound) return null;
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<List<Core.Documents.FileClass>>(ApiJson.Options, ct);
    }

    public async Task<Core.Documents.OverrideSnapshot?> GetOverridesAsync(string genericPath, CancellationToken ct = default)
    {
        using var r = await http.GetAsync(Url("overrides") + "?generic=" + Uri.EscapeDataString(genericPath), ct);
        if (r.StatusCode == HttpStatusCode.NotFound) return null;
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<Core.Documents.OverrideSnapshot>(ApiJson.Options, ct);
    }

    public async Task<Core.Editing.ImpactReportDto?> GetImpactAsync(string genericPath, string afterJson, CancellationToken ct = default)
    {
        using var body = new StringContent(afterJson, System.Text.Encoding.UTF8, "application/json");
        using var r = await http.PostAsync(Url("impact") + "?generic=" + Uri.EscapeDataString(genericPath), body, ct);
        if (r.StatusCode == HttpStatusCode.NotFound) return null;
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<Core.Editing.ImpactReportDto>(ApiJson.Options, ct);
    }

    public async Task<byte[]> ReadAsync(string path, CancellationToken ct = default)
    {
        using var r = await http.GetAsync(Url("file", path), ct);
        if (r.StatusCode == HttpStatusCode.NotFound) throw new FileNotFoundException(path);
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadAsByteArrayAsync(ct);
    }

    public async Task<long> GetLastModifiedAsync(string path, CancellationToken ct = default)
    {
        using var r = await http.GetAsync(Url("mtime", path), ct);
        if (r.StatusCode == HttpStatusCode.NotFound) throw new FileNotFoundException(path);
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<long>(ApiJson.Options, ct);
    }

    public Task<WriteResult> WriteAtomicAsync(string path, byte[] bytes, long? expectedLastModified, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Put, Url("file", path, expectedLastModified), bytes, ct);

    public Task<WriteResult> CreateAsync(string path, byte[] bytes, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, Url("file", path), bytes, ct);

    private async Task<WriteResult> SendAsync(HttpMethod method, string url, byte[] bytes, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, url) { Content = new ByteArrayContent(bytes) };
        using var r = await http.SendAsync(req, ct);
        try { return await r.Content.ReadFromJsonAsync<WriteResult>(ApiJson.Options, ct) ?? new WriteResult(WriteStatus.Failed, 0, "Empty answer."); }
        catch (System.Text.Json.JsonException) { return new WriteResult(WriteStatus.Failed, 0, $"HTTP {(int)r.StatusCode}"); }
    }
}
