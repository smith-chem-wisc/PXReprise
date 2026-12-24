using DuckDB.NET.Data;
using PXReprise.Ingest.Sources;

namespace PXReprise.Catalog;

/// <summary>The names of the proteins in the searched databases (catalog format 22; aging REQ-DATAREPO-10), from
/// <c>datarepo.protein_names</c>' artefacts, one per database file.</summary>
/// <remarks>One row per entry and name, not per file: instances search many versions of one database, and the same names come back in each. A
/// name that UniProt changed between two of them is two rows, so either finds the protein.</remarks>
public static partial class CatalogBuilder
{
    public const string ProteinNamesTable = "protein_names";

    /// <summary>What <c>protein_names.name_kind</c> can say, best first.</summary>
    public static readonly IReadOnlyList<string> ProteinNameKinds =
    [
        "recommended", "submitted", "short", "alternative", "cd_antigen", "gene", "gene_synonym", "gene_locus", "component", "domain",
    ];

    /// <summary>A name as the search compares it: lower case, every run of other characters one space, and a space at each end, so that a
    /// whole word is <c>LIKE '% tau %'</c>. <c>CatalogServer.NameKey</c> does the same to a query.</summary>
    private const string NameKeySql = "' ' || trim(regexp_replace(lower(name), '[^a-z0-9]+', ' ', 'g')) || ' '";

    /// <summary>The names artefacts of the databases these bundles searched, and a coverage check that always passes and names what has none.</summary>
    private static void SelectProteinNames(string store, IReadOnlyList<BundleRef> bundles, List<ArtefactRef> chosen, List<CatalogCheck> checks)
    {
        var files = bundles.SelectMany(b => GoInputsOf(b).Targets.Select(t => (t.Sha256, b.DatasetId)))
            .GroupBy(t => t.Sha256, t => t.DatasetId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Distinct().Order(SourcesPy.CodePointOrder).ToList(), StringComparer.Ordinal);
        // Two artefacts of one file differ only by the reading rule's version; the newest is served and the choice is nobody's.
        var byFile = Runner.ServedArtefacts(Runner.DiscoverArtefacts(store, Runner.ProteinNames)).Served
            .Where(a => a.Inputs.GetValueOrDefault(Runner.GoDatabaseRole) is { } sha && files.ContainsKey(sha))
            .GroupBy(a => a.Inputs[Runner.GoDatabaseRole], StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.OrderBy(a => SourcesPy.Str(SourcesPy.Get(a.Record, "written_utc", "")), StringComparer.Ordinal)
                .ThenBy(a => a.ArtefactId, StringComparer.Ordinal).Last(), StringComparer.Ordinal);
        chosen.AddRange(byFile.OrderBy(kv => kv.Key, SourcesPy.CodePointOrder).Select(kv => kv.Value));
        var lacking = files.Keys.Where(sha => !byFile.ContainsKey(sha)).Order(SourcesPy.CodePointOrder).ToList();
        checks.Add(new CatalogCheck($"{Runner.ProteinNames} coverage (target databases with an artefact)", "engine-coverage", true, byFile.Count, files.Count,
            lacking.Count == 0 ? null : "no protein names for " + string.Join("; ", lacking.Select(sha => $"{sha[..Math.Min(12, sha.Length)]} ({string.Join(", ", files[sha])})"))));
    }

    /// <summary>Creates <c>protein_names</c>, and fills it from the given artefacts.</summary>
    /// <returns>Its rows.</returns>
    private static long BuildProteinNames(DuckDBConnection con, IReadOnlyList<ArtefactRef> artefacts)
    {
        Exec(con, $"CREATE TABLE {ProteinNamesTable} (accession VARCHAR, organism VARCHAR, organism_name VARCHAR, name VARCHAR, name_kind VARCHAR, is_main BOOLEAN, n_databases BIGINT, name_key VARCHAR)");
        var paths = artefacts.Where(a => a.Engine == Runner.ProteinNames).Select(a => Quote(AsPosix(ArtefactTable(a, ProteinNamesTable)))).ToList();
        if (paths.Count == 0) return 0;
        var rank = string.Join(" ", ProteinNameKinds.Select((kind, i) => $"WHEN '{kind}' THEN {i}"));
        // The main name: the recommended one, or the submitted one of an unreviewed entry; the one most of the databases give, where they differ.
        Exec(con, $@"
        INSERT INTO {ProteinNamesTable} BY NAME
        WITH names AS (
            SELECT accession, min(organism) AS organism, min(organism_name) AS organism_name, name, name_kind, count(*) AS n_databases, {NameKeySql} AS name_key
            FROM read_parquet([{string.Join(", ", paths)}]) GROUP BY accession, name, name_kind
        ),
        ranked AS (SELECT *, CASE name_kind {rank} END AS kind_rank FROM names)
        SELECT accession, organism, organism_name, name, name_kind, n_databases, name_key,
               name_kind IN ('recommended', 'submitted') AND row_number() OVER (PARTITION BY accession ORDER BY kind_rank, n_databases DESC, name) = 1 AS is_main
        FROM ranked ORDER BY accession, kind_rank, name
        ");
        return Count(con, $"SELECT count(*) FROM {ProteinNamesTable}");
    }

    internal static DerivedDoc ProteinNamesDoc() => new(
        "Every name the searched databases give a protein: its full name, short and alternative names, gene name and synonyms (`datarepo.protein_names`; UniProt's names, "
        + "CC BY 4.0). To label rows, join `accession` to a protein accession **with `is_main`**: without it a protein has many rows. To find a protein by name use "
        + "`datarepo_search`. **A name does not identify a protein:** unrelated proteins share short names and gene synonyms, so take the accession from here and use that. "
        + "A protein with no row is from a contaminant database or from one whose names were not read; EMPTY means none were read.",
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["accession"] = "The database entry's accession, verbatim. An isoform or a transgene in a database of its own has its own names.",
            ["organism"] = "The entry's organism, as `proteins.organism` gives it: `NCBITaxon:9606`.",
            ["organism_name"] = "Its scientific name, as the database spells it.",
            ["name"] = "The name, verbatim but for repeated spaces.",
            ["name_kind"] = "`recommended` or `submitted` (an unreviewed entry's): the full name. `short`, `alternative`, `cd_antigen`: UniProt's other names. `gene`, "
                + "`gene_synonym`, `gene_locus`: the gene's. `component`, `domain`: the name of a piece of the protein, such as a peptide cut from it.",
            ["is_main"] = "True on one row per protein, its full name: the one most of the databases here give, where they differ.",
            ["n_databases"] = "How many of the databases read here give it this name.",
            ["name_key"] = "The name as the search compares it: lower case, words separated by one space, a space at each end.",
        });
}
