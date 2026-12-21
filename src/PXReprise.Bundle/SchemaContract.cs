namespace PXReprise.Bundle;

/// <summary>The core schema version this build writes, hashes and accepts.</summary>
/// <remarks>
/// <para>It is <see cref="Tables.SchemaVersion"/>, except inside a <see cref="Python0320"/> scope, which pins the
/// schema Python 0.32.0 wrote (0.0.13). That scope exists for parity alone: the C# release writes a later schema
/// (0.0.14 added one enum value, <c>OccupancyState.covered_zero</c>; 0.0.15 added four <c>runs</c> columns, G87).
/// Inside the scope a table is written with 0.0.13's columns (<see cref="Columns"/>, from
/// <see cref="AddedColumns"/>), so a parity ingest (<c>IngestRules.Python0320</c>) writes the files Python wrote,
/// and a Python-written bundle, catalog or study layer can still be rebuilt and compared byte for byte.</para>
/// <para>The scope is an <see cref="AsyncLocal{T}"/>: it covers the code that opened it and whatever that code
/// awaits or starts, never a concurrent caller.</para>
/// <para>A build also serves bundles and engine artefacts of the older versions in <see cref="ServedOlder"/>, whose
/// changes since were additions only (D75's minor rule; <see cref="Serves"/>).</para>
/// </remarks>
public static class SchemaContract
{
    /// <summary>The core schema version Python 0.32.0 wrote.</summary>
    public const string Python0320SchemaVersion = "0.0.13";

    private static readonly AsyncLocal<string?> Pinned = new();

    /// <summary>The schema version in force here.</summary>
    public static string Version => Pinned.Value ?? Tables.SchemaVersion;

    /// <summary>True inside a <see cref="Python0320"/> scope: what is built must be what Python 0.32.0 built, so
    /// anything 0.32.0 did not have (the catalog's go engine tables, catalog version 9) is left out.</summary>
    public static bool IsPython0320 => Pinned.Value == Python0320SchemaVersion;

    /// <summary>Every core column added after Python 0.32.0's schema 0.0.13, with the version that added it.</summary>
    /// <remarks>A parity bundle must hold exactly the columns Python wrote, so a column added since cannot be
    /// written there even as all-NULL: the Parquet schema would differ, and so would a catalog built from it.
    /// Add a column's entry in the commit that adds the column; the parity tests fail on any one left out.</remarks>
    public static readonly IReadOnlyList<(string Version, string Table, string Column)> AddedColumns =
    [
        ("0.0.15", "runs", "instrument_model_source"),
        ("0.0.15", "runs", "instrument_model_accession"),
        ("0.0.15", "runs", "instrument_serial"),
        ("0.0.15", "runs", "acquisition_start_local"),
        ("0.0.16", "assays", "assay_kind"),
        ("0.0.16", "assays", "design_label"),
        ("0.0.16", "ptm_sites", "sequence_window"),
        ("0.0.17", "datasets", "confidence_rule"),
        ("0.0.17", "peptidoforms", "best_pep_q_value"),
        ("0.0.17", "gene_resolutions", "ensembl_xref_agreement"),
        ("0.0.17", "runs", "reporter_level"),
        ("0.0.17", "assays", "plex"),
        ("0.0.17", "assays", "design_sample_type"),
        ("0.0.18", "datasets", "spectral_library"),
        ("0.0.18", "datasets", "spectral_library_sha256"),
        ("0.0.18", "runs", "source_repository"),
        ("0.0.18", "peptidoforms", "peptide_q_value"),
        ("0.0.19", "precursors", "quantity_kind"),
        ("0.0.19", "precursors", "quantity_floor"),
        ("0.0.19", "precursors", "ms1_quantity"),
        ("0.0.19", "precursors", "ms1_quantity_kind"),
        ("0.0.19", "precursors", "ms1_quantity_floor"),
        ("0.0.19", "ptm_pairs", "max_share_right"),
    ];

