using MspConfig.Core.Json;

namespace MspConfig.Core.Merge;

/// <summary>
/// Port of RegionConfigMerger.php (merge, mergeGeneric and what they call). Values only: no provenance yet.
/// The rule numbers in the comments are those of the design document, section 2.2.
/// </summary>
public static class RegionMerger
{
    public static readonly string[] Simulations = { "CEL", "MEL", "SEL" };
    public static readonly string[] LegacySimulations = { "CEL", "MEL", "REL", "SEL" };

    public static bool IsStripped(JObject config)
    {
        if (config.GetObject("metadata") is { } md && Php.IsSet(md, "parent")) return true;
        var layers = config.GetObject("datamodel")?.GetArray("meta");
        return layers != null && layers.Items.Any(l => l is JObject lo && lo.Has("msp_config_generic_name"));
    }

    /// <summary>Merges a region (stripped) config with the pool that its parent chain gives.</summary>
    public static JObject Merge(JObject generic, JObject config, IList<string>? warnings = null)
    {
        warnings ??= new List<string>();
        if (config.Get("datamodel") is not JObject regionDm) return (JObject)config.DeepClone();
        var genericDm = generic.GetObject("datamodel") ?? new JObject();

        var oldStyle = new List<KeyValuePair<string, JNode>>();
        foreach (var name in LegacySimulations)
            if (regionDm.Has(name)) oldStyle.Add(new(name, regionDm.Get(name)!));

        var genericLayers = new Dictionary<string, JObject>(StringComparer.Ordinal);
        if (genericDm.GetArray("meta") is { } gm)
            foreach (var l in gm.Items.OfType<JObject>())
                genericLayers[Php.Str(l.Get("msp_config_generic_name"))] = l;

        var layers = new JArray();
        var present = new HashSet<string>(StringComparer.Ordinal);
        var layerNameOf = new Dictionary<string, string>(StringComparer.Ordinal);
        if (regionDm.GetArray("meta") is { } rm)
        {
            foreach (var e in rm.Items.OfType<JObject>())
            {
                var name = e.Get("msp_config_generic_name") is JNull or null ? null : Php.Str(e.Get("msp_config_generic_name"));
                JObject? g = null;
                if (name != null) genericLayers.TryGetValue(name, out g);
                if (name != null && g == null && !e.Has("layer_geotype"))
                    throw new MergeException(
                        $"Layer \"{(Php.IsSet(e, "layer_name") ? Php.Str(e.Get("layer_name")) : "?")}\" refers to the generic layer \"{name}\", which is not in the generic config.");
                layers.Add(MergeLayer(g, e));
                if (name != null)
                {
                    present.Add(name);
                    layerNameOf[name] = Php.IsSet(e, "layer_name") ? Php.Str(e.Get("layer_name")) : name;
                }
                else if (Php.IsSet(e, "layer_name"))
                {
                    var ln = Php.Str(e.Get("layer_name"));
                    layerNameOf[ln] = ln;
                }
            }
        }

        string Back(string reference)
        {
            var i = reference.IndexOf('|');
            var b = i < 0 ? reference : reference[..i];
            if (!layerNameOf.TryGetValue(b, out var ln))
            {
                var message = $"Layer reference \"{reference}\" is not a layer of this config, kept as is.";
                if (!warnings.Contains(message)) warnings.Add(message);
                return reference;
            }
            return i >= 0 ? ln + "|" + reference[(i + 1)..] : ln;
        }

        var result = new JObject();
        if (config.Get("metadata") is { } md)
        {
            var mc = md.DeepClone();
            if (mc is JObject mo) mo.Remove("parent"); // rule 12
            result.Set("metadata", mc);
        }
        var datamodel = new JObject();
        var done = new HashSet<string>();
        foreach (var (key, value) in regionDm.Items)
        {
            switch (key)
            {
                case "meta":
                    datamodel.Set("meta", layers);
                    break;
                case "restrictions":
                    datamodel.Set("restrictions", MergeRestrictions(genericDm.Get("restrictions"), value, present, Back));
                    done.Add("restrictions");
                    break;
                case "dependencies":
                    datamodel.Set("dependencies", value.DeepClone());
                    done.Add("dependencies");
                    break;
                case "CEL" or "REL" or "SEL" or "MEL" or "simulation_settings":
                    if (done.Add("simulation_settings"))
                        datamodel.Set("simulation_settings",
                            MergeSimulation(genericDm.Get("simulation_settings"), regionDm.Get("simulation_settings"), oldStyle, present, Back));
                    break;
                default:
                    datamodel.Set(key, value.DeepClone());
                    break;
            }
        }
        if (!done.Contains("restrictions"))
            datamodel.Set("restrictions", MergeRestrictions(genericDm.Get("restrictions"), null, present, Back));
        if (!done.Contains("dependencies") && genericDm.Has("dependencies"))
            datamodel.Set("dependencies", genericDm.Get("dependencies")!.DeepClone());
        if (!done.Contains("simulation_settings"))
            datamodel.Set("simulation_settings",
                MergeSimulation(genericDm.Get("simulation_settings"), null, new List<KeyValuePair<string, JNode>>(), present, Back));
        result.Set("datamodel", datamodel);
        return ConfigOrder.Config(result);
    }

