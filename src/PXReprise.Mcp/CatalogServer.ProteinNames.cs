using System.Text;
using System.Text.RegularExpressions;
using PXReprise.Bundle;
using PXReprise.Catalog;

namespace PXReprise.Mcp;

/// <summary>Finding a protein by its name (aging REQ-DATAREPO-10), in a catalog whose <c>protein_names</c> holds rows.</summary>
public sealed partial class CatalogServer
{
    private const string NoNamesRead =
        "matched on ACCESSION (exact) and GENE SYMBOL (exact, then prefix) ONLY. The names of this catalog's proteins were not read "
        + "(`protein_names` is empty; the operator runs `datarepo.protein_names`), so zero hits for a protein NAME is 'never searched', not "
        + "'not present'. Search the gene symbol instead (COX4I1, NDUFA9)";

    /// <summary>Greek letters as UniProt spells them in a name: "α-synuclein" is its "Alpha-synuclein".</summary>
    private static readonly IReadOnlyDictionary<char, string> Greek = new Dictionary<char, string>
    {
        ['α'] = "alpha", ['β'] = "beta", ['γ'] = "gamma", ['δ'] = "delta", ['ε'] = "epsilon", ['ζ'] = "zeta", ['η'] = "eta", ['θ'] = "theta",
        ['κ'] = "kappa", ['λ'] = "lambda", ['μ'] = "mu", ['π'] = "pi", ['σ'] = "sigma", ['τ'] = "tau", ['ω'] = "omega",
    };

    private bool? _namesServed;

    private bool NamesServed() => _namesServed ??= Box.HasTable(CatalogBuilder.ProteinNamesTable)
        && Box.Dicts($"SELECT 1 AS n FROM {CatalogBuilder.ProteinNamesTable} LIMIT 1").Count > 0;

    /// <summary>A query as <c>protein_names.name_key</c> holds a name, without the space at each end. It holds only a-z, 0-9 and single
    /// spaces, so it is safe inside a <c>LIKE</c>.</summary>
    internal static string NameKey(string query)
    {
        var text = new StringBuilder();
        foreach (var c in query.ToLowerInvariant()) text.Append(Greek.TryGetValue(c, out var letter) ? letter : c.ToString());
        return Regex.Replace(text.ToString(), "[^a-z0-9]+", " ", RegexOptions.CultureInvariant).Trim();
    }

    /// <summary>Proteins by accession, gene symbol or any name, best match first and, among equals, the one most datasets hold.</summary>
    /// <remarks>The order of <c>match</c>: 0 the accession or gene symbol itself; 1 a whole name (spaces and punctuation aside, so "IL6" is
    /// "IL-6"); 2 a name that holds every word of the query as a whole word; 3 a gene symbol that starts with it; 4 a name in which every word of the query
    /// starts a word. The words may be in any order and apart: "heat shock protein 90" is UniProt's "Heat shock protein HSP 90". The middle of a word never matches: "oxidase" would bring every peroxidase.</remarks>
    private (List<Dictionary<string, object?>>, List<Dictionary<string, object?>>) SearchProteinByName(string query, int limit)
    {
        var upper = PyValues.Upper(query);
        var key = NameKey(query);
        var parameters = new List<object?>();
        string P(string value)
        {
            parameters.Add(value);
            return "?";
        }
        string Words(string pattern) => string.Join(" AND ", key.Split(' ').Distinct().Select(w => $"name_key LIKE {P(pattern.Replace("{0}", w))}"));
        const string names = CatalogBuilder.ProteinNamesTable;
        // A query with no letter or digit has no key, and would match every name.
        var named = key.Length == 0
            ? $"SELECT accession, organism, organism_name, name, name_kind, 9 AS match FROM {names} WHERE false"
            : $"SELECT accession, organism, organism_name, name, name_kind, CASE WHEN replace(name_key, ' ', '') = {P(key.Replace(" ", ""))} THEN 1 "
              + $"WHEN {Words("% {0} %")} THEN 2 ELSE 4 END AS match FROM {names} "
              + $"WHERE replace(name_key, ' ', '') = {P(key.Replace(" ", ""))} OR ({Words("% {0}%")})";
        var sql = $"WITH named AS ({named}), "
            + "best AS (SELECT accession, min(organism) AS organism, min(organism_name) AS organism_name, min(match) AS match, arg_min(name, (match, length(name), name)) AS matched_name, "
            + "arg_min(name_kind, (match, length(name), name)) AS matched_name_kind FROM named GROUP BY accession), "
            + $"listed AS (SELECT *, CASE WHEN upper(protein_accession) = {P(upper)} OR upper(coalesce(gene, '')) = {P(upper)} THEN 0 "
            + $"WHEN starts_with(upper(coalesce(gene, '')), {P(upper)}) THEN 3 END AS own FROM protein_index), "
            + "hits AS (SELECT coalesce(i.protein_accession, b.accession) AS protein_accession, i.gene, coalesce(i.organism, b.organism) AS organism, b.organism_name, "
            + "coalesce(i.n_datasets_contaminant, 0) AS n_datasets_contaminant, coalesce(starts_with(i.protein_accession, 'DECOY_'), false) AS is_decoy, "
            + "coalesce(i.n_datasets, 0) AS n_datasets, coalesce(i.n_datasets_1pct, 0) AS n_datasets_1pct, i.dataset_ids, i.dataset_ids_1pct, i.best_q_value, "
            + "b.matched_name, b.matched_name_kind, least(coalesce(i.own, 9), coalesce(b.match, 9)) AS match "
            + "FROM listed i FULL JOIN best b ON b.accession = i.protein_accession WHERE i.own IS NOT NULL OR b.accession IS NOT NULL) "
            + "SELECT h.protein_accession, m.name AS protein_name, h.gene, h.organism, coalesce(m.organism_name, h.organism_name) AS organism_name, h.matched_name, h.matched_name_kind, h.n_datasets_contaminant, h.is_decoy, "
            + "h.n_datasets, h.n_datasets_1pct, h.dataset_ids, h.dataset_ids_1pct, h.best_q_value "
            + $"FROM hits h LEFT JOIN {names} m ON m.accession = h.protein_accession AND m.is_main "
            + "ORDER BY h.is_decoy, h.match, h.n_datasets_1pct DESC, h.protein_accession";
        var rows = Maybe("protein_index", sql, parameters, limit);
        var notes = ProteinHitNotes(rows);
        if (rows.Any(r => r.GetValueOrDefault("n_datasets") is 0L))
            notes.Add("a hit with n_datasets 0 is in a searched database and in no dataset's results: searched for and not found");
        notes.Add("matched on accession, gene symbol and every name the searched databases give (`matched_name`), whole words first. Unrelated proteins share "
            + "short names and words, so check `protein_name` and `organism_name` before you use an accession. A contaminant database's names are not read");
        return (rows,
        [
            Source("protein_index", rows.Count, string.Join("; ", notes), ["protein_accession", "gene"]),
            Source(names, rows.Count(r => r.GetValueOrDefault("matched_name") is not null), searchedColumns: ["name"]),
        ]);
    }
}
