using MspConfig.Core.Editing;
using MspConfig.Core.Documents;
using MspConfig.Core.Json;
using MspConfig.Core.Merge;
using MspConfig.Core.Store;
using MspConfig.Stores;
using Xunit.Abstractions;
using static MspConfig.Core.Tests.T;

namespace MspConfig.Core.Tests;

public class OpenedConfigTests
{
    private static async Task<(ConfigSet, OpenedConfig)> Open(MemoryConfigStore store, string path)
    {
        var set = new ConfigSet(store);
        await set.ScanAsync();
        await set.ClassifyAllAsync();
        return (set, await ConfigOpener.OpenAsync(set, set.Find(path)!));
    }

    [Fact]
    public async Task Region_opens_with_labels_and_the_chain()
    {
        var (_, o) = await Open(new MemoryConfigStore().Add("gen.json", Generic).Add("r.json", Region), "r.json");
        Assert.True(o.ShowLabels);
        Assert.Equal("gen", string.Join(",", o.Chain));
        Assert.Equal(Origin.Overridden, o.View!.Find("datamodel")!.Find("meta")!.Children![0].Find("layer_short")!.Origin);
        Assert.Equal(0, o.Count(IssueSeverity.Error));
    }

    [Fact]
    public async Task Missing_parent_is_an_error_and_the_document_is_still_shown()
    {
        var (_, o) = await Open(new MemoryConfigStore().Add("r.json", Region), "r.json");
        Assert.False(o.ShowLabels);
        Assert.NotNull(o.View);
        Assert.Contains(o.Issues, i => i.Severity == IssueSeverity.Error && i.Code == "parent_missing");
    }

    [Fact]
    public async Task Unresolved_reference_is_a_warning()
    {
        var region = """{"metadata":{"parent":"gen"},"datamodel":{"meta":[{"msp_config_generic_name":"A","layer_name":"A_r"}],"restrictions":{"q":[{"startlayer":"A|1","endlayer":"Nope"}]}}}""";
        var (_, o) = await Open(new MemoryConfigStore().Add("gen.json", Generic).Add("r.json", region), "r.json");
        Assert.True(o.Issues.Any(i => i.Severity == IssueSeverity.Warning && i.Code == "unresolved_reference" && i.Message.Contains("Nope")), string.Join(" | ", o.Issues.Select(i => i.Code + ":" + i.Message)) + " kind=" + o.Kind + " labels=" + o.ShowLabels);
    }

    [Fact]
    public async Task Override_equal_to_the_generic_is_info_with_a_path()
    {
        var region = """{"metadata":{"parent":"gen"},"datamodel":{"meta":[{"msp_config_generic_name":"A","layer_name":"A_r","layer_geotype":"polygon"}]}}""";
        var (_, o) = await Open(new MemoryConfigStore().Add("gen.json", Generic).Add("r.json", region), "r.json");
        Assert.True(o.Issues.Any(i => i.Code == "same_as_generic" && i.Path == "datamodel/meta/0/layer_geotype"), string.Join(" | ", o.Issues.Select(i => i.Code + ":" + i.Path)) + " kind=" + o.Kind);
    }

    [Fact]
    public async Task Legacy_config_is_converted_in_memory_and_says_so()
    {
        var (_, o) = await Open(new MemoryConfigStore().Add("old.json", """{"metadata":{},"datamodel":{"meta":[{"layer_name":"x"}],"CEL":{"a":1}}}"""), "old.json");
        Assert.True(o.ConvertedFromLegacy);
        Assert.False(o.ShowLabels);
        Assert.NotNull(o.Final.GetObject("datamodel")!.Get("simulation_settings"));
        Assert.Contains(o.Issues, i => i.Code == "legacy_shape");
    }

    [Fact]
    public void Rows_open_one_level_of_a_value_and_keep_its_label()
    {
        var n = new ViewNode { Key = "x", Origin = Origin.Overridden, Value = P("{\"a\":1,\"b\":[1,2]}") };
        var rows = ViewTree.Rows(n);
        Assert.Equal("a,b", string.Join(",", rows.Select(r => r.Key)));
        Assert.All(rows, r => Assert.Equal(Origin.Overridden, r.Origin));
        Assert.Equal("2 items", ViewTree.Summary(rows[1].Value));
        Assert.True(ViewTree.CanOpen(rows[1]));
        Assert.False(ViewTree.CanOpen(rows[0]));
    }

