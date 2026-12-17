using MspConfig.Core.Documents;
using MspConfig.Core.Editing;
using MspConfig.Core.Json;
using MspConfig.Core.Merge;
using MspConfig.Core.Store;
using MspConfig.Stores;
using static MspConfig.Core.Tests.T;

namespace MspConfig.Core.Tests;

public class GenericEditTests
{
    private const string Shipping = "datamodel/simulation_settings/SEL/shipping_lane_layers";

    private static async Task<(ConfigSet Set, EditSession Session)> OpenGeneric(MemoryConfigStore? store = null)
    {
        store ??= new MemoryConfigStore().Add("gen.json", Generic).Add("r.json", Region);
        var set = new ConfigSet(store);
        await set.ScanAsync();
        await set.ClassifyAllAsync();
        var opened = await ConfigOpener.OpenAsync(set, set.Find("gen.json")!);
        return (set, EditSession.Open(opened)!);
    }

    [Fact]
    public async Task A_read_only_config_says_why()
    {
        var (_, s) = await OpenGeneric();
        Assert.Null(ReadOnlyReason.For(s.Opened, true, true));
        Assert.Contains("write access", ReadOnlyReason.For(s.Opened, true, false));
        var complete = new OpenedConfig { Entry = s.Entry, Kind = ConfigKind.Complete };
        Assert.Contains("app:config:split", ReadOnlyReason.For(complete, false, true));
        var legacy = new OpenedConfig { Entry = s.Entry, Kind = ConfigKind.Legacy };
        Assert.Contains("old format", ReadOnlyReason.For(legacy, false, true));
    }

    [Fact]
    public async Task Layer_names_of_a_generic_can_get_and_lose_a_mapping()
    {
        var (_, s) = await OpenGeneric();
        Assert.True(s.NameMapAdd("Windmills", "Wind farms").Ok);
        Assert.Equal("Wind farms", s.Document.GetObject("layer_names")!.GetString("Windmills"));
        Assert.False(s.NameMapAdd("Windmills").Ok);
        Assert.True(s.IsNameMapEntry("layer_names/Windmills"));
        Assert.True(s.NameMapRemove("layer_names/Windmills").Ok);
        Assert.False(s.Document.GetObject("layer_names")?.Has("Windmills") == true);
    }

    [Fact]
    public async Task A_generic_without_parent_has_an_edit_session_and_a_scalar_is_written_to_it()
    {
        var (_, s) = await OpenGeneric();
        Assert.NotNull(s);
        Assert.True(s.IsGeneric);
        Assert.Null(s.WhyNotEditable("datamodel/meta/0/layer_short"));
        Assert.True(s.Set("datamodel/meta/0/layer_short", new JString("z")).Ok);
        Assert.Equal("z", ((JString)s.Find("datamodel/meta/0/layer_short")!.Value!).Value);
        Assert.True(s.Dirty);
        Assert.Contains("datamodel/meta/0/layer_short", s.ChangedPaths());
        Assert.True(s.Undo());
        Assert.False(s.Dirty);
    }

    [Fact]
    public async Task A_generic_has_nothing_to_reset_to_and_its_own_null_is_kept()
    {
        var (_, s) = await OpenGeneric();
        Assert.False(s.Reset("datamodel/meta/0/layer_short").Ok);
        Assert.True(s.SetNone("datamodel/meta/0/layer_short").Ok);
        Assert.IsType<JNull>(s.Document.GetObject("datamodel")!.GetArray("meta")!.Items[0].As<JObject>().Get("layer_short"));
    }