    /// <summary>Every value added to an existing core enum after Python 0.32.0's schema 0.0.13, with the version that
    /// added it.</summary>
    /// <remarks>As <see cref="AddedColumns"/>: inside a <see cref="Python0320"/> scope an enum lists only the values
    /// 0.0.13 had, so an answer about it (the MCP server's <c>describe</c>) is the one Python gave. Add a value's entry in
    /// the commit that adds the value.</remarks>
    public static readonly IReadOnlyList<(string Version, string Enum, string Value)> AddedEnumValues =
    [
        ("0.0.14", "OccupancyState", "covered_zero"),
        ("0.0.17", "PairFlag", "depth_like"),
        ("0.0.18", "FeatureType", "precursor"),
        ("0.0.19", "PairFlag", "doubtful_modification"),
    ];

    /// <summary>Whether <paramref name="value"/> of <paramref name="enumName"/> exists in the schema in force here.</summary>
    public static bool HasEnumValue(string enumName, string value) =>
        !IsPython0320 || !AddedEnumValues.Any(a => a.Enum == enumName && a.Value == value);

    /// <summary>Every core table added after Python 0.32.0's schema 0.0.13, with the version that added it.</summary>
    /// <remarks>A parity bundle or catalog holds exactly the tables Python wrote, so a table added since is not even
    /// created empty there. Add a table's entry in the commit that adds the table.</remarks>
    public static readonly IReadOnlyList<(string Version, string Table)> AddedTables =
    [
        ("0.0.16", "assay_runs"),
        ("0.0.17", "peptidoform_ions"),
        ("0.0.18", "precursors"),
    ];

    /// <summary>False for a core table added after the schema version in force here; true for any other name.</summary>
    public static bool TableInForce(string table)
    {
        var at = System.Version.Parse(Version);
        return !AddedTables.Any(a => a.Table == table && System.Version.Parse(a.Version) > at);
    }

    /// <summary>The core tables under the schema version in force here (<see cref="Version"/>), in the schema's
    /// order: <see cref="Tables.Core"/> less any table added after it.</summary>
    public static IReadOnlyList<TableSpec> CoreTables => CoreTablesAt(Version);

    /// <summary>The core tables schema <paramref name="version"/> has, in the schema's order: <see cref="Tables.Core"/> less
    /// any table added after it.</summary>
    public static IReadOnlyList<TableSpec> CoreTablesAt(string version)
    {
        var at = System.Version.Parse(version);
        var later = AddedTables.Where(a => System.Version.Parse(a.Version) > at).Select(a => a.Table).ToHashSet(StringComparer.Ordinal);
        return later.Count == 0 ? Tables.Core : Tables.Core.Where(t => !later.Contains(t.Name)).ToList();
    }

    /// <summary>The older core schema versions whose bundles and engine artefacts a build serves beside its own (D75's minor
    /// rule). 0.0.17, which PXReprise 1.0.0 to 1.0.3 wrote: 0.0.18 only adds to it (the DIA ingest). 0.0.18, which 1.1.0 wrote:
    /// 0.0.19 only adds to it (a DIA quantity's kind and floor) and corrects descriptions.</summary>
    /// <remarks>
    /// <para>A version is listed only when every change from it to <see cref="Tables.SchemaVersion"/> is an addition: a table,
    /// a column that may be NULL, or an enum value. Its bundle then lacks only what was added since. The build reads each column
    /// the bundle lacks as NULL, and each table it lacks as holding none of its rows, so it is served without a re-ingest.
    /// <see cref="ColumnsAt"/> and <see cref="CoreTablesAt"/> say what it lacks.</para>
    /// <para>Anything else is a major change, and a bundle from before it is refused and re-ingested: a removal, a rename, a
    /// type change, a column made required, or a value whose meaning changed. <c>OlderSchemaTests</c> diffs each listed
    /// version's frozen schema (<c>schemas/datarepo/releases/</c>) against the working one. It fails on any change that is not an
    /// addition, and on any difference between that version's columns and <see cref="ColumnsAt"/>'s. So a version is frozen
    /// before it is listed. A change in what a value means shows in no diff, so it is checked by hand before a version is
    /// listed. 0.0.19 corrects how a <c>covered_zero</c> is read (QuantProject v3.44), but no stored row means anything else than
    /// it did: the correction holds for every bundle alike, whatever its version.</para>
    /// <para>A version newer than the build's is never served, because a reader would meet a column or value its schema does
    /// not have. The schema change that moves the working version on lists the version it leaves when that change only adds.</para>
    /// </remarks>
    public static readonly IReadOnlyList<string> ServedOlder = ["0.0.18", "0.0.17"];