    [Fact]
    public void Caption_uses_the_name_of_an_object()
    {
        var n = new ViewNode { Key = "3", Value = P("{\"layer_name\":\"Wind\"}") };
        Assert.Equal("3  Wind", ViewTree.Caption(n));
        Assert.Equal("7", ViewTree.Caption(new ViewNode { Key = "7", Value = new JNumber("1") }));
    }

    [Fact]
    public async Task Sample_template_NS_Basic_opens_and_its_scriban_fields_are_found()
    {
        var dir = Repo.FindUp("data/scriban")!;
        var store = new MemoryConfigStore()
            .Add("NS_Basic.json", File.ReadAllText(Path.Combine(dir, "NS_Basic.json"), Utf8))
            .Add("NS_Basic.json.scriban", File.ReadAllText(Path.Combine(dir, "NS_Basic.json.scriban"), Utf8));
        var (set, o) = await Open(store, "NS_Basic.json");
        Assert.True(set.Find("NS_Basic.json")!.IsTemplate);
        Assert.NotNull(o.View);
        Assert.True(ConfigSet.HasScribanKey(o.Document));
        Assert.DoesNotContain(o.Issues, i => i.Severity == IssueSeverity.Error);
    }
}

/// <summary>The labels of every golden region agree with an independent "is the key in the region / in the pool" check.</summary>
public class LabelGoldenTests(ITestOutputHelper output)
{
    private static readonly string[] AlwaysRegion =
        { "layer_name", "layer_download_from_geoserver", "layer_raster_minimum_value_cutoff", "layer_property_as_type" };

    public static IEnumerable<object[]> Regions() =>
        GoldenTests.SplitFiles().Where(r => !((string)r[0]).StartsWith("<") && !Path.GetFileName((string)r[0]).StartsWith("generic"));

    [Theory, MemberData(nameof(Regions))]
    public async Task Layer_labels_follow_region_and_pool(string rel)
    {
        var split = Path.Combine(Repo.Golden(), "split");
        var set = new ConfigSet(new DirectoryConfigStore("g", split));
        await set.ScanAsync();
        await set.ClassifyAllAsync();
        var entry = set.Find(rel)!;
        if (entry.Kind != ConfigKind.Region) return;

        var o = await ConfigOpener.OpenAsync(set, entry);
        Assert.True(o.ShowLabels);
        Assert.Equal(0, o.Count(IssueSeverity.Error));

        var (doc, source) = await set.LoadWithParentsAsync(rel);
        var pool = ParentChain.PoolOf(source, doc);
        var poolLayers = pool.GetObject("datamodel")!.GetArray("meta")!.Items.OfType<JObject>()
            .ToDictionary(l => l.GetString("msp_config_generic_name") ?? "");
        var regionLayers = doc.GetObject("datamodel")!.GetArray("meta")!.Items.OfType<JObject>().ToList();
        var viewLayers = o.View!.Find("datamodel")!.Find("meta")!.Children!;
        Assert.Equal(regionLayers.Count, viewLayers.Count);

        var checkedLeaves = 0;
        for (var i = 0; i < regionLayers.Count; i++)
        {
            var r = regionLayers[i];
            if (r.GetString("msp_config_generic_name") is not { } gname || !poolLayers.TryGetValue(gname, out var g)) continue;
            foreach (var child in viewLayers[i].Children!)
            {
                if (AlwaysRegion.Contains(child.Key) || child.Key == "layer_info_properties" || child.Key == "msp_config_generic_name") continue;
                var inRegion = r.Has(child.Key);
                var inPool = g.Has(child.Key);
                var expected = !inRegion ? (inPool ? Origin.Generic : Origin.Region)
                    : r.Get(child.Key) is JNull ? Origin.None
                    : inPool ? Origin.Overridden : Origin.Region;
                if (child.Children != null) continue; // a container of an object that exists on both sides
                Assert.True(child.Origin == expected, $"{rel} layer {i} {child.Key}: {child.Origin}, expected {expected}");
                checkedLeaves++;
            }
        }
        output.WriteLine($"{rel}: {checkedLeaves} layer fields checked, {o.Issues.Count} issues");
        Assert.True(checkedLeaves > 0);
    }
}