    [Fact]
    public async Task Lists_of_a_generic_are_plain_lists_also_the_info_properties_and_the_simulation_references()
    {
        var (_, s) = await OpenGeneric();
        const string info = "datamodel/meta/0/layer_info_properties";
        Assert.True(s.ListAdd(info).Ok);
        Assert.Equal(3, ((JArray)s.Find(info)!.Value!).Count);
        Assert.Null(s.WhyNotEditable(info + "/0/x"));
        Assert.True(s.Set(info + "/0/x", new JNumber("7")).Ok);
        Assert.True(s.ListRemove(info, 1).Ok);
        Assert.Equal(2, ((JArray)s.Find(info)!.Value!).Count);
        Assert.False(s.ListActionsFor(info)!.CanReset);

        Assert.True(s.ListAdd(Shipping, new JString("B")).Ok);
        Assert.Equal(3, ((JArray)s.Find(Shipping)!.Value!).Count);
    }

    [Fact]
    public async Task A_generic_with_a_parent_and_a_template_are_not_edited()
    {
        const string child = """{"metadata":{"parent":"gen"},"datamodel":{"meta":[{"msp_config_generic_name":"A","layer_geotype":"point"}]}}""";
        var store = new MemoryConfigStore().Add("gen.json", Generic).Add("g2.json", child);
        var set = new ConfigSet(store);
        await set.ScanAsync();
        await set.ClassifyAllAsync();
        // a config with a parent that holds generic names only is a region for the editor: its session is a region one
        var opened = await ConfigOpener.OpenAsync(set, set.Find("g2.json")!);
        Assert.False(EditSession.Open(opened)?.IsGeneric ?? false);
    }

    [Fact]
    public async Task The_impact_names_the_values_that_change_in_a_region()
    {
        var (set, s) = await OpenGeneric();
        s.Set("datamodel/meta/0/layer_geotype", new JString("raster"));   // the region inherits it
        s.Set("datamodel/meta/0/layer_short", new JString("z"));          // the region overrides it
        var r = await ImpactChecker.CheckAsync(set, s.Entry, s.OriginalDocument, s.Document);
        Assert.Equal(1, r.Regions.Count);
        var one = r.Regions[0];
        Assert.Equal("r.json", one.Region.Path);
        Assert.Equal(1, one.Changed);
        Assert.Equal(new[] { "datamodel/meta/0/layer_geotype" }, one.Paths);
        Assert.False(r.Blocks);
        Assert.Equal(1, r.Affected);
        var g = Assert.Single(r.Groups);
        Assert.Equal("datamodel/meta/0/layer_geotype", g.GenericPath);   // where it sits in the generic
        Assert.Equal("\"raster\"", g.New);
        Assert.NotEqual(g.Old, g.New);
        Assert.Equal(new[] { one.Region.Name }, g.Regions);
    }

    [Fact]
    public async Task Changes_inside_a_whole_value_are_one_row_with_the_whole_json()
    {
        var old = ConfigOpener.Schema;
        ConfigOpener.Schema = Core.Schema.FieldSchema.Parse("""
            {"properties":{"datamodel":{"properties":{"meta":{"items":{"properties":{
              "layer_type":{"type":"object","x-as-whole":true,"patternProperties":{"[0-9]+":{"type":"object"}}}}}}}}}}
            """);
        try
        {
            var (set, s) = await OpenGeneric();
            s.Set("datamodel/meta/0/layer_type/0/displayName", new JString("new"));
            s.Set("datamodel/meta/0/layer_type/0/value", new JString("9"));
            var r = await ImpactChecker.CheckAsync(set, s.Entry, s.OriginalDocument, s.Document);

            var own = Assert.Single(r.GenericChanges!);
            Assert.Equal("datamodel/meta/0/layer_type", own.GenericPath);
            Assert.Contains("\"t\"", own.Old);
            Assert.Contains("new", own.New);
            var change = Assert.Single(Assert.Single(r.Regions).Changes!);
            Assert.Equal("datamodel/meta/0/layer_type", change.GenericPath);
        }
        finally { ConfigOpener.Schema = old; }
    }

