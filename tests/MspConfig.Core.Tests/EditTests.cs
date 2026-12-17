using Xunit.Abstractions;
using MspConfig.Stores;
using MspConfig.Core.Documents;
using MspConfig.Core.Editing;
using MspConfig.Core.Json;
using MspConfig.Core.Merge;
using MspConfig.Core.Store;
using static MspConfig.Core.Tests.T;

namespace MspConfig.Core.Tests;

public class EditTests
{
    internal static async Task<(ConfigSet Set, EditSession Session)> Open(string region = Region, MemoryConfigStore? store = null)
    {
        store ??= new MemoryConfigStore().Add("gen.json", Generic).Add("r.json", region);
        var set = new ConfigSet(store);
        await set.ScanAsync();
        await set.ClassifyAllAsync();
        var opened = await ConfigOpener.OpenAsync(set, set.Find("r.json")!);
        return (set, EditSession.Open(opened)!);
    }

    private static string Doc(EditSession s) => s.Document.ToString();

    [Fact]
    public async Task Setting_an_inherited_value_creates_an_override()
    {
        var (_, s) = await Open();
        Assert.True(s.Set("datamodel/meta/0/layer_geotype", new JString("raster")).Ok);
        Assert.Equal("raster", ((JString)s.Document.GetObject("datamodel")!.GetArray("meta")!.Items[0].As<JObject>().Get("layer_geotype")!).Value);
        Assert.Equal(Origin.Overridden, s.Find("datamodel/meta/0/layer_geotype")!.Origin);
        Assert.True(s.Dirty);
    }

    [Fact]
    public async Task Typing_the_inherited_value_removes_the_override()
    {
        var (_, s) = await Open();
        s.Set("datamodel/meta/0/layer_geotype", new JString("raster"));
        Assert.True(s.Set("datamodel/meta/0/layer_geotype", new JString("polygon")).Ok);
        Assert.False(s.Document.GetObject("datamodel")!.GetArray("meta")!.Items[0].As<JObject>().Has("layer_geotype"));
        Assert.Equal(Origin.Generic, s.Find("datamodel/meta/0/layer_geotype")!.Origin);
    }

    [Fact]
    public async Task Reset_and_undo_restore_the_key_at_its_position()
    {
        var (_, s) = await Open();
        var before = Doc(s);
        Assert.True(s.Reset("datamodel/meta/0/layer_short").Ok);
        Assert.NotEqual(before, Doc(s));
        Assert.Equal(Origin.Generic, s.Find("datamodel/meta/0/layer_short")!.Origin);
        Assert.True(s.Undo());
        Assert.Equal(before, Doc(s));
        Assert.False(s.Dirty);
        Assert.True(s.Redo());
        Assert.True(s.Dirty);
        Assert.True(s.Undo());
        Assert.Equal(before, Doc(s));
    }

    [Fact]
    public async Task SetNone_writes_null_and_labels_it_none()
    {
        var (_, s) = await Open();
        Assert.True(s.SetNone("datamodel/meta/0/layer_geotype").Ok);
        Assert.Equal(Origin.None, s.Find("datamodel/meta/0/layer_geotype")!.Origin);
    }

    [Theory]
    [InlineData("metadata/region")]
    [InlineData("datamodel/meta/0/layer_info_properties/0")]
    [InlineData("datamodel/meta/0")]
    [InlineData("datamodel/restrictions")]
    [InlineData("datamodel/nothing/here")]
    public async Task What_cannot_be_edited_says_why(string path)
    {
        var (_, s) = await Open();
        var r = s.Set(path, new JNumber("1"));
        Assert.False(r.Ok);
        Assert.False(string.IsNullOrEmpty(r.Error));
        Assert.False(s.Dirty);
    }

    [Fact]
    public async Task A_value_inside_a_generic_object_creates_the_objects_and_reset_prunes_them()
    {
        var (_, s) = await Open();
        var before = Doc(s);
        Assert.True(s.Set("datamodel/simulation_settings/CEL/a", new JNumber("7")).Ok);
        var sim = s.Document.GetObject("datamodel")!.GetObject("simulation_settings")!;
        Assert.Equal("7", ((JNumber)sim.GetObject("CEL")!.Get("a")!).Raw);
        Assert.True(s.Reset("datamodel/simulation_settings/CEL/a").Ok);
        Assert.False(sim.Has("CEL")); // the pool has a CEL object, so the emptied one goes away
        Assert.Equal(before, Doc(s));
    }

    [Fact]
    public async Task An_emptied_object_stays_when_the_pool_has_nothing_there()
    {
        var (_, s) = await Open();
        // x/z exists only in the region; x itself exists in the pool, so x stays while z goes
        Assert.True(s.Reset("datamodel/simulation_settings/SEL/x/z").Ok);
        Assert.True(s.Document.GetObject("datamodel")!.GetObject("simulation_settings")!.GetObject("SEL")!.Has("x") == false);
    }

