using MspConfig.Core.Json;
using MspConfig.Core.Merge;
using static MspConfig.Core.Tests.T;

namespace MspConfig.Core.Tests;

public class MergeTests
{
    private static List<JObject> Layers(JObject m) =>
        m.GetObject("datamodel")!.GetArray("meta")!.Items.Cast<JObject>().ToList();

    [Fact]
    public void Layers_are_translated_to_region_names()
    {
        Assert.Equal("A_r,B_r,Own", string.Join(",", Layers(Merged()).Select(l => l.GetString("layer_name"))));
        Assert.All(Layers(Merged()), l => Assert.False(l.Has("msp_config_generic_name")));
    }

    [Fact]
    public void Layer_fields_override_or_inherit()
    {
        var l = Layers(Merged())[0];
        Assert.Equal("changed", l.GetString("layer_short"));
        Assert.Equal("polygon", l.GetString("layer_geotype"));
    }

    [Fact]
    public void Info_properties_merge_by_property_name()
    {
        var props = Layers(Merged())[0].GetArray("layer_info_properties")!;
        Assert.Equal("[{\"property_name\":\"p1\",\"x\":1},{\"property_name\":\"p2\",\"x\":9},{\"property_name\":\"p3\"}]", Compact(props));
    }

    [Fact]
    public void Restrictions_are_translated_filtered_and_grouped()
    {
        var rs = Merged().GetObject("datamodel")!.GetObject("restrictions")!;
        Assert.Equal("A_r|B_r,Own|A_r", string.Join(",", rs.Keys));
    }

    [Fact]
    public void Simulation_CEL_inherited_MEL_replaced_REL_absent()
    {
        var sim = Merged().GetObject("datamodel")!.GetObject("simulation_settings")!;
        Assert.Equal("{\"a\":1}", Compact(sim.Get("CEL")));
        Assert.Equal("{\"m\":1}", Compact(sim.Get("MEL")));
        Assert.False(sim.Has("REL"));
    }

    [Fact]
    public void SEL_adds_up_lists_and_deep_merges_objects()
    {
        var sel = Merged().GetObject("datamodel")!.GetObject("simulation_settings")!.GetObject("SEL")!;
        Assert.Equal("[\"A_r\",\"Own\"]", Compact(sel.Get("shipping_lane_layers")));
        Assert.Equal("B_r", sel.GetString("country_border_layer"));
        Assert.Equal("{\"y\":1,\"z\":2}", Compact(sel.Get("x")));
    }

    [Fact]
    public void Dependencies_come_from_the_pool_and_parent_is_removed()
    {
        var m = Merged();
        Assert.True(m.GetObject("datamodel")!.Has("dependencies"));
        Assert.False(m.GetObject("metadata")!.Has("parent"));
        Assert.True(m.GetObject("metadata")!.Has("region"));
    }

    [Fact]
    public void Resolvable_references_give_no_warnings()
    {
        var w = new List<string>();
        Merged(w);
        Assert.Empty(w);
    }

    [Fact]
    public void Empty_region_has_restrictions_object_and_filtered_SEL()
    {
        var d = MergeRegion("{\"metadata\":{},\"datamodel\":{\"meta\":[{\"msp_config_generic_name\":\"A\"}]}}").GetObject("datamodel")!;
        Assert.Equal(0, d.GetObject("restrictions")!.Count);
        Assert.Equal("[\"A\"]", Compact(d.GetObject("simulation_settings")!.GetObject("SEL")!.Get("shipping_lane_layers")));
        Assert.IsType<JNull>(d.GetObject("simulation_settings")!.Get("MEL"));
    }

    [Fact]
    public void Region_null_removes_an_inherited_simulation()
    {
        var m = MergeRegion("{\"metadata\":{},\"datamodel\":{\"meta\":[{\"msp_config_generic_name\":\"A\"}],\"simulation_settings\":{\"CEL\":null}}}");
        Assert.IsType<JNull>(m.GetObject("datamodel")!.GetObject("simulation_settings")!.Get("CEL"));
    }