    [Fact]
    public async Task A_region_value_that_becomes_equal_to_the_generic_is_shown_as_removed()
    {
        var (set, s) = await OpenGeneric();
        // the region overrides layer_short with "changed": the generic takes that value, so the region save drops it
        s.Set("datamodel/meta/0/layer_short", new JString("changed"));
        var r = await ImpactChecker.CheckAsync(set, s.Entry, s.OriginalDocument, s.Document);
        var change = Assert.Single(Assert.Single(r.Regions).Changes!);
        Assert.Equal("datamodel/meta/0/layer_short", change.GenericPath);
        Assert.Equal("\"changed\"", change.Old);
        Assert.Equal("", change.New);
        Assert.Equal(1, r.Affected);
    }

    private const string WholeSchema = """
        {"properties":{"datamodel":{"properties":{"meta":{"items":{"properties":{
          "layer_type":{"type":"object","x-as-whole":true,"patternProperties":{"[0-9]+":{"type":"object"}}}}}}}}}}
        """;

    private const string GenericWithType = """{"metadata":{},"datamodel":{"meta":[{"msp_config_generic_name":"A","layer_geotype":"polygon","layer_type":{"0":{"displayName":"t","value":0}}}]}}""";
    private const string RegionWithType = """{"metadata":{"parent":"gen","region":"r"},"datamodel":{"meta":[{"msp_config_generic_name":"A","layer_name":"A_r","layer_type":{"0":{"displayName":"x","value":0}}}]}}""";

    [Fact]
    public async Task A_whole_unit_of_a_region_that_equals_the_edited_generic_is_shown_as_removed_and_pruned_on_save()
    {
        var old = ConfigOpener.Schema;
        ConfigOpener.Schema = Core.Schema.FieldSchema.Parse(WholeSchema);
        try
        {
            var store = new MemoryConfigStore().Add("gen.json", GenericWithType).Add("r.json", RegionWithType);
            var (set, s) = await OpenGeneric(store);
            s.Set("datamodel/meta/0/layer_type/0/displayName", new JString("x")); // the generic takes the region's value
            var r = await ImpactChecker.CheckAsync(set, s.Entry, s.OriginalDocument, s.Document);
            var change = Assert.Single(Assert.Single(r.Regions).Changes!);
            Assert.Equal("datamodel/meta/0/layer_type", change.GenericPath);
            Assert.Contains("\"x\"", change.Old);
            Assert.Equal("", change.New);

            // the region save removes it as well (here against the generic as it is on disk: not equal yet, so nothing)
            var region = EditSession.Open(await ConfigOpener.OpenAsync(set, set.Find("r.json")!))!;
            Assert.DoesNotContain(ConfigSaver.PrunePlan(region), p => string.Join("/", p) == "datamodel/meta/0/layer_type");
            store.Add("gen.json", GenericWithType.Replace("\"t\"", "\"x\""));
            await set.ScanAsync();
            await set.ClassifyAllAsync();
            region = EditSession.Open(await ConfigOpener.OpenAsync(set, set.Find("r.json")!))!;
            Assert.Contains(ConfigSaver.PrunePlan(region), p => string.Join("/", p) == "datamodel/meta/0/layer_type");
        }
        finally { ConfigOpener.Schema = old; }
    }

