using Microsoft.JSInterop;
using MspConfig.Core.Store;

namespace MspConfig.Editor.UI.Services;

/// <summary>A folder picked in the browser (File System Access API, Chromium). The handle stays in fsa.js.</summary>
public sealed class FileSystemAccessStore : IConfigStore
{
    private readonly IJSObjectReference _js;
    private readonly string _id;

    private FileSystemAccessStore(IJSObjectReference js, string id, string name)
    {
        _js = js;
        _id = id;
        Name = name;
    }

    public string Name { get; }
    public StoreCapabilities Capabilities { get; } = new(true, "Browser folder");

    private sealed record Picked(string Id, string Name);
    private sealed record JsEntry(string Path, long Size, long LastModified);
    private sealed record JsWrite(string Status, long LastModified, string? Message);

    public static async Task<bool> IsSupportedAsync(IJSRuntime js)
    {
        await using var m = await js.InvokeAsync<IJSObjectReference>("import", "./_content/MspConfig.Editor.UI/fsa.js");
        return await m.InvokeAsync<bool>("isSupported");
    }

    /// <summary>Shows the folder picker (needs a user click); null when cancelled.</summary>
    public static async Task<FileSystemAccessStore?> PickAsync(IJSRuntime js)
    {
        var m = await js.InvokeAsync<IJSObjectReference>("import", "./_content/MspConfig.Editor.UI/fsa.js");
        var p = await m.InvokeAsync<Picked?>("pickFolder");
        return p == null ? null : new FileSystemAccessStore(m, p.Id, p.Name);
    }

    public async Task<IReadOnlyList<FileInfoEntry>> ListAsync(CancellationToken ct = default) =>
        (await _js.InvokeAsync<List<JsEntry>>("list", ct, _id)).Select(e => new FileInfoEntry(e.Path, e.Size, e.LastModified))
        .OrderBy(e => e.Path, StringComparer.Ordinal).ToList();

    public async Task<byte[]> ReadAsync(string path, CancellationToken ct = default)
    {
        try { return await _js.InvokeAsync<byte[]>("read", ct, _id, path); }
        catch (JSException e) when (e.Message.Contains("NotFoundError") || e.Message.Contains("could not be found"))
        { throw new FileNotFoundException(path); }
    }

    public Task<long> GetLastModifiedAsync(string path, CancellationToken ct = default) =>
        _js.InvokeAsync<long>("lastModified", ct, _id, path).AsTask();

    public async Task<WriteResult> WriteAtomicAsync(string path, byte[] bytes, long? expectedLastModified, CancellationToken ct = default) =>
        Map(await _js.InvokeAsync<JsWrite>("write", ct, _id, path, bytes, expectedLastModified));

    public async Task<WriteResult> CreateAsync(string path, byte[] bytes, CancellationToken ct = default) =>
        Map(await _js.InvokeAsync<JsWrite>("create", ct, _id, path, bytes));

    private static WriteResult Map(JsWrite w) =>
        new(Enum.TryParse<WriteStatus>(w.Status, out var s) ? s : WriteStatus.Failed, w.LastModified, w.Message);
}
