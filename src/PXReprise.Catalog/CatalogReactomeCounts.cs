using DuckDB.NET.Data;

namespace PXReprise.Catalog;

/// <summary>How many proteins a Reactome pathway has, and how many of them each dataset identified (catalog format 22; aging
/// REQ-DATAREPO-12). kegg's <c>DEF-REACTOME-PATHWAY-SIZE v1</c> and <c>DEF-REACTOME-PATHWAY-IDENTIFIED v1</c>.</summary>
/// <remarks>
/// <para>Both count UniProt entries from the search's whole database set, by the same rows as <see cref="ReactomeCarried"/>: its <c>eff</c>
/// holds every entry's pathways over all the set's files, species codes and isoform inheritance applied.</para>
/// <para><b>An entry is matched through that list, never through <c>protein_reactome</c>,</b> which gives an isoform-scoped reference to that
/// isoform only: an entry identified as another isoform would be in the size and not in the count.</para>
/// <para><b>Zeros are rows.</b> A pathway of a covered species with nothing identified reads 0 of its size, since a missing row is what readers took for
/// "no change". A pathway of a species the set does not cover has no row: not known.</para>
/// <para><b>Entrapment.</b> A shuffled entry owns no reference. A foreign proteome is one whose identified members all carry the member
/// resolver's entrapment label; <c>reactome_membership</c> has no label of its own (kegg 017).</para>
/// </remarks>
public static partial class CatalogBuilder
{
    /// <summary>One row per database set and pathway of a species the set covers.</summary>
    public const string ReactomePathwaySizesTable = "reactome_pathway_sizes";

    /// <summary>One row per dataset and pathway of a species its set covers.</summary>
    public const string ReactomeDatasetPathwaysTable = "reactome_dataset_pathways";

    /// <summary>One row per pathway: its smallest and largest size here, and its human equivalent's.</summary>
    public const string ReactomePathwaySizeRangeView = "reactome_pathway_size_range";

    internal const string PathwaySizeDefinition = "kegg:DEF-REACTOME-PATHWAY-SIZE v1";
    internal const string PathwayIdentifiedDefinition = "kegg:DEF-REACTOME-PATHWAY-IDENTIFIED v1";

    /// <summary>A set's entries in each pathway and in every pathway above it, with the organism, for the entrapment rule.</summary>
    private const string SetEntriesSelect = @"
        SELECT DISTINCT {set} AS annotation_db_sha256, en.org, s.species_code, coalesce(en.isoform_of, f.accession) AS entry,
               a.ancestor_pathway_id AS pathway_id
        FROM eff f JOIN entries en ON en.accession = f.accession JOIN setcode s ON s.org = en.org
        JOIN reactome_ancestors a ON a.pathway_id = f.pathway_id
        WHERE split_part(a.ancestor_pathway_id, '-', 2) = s.species_code AND f.accession NOT IN (SELECT accession FROM shuffled)";

    private const string SetCodesSelect = "SELECT DISTINCT {set} AS annotation_db_sha256, org, species_code FROM setcode WHERE species_code IS NOT NULL";

    /// <summary>For each organism of the search's identified members, whether every one of them is entrapment.</summary>
    private const string SetOrganismsSelect = @"
        SELECT {set} AS annotation_db_sha256, en.org, bool_and(coalesce(m.entrapment, false)) AS all_entrapment
        FROM mem m JOIN entries en ON en.accession = m.annotated_as GROUP BY en.org";

