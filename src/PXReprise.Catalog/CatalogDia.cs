using DuckDB.NET.Data;
using PXReprise.Ingest.Sources;

namespace PXReprise.Catalog;

/// <summary>What the catalog serves of a DIA library search (catalog format 19): its 1% rows, its counts and its checks.</summary>
/// <remarks>A DIA search has no PSMs. Its evidence is the precursor, a peptidoform at one charge in one run, and its own 1% rule
/// (<c>datasets.confidence_rule = dia_q_value</c>) cuts a peptide at its peptide-level q-value (QuantProject DEF-DIA-PREC). Its
/// quantities are sums of MS2 fragment areas, never DDA's MS1 apexes, so they have a <c>quant_scale</c> of their own.</remarks>
public static partial class CatalogBuilder
{
    /// <summary>The view of a DIA search's target precursors at its 1% rule.</summary>
    public const string PrecursorsOnePercentView = "precursors_1pct";

    /// <summary>Whether <c>datasets</c> row <c>d</c> is a DIA library search, as its ingest recorded it.</summary>
    private const string IsDiaSql = $"d.confidence_rule = '{Dia.RuleName}'";

    /// <summary>The findings on a dataset with no protein groups to serve: its operator left them out, or its search wrote none.</summary>
    public static readonly IReadOnlyList<string> NoProteinGroupsCodes = [Dia.GroupsLeftOut, Dia.GroupsMissing];

    /// <summary>The datasets <see cref="NoProteinGroupsCodes"/> name. Their protein-group counts are NULL, because a 0 would say that no
    /// protein was found.</summary>
    private const string NoProteinGroupsSql = $"SELECT dataset_id FROM findings WHERE code IN ('{Dia.GroupsLeftOut}', '{Dia.GroupsMissing}')";

    /// <summary>The search writes only rows that pass both q-values, so the cut states the rule rather than making it. It leaves
    /// the contaminants out as <c>peptidoforms_1pct</c> does, and the decoys a MetaMorpheus after 1.1.16 lists (#3028, G178).</summary>
    private const string PrecursorsOnePercentRule =
        "SELECT * FROM precursors WHERE target_decoy = 'target' AND q_value_run <= {t} AND q_value_global <= {t}";

    /// <summary><c>peptidoforms_1pct</c>'s test for a DIA dataset: the peptide-level q-value. <c>best_q_value</c> is its lowest
    /// precursor q-value, which a peptide can pass and still fail at peptide level.</summary>
    private const string DiaPeptidoformRule = $"WHEN '{Dia.RuleName}' THEN coalesce(p.peptide_q_value <= {{t}}, false) ";

