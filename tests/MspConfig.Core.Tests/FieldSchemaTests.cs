using MspConfig.Core.Json;
using MspConfig.Core.Schema;
using Xunit;

namespace MspConfig.Core.Tests;

public class FieldSchemaTests
{
    private const string Json = """
    {
      "type": "object",
      "properties": {
        "datamodel": {
          "type": "object",
          "properties": {
            "edition_colour": { "type": "string", "x-format": "color", "pattern": "^#[0-9A-Fa-f]{6}([0-9A-Fa-f]{2})?$" },
            "kind": { "type": "string", "enum": ["a", "b"], "description": "The kind" },
            "plan_type": { "oneOf": [ { "type": "integer", "minimum": 0 }, { "type": "string", "enum": ["x"] } ] },
            "other": { "$ref": "#/properties/datamodel/properties/kind" },
            "meta": {
              "type": "array",
              "items": { "type": "object", "properties": {
                "layer_active": { "type": "number", "x-widget": "checkbox" },
                "layer_type": { "type": "object", "patternProperties": { "[0-9]+": { "type": "object", "properties": {
                  "lineColor": { "type": "string", "format": "color" } } } } } } }
            },
            "tuple": { "type": "array", "items": [ { "type": "string" }, { "type": "number", "maximum": 5 } ] }
          }
        }
      }
    }
    """;

    private static readonly FieldSchema S = FieldSchema.Parse(Json);

    [Fact]
    public void Colour_comes_from_x_format_or_format_and_keeps_its_pattern()
    {
        var f = S.Lookup("datamodel/edition_colour")!;
        Assert.True(f.IsColor);
        Assert.Equal("^#[0-9A-Fa-f]{6}([0-9A-Fa-f]{2})?$", f.Pattern);
        Assert.True(S.Lookup("datamodel/meta/3/layer_type/0/lineColor")!.IsColor);
    }

    [Fact]
    public void Arrays_and_numeric_key_objects_are_walked_by_items_and_pattern_properties()
    {
        Assert.True(S.Lookup("datamodel/meta/12/layer_active")!.IsFlag);
        Assert.Null(S.Lookup("datamodel/meta/12/nope"));
        Assert.Equal(5, S.Lookup("datamodel/tuple/1")!.Maximum);
        Assert.Null(S.Lookup("datamodel/tuple/2"));
    }

    [Fact]
    public void Enum_description_and_ref_are_found()
    {
        var f = S.Lookup("datamodel/kind")!;
        Assert.Equal(new[] { "a", "b" }, f.Enum!.Select(n => ((JString)n).Value));
        Assert.Equal("The kind", f.Description);
        Assert.Equal("The kind", S.Lookup("datamodel/other")!.Description);
    }

    [Fact]
    public void A_one_of_at_the_leaf_lists_all_kinds_and_choices()
    {
        var f = S.Lookup("datamodel/plan_type")!;
        Assert.Equal(new[] { "integer", "string" }, f.Types);
        Assert.Equal(0, f.Minimum);
        Assert.Single(f.Enum!);
    }

    [Fact]
    public void Unknown_paths_and_a_different_schema_hash()
    {
        Assert.Null(S.Lookup("nothing/here"));
        Assert.NotEqual(S.Hash, FieldSchema.Parse("{}").Hash);
        Assert.Equal(S.Hash, FieldSchema.Parse(Json).Hash);
    }

    [Fact]
    public void The_real_config_tools_schema_is_readable()
    {
        var dir = AppContext.BaseDirectory;
        string? file = null;
        for (var d = new DirectoryInfo(dir); d != null && file == null; d = d.Parent)
        {
            var c = Path.Combine(d.FullName, "src", "MspConfig.Server", "Schema", "SessionConfigJSONSchema.json");
            if (File.Exists(c)) file = c;
        }
        if (file == null) return; // run from a place without the sources
        var real = FieldSchema.Parse(File.ReadAllText(file));
        Assert.Contains("string", real.Lookup("datamodel/meta/0/layer_geotype")!.Types);
        Assert.Contains("string", real.Lookup("datamodel/meta/0/layer_type/0/lineColor")!.Types);
        Assert.Contains("number", real.Lookup("datamodel/meta/0/layer_active")!.Types);
    }

    [Fact]
    public void Overridable_flags_count_for_everything_below_the_field_and_the_nearest_one_wins()
    {
        var schema = FieldSchema.Parse("""
        { "type": "object", "properties": { "datamodel": { "type": "object", "properties": {
          "free": { "type": "object", "x-overridable": true, "properties": {
              "inner": { "type": "string" }, "bad": { "type": "string", "x-overridable-forced": true } } },
          "fixed": { "type": "object", "x-overridable-forced": true, "properties": { "inner": { "type": "string" } } },
          "plain": { "type": "string" } } } } }
        """);

        Assert.True(schema.Lookup("datamodel/free")!.Overridable);
        Assert.True(schema.Lookup("datamodel/free/inner")!.Overridable);
        Assert.True(schema.Lookup("datamodel/free/bad")!.OverridableForced);
        Assert.False(schema.Lookup("datamodel/free/bad")!.Overridable);
        Assert.True(schema.Lookup("datamodel/fixed/inner")!.OverridableForced);
        var plain = schema.Lookup("datamodel/plain")!;
        Assert.False(plain.Overridable);
        Assert.False(plain.OverridableForced);
    }
}
