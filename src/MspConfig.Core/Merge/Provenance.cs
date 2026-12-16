using MspConfig.Core.Json;

namespace MspConfig.Core.Merge;

public enum Origin { Generic, Overridden, Region, None, Container }

/// <summary>One node of the labelled final config (design 6.1, 6.2).</summary>
public sealed class ViewNode
{
    public string Key = "";
    public JNode? Value;
    public Origin Origin;
    /// <summary>What the pool has, for Overridden and None.</summary>
    public JNode? Inherited;
    /// <summary>Overridden, but the value equals the inherited one (hand-edited file).</summary>
    public bool SameAsInherited;
    public List<ViewNode>? Children;
    /// <summary>For a Container: the number of descendants that are not Generic.</summary>
    public int OverrideCount;
    /// <summary>Layers: from_generic, alias or region_only. Info properties: the property name.</summary>
    public string? Note;

    public ViewNode? Find(string key) => Children?.FirstOrDefault(c => c.Key == key);
}

/// <summary>
/// Labels a merged config by comparing it with the pool and the region it came from. Run it after
/// <see cref="RegionMerger.Merge"/>; the labels follow the table of design 6.2 and the never-generic keys of 6.5.
/// </summary>
public static class ProvenanceBuilder
{
    public static readonly string[] AlwaysRegionLayerKeys =
        { "layer_name", "msp_config_generic_name", "layer_download_from_geoserver", "layer_raster_minimum_value_cutoff", "layer_property_as_type" };

    public static ViewNode Build(JObject pool, JObject region, JObject merged)
    {
        var root = Container("");
        var fdm = merged.GetObject("datamodel") ?? new JObject();
        var pdm = pool.GetObject("datamodel") ?? new JObject();
        var rdm = region.GetObject("datamodel") ?? new JObject();
        var dm = Container("datamodel");
        foreach (var (key, value) in fdm.Items)
        {
            dm.Children!.Add(key switch
            {
                "meta" => Layers(value, pdm, rdm),
                "restrictions" => Restrictions(value, rdm.Get("restrictions"), LayerNames(rdm)),
                "dependencies" => Leaf(key, value, pdm.Get(key), rdm.Get(key), rdm.Has(key)),
                "simulation_settings" => Simulations(value, pdm, rdm),
                _ => new ViewNode { Key = key, Value = value, Origin = Origin.Region },
            });
        }
        Count(dm);
        root.Children!.Add(dm);
        if (merged.Get("metadata") is { } md) root.Children.Insert(0, new ViewNode { Key = "metadata", Value = md, Origin = Origin.Region });
        Count(root);
        return root;
    }

    private static ViewNode Container(string key) => new() { Key = key, Origin = Origin.Container, Children = new() };

    private static int Count(ViewNode n)
    {
        if (n.Children == null) return n.Origin == Origin.Generic ? 0 : 1;
        n.OverrideCount = n.Children.Sum(Count);
        return n.OverrideCount;
    }

    private static ViewNode Leaf(string key, JNode? final, JNode? gen, JNode? reg, bool regHas)
    {
        var n = new ViewNode { Key = key, Value = final };
        if (!regHas) { n.Origin = gen != null ? Origin.Generic : Origin.Region; return n; }
        if (reg is JNull) { n.Origin = Origin.None; n.Inherited = gen; return n; }
        if (gen == null) { n.Origin = Origin.Region; return n; }
        n.Origin = Origin.Overridden;
        n.Inherited = gen;
        n.SameAsInherited = JEquality.Same(gen, reg);
        return n;
    }

