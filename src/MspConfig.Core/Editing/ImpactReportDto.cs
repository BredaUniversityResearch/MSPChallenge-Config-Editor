using MspConfig.Core.Documents;

namespace MspConfig.Core.Editing;

/// <summary>A <see cref="RegionImpact"/> as it travels between the folder service and the editor (the region is its path).</summary>
public sealed record RegionImpactDto(
    string Region, int Changed, List<string> Paths, List<string> NewIssues, string? Error, string? Note, List<ImpactChange>? Changes);

public sealed record ImpactReportDto(List<RegionImpactDto> Regions, int ChildGenerics, List<ImpactChange>? GenericChanges = null)
{
    public static ImpactReportDto From(ImpactReport r) => new(
        r.Regions.Select(x => new RegionImpactDto(x.Region.Path, x.Changed, x.Paths.ToList(), x.NewIssues.ToList(), x.Error, x.Note,
            x.Changes?.ToList())).ToList(),
        r.ChildGenerics, r.GenericChanges?.ToList());

    /// <summary>The report with the editor's own file entries; a region the editor does not list is left out.</summary>
    public ImpactReport ToReport(ConfigSet set) => new(
        Regions.Where(x => set.Find(x.Region) != null)
            .Select(x => new RegionImpact(set.Find(x.Region)!, x.Changed, x.Paths, x.NewIssues, x.Error, x.Note, x.Changes)).ToList(),
        ChildGenerics, GenericChanges);
}