    private static readonly AsyncLocal<IReadOnlyList<string>?> ServedOlderPinned = new();

    /// <summary>Whether a bundle or engine artefact written against <paramref name="version"/> is served here: the version in
    /// force, or one of <see cref="ServedOlder"/>. Inside a <see cref="Python0320"/> scope only 0.0.13 is.</summary>
    public static bool Serves(string version) =>
        version == Version || (!IsPython0320 && (ServedOlderPinned.Value ?? ServedOlder).Contains(version));

    /// <summary>The versions a build serves, for a refusal's message: the version in force first.</summary>
    public static string ServedText =>
        string.Join(", ", new[] { Version }.Concat(IsPython0320 ? Array.Empty<string>() : ServedOlderPinned.Value ?? ServedOlder));

    /// <summary>Serves <paramref name="versions"/> as <see cref="ServedOlder"/> until the result is disposed. For tests of the
    /// build's older-schema path before any version is listed.</summary>
    public static IDisposable ServingOlder(params string[] versions)
    {
        var previous = ServedOlderPinned.Value;
        ServedOlderPinned.Value = versions;
        return new RestoreServed(previous);
    }

    private sealed class RestoreServed(IReadOnlyList<string>? previous) : IDisposable
    {
        public void Dispose() => ServedOlderPinned.Value = previous;
    }

    /// <summary>Every core column that was required in Python 0.32.0's schema and is optional since, with the version
    /// that relaxed it. A parity bundle writes it as required, as Python did (the Parquet field's nullability).</summary>
    /// <remarks>provenance_schema: a record stating no schema was stored as the text "None", a value it never wrote
    /// (G83 item 16); from 0.0.15 it is NULL. assays.run_id: NULL from 0.0.16 for a pooled design sample.
    /// assays.sample_id: NULL from 0.0.17 for a TMT channel the design marks `empty`.</remarks>
    public static readonly IReadOnlyList<(string Version, string Table, string Column)> RelaxedColumns =
    [
        ("0.0.15", "provenance_records", "provenance_schema"),
        ("0.0.16", "assays", "run_id"),
        ("0.0.17", "assays", "sample_id"),
    ];

    /// <summary>Every core column removed since Python 0.32.0's schema 0.0.13: the version that removed it, the column it
    /// followed, and its storage type. A parity bundle still writes it, where Python wrote it (as NULL in every row).</summary>
    /// <remarks>psms.matched_ion_series and matched_ion_count (D56, schema 0.0.17): reserved for fragment ions and never
    /// filled by any ingest, Python's or ours; the ions are in <c>peptidoform_ions</c> from 0.0.17. MetaMorpheus does
    /// write its matched-ion columns: the empty cells were ours. Add a column's entry in the commit that removes it; the
    /// parity tests fail on any one left out.</remarks>
    public static readonly IReadOnlyList<(string Version, string Table, string After, ColumnSpec Column)> RemovedColumns =
    [
        ("0.0.17", "psms", "end_residue", new ColumnSpec("matched_ion_series", ColumnType.String, IsList: false, Nullable: true)),
        ("0.0.17", "psms", "matched_ion_series", new ColumnSpec("matched_ion_count", ColumnType.Int64, IsList: false, Nullable: true)),
    ];

