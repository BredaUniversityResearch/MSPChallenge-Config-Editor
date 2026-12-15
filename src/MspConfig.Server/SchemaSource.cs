using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace MspConfig.Server;

public sealed record SchemaDocument(string Json, string ETag, string Source);

/// <summary>
/// Where the field schema comes from: MSP_SCHEMA (a file path or an http(s) URL) when set and readable, else the copy built into
/// the image. A file is checked for changes on every request (cheap); a URL at most once a minute. Never throws: a broken
/// MSP_SCHEMA falls back to the built-in copy and says so in the source text.
/// </summary>
public sealed class SchemaSource(string? location = null, HttpClient? http = null)
{
    private const string ResourceName = "MspConfig.Server.Schema.SessionConfigJSONSchema.json";
    private static readonly TimeSpan UrlCacheTime = TimeSpan.FromMinutes(1);
    private readonly string? _location = string.IsNullOrWhiteSpace(location) ? Environment.GetEnvironmentVariable("MSP_SCHEMA") : location;
    private readonly HttpClient _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
    private readonly SemaphoreSlim _lock = new(1, 1);
    private SchemaDocument? _doc;
    private DateTime _fileTime;
    private DateTime _fetchedAt;

    public async Task<SchemaDocument> GetAsync(CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            if (string.IsNullOrWhiteSpace(_location)) return _doc ??= Build(ReadEmbedded(), "built-in");
            if (_location.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || _location.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return await FromUrlAsync(_location, ct);
            return FromFile(_location);
        }
        finally { _lock.Release(); }
    }

    private SchemaDocument FromFile(string path)
    {
        try
        {
            var time = File.GetLastWriteTimeUtc(path);
            if (_doc != null && time == _fileTime && _doc.Source.StartsWith("file", StringComparison.Ordinal)) return _doc;
            var json = File.ReadAllText(path, Encoding.UTF8);
            _fileTime = time;
            return _doc = Build(json, "file " + path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Fallback($"MSP_SCHEMA {path} could not be read: {e.Message}");
        }
    }

    private async Task<SchemaDocument> FromUrlAsync(string url, CancellationToken ct)
    {
        if (_doc != null && _doc.Source.StartsWith("url", StringComparison.Ordinal) && DateTime.UtcNow - _fetchedAt < UrlCacheTime) return _doc;
        try
        {
            var json = await _http.GetStringAsync(url, ct);
            _fetchedAt = DateTime.UtcNow;
            return _doc = Build(json, "url " + url);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            // keep serving the last good copy of the URL, if there was one
            if (_doc != null && _doc.Source.StartsWith("url", StringComparison.Ordinal)) return _doc;
            return Fallback($"MSP_SCHEMA {url} could not be fetched: {e.Message}");
        }
    }

    private SchemaDocument Fallback(string why) => Build(ReadEmbedded(), "built-in (" + why + ")");

    private static SchemaDocument Build(string json, string source) =>
        new(json, "\"" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)))[..16].ToLowerInvariant() + "\"", source);

    private static string ReadEmbedded()
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("The built-in schema is missing from the server assembly.");
        using var r = new StreamReader(s, Encoding.UTF8);
        return r.ReadToEnd();
    }
}
