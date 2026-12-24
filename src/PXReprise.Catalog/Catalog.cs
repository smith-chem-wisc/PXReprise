using System.Collections;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using PXReprise.Bundle;
using PXReprise.Ingest;
using PXReprise.Ingest.Sources;
using PXReprise.Study;
using DuckDB.NET.Data;

namespace PXReprise.Catalog;

/// <summary>One written bundle, as the catalog sees it: its manifest and where it sits.</summary>
/// <param name="Path">The bundle directory, as <c>str(Path)</c>.</param>
/// <param name="Manifest">The parsed <c>bundle.json</c>, as plain values.</param>
public sealed record BundleRef(string Path, IReadOnlyDictionary<string, object?> Manifest)
{
    /// <exception cref="CatalogException">The directory holds no <c>bundle.json</c>, or it cannot be read.</exception>
    public static BundleRef Load(string path)
    {
        var manifestPath = System.IO.Path.Combine(path, BundleWriter.ManifestName);
        if (!File.Exists(manifestPath))
            throw new CatalogException($"{SourcesPy.PathStr(path)} holds no {BundleWriter.ManifestName}, so it is not a bundle");
        return new BundleRef(SourcesPy.PathStr(path), CatalogBuilder.ReadJsonObject(manifestPath));
    }

    public string DatasetId => SourcesPy.Str(Manifest["dataset_id"]);

    public string BundleId => SourcesPy.Str(Manifest["bundle_id"]);

    public string SchemaVersion => SourcesPy.Str(SourcesPy.Get(Manifest, "schema_version", "?"));

    public string WrittenUtc => SourcesPy.Str(SourcesPy.Get(Manifest, "written_utc", ""));

    public IReadOnlyDictionary<string, long> RowCounts => CatalogBuilder.StrMap(SourcesPy.Get(Manifest, "tables"), CatalogBuilder.PyInt);

    /// <summary>The target PSMs the ingest counted at the producer's 1% rule (<c>bundle.json</c>'s reconciliation
    /// <c>psms_target_1pct</c>), or null when the bundle recorded no such count: unknown, never 0.</summary>
    public long? Psms1pct =>
        SourcesPy.Get(Manifest, "reconciliation") is IEnumerable<object?> checks
            ? checks.OfType<IReadOnlyDictionary<string, object?>>()
                .Where(c => SourcesPy.Str(SourcesPy.Get(c, "name", "")) == "psms_target_1pct")
                .Select(c => SourcesPy.Get(c, "observed") is { } n ? CatalogBuilder.PyInt(n) : (long?)null)
                .FirstOrDefault()
            : null;

    /// <summary>The table's Parquet file, or null when the bundle omits the table (it had no rows).</summary>
    public string? TablePath(string table)
    {
        var path = System.IO.Path.Combine(Path, $"{table}.parquet");
        return File.Exists(path) ? SourcesPy.PathStr(path) : null;
    }
}

/// <summary>One written study bundle, as the catalog sees it.</summary>
/// <remarks>Separate from <see cref="BundleRef"/> because the two are not interchangeable: a search bundle is
/// one dataset's evidence and a study bundle is one layer's model results over however many datasets. They
/// share a store and nothing else. Only READ here; writing one is <c>study.py</c>'s job.</remarks>
public sealed record StudyBundleRef(string Path, IReadOnlyDictionary<string, object?> Manifest)
{
    /// <exception cref="CatalogException">The directory holds no <c>study.json</c>, or it cannot be read.</exception>
    public static StudyBundleRef Load(string path)
    {
        var manifestPath = System.IO.Path.Combine(path, CatalogBuilder.StudyBundleManifest);
        if (!File.Exists(manifestPath))
            throw new CatalogException($"{SourcesPy.PathStr(path)} holds no {CatalogBuilder.StudyBundleManifest}, so it is not a study bundle");
        return new StudyBundleRef(SourcesPy.PathStr(path), CatalogBuilder.ReadJsonObject(manifestPath));
    }

    public string Layer => SourcesPy.Str(Manifest["layer"]);

    public string BundleId => SourcesPy.Str(Manifest["bundle_id"]);

    public string LayerVersion => SourcesPy.Str(SourcesPy.Get(Manifest, "layer_version", "?"));

    public string SchemaVersion => SourcesPy.Str(SourcesPy.Get(Manifest, "schema_version", "?"));

    public string WrittenUtc => SourcesPy.Str(SourcesPy.Get(Manifest, "written_utc", ""));

    public IReadOnlyDictionary<string, long> RowCounts => CatalogBuilder.StrMap(SourcesPy.Get(Manifest, "tables"), CatalogBuilder.PyInt);

    public string? TablePath(string table)
    {
        var path = System.IO.Path.Combine(Path, $"{table}.parquet");
        return File.Exists(path) ? SourcesPy.PathStr(path) : null;
    }
}

/// <summary>One check a build ran: a row of <c>catalog_checks</c>.</summary>
/// <param name="Observed">Null where there was nothing to count (a table no schema knows).</param>
public sealed record CatalogCheck(string Name, string Kind, bool Ok, long? Observed, long? Expected, string? Detail);

/// <summary>One dataset's NON-content manifest fields as a build's manifest gives them: a row of
/// <c>dataset_annotations</c> (G84).</summary>
/// <param name="InManifest">False when the build had no manifest entry for the dataset; every field is then null.</param>
public sealed record DatasetAnnotation(
    string DatasetId,
    string BundleId,
    bool InManifest,
    string? Status,
    string? Reason,
    string? Notes,
    IReadOnlyList<string>? Flags,
    string? ProvenanceSchema,
    string? Sdrf,
    string? OperatorSdrf,
    string? SplitReason = null)
{
    /// <summary>The fields as one line of JSON, keys sorted: what the catalog id hashes. Not the manifest's path,
    /// which moves when the file does while the content stays.</summary>
    public string Canonical() => PyFormat.Json(new Dictionary<string, object?>(StringComparer.Ordinal)
    {
        ["in_manifest"] = InManifest,
        ["status"] = Status,
        ["reason"] = Reason,
        ["notes"] = Notes,
        ["flags"] = Flags?.Cast<object?>().ToList(),
        ["provenance_schema"] = ProvenanceSchema,
        ["sdrf"] = Sdrf,
        ["operator_sdrf"] = OperatorSdrf,
        ["split_reason"] = SplitReason,
    }, sortKeys: true, ensureAscii: true);
}

/// <summary>One run the build's manifest excludes from ANALYSIS: a row of <c>run_exclusions</c> (G85).</summary>
/// <param name="RunId">The run's id as <c>runs.run_id</c> spells it, <c>&lt;dataset_id&gt;:&lt;run base name&gt;</c>.</param>
public sealed record RunExclusion(string DatasetId, string BundleId, string RunId, string RunName, string Reason);

/// <summary>One USE the build's manifest says a whole dataset is unfit for: a row of <c>dataset_restrictions</c>.
/// </summary>
/// <param name="Use">One of <see cref="PXReprise.Ingest.DatasetEntry.RestrictionUses"/>.</param>
public sealed record DatasetRestriction(string DatasetId, string BundleId, string Use, string Reason);

/// <summary>How a catalog holds the bundles' rows (D48 step 1).</summary>
public enum CatalogLayout
{
    /// <summary>One movable <c>.duckdb</c> file holding a copy of every row (D10). <c>--out</c> names a <c>.duckdb</c> file.</summary>
    File,

    /// <summary>A folder of versioned <c>catalog-&lt;catalog id&gt;.duckdb</c> files and a <c>latest.json</c> pointer. The
    /// bundle and engine tables are VIEWS over the store's Parquet, so a build copies no rows and never replaces a file
    /// a reader holds (PXReprise's public-data contract, D48).</summary>
    Folder,
}

/// <summary>What a build did, in the terms an operator or a release checklist needs.</summary>
public sealed record CatalogResult
{
    /// <summary>The catalog file written: <c>--out</c> itself, or the versioned file inside the <c>--out</c> folder.</summary>
    public required string Path { get; init; }
    public required string CatalogId { get; init; }

    /// <summary>What the catalog's data is: its bundles, study deliveries and engine artefacts, and the schema (D48 rule 9).
    /// Two catalogs of the same data (a local and a hosted one, or two builder versions) share it.</summary>
    public string? ReleaseId { get; init; }

    public CatalogLayout Layout { get; init; } = CatalogLayout.File;

    /// <summary>The <c>latest.json</c> a folder build rewrote; null for a file build.</summary>
    public string? Pointer { get; init; }

    /// <summary>Older catalog files <c>--keep</c> deleted from the folder.</summary>
    public IReadOnlyList<string> Pruned { get; init; } = [];
    public required IReadOnlyList<string> Datasets { get; init; }
    public required IReadOnlyList<BundleRef> Bundles { get; init; }
    public IReadOnlyList<StudyBundleRef> StudyBundles { get; init; } = [];
    public IReadOnlyList<ArtefactRef> Artefacts { get; init; } = [];
    public IReadOnlyDictionary<string, long> RowCounts { get; init; } = new Dictionary<string, long>();
    public IReadOnlyList<CatalogCheck> Checks { get; init; } = [];
    public int Indexes { get; init; }
    public bool Skipped { get; init; }

    /// <summary>Catalogs staged beside the output by builds no longer running, removed by this one.</summary>
    public IReadOnlyList<StagedCatalog> StagedRemoved { get; init; } = [];

    /// <summary>Staged catalogs left in place because nothing says whether their build is still running.</summary>
    public IReadOnlyList<StagedCatalog> StagedKept { get; init; } = [];

    /// <summary>For a folder build, how many deposits' derived rows this build computed, and how many it reused from an
    /// earlier build (D48 step 2b).</summary>
    public int DerivedComputed { get; init; }

    public int DerivedReused { get; init; }

    /// <summary>How long each phase of the build took, in order, so a slow publish says where its time went.</summary>
    public IReadOnlyList<KeyValuePair<string, TimeSpan>> Timings { get; init; } = [];

    public IReadOnlyList<CatalogCheck> FailedChecks => Checks.Where(c => !c.Ok).ToList();
}

/// <summary>A derived table's or view's meaning, for the MCP describe tool.</summary>
public sealed record DerivedDoc(string Description, IReadOnlyDictionary<string, string> Columns);

/// <summary>
/// Build the query catalog: many immutable bundles into one DuckDB file. Ported from <c>catalog.py</c>.
/// </summary>
/// <remarks>
/// Layer 2 of the architecture (FRAMEWORK section 2, roadmap step 2). Layer 1 is the product -- the Parquet
/// bundles are what gets cited and what a release freezes -- and this layer is a <i>derived</i> artifact built
/// from them and thrown away whenever it needs rebuilding. Nothing is ever written back into a bundle, and
/// deleting the catalog loses nothing.
/// <para>Three things make it a catalog rather than a pile of Parquet:</para>
/// <list type="bullet">
/// <item><b>It is one file.</b> Tables are materialised, not views over <c>read_parquet</c>, so the catalog can
/// be copied to a server, mounted in a container or handed to an agent on its own (D1: it has to move).</item>
/// <item><b>Rows carry where they came from.</b> Every table gains <c>dataset_id</c> and <c>bundle_id</c>, so a
/// cross-dataset answer can always be traced back to the bundle that holds the evidence.</item>
/// <item><b>Cross-dataset indexes exist.</b> A bundle can answer "what is in this dataset". Only the catalog
/// can answer "which datasets have this protein", which is the question the repository exists for.</item>
/// </list>
/// <para>Like a bundle, a catalog is content-addressed on what went into it -- the bundle ids, the schema
/// version and the builder version -- so rebuilding from the same bundles is a no-op, and a catalog that is
/// cited alongside a release can be checked against the bundles it claims to hold.</para>
/// <para>Every SQL statement is the Python's, run on the same DuckDB engine version (DuckDB.NET 1.5.5 ships
/// DuckDB 1.5.5), so the work is done where the Python did it: in SQL.</para>
/// </remarks>
public static partial class CatalogBuilder
{
    /// <summary>Bumped when a build produces a different catalog from the same bundles.</summary>
    /// <remarks>Part of the content hash, so a change to the builder gives every catalog a new id even from
    /// the same bundles. Separate from the package version on purpose: a change to what <c>build</c> writes
    /// must re-id catalogs, and must NOT re-id bundles holding byte-identical rows from an unchanged ingest
    /// path. "2" added the study layer's tables; "3" fills them -- a study bundle's rows, their two provenance
    /// columns and <c>catalog_study_bundles</c>; "4" adds <c>search_modifications_placed</c>; "5" adds
    /// <c>dataset_overview.enrichment_mixed</c> (G63); "6" loads engine artefacts (<c>gene_resolutions</c>,
    /// G64) and <c>catalog_engine_artefacts</c>; "7" makes the contaminant label per dataset
    /// (<c>protein_datasets.is_contaminant</c>, <c>protein_index.n_datasets_contaminant</c>);
    /// "8" adds <c>samples.&lt;column&gt;_name</c> beside each term-only sample column (G74); "9" loads go's
    /// engine artefacts into <c>protein_localizations</c>, <c>organelle_term_categories</c> and
    /// <c>annotation_sources</c>, with a go coverage check and <c>catalog_tables.kind</c>
    /// <c>engine:go.annotate_groups</c> (G86); "10" adds <c>dataset_annotations</c>, the producer's NON-content
    /// manifest fields taken from the manifest the build is given, and hashes them into the catalog id (G84), and
    /// <c>run_exclusions</c> from the same manifest's <c>excluded_runs</c> (G85). G85 did not bump it: "10" was
    /// unreleased when G85 joined it (1.1.0 carries both), so no published catalog says "10" without the table, and
    /// the exclusions themselves are hashed into the id, which moves whenever they do. The discovery census
    /// (<c>dataset_candidates</c> from the manifest's <c>candidates</c> TSV) joined "10" on the
    /// same reasoning: still unreleased, the census file's sha256 is hashed into the id when there is one, and a
    /// manifest naming none builds the catalog -- and the id -- it built before. "11" adds
    /// <c>dataset_restrictions</c> and <c>dataset_overview.restrictions</c> from the manifest's <c>restrictions</c>,
    /// and the aging layer's design tables (0.6.0). "12" adds the folder layout (views
    /// over the store's Parquet, versioned files, <c>latest.json</c>; D48 step 1) and <c>catalog_meta.release_id</c>,
    /// <c>layout</c> and <c>data_root</c>. "13" leaves PSMs in the bundles (no <c>psms</c> or <c>psms_1pct</c>; D48 step
    /// 2): <c>dataset_overview</c>'s two PSM counts are the ones each bundle recorded at ingest. Inside a
    /// <see cref="SchemaContract.Python0320"/> scope it stays "8", and go and the annotations are left
    /// out, so a parity build is still what Python 0.32.0 built. Same principle as
    /// <c>manifest.CONTENT_FIELDS</c> one level down -- an id moves when its own content moves, and not
    /// otherwise. "14" (1.4.0) reads schema 0.0.16 bundles (<c>assay_runs</c>, pooled assays; <c>n_quant_values</c>
    /// counts every value, <c>dataset_annotations.operator_sdrf</c>) and loads the ptmQtl engines' artefacts into
    /// <c>ptm_pairs</c> and <c>trait_effects</c>, with a catalog column <c>artefact_id</c> on both and NULL
    /// <c>dataset_id</c> / <c>bundle_id</c> on pooled rows (<c>CatalogPtmQtl.cs</c>). The engines were built as "11"
    /// on their own branch and never released under it. "15" (1.4.1) judges each bundle's reconciliation at build
    /// against the bound its producer's file format leaves (<c>CatalogReconciliation.cs</c>):
    /// <c>catalog_reconciliation</c>, <c>catalog_bundles.reconciliation_explained</c>, and
    /// <c>reconciliation_failed</c> naming only unexplained checks. "16" (1.4.5) serves split deposits:
    /// <c>dataset_overview.accession</c>, <c>split_group</c> and <c>split_reason</c> (the manifest's, also in
    /// <c>dataset_annotations</c>), the <c>deposits</c> table, <c>protein_index</c>'s and <c>peptide_index</c>'s
    /// <c>n_datasets*</c> counting deposits, the census matched by accession, and a <c>split</c> check refusing a deposit
    /// served both whole and in parts. "17" (unreleased; D78, replacing D55) makes <c>peptidoforms_1pct</c> follow each
    /// search's <c>datasets.confidence_rule</c>, its own identification filter, which for every search up to 1.1.14 is
    /// format 16's rule, and adds <c>dataset_overview.confidence_rule</c> beside <c>n_peptidoforms_1pct</c>. "17", still unreleased, also copies the registered orthology snapshot into
    /// <c>orthology_species</c>, <c>orthology_genes</c>, <c>gene_orthologs</c> and <c>gene_ortholog_status</c>, and derives
    /// <c>protein_orthologs</c> from them (<c>CatalogOrthology.cs</c>), with <c>engine-consistency</c> checks and a sha256
    /// check of the snapshot's files; the five tables are in every catalog, empty when no snapshot is registered. "17" also
    /// stops storing GO per bundle (<c>CatalogGo.cs</c>): <c>go.annotate_groups</c>' artefacts are never served, go's three
    /// reference engines are copied into <c>go_accession_terms</c>, <c>go_terms</c>, <c>go_closure</c>,
    /// <c>go_term_categories</c> and <c>go_group_members</c>, and <c>protein_localizations</c>,
    /// <c>organelle_term_categories</c>, <c>annotation_sources</c> and the new <c>go_group_status</c> are derived from them
    /// (kind <c>derived</c>), with the same rows go's definition gives. "17" was released in PXReprise 1.0.0. "18" adds the
    /// differential layer (<c>CatalogDifferential.cs</c>; our 145, PXR-R85): seven tables filled from
    /// <c>differential.register</c>'s artefacts, in every catalog, empty when no stage is registered for a served bundle.
    /// "19" serves a DIA dataset's 1% rows (<c>peptidoforms_1pct</c> reads the DIA rule, which format 18 passed nothing by;
    /// <c>precursors_1pct</c>, <c>dataset_overview.n_precursors_1pct</c>, a <c>quant_scale</c> of its own and <c>dia</c> checks,
    /// <c>CatalogDia.cs</c>), adds <c>modification_categories</c> with <c>mzlib_category</c> and <c>sequence_window</c> on
    /// <c>ptm_sites_by_chemistry</c> (PXR-R55), adds <c>age_effects_by_lifespan</c> over aging's layer 0.8.0, and counts the
    /// protein groups of a DIA dataset that has none stored as NULL, not 0 (PXR-R98). It also files the 1% counts and the ID
    /// rate of a search by MetaMorpheus 1.1.15 or later, and adds <c>metrics.definition_version</c>
    /// (<c>CatalogFilterCounts.cs</c>). It serves each search's own <c>QuantificationMethods.md</c> in <c>quantification_methods</c>
    /// (<c>CatalogQuantificationMethods.cs</c>; QuantProject DATAREPO-M1). "19" also serves Reactome as GO is served
    /// (<c>CatalogReactome.cs</c>; kegg's <c>kegg:DEF-REACTOME-MEMBERSHIP v2</c>): kegg's two engines are copied into
    /// <c>reactome_pathways</c>, <c>reactome_hierarchy</c>, <c>reactome_ancestors</c>, <c>reactome_membership</c>,
    /// <c>reactome_species</c> and <c>kegg_gene_links</c>, and <c>protein_reactome</c>, <c>reactome_group_status</c> and
    /// <c>reactome_group_pathways</c> are derived from them and go's member resolution; the nine tables are in every catalog,
    /// empty when no Reactome release is served. "19" was released in PXReprise 1.2.0. "20" adds <c>peptidoforms_1pct.n_psms_1pct</c>, the
    /// spectra of a peptidoform that pass the search's own rule (<c>CatalogPeptidoformPsms.cs</c>; aging REQ-DATAREPO-9), with a check,
    /// and fills <c>differential_results.genes</c> from <c>protein_groups</c> where mzLib wrote none. "20" was released in PXReprise 1.4.3. "21" adds
    /// <c>dia_co_eluting_forms</c> and <c>precursors_1pct.co_elutes_with_unmodified</c> (<c>CatalogCoElutingForms.cs</c>; PXR-R101), and
    /// <c>differential_results.n_individuals_numerator</c> and <c>n_individuals_denominator</c> (mzLib #1711). Its
    /// <c>definitions</c> hold QuantProject's layout definitions (<c>CatalogFilterCounts.cs</c>). "21" was released in PXReprise 1.5.0. "22" adds <c>dataset_checks</c>,
    /// <c>dataset_fitness</c> and <c>dataset_overview.checks</c> (<c>CatalogDatasetChecks.cs</c>; aging REQ-DATAREPO-8), and
    /// <c>reactome_pathway_sizes</c>, <c>reactome_dataset_pathways</c> and <c>reactome_pathway_size_range</c> (<c>CatalogReactomeCounts.cs</c>; REQ-DATAREPO-12), and
    /// <c>protein_names</c> (<c>CatalogProteinNames.cs</c>; REQ-DATAREPO-10).</remarks>
    public static string CatalogVersion => SchemaContract.IsPython0320 ? "8" : "22";

    /// <summary>Bundle tables a catalog does not hold. PSMs are archived per deposit, never in a catalog (PXReprise's
    /// public-data contract, rule 3; D48 step 2): they are 82% of a store's bytes, and nothing served from a catalog
    /// needs a row of them, only their counts, which each bundle recorded at ingest. A Python 0.32.0 parity build keeps
    /// them, as 0.32.0 did.</summary>
    public static IReadOnlySet<string> LeftInBundles => SchemaContract.IsPython0320 ? NoTables : PsmTables;

    private static readonly IReadOnlySet<string> NoTables = new HashSet<string>(StringComparer.Ordinal);
    private static readonly IReadOnlySet<string> PsmTables = new HashSet<string>(StringComparer.Ordinal) { "psms" };

    /// <summary>Whether this build loads go's artefacts: always, except when reproducing Python 0.32.0, which had
    /// no go engine.</summary>
    private static bool GoActive => !SchemaContract.IsPython0320;

    /// <summary>Whether this build writes <c>dataset_annotations</c> and hashes it (G84): always, except when
    /// reproducing Python 0.32.0, whose catalogs carried no manifest prose.</summary>
    private static bool AnnotationsActive => !SchemaContract.IsPython0320;

    /// <summary>The derived table holding each dataset's non-content manifest fields (G84).</summary>
    public const string AnnotationsTable = "dataset_annotations";

    /// <summary>The <see cref="DatasetEntry.NonContentFields"/> that <c>dataset_annotations</c> carries, in column
    /// order. Every non-content field but <c>raw</c> (the source row, the container of these) is here, and a test
    /// fails on one that is in neither, so adding a manifest field means deciding whether a reader sees it.</summary>
    public static readonly IReadOnlyList<string> AnnotationFields = ["status", "reason", "notes", "flags", "provenance_schema", "sdrf", "operator_sdrf", "split_reason"];

    /// <summary>The derived table of deposits: one row per ProteomeXchange accession, naming the searches the catalog
    /// serves for it. A split deposit is searched in parts, each its own dataset keyed
    /// <c>&lt;accession&gt;-&lt;group&gt;</c> (G95); every other deposit is one dataset under its bare accession.</summary>
    public const string DepositsTable = "deposits";

    /// <summary>The PRIDE record tables, read at build from the records the operator fetched beside the bundles
    /// (<see cref="PrideRecords"/>; 1.5.0 item 12). Keyed by the bare accession.</summary>
    public const string DepositRecordsTable = "deposit_records";
    public const string DepositContactsTable = "deposit_contacts";
    public const string DepositReferencesTable = "deposit_references";

    /// <summary>The view of runs whose raw file is in the catalog more than once, by sha256.</summary>
    public const string SharedRawFilesView = "shared_raw_files";

    /// <summary>The view of every isobaric search's design, one row per (run, channel).</summary>
    public const string IsobaricChannelsView = "isobaric_channels";

    /// <summary>The PRIDE tables, which a Python 0.32.0 parity build does not write.</summary>
    private static readonly IReadOnlySet<string> PrideTables =
        new HashSet<string>([DepositRecordsTable, DepositContactsTable, DepositReferencesTable], StringComparer.Ordinal);

    /// <summary>Views over the runs, created after the bundles are loaded; none in a Python 0.32.0 parity build.</summary>
    /// <remarks>One row per run whose raw file (<c>runs.sha256</c>) is in the catalog under another run too. A raw file's
    /// name is not its identity: one pair of deposits shares three renamed files, and PXD006815 holds one run under two
    /// animals' names. Pooling across deposits counts the same raw data once only if it can see this, and a
    /// view is computed at every read, so no one has to remember to run a query.</remarks>
    public static IReadOnlyList<KeyValuePair<string, string>> RunViews => AnnotationsActive ? RunViewBodies : [];

    /// <summary>The names of <see cref="RunViews"/>, whatever the scope: what a catalog of the current rules holds.</summary>
    public static IReadOnlyList<string> RunViewNames => RunViewBodies.Select(kv => kv.Key).ToList();

    private static readonly IReadOnlyList<KeyValuePair<string, string>> RunViewBodies =
    [
        new(DatasetFitnessView, DatasetFitnessBody()),
        new(ReactomePathwaySizeRangeView, ReactomePathwaySizeRangeBody),
        new(SharedRawFilesView,
            "WITH copies AS (SELECT sha256, count(*) AS n_copies FROM runs WHERE sha256 IS NOT NULL GROUP BY sha256 HAVING count(*) > 1) "
            + "SELECT r.sha256, r.dataset_id, split_part(r.dataset_id, '-', 1) AS accession, r.run_id, r.file_name, c.n_copies, "
            + "(SELECT list_sort(list(o.run_id)) FROM runs o WHERE o.sha256 = r.sha256 AND o.run_id <> r.run_id) AS other_run_ids, "
            + "EXISTS (SELECT 1 FROM runs o WHERE o.sha256 = r.sha256 AND o.run_id <> r.run_id "
            + "AND split_part(o.dataset_id, '-', 1) = split_part(r.dataset_id, '-', 1)) AS in_same_accession, "
            + "EXISTS (SELECT 1 FROM runs o WHERE o.sha256 = r.sha256 "
            + "AND split_part(o.dataset_id, '-', 1) <> split_part(r.dataset_id, '-', 1)) AS in_other_accession "
            + "FROM runs r JOIN copies c ON c.sha256 = r.sha256"),
        new(IsobaricChannelsView,
            "SELECT a.dataset_id, split_part(a.dataset_id, '-', 1) AS accession, a.plex, a.run_id, r.file_name, r.reporter_level, "
            + "a.channel, a.assay_id, a.sample_id, a.design_sample_type "
            + "FROM assays a JOIN runs r ON r.run_id = a.run_id JOIN datasets d ON d.dataset_id = a.dataset_id "
            + "WHERE d.quant_method = 'isobaric' AND a.assay_kind = 'run'"),
    ];

    /// <summary>The derived table of runs the build's manifest excludes from analysis (G85).</summary>
    public const string RunExclusionsTable = "run_exclusions";

    /// <summary>The <see cref="DatasetEntry.NonContentFields"/> a reader sees in <c>run_exclusions</c> rather than in
    /// <c>dataset_annotations</c>: a per-RUN fact, so one row per run joinable on <c>runs.run_id</c>, not a list in a
    /// per-dataset row that every analysis would have to unnest. Together with <see cref="AnnotationFields"/> they are
    /// every non-content field but <c>raw</c> (a test), with <see cref="RestrictionFields"/>.</summary>
    public static readonly IReadOnlyList<string> RunExclusionFields = ["excluded_runs"];

    /// <summary>The derived table of uses the build's manifest says a whole dataset is unfit for.</summary>
    public const string RestrictionsTable = "dataset_restrictions";

    /// <summary>The <see cref="DatasetEntry.NonContentFields"/> a reader sees in <c>dataset_restrictions</c> and in
    /// <c>dataset_overview.restrictions</c>: a fixed vocabulary, so a filter can be written on it, which a note in
    /// <c>notes</c> cannot be.</summary>
    public static readonly IReadOnlyList<string> RestrictionFields = ["restrictions"];

