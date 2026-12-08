using System.Text;
using MspConfig.Core.Json;
using MspConfig.Core.Merge;
using MspConfig.Core.Scriban;
using MspConfig.Core.Shape;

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

if (args.Length >= 1 && args[0] == "golden")
{
    var gdir = args.Length >= 2 ? args[1] : GoldenZip.Ensure();
    var split = Path.Combine(gdir, "split");
    var gsrc = new DirSource(split);
    var files = Directory.GetFiles(split, "*.json", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal).ToList();
    foreach (var f in files)
    {
        var text = File.ReadAllText(f, new UTF8Encoding(false));
        var rel = Path.GetRelativePath(split, f);
        Check("R1 round trip " + rel, JsonWriter.Pretty(JsonReader.Parse(text).Root) == text);
        var doc = JsonReader.Parse(text).Root;
        if (ParentChain.IsGeneric(doc)) continue;
        var finalPath = Path.Combine(gdir, "final", rel);
        if (!File.Exists(finalPath)) { Check("final exists " + rel, false); continue; }
        var expectedText = File.ReadAllText(finalPath, new UTF8Encoding(false));
        try
        {
            var warnings = new List<string>();
            var gpool = ParentChain.PoolOf(gsrc, doc);
            var gmerged = RegionMerger.Merge(gpool, doc, warnings);
            var got = JsonWriter.Pretty(gmerged);
            var same = got == expectedText;
            var l1 = JEquality.Same(gmerged, JsonReader.Parse(expectedText).Root);
            Check($"L1 semantic {rel}", l1);
            var view = ProvenanceBuilder.Build(gpool, doc, gmerged);
            var viewLayers = view.Find("datamodel")!.Find("meta")!.Children!;
            Check($"provenance {rel}: one node per layer, all labelled", viewLayers.Count == gmerged.GetObject("datamodel")!.GetArray("meta")!.Count
                && viewLayers.All(l => l.Children!.Count > 0 && l.Find("layer_name")!.Origin == Origin.Region));
            Console.WriteLine($"  {rel}: {viewLayers.Count} layers, {viewLayers.Count(l => l.Note == "from_generic")} from generic, {view.OverrideCount} non-generic nodes");
            Check($"L2/L3 ordered bytes {rel}", same);
            if (!same)
            {
                var k = Enumerable.Range(0, Math.Min(got.Length, expectedText.Length)).FirstOrDefault(i => got[i] != expectedText[i]);
                var lo = Math.Max(0, k - 150);
                Console.WriteLine($"  first byte difference at {k}:\n  expected: {expectedText.Substring(lo, Math.Min(300, expectedText.Length - lo)).Replace("\n", "\\n")}\n  got:      {got.Substring(lo, Math.Min(300, got.Length - lo)).Replace("\n", "\\n")}");
            }
            foreach (var w in warnings.Take(3)) Console.WriteLine("  warning: " + w);
        }
        catch (Exception e) { Check("merge " + rel, false, e.Message); }
    }
    Console.WriteLine($"{count - fails}/{count} golden checks passed");
    Environment.Exit(fails == 0 ? 0 : 1);
}