    [Fact]
    public async Task With_the_real_schema_applying_a_regions_layer_type_to_the_generic_strips_that_region()
    {
        var old = ConfigOpener.Schema;
        ConfigOpener.Schema = Core.Schema.FieldSchema.Parse(File.ReadAllText(Repo.FindUp("src/MspConfig.Server/Schema/SessionConfigJSONSchema.json")!));
        try
        {
            string Type(params string[] names) => "{" + string.Join(",", names.Select((n, i) =>
                $"\"{i}\":{{\"displayName\":\"{n}\",\"value\":0,\"pointSize\":0.4,\"lineIcon\":null}}")) + "}";
            string Layer(string name, string type) =>
                $"{{\"msp_config_generic_name\":\"A\",\"layer_name\":\"{name}\",\"layer_type\":{type}}}";
            var gen = $"{{\"metadata\":{{}},\"datamodel\":{{\"meta\":[{Layer("A", Type("Ferry", "Cargo")).Replace("\"layer_name\":\"A\",", "")}]}}}}";
            string Region(string id, string type) =>
                $"{{\"metadata\":{{\"parent\":\"gen\",\"region\":\"{id}\"}},\"datamodel\":{{\"meta\":[{Layer("A_" + id, type)}]}}}}";
            var store = new MemoryConfigStore().Add("gen.json", gen)
                .Add("same.json", Region("same", Type("Cargo", "Passenger", "Tanker")))
                .Add("inherits.json", Region("inherits", Type("Ferry", "Cargo")).Replace(",\"layer_type\":" + Type("Ferry", "Cargo"), ""));
            var (set, s) = await OpenGeneric(store);
            var value = ((JObject)s.Document.GetObject("datamodel")!.GetArray("meta")!.Items[0]).Get("layer_type");
            Assert.NotNull(value);
            // the fix: the generic takes the layer_type that the region "same" has
            var taken = JsonReader.Parse("{\"v\":" + Type("Cargo", "Passenger", "Tanker") + "}").Root.Get("v")!;
            Assert.True(s.ApplyValue("datamodel/meta/0/layer_type", taken).Ok);
            var r = await ImpactChecker.CheckAsync(set, s.Entry, s.OriginalDocument, s.Document);
            var same = r.Regions.Single(x => x.Region.Path == "same.json");
            var row = Assert.Single(same.Changes!);
            Assert.Equal("", row.New);
            Assert.Equal("datamodel/meta/0/layer_type", row.GenericPath);
            var inherits = r.Regions.Single(x => x.Region.Path == "inherits.json");
            Assert.Equal("datamodel/meta/0/layer_type", Assert.Single(inherits.Changes!).GenericPath);
        }
        finally { ConfigOpener.Schema = old; }
    }

    [Fact]
    public async Task A_region_that_holds_only_part_of_a_whole_unit_is_stripped_when_the_merged_unit_equals_the_generics()
    {
        var old = ConfigOpener.Schema;
        ConfigOpener.Schema = Core.Schema.FieldSchema.Parse(WholeSchema);
        try
        {
            // the region sets only displayName of entry 0; value 0 comes from the generic
            var partial = RegionWithType.Replace(",\"value\":0", "");
            var store = new MemoryConfigStore().Add("gen.json", GenericWithType).Add("r.json", partial);
            var (set, s) = await OpenGeneric(store);
            s.Set("datamodel/meta/0/layer_type/0/displayName", new JString("x"));
            var r = await ImpactChecker.CheckAsync(set, s.Entry, s.OriginalDocument, s.Document);
            var change = Assert.Single(Assert.Single(r.Regions).Changes!);
            Assert.Equal("", change.New);
            Assert.Contains("\"x\"", change.Old);
        }
        finally { ConfigOpener.Schema = old; }
    }

    [Fact]
    public async Task A_region_with_its_own_part_of_a_whole_unit_keeps_its_value_when_the_generic_changes()
    {
        var old = ConfigOpener.Schema;
        ConfigOpener.Schema = Core.Schema.FieldSchema.Parse(WholeSchema);
        try
        {
            // the region adds entry 1; entry 0 (t) comes from the generic
            var region = RegionWithType.Replace("\"0\":{\"displayName\":\"x\",\"value\":0}", "\"1\":{\"displayName\":\"own\",\"value\":1}");
            var store = new MemoryConfigStore().Add("gen.json", GenericWithType).Add("r.json", region);
            var (set, s) = await OpenGeneric(store);
            s.Set("datamodel/meta/0/layer_type/0/displayName", new JString("new"));
            var impact = await ImpactChecker.CheckAsync(set, s.Entry, s.OriginalDocument, s.Document);
            var row = Assert.Single(Assert.Single(impact.Regions).Changes!);
            Assert.True(row.IsKept);
            Assert.DoesNotContain("\"t\"", row.Old); // the file holds only its own part
            Assert.Contains("\"t\"", row.New);

            var saved = await ConfigSaver.SaveAsync(s, set, impact: impact);
            Assert.True(saved.Ok, saved.Message);
            Assert.Contains("kept", saved.Message);
            var after = await ConfigOpener.OpenAsync(set, set.Find("r.json")!);
            var type = after.Final.GetObject("datamodel")!.GetArray("meta")!.Items[0] is JObject layer ? layer.Get("layer_type") as JObject : null;
            Assert.Equal("\"t\"", JsonWriter.Compact(((JObject)type!.Get("0")!).Get("displayName")!)); // still the old generic's value
            Assert.Equal("\"own\"", JsonWriter.Compact(((JObject)type.Get("1")!).Get("displayName")!));
        }
        finally { ConfigOpener.Schema = old; }
    }

    [Fact]
    public async Task A_change_nobody_inherits_changes_nothing()
    {
        var (set, s) = await OpenGeneric();
        s.Set("datamodel/meta/0/layer_short", new JString("z"));
        var r = await ImpactChecker.CheckAsync(set, s.Entry, s.OriginalDocument, s.Document);
        Assert.Equal(0, r.Affected);
    }

    [Fact]
    public async Task A_new_unresolved_reference_is_a_new_issue_and_does_not_block()
    {
        var (set, s) = await OpenGeneric();
        s.Set("datamodel/simulation_settings/SEL/country_border_layer", new JString("Missing"));
        var r = await ImpactChecker.CheckAsync(set, s.Entry, s.OriginalDocument, s.Document);
        Assert.Equal(1, r.Regions.Count);
        var one = r.Regions[0];
        Assert.True(one.NewIssues.Any(i => i.Contains("Missing")), string.Join(" | ", one.NewIssues) + " / changed " + one.Changed + string.Join(",", one.Paths));
        Assert.False(r.Blocks);
    }

    [Fact]
    public async Task Renaming_a_generic_layer_that_a_region_uses_blocks_the_save()
    {
        var (set, s) = await OpenGeneric();
        Assert.True(s.Set("datamodel/meta/0/msp_config_generic_name", new JString("Z")).Ok);
        var r = await ImpactChecker.CheckAsync(set, s.Entry, s.OriginalDocument, s.Document);
        Assert.True(r.Blocks);
        var save = await ConfigSaver.SaveAsync(s, set);
        Assert.Equal(SaveStatus.Blocked, save.Status);
        Assert.Contains(save.Blocking, i => i.Path == "r.json");
        // nothing was written
        Assert.Contains("\"A\"", System.Text.Encoding.UTF8.GetString(await set.Store.ReadAsync("gen.json")));
    }

    [Fact]
    public async Task A_generic_is_saved_read_back_and_the_regions_are_not_touched()
    {
        var (set, s) = await OpenGeneric();
        var regionBefore = await set.Store.ReadAsync("r.json");
        s.Set("datamodel/meta/0/layer_geotype", new JString("raster"));
        var save = await ConfigSaver.SaveAsync(s, set, now: new DateTime(2026, 12, 15));
        Assert.True(save.Ok, save.Message);
        Assert.Contains("1 of 1 region(s) change", save.Message);
        Assert.False(s.Dirty);
        Assert.Equal(regionBefore, await set.Store.ReadAsync("r.json"));

        var back = JsonReader.Parse(System.Text.Encoding.UTF8.GetString(await set.Store.ReadAsync("gen.json"))).Root;
        Assert.Equal("raster", ((JString)back.GetObject("datamodel")!.GetArray("meta")!.Items[0].As<JObject>().Get("layer_geotype")!).Value);
        Assert.Equal("15/12/2026", ((JString)back.GetObject("metadata")!.Get("date_modified")!).Value);
    }

    [Fact]
    public async Task A_region_override_that_now_equals_the_generic_shows_as_same_as_inherited_and_is_pruned_on_its_save()
    {
        var (set, g) = await OpenGeneric();
        g.Set("datamodel/meta/0/layer_short", new JString("changed")); // what region r sets
        Assert.True((await ConfigSaver.SaveAsync(g, set)).Ok);
        await set.ScanAsync();
        await set.ClassifyAllAsync();
        var opened = await ConfigOpener.OpenAsync(set, set.Find("r.json")!);
        var r = EditSession.Open(opened)!;
        Assert.True(r.Find("datamodel/meta/0/layer_short")!.SameAsInherited);
        Assert.Contains("datamodel/meta/0/layer_short", ConfigSaver.PrunePlan(r).Select(p => string.Join("/", p)));
    }
}

