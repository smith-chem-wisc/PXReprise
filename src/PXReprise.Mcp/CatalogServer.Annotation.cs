using PXReprise.Catalog;

namespace PXReprise.Mcp;

/// <summary>The datasets that have no GO, compartments or Reactome in this catalog, said where their rows would be read (REQ-DATAREPO-11).</summary>
public sealed partial class CatalogServer
{
    /// <summary>Each table that holds a search's annotated protein groups, and the table where every annotated search has a row for
    /// each of its groups. A dataset with none in the second was never annotated.</summary>
    private static readonly IReadOnlyDictionary<string, string> AnnotationStatusOf = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["go_group_status"] = "go_group_status", ["go_group_members"] = "go_group_status", ["protein_localizations"] = "go_group_status",
        ["reactome_group_status"] = "reactome_group_status", ["reactome_group_pathways"] = "reactome_group_status", ["protein_reactome"] = "reactome_group_status",
        [CatalogBuilder.ReactomeDatasetPathwaysTable] = "reactome_group_status",
    };

    private readonly Dictionary<string, IReadOnlyList<string>> _notAnnotated = new(StringComparer.Ordinal);

    /// <summary>The datasets without a row in <paramref name="status"/>; none when it is absent or empty, which the answer says of the table itself.</summary>
    private IReadOnlyList<string> NotAnnotated(string status)
    {
        if (_notAnnotated.TryGetValue(status, out var known)) return known;
        List<string> without = [];
        if (Box.HasTable(status) && Box.Dicts($"SELECT DISTINCT dataset_id FROM {status}").Select(r => (string)r["dataset_id"]!).ToHashSet(StringComparer.Ordinal) is { Count: > 0 } annotated)
            without = DatasetIds.Where(d => !annotated.Contains(d)).ToList();
        return _notAnnotated[status] = without;
    }

    /// <summary>Adds to an answer that read annotation tables the datasets that have no annotation: those it names in full, the rest counted.</summary>
    private void AddNotAnnotated(Dictionary<string, object?> output, IEnumerable<string> read, IReadOnlySet<string> named)
    {
        var statuses = read.Select(t => AnnotationStatusOf.GetValueOrDefault(t)).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var without = statuses.SelectMany(NotAnnotated).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (without.Count == 0) return;
        var here = without.Where(named.Contains).ToList();
        if (here.Count > 0)
        {
            output["datasets_not_annotated"] = here;
            output["datasets_not_annotated_mean"] =
                "These datasets were never annotated in this catalog, whatever else it holds of them, so the GO, compartment or Reactome tables this query reads hold no row "
                + "for them. Zero rows, a blank or a count of 0 for them is NOT a finding: say \"not annotated\", never \"no such protein\" or \"no change\".";
        }
        if (without.Count > here.Count)
            output["other_datasets_not_annotated"] =
                $"{without.Count - here.Count} {(here.Count > 0 ? "more " : "")}of this catalog's {DatasetIds.Count} dataset(s) were never annotated, so they add nothing from the tables this "
                + "query reads. If the query took in every dataset, say how many it could see: "
                + $"SELECT dataset_id FROM datasets WHERE dataset_id NOT IN (SELECT dataset_id FROM {string.Join(") OR dataset_id NOT IN (SELECT dataset_id FROM ", statuses)})";
    }
}