    /// <summary>The <see cref="DatasetEntry.NonContentFields"/> no catalog table carries, each with the reason. With
    /// <see cref="AnnotationFields"/>, <see cref="RunExclusionFields"/> and <see cref="RestrictionFields"/> they are every
    /// non-content field but <c>raw</c> (a test).</summary>
    public static readonly IReadOnlyDictionary<string, string> NotCarriedFields = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["delivery"] = "the batch's own record of its ingest, and a catalog is built from delivered bundles only: every dataset it serves was delivered",
        ["delivered_utc"] = "when the batch recorded that ingest: the batch's state, not the dataset's",
    };

    /// <summary>The package version a catalog id hashes and <c>catalog_meta.builder_version</c> records
    /// (Python's <c>__version__</c>): this assembly's informational version, without build metadata.</summary>
    public static readonly string PackageVersion = BundleWriter.PackageVersion;

    /// <summary><c>study.STUDY_BUNDLE_MANIFEST</c>, from the study writer.</summary>
    public const string StudyBundleManifest = StudyWriter.StudyBundleManifest;

    /// <summary><c>study.STUDY_DIR</c>, from the study writer: where study bundles live in the store.</summary>
    public const string StudyDir = StudyWriter.StudyDir;

    /// <summary>Provenance columns prepended to every table. <c>dataset_id</c> is re-derived from the bundle
    /// rather than trusted from the row, so a table without one (proteins, definitions) still gets it.</summary>
    public static readonly IReadOnlyList<string> ProvenanceColumns = ["dataset_id", "bundle_id"];

    /// <summary>Provenance columns prepended to every STUDY table.</summary>
    /// <remarks>Deliberately not <see cref="ProvenanceColumns"/>: <c>dataset_id</c> there is a fact about the
    /// bundle, and a study bundle spans datasets -- an <c>age_effect_meta</c> row is pooled across several by
    /// construction, so stating one would be false. Study tables that <i>are</i> per dataset keep their own
    /// <c>dataset_id</c> column, which is a fact about the row instead.</remarks>
    public static readonly IReadOnlyList<string> StudyProvenanceColumns = ["study_layer", "study_bundle_id"];

    /// <summary>Provenance columns prepended to every ENGINE table (G64).</summary>
    /// <remarks>Not <c>dataset_id</c>: an engine artefact is keyed on its inputs, not on a dataset -- one logs
    /// resolution serves every dataset that searched the same database -- so stating a dataset would be false.
    /// Join through the table's own keys.</remarks>
    public static readonly IReadOnlyList<string> EngineProvenanceColumns = ["engine", "artefact_id"];

    /// <summary>Tables the catalog builds itself. They are not in the schema: they describe the catalog, not
    /// the science, and a caller can tell them apart by this prefix.</summary>
    public static readonly IReadOnlyList<string> CatalogTables =
    [
        "catalog_meta",
        "catalog_bundles",
        ReconciliationTable,
        "catalog_study_bundles",
        "catalog_engine_artefacts",
        "catalog_tables",
        "catalog_checks",
    ];

    /// <summary>Derived cross-dataset tables. These are the reason the catalog exists.</summary>
    public static readonly IReadOnlyList<string> DerivedTables =
    [
        "dataset_overview",
        "protein_index",
        "protein_datasets",
        "peptide_index",
        "search_modifications_placed",
        "dataset_databases",
        "protein_genes",
        AnnotationsTable,
        RunExclusionsTable,
        RestrictionsTable,
        DepositsTable,
        DepositRecordsTable,
        DepositContactsTable,
        DepositReferencesTable,
        ModificationCategoriesTable,
        QuantificationMethodsTable,
        CoElutingFormsTable,
        DatasetChecksTable,
    ];

    /// <summary>Views that apply the producing search engine's acceptance rule, so no caller has to restate
    /// it. <c>{t}</c> is the producer's threshold.</summary>
    /// <remarks>
    /// The rule is target, <c>q_value</c> at or below 1% <b>and</b> <c>q_value_notch</c> at or below 1% where
    /// there is one, <b>and</b> -- for PSMs -- a notch that actually resolved (aging thread 008, worth 12 rows
    /// out of 26,594 on PXD036557); for protein groups, anything not a decoy -- contaminants count -- with a
    /// group q-value at or below 1%. It is the same rule <c>sources.identifications.producer_counts</c> and
    /// <c>sources.quant.accepted_group_count</c> apply when a bundle reconciles itself.
    /// <para><b>It is an acceptance rule, not a reproduction of MetaMorpheus's own count.</b> aging published
    /// it as a recipe for rebuilding <c>aging:DEF-PSM-1PCT</c> from <c>AllPSMs.psmtsv</c>; it is exact on
    /// PXD036557 and six short of 183,029 on PXD032202. The canonical number stays the
    /// producer's <c>results.txt</c> summary line, which is what <c>metrics</c> holds and what the
    /// reconciliation compares against; these views are how the catalog selects <i>rows</i>, and on a dataset
    /// where the predicate is imperfect they will differ from the canonical count by a small margin and the
    /// <c>count_mismatch</c> finding will say by how much.</para>
    /// <para><b>From catalog format 17, <c>peptidoforms_1pct</c> reads each search's own 1% rule</b>
    /// (<see cref="PeptidoformsConfidenceRule"/>): the filter its results.txt names, as the ingest recorded it in
    /// <c>datasets.confidence_rule</c> (D78, which replaced D55's mzLib tier before any release carried it). For every
    /// search up to MetaMorpheus 1.1.14 that is the q-value rule above, so it reads what format 16 read. The
    /// reconciliation keeps the q-value rule for peptidoforms (<c>CatalogReconciliation</c>).</para>
    /// </remarks>
    public static IReadOnlyList<KeyValuePair<string, string>> AcceptedViews =>
    [
        new("psms_1pct",
            "SELECT * FROM psms WHERE target_decoy = 'target' AND q_value <= {t} "
            + "AND (q_value_notch IS NULL OR q_value_notch <= {t}) "
            + "AND coalesce(notch_ambiguous, false) = false"),
        new("peptidoforms_1pct", SchemaContract.IsPython0320 ? PeptidoformsQValueRule : PeptidoformsConfidenceRule),
        new("protein_groups_1pct",
            "SELECT * FROM protein_groups WHERE target_decoy <> 'decoy' AND q_value <= {t}"),
        new(PrecursorsOnePercentView, PrecursorsOnePercentRule),
    ];

    /// <summary><c>peptidoforms_1pct</c> up to catalog format 16 (datarepo 1.4.5), and in a parity catalog of Python
    /// 0.32.0's schema, which records no rule: the q-value rule for every search.</summary>
    private const string PeptidoformsQValueRule =
        "SELECT * FROM peptidoforms WHERE target_decoy = 'target' AND best_q_value <= {t} "
        + "AND (best_q_value_notch IS NULL OR best_q_value_notch <= {t})";

    /// <summary><c>peptidoforms_1pct</c> from catalog format 17 (D78): each search's own 1% rule, as the ingest recorded
    /// it in <c>datasets.confidence_rule</c> and applied it to <c>peptidoform_ions</c>: a target, and the rule's test at or
    /// below the threshold (<see cref="Identifications.PassesRuleSql"/>, the one predicate ptmQtl's S7 also reads).</summary>
    /// <remarks>A NULL value fails. So does a rule this text does not name: it passes nothing rather than falling back on
    /// another column, since a fallback would read a q-value the search's filter did not name. A rule left out of it
    /// serves a dataset as having no peptide at all (format 18 did, for DIA), so a test names every value of the schema's
    /// <c>ConfidenceRule</c> here.</remarks>
    private static readonly string PeptidoformsConfidenceRule =
        "SELECT p.* FROM peptidoforms p JOIN datasets d ON d.dataset_id = p.dataset_id "
        + "WHERE p.target_decoy = 'target' AND CASE d.confidence_rule "
        + string.Concat(Identifications.RuleValues.Select(r => $"WHEN '{r}' THEN {Identifications.PassesRuleSql(r, "p.best_", "{t}")} "))
        + DiaPeptidoformRule + "ELSE false END";

    /// <summary>The <see cref="AcceptedViews"/> this build creates: those over a table it holds. <c>psms_1pct</c>'s rule
    /// stays written above, as the specification the ingest's own count is tested against.</summary>
    private static IEnumerable<KeyValuePair<string, string>> CatalogedAcceptedViews =>
        AcceptedViews.Where(kv => !LeftInBundles.Contains(kv.Key[..^"_1pct".Length]) && SchemaContract.TableInForce(kv.Key[..^"_1pct".Length]));

    /// <summary>Views that restate a table at a coarser grain than it is stored at, so a caller never has to.</summary>
    /// <remarks>
    /// <c>ptm_sites</c> is keyed on the search engine's own name for a modification, which is the grain the
    /// engine measured at and the only grain at which every site can be represented. One
    /// chemistry can reach a dataset under two names -- <c>Phosphorylation on S</c> from the search's
    /// variable-mod list and <c>Phosphoserine on S</c> from a UniProt annotation are the same thing -- so the
    /// stored table splits a handful of sites that a UNIMOD-keyed table merged: 2 in PXD027318 and 3 in
    /// PXD032202, out of 20,044 and 13,527. This view puts them back together.
    /// <para>The split is finer, not wrong, and this view is the proof: grouping the stored table this way
    /// reproduces the UNIMOD-keyed table exactly. Storing the merged row instead would have been storing
    /// coarser than the measurement, which is the half of the grain rule that is easiest
    /// to break without noticing.</para>
    /// <para>A site whose chemistry has no UNIMOD term groups on its name instead, so two different unmapped
    /// chemistries on one residue stay two rows. <c>_site_key_name</c> forbids ':' in a name, which is what
    /// makes <c>coalesce</c> safe: a name can never be mistaken for an accession.</para>
    /// <para>From catalog format 19 it also carries the site's <c>sequence_window</c> and its <c>mzlib_category</c>
    /// (PXR-R55, <see cref="ModificationCategoriesTable"/>). Each is NULL where the row's names disagree, never one
    /// picked.</para>
    /// </remarks>
    public static IReadOnlyList<KeyValuePair<string, string>> GrainViews =>
    [
        new("ptm_sites_by_chemistry", SchemaContract.IsPython0320
            ? "SELECT dataset_id, protein_accession, position, residue, modification, "
              + "       coalesce(modification, modification_name) AS chemistry_key, "
              + "       count(*) AS n_names, list(DISTINCT modification_name) AS modification_names, "
              + "       sum(n_psms) AS n_psms, min(best_q_value) AS best_q_value, "
              + "       min(best_ambiguity_level) AS best_ambiguity_level, "
              + "       max(target_decoy) AS target_decoy "
              + "FROM ptm_sites "
              + "GROUP BY dataset_id, protein_accession, position, residue, modification, chemistry_key"
            : "SELECT s.dataset_id, s.protein_accession, s.position, s.residue, s.modification, "
              + "       coalesce(s.modification, s.modification_name) AS chemistry_key, "
              + "       CASE WHEN min(c.mzlib_category) = max(c.mzlib_category) AND count(c.mzlib_category) = count(*) "
              + "            THEN min(c.mzlib_category) END AS mzlib_category, "
              + "       list_sort(list(DISTINCT c.mzlib_category) FILTER (c.mzlib_category IS NOT NULL)) AS mzlib_categories, "
              + "       CASE WHEN min(s.sequence_window) = max(s.sequence_window) THEN min(s.sequence_window) END AS sequence_window, "
              + "       count(*) AS n_names, list_sort(list(DISTINCT s.modification_name)) AS modification_names, "
              + "       sum(s.n_psms) AS n_psms, min(s.best_q_value) AS best_q_value, "
              + "       min(s.best_ambiguity_level) AS best_ambiguity_level, "
              + "       max(s.target_decoy) AS target_decoy "
              + $"FROM ptm_sites s LEFT JOIN {ModificationCategoriesTable} c "
              + "       ON c.dataset_id = s.dataset_id AND c.modification_name = s.modification_name "
              + "GROUP BY s.dataset_id, s.protein_accession, s.position, s.residue, s.modification, chemistry_key"),
    ];

    /// <summary>Each modification name's mzLib category, per dataset (PXR-R55): the part of MetaMorpheus's own name before
    /// the colon, <c>Common Biological</c> in <c>[Common Biological:Phosphorylation on S]</c>.</summary>
    /// <remarks>It is read from <c>peptidoforms.engine_full_sequences</c>, which every bundle holds, so it costs no
    /// re-ingest (D32), and it is mzLib's category, not a table of ours (D45). A site whose name no stored peptidoform
    /// carries has none: 151 of aging's 11,454,027 sites (2026-12-07).</remarks>
    public const string ModificationCategoriesTable = "modification_categories";

    /// <summary><see cref="ModificationCategoriesTable"/>'s rows. A name may hold brackets (<c>Metal:Cu[I] on D</c>), so the
    /// pattern takes one nested pair; a name may hold a colon (<c>Unimod:NEM:2H(5) on C</c>), so it is cut at the first.
    /// A name in two categories in one dataset gets NULL, and a check says so (<see cref="ModificationCategoryCheck"/>).</summary>
    private const string ModificationCategoriesSelect = @"        SELECT
            dataset_id,
            bundle_id,
            substr(token, strpos(token, ':') + 1)                             AS modification_name,
            CASE WHEN count(*) = 1
                 THEN min(substr(token, 1, strpos(token, ':') - 1)) END       AS mzlib_category
        FROM (
            SELECT DISTINCT dataset_id, bundle_id,
                   unnest(regexp_extract_all(full_sequence, '\[((?:[^\[\]]|\[[^\[\]]*\])*)\]', 1)) AS token
            FROM (SELECT dataset_id, bundle_id, unnest(engine_full_sequences) AS full_sequence FROM peptidoforms)
        )
        WHERE strpos(token, ':') > 1
        GROUP BY ALL
