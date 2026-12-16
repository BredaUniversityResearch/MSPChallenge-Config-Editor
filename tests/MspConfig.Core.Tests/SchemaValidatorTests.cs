using MspConfig.Core.Documents;
using MspConfig.Core.Json;
using MspConfig.Core.Schema;
using Xunit;

namespace MspConfig.Core.Tests;

public class SchemaValidatorTests
{
    private static readonly FieldSchema Schema = FieldSchema.Parse("""
    { "properties": { "end": { "type": "integer", "minimum": 2000, "maximum": 2100 },
      "meta": { "type": "array", "items": { "properties": {
        "layer_category": { "enum": ["activities", "ecology", "management"] } } } } } }
    """);

    private static List<Issue> Run(string json) => SchemaValidator.Validate(Schema, JsonReader.Parse(json).Root);

    [Fact]
    public void A_value_outside_the_enum_is_an_error_at_its_path()
    {
        var i = Assert.Single(Run("""{ "meta": [ { "layer_category": "ecology" }, { "layer_category": "Management" } ] }"""));
        Assert.Equal(IssueSeverity.Error, i.Severity);
        Assert.Equal("meta/1/layer_category", i.Path);
        Assert.Equal("schema_enum", i.Code);
    }

    [Fact]
    public void Range_and_whole_number_are_checked()
    {
        Assert.Equal("schema_maximum", Assert.Single(Run("""{ "end": 2101 }""")).Code);
        Assert.Equal("schema_minimum", Assert.Single(Run("""{ "end": 1999 }""")).Code);
        Assert.Equal("schema_integer", Assert.Single(Run("""{ "end": 2050.5 }""")).Code);
        Assert.Empty(Run("""{ "end": 2100, "unknown": 5, "meta": [ { "layer_category": null } ] }"""));
    }
}