public class ScribanChipTests
{
    [Fact]
    public void HasScribanBelow_finds_deep_keys_and_ignores_the_own_key()
    {
        var doc = P("""{"a":{"b":[{"//scriban_x":1}]},"c":{"d":1},"//scriban_y":2}""");
        var root = ViewTree.Root(doc);
        Assert.True(ViewTree.HasScribanBelow(root.Children!.First(n => n.Key == "a")));
        Assert.False(ViewTree.HasScribanBelow(root.Children!.First(n => n.Key == "c")));
        Assert.False(ViewTree.HasScribanBelow(root.Children!.First(n => n.Key == "//scriban_y")));
    }
}

public class OverrideIndexTests
{
    private const string Region2 = """{"metadata":{"parent":"gen","region":"r2"},"datamodel":{"meta":[{"msp_config_generic_name":"A","layer_name":"A_2","layer_short":"other"}]}}""";

    private const string Region3 = """{"metadata":{"parent":"gen","region":"r3"},"datamodel":{"meta":[{"msp_config_generic_name":"A","layer_name":"A_3","layer_short":"a"}]}}""";

    private static async Task<OverrideIndex> Index()
    {
        var store = new MemoryConfigStore().Add("gen.json", Generic).Add("r.json", Region).Add("r2.json", Region2).Add("r3.json", Region3);
        var set = new ConfigSet(store);
        await set.ScanAsync();
        await set.ClassifyAllAsync();
        var g = set.Find("gen.json")!;
        return await OverrideIndex.BuildAsync(set, g, P(Generic));
    }

    private static string Show(IEnumerable<RegionValue> l) =>
        string.Join("|", l.Select(v => $"{v.RegionPath}:{v.Kind}:{(v.Value == null ? "-" : JsonWriter.Compact(v.Value))}:{v.ViewPath}"));

    [Fact]
    public async Task A_snapshot_sent_over_json_answers_like_the_index_it_came_from()
    {
        var local = await Index();
        var generic = P(Generic);
        var json = System.Text.Json.JsonSerializer.Serialize(local.ToSnapshot(generic), MspConfig.Stores.ApiJson.Options);
        var snap = System.Text.Json.JsonSerializer.Deserialize<OverrideSnapshot>(json, MspConfig.Stores.ApiJson.Options)!;
        var remote = OverrideIndex.FromSnapshot(snap, generic);

        Assert.NotEmpty(snap.At);
        Assert.Equal(local.RegionsChecked, remote.RegionsChecked);
        foreach (var path in snap.Fields.Select(f => f.Path).Concat(snap.At.Select(a => a.Path)))
        {
            Assert.Equal(Show(local.At(path)), Show(remote.At(path)));
            Assert.Equal(Show(local.ValuesAt(path)), Show(remote.ValuesAt(path)));
            Assert.Equal(local.CountBelow(path), remote.CountBelow(path));
            Assert.Equal(local.RedundantBelow(path), remote.RedundantBelow(path));
            Assert.Equal(local.OverriddenRegions(path), remote.OverriddenRegions(path));
        }
        var edited = (JObject)generic.DeepClone();
        Assert.Equal(string.Join(";", local.CommonValues(edited).Select(c => c.Path + c.Count + c.GenericCount)),
            string.Join(";", remote.CommonValues(edited).Select(c => c.Path + c.Count + c.GenericCount)));
        // values equal to the generic are not sent again
        Assert.DoesNotContain("\"a\"", string.Concat(snap.At.SelectMany(a => a.Values).Where(v => v.Same).Select(v => v.Json)));
    }

    [Fact]
    public async Task A_region_with_the_generics_own_value_is_not_overridden()
    {
        var index = await Index();
        const string path = "datamodel/meta/0/layer_short";
        Assert.Equal(2, index.OverriddenRegions(path).Count); // r and r2 set another value than "a"
        Assert.Equal(2, index.OverriddenRegions(path, P(Generic)).Count);
        var other = P(Generic.Replace("\"layer_short\":\"a\"", "\"layer_short\":\"other\""));
        var left = index.OverriddenRegions(path, other); // r2 has "other": the same as this generic
        Assert.Equal(new[] { "r.json" }, left.ToArray());
    }