// ---- Scriban sample pair (tests/data/scriban)
var sdir = GoldenZip.FindUp("data/scriban");
if (sdir != null)
{
    var sj = JsonReader.Parse(File.ReadAllText(Path.Combine(sdir, "NS_Basic.json"), new UTF8Encoding(false))).Root;
    var sx = File.ReadAllText(Path.Combine(sdir, "NS_Basic.json.scriban"), new UTF8Encoding(false));
    var sinc = File.ReadAllText(Path.Combine(sdir, "include.json.scriban"), new UTF8Encoding(false));
    Check("scriban sample NS_Basic: whole file identical", ScribanTemplateGenerator.Generate(sj, sinc) == sx);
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


// ---- Provenance (same fixtures as the merge tests)
var vroot = ProvenanceBuilder.Build(P(Generic), P(Region), merged);
var vdm = vroot.Find("datamodel")!;
var vl0 = vdm.Find("meta")!.Children![0];
Check("label: inherited layer field is generic", vl0.Find("layer_geotype")!.Origin == Origin.Generic);
Check("label: overridden layer field keeps inherited value", vl0.Find("layer_short")!.Origin == Origin.Overridden && ((JString)vl0.Find("layer_short")!.Inherited!).Value == "a");
Check("label: layer_name is always region", vl0.Find("layer_name")!.Origin == Origin.Region);
Check("label: layer from generic / region-only", vl0.Note == "from_generic" && vdm.Find("meta")!.Children![2].Note == "region_only");
var vprops = vl0.Find("layer_info_properties")!.Children!;
Check("label: info properties generic / container / region", vprops[0].Origin == Origin.Generic && vprops[1].Origin == Origin.Container && vprops[2].Origin == Origin.Region);
Check("label: info property field overridden", vprops[1].Find("x")!.Origin == Origin.Overridden);
var vrs = vdm.Find("restrictions")!;
Check("label: restrictions generic and region items", vrs.Children![0].Children![0].Origin == Origin.Generic && vrs.Children[1].Children![0].Origin == Origin.Region);
var vsim = vdm.Find("simulation_settings")!;
Check("label: CEL generic, MEL overridden, container counts", vsim.Find("CEL")!.Origin == Origin.Generic && vsim.Find("MEL")!.Origin == Origin.Overridden && vsim.OverrideCount > 0);
var vsel = vsim.Find("SEL")!;
Check("label: SEL additive items", vsel.Find("shipping_lane_layers")!.Children![0].Origin == Origin.Generic && vsel.Find("shipping_lane_layers")!.Children![1].Origin == Origin.Region);
Check("label: SEL nested container", vsel.Find("x")!.Find("y")!.Origin == Origin.Generic && vsel.Find("x")!.Find("z")!.Origin == Origin.Region);
Check("label: other datamodel keys are region", vdm.Find("restrictions") != null && ProvenanceBuilder.Build(P(Generic), P("{\"datamodel\":{\"meta\":[],\"edition_name\":\"e\"}}"),
    RegionMerger.Merge(P(Generic), P("{\"datamodel\":{\"meta\":[],\"edition_name\":\"e\"}}"))).Find("datamodel")!.Find("edition_name")!.Origin == Origin.Region);
var vnone = ProvenanceBuilder.Build(P(Generic), P("{\"datamodel\":{\"meta\":[],\"simulation_settings\":{\"CEL\":null}}}"),
    RegionMerger.Merge(P(Generic), P("{\"datamodel\":{\"meta\":[],\"simulation_settings\":{\"CEL\":null}}}")));
Check("label: region null is none, with the inherited value", vnone.Find("datamodel")!.Find("simulation_settings")!.Find("CEL")!.Origin == Origin.None
    && vnone.Find("datamodel")!.Find("simulation_settings")!.Find("CEL")!.Inherited != null);

// ---- Shape (copilot task section 9)
const string OldCfg = "{\"metadata\":{\"config_version\":\"1\"},\"datamodel\":{\"a\":1,\"CEL\":{\"c\":1},\"b\":[1],\"SEL\":null,\"MEL\":{\"m\":0.0},\"REL\":{\"r\":1},\"z\":2}}";
Check("shape detect old", ShapeConverter.Detect(P(OldCfg)) == ConfigShape.Old);
var conv = ShapeConverter.ToNewShape(P(OldCfg), out var wasConverted);
var cdm = conv.GetObject("datamodel")!;
Check("shape old converts: order, position and values", wasConverted && string.Join(",", cdm.Keys) == "a,simulation_settings,b,z"
    && JsonWriter.Compact(cdm.Get("simulation_settings")!) == "{\"CEL\":{\"c\":1},\"SEL\":null,\"MEL\":{\"m\":0.0},\"REL\":{\"r\":1}}", JsonWriter.Compact(cdm));
Check("shape new is unchanged", JsonWriter.Pretty(ShapeConverter.ToNewShape(conv, out var again)) == JsonWriter.Pretty(conv) && !again && ShapeConverter.Detect(conv) == ConfigShape.New);
Check("shape round trip", JsonWriter.Pretty(ShapeConverter.ToNewShape(JsonReader.Parse(JsonWriter.Pretty(conv)).Root, out _)) == JsonWriter.Pretty(conv));
var mixed = P("{\"datamodel\":{\"SEL\":{\"port_intensity\":5,\"shipping_lane_layers\":[\"A\"]},\"simulation_settings\":{\"CEL\":{\"k\":1},\"SEL\":{\"port_intensity\":3,\"extra\":1}}}}");
Check("shape mixed detected", ShapeConverter.Detect(mixed) == ConfigShape.Mixed);
Check("shape mixed: old key wins as a whole", JsonWriter.Compact(ShapeConverter.ToNewShape(mixed, out _).Get("datamodel")!) ==
    "{\"simulation_settings\":{\"CEL\":{\"k\":1},\"SEL\":{\"port_intensity\":5,\"shipping_lane_layers\":[\"A\"]}}}");
Check("shape mixed: old null over object", JsonWriter.Compact(ShapeConverter.ToNewShape(P("{\"datamodel\":{\"SEL\":null,\"simulation_settings\":{\"SEL\":{\"a\":1}}}}"), out _)) .Contains("\"SEL\":null"));
var noSims = ShapeConverter.ToNewShape(P("{\"datamodel\":{\"a\":1}}"), out var c0);
Check("shape: nothing invented", !c0 && ShapeConverter.Detect(noSims) == ConfigShape.NoSimulations && !noSims.GetObject("datamodel")!.Has("simulation_settings"));
Check("shape stripped refused (parent)", ShapeConverter.Detect(P("{\"metadata\":{\"parent\":null},\"datamodel\":{}}")) == ConfigShape.Stripped);
Check("shape stripped refused (generic layer)", ShapeConverter.Detect(P("{\"datamodel\":{\"meta\":[{\"msp_config_generic_name\":\"x\"}]}}")) == ConfigShape.Stripped);
Check("shape keeps old layer fields", JsonWriter.Compact(ShapeConverter.ToNewShape(P("{\"datamodel\":{\"meta\":[{\"layer_information\":\"i\",\"layer_width\":1}],\"CEL\":{}}}"), out _).GetObject("datamodel")!.Get("meta")!).Contains("layer_information"));

// ---- Metadata
var stamped = P("{\"metadata\":{\"config_version\":\"7\",\"errors\":[]},\"datamodel\":{\"a\":1}}");
MetadataStamper.Stamp(stamped, new DateTime(2026, 8, 31), "ed1");
var smd = stamped.GetObject("metadata")!;
Check("stamp metadata", smd.GetString("date_modified") == "31/08/2026" && smd.GetString("editor_version") == "ed1" && smd.GetString("config_version") == "7"
    && ((JNumber)smd.Get("errors")!).Raw == "0" && smd.GetString("data_model_hash")!.Length == 64 && smd.GetString("data_model_hash")!.All(ch => char.IsAsciiHexDigitUpper(ch) || char.IsAsciiDigit(ch)));
Check("hash follows the datamodel only", MetadataStamper.DataModelHash(stamped) == MetadataStamper.DataModelHash(P("{\"datamodel\":{\"a\":1}}")));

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

class DirSource(string root) : IParentSource
{
    public IReadOnlyList<string> PathsOf(string name) =>
        Directory.GetFiles(root, name + ".json", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(root, f)).ToList();
    public JObject Load(string path) => JsonReader.Parse(File.ReadAllText(Path.Combine(root, path), new UTF8Encoding(false))).Root;
}

static class GoldenZip
{
    public static string? FindUp(string rel)
    {
        for (var d = new DirectoryInfo(Directory.GetCurrentDirectory()); d != null; d = d.Parent)
        {
            foreach (var c in new[] { Path.Combine(d.FullName, rel), Path.Combine(d.FullName, "tests", rel) })
                if (Directory.Exists(c) || File.Exists(c)) return c;
        }
        return null;
    }

    /// <summary>Extracts tests/golden.zip to tests/golden (git ignored) when missing or older; returns that folder.</summary>
    public static string Ensure()
    {
        var zip = FindUp("golden.zip") ?? throw new FileNotFoundException("tests/golden.zip not found");
        using (var head = File.OpenRead(zip))
        {
            var b = new byte[40];
            var n = head.Read(b, 0, b.Length);
            var start = System.Text.Encoding.ASCII.GetString(b, 0, n);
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
