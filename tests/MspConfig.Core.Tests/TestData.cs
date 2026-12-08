using System.Text;
using MspConfig.Core.Json;
using MspConfig.Core.Merge;

namespace MspConfig.Core.Tests;

/// <summary>Shared fixtures: a small generic and a region that refers to it.</summary>
internal static class T
{
    public static JObject P(string json) => JsonReader.Parse(json).Root;

    public static string Compact(JNode? n) => JsonWriter.Compact(n!);

    public const string Generic = """
    {"metadata":{"data_model_hash":"h"},
     "datamodel":{"meta":[
       {"msp_config_generic_name":"A","layer_geotype":"polygon","layer_short":"a","layer_info_properties":[{"property_name":"p1","x":1},{"property_name":"p2","x":2}],"layer_type":{"0":{"displayName":"t","value":0}}},
       {"msp_config_generic_name":"B","layer_geotype":"line"},
       {"msp_config_generic_name":"C","layer_geotype":"point"}],
      "restrictions":{"A|B":[{"startlayer":"A","endlayer":"B","v":1}],"A|C":[{"startlayer":"A","endlayer":"C","v":2}]},
      "dependencies":[{"d":1}],
      "simulation_settings":{"CEL":{"a":1},"MEL":null,"SEL":{"shipping_lane_layers":["A","C"],"country_border_layer":"B","port_layers":[{"layer_name":"A","k":1}],"x":{"y":1}}}}}
    """;

    public const string Region = """
    {"metadata":{"parent":"gen","region":"r"},
     "datamodel":{"meta":[
       {"msp_config_generic_name":"A","layer_name":"A_r","layer_short":"changed","layer_info_properties":[{"property_name":"p2","x":9},{"property_name":"p3"}]},
       {"msp_config_generic_name":"B","layer_name":"B_r"},
       {"layer_name":"Own","layer_geotype":"point"}],
      "restrictions":{"Own|A":[{"startlayer":"Own","endlayer":"A","v":3}]},
      "simulation_settings":{"MEL":{"m":1},"SEL":{"shipping_lane_layers":["Own"],"x":{"z":2}}}}}
    """;

    public const string Child =
        """{"metadata":{"parent":"gen"},"datamodel":{"meta":[{"msp_config_generic_name":"A","layer_short":"child"},{"msp_config_generic_name":"D","layer_geotype":"point"}]}}""";

    public static JObject Merged(IList<string>? warnings = null) => RegionMerger.Merge(P(Generic), P(Region), warnings);

    public static JObject MergeRegion(string regionJson, IList<string>? warnings = null) =>
        RegionMerger.Merge(P(Generic), P(regionJson), warnings);

    /// <summary>The text around the first difference, for a readable failure message.</summary>
    public static string FirstDifference(string expected, string actual)
    {
        var n = Math.Min(expected.Length, actual.Length);
        var k = 0;
        while (k < n && expected[k] == actual[k]) k++;
        var lo = Math.Max(0, k - 80);
        string Cut(string s) => s.Substring(lo, Math.Min(200, s.Length - lo)).Replace("\n", "\\n");
        return $"first difference at {k} (lengths {expected.Length} / {actual.Length})\n  expected: {Cut(expected)}\n  actual:   {Cut(actual)}";
    }

    public static readonly UTF8Encoding Utf8 = new(false);
}

internal sealed class MemSource : Dictionary<string, string>, IParentSource
{
    public IReadOnlyList<string> PathsOf(string name) =>
        Keys.Where(k => Path.GetFileNameWithoutExtension(k) == name).ToList();

    public JObject Load(string path) => JsonReader.Parse(this[path]).Root;
}

internal sealed class DirSource(string root) : IParentSource
{
    public IReadOnlyList<string> PathsOf(string name) =>
        Directory.GetFiles(root, name + ".json", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(root, f)).ToList();

    public JObject Load(string path) => JsonReader.Parse(File.ReadAllText(Path.Combine(root, path), T.Utf8)).Root;
}

/// <summary>Finds folders and files of the repository from wherever the tests run, and extracts tests/golden.zip.</summary>
internal static class Repo
{
    private static readonly object Gate = new();

    public static string? FindUp(string rel)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            foreach (var c in new[] { Path.Combine(d.FullName, rel), Path.Combine(d.FullName, "tests", rel) })
                if (Directory.Exists(c) || File.Exists(c)) return c;
        }
        return null;
    }

    /// <summary>Extracts tests/golden.zip to tests/golden (git ignored) when missing or older; returns that folder.</summary>
    public static string Golden()
    {
        lock (Gate)
        {
            var zip = FindUp("golden.zip") ?? throw new FileNotFoundException("tests/golden.zip not found");
            using (var head = File.OpenRead(zip))
            {
                var b = new byte[40];
                var n = head.Read(b, 0, b.Length);
                var start = Encoding.ASCII.GetString(b, 0, n);
                if (start.StartsWith("version https://git-lfs", StringComparison.Ordinal))
                    throw new InvalidOperationException("golden.zip is a Git LFS pointer, not the real file. Run: git lfs install && git lfs pull");
                if (!start.StartsWith("PK", StringComparison.Ordinal))
                    throw new InvalidOperationException("golden.zip is not a zip file (it starts with \"" + start[..Math.Min(4, start.Length)]
                        + "\"). Rebuild it with ./update-golden.sh");
            }
            var root = Path.GetDirectoryName(zip)!;
            var target = Path.Combine(root, "golden");
            var stamp = Path.Combine(target, ".extracted");
            if (!File.Exists(stamp) || File.GetLastWriteTimeUtc(stamp) < File.GetLastWriteTimeUtc(zip))
            {
                if (Directory.Exists(target)) Directory.Delete(target, true);
                System.IO.Compression.ZipFile.ExtractToDirectory(zip, root);
                File.WriteAllText(stamp, DateTime.UtcNow.ToString("o"));
            }
            return target;
        }
    }
}