    [Fact]
    public async Task A_rebuild_reads_only_the_changed_regions_and_everything_when_a_generic_changed()
    {
        var store = new MemoryConfigStore().Add("gen.json", Generic).Add("r.json", Region).Add("r2.json", Region2).Add("r3.json", Region3);
        var set = new ConfigSet(store);
        await set.ScanAsync();
        await set.ClassifyAllAsync();
        var g = set.Find("gen.json")!;
        var first = await OverrideIndex.BuildAsync(set, g, P(Generic));
        Assert.Equal(3, first.RegionsRebuilt);
        Assert.True(first.IsCurrent(set, g));

        var same = await OverrideIndex.BuildAsync(set, g, P(Generic), previous: first);
        Assert.Equal(0, same.RegionsRebuilt);
        Assert.Equal(first.RegionsChecked, same.RegionsChecked);
        Assert.Equal(first.At("datamodel/meta/0/layer_short").Count, same.At("datamodel/meta/0/layer_short").Count);

        store.Add("r2.json", Region2 + " ");
        await set.ScanAsync();
        await set.ClassifyAllAsync();
        g = set.Find("gen.json")!;
        var one = await OverrideIndex.BuildAsync(set, g, P(Generic), previous: same);
        Assert.Equal(1, one.RegionsRebuilt);
        Assert.False(same.IsCurrent(set, g));
        Assert.True(one.IsCurrent(set, g));
        Assert.Equal(first.At("datamodel/meta/0/layer_short").Count, one.At("datamodel/meta/0/layer_short").Count);

        store.Add("gen.json", Generic + " ");
        await set.ScanAsync();
        await set.ClassifyAllAsync();
        g = set.Find("gen.json")!;
        var all = await OverrideIndex.BuildAsync(set, g, P(Generic), previous: one);
        Assert.Equal(3, all.RegionsRebuilt);
    }

    [Fact]
    public async Task Regions_that_override_a_value_are_listed_for_it()
    {
        var idx = await Index();
        Assert.Equal(3, idx.RegionsChecked);
        var at = idx.At("datamodel/meta/0/layer_short");
        Assert.Equal(new[] { "r", "r2" }, at.Where(o => o.Kind == RegionValueKind.Overridden).Select(o => o.RegionName).OrderBy(x => x).ToArray());
        Assert.Equal("other", ((JString)at.First(o => o.RegionName == "r2").Value!).Value);
        Assert.Equal(RegionValueKind.Redundant, at.First(o => o.RegionName == "r3").Kind);
    }

    [Fact]
    public async Task Info_properties_are_matched_by_name_and_counts_add_up_the_tree()
    {
        var idx = await Index();
        Assert.Single(idx.At("datamodel/meta/0/layer_info_properties/1/x"));
        Assert.Equal(3, idx.CountBelow("datamodel/meta/0"));
        Assert.Equal(0, idx.CountBelow("datamodel/meta/1"));
        // r3 layer_short and the property_name that r repeats for p2
        Assert.Equal(2, idx.RedundantBelow("datamodel/meta/0"));
    }

    [Fact]
    public async Task Region_values_list_every_region_in_file_order_and_inherit_what_they_do_not_set()
    {
        var idx = await Index();
        var v = idx.ValuesAt("datamodel/meta/0/layer_short");
        Assert.Equal(new[] { "r.json", "r2.json", "r3.json" }, v.Select(x => x.RegionPath).ToArray());
        Assert.Equal(new[] { RegionValueKind.Overridden, RegionValueKind.Overridden, RegionValueKind.Inherited }, v.Select(x => x.Kind).ToArray());
        var inherited = idx.ValuesAt("datamodel/meta/0/layer_geotype");
        Assert.Equal(3, inherited.Count);
        Assert.All(inherited, x => Assert.Equal(RegionValueKind.Inherited, x.Kind));
        Assert.Equal("polygon", ((JString)inherited[0].Value!).Value);
        // the info property p2 is found by name in the region (it is the first there, the second in the generic)
        Assert.Equal(9, int.Parse(((JNumber)idx.ValuesAt("datamodel/meta/0/layer_info_properties/1/x").First(x => x.RegionName == "r").Value!).Raw));
        // the value can be found in the region's own view (the merged list keeps p2 at index 1)
        Assert.Equal("datamodel/meta/0/layer_info_properties/1/x", idx.ValuesAt("datamodel/meta/0/layer_info_properties/1/x").First(x => x.RegionName == "r").ViewPath);
        Assert.Equal("datamodel/meta/0/layer_geotype", inherited[0].ViewPath); // inherited rows can be edited in the region too
        // a layer the region does not have gives no row
        Assert.DoesNotContain(idx.ValuesAt("datamodel/meta/2/layer_geotype"), x => x.RegionName == "r3");
    }