    /// <summary>The table's columns as schema <paramref name="version"/> has them, in the schema's order.</summary>
    public static IReadOnlyList<ColumnSpec> ColumnsAt(TableSpec spec, string version)
    {
        var at = System.Version.Parse(version);
        var later = AddedColumns
            .Where(a => a.Table == spec.Name && System.Version.Parse(a.Version) > at)
            .Select(a => a.Column)
            .ToHashSet(StringComparer.Ordinal);
        var stillRequired = RelaxedColumns
            .Where(r => r.Table == spec.Name && System.Version.Parse(r.Version) > at)
            .Select(r => r.Column)
            .ToHashSet(StringComparer.Ordinal);
        var stillThere = RemovedColumns.Where(r => r.Table == spec.Name && System.Version.Parse(r.Version) > at).ToList();
        if (later.Count == 0 && stillRequired.Count == 0 && stillThere.Count == 0) return spec.Columns;
        var columns = spec.Columns
            .Where(c => !later.Contains(c.Name))
            .Select(c => stillRequired.Contains(c.Name) ? c with { Nullable = false } : c)
            .ToList();
        // In the order removed, each after the column it followed, which may itself be one put back here.
        foreach (var (_, _, after, column) in stillThere)
        {
            var index = columns.FindIndex(c => c.Name == after);
            if (index < 0) throw new InvalidOperationException($"{spec.Name}.{column.Name} followed {after}, which schema {version} does not have");
            columns.Insert(index + 1, column);
        }
        return columns;
    }

    /// <summary>The table's columns under the schema version in force here (<see cref="Version"/>).</summary>
    public static IReadOnlyList<ColumnSpec> Columns(TableSpec spec) => ColumnsAt(spec, Version);

    /// <summary>Each study layer's version as Python 0.32.0 wrote it.</summary>
    public static readonly IReadOnlyDictionary<string, string> Python0320StudyVersions =
        new Dictionary<string, string>(StringComparer.Ordinal) { ["aging"] = "0.5.0" };

    /// <summary>Every study table added after Python 0.32.0's layer versions, with the layer version that added it.</summary>
    /// <remarks>A parity catalog holds exactly the tables Python built, so a table added since is not even created
    /// empty there. Add a table's entry in the commit that adds the table; the parity tests fail on one left out.</remarks>
    public static readonly IReadOnlyList<(string Layer, string Version, string Table)> AddedStudyTables =
    [
        ("aging", "0.6.0", "curated_run_design"),
        ("aging", "0.6.0", "curated_design_factors"),
        ("aging", "0.7.0", "age_effect_method_terms"),
    ];

    /// <summary>Every study column added to a table that already existed, with the layer version that added it.</summary>
    /// <remarks>Layer 0.7.0 (aging DEF-AGE-EFFECT-META v1.4) keys <c>age_effect_meta</c> by
    /// <c>method_scope</c> in place of <c>quant_method</c>, with two counts per method and the method terms used. A table
    /// at an earlier layer version has the columns it had then (<see cref="RemovedStudyColumns"/>). Layer 0.8.0 (aging
    /// DEF-AGE-EFFECT v4) adds stage contrasts, the species' lifespan and life stages, refusals as status rows, and the studies
    /// behind a pooled effect.</remarks>
    public static readonly IReadOnlyList<(string Layer, string Version, string Table, string Column)> AddedStudyColumns =
    [
        ("aging", "0.7.0", "age_effect_meta", "method_scope"),
        ("aging", "0.7.0", "age_effect_meta", "n_datasets_label_free"),
        ("aging", "0.7.0", "age_effect_meta", "n_datasets_isobaric"),
        ("aging", "0.7.0", "age_effect_meta", "method_term_ids"),
        .. new[] { "effect_kind", "stage_pair", "numerator", "denominator", "reference_lifespan_years", "life_course_version", "stage_min", "stage_max" }
            .SelectMany(c => new[] { ("aging", "0.8.0", "age_effects", c), ("aging", "0.8.0", "age_effect_refusals", c) }),
        ("aging", "0.8.0", "age_effect_refusals", "status"),
        ("aging", "0.8.0", "age_effect_refusals", "status_detail"),
        ("aging", "0.8.0", "age_effect_meta", "effect_kind"),
        ("aging", "0.8.0", "age_effect_meta", "stage_pair"),
        ("aging", "0.8.0", "age_effect_meta", "n_studies"),
        ("aging", "0.8.0", "age_effect_meta", "study_ids"),
        ("aging", "0.8.0", "age_effect_meta", "n_studies_shared"),
    ];

