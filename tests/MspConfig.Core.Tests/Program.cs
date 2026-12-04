using System.Text;
using MspConfig.Core.Json;
using MspConfig.Core.Merge;
using MspConfig.Core.Scriban;

// Self-contained test runner (no NuGet needed). Usage:
//   dotnet run                                  all tests
//   dotnet run -- scriban <config.json> <expected.json.scriban> [include-file]   sample comparison
var fails = 0; var count = 0;
void Check(string name, bool ok, string? detail = null)
{
    count++;
    if (!ok) { fails++; Console.WriteLine($"FAIL {name} {detail}"); }
}
JObject P(string t) => JsonReader.Parse(t).Root;

if (args.Length >= 3 && args[0] == "scriban")
{
    var doc = JsonReader.Parse(File.ReadAllText(args[1])).Root;
    var expected = File.ReadAllText(args[2], new UTF8Encoding(false));
    var include = args.Length > 3 ? File.ReadAllText(args[3]) : null;
    var got = ScribanTemplateGenerator.Generate(doc, include);
    var bi = expected.IndexOf("{\"metadata\"", StringComparison.Ordinal);
    var gi = got!.IndexOf("{\"metadata\"", StringComparison.Ordinal);
    Console.WriteLine($"body equal: {expected[bi..] == got[gi..]}  (expected {expected.Length - bi}, got {got.Length - gi})");
    Console.WriteLine($"header equal: {expected[..bi] == got[..gi]}");
    if (include == null) Console.WriteLine("(header differs without include text; pass the include file as 4th argument)");
    if (expected[bi..] != got[gi..])
    {
        var a = expected[bi..]; var b = got[gi..];
        var k = Enumerable.Range(0, Math.Min(a.Length, b.Length)).FirstOrDefault(i => a[i] != b[i]);
        Console.WriteLine($"first difference at {k}:\nexpected {a.Substring(Math.Max(0, k - 80), Math.Min(200, a.Length - Math.Max(0, k - 80)))}\ngot      {b.Substring(Math.Max(0, k - 80), Math.Min(200, b.Length - Math.Max(0, k - 80)))}");
    }
    return;
}

// ---- Json
var src = "{\n  \"a\": 0.0,\n  \"b\": [],\n  \"c\": {},\n  \"d\": \"x/y \u00e9 \\u2028 \\n\",\n  \"e\": [1, 2.50, 1e3]\n}";
var r = JsonReader.Parse("\uFEFF" + src);
var outp = JsonWriter.Pretty(r.Root);
Check("pretty keeps raw numbers", outp.Contains("\"a\": 0.0") && outp.Contains("2.50") && outp.Contains("1e3"), outp);
Check("pretty empty containers", outp.Contains("\"b\": []") && outp.Contains("\"c\": {}"));
Check("pretty escapes U+2028, keeps / and non-ASCII", outp.Contains("x/y \u00e9 \\u2028 \\n"), outp);
Check("pretty final newline LF only", outp.EndsWith("}\n") && !outp.Contains('\r'));
Check("round trip stable", JsonWriter.Pretty(JsonReader.Parse(outp).Root) == outp);
Check("compact newtonsoft numbers", JsonWriter.Compact(r.Root) == "{\"a\":0.0,\"b\":[],\"c\":{},\"d\":\"x/y \u00e9 \u2028 \\n\",\"e\":[1,2.5,1000.0]}", JsonWriter.Compact(r.Root));
var dup = JsonReader.Parse("{\"k\":1,\"x\":2,\"k\":3}");
Check("duplicate key first position last value + warning",
    dup.Root.Keys.SequenceEqual(new[] { "k", "x" }) && ((JNumber)dup.Root.Get("k")!).Raw == "3" && dup.Warnings.Count == 1);
Check("case-different keys kept", JsonReader.Parse("{\"A\":1,\"a\":2}").Root.Count == 2);
try { JsonReader.Parse("{\"a\":1,}"); Check("trailing comma rejected", false); }
catch (JsonParseException e) { Check("trailing comma rejected", e.Line == 1); }
try { JsonReader.Parse("[1]"); Check("top level array rejected", false); } catch (JsonParseException) { Check("top level array rejected", true); }
try { JsonReader.Parse("version https://git-lfs.github.com/spec/v1\noid sha256:1"); Check("lfs", false); }
catch (JsonParseException e) { Check("lfs pointer named", e.Message.Contains("LFS")); }
Check("canonical 5 == 5.0", JEquality.Same(P("{\"a\":5}").Get("a"), P("{\"a\":5.0}").Get("a")));
Check("canonical 0.4 != 0.5", !JEquality.Same(P("{\"a\":0.4}").Get("a"), P("{\"a\":0.5}").Get("a")));