";

    /// <summary>The names two categories claim in one dataset: a row that always passes, so a class that cannot be decided
    /// is said and never guessed. None on aging's 229 bundles, so there is a row only when there is something to say.</summary>
    private static List<CatalogCheck> ModificationCategoryCheck(DuckDBConnection con)
    {
        if (SchemaContract.IsPython0320) return [];
        var undecided = Query(con, $"SELECT dataset_id, modification_name FROM {ModificationCategoriesTable} WHERE mzlib_category IS NULL ORDER BY 1, 2")
            .Select(r => $"{r[0]} {r[1]}").ToList();
        return undecided.Count == 0 ? []
            : [new CatalogCheck($"{ModificationCategoriesTable} (names in several mzLib categories)", "modification_category", true, undecided.Count, 0,
                $"mzlib_category is NULL for them: {string.Join(", ", undecided)}")];
    }

    /// <summary>Views over a study layer's tables, created once they exist (catalog format 19).</summary>
    /// <remarks><c>age_effects_by_lifespan</c> (aging DATAREPO-92, <c>aging:DEF-AGE-EFFECT-META v1.5</c> section 6.4): a slope's
    /// change per tenth of the species' own lifespan, beside its change per decade. Slopes only: a stage contrast's
    /// <c>beta</c> is a difference between two groups, so scaling it by a lifespan would be a wrong number.</remarks>
    public static IReadOnlyList<KeyValuePair<string, string>> StudyViews => SchemaContract.IsPython0320 ? [] : StudyViewBodies;

    /// <summary>The names of <see cref="StudyViews"/>, whatever the scope: what a catalog of the current rules holds.</summary>
    public static IReadOnlyList<string> StudyViewNames => StudyViewBodies.Select(kv => kv.Key).ToList();

    private static IReadOnlyList<KeyValuePair<string, string>> StudyViewBodies =>
    [
        new("age_effects_by_lifespan",
            "SELECT *, "
            + string.Join(", ", new[] { "beta", "se", "ci_low", "ci_high" }.Select(c => $"{c} * reference_lifespan_years / 100 AS {c}_per_tenth_lifespan"))
            + " FROM age_effects WHERE effect_kind = 'slope'"),
    ];

    /// <summary>Point-lookup indexes. Built only where the column exists and is not a list: DuckDB's ART index
    /// does not accept list types, and the list columns are covered by the derived tables instead.</summary>
    public static readonly IReadOnlyList<(string Table, string Column)> IndexColumns =
    [
        ("psms", "run_id"),
        ("psms", "peptidoform"),
        ("psms", "base_sequence"),
        ("psms", "usi"),
        ("peptidoforms", "base_sequence"),
        ("peptidoforms", "peptidoform"),
        ("peptidoforms", "protein_group_id"),
        ("protein_groups", "protein_group_id"),
        ("proteins", "protein_accession"),
        ("proteins", "gene"),
        ("ptm_sites", "protein_accession"),
        ("ptm_sites", "modification"),
        // The queryable identity of a site whose chemistry has no UNIMOD term.
        ("ptm_sites", "modification_name"),
        ("quant_values", "feature_id"),
        ("quant_values", "assay_id"),
        ("assays", "sample_id"),
        ("runs", "dataset_id"),
        ("metrics", "name"),
        ("findings", "code"),
        ("protein_index", "protein_accession"),
        ("protein_datasets", "protein_accession"),
        ("peptide_index", "base_sequence"),
        // The orthology tables (CatalogOrthology.cs): "every ortholog of protein X" starts from an accession or a gene.
        (ProteinOrthologsTable, "protein_accession"),
        (GeneOrthologsTable, "gene"),
        (GeneOrthologStatusTable, "gene_id"),
        // go's reference tables (CatalogGo.cs): "the GO terms of protein X" starts from an accession.
        (GoAccessionTermsTable, "accession"),
        (GoGroupMembersTable, "accession"),
        // kegg's Reactome tables (CatalogReactome.cs): "the pathways of protein X" starts from an accession.
        (ReactomeMembershipTable, "accession"),
        (ProteinReactomeTable, "protein_accession"),
        (ProteinNamesTable, "accession"),
    ];

    /// <summary><c>peptidoforms_1pct</c>'s description: its rule (D78, <see cref="PeptidoformsConfidenceRule"/>), and that
    /// it is not the producer's peptide count.</summary>
    private const string PeptidoformsOnePercentDoc =
        "`peptidoforms` at 1% under each search's own identification filter, the one its results.txt names, as "
          + "`datasets.confidence_rule` records it: target only, and at or below 0.01 as the search cuts. "
          + "`q_value_and_notch` (every MetaMorpheus up to 1.1.14): `best_q_value`, and `best_q_value_notch` where there "
          + "is one. `q_value_notch`: `best_q_value_notch` (`best_q_value` where there is none). `q_value`: `best_q_value`. "
          + "`pep_q_value`: `best_pep_q_value`. `pep_q_value_or_notch`: the PEP q-value where it is between 0 and 1, else "
          + "the notch. `dia_q_value` (a DIA library search): `peptide_q_value`. A row with no value for its rule fails. For "
          + "a DDA search it is the test the ingest applied to `peptidoform_ions`, "
          + "so the two hold the same peptidoforms wherever the search left the AllPeptides.psmtsv the ions are read from. "
          + "Contaminants are left out. **It is not the producer's own peptide count:** that is in `metrics` "
          + "(`name = 'peptides'`, `scope = 'dataset'`; a DIA search has none); `dataset_overview.n_peptidoforms_1pct` counts this view. For "
          + "every search up to 1.1.14 this is the rule datarepo 1.4.5 used. Compare counts across datasets on one rule "
          + "(`confidence_rule`) and one MetaMorpheus release (`datasets.search_engine_version`).";

    /// <summary>The sentence <c>dataset_overview</c>'s description gains at catalog format 17: one count is not
    /// reconciled against the producer.</summary>
    internal const string OverviewPeptidoformException =
        "`n_peptidoforms_1pct` is the exception from catalog format 17: it counts `peptidoforms_1pct`, which follows "
        + "each search's own identification filter (`confidence_rule`), and is not reconciled against the producer's count. ";

    /// <summary><c>dataset_overview.n_peptidoforms_1pct</c>'s description, which Python 0.32.0 never gave it.</summary>
    internal const string OverviewPeptidoformsDoc =
        "Target peptidoforms in `peptidoforms_1pct`: those that pass the search's own filter, as `confidence_rule` names "
        + "it, at or below 0.01. Not the producer's peptide count, which is in `metrics` (`name = 'peptides'`, "
        + "`scope = 'dataset'`; a DIA search has none).";

    /// <summary>What the derived tables and views MEAN, for <c>datarepo mcp</c>'s describe tool.</summary>
    /// <remarks>
    /// These tables exist in no LinkML schema -- <c>build</c> invents them -- so the schema docs cannot describe
    /// them and for one release nothing did. That was not cosmetic. <c>protein_index</c> and the <c>_1pct</c>
    /// views are the tables <c>search</c> answers from and the ones an agent is steered to first, and an
    /// undocumented column gets read as whatever its name suggests: agents took <c>n_datasets_1pct</c> for
    /// "identified at 1% FDR" and reported 879 of 9,130 accession/dataset pairs as protein-level identifications
    /// that are not in <c>protein_groups_1pct</c> at all.
    /// <para>Kept here rather than in the MCP server so a description sits beside the SQL that produces it, and
    /// the tests fail if a derived table or view has no entry: adding one means writing down what it means.</para>
    /// </remarks>
    public static readonly IReadOnlyDictionary<string, DerivedDoc> DerivedDocs = new Dictionary<string, DerivedDoc>(StringComparer.Ordinal)
    {
        ["dataset_overview"] = new(
            "One row per dataset: its axes and its headline counts. The counts are the numbers the "
            + "bundle reconciled against the producer's own summary, so they agree with the bundle "
            + "by construction -- where they disagree with the PRODUCER, a `count_mismatch` finding "
            + "says by how much, and the producer's number stays canonical. " + OverviewPeptidoformException
            + "A dataset is one SEARCH: a "
            + "deposit searched in parts (a split, e.g. one search per species) has a row per part, so count "
            + "DEPOSITS by `accession` (or read `deposits`), never by counting rows.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["accession"] = "The ProteomeXchange accession of the deposit this dataset was searched from: the "
                    + "`dataset_id` itself, or for one search of a split deposit (`<accession>-<group>`) the part before "
                    + "the `-`. PRIDE knows the deposit by it, and every USI names it.",
                ["split_group"] = "For one search of a split deposit, the group its key names (`mouse` in "
                    + "`PXD027754-mouse`); NULL for a deposit searched whole. The other searches of the deposit are the "
                    + "rows with the same `accession`.",
                ["split_reason"] = "Why the producer split the deposit, from the manifest the build was given: "
                    + SplitReasonsNamed() + ". NULL for a deposit searched whole, and for a split "
                    + "search whose manifest entry states no reason (or that has no entry), which is not stated, never "
                    + "'no reason'.",
                ["n_psms_1pct"] = "Target PSMs passing the producer's acceptance rule, as the ingest counted them "
                    + "(`bundle.json` reconciliation `psms_target_1pct`). The PSMs themselves stay in the dataset's bundle "
                    + "(`psms.parquet`), not in the catalog. NULL for a DIA dataset, which has no PSMs (count "
                    + "`n_precursors_1pct`), and when the bundle recorded no such count.",
                ["n_psms_all"] = "Every PSM row the dataset's bundle holds, decoys and above-threshold matches included "
                    + "(`bundle.json`'s `psms` count). NULL for a DIA dataset, which has no PSMs.",
                ["n_peptidoforms_1pct"] = OverviewPeptidoformsDoc,
                ["n_precursors_1pct"] = "For a DIA dataset, the target precursors (a peptidoform at one charge) in "
                    + "`precursors_1pct`, each counted once however many runs it was found in. NULL for a DDA dataset. A DIA "
                    + "dataset's precursors and a DDA dataset's PSMs are different things: never compare the two counts. Nor is it "
                    + "`metrics`' `precursors`, which counts isotope envelopes, identified or not.",
                ["quant_scale"] = "The scale this dataset's quantities are on (DATAREPO-88 b): `label_free_apex` (a DDA label-free "
                    + "search: FlashLFQ's MS1 apex); `dia_fragment_area` (a DIA search: summed MS2 fragment areas); for an isobaric "
                    + "search `reporter_ms2` or `reporter_ms3` (where every run's `runs.reporter_level` agrees), "
                    + "`reporter_level_mixed` (they differ) or `reporter_level_not_recorded` (any run's is unknown); NULL for any "
                    + "other method. **Never pool values across `quant_scale`**, and one scale does not make two datasets' values "
                    + "comparable either; effects may be combined under "
                    + "`aging:DEF-AGE-EFFECT-META` v1.4, TMT read at MS3 only, with one method term per dataset. A dataset "
                    + "`reporter_level_mixed` or `reporter_level_not_recorded` is on neither track.",
                ["confidence_rule"] = "The search's 1% rule, as `datasets.confidence_rule` records it: the identification "
                    + "filter its results.txt names, which `n_peptidoforms_1pct` counted on. `q_value_and_notch` for every "
                    + "MetaMorpheus up to 1.1.14; from 1.1.15 the filter the search was set to (`q_value_notch`, `q_value`, "
                    + "`pep_q_value`, or `pep_q_value_or_notch` where PEP trained for only some peptides); `dia_q_value` for a "
                    + "DIA library search. Two datasets' "
                    + "peptide counts on different rules rest on different q-values.",
                ["n_protein_groups_1pct"] = "Protein groups at 1% group-level FDR, contaminants included. " + NoProteinGroupsDoc,
                ["unique_peptides_scope"] = "What `protein_groups.unique_peptides` and `shared_peptides` count in this dataset, "
                    + "decided by the MetaMorpheus release that searched it: `database` before 1.1.13 (a peptide no other "
                    + "protein in the searched databases has), `protein_group` from 1.1.13 (no other protein GROUP has it; "
                    + "QuantProject DEF-PROT-UNIQUE). Group-level counts are never lower. Never compare, pool or threshold "
                    + "the two across datasets of different scope. NULL: another engine, or a version that does not parse.",
                ["n_ptm_sites"] = "Rows in `ptm_sites`, at any ambiguity level, contaminants included." + ReagentSitesDoc,
                ["n_quant_values"] = "Rows in `quant_values` for this dataset: per-run values and, from 1.4.0, design "
                    + "samples' pooled values (`assays.assay_kind`), every definition together. A size, not a measure: "
                    + "never compare it across definitions.",
                ["n_open_findings"] = "Findings at severity warning or error. Read them before quoting "
                    + "any number from this row." + LowCoreUseDoc,
                ["restrictions"] = "The uses the producer says this whole dataset is UNFIT for, e.g. "
                    + "`protein_statistics` or `occupancy`, sorted; each one's reason is in `dataset_restrictions`. "
                    + "READ IT before using a number from the dataset. Empty when the manifest entry restricts "
                    + "nothing; NULL when the build's manifest has no entry for the dataset, which is not stated, "
                    + "never 'no restriction'.",
                ["checks"] = "Each registered check with this dataset's state for it, e.g. `age_run_order: caution`. "
                    + "`not_checked` is not approval. The reasons are in `dataset_fitness`. NULL when no check is registered.",
            }),
        ["protein_index"] = new(
            "One row per accession ACROSS datasets, built from `proteins` -- which is the search's "
            + "protein DATABASE, not its answer. So this table contains decoys (roughly half of it) "
            + "and contaminants, and a row here is not evidence that anything was identified.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["protein_accession"] = "The accession as the search database carried it. A `DECOY_` "
                    + "prefix marks a reversed sequence: FDR machinery, never a protein.",
                ["n_datasets"] = "DEPOSITS (ProteomeXchange accessions, `dataset_overview.accession`) whose search "
                    + "DATABASE held this accession. Says nothing about identification. The searches of one split "
                    + "deposit count once, so this can be less than the length of `dataset_ids`, which lists each search.",
                ["n_datasets_1pct"] = "DEPOSITS where the accession has evidence that passed acceptance "
                    + "-- an accepted protein GROUP **or** an accepted PEPTIDOFORM -- in any of the deposit's searches. "
                    + "It is deliberately the looser of the two and is NOT 'identified at 1% protein FDR': on aging's "
                    + "catalog 879 of 9,130 pairs counted here are absent from `protein_groups_1pct`, because a peptide "
                    + "passed where the protein group did not. For protein-level identification query "
                    + "`protein_groups_1pct` directly.",
                ["n_datasets_contaminant"] = "Deposits in which this accession is labelled a contaminant, in any of the "
                    + "deposit's searches. There is no corpus-wide contaminant flag, because the label is per dataset: "
                    + "P02768 (human albumin) is a target in every human search and a contaminant in every rodent one. "
                    + "Compare with `n_datasets`, and use `protein_datasets.is_contaminant` per dataset.",
                ["dataset_ids_1pct"] = "The datasets (searches) behind `n_datasets_1pct`, same caveat.",
                ["dataset_ids"] = "Every dataset (search) whose database held it, same caveat as `n_datasets`.",
                ["best_q_value"] = "Lowest PROTEIN-GROUP q-value across datasets, from "
                    + "`protein_groups_1pct`. NULL where no accepted group contains the accession -- which "
                    + "is why a row can carry `n_datasets_1pct > 0` beside a NULL here. The two columns are "
                    + "measured at different levels and a row where they disagree is telling you so.",
                ["gene"] = "One dataset's gene symbol, chosen arbitrarily but deterministically. "
                    + "`protein_datasets` keeps the per-dataset truth.",
                ["organism"] = "As above, per-accession. NULL for contaminant and decoy entries: a "
                    + "contaminant panel is bovine, porcine and bacterial by design.",
            }),
        ["protein_datasets"] = new(
            "One row per (dataset, accession): the per-dataset truth that `protein_index` "
            + "flattens. Built from `proteins`, so it too spans the whole search database.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["n_protein_groups"] = "Accepted protein groups in that dataset containing the "
                    + "accession. Zero means no group passed, not that it was absent from the search. " + NoProteinGroupsDoc,
                ["n_peptidoforms"] = "Accepted peptidoforms mapping to it in that dataset.",
                ["best_q_value"] = "Lowest accepted group q-value; NULL when no group passed.",
                ["is_contaminant"] = "The contaminant label IN THIS DATASET, from the database the "
                    + "search read the accession from. It is per dataset on purpose: human albumin is a "
                    + "target in a human search and a contaminant in a rodent one. NULL where the label "
                    + "could not be resolved.",
            }),
        ["peptide_index"] = new(
            "One row per base (unmodified) sequence across datasets, built from accepted "
            + "peptidoforms only. A sequence absent here was not accepted anywhere; it may still "
            + "appear in `peptidoforms` below threshold.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["n_datasets"] = "DEPOSITS (`dataset_overview.accession`) with an accepted peptidoform of this "
                    + "sequence. The searches of one split deposit count once; `dataset_ids` lists each search.",
                ["n_peptidoforms"] = "Accepted peptidoform rows with this base sequence, summed over "
                    + "datasets -- so one sequence seen in three datasets with two modification states "
                    + "each counts six.",
            }),
        ["search_modifications_placed"] = new(
            "What the search actually PLACED on accepted peptidoforms, as against what it was "
            + "told to look for (`search_modifications_declared`). Derived from the peptidoforms, "
            + "never from `ptm_sites`, because `ptm_sites` is per resolved protein position and so "
            + "drops terminal and positionally-indeterminate placements -- a view built on it "
            + "reported N-terminal acetylation as never placed while 3,085 peptidoforms carried it.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["tag"] = "The ProForma tag verbatim: a UNIMOD accession, a mass shift, or an "
                    + "unresolved name. Exactly one of the three columns below is non-null.",
                ["modification"] = "Set when the tag is a UNIMOD accession. NOT comparable row-for-row "
                    + "with `search_modifications_declared`, which names chemistries: one accession spans "
                    + "entries with different position rules.",
            }),
        ["dataset_databases"] = new(
            "One row per database each dataset's search read, from the bundle's own record "
            + "(`bundle.json`), with its sha256. `datasets.search_database` names only the proteome; "
            + "a search that also read an isoform or custom database has more rows here, and a join "
            + "through `datasets` alone would miss the proteins that came from them.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["role"] = "`target` or `contaminant`, by MetaMorpheus's own rule (a path containing "
                    + "'contaminant' or 'CRAP'). Engines such as logs resolve target databases only.",
                ["sha256"] = "The database file's sha256 as the ingest hashed it. Engine tables key on it "
                    + "(`gene_resolutions.search_database_sha256`).",
            }),
        ["protein_genes"] = new(
            "Each dataset's TARGET proteins joined to logs' gene resolution for a database that "
            + "dataset searched: the join done once, correctly, so no caller rebuilds it. One row "
            + "per (dataset, protein, gene) -- a `multi_gene` protein has several and is never "
            + "reduced to one. Contaminant proteins are EXCLUDED, never mapped (logs 002 section 0: "
            + "bovine albumin mapped to human ALB is a lie about the sample), and so is a protein whose "
            + "`is_contaminant` is NULL, because unknown is not safe to map. Like `proteins`, it "
            + "spans the search DATABASE, so a row is not evidence of identification: join "
            + "`protein_groups_1pct` for that. A protein with no row here was not resolved (its "
            + "database has no artefact yet: see `catalog_checks` kind `engine-coverage`).",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["outcome"] = "logs' outcome for the protein: `resolved`, `multi_gene`, "
                    + "`off_primary_only`, `not_in_source` or `unrecognized_accession`. Only the first two "
                    + "carry a `gene_id`; count genes over those, and report the others as unresolved, "
                    + "never as absent.",
                ["gene_id"] = "Stable Ensembl gene id, or NULL when the outcome has none.",
                ["gene_symbol"] = "The pinned Ensembl release's symbol, for display. Group on `gene_id`.",
                ["artefact_id"] = "The engine artefact the row came from (`catalog_engine_artefacts`).",
            }),
        [OrthologySpeciesTable] = new(
            "One row per species of the registered orthology snapshot (`logs.register_orthology`: logs' "
            + "`logs:DEF-ORTHOLOGY v1`, from Ensembl Compara), with the Ensembl gene set it was built from. A "
            + "`gene_resolutions` row belongs to a species here through `gene_set_sha256`, and the build fails if one used "
            + "a gene set that is not here. The snapshot's release, tag and attribution are in `catalog_engine_artefacts`. "
            + "The five orthology tables are in every catalog: EMPTY means no snapshot is served (the `catalog_checks` row "
            + "of kind `engine-coverage` says so), never that a protein has no ortholog.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["species"] = "Ensembl's production name, e.g. `homo_sapiens`, `mus_musculus`.",
                ["gene_set_sha256"] = "sha256 of the Ensembl gene set (GTF) the snapshot's genes are, as its manifest records it: "
                    + "the value `gene_resolutions.gene_set_sha256` carries for this species.",
                ["n_genes"] = "Rows of `orthology_genes` for the species: every gene of its primary-assembly gene set, all "
                    + "biotypes, not only protein-coding ones.",
                ["artefact_id"] = "The snapshot's engine artefact (`catalog_engine_artefacts`).",
            }),
        [OrthologyGenesTable] = new(
            "Every gene of each snapshot species' primary-assembly gene set, all biotypes, copied from the snapshot's "
            + "`genes/<species>.parquet`. It is the denominator of `gene_ortholog_status`. Every gene `protein_orthologs` "
            + "reads is here for its species: the build fails otherwise, since the resolutions and the snapshot would then "
            + "disagree about the gene set.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["gene_id"] = "Stable Ensembl gene id, unversioned. Joins `gene_resolutions.gene_id` within one species.",
                ["gene_version"] = "Ensembl's version of the gene, verbatim.",
                ["gene_biotype"] = "Ensembl's biotype (`protein_coding`, `lncRNA`, ...). Every biotype is here, so name the "
                    + "ones you count over.",
                ["gene_name"] = "Ensembl's gene name, for display; NULL where Ensembl gives none. Never join on it.",
                ["seq_region"] = "The chromosome or scaffold the gene is on.",
                ["species"] = "Ensembl's production name (`orthology_species.species`).",
                ["artefact_id"] = "The snapshot's engine artefact (`catalog_engine_artefacts`).",
            }),
        [GeneOrthologsTable] = new(
            "Every ortholog relationship Ensembl Compara asserts between two snapshot species, once in EACH direction: the "
            + "rows of the snapshot's own `orthologs(root, a, b)` view for every ordered pair, `gene` being `species`' gene "
            + "and `partner_gene` `partner_species`'. Orthologs only: paralogs are never here. One row per relationship, "
            + "never collapsed: a gene with several orthologs (`ortholog_one2many`, `ortholog_many2many`) has a row for each. "
            + "Compara asserts pairs only, so join the pair you need directly and never chain two (human to mouse to rat). "
            + "A gene with no row here has its reason in `gene_ortholog_status`.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["species"] = "The species of `gene` (Ensembl's production name).",
                ["partner_species"] = "The species of `partner_gene`.",
                ["homology_id"] = "Compara's id for the relationship. It appears once in each direction.",
                ["relationship_type"] = "Compara's `homology_type`, verbatim: `ortholog_one2one`, `ortholog_one2many` or "
                    + "`ortholog_many2many`.",
                ["gene"] = "`species`' Ensembl gene id: joins `orthology_genes.gene_id` and `gene_resolutions.gene_id`.",
                ["protein"] = "Compara's canonical protein for `gene`, an Ensembl protein id (ENSP...), not a UniProt accession.",
                ["identity"] = "Percentage of `protein` identical to `partner_protein`: Compara's figure for this side.",
                ["partner_gene"] = "`partner_species`' Ensembl gene id.",
                ["partner_protein"] = "Compara's canonical protein for `partner_gene`.",
                ["partner_identity"] = "Percentage of `partner_protein` identical to `protein`.",
                ["dn"] = "Compara's dN, verbatim; NULL where Compara gives none, never 0.",
                ["ds"] = "Compara's dS, verbatim; NULL where Compara gives none, never 0.",
                ["goc_score"] = "Compara's gene-order conservation score (0 to 100), verbatim; NULL where not computed.",
                ["wga_coverage"] = "Compara's whole-genome alignment coverage, verbatim; NULL where not computed.",
                ["is_high_confidence"] = "Compara's high-confidence flag. NULL means Compara declined to say, not false.",
                ["artefact_id"] = "The snapshot's engine artefact (`catalog_engine_artefacts`).",
            }),
        [GeneOrthologStatusTable] = new(
            "Every gene of each snapshot species with exactly one status in each OTHER species: the snapshot's own "
            + "`pair_status(root, a, b)` for every ordered pair. Why a gene has no ortholog is a row here, never an absence: "
            + "`has_ortholog` (rows in `gene_orthologs`), `no_edge_in_shared_tree` (its gene tree holds a gene of the target "
            + "species and Compara called no ortholog), `tree_lacks_target_species` (its tree holds no gene of the target, so "
            + "nothing was compared) or `not_in_any_tree` (in no tree; no call was attempted). The build checks each "
            + "direction's counts against the snapshot's registration (`catalog_checks` kind `engine-consistency`).",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["species"] = "The gene's species.",
                ["gene_id"] = "The gene (`orthology_genes.gene_id`).",
                ["gene_biotype"] = "As `orthology_genes.gene_biotype`. Every biotype is here: a denominator of protein-coding "
                    + "genes is a filter you write and name.",
                ["target_species"] = "The species the status is about.",
                ["status"] = "One of `has_ortholog`, `no_edge_in_shared_tree`, `tree_lacks_target_species`, `not_in_any_tree`.",
                ["artefact_id"] = "The snapshot's engine artefact (`catalog_engine_artefacts`).",
            }),
        [ProteinOrthologsTable] = new(
            "The repository's proteins to their orthologs, so \"every ortholog of protein X\" is one query. For every TARGET "
            + "accession a search held with logs' gene resolution (the accessions of `protein_genes`: no decoy, no "
            + "contaminant) and every OTHER snapshot species: each gene logs links the accession to (each gene of a "
            + "`multi_gene` accession, and a gene only Ensembl's xref links), its `status` in that species, and for "
            + "`has_ortholog` one row per ortholog gene, times each accession some search held that resolves to that gene. "
            + "**Refusals are rows**: every accession has at least one row per target species, and a `status` other than "
            + "`has_ortholog` says why there is no ortholog, so an empty join to the evidence never reads as 'not detected' "
            + "before `status` is read (`catalog_checks` rows of kind `engine-consistency` check both, and that no accession is "
            + "both `no_gene` and answered through a gene). **The rows are every link logs wrote, both of its views "
            + "together**: `resolution_source` and the agreement columns (and their `partner_` twins) let you apply one. The "
            + "search database's view is `resolution_source = 'search_database_dbreference'`; logs' v2 default view (aging's) "
            + "is `resolution_xref_agreement IN ('agrees', 'silent')`, or `resolution_xref_agrees` on a v1 row. A view can "
            + "leave an accession with no gene (one only Ensembl's xref links has no gene in the search database's view) and "
            + "an ortholog with no accession, so read the unfiltered rows before calling anything absent. Everything joins on "
            + "Ensembl gene ids within one gene set, never on gene symbols, and pairs are never chained. Like `protein_genes`, "
            + "it spans the search DATABASES: a row is not evidence that either protein was identified "
            + "(`partner_n_datasets_1pct`, `peptidoforms_1pct`). Built at `build` from `gene_resolutions`, `gene_orthologs` "
            + "and `gene_ortholog_status`.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["protein_accession"] = "The accession as the search database carried it (`protein_index.protein_accession`).",
                ["species"] = "The snapshot species of the gene set the accession was resolved against "
                    + "(`gene_resolutions.gene_set_sha256`, through `orthology_species`).",
                ["resolution_outcome"] = "logs' outcome for the accession on this row's `gene_resolutions` row: `resolved`, "
                    + "`multi_gene`, or an outcome naming no gene of the search database (`not_in_source`, `off_primary_only`, "
                    + "`unrecognized_accession`). A no-gene outcome can stand beside a gene and any status: that is a "
                    + "`resolution_source = 'ensembl_xref'` row, which keeps the outcome while Ensembl's xref supplies the gene. "
                    + "`status` is `no_gene` only when the accession has no gene at all in its species.",
                ["resolution_source"] = "Where the accession's gene link comes from (`gene_resolutions.source`): "
                    + "`search_database_dbreference` (the search database's own reference) or `ensembl_xref` (only Ensembl's xref "
                    + "links it). On a `no_gene` row, the source of the no-gene answer.",
                ["resolution_xref_agreement"] = "Whether Ensembl's xref agrees with the link (`gene_resolutions.ensembl_xref_agreement`, "
                    + "logs' v2): `agrees`, `silent` or `disagrees`. NULL on a v1 row and on a `no_gene` row.",
                ["resolution_xref_agrees"] = "The same as a boolean (`gene_resolutions.ensembl_xref_agrees`), on v1 and v2 rows: "
                    + "v1's only agreement column. False covers both `silent` and `disagrees`. NULL on a `no_gene` row.",
                ["gene_id"] = "The accession's Ensembl gene; NULL only on a `no_gene` row.",
                ["target_species"] = "The other snapshot species the row answers for. Each one has a row.",
                ["status"] = "`no_gene` (no gene of the accession's species is linked to it at all), or the gene's "
                    + "`gene_ortholog_status.status` in `target_species`: `has_ortholog`, `no_edge_in_shared_tree`, "
                    + "`tree_lacks_target_species` or `not_in_any_tree`. Only `has_ortholog` rows have a partner. An accession "
                    + "with several genes has a status per gene.",
                ["relationship_type"] = "For `has_ortholog`: Compara's type of this partner (`ortholog_one2one`, "
                    + "`ortholog_one2many`, `ortholog_many2many`). NULL otherwise.",
                ["is_high_confidence"] = "For `has_ortholog`: Compara's flag (NULL: Compara declined to say). NULL otherwise.",
                ["partner_gene"] = "For `has_ortholog`: the ortholog's Ensembl gene in `target_species`. NULL otherwise.",
                ["partner_gene_name"] = "Ensembl's name of `partner_gene`, for display (`orthology_genes.gene_name`).",
                ["partner_accession"] = "An accession of `target_species` that some search held (`protein_genes`) and that "
                    + "resolves to `partner_gene`, one row per accession and link (isoforms included). NULL when none does: an "
                    + "ortholog in Compara with no accession of it in any search here, which is its own answer, not a missing row.",
                ["partner_resolution_outcome"] = "logs' outcome for `partner_accession`'s link to `partner_gene`: `resolved` or "
                    + "`multi_gene`, or a no-gene outcome (`not_in_source`, `off_primary_only`) on an `ensembl_xref` link "
                    + "(`partner_resolution_source`). Two databases that disagree give both, joined by `; `.",
                ["partner_resolution_source"] = "Where `partner_accession`'s link to `partner_gene` comes from, as "
                    + "`resolution_source`.",
                ["partner_xref_agreement"] = "Ensembl's xref on `partner_accession`'s link, as `resolution_xref_agreement` "
                    + "(NULL on a v1 row).",
                ["partner_xref_agrees"] = "The same as a boolean, as `resolution_xref_agrees`.",
                ["partner_n_datasets_1pct"] = "`protein_index.n_datasets_1pct` of `partner_accession`: deposits with accepted "
                    + "evidence for it (a protein group or a peptidoform), 0 when none has. NULL when there is no partner "
                    + "accession.",
                ["gene_resolution_definition_id"] = "The definition of the accession's gene resolution "
                    + "(`gene_resolutions.definition_id`, e.g. `logs:DEF-GENE-RESOLUTION v2`); several, joined by `; `, when the "
                    + "databases that resolved the accession differ.",
                ["orthology_definition_id"] = "The orthology snapshot's definition, as its registration recorded it "
                    + "(`logs:DEF-ORTHOLOGY v1`).",
                ["artefact_id"] = "The orthology snapshot's engine artefact (`catalog_engine_artefacts`), not the gene "
                    + "resolution's.",
            }),
        [GoTermsTable] = new(
            "Every term of the served GO release (go.obo), obsolete ones included, from `go.categorize_terms` (mzLib's "
            + "`GoOntologyTsv`). A catalog serves ONE go.obo and one category map (go GO-D9). The GO tables are in every "
            + "catalog: EMPTY means no GO is served (the `catalog_checks` rows of kind `engine-coverage` say why), never that a "
            + "protein has no GO term.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["go_id"] = "The primary GO id, e.g. `GO:0005739`.",
                ["go_name"] = "The term's name in this release.",
                ["aspect"] = "`cellular_component`, `molecular_function` or `biological_process`.",
                ["obsolete"] = "True for an obsolete term. It is kept, and nothing propagates from it (go D42).",
                ["go_release"] = "The release's `data-version`, e.g. `releases/2026-07-26`: `protein_localizations.go_release`.",
                ["artefact_id"] = "The `go.categorize_terms` artefact (`catalog_engine_artefacts`).",
            }),
        [GoClosureTable] = new(
            "Each term of the release and each of its ancestors over `is_a` and `part_of` (no other relationship), the term "
            + "itself always included: a term's annotations hold for every `ancestor_go_id` here (go D5, D8). An obsolete term "
            + "has only its own pair. Join a direct term (`go_accession_terms.go_id`) to `go_id` to propagate it.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["go_id"] = "A term.",
                ["ancestor_go_id"] = "The term itself or one of its ancestors over `is_a` and `part_of`.",
                ["artefact_id"] = "The `go.categorize_terms` artefact (`catalog_engine_artefacts`).",
            }),
        [GoTermCategoriesTable] = new(
            "One consumer map's categories over every term of the release (go D14, D28): one row per (term, category, "
            + "subcategory) for each term at or below an anchor of the map, the most specific anchor winning within a "
            + "category. A term under no anchor has no row: it is outside the map, never an unknown category. "
            + "`organelle_term_categories` holds the same rows per dataset, for the terms its groups carry.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["go_id"] = "The term (`go_terms.go_id`).",
                ["category"] = "The map's category, e.g. `mitochondrion`.",
                ["subcategory"] = "The qualified subcategory, e.g. `mitochondrion:inner_membrane`; NULL when the term reaches "
                    + "the category only through a category-level anchor.",
                ["category_map_name"] = "The map's name, e.g. `aging-organelle-map` (the consumer's content; go owns only the format).",
                ["category_map_version"] = "The map's version (`organelle_term_categories.organelle_map_version`).",
                ["go_release"] = "The release the categories were computed under.",
                ["artefact_id"] = "The `go.categorize_terms` artefact (`catalog_engine_artefacts`).",
            }),
        [GoAccessionTermsTable] = new(
            "Every entry of each target database file a served search read, with the GO terms it is annotated to DIRECTLY "
            + "and its own evidence (`go:DEF-ACCESSION-GO-ANNOTATION v2`, `go.annotate_databases`, mzLib's "
            + "`GoAccessionAnnotation`). Stored once per FILE and shared by every search that read it, never per bundle. All "
            + "three aspects. **Every entry has at least one row**: an entry with no term has one term-less row (`go_id` "
            + "NULL), so 'in the database with no GO' is not 'not in the database'. Ancestors are not rows: join `go_id` to "
            + "`go_closure`. The rows are the file's alone: an `inherited` row is an isoform taking its entry's terms where "
            + "both are in THIS file (D37). A search that read the isoform and its entry from two files still gives the "
            + "isoform its entry's terms in `protein_localizations`, which joins over all the search's files through "
            + "`isoform_of`. With mzLib 1.0.598 a shuffled entrapment entry carries no GO; a foreign-proteome one keeps its own.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["database_sha256"] = "sha256 of the database file (`dataset_databases.sha256`, `gene_resolutions.search_database_sha256`).",
                ["accession"] = "The database entry's accession, verbatim.",
                ["go_id"] = "A primary GO id the entry is annotated to directly (an alternative id cited by UniProt lands on "
                    + "its primary); NULL on the entry's one term-less row.",
                ["aspect"] = "The term's aspect in the release; NULL on a term-less row.",
                ["evidence"] = "The entry's own ECO codes for the term, `;`-joined; NULL when it cites none.",
                ["inherited"] = "True when the entry is a UniProt isoform with no GO of its own and this is its entry's term, "
                    + "the entry being in the same file (D37). NULL on a term-less row.",
                ["isoform_of"] = "For a UniProt isoform accession (`P04406-2`), its entry (`P04406`), by mzLib's accession "
                    + "parser; NULL otherwise. The catalog applies D37 across a search's files through it.",
                ["artefact_id"] = "The `go.annotate_databases` artefact (`catalog_engine_artefacts`).",
            }),
        [GoGroupMembersTable] = new(
            "For each served search, every distinct member accession of its non-decoy protein groups and the database entry "
            + "it takes (`go.resolve_members`, mzLib's `MemberResolver`; dataRepo 028). It holds no GO and does not restate "
            + "group membership (that is `protein_groups.protein_accessions`). **Refusals are rows**: a member the search's "
            + "databases do not hold, and that UniProt's or mzLib's grammar gives no other entry, is `no_entry`. The build "
            + "fails if a member of a served search has no row here.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["dataset_id"] = "The served search.",
                ["bundle_id"] = "Its bundle.",
                ["accession"] = "The member exactly as the search wrote it.",
                ["annotated_as"] = "The database entry whose rows in `go_accession_terms` the member takes: itself, the entry of "
                    + "a UniProt isoform the databases lack (`P04406-3` takes `P04406`), or the accession a sequence variant "
                    + "was applied to (`P04406_A20T` takes `P04406`). NULL for `no_entry`. An accession outside UniProt's "
                    + "grammar (entrapment, `NP_`, a prefixed name) never takes another's.",
                ["resolution"] = "`self`, `inherited` or `no_entry` (go D6, D34).",
                ["entrapment"] = "The member is entrapment, by the loader's accession rule or the database's mark (go D32, D36). "
                    + "Exclude entrapment groups from any biological count (go D3).",
                ["sequence_accession"] = "The sequence the member is: the member with mzLib's variant suffix removed when what "
                    + "remains is a UniProt accession (`P04406-2_A20T` is `P04406-2`), else the member; NULL for `no_entry`.",
                ["annotation_db_sha256"] = "go's `annotation_db_sha256` for the search's target databases (GO-D6): the file's "
                    + "sha256 with one, else a sha256 over their sorted sha256s.",
                ["artefact_id"] = "The `go.resolve_members` artefact (`catalog_engine_artefacts`).",
            }),
        [GoGroupStatusTable] = new(
            "Every non-decoy protein group of each served search, whatever its q-value, ONCE, with go's "
            + "`annotation_status` (`go:DEF-GROUP-GO-ANNOTATION v2`, D19's precedence): `annotated` (a member carries a term, "
            + "of any aspect), else `contaminant` (the group is marked contaminant), else `no_entry` (a member is not in the "
            + "search's databases), else `no_go_terms`. **This is where a group with no `protein_localizations` row says "
            + "why**: no term at all, or terms but none in `cellular_component` (`n_cc_terms = 0`). go's five header counters "
            + "(D26) are counts here at `q_value <= 0.01`: `count(*) FILTER (WHERE n_members > 1)` and one count per "
            + "`annotation_status`. An annotated keratin reads `annotated`: use `is_contaminant` to find contaminant groups.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["dataset_id"] = "The served search.",
                ["bundle_id"] = "Its bundle.",
                ["protein_group_id"] = "The group (`protein_groups.protein_group_id`).",
                ["protein_group"] = "The group's accessions `|`-joined in the bundle's order, as `protein_localizations.protein_group`.",
                ["n_members"] = "Distinct member accessions.",
                ["annotation_status"] = "`annotated`, `contaminant`, `no_entry` or `no_go_terms` (above).",
                ["n_terms"] = "Distinct GO terms, all aspects, any member carries directly or by propagation.",
                ["n_cc_terms"] = "Of those, the `cellular_component` ones: the terms `protein_localizations` holds for the group.",
                ["n_members_no_entry"] = "Members the search's databases do not hold (`go_group_members.resolution = 'no_entry'`).",
                ["entrapment_members"] = "The group's entrapment members, sorted, whether or not they carry a term (go D36). "
                    + "Empty for a group with none. Exclude a group with any from biological counts (go D3).",
                ["is_contaminant"] = "The group's contaminant mark, from the search (`protein_groups.target_decoy = 'contaminant'`).",
                ["q_value"] = "The group's protein q-value (`protein_groups.q_value`). Nothing is filtered on it.",
                ["go_release"] = "The GO release.",
                ["source_id"] = "The search's `annotation_sources` row.",
            }),
        [ReactomePathwaysTable] = new(
            "Every pathway of the served Reactome release, every species, from `kegg.reactome_release` (mzLib's "
            + "`ReactomeReleaseTsv`; Reactome's own `ReactomePathways.txt`, CC0). A catalog serves ONE release, so a pathway id "
            + "means one thing in every dataset. The Reactome tables are in every catalog: EMPTY means no Reactome is served (the "
            + "`catalog_checks` rows of kind `engine-coverage` say why), never that a protein is in no pathway. A pathway id a "
            + "target set cites and the release lacks has no row here: it reads `not_in_release`.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["pathway_id"] = "Reactome's stable id, e.g. `R-HSA-70171`; the three letters are the species.",
                ["name"] = "The pathway's name in this release, verbatim.",
                ["species_name"] = "Reactome's species name, verbatim, e.g. `Homo sapiens`.",
                ["human_equivalent_id"] = "The human pathway this one is: itself for an `R-HSA` id; `R-HSA` with the same number "
                    + "when that pathway exists in the release with the identical name (how Reactome names what it infers from human); "
                    + "NULL otherwise, e.g. a pathway curated in its own species. Mouse and rat pathways are Reactome's inference "
                    + "from human through orthology, not evidence observed in that species.",
                ["in_disease"] = $"True for `{ReactomeDiseaseRoot}` (Disease) and every pathway under it. Disease is never inferred "
                    + "to another species: leave these out of any cross-species comparison.",
                ["reactome_release"] = "The release number, e.g. `96`: the one the search databases' UniProt release cites.",
                ["artefact_id"] = "The `kegg.reactome_release` artefact (`catalog_engine_artefacts`).",
            }),
        [ReactomeHierarchyTable] = new(
            "Each parent-child pair of the release's pathway hierarchy, verbatim from Reactome's "
            + "`ReactomePathwaysRelation.txt`. It is a DAG: a pathway can have several parents. Use `reactome_ancestors` to roll a "
            + "pathway up; this table is for walking one level.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["parent_id"] = "The broader pathway.",
                ["child_id"] = "A pathway directly under it.",
                ["artefact_id"] = "The `kegg.reactome_release` artefact (`catalog_engine_artefacts`).",
            }),
        [ReactomeAncestorsTable] = new(
            "Each pathway of the release and each pathway above it, the pathway itself always included, each pair once (the "
            + "release's closure). UniProt cites only the lowest-level pathways a protein takes part in, so a membership holds for "
            + "every `ancestor_pathway_id` here: join a direct pathway (`protein_reactome.pathway_id`) to `pathway_id` to roll it "
            + "up. A top-level area (`Metabolism`, ...) is a pathway with no row in `reactome_hierarchy` as a child.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["pathway_id"] = "A pathway.",
                ["ancestor_pathway_id"] = "The pathway itself or one above it.",
                ["artefact_id"] = "The `kegg.reactome_release` artefact (`catalog_engine_artefacts`).",
            }),
        [ReactomeMembershipTable] = new(
            "Every entry of each target database file a served search read, with the Reactome pathways UniProt lists on it "
            + "(`kegg:DEF-REACTOME-MEMBERSHIP v2`, `kegg.reactome_membership`, mzLib's `ReactomeAccessionAnnotation` over the "
            + "file alone). Stored once per FILE and shared by every search that read it, never per bundle, as "
            + "`go_accession_terms` is. Membership is UniProt's statement, verbatim; ancestors are not rows (join to "
            + "`reactome_ancestors`). **Every entry has at least one row**: an entry with no pathway has one pathway-less row "
            + "whose `status` says why, so 'in the database with no pathway' is not 'not in the database'. The rows are the "
            + "file's alone: its species check and an `inherited` row read THIS file. The definition reads a search's whole set "
            + "of files, so `protein_reactome` applies both rules again over every file the search read, through "
            + "`pathway_species` and `isoform_of`: read it, not this table, for a member's pathways.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["database_sha256"] = "sha256 of the database file (`dataset_databases.sha256`, `go_accession_terms.database_sha256`).",
                ["accession"] = "The database entry's accession, verbatim.",
                ["organism"] = "The entry's own NCBI taxon as a CURIE, e.g. `NCBITaxon:9606`; NULL when the entry names none "
                    + "(a FASTA entry without `OX=`).",
                ["pathway_id"] = "A Reactome stable id UniProt lists on the entry, verbatim; NULL on the entry's one pathway-less row.",
                ["pathway_species"] = "The id's species code (`HSA` of `R-HSA-70171`), as the definition's species rule reads it; "
                    + "NULL for an id that is not a stable id, or on a pathway-less row.",
                ["molecule"] = "The isoform the membership is scoped to (UniProt's `<molecule>`), verbatim; NULL when it covers the "
                    + "whole entry.",
                ["sequence_accession"] = "NULL on a whole-entry row. On an isoform row, the member sequence that takes it: the "
                    + "entry's own accession when the molecule is the entry's displayed isoform, otherwise the molecule.",
                ["inherited"] = "True when the entry is a UniProt isoform with no reference of its own and the row is its entry's "
                    + "whole-entry row, the entry being in the same file (kegg's rule, as GO's D37); NULL on a pathway-less row.",
                ["status"] = "In this file: `annotated` (the row carries a pathway), `no_reference` (UniProt lists no Reactome "
                    + "reference for the entry, while its organism is covered: NOT 'in no pathway'), `species_not_covered` (no "
                    + "entry of its organism in the file carries any) or `shuffled_entrapment` (an entrapment entry other than a "
                    + "foreign-proteome one, e.g. a shuffled partner: it owns none of the references it holds, since a generator may "
                    + "have copied its target's, so it carries no pathway and never inherits). A member that takes a "
                    + "`shuffled_entrapment` entry reads `no_reference` or `species_not_covered` in `protein_reactome`, as an entry "
                    + "with no reference would.",
                ["isoform_of"] = "For a UniProt isoform accession (`P04406-2`), its entry (`P04406`), by mzLib's accession parser; "
                    + "NULL otherwise. The catalog applies the inheritance rule across a search's files through it.",
                ["definition_id"] = "`kegg:DEF-REACTOME-MEMBERSHIP v2`, from mzLib's file.",
                ["artefact_id"] = "The `kegg.reactome_membership` artefact (`catalog_engine_artefacts`).",
            }),
        [ReactomeSpeciesTable] = new(
            "Each organism with a Reactome reference in each database file, and the Reactome species code its references were "
            + "checked against in that file: the prefix a strict majority of at least 10 of them carry (`HSA` for human). A "
            + "reference with another prefix was dropped. An organism without a code was kept unfiltered, and says so here; "
            + "for a search, the catalog reads its code over all the search's files. The build fails if one organism has two "
            + "codes (dataRepo KEGG-D6).",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["database_sha256"] = "The database file (`reactome_membership.database_sha256`).",
                ["organism"] = "An NCBI taxon CURIE, or `unknown` for the entries that name no taxon, which are one organism "
                    + "within a search.",
                ["species_code"] = "The species code read, e.g. `HSA`; NULL when none was (too few references, or no strict "
                    + "majority), so its references were kept unfiltered.",
                ["unvalidated_references"] = "For an organism with no code, how many references it has; NULL when it has a code.",
                ["artefact_id"] = "The `kegg.reactome_membership` artefact (`catalog_engine_artefacts`).",
            }),
        [KeggGeneLinksTable] = new(
            "Every KEGG GENES id UniProt lists on an entry of each database file, verbatim, for link-outs only "
            + "(`kegg.reactome_membership`, mzLib's `KeggGeneLinksTsv`). No KEGG pathway, orthology or module is stored, and "
            + "nothing calls KEGG. There are no status rows: for a file served here, an entry with no row is one UniProt lists "
            + "no KEGG id for, or an entrapment entry other than a foreign-proteome one, which has none: a shuffled partner's "
            + "copied id names its target's gene (kegg D26). The ids are UniProt's (CC BY 4.0).",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["database_sha256"] = "The database file (`reactome_membership.database_sha256`).",
                ["accession"] = "The database entry's accession, verbatim. A member takes its `annotated_as` entry's links.",
                ["kegg_gene_id"] = "The KEGG GENES id, verbatim, e.g. `hsa:2597`.",
                ["kegg_url"] = $"KEGG's documented entry link, `{KeggEntryUrl}<kegg_gene_id>`.",
                ["artefact_id"] = "The `kegg.reactome_membership` artefact (`catalog_engine_artefacts`).",
            }),
        [ProteinReactomeTable] = new(
            "For each served search, every distinct member accession of its non-decoy protein groups (whatever the q-value), "
            + "with each Reactome pathway it takes, or ONE pathway-less row saying why it takes none (kegg's \"Per member\" rule): "
            + "its entry's whole-entry rows and the isoform rows of its own sequence, over every target file the search read, "
            + "with the definition's species code and isoform inheritance read across all of them (an isoform in another file "
            + "than its entry still takes its entry's pathways). Direct pathways only: join `pathway_id` to "
            + "`reactome_ancestors` to roll up. A member's answer does not depend on its group, so it is here once per search, "
            + "not once per group. **Refusals are rows**, so an empty answer is never 'in no pathway'.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["dataset_id"] = "The served search.",
                ["bundle_id"] = "Its bundle.",
                ["protein_accession"] = "The member exactly as the search wrote it.",
                ["annotated_as"] = "The database entry it takes (`go_group_members.annotated_as`); NULL for `no_entry`.",
                ["entrapment"] = "The member is entrapment (go D32, D36): a label, never a reason to drop a row. Exclude entrapment "
                    + "from any enrichment, hit list and background alike.",
                ["reactome_status"] = "`annotated` (it takes at least one pathway), `no_entry` (the search's databases do not hold "
                    + "it), `no_reference` (UniProt lists no Reactome reference for its entry, or only ones scoped to other "
                    + "isoforms) or `species_not_covered` (no entry of its organism in the set carries any). A shuffled entrapment "
                    + "entry (`reactome_membership.status = 'shuffled_entrapment'`) takes no pathway and reads as an entry with "
                    + "no reference: `no_reference`, or `species_not_covered` when its organism is not covered.",
                ["pathway_id"] = "A Reactome pathway it takes directly; NULL on its pathway-less row.",
                ["inherited"] = "True when it takes the pathway only as its UniProt entry's (an isoform with no Reactome reference "
                    + "of its own, kegg's rule as GO's D37); NULL on a pathway-less row.",
                ["release_status"] = "`in_release` when the served release has the pathway, `not_in_release` when it does not (no "
                    + "name and no ancestors: release drift); NULL on a pathway-less row.",
                ["annotation_db_sha256"] = "The search's target set, as `go_group_members.annotation_db_sha256`: the file's sha256 "
                    + "with one, else a sha256 over its files' sorted sha256s.",
                ["reactome_release"] = "The served Reactome release.",
                ["source_id"] = "The search's `annotation_sources` row (owner `kegg`).",
            }),
        [ReactomeGroupStatusTable] = new(
            "Every non-decoy protein group of each served search, whatever its q-value, ONCE, with kegg's group status: the "
            + "highest of `annotated` (a member takes a pathway, even in a contaminant group) > `contaminant` (the group is "
            + "marked contaminant) > `no_entry` > `species_not_covered` > `no_reference` (the highest of its members'). One "
            + "member set for everything: entrapment and `no_entry` members count. **This is where a group with no "
            + "`reactome_group_pathways` row says why.** No member is first or leading.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["dataset_id"] = "The served search.",
                ["bundle_id"] = "Its bundle.",
                ["protein_group_id"] = "The group (`protein_groups.protein_group_id`).",
                ["protein_group"] = "The group's accessions `|`-joined in the bundle's order.",
                ["members"] = "Distinct member accessions.",
                ["reactome_status"] = "`annotated`, `contaminant`, `no_entry`, `species_not_covered` or `no_reference` (above).",
                ["n_pathways"] = "Distinct pathways its members take directly (`reactome_group_pathways` rows).",
                ["entrapment_members"] = "The group's entrapment members, sorted, whether or not they take a pathway. Empty for a "
                    + "group with none. A label: exclude such a group from an enrichment, never change the counts.",
                ["is_contaminant"] = "The group's contaminant mark, from the search (`protein_groups.target_decoy = 'contaminant'`).",
                ["q_value"] = "The group's protein q-value (`protein_groups.q_value`). Nothing is filtered on it.",
                ["reactome_release"] = "The served Reactome release.",
                ["source_id"] = "The search's `annotation_sources` row (owner `kegg`).",
            }),
        [ReactomeGroupPathwaysTable] = new(
            "Each pathway any member of a served search's group takes directly, per group: the union over the group's "
            + "members, with how many of them take it. Ancestors are not rows: join `pathway_id` to `reactome_ancestors` and "
            + "count DISTINCT `carriers` to roll up (a member taking two children of one area counts once).",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["dataset_id"] = "The served search.",
                ["bundle_id"] = "Its bundle.",
                ["protein_group_id"] = "The group (`reactome_group_status.protein_group_id`).",
                ["pathway_id"] = "A pathway a member takes directly.",
                ["members"] = "The group's distinct members, as `reactome_group_status.members`.",
                ["members_in_pathway"] = "How many of them take the pathway.",
                ["carriers"] = "Those members, sorted.",
                ["release_status"] = "`in_release` or `not_in_release` (release drift: no name and no ancestors).",
                ["reactome_release"] = "The served Reactome release.",
                ["source_id"] = "The search's `annotation_sources` row (owner `kegg`).",
            }),
        // The differential layer (format 18): CatalogDifferential.cs.
        [DifferentialStagesTable] = DifferentialDoc(DifferentialStagesTable),
        [DifferentialAnalysesTable] = DifferentialDoc(DifferentialAnalysesTable),
        [DifferentialResultsTable] = DifferentialDoc(DifferentialResultsTable),
        [DifferentialDecisionsTable] = DifferentialDoc(DifferentialDecisionsTable),
        [DifferentialExclusionsTable] = DifferentialDoc(DifferentialExclusionsTable),
        [DifferentialFindingsTable] = DifferentialDoc(DifferentialFindingsTable),
        [DifferentialFilesTable] = DifferentialDoc(DifferentialFilesTable),
        [AnnotationsTable] = new(
            "One row per dataset: what the producer's manifest says ABOUT it that is not identity -- its "
            + "notes, flags, status and reason. Taken from the manifest `datarepo build` was given, NOT from "
            + "the bundle, so a reworded note reaches the catalog at the next build without a re-ingest (G84). "
            + "These fields never reach a bundle's rows and are not in its content hash, so the bundle holds no "
            + "copy to disagree with; the catalog id hashes them instead. READ `notes` before quoting a "
            + "number for a dataset: the producer records there, in prose, what a reader must know. Runs the "
            + "producer excludes from analysis are NOT here: they are rows of `run_exclusions`.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["in_manifest"] = "False when the build's manifest has no entry for the dataset. Every other "
                    + "column is then NULL, and the `catalog_checks` row of kind `manifest` names it: NULL "
                    + "there means not stated, never 'no notes'.",
                ["status"] = "The manifest's status for the dataset (a built dataset is normally `include`).",
                ["reason"] = "The producer's reason for the status, verbatim.",
                ["notes"] = "The producer's notes, verbatim: prose, never parsed by datarepo.",
                ["flags"] = "The producer's flags, verbatim. `mixed_enrichment` among them is also lifted "
                    + "into `datasets.enrichment_mixed` at ingest, which is the column to query.",
                ["provenance_schema"] = "The provenance schema the producer declared. The ingest reads the "
                    + "schema from provenance.json itself; this is the declaration.",
                ["sdrf"] = "The SDRF the producer declared. The ingest finds and hashes the SDRF under the "
                    + "run folder; this is the declaration.",
                ["operator_sdrf"] = "The SDRF the instance owner curated for this search (G107), as the path the build's "
                    + "manifest names. When named, the ingest read it in place of any other SDRF: its characteristics, never "
                    + "its factor values. Its bytes are a source of the bundle and in the bundle id; this path is not. NULL "
                    + "when the entry names none; the search's own recorded SDRF was then read (sha256-checked) or, for "
                    + "pxreprise_default, the deposit's metadata/ SDRF.",
                ["split_reason"] = "Why the producer searched the deposit in parts, for one search of a split deposit "
                    + "(`<accession>-<group>`): " + SplitReasonsNamed() + ". NULL when the entry "
                    + "states none. Also on `dataset_overview.split_reason`.",
            }),
        [DepositsTable] = new(
            "One row per DEPOSIT (ProteomeXchange accession) the catalog serves, naming its searches. Most deposits "
            + "are searched whole, as one dataset under the bare accession. A deposit whose runs differ in a way "
            + "`split_reason` names (" + SplitReasonsNamed() + ") can be searched in parts (a split), each part its own dataset keyed "
            + "`<accession>-<group>`. Count deposits here, or by `dataset_overview.accession`; a count of datasets counts "
            + "a split deposit once per part. The build refuses a catalog serving a deposit both whole and in parts.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["accession"] = "The ProteomeXchange accession, as PRIDE holds it.",
                ["n_datasets"] = "How many datasets (searches) the catalog serves for the deposit: 1 for a deposit "
                    + "searched whole, one per part served for a split.",
                ["dataset_ids"] = "The deposit's datasets, sorted: `[accession]` for a deposit searched whole, the "
                    + "`<accession>-<group>` keys for a split. Join `dataset_overview` on them.",
                ["split_groups"] = "The groups of a split deposit's served parts, sorted; empty for a deposit searched whole.",
                ["split_reasons"] = "The distinct reasons the manifest gives for the parts, sorted; empty when it "
                    + "states none or the deposit is searched whole.",
                ["n_runs"] = "Runs summed over the deposit's served searches. A split puts each raw file in one part, "
                    + "so this is the deposit's runs the catalog holds; a raw file searched in two parts would count "
                    + "twice, and `runs.sha256` finds one.",
            }),
        [RestrictionsTable] = new(
            "One row per (dataset, use) the producer says the WHOLE dataset is unfit for (the manifest's "
            + "`restrictions`, aging DATAREPO-74), with the producer's reason. The dataset is still in every table, "
            + "and nothing here filters it: a use listed here is the producer's ruling that the dataset must not be "
            + "used that way, so an analysis of that kind leaves the dataset out itself, or, where the reason gives terms for "
            + "using it, keeps to the terms. The uses: "
            + "`protein_statistics` (protein-level statistics), `quantitation` (any quantity), `age_analysis`, "
            + "`any_analysis` (none at all), `occupancy` (PTM site occupancy, e.g. a pulldown that inflates the "
            + "modified form on purpose) and `cysteine` (cysteine peptides and sites, e.g. a search that fixed "
            + "carbamidomethyl where the lab used another alkylant). `dataset_overview.restrictions` lists the "
            + "uses on each dataset's row. Taken from the manifest `datarepo build` was given, so a change reaches "
            + "the catalog at the next build without a re-ingest, and moves the catalog id.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["use"] = "The use the dataset is unfit for: one of the six above.",
                ["reason"] = "The producer's reason, verbatim.",
            }),
        [RunExclusionsTable] = new(
            "One row per run the producer EXCLUDES FROM ANALYSIS (the manifest's `excluded_runs`, G85), with the "
            + "producer's reason. The run was searched and is still in every bundle-backed table -- `runs`, "
            + "`quant_values`, `assays` and the bundle's PSMs -- and in every count derived from them, `dataset_overview` "
            + "and the `_1pct` views included; nothing here filters them. So ANY analysis across runs or samples "
            + "(abundance, age effects, per-run statistics) must leave these runs out itself, with an anti-join: "
            + "`... WHERE run_id NOT IN (SELECT run_id FROM run_exclusions)` on `runs`, or through "
            + "`assays.run_id` for quantities. A design sample's pooled value (`assays.assay_kind = 'design_sample'`) "
            + "has no run_id; it includes every file `assay_runs` lists, so if any of them is excluded, leave the "
            + "pooled value out too: it cannot be taken apart. Identification counts the producer reports are of the whole search "
            + "and include them. Taken from the manifest `datarepo build` was given, not from the bundle, so a "
            + "changed exclusion reaches the catalog at the next build without a re-ingest, and moves the "
            + "catalog id. No row for a dataset means its manifest entry excludes no run (or the dataset has no "
            + "entry: `dataset_annotations.in_manifest`).",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["run_id"] = "The excluded run, exactly as `runs.run_id` spells it: join on it. The build refuses a "
                    + "manifest exclusion that matches no run of the dataset's bundle, so every row joins.",
                ["run_name"] = "The run's base name as the manifest wrote it (the raw file name without its "
                    + "extension).",
                ["reason"] = "The producer's reason, verbatim: prose, never parsed by datarepo.",
            }),
        ["psms_1pct"] = new(
            "`psms` with the producing search engine's acceptance rule applied once, so no caller "
            + "restates it: target, `q_value <= 0.01`, `q_value_notch <= 0.01` where there is one, "
            + "AND a notch that actually resolved (aging thread 008 -- worth 12 rows of 26,594 on "
            + "PXD036557 and not guessable). It is an ACCEPTANCE RULE, not a reproduction of the "
            + "producer's own count: exact on PXD036557 and six short of 183,029 on PXD032202, "
            + "where the `count_mismatch` finding says so. The producer's `results.txt` number, in "
            + "`metrics`, stays canonical.",
            new Dictionary<string, string>(StringComparer.Ordinal)),
        ["peptidoforms_1pct"] = new(PeptidoformsOnePercentDoc, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["n_psms"] = EverySpectrumDoc,
            ["n_psms_1pct"] = "The peptidoform's spectra that pass the search's own 1% rule themselves, counted as `dataset_overview.n_psms_1pct` is. "
                + "0 is a real answer: the peptide passed on its own q-value and none of its spectra did, which is weaker evidence. "
                + "NULL in a DIA dataset, which has no spectra to count.",
        }),
        [PrecursorsOnePercentView] = new(PrecursorsOnePercentDoc, new Dictionary<string, string>(StringComparer.Ordinal) { [CoElutesColumn] = CoElutesDoc }),
        ["protein_groups_1pct"] = new(
            "`protein_groups` at 1% group-level FDR: anything not a decoy -- CONTAMINANTS ARE "
            + "INCLUDED, because the producer counts them and they are real measurements of real "
            + "molecules. Filter `target_decoy` yourself if you want them out. This is the table to "
            + "query for protein-level identification; `protein_index.n_datasets_1pct` is looser. A dataset whose "
            + "protein groups are not included has no rows here, which is not \"no protein\": its "
            + "`dataset_overview.n_protein_groups_1pct` is NULL.",
            new Dictionary<string, string>(StringComparer.Ordinal)),
        [DepositRecordsTable] = new(
            "One row per deposit whose PRIDE record the operator fetched (`datarepo pride`), keyed by the bare accession: "
            + "a split deposit's searches share it (join `dataset_overview.accession`). The record describes the DEPOSIT, "
            + "not our search, and PRIDE edits it after deposit (a paper is added when it is published), so it is kept beside "
            + "the bundles, never in one: a refetch that finds it changed moves the catalog id, never a bundle id. The newest "
            + "fetch is served. A deposit with NO row here was never fetched, which says nothing about PRIDE; `found = false` "
            + "means PRIDE answered that it has no such project.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["found"] = "False when PRIDE answered that it has no record of the accession (its 404); such a deposit has no "
                    + "rows in `deposit_contacts` or `deposit_references`. An outage is never stored as false.",
                ["fetched_utc"] = "When this record was fetched. A later fetch that found it unchanged wrote nothing, so this is "
                    + "when it was first seen as it is.",
                ["record_id"] = "The directory it is kept in, `<store>/_companion/pride/<accession>/<record_id>/`.",
                ["record_sha256"] = "sha256 of the kept `record.json`; the catalog id covers it.",
                ["mzlib_version"] = "The mzLib whose `PrideArchiveClient` read it. Every value is as mzLib read it.",
            }),
        [DepositContactsTable] = new(
            "The people PRIDE's record names for a deposit, one row per person per role, every value as PRIDE wrote it "
            + "(untrimmed; PRIDE's empty string is NULL here), e-mail included: PRIDE publishes all of it (D65). **None of these "
            + "columns identifies a "
            + "person or a lab on its own** (measured on 193 records, ptmQtl 061): a lab head's `pride_contact_id` is a fresh "
            + "copy per deposit, no lab head had an ORCID, a submitter account can be a core facility serving several labs, "
            + "the lab head can be the mass-spectrometry collaborator, and names vary (`last_name` `PhD`; one lab head spelled "
            + "three ways). A rule that groups deposits by lab is the consumer's to write and combine evidence for (ptmQtl's "
            + "is names, shared papers and `shared_raw_files`).",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["role"] = "`lab_head` (PRIDE's `labPIs`) or `submitter` (`submitters`).",
                ["ordinal"] = "The person's place in PRIDE's list for that role, from 1. A place, not a rank.",
                ["name"] = "The full name as PRIDE composes it.",
                ["pride_contact_id"] = "PRIDE's internal id for this contact entry. NOT a person: a lab head's id is a new "
                    + "copy on every deposit, and a submitter's is an account, which can be a facility's.",
                ["orcid"] = "The ORCID iD, where the person published one.",
                ["email"] = "The contact e-mail as PRIDE publishes it; NULL where the person published none. Free-text fields "
                    + "such as `affiliation` can hold an address or a telephone number too, kept as written.",
            }),
        [DepositReferencesTable] = new(
            "The papers PRIDE's record lists for a deposit, one row each, in PRIDE's order. A deposit can list none (22 of "
            + "193 on 2026-11-04), and one paper can sit on several deposits, which is evidence they are one lab's work. The "
            + "deposit's own DOI (`10.6019/PXD...`) names the deposit, not a paper, and is not here.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["ordinal"] = "The paper's place in PRIDE's list, from 1.",
                ["reference_line"] = "The citation exactly as PRIDE formats it, never parsed.",
                ["pubmed_id"] = "The PubMed id. NULL where PRIDE writes 0, which it does for a paper registered without one.",
                ["doi"] = "The paper's DOI. NULL where PRIDE gives none.",
            }),
        [SharedRawFilesView] = new(
            "Runs whose raw file is in this catalog more than once, found by `runs.sha256`, one row per such run. A raw file's "
            + "NAME is not its identity: one pair of deposits shares three files under different names, and PXD006815 holds "
            + "one run under two animals' names (ptmQtl 061). Pooling across deposits, or across samples in one, must count "
            + "such data once. Only runs that were searched and are served here are compared; a deposited file nobody "
            + "searched is not.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["accession"] = "The deposit the run belongs to: the bare accession of its `dataset_id`.",
                ["n_copies"] = "How many runs in the catalog carry this file, this one included (at least 2).",
                ["other_run_ids"] = "The other runs with the same file, sorted.",
                ["in_same_accession"] = "Another copy is in the same deposit (in this search, or another search of a split deposit).",
                ["in_other_accession"] = "A copy is in another deposit. Both columns can be true.",
            }),
        [IsobaricChannelsView] = new(
            "Every isobaric (TMT, iTRAQ) search's design, one row per (run, channel): which plex (mixture) the channel was "
            + "labelled in, which sample it holds, and the role its design gives it, as the search's TmtDesign.txt wrote them "
            + "(DATAREPO-88 a). The runs that share a dataset and a `plex` are that mixture's fractions, so one sample appears on "
            + "every fraction of its plex. `design_sample_type` is carried verbatim; what each role means is QuantProject's to "
            + "define (REQ-QP-15 d). A channel marked `empty` had no sample put in it: its `sample_id` is NULL, and its values "
            + "in `quant_values` are isotope spill-over from a neighbour, never a sample's. Never pool these values with a "
            + "label-free dataset's (`dataset_overview.quant_scale`).",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["plex"] = "The design's `Plex`, verbatim. NULL where the design gives none.",
                ["reporter_level"] = "Where this run's reporters were read: `ms2` or `ms3` (`runs.reporter_level`).",
                ["sample_id"] = "The sample in this channel: the SDRF's where it names one, else the design's `Sample Name`. NULL "
                    + "for an `empty` channel.",
                ["design_sample_type"] = "The design's `Sample Type`, verbatim (e.g. `study sample`, a reference, `empty`).",
            }),
        ["ptm_sites_by_chemistry"] = new(
            "`ptm_sites` regrouped so one chemistry reaching a dataset under two engine names "
            + "becomes one row ('Phosphorylation on S' and 'Phosphoserine on S' are the same thing). "
            + "The stored table is keyed on the engine's own name because that is the grain it was "
            + "measured at and the only one every site can be represented in; this view coarsens it "
            + "and reproduces the accession-keyed table exactly. **The key is still per residue and "
            + "position** -- grouping on `modification` alone merges chemistries that share an "
            + "accession (UNIMOD:35 is oxidation on M and hydroxylation on P and K).",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["chemistry_key"] = "The UNIMOD accession, or the engine's name when there is none.",
                ["mzlib_category"] = MzlibCategoryDoc + " NULL where the row's names are in several categories, or no "
                    + "stored peptidoform carries one of them. So filter on `mzlib_categories`: a filter here drops a phosphosite "
                    + "named by both UniProt and the search.",
                ["mzlib_categories"] = "Every category the row's names are in, sorted. To keep a kind of modification: "
                    + "`list_has_any(mzlib_categories, ['UniProt', 'Common Biological', 'Trypsin Digested'])`.",
                ["sequence_window"] = "The residues around the site, as `ptm_sites.sequence_window` gives them: the key to "
                    + "match a site across species on. NULL where the row's names disagree. At a protein's end it is padded with "
                    + "`_` and holds few residues, so unrelated proteins can share one (`_______MAAAAAAG`): check the proteins there.",
                ["n_names"] = "How many engine names collapsed into this row. Greater than 1 is the case "
                    + "this view exists for.",
            }),
        [QuantificationMethodsTable] = QuantificationMethodsDoc(),
        [CoElutingFormsTable] = CoElutingFormsDoc(),
        [DatasetChecksTable] = DatasetChecksDoc(),
        [ReactomePathwaySizesTable] = ReactomePathwaySizesDoc(),
        [ProteinNamesTable] = ProteinNamesDoc(),
        [ReactomeDatasetPathwaysTable] = ReactomeDatasetPathwaysDoc(),
        [ReactomePathwaySizeRangeView] = ReactomePathwaySizeRangeDoc(),
        [DatasetFitnessView] = DatasetFitnessDoc(),
        [ModificationCategoriesTable] = new(
            "One row per dataset and modification name: the category MetaMorpheus wrote it under, read at build from "
            + "`peptidoforms.engine_full_sequences`. Join it to `ptm_sites` on (`dataset_id`, `modification_name`). "
            + "`ptm_sites_by_chemistry` already carries it.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["modification_name"] = "The name as `ptm_sites.modification_name` gives it, without its category.",
                ["mzlib_category"] = MzlibCategoryDoc + " NULL where one dataset writes the name under several.",
            }),
        ["age_effects_by_lifespan"] = new(
            "`age_effects`' SLOPES, each with its change per tenth of the species' own lifespan beside its change per decade: "
            + "8 years for a human, 2.9 months for a mouse, 3.6 months for a rat. That is the number to set beside another "
            + "species'; `beta` is not. Computed when read, from the row's `reference_lifespan_years`; the stored `beta` stays "
            + "per decade. Species are still never pooled. A stage contrast has no rate, so it has no row "
            + "here: read it in `age_effects`.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["beta_per_tenth_lifespan"] = "`beta * reference_lifespan_years / 100`: the change per tenth of the species' "
                    + "lifespan, in `beta`'s units. `se`, `ci_low` and `ci_high` are scaled alike.",
            }),
    };

    /// <summary>What an mzLib category is, for the two places that show one.</summary>
    private const string MzlibCategoryDoc =
        "The modification's category as MetaMorpheus and mzLib name it: `UniProt`, `Common Biological`, `Common Artifact`, "
        + "`Metal`, `Common Variable`, `Common Fixed`, `Multiplex Label`, `Trypsin Digested` (the GlyGly that ubiquitin leaves on "
        + "lysine) and others. It labels the kind of modification, and is not a verdict on one site: `UniProt` also holds "
        + "deamidation and methionine sulfoxide, which handling a sample causes too.";

    /// <summary>The key an engine table's rows are unique on, checked across every artefact loaded.</summary>
    /// <remarks>For logs it is logs' own key (D28 U15) with the gene set's sha256 beside its release, because
    /// two gene sets can share a release number and must not collapse.</remarks>
    public static readonly IReadOnlyDictionary<string, string[]> EngineKeys = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["gene_resolutions"] = ["search_database_sha256", "gene_set_sha256", "gene_set_release", "accession", "gene_id"],
    };

    /// <summary><c>samples</c> columns that hold an ontology TERM only, and the SDRF headers whose verbatim cell
    /// names the same thing. <c>characteristics[...]</c> is preferred to <c>factor value[...]</c> when both are
    /// present.</summary>
    public static readonly IReadOnlyList<KeyValuePair<string, string[]>> SampleNameColumns =
    [
        new("sex_name", ["characteristics[sex]", "factor value[sex]"]),
        new("organism_part_name", ["characteristics[organism part]", "factor value[organism part]"]),
        new("cell_type_name", ["characteristics[cell type]", "factor value[cell type]"]),
        new("disease_name", ["characteristics[disease]", "factor value[disease]"]),
    ];

    /// <summary>Descriptions for columns <c>build</c> adds to a schema table (they are in no LinkML file).</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> DerivedColumnDocs =
        new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal)
        {
            ["samples"] = SampleNameColumns.ToDictionary(
                kv => kv.Key,
                kv => $"The NAME the SDRF gives for `{RemoveSuffix(kv.Key, "_name")}`, as written (from "
                    + $"{string.Join(" or ", kv.Value)}), whether or not it carries an ontology term. Added by "
                    + "`datarepo build` from `sample_characteristics` (G74): the term column beside it is "
                    + "NULL whenever the SDRF names a value without a term, which is the common case, so "
                    + "read this column for what the deposit says. NULL here means no SDRF cell named one: "
                    + "from schema 0.0.12, a `sample_characteristics` row with `value_reserved` true says "
                    + "the SDRF was asked and answered `not available` (G42), and no row says it was never "
                    + "asked. Never mapped to a term here.",
                StringComparer.Ordinal),
            ["metrics"] = new Dictionary<string, string>(StringComparer.Ordinal) { [DefinitionVersionColumn] = DefinitionVersionDoc },
        };

    /// <summary>The core table the discovery census fills at build (<see cref="CandidateCensus"/>).</summary>
    public const string CandidatesTable = CandidateCensus.Table;

    /// <summary>What <c>dataset_candidates</c>' provenance columns mean in a catalog that LOADED a census
    /// (<c>catalog_tables.kind</c> <c>manifest</c>). Not in <see cref="DerivedColumnDocs"/>, which applies to every
    /// catalog: where no census was loaded the table is the empty core table, and its columns mean what every core
    /// table's do.</summary>
    public static readonly IReadOnlyDictionary<string, string> CensusColumnDocs = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["dataset_id"] = "The catalog's dataset for this accession, or NULL when the catalog holds none -- the "
            + "usual case for an accession the census excluded, and for an included one ingest has not reached "
            + "(the `catalog_checks` rows of kind `census` name those). A deposit the catalog serves in parts (a "
            + "split, `<accession>-<group>`) has one row per served part, each naming its dataset. The rows come "
            + "from the producer's discovery census, the TSV its manifest names as `candidates`, read by `datarepo "
            + "build` (`catalog_meta.notes.candidates` gives the file and its sha256), not from any bundle.",
        ["bundle_id"] = "The catalog's bundle for this row's dataset, or NULL when the catalog holds none.",
    };

    // --- discovery and selection ---------------------------------------------------------------------

    /// <summary>Every bundle written for one dataset, oldest first.</summary>
    /// <remarks>A dataset can have more than one: re-ingesting changed inputs writes a new content hash beside
    /// the old one rather than overwriting it, which is the whole point of content addressing.
    /// <c>written_utc</c> is recorded to the second, so two bundles written in the same second would otherwise
    /// order by hash -- which is arbitrary, and would make <c>--latest</c> mean "highest hash". The manifest's
    /// own mtime breaks the tie with the resolution the clock in the file lacks.</remarks>
    public static List<BundleRef> DiscoverBundles(string store, string datasetId)
    {
        var root = System.IO.Path.Combine(store, datasetId);
        if (!Directory.Exists(root)) return [];
        var found = SortedChildren(root)
            .Where(c => Directory.Exists(c) && File.Exists(System.IO.Path.Combine(c, BundleWriter.ManifestName)))
            .Select(BundleRef.Load)
            .ToList();
        return OldestFirst(found, r => r.WrittenUtc, r => System.IO.Path.Combine(r.Path, BundleWriter.ManifestName), r => r.BundleId);
    }

    /// <summary>Choose exactly one bundle per dataset, and refuse to guess.</summary>
    /// <param name="manifest">The producing instance's manifest. It stays the contract here for the same reason
    /// it is the contract for ingest (D9): which datasets belong in the repository is the producer's recorded
    /// decision, not something inferred from what happens to be on disk.</param>
    /// <param name="accessions">Datasets to include. Each is looked up in the manifest, so one the producer
    /// marked <c>hold</c> or <c>exclude</c> is refused with their own reason.</param>
    /// <param name="store">Override the manifest's store.</param>
    /// <param name="pins"><c>{accession: bundle id or unique prefix}</c>, for pinning a release to exact bundles.</param>
    /// <param name="latest">When a dataset has several bundles and none is pinned, take the newest instead of
    /// refusing.</param>
    /// <param name="release">The release this catalog is for. Every dataset must then be pinned, and
    /// <paramref name="latest"/> is refused: a release that can silently pick up a later re-ingest is not a
    /// release. Pinning is enforced here rather than merely defaulted, because the failure it
    /// prevents is invisible -- the catalog builds fine and says the wrong thing.</param>
    /// <exception cref="CatalogException">A dataset has no bundle, a pin matches none or several, or a dataset
    /// has several bundles with no pin and no <paramref name="latest"/>.</exception>
    /// <exception cref="DatasetExcludedException">The producer marked the dataset unfit to load.</exception>
    public static List<BundleRef> SelectBundles(
        Manifest manifest,
        IReadOnlyList<string> accessions,
        string? store = null,
        IReadOnlyDictionary<string, string>? pins = null,
        bool latest = false,
        string? release = null)
    {
        var root = !string.IsNullOrEmpty(store) ? store : manifest.Store;
        var rootText = SourcesPy.PathStr(root);
        pins ??= new Dictionary<string, string>();
        if (!string.IsNullOrEmpty(release))
        {
            if (latest)
                throw new CatalogException(
                    $"--release {release} and --latest are mutually exclusive. A release names the "
                    + "exact bundles it was checked against; --latest would let it pick up a later "
                    + "re-ingest silently. Pin each dataset with --bundle <accession>=<id>.");
            var unpinned = accessions.Where(a => !pins.ContainsKey(a)).ToList();
            if (unpinned.Count > 0)
                throw new CatalogException(
                    $"--release {release} needs every dataset pinned, and "
                    + $"{string.Join(", ", unpinned.Order(SourcesPy.CodePointOrder))} {(unpinned.Count == 1 ? "is" : "are")} not. Add "
                    + $"--bundle {unpinned[0]}=<id>; `datarepo build` without --release will list the "
                    + "ids on offer.");
        }
        var chosen = new List<BundleRef>();
        foreach (var accession in accessions)
        {
            manifest.Dataset(accession);  // the producer's gate, and it raises for us
            var candidates = DiscoverBundles(root, accession);
            if (candidates.Count == 0)
                throw new CatalogException($"{accession} has no bundle under {rootText}. Run `datarepo ingest` for it first.");
            var pin = pins.GetValueOrDefault(accession);
            if (!string.IsNullOrEmpty(pin))
            {
                var matches = candidates.Where(c => c.BundleId.StartsWith(pin, StringComparison.Ordinal)).ToList();
                if (matches.Count != 1)
                {
                    var known = string.Join(", ", candidates.Select(c => c.BundleId));
                    throw new CatalogException(
                        $"{accession}: --bundle {pin} matches {matches.Count} of the bundles on disk ({known})");
                }
                chosen.Add(matches[0]);
            }
            else if (candidates.Count == 1)
                chosen.Add(candidates[0]);
            else if (latest)
                chosen.Add(candidates[^1]);
            else
            {
                var listing = string.Join("\n    ", candidates.Select(c => $"{c.BundleId}  written {c.WrittenUtc}"));
                throw new CatalogException(
                    $"{accession} has {candidates.Count} bundles and nothing says which one this "
                    + $"catalog is of:\n    {listing}\n  Pin it with --bundle "
                    + $"{accession}=<id>, or pass --latest to take the newest.");
            }
        }
        return chosen;
    }

    /// <summary>Every study bundle written for one layer, oldest first. Same ordering rule as a dataset's.</summary>
    public static List<StudyBundleRef> DiscoverStudyBundles(string store, string layer)
    {
        var root = System.IO.Path.Combine(store, StudyDir, layer);
        if (!Directory.Exists(root)) return [];
        var found = SortedChildren(root)
            .Where(c => Directory.Exists(c) && File.Exists(System.IO.Path.Combine(c, StudyBundleManifest)))
            .Select(StudyBundleRef.Load)
            .ToList();
        return OldestFirst(found, r => r.WrittenUtc, r => System.IO.Path.Combine(r.Path, StudyBundleManifest), r => r.BundleId);
    }

    /// <summary>Every layer the store holds a delivery for, so <c>build</c> can say what is on offer.</summary>
    public static Dictionary<string, List<StudyBundleRef>> AvailableStudyLayers(string store)
    {
        var root = System.IO.Path.Combine(store, StudyDir);
        var found = new Dictionary<string, List<StudyBundleRef>>(StringComparer.Ordinal);
        if (!Directory.Exists(root)) return found;
        foreach (var child in SortedChildren(root))
        {
            if (!Directory.Exists(child)) continue;
            var name = System.IO.Path.GetFileName(child);
            var bundles = DiscoverStudyBundles(store, name);
            if (bundles.Count > 0) found[name] = bundles;
        }
        return found;
    }

    /// <summary>The newest of one layer's deliveries that this build can load: written at the version of the layer it carries.</summary>
    /// <remarks>A build refuses a delivery of another version. While an instance moves between releases its store holds both versions, so
    /// the newest of all would stop whichever program did not write it. Where none can be loaded, this is the newest, which the build
    /// then refuses and says why.</remarks>
    /// <param name="deliveries">The layer's deliveries, oldest first (<see cref="DiscoverStudyBundles"/>); at least one.</param>
    public static StudyBundleRef NewestDelivery(string layer, IReadOnlyList<StudyBundleRef> deliveries) =>
        (Tables.Study.ContainsKey(layer) ? deliveries.LastOrDefault(d => d.LayerVersion == SchemaContract.StudyVersion(layer)) : null) ?? deliveries[^1];

    /// <summary>Choose at most one study bundle per layer, and load none unless asked.</summary>
    /// <remarks><b>Study bundles are opt-in.</b> A build that names no layer gets the empty study tables it has
    /// had since 0.6.0, which is the honest default: a catalog that silently picked up whichever model results
    /// happened to be in the store would answer a benchmark question differently from one built an hour
    /// earlier, with nothing in either to say why.</remarks>
    /// <param name="store">The instance's bundle store; study bundles live under its <c>_study/</c> directory.</param>
    /// <param name="pins"><c>{layer: bundle id or unique prefix}</c>.</param>
    /// <param name="latest">Layers to take the newest delivery of, as <see cref="NewestDelivery"/> chooses it.</param>
    /// <param name="release">The release this catalog is for. <paramref name="latest"/> is then refused, for
    /// the same reason D11 refuses it for datasets -- a release that can pick up a later re-fit is not a release.</param>
    /// <exception cref="CatalogException">A layer has no delivery, a pin matches none or several, a layer is both
    /// pinned and asked for latest, or <paramref name="latest"/> is combined with <paramref name="release"/>.</exception>
    public static List<StudyBundleRef> SelectStudyBundles(
        string store,
        IReadOnlyDictionary<string, string>? pins = null,
        IReadOnlyList<string>? latest = null,
        string? release = null)
    {
        pins ??= new Dictionary<string, string>();
        latest ??= [];
        var both = pins.Keys.Intersect(latest).Order(SourcesPy.CodePointOrder).ToList();
        if (both.Count > 0)
            throw new CatalogException(
                $"study layer {string.Join(", ", both)} is both pinned with --study and asked for with "
                + "--study-latest. Say which delivery this catalog is of, once.");
        if (!string.IsNullOrEmpty(release) && latest.Count > 0)
            throw new CatalogException(
                $"--release {release} and --study-latest are mutually exclusive. A release names the "
                + "exact deliveries it was checked against; --study-latest would let it pick up a later "
                + "re-fit silently. Pin each layer with --study <layer>=<id>.");
        var chosen = new List<StudyBundleRef>();
        foreach (var layer in pins.Keys.Union(latest).Distinct().Order(SourcesPy.CodePointOrder))
        {
            var candidates = DiscoverStudyBundles(store, layer);
            if (candidates.Count == 0)
                throw new CatalogException(
                    $"study layer '{layer}' has no delivery under {SourcesPy.PathStr(System.IO.Path.Combine(store, StudyDir, layer))}. "
                    + "Run `datarepo study` for it first.");
            if (!pins.TryGetValue(layer, out var pin))
            {
                chosen.Add(NewestDelivery(layer, candidates));
                continue;
            }
            var matches = candidates.Where(c => c.BundleId.StartsWith(pin, StringComparison.Ordinal)).ToList();
            if (matches.Count != 1)
            {
                var known = string.Join(", ", candidates.Select(c => c.BundleId));
                throw new CatalogException(
                    $"study layer '{layer}': --study {pin} matches {matches.Count} of the deliveries on disk ({known})");
            }
            chosen.Add(matches[0]);
        }
        return chosen;
    }

    /// <summary>Content hash of the bundles, the schema, the study layers and the builder.</summary>
    /// <remarks>The same bundles built by the same code give the same id, so <c>build</c> can tell a rebuild
    /// from a no-op, and a release can record which catalog its citations were checked against. The package
    /// version hashed is this build's (<see cref="PackageVersion"/>), so a C# catalog's id differs from the
    /// Python's for the same bundles, by design.</remarks>
    /// <param name="packageVersion">The version to hash in place of this build's: what a release build of that
    /// version would print for the same bundles. Only a test needs it (the tutorial's ids, docs/getting-started.md).</param>
    /// <param name="manifest">The manifest the build is given: its non-content fields for these datasets are part
    /// of the catalog (G84), so rewording a note moves the id. Null builds as though no dataset had an entry.</param>
    public static string CatalogId(
        IReadOnlyList<BundleRef> bundles,
        IReadOnlyList<StudyBundleRef>? studyBundles = null,
        IReadOnlyList<ArtefactRef>? artefacts = null,
        string? packageVersion = null,
        Manifest? manifest = null,
        IReadOnlyList<PrideRecordRef>? prideRecords = null) =>
        CatalogIdOf(bundles, studyBundles, artefacts, packageVersion, Annotations(bundles, manifest), RunExclusions(bundles, manifest),
            Restrictions(bundles, manifest), Census(manifest), prideRecords: prideRecords, checks: AnnotationsActive ? manifest?.Checks() : null);

    /// <summary>Each bundle's dataset restrictions from <paramref name="manifest"/>, in dataset then use
    /// order. A dataset the manifest does not list, or lists without restrictions, has none.</summary>
    /// <remarks>From the manifest the catalog is BUILT with, for <see cref="Annotations"/>'s reason.</remarks>
    public static List<DatasetRestriction> Restrictions(IReadOnlyList<BundleRef> bundles, Manifest? manifest) =>
        bundles.OrderBy(r => r.DatasetId, SourcesPy.CodePointOrder)
            .SelectMany(r => manifest is not null && manifest.Datasets.TryGetValue(r.DatasetId, out var e)
                ? e.Restrictions.Select(p => new DatasetRestriction(r.DatasetId, r.BundleId, p.Use, p.Reason))
                : [])
            .ToList();

    /// <summary>The discovery census <paramref name="manifest"/> names as <c>candidates</c>, read and checked, or null
    /// when it names none -- or inside a <see cref="SchemaContract.Python0320"/> scope, whose catalogs had no census.</summary>
    /// <remarks>Read at build from the manifest the catalog is built with, like <see cref="Annotations"/>: the census is
    /// about the INSTANCE (every accession the producer screened, most of which have no bundle), so no ingest could
    /// carry it.</remarks>
    /// <exception cref="ManifestException">The census file is missing or malformed.</exception>
    public static CandidateCensus? Census(Manifest? manifest) => AnnotationsActive ? manifest?.Candidates() : null;

    /// <summary>Each bundle's runs that <paramref name="manifest"/> excludes from analysis (G85), in dataset then run
    /// order. A dataset the manifest does not list excludes nothing.</summary>
    /// <remarks>From the manifest the catalog is BUILT with, for <see cref="Annotations"/>'s reason: the field is not
    /// content, so a bundle carries no copy of it. Whether each run is a run of the bundle is checked by the build,
    /// against the loaded <c>runs</c>.</remarks>
    public static List<RunExclusion> RunExclusions(IReadOnlyList<BundleRef> bundles, Manifest? manifest) =>
        bundles.OrderBy(r => r.DatasetId, SourcesPy.CodePointOrder)
            .SelectMany(r => manifest is not null && manifest.Datasets.TryGetValue(r.DatasetId, out var e)
                ? e.ExcludedRuns.OrderBy(p => p.Run, SourcesPy.CodePointOrder)
                    .Select(p => new RunExclusion(r.DatasetId, r.BundleId, $"{r.DatasetId}:{p.Run}", p.Run, p.Reason))
                : [])
            .ToList();

    /// <summary>Each bundle's dataset with its non-content manifest fields from <paramref name="manifest"/>, in
    /// dataset order (G84).</summary>
    /// <remarks>The catalog takes these from the manifest it is BUILT with, not from the bundle, because they are
    /// not identity: rewording a note must not re-id a bundle (<see cref="DatasetEntry.NonContentFields"/>), and
    /// before this it therefore waited for the next re-ingest to reach anyone -- in fact it never reached the
    /// catalog at all, since no ingest wrote it into a row. A dataset the manifest does not list is kept, with
    /// <see cref="DatasetAnnotation.InManifest"/> false and every field null.</remarks>
    public static List<DatasetAnnotation> Annotations(IReadOnlyList<BundleRef> bundles, Manifest? manifest) =>
        bundles.OrderBy(r => r.DatasetId, SourcesPy.CodePointOrder).Select(r =>
        {
            if (manifest is null || !manifest.Datasets.TryGetValue(r.DatasetId, out var e))
                return new DatasetAnnotation(r.DatasetId, r.BundleId, false, null, null, null, null, null, null, null);
            return new DatasetAnnotation(r.DatasetId, r.BundleId, true, e.Status, DatasetEntry.Text(e.Reason),
                DatasetEntry.Text(e.Notes), e.Flags.ToList(), DatasetEntry.Text(e.ProvenanceSchema), DatasetEntry.Text(e.Sdrf),
                e.OperatorSdrf, e.SplitReason);
        }).ToList();

    private static string CatalogIdOf(
        IReadOnlyList<BundleRef> bundles,
        IReadOnlyList<StudyBundleRef>? studyBundles,
        IReadOnlyList<ArtefactRef>? artefacts,
        string? packageVersion,
        IReadOnlyList<DatasetAnnotation> annotations,
        IReadOnlyList<RunExclusion> exclusions,
        IReadOnlyList<DatasetRestriction> restrictions,
        CandidateCensus? census,
        string? dataRoot = null,
        string? derivedRoot = null,
        IReadOnlyList<PrideRecordRef>? prideRecords = null,
        DatasetChecks? checks = null)
    {
        var text = new StringBuilder();
        text.Append($"datarepo/{packageVersion ?? PackageVersion}\ncatalog/{CatalogVersion}\nschema/{SchemaContract.Version}\n");
        // A folder catalog's views name the store's files by absolute path, so two folder catalogs of one release over
        // two data roots are two different files; a one-file catalog holds copies and names no path. No line for it.
        if (dataRoot is not null) text.Append($"layout/views\ndata-root/{dataRoot}\n");
        // And where its per-deposit derived rows are, a directory named by the derivation id (D48 step 2b).
        if (derivedRoot is not null) text.Append($"derived-root/{derivedRoot}\n");
        // A study layer's tables are part of what a catalog holds, so its version is part of the catalog's
        // identity. Without this, adding a column to `age_effect` would leave two different catalogs sharing an id.
        foreach (var layer in Tables.StudyVersions.Keys.Order(SourcesPy.CodePointOrder))
            text.Append($"study/{layer}/{SchemaContract.StudyVersion(layer)}\n");
        foreach (var r in bundles.OrderBy(r => r.DatasetId, SourcesPy.CodePointOrder).ThenBy(r => r.BundleId, SourcesPy.CodePointOrder))
            text.Append($"{r.DatasetId}\t{r.BundleId}\n");
        // And so are its ROWS: a catalog built with a delivery of age effects and one built without it answer
        // 46 of aging's benchmark questions differently.
        foreach (var r in (studyBundles ?? []).OrderBy(r => r.Layer, SourcesPy.CodePointOrder).ThenBy(r => r.BundleId, SourcesPy.CodePointOrder))
            text.Append($"study-bundle/{r.Layer}\t{r.BundleId}\n");
        // And an engine's: a catalog serving one gene resolution and one serving another answer a gene question
        // differently, so they must not share an id.
        foreach (var r in (artefacts ?? []).OrderBy(r => r.Engine, SourcesPy.CodePointOrder).ThenBy(r => r.ArtefactId, SourcesPy.CodePointOrder))
            text.Append($"engine/{r.Engine}\t{r.ArtefactId}\n");
        // And the producer's prose (G84): two catalogs of the same bundles that tell a reader different notes are
        // different catalogs. Not the bundle id again -- that is above.
        if (AnnotationsActive)
            foreach (var a in annotations.OrderBy(a => a.DatasetId, SourcesPy.CodePointOrder))
                text.Append($"annotation/{a.DatasetId}\t{a.Canonical()}\n");
        // And which runs a reader must leave out (G85): two catalogs that exclude different runs answer an analysis
        // differently. A line per exclusion, none without, so a catalog that excludes nothing keeps the id it had.
        if (AnnotationsActive)
            foreach (var x in exclusions.OrderBy(x => x.DatasetId, SourcesPy.CodePointOrder).ThenBy(x => x.RunName, SourcesPy.CodePointOrder))
                text.Append($"run-exclusion/{x.DatasetId}\t{PyFormat.Json(new List<object?> { x.RunName, x.Reason }, ensureAscii: true)}\n");
        // And which uses a dataset is unfit for, on the same rule: none without, so a catalog that
        // restricts nothing keeps the id it had.
        if (AnnotationsActive)
            foreach (var x in restrictions.OrderBy(x => x.DatasetId, SourcesPy.CodePointOrder).ThenBy(x => x.Use, SourcesPy.CodePointOrder))
                text.Append($"restriction/{x.DatasetId}\t{PyFormat.Json(new List<object?> { x.Use, x.Reason }, ensureAscii: true)}\n");
        // And the discovery census: two catalogs that answer "why is PXDn not here?" differently are different
        // catalogs. The file's bytes, not its path (a moved file is the same census); no line without one, so a
        // manifest naming no census keeps the id it had.
        if (AnnotationsActive && census is not null)
            text.Append($"candidates/{census.Sha256}\n");
        // And the checks (REQ-DATAREPO-8), on the same rule: no line when none is registered.
        if (AnnotationsActive && DatasetChecksIdentity(checks) is { } asked) text.Append($"dataset-checks/{asked}\n");
        // And each deposit's PRIDE record (1.5.0 item 12): a refetch that finds a paper added answers "which papers" differently.
        // Not the release id: like the manifest's prose, a record describes the deposit, not the search. None without one.
        if (AnnotationsActive)
            foreach (var p in (prideRecords ?? []).OrderBy(p => p.Accession, SourcesPy.CodePointOrder))
                text.Append($"pride/{p.Accession}\t{p.Sha256}\n");
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..16];
    }

    /// <summary><c>{sha256: [dataset ids]}</c> for every target database the bundles searched, in first-seen order.</summary>
    private static List<KeyValuePair<string, List<string>>> TargetDatabases(IReadOnlyList<BundleRef> bundles)
    {
        var found = new List<KeyValuePair<string, List<string>>>();
        var index = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var r in bundles)
            foreach (var db in DatabasesRead(r))
            {
                if (ProteinDb.IsContaminantDatabase(SourcesPy.Str(db["path"]))) continue;
                var sha = SourcesPy.Str(db["sha256"]);
                if (!index.TryGetValue(sha, out var ids))
                {
                    index[sha] = ids = [];
                    found.Add(new(sha, ids));
                }
                ids.Add(r.DatasetId);
            }
        return found;
    }

    /// <summary>The engine artefacts that belong in a catalog of these bundles, and a coverage check each.</summary>
    /// <remarks>
    /// An artefact belongs when it was run on a database one of the bundles searched (design/RUNNER.md,
    /// "Catalog"). Artefacts load without being asked for, unlike study bundles, because their relevance is
    /// decided by their inputs rather than by a producer's delivery -- and the catalog id hashes every artefact
    /// loaded, so what was served is always named.
    /// <para>Refused rather than guessed: two artefacts of one engine for the same database (a re-run on a newer
    /// Ensembl release, say). Which resolution a catalog serves is the operator's decision; move the other out
    /// of <c>&lt;store&gt;/_engine/</c> to make it.</para>
    /// <para>A database with NO artefact is not a failure: the catalog builds without it, as an empty study
    /// layer does, and the coverage check -- which always passes -- says which databases lack one. Artefacts
    /// written against another schema version are skipped the same way and named.</para>
    /// </remarks>
    public static (List<ArtefactRef> Artefacts, List<CatalogCheck> Checks) SelectArtefacts(string store, IReadOnlyList<BundleRef> bundles)
    {
        var databases = TargetDatabases(bundles);
        var dbIndex = databases.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        var chosen = new List<ArtefactRef>();
        var checks = new List<CatalogCheck>();
        foreach (var engine in Runner.EngineTables.Values.Distinct().Order(SourcesPy.CodePointOrder))
        {
            var byDb = new Dictionary<string, List<ArtefactRef>>(StringComparer.Ordinal);
            var (served, skipped) = Runner.ServedArtefacts(Runner.DiscoverArtefacts(store, engine)
                .Where(r => r.Inputs.GetValueOrDefault("search_database") is { } sha && dbIndex.ContainsKey(sha)));
            var stale = skipped.Select(r => $"{r.ArtefactId} (schema {r.SchemaVersion})").ToList();
            foreach (var r in served)
            {
                var sha = r.Inputs["search_database"];
                if (!byDb.TryGetValue(sha, out var list)) byDb[sha] = list = [];
                list.Add(r);
            }
            foreach (var (sha, refs) in byDb.OrderBy(kv => kv.Key, SourcesPy.CodePointOrder))
            {
                if (refs.Count > 1)
                {
                    var listing = string.Join(", ", refs.Select(r => r.ArtefactId));
                    throw new CatalogException(
                        $"{engine}: {refs.Count} artefacts ({listing}) resolve the database {sha[..Math.Min(12, sha.Length)]}... "
                        + $"searched by {string.Join(", ", dbIndex[sha].Distinct().Order(SourcesPy.CodePointOrder))}. A catalog serves one. "
                        + $"Move the ones it should not serve out of {SourcesPy.PathStr(System.IO.Path.Combine(store, Runner.EngineDir, engine))}.");
                }
                chosen.Add(refs[0]);
            }
            var uncovered = databases.Select(kv => kv.Key).Where(sha => !byDb.ContainsKey(sha)).Order(SourcesPy.CodePointOrder).ToList();
            string? detail = null;
            if (uncovered.Count > 0)
                detail = "no artefact for " + string.Join("; ", uncovered.Select(sha =>
                    $"{sha[..Math.Min(12, sha.Length)]} ({string.Join(", ", dbIndex[sha].Distinct().Order(SourcesPy.CodePointOrder))})"));
            if (stale.Count > 0)
                detail = (detail is not null ? detail + "; " : "") + "skipped, other schema: " + string.Join(", ", stale);
            checks.Add(new CatalogCheck(
                $"{engine} coverage (databases with an artefact)", "engine-coverage", true,
                databases.Count - uncovered.Count, databases.Count, detail));
        }
        if (GoActive)
        {
            SelectGo(store, bundles, chosen, checks);
            SelectReactome(store, bundles, chosen, checks);
            SelectProteinNames(store, bundles, chosen, checks);
            SelectOrthology(store, chosen, checks);
            SelectPtmQtl(store, bundles, chosen, checks);
            SelectDifferential(store, bundles, chosen, checks);
        }
        return (chosen, checks);
    }

    /// <summary>The registered orthology snapshot a catalog cites: at most one.</summary>
    /// <remarks>
    /// <para>A snapshot belongs to no bundle: it is kept whole in the artefact's <c>snapshot/</c> directory, and the build
    /// copies its rows, through its own <c>views.sql</c>, into the orthology tables (<see cref="BuildOrthology"/>, from
    /// catalog format 17). Loading it also puts one row in <c>catalog_engine_artefacts</c> and its id into the catalog id,
    /// so a catalog names exactly the snapshot it serves.</para>
    /// <para>Two registered snapshots are refused rather than one picked, as two go or logs artefacts for one input
    /// are: which one a catalog serves is the operator's decision. None is not a failure; the check says so.</para>
    /// </remarks>
    private static void SelectOrthology(string store, List<ArtefactRef> chosen, List<CatalogCheck> checks)
    {
        var (current, skipped) = Runner.ServedArtefacts(Runner.DiscoverArtefacts(store, Runner.OrthologyEngine));
        var stale = skipped.Select(r => $"{r.ArtefactId} (schema {r.SchemaVersion})").ToList();
        if (current.Count > 1)
            throw new CatalogException(
                $"{Runner.OrthologyEngine}: {current.Count} snapshots are registered ({string.Join(", ", current.Select(r => r.ArtefactId))}). "
                + "A catalog serves one. Move the ones it should not serve out of "
                + $"{SourcesPy.PathStr(System.IO.Path.Combine(store, Runner.EngineDir, Runner.OrthologyEngine))}.");
        chosen.AddRange(current);
        string? detail = current.Count == 0 ? "no snapshot registered" : null;
        if (stale.Count > 0) detail = (detail is not null ? detail + "; " : "") + "skipped, other schema: " + string.Join(", ", stale);
        checks.Add(new CatalogCheck($"{Runner.OrthologyEngine} (snapshots registered)", "engine-coverage", true, current.Count, 1, detail));
    }

    /// <summary>The registered snapshot's gene sets are the ones the loaded gene resolutions used.</summary>
    /// <remarks>Each <c>gene_resolutions</c> row carries the <c>gene_set_sha256</c> it was resolved against, and the
    /// snapshot's manifest names one gene set per species. A row whose gene set is not one of the snapshot's means
    /// the two were built from different Ensembl gene sets, and a gene id joined across them could mean another gene,
    /// so the build fails. Checked here, where both are loaded together, rather than at registration, where
    /// either could still change.</remarks>
    public static List<CatalogCheck> CheckOrthology(DuckDBConnection con, IReadOnlyList<ArtefactRef> artefacts)
    {
        var snapshot = artefacts.SingleOrDefault(a => a.Engine == Runner.OrthologyEngine);
        if (snapshot is null) return [];
        var record = SourcesPy.Get(snapshot.Record, "snapshot") as IReadOnlyDictionary<string, object?> ?? new Dictionary<string, object?>();
        var sets = (SourcesPy.Get(record, "gene_set_sha256") as IReadOnlyDictionary<string, object?>)?
            .Values.Select(v => SourcesPy.Str(v)).ToHashSet(StringComparer.Ordinal) ?? [];
        var used = new List<string>();
        using (var cmd = con.CreateCommand())
        {
            cmd.CommandText = "SELECT DISTINCT gene_set_sha256 FROM gene_resolutions WHERE gene_set_sha256 IS NOT NULL ORDER BY 1";
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) used.Add(reader.GetString(0));
        }
        var foreign = used.Where(s => !sets.Contains(s)).ToList();
        return
        [
            new CatalogCheck($"{Runner.OrthologyEngine}/{snapshot.ArtefactId} gene sets (gene_resolutions)", "engine-consistency",
                foreign.Count == 0, foreign.Count, 0,
                foreign.Count == 0
                    ? $"{used.Count} gene set(s) in gene_resolutions, all the snapshot's"
                    : $"gene_resolutions used gene set(s) {string.Join(", ", foreign.Select(s => s[..Math.Min(12, s.Length)]))} that the "
                      + "snapshot was not built from: re-resolve with logs' gene sets, or register the snapshot built from these"),
        ];
    }

    // --- the build -------------------------------------------------------------------------------------

    /// <summary>Load bundles into one DuckDB catalog at <paramref name="out"/>.</summary>
    /// <param name="bundles">Exactly one bundle per dataset, as <see cref="SelectBundles"/> returns.</param>
    /// <param name="out">The catalog file to write. It is replaced atomically: the build happens in a temporary
    /// file beside it, so a failed build leaves the previous catalog serving.</param>
    /// <param name="overwrite">Rebuild even when a catalog with this id is already there.</param>
    /// <param name="instance">The producing instance's name, recorded in <c>catalog_meta</c>.</param>
    /// <param name="notes">Anything else worth recording, e.g. the release this catalog was built for. Kept in
    /// insertion order, as Python's <c>json.dumps</c> of a dict.</param>
    /// <param name="studyBundles">At most one delivery per study layer, as <see cref="SelectStudyBundles"/>
    /// returns. Empty is the normal case and leaves the study tables empty, which is an answer rather than an
    /// omission.</param>
    /// <param name="artefacts">Engine artefacts to load, as <see cref="SelectArtefacts"/> returns.</param>
    /// <param name="engineChecks">The coverage checks <see cref="SelectArtefacts"/> returned, recorded with the rest.</param>
    /// <param name="manifest">The producing instance's manifest. Its non-content fields for each dataset go into
    /// <c>dataset_annotations</c> and the catalog id (G84); a dataset it does not list says so in
    /// <c>catalog_checks</c>.</param>
    /// <returns><see cref="CatalogResult.Skipped"/> is true when the catalog was already current.</returns>
    /// <exception cref="CatalogException">No bundles, two bundles for one dataset, a bundle written against a
    /// different schema version, or checks that fail. Nothing is moved into place in those cases.</exception>
    public static CatalogResult BuildCatalog(
        IReadOnlyList<BundleRef> bundles,
        string @out,
        bool overwrite = false,
        string? instance = null,
        IReadOnlyDictionary<string, object?>? notes = null,
        IReadOnlyList<StudyBundleRef>? studyBundles = null,
        IReadOnlyList<ArtefactRef>? artefacts = null,
        IReadOnlyList<CatalogCheck>? engineChecks = null,
        Manifest? manifest = null,
        int? keep = null,
        IReadOnlyList<PrideRecordRef>? prideRecords = null)
    {
        if (bundles.Count == 0) throw new CatalogException("no bundles to build a catalog from");
        var pride = AnnotationsActive ? (prideRecords ?? []).ToList() : [];
        var layout = LayoutOf(@out);
        if (layout == CatalogLayout.Folder && SchemaContract.IsPython0320)
            throw new CatalogException("a Python 0.32.0 parity build writes one .duckdb file: name one with --out");
        if (keep is < 1) throw new CatalogException($"--keep must keep at least the current catalog, got {keep}");
        if (keep is not null && layout == CatalogLayout.File)
            throw new CatalogException("--keep prunes the versioned files of a catalog folder, and --out names one .duckdb file");
        var views = layout == CatalogLayout.Folder;

        var seen = new Dictionary<string, BundleRef>(StringComparer.Ordinal);
        foreach (var r in bundles)
        {
            if (seen.TryGetValue(r.DatasetId, out var prior))
                throw new CatalogException(
                    $"{r.DatasetId} appears twice ({prior.BundleId} and "
                    + $"{r.BundleId}). A catalog holds one bundle per dataset.");
            seen[r.DatasetId] = r;
            if (!SchemaContract.Serves(r.SchemaVersion))
                throw new CatalogException(
                    $"{r.DatasetId} bundle {r.BundleId} was written against schema "
                    + $"{r.SchemaVersion}, and this build serves schema {SchemaContract.ServedText}. Re-ingest "
                    + "it, or build with the ingester that wrote it.");
        }

        var study = (studyBundles ?? []).ToList();
        var seenLayers = new Dictionary<string, StudyBundleRef>(StringComparer.Ordinal);
        foreach (var r in study)
        {
            if (!Tables.Study.ContainsKey(r.Layer))
            {
                var layers = string.Join(", ", Tables.Study.Keys.Order(SourcesPy.CodePointOrder));
                throw new CatalogException(
                    $"study bundle {r.BundleId} delivers layer '{r.Layer}', which this build does "
                    + $"not carry. Layers available: {(layers.Length > 0 ? layers : "(none)")}.");
            }
            if (seenLayers.TryGetValue(r.Layer, out var prior))
                throw new CatalogException(
                    $"study layer '{r.Layer}' appears twice ({prior.BundleId} and "
                    + $"{r.BundleId}). A catalog holds one delivery per layer.");
            seenLayers[r.Layer] = r;
            if (r.LayerVersion != SchemaContract.StudyVersion(r.Layer))
                throw new CatalogException(
                    $"study bundle {r.BundleId} was written against {r.Layer} "
                    + $"{r.LayerVersion}, and this build carries {SchemaContract.StudyVersion(r.Layer)}. A "
                    + "column added between the two would land silently null, so re-run "
                    + "`datarepo study`, or build with the version that wrote it.");
        }

        var engines = (artefacts ?? []).ToList();
        foreach (var r in engines)
            if (!Runner.Serves(r))
                throw new CatalogException(
                    $"engine artefact {r.ArtefactId} ({r.Engine}) was written against schema "
                    + $"{r.SchemaVersion}, and this build serves {SchemaContract.ServedText}"
                    + (SchemaContract.Serves(r.SchemaVersion) ? ", but a table it wrote has changed since" : "") + ". Re-run it.");

        var datasets = seen.Keys.Order(SourcesPy.CodePointOrder).ToList();
        // Refused before anything is staged, since nothing loaded can change it. Python 0.32.0 had no splits.
        var splitCheck = AnnotationsActive ? SplitCheck(bundles) : null;
        if (splitCheck is { Ok: false })
            throw new CatalogException(
                "the bundles do not hold together as one catalog, so nothing was written:\n"
                + $"  - {splitCheck.Name}: {PyOptional(splitCheck.Observed)} vs {PyOptional(splitCheck.Expected)} ({splitCheck.Detail})");
        var annotations = Annotations(bundles, manifest);
        var exclusions = RunExclusions(bundles, manifest);
        var restrictions = Restrictions(bundles, manifest);
        var census = Census(manifest);
        var fitness = AnnotationsActive ? manifest?.Checks() : null;
        var dataRoot = views ? DataRoot(bundles, study, engines) : null;
        var derivedRoot = views ? DerivedRootOf(System.IO.Path.GetFullPath(@out)) : null;
        var cid = CatalogIdOf(bundles, study, engines, null, annotations, exclusions, restrictions, census, dataRoot, derivedRoot, pride, fitness);
        var rid = ReleaseId(bundles, study, engines);
        if (census is not null)
        {
            // Where the census came from, beside the manifest the CLI records: the path a reader can open and the
            // sha256 the id hashed. Only when there is one, so a build without a census writes the notes it did.
            var withCensus = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var (k, v) in notes ?? new Dictionary<string, object?>()) withCensus[k] = v;
            withCensus["candidates"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["path"] = BundleWriter.PathText(census.Path),
                ["sha256"] = census.Sha256,
                ["rows"] = (long)census.Rows.Count,
            };
            notes = withCensus;
        }
        if (fitness is { Path: not null })
            notes = new Dictionary<string, object?>(notes ?? new Dictionary<string, object?>(), StringComparer.Ordinal)
            {
                [DatasetChecksTable] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["path"] = BundleWriter.PathText(fitness.Path),
                    ["sha256"] = fitness.Sha256,
                    ["rows"] = (long)fitness.Rows.Count,
                },
            };
        // A folder build writes a new versioned file and never replaces one a reader may hold; a file build writes --out.
        var folder = views ? System.IO.Path.GetFullPath(@out) : null;
        var full = views ? System.IO.Path.Combine(folder!, CatalogPointer.FileOf(cid)) : System.IO.Path.GetFullPath(@out);
        var shown = views ? BundleWriter.PathText(full) : @out;
        var staging = StagedCatalogs.PathFor(full, cid);
        // A killed build cannot remove what it staged, so every build removes what dead builds left.
        // In a folder every catalog id stages its own file, so the sweep covers them all.
        var (stagedRemoved, stagedKept) = StagedCatalogs.Sweep(full, staging, views ? ".catalog-" : null);
        if (!overwrite && ReadCatalogId(full) == cid)
        {
            // An unchanged folder catalog becomes the current one again (a rebuild after a rollback, say).
            var current = views ? WritePointer(folder!, full, cid, rid) : null;
            return new CatalogResult
            {
                Path = shown, CatalogId = cid, ReleaseId = rid, Layout = layout, Pointer = current,
                Pruned = views && keep is not null ? Prune(folder!, keep.Value, full) : [],
                Datasets = datasets, Bundles = bundles, StudyBundles = study, Artefacts = engines, Skipped = true,
                StagedRemoved = stagedRemoved, StagedKept = stagedKept,
            };
        }

        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        DeleteDatabase(staging);
        StagedCatalogs.Claim(staging);

        Dictionary<string, long> rowCounts;
        Dictionary<string, long> studyCounts;
        List<CatalogCheck> checks;
        CatalogCheck[] datasetChecks = [];
        int indexes;
        var timings = new List<KeyValuePair<string, TimeSpan>>();
        int derivedComputed, derivedReused;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        void Lap(string phase)
        {
            timings.Add(new(phase, clock.Elapsed));
            clock.Restart();
        }
        try
        {
            using (var con = Open(staging, readOnly: false))
            {
                rowCounts = LoadTables(con, bundles, views);
                var filterCounts = AddFilterCounts(con, bundles);
                foreach (var ((_, table), n) in filterCounts) rowCounts[table] = rowCounts.GetValueOrDefault(table) + n;
                Lap("tables");
                var derivedChecks = BuildDerived(con, bundles, Lap, derivedRoot, out derivedComputed, out derivedReused, out var reconciliationTerms);
                studyCounts = CreateStudyTables(con, study);
                foreach (var (k, v) in CreateEngineTables(con, engines, views)) rowCounts[k] = v;
                foreach (var (k, v) in LoadPtmQtlRows(con, bundles, engines, views)) rowCounts[k] = v;
                LoadDifferentialRows(con, bundles, engines, views);
                BuildEngineDerived(con, bundles);
                Lap("study and engines");
                foreach (var (k, v) in BuildOrthology(con, engines)) rowCounts[k] = v;
                Lap("orthology");
                foreach (var (k, v) in BuildGo(con, bundles, engines)) rowCounts[k] = v;
                Lap("go");
                foreach (var (k, v) in BuildReactome(con, bundles, engines)) rowCounts[k] = v;
                Lap("reactome");
                if (GoActive) rowCounts[ProteinNamesTable] = BuildProteinNames(con, engines);
                Lap("protein names");
                if (AnnotationsActive)
                {
                    CreateAnnotations(con, annotations);
                    CreateRunExclusions(con, exclusions);
                    CreateRestrictions(con, restrictions);
                    CreateDeposits(con);
                    CreateQuantificationMethods(con, bundles);
                    CreateCoElutingForms(con, bundles);
                    PrideRecords.CreateTables(con, pride);
                    CreateDatasetChecksTable(con);
                    foreach (var (name, body) in RunViews) Exec(con, $"CREATE VIEW \"{name}\" AS {body}");
                    datasetChecks = LoadDatasetChecks(con, bundles, fitness);
                }
                if (census is not null) rowCounts[CandidateCensus.Table] = LoadCandidates(con, census, bundles);
                Lap("manifest");
                checks = [
                    .. CheckRowCounts(con, bundles, filterCounts),
                    .. views ? [IntegrityCheckedAtIngest()] : CheckIntegrity(con),
                    .. CheckDia(con),
                    .. derivedChecks,
                    .. ModificationCategoryCheck(con),
                    .. PeptidoformPsmCheck(con),
                ];
                Lap("checks: bundles");
                checks.AddRange(CheckStudy(con, study));
                Lap("checks: study");
                checks.AddRange(CheckEngines(con, engines.Where(r => !Runner.GoEngines.Contains(r.Engine) && !Runner.ReactomeEngines.Contains(r.Engine)
                    && r.Engine != Runner.ProteinNames && !PtmQtlTables.ContainsKey(r.Engine)).ToList()));
                checks.AddRange(CheckGoTables(con, bundles, engines));
                checks.AddRange(CheckReactomeTables(con, bundles, engines));
                checks.AddRange(CheckOrthology(con, engines));
                checks.AddRange(CheckOrthologyTables(con, engines));
                checks.AddRange(CheckPtmQtl(con, engines));
                Lap("checks: engines");
                checks = [
                    .. checks,
                    .. engineChecks ?? [],
                    .. AnnotationsActive ? [AnnotationCheck(annotations), splitCheck!] : Array.Empty<CatalogCheck>(),
                    .. OlderSchemaCheck(bundles, engines) is { } older ? [older] : Array.Empty<CatalogCheck>(),
                    .. AnnotationsActive && exclusions.Count > 0 ? [RunExclusionCheck(con, exclusions)] : Array.Empty<CatalogCheck>(),
                    .. census is not null ? CensusChecks(census, bundles) : Array.Empty<CatalogCheck>(),
                    .. datasetChecks,
                ];
                var failed = checks.Where(c => !c.Ok).ToList();
                if (failed.Count > 0)
                {
                    var detail = string.Join("\n  - ", failed.Select(c =>
                        $"{c.Name}: {PyOptional(c.Observed)} vs {PyOptional(c.Expected)}"
                        + (c.Detail is { Length: > 0 } ? $" ({c.Detail})" : "")));
                    throw new CatalogException(
                        "the bundles do not hold together as one catalog, so nothing was written:\n"
                        + $"  - {detail}");
                }
                Lap("checks: manifest");
                indexes = BuildIndexes(con);
                Lap("indexes");
                WriteCatalogTables(con, bundles, rowCounts, checks, cid, instance, notes, study, studyCounts, engines, census is not null,
                    rid, layout, dataRoot, derivedRoot, reconciliationTerms);
            }
            Lap("catalog tables");
            // A file shorter than its own header says is never moved into place.
            using (var written = Open(staging, readOnly: true))
                if (CatalogFile.Shortfall(written, staging) is { } shortBy)
                    throw new CatalogException($"the new catalog was not written whole, so it was not moved into place: {shortBy}");
        }
        catch
        {
            DeleteDatabase(staging);
            StagedCatalogs.Release(staging);
            throw;
        }

        try
        {
            ReplaceFile(staging, full, ReplaceBudget);
            StagedCatalogs.Release(staging);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            StagedCatalogs.Release(staging);
            // 1.3.0 let this escape unhandled and left the new catalog behind, 30 GB at a time.
            var holders = FileHolders.Of(full, staging);
            var heldBy = holders.Count > 0
                ? $"Held by {string.Join(", ", holders)}. "
                : "Windows did not say which process holds it. ";
            if (!File.Exists(full))
                throw new CatalogException(
                    $"the new catalog could not be moved to {full} within {ReplaceBudget.TotalSeconds:0} s: {e.Message} "
                    + heldBy + $"The previous catalog had been deleted. The new one is complete: rename {staging} to {full}.");
            var removed = TryDeleteDatabase(staging);
            throw new CatalogException(
                $"{full} could not be replaced by the new catalog within {ReplaceBudget.TotalSeconds:0} s: {e.Message} "
                + heldBy + "That process does not allow the catalog to be deleted, which a DuckDB reader (a datarepo MCP "
                + "server, `datarepo site`, a script) does allow, so it is something else: antivirus, the indexer, a backup "
                + "or a copy. The previous catalog is unchanged. "
                + (removed
                    ? "The new one was deleted; build again once nothing holds the catalog."
                    : $"The new one could not be deleted either: delete {staging} once nothing holds it."));
        }
        var pointer = views ? WritePointer(folder!, full, cid, rid) : null;
        Lap("move");
        var counts = new Dictionary<string, long>(rowCounts, StringComparer.Ordinal);
        foreach (var (k, v) in studyCounts) if (v != 0) counts[k] = v;
        return new CatalogResult
        {
            Path = shown, CatalogId = cid, ReleaseId = rid, Layout = layout, Pointer = pointer,
            Pruned = views && keep is not null ? Prune(folder!, keep.Value, full) : [],
            Datasets = datasets, Bundles = bundles, StudyBundles = study,
            Artefacts = engines, RowCounts = counts, Checks = checks, Indexes = indexes,
            StagedRemoved = stagedRemoved, StagedKept = stagedKept, Timings = timings,
            DerivedComputed = derivedComputed, DerivedReused = derivedReused,
        };
    }

    /// <summary>Points <paramref name="folder"/>'s <c>latest.json</c> at <paramref name="catalogFile"/> (<see cref="CatalogPointer"/>):
    /// written beside it under a temporary name, then moved over the old pointer, so a reader never sees half of one.</summary>
    /// <returns>The pointer's path.</returns>
    private static string WritePointer(string folder, string catalogFile, string catalogId, string releaseId)
    {
        var pointer = System.IO.Path.Combine(folder, CatalogPointer.FileName);
        var doc = new OrderedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["catalog"] = System.IO.Path.GetFileName(catalogFile),
            ["catalog_id"] = catalogId,
            ["release_id"] = releaseId,
            ["catalog_version"] = CatalogVersion,
            ["builder_version"] = PackageVersion,
            ["pointed_utc"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'+00:00'", CultureInfo.InvariantCulture),
        };
        var temporary = System.IO.Path.Combine(folder, $".{CatalogPointer.FileName}.{Environment.ProcessId}.tmp");
        File.WriteAllText(temporary, PyFormat.JsonIndented(doc) + "\n", new UTF8Encoding(false));
        ReplaceFile(temporary, pointer, ReplaceBudget);
        return BundleWriter.PathText(pointer);
    }

    /// <summary>The layout <c>--out</c> asks for: a name ending <c>.duckdb</c> is one file, anything else a folder.</summary>
    public static CatalogLayout LayoutOf(string @out) =>
        @out.EndsWith(".duckdb", StringComparison.OrdinalIgnoreCase) ? CatalogLayout.File : CatalogLayout.Folder;

    /// <summary>The store a folder catalog's views read, as the absolute posix prefix every view path starts with.</summary>
    /// <remarks>One root, because the MCP sandbox allows exactly one directory (D14 kept, D48 step 1): bundles
    /// (<c>&lt;store&gt;/&lt;dataset&gt;/&lt;bundle&gt;</c>), study deliveries (<c>&lt;store&gt;/_study/&lt;layer&gt;/&lt;id&gt;</c>)
    /// and engine artefacts (<c>&lt;store&gt;/_engine/&lt;engine&gt;/&lt;id&gt;</c>) must all sit in it.</remarks>
    /// <exception cref="CatalogException">They do not share one store.</exception>
    private static string DataRoot(IReadOnlyList<BundleRef> bundles, IReadOnlyList<StudyBundleRef> study, IReadOnlyList<ArtefactRef> artefacts)
    {
        static string Up(string path, int levels)
        {
            var dir = System.IO.Path.GetFullPath(path);
            for (var i = 0; i < levels; i++) dir = System.IO.Path.GetDirectoryName(dir)!;
            return AsPosix(dir).TrimEnd('/') + "/";
        }
        var roots = bundles.Select(b => (Up(b.Path, 2), $"bundle {b.BundleId}"))
            .Concat(study.Select(s => (Up(s.Path, 3), $"study bundle {s.BundleId}")))
            .Concat(artefacts.Select(a => (Up(a.Path, 3), $"engine artefact {a.ArtefactId}")))
            .ToList();
        var root = roots[0].Item1;
        var other = roots.FirstOrDefault(r => !string.Equals(r.Item1, root, StringComparison.OrdinalIgnoreCase));
        if (other.Item1 is not null)
            throw new CatalogException(
                $"a catalog folder reads one store, and {other.Item2} is in {other.Item1}, not {root}. "
                + "Build from one store, or write one .duckdb file instead (--out <name>.duckdb).");
        return root;
    }

    /// <summary>What a catalog's data is (D48 rule 9): the schema and the sorted bundles, study deliveries and engine
    /// artefacts. Not the builder, the layout or the data root, which <see cref="CatalogId"/> covers: a local and a
    /// hosted catalog of one release, or two builders' catalogs of it, share this and differ there.</summary>
    /// <remarks>Rule 9 names the bundles and the schema. The study deliveries and engine artefacts are data in the same
    /// sense (an age effect, a gene resolution), so two catalogs that differ in them are not one release.</remarks>
    public static string ReleaseId(IReadOnlyList<BundleRef> bundles, IReadOnlyList<StudyBundleRef>? study = null, IReadOnlyList<ArtefactRef>? artefacts = null)
    {
        var text = new StringBuilder($"datarepo-release\nschema/{SchemaContract.Version}\n");
        foreach (var r in bundles.OrderBy(r => r.DatasetId, SourcesPy.CodePointOrder).ThenBy(r => r.BundleId, SourcesPy.CodePointOrder))
            text.Append($"bundle/{r.DatasetId}\t{r.BundleId}\n");
        foreach (var r in (study ?? []).OrderBy(r => r.Layer, SourcesPy.CodePointOrder).ThenBy(r => r.BundleId, SourcesPy.CodePointOrder))
            text.Append($"study-bundle/{r.Layer}\t{r.BundleId}\n");
        foreach (var r in (artefacts ?? []).OrderBy(r => r.Engine, SourcesPy.CodePointOrder).ThenBy(r => r.ArtefactId, SourcesPy.CodePointOrder))
            text.Append($"engine/{r.Engine}\t{r.ArtefactId}\n");
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..16];
    }

    /// <summary>Deletes the folder's catalog files beyond the newest <paramref name="keep"/>, never the current one and
    /// never one built for a release (<c>--release</c>).</summary>
    /// <remarks>Deleting a file a DuckDB reader holds is allowed (it keeps its copy); a file something else holds is
    /// skipped and tried again next time.</remarks>
    /// <returns>The files deleted.</returns>
    private static List<string> Prune(string folder, int keep, string current)
    {
        var files = Directory.EnumerateFiles(folder, "catalog-*.duckdb")
            .Select(f => new FileInfo(f))
            .OrderByDescending(f => f.LastWriteTimeUtc).ThenByDescending(f => f.Name, StringComparer.Ordinal)
            .ToList();
        var pruned = new List<string>();
        foreach (var file in files.Skip(keep))
        {
            if (string.Equals(file.FullName, System.IO.Path.GetFullPath(current), StringComparison.OrdinalIgnoreCase)) continue;
            if (ReleaseOf(file.FullName) is not null) continue;
            if (TryDeleteDatabase(file.FullName)) pruned.Add(BundleWriter.PathText(file.FullName));
        }
        return pruned;
    }

    /// <summary>The release a catalog file was built for (<c>catalog_meta.notes.release</c>), or null.</summary>
    private static string? ReleaseOf(string path)
    {
        try
        {
            using var con = Open(path, readOnly: true);
            if (Query(con, "SELECT notes FROM catalog_meta").SingleOrDefault()?[0] is not string notes) return null;
            using var doc = System.Text.Json.JsonDocument.Parse(notes);
            return doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                && doc.RootElement.TryGetProperty("release", out var release) && release.ValueKind == System.Text.Json.JsonValueKind.String
                ? release.GetString() : null;
        }
        catch (Exception e) when (e is DuckDBException or IOException or System.Text.Json.JsonException)
        {
            return "unreadable";  // not ours to delete
        }
    }

    /// <summary>The row a folder catalog records in place of re-running ingest's integrity checks over every table (D48 1c).</summary>
    private static CatalogCheck IntegrityCheckedAtIngest() => new(
        "integrity (uniqueness and references, per bundle)", "integrity", true, null, null,
        "checked when each bundle was written, and not re-run here: the ingest refuses a bundle whose tables do not hold "
        + "together, every identifier is namespaced by its dataset, and the row counts above show each table is the one "
        + "its bundle.json lists");

    /// <summary><c>dataset_annotations</c>: one row per dataset, from the build's manifest (G84).</summary>
    private static void CreateAnnotations(DuckDBConnection con, IReadOnlyList<DatasetAnnotation> annotations)
    {
        Exec(con, $@"
        CREATE TABLE ""{AnnotationsTable}"" (
            dataset_id VARCHAR, bundle_id VARCHAR, in_manifest BOOLEAN, status VARCHAR, reason VARCHAR,
            notes VARCHAR, flags VARCHAR[], provenance_schema VARCHAR, sdrf VARCHAR, operator_sdrf VARCHAR,
            split_reason VARCHAR
        )
        ");
        foreach (var a in annotations)
            Exec(con, $"INSERT INTO \"{AnnotationsTable}\" VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)",
                a.DatasetId, a.BundleId, a.InManifest, a.Status, a.Reason, a.Notes, a.Flags?.ToList(), a.ProvenanceSchema, a.Sdrf,
                a.OperatorSdrf, a.SplitReason);
    }

    /// <summary><c>dataset_overview.split_reason</c> from <c>dataset_annotations</c>, and <c>deposits</c>: one row per
    /// ProteomeXchange accession, naming the searches served for it.</summary>
    /// <remarks>Needs <c>dataset_annotations</c> and the overview's <c>accession</c> and <c>split_group</c>. The reason
    /// is read only for a split search: a bare key's entry cannot carry one (<see cref="Manifest.Load"/> refuses it).</remarks>
    private static void CreateDeposits(DuckDBConnection con)
    {
        Exec(con, "ALTER TABLE dataset_overview ADD COLUMN split_reason VARCHAR");
        Exec(con, $@"
        UPDATE dataset_overview o SET split_reason = a.split_reason
        FROM ""{AnnotationsTable}"" a WHERE a.dataset_id = o.dataset_id AND o.split_group IS NOT NULL
        ");
        Exec(con, $@"
        CREATE TABLE ""{DepositsTable}"" AS
        SELECT
            accession,
            count(*)                                                                  AS n_datasets,
            list_sort(list(dataset_id))                                               AS dataset_ids,
            coalesce(list_sort(list(split_group) FILTER (WHERE split_group IS NOT NULL)), []::VARCHAR[])   AS split_groups,
            coalesce(list_sort(list(DISTINCT split_reason) FILTER (WHERE split_reason IS NOT NULL)), []::VARCHAR[]) AS split_reasons,
            CAST(sum(n_runs) AS BIGINT)                                               AS n_runs
        FROM dataset_overview
        GROUP BY accession
        ORDER BY accession
        ");
    }

    /// <summary>The reasons a <c>split_reason</c> may give, as a description names them (<c>`a`, `b` or `c`</c>), in the
    /// order the manifest's refusal lists them.</summary>
    /// <remarks>Read from <see cref="DatasetEntry.SplitReasons"/>, so a reason PXReprise adds reaches every description
    /// with it. The descriptions once listed four reasons by hand and missed the fifth, <c>tissue</c>.</remarks>
    internal static string SplitReasonsNamed()
    {
        var named = DatasetEntry.SplitReasons.Keys.Order(StringComparer.Ordinal).Select(r => $"`{r}`").ToList();
        return named.Count == 1 ? named[0] : string.Join(", ", named.Take(named.Count - 1)) + " or " + named[^1];
    }

    /// <summary>Whether a deposit is served both whole and in parts: its bare accession beside one of its own
    /// <c>&lt;accession&gt;-&lt;group&gt;</c> keys. FAILS then, which stops the build.</summary>
    /// <remarks>Every number for the deposit would be counted twice -- once in the whole search and once in its parts --
    /// and nothing else in the build notices: every table reconciles per key. A producer retiring the whole search writes
    /// <c>status: superseded</c> on its entry in the same manifest write that adds the parts.
    /// Observed and expected are the split deposits served, so a passing row says how many there are.</remarks>
    internal static CatalogCheck SplitCheck(IReadOnlyList<BundleRef> bundles)
    {
        var keys = bundles.Select(r => r.DatasetId).ToHashSet(StringComparer.Ordinal);
        var split = bundles.Select(r => r.DatasetId).Where(k => Usi.DepositAccession(k) != k)
            .GroupBy(Usi.DepositAccession, StringComparer.Ordinal)
            .OrderBy(g => g.Key, SourcesPy.CodePointOrder).ToList();
        var both = split.Where(g => keys.Contains(g.Key)).ToList();
        return new CatalogCheck("split deposits (none served both whole and in parts)", "split", both.Count == 0,
            split.Count - both.Count, split.Count,
            both.Count == 0 ? null
                : "served both whole and in parts: " + string.Join("; ", both.Select(g =>
                    $"{g.Key} beside {string.Join(", ", g.Order(SourcesPy.CodePointOrder))}"))
                  + ". Every count for the deposit would be counted twice. Retire the whole search (status: superseded) "
                  + "or leave its parts out.");
    }

    /// <summary><c>run_exclusions</c>: one row per run the build's manifest excludes from analysis (G85). Written
    /// even when empty, so a query against it never fails on a catalog that excludes nothing.</summary>
    private static void CreateRunExclusions(DuckDBConnection con, IReadOnlyList<RunExclusion> exclusions)
    {
        Exec(con, $@"
        CREATE TABLE ""{RunExclusionsTable}"" (
            dataset_id VARCHAR, bundle_id VARCHAR, run_id VARCHAR, run_name VARCHAR, reason VARCHAR
        )
        ");
        foreach (var x in exclusions)
            Exec(con, $"INSERT INTO \"{RunExclusionsTable}\" VALUES (?, ?, ?, ?, ?)", x.DatasetId, x.BundleId, x.RunId, x.RunName, x.Reason);
    }

    /// <summary><c>dataset_restrictions</c>, written even when empty, and the same uses on each
    /// <c>dataset_overview</c> row, so a reader of a dataset's numbers meets them without knowing the table exists
    /// (D19: a tool has to be chosen; a column in the answer cannot be skipped).</summary>
    /// <remarks>Needs <c>dataset_annotations</c>: a dataset the manifest does not list gets NULL, not an empty list,
    /// because nothing says it has no restriction.</remarks>
    private static void CreateRestrictions(DuckDBConnection con, IReadOnlyList<DatasetRestriction> restrictions)
    {
        Exec(con, $@"
        CREATE TABLE ""{RestrictionsTable}"" (
            dataset_id VARCHAR, bundle_id VARCHAR, ""use"" VARCHAR, reason VARCHAR
        )
        ");
        foreach (var x in restrictions)
            Exec(con, $"INSERT INTO \"{RestrictionsTable}\" VALUES (?, ?, ?, ?)", x.DatasetId, x.BundleId, x.Use, x.Reason);
        Exec(con, "ALTER TABLE dataset_overview ADD COLUMN restrictions VARCHAR[]");
        Exec(con, $@"
        UPDATE dataset_overview o SET restrictions = CASE WHEN a.in_manifest THEN coalesce(
            (SELECT list(r.""use"" ORDER BY r.""use"") FROM ""{RestrictionsTable}"" r WHERE r.dataset_id = o.dataset_id),
            []::VARCHAR[]) END
        FROM ""{AnnotationsTable}"" a WHERE a.dataset_id = o.dataset_id
        ");
    }

    /// <summary>Fills <c>dataset_candidates</c> (created empty with the core tables) from the census, in accession
    /// order, and returns its row count.</summary>
    /// <remarks>No bundle wrote these rows, so the two provenance columns cannot name one. They say instead what a
    /// reader of this table wants first: the catalog's <c>dataset_id</c> and <c>bundle_id</c> for the accession when the
    /// catalog holds it, NULL when it does not. Where the rows came from is <c>catalog_meta.notes.candidates</c> (the
    /// file and its sha256) and <c>catalog_tables.kind</c> <c>manifest</c>.
    /// <para>The census screens DEPOSITS, so it is matched by accession: a deposit served in parts has one row
    /// per served part, each naming its dataset, and one served whole has the one row it always had.</para></remarks>
    private static long LoadCandidates(DuckDBConnection con, CandidateCensus census, IReadOnlyList<BundleRef> bundles)
    {
        var held = HeldByAccession(bundles);
        long written = 0;
        foreach (var row in census.Rows.OrderBy(r => r.Accession, SourcesPy.CodePointOrder))
        {
            IEnumerable<(string? DatasetId, string? BundleId)> served = held.TryGetValue(row.Accession, out var parts)
                ? parts.Select(r => ((string?)r.DatasetId, (string?)r.BundleId))
                : [(null, null)];
            foreach (var (datasetId, bundleId) in served)
            {
                Exec(con,
                    $"INSERT INTO \"{CandidateCensus.Table}\" (dataset_id, bundle_id, census_version, accession, included, exclusion_reason, definition_id) "
                    + "VALUES (?, ?, ?, ?, ?, ?, ?)",
                    datasetId, bundleId, row.CensusVersion, row.Accession, row.Included, row.ExclusionReason, row.DefinitionId);
                written++;
            }
        }
        return written;
    }

    /// <summary>The bundles a catalog holds, by the deposit each was searched from (<see cref="Usi.DepositAccession"/>),
    /// each deposit's in dataset order.</summary>
    private static Dictionary<string, List<BundleRef>> HeldByAccession(IReadOnlyList<BundleRef> bundles) =>
        bundles.GroupBy(r => Usi.DepositAccession(r.DatasetId), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.OrderBy(r => r.DatasetId, SourcesPy.CodePointOrder).ToList(), StringComparer.Ordinal);

    /// <summary>The census against the catalog, both ways. Both always PASS: they name, they do not refuse.</summary>
    /// <remarks>An accession the census includes with no dataset here is normal while ingest catches up with the
    /// screen, and a catalog dataset the census does not include is the producer's to reconcile, not a reason to
    /// withhold a catalog. Each is named, so neither is silent: a reader asking "why is PXDn not here?" of a census
    /// that says it is included is told by this row, and a dataset served without a verdict is told by the other.
    /// <para>The census screens DEPOSITS, so both compare by accession: an included deposit served in parts is
    /// held, and each part takes its deposit's verdict.</para></remarks>
    private static CatalogCheck[] CensusChecks(CandidateCensus census, IReadOnlyList<BundleRef> bundles)
    {
        var held = HeldByAccession(bundles);
        var verdict = census.Rows.ToDictionary(r => r.Accession, StringComparer.Ordinal);
        var included = census.Rows.Where(r => r.Included).Select(r => r.Accession).Order(SourcesPy.CodePointOrder).ToList();
        var notHeld = included.Where(a => !held.ContainsKey(a)).ToList();
        var datasets = bundles.Select(r => r.DatasetId).Distinct(StringComparer.Ordinal).Order(SourcesPy.CodePointOrder).ToList();
        CandidateRow? VerdictOf(string datasetId) => verdict.GetValueOrDefault(Usi.DepositAccession(datasetId));
        var absent = datasets.Where(d => VerdictOf(d) is null).ToList();
        var notIncluded = datasets.Where(d => VerdictOf(d) is { Included: false }).ToList();

        var problems = new List<string>();
        if (absent.Count > 0) problems.Add("not in the census: " + string.Join(", ", absent));
        if (notIncluded.Count > 0)
            problems.Add("in the census as not included: " + string.Join(", ", notIncluded.Select(d =>
                VerdictOf(d)!.ExclusionReason is { } reason ? $"{d} ({reason})" : d)));
        return
        [
            new CatalogCheck($"{CandidateCensus.Table} (included accessions the catalog holds)", "census", true,
                included.Count - notHeld.Count, included.Count,
                notHeld.Count == 0 ? null
                    : "the census includes, and the catalog holds no dataset for: " + string.Join(", ", notHeld)
                      + " (the census may run ahead of ingest)"),
            new CatalogCheck($"{CandidateCensus.Table} (catalog datasets the census includes)", "census", true,
                datasets.Count - absent.Count - notIncluded.Count, datasets.Count,
                problems.Count == 0 ? null : string.Join("; ", problems)),
        ];
    }

    /// <summary>Whether every excluded run is a run of its dataset's bundle. FAILS otherwise, which stops the build.</summary>
    /// <remarks>An exclusion that matches no run is worse than none: the run it meant (misspelt, or written with its
    /// extension) would sit in the catalog looking fit for analysis while the manifest says it is not. Ingest does not
    /// check this (the field is not content, so it must not change an ingest's outcome); <c>datarepo manifest</c>
    /// reports it first, in the same words, and this is the gate that cannot be skipped.</remarks>
    private static CatalogCheck RunExclusionCheck(DuckDBConnection con, IReadOnlyList<RunExclusion> exclusions)
    {
        var problems = new List<string>();
        var matched = 0L;
        foreach (var group in exclusions.GroupBy(x => x.DatasetId))
        {
            var runIds = Query(con, "SELECT run_id FROM runs WHERE dataset_id = ?", group.Key)
                .Select(r => SourcesPy.Str(r[0])).ToHashSet(StringComparer.Ordinal);
            var prefix = group.Key + ":";
            var baseNames = runIds.Where(id => id.StartsWith(prefix, StringComparison.Ordinal)).Select(id => id[prefix.Length..]).ToList();
            matched += group.Count(x => runIds.Contains(x.RunId));
            problems.AddRange(PXReprise.Ingest.Sources.Runs.ExclusionProblems(baseNames, new HashSet<string>(), group.Key,
                group.Select(x => (x.RunName, x.Reason)).ToList()));
        }
        return new CatalogCheck($"{RunExclusionsTable} (excluded runs that are runs of the bundle)", "manifest",
            problems.Count == 0, matched, exclusions.Count, problems.Count == 0 ? null : string.Join(" ", problems));
    }

    /// <summary>The bundles and engine artefacts served from an older schema (<see cref="SchemaContract.ServedOlder"/>), or
    /// null when there are none. It always passes. This row explains a NULL in a column added since.</summary>
    private static CatalogCheck? OlderSchemaCheck(IReadOnlyList<BundleRef> bundles, IReadOnlyList<ArtefactRef> engines)
    {
        var older = bundles.Where(r => r.SchemaVersion != SchemaContract.Version)
            .Select(r => $"{r.DatasetId} {r.BundleId} (schema {r.SchemaVersion})")
            .Concat(engines.Where(r => r.SchemaVersion != SchemaContract.Version)
                .Select(r => $"{r.Engine}/{r.ArtefactId} (schema {r.SchemaVersion})"))
            .ToList();
        if (older.Count == 0) return null;
        return new CatalogCheck($"schema {SchemaContract.Version} (bundles and engine artefacts of an older schema served)", "schema",
            true, older.Count, bundles.Count + engines.Count,
            "a column added since their schema reads NULL in their rows, and a table added since holds none of them: "
            + string.Join(", ", older));
    }

    /// <summary>Which datasets the build's manifest annotated. It always passes: a dataset with no entry builds,
    /// and this row is where that is said.</summary>
    /// <remarks>There is no "manifest differs from the bundle" case to record: the non-content fields never reach a
    /// bundle's rows or its content hash, so the bundle holds no copy of them. The manifest is the only source.</remarks>
    private static CatalogCheck AnnotationCheck(IReadOnlyList<DatasetAnnotation> annotations)
    {
        var missing = annotations.Where(a => !a.InManifest).ToList();
        var detail = missing.Count == 0 ? null
            : "no entry in the build's manifest for "
              + string.Join(", ", missing.Select(a => $"{a.DatasetId} ({a.BundleId})"))
              + $"; its {AnnotationsTable} columns are NULL (a bundle holds no copy of the manifest's non-content fields)";
        return new CatalogCheck($"{AnnotationsTable} (datasets with a manifest entry)", "manifest", true,
            annotations.Count - missing.Count, annotations.Count, detail);
    }

    /// <summary>One bundle's contribution to a catalog table, with provenance columns prepended.</summary>
    /// <remarks><c>dataset_id</c> is dropped from the bundle's own columns and re-stated from the bundle
    /// manifest. They agree today; stating it once means they cannot disagree tomorrow, and it gives the tables
    /// that have no <c>dataset_id</c> of their own -- <c>proteins</c>, <c>definitions</c> -- the one thing a
    /// cross-dataset query needs from them.
    /// <para>A bundle of an older schema the build serves (<see cref="SchemaContract.ServedOlder"/>) lacks only the columns
    /// added since. So its columns are named, in this schema's order, and each one it lacks reads NULL. A column it lacks is
    /// never filled from anything else: NULL there means the bundle's schema did not have it, which
    /// <c>catalog_bundles.schema_version</c> says. Any other bundle is read as it is: <c>build</c> refuses one of a version it
    /// does not serve before reading it, and a reader of one bundle's own files (its reconciliation terms) takes what is
    /// there.</para></remarks>
    private static string SelectFromParquet(BundleRef r, string table, string path)
    {
        string body;
        if (r.SchemaVersion == SchemaContract.Version || !SchemaContract.Serves(r.SchemaVersion))
            body = Tables.ByName[table].Columns.Any(c => c.Name == "dataset_id") ? "* EXCLUDE (dataset_id)" : "*";
        else
        {
            var spec = Tables.ByName[table];
            var had = SchemaContract.ColumnsAt(spec, r.SchemaVersion).Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
            body = string.Join(", ", SchemaContract.Columns(spec).Where(c => c.Name != "dataset_id")
                .Select(c => had.Contains(c.Name) ? $"\"{c.Name}\"" : $"CAST(NULL AS {SqlType(c)}) AS \"{c.Name}\""));
        }
        return $"SELECT {Quote(r.DatasetId)} AS dataset_id, {Quote(r.BundleId)} AS bundle_id, "
            + $"{body} FROM read_parquet({Quote(AsPosix(path))})";
    }

    /// <summary>Create a table the bundles do not fill, so every schema table exists to be queried.</summary>
    /// <remarks>A bundle omits a table it has no rows for, which is right for a file that is the product. A
    /// catalog that did the same would make "no such table" and "no such rows" indistinguishable to a caller
    /// that cannot see which bundles went in. The Python registers an empty Arrow table and copies it; the
    /// column types here are the ones DuckDB gives those Arrow types.</remarks>
    private static void CreateEmpty(DuckDBConnection con, string table, IEnumerable<(string Name, string Type)> prefix, IEnumerable<ColumnSpec> columns)
    {
        var all = prefix.Concat(columns.Select(c => (c.Name, SqlType(c))));
        Exec(con, $"CREATE TABLE \"{table}\" ({string.Join(", ", all.Select(c => $"\"{c.Item1}\" {c.Item2}"))})");
    }

    /// <summary>The DuckDB type of a column read from the Arrow type the schema gives it.</summary>
    private static string SqlType(ColumnSpec column)
    {
        var element = column.Type switch
        {
            ColumnType.String => "VARCHAR",
            ColumnType.Int64 => "BIGINT",
            ColumnType.Float64 => "DOUBLE",
            ColumnType.Boolean => "BOOLEAN",
            ColumnType.Date => "DATE",
            ColumnType.TimestampUtc => "TIMESTAMP WITH TIME ZONE",
            _ => throw new ArgumentOutOfRangeException(nameof(column), column.Type, null),
        };
        return column.IsList ? element + "[]" : element;
    }

    private static readonly (string, string)[] DatasetProvenance = [("dataset_id", "VARCHAR"), ("bundle_id", "VARCHAR")];
    private static readonly (string, string)[] StudyProvenance = [("study_layer", "VARCHAR"), ("study_bundle_id", "VARCHAR")];
    private static readonly (string, string)[] EngineProvenance = [("engine", "VARCHAR"), ("artefact_id", "VARCHAR")];

    /// <summary>Create every study layer's tables, filled from a delivery where there is one.</summary>
    /// <remarks>
    /// A study layer ADDS tables keyed on core identifiers and never alters a core table (U5), so it is created
    /// separately and a catalog is complete without one.
    /// <para><b>A table with no delivery is created empty, and that has always been the point.</b> aging's
    /// benchmark distinguishes NO_TABLE from EMPTY_TABLE, and the 46 questions that need an age effect scored the
    /// first until 0.6.0 created these. An empty table with the right columns says "this repository can hold
    /// that, and holds none"; a missing table says nothing at all. Study bundles are opt-in, so the empty case
    /// stays the default rather than the accident.</para>
    /// </remarks>
    /// <returns><c>{table: row count}</c> for every study table, including the empty ones.</returns>
    private static Dictionary<string, long> CreateStudyTables(DuckDBConnection con, IReadOnlyList<StudyBundleRef> studyBundles)
    {
        var byLayer = new Dictionary<string, StudyBundleRef>(StringComparer.Ordinal);
        foreach (var r in studyBundles) byLayer[r.Layer] = r;
        var rowCounts = new Dictionary<string, long>(StringComparer.Ordinal);
        var taken = new HashSet<string>(Tables.ByName.Keys, StringComparer.Ordinal);
        taken.UnionWith(DerivedTables);
        taken.UnionWith(AcceptedViews.Select(kv => kv.Key));
        taken.UnionWith(GrainViews.Select(kv => kv.Key));
        taken.UnionWith(RunViews.Select(kv => kv.Key));
        taken.UnionWith(StudyViews.Select(kv => kv.Key));
        taken.UnionWith(OrthologyTables);
        taken.UnionWith(GoReferenceTables);
        taken.UnionWith(ReactomeTables);
        taken.Add(ProteinNamesTable);
        taken.UnionWith(DifferentialTables);
        foreach (var (layer, tables) in SchemaContract.StudyLayers)
        {
            var r = byLayer.GetValueOrDefault(layer);
            foreach (var spec in tables)
            {
                var table = spec.Name;
                if (taken.Contains(table))
                    throw new CatalogException(
                        $"study layer '{layer}' declares a table named '{table}', which the core "
                        + "catalog already uses. A study layer adds tables; it never shadows one.");
                taken.Add(table);
                var path = r?.TablePath(table);
                if (path is null)
                {
                    CreateEmpty(con, table, StudyProvenance, spec.Columns);
                    rowCounts[table] = 0;
                    continue;
                }
                Exec(con,
                    $"CREATE TABLE \"{table}\" AS "
                    + $"SELECT {Quote(layer)} AS study_layer, "
                    + $"{Quote(r!.BundleId)} AS study_bundle_id, * "
                    + $"FROM read_parquet({Quote(AsPosix(path))})");
                rowCounts[table] = Count(con, $"SELECT count(*) FROM \"{table}\"");
            }
        }
        foreach (var (name, body) in StudyViews) Exec(con, $"CREATE VIEW \"{name}\" AS {body}");
        return rowCounts;
    }

    /// <summary>logs' v2 agreement in <c>protein_genes</c>, beside v1's boolean, whose false is both <c>silent</c> and
    /// <c>disagrees</c> (LOGS-X1). Python 0.32.0 had no such column.</summary>
    private static string XrefAgreementColumn => SchemaContract.IsPython0320 ? "" : " g.ensembl_xref_agreement,";

    /// <summary><c>dataset_databases</c> from the bundle manifests, then <c>protein_genes</c> over it (G64).</summary>
    private static void BuildEngineDerived(DuckDBConnection con, IReadOnlyList<BundleRef> bundles)
    {
        Exec(con,
            "CREATE TABLE dataset_databases (dataset_id VARCHAR, bundle_id VARCHAR, "
            + "database VARCHAR, role VARCHAR, sha256 VARCHAR, entries BIGINT)");
        foreach (var r in bundles)
            foreach (var db in DatabasesRead(r))
            {
                var path = SourcesPy.Str(db["path"]);
                Exec(con, "INSERT INTO dataset_databases VALUES (?, ?, ?, ?, ?, ?)",
                    r.DatasetId,
                    r.BundleId,
                    SourcesPy.PathName(path),
                    ProteinDb.IsContaminantDatabase(path) ? "contaminant" : "target",
                    SourcesPy.Str(db["sha256"]),
                    SourcesPy.Get(db, "entries"));
            }
        Exec(con, $@"
        CREATE TABLE protein_genes AS
        SELECT p.dataset_id, p.bundle_id, p.protein_accession, dd.database,
               g.outcome, g.n_genes, g.gene_id, g.gene_symbol, g.gene_biotype, g.source,
               g.ensembl_xref_agrees,{XrefAgreementColumn} g.gene_set_release, g.search_database_sha256,
               g.definition_id, g.artefact_id
        FROM proteins p
        JOIN dataset_databases dd ON dd.dataset_id = p.dataset_id AND dd.role = 'target'
        JOIN gene_resolutions g
          ON g.accession = p.protein_accession AND g.search_database_sha256 = dd.sha256
        WHERE NOT p.is_contaminant AND p.protein_accession NOT LIKE 'DECOY\_%' ESCAPE '\'
        ");
    }

    /// <summary>Create every engine table, filled from the chosen artefacts or empty with the right columns.</summary>
    private static Dictionary<string, long> CreateEngineTables(DuckDBConnection con, IReadOnlyList<ArtefactRef> artefacts, bool views = false)
    {
        var rowCounts = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var (table, engine) in Runner.EngineTables)
        {
            var parts = new List<string>();
            foreach (var r in artefacts)
            {
                if (r.Engine != engine) continue;
                var path = r.TablePath(table);
                if (path is null) continue;
                parts.Add($"SELECT {Quote(r.Engine)} AS engine, {Quote(r.ArtefactId)} AS artefact_id, * "
                    + $"FROM read_parquet({Quote(AsPosix(path))})");
            }
            if (parts.Count == 0)
            {
                if (views) CreateEmptyView(con, table, EngineProvenance, Tables.ByName[table].Columns);
                else CreateEmpty(con, table, EngineProvenance, Tables.ByName[table].Columns);
                rowCounts[table] = 0;
                continue;
            }
            var union = string.Join("\nUNION ALL BY NAME\n", parts);
            Exec(con, $"CREATE {(views ? "VIEW" : "TABLE")} \"{table}\" AS\n{union}");
            rowCounts[table] = Count(con, $"SELECT count(*) FROM \"{table}\"");
        }
        return rowCounts;
    }

    /// <summary>Each artefact's rows are all there, and an engine table's key is unique across artefacts.</summary>
    private static List<CatalogCheck> CheckEngines(DuckDBConnection con, IReadOnlyList<ArtefactRef> artefacts)
    {
        var checks = new List<CatalogCheck>();
        foreach (var r in artefacts.OrderBy(a => a.Engine, SourcesPy.CodePointOrder).ThenBy(a => a.ArtefactId, SourcesPy.CodePointOrder))
            foreach (var (table, expected) in r.RowCounts.OrderBy(kv => kv.Key, SourcesPy.CodePointOrder))
            {
                var observed = IsView(con, table)
                    ? FooterRowsOf(con, r.TablePath(table))
                    : CountAndExample(con, $"SELECT count(*), NULL FROM \"{table}\" WHERE artefact_id = ?", r.ArtefactId).Count;
                checks.Add(new CatalogCheck($"{r.Engine}/{r.ArtefactId}/{table}", "row_count", observed == expected,
                    observed, expected, $"engine artefact {r.ArtefactId}"));
            }
        foreach (var (table, key) in EngineKeys.OrderBy(kv => kv.Key, SourcesPy.CodePointOrder))
        {
            // A NULL gene_id is a real key value here (one outcome row per protein with no gene), so it is
            // compared as a value rather than skipped the way the core checks skip NULLs.
            var columns = string.Join(", ", key.Select(c => $"coalesce(CAST(\"{c}\" AS VARCHAR), '')"));
            var (duplicates, example) = CountAndExample(con,
                $"SELECT count(*), min(k) FROM (SELECT {columns}, min(accession) AS k "
                + $"FROM \"{table}\" GROUP BY {columns} HAVING count(*) > 1)");
            checks.Add(new CatalogCheck($"{table} ({string.Join(", ", key)})", "engine-unique", duplicates == 0,
                duplicates, 0, duplicates == 0 ? null : $"e.g. {PyStr(example)}"));
        }
        return checks;
    }

    /// <summary>Every schema table as the union of the bundles that hold it: a copy, or with <paramref name="views"/> a
    /// view over the bundles' Parquet (D48 step 1).</summary>
    /// <remarks>In a views catalog <c>samples</c> is still copied (a few thousand rows): its <c>&lt;column&gt;_name</c>
    /// columns are added by ALTER and UPDATE (G74), which a view cannot take. So are <see cref="FilterCountTables"/> and <c>findings</c>, whose
    /// rows <see cref="AddFilterCounts"/> adds and leaves out. ptmQtl's tables come from their artefacts
    /// (<see cref="LoadPtmQtlRows"/>), and go's three are derived by <see cref="BuildGo"/> in both layouts, so here they are
    /// left for that.</remarks>
    private static Dictionary<string, long> LoadTables(DuckDBConnection con, IReadOnlyList<BundleRef> bundles, bool views = false)
    {
        var rowCounts = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var spec in SchemaContract.CoreTables)
        {
            var table = spec.Name;
            if (Runner.EngineTables.ContainsKey(table)) continue;  // never in a bundle; filled from artefacts
            if (GoActive && Runner.GoTables.Contains(table)) continue;  // never in a bundle; derived from go's reference tables
            if (views && GoActive && PtmQtlTables.Values.Contains(table)) continue;
            if (LeftInBundles.Contains(table)) continue;
            var asView = views && table is not ("samples" or "findings") && !FilterCountTables.Contains(table);
            var parts = new List<string>();
            foreach (var r in bundles)
            {
                var path = r.TablePath(table);
                if (path is not null) parts.Add(SelectFromParquet(r, table, path));
            }
            if (parts.Count == 0)
            {
                var columns = SchemaContract.Columns(spec).Where(c => c.Name != "dataset_id");
                if (asView) CreateEmptyView(con, table, DatasetProvenance, columns);
                else CreateEmpty(con, table, DatasetProvenance, columns);
                continue;
            }
            // BY NAME rather than positionally: the bundles all carry one schema version, and a union that lined
            // columns up by position would turn a violation of that into silent nonsense.
            var union = string.Join("\nUNION ALL BY NAME\n", parts);
            Exec(con, $"CREATE {(asView ? "VIEW" : "TABLE")} \"{table}\" AS\n{union}");
            rowCounts[table] = Count(con, $"SELECT count(*) FROM \"{table}\"");
        }
        return rowCounts;
    }

    /// <summary>A view with a table's columns and no rows: a table no selected bundle or artefact holds still exists to
    /// be queried in a views catalog (D10's rule), and says "none" rather than "no such table".</summary>
    private static void CreateEmptyView(DuckDBConnection con, string table, IEnumerable<(string Name, string Type)> prefix, IEnumerable<ColumnSpec> columns)
    {
        var all = prefix.Concat(columns.Select(c => (c.Name, SqlType(c))));
        Exec(con, $"CREATE VIEW \"{table}\" AS SELECT {string.Join(", ", all.Select(c => $"CAST(NULL AS {c.Item2}) AS \"{c.Item1}\""))} WHERE false");
    }

    /// <summary>Give each term-only <c>samples</c> column a <c>&lt;column&gt;_name</c> beside it (G74).</summary>
    /// <remarks><c>samples.organism_part</c> holds an UBERON term and nothing else, so an SDRF that says
    /// <c>heart</c> with no accession -- 51 samples in 4 of aging's datasets -- read NULL there, and "which
    /// datasets are heart?" came back empty while the answer sat in <c>sample_characteristics</c>. The name is
    /// taken from that table, which is filled at ingest from every verbatim cell, and parsed with the
    /// ingester's own <c>Sdrf.Name</c>, so there is one reading of an SDRF cell, not two.</remarks>
    private static void AddSampleNames(DuckDBConnection con)
    {
        var headers = new Dictionary<string, (string Column, int Rank)>(StringComparer.Ordinal);
        foreach (var (column, hs) in SampleNameColumns)
            for (var rank = 0; rank < hs.Length; rank++) headers[hs[rank]] = (column, rank);
        var found = new Dictionary<(string, string), (int Rank, HashSet<string> Names)>();
        var order = new List<(string, string)>();
        var rows = Query(con,
            "SELECT sample_id, lower(trim(name)), value FROM sample_characteristics "
            + $"WHERE lower(trim(name)) IN ({string.Join(", ", headers.Keys.Select(_ => "?"))})",
            headers.Keys.Cast<object?>().ToArray());
        foreach (var row in rows)
        {
            var sampleId = (string)row[0]!;
            var (column, rank) = headers[(string)row[1]!];
            var name = Sdrf.Name((string?)row[2] ?? "");
            if (string.IsNullOrEmpty(name)) continue;
            var key = (sampleId, column);
            if (!found.TryGetValue(key, out var best))
            {
                found[key] = (rank, new HashSet<string>(StringComparer.Ordinal) { name });
                order.Add(key);
            }
            else if (rank < best.Rank)
                found[key] = (rank, new HashSet<string>(StringComparer.Ordinal) { name });
            else if (rank == best.Rank)
                best.Names.Add(name);
        }
        foreach (var (column, _) in SampleNameColumns)
            Exec(con, $"ALTER TABLE samples ADD COLUMN \"{column}\" VARCHAR");
        if (order.Count == 0) return;
        Exec(con, "CREATE TEMP TABLE _sample_names (sample_id VARCHAR, col VARCHAR, name VARCHAR)");
        foreach (var key in order)
            // Two different names under one header for one sample are both kept, never one picked.
            Exec(con, "INSERT INTO _sample_names VALUES (?, ?, ?)",
                key.Item1, key.Item2, string.Join("; ", found[key].Names.Order(SourcesPy.CodePointOrder)));
        foreach (var (column, _) in SampleNameColumns)
            Exec(con,
                $"UPDATE samples SET \"{column}\" = n.name FROM _sample_names n "
                + "WHERE n.sample_id = samples.sample_id AND n.col = ?",
                column);
        Exec(con, "DROP TABLE _sample_names");
    }

    /// <summary>The acceptance views and the cross-dataset tables.</summary>
    /// <remarks>The views come first: everything below counts through them, so the catalog's headline numbers
    /// are the same numbers the bundle reconciled against the producer's <c>results.txt</c>. A catalog whose
    /// front page disagreed with the bundle it was built from would be worse than no front page.</remarks>
    private static List<CatalogCheck> BuildDerived(DuckDBConnection con, IReadOnlyList<BundleRef> bundles, Action<string> lap, string? derivedRoot,
        out int computed, out int reused, out Dictionary<string, ReconciliationTerms> terms)
    {
        (computed, reused) = (0, 0);
        terms = new Dictionary<string, ReconciliationTerms>(StringComparer.Ordinal);
        AddSampleNames(con);
        lap("derived: sample names");
        CreateAcceptedViews(con);
        if (derivedRoot is not null) return BuildDerivedFromDeposits(con, bundles, derivedRoot, lap, out computed, out reused, out terms);
        if (!SchemaContract.IsPython0320) Exec(con, $"CREATE TABLE {ModificationCategoriesTable} AS {ModificationCategoriesSelect}");
        CreateGrainViews(con);
        // A Python 0.32.0 parity catalog judges reconciliation as 0.32.0 did: by each bundle's recorded `ok`.
        if (!SchemaContract.IsPython0320)
        {
            foreach (var r in bundles) terms[r.BundleId] = ComputeReconciliationTerms(r);
            lap("derived: reconciliation terms");
        }

        var psmCounts = LeftInBundles.Contains("psms") ? PsmCountsFromBundles(con, bundles) : null;
        Exec(con, $"CREATE TABLE dataset_overview AS {OverviewSelect(psmCounts)}");
        if (psmCounts is not null) Exec(con, $"DROP TABLE {psmCounts}");
        lap("derived: overview");
        if (!SchemaContract.IsPython0320)
        {
            AddPeptidoformPsms(con, bundles);
            lap("derived: peptidoform PSMs");
        }
        Exec(con, $"CREATE TABLE protein_datasets AS {ProteinDatasetsSelect}");
        lap("derived: protein_datasets");
        Exec(con, $"CREATE TABLE protein_index AS {ProteinIndexSelect}");
        lap("derived: protein_index");
        Exec(con, $"CREATE TABLE search_modifications_placed AS {ModificationsPlacedSelect}");
        lap("derived: modifications");
        Exec(con, $"CREATE TABLE peptide_index AS {PeptideIndexSelect}");
        lap("derived: peptide_index");
        return [];
    }

    private static void CreateGrainViews(DuckDBConnection con)
    {
        foreach (var (name, body) in GrainViews) Exec(con, $"CREATE VIEW \"{name}\" AS {body}");
    }

    /// <summary>The <see cref="CatalogedAcceptedViews"/>, with the producer's threshold written in.</summary>
    private static void CreateAcceptedViews(DuckDBConnection con)
    {
        var threshold = PyFormat.FloatRepr(Identifications.ProducerThreshold);
        foreach (var (name, body) in CatalogedAcceptedViews)
            Exec(con, $"CREATE VIEW \"{name}\" AS {body.Replace("{t}", threshold)}");
    }

    // The per-dataset derived tables' SQL, one text for both builds: a one-file catalog runs it over the whole corpus, a
    // catalog folder over one deposit at a time (DepositDerived). Every join and group is within a dataset, so the rows
    // are the same either way.

    /// <summary>What <c>protein_groups.unique_peptides</c> / <c>shared_peptides</c> count in a dataset, from the release of
    /// MetaMorpheus that searched it: <c>database</c> before 1.1.13 (a peptide no other protein
    /// in the searched databases has), <c>protein_group</c> from 1.1.13 (MetaMorpheus #2899/#2916: no other protein GROUP
    /// has it; DEF-PROT-UNIQUE). NULL for another engine, or a version that is not three dot-separated numbers: unknown,
    /// never a guess. Compared part by part as integers (a list or text comparison put 1.1.9 after 1.1.13).
    /// Python 0.32.0's overview had no such column, so a parity build writes none.</summary>
    internal static string UniquePeptidesScopeColumn => SchemaContract.IsPython0320 ? "" : @"CASE
                WHEN lower(d.search_engine) <> 'metamorpheus'
                  OR NOT regexp_full_match(coalesce(d.search_engine_version, ''), '[0-9]+\.[0-9]+\.[0-9]+') THEN NULL
                WHEN CAST(split_part(d.search_engine_version, '.', 1) AS INTEGER) > 1
                  OR (CAST(split_part(d.search_engine_version, '.', 1) AS INTEGER) = 1
                      AND (CAST(split_part(d.search_engine_version, '.', 2) AS INTEGER) > 1
                           OR (CAST(split_part(d.search_engine_version, '.', 2) AS INTEGER) = 1
                               AND CAST(split_part(d.search_engine_version, '.', 3) AS INTEGER) >= 13)))
                    THEN 'protein_group'
                ELSE 'database' END AS unique_peptides_scope,
            ";

    /// <summary>The deposit a dataset was searched from, and the group a split search names: the SQL of
    /// <see cref="Usi.DepositAccession"/>, which an accession satisfies because it holds no <c>-</c>. Python 0.32.0's
    /// overview had neither column, so a parity build writes none.</summary>
    internal static string SplitKeyColumns => SchemaContract.IsPython0320 ? "" : @"split_part(d.dataset_id, '-', 1) AS accession,
            CASE WHEN contains(d.dataset_id, '-') THEN substr(d.dataset_id, strpos(d.dataset_id, '-') + 1) END AS split_group,
            ";

    /// <summary>The scale a dataset's quantities are on (catalog format 17), beside its <c>quant_method</c>:
    /// <c>label_free_apex</c>; <c>dia_fragment_area</c> for a DIA search, whose quantity is a sum of MS2 fragment areas
    /// (QuantProject DEF-DIA-PREC; format 18 called it an apex); for an isobaric search <c>reporter_ms2</c> or <c>reporter_ms3</c> when every run's
    /// <c>reporter_level</c> says one, <c>reporter_level_mixed</c> when they differ, <c>reporter_level_not_recorded</c>
    /// when any run's is unknown; NULL for any other method. Never a guess: aging's pooling admits MS3 only.
    /// Python 0.32.0's overview had no such column.</summary>
    internal static string QuantScaleColumn => SchemaContract.IsPython0320 ? "" : @"CASE d.quant_method
                WHEN 'label_free' THEN CASE WHEN d.acquisition = 'DIA' THEN 'dia_fragment_area' ELSE 'label_free_apex' END
                WHEN 'isobaric' THEN (SELECT CASE
                    WHEN count(*) = 0 OR count(*) FILTER (WHERE r.reporter_level IS NULL) > 0 THEN 'reporter_level_not_recorded'
                    WHEN count(DISTINCT r.reporter_level) > 1 THEN 'reporter_level_mixed'
                    ELSE 'reporter_' || min(r.reporter_level) END
                  FROM runs r WHERE r.dataset_id = d.dataset_id)
                END AS quant_scale,
            ";

    /// <summary>The rule <c>n_peptidoforms_1pct</c> counted by (D78), beside it. Python 0.32.0's schema records none, so a
    /// parity build writes no such column.</summary>
    internal static string ConfidenceRuleColumn => SchemaContract.IsPython0320 ? "" : @"d.confidence_rule,
            ";

    /// <summary><c>dataset_overview</c>: one row per dataset. <paramref name="psmCounts"/> names the table of each bundle's
    /// own PSM counts when the catalog holds no PSMs (<see cref="PsmCountsFromBundles"/>).</summary>
    private static string OverviewSelect(string? psmCounts) => $@"        SELECT
            d.dataset_id,
            {SplitKeyColumns}d.bundle_id,
            d.title,
            d.organisms,
            d.acquisition,
            d.quant_method,
            {QuantScaleColumn}d.labelling,
            d.enrichment,
            d.enrichment_mixed,
            d.instrument_vendor,
            d.search_engine,
            d.search_engine_version,
            {UniquePeptidesScopeColumn}            (SELECT count(*) FROM runs r WHERE r.dataset_id = d.dataset_id) AS n_runs,
            (SELECT count(*) FROM samples s WHERE s.dataset_id = d.dataset_id) AS n_samples,
            {(psmCounts is null
                ? "(SELECT count(*) FROM psms_1pct p WHERE p.dataset_id = d.dataset_id)"
                : $"(SELECT c.n_psms_1pct FROM {psmCounts} c WHERE c.dataset_id = d.dataset_id)")} AS n_psms_1pct,
            (SELECT count(*) FROM peptidoforms_1pct pf
              WHERE pf.dataset_id = d.dataset_id) AS n_peptidoforms_1pct,
            {ConfidenceRuleColumn}{PrecursorCountColumn}CASE WHEN d.dataset_id IN ({NoProteinGroupsSql}) THEN NULL ELSE (SELECT count(*) FROM protein_groups_1pct pg
              WHERE pg.dataset_id = d.dataset_id) END AS n_protein_groups_1pct,
            {(psmCounts is null
                ? "(SELECT count(*) FROM psms p WHERE p.dataset_id = d.dataset_id)"
                : $"CASE WHEN {IsDiaSql} THEN NULL ELSE (SELECT c.n_psms_all FROM {psmCounts} c WHERE c.dataset_id = d.dataset_id) END")} AS n_psms_all,
            (SELECT count(*) FROM ptm_sites ps WHERE ps.dataset_id = d.dataset_id) AS n_ptm_sites,
            (SELECT count(*) FROM quant_values q WHERE q.dataset_id = d.dataset_id) AS n_quant_values,
            (SELECT count(*) FROM findings f
              WHERE f.dataset_id = d.dataset_id AND f.severity IN ('warning', 'error'){AboutTheDataSql("f.code")}{(SchemaContract.IsPython0320 ? "" : $" AND NOT ({OnlyEmptyChannelsSql("f")})")}) AS n_open_findings
        FROM datasets d
