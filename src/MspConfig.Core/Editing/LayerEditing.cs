using MspConfig.Core.Json;
using MspConfig.Core.Merge;

namespace MspConfig.Core.Editing;

public sealed partial class EditSession
{
    private static bool IsLayerList(string[] steps) => steps.Length == 2 && steps[0] == "datamodel" && steps[1] == "meta";
    private static bool IsLayerItem(string[] steps) => steps.Length == 3 && IsLayerList(steps[..2]) && int.TryParse(steps[2], out _);

    /// <summary>The key that names a layer: its generic name in a generic, its layer_name in a region.</summary>
    private string LayerKey => IsGeneric ? "msp_config_generic_name" : "layer_name";

    private JArray? OwnLayers => Document.GetObject("datamodel")?.Get("meta") as JArray;

    private static string Unique(string name, IEnumerable<string> taken)
    {
        var set = taken.ToHashSet(StringComparer.Ordinal);
        if (!set.Contains(name)) return name;
        for (var i = 2; ; i++) if (!set.Contains(name + "_" + i)) return name + "_" + i;
    }

    private IEnumerable<string> LayerNamesIn(JArray a) =>
        a.Items.OfType<JObject>().Select(l => Php.Str(l.Get(LayerKey))).Where(n => n.Length > 0);

    /// <summary>Puts a new layers array in the document (one undo step).</summary>
    private EditResult PutLayers(JArray layers, string label) =>
        Run(new CommandBuilder(Document, Pool).Put(new[] { "datamodel", "meta" }, layers, label, "datamodel/meta"));

    /// <summary>
    /// A new layer at the end. Generic: a copy of the last layer under a new generic name. Region: a layer of its own (no link to
    /// a generic) shaped like the last layer of the merged config.
    /// </summary>
    private EditResult LayerAdd()
    {
        var layers = (OwnLayers?.DeepClone() as JArray) ?? new JArray();
        var template = IsGeneric ? layers.Items.LastOrDefault() as JObject : FinalLayer(layers.Count - 1);
        if (template == null) return EditResult.Fail("There is no layer to take the shape from.");
        var layer = (JObject)template.DeepClone();
        layer.Remove("msp_config_generic_name");
        var name = Unique("new_layer", LayerNamesIn(layers));
        layers.Add(Named(layer, name));
        return PutLayers(layers, "Add layer " + name);
    }

    /// <summary>Region only: a layer that builds on a layer of the generic config.</summary>
    public EditResult LayerAddFromGeneric(string genericName)
    {
        if (IsGeneric) return EditResult.Fail("Only a region links to a generic layer.");
        if (!GenericLayerNames().Contains(genericName)) return EditResult.Fail("The generic config has no layer \"" + genericName + "\".");
        var layers = (OwnLayers?.DeepClone() as JArray) ?? new JArray();
        var entry = new JObject();
        entry.Set("msp_config_generic_name", new JString(genericName));
        entry.Set("layer_name", new JString(Unique(genericName, LayerNamesIn(layers))));
        layers.Add(entry);
        return PutLayers(layers, "Add layer " + genericName + " from the generic");
    }

    private EditResult LayerDuplicate(int index)
    {
        var layers = (OwnLayers?.DeepClone() as JArray) ?? new JArray();
        if (index < 0 || index >= layers.Count) return EditResult.Fail("The layer was not found.");
        var source = IsGeneric ? layers.Items[index] as JObject : FinalLayer(index);
        if (source == null) return EditResult.Fail("The layer was not found.");
        var copy = (JObject)source.DeepClone();
        copy.Remove("msp_config_generic_name");
        var name = Unique(Php.Str(source.Get(LayerKey)) is { Length: > 0 } n ? n + "_copy" : "new_layer", LayerNamesIn(layers));
        layers.Items.Insert(index + 1, Named(copy, name));
        layers.Items[index + 1].Parent = layers;
        return PutLayers(layers, "Duplicate layer " + index);
    }

    private EditResult LayerChange(int index, string label, Func<JArray, int, bool> change)
    {
        var layers = (OwnLayers?.DeepClone() as JArray) ?? new JArray();
        if (index < 0 || index >= layers.Count || !change(layers, index)) return EditResult.Fail("The layer cannot be changed that way.");
        return PutLayers(layers, label);
    }

    // the merged layer of the same position (a region has exactly the layers it lists, in its order)
    private JObject? FinalLayer(int index) =>
        (Opened.Final.GetObject("datamodel")?.Get("meta") as JArray)?.Items.ElementAtOrDefault(index) as JObject;

    // the layer with its name key first and set to name (the generic name of a generic, the layer_name of a region)
    private JObject Named(JObject layer, string name)
    {
        var result = new JObject();
        if (IsGeneric) result.Set("msp_config_generic_name", new JString(name));
        foreach (var (k, v) in layer.Items)
        {
            if (k == "msp_config_generic_name" && IsGeneric) continue;
            result.Set(k, k == "layer_name" && !IsGeneric ? new JString(name) : v);
        }
        if (!IsGeneric && !result.Has("layer_name")) result.Set("layer_name", new JString(name));
        return result;
    }
}