    [Fact]
    public async Task Parent_problems_point_at_the_parent_field()
    {
        var store = new MemoryConfigStore().Add("r.json", Region);
        var set = new ConfigSet(store);
        await set.ScanAsync();
        await set.ClassifyAllAsync();
        var o = await ConfigOpener.OpenAsync(set, set.Find("r.json")!);
        Assert.Equal("metadata/parent", o.Issues.First(i => i.Code == "parent_missing").Path);
    }

    private static string Reg(string n, string layer, string? @short) =>
        "{\"metadata\":{\"parent\":\"gen\",\"region\":\"" + n + "\"},\"datamodel\":{\"meta\":[{\"msp_config_generic_name\":\"A\",\"layer_name\":\"" +
        layer + "\"" + (@short == null ? "" : ",\"layer_short\":\"" + @short + "\"") + "}]}}";

    [Fact]
    public async Task A_value_most_regions_set_differently_is_suggested_for_the_generic()
    {
        var store = new MemoryConfigStore().Add("gen.json", Generic).Add("r1.json", Reg("r1", "A_1", "x"))
            .Add("r2.json", Reg("r2", "A_2", "x")).Add("r3.json", Reg("r3", "A_3", null));
        var set = new ConfigSet(store);
        await set.ScanAsync();
        await set.ClassifyAllAsync();
        var idx = await OverrideIndex.BuildAsync(set, set.Find("gen.json")!, P(Generic));
        var c = idx.CommonValues(P(Generic)).Single(x => x.Path == "datamodel/meta/0/layer_short");
        Assert.Equal(2, c.Count);
        Assert.Equal(1, c.GenericCount);
        Assert.Equal(3, c.Total);
    }

    [Fact]
    public async Task A_tie_gives_no_suggestion()
    {
        var store = new MemoryConfigStore().Add("gen.json", Generic).Add("r1.json", Reg("r1", "A_1", "x"))
            .Add("r2.json", Reg("r2", "A_2", null)).Add("r3.json", Reg("r3", "A_3", null));
        var set = new ConfigSet(store);
        await set.ScanAsync();
        await set.ClassifyAllAsync();
        var idx = await OverrideIndex.BuildAsync(set, set.Find("gen.json")!, P(Generic));
        Assert.Empty(idx.CommonValues(P(Generic)));
    }

    private static JObject Layer(JObject doc) => (JObject)doc.GetObject("datamodel")!.GetArray("meta")!.Items[0];

    [Fact]
    public async Task An_unsaved_generic_value_is_compared_with_what_the_regions_have_now()
    {
        var store = new MemoryConfigStore().Add("gen.json", Generic).Add("r1.json", Reg("r1", "A_1", "x"))
            .Add("r2.json", Reg("r2", "A_2", "x")).Add("r3.json", Reg("r3", "A_3", null));
        var set = new ConfigSet(store);
        await set.ScanAsync();
        await set.ClassifyAllAsync();
        var idx = await OverrideIndex.BuildAsync(set, set.Find("gen.json")!, P(Generic));
        var edited = P(Generic);
        Layer(edited).Set("layer_short", new JString("z"));
        var c = idx.CommonValues(edited).Single(x => x.Path == "datamodel/meta/0/layer_short");
        Assert.Equal(2, c.Count);
        Assert.Equal(0, c.GenericCount);
        // the regions' own value is not a suggestion
        Layer(edited).Set("layer_short", new JString("x"));
        Assert.Empty(idx.CommonValues(edited));
    }

