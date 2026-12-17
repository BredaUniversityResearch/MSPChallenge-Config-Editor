using MspConfig.Core.Documents;
using MspConfig.Core.Merge;
using MspConfig.Core.Store;
using static MspConfig.Core.Tests.T;

namespace MspConfig.Core.Tests;

public class ConfigSetTests
{
    private const string Template =
        """{"metadata":{},"datamodel":{"meta":[{"layer_name":"x"}],"l":[{"k":1,"//scriban_for_loop_array_name":"A","//scriban_for_loop_element_name":"a"}]}}""";

    private const string Complete = """{"metadata":{},"datamodel":{"meta":[{"layer_name":"x"}],"simulation_settings":{}}}""";
    private const string Legacy = """{"metadata":{},"datamodel":{"meta":[{"layer_name":"x"}],"CEL":{}}}""";

    private static MemoryConfigStore Folder() => new MemoryConfigStore()
        .Add("generics/gen.json", Generic)
        .Add("regions/r1.json", Region)
        .Add("regions/r2.json", Region)
        .Add("old/legacy.json", Legacy)
        .Add("full.json", Complete)
        .Add("tpl.json", Template)
        .Add("tpl.json.scriban", "{{x}}")
        .Add("other.json", "{\"hello\":1}")
        .Add("broken.json", "{\"a\":1,}")
        .Add("readme.txt", "ignored");

    private static async Task<ConfigSet> Scanned(MemoryConfigStore? s = null)
    {
        var set = new ConfigSet(s ?? Folder());
        await set.ScanAsync();
        await set.ClassifyAllAsync();
        return set;
    }

    [Fact]
    public async Task Disk_changes_are_detected_and_applied_in_place()
    {
        var store = Folder();
        var set = await Scanned(store);
        Assert.False((await set.DetectChangesAsync()).Any);

        var gen = set.Find("generics/gen.json")!;
        store.Add("generics/gen.json", Generic + " ");
        store.Add("new.json", Complete);
        store.Add("regions/r2.json", Region); // same bytes, new modified time

        var c = await set.DetectChangesAsync();
        Assert.Equal(new[] { "generics/gen.json", "regions/r2.json" }, c.Changed);
        Assert.Equal(new[] { "new.json" }, c.Added);
        Assert.True(c.Touches("regions/r2.json"));

        set.ApplyChanges(c);
        Assert.True(ReferenceEquals(gen, set.Find("generics/gen.json"))); // the UI keeps its entry objects
        Assert.Equal(ClassifyStatus.Pending, gen.Status);
        Assert.Equal(ClassifyStatus.Pending, set.Find("new.json")!.Status);
        Assert.False((await set.DetectChangesAsync()).Any);
    }

    [Fact]
    public async Task A_parent_is_parsed_once_until_its_file_changes()
    {
        var store = Folder();
        var set = await Scanned(store);
        var (_, a) = await set.LoadWithParentsAsync("regions/r1.json");
        var (_, b) = await set.LoadWithParentsAsync("regions/r2.json");
        Assert.True(ReferenceEquals(a.Load("generics/gen.json"), b.Load("generics/gen.json")));

        store.Add("generics/gen.json", Generic + " ");
        set.ApplyChanges(await set.DetectChangesAsync());
        var (_, c) = await set.LoadWithParentsAsync("regions/r1.json");
        Assert.False(ReferenceEquals(a.Load("generics/gen.json"), c.Load("generics/gen.json")));
    }

    [Fact]
    public async Task A_classification_made_elsewhere_is_taken_over_only_for_the_same_version_of_the_file()
    {
        var store = Folder();
        var made = await Scanned(store);
        var classes = made.Classes();

        store.Add("regions/r2.json", Region + " "); // changed after the classes were made
        var set = new ConfigSet(store);
        await set.ScanAsync();
        Assert.Equal(set.Entries.Count - 1, set.ApplyClasses(classes));
        Assert.Equal(ClassifyStatus.Pending, set.Find("regions/r2.json")!.Status);
        Assert.Equal(ConfigKind.Region, set.Find("regions/r1.json")!.Kind);
        Assert.Equal(1, set.PendingCount);
        await set.ClassifyAllAsync();
        Assert.Equal(ConfigKind.Region, set.Find("regions/r2.json")!.Kind);
    }