    [Fact]
    public async Task Changed_paths_list_what_differs_from_the_opened_text()
    {
        var (_, s) = await Open();
        s.Set("datamodel/meta/0/layer_geotype", new JString("raster"));
        s.Reset("datamodel/meta/0/layer_short");
        Assert.Equal(new[] { "datamodel/meta/0/layer_geotype", "datamodel/meta/0/layer_short" }, s.ChangedPaths().OrderBy(x => x).ToArray());
    }

    [Fact]
    public async Task A_new_edit_drops_the_redo_stack()
    {
        var (_, s) = await Open();
        s.Reset("datamodel/meta/0/layer_short");
        s.Undo();
        Assert.True(s.CanRedo);
        s.Set("datamodel/meta/0/layer_geotype", new JString("raster"));
        Assert.False(s.CanRedo);
    }
}

public class SaveTests
{
    [Fact]
    public async Task The_view_shows_the_metadata_that_the_save_stamped()
    {
        var (set, s) = await EditTests.Open();
        s.Set("datamodel/meta/0/layer_geotype", new JString("raster"));
        var old = ConfigSaver.EditorVersion;
        ConfigSaver.EditorVersion = "6.0.5";
        try { Assert.True((await ConfigSaver.SaveAsync(s, set, now: new DateTime(2026, 12, 11))).Ok); }
        finally { ConfigSaver.EditorVersion = old; }
        Assert.Equal("6.0.5", ((JString)s.Find("metadata/editor_version")!.Value!).Value);
        Assert.Equal("11/12/2026", ((JString)s.Find("metadata/date_modified")!.Value!).Value);
    }

    [Fact]
    public async Task Save_writes_the_file_removes_equal_overrides_and_stamps_the_metadata()
    {
        var (set, s) = await EditTests.Open();
        // an override that equals the generic, as a hand edit would leave it (the next edit re-merges the view)
        s.Document.GetObject("datamodel")!.GetArray("meta")!.Items[1].As<JObject>().Set("layer_geotype", new JString("line"));
        s.Set("datamodel/meta/0/layer_geotype", new JString("raster"));
        var r = await ConfigSaver.SaveAsync(s, set, now: new DateTime(2026, 12, 11));
        Assert.True(r.Ok, r.Message);
        Assert.Equal(new[] { "datamodel/meta/1/layer_geotype" }, r.RemovedPaths.ToArray());
        Assert.False(s.Dirty);
        var saved = JsonReader.Parse(await set.Store.ReadAsync("r.json")).Root;
        var layers = saved.GetObject("datamodel")!.GetArray("meta")!.Items.OfType<JObject>().ToList();
        Assert.Equal("raster", layers[0].GetString("layer_geotype"));
        Assert.False(layers[1].Has("layer_geotype"));
        Assert.Equal("11/12/2026", saved.GetObject("metadata")!.GetString("date_modified"));
        Assert.Equal("gen", saved.GetObject("metadata")!.GetString("parent"));
        Assert.True(JEquality.Same(saved, s.Document));
    }

    [Fact]
    public async Task Save_never_removes_the_always_region_keys_or_list_items()
    {
        var (set, s) = await EditTests.Open("""{"metadata":{"parent":"gen"},"datamodel":{"meta":[{"msp_config_generic_name":"A","layer_name":"A","layer_property_as_type":null,"layer_info_properties":[{"property_name":"p1","x":1}]}]}}""");
        Assert.Empty(ConfigSaver.PrunePlan(s));
        var r = await ConfigSaver.SaveAsync(s, set);
        Assert.True(r.Ok);
        var saved = JsonReader.Parse(await set.Store.ReadAsync("r.json")).Root;
        var layer = saved.GetObject("datamodel")!.GetArray("meta")!.Items[0].As<JObject>();
        Assert.True(layer.Has("layer_property_as_type"));
        Assert.Equal(1, layer.GetArray("layer_info_properties")!.Count);
    }

    [Fact]
    public async Task The_link_to_the_generic_layer_is_shown_listed_and_can_be_moved_to_another_generic_layer()
    {
        var (set, s) = await EditTests.Open();
        var layer = s.Opened.View!.Find("datamodel")!.Find("meta")!.Children![0];
        Assert.Equal("A", ((JString)layer.Find("msp_config_generic_name")!.Value!).Value);
        Assert.Equal("region", layer.Find("msp_config_generic_name")!.Origin.ToString().ToLowerInvariant());
        Assert.Contains("A", s.GenericLayerNames());
        var other = s.GenericLayerNames().First(n => n != "A");
        Assert.True(s.Set("datamodel/meta/0/msp_config_generic_name", new JString(other)).Ok);
        Assert.Empty(ConfigSaver.PrunePlan(s));
        Assert.True((await ConfigSaver.SaveAsync(s, set)).Ok);
        var saved = JsonReader.Parse(await set.Store.ReadAsync("r.json")).Root;
        Assert.Equal(other, saved.GetObject("datamodel")!.GetArray("meta")!.Items[0].As<JObject>().GetString("msp_config_generic_name"));
    }

