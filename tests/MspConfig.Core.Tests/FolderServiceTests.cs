using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using MspConfig.Core.Documents;
using MspConfig.Core.Merge;
using MspConfig.Core.Store;
using MspConfig.Server;
using MspConfig.Stores;
using static MspConfig.Core.Tests.T;

namespace MspConfig.Core.Tests;

/// <summary>A temp folder per test, deleted afterwards.</summary>
public abstract class TempFolderTest : IDisposable
{
    protected string Dir { get; } = Path.Combine(Path.GetTempPath(), "mspcfg-" + Guid.NewGuid().ToString("N")[..8]);

    protected TempFolderTest() => Directory.CreateDirectory(Dir);

    protected string Put(string rel, string text, string? dir = null)
    {
        var full = Path.Combine(dir ?? Dir, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text, Utf8);
        return full;
    }

    public void Dispose()
    {
        try { Directory.Delete(Dir, true); } catch { /* best effort */ }
        GC.SuppressFinalize(this);
    }
}

public class DirectoryConfigStoreTests : TempFolderTest
{
    private DirectoryConfigStore Store(bool canWrite = true) => new("t", Dir, canWrite);

    [Fact]
    public async Task Lists_config_files_recursively_and_skips_hidden_folders()
    {
        Put("a.json", "{}"); Put("sub/b.json", "{}"); Put("sub/b.json.scriban", "x"); Put("c.txt", "x");
        Put(".git/x.json", "{}"); Put("node_modules/y.json", "{}");
        var list = await Store().ListAsync();
        Assert.Equal("a.json,sub/b.json,sub/b.json.scriban", string.Join(",", list.Select(f => f.Path)));
        Assert.True(list.All(f => f.LastModified > 1_600_000_000_000));
    }

    [Fact]
    public async Task Reads_and_writes_atomically_with_a_time_check()
    {
        Put("a.json", "{\"a\":1}");
        var s = Store();
        var t = await s.GetLastModifiedAsync("a.json");
        Assert.Equal(WriteStatus.Conflict, (await s.WriteAtomicAsync("a.json", Utf8.GetBytes("x"), t - 5000)).Status);
        Assert.Equal("{\"a\":1}", Utf8.GetString(await s.ReadAsync("a.json")));
        var ok = await s.WriteAtomicAsync("a.json", Utf8.GetBytes("{\"a\":2}"), t);
        Assert.True(ok.Ok);
        Assert.Equal("{\"a\":2}", File.ReadAllText(Path.Combine(Dir, "a.json")));
        Assert.Empty(Directory.GetFiles(Dir, "*.tmp"));
    }

    [Fact]
    public async Task Create_makes_folders_and_refuses_existing_files()
    {
        var s = Store();
        Assert.True((await s.CreateAsync("new/dir/x.json", Utf8.GetBytes("{}"))).Ok);
        Assert.Equal(WriteStatus.Exists, (await s.CreateAsync("new/dir/x.json", Utf8.GetBytes("{}"))).Status);
    }

    [Fact]
    public async Task Read_only_folder_refuses_writes()
    {
        Put("a.json", "{}");
        Assert.Equal(WriteStatus.Failed, (await Store(false).WriteAtomicAsync("a.json", new byte[1], null)).Status);
        Assert.Equal(WriteStatus.Failed, (await Store(false).CreateAsync("b.json", new byte[1])).Status);
    }

    [Theory]
    [InlineData("../outside.json")]
    [InlineData("sub/../../outside.json")]
    [InlineData("/etc/passwd.json")]
    [InlineData("a.txt")]
    public async Task Paths_outside_the_root_or_of_other_types_are_refused(string path)
    {
        Put("a.txt", "x");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Store().ReadAsync(path));
        Assert.Equal(WriteStatus.Failed, (await Store().WriteAtomicAsync(path, new byte[1], null)).Status);
    }

    [Fact]
    public async Task Links_are_not_listed_or_followed()
    {
        var outside = Path.Combine(Path.GetTempPath(), "mspcfg-out-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(outside);
        try
        {
            Put("secret.json", "{}", outside);
            try { Directory.CreateSymbolicLink(Path.Combine(Dir, "link"), outside); }
            catch { return; } // no permission to create links here (Windows without developer mode)
            Assert.Empty(await Store().ListAsync());
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Store().ReadAsync("link/secret.json"));
        }
        finally { Directory.Delete(outside, true); }
    }
}