    [Fact]
    public async Task Scan_lists_json_files_only()
    {
        var set = await Scanned();
        Assert.Equal(8, set.Entries.Count);
        Assert.DoesNotContain(set.Entries, e => e.Path.EndsWith(".scriban"));
    }

    [Fact]
    public async Task Files_are_classified_by_content()
    {
        var set = await Scanned();
        ConfigKind K(string p) => set.Find(p)!.Kind;
        Assert.Equal(ConfigKind.Generic, K("generics/gen.json"));
        Assert.Equal(ConfigKind.Region, K("regions/r1.json"));
        Assert.Equal(ConfigKind.Legacy, K("old/legacy.json"));
        Assert.Equal(ConfigKind.Complete, K("full.json"));
        Assert.Equal(ConfigKind.Other, K("other.json"));
        Assert.Equal(ClassifyStatus.Invalid, set.Find("broken.json")!.Status);
        Assert.NotEqual("", set.Find("broken.json")!.Message);
    }

    [Fact]
    public async Task Template_is_flagged_by_scriban_fields()
    {
        var set = await Scanned();
        var t = set.Find("tpl.json")!;
        Assert.True(t.HasScribanFields);
        Assert.True(t.IsTemplate);
        Assert.False(set.Find("full.json")!.IsTemplate);
    }

    [Fact]
    public async Task Parent_name_is_read_and_duplicate_names_are_found()
    {
        var set = await Scanned(Folder().Add("more/gen.json", Generic));
        Assert.Equal("gen", set.Find("regions/r1.json")!.Parent);
        Assert.Equal(new[] { "generics/gen.json", "more/gen.json" }, set.Duplicates["gen"].ToArray());
        Assert.True(set.IsDuplicate(set.Find("more/gen.json")!));
        Assert.False(set.IsDuplicate(set.Find("full.json")!));
    }

    [Fact]
    public async Task UsedBy_lists_regions_directly_and_through_child_generics()
    {
        var store = Folder().Add("generics/child.json",
            """{"metadata":{"parent":"gen"},"datamodel":{"meta":[{"msp_config_generic_name":"A"}]}}""")
            .Add("regions/r3.json", Region.Replace("\"gen\"", "\"child\""));
        var set = await Scanned(store);
        Assert.Equal("regions/r1.json,regions/r2.json,regions/r3.json,generics/child.json".Split(',').OrderBy(x => x, StringComparer.Ordinal),
            set.UsedBy("gen").Select(e => e.Path).OrderBy(x => x, StringComparer.Ordinal));
        Assert.Equal(new[] { "regions/r3.json" }, set.UsedBy("child").Select(e => e.Path).ToArray());
        Assert.Empty(set.UsedBy("nobody"));
    }

    [Fact]
    public async Task UsedBy_ignores_an_ambiguous_parent()
    {
        var set = await Scanned(Folder().Add("more/gen.json", Generic).Add("regions/r3.json", Region.Replace("\"gen\"", "\"child\""))
            .Add("a/child.json", Generic.Replace("\"metadata\":{", "\"metadata\":{\"parent\":\"gen\",")).Add("b/child.json", Generic));
        Assert.DoesNotContain(set.UsedBy("gen"), e => e.Path == "regions/r3.json");
    }

    [Fact]
    public async Task Large_file_is_listed_but_not_classified()
    {
        var store = new MemoryConfigStore().Add("big.json", Complete);
        var set = new ConfigSet(store, maxClassifySize: 10);
        await set.ScanAsync();
        await set.ClassifyAllAsync();
        Assert.Equal(ClassifyStatus.TooLarge, set.Find("big.json")!.Status);
    }

    [Fact]
    public async Task Big_non_config_file_is_not_parsed_fully()
    {
        var pad = new string('x', 70_000);
        var store = new MemoryConfigStore().Add("data.json", "{\"pad\":\"" + pad + "\",\"metadata\":{},\"datamodel\":{\"meta\":[]},\"pad2\":\"" + pad + "\"}").Add("lfs.json",
            "version https://git-lfs.github.com/spec/v1\n" + pad);
        var set = await Scanned(store);
        Assert.Equal(ConfigKind.Other, set.Find("data.json")!.Kind);
        Assert.Equal(ClassifyStatus.Invalid, set.Find("lfs.json")!.Status);
    }