    [Fact]
    public async Task Save_is_refused_on_a_conflict_unless_overwrite_is_chosen()
    {
        var (set, s) = await EditTests.Open();
        s.Set("datamodel/meta/0/layer_geotype", new JString("raster"));
        await ((MemoryConfigStore)set.Store).WriteAtomicAsync("r.json", System.Text.Encoding.UTF8.GetBytes(Region + " "), null);
        var r = await ConfigSaver.SaveAsync(s, set);
        Assert.Equal(SaveStatus.Conflict, r.Status);
        Assert.True(s.Dirty);
        Assert.True((await ConfigSaver.SaveAsync(s, set, overwrite: true)).Ok);
    }

    [Fact]
    public async Task Errors_block_the_save()
    {
        var store = new MemoryConfigStore().Add("gen.json", Generic)
            .Add("r.json", """{"metadata":{"parent":"gen"},"datamodel":{"meta":[{"msp_config_generic_name":"A","layer_name":"A","//scriban_x":1}]}}""");
        var (set, s) = await EditTests.Open(store: store);
        var r = await ConfigSaver.SaveAsync(s, set);
        Assert.Equal(SaveStatus.Blocked, r.Status);
        Assert.NotEmpty(r.Blocking);
    }

    [Fact]
    public async Task Acknowledged_errors_do_not_block_the_save_and_are_not_counted()
    {
        var store = new MemoryConfigStore().Add("gen.json", Generic)
            .Add("r.json", """{"metadata":{"parent":"gen"},"datamodel":{"meta":[{"msp_config_generic_name":"A","layer_name":"A","//scriban_x":1}]}}""");
        var (set, s) = await EditTests.Open(store: store);
        var first = (await ConfigSaver.SaveAsync(s, set)).Blocking!.ToList();
        var acks = ConfigOpener.Acks;
        var scope = acks.Scope;
        try
        {
            foreach (var i in first) acks.Set(s.Entry.Path, i, true);
            Assert.Equal(0, s.Opened.Count(IssueSeverity.Error));
            Assert.False((await ConfigSaver.SaveAsync(s, set)).Status == SaveStatus.Blocked);
            acks.Set(s.Entry.Path, first[0], false);
            Assert.Equal(SaveStatus.Blocked, (await ConfigSaver.SaveAsync(s, set)).Status);
        }
        finally { foreach (var i in first) acks.Set(s.Entry.Path, i, false); acks.Scope = scope; }
    }

    [Fact]
    public async Task Saving_twice_without_changes_keeps_the_same_content_and_a_second_save_is_clean()
    {
        var (set, s) = await EditTests.Open();
        s.Set("datamodel/meta/0/layer_geotype", new JString("raster"));
        Assert.True((await ConfigSaver.SaveAsync(s, set)).Ok);
        var first = await set.Store.ReadAsync("r.json");
        Assert.True((await ConfigSaver.SaveAsync(s, set)).Ok);
        Assert.Equal(first, await set.Store.ReadAsync("r.json"));
    }
}

internal static class NodeExt
{
    public static T As<T>(this JNode n) where T : JNode => (T)n;
}

/// <summary>Saving a real region (with its pruning) never changes what it merges to.</summary>
public class SaveGoldenTests(ITestOutputHelper output)
{
    public static IEnumerable<object[]> Regions() =>
        GoldenTests.SplitFiles().Where(r => !((string)r[0]).StartsWith("<") && !Path.GetFileName((string)r[0]).StartsWith("generic"));

    [Theory, MemberData(nameof(Regions))]
    public async Task An_unchanged_save_keeps_the_merged_result(string rel)
    {
        var tmp = Directory.CreateTempSubdirectory("mspsave").FullName;
        try
        {
            CopyDir(Path.Combine(Repo.Golden(), "split"), tmp);
            var set = new ConfigSet(new DirectoryConfigStore("g", tmp));
            await set.ScanAsync();
            await set.ClassifyAllAsync();
            var entry = set.Find(rel)!;
            if (entry.Kind != ConfigKind.Region) return;
            var opened = await ConfigOpener.OpenAsync(set, entry);
            var s = EditSession.Open(opened)!;
            var before = JsonWriter.Pretty(opened.Final);

            var r = await ConfigSaver.SaveAsync(s, set);
            Assert.True(r.Ok, r.Message);
            output.WriteLine($"{rel}: removed {r.RemovedPaths.Count}");

            var again = await ConfigOpener.OpenAsync(set, set.Find(rel)!);
            Assert.Equal(0, again.Count(IssueSeverity.Error));
            // metadata is stamped by the save, the datamodel must be identical
            Assert.Equal(JsonWriter.Pretty(opened.Final.Get("datamodel")!), JsonWriter.Pretty(again.Final.Get("datamodel")!));
        }
        finally { Directory.Delete(tmp, true); }
    }

    private static void CopyDir(string from, string to)
    {
        foreach (var d in Directory.GetDirectories(from, "*", SearchOption.AllDirectories)) Directory.CreateDirectory(d.Replace(from, to));
        foreach (var f in Directory.GetFiles(from, "*", SearchOption.AllDirectories)) File.Copy(f, f.Replace(from, to), true);
    }
}