// ---- ConfigOrder
var keys = new[] { "b", "10", "A", "a", "2", "B", "_x" }.ToList();
keys.Sort(ConfigOrder.CompareKeys);
Check("key order digits first, case folded", string.Join(",", keys) == "2,10,_x,A,a,B,b", string.Join(",", keys));
var ordered = ConfigOrder.Config(P("{\"z\":1.0,\"y\":0.40,\"x\":{\"b\":1,\"a\":2},\"datamodel\":{\"meta\":[{\"layer_tags\":[],\"zzz\":1,\"layer_name\":\"n\",\"msp_config_generic_name\":\"g\"}]}}"));
Check("config order whole floats and fractions", JsonWriter.Compact(ordered) ==
    "{\"datamodel\":{\"meta\":[{\"msp_config_generic_name\":\"g\",\"layer_name\":\"n\",\"layer_tags\":[],\"zzz\":1}]},\"x\":{\"a\":2,\"b\":1},\"y\":0.4,\"z\":1}", JsonWriter.Compact(ordered));

// ---- Merge
const string Generic = """
{"metadata":{"data_model_hash":"h"},
 "datamodel":{"meta":[
   {"msp_config_generic_name":"A","layer_geotype":"polygon","layer_short":"a","layer_info_properties":[{"property_name":"p1","x":1},{"property_name":"p2","x":2}],"layer_type":{"0":{"displayName":"t","value":0}}},
   {"msp_config_generic_name":"B","layer_geotype":"line"},
   {"msp_config_generic_name":"C","layer_geotype":"point"}],
  "restrictions":{"A|B":[{"startlayer":"A","endlayer":"B","v":1}],"A|C":[{"startlayer":"A","endlayer":"C","v":2}]},
  "dependencies":[{"d":1}],
  "simulation_settings":{"CEL":{"a":1},"MEL":null,"SEL":{"shipping_lane_layers":["A","C"],"country_border_layer":"B","port_layers":[{"layer_name":"A","k":1}],"x":{"y":1}}}}}
""";
const string Region = """
{"metadata":{"parent":"gen","region":"r"},
 "datamodel":{"meta":[
   {"msp_config_generic_name":"A","layer_name":"A_r","layer_short":"changed","layer_info_properties":[{"property_name":"p2","x":9},{"property_name":"p3"}]},
   {"msp_config_generic_name":"B","layer_name":"B_r"},
   {"layer_name":"Own","layer_geotype":"point"}],
  "restrictions":{"Own|A":[{"startlayer":"Own","endlayer":"A","v":3}]},
  "simulation_settings":{"MEL":{"m":1},"SEL":{"shipping_lane_layers":["Own"],"x":{"z":2}}}}}
""";
var warn = new List<string>();
var merged = RegionMerger.Merge(P(Generic), P(Region), warn);
var dm = merged.GetObject("datamodel")!;
var layers = dm.GetArray("meta")!.Items.Cast<JObject>().ToList();
Check("merge layer names", string.Join(",", layers.Select(l => l.GetString("layer_name"))) == "A_r,B_r,Own");
Check("merge generic name dropped", layers.All(l => !l.Has("msp_config_generic_name")));
Check("merge layer field override and inherit", layers[0].GetString("layer_short") == "changed" && layers[0].GetString("layer_geotype") == "polygon");
var props = layers[0].GetArray("layer_info_properties")!;
Check("info properties by name", props.Count == 3 && JsonWriter.Compact(props) == "[{\"property_name\":\"p1\",\"x\":1},{\"property_name\":\"p2\",\"x\":9},{\"property_name\":\"p3\"}]", JsonWriter.Compact(props));
var rs = dm.GetObject("restrictions")!;
Check("restrictions translated, filtered (C missing) and grouped",
    string.Join(",", rs.Keys) == "A_r|B_r,Own|A_r" && !rs.Keys.Any(k => k.Contains('C')), string.Join(",", rs.Keys));
var sim = dm.GetObject("simulation_settings")!;
Check("simulation CEL inherited, MEL replaced, REL absent", JsonWriter.Compact(sim.Get("CEL")!) == "{\"a\":1}" && JsonWriter.Compact(sim.Get("MEL")!) == "{\"m\":1}" && !sim.Has("REL"));
var sel = sim.GetObject("SEL")!;
Check("SEL additive: generic filtered then region, translated",
    JsonWriter.Compact(sel.Get("shipping_lane_layers")!) == "[\"A_r\",\"Own\"]" && sel.GetString("country_border_layer") == "B_r", JsonWriter.Compact(sel));