    [Fact]
    public async Task A_layer_type_entry_is_suggested_as_a_whole()
    {
        const string gen = """{"metadata":{"name":"gen"},"datamodel":{"meta":[{"msp_config_generic_name":"A","layer_name":"A","layer_type":{"0":{"lineColor":"#111","lineWidth":1}}}]}}""";
        static string Rg(string n, string layer, string color) =>
            "{\"metadata\":{\"parent\":\"gen\",\"region\":\"" + n + "\"},\"datamodel\":{\"meta\":[{\"msp_config_generic_name\":\"A\",\"layer_name\":\"" +
            layer + "\",\"layer_type\":{\"0\":{\"lineColor\":\"" + color + "\",\"lineWidth\":2}}}]}}";
        var store = new MemoryConfigStore().Add("gen.json", gen).Add("r1.json", Rg("r1", "A_1", "#222")).Add("r2.json", Rg("r2", "A_2", "#222"));
        var set = new ConfigSet(store);
        await set.ScanAsync();
        await set.ClassifyAllAsync();
        var idx = await OverrideIndex.BuildAsync(set, set.Find("gen.json")!, P(gen));
        // without the schema flag the entry is compared field by field; with it, as a whole
        Assert.DoesNotContain(idx.CommonValues(P(gen)), x => x.Path == "datamodel/meta/0/layer_type/0");
        var schema = MspConfig.Core.Schema.FieldSchema.Parse("""
            {"type":"object","properties":{"datamodel":{"type":"object","properties":{"meta":{"type":"array","items":{"type":"object","properties":{
              "layer_type":{"type":"object","patternProperties":{"[0-9]+":{"type":"object","x-as-whole":true}}}}}}}}}}
            """);
        var c = idx.CommonValues(P(gen), schema).Single();
        Assert.Equal("datamodel/meta/0/layer_type/0", c.Path);
        Assert.Equal(2, c.Count);
        Assert.Equal("lineColor, lineWidth", c.Detail);
        Assert.Equal(new[] { "r1.json", "r2.json" }, idx.OverriddenRegions("datamodel/meta/0/layer_type").OrderBy(x => x).ToArray());
        Assert.Empty(idx.OverriddenRegions("datamodel/meta/0/layer_short"));
    }

    [Fact]
    public async Task Apply_puts_a_whole_style_into_the_generic_and_undo_restores_it()
    {
        const string gen = """{"metadata":{"data_model_hash":"h"},"datamodel":{"meta":[{"msp_config_generic_name":"A","layer_type":{"0":{"lineColor":"#111","lineWidth":1}}}]}}""";
        var store = new MemoryConfigStore().Add("gen.json", gen)
            .Add("r1.json", """{"metadata":{"parent":"gen","region":"r1"},"datamodel":{"meta":[]}}""");
        var set = new ConfigSet(store);
        await set.ScanAsync();
        await set.ClassifyAllAsync();
        var opened = await ConfigOpener.OpenAsync(set, set.Find("gen.json")!);
        var s = EditSession.Open(opened)!;
        const string path = "datamodel/meta/0/layer_type/0";
        Assert.True(s.ApplyValue(path, P("""{"lineColor":"#222","lineWidth":2}""")).Ok);
        Assert.Contains("""{"lineColor":"#222","lineWidth":2}""", Compact(s.Document));
        Assert.True(s.Undo());
        Assert.Contains("""{"lineColor":"#111","lineWidth":1}""", Compact(s.Document));
    }

    [Fact]
    public async Task Refresh_reads_the_stamp_and_the_kind_of_a_file_that_changed_on_disk()
    {
        var store = new MemoryConfigStore().Add("gen.json", """{"metadata":{"data_model_hash":"h"},"datamodel":{"meta":[{"msp_config_generic_name":"A"}]}}""");
        var set = new ConfigSet(store);
        await set.ScanAsync();
        await set.ClassifyAllAsync();
        var entry = set.Find("gen.json")!;
        var before = (entry.Size, entry.LastModified);
        await store.WriteAtomicAsync("gen.json", System.Text.Encoding.UTF8.GetBytes("""{"metadata":{"data_model_hash":"h"},"datamodel":{"meta":[{"msp_config_generic_name":"A"},{"msp_config_generic_name":"B"}]}}"""), null);
        await set.RefreshAsync(entry);
        Assert.NotEqual(before.Size, entry.Size);
        Assert.Equal(await store.GetLastModifiedAsync("gen.json"), entry.LastModified);
        Assert.Equal(ConfigKind.Generic, entry.Kind);
    }
}