    [Fact]
    public async Task Big_final_config_with_metadata_last_is_classified()
    {
        var pad = new string('x', 200_000);
        var final = "{\"datamodel\":{\"meta\":[{\"layer_name\":\"x\"}],\"pad\":\"" + pad + "\",\"simulation_settings\":{}},\"metadata\":{}}";
        var set = await Scanned(new MemoryConfigStore().Add("final.json", final));
        Assert.Equal(ConfigKind.Complete, set.Find("final.json")!.Kind);
    }

    [Fact]
    public async Task Progress_is_reported_per_file()
    {
        var set = new ConfigSet(Folder());
        await set.ScanAsync();
        var last = (0, 0);
        await set.ClassifyAllAsync(new Progress<(int, int)>(p => last = p));
        await Task.Delay(50);
        Assert.Equal(0, set.PendingCount);
        Assert.Equal(8, last.Item2);
    }

    [Fact]
    public async Task Tree_has_folders_first_and_files_sorted()
    {
        var root = ConfigTree.Build(await Scanned());
        Assert.Equal("generics,old,regions,broken.json,full.json,other.json,tpl.json", string.Join(",", root.Children.Select(c => c.Name)));
        Assert.Equal("r1.json,r2.json", string.Join(",", root.Children.First(c => c.Name == "regions").Children.Select(c => c.Name)));
        Assert.True(root.Children[0].IsFolder);
    }

    [Fact]
    public async Task LoadWithParents_gives_a_source_that_the_chain_can_use()
    {
        var set = await Scanned();
        var (doc, source) = await set.LoadWithParentsAsync("regions/r1.json");
        var pool = ParentChain.PoolOf(source, doc);
        Assert.Equal(3, pool.GetObject("datamodel")!.GetArray("meta")!.Count);
    }

    [Fact]
    public async Task LoadWithParents_reports_a_missing_parent()
    {
        var set = await Scanned(new MemoryConfigStore().Add("r.json", Region));
        var (doc, source) = await set.LoadWithParentsAsync("r.json");
        var e = Assert.Throws<ParentProblemException>(() => ParentChain.PoolOf(source, doc));
        Assert.Equal(ParentProblemCode.Missing, e.Code);
    }
}

public class StoreTests
{
    [Fact]
    public async Task Memory_store_write_checks_the_expected_time()
    {
        var s = new MemoryConfigStore().Add("a.json", "{}");
        var t = await s.GetLastModifiedAsync("a.json");
        Assert.Equal(WriteStatus.Conflict, (await s.WriteAtomicAsync("a.json", new byte[] { 1 }, t - 1)).Status);
        var ok = await s.WriteAtomicAsync("a.json", new byte[] { 1 }, t);
        Assert.True(ok.Ok);
        Assert.True(ok.LastModified > t);
        Assert.Equal(WriteStatus.Exists, (await s.CreateAsync("a.json", new byte[0])).Status);
        Assert.Equal(WriteStatus.NotFound, (await s.WriteAtomicAsync("zz.json", new byte[0], null)).Status);
    }

    [Fact]
    public async Task Read_only_store_refuses_writes()
    {
        var s = new MemoryConfigStore(canWrite: false).Add("a.json", "{}");
        Assert.Equal(WriteStatus.Failed, (await s.WriteAtomicAsync("a.json", new byte[0], null)).Status);
    }

    [Theory]
    [InlineData("a/b.json", "a/b.json")]
    [InlineData("a\\b.json", "a/b.json")]
    [InlineData("../x.json", null)]
    [InlineData("a/../x.json", null)]
    [InlineData("/etc/x.json", null)]
    [InlineData("C:/x.json", null)]
    [InlineData("", null)]
    public void Paths_are_normalised_and_unsafe_ones_refused(string input, string? expected)
        => Assert.Equal(expected, StorePaths.Normalize(input));
}
