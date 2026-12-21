using PXReprise.Bundle;

namespace PXReprise.Catalog;

/// <summary>What the catalog's own tables mean, and which table describes a view's columns, for <c>datarepo mcp</c>'s describe
/// tool. An outside reader met both as names with nothing beside them (G166).</summary>
public static partial class CatalogBuilder
{
    /// <summary>A flag of PXReprise's about the machine that searched, which the ingest stores, like any flag, as a warning.</summary>
    private const string LowCoreUse = "low_core_use";

    /// <summary>An SQL condition, ready to append, that leaves out findings which say nothing about the data.</summary>
    /// <param name="column">The column that holds the finding's code.</param>
    public static string AboutTheDataSql(string column) => SchemaContract.IsPython0320 ? "" : $" AND {column} <> '{LowCoreUse}'";

    /// <summary>An SQL condition on a row of <c>findings</c>: the warning that channels have no SDRF row, where every channel it counts is
    /// one the design marks <c>empty</c>. Nothing was put in those, so the SDRF left nothing out. An ingest before cs-1.7.0 stored
    /// it, on 18 of aging's 229 datasets.</summary>
    /// <param name="finding">The alias of the findings row.</param>
    private static string OnlyEmptyChannelsSql(string finding) => $"{finding}.code = 'isobaric_channels_not_in_sdrf' AND split_part({finding}.message, ' ', 1) "
        + $"= (SELECT CAST(count(*) AS VARCHAR) FROM assays a WHERE a.dataset_id = {finding}.dataset_id AND a.sample_id IS NULL)";

    /// <summary>The sentence on <c>dataset_overview.n_open_findings</c> that says so.</summary>
    internal const string LowCoreUseDoc = " `low_core_use` is not counted: it is about the machine that ran the search.";

    /// <summary>The sentences on <c>dataset_overview.n_ptm_sites</c> that say what else it counts.</summary>
    internal const string ReagentSitesDoc = " Reagents and artefacts too: in a TMT dataset most are the label. "
        + "`ptm_sites_by_chemistry.mzlib_categories` tells them apart.";

