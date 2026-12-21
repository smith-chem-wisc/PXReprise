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

    /// <summary>The rows whose p-values the method's owner has measured to be too small: mzLib's peptide model in any
    /// quantification (DATAREPO-108, 2026-12-08), and every TMT row made before `diff-1.2` (REQ-QP-15; mzLib #1648).
    /// Named by version, so that a version with the model put right is not accused of it. A row of these versions stays as it is until its statistics are run again, so none is ever taken off the list.</summary>
    private const string SmallPValues = "p_value IS NOT NULL AND ((model_used LIKE 'peptide_mixed_model%' "
        + "AND method_version IN ('diff-1.0', 'diff-1.1', 'diff-1.2')) "
        + "OR (quant_style = 'tmt' AND method_version IN ('diff-1.0', 'diff-1.1')))";

    internal const string SmallPValuesMean =
        "Where `model_used` starts with `peptide_mixed_model`, and in every `tmt` row whose `method_version` is `diff-1.0` or "
        + "`diff-1.1`, the p-values are too small, and so are `p_adjusted`, `se` and the confidence interval. "
        + "Do not quote them, rank by them or count the significant rows. Tested on label-free samples that do not differ, the peptide model gave "
        + "p < 0.05 to 10.6% of proteins and p < 0.01 to 5.1%, where 5% and 1% are right (QuantProject, 2026-12-08); it finds differences too "
        + "easily in TMT as well. The size of a change (`log2_effect`) is not in question, and label-free rows whose `model_used` is `moderated_t` passed the same test.";

    private bool? _holdsSmallPValues;

    /// <summary>Whether this catalog serves any of those rows.</summary>
    private bool HoldsSmallPValues => _holdsSmallPValues ??= Box.HasTable(CatalogBuilder.DifferentialResultsTable)
        && Box.Dicts($"SELECT 1 AS found FROM {CatalogBuilder.DifferentialResultsTable} WHERE {SmallPValues} LIMIT 1").Count > 0;

    internal const string DoubtfulPairsMean =
        "Many pairs in `ptm_pairs` hold a modification of a kind that is often a wrong identification (the flag `doubtful_modification`; "
        + "`max_share_right` says how many of that kind can be right, at most). They are kept so that they can be seen. Lead with the pairs that have "
        + "no such flag (`max_share_right IS NULL`), give the count of all pairs second, and say so when a pair you quote has it. The share belongs to the "
        + "kind of modification, not to one pair. Rows whose `definition_id` is `ptmQtl:DEF-PTM-PAIR v3` or earlier were never checked for it.";

    private bool? _holdsLabelledPairs;

    /// <summary>Whether this catalog serves any pair, in a table that can carry the label (schema 0.0.19 on).</summary>
    private bool HoldsLabelledPairs => _holdsLabelledPairs ??= Box.HasTable("ptm_pairs") && ColumnTypes("ptm_pairs").ContainsKey("max_share_right")
        && Box.Dicts("SELECT 1 AS found FROM ptm_pairs LIMIT 1").Count > 0;

    private bool? _holdsQuantificationMethods;

    /// <summary>Whether this catalog serves any search's <c>QuantificationMethods.md</c>: a catalog of format 19 or later, with a row.
    /// A catalog with none says nothing about it, so a reader is never sent to an empty table.</summary>
    internal bool HoldsQuantificationMethods => _holdsQuantificationMethods ??= Box.HasTable(CatalogBuilder.QuantificationMethodsTable)
        && Box.Dicts($"SELECT 1 AS found FROM {CatalogBuilder.QuantificationMethodsTable} LIMIT 1").Count > 0;

    /// <summary>Adds to a <c>sql</c> answer what the operator has ruled about the tables it read, and what is known to be wrong with
    /// the numbers in them; nothing when that is nothing.</summary>
    private void AddRulings(Dictionary<string, object?> output, List<Dictionary<string, object?>>? touched)
    {
        var read = (touched ?? []).Select(t => (string)t["table"]!).ToHashSet(StringComparer.Ordinal);
        if (read.Contains(CatalogBuilder.DifferentialResultsTable) && HoldsSmallPValues) output["p_values_too_small"] = SmallPValuesMean;
        if (read.Contains("ptm_pairs") && HoldsLabelledPairs) output["doubtful_modifications"] = DoubtfulPairsMean;
        // How the quantities were made (DATAREPO-M1): named where they are read, as the rulings are (D19).
        if (read.Contains("quant_values") && HoldsQuantificationMethods) output[CatalogBuilder.QuantificationMethodsTable] = CatalogBuilder.QuantificationMethodsMean;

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
