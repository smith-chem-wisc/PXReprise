using DuckDB.NET.Data;
using PXReprise.Bundle;
using PXReprise.Ingest;
using PXReprise.Ingest.Sources;

namespace PXReprise.Catalog;

/// <summary>The 1% counts and the ID rate of a search that counts by its own identification filter (MetaMorpheus 1.1.15 or
/// later), filed in the catalog's <c>metrics</c> under v2 of their definitions (PXR-R84, our 167).</summary>
/// <remarks>The ingest leaves them out, because v1 of those definitions does not describe them, so without this the newest
/// searches would be the ones with no counts. They are read at build from the copies of results.txt and provenance.json
/// that each bundle keeps, so nothing is re-ingested, and the counts have one path into the catalog.</remarks>
public static partial class CatalogBuilder
{
    /// <summary>The bundle tables the build adds to. Both are small, and both layouts copy them: a view over the store's
    /// files can take no row and no column.</summary>
    private static readonly IReadOnlySet<string> FilterCountTables = new HashSet<string>(StringComparer.Ordinal) { "metrics", "definitions" };

    /// <summary>The column the build adds to <c>metrics</c>: which version of its definition a number follows.</summary>
    public const string DefinitionVersionColumn = "definition_version";

    internal const string DefinitionVersionDoc =
        "Which version of `definition_id` the number follows, added by `datarepo build`. A search by MetaMorpheus 1.1.15 or "
        + "later counts by its own identification filter (`dataset_overview.confidence_rule`), so its PSM, peptide and "
        + "protein-group counts and its ID rate are v2 and an earlier search's are v1. Compare them only under one version "
        + "and one filter. describe('<definition_id>') gives each version's text.";

    /// <summary>One number the build files for a dataset.</summary>
    private sealed record FilterCount(string Name, double Value, Def Definition, string Source);

    /// <summary>Files every bundle's filter counts and their definitions' texts, and the text of its layout's definition, leaves out the contaminant shares nobody
    /// computed and the warnings about empty channels, and gives each <c>metrics</c> row the version its bundle's
    /// <c>definitions</c> names.</summary>
    /// <returns>How many rows were added (below 0: left out), by bundle and table, for the check that a copied table holds its
    /// bundle's rows.</returns>
    private static Dictionary<(string BundleId, string Table), long> AddFilterCounts(DuckDBConnection con, IReadOnlyList<BundleRef> bundles)
    {
        var added = new Dictionary<(string, string), long>();
        if (SchemaContract.IsPython0320) return added;
        var datasets = Query(con, "SELECT bundle_id, search_engine_version, quant_method FROM datasets")
            .ToDictionary(x => (string)x[0]!, x => (Release: x[1] as string, Quantified: x[2] as string), StringComparer.Ordinal);
        foreach (var r in bundles)
        {
            var (release, quantified) = datasets.GetValueOrDefault(r.BundleId);
            var counts = FilterCounts(r, release);
            // A layout definition says what a comparison may be used for. No stored number cites it, so no bundle carries it (LAYOUTDEF-1).
            var layout = quantified switch { "isobaric" => Definitions.TmtLayout, "label_free" => Definitions.RunLayout, _ => null };
            if (layout is not null) Define(r, layout);
            foreach (var c in counts)
            {
                Exec(con, "INSERT INTO metrics (dataset_id, bundle_id, scope, scope_id, name, value, definition_id, source) VALUES (?, ?, 'dataset', ?, ?, ?, ?, ?)",
                    r.DatasetId, r.BundleId, r.DatasetId, c.Name, c.Value, c.Definition.DefinitionId, c.Source);
                Define(r, c.Definition);
            }
            added[(r.BundleId, "metrics")] = counts.Count;
            added[(r.BundleId, "definitions")] = counts.Count + (layout is null ? 0 : 1);
        }
        // An ingest before cs-1.7.0 stored a contaminant intensity share of 0 where the search recorded no file's share. That 0 is
        // a number nobody computed, and it reads as "no contamination".
        const string uncomputed = "scope = 'dataset' AND value = 0 AND name IN ('contamination_intensity_share_median', "
            + "'contamination_intensity_share_min', 'contamination_intensity_share_max') AND bundle_id NOT IN "
            + "(SELECT bundle_id FROM metrics WHERE scope = 'run' AND name = 'contamination_intensity_share')";
        LeaveOut("metrics", uncomputed);
        LeaveOut("findings", OnlyEmptyChannelsSql("findings"));
        Exec(con, $"ALTER TABLE metrics ADD COLUMN {DefinitionVersionColumn} VARCHAR");
        Exec(con, $"UPDATE metrics SET {DefinitionVersionColumn} = d.version FROM definitions d WHERE d.bundle_id = metrics.bundle_id AND d.definition_id = metrics.definition_id");
        return added;

        void Define(BundleRef r, Def d) =>
            Exec(con, "INSERT INTO definitions (dataset_id, bundle_id, definition_id, version, owner_project, text, url) VALUES (?, ?, ?, ?, ?, ?, ?)",
                r.DatasetId, r.BundleId, d.DefinitionId, d.Version, d.OwnerProject, d.Text, d.Url);

        void LeaveOut(string table, string condition)
        {
            foreach (var row in Query(con, $"SELECT bundle_id, count(*) FROM {table} WHERE {condition} GROUP BY 1"))
                added[((string)row[0]!, table)] = added.GetValueOrDefault(((string)row[0]!, table)) - PyInt(row[1]!);
            Exec(con, $"DELETE FROM {table} WHERE {condition}");
        }
    }

