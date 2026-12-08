using MspConfig.Core.Json;
using MspConfig.Core.Merge;
using static MspConfig.Core.Tests.T;

namespace MspConfig.Core.Tests;

public class ProvenanceTests
{
    private static readonly ViewNode Root = ProvenanceBuilder.Build(P(Generic), P(Region), Merged());
    private static ViewNode Dm => Root.Find("datamodel")!;
    private static ViewNode L0 => Dm.Find("meta")!.Children![0];

    [Fact]
    public void Inherited_layer_field_is_generic()
        => Assert.Equal(Origin.Generic, L0.Find("layer_geotype")!.Origin);

    [Fact]
    public void Overridden_layer_field_keeps_the_inherited_value()
    {
        var n = L0.Find("layer_short")!;
        Assert.Equal(Origin.Overridden, n.Origin);
        Assert.Equal("a", ((JString)n.Inherited!).Value);
    }

    [Fact]
    public void Layer_name_is_always_region()
        => Assert.Equal(Origin.Region, L0.Find("layer_name")!.Origin);

    [Fact]
    public void Layer_notes_tell_generic_from_region_only()
    {
        Assert.Equal("from_generic", L0.Note);
        Assert.Equal("region_only", Dm.Find("meta")!.Children![2].Note);
    }

    [Fact]
    public void Info_properties_are_generic_container_region()
    {
        var p = L0.Find("layer_info_properties")!.Children!;
        Assert.Equal(Origin.Generic, p[0].Origin);
        Assert.Equal(Origin.Container, p[1].Origin);
        Assert.Equal(Origin.Region, p[2].Origin);
        Assert.Equal(Origin.Overridden, p[1].Find("x")!.Origin);
    }

    [Fact]
    public void Restriction_items_are_labelled_by_source()
    {
        var rs = Dm.Find("restrictions")!;
        Assert.Equal(Origin.Generic, rs.Children![0].Children![0].Origin);
        Assert.Equal(Origin.Region, rs.Children[1].Children![0].Origin);
    }

    [Fact]
    public void Simulation_containers_count_overrides()
    {
        var sim = Dm.Find("simulation_settings")!;
        Assert.Equal(Origin.Generic, sim.Find("CEL")!.Origin);
        Assert.Equal(Origin.Overridden, sim.Find("MEL")!.Origin);
        Assert.True(sim.OverrideCount > 0);
    }

    [Fact]
    public void SEL_additive_items_and_nested_containers()
    {
        var sel = Dm.Find("simulation_settings")!.Find("SEL")!;
        var l = sel.Find("shipping_lane_layers")!.Children!;
        Assert.Equal(Origin.Generic, l[0].Origin);
        Assert.Equal(Origin.Region, l[1].Origin);
        Assert.Equal(Origin.Generic, sel.Find("x")!.Find("y")!.Origin);
        Assert.Equal(Origin.Region, sel.Find("x")!.Find("z")!.Origin);
    }

    [Fact]
    public void Other_datamodel_keys_are_region()
    {
        const string r = "{\"datamodel\":{\"meta\":[],\"edition_name\":\"e\"}}";
        var v = ProvenanceBuilder.Build(P(Generic), P(r), RegionMerger.Merge(P(Generic), P(r)));
        Assert.Equal(Origin.Region, v.Find("datamodel")!.Find("edition_name")!.Origin);
    }

    [Fact]
    public void Region_null_is_none_and_remembers_the_inherited_value()
    {
        const string r = "{\"datamodel\":{\"meta\":[],\"simulation_settings\":{\"CEL\":null}}}";
        var cel = ProvenanceBuilder.Build(P(Generic), P(r), RegionMerger.Merge(P(Generic), P(r)))
            .Find("datamodel")!.Find("simulation_settings")!.Find("CEL")!;
        Assert.Equal(Origin.None, cel.Origin);
        Assert.NotNull(cel.Inherited);
    }
}
