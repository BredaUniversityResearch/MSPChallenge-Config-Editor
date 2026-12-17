using MspConfig.Core.Documents;
using MspConfig.Core.Editing;
using MspConfig.Core.Json;
using MspConfig.Core.Merge;
using static MspConfig.Core.Tests.T;

namespace MspConfig.Core.Tests;

public class ListEditTests
{
    private const string Deps = "datamodel/dependencies";

    [Fact]
    public async Task A_value_inside_an_inherited_list_copies_the_list_into_the_region()
    {
        var (_, s) = await EditTests.Open();
        Assert.Null(s.WhyNotEditable(Deps + "/0/d"));
        Assert.True(s.Set(Deps + "/0/d", new JNumber("5")).Ok);
        Assert.Equal("""[{"d":5}]""", Compact(s.Document.GetObject("datamodel")!.Get("dependencies")));
        Assert.Equal(Origin.Overridden, s.Find(Deps)!.Origin);
        Assert.Equal("5", ((JNumber)s.Find(Deps + "/0/d")!.Value!).Raw);
    }

    [Fact]
    public async Task Reset_whole_removes_an_object_or_list_of_the_region_and_undo_brings_it_back()
    {
        var (_, s) = await EditTests.Open();
        s.Set(Deps + "/0/d", new JNumber("5"));
        Assert.True(s.ResetWhole(Deps).Ok);
        Assert.False(s.Document.GetObject("datamodel")!.Has("dependencies"));
        Assert.True(s.Undo());
        Assert.True(s.Document.GetObject("datamodel")!.Has("dependencies"));
        Assert.False(s.ResetWhole("metadata/region").Ok);
    }

    [Fact]
    public async Task A_list_equal_to_the_generics_is_removed_again_and_undo_restores_it()
    {
        var (_, s) = await EditTests.Open();
        s.Set(Deps + "/0/d", new JNumber("5"));
        Assert.True(s.Set(Deps + "/0/d", new JNumber("1")).Ok);
        Assert.False(s.Document.GetObject("datamodel")!.Has("dependencies"));
        Assert.True(s.Undo());
        Assert.True(s.Document.GetObject("datamodel")!.Has("dependencies"));
    }

    [Fact]
    public async Task Items_are_added_duplicated_moved_and_removed()
    {
        var (_, s) = await EditTests.Open();
        Assert.True(s.ListAdd(Deps).Ok);
        Assert.Equal("""[{"d":1},{"d":1}]""", Compact(s.Document.GetObject("datamodel")!.Get("dependencies")));
        Assert.True(s.Set(Deps + "/1/d", new JNumber("2")).Ok);
        Assert.True(s.ListMove(Deps, 1, -1).Ok);
        Assert.Equal("""[{"d":2},{"d":1}]""", Compact(s.Document.GetObject("datamodel")!.Get("dependencies")));
        Assert.True(s.ListDuplicate(Deps, 0).Ok);
        Assert.Equal(3, ((JArray)s.Document.GetObject("datamodel")!.Get("dependencies")!).Count);
        Assert.True(s.ListRemove(Deps, 0).Ok);
        Assert.True(s.ListRemove(Deps, 0).Ok);
        // back to the generic's single item: no override
        Assert.False(s.Document.GetObject("datamodel")!.Has("dependencies"));
        Assert.False(s.ListMove(Deps, 0, -1).Ok);
    }

    [Fact]
    public async Task Reset_list_drops_the_regions_copy()
    {
        var (_, s) = await EditTests.Open();
        s.ListAdd(Deps);
        Assert.True(s.ListActionsFor(Deps)!.CanReset);
        Assert.True(s.Reset(Deps + "/0/d").Ok);
        Assert.False(s.Document.GetObject("datamodel")!.Has("dependencies"));
        Assert.False(s.ListActionsFor(Deps)!.CanReset);
    }

    [Fact]
    public async Task List_actions_tell_lists_and_items_apart()
    {
        var (_, s) = await EditTests.Open();
        var list = s.ListActionsFor(Deps)!;
        Assert.True(list.IsList);
        Assert.Equal(1, list.Count);
        var item = s.ListActionsFor(Deps + "/0")!;
        Assert.True(item.IsItem);
        Assert.Equal(0, item.Index);
        Assert.Null(s.ListActionsFor("datamodel/meta/0/layer_geotype"));
        Assert.True(s.ListActionsFor("datamodel/restrictions")!.IsRestriction);
    }

    [Fact]
    public async Task Generic_restrictions_and_layer_reference_lists_are_not_edited()
    {
        var (_, s) = await EditTests.Open();
        Assert.NotNull(s.WhyNotEditable("datamodel/restrictions/A_r|B_r/0/v"));
        Assert.NotNull(s.WhyNotEditable("datamodel/simulation_settings/SEL/shipping_lane_layers/0"));
        Assert.False(s.ListAdd("datamodel/simulation_settings/SEL/shipping_lane_layers").Ok);
    }