    /// <summary><c>dataset_overview.n_precursors_1pct</c>, a DIA dataset's count where a DDA one has PSMs. Python 0.32.0 read no
    /// DIA search, so a parity build writes no such column.</summary>
    internal static string PrecursorCountColumn => Bundle.SchemaContract.IsPython0320 ? "" : $@"CASE WHEN {IsDiaSql} THEN (SELECT count(DISTINCT pc.precursor_id) FROM {PrecursorsOnePercentView} pc
              WHERE pc.dataset_id = d.dataset_id) END AS n_precursors_1pct,
            ";

    private const string PrecursorsOnePercentDoc =
        "A DIA search's target precursors at its 1% rule: one row per run and precursor (a peptidoform at one charge), with the "
        + "run q-value and the global q-value both at or below 0.01. The search writes no row that fails, so this is `precursors` "
        + "without its contaminants, and without the decoys that a MetaMorpheus release after 1.1.16 can list. Empty for a DDA dataset, whose evidence is PSMs. A precursor is in as many rows as runs found "
        + "it, so count `DISTINCT precursor_id`. It can belong to a peptide that fails the search's peptide-level cut, so for "
        + "peptides read `peptidoforms_1pct`. The search quantifies precursors only: there is no peptide or protein-group quantity "
        + "for a DIA dataset. A precursor's quantity in a run is `quant_values` (`feature_type = 'precursor'`, `feature_id "
        + "= precursor_id`, on that run's assay): a sum of fragment areas, on `quant_scale` `dia_fragment_area`, never pooled with "
        + "a DDA intensity. A row with no quantity was identified and not measured, and `quantity_kind` says why where the search wrote "
        + "it. A precursor with no row in a run was not identified there. Neither is a quantity of 0.";

    /// <summary>What a NULL protein-group count means, for each description of one.</summary>
    internal const string NoProteinGroupsDoc =
        "NULL, never 0, where the dataset's protein groups are not included: a DIA dataset whose operator left them out, or whose search wrote "
        + "none (a `protein_groups_left_out` or `dia_protein_groups_missing` finding says which).";

    /// <summary>Whether a bundle was read from a DIA library search, from the sources it records.</summary>
    public static bool IsDiaBundle(BundleRef bundle) =>
        (SourcesPy.Get(bundle.Manifest, "sources") as IEnumerable<object?> ?? [])
            .OfType<IReadOnlyDictionary<string, object?>>()
            .Any(s => SourcesPy.Str(SourcesPy.Get(s, "role", "")) == "dia_precursors");

    /// <summary>A DIA dataset's own rules, re-run on what the catalog loaded, in both layouts: the folder layout reads its
    /// DIA files alone, so a corpus of DDA deposits costs nothing. A catalog with no DIA dataset has none of these rows.</summary>
    private static List<CatalogCheck> CheckDia(DuckDBConnection con)
    {
        if (Bundle.SchemaContract.IsPython0320) return [];
        var datasets = Query(con, $"SELECT dataset_id FROM datasets d WHERE d.acquisition = 'DIA' OR {IsDiaSql} ORDER BY 1")
            .Select(r => Quote((string)r[0]!)).ToList();
        if (datasets.Count == 0) return [];
        var these = $"IN ({string.Join(", ", datasets)})";
        var threshold = Bundle.PyFormat.FloatRepr(Identifications.ProducerThreshold);
        CatalogCheck Check(string name, string sql)
        {
            var (wrong, example) = CountAndExample(con, sql);
            return new CatalogCheck(name, "dia", wrong == 0, wrong, 0, wrong == 0 ? null : $"e.g. {PyStr(example)}");
        }
        return
        [
            Check("datasets: a DIA acquisition is read by the DIA rule, and no other is",
                $"SELECT count(*), min(d.dataset_id) FROM datasets d WHERE d.dataset_id {these} "
                + $"AND NOT coalesce(d.acquisition = 'DIA' AND {IsDiaSql}, false)"),
            Check("precursors: every DIA dataset has some",
                $"SELECT count(*), min(d.dataset_id) FROM datasets d WHERE d.dataset_id {these} "
                + "AND NOT EXISTS (SELECT 1 FROM precursors p WHERE p.dataset_id = d.dataset_id)"),
            Check($"precursors: run and global q-value at or below {threshold}",
                $"SELECT count(*), min(precursor_id) FROM precursors WHERE dataset_id {these} "
                + $"AND NOT coalesce(q_value_run <= {threshold} AND q_value_global <= {threshold}, false)"),
            Check("quant_values (precursor): quantified only in a run that identified it",
                "SELECT count(*), min(s.feature_id) FROM (SELECT q.dataset_id, q.feature_id, a.run_id FROM quant_values q "
                + "LEFT JOIN assays a ON a.dataset_id = q.dataset_id AND a.assay_id = q.assay_id "
                + $"WHERE q.feature_type = 'precursor' AND q.dataset_id {these}) s WHERE NOT EXISTS (SELECT 1 FROM precursors p "
                + "WHERE p.dataset_id = s.dataset_id AND p.precursor_id = s.feature_id AND p.run_id = s.run_id)"),
            // Two engine names can be one precursor in one run, and one of them may have no quantity: either may be the measured one.
            Check("quant_values (precursor): none where the search says it measured none",
                "SELECT count(*), min(s.feature_id) FROM (SELECT q.dataset_id, q.feature_id, a.run_id FROM quant_values q "
                + "JOIN assays a ON a.dataset_id = q.dataset_id AND a.assay_id = q.assay_id "
                + $"WHERE q.feature_type = 'precursor' AND q.dataset_id {these}) s JOIN (SELECT dataset_id, precursor_id, run_id FROM precursors "
                + $"WHERE dataset_id {these} GROUP BY ALL HAVING bool_and(quantity_kind IS NOT NULL AND quantity_kind <> '{Dia.MeasuredKind}')) p "
                + "ON p.dataset_id = s.dataset_id AND p.precursor_id = s.feature_id AND p.run_id = s.run_id"),
        ];
    }
}
