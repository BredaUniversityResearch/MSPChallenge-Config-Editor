using MspConfig.Core.Documents;
using MspConfig.Core.Editing;
using MspConfig.Core.Json;
using MspConfig.Core.Merge;
using static MspConfig.Core.Tests.T;

namespace MspConfig.Core.Tests;

public class RestrictionEditTests
{
    private const string Own = "datamodel/restrictions/Own|A_r"; // the region's entry, under its translated key
    private const string Gen = "datamodel/restrictions/A_r|B_r"; // the generic's entry, translated to the region's names

    private static JObject Restrictions(EditSession s) => s.Document.GetObject("datamodel")!.GetObject("restrictions")!;

    [Fact]
    public async Task An_own_entry_is_edited_and_a_generic_one_is_not()
    {
        var (_, s) = await EditTests.Open();
        Assert.Null(s.WhyNotEditable(Own + "/0/v"));
        Assert.NotNull(s.WhyNotEditable(Gen + "/0/v"));
        Assert.True(s.Set(Own + "/0/v", new JNumber("9")).Ok);
        Assert.Equal("{\"Own|A\":[{\"startlayer\":\"Own\",\"endlayer\":\"A\",\"v\":9}]}", Compact(Restrictions(s)));
        Assert.False(s.Set(Gen + "/0/v", new JNumber("9")).Ok);
        Assert.True(s.Undo());
        Assert.Contains("\"v\":3", Compact(Restrictions(s)));
    }

    [Fact]
    public async Task Entries_are_added_duplicated_and_removed()
    {
        var (_, s) = await EditTests.Open();
        Assert.True(s.ListAdd(Own).Ok);
        Assert.Equal(2, MspConfig.Core.Documents.ViewTree.Rows(s.Find(Own)!).Count); // the copy has the region's layer names
        Assert.True(s.Set(Own + "/1/v", new JNumber("7")).Ok);
        Assert.Contains("\"v\":7", Compact(Restrictions(s)));
        Assert.True(s.ListRemove(Own, 0).Ok);
        Assert.Equal("{\"Own|A_r\":[{\"startlayer\":\"Own\",\"endlayer\":\"A_r\",\"v\":7}]}", Compact(Restrictions(s)));
    }

    [Fact]
    public async Task A_generic_entry_can_be_duplicated_but_not_removed()
    {
        var (_, s) = await EditTests.Open();
        Assert.False(s.ListRemove(Gen, 0).Ok);
        Assert.True(s.ListDuplicate(Gen, 0).Ok);
        Assert.Equal(2, ((MspConfig.Core.Documents.ViewTree.Rows(s.Find(Gen)!)).Count));
        Assert.Equal(Origin.Region, s.Find(Gen + "/1")!.Origin);
        Assert.Null(s.WhyNotEditable(Gen + "/1/v"));
    }

    [Fact]
    public async Task Changing_a_layer_moves_the_entry_to_another_group()
    {
        var (_, s) = await EditTests.Open();
        Assert.True(s.Set(Own + "/0/endlayer", new JString("B")).Ok);
        Assert.True(Restrictions(s).Has("Own|B"));
        Assert.False(Restrictions(s).Has("Own|A"));
    }

    [Fact]
    public async Task A_new_group_starts_from_the_first_layer()
    {
        var (_, s) = await EditTests.Open();
        Assert.True(s.ListAdd("datamodel/restrictions").Ok);
        Assert.Equal(2, Restrictions(s).Count);
    }
}
