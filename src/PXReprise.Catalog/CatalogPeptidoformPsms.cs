using PXReprise.Bundle;
using PXReprise.Ingest.Sources;
using DuckDB.NET.Data;

namespace PXReprise.Catalog;

/// <summary><c>peptidoforms_1pct.n_psms_1pct</c> (catalog format 20; aging REQ-DATAREPO-9): how many of a peptidoform's spectra pass
/// the search's own 1% rule.</summary>
/// <remarks>
/// <para><c>peptidoforms.n_psms</c> counts every spectrum the search assigned to the form, and the 1% view filters the peptide, not its
/// spectra. So a count under a view named "1%" held spectra that fail 1%: on aging's 315 served datasets (2026-12-23) it summed to more than
/// <c>dataset_overview.n_psms_1pct</c> in 238, 158 million against about 133 million that pass.</para>
/// <para><b>The rule is the one <c>dataset_overview.n_psms_1pct</c> was counted by</b> (<see cref="Identifications.PsmPassesSql"/>), so a
/// dataset's sum can never exceed it, and <see cref="PeptidoformPsmCheck"/> holds a build to that. 0 is a real answer: the peptide passed on
/// its own q-value and no spectrum of it did (over 1,300 forms on the same store). NULL means there are no spectra to count: a DIA search.</para>
/// <para>The PSMs stay in the bundles, so the count is made at build. A folder catalog keeps each deposit's accepted rows, count
/// included, in its derived directory and the view reads those files; a one-file catalog holds the same rows as a table.</para>
/// </remarks>
public static partial class CatalogBuilder
{
    /// <summary>The accepted view that carries the count.</summary>
    private const string PeptidoformsOnePercentView = "peptidoforms_1pct";

    /// <summary>What <c>n_psms</c> means in the 1% view, where the schema's text is not enough.</summary>
    internal const string EverySpectrumDoc =
        "Every spectrum the search assigned to this peptidoform, **those that fail 1% included**: the view filters the peptide, "
        + "not its spectra. For the number that pass, use `n_psms_1pct`. NULL in a DIA dataset.";

    /// <summary>Whether one PSM passes its dataset's rule (<c>d.confidence_rule</c>), as <c>n_psms_1pct</c> counted it. A search on the
    /// q-value and notch rule leaves out a match whose notch did not resolve; no other rule does. A dataset with no recorded rule has no
    /// row in <see cref="PeptidoformsOnePercentView"/> to count for.</summary>
    private static readonly string PsmRule =
        "s.target_decoy = 'target' AND CASE d.confidence_rule "
        + string.Concat(Identifications.RuleValues.Select(r => $"WHEN '{r}' THEN {Identifications.PassesRuleSql(r, "s.", "{t}")} "
            + (r == Identifications.RuleQValueAndNotch ? "AND NOT coalesce(s.notch_ambiguous, false) " : "")))
        + "ELSE false END";

    /// <summary>The 1% view's rows (<paramref name="accepted"/>) with the count beside <c>n_psms</c>, over tables <c>datasets</c> and
    /// <c>psms</c>.</summary>
    internal static string PeptidoformsWithPsmsSelect(string accepted) =>
        $@"SELECT p.*, CASE WHEN h.dataset_id IS NOT NULL THEN coalesce(c.n, 0) END AS n_psms_1pct
        FROM ({accepted}) p
        LEFT JOIN (SELECT DISTINCT dataset_id FROM psms) h ON h.dataset_id = p.dataset_id
        LEFT JOIN (
            SELECT s.dataset_id, s.peptidoform, count(*) AS n
            FROM psms s JOIN datasets d ON d.dataset_id = s.dataset_id
            WHERE {PsmRule}
            GROUP BY s.dataset_id, s.peptidoform
        ) c ON c.dataset_id = p.dataset_id AND c.peptidoform = p.peptidoform"
        .Replace("{t}", PyFormat.FloatRepr(Identifications.ProducerThreshold));

    /// <summary>One deposit's accepted peptidoforms with their counts, for its derived directory.</summary>
    private static string DepositPeptidoformsSelect => PeptidoformsWithPsmsSelect($"SELECT * FROM {PeptidoformsOnePercentView}");

    /// <summary>Puts the count on a one-file catalog's accepted rows, which it then holds as a table, as it holds every bundle table. The
    /// PSMs are read from each bundle, one at a time: they are not in the catalog.</summary>
    private static void AddPeptidoformPsms(DuckDBConnection con, IReadOnlyList<BundleRef> bundles)
    {
        const string staged = "peptidoforms_with_psms";
        Exec(con, $"CREATE TABLE {staged} AS SELECT *, CAST(NULL AS BIGINT) AS n_psms_1pct FROM {PeptidoformsOnePercentView} WHERE false");
        foreach (var r in bundles)
        {
            var psms = r.TablePath("psms") is { } path
                ? SelectFromParquet(r, "psms", path)
                : "SELECT NULL::VARCHAR AS dataset_id, NULL::VARCHAR AS peptidoform, NULL::VARCHAR AS target_decoy, NULL::DOUBLE AS q_value, "
                  + "NULL::DOUBLE AS q_value_notch, NULL::DOUBLE AS pep_q_value, NULL::BOOLEAN AS notch_ambiguous WHERE false";
            Exec(con, $"INSERT INTO {staged} WITH psms AS ({psms}) "
                + PeptidoformsWithPsmsSelect($"SELECT * FROM {PeptidoformsOnePercentView} WHERE dataset_id = {Quote(r.DatasetId)}"));
        }
        Exec(con, $"DROP VIEW {PeptidoformsOnePercentView}");
        Exec(con, $"ALTER TABLE {staged} RENAME TO {PeptidoformsOnePercentView}");
    }

    /// <summary>No dataset's peptidoforms hold more passing spectra than the dataset does.</summary>
    internal static List<CatalogCheck> PeptidoformPsmCheck(DuckDBConnection con)
    {
        if (SchemaContract.IsPython0320) return [];
        var over = Query(con, $@"SELECT o.dataset_id, sum(p.n_psms_1pct)::BIGINT, any_value(o.n_psms_1pct) FROM {PeptidoformsOnePercentView} p
            JOIN dataset_overview o ON o.dataset_id = p.dataset_id GROUP BY o.dataset_id
            HAVING sum(p.n_psms_1pct) > any_value(o.n_psms_1pct) ORDER BY o.dataset_id");
        return
        [
            new CatalogCheck("peptidoform_psms", "derived", over.Count == 0, over.Count, 0,
                over.Count == 0
                    ? $"no dataset's {PeptidoformsOnePercentView}.n_psms_1pct sums to more than its dataset_overview.n_psms_1pct"
                    : "more passing spectra under peptidoforms than in the dataset: "
                      + string.Join(", ", over.Take(5).Select(r => $"{r[0]} ({r[1]} against {r[2]})"))),
        ];
    }
}
