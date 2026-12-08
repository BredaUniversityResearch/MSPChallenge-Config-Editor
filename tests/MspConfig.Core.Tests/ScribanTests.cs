using MspConfig.Core.Json;
using MspConfig.Core.Scriban;
using static MspConfig.Core.Tests.T;

namespace MspConfig.Core.Tests;

public class ScribanTests
{
    private static string Body(string json, string? inc = null) => ScribanTemplateGenerator.Generate(P(json), inc) ?? "<null>";

    [Fact]
    public void No_for_loop_gives_null()
        => Assert.Null(ScribanTemplateGenerator.Generate(P("{\"a\":1}"), null));

    [Fact]
    public void Item_form()
    {
        var o = Body("{\"datamodel\":{\"fleets\":[{\"name\":\"{{f.Name}}\",\"v\":0.0,\"//scriban_for_loop_array_name\":\"F\",\"//scriban_for_loop_element_name\":\"f\"},{\"name\":\"other\"}],\"//scriban_include_file\":\"inc.scriban\"}}");
        Assert.Equal("{\"datamodel\":{\"fleets\":[\n{{- for f in F }}\n{\n  \"name\": \"{{f.Name}}\",\n  \"v\": 0.0\n}\n{{ if !for.last }},{{ end }}{{- end }}\n,{\"name\":\"other\"}]}}", o);
    }

    [Fact]
    public void Container_form_with_include_text()
    {
        var o = Body("{\"x\":{\"items\":[{\"k\":1}],\"//scriban_for_loops\":{\"items\":{\"//scriban_for_loop_array_name\":\"A\",\"//scriban_for_loop_element_name\":\"a\"}}}}", "INC\n");
        Assert.Equal("INC\n{\"x\":{\"items\":[\n{{- for a in A }}\n{\n  \"k\": 1\n}\n{{ if !for.last }},{{ end }}{{- end }}\n]}}", o);
    }

    [Fact]
    public void Countries_header_comes_from_the_first_polygon_EEZ_layer()
    {
        var o = Body("{\"datamodel\":{\"meta\":[{\"layer_tags\":[\"Polygon\",\"EEZ\"],\"layer_type\":{\"0\":{\"displayName\":\"NL\",\"value\":0,\"countryCode\":\"NLD\"},\"1\":{\"displayName\":\"x\",\"value\":1}}}],\"l\":[{\"k\":1,\"//scriban_for_loop_array_name\":\"A\",\"//scriban_for_loop_element_name\":\"a\"}]}}");
        Assert.StartsWith("{{-\n_Countries = [{\"Code\":\"NLD\",\"Name\":\"NL\",\"Id\":0}]\n-}}\n", o);
    }

    [Fact]
    public void Markers_are_stripped_from_nested_loops()
    {
        var o = Body("{\"o\":[{\"in\":[{\"z\":1,\"//scriban_for_loop_array_name\":\"B\",\"//scriban_for_loop_element_name\":\"b\"}],\"//scriban_for_loop_array_name\":\"A\",\"//scriban_for_loop_element_name\":\"a\"}]}");
        Assert.DoesNotContain("//scriban_", o);
    }

    [Fact]
    public void Output_is_UTF8_without_BOM()
        => Assert.Equal(0xC3, ScribanTemplateGenerator.ToBytes("é")[0]);

    [Fact]
    public void Quirk_marker_as_first_key_stays_in_the_output()
    {
        var o = Body("{\"o\":[{\"//scriban_for_loop_array_name\":\"A\",\"//scriban_for_loop_element_name\":\"a\",\"k\":1}]}");
        Assert.Contains("//scriban_for_loop_array_name", o);
    }

    [Fact]
    public void NS_Basic_sample_is_byte_identical()
    {
        var dir = Repo.FindUp("data/scriban") ?? throw new DirectoryNotFoundException("tests/data/scriban not found");
        string Read(string f) => File.ReadAllText(Path.Combine(dir, f), Utf8);
        var got = ScribanTemplateGenerator.Generate(JsonReader.Parse(Read("NS_Basic.json")).Root, Read("include.json.scriban"));
        var expected = Read("NS_Basic.json.scriban");
        Assert.True(got == expected, FirstDifference(expected, got ?? ""));
    }
}