";

    private const string ProteinDatasetsSelect = $@"        WITH observed AS (
            SELECT DISTINCT dataset_id, protein_accession, is_contaminant FROM proteins
        ),
        in_groups AS (
            SELECT dataset_id, unnest(protein_accessions) AS protein_accession, protein_group_id,
                   q_value
            FROM protein_groups_1pct
        ),
        in_peptides AS (
            SELECT dataset_id, unnest(protein_accessions) AS protein_accession, peptidoform_id
            FROM peptidoforms_1pct
        )
        SELECT
            o.dataset_id,
            o.protein_accession,
            o.is_contaminant,
            CASE WHEN o.dataset_id IN ({NoProteinGroupsSql}) THEN NULL ELSE count(DISTINCT g.protein_group_id) END AS n_protein_groups,
            count(DISTINCT p.peptidoform_id)   AS n_peptidoforms,
            min(g.q_value)                     AS best_q_value
        FROM observed o
        LEFT JOIN in_groups g
               ON g.dataset_id = o.dataset_id AND g.protein_accession = o.protein_accession
        LEFT JOIN in_peptides p
               ON p.dataset_id = o.dataset_id AND p.protein_accession = o.protein_accession
        GROUP BY o.dataset_id, o.protein_accession, o.is_contaminant
";

    // Attributes are recorded per dataset in `proteins`, so the global row has to pick. max() is an
    // arbitrary choice made deterministic; `protein_datasets` keeps the per-dataset truth.
    //
    // `n_datasets` counts where the accession appears in the search output at all -- decoys and
    // sub-threshold matches included, because `proteins` is the search's protein list, not its answer.
    // `n_datasets_1pct` counts where it has evidence that passed. An agent asking "which datasets have
    // this protein" almost always means the second one, so both are here with names that say which is which.
    //
    // Both count DEPOSITS: `split_part` is `Usi.DepositAccession`, so the searches of one split deposit count
    // once while `dataset_ids` keeps each. A count of keys would read one deposit's two halves as two studies.
    private const string ProteinIndexSelect = @"        SELECT
            p.protein_accession,
            max(p.gene)                                AS gene,
            max(p.organism)                            AS organism,
            count(DISTINCT split_part(p.dataset_id, '-', 1)) FILTER (WHERE p.is_contaminant) AS n_datasets_contaminant,
            count(DISTINCT split_part(p.dataset_id, '-', 1))  AS n_datasets,
            count(DISTINCT split_part(p.dataset_id, '-', 1)) FILTER (
                WHERE d.n_protein_groups > 0 OR d.n_peptidoforms > 0)  AS n_datasets_1pct,
            list_sort(list(DISTINCT p.dataset_id))     AS dataset_ids,
            list_sort(list(DISTINCT p.dataset_id) FILTER (
                WHERE d.n_protein_groups > 0 OR d.n_peptidoforms > 0)) AS dataset_ids_1pct,
            min(d.best_q_value)                        AS best_q_value
        FROM proteins p
        LEFT JOIN protein_datasets d
               ON d.dataset_id = p.dataset_id AND d.protein_accession = p.protein_accession
        GROUP BY p.protein_accession