    /// <summary>What one bundle's stored sources give: nothing when the search counted by the q-value and the notch together
    /// (every MetaMorpheus up to 1.1.14, whose counts the ingest files), and nothing for a DIA search, which has no PSMs.</summary>
    /// <remarks>The test is the ingest's own for leaving the counts out, so a dataset never has two. Only PXReprise's
    /// definitions: every search by 1.1.15 or later is its own.</remarks>
    /// <param name="release">The MetaMorpheus release that searched it, as <c>datasets.search_engine_version</c> has it.</param>
    private static List<FilterCount> FilterCounts(BundleRef r, string? release)
    {
        var resultsTxt = System.IO.Path.Combine(r.Path, BundleWriter.SourcesDir, "results.txt");
        var record = System.IO.Path.Combine(r.Path, BundleWriter.SourcesDir, "provenance_04_search.json");
        if (IsDiaBundle(r) || !File.Exists(resultsTxt) || !File.Exists(record)) return [];
        var results = PXReprise.Ingest.Readers.ReadResultsTxtAndFilter(resultsTxt, out ResultsTxtFilter read);
        if (Identifications.FilterOf(read.Named, release, read.FdrEngineLineNamesFilter) == ProducerFilter.QValueAndNotch) return [];
        var provenance = ReadJsonObject(record);
        if (Provenance.DefinitionsNamespace(provenance) != "pxreprise") return [];

        var counts = new List<FilterCount>();
        var printed = results.GetValueOrDefault("") ?? [];
        foreach (var (key, name, line, definition) in new[]
                 {
                     ("psms", "psms_1pct", $"All target PSMs with {read.Named} <= 0.01", Definitions.PxrPsm1pctV2),
                     ("peptides", "peptides", $"All target peptides with {read.Named} <= 0.01", Definitions.PxrPeptideCount1pctV2),
                     ("protein_groups", "protein_groups", $"All target protein groups with {read.Named} <= 0.01 (1% FDR)", Definitions.PxrProteinGroupCount1pctV2),
                 })
            if (printed.TryGetValue(key, out var n)) counts.Add(new FilterCount(name, n, definition, $"results.txt: {line}"));
        if (SourcesPy.Get(provenance, "id_rate") is IReadOnlyDictionary<string, object?> idRate && Number(SourcesPy.Get(idRate, "rate_filter")) is { } rate)
            counts.Add(new FilterCount("id_rate", rate, Definitions.PxrIdRateV2, $"provenance.json id_rate.rate_filter ({read.Named})"));
        return counts;
    }
}