Check("SEL deep merge of x", JsonWriter.Compact(sel.Get("x")!) == "{\"y\":1,\"z\":2}");
Check("dependencies inherited from pool", dm.Has("dependencies"));
Check("metadata parent removed", !merged.GetObject("metadata")!.Has("parent") && merged.GetObject("metadata")!.Has("region"));
Check("no warnings for resolvable refs", warn.Count == 0, string.Join("|", warn));
var noSim = RegionMerger.Merge(P(Generic), P("{\"metadata\":{},\"datamodel\":{\"meta\":[{\"msp_config_generic_name\":\"A\"}]}}"));
var nsd = noSim.GetObject("datamodel")!;
Check("empty region: restrictions object always present and SEL filtered",
    nsd.GetObject("restrictions")!.Count == 0 && JsonWriter.Compact(nsd.GetObject("simulation_settings")!.GetObject("SEL")!.Get("shipping_lane_layers")!) == "[\"A\"]");
Check("MEL explicit null in generic stays null", nsd.GetObject("simulation_settings")!.Get("MEL") is JNull);
var nullRegion = RegionMerger.Merge(P(Generic), P("{\"metadata\":{},\"datamodel\":{\"meta\":[{\"msp_config_generic_name\":\"A\"}],\"simulation_settings\":{\"CEL\":null}}}"));
Check("region null removes inherited simulation", nullRegion.GetObject("datamodel")!.GetObject("simulation_settings")!.Get("CEL") is JNull);
try { RegionMerger.Merge(P(Generic), P("{\"metadata\":{},\"datamodel\":{\"meta\":[{\"msp_config_generic_name\":\"Z\",\"layer_name\":\"z\"}]}}")); Check("unknown generic layer", false); }
catch (MergeException e) { Check("unknown generic layer throws", e.Message.Contains("\"Z\"")); }
var alias = RegionMerger.Merge(P(Generic), P("{\"metadata\":{},\"datamodel\":{\"meta\":[{\"msp_config_generic_name\":\"Z\",\"layer_name\":\"z\",\"layer_geotype\":\"point\"}]}}"));
Check("alias layer with geotype allowed", alias.GetObject("datamodel")!.GetArray("meta")!.Count == 1);
var w2 = new List<string>();
RegionMerger.Merge(P(Generic), P("{\"metadata\":{},\"datamodel\":{\"meta\":[{\"msp_config_generic_name\":\"A\"}],\"restrictions\":{\"q\":[{\"startlayer\":\"A|1\",\"endlayer\":\"Nope\"}]}}}"), w2);
Check("unresolved reference kept with one warning", w2.Count(w => w.Contains("Nope")) == 1 && w2.Count(w => w.Contains("\"B\"")) == 1, string.Join("|", w2));
var oldStyle = RegionMerger.Merge(P(Generic), P("{\"metadata\":{},\"datamodel\":{\"meta\":[{\"msp_config_generic_name\":\"A\"}],\"CEL\":{\"a\":5,\"n\":1}}}"));
Check("old-style CEL deep-merged over pool CEL (PHP behaviour)",
    JsonWriter.Compact(oldStyle.GetObject("datamodel")!.GetObject("simulation_settings")!.Get("CEL")!) == "{\"a\":5,\"n\":1}" && !oldStyle.GetObject("datamodel")!.Has("CEL"));