    [Fact]
    public void Unknown_generic_layer_without_geotype_throws()
    {
        var e = Assert.Throws<MergeException>(() =>
            MergeRegion("{\"metadata\":{},\"datamodel\":{\"meta\":[{\"msp_config_generic_name\":\"Z\",\"layer_name\":\"z\"}]}}"));
        Assert.Contains("\"Z\"", e.Message);
    }

    [Fact]
    public void Alias_layer_with_geotype_is_allowed()
    {
        var m = MergeRegion("{\"metadata\":{},\"datamodel\":{\"meta\":[{\"msp_config_generic_name\":\"Z\",\"layer_name\":\"z\",\"layer_geotype\":\"point\"}]}}");
        Assert.Single(Layers(m));
    }

    [Fact]
    public void Unresolved_reference_is_kept_with_one_warning()
    {
        var w = new List<string>();
        MergeRegion("{\"metadata\":{},\"datamodel\":{\"meta\":[{\"msp_config_generic_name\":\"A\"}],\"restrictions\":{\"q\":[{\"startlayer\":\"A|1\",\"endlayer\":\"Nope\"}]}}}", w);
        Assert.Single(w, x => x.Contains("Nope"));
        Assert.Single(w, x => x.Contains("\"B\""));
    }

    [Fact]
    public void Old_style_CEL_is_deep_merged_over_the_pool()
    {
        var d = MergeRegion("{\"metadata\":{},\"datamodel\":{\"meta\":[{\"msp_config_generic_name\":\"A\"}],\"CEL\":{\"a\":5,\"n\":1}}}").GetObject("datamodel")!;
        Assert.Equal("{\"a\":5,\"n\":1}", Compact(d.GetObject("simulation_settings")!.Get("CEL")));
        Assert.False(d.Has("CEL"));
    }
}

public class ParentChainTests
{
    [Fact]
    public void Chain_merges_layers_by_name_and_adds_new_ones()
    {
        var src = new MemSource { ["gen.json"] = Generic, ["sub/child.json"] = Child, ["reg.json"] = Region.Replace("\"gen\"", "\"child\"") };
        var pool = ParentChain.PoolOf(src, P(src["reg.json"]));
        var pl = pool.GetObject("datamodel")!.GetArray("meta")!.Items.Cast<JObject>().ToList();
        Assert.Equal("A,B,C,D", string.Join(",", pl.Select(l => l.GetString("msp_config_generic_name"))));
        Assert.Equal("child", pl[0].GetString("layer_short"));
        Assert.Equal("msp_config_generic_name", pl[0].Keys[0]);
    }

    public static TheoryData<string, ParentProblemCode> Problems => new()
    {
        { "missing", ParentProblemCode.Missing },
        { "ambiguous", ParentProblemCode.Ambiguous },
        { "notgeneric", ParentProblemCode.NotGeneric },
        { "invalidname", ParentProblemCode.InvalidName },
        { "loop", ParentProblemCode.Loop },
        { "required", ParentProblemCode.Required },
    };

    [Theory, MemberData(nameof(Problems))]
    public void Parent_problems_are_reported(string scenario, ParentProblemCode code)
    {
        var (s, cfg) = scenario switch
        {
            "missing" => (new MemSource(), Region),
            "ambiguous" => (new MemSource { ["a/gen.json"] = Generic, ["b/gen.json"] = Generic }, Region),
            "notgeneric" => (new MemSource { ["gen.json"] = Region.Replace("\"gen\"", "\"zz\"") }, Region),
            "invalidname" => (new MemSource(), Region.Replace("\"gen\"", "\"../x\"")),
            "loop" => (new MemSource { ["gen.json"] = Generic.Replace("\"metadata\":{", "\"metadata\":{\"parent\":\"gen\",") }, Region),
            _ => (new MemSource(), "{\"datamodel\":{\"meta\":[{\"msp_config_generic_name\":\"A\"}]}}"),
        };
        var e = Assert.Throws<ParentProblemException>(() => ParentChain.PoolOf(s, P(cfg)));
        Assert.Equal(code, e.Code);
    }

    [Fact]
    public void IsGeneric_tells_generic_from_region()
    {
        Assert.True(ParentChain.IsGeneric(P(Generic)));
        Assert.False(ParentChain.IsGeneric(P(Region)));
    }
}