public class QuickEditTests
{
    private static async Task<ConfigSet> Open()
    {
        var set = new ConfigSet(new MemoryConfigStore().Add("gen.json", Generic).Add("r.json", Region));
        await set.ScanAsync();
        await set.ClassifyAllAsync();
        return set;
    }

    private static async Task<JObject> Read(ConfigSet set, string path) =>
        JsonReader.Parse(System.Text.Encoding.UTF8.GetString(await set.Store.ReadAsync(path))).Root;

    private static string? Geotype(JObject doc) =>
        (doc.GetObject("datamodel")!.GetArray("meta")!.Items[0].As<JObject>().Get("layer_geotype") as JString)?.Value;

    [Fact]
    public async Task One_value_is_saved_to_the_region_and_nothing_else_is_pruned()
    {
        var set = await Open();
        // a redundant override that a normal save would prune must stay
        var r = await RegionQuickEdit.SetAsync(set, "r.json", "datamodel/meta/0/layer_geotype", new JString("raster"));
        Assert.True(r.Ok, r.Message);
        Assert.Equal("raster", Geotype(await Read(set, "r.json")));
        Assert.NotNull(r.Undo);
    }

    [Fact]
    public async Task Typing_the_generic_value_removes_the_override_and_undo_brings_it_back()
    {
        var set = await Open();
        await RegionQuickEdit.SetAsync(set, "r.json", "datamodel/meta/0/layer_geotype", new JString("raster"));
        var back = await RegionQuickEdit.SetAsync(set, "r.json", "datamodel/meta/0/layer_geotype", new JString("polygon"));
        Assert.True(back.Ok);
        Assert.Null(Geotype(await Read(set, "r.json")));
        var undo = await RegionQuickEdit.UndoAsync(set, back.Undo!);
        Assert.True(undo.Ok, undo.Message);
        Assert.Equal("raster", Geotype(await Read(set, "r.json")));
    }

