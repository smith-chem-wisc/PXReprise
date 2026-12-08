using PXReprise.Catalog;

namespace PXReprise.Mcp;

/// <summary>What the instance's operator has ruled about the data a statement reads: the uses a whole dataset is unfit for
/// (<c>dataset_restrictions</c>), and the runs to leave out (<c>run_exclusions</c>).</summary>
/// <remarks>Neither filters a row, so a query that does not ask for them never meets them. Each is therefore named in the answer
/// itself, which cannot be skipped (D19).</remarks>
public sealed partial class CatalogServer
{
    /// <summary>The tables that hold a quantity, or something computed from quantities.</summary>
    private static readonly string[] QuantityTables =
    [
        "quant_values", "differential_results", "ptm_stoichiometry", "ptm_pairs", "trait_effects", "age_effects", "age_effects_by_lifespan",
        "age_effect_meta", "organelle_age_summaries",
    ];

    /// <summary>For each use a dataset can be unfit for (<see cref="PXReprise.Ingest.DatasetEntry.RestrictionUses"/>), the tables that such a
    /// use would read. A new use is added here too: a test holds the two together.</summary>
    internal static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> RestrictedTables = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
    {
        ["any_analysis"] =
        [
            .. QuantityTables, "peptidoforms", "peptidoforms_1pct", "peptidoform_ions", "precursors", "precursors_1pct", "protein_groups", "protein_groups_1pct",
            "protein_datasets", "protein_index", "peptide_index", "ptm_sites", "ptm_sites_by_chemistry",
        ],
        ["quantitation"] = QuantityTables,
        ["protein_statistics"] = ["quant_values", "differential_results", "age_effects", "age_effects_by_lifespan", "age_effect_meta", "organelle_age_summaries"],
        ["age_analysis"] = QuantityTables,
        ["occupancy"] = ["ptm_stoichiometry", "ptm_pairs", "trait_effects"],
        ["cysteine"] = ["ptm_sites", "ptm_sites_by_chemistry", "ptm_stoichiometry", "ptm_pairs", "trait_effects", "peptidoforms", "peptidoforms_1pct"],
    };

    /// <summary>The most reasons given for one use. An answer carries these every time, so past this it names the datasets and says where
    /// the reasons are.</summary>
    internal const int MostReasons = 3;

    /// <summary>One entry per use and reason, or one for the whole use when its reasons are many.</summary>
    internal static List<Dictionary<string, object?>> Shortened(List<Dictionary<string, object?>> ruled) =>
        ruled.GroupBy(r => (string)r["use"]!).SelectMany(use => use.Count() <= MostReasons ? use.ToList() :
        [
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["use"] = use.Key,
                ["reason"] = $"{use.Count()} different reasons: SELECT dataset_id, reason FROM {CatalogBuilder.RestrictionsTable} WHERE \"use\" = '{use.Key}'",
                ["datasets"] = use.SelectMany(r => ((System.Collections.IEnumerable)r["datasets"]!).Cast<string>()).Order(StringComparer.Ordinal).ToList(),
            },
        ]).ToList();

    /// <summary>Adds to a <c>sql</c> answer what the operator has ruled about the tables it read, and nothing when that is nothing.</summary>
    private void AddRulings(Dictionary<string, object?> output, List<Dictionary<string, object?>>? touched)
    {
        var read = (touched ?? []).Select(t => (string)t["table"]!).ToHashSet(StringComparer.Ordinal);

        var uses = RestrictedTables.Where(kv => kv.Value.Any(read.Contains)).Select(kv => kv.Key).ToList();
        if (uses.Count > 0 && Box.HasTable(CatalogBuilder.RestrictionsTable))
        {
            var ruled = Shortened(Box.Dicts($"SELECT \"use\", reason, list(dataset_id ORDER BY dataset_id) AS datasets FROM {CatalogBuilder.RestrictionsTable} "
                + $"WHERE \"use\" IN ({string.Join(", ", uses.Select(u => $"'{u}'"))}) GROUP BY ALL ORDER BY \"use\", reason"));
            if (ruled.Count > 0)
            {
                output["restricted_datasets"] = ruled;
                output["restricted_datasets_mean"] =
                    "The producer of these data rules each dataset listed unfit for the `use` beside it, and this query reads a table that such a use reads. "
                    + "Their rows were NOT left out of this answer. Leave them out of that use yourself. Where the `reason` gives terms for using them, "
                    + "keep to the terms and say so.";
            }
        }

        if (QuantityTables.Any(read.Contains) && Box.HasTable(CatalogBuilder.RunExclusionsTable))
        {
            var ruled = Box.Dicts($"SELECT dataset_id, reason, list(run_name ORDER BY run_name) AS runs FROM {CatalogBuilder.RunExclusionsTable} "
                + "GROUP BY ALL ORDER BY dataset_id, reason");
            if (ruled.Count > 0)
            {
                output["excluded_runs"] = ruled;
                output["excluded_runs_mean"] =
                    "The producer of these data excludes each run listed from analysis. Values measured in them were NOT left out of this answer: "
                    + "leave them out yourself.";
            }
        }
    }
}
