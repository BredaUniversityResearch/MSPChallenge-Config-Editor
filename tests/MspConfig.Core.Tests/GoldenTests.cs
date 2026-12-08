using MspConfig.Core.Json;
using MspConfig.Core.Merge;
using Xunit.Abstractions;
using static MspConfig.Core.Tests.T;

namespace MspConfig.Core.Tests;

/// <summary>Golden data from tests/golden.zip (built by update-golden.sh from the PHP tools): split files must round trip,
/// and merging each region must give the PHP final byte for byte.</summary>
public class GoldenTests(ITestOutputHelper output)
{
    private static string? _setupError;

    public static IEnumerable<object[]> SplitFiles()
    {
        string? dir = null;
        try { dir = Repo.Golden(); }
        catch (Exception e) { _setupError = e.Message; }
        if (dir == null) return new[] { new object[] { "<golden setup>" } };
        var split = Path.Combine(dir, "split");
        return Directory.GetFiles(split, "*.json", SearchOption.AllDirectories)
            .OrderBy(f => f, StringComparer.Ordinal)
            .Select(f => new object[] { Path.GetRelativePath(split, f).Replace('\\', '/') })
            .ToList();
    }

    private static string Dir()
    {
        if (_setupError != null) Assert.Fail(_setupError);
        return Repo.Golden();
    }

    [Theory, MemberData(nameof(SplitFiles))]
    public void Split_file_round_trips_byte_for_byte(string rel)
    {
        var text = File.ReadAllText(Path.Combine(Dir(), "split", rel), Utf8);
        var back = JsonWriter.Pretty(JsonReader.Parse(text).Root);
        Assert.True(back == text, FirstDifference(text, back));
    }

    [Theory, MemberData(nameof(SplitFiles))]
    public void Region_merge_equals_the_PHP_final(string rel)
    {
        var dir = Dir();
        var split = Path.Combine(dir, "split");
        var doc = JsonReader.Parse(File.ReadAllText(Path.Combine(split, rel), Utf8)).Root;
        if (ParentChain.IsGeneric(doc)) return;

        var finalPath = Path.Combine(dir, "final", rel);
        Assert.True(File.Exists(finalPath), "no final file for " + rel);
        var expected = File.ReadAllText(finalPath, Utf8);

        var warnings = new List<string>();
        var pool = ParentChain.PoolOf(new DirSource(split), doc);
        var merged = RegionMerger.Merge(pool, doc, warnings);
        foreach (var w in warnings.Take(3)) output.WriteLine("warning: " + w);

        Assert.True(JEquality.Same(merged, JsonReader.Parse(expected).Root), "merged result differs semantically from the final");
        var got = JsonWriter.Pretty(merged);
        Assert.True(got == expected, FirstDifference(expected, got));
    }

    [Theory, MemberData(nameof(SplitFiles))]
    public void Provenance_labels_every_layer(string rel)
    {
        var split = Path.Combine(Dir(), "split");
        var doc = JsonReader.Parse(File.ReadAllText(Path.Combine(split, rel), Utf8)).Root;
        if (ParentChain.IsGeneric(doc)) return;

        var pool = ParentChain.PoolOf(new DirSource(split), doc);
        var merged = RegionMerger.Merge(pool, doc);
        var view = ProvenanceBuilder.Build(pool, doc, merged);
        var layers = view.Find("datamodel")!.Find("meta")!.Children!;
        output.WriteLine($"{rel}: {layers.Count} layers, {layers.Count(l => l.Note == "from_generic")} from generic, {view.OverrideCount} non-generic nodes");
        Assert.Equal(merged.GetObject("datamodel")!.GetArray("meta")!.Count, layers.Count);
        Assert.All(layers, l =>
        {
            Assert.NotEmpty(l.Children!);
            Assert.Equal(Origin.Region, l.Find("layer_name")!.Origin);
        });
    }
}