    /// <summary>Combines a parent generic with the generic that has it as its parent (rule 13).</summary>
    public static JObject MergeGeneric(JObject parent, JObject child)
    {
        var pdm = parent.GetObject("datamodel") ?? new JObject();
        var cdm = child.GetObject("datamodel") ?? new JObject();

        var order = new List<string>();
        var layers = new Dictionary<string, JObject>(StringComparer.Ordinal);
        if (pdm.GetArray("meta") is { } pm)
            foreach (var l in pm.Items.OfType<JObject>())
            {
                var n = Php.Str(l.Get("msp_config_generic_name"));
                if (!layers.ContainsKey(n)) order.Add(n);
                layers[n] = (JObject)l.DeepClone();
            }
        if (cdm.GetArray("meta") is { } cm)
            foreach (var l in cm.Items.OfType<JObject>())
            {
                var n = Php.Str(l.Get("msp_config_generic_name"));
                if (layers.TryGetValue(n, out var existing)) layers[n] = WithName(n, MergeLayer(existing, l));
                else { order.Add(n); layers[n] = (JObject)l.DeepClone(); }
            }
        var present = new HashSet<string>(order, StringComparer.Ordinal);
        static string Unchanged(string r) => r;

        var result = new JObject();
        var metadata = (child.Get("metadata") ?? parent.Get("metadata") ?? new JObject()).DeepClone();
        if (metadata is JObject mo) mo.Remove("parent");
        result.Set("metadata", metadata);
        var dm = new JObject();
        var meta = new JArray();
        foreach (var n in order) meta.Add(layers[n]);
        dm.Set("meta", meta);
        if (pdm.Has("restrictions") || cdm.Has("restrictions"))
            dm.Set("restrictions", MergeRestrictions(pdm.Get("restrictions"), cdm.Get("restrictions"), present, Unchanged));
        foreach (var src in new[] { cdm, pdm })
            if (src.Has("dependencies")) { dm.Set("dependencies", src.Get("dependencies")!.DeepClone()); break; }
        if (pdm.Has("simulation_settings") || cdm.Has("simulation_settings"))
            dm.Set("simulation_settings",
                MergeSimulation(pdm.Get("simulation_settings"), cdm.Get("simulation_settings"), new List<KeyValuePair<string, JNode>>(), present, Unchanged));
        result.Set("datamodel", dm);
        return result;
    }

    private static JObject WithName(string name, JObject layer)
    {
        var named = new JObject();
        named.Set("msp_config_generic_name", new JString(name));
        foreach (var (k, v) in layer.Items) named.Set(k, v);
        return named;
    }

    /// <summary>Objects merge recursively, everything else of region replaces generic (rule 2).</summary>
    public static JNode DeepMerge(JNode? generic, JNode region)
    {
        if (generic is JObject g && region is JObject r)
        {
            var merged = (JObject)g.DeepClone();
            foreach (var (k, v) in r.Items)
                merged.Set(k, g.Has(k) ? DeepMerge(g.Get(k), v) : v.DeepClone());
            return merged;
        }
        return region.DeepClone();
    }