    [Fact]
    public async Task A_numbered_key_of_an_object_is_a_plain_key_and_the_list_reset_works_on_the_list_row()
    {
        var (_, s) = await EditTests.Open();
        const string lt = "datamodel/meta/0/layer_type/0/displayName";
        Assert.Null(s.WhyNotEditable(lt));
        Assert.True(s.Set(lt, new JString("x")).Ok);
        Assert.Equal(Origin.Overridden, s.Find(lt)!.Origin);
        Assert.True(s.Reset(lt).Ok);
        Assert.Equal(Origin.Generic, s.Find(lt)!.Origin);

        s.ListAdd(Deps);
        Assert.True(s.ResetList(Deps).Ok); // on the list row itself, which is no single value
        Assert.False(s.Document.GetObject("datamodel")!.Has("dependencies"));
    }

    // ---- layer info properties -------------------------------------------------------------------------

    private const string Info = "datamodel/meta/0/layer_info_properties";

    [Fact]
    public async Task An_info_property_field_is_overridden_by_name_and_only_that_field_is_written()
    {
        var (_, s) = await EditTests.Open();
        Assert.Equal("p1", s.Find(Info + "/0")!.Note);
        Assert.Null(s.WhyNotEditable(Info + "/0/x"));
        Assert.True(s.Set(Info + "/0/x", new JNumber("7")).Ok);
        var items = (JArray)s.Document.GetObject("datamodel")!.GetArray("meta")!.Items[0].As<JObject>().Get("layer_info_properties")!;
        Assert.Equal("""{"property_name":"p1","x":7}""", Compact(items.Items[^1]));
        Assert.Equal(Origin.Overridden, s.Find(Info + "/0/x")!.Origin);
    }

    [Fact]
    public async Task Typing_the_generic_value_or_resetting_an_info_field_removes_it_and_an_empty_item()
    {
        var (_, s) = await EditTests.Open();
        s.Set(Info + "/0/x", new JNumber("7"));
        Assert.True(s.Set(Info + "/0/x", new JNumber("1")).Ok); // the generic's value
        var layer = s.Document.GetObject("datamodel")!.GetArray("meta")!.Items[0].As<JObject>();
        Assert.DoesNotContain("p1", Compact(layer.Get("layer_info_properties")));
        // p2 is overridden in the region (x = 9); resetting x leaves only the name, so the item goes
        Assert.True(s.Reset(Info + "/1/x").Ok);
        Assert.DoesNotContain("p2", Compact(layer.Get("layer_info_properties")));
        Assert.Contains("p3", Compact(layer.Get("layer_info_properties")));
        Assert.True(s.Undo());
        Assert.Contains("p2", Compact(layer.Get("layer_info_properties")));
    }

    [Fact]
    public async Task Region_only_info_properties_can_be_added_and_removed_but_generic_ones_cannot()
    {
        var (_, s) = await EditTests.Open();
        Assert.True(s.ListActionsFor(Info + "/2")!.CanRemoveInfo);   // p3: only in the region
        Assert.False(s.ListActionsFor(Info + "/0")!.CanRemoveInfo);  // p1: from the generic
        Assert.False(s.InfoRemove(Info + "/0").Ok);
        Assert.True(s.InfoRemove(Info + "/2").Ok);
        Assert.True(s.InfoAdd("datamodel/meta/0", "p9").Ok);
        Assert.Contains("p9", Compact(s.Document.GetObject("datamodel")!.GetArray("meta")!.Items[0].As<JObject>().Get("layer_info_properties")));
        Assert.False(s.InfoAdd("datamodel/meta/0", "p1").Ok);
        Assert.True(s.ListActionsFor(Info)!.IsInfoList);
    }

    [Fact]
    public async Task A_saved_list_edit_survives_a_reopen()
    {
        var (set, s) = await EditTests.Open();
        s.ListAdd(Deps);
        s.Set(Deps + "/1/d", new JNumber("3"));
        s.Set(Info + "/0/x", new JNumber("7"));
        var saved = await ConfigSaver.SaveAsync(s, set);
        Assert.True(saved.Ok, saved.Message);
        var again = await ConfigOpener.OpenAsync(set, set.Find("r.json")!);
        var view = again.View!;
        Assert.Equal("3", ((JNumber)ViewTreeFind(again, Deps + "/1/d")!.Value!).Raw);
        Assert.Equal("7", ((JNumber)ViewTreeFind(again, Info + "/0/x")!.Value!).Raw);
        Assert.NotNull(view);
    }

    private static ViewNode? ViewTreeFind(OpenedConfig o, string path)
    {
        var node = o.View;
        foreach (var step in path.Split('/'))
        {
            node = node == null ? null : ViewTree.Rows(node).FirstOrDefault(c => c.Key == step);
            if (node == null) return null;
        }
        return node;
    }
}