";

    // What the search actually PLACED, as against what it declared.
    //
    // Derived from the peptidoforms, not from `ptm_sites`, and the choice is the whole point. `ptm_sites`
    // is per RESOLVED PROTEIN POSITION, so it drops every placement without one. A placed view built on it
    // would have reported that N-terminal acetylation was NEVER PLACED in any of the three datasets while
    // 3,085 peptidoforms carried it: a view trusted about ABSENCE must draw from the table that loses nothing.
    //
    // Grain: accession-or-mass, and it cannot name the chemistry. A ProForma tag carries a UNIMOD
    // accession or a mass, never an `IdWithMotif`, so `_declared` and `_placed` are NOT comparable row for
    // row. Do not resolve a position rule through an accession from here: one accession spans entries with
    // different rules (UNIMOD:34 covers Anywhere, N-terminal and C-terminal across ~20 entries).
    private const string ModificationsPlacedSelect = @"        SELECT
            dataset_id,
            bundle_id,
            tag,
            CASE WHEN tag LIKE 'UNIMOD:%' THEN tag END                        AS modification,
            CASE WHEN regexp_matches(tag, '^[+-][0-9]')
                 THEN try_cast(tag AS DOUBLE) END                             AS mass_shift,
            CASE WHEN tag LIKE 'Info:%' THEN substr(tag, 6) END               AS unresolved_name,
            count(*)                                                          AS n_placements,
            count(DISTINCT peptidoform_id)                                    AS n_peptidoforms
        FROM (
            SELECT dataset_id, bundle_id, peptidoform_id,
                   unnest(regexp_extract_all(peptidoform, '\[([^\]]*)\]', 1)) AS tag
            FROM peptidoforms_1pct
        )
        GROUP BY dataset_id, bundle_id, tag
