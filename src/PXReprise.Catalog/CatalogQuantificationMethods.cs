using DuckDB.NET.Data;
using PXReprise.Bundle;
using PXReprise.Ingest.Sources;

namespace PXReprise.Catalog;

/// <summary><c>quantification_methods</c> (catalog format 19): each search's own account of how it made its quantities,
/// served as the search wrote it (QuantProject 134, DATAREPO-M1).</summary>
/// <remarks>Read at build from the copy each bundle keeps (<see cref="QuantificationMethods"/>), so it costs no column in any
/// bundle table and no re-ingest (D32). The sha256 is the one the bundle recorded; the build does not hash the copy again
/// (D61), and <c>datarepo verify</c> does.</remarks>
public static partial class CatalogBuilder
{
    /// <summary>The derived table of each search's <c>QuantificationMethods.md</c>.</summary>
    public const string QuantificationMethodsTable = "quantification_methods";

    /// <summary>What a reader of quantities is told about the table, in a <c>sql</c> answer that reads <c>quant_values</c> and in
    /// <c>describe</c> of it, whenever the table has a row.</summary>
    public const string QuantificationMethodsMean =
        "How a dataset's search made these quantities is in `" + QuantificationMethodsTable + "`: the search's own "
        + "QuantificationMethods.md, as it wrote it, one row per dataset (`SELECT text FROM " + QuantificationMethodsTable
        + " WHERE dataset_id = '...'`). Read it before comparing quantities across datasets. A dataset with no row has no such file.";

    private const string QuantificationMethodsDescription =
        "One row per dataset whose search wrote QuantificationMethods.md: how that search made its quantities, in MetaMorpheus's "
        + "own words, written from the settings the search used, with references. For label-free it covers the samples, how an "
        + "intensity is read, match-between-runs, normalization, how protein values are made and missing values; for TMT, the "
        + "design and how reporter intensities are read. A search that was asked to quantify and could not writes one that says "
        + "why. Served as written, from the bundle's copy (`catalog_bundles.path` + `/sources/QuantificationMethods.md`): datarepo "
        + "reads nothing out of it. A dataset with no row has no such file: its search was made by a MetaMorpheus release that "
        + "writes none (every release up to 1.1.16), or was not asked to quantify. Join on `dataset_id`. The statistics have "
        + "their own text: `differential_files` with `role = 'report'`.";

    /// <summary>The table's description, for <see cref="DerivedDocs"/> (a method, so no field initializer of another part of this
    /// class can read it before it is set).</summary>
    internal static DerivedDoc QuantificationMethodsDoc() => new(QuantificationMethodsDescription,
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["text"] = "The file's text, exactly as the search wrote it (Markdown).",
            ["sha256"] = "The file's sha256, as the bundle recorded it at ingest. `datarepo verify` hashes the bundle's copy again.",
        });

    /// <summary>The rows: one per bundle that keeps the file, in dataset order.</summary>
    /// <exception cref="CatalogException">A bundle records the file and does not hold it.</exception>
    internal static List<(string DatasetId, string BundleId, string Text, string Sha256)> QuantificationMethodsRows(IReadOnlyList<BundleRef> bundles)
    {
        var rows = new List<(string, string, string, string)>();
        foreach (var bundle in bundles.OrderBy(b => b.DatasetId, SourcesPy.CodePointOrder))
        {
            var source = (SourcesPy.Get(bundle.Manifest, "sources") as IEnumerable<object?> ?? [])
                .OfType<IReadOnlyDictionary<string, object?>>()
                .FirstOrDefault(s => SourcesPy.Str(SourcesPy.Get(s, "role", "")) == QuantificationMethods.Role);
            if (source is null) continue;
            var copy = System.IO.Path.Combine(bundle.Path, SourcesPy.Str(SourcesPy.Get(source, "bundle_path", "")));
            if (!File.Exists(copy))
                throw new CatalogException(
                    $"{bundle.DatasetId} bundle {bundle.BundleId} records {QuantificationMethods.FileName} and does not hold it at {copy}. "
                    + "Run `datarepo verify` on it, and ingest it again.");
            rows.Add((bundle.DatasetId, bundle.BundleId, File.ReadAllText(copy), SourcesPy.Str(SourcesPy.Get(source, "sha256", ""))));
        }
        return rows;
    }

    /// <summary>Writes <c>quantification_methods</c>, even when empty, so a query against it never fails on a catalog of the current rules.</summary>
    private static void CreateQuantificationMethods(DuckDBConnection con, IReadOnlyList<BundleRef> bundles)
    {
        Exec(con, $@"
        CREATE TABLE ""{QuantificationMethodsTable}"" (
            dataset_id VARCHAR, bundle_id VARCHAR, text VARCHAR, sha256 VARCHAR
        )
        ");
        foreach (var (datasetId, bundleId, text, sha256) in QuantificationMethodsRows(bundles))
            Exec(con, $"INSERT INTO \"{QuantificationMethodsTable}\" VALUES (?, ?, ?, ?)", datasetId, bundleId, text, sha256);
    }
}
