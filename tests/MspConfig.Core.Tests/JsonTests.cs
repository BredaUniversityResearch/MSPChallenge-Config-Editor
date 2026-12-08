using MspConfig.Core.Json;
using static MspConfig.Core.Tests.T;

namespace MspConfig.Core.Tests;

public class JsonTests
{
    private const string Src =
        "{\n  \"a\": 0.0,\n  \"b\": [],\n  \"c\": {},\n  \"d\": \"x/y \u00e9 \\u2028 \\n\",\n  \"e\": [1, 2.50, 1e3]\n}";

    private static string Pretty() => JsonWriter.Pretty(JsonReader.Parse("\uFEFF" + Src).Root);

    [Fact]
    public void Pretty_keeps_raw_numbers()
    {
        var o = Pretty();
        Assert.True(o.Contains("\"a\": 0.0") && o.Contains("2.50") && o.Contains("1e3"), o);
    }

    [Fact]
    public void Pretty_writes_empty_containers_inline()
    {
        var o = Pretty();
        Assert.True(o.Contains("\"b\": []") && o.Contains("\"c\": {}"), o);
    }

    [Fact]
    public void Pretty_escapes_U2028_and_keeps_slash_and_non_ascii()
    {
        var o = Pretty();
        Assert.True(o.Contains("x/y \u00e9 \\u2028 \\n"), o);
    }

    [Fact]
    public void Pretty_ends_with_one_LF_and_has_no_CR()
    {
        var o = Pretty();
        Assert.True(o.EndsWith("}\n") && !o.Contains('\r'));
    }

    [Fact]
    public void Round_trip_is_stable()
    {
        var o = Pretty();
        Assert.Equal(o, JsonWriter.Pretty(JsonReader.Parse(o).Root));
    }

    [Fact]
    public void Compact_writes_numbers_like_Newtonsoft()
    {
        var r = JsonReader.Parse(Src).Root;
        Assert.Equal("{\"a\":0.0,\"b\":[],\"c\":{},\"d\":\"x/y \u00e9 \u2028 \\n\",\"e\":[1,2.5,1000.0]}", JsonWriter.Compact(r));
    }

    [Fact]
    public void Duplicate_key_keeps_first_position_last_value_and_warns()
    {
        var dup = JsonReader.Parse("{\"k\":1,\"x\":2,\"k\":3}");
        Assert.Equal(new[] { "k", "x" }, dup.Root.Keys.ToArray());
        Assert.Equal("3", ((JNumber)dup.Root.Get("k")!).Raw);
        Assert.Single(dup.Warnings);
    }

    [Fact]
    public void Keys_that_differ_only_in_case_are_kept()
    {
        Assert.Equal(2, JsonReader.Parse("{\"A\":1,\"a\":2}").Root.Count);
    }

    [Fact]
    public void Trailing_comma_is_rejected_with_a_line_number()
    {
        var e = Assert.Throws<JsonParseException>(() => JsonReader.Parse("{\"a\":1,}"));
        Assert.Equal(1, e.Line);
    }

    [Fact]
    public void Top_level_array_is_rejected()
    {
        Assert.Throws<JsonParseException>(() => JsonReader.Parse("[1]"));
    }

    [Fact]
    public void Git_LFS_pointer_is_named()
    {
        var e = Assert.Throws<JsonParseException>(() => JsonReader.Parse("version https://git-lfs.github.com/spec/v1\noid sha256:1"));
        Assert.Contains("LFS", e.Message);
    }

    [Fact]
    public void Numbers_compare_canonically()
    {
        Assert.True(JEquality.Same(P("{\"a\":5}").Get("a"), P("{\"a\":5.0}").Get("a")));
        Assert.False(JEquality.Same(P("{\"a\":0.4}").Get("a"), P("{\"a\":0.5}").Get("a")));
    }
}

public class ConfigOrderTests
{
    [Fact]
    public void Keys_sort_digits_first_then_ascii_case_folded()
    {
        var keys = new[] { "b", "10", "A", "a", "2", "B", "_x" }.ToList();
        keys.Sort(ConfigOrder.CompareKeys);
        Assert.Equal("2,10,_x,A,a,B,b", string.Join(",", keys));
    }

    [Fact]
    public void Config_orders_layers_and_writes_whole_floats_as_ints()
    {
        var ordered = ConfigOrder.Config(P(
            "{\"z\":1.0,\"y\":0.40,\"x\":{\"b\":1,\"a\":2},\"datamodel\":{\"meta\":[{\"layer_tags\":[],\"zzz\":1,\"layer_name\":\"n\",\"msp_config_generic_name\":\"g\"}]}}"));
        Assert.Equal(
            "{\"datamodel\":{\"meta\":[{\"msp_config_generic_name\":\"g\",\"layer_name\":\"n\",\"layer_tags\":[],\"zzz\":1}]},\"x\":{\"a\":2,\"b\":1},\"y\":0.4,\"z\":1}",
            JsonWriter.Compact(ordered));
    }

    [Fact]
    public void Metadata_is_the_first_key_of_the_top_level_only()
    {
        var o = ConfigOrder.Config(P("{\"zzz\":1,\"datamodel\":{\"metadata\":2,\"a\":3},\"metadata\":{\"b\":1,\"a\":2}}"));
        Assert.Equal("metadata,datamodel,zzz", string.Join(",", o.Keys));
        Assert.Equal("a,metadata", string.Join(",", o.GetObject("datamodel")!.Keys));
        Assert.Equal("a,b", string.Join(",", o.GetObject("metadata")!.Keys));
    }
}
