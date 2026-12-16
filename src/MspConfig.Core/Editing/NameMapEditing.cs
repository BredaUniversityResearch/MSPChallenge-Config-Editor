using MspConfig.Core.Json;

namespace MspConfig.Core.Editing;

public sealed partial class EditSession
{
    /// <summary>True for layer_names of a generic: the map from the layer names regions use to the generic's layer names.</summary>
    public bool IsNameMap(string viewPath) => IsGeneric && viewPath == "layer_names";

    public bool IsNameMapEntry(string viewPath)
    {
        var steps = Steps(viewPath);
        return IsGeneric && steps.Length == 2 && steps[0] == "layer_names";
    }

    /// <summary>Adds a mapping from a region's layer name to a generic layer name (the same name when none is given).</summary>
    public EditResult NameMapAdd(string region, string? generic = null)
    {
        region = region.Trim();
        if (!IsGeneric) return EditResult.Fail("Only a generic has layer names.");
        if (region == "") return EditResult.Fail("The layer name is empty.");
        if (Document.GetObject("layer_names")?.Has(region) == true) return EditResult.Fail(region + " is mapped already.");
        var steps = new[] { "layer_names", region };
        return Run(new CommandBuilder(Document, Pool).Put(steps, new JString(string.IsNullOrWhiteSpace(generic) ? region : generic.Trim()),
            "Add layer name " + region, "layer_names/" + region));
    }

    public EditResult NameMapRemove(string viewPath)
    {
        if (!IsNameMapEntry(viewPath)) return EditResult.Fail("Not a layer name.");
        return Run(new CommandBuilder(Document, Pool).Remove(Steps(viewPath), "Remove layer name " + Steps(viewPath)[1], viewPath));
    }
}