public class FolderServiceTests : TempFolderTest, IAsyncLifetime
{
    private WebApplication _app = null!;
    private HttpClient _http = null!;

    private string Parent => Path.Combine(Dir, "parent");

    public async Task InitializeAsync()
    {
        Put("one/gen.json", Generic, Parent);
        Put("one/regions/r.json", Region, Parent);
        Put("two/full.json", """{"metadata":{},"datamodel":{"meta":[],"simulation_settings":{}}}""", Parent);
        Put("extra/x.json", "{}", Dir);
        _app = ServerApp.Create(Array.Empty<string>(), b =>
        {
            b.WebHost.UseUrls("http://127.0.0.1:0");
            b.Configuration["MSP_PARENT_DIR"] = Parent;
            b.Configuration["MSP_ROOTS"] = "extra=" + Path.Combine(Dir, "extra");
            b.Logging.ClearProviders();
        });
        await _app.StartAsync();
        _http = new HttpClient { BaseAddress = new Uri(_app.Urls.First()) };
    }

    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    [Fact]
    public async Task Overrides_are_checked_on_the_server_and_a_second_check_reads_only_what_changed()
    {
        var old = Core.Documents.ConfigOpener.Schema; // the server sets the schema of the process
        try
        {
            var first = await _http.GetFromJsonAsync<OverrideSnapshot>("api/roots/one/overrides?generic=gen.json", ApiJson.Options);
            Assert.Equal(1, first!.RegionsChecked);
            Assert.Equal(1, first.RegionsRebuilt);
            Assert.Contains(first.At, a => a.Path == "datamodel/meta/0/layer_short");

            var again = await _http.GetFromJsonAsync<OverrideSnapshot>("api/roots/one/overrides?generic=gen.json", ApiJson.Options);
            Assert.Equal(0, again!.RegionsRebuilt);

            Put("one/regions/r.json", Region + " ", Parent);
            File.SetLastWriteTimeUtc(Path.Combine(Parent, "one/regions/r.json"), DateTime.UtcNow.AddMinutes(1));
            var changed = await _http.GetFromJsonAsync<OverrideSnapshot>("api/roots/one/overrides?generic=gen.json", ApiJson.Options);
            Assert.Equal(1, changed!.RegionsRebuilt);

            Assert.Equal(System.Net.HttpStatusCode.NotFound, (await _http.GetAsync("api/roots/one/overrides?generic=nope.json")).StatusCode);
            Assert.Equal(System.Net.HttpStatusCode.NotFound, (await _http.GetAsync("api/roots/one/overrides?generic=regions/r.json")).StatusCode);
        }
        finally { Core.Documents.ConfigOpener.Schema = old; }
    }