    /// <summary>Fills both tables from the served searches.</summary>
    private static void BuildReactomeCounts(DuckDBConnection con, IReadOnlyList<ReactomeSearch> searches)
    {
        if (searches.Count == 0) return;
        Exec(con, "CREATE TEMP TABLE _set_entries (annotation_db_sha256 VARCHAR, org VARCHAR, species_code VARCHAR, entry VARCHAR, pathway_id VARCHAR)");
        Exec(con, "CREATE TEMP TABLE _set_codes (annotation_db_sha256 VARCHAR, org VARCHAR, species_code VARCHAR)");
        Exec(con, "CREATE TEMP TABLE _set_organisms (annotation_db_sha256 VARCHAR, org VARCHAR, all_entrapment BOOLEAN)");
        var done = new HashSet<string>(StringComparer.Ordinal);
        foreach (var search in searches)
        {
            var groups = GoGroupsOf(search.BundleId);
            Exec(con, "INSERT INTO _set_organisms BY NAME " + ReactomeSql(search, groups, SetOrganismsSelect));
            // The set's own rows do not depend on which search read it.
            if (!done.Add(search.AnnotationDbSha256)) continue;
            Exec(con, "INSERT INTO _set_entries BY NAME " + ReactomeSql(search, groups, SetEntriesSelect));
            Exec(con, "INSERT INTO _set_codes BY NAME " + ReactomeSql(search, groups, SetCodesSelect));
        }
        const string foreign = "(annotation_db_sha256, org) IN (SELECT (annotation_db_sha256, org) FROM _set_organisms GROUP BY annotation_db_sha256, org HAVING bool_and(all_entrapment))";
        Exec(con, $"DELETE FROM _set_entries WHERE {foreign}");
        Exec(con, $"DELETE FROM _set_codes WHERE {foreign}");

        Exec(con, $@"
        INSERT INTO {ReactomePathwaySizesTable} BY NAME
        SELECT c.annotation_db_sha256, p.pathway_id, coalesce(n.n_entries, 0) AS n_entries, '{PathwaySizeDefinition}' AS definition_id, p.reactome_release
        FROM (SELECT DISTINCT annotation_db_sha256, species_code FROM _set_codes) c
        JOIN {ReactomePathwaysTable} p ON split_part(p.pathway_id, '-', 2) = c.species_code
        LEFT JOIN (SELECT annotation_db_sha256, pathway_id, count(DISTINCT entry) AS n_entries FROM _set_entries GROUP BY ALL) n
            ON n.annotation_db_sha256 = c.annotation_db_sha256 AND n.pathway_id = p.pathway_id
        ORDER BY 1, 2
        ");

        // Each passing target group's entries: a member's entry, an isoform or a variant as its entry's own. A member with none is another protein.
        Exec(con, $@"
        CREATE TEMP TABLE _identified AS
        WITH searches(dataset_id, annotation_db_sha256) AS (VALUES {string.Join(", ", searches.Select(s => $"({Quote(s.DatasetId)}, {Quote(s.AnnotationDbSha256)})"))}),
        passing AS (
            SELECT dataset_id, protein_group_id, unnest(protein_accessions) AS member FROM protein_groups_1pct
            WHERE target_decoy = 'target' AND dataset_id IN (SELECT dataset_id FROM searches)
        ),
        took AS (SELECT DISTINCT dataset_id, protein_accession, annotated_as, coalesce(entrapment, false) AS entrapment FROM {ProteinReactomeTable}),
        isoforms AS (SELECT accession, min(isoform_of) AS isoform_of FROM {ReactomeMembershipTable} WHERE isoform_of IS NOT NULL GROUP BY accession),
        named AS (
            SELECT g.dataset_id, g.protein_group_id, coalesce(i.isoform_of, t.annotated_as, g.member) AS entry, coalesce(t.entrapment, false) AS entrapment
            FROM passing g LEFT JOIN took t ON t.dataset_id = g.dataset_id AND t.protein_accession = g.member
            LEFT JOIN isoforms i ON i.accession = coalesce(t.annotated_as, g.member)
        ),
        groups AS (SELECT dataset_id, protein_group_id, count(DISTINCT entry) AS n FROM named GROUP BY ALL HAVING NOT bool_or(entrapment))
        SELECT s.annotation_db_sha256, n.dataset_id, n.entry, bool_or(g.n = 1) AS alone
        FROM named n JOIN groups g ON g.dataset_id = n.dataset_id AND g.protein_group_id = n.protein_group_id
        JOIN searches s ON s.dataset_id = n.dataset_id GROUP BY ALL
        ");
        Exec(con, $@"
        INSERT INTO {ReactomeDatasetPathwaysTable} BY NAME
        WITH searches(dataset_id, bundle_id, annotation_db_sha256, source_id) AS (
            VALUES {string.Join(", ", searches.Select(s => $"({Quote(s.DatasetId)}, {Quote(s.BundleId)}, {Quote(s.AnnotationDbSha256)}, {Quote(s.SourceId)})"))}),
        entries AS (SELECT DISTINCT annotation_db_sha256, entry, pathway_id FROM _set_entries),
        counted AS (
            SELECT i.dataset_id, e.pathway_id, count(*) FILTER (WHERE i.alone) AS alone, count(*) FILTER (WHERE NOT i.alone) AS shared
            FROM _identified i JOIN entries e ON e.annotation_db_sha256 = i.annotation_db_sha256 AND e.entry = i.entry GROUP BY ALL
        ),
        grouped AS (SELECT DISTINCT dataset_id FROM protein_groups)
        SELECT s.dataset_id, s.bundle_id, z.pathway_id, z.n_entries,
               CASE WHEN g.dataset_id IS NOT NULL THEN coalesce(c.alone, 0) END AS n_identified,
               CASE WHEN g.dataset_id IS NOT NULL THEN coalesce(c.shared, 0) END AS n_identified_shared,
               s.annotation_db_sha256, '{PathwayIdentifiedDefinition}' AS definition_id, z.reactome_release, s.source_id
        FROM searches s JOIN {ReactomePathwaySizesTable} z ON z.annotation_db_sha256 = s.annotation_db_sha256
        LEFT JOIN counted c ON c.dataset_id = s.dataset_id AND c.pathway_id = z.pathway_id
        LEFT JOIN grouped g ON g.dataset_id = s.dataset_id
        ORDER BY 1, 3
        ");
        foreach (var table in new[] { "_set_entries", "_set_codes", "_set_organisms", "_identified" }) Exec(con, $"DROP TABLE {table}");
    }

    private const string ReactomePathwaySizeRangeBody =
        "WITH ranges AS (SELECT pathway_id, min(n_entries) AS lo, max(n_entries) AS hi, count(*) AS n FROM " + ReactomePathwaySizesTable + " GROUP BY pathway_id) "
        + "SELECT p.pathway_id, p.name, p.species_name, r.lo AS n_entries_min, r.hi AS n_entries_max, r.n AS n_database_sets, p.human_equivalent_id, "
        + "h.lo AS human_n_entries_min, h.hi AS human_n_entries_max FROM " + ReactomePathwaysTable + " p JOIN ranges r ON r.pathway_id = p.pathway_id "
        + "LEFT JOIN ranges h ON h.pathway_id = p.human_equivalent_id";

    /// <summary>No dataset identified more of a pathway than it holds, and each has a row for every pathway its set covers.</summary>
    private static List<CatalogCheck> CheckReactomeCounts(DuckDBConnection con)
    {
        var (over, example) = CountAndExample(con, $"SELECT count(*), min(dataset_id || ': ' || pathway_id) FROM {ReactomeDatasetPathwaysTable} WHERE n_identified + n_identified_shared > n_entries");
        var rows = Count(con, $"SELECT count(*) FROM {ReactomeDatasetPathwaysTable}");
        var expected = Count(con, $@"SELECT count(*) FROM (SELECT DISTINCT dataset_id, annotation_db_sha256 FROM {ProteinReactomeTable}) d
            JOIN {ReactomePathwaySizesTable} z USING (annotation_db_sha256)");
        return
        [
            new CatalogCheck($"{ReactomeDatasetPathwaysTable} (entries identified, at most the pathway's own)", "engine-consistency", over == 0, over, 0,
                over == 0 ? null : $"e.g. {PyStr(example)}"),
            new CatalogCheck($"{ReactomeDatasetPathwaysTable} (a row for every pathway of each search's species)", "engine-consistency", rows == expected, rows, expected, null),
        ];
    }

    private const string SizeWords = "UniProt entries of this species that the searched databases list in this pathway or in one below it. An entry that is not listed is not "
        + "known to be outside the pathway, and a listed one may not have been measured.";

    internal static DerivedDoc ReactomePathwaySizesDoc() => new(
        "How many proteins each Reactome pathway has in each set of searched databases: " + SizeWords + " An isoform counts as its entry. One row for each pathway of "
        + "a species the set covers, 0 included; a species it does not cover has no row, which is not known, never 0. The size depends on the databases, so take a "
        + "dataset's from `reactome_dataset_pathways`, and `reactome_pathway_size_range` for a pathway on its own. A foreign proteome added for entrapment is left out once a search "
        + "identified one of its proteins, and only entrapment ones; one of which nothing was identified is not recognised, and its pathways have rows (kegg 021).",
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["annotation_db_sha256"] = "The set of databases, as `protein_reactome.annotation_db_sha256`.",
            ["pathway_id"] = "The pathway.",
            ["n_entries"] = "Its size: distinct entries, every pathway under it included.",
            ["definition_id"] = $"`{PathwaySizeDefinition}`.",
            ["reactome_release"] = "The served Reactome release.",
        });

    internal static DerivedDoc ReactomeDatasetPathwaysDoc() => new(
        "How much of each Reactome pathway each dataset identified at 1%: `n_identified` of `n_entries`. A pathway with nothing identified is a row with 0. "
        + "**Identified does not mean quantified or tested for a change, and not identified does not mean absent:** before saying that a pathway did not change, say how much "
        + "of it was seen. The entries neither identified nor shared are `n_entries - n_identified - n_identified_shared`. Every pathway under the row's own is "
        + "included, so never add a pathway to one above it.",
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["dataset_id"] = "The served search.",
            ["bundle_id"] = "Its bundle.",
            ["pathway_id"] = "The pathway.",
            ["n_entries"] = "The pathway's size in this search's databases (`reactome_pathway_sizes`).",
            ["n_identified"] = "Entries that a protein group passing the search's 1% rule names alone (its isoforms and variants count as the entry). NULL: the dataset has no protein groups.",
            ["n_identified_shared"] = "Entries named only in passing groups that also name another protein, so the search cannot say which was there. Not in `n_identified`: "
                + "give both numbers.",
            ["annotation_db_sha256"] = "The search's set of databases.",
            ["definition_id"] = $"`{PathwayIdentifiedDefinition}`.",
            ["reactome_release"] = "The served Reactome release.",
            ["source_id"] = "The search's `annotation_sources` row (owner `kegg`).",
        });

    internal static DerivedDoc ReactomePathwaySizeRangeDoc() => new(
        "One row per Reactome pathway of a species some search here covers: its smallest and largest size over the database sets in this catalog, and the human "
        + "equivalent's beside it. They move when a dataset is added. The human size is a comparison, not the number the species could have had: some mouse and rat "
        + "pathways hold more entries than the human one.",
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["pathway_id"] = "The pathway.",
            ["name"] = "Its name.",
            ["species_name"] = "Its species.",
            ["n_entries_min"] = "Its smallest size (`reactome_pathway_sizes.n_entries`).",
            ["n_entries_max"] = "Its largest.",
            ["n_database_sets"] = "How many database sets cover it.",
            ["human_equivalent_id"] = "The same pathway in human.",
            ["human_n_entries_min"] = "The human pathway's smallest size. NULL: no human equivalent, or no human search here.",
            ["human_n_entries_max"] = "Its largest.",
        });
}
