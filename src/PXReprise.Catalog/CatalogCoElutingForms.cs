using DuckDB.NET.Data;
using PXReprise.Bundle;
using PXReprise.Ingest;
using PXReprise.Ingest.Sources;

namespace PXReprise.Catalog;

/// <summary><c>dia_co_eluting_forms</c> and <c>precursors_1pct.co_elutes_with_unmodified</c> (catalog format 21; PXR-R101): the modified
/// precursors that a DIA search says are probably their unmodified form's signal.</summary>
/// <remarks>Read at build from the copy each bundle keeps (<see cref="CoElutingForms"/>), so it costs no bundle column and no schema version
/// (D32). It is a flag: no row leaves a table, a 1% view or a count because of it.</remarks>
public static partial class CatalogBuilder
{
    /// <summary>The derived table of each DIA search's <c>AllDiaCoElutingModifiedForms.tsv</c>.</summary>
    public const string CoElutingFormsTable = "dia_co_eluting_forms";

    /// <summary>The flag on <c>precursors_1pct</c>.</summary>
    public const string CoElutesColumn = "co_elutes_with_unmodified";

    private const string CoElutesDoc =
        "Whether the search says that this modified precursor, in this run, is probably its unmodified form's signal: the two elute together, the "
        + "unmodified form has MS1 signal of its own, and this one has none at its own mass. Most are deamidation. It is a warning, and the "
        + "row is still counted everywhere: leave it out yourself where that matters (`WHERE " + CoElutesColumn + " IS NOT TRUE`). NULL: not "
        + "assessed, because the search's MetaMorpheus (1.1.16 or older) does not look, or the dataset was ingested before datarepo kept the "
        + "answer. `false` in a run without MS1 also means that nothing could be flagged. The evidence is in `" + CoElutingFormsTable + "`.";