    [Fact]
    public async Task The_impact_of_an_edited_generic_is_checked_on_the_server()
    {
        var old = Core.Documents.ConfigOpener.Schema;
        try
        {
            var edited = Generic.Replace("\"polygon\"", "\"point\"");
            using var body = new StringContent(edited, Encoding.UTF8, "application/json");
            var res = await _http.PostAsync("api/roots/one/impact?generic=gen.json", body);
            res.EnsureSuccessStatusCode();
            var report = (await res.Content.ReadFromJsonAsync<Core.Editing.ImpactReportDto>(ApiJson.Options))!;
            var region = Assert.Single(report.Regions);
            Assert.Equal("regions/r.json", region.Region);
            Assert.True(region.Changed > 0);

            using var broken = new StringContent("{", Encoding.UTF8, "application/json");
            Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await _http.PostAsync("api/roots/one/impact?generic=gen.json", broken)).StatusCode);
            using var other = new StringContent(edited, Encoding.UTF8, "application/json");
            Assert.Equal(System.Net.HttpStatusCode.NotFound, (await _http.PostAsync("api/roots/one/impact?generic=nope.json", other)).StatusCode);
        }
        finally { Core.Documents.ConfigOpener.Schema = old; }
    }

    [Fact]
    public async Task The_server_classifies_the_folder_in_one_call()
    {
        var classes = (await _http.GetFromJsonAsync<List<FileClass>>("api/roots/one/classes", ApiJson.Options))!;
        Assert.Equal(ConfigKind.Generic, classes.Single(c => c.Path == "gen.json").Kind);
        Assert.Equal(ConfigKind.Region, classes.Single(c => c.Path == "regions/r.json").Kind);
        Assert.All(classes, c => Assert.NotEqual(ClassifyStatus.Pending, c.Status));
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await _http.GetAsync("api/roots/nope/classes")).StatusCode);
    }

    [Fact]
    public async Task Roots_come_from_MSP_ROOTS_and_every_sub_folder_of_the_parent()
    {
        var roots = await HttpConfigStore.ListRootsAsync(_http);
        Assert.Equal("extra,one,two", string.Join(",", roots.Select(r => r.Id)));
    }

    [Fact]
    public async Task A_folder_added_under_the_parent_shows_up_without_a_restart()
    {
        Directory.CreateDirectory(Path.Combine(Parent, "three"));
        Assert.Contains("three", (await HttpConfigStore.ListRootsAsync(_http)).Select(r => r.Id));
    }

    private async Task<HttpConfigStore> Root(string id) =>
        new(_http, (await HttpConfigStore.ListRootsAsync(_http)).First(r => r.Id == id));

    [Fact]
    public async Task ConfigSet_works_over_http_like_over_a_folder()
    {
        var set = new ConfigSet(await Root("one"));
        await set.ScanAsync();
        await set.ClassifyAllAsync();
        Assert.Equal("gen.json,regions/r.json", string.Join(",", set.Entries.Select(e => e.Path)));
        Assert.Equal(MspConfig.Core.Merge.ConfigKind.Generic, set.Find("gen.json")!.Kind);
        Assert.Equal("r", set.UsedBy("gen").Single().Name);
    }

    [Fact]
    public async Task Write_over_http_checks_the_time_and_refuses_stale_writes()
    {
        var s = await Root("two");
        var t = await s.GetLastModifiedAsync("full.json");
        var stale = await s.WriteAtomicAsync("full.json", Utf8.GetBytes("{}"), t - 5000);
        Assert.Equal(WriteStatus.Conflict, stale.Status);
        var ok = await s.WriteAtomicAsync("full.json", Utf8.GetBytes("{\"x\":1}"), t);
        Assert.True(ok.Ok);
        Assert.Equal("{\"x\":1}", File.ReadAllText(Path.Combine(Parent, "two", "full.json")));
        Assert.Equal(WriteStatus.Exists, (await s.CreateAsync("full.json", new byte[0])).Status);
        Assert.True((await s.CreateAsync("sub/new.json", Utf8.GetBytes("{}"))).Ok);
    }

    [Fact]
    public async Task Bad_paths_and_unknown_roots_are_refused()
    {
        var s = await Root("one");
        await Assert.ThrowsAnyAsync<Exception>(() => s.ReadAsync("../two/full.json"));
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await _http.GetAsync("api/roots/nope/files")).StatusCode);
        Assert.Equal(WriteStatus.Failed, (await s.WriteAtomicAsync("../x.json", new byte[1], null)).Status);
    }

    [Fact]
    public async Task Missing_file_is_a_FileNotFoundException()
    {
        var s = await Root("one");
        await Assert.ThrowsAsync<FileNotFoundException>(() => s.ReadAsync("nope.json"));
    }
}
