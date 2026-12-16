using MspConfig.Core.Json;
using MspConfig.Core.Merge;
using MspConfig.Core.Shape;
using static MspConfig.Core.Tests.T;

namespace MspConfig.Core.Tests;

public class ShapeTests
{
    private const string OldCfg =
        "{\"metadata\":{\"config_version\":\"1\"},\"datamodel\":{\"a\":1,\"CEL\":{\"c\":1},\"b\":[1],\"SEL\":null,\"MEL\":{\"m\":0.0},\"REL\":{\"r\":1},\"z\":2}}";

    [Fact]
    public void Old_shape_is_detected_and_converted_in_place()
    {
        Assert.Equal(ConfigShape.Old, ShapeConverter.Detect(P(OldCfg)));
        var conv = ShapeConverter.ToNewShape(P(OldCfg), out var was);
        var dm = conv.GetObject("datamodel")!;
        Assert.True(was);
        Assert.Equal("a,simulation_settings,b,z", string.Join(",", dm.Keys));
        Assert.Equal("{\"CEL\":{\"c\":1},\"SEL\":null,\"MEL\":{\"m\":0.0},\"REL\":{\"r\":1}}", Compact(dm.Get("simulation_settings")));
    }

    [Fact]
    public void New_shape_is_unchanged_and_round_trips()
    {
        var conv = ShapeConverter.ToNewShape(P(OldCfg), out _);
        var again = ShapeConverter.ToNewShape(conv, out var changed);
        Assert.Equal(JsonWriter.Pretty(conv), JsonWriter.Pretty(again));
        Assert.False(changed);
        Assert.Equal(ConfigShape.New, ShapeConverter.Detect(conv));
        Assert.Equal(JsonWriter.Pretty(conv),
            JsonWriter.Pretty(ShapeConverter.ToNewShape(JsonReader.Parse(JsonWriter.Pretty(conv)).Root, out _)));
    }

    [Fact]
    public void Mixed_shape_old_key_wins_as_a_whole()
    {
        var mixed = P("{\"datamodel\":{\"SEL\":{\"port_intensity\":5,\"shipping_lane_layers\":[\"A\"]},\"simulation_settings\":{\"CEL\":{\"k\":1},\"SEL\":{\"port_intensity\":3,\"extra\":1}}}}");
        Assert.Equal(ConfigShape.Mixed, ShapeConverter.Detect(mixed));
        Assert.Equal("{\"simulation_settings\":{\"CEL\":{\"k\":1},\"SEL\":{\"port_intensity\":5,\"shipping_lane_layers\":[\"A\"]}}}",
            Compact(ShapeConverter.ToNewShape(mixed, out _).Get("datamodel")));
    }

    [Fact]
    public void Mixed_shape_old_null_wins_over_an_object()
    {
        var c = ShapeConverter.ToNewShape(P("{\"datamodel\":{\"SEL\":null,\"simulation_settings\":{\"SEL\":{\"a\":1}}}}"), out _);
        Assert.Contains("\"SEL\":null", Compact(c));
    }

    [Fact]
    public void Nothing_is_invented_when_there_are_no_simulations()
    {
        var c = ShapeConverter.ToNewShape(P("{\"datamodel\":{\"a\":1}}"), out var changed);
        Assert.False(changed);
        Assert.Equal(ConfigShape.NoSimulations, ShapeConverter.Detect(c));
        Assert.False(c.GetObject("datamodel")!.Has("simulation_settings"));
    }

    [Fact]
    public void Stripped_configs_are_recognised_by_parent_or_generic_layer()
    {
        Assert.Equal(ConfigShape.Stripped, ShapeConverter.Detect(P("{\"metadata\":{\"parent\":null},\"datamodel\":{}}")));
        Assert.Equal(ConfigShape.Stripped, ShapeConverter.Detect(P("{\"datamodel\":{\"meta\":[{\"msp_config_generic_name\":\"x\"}]}}")));
    }

    [Fact]
    public void Old_layer_fields_are_kept()
    {
        var c = ShapeConverter.ToNewShape(P("{\"datamodel\":{\"meta\":[{\"layer_information\":\"i\",\"layer_width\":1}],\"CEL\":{}}}"), out _);
        Assert.Contains("layer_information", Compact(c.GetObject("datamodel")!.Get("meta")));
    }
}

public class MetadataTests
{
    [Fact]
    public void Without_a_version_the_editor_version_of_the_file_stays()
    {
        var c = P("{\"metadata\":{\"editor_version\":\"2.0.0\"},\"datamodel\":{}}");
        MetadataStamper.Stamp(c, new DateTime(2026, 8, 31), null);
        Assert.Equal("2.0.0", c.GetObject("metadata")!.GetString("editor_version"));
        MetadataStamper.Stamp(c, new DateTime(2026, 8, 31), "6.0.5");
        Assert.Equal("6.0.5", c.GetObject("metadata")!.GetString("editor_version"));
    }

    [Fact]
    public void Stamp_sets_the_editor_fields_and_keeps_the_rest()
    {
        var c = P("{\"metadata\":{\"config_version\":\"7\",\"errors\":[]},\"datamodel\":{\"a\":1}}");
        MetadataStamper.Stamp(c, new DateTime(2026, 8, 31), "ed1");
        var md = c.GetObject("metadata")!;
        Assert.Equal("31/08/2026", md.GetString("date_modified"));
        Assert.Equal("ed1", md.GetString("editor_version"));
        Assert.Equal("7", md.GetString("config_version"));
        Assert.Equal("0", ((JNumber)md.Get("errors")!).Raw);
        var h = md.GetString("data_model_hash")!;
        Assert.Equal(64, h.Length);
        Assert.All(h, ch => Assert.True(char.IsAsciiHexDigitUpper(ch) || char.IsAsciiDigit(ch)));
    }

    [Fact]
    public void Hash_follows_the_datamodel_only()
    {
        var c = P("{\"metadata\":{\"x\":1},\"datamodel\":{\"a\":1}}");
        Assert.Equal(MetadataStamper.DataModelHash(P("{\"datamodel\":{\"a\":1}}")), MetadataStamper.DataModelHash(c));
    }
}