// generic chain
const string Child = """{"metadata":{"parent":"gen"},"datamodel":{"meta":[{"msp_config_generic_name":"A","layer_short":"child"},{"msp_config_generic_name":"D","layer_geotype":"point"}]}}""";
var src2 = new MemSource { ["gen.json"] = Generic, ["sub/child.json"] = Child.Replace("\"gen\"", "\"gen\""), ["reg.json"] = Region.Replace("\"gen\"", "\"child\"") };
var pool = ParentChain.PoolOf(src2, P(src2["reg.json"]));
var pl = pool.GetObject("datamodel")!.GetArray("meta")!.Items.Cast<JObject>().ToList();
Check("generic chain merges layers by name and adds", string.Join(",", pl.Select(l => l.GetString("msp_config_generic_name"))) == "A,B,C,D" && pl[0].GetString("layer_short") == "child");
Check("chain keeps msp_config_generic_name first", pl[0].Keys[0] == "msp_config_generic_name");
void Problem(string name, ParentProblemCode code, MemSource s, string cfg)
{
    try { ParentChain.PoolOf(s, P(cfg)); Check(name, false, "no exception"); }
    catch (ParentProblemException e) { Check(name, e.Code == code, e.Code + ": " + e.Message); }
}
Problem("missing parent", ParentProblemCode.Missing, new MemSource(), Region);
Problem("ambiguous parent", ParentProblemCode.Ambiguous, new MemSource { ["a/gen.json"] = Generic, ["b/gen.json"] = Generic }, Region);
Problem("parent not generic", ParentProblemCode.NotGeneric, new MemSource { ["gen.json"] = Region.Replace("\"gen\"", "\"zz\"") }, Region);
Problem("invalid name", ParentProblemCode.InvalidName, new MemSource(), Region.Replace("\"gen\"", "\"../x\""));
Problem("loop", ParentProblemCode.Loop, new MemSource { ["gen.json"] = Generic.Replace("\"metadata\":{", "\"metadata\":{\"parent\":\"gen\",") }, Region);
Problem("required", ParentProblemCode.Required, new MemSource(), "{\"datamodel\":{\"meta\":[{\"msp_config_generic_name\":\"A\"}]}}");
Check("isGeneric", ParentChain.IsGeneric(P(Generic)) && !ParentChain.IsGeneric(P(Region)));

// ---- Scriban
string Body(string json, string? inc = null)
{
    var g = ScribanTemplateGenerator.Generate(P(json), inc);
    return g ?? "<null>";
}
Check("no for-loop gives null", ScribanTemplateGenerator.Generate(P("{\"a\":1}"), null) == null);
var item = Body("{\"datamodel\":{\"fleets\":[{\"name\":\"{{f.Name}}\",\"v\":0.0,\"//scriban_for_loop_array_name\":\"F\",\"//scriban_for_loop_element_name\":\"f\"},{\"name\":\"other\"}],\"//scriban_include_file\":\"inc.scriban\"}}");
Check("item form", item == "{\"datamodel\":{\"fleets\":[\n{{- for f in F }}\n{\n  \"name\": \"{{f.Name}}\",\n  \"v\": 0.0\n}\n{{ if !for.last }},{{ end }}{{- end }}\n,{\"name\":\"other\"}]}}", item);
var cont = Body("{\"x\":{\"items\":[{\"k\":1}],\"//scriban_for_loops\":{\"items\":{\"//scriban_for_loop_array_name\":\"A\",\"//scriban_for_loop_element_name\":\"a\"}}}}", "INC\n");
Check("container form and include", cont == "INC\n{\"x\":{\"items\":[\n{{- for a in A }}\n{\n  \"k\": 1\n}\n{{ if !for.last }},{{ end }}{{- end }}\n]}}", cont);
var eez = Body("{\"datamodel\":{\"meta\":[{\"layer_tags\":[\"Polygon\",\"EEZ\"],\"layer_type\":{\"0\":{\"displayName\":\"NL\",\"value\":0,\"countryCode\":\"NLD\"},\"1\":{\"displayName\":\"x\",\"value\":1}}}],\"l\":[{\"k\":1,\"//scriban_for_loop_array_name\":\"A\",\"//scriban_for_loop_element_name\":\"a\"}]}}");
Check("_Countries header", eez.StartsWith("{{-\n_Countries = [{\"Code\":\"NLD\",\"Name\":\"NL\",\"Id\":0}]\n-}}\n"), eez);
var nested = Body("{\"o\":[{\"in\":[{\"z\":1,\"//scriban_for_loop_array_name\":\"B\",\"//scriban_for_loop_element_name\":\"b\"}],\"//scriban_for_loop_array_name\":\"A\",\"//scriban_for_loop_element_name\":\"a\"}]}");
Check("markers stripped", !nested.Contains("//scriban_"), nested);
Check("generator output is UTF-8 without BOM", ScribanTemplateGenerator.ToBytes("é")[0] == 0xC3);

var first = Body("{\"o\":[{\"//scriban_for_loop_array_name\":\"A\",\"//scriban_for_loop_element_name\":\"a\",\"k\":1}]}");
Check("quirk: marker as first key stays in the output (Unity behaviour)", first.Contains("//scriban_for_loop_array_name"), first);
Console.WriteLine($"{count - fails}/{count} checks passed");
Environment.Exit(fails == 0 ? 0 : 1);

class MemSource : Dictionary<string, string>, IParentSource
{
    public IReadOnlyList<string> PathsOf(string name) =>
        Keys.Where(k => Path.GetFileNameWithoutExtension(k) == name).ToList();
    public JObject Load(string path) => JsonReader.Parse(this[path]).Root;
}