/// <summary>Editing inside a real list changes exactly that value in the merged result, and survives a save.</summary>
public class ListGoldenTests
{
    public static IEnumerable<object[]> Regions() =>
        GoldenTests.SplitFiles().Where(r => !((string)r[0]).StartsWith("<") && !Path.GetFileName((string)r[0]).StartsWith("generic"));

    [Theory, MemberData(nameof(Regions))]
    public async Task One_value_in_the_dependencies_changes_only_that_value(string rel)
    {
        var tmp = Directory.CreateTempSubdirectory("msplist").FullName;
        try
        {
            foreach (var d in Directory.GetDirectories(Path.Combine(Repo.Golden(), "split"), "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(d.Replace(Path.Combine(Repo.Golden(), "split"), tmp));
            foreach (var f in Directory.GetFiles(Path.Combine(Repo.Golden(), "split"), "*", SearchOption.AllDirectories))
                File.Copy(f, f.Replace(Path.Combine(Repo.Golden(), "split"), tmp), true);
            var set = new ConfigSet(new MspConfig.Stores.DirectoryConfigStore("g", tmp));
            await set.ScanAsync();
            await set.ClassifyAllAsync();
            var entry = set.Find(rel)!;
            if (entry.Kind != ConfigKind.Region) return;
            var opened = await ConfigOpener.OpenAsync(set, entry);
            var s = EditSession.Open(opened)!;

            var deps = opened.Final.GetObject("datamodel")!.Get("dependencies");
            var path = deps == null ? null : FirstString(deps, "datamodel/dependencies");
            if (path == null) return; // this region has no text in its dependencies
            var expected = (JObject)opened.Final.DeepClone();
            var parent = KeyOp.Navigate(expected, path.Split('/')[..^1]);
            var last = path.Split('/')[^1];
            var changed = new JString("EDITED");
            if (parent is JObject po) po.Set(last, changed); else ((JArray)parent!).Items[int.Parse(last)] = changed;

            Assert.True(s.Set(path, new JString("EDITED")).Ok);
            Assert.Equal(JsonWriter.Pretty(expected.Get("datamodel")!), JsonWriter.Pretty(s.Opened.Final.Get("datamodel")!));

            var saved = await ConfigSaver.SaveAsync(s, set);
            Assert.True(saved.Ok, saved.Message);
            var again = await ConfigOpener.OpenAsync(set, set.Find(rel)!);
            Assert.Equal(JsonWriter.Pretty(expected.Get("datamodel")!), JsonWriter.Pretty(again.Final.Get("datamodel")!));
        }
        finally { Directory.Delete(tmp, true); }
    }

    private static string? FirstString(JNode n, string path)
    {
        switch (n)
        {
            case JString: return path;
            case JObject o:
                foreach (var (k, v) in o.Items) if (FirstString(v, path + "/" + k) is { } p) return p;
                return null;
            case JArray a:
                for (var i = 0; i < a.Count; i++) if (FirstString(a.Items[i], path + "/" + i) is { } p) return p;
                return null;
            default: return null;
        }
    }

    [Fact]
    public async Task A_field_the_schema_lists_but_the_item_lacks_can_be_added()
    {
        var old = ConfigOpener.Schema;
        ConfigOpener.Schema = Core.Schema.FieldSchema.Parse("""
        { "properties": { "datamodel": { "x-overridable": true, "properties": { "dependencies": { "type": "array",
          "items": { "properties": { "d": { "type": "integer" }, "e": { "enum": ["a", "b"] } } } } } } } }
        """);
        try
        {
            var (_, s) = await EditTests.Open();
            Assert.Equal(new[] { "e" }, s.MissingFields("datamodel/dependencies/0"));
            Assert.True(s.AddField("datamodel/dependencies/0", "e").Ok);
            Assert.Equal("""[{"d":1,"e":"a"}]""", Compact(s.Document.GetObject("datamodel")!.Get("dependencies")));
            Assert.Empty(s.MissingFields("datamodel/dependencies/0"));
        }
        finally { ConfigOpener.Schema = old; }
    }

    [Fact]
    public async Task Raster_size_fields_are_only_offered_for_raster_layers()
    {
        var old = ConfigOpener.Schema;
        ConfigOpener.Schema = Core.Schema.FieldSchema.Parse("""
        { "properties": { "datamodel": { "x-overridable": true, "properties": { "meta": { "type": "array",
          "items": { "properties": { "layer_geotype": { "type": "string" }, "layer_width": { "type": "integer" } } } } } } } }
        """);
        try
        {
            var (_, s) = await EditTests.Open();
            Assert.False(s.MissingFields("datamodel/meta/0").Contains("layer_width"));
            Assert.True(s.Set("datamodel/meta/0/layer_geotype", new JString("raster")).Ok);
            Assert.True(s.MissingFields("datamodel/meta/0").Contains("layer_width"));
        }
        finally { ConfigOpener.Schema = old; }
    }
}