";

    private const string PeptideIndexSelect = @"        SELECT
            base_sequence,
            count(DISTINCT split_part(dataset_id, '-', 1)) AS n_datasets,
            list_sort(list(DISTINCT dataset_id)) AS dataset_ids,
            count(*)                             AS n_peptidoforms,
            min(best_q_value)                    AS best_q_value
        FROM peptidoforms_1pct
        GROUP BY base_sequence
";

    /// <summary>Each bundle's PSM counts as its ingest recorded them, in a temporary table <c>dataset_overview</c> reads
    /// in place of the PSMs the catalog no longer holds.</summary>
    /// <remarks><c>n_psms_all</c> is <c>bundle.json</c>'s <c>psms</c> row count, 0 when the bundle wrote no PSM file
    /// (it had none). <c>n_psms_1pct</c> is the reconciliation's <c>psms_target_1pct</c>, counted at ingest with the
    /// acceptance rule the <c>psms_1pct</c> view applied (<c>Identifications.ProducerCounts</c>): on aging's 170 bundles
    /// (2026-10-19) both equal the counts 1.3.5's views gave. NULL when a bundle recorded no such count.</remarks>
    private static string PsmCountsFromBundles(DuckDBConnection con, IReadOnlyList<BundleRef> bundles)
    {
        const string table = "bundle_psm_counts";
        Exec(con, $"CREATE TEMP TABLE {table} (dataset_id VARCHAR, n_psms_1pct BIGINT, n_psms_all BIGINT)");
        foreach (var r in bundles)
            Exec(con, $"INSERT INTO {table} VALUES (?, ?, ?)", r.DatasetId, r.Psms1pct, r.RowCounts.GetValueOrDefault("psms"));
        return table;
    }

    private static string? ColumnDataType(DuckDBConnection con, string table, string column)
    {
        var rows = Query(con,
            "SELECT data_type FROM information_schema.columns "
            + "WHERE table_name = ? AND column_name = ?",
            table, column);
        return rows.Count > 0 ? (string?)rows[0][0] : null;
    }

    /// <summary>ART indexes on the point-lookup columns, skipping what a DuckDB index cannot hold.</summary>
    private static int BuildIndexes(DuckDBConnection con)
    {
        var built = 0;
        foreach (var (table, column) in IndexColumns)
        {
            // A view over Parquet takes no index; its files' own statistics prune the scan instead.
            if (IsView(con, table)) continue;
            var kind = ColumnDataType(con, table, column);
            if (kind is null || kind.EndsWith("[]", StringComparison.Ordinal) || kind.StartsWith("STRUCT", StringComparison.Ordinal))
                continue;
            Exec(con, $"CREATE INDEX \"ix_{table}_{column}\" ON \"{table}\" (\"{column}\")");
            built++;
        }
        return built;
    }

    /// <summary>Every table must hold exactly the rows its bundle manifest says it wrote.</summary>
    /// <remarks>The catalog's version of the ingester's reconciliation, and it catches the thing a content hash
    /// cannot: a bundle whose Parquet was truncated or edited after <c>bundle.json</c> was written.
    /// <para>A table the catalog copied is counted in the catalog, so the copy is checked too. A view over the store,
    /// and a table left in the bundles (<see cref="LeftInBundles"/>), is counted from each Parquet file's footer, all
    /// footers in one read. Counting a view per bundle lists every bundle's file each time: on aging's 170 bundles,
    /// 0.13 s for each of 3,310 checks.</para></remarks>
    /// <param name="added">The rows the build itself added to a copied table (<see cref="AddFilterCounts"/>).</param>
    private static List<CatalogCheck> CheckRowCounts(DuckDBConnection con, IReadOnlyList<BundleRef> bundles,
        IReadOnlyDictionary<(string BundleId, string Table), long> added)
    {
        var copied = Query(con, "SELECT table_name FROM information_schema.tables WHERE table_type = 'BASE TABLE'")
            .Select(row => (string)row[0]!).ToHashSet(StringComparer.Ordinal);
        var footers = FooterRows(con, bundles
            .SelectMany(r => r.RowCounts.Keys.Where(t => Tables.ByName.ContainsKey(t) && !copied.Contains(t)).Select(r.TablePath))
            .OfType<string>().ToList());
        var checks = new List<CatalogCheck>();
        foreach (var r in bundles)
            foreach (var (table, expected) in r.RowCounts.OrderBy(kv => kv.Key, SourcesPy.CodePointOrder))
            {
                if (!Tables.ByName.ContainsKey(table))
                {
                    checks.Add(new CatalogCheck($"{r.DatasetId}/{table}", "row_count", false, null, expected,
                        $"bundle {r.BundleId} claims a table no schema {SchemaContract.Version} knows"));
                    continue;
                }
                long? observed;
                if (copied.Contains(table))
                    observed = CountAndExample(con, $"SELECT count(*), NULL FROM \"{table}\" WHERE bundle_id = ?", r.BundleId).Count
                        - added.GetValueOrDefault((r.BundleId, table));
                else
                    observed = r.TablePath(table) is { } path ? footers.GetValueOrDefault(AsPosix(path)) : 0;
                checks.Add(new CatalogCheck($"{r.DatasetId}/{table}", "row_count", observed == expected, observed, expected,
                    $"bundle {r.BundleId}"));
            }
        return checks;
    }

    /// <summary>Whether <paramref name="table"/> is a view (over the store's files) rather than a copy.</summary>
    private static bool IsView(DuckDBConnection con, string table) =>
        Count(con, "SELECT count(*) FROM information_schema.tables WHERE table_name = ? AND table_type = 'VIEW'", table) > 0;

    /// <summary>One file's footer row count, 0 when there is no file (a table with no rows is not written), null when
    /// the footer cannot be read. A view's rows from one bundle or artefact are exactly that file's: counting them
    /// through the view lists every file it reads, once per check.</summary>
    private static long? FooterRowsOf(DuckDBConnection con, string? path) =>
        path is null ? 0 : FooterRows(con, [path]).GetValueOrDefault(AsPosix(path));

    /// <summary>The row count each Parquet file's footer records, by the file's posix path; no row is read.</summary>
    private static Dictionary<string, long?> FooterRows(DuckDBConnection con, IReadOnlyList<string> paths)
    {
        var rows = new Dictionary<string, long?>(StringComparer.Ordinal);
        if (paths.Count == 0) return rows;
        var list = string.Join(", ", paths.Select(p => Quote(AsPosix(p))));
        foreach (var row in Query(con, $"SELECT file_name, num_rows FROM parquet_file_metadata([{list}])"))
            rows[AsPosix((string)row[0]!)] = row[1] is null ? null : Convert.ToInt64(row[1], CultureInfo.InvariantCulture);
        return rows;
    }

    /// <summary>The bundle's referential rules, re-run across the union.</summary>
    /// <remarks>Driven by the same <see cref="Integrity.References"/> / <see cref="Integrity.Identifiers"/> /
    /// <see cref="Integrity.FeatureTables"/> constants the ingester uses, so there is one list of what points
    /// at what. Every join is <i>within</i> a dataset: identifiers are namespaced per dataset by the ingester,
    /// and a bundle's rows may only resolve against their own.</remarks>
    private static List<CatalogCheck> CheckIntegrity(DuckDBConnection con)
    {
        var checks = new List<CatalogCheck>();
        // A table left in the bundles was checked by its ingest and is not here to re-check.
        foreach (var (table, column) in Integrity.Identifiers.Where(i => !LeftInBundles.Contains(i.Table) && SchemaContract.TableInForce(i.Table)))
        {
            var (duplicates, example) = CountAndExample(con,
                $"SELECT count(*), min(k) FROM (SELECT \"{column}\" AS k FROM \"{table}\" "
                + $"WHERE \"{column}\" IS NOT NULL GROUP BY dataset_id, \"{column}\" HAVING count(*) > 1)");
            checks.Add(new CatalogCheck($"{table}.{column}", "unique", duplicates == 0, duplicates, 0,
                duplicates == 0 ? null : $"e.g. {PyStr(example)}"));
        }

        // A table added after the schema in force (a parity catalog's) is not in the catalog to check.
        foreach (var (table, column, target, targetColumn) in Integrity.References
                     .Where(r => !LeftInBundles.Contains(r.Table) && !LeftInBundles.Contains(r.Target)
                                 && SchemaContract.TableInForce(r.Table) && SchemaContract.TableInForce(r.Target)))
        {
            var isList = column.EndsWith("[]", StringComparison.Ordinal);
            var name = isList ? column[..^2] : column;
            var source = isList
                ? $"SELECT DISTINCT dataset_id, unnest(\"{name}\") AS val FROM \"{table}\""
                : $"SELECT DISTINCT dataset_id, \"{name}\" AS val FROM \"{table}\" WHERE \"{name}\" IS NOT NULL";
            var (dangling, example) = CountAndExample(con,
                $"SELECT count(*), min(val) FROM ({source}) s WHERE val IS NOT NULL AND NOT EXISTS ("
                + $"SELECT 1 FROM \"{target}\" t WHERE t.dataset_id = s.dataset_id "
                + $"AND t.\"{targetColumn}\" = s.val)");
            checks.Add(new CatalogCheck($"{table}.{column} -> {target}.{targetColumn}", "reference", dangling == 0,
                dangling, 0, dangling == 0 ? null : $"e.g. {PyStr(example)}"));
        }

        var types = Query(con, "SELECT DISTINCT feature_type FROM quant_values WHERE feature_type IS NOT NULL")
            .Select(r => (string)r[0]!).ToList();
        foreach (var featureType in types.Order(SourcesPy.CodePointOrder))
        {
            if (!Integrity.FeatureTables.TryGetValue(featureType, out var target))
            {
                checks.Add(new CatalogCheck($"quant_values.feature_type '{featureType}'", "reference", false, null, 0,
                    "names no table"));
                continue;
            }
            var (dangling, example) = CountAndExample(con,
                "SELECT count(*), min(feature_id) FROM (SELECT DISTINCT dataset_id, feature_id "
                + "FROM quant_values WHERE feature_type = ?) s WHERE NOT EXISTS ("
                + $"SELECT 1 FROM \"{target.Table}\" t WHERE t.dataset_id = s.dataset_id "
                + $"AND t.\"{target.Column}\" = s.feature_id)",
                featureType);
            checks.Add(new CatalogCheck($"quant_values.feature_id ({featureType}) -> {target.Table}.{target.Column}",
                "reference", dangling == 0, dangling, 0, dangling == 0 ? null : $"e.g. {PyStr(example)}"));
        }
        return checks;
    }

    /// <summary>A loaded study layer's own rules: its keys are unique and its joins into the core resolve.</summary>
    /// <remarks>
    /// Only runs for layers a delivery was loaded for. An empty study table has nothing to check and the checks
    /// would pass vacuously, which would put a reassuring line in <c>catalog_checks</c> about something nobody
    /// delivered.
    /// <para>The reference checks are NOT scoped by <c>dataset_id</c> the way the core's are. A study layer's
    /// rows are not namespaced per dataset by us -- the producer chose their identifiers -- and
    /// <c>age_effect_meta</c> is pooled across datasets by construction, so a per-dataset join would be wrong for
    /// the table the layer exists to produce.</para>
    /// <para><c>build</c> refuses on a failure rather than dropping the rows. An age effect naming a dataset this
    /// catalog does not hold is not a row to quietly skip: section D's question would come back with a smaller
    /// answer than the delivery supports, and nothing in the catalog would say so.</para>
    /// </remarks>
    private static List<CatalogCheck> CheckStudy(DuckDBConnection con, IReadOnlyList<StudyBundleRef> studyBundles)
    {
        var checks = new List<CatalogCheck>();
        foreach (var r in studyBundles.OrderBy(s => s.Layer, SourcesPy.CodePointOrder))
        {
            var layer = r.Layer;
            var layerTables = SchemaContract.StudyTables(layer).Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
            var keys = Integrity.StudyCompositeIdentifiers.GetValueOrDefault(layer) ?? new Dictionary<string, string[]>();
            foreach (var (table, key) in keys.OrderBy(k => k.Key, SourcesPy.CodePointOrder))
            {
                if (!layerTables.Contains(table)) continue;
                var columns = string.Join(", ", key.Select(c => $"\"{c}\""));
                // An empty cell is a value of the key, as GROUP BY reads it: a slope has no stage pair, and is still checked.
                var checkedRows = Integrity.EmptyCellIsAKeyValue ? "true" : string.Join(" AND ", key.Select(c => $"\"{c}\" IS NOT NULL"));
                var (duplicates, example) = CountAndExample(con,
                    $"SELECT count(*), min(k) FROM (SELECT {columns}, min("
                    + $"CAST(\"{key[0]}\" AS VARCHAR)) AS k FROM \"{table}\" WHERE {checkedRows} "
                    + $"GROUP BY {columns} HAVING count(*) > 1)");
                checks.Add(new CatalogCheck($"{layer}.{table} ({string.Join(", ", key)})", "study-unique", duplicates == 0,
                    duplicates, 0, duplicates == 0 ? null : $"e.g. {PyStr(example)}"));
            }
            foreach (var (table, column, target, targetColumn) in Integrity.StudyReferences.GetValueOrDefault(layer) ?? [])
            {
                if (!layerTables.Contains(table)) continue;
                var (dangling, example) = CountAndExample(con,
                    $"SELECT count(*), min(val) FROM (SELECT DISTINCT \"{column}\" AS val "
                    + $"FROM \"{table}\" WHERE \"{column}\" IS NOT NULL) s WHERE NOT EXISTS ("
                    + $"SELECT 1 FROM \"{target}\" t WHERE t.\"{targetColumn}\" = s.val)");
                checks.Add(new CatalogCheck($"{layer}.{table}.{column} -> {target}.{targetColumn}", "study-reference",
                    dangling == 0, dangling, 0, dangling == 0 ? null : $"e.g. {PyStr(example)}"));
            }
            if (layerTables.Contains("curated_design_factors") && layerTables.Contains("curated_run_design"))
            {
                // A3 (ptmQtl): a design factor describes a sample, so every run of one sample (its
                // fractions, its injections) carries the same factor rows. Only the catalog knows which runs share
                // a sample, so this is checked here and not by `datarepo study`.
                var (split, example) = CountAndExample(con, @"
                    WITH runs_of AS (
                        SELECT DISTINCT a.sample_id, d.run_id FROM curated_run_design d JOIN assays a ON a.run_id = d.run_id),
                    signature AS (
                        SELECT r.sample_id, r.run_id,
                               coalesce(string_agg(f.factor || chr(31) || f.level, chr(30) ORDER BY f.factor), '') AS sig
                        FROM runs_of r LEFT JOIN curated_design_factors f ON f.run_id = r.run_id
                        GROUP BY r.sample_id, r.run_id)
                    SELECT count(*), min(sample_id) FROM (
                        SELECT sample_id FROM signature GROUP BY sample_id HAVING count(DISTINCT sig) > 1)");
                checks.Add(new CatalogCheck($"{layer}.curated_design_factors: one sample's runs carry the same factor rows",
                    "study-design", split == 0, split, 0, split == 0 ? null : $"e.g. sample {PyStr(example)}"));
            }
            if (AnnotationsActive) checks.AddRange(CheckEffects(con, r));
        }
        return checks;
    }

    /// <summary>Whether a delivery's age effects are ones its datasets could have given (G166): the organism is the datasets' own, and no
    /// fit took more samples than the dataset has assays. Only a table the delivery fills is checked.</summary>
    /// <remarks>The bound is assays, not samples. One mouse's two extracts are one sample and two values of a paired fit: PXD036532 has 34
    /// samples and fits of 68.</remarks>
    private static IEnumerable<CatalogCheck> CheckEffects(DuckDBConnection con, StudyBundleRef delivery)
    {
        CatalogCheck Check(string claim, string sql)
        {
            var (wrong, example) = CountAndExample(con, sql);
            return new CatalogCheck($"{delivery.Layer}.{claim}", "study-effect", wrong == 0, wrong, 0, wrong == 0 ? null : $"e.g. {PyStr(example)}");
        }
        foreach (var (table, dataset) in new[] { ("age_effects", "dataset_id"), ("age_effect_refusals", "dataset_id"), ("age_effect_meta", "unnest(dataset_ids)") })
            if (delivery.RowCounts.GetValueOrDefault(table) > 0)
                yield return Check($"{table}.organism is its datasets' own",
                    $"SELECT count(*), min(dataset || ' ' || organism) FROM (SELECT DISTINCT {dataset} AS dataset, organism FROM \"{table}\") e "
                    + "WHERE NOT EXISTS (SELECT 1 FROM samples s WHERE s.dataset_id = e.dataset AND s.organism = e.organism)");
        if (delivery.RowCounts.GetValueOrDefault("age_effects") > 0)
            yield return Check("age_effects.n_samples is at most the dataset's assays",
                "SELECT count(*), min(dataset_id || ' ' || n) FROM (SELECT dataset_id, max(n_samples) AS n FROM age_effects GROUP BY 1) e "
                + "WHERE n > (SELECT count(*) FROM assays a WHERE a.dataset_id = e.dataset_id)");
    }

    /// <summary>The catalog's account of itself: what went in, what came out, and what was checked.</summary>
    private static void WriteCatalogTables(
        DuckDBConnection con,
        IReadOnlyList<BundleRef> bundles,
        IReadOnlyDictionary<string, long> rowCounts,
        IReadOnlyList<CatalogCheck> checks,
        string cid,
        string? instance,
        IReadOnlyDictionary<string, object?>? notes,
        IReadOnlyList<StudyBundleRef> studyBundles,
        IReadOnlyDictionary<string, long> studyCounts,
        IReadOnlyList<ArtefactRef> artefacts,
        bool censusLoaded,
        string? releaseId = null,
        CatalogLayout layout = CatalogLayout.File,
        string? dataRoot = null,
        string? derivedRoot = null,
        IReadOnlyDictionary<string, ReconciliationTerms>? reconciliationTerms = null)
    {
        // Python 0.32.0's catalog_meta had ten columns; the release id, layout and data root follow them (D48 step 1), then
        // where a folder catalog's per-deposit derived rows are (step 2b).
        var extra = SchemaContract.IsPython0320 ? "" : ", release_id VARCHAR, layout VARCHAR, data_root VARCHAR, derived_root VARCHAR";
        Exec(con, $@"
        CREATE TABLE catalog_meta (
            catalog_id VARCHAR, catalog_version VARCHAR, schema_version VARCHAR,
            qpx_version VARCHAR, builder VARCHAR, builder_version VARCHAR,
            built_utc VARCHAR, instance VARCHAR, n_datasets BIGINT, notes JSON{extra}
        )
        ");
        var values = new List<object?>
        {
            cid,
            CatalogVersion,
            SchemaContract.Version,
            BundleWriter.QpxVersion,
            PackageVersion,
            // A string, like the bundle's `written_utc`; Python's isoformat(timespec="seconds").
            DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'+00:00'", CultureInfo.InvariantCulture),
            instance,
            (long)bundles.Count,
            PyFormat.Json(notes ?? new Dictionary<string, object?>(), sortKeys: false, ensureAscii: true),
        };
        if (!SchemaContract.IsPython0320) values.AddRange([releaseId, layout == CatalogLayout.Folder ? "views" : "copies", dataRoot, derivedRoot]);
        Exec(con, $"INSERT INTO catalog_meta VALUES (?, ?, ?, ?, 'datarepo', {string.Join(", ", values.Skip(4).Select(_ => "?"))})",
            values.ToArray());

        var judged = reconciliationTerms is not null && !SchemaContract.IsPython0320;
        Exec(con, $@"
        CREATE TABLE catalog_bundles (
            dataset_id VARCHAR, bundle_id VARCHAR, path VARCHAR, written_utc VARCHAR,
            schema_version VARCHAR, ingester_version VARCHAR, reconciliation_ok BOOLEAN,
            reconciliation_failed VARCHAR[]{(judged ? ", reconciliation_explained VARCHAR[]" : "")}
        )
        ");
        // From 1.4.1 a check is judged at build against the bound its producer's file format leaves, and
        // `reconciliation_failed` names only the unexplained ones; `catalog_reconciliation` holds every check. A Python
        // 0.32.0 parity catalog keeps 0.32.0's rule: each check's recorded `ok`.
        var judgedRows = new List<ReconciliationRow>();
        var rules = judged
            ? Query(con, "SELECT dataset_id, confidence_rule FROM datasets").ToDictionary(x => (string)x[0]!, x => x[1] as string, StringComparer.Ordinal)
            : [];
        foreach (var r in bundles)
        {
            var failed = new List<string>();
            var explained = new List<string>();
            if (judged)
            {
                var rows = JudgeReconciliation(r, reconciliationTerms!.GetValueOrDefault(r.BundleId), rules.GetValueOrDefault(r.DatasetId));
                judgedRows.AddRange(rows);
                failed.AddRange(rows.Where(x => x.Status == "unexplained").Select(x => x.Check));
                explained.AddRange(rows.Where(x => x.Status == "explained").Select(x => x.Check));
            }
            else if (SourcesPy.Get(r.Manifest, "reconciliation") is List<object?> recon && recon.Count > 0)
                foreach (var c in recon)
                {
                    var check = c as IReadOnlyDictionary<string, object?> ?? SourcesPy.EmptyDict;
                    if (!SourcesPy.Truthy(SourcesPy.Get(check, "ok"))) failed.Add(SourcesPy.Str(SourcesPy.Get(check, "name")));
                }
            var ingester = SourcesPy.Get(r.Manifest, "ingester") as IReadOnlyDictionary<string, object?>;
            var bundleRow = new List<object?>
            {
                r.DatasetId,
                r.BundleId,
                AsPosix(r.Path),
                r.WrittenUtc,
                r.SchemaVersion,
                SourcesPy.Str(SourcesPy.Get(ingester is { Count: > 0 } ? ingester : SourcesPy.EmptyDict, "version", "?")),
                failed.Count == 0,
                failed,
            };
            if (judged) bundleRow.Add(explained);
            Exec(con, $"INSERT INTO catalog_bundles VALUES ({string.Join(", ", bundleRow.Select(_ => "?"))})", bundleRow.ToArray());
        }
        if (judged) WriteReconciliationTable(con, judgedRows);

        // A separate table from `catalog_bundles`, because the two are separate objects: a search bundle is one
        // dataset's evidence, a study bundle is one layer's model results over however many datasets.
        Exec(con, @"
        CREATE TABLE catalog_study_bundles (
            layer VARCHAR, bundle_id VARCHAR, layer_version VARCHAR, path VARCHAR,
            written_utc VARCHAR, schema_version VARCHAR, instance VARCHAR, delivery VARCHAR
        )
        ");
        foreach (var r in studyBundles)
            Exec(con, "INSERT INTO catalog_study_bundles VALUES (?, ?, ?, ?, ?, ?, ?, ?)",
                r.Layer,
                r.BundleId,
                r.LayerVersion,
                AsPosix(r.Path),
                r.WrittenUtc,
                r.SchemaVersion,
                SourcesPy.Get(r.Manifest, "instance"),
                SourcesPy.Get(r.Manifest, "delivery"));

        // One row per engine artefact loaded, with the record a stranger needs to reproduce it: which release
        // ran, on which inputs, and from which datarepo install.
        Exec(con, @"
        CREATE TABLE catalog_engine_artefacts (
            engine VARCHAR, artefact_id VARCHAR, definition_id VARCHAR, path VARCHAR,
            written_utc VARCHAR, schema_version VARCHAR, runner_version VARCHAR,
            release JSON, inputs JSON, datarepo_install JSON, engine_summary JSON
        )
        ");
        foreach (var r in artefacts)
        {
            var rec = r.Record;
            Exec(con, "INSERT INTO catalog_engine_artefacts VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)",
                r.Engine,
                r.ArtefactId,
                SourcesPy.Get(rec, "definition_id"),
                AsPosix(r.Path),
                SourcesPy.Get(rec, "written_utc"),
                r.SchemaVersion,
                SourcesPy.Get(rec, "runner_version"),
                JsonOrEmpty(SourcesPy.Get(rec, "release")),
                JsonOrEmpty(SourcesPy.Get(rec, "inputs")),
                JsonOrEmpty(SourcesPy.Get(rec, "datarepo_install")),
                JsonOrEmpty(SourcesPy.Get(rec, "engine_summary")));
        }

        Exec(con, "CREATE TABLE catalog_tables (table_name VARCHAR, rows BIGINT, kind VARCHAR)");
        foreach (var spec in SchemaContract.CoreTables.Where(t => !LeftInBundles.Contains(t.Name)))
        {
            var name = spec.Name;
            var kind = Runner.EngineTables.TryGetValue(name, out var engine) ? $"engine:{engine}"
                // From format 17 go's three core tables are joined at build from go's reference tables (CatalogGo.cs).
                : GoActive && Runner.GoTables.Contains(name) ? GoTableKind(name)
                : GoActive && PtmQtlTables.Values.Contains(name) ? "engine:ptmqtl"
                // The census is the manifest's, not a bundle's. Only when one was loaded: without it the table is
                // the empty core table it always was.
                : censusLoaded && name == CandidateCensus.Table ? "manifest"
                : "bundle";
            Exec(con, "INSERT INTO catalog_tables VALUES (?, ?, ?)", name, rowCounts.GetValueOrDefault(name, 0), kind);
        }
        var viewNames = CatalogedAcceptedViews.Concat(GrainViews).Concat(RunViews).Concat(StudyViews).Select(kv => kv.Key).ToList();
        var views = viewNames.ToHashSet(StringComparer.Ordinal);
        foreach (var name in DerivedTables.Concat(viewNames))
        {
            if ((name is AnnotationsTable or RunExclusionsTable or RestrictionsTable or DepositsTable or ModificationCategoriesTable or QuantificationMethodsTable or CoElutingFormsTable or DatasetChecksTable || PrideTables.Contains(name)) && !AnnotationsActive) continue;
            var rows = Count(con, $"SELECT count(*) FROM \"{name}\"");
            Exec(con, "INSERT INTO catalog_tables VALUES (?, ?, ?)", name, rows, views.Contains(name) ? "view" : "derived");
        }
        // The orthology tables, in every catalog of the current rules: the snapshot's own rows, and the derived bridge.
        if (GoActive)
            foreach (var name in OrthologyTables)
                Exec(con, "INSERT INTO catalog_tables VALUES (?, ?, ?)", name, Count(con, $"SELECT count(*) FROM \"{name}\""), OrthologyTableKind(name));
        // go's reference tables and go_group_status, likewise in every catalog of the current rules.
        if (GoActive)
            foreach (var name in GoReferenceTables)
                Exec(con, "INSERT INTO catalog_tables VALUES (?, ?, ?)", name, Count(con, $"SELECT count(*) FROM \"{name}\""), GoTableKind(name));
        // kegg's Reactome tables (CatalogReactome.cs), likewise.
        if (ReactomeActive)
            foreach (var name in ReactomeTables)
                Exec(con, "INSERT INTO catalog_tables VALUES (?, ?, ?)", name, Count(con, $"SELECT count(*) FROM \"{name}\""), ReactomeTableKind(name));
        if (GoActive) Exec(con, "INSERT INTO catalog_tables VALUES (?, ?, ?)", ProteinNamesTable, rowCounts[ProteinNamesTable], $"engine:{Runner.ProteinNames}");
        // The differential layer's seven tables (format 18), likewise in every catalog of the current rules.
        if (GoActive)
            foreach (var name in DifferentialTables)
                Exec(con, "INSERT INTO catalog_tables VALUES (?, ?, ?)", name, Count(con, $"SELECT count(*) FROM \"{name}\""), DifferentialTableKind);
        foreach (var (layer, tables) in SchemaContract.StudyLayers)
            foreach (var spec in tables)
                Exec(con, "INSERT INTO catalog_tables VALUES (?, ?, ?)", spec.Name, studyCounts.GetValueOrDefault(spec.Name, 0), $"study:{layer}");

        Exec(con,
            "CREATE TABLE catalog_checks (name VARCHAR, kind VARCHAR, ok BOOLEAN, "
            + "observed BIGINT, expected BIGINT, detail VARCHAR)");
        foreach (var check in checks)
            Exec(con, "INSERT INTO catalog_checks VALUES (?, ?, ?, ?, ?, ?)",
                check.Name, check.Kind, check.Ok, check.Observed, check.Expected, check.Detail);
    }

    // --- reading a built catalog -----------------------------------------------------------------------

    /// <summary>The id of an existing catalog, or null if there is no readable one at <paramref name="path"/>.</summary>
    public static string? ReadCatalogId(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var con = Open(path, readOnly: true);
            var rows = Query(con, "SELECT catalog_id FROM catalog_meta");
            return rows.Count == 0 ? null : PyStr(rows[0][0]);
        }
        catch (Exception)  // an unreadable or foreign file is simply not our catalog
        {
            return null;
        }
    }

    /// <summary>Read a built catalog's own account of itself, without loading any science.</summary>
    /// <returns>Keys <c>path</c>, <c>meta</c>, <c>bundles</c>, <c>study_bundles</c>, <c>tables</c> and
    /// <c>checks</c>, each row a dictionary of plain values, as the Python returns.</returns>
    /// <exception cref="CatalogException">There is no catalog at <paramref name="path"/>.</exception>
    public static Dictionary<string, object?> DescribeCatalog(string path)
    {
        path = CatalogPointer.Resolve(path);
        if (!File.Exists(path)) throw new CatalogException($"no catalog at {SourcesPy.PathStr(path)}");
        using var con = Open(path, readOnly: true);
        List<Dictionary<string, object?>> meta;
        try
        {
            meta = Dicts(con, "SELECT * FROM catalog_meta");
        }
        catch (DuckDB.NET.Data.DuckDBException exc)
        {
            throw new CatalogException($"{SourcesPy.PathStr(path)} is not a datarepo catalog: {exc.Message}");
        }
        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["path"] = SourcesPy.PathStr(path),
            ["meta"] = meta.Count > 0 ? meta[0] : new Dictionary<string, object?>(StringComparer.Ordinal),
            ["bundles"] = Dicts(con, "SELECT * FROM catalog_bundles ORDER BY dataset_id"),
            // A catalog from before 0.7.0 has no study bundles table and is still a catalog, so an absent one
            // reads as "no delivery" rather than as a broken file.
            ["study_bundles"] = RowsIfPresent(con, "catalog_study_bundles", "layer"),
            ["tables"] = Dicts(con, "SELECT * FROM catalog_tables ORDER BY kind, table_name"),
            ["checks"] = Dicts(con, "SELECT * FROM catalog_checks ORDER BY ok, kind, name"),
        };
    }

    private static List<Dictionary<string, object?>> RowsIfPresent(DuckDBConnection con, string table, string order)
    {
        try
        {
            return Dicts(con, $"SELECT * FROM \"{table}\" ORDER BY \"{order}\"");
        }
        catch (DuckDB.NET.Data.DuckDBException)
        {
            return [];
        }
    }

    /// <summary>Run one read-only query against a catalog.</summary>
    /// <remarks>The connection is opened read-only, so a query that tries to change the catalog is refused by DuckDB rather
    /// than by a rule of ours. This is no sandbox: it is the operator's own command, and an unwrapped <c>COPY ... TO</c> writes
    /// its file. What a client may send is the MCP sandbox's to decide.</remarks>
    /// <param name="path">The catalog file.</param>
    /// <param name="sql">One SQL statement.</param>
    /// <param name="limit">Wrap the statement in a <c>LIMIT</c> so an exploratory query cannot print a million rows.</param>
    /// <returns><c>(column names, rows)</c>, each cell a plain value as Python's DuckDB would give it.</returns>
    /// <exception cref="CatalogException">There is no catalog at <paramref name="path"/>, or the query is not
    /// valid against it.</exception>
    public static (List<string> Columns, List<object?[]> Rows) RunQuery(string path, string sql, int? limit = null)
    {
        path = CatalogPointer.Resolve(path);
        if (!File.Exists(path)) throw new CatalogException($"no catalog at {SourcesPy.PathStr(path)}");
        var statement = sql.Trim().TrimEnd(';');
        if (limit is not null) statement = $"SELECT * FROM ({statement}) LIMIT {limit.Value}";
        try
        {
            using var con = Open(path, readOnly: true);
            using var cmd = con.CreateCommand();
            cmd.CommandText = statement;
            using var reader = cmd.ExecuteReader();
            var columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToList();
            var rows = new List<object?[]>();
            while (reader.Read()) rows.Add(ReadRow(reader));
            return (columns, rows);
        }
        catch (DuckDB.NET.Data.DuckDBException exc)
        {
            throw new CatalogException(exc.Message);
        }
    }

    /// <summary>Render query results as an aligned table, TSV, or JSON lines.</summary>
    public static string FormatRows(IReadOnlyList<string> columns, IEnumerable<IReadOnlyList<object?>> rows, string fmt = "table")
    {
        var list = rows.Select(r => r.ToList()).ToList();
        if (fmt == "json")
            return string.Join("\n", list.Select(r =>
            {
                var d = new Dictionary<string, object?>(StringComparer.Ordinal);
                for (var i = 0; i < columns.Count && i < r.Count; i++) d[columns[i]] = JsonSafe(r[i]);
                return PyFormat.Json(d, sortKeys: false, ensureAscii: true);
            }));
        var cells = list.Select(r => r.Select(v => v is null ? "" : PyStr(v)).ToList()).ToList();
        if (fmt == "tsv")
            return string.Join("\n", new[] { string.Join("\t", columns) }.Concat(cells.Select(c => string.Join("\t", c))));
        var widths = columns.Select(PyLen).ToArray();
        foreach (var row in cells)
            for (var i = 0; i < row.Count && i < widths.Length; i++) widths[i] = Math.Max(widths[i], PyLen(row[i]));
        var lines = new List<string>
        {
            string.Join("  ", columns.Select((c, i) => LJust(c, widths[i]))),
            string.Join("  ", widths.Select(w => new string('-', w))),
        };
        lines.AddRange(cells.Select(row => string.Join("  ", row.Select((c, i) => LJust(c, widths[i])))));
        return string.Join("\n", lines);
    }

    // --- helpers ---------------------------------------------------------------------------------------

    /// <summary>A SQL string literal. Paths on Windows go in here, so the escaping is not decorative.</summary>
    internal static string Quote(string value) => "'" + value.Replace("'", "''") + "'";

    /// <summary><c>Path.as_posix()</c> on this platform.</summary>
    internal static string AsPosix(string path)
    {
        var text = SourcesPy.PathStr(path);
        return OperatingSystem.IsWindows() ? text.Replace('\\', '/') : text;
    }

    /// <summary><c>sorted(path.iterdir())</c>: Python orders Windows paths case-insensitively, POSIX ones by
    /// code point.</summary>
    internal static List<string> SortedChildren(string directory)
    {
        var children = Directory.EnumerateFileSystemEntries(directory).ToList();
        if (OperatingSystem.IsWindows())
            children.Sort((a, b) => SourcesPy.CodePointOrder.Compare(a.ToLowerInvariant(), b.ToLowerInvariant()));
        else
            children.Sort(SourcesPy.CodePointOrder);
        return children;
    }

    private static List<T> OldestFirst<T>(List<T> found, Func<T, string> written, Func<T, string> manifest, Func<T, string> id) =>
        found.Select(r => (Ref: r, Written: written(r), Mtime: File.GetLastWriteTimeUtc(manifest(r)).Ticks, Id: id(r)))
            .OrderBy(x => x.Written, SourcesPy.CodePointOrder)
            .ThenBy(x => x.Mtime)
            .ThenBy(x => x.Id, SourcesPy.CodePointOrder)
            .Select(x => x.Ref)
            .ToList();

    /// <summary><c>json.loads(path.read_text(encoding="utf-8"))</c> of a JSON object, as plain values.</summary>
    public static IReadOnlyDictionary<string, object?> ReadJsonObject(string path, Func<string, Exception>? error = null)
    {
        error ??= msg => new CatalogException(msg);
        object? value;
        try
        {
            value = SourcesPy.LoadJson(path);
        }
        catch (Exception exc) when (exc is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or DecoderFallbackException)
        {
            throw error($"cannot read {SourcesPy.PathStr(path)}: {exc.Message}");
        }
        return value as IReadOnlyDictionary<string, object?>
            ?? throw error($"cannot read {SourcesPy.PathStr(path)}: not a JSON object");
    }

    /// <summary><c>{str(k): f(v) for k, v in (value or {}).items()}</c>.</summary>
    internal static IReadOnlyDictionary<string, T> StrMap<T>(object? value, Func<object?, T> convert)
    {
        var result = new Dictionary<string, T>(StringComparer.Ordinal);
        if (value is IReadOnlyDictionary<string, object?> d)
            foreach (var (k, v) in d) result[k] = convert(v);
        return result;
    }

    /// <summary>Python's <c>int(v)</c> for a JSON value.</summary>
    internal static long PyInt(object? value) => value switch
    {
        long l => l,
        int i => i,
        double d => (long)Math.Truncate(d),
        bool b => b ? 1 : 0,
        string s => long.Parse(s.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture),
        _ => throw new InvalidCastException($"int() argument must be a string or a number, not '{SourcesPy.TypeName(value)}'"),
    };

    /// <summary><c>(ref.manifest.get("protein_databases") or {}).get("read") or []</c>.</summary>
    private static IEnumerable<IReadOnlyDictionary<string, object?>> DatabasesRead(BundleRef r)
    {
        var dbs = SourcesPy.Get(r.Manifest, "protein_databases") as IReadOnlyDictionary<string, object?>;
        if (dbs is null || SourcesPy.Get(dbs, "read") is not List<object?> read) yield break;
        foreach (var db in read) yield return (IReadOnlyDictionary<string, object?>)db!;
    }

    private static string JsonOrEmpty(object? value) =>
        PyFormat.Json(SourcesPy.Truthy(value) ? value : new Dictionary<string, object?>(), sortKeys: false, ensureAscii: true);

    private static string RemoveSuffix(string s, string suffix) =>
        s.EndsWith(suffix, StringComparison.Ordinal) ? s[..^suffix.Length] : s;

    private static string PyOptional(long? value) => value is null ? "None" : value.Value.ToString(CultureInfo.InvariantCulture);

    /// <summary>Python's <c>str()</c> of a value DuckDB returned.</summary>
    internal static string PyStr(object? value) => value switch
    {
        null => "None",
        DateTime t => t.ToString(t.TimeOfDay.Ticks % TimeSpan.TicksPerSecond == 0 ? "yyyy-MM-dd HH:mm:ss" : "yyyy-MM-dd HH:mm:ss.ffffff", CultureInfo.InvariantCulture),
        DateTimeOffset t => t.ToString(t.Ticks % TimeSpan.TicksPerSecond == 0 ? "yyyy-MM-dd HH:mm:sszzz" : "yyyy-MM-dd HH:mm:ss.ffffffzzz", CultureInfo.InvariantCulture),
        _ => SourcesPy.Str(value),
    };

    private static object? JsonSafe(object? value) => value switch
    {
        null or string or bool or long or double => value,
        List<object?> list => list.Select(JsonSafe).ToList(),
        IReadOnlyDictionary<string, object?> d => d.ToDictionary(kv => kv.Key, kv => JsonSafe(kv.Value), StringComparer.Ordinal),
        BigInteger b => b,
        _ => PyStr(value),  // json.dumps(..., default=str)
    };

    private static int PyLen(string s) => s.EnumerateRunes().Count();

    private static string LJust(string s, int width) => s + new string(' ', Math.Max(0, width - PyLen(s)));

    private static string ReadPackageVersion()
    {
        var info = typeof(CatalogBuilder).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(CatalogBuilder).Assembly.GetName().Version?.ToString() ?? "0.0.0";
        var plus = info.IndexOf('+');
        return plus >= 0 ? info[..plus] : info;
    }

    // --- DuckDB ----------------------------------------------------------------------------------------

    internal static DuckDBConnection Open(string path, bool readOnly)
    {
        var builder = new DuckDBConnectionStringBuilder { DataSource = path };
        if (readOnly) builder["ACCESS_MODE"] = "READ_ONLY";
        var con = new DuckDBConnection(builder.ConnectionString);
        con.Open();
        return con;
    }

    /// <summary>Removes a DuckDB file and its write-ahead log, if present.</summary>
    private static void DeleteDatabase(string path)
    {
        File.Delete(path);
        File.Delete(path + ".wal");
    }

    /// <summary><see cref="DeleteDatabase"/>, reporting a file held open instead of throwing.</summary>
    private static bool TryDeleteDatabase(string path)
    {
        try
        {
            DeleteDatabase(path);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>How long a build keeps trying to put the new catalog in place of the old one. Ten minutes is
    /// aging's figure: cheap beside a 44-minute build lost. Settable for tests only.</summary>
    internal static TimeSpan ReplaceBudget { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Moves <paramref name="source"/> over <paramref name="destination"/>. When a reader holds the
    /// destination, deletes it under the reader and moves again; when something refuses that too, retries with a
    /// growing wait for up to <paramref name="budget"/>.</summary>
    /// <remarks>
    /// <para>On Windows a file another process holds open cannot be replaced, even when the holder allows deletion.
    /// DuckDB allows deletion, so a reader of the old catalog (a datarepo MCP server, a script) blocks the replace
    /// but not a delete. A reader then keeps the catalog it opened, as it does on Linux and macOS. That is Python
    /// 0.32.0's order (unlink, then rename), which the C# port lost.</para>
    /// <para>A holder that refuses deletion, such as antivirus or the indexer reading the file just closed, or a copy
    /// in progress, usually lets go within minutes, so it gets the retries.</para>
    /// </remarks>
    /// <exception cref="IOException">Still held when the budget ran out, or a missing <paramref name="source"/>.</exception>
    /// <exception cref="UnauthorizedAccessException">Still held when the budget ran out.</exception>
    internal static void ReplaceFile(string source, string destination, TimeSpan budget)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var wait = TimeSpan.FromMilliseconds(250);
        while (true)
        {
            try
            {
                File.Move(source, destination, overwrite: true);
                return;
            }
            catch (Exception e) when ((e is IOException or UnauthorizedAccessException) && e is not FileNotFoundException)
            {
                if (File.Exists(destination) && TryDelete(destination)) continue;
                if (clock.Elapsed + wait > budget) throw;
                Thread.Sleep(wait);
                wait = TimeSpan.FromTicks(Math.Min(wait.Ticks * 2, TimeSpan.FromSeconds(15).Ticks));
            }
        }
    }

    private static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static DuckDBCommand Command(DuckDBConnection con, string sql, object?[] args)
    {
        var cmd = con.CreateCommand();
        cmd.CommandText = sql;
        foreach (var arg in args) cmd.Parameters.Add(new DuckDBParameter(arg ?? DBNull.Value));
        return cmd;
    }

    internal static void Exec(DuckDBConnection con, string sql, params object?[] args)
    {
        using var cmd = Command(con, sql, args);
        cmd.ExecuteNonQuery();
    }

    internal static List<object?[]> Query(DuckDBConnection con, string sql, params object?[] args)
    {
        using var cmd = Command(con, sql, args);
        using var reader = cmd.ExecuteReader();
        var rows = new List<object?[]>();
        while (reader.Read()) rows.Add(ReadRow(reader));
        return rows;
    }

    private static List<Dictionary<string, object?>> Dicts(DuckDBConnection con, string sql)
    {
        using var cmd = Command(con, sql, []);
        using var reader = cmd.ExecuteReader();
        var names = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToList();
        var rows = new List<Dictionary<string, object?>>();
        while (reader.Read())
        {
            var values = ReadRow(reader);
            var d = new Dictionary<string, object?>(StringComparer.Ordinal);
            for (var i = 0; i < names.Count; i++) d[names[i]] = values[i];
            rows.Add(d);
        }
        return rows;
    }

    private static long Count(DuckDBConnection con, string sql, params object?[] args) =>
        Convert.ToInt64(Query(con, sql, args)[0][0], CultureInfo.InvariantCulture);

    private static (long Count, object? Example) CountAndExample(DuckDBConnection con, string sql, params object?[] args)
    {
        var row = Query(con, sql, args)[0];
        return (Convert.ToInt64(row[0], CultureInfo.InvariantCulture), row.Length > 1 ? row[1] : null);
    }

    private static object?[] ReadRow(System.Data.Common.DbDataReader reader)
    {
        var values = new object?[reader.FieldCount];
        for (var i = 0; i < values.Length; i++)
            values[i] = reader.IsDBNull(i) ? null : Plain(reader.GetValue(i));
        return values;
    }

    /// <summary>A DuckDB value as the plain value Python's DuckDB returns: integers as <c>long</c>, lists as
    /// <c>List&lt;object?&gt;</c>, structs and maps as dictionaries.</summary>
    private static object? Plain(object? value) => value switch
    {
        null or DBNull => null,
        string or bool or long or double or decimal or BigInteger or DateTime or DateTimeOffset or DateOnly or TimeOnly or Guid => value,
        int or short or sbyte or byte or uint or ushort => Convert.ToInt64(value, CultureInfo.InvariantCulture),
        ulong u => u <= long.MaxValue ? (long)u : new BigInteger(u),
        float f => (double)f,
        IDictionary d => d.Keys.Cast<object>().ToDictionary(k => PyStr(k), k => Plain(d[k]), StringComparer.Ordinal),
        IEnumerable e => e.Cast<object?>().Select(Plain).ToList(),
        _ => value,
    };
}