    /// <summary>Labels the keys of an object that exists in the final config; generic/region are its two sources.</summary>
    private static ViewNode Obj(string key, JObject final, JObject? gen, JObject? reg, Func<string, bool>? alwaysRegion = null,
        Func<string, JNode, JObject?, JObject?, ViewNode?>? special = null)
    {
        var c = Container(key);
        c.Value = final;
        foreach (var (k, v) in final.Items)
        {
            if (alwaysRegion?.Invoke(k) == true) { c.Children!.Add(new ViewNode { Key = k, Value = v, Origin = Origin.Region }); continue; }
            var g = gen?.Get(k);
            var r = reg?.Get(k);
            var regHas = reg?.Has(k) == true;
            var sp = special?.Invoke(k, v, gen, reg);
            if (sp != null) { c.Children!.Add(sp); continue; }
            if (v is JObject vo && regHas && r is JObject ro && g is JObject go)
                c.Children!.Add(Obj(k, vo, go, ro));
            else c.Children!.Add(Leaf(k, v, g, r, regHas));
        }
        return c;
    }

    private static ViewNode Layers(JNode meta, JObject pdm, JObject rdm)
    {
        var list = Container("meta");
        list.Value = meta;
        var generic = new Dictionary<string, JObject>(StringComparer.Ordinal);
        foreach (var g in pdm.GetArray("meta")?.Items.OfType<JObject>() ?? Enumerable.Empty<JObject>())
            generic[Php.Str(g.Get("msp_config_generic_name"))] = g;
        var regionLayers = rdm.GetArray("meta")?.Items.OfType<JObject>().ToList() ?? new();
        var layers = (meta as JArray)?.Items.OfType<JObject>().ToList() ?? new();
        for (var i = 0; i < layers.Count; i++)
        {
            var reg = i < regionLayers.Count ? regionLayers[i] : null;
            JObject? gen = null;
            if (reg != null && Php.IsSet(reg, "msp_config_generic_name")) generic.TryGetValue(Php.Str(reg.Get("msp_config_generic_name")), out gen);
            var node = Obj(i.ToString(), layers[i], gen, reg, k => AlwaysRegionLayerKeys.Contains(k), (k, v, g, r) =>
                k == "layer_info_properties" && v is JArray arr ? InfoProperties(arr, g?.Get(k) as JArray, r?.Get(k) as JArray) : null);
            // the merge drops the link to the generic layer from the final config; the region still has it, and it can be changed
            if (reg != null && Php.IsSet(reg, "msp_config_generic_name") && node.Find("msp_config_generic_name") == null)
            {
                var at = node.Children!.FindIndex(c => c.Key == "layer_name") + 1;
                node.Children.Insert(at, new ViewNode { Key = "msp_config_generic_name", Value = reg.Get("msp_config_generic_name"), Origin = Origin.Region });
            }
            // a layer with no generic is region-only; a layer with a generic is "from generic"
            node.Note = gen != null ? "from_generic" : reg != null && Php.IsSet(reg, "msp_config_generic_name") ? "alias" : "region_only";
            list.Children!.Add(node);
        }
        return list;
    }

    private static ViewNode InfoProperties(JArray final, JArray? gen, JArray? reg)
    {
        var c = Container("layer_info_properties");
        c.Value = final;
        for (var i = 0; i < final.Count; i++)
        {
            var item = final.Items[i] as JObject;
            var name = item == null ? null : LayerReferences.PropertyName(item);
            var g = gen?.Items.OfType<JObject>().FirstOrDefault(x => LayerReferences.PropertyName(x) == name);
            var r = reg?.Items.OfType<JObject>().FirstOrDefault(x => LayerReferences.PropertyName(x) == name);
            ViewNode n;
            if (item != null && g != null && r != null) n = Obj(i.ToString(), item, g, r);
            else n = new ViewNode { Key = i.ToString(), Value = final.Items[i], Origin = r != null ? Origin.Region : Origin.Generic };
            n.Note = name;
            c.Children!.Add(n);
        }
        return c;
    }

