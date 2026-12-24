using System.Security.Cryptography;
using System.Text;
using DuckDB.NET.Data;
using PXReprise.Bundle;
using PXReprise.Ingest;
using PXReprise.Ingest.Sources;

namespace PXReprise.Catalog;

/// <summary><c>dataset_checks</c>, <c>dataset_fitness</c> and <c>dataset_overview.checks</c> (catalog format 22; aging REQ-DATAREPO-8): what
/// was asked of every dataset, and the answer, with <c>not_checked</c> written wherever nobody gave one.</summary>
/// <remarks>A list of faults fails open: a dataset nobody looked at reads like one that passed. So the build crosses every dataset with
/// every registered check and fills the gaps itself. A result belongs to the bundle it was made on: after a re-search it describes other
/// data, and the dataset falls back to <c>not_checked</c>. Nothing here restricts a dataset or stops a build.</remarks>
public static partial class CatalogBuilder
{
    /// <summary>One row per result, and one per gap.</summary>
    public const string DatasetChecksTable = DatasetChecks.Table;

    /// <summary>One row per dataset and check: the worst of its results.</summary>
    public const string DatasetFitnessView = "dataset_fitness";

    /// <summary>Who <c>made_by</c> names on a row the build wrote.</summary>
    internal const string FilledByBuild = "datarepo build";

    private const string StateDoc = "`fail`; `caution` (usable only as the sentence says); `not_checked` (nobody has judged it: NOT approval); `pass`; or "
        + "`not_applicable` (the question makes no sense for this dataset).";