    /// <summary>Every study column removed from a table, with the layer version that removed it, the column it followed and
    /// its storage type: a table at an earlier version still has it there.</summary>
    public static readonly IReadOnlyList<(string Layer, string Version, string Table, string After, ColumnSpec Column)> RemovedStudyColumns =
    [
        ("aging", "0.7.0", "age_effect_meta", "acquisition", new ColumnSpec("quant_method", ColumnType.String, IsList: false, Nullable: false)),
        ("aging", "0.8.0", "age_effect_refusals", "stratum", new ColumnSpec("fit_refused", ColumnType.String, IsList: false, Nullable: false)),
    ];

    /// <summary>Every study column that was required and is optional since, with the layer version that relaxed it: a table at
    /// an earlier version still requires it. A stage contrast fits no shape in age and centres nothing (aging 0.8.0).</summary>
    public static readonly IReadOnlyList<(string Layer, string Version, string Table, string Column)> RelaxedStudyColumns =
    [
        ("aging", "0.8.0", "age_effects", "model_form"),
        ("aging", "0.8.0", "age_effects", "age_centre_years"),
        ("aging", "0.8.0", "age_effect_refusals", "model_form"),
    ];

    /// <summary>The layer's version in force here: <see cref="Tables.StudyVersions"/>, or Python 0.32.0's inside a
    /// <see cref="Python0320"/> scope.</summary>
    public static string StudyVersion(string layer) =>
        IsPython0320 && Python0320StudyVersions.TryGetValue(layer, out var pinned) ? pinned : Tables.StudyVersions[layer];

    /// <summary>The layer's tables at the version in force here (<see cref="StudyVersion"/>), in the schema's order.</summary>
    public static IReadOnlyList<TableSpec> StudyTables(string layer)
    {
        var at = System.Version.Parse(StudyVersion(layer));
        var later = AddedStudyTables
            .Where(a => a.Layer == layer && System.Version.Parse(a.Version) > at)
            .Select(a => a.Table)
            .ToHashSet(StringComparer.Ordinal);
        return Tables.Study[layer].Where(t => !later.Contains(t.Name)).Select(t => StudyTableAt(layer, t, at)).ToList();
    }

    /// <summary>A study table's columns at layer version <paramref name="at"/>: those added since left out, those removed
    /// since put back after the column they followed, those relaxed since required again.</summary>
    private static TableSpec StudyTableAt(string layer, TableSpec table, System.Version at)
    {
        var added = AddedStudyColumns.Where(a => a.Layer == layer && a.Table == table.Name && System.Version.Parse(a.Version) > at)
            .Select(a => a.Column).ToHashSet(StringComparer.Ordinal);
        var removed = RemovedStudyColumns.Where(r => r.Layer == layer && r.Table == table.Name && System.Version.Parse(r.Version) > at).ToList();
        var stillRequired = RelaxedStudyColumns.Where(r => r.Layer == layer && r.Table == table.Name && System.Version.Parse(r.Version) > at)
            .Select(r => r.Column).ToHashSet(StringComparer.Ordinal);
        if (added.Count == 0 && removed.Count == 0 && stillRequired.Count == 0) return table;
        var columns = table.Columns
            .Where(c => !added.Contains(c.Name))
            .Select(c => stillRequired.Contains(c.Name) ? c with { Nullable = false } : c)
            .ToList();
        foreach (var (_, _, _, after, column) in removed)
        {
            var index = columns.FindIndex(c => c.Name == after);
            if (index < 0) throw new InvalidOperationException($"{table.Name}.{column.Name} followed {after}, which layer {layer} {at} does not have");
            columns.Insert(index + 1, column);
        }
        return table with { Columns = columns };
    }

    /// <summary>Every study layer with its tables at the version in force here, in <see cref="Tables.Study"/>'s order.</summary>
    public static IEnumerable<(string Layer, IReadOnlyList<TableSpec> Tables)> StudyLayers =>
        Tables.Study.Keys.Select(layer => (layer, StudyTables(layer)));

    /// <summary>Pins Python 0.32.0's schema version until the result is disposed.</summary>
    public static IDisposable Python0320()
    {
        var previous = Pinned.Value;
        Pinned.Value = Python0320SchemaVersion;
        return new Restore(previous);
    }

    private sealed class Restore(string? previous) : IDisposable
    {
        public void Dispose() => Pinned.Value = previous;
    }
}