    /// <summary>Generic name to layer name of the region's layers (the map the merge translates references with).</summary>
    internal static Dictionary<string, string> LayerNames(JObject rdm)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var e in rdm.GetArray("meta")?.Items.OfType<JObject>() ?? Enumerable.Empty<JObject>())
            if (Php.IsSet(e, "msp_config_generic_name") && Php.IsSet(e, "layer_name"))
                map[Php.Str(e.Get("msp_config_generic_name"))] = Php.Str(e.Get("layer_name"));
        return map;
    }

    /// <summary>The key a restriction has in the final config: startlayer|endlayer, as the merge translates them.</summary>
    internal static string RestrictionKey(JObject e, Dictionary<string, string>? names)
    {
        string Part(string k)
        {
            var v = e.Get(k) is JNull or null ? "" : Php.Str(e.Get(k));
            return names == null ? v : Translate(v, names);
        }
        return Part("startlayer") + "|" + Part("endlayer");
    }

    private static string Translate(string reference, Dictionary<string, string> names)
    {
        var i = reference.IndexOf('|');
        var b = i < 0 ? reference : reference[..i];
        return names.TryGetValue(b, out var ln) ? (i < 0 ? ln : ln + reference[i..]) : reference;
    }

    private static ViewNode Restrictions(JNode final, JNode? region, Dictionary<string, string> names)
    {
        var regionItems = LayerReferences.FlattenRestrictions(region).Select(e =>
        {
            var c = (JObject)e.DeepClone();
            c.Set("startlayer", new JString(Translate(Php.Str(e.Get("startlayer")), names)));
            c.Set("endlayer", new JString(Translate(Php.Str(e.Get("endlayer")), names)));
            return JsonWriter.Compact(ConfigOrder.Config(c));
        }).ToHashSet();
        var c = Container("restrictions");
        c.Value = final;
        if (final is JObject groups)
            foreach (var (key, list) in groups.Items)
            {
                var g = Container(key);
                var i = 0;
                foreach (var e in (list as JArray)?.Items ?? new())
                    g.Children!.Add(new ViewNode { Key = (i++).ToString(), Value = e, Origin = regionItems.Contains(JsonWriter.Compact(e is JObject eo ? ConfigOrder.Config(eo) : e)) ? Origin.Region : Origin.Generic });
                c.Children!.Add(g);
            }
        return c;
    }

    private static ViewNode Simulations(JNode final, JObject pdm, JObject rdm)
    {
        var c = Container("simulation_settings");
        c.Value = final;
        if (final is not JObject fo) return c;
        var pset = pdm.Get("simulation_settings") as JObject;
        var rset = rdm.Get("simulation_settings") as JObject;
        foreach (var (name, value) in fo.Items)
        {
            var g = pset?.Get(name);
            var regHas = rset?.Has(name) == true || RegionMerger.LegacySimulations.Contains(name) && rdm.Has(name);
            var r = rset?.Has(name) == true ? rset.Get(name) : rdm.Get(name);
            if (value is JObject vo && regHas && r is JObject ro && g is JObject go)
                c.Children!.Add(Obj(name, vo, go, ro, k => name == "SEL" && k == "port_intensity",
                    (k, v, gg, rr) => name == "SEL" && LayerReferences.SelAdditive.Contains(k) && v is JArray a
                        ? Additive(k, a, rr?.Get(k) as JArray) : null));
            else c.Children!.Add(Leaf(name, value, g, r, regHas));
        }
        return c;
    }

    /// <summary>The generic items come first, the region's last, so the last items belong to the region.</summary>
    private static ViewNode Additive(string key, JArray final, JArray? region)
    {
        var c = Container(key);
        c.Value = final;
        c.Note = "additive"; // the region adds items to the generic list
        var regionCount = region?.Count ?? 0;
        for (var i = 0; i < final.Count; i++)
            c.Children!.Add(new ViewNode { Key = i.ToString(), Value = final.Items[i], Origin = i >= final.Count - regionCount ? Origin.Region : Origin.Generic });
        return c;
    }
}