    internal static DerivedDoc DatasetChecksDoc() => new(
        "One row per result of a check, for a whole dataset or for one comparison in one tissue, and one row for each dataset and check with no "
        + "result (`not_checked`). The checks are the operator's own, registered in the manifest `datarepo build` was given; each `definition_id` says how one is "
        + "judged. A result made on an earlier bundle of a dataset is not served: the dataset reads `not_checked` until it is judged again. "
        + "A `pass` answers its own `question` and no other. `dataset_fitness` has one row per dataset and check. Empty when the manifest registers no check.",
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["check_name"] = "The check.",
            ["question"] = "What it asks of a dataset.",
            ["state"] = StateDoc,
            ["comparison"] = "What was compared, where the result is for one comparison. NULL: the whole dataset.",
            ["tissue"] = "The tissue it was judged in. NULL: not one tissue.",
            ["method"] = "How it was judged, where one check has several ways.",
            ["n_samples"] = "Samples judged.",
            ["value"] = "The number measured: `measures` says what it is.",
            ["threshold"] = "The line `value` was held against.",
            ["measures"] = "What `value` is.",
            ["definition_id"] = "The definition the check follows; its text is in `definitions` when a dataset there carries it.",
            ["definition_version"] = "That definition's version.",
            ["sentence"] = "The result in one sentence.",
            ["made_by"] = "Who made the result: a program, or a person. `" + FilledByBuild + "`: a gap the build filled.",
            ["needed_for"] = "The uses that need this check's answer, as `dataset_restrictions.use` names them.",
        });

    internal static DerivedDoc DatasetFitnessDoc() => new(
        "One row per dataset and registered check: the WORST of its results in `dataset_checks`, from `fail` down to `not_applicable`. Every dataset has "
        + "a row for every check, so none is silent. Read it before using a dataset for a use in `needed_for`.",
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["check_name"] = "The check.",
            ["question"] = "What it asks of a dataset.",
            ["state"] = StateDoc,
            ["n_results"] = "Rows in `dataset_checks` for this dataset and check.",
            ["n_in_state"] = "How many of them are in `state`. Fewer than `n_results`: other comparisons or tissues came out better.",
            ["comparisons"] = "The comparisons in that state, each with its tissue. Empty when the result is for the whole dataset.",
            ["sentences"] = "What those results say.",
            ["needed_for"] = "The uses that need this check's answer.",
        });

    /// <summary>The worst state per dataset and check, by <see cref="DatasetChecks.States"/>' order.</summary>
    private static string DatasetFitnessBody()
    {
        var rank = $"list_position([{string.Join(", ", DatasetChecks.States.Select(Quote))}], state)";
        return "SELECT dataset_id, bundle_id, check_name, any_value(question) AS question, any_value(state) AS state, any_value(n_all) AS n_results, "
            + "count(*) AS n_in_state, coalesce(list(DISTINCT concat_ws(', ', comparison, tissue) ORDER BY concat_ws(', ', comparison, tissue)) "
            + "FILTER (WHERE comparison IS NOT NULL OR tissue IS NOT NULL), []) AS comparisons, "
            + "list(DISTINCT sentence ORDER BY sentence) AS sentences, any_value(needed_for) AS needed_for "
            + $"FROM (SELECT *, {rank} AS rank, min({rank}) OVER (PARTITION BY dataset_id, check_name) AS worst, "
            + $"count(*) OVER (PARTITION BY dataset_id, check_name) AS n_all FROM {DatasetChecksTable}) WHERE rank = worst GROUP BY dataset_id, bundle_id, check_name";
    }

    /// <summary>What the catalog id takes from the checks: the registered questions, and the file's own bytes. Nothing when none is registered.</summary>
    private static string? DatasetChecksIdentity(DatasetChecks? checks)
    {
        if (checks is null) return null;
        var kinds = checks.Kinds.Select(k => (object?)new List<object?> { k.Name, k.Question, k.Measures, k.AppliesTo, k.Uses.Cast<object?>().ToList() }).ToList();
        var text = PyFormat.Json(kinds, ensureAscii: true) + "\n" + checks.Sha256;
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    /// <summary>Writes the table, even when no check is registered: the view reads it.</summary>
    private static void CreateDatasetChecksTable(DuckDBConnection con)
    {
        Exec(con, $@"
        CREATE TABLE {DatasetChecksTable} (
            dataset_id VARCHAR, bundle_id VARCHAR, check_name VARCHAR, question VARCHAR, state VARCHAR, comparison VARCHAR, tissue VARCHAR,
            method VARCHAR, n_samples BIGINT, value DOUBLE, threshold DOUBLE, measures VARCHAR, definition_id VARCHAR, definition_version VARCHAR,
            sentence VARCHAR, made_by VARCHAR, needed_for VARCHAR[]
        )
        ");
        Exec(con, "ALTER TABLE dataset_overview ADD COLUMN checks VARCHAR[]");
    }

    /// <summary>Fills the table and its gaps, and each dataset's states on <c>dataset_overview</c>; returns what to say about the gaps.</summary>
    private static CatalogCheck[] LoadDatasetChecks(DuckDBConnection con, IReadOnlyList<BundleRef> bundles, DatasetChecks? checks)
    {
        if (checks is null) return [];

        var given = checks.Rows.ToLookup(r => (r.DatasetId, r.Check));
        var quant = Query(con, "SELECT dataset_id, quant_method FROM datasets").ToDictionary(r => (string)r[0]!, r => r[1] as string, StringComparer.Ordinal);
        int asked = 0, answered = 0, stale = 0;
        using (var insert = con.CreateCommand())
        {
            insert.CommandText = $"INSERT INTO {DatasetChecksTable} VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, string_split(nullif(?, ''), ','))";
            foreach (var bundle in bundles.OrderBy(b => b.DatasetId, SourcesPy.CodePointOrder))
                foreach (var kind in checks.Kinds)
                {
                    var rows = given[(bundle.DatasetId, kind.Name)].ToList();
                    var current = rows.Where(r => r.BundleId == bundle.BundleId).ToList();
                    if (current.Count == 0)
                    {
                        var applies = kind.AppliesTo is null || kind.AppliesTo == quant[bundle.DatasetId];
                        if (applies && rows.Count > 0) stale++;
                        current =
                        [
                            new DatasetCheckRow(bundle.DatasetId, bundle.BundleId, kind.Name, applies ? "not_checked" : "not_applicable", null, null, null, null, null, null,
                                null, null,
                                !applies ? $"This check is for {kind.AppliesTo} datasets."
                                : rows.Count > 0 ? "It was judged on an earlier version of this dataset's results, not on the one served here."
                                : "Nobody has judged this dataset for it.",
                                FilledByBuild),
                        ];
                        if (applies) asked++;
                    }
                    else
                    {
                        asked++;
                        answered++;
                    }
                    foreach (var r in current)
                    {
                        insert.Parameters.Clear();
                        foreach (var v in new object?[]
                        {
                            r.DatasetId, r.BundleId, r.Check, kind.Question, r.State, r.Comparison, r.Tissue, r.Method, r.NSamples, r.Value, r.Threshold, kind.Measures,
                            r.DefinitionId, r.DefinitionVersion, r.Sentence, r.MadeBy, string.Join(',', kind.Uses),
                        })
                            insert.Parameters.Add(new DuckDBParameter(v ?? DBNull.Value));
                        insert.ExecuteNonQuery();
                    }
                }
        }
        Exec(con, $@"
        UPDATE dataset_overview o SET checks = (
            SELECT list(f.check_name || ': ' || f.state ORDER BY f.check_name) FROM {DatasetFitnessView} f WHERE f.dataset_id = o.dataset_id)
        ");
        var held = bundles.Select(b => b.DatasetId).ToHashSet(StringComparer.Ordinal);
        var elsewhere = checks.Rows.Select(r => r.DatasetId).Where(d => !held.Contains(d)).Distinct(StringComparer.Ordinal).Order(SourcesPy.CodePointOrder).ToList();
        var said = new List<string>();
        if (asked > answered) said.Add($"{asked - answered} read not_checked, {stale} of them because the result given is for another bundle of the dataset");
        if (elsewhere.Count > 0)
            said.Add($"results are given for {elsewhere.Count} dataset(s) this catalog does not hold: {string.Join(", ", elsewhere.Take(5))}{(elsewhere.Count > 5 ? ", ..." : "")}");
        return [new CatalogCheck($"{DatasetChecksTable} (dataset and check pairs with a result)", "manifest", true, answered, asked, said.Count == 0 ? null : string.Join("; ", said))];
    }
}