    [Fact]
    public async Task Undo_is_refused_when_the_file_changed_after_our_write()
    {
        var set = await Open();
        var r = await RegionQuickEdit.SetAsync(set, "r.json", "datamodel/meta/0/layer_geotype", new JString("raster"));
        ((MemoryConfigStore)set.Store).Add("r.json", System.Text.Encoding.UTF8.GetString(await set.Store.ReadAsync("r.json")) + " ");
        var undo = await RegionQuickEdit.UndoAsync(set, r.Undo!);
        Assert.False(undo.Ok);
        Assert.Equal("raster", Geotype(await Read(set, "r.json")));
    }

    [Fact]
    public async Task A_value_that_cannot_be_edited_is_refused_and_the_file_is_untouched()
    {
        var set = await Open();
        var before = await set.Store.ReadAsync("r.json");
        var r = await RegionQuickEdit.SetAsync(set, "r.json", "metadata/parent", new JString("x"));
        Assert.False(r.Ok);
        Assert.Equal(before, await set.Store.ReadAsync("r.json"));
    }

    [Fact]
    public async Task The_value_of_an_inherited_row_has_a_view_path_in_the_region()
    {
        var set = await Open();
        var index = await OverrideIndex.BuildAsync(set, set.Find("gen.json")!, Generic.Length > 0 ? JsonReader.Parse(Generic).Root : null!);
        var row = index.ValuesAt("datamodel/meta/0/layer_geotype").Single();
        Assert.Equal("datamodel/meta/0/layer_geotype", row.ViewPath);
    }
}