    private static JArray MergeInfoProperties(JArray generic, JArray region)
    {
        var merged = (JArray)generic.DeepClone();
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < merged.Count; i++)
        {
            var n = LayerReferences.PropertyName(merged.Items[i]);
            if (n != null && !index.ContainsKey(n)) index[n] = i;
        }
        foreach (var item in region.Items)
        {
            var n = LayerReferences.PropertyName(item);
            if (n != null && index.TryGetValue(n, out var pos))
            {
                var m = DeepMerge(merged.Items[pos], item);
                m.Parent = merged;
                merged.Items[pos] = m;
                index.Remove(n); // a second item with this name is added, not merged again
            }
            else merged.Add(item.DeepClone());
        }
        return merged;
    }

    public static JObject MergeLayer(JObject? generic, JObject entry)
    {
        var e = (JObject)entry.DeepClone();
        e.Remove("msp_config_generic_name");
        if (generic == null) return ConfigOrder.LayerKeys(e);
        var g = (JObject)generic.DeepClone();
        g.Remove("msp_config_generic_name");

        var genericHas = g.Has("layer_info_properties");
        var genericProps = g.Get("layer_info_properties");
        var regionHas = e.Has("layer_info_properties");
        var regionProps = e.Get("layer_info_properties");
        g.Remove("layer_info_properties");
        e.Remove("layer_info_properties");

        var merged = (JObject)DeepMerge(g, e);
        if (regionHas)
            merged.Set("layer_info_properties",
                genericProps is JArray ga && regionProps is JArray ra ? MergeInfoProperties(ga, ra) : regionProps!.DeepClone());
        else if (genericHas)
            merged.Set("layer_info_properties", genericProps!.DeepClone());
        return ConfigOrder.LayerKeys(merged);
    }

    private static JObject MergeRestrictions(JNode? generic, JNode? region, ISet<string> present, Func<string, string> back)
    {
        var entries = new List<JObject>();
        foreach (var (list, isGeneric) in new[] { (LayerReferences.FlattenRestrictions(generic), true), (LayerReferences.FlattenRestrictions(region), false) })
        {
            foreach (var entry in list)
            {
                if (isGeneric && (!present.Contains(LayerReferences.Base(Php.Str(entry.Get("startlayer"))))
                                  || !present.Contains(LayerReferences.Base(Php.Str(entry.Get("endlayer"))))))
                    continue;
                var copy = (JObject)entry.DeepClone();
                copy.Set("startlayer", new JString(back(Php.Str(entry.Get("startlayer")))));
                copy.Set("endlayer", new JString(back(Php.Str(entry.Get("endlayer")))));
                entries.Add(copy);
            }
        }
        return LayerReferences.GroupRestrictions(entries);
    }

    private static JObject MergeSimulation(JNode? generic, JNode? region, List<KeyValuePair<string, JNode>> oldStyle,
        ISet<string> present, Func<string, string> back)
    {
        var settings = new JObject();
        var names = new List<string>(Simulations);
        if (generic is JObject go) names.AddRange(go.Keys);
        if (region is JObject ro) names.AddRange(ro.Keys);
        names.AddRange(oldStyle.Select(p => p.Key));
        foreach (var name in names.Distinct(StringComparer.Ordinal))
        {
            var genericPart = generic is JObject gobj && gobj.Has(name) ? gobj.Get(name) : null;
            var regionHas = region is JObject robj && robj.Has(name);
            var regionPart = regionHas ? ((JObject)region!).Get(name) : null;
            JNode? merged;
            if (regionHas && regionPart is JNull) merged = JNull.Create(); // explicitly none
            else if (!regionHas)
            {
                merged = genericPart?.DeepClone();
                if (name == "SEL" && merged is JObject sm) FilterAdditiveSel(sm, present);
            }
            else if (genericPart is JObject gp && regionPart is JObject rp)
                merged = name == "SEL" ? MergeSel(gp, rp, present) : DeepMerge(gp, rp);
            else merged = regionPart!.DeepClone();

            if (name == "SEL" && merged is JObject sel)
            {
                var oldSel = oldStyle.FirstOrDefault(p => p.Key == "SEL").Value as JObject;
                if (oldSel != null) merged = WithoutOverridden(sel, oldSel);
                LayerReferences.MapSel((JObject)merged, back);
            }
            var old = oldStyle.FirstOrDefault(p => p.Key == name);
            if (old.Key != null) merged = LayOldStyleOver(merged, old.Value);
            settings.Set(name, merged ?? JNull.Create());
        }
        return settings;
    }

    private static JObject WithoutOverridden(JObject baseObj, JObject overlay)
    {
        var pruned = (JObject)baseObj.DeepClone();
        foreach (var key in overlay.Keys)
        {
            if (!pruned.Has(key)) continue;
            if (pruned.Get(key) is JObject pb && overlay.Get(key) is JObject ov) pruned.Set(key, WithoutOverridden(pb, ov));
            else pruned.Remove(key);
        }
        return pruned;
    }

    /// <summary>An old-style CEL/SEL/MEL laid over the others: key by key the old value wins, null means none.</summary>
    public static JNode LayOldStyleOver(JNode? baseNode, JNode oldStyle)
    {
        if (oldStyle is JNull) return JNull.Create();
        return baseNode is JObject b && oldStyle is JObject o ? DeepMerge(b, o) : oldStyle.DeepClone();
    }

    private static JObject MergeSel(JObject generic, JObject region, ISet<string> present)
    {
        var merged = (JObject)generic.DeepClone();
        FilterAdditiveSel(merged, present);
        foreach (var (key, value) in region.Items)
        {
            if (LayerReferences.SelAdditive.Contains(key) && merged.Get(key) is JArray ma && value is JArray va)
            {
                var all = new JArray();
                foreach (var i in ma.Items) all.Add(i.DeepClone());
                foreach (var i in va.Items) all.Add(i.DeepClone());
                merged.Set(key, all);
            }
            else if (merged.Has(key)) merged.Set(key, DeepMerge(merged.Get(key), value));
            else merged.Set(key, value.DeepClone());
        }
        return merged;
    }

    private static void FilterAdditiveSel(JObject sel, ISet<string> present)
    {
        foreach (var key in LayerReferences.SelAdditive)
            if (sel.Get(key) is JArray a) sel.Set(key, LayerReferences.FilterPresent(a, present));
    }
}