    /// <summary>What an engine table's two provenance columns mean. A property, so it is there when the docs that use it are built.</summary>
    private static IReadOnlyDictionary<string, string> EngineRunDocs => new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["engine"] = "The engine whose run the row came from.",
        ["artefact_id"] = "That run, in `catalog_engine_artefacts`.",
    };

    /// <summary>Tables whose undocumented columns are another table's own, and that table: a view of it, or a table built from
    /// its rows with the column carried across.</summary>
    public static readonly IReadOnlyDictionary<string, string> ColumnsDescribedBy = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["peptidoforms_1pct"] = "peptidoforms",
        ["protein_groups_1pct"] = "protein_groups",
        [PrecursorsOnePercentView] = "precursors",
        ["ptm_sites_by_chemistry"] = "ptm_sites",
        ["age_effects_by_lifespan"] = "age_effects",
        ["protein_genes"] = "gene_resolutions",
        ["dataset_overview"] = "datasets",
        [SharedRawFilesView] = "runs",
        [IsobaricChannelsView] = "assays",
    };

    /// <summary>The columns neither the schema, <see cref="DerivedDocs"/> nor <see cref="ColumnsDescribedBy"/> describes.</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> MoreColumnDocs =
        new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal)
        {
            ["age_effects_by_lifespan"] = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["se_per_tenth_lifespan"] = "`se`, scaled as `beta_per_tenth_lifespan` is.",
                ["ci_low_per_tenth_lifespan"] = "`ci_low`, scaled as `beta_per_tenth_lifespan` is.",
                ["ci_high_per_tenth_lifespan"] = "`ci_high`, scaled as `beta_per_tenth_lifespan` is.",
            },
            ["dataset_databases"] = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["database"] = "The database's file name.",
                ["entries"] = "How many protein entries it holds.",
            },
            ["dataset_overview"] = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["n_runs"] = "Rows in `runs`: the raw files that were searched.",
                ["n_samples"] = "Rows in `samples`.",
            },
            [DepositRecordsTable] = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["accession"] = "The deposit.",
                ["archive"] = "The archive that was asked.",
            },
            [DepositContactsTable] = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["accession"] = "The deposit.",
                ["title"] = "The person's title, as PRIDE has it.",
                ["first_name"] = "As PRIDE has it.",
                ["last_name"] = "As PRIDE has it.",
                ["affiliation"] = "As PRIDE has it.",
                ["country"] = "As PRIDE has it.",
            },
            [DepositReferencesTable] = new Dictionary<string, string>(StringComparer.Ordinal) { ["accession"] = "The deposit." },
            ["gene_resolutions"] = EngineRunDocs,
            ["ptm_pairs"] = EngineRunDocs,
            ["trait_effects"] = EngineRunDocs,
            [IsobaricChannelsView] = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["accession"] = "The deposit that the run belongs to.",
                ["file_name"] = "The run's raw file.",
            },
            ["peptide_index"] = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["base_sequence"] = "The peptide's amino acids, without its modifications.",
                ["dataset_ids"] = "Every dataset with an accepted peptidoform of it.",
                ["best_q_value"] = "The lowest `peptidoforms.best_q_value` of them.",
            },
            ["protein_datasets"] = new Dictionary<string, string>(StringComparer.Ordinal) { ["protein_accession"] = "The accession, as `proteins` has it." },
            ["protein_genes"] = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["protein_accession"] = "The accession, as `proteins` has it.",
                ["database"] = "The searched database it was resolved in, as `dataset_databases` has it.",
                ["ensembl_xref_agreement"] = "Whether Ensembl's xref agrees with the link (`gene_resolutions.ensembl_xref_agreement`, "
                    + "logs' v2): `agrees`, `silent` (the xref has no row for the accession or its entry) or `disagrees` (it links the accession "
                    + "to other genes). logs' v2 default view is `ensembl_xref_agreement IN ('agrees', 'silent')`. NULL on a v1 row "
                    + "and where the outcome has no gene.",
                ["ensembl_xref_agrees"] = "The same as a boolean (`gene_resolutions.ensembl_xref_agrees`), on v1 and v2 rows: v1's "
                    + "only agreement column. False covers both `silent` and `disagrees`, so a filter on it also drops proteins that "
                    + "v2's default view keeps. NULL where the outcome has no gene.",
            },
            ["ptm_sites_by_chemistry"] = new Dictionary<string, string>(StringComparer.Ordinal) { ["modification_names"] = "The search engine's names that the row joins." },
            ["search_modifications_placed"] = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["mass_shift"] = "The tag's mass in Da, when the tag is a mass.",
                ["unresolved_name"] = "The search engine's name, when the tag is neither an accession nor a mass.",
                ["n_placements"] = "How many times the tag appears on the dataset's accepted peptidoforms.",
                ["n_peptidoforms"] = "How many accepted peptidoforms carry it.",
            },
        };

    /// <summary>The catalog's own tables (<see cref="CatalogTables"/>).</summary>
    public static readonly IReadOnlyDictionary<string, DerivedDoc> CatalogTableDocs = new Dictionary<string, DerivedDoc>(StringComparer.Ordinal)
    {
        ["catalog_meta"] = new("What this catalog is: one row. Cite `catalog_id`.", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["catalog_id"] = "A hash of exactly what the catalog holds. The same id is the same data.",
            ["catalog_version"] = "The catalog format.",
            ["schema_version"] = "The schema its tables follow.",
            ["qpx_version"] = "The QPX version of the bundles' exchange format.",
            ["builder"] = "The program that built it.",
            ["builder_version"] = "That program's version.",
            ["built_utc"] = "When it was built.",
            ["instance"] = "Whose catalog it is, as its manifest names itself.",
            ["n_datasets"] = "How many datasets it holds.",
            ["notes"] = "What the build recorded about itself, as JSON: the manifest it was given, and the release, if it is one.",
            ["release_id"] = "A hash of the bundles, deliveries and engine runs alone. Two catalogs of the same data in different folders share it.",
            ["layout"] = "`copies`: the file holds every row. `views`: the bundles' tables are read from the store when asked.",
            ["data_root"] = "Where a `views` catalog reads the store.",
            ["derived_root"] = "Where a `views` catalog keeps what it worked out for each deposit.",
        }),
        ["catalog_bundles"] = new("One row per dataset: the bundle that its rows come from, and whether the bundle's counts match the search's own.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["path"] = "The bundle's directory when the catalog was built.",
                ["written_utc"] = "When the bundle was written.",
                ["schema_version"] = "The schema it was written against. A column added since reads NULL for it.",
                ["ingester_version"] = "The ingest that wrote it.",
                ["reconciliation_ok"] = "True when no check is `unexplained` in `catalog_reconciliation`.",
                ["reconciliation_failed"] = "The checks that are `unexplained`.",
                ["reconciliation_explained"] = "The checks that differ by no more than the search's own file format leaves open.",
            }),
        [ReconciliationTable] = new(
            "One row per dataset and check: what we count in a bundle beside what the search engine itself reported. "
            + "Where they differ, the search engine's number (`expected`) is the one to quote.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["check_name"] = "What was counted, at 1% where the name says so.",
                ["observed"] = "Our count.",
                ["recorded_observed"] = "Our count as the ingest made it. It can differ from `observed`, which the build may recount.",
                ["expected"] = "The search engine's count. NULL where it reported none.",
                ["recorded_ok"] = "Whether the two agreed at the ingest.",
                ["explained_lower"] = "The least `expected` can be with nothing wrong, where the search's files leave the count open. NULL where they do not.",
                ["explained_upper"] = "The most it can be.",
                ["basis"] = "Why the count is open.",
                ["status"] = "`agrees`; `explained`: it differs, inside those bounds; `unexplained`: it differs, and nothing here says why; "
                    + "`not_compared`: one side has no number.",
            }),
        ["catalog_study_bundles"] = new("One row per study layer delivered: whose results the study tables hold.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["layer"] = "The study layer, e.g. `aging`.",
                ["layer_version"] = "The version of the layer's tables it was delivered against.",
                ["path"] = "The delivery's directory when the catalog was built.",
                ["written_utc"] = "When it was delivered.",
                ["schema_version"] = "The core schema at the time.",
                ["instance"] = "Who delivered it.",
                ["delivery"] = "The deliverer's own label for it.",
            }),
        ["catalog_engine_artefacts"] = new(
            "One row per engine run whose rows this catalog serves: gene names, GO terms, orthologs, PTM pairs or statistics, and what made them.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["engine"] = "What ran, e.g. `differential.register`.",
                ["artefact_id"] = "The run's id. The tables it fills carry it.",
                ["definition_id"] = "The definition its rows follow.",
                ["path"] = "The run's directory when the catalog was built.",
                ["written_utc"] = "When it ran.",
                ["schema_version"] = "The schema its tables follow.",
                ["runner_version"] = "The version of datarepo's code for running engines.",
                ["release"] = "The engine's own release, as JSON.",
                ["inputs"] = "What it was given, as JSON.",
                ["datarepo_install"] = "The datarepo that ran it, as JSON.",
                ["engine_summary"] = "What the engine said of its own run, as JSON.",
            }),
        ["catalog_tables"] = new("One row per table or view: its rows and where they come from. describe('tables') is this, with what each one holds.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["table_name"] = "The table or view.",
                ["rows"] = "Its rows when the catalog was built.",
                ["kind"] = "Where they come from: `bundle`, `derived`, `view`, `manifest`, `engine:<name>` or `study:<layer>`.",
            }),
        ["catalog_checks"] = new("One row per check the build ran. It writes no catalog unless all of them pass, so `ok` is always true here.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["name"] = "What was checked.",
                ["kind"] = "The sort of check.",
                ["ok"] = "Whether it passed.",
                ["observed"] = "What was found.",
                ["expected"] = "What had to be found.",
                ["detail"] = "More about it.",
            }),
    };
}
