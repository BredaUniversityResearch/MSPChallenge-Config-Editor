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
                "layer_active": { "type": "number", "x-ui-widget": "checkbox" },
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

    private const string LayoutJson = """
    { "type": "object", "properties": { "o": { "type": "object", "x-ui-sections": ["B", "A"], "properties": {
        "z": { "x-ui-section": "A" }, "y": { "x-ui-section": "A", "x-ui-after": "z" }, "a": { "x-ui-section": "A" },
        "x": { "x-ui-after": "y" }, "w": { "x-ui-section": "B" }, "c": { "x-ui-section": "C" }, "free": {}
    } } } }
    """;

    [Fact]
    public void Layout_orders_by_section_then_after_then_alphabet()
    {
        var s = FieldSchema.Parse(LayoutJson);
        var keys = new[] { "z", "y", "a", "x", "w", "c", "free", "extra" };
        var l = s.Layout("o", keys);
        // unsectioned first (alphabetical, unknown keys included), then B, A (listed order), then C; "x" follows "y" into A
        Assert.Equal(new[] { "extra", "free", "w", "a", "z", "y", "x", "c" }, l.Select(x => x.Key));
        Assert.Equal("A", l.First(x => x.Key == "x").Section);
        Assert.Null(l.First(x => x.Key == "free").Section);
    }

    [Fact]
    public void Layout_keeps_the_place_of_an_absent_anchor_and_the_given_order_without_x_ui_keywords()
    {
        var s = FieldSchema.Parse(LayoutJson);
        Assert.Equal(new[] { "a", "x" }, s.Layout("o", new[] { "x", "a" }).Select(x => x.Key));
        Assert.Equal(new[] { "kind", "edition_colour" }, s.Layout("datamodel", new[] { "kind", "edition_colour" }).Select(x => x.Key));
    }

    [Fact]
    public void The_ui_label_is_read()
    {
        var s = FieldSchema.Parse("""{ "properties": { "a": { "type": "string", "x-ui-label": "Nice name" }, "b": { "type": "string" } } }""");
        Assert.Equal("Nice name", s.Lookup("a")!.UiLabel);
        Assert.Null(s.Lookup("b")!.UiLabel);
    }

    [Fact]
    public void X_ui_first_heads_the_section_and_the_item_label_is_read()
    {
        var s = FieldSchema.Parse("""
        { "properties": { "o": { "type": "array", "x-ui-item-label": "n", "items": { "properties": {
            "a": {}, "id": { "x-ui-first": true }, "name": { "x-ui-after": "id" }, "z": {} } } } } }
        """);
        Assert.Equal("n", s.Lookup("o")!.ItemLabel);
        Assert.Equal(new[] { "id", "name", "a", "z" }, s.Layout("o/0", new[] { "z", "a", "name", "id" }).Select(x => x.Key));
    }

    [Fact]
    public void A_value_marked_as_whole_is_the_unit_of_every_path_below_it()
    {
        var s = FieldSchema.Parse("""
            {"type":"object","properties":{"datamodel":{"type":"object","properties":{"meta":{"type":"array","items":{"type":"object","properties":{
              "layer_type":{"type":"object","patternProperties":{"[0-9]+":{"type":"object","x-as-whole":true,"properties":{"lineColor":{"type":"string"}}}}},
              "layer_short":{"type":"string"}}}}}}}}
            """);
        Assert.Equal("datamodel/meta/3/layer_type/0", s.WholeUnit("datamodel/meta/3/layer_type/0"));
        Assert.Equal("datamodel/meta/3/layer_type/0", s.WholeUnit("datamodel/meta/3/layer_type/0/lineColor"));
        Assert.True(s.IsWhole("datamodel/meta/3/layer_type/0"));
        Assert.False(s.IsWhole("datamodel/meta/3/layer_type/0/lineColor"));
        Assert.Null(s.WholeUnit("datamodel/meta/3/layer_type"));
        Assert.Null(s.WholeUnit("datamodel/meta/3/layer_short"));
    }
}