    /// <summary>The table's description, for <see cref="DerivedDocs"/>.</summary>
    internal static DerivedDoc CoElutingFormsDoc() => new(
        "One row per (run, precursor) of a DIA search that is a modified form and probably its unmodified form's signal, with the evidence, as "
        + "MetaMorpheus wrote it (`AllDiaCoElutingModifiedForms.tsv`, from 1.1.17). `precursors_1pct." + CoElutesColumn + "` is the same flag on the "
        + "precursor's own row, and says there whether a dataset was assessed: a dataset with no row here may have been, with nothing flagged. "
        + "Join `precursors` on `dataset_id`, `run_id`, `full_sequence` and `precursor_charge`. A flagged precursor stays in every table, view and count.",
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["run_id"] = "The run it was flagged in.",
            ["precursor_id"] = "The flagged precursor. NULL where the ingest stored none for it (a sequence that could not be read).",
            ["full_sequence"] = "The flagged precursor's sequence, in MetaMorpheus's own notation, as in `precursors.full_sequence`.",
            ["precursor_charge"] = "The flagged precursor's charge.",
            ["unmodified_full_sequence"] = "The form whose signal it probably is. It may have no row in `precursors`: it passes the run's q-value, and not always the global one.",
            ["unmodified_precursor_charge"] = "That form's charge.",
            ["apex_gap_min"] = "Minutes between the two elution peaks.",
            ["ms1_correlation"] = "How well the flagged form's own MS1 signal follows its fragments.",
            ["unmodified_ms1_correlation"] = "The same for the unmodified form.",
            ["ms1_mass_error_ppm"] = "The flagged form's MS1 mass error, in ppm.",
            ["ms1_mass_error_limit_ppm"] = "The mass error above which the search takes the form to have no signal at its own mass. NULL: no limit.",
        });

    /// <summary>Writes the table, even when empty, and adds the flag to <c>precursors_1pct</c>, in both layouts.</summary>
    /// <exception cref="CatalogException">A bundle records the file and does not hold it.</exception>
    private static void CreateCoElutingForms(DuckDBConnection con, IReadOnlyList<BundleRef> bundles)
    {
        Exec(con, $@"
        CREATE TABLE {CoElutingFormsTable} (
            dataset_id VARCHAR, bundle_id VARCHAR, run_id VARCHAR, precursor_id VARCHAR, full_sequence VARCHAR, precursor_charge BIGINT,
            unmodified_full_sequence VARCHAR, unmodified_precursor_charge BIGINT, apex_gap_min DOUBLE, ms1_correlation DOUBLE,
            unmodified_ms1_correlation DOUBLE, ms1_mass_error_ppm DOUBLE, ms1_mass_error_limit_ppm DOUBLE
        )
        ");
        var assessed = new List<string>();
        foreach (var bundle in bundles.OrderBy(b => b.DatasetId, SourcesPy.CodePointOrder))
        {
            var source = (SourcesPy.Get(bundle.Manifest, "sources") as IEnumerable<object?> ?? [])
                .OfType<IReadOnlyDictionary<string, object?>>()
                .FirstOrDefault(s => SourcesPy.Str(SourcesPy.Get(s, "role", "")) == CoElutingForms.Role);
            if (source is null) continue;
            var copy = System.IO.Path.Combine(bundle.Path, SourcesPy.Str(SourcesPy.Get(source, "bundle_path", "")));
            if (!File.Exists(copy))
                throw new CatalogException(
                    $"{bundle.DatasetId} bundle {bundle.BundleId} records {CoElutingForms.FileName} and does not hold it at {copy}. "
                    + "Run `datarepo verify` on it, and ingest it again.");
            assessed.Add(Quote(bundle.DatasetId));
            var dataset = Quote(bundle.DatasetId);
            var file = $"read_csv({Quote(AsPosix(copy))}, delim = '\t', header = true, all_varchar = true, quote = '', escape = '', "
                + $"skip = {File.ReadLines(copy).TakeWhile(l => l.StartsWith('#')).Count()})";
            // The file names a run as the search read it, perhaps recalibrated: the ingest's own map says which run that is.
            var runs = Query(con, $"SELECT run_id, file_name FROM runs WHERE dataset_id = {dataset}")
                .ToDictionary(r => System.IO.Path.GetFileNameWithoutExtension((string)r[1]!), r => (string)r[0]!, StringComparer.Ordinal);
            var names = new RunNameMap(runs.Keys.ToList());
            var named = Query(con, $"SELECT DISTINCT \"File Name\" FROM {file}").Select(r => (string)r[0]!)
                .Select(name => $"({Quote(name)}, {Quote(runs[Dia.RunStem(names, name)!])})").ToList();
            if (named.Count == 0) continue;
            Exec(con, $@"
            INSERT INTO {CoElutingFormsTable}
            SELECT {dataset}, {Quote(bundle.BundleId)}, n.run_id, p.precursor_id, f.""Full Sequence"", f.""Precursor Charge""::BIGINT,
                f.""Unmodified Full Sequence"", f.""Unmodified Precursor Charge""::BIGINT, f.""Apex Gap (min)""::DOUBLE, f.""Ms1 Correlation""::DOUBLE,
                f.""Unmodified Ms1 Correlation""::DOUBLE, f.""Ms1 Mass Error (ppm)""::DOUBLE, f.""Ms1 Mass Error Limit (ppm)""::DOUBLE
            FROM {file} f
            JOIN (VALUES {string.Join(", ", named)}) n(name, run_id) ON n.name = f.""File Name""
            LEFT JOIN precursors p ON p.dataset_id = {dataset} AND p.run_id = n.run_id AND p.full_sequence = f.""Full Sequence""
                AND p.precursor_charge = f.""Precursor Charge""::BIGINT
            ORDER BY ALL
            ");
        }
        var threshold = PyFormat.FloatRepr(Identifications.ProducerThreshold);
        Exec(con, $@"
        CREATE OR REPLACE VIEW {PrecursorsOnePercentView} AS
        SELECT p.*, CASE WHEN {(assessed.Count == 0 ? "false" : $"p.dataset_id IN ({string.Join(", ", assessed)})")} THEN EXISTS (
            SELECT 1 FROM {CoElutingFormsTable} f WHERE f.dataset_id = p.dataset_id AND f.run_id = p.run_id
            AND f.full_sequence = p.full_sequence AND f.precursor_charge = p.precursor_charge) END AS {CoElutesColumn}
        FROM ({PrecursorsOnePercentRule.Replace("{t}", threshold)}) p
        ");
    }
}