public class LayerNamesTests
{
    [Fact]
    public async Task Layer_names_come_from_the_generic_name_or_the_layer_name()
    {
        var store = new MemoryConfigStore().Add("gen.json", T.Generic).Add("r.json", T.Region);
        var set = new ConfigSet(store);
        await set.ScanAsync();
        await set.ClassifyAllAsync();
        var s = EditSession.Open(await ConfigOpener.OpenAsync(set, set.Find("gen.json")!))!;
        var names = s.LayerNames();
        Assert.Equal(names.Distinct().Count(), names.Count);
    }
}

public class LayerListTests
{
    private static JArray Meta(EditSession s) => s.Document.GetObject("datamodel")!.GetArray("meta")!;
    private static List<string?> Names(EditSession s, string key) => Meta(s).Items.OfType<JObject>().Select(l => l.GetString(key)).ToList();

    [Fact]
    public async Task A_generic_gets_new_copied_removed_and_moved_layers_and_undo_takes_each_back()
    {
        var store = new MemoryConfigStore().Add("gen.json", T.Generic).Add("r.json", T.Region);
        var set = new ConfigSet(store);
        await set.ScanAsync();
        await set.ClassifyAllAsync();
        var s = EditSession.Open(await ConfigOpener.OpenAsync(set, set.Find("gen.json")!))!;
        var before = Meta(s).Count;
        Assert.NotNull(s.ListActionsFor("datamodel/meta"));
        Assert.True(s.ListAdd("datamodel/meta").Ok);
        Assert.Equal(before + 1, Meta(s).Count);
        Assert.Equal("new_layer", Names(s, "msp_config_generic_name")[^1]);
        Assert.True(s.ListAdd("datamodel/meta").Ok);
        Assert.Equal("new_layer_2", Names(s, "msp_config_generic_name")[^1]);
        Assert.True(s.ListDuplicate("datamodel/meta", 0).Ok);
        Assert.Equal("A_copy", Names(s, "msp_config_generic_name")[1]);
        Assert.True(s.ListMove("datamodel/meta", 1, 1).Ok);
        Assert.Equal("A_copy", Names(s, "msp_config_generic_name")[2]);
        Assert.True(s.ListRemove("datamodel/meta", 2).Ok);
        Assert.False(Names(s, "msp_config_generic_name").Contains("A_copy"));
        Assert.True(s.Undo());
        Assert.True(Names(s, "msp_config_generic_name").Contains("A_copy"));
    }

    [Fact]
    public async Task A_region_adds_a_layer_of_the_generic_or_a_layer_of_its_own_and_can_remove_one()
    {
        var (_, s) = await EditTests.Open();
        var before = Meta(s).Count;
        var spare = s.GenericLayerNames().First();
        Assert.True(s.LayerAddFromGeneric(spare).Ok);
        var added = Meta(s).Items.OfType<JObject>().Last();
        Assert.Equal(spare, added.GetString("msp_config_generic_name"));
        Assert.Equal(spare, added.GetString("layer_name"));
        Assert.False(s.LayerAddFromGeneric("nope").Ok);
        Assert.True(s.ListAdd("datamodel/meta").Ok);
        var own = Meta(s).Items.OfType<JObject>().Last();
        Assert.False(own.Has("msp_config_generic_name"));
        Assert.Equal("new_layer", own.GetString("layer_name"));
        Assert.True(own.Has("layer_geotype")); // shaped like the merged layers
        Assert.True(s.ListDuplicate("datamodel/meta", 0).Ok);
        Assert.False(Meta(s).Items.OfType<JObject>().ElementAt(1).Has("msp_config_generic_name"));
        Assert.True(s.ListRemove("datamodel/meta", 0).Ok);
        Assert.Equal(before + 3 - 1, Meta(s).Count);
    }
}
