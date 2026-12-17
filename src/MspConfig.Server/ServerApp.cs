using System.IO.Compression;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.AspNetCore.StaticFiles;
using MspConfig.Core.Store;
using MspConfig.Stores;

namespace MspConfig.Server;

public static class ServerApp
{
    public static WebApplication Create(string[] args, Action<WebApplicationBuilder>? configure = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.Services.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.PropertyNamingPolicy = ApiJson.Options.PropertyNamingPolicy;
            foreach (var c in ApiJson.Options.Converters) o.SerializerOptions.Converters.Add(c);
        });
        builder.Services.AddSingleton<RootRegistry>();
        builder.Services.AddSingleton<CheckService>();
        // the override snapshot is a big JSON text; Fastest keeps the time of the compression small
        builder.Services.AddResponseCompression(o => { o.Providers.Add<BrotliCompressionProvider>(); o.Providers.Add<GzipCompressionProvider>(); });
        builder.Services.Configure<BrotliCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
        builder.Services.Configure<GzipCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
        builder.Services.AddSingleton(_ => new SchemaSource());
        builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = 64 * 1024 * 1024);
        configure?.Invoke(builder);
        var app = builder.Build();
        app.UseResponseCompression();

        var api = app.MapGroup("/api");
        api.MapGet("/roots", (RootRegistry r) => r.List().Select(x => x.Info));

        // the version of this image (build argument of the Dockerfile), written to metadata.editor_version on save
        api.MapGet("/version", () => new { version = Environment.GetEnvironmentVariable("MSP_EDITOR_VERSION") is { Length: > 0 } v && v != "dev" ? v : null });

        // the field schema (MSP_SCHEMA or the built-in copy); the client revalidates with the ETag
        api.MapGet("/schema", async (SchemaSource schema, HttpRequest req, HttpResponse res, CancellationToken ct) =>
        {
            var doc = await schema.GetAsync(ct);
            res.Headers.ETag = doc.ETag;
            res.Headers.CacheControl = "no-cache";
            res.Headers["X-Schema-Source"] = doc.Source.Replace('\r', ' ').Replace('\n', ' ');
            if (req.Headers.IfNoneMatch == doc.ETag) return Results.StatusCode(StatusCodes.Status304NotModified);
            return Results.Text(doc.Json, "application/json");
        });

        // line-delimited option lists (x-options-file) from MSP_DATA_DIR; read only, non-empty, distinct, sorted
        api.MapGet("/options/{name}", (string name) =>
        {
            var dir = Environment.GetEnvironmentVariable("MSP_DATA_DIR") ?? "/app/data";
            if (name.Length == 0 || name != Path.GetFileName(name) || name.StartsWith('.')) return Results.NotFound();
            var file = Path.Combine(dir, name);
            if (!File.Exists(file)) return Results.NotFound();
            var lines = File.ReadAllLines(file).Select(l => l.Trim()).Where(l => l.Length > 0)
                .Distinct(StringComparer.Ordinal).OrderBy(l => l, StringComparer.OrdinalIgnoreCase).ToList();
            return Results.Json(lines);
        });

        var root = api.MapGroup("/roots/{id}");
        root.MapGet("/files", async (string id, RootRegistry r, CancellationToken ct) =>
            r.Open(id) is { } o ? Results.Json(await o.Store.ListAsync(ct), ApiJson.Options) : Results.NotFound());

        root.MapGet("/file", async (string id, string path, RootRegistry r, CancellationToken ct) =>
            await Guard(r, id, async s => Results.File(await s.ReadAsync(path, ct), "application/octet-stream")));

        root.MapGet("/mtime", async (string id, string path, RootRegistry r, CancellationToken ct) =>
            await Guard(r, id, async s => Results.Json(await s.GetLastModifiedAsync(path, ct), ApiJson.Options)));

        root.MapPut("/file", async (string id, string path, long? expected, HttpRequest req, RootRegistry r, CancellationToken ct) =>
            await Guard(r, id, async s => Answer(await s.WriteAtomicAsync(path, await Body(req, ct), expected, ct))));

        root.MapPost("/file", async (string id, string path, HttpRequest req, RootRegistry r, CancellationToken ct) =>
            await Guard(r, id, async s => Answer(await s.CreateAsync(path, await Body(req, ct), ct))));

        // the kind of every file (the folder is classified once here, not file by file in the browser)
        root.MapGet("/classes", async (string id, CheckService o, CancellationToken ct) =>
            await o.ClassesAsync(id, ct) is { } c ? Results.Json(c, ApiJson.Options) : Results.NotFound());

        // the regions' overrides of a generic: the check runs here (aborting the request stops it)
        root.MapGet("/overrides", async (string id, string generic, CheckService o, CancellationToken ct) =>
            await o.SnapshotAsync(id, generic, ct) is { } s ? Results.Json(s, ApiJson.Options) : Results.NotFound());

        // what saving an edited generic would do to its regions; the body is the edited generic (JSON)
        root.MapPost("/impact", async (string id, string generic, HttpRequest req, CheckService o, CancellationToken ct) =>
        {
            using var reader = new StreamReader(req.Body, System.Text.Encoding.UTF8);
            var after = await reader.ReadToEndAsync(ct);
            try { return await o.ImpactAsync(id, generic, after, ct) is { } r ? Results.Json(r, ApiJson.Options) : Results.NotFound(); }
            catch (Core.Json.JsonParseException e) { return Results.BadRequest(e.Message); }
        });

        // The Blazor client (published output copied into wwwroot): any file type, index.html for unknown routes.
        app.UseDefaultFiles();
        app.UseStaticFiles(new StaticFileOptions
        {
            ServeUnknownFileTypes = true,
            // css/js/html are not fingerprinted: always revalidate (cheap, ETag) so a new image is not shown with old styles
            OnPrepareResponse = ctx =>
            {
                if (!ctx.Context.Request.Path.StartsWithSegments("/_framework"))
                    ctx.Context.Response.Headers.CacheControl = "no-cache";
            },
        });
        app.MapFallbackToFile("index.html");
        return app;
    }

    private static async Task<byte[]> Body(HttpRequest req, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        await req.Body.CopyToAsync(ms, ct);
        return ms.ToArray();
    }

    private static IResult Answer(WriteResult r) => Results.Json(r, ApiJson.Options, statusCode: r.Status switch
    {
        WriteStatus.Ok => 200,
        WriteStatus.Conflict or WriteStatus.Exists => 409,
        WriteStatus.NotFound => 404,
        _ => 400,
    });

    private static async Task<IResult> Guard(RootRegistry r, string id, Func<IConfigStore, Task<IResult>> action)
    {
        if (r.Open(id) is not { } o) return Results.NotFound();
        try { return await action(o.Store); }
        catch (FileNotFoundException) { return Results.NotFound(); }
        catch (UnauthorizedAccessException e) { return Results.Json(new WriteResult(WriteStatus.Failed, 0, e.Message), ApiJson.Options, statusCode: 400); }
    }
}
