using PXReprise.Bundle;
using PXReprise.Ingest.Sources;

namespace PXReprise.Ingest;

public static partial class Ingester
{
    /// <summary>What <see cref="IngestDataset"/> has built when it reaches a DIA search's tables: the provenance, the runs,
    /// the samples and assays, which a DIA bundle shares with a DDA one.</summary>
    private sealed record DiaContext(
        Manifest Manifest, DatasetEntry Entry, BundleWriter Writer, ReaderLog Log, string DatasetId, string RunDir,
        string SearchDir, string ResultsDir, Dictionary<string, object?> SearchProvenance, string SearchProvenanceSha256,
        string SearchNamespace, List<Row> ProvenanceRows, List<Row> Findings, List<Row> Metrics, ModRegistry Registry,
        string? Settings, ProformaCache Proforma, List<Row> RunRows, List<Row> Samples, List<Row> Characteristics,
        List<Row> Assays, string SdrfStatus, SdrfTable Sdrf, RunNameMap RunNames, string? EngineVersion, bool EnrichmentMixed,
        bool Overwrite);

    /// <summary>The provenance's DIA build-record schemas this ingest reads <c>library.sha256</c> from (PXReprise 189, our 190).</summary>
    internal static readonly IReadOnlyList<string> KnownLibraryRecordSchemas = ["pxreprise-dia-library-build/1", "pxreprise-dia-library-build/2", "pxreprise-dia-library-search/1"];

    /// <summary>Ingests a DIA library search (MetaMorpheus 1.1.16's <c>DiaLibrarySearch</c>, schema 0.0.18, G158 (b)).</summary>
    /// <remarks>
    /// <para>The bundle has LFQ's shape (the user, 2026-11-29: "dia should produce nearly the same quantitative output as lfq"):
    /// peptidoforms, protein groups, proteins and sites as a DDA bundle has them, and the per-run quantity in
    /// <c>quant_values</c>, on a precursor (<c>precursors</c>) where LFQ's is on a peptidoform, under QuantProject's
    /// <c>DEF-DIA-PREC</c>. It has no PSMs, no fragment ions and no occupancy: the search writes no PSMs, and occupancy
    /// comes only from MetaMorpheus's DIA writer, never from the ingest (D79).</para>
    /// <para>Refused: a search cut at another threshold than 0.01; a library record that describes another file than the one
    /// searched; a run the provenance lists as skipped that has rows, or a run with no rows that it does not list; and the
    /// table-level refusals of <see cref="Dia.Read"/>.</para>
    /// </remarks>
    private static IngestResult IngestDia(DiaContext c)
    {
        const IngestRules rules = IngestRules.Current;
        var datasetId = c.DatasetId;
        var writer = c.Writer;
        var findings = c.Findings;
        var workRoot = c.Manifest.WorkRoot;

        // --- the search's rule: one threshold on every q-value ---------------------------------------------
        var missingTasks = new List<string>();
        var taskFiles = TaskFiles(workRoot, c.SearchProvenance, c.SearchDir, missingTasks);
        var threshold = Dia.FilterThreshold(taskFiles)
            ?? throw new IngestException($"{datasetId}: no task file of this DIA search names its FilterThreshold, so its 1% rule is unknown"
                + (missingTasks.Count > 0 ? $" (not found: {string.Join(", ", missingTasks)})." : "."));
        if (threshold != Dia.Threshold)
            throw new IngestException($"{datasetId}: this DIA search's FilterThreshold is {threshold.ToString(System.Globalization.CultureInfo.InvariantCulture)}. "
                + "Its tables hold only the rows that pass it, so a 1% set read from them would be another set. Search at 0.01.");

        // --- the library: its name and sha256, and the record that says how it was built ------------------------
        var (libraryName, librarySha, libraryNote) = SpectralLibrary(c, writer, findings);

        // --- the tables ------------------------------------------------------------------------------------
        var precursorPath = Join(c.ResultsDir, Dia.PrecursorFile);
        var peptidePath = Join(c.ResultsDir, Dia.PeptideFile);
        var groupPath = Join(c.ResultsDir, Dia.ProteinGroupFile);
        writer.AddSource(precursorPath, "dia_precursors", Dia.PrecursorFile);
        if (File.Exists(peptidePath)) writer.AddSource(peptidePath, "dia_peptides", Dia.PeptideFile);
        else findings.Add(Finding(datasetId, "dia_peptides_missing", "warning",
            $"The search wrote no {Dia.PeptideFile}, so no peptidoform has a `peptide_q_value` and a DIA `peptidoforms_1pct` holds none."));
        CoElutingForms.Keep(writer, c.ResultsDir, datasetId, c.RunNames);
        foreach (var name in Dia.CalibrationFiles)
        {
            var path = Join(c.ResultsDir, name);
            if (File.Exists(path)) writer.AddSource(path, $"dia_calibration:{Path.GetFileNameWithoutExtension(name)}", name);
        }
        var design = Inputs(c.SearchProvenance).FirstOrDefault(i => S(Get(i, "role")) == "experimental_design");
        if (design is not null && ResolveInput(c, design) is { } designPath)
            writer.AddSource(designPath, "experimental_design", Path.GetFileName(designPath));

        var reading = Dia.Read(c.ResultsDir, datasetId, c.Proforma, c.RunNames, c.Log);

        // --- runs: every run has rows, unless the search skipped it and says so ----------------------------
        var skipped = Map(Get(Map(Get(c.SearchProvenance, "dia_precursors")), "runs_skipped")) ?? new Dictionary<string, object?>();
        var skippedStems = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (file, reason) in skipped)
        {
            var stem = Dia.RunStem(c.RunNames, file) ?? Path.GetFileNameWithoutExtension(file);
            skippedStems[stem] = S(reason);
            if (reading.RowsPerRun.ContainsKey(stem))
                throw new IngestException($"{datasetId}: the search's provenance lists run {file} as skipped ({S(reason)}), and {Dia.PrecursorFile} has rows for it.");
            findings.Add(Finding(datasetId, "dia_run_skipped", "warning",
                $"MetaMorpheus skipped this run, so it has no precursor and no quantity: {S(reason)}. The run is kept, since it was searched.",
                runId: $"{datasetId}:{stem}"));
        }
        foreach (var run in c.RunRows)
        {
            var stem = Path.GetFileNameWithoutExtension((string)run["file_name"]!);
            if (!reading.RowsPerRun.ContainsKey(stem) && !skippedStems.ContainsKey(stem))
                throw new IngestException($"{datasetId}: run {run["file_name"]} has no row in {Dia.PrecursorFile}, and the search's provenance does not list it as skipped.");
        }

        // --- the protein databases, as a DDA search's ------------------------------------------------------
        var sequences = ProteinDb.Load(c.SearchProvenance, workRoot, rules);
        if (sequences.Missing.Count > 0)
            findings.Add(SearchDatabasesMissing(
                ProteinDb.SearchedDatabases(c.SearchProvenance, workRoot).Where(d => sequences.Missing.Contains(d.Path)).ToList(),
                workRoot, datasetId));
        foreach (var db in sequences.Files)
        {
            var dbPath = PyFormat.Str(db["path"]!);
            writer.AddHashedSource(dbPath, $"protein_database:{Path.GetFileName(dbPath)}", PyFormat.Str(db["sha256"]!));
        }
        var tc = SearchParams.TcAmbiguity(taskFiles, rules);
        sequences.KeepSearched(tc);

        // --- protein groups ------------------------------------------------------------------------------------
        var proteinGroups = new List<Row>();
        long proteinGroupCount = 0;
        var groupColumns = new Dictionary<string, List<object?>>(StringComparer.Ordinal);
        var groupsLeftOut = c.Entry.LeaveOut.Where(p => p.Part == DatasetEntry.ProteinGroupsPart).Select(p => p.Reason).SingleOrDefault();
        if (groupsLeftOut is not null)
            // Not read, and not a source of the bundle: nothing in it reaches a row.
            findings.Add(Finding(datasetId, Dia.GroupsLeftOut, "info",
                $"The operator left this search's protein groups out of the bundle: {groupsLeftOut.TrimEnd('.')}. `protein_groups` has no rows here because of "
                + "that, not because no protein was identified. Each peptide carries every accession it matches, so a count of accessions is "
                + "not a count of proteins."));
        else if (File.Exists(groupPath))
        {
            writer.AddSource(groupPath, "dia_protein_groups", Dia.ProteinGroupFile);
            (proteinGroups, proteinGroupCount) = Quant.GroupRows(groupPath, datasetId, c.Log, rules);
            // The group table names each member's gene and species, which the precursor table does not.
            var (header, rows) = Readers.ReadTsv(groupPath, null, null, rules);
            string Cell(List<string> row, string name) => header.IndexOf(name) is var at and >= 0 && at < row.Count ? row[at] : "";
            groupColumns["accession"] = rows.Select(r => (object?)Cell(r, "Protein Accession")).ToList();
            groupColumns["gene_name"] = rows.Select(r => (object?)Cell(r, "Gene")).ToList();
            groupColumns["organism_name"] = rows.Select(r => (object?)Cell(r, "Organism")).ToList();
            groupColumns["decoy_contam_target"] = rows.Select(r => (object?)Cell(r, "Protein Decoy/Contaminant/Target")).ToList();
        }
        else findings.Add(Finding(datasetId, Dia.GroupsMissing, "warning",
            $"The search wrote no {Dia.ProteinGroupFile} (MetaMorpheus 1.1.16 writes none when no decoy peptide names a decoy protein), so this dataset has no protein groups."));
        var groupIds = proteinGroups.Select(g => (string)g["protein_group_id"]!).ToHashSet(StringComparer.Ordinal);

        // --- peptidoforms and sites --------------------------------------------------------------------------
        var peptidoforms = Dia.PeptidoformRows(reading, datasetId, c.Proforma, groupIds);
        var databases = sequences.Files.Select(f => (PyFormat.Str(f["path"]!), PyFormat.Str(f["sha256"] ?? ""), ProteinDb.IsContaminantDatabase(PyFormat.Str(f["path"]!)))).ToList();
        var sharing = Specificity.Classify(peptidoforms.Select(r => r["base_sequence"] as string ?? ""), Specificity.LoadProteins(databases));
        foreach (var row in peptidoforms)
        {
            var (isUnique, isIsoformSpecific) = sharing.TryGetValue(row["base_sequence"] as string ?? "", out var cls) ? Specificity.Columns(cls) : (null, null);
            row["is_unique"] = isUnique;
            row["is_isoform_specific"] = isIsoformSpecific;
        }
        var unplaced = new OrderedDictionary<string, long>(StringComparer.Ordinal);
        var ptmSites = Dia.PtmSiteRows(reading, datasetId, c.Proforma, sequences, unplaced);
        var siteCheck = Identifications.VerifySiteResidues(ptmSites, sequences);
        Identifications.AddSequenceWindows(ptmSites, sequences);

        // --- proteins ------------------------------------------------------------------------------------------
        bool? ContaminantOf(string accession)
        {
            var status = sequences.DatabaseStatus(accession);
            if (status == "both") return tc switch { "RemoveContaminant" => false, "RemoveTarget" => true, _ => null };
            return status switch { "contaminant" => true, "target" => false, _ => null };
        }
        var unresolvedLabels = new Dictionary<string, long>(StringComparer.Ordinal);
        var organism = DatasetEntry.Text(c.Entry.Organism);
        var proteins = Identifications.AddGroupProteins(
            Identifications.ProteinRows(
                new[] { groupColumns, reading.DistinctPrecursors, reading.Peptides }.Where(x => x.Count > 0).ToList(),
                datasetId, organism, ContaminantOf, unresolvedLabels, sequences.OtherSource, sequences.UniprotTaxon),
            proteinGroups, organism, sequences.OtherSource, sequences.UniprotTaxon);
        if (Identifications.HoldsAnotherOrganism(proteins, organism)) writer.AddDeclaration("entry_taxon", Identifications.EntryTaxonVersion);
        // Only the group table names a gene and a species. An accession in no group, which is every one where the groups are left out,
        // takes them from its own entry in the databases the search read.
        foreach (var row in proteins)
        {
            var accession = (string)row["protein_accession"]!;
            row["gene"] ??= sequences.Gene(accession);
            row["organism_name"] ??= sequences.OrganismName(accession);
        }

        // --- search parameters, results.txt and the dataset row ----------------------------------------------------
        if (missingTasks.Count > 0)
            findings.Add(Finding(datasetId, "task_files_missing", "warning",
                $"{missingTasks.Count} MetaMorpheus task file(s) the search's provenance names were not found: "
                + string.Join(", ", missingTasks.Select(t => $"`{Path.GetFileName(t.Replace('\\', '/'))}`")) + "."));
        foreach (var path in taskFiles)
            writer.AddSource(path, $"task:{Path.GetFileNameWithoutExtension(path)}", Path.GetFileName(path));
        var searchModifications = SearchParams.ModificationRows(taskFiles, datasetId,
            (category, name) => c.Registry.Lookup(name, rules: rules, category: category)?.UnimodCurie, rules);
        var resultsPath = Join(c.ResultsDir, "results.txt");
        if (File.Exists(resultsPath)) writer.AddSource(resultsPath, "results_txt", "results.txt");
        // MetaMorpheus's DIA task writes no QuantificationMethods.md yet (QuantProject 134); one it writes is kept as a DDA search's is.
        QuantificationMethods.Keep(writer, c.ResultsDir);

        var instruments = c.Sdrf.RunFacts.Values
            .Select(f => f.GetValueOrDefault("instrument_model"))
            .Where(v => !IsFalsy(v)).Select(v => PyFormat.Str(v!)).Distinct().Order(StringComparer.Ordinal).ToList();
        var (databaseName, databaseSha) = SearchParams.SearchedDatabase(c.SearchProvenance);
        var pipeline = Map(Get(c.SearchProvenance, "pipeline"));
        var quantMethod = DatasetEntry.Text(c.Entry.QuantMethod);
        var datasetRow = new Row
        {
            ["dataset_id"] = datasetId,
            ["title"] = c.Entry.Title,
            ["organisms"] = IsFalsy(c.Entry.Organism) ? new List<object?>() : new List<object?> { c.Entry.Organism },
            ["acquisition"] = c.Entry.Acquisition,
            ["quant_method"] = QuantMethods.TryGetValue((quantMethod ?? "").ToLowerInvariant(), out var qm) ? qm : c.Entry.QuantMethod,
            ["labelling"] = c.Entry.Labelling,
            ["labelling_plex"] = c.Entry.LabellingPlex,
            ["enrichment"] = c.Entry.Enrichment.Cast<object?>().ToList(),
            ["enrichment_mixed"] = c.EnrichmentMixed,
            ["instrument_vendor"] = Vendor(instruments),
            ["instruments"] = instruments.Cast<object?>().ToList(),
            ["permitted_responses"] = c.Entry.PermittedResponses.Cast<object?>().ToList(),
            ["axis_source"] = "provenance",
            ["submission_type"] = null,
            ["search_engine"] = "MetaMorpheus",
            ["search_engine_version"] = c.EngineVersion,
            ["search_database"] = databaseName,
            ["search_database_sha256"] = databaseSha,
            ["spectral_library"] = libraryName,
            ["spectral_library_sha256"] = librarySha,
            ["sdrf_status"] = c.SdrfStatus,
            ["pipeline_repo"] = Get(pipeline, "repo"),
            ["pipeline_commit"] = Get(pipeline, "commit"),
            ["searches"] = new List<object?> { "dia_library" },
            ["confidence_rule"] = Dia.RuleName,
            ["first_release_id"] = null,
            ["latest_release_id"] = null,
        };

        // --- exact duplicates, then what the file says it is ----------------------------------------------------
        var samples = c.Samples;
        var runRows = c.RunRows;
        var assays = c.Assays;
        var precursors = reading.Precursors;
        var quantValues = reading.Quantities;
        var collapsible = new Dictionary<string, List<IReadOnlyDictionary<string, object?>>>(StringComparer.Ordinal)
        {
            ["samples"] = samples.Cast<IReadOnlyDictionary<string, object?>>().ToList(),
            ["runs"] = runRows.Cast<IReadOnlyDictionary<string, object?>>().ToList(),
            ["assays"] = assays.Cast<IReadOnlyDictionary<string, object?>>().ToList(),
            ["peptidoforms"] = peptidoforms.Cast<IReadOnlyDictionary<string, object?>>().ToList(),
            ["precursors"] = precursors.Cast<IReadOnlyDictionary<string, object?>>().ToList(),
            ["protein_groups"] = proteinGroups.Cast<IReadOnlyDictionary<string, object?>>().ToList(),
            ["proteins"] = proteins.Cast<IReadOnlyDictionary<string, object?>>().ToList(),
            ["ptm_sites"] = ptmSites.Cast<IReadOnlyDictionary<string, object?>>().ToList(),
            ["quant_values"] = quantValues.Cast<IReadOnlyDictionary<string, object?>>().ToList(),
        };
        var collapsed = Integrity.CollapseExactDuplicates(collapsible);
        samples = collapsible["samples"].Cast<Row>().ToList();
        runRows = collapsible["runs"].Cast<Row>().ToList();
        assays = collapsible["assays"].Cast<Row>().ToList();
        peptidoforms = collapsible["peptidoforms"].Cast<Row>().ToList();
        precursors = collapsible["precursors"].Cast<Row>().ToList();
        proteinGroups = collapsible["protein_groups"].Cast<Row>().ToList();
        proteins = collapsible["proteins"].Cast<Row>().ToList();
        ptmSites = collapsible["ptm_sites"].Cast<Row>().ToList();
        quantValues = collapsible["quant_values"].Cast<Row>().ToList();
        if (collapsed.Count > 0)
        {
            proteinGroupCount = Quant.AcceptedGroupCount(proteinGroups);
            findings.AddRange(DuplicateFindings(collapsed, datasetId));
        }
        findings.AddRange(DiaFindings(reading, datasetId));
        findings.Add(Finding(datasetId, "dia_precursor_quantities_only", "info",
            "This dataset's quantities (`quant_values`) are of precursors alone: MetaMorpheus's DIA search writes none for a peptide "
            + "or a protein group, and datarepo does not work one out. So no row for a protein means that it was not quantified as a "
            + "protein, not that it was absent."));
        findings.Add(Finding(datasetId, "occupancy_not_ingested", "info",
            "PTM site occupancy was not stored: for a DIA search it comes only from MetaMorpheus's own DIA writer, which "
            + "MetaMorpheus 1.1.16 does not have, and the ingest never computes it (dataRepo D79). `ptm_stoichiometry` has no rows "
            + "here because of that, not because no site was modified."));

        // --- reconciliation with the search's own counts ----------------------------------------------------------
        var checks = DiaChecks(c, reading, groupsLeftOut is null ? proteinGroupCount : null);
        findings.AddRange(Reconcile.FindingRows(checks, datasetId));
        findings.AddRange(Reconcile.MetricConflicts(c.Metrics, datasetId));
        findings.AddRange(ModificationFindings(c.Proforma, datasetId));
        findings.AddRange(EnrichmentFindings(runRows, datasetId, c.EnrichmentMixed));
        findings.AddRange(ContaminantLabelFindings(unresolvedLabels, tc, datasetId));
        findings.AddRange(UnplacedSiteFindings(unplaced, sequences, datasetId));
        findings.AddRange(SiteResidueFindings(siteCheck, datasetId));

        // --- assemble -------------------------------------------------------------------------------------------
        foreach (var assay in assays)
        {
            assay.TryAdd("assay_kind", "run");
            assay.TryAdd("design_label", null);
        }
        writer.Add("datasets", [datasetRow]);
        writer.Add("samples", samples);
        writer.Add("sample_characteristics", c.Characteristics);
        writer.Add("runs", runRows);
        writer.Add("assays", assays);
        writer.Add("assay_runs", []);
        writer.Add("psms", []);
        writer.Add("peptidoforms", peptidoforms);
        writer.Add("peptidoform_ions", []);
        writer.Add("precursors", precursors);
        writer.Add("protein_groups", proteinGroups);
        writer.Add("proteins", proteins);
        writer.Add("ptm_sites", ptmSites);
        writer.Add("ptm_stoichiometry", []);
        writer.Add("quant_values", quantValues);
        writer.Add("search_modifications_declared", searchModifications);
        writer.Add("metrics", c.Metrics);
        writer.Add("provenance_records", c.ProvenanceRows);
        writer.Add("findings", findings);
        var used = c.Metrics.Select(m => (string)m["definition_id"]!)
            .Concat(quantValues.Select(q => (string)q["definition_id"]!))
            .ToHashSet(StringComparer.Ordinal);
        // `precursors` cites these two by name, in its column descriptions: a quantity's kind and the MS1 quantity are its columns.
        if (reading.QuantityKinds.Count + reading.Ms1QuantityKinds.Count > 0) used.Add(Dia.KindDefinitionId);
        if (precursors.Any(p => p["ms1_quantity"] is not null)) used.Add(Dia.Ms1DefinitionId);
        writer.Add("definitions", Definitions.Rows(used));

        writer.Notes["instance"] = c.Manifest.Instance;
        writer.Notes["manifest"] = BundleWriter.PathText(c.Manifest.Path);
        writer.Notes["run"] = c.Entry.Run;
        writer.Notes["provenance_schema"] = S(Get(c.SearchProvenance, "schema"));
        writer.Notes["definitions_namespace"] = c.SearchNamespace;
        writer.Notes["metamorpheus"] = c.EngineVersion;
        writer.Notes["licence"] = c.Manifest.Licence;
        writer.Notes["credit"] = c.Manifest.Credit;
        writer.Notes["readers"] = c.Log.Entries;
        writer.Notes["modification_registry"] = new OrderedDictionary<string, object?>
        {
            ["source"] = c.Settings is null ? null : BundleWriter.PathText(c.Settings),
            ["entries"] = (long)c.Registry.Count,
            ["files"] = c.Registry.Sources,
            ["unresolved"] = c.Proforma.Unresolved,
            ["loader"] = c.Registry.Loader,
            ["masses_withheld"] = c.Registry.MassesWithheld,
        };
        writer.Notes["protein_databases"] = new OrderedDictionary<string, object?>
        {
            ["read"] = sequences.Files,
            ["missing"] = sequences.Missing,
            ["unplaced_site_pairs"] = unplaced,
            ["site_residue_check"] = siteCheck,
            ["searched_sequence"] = new OrderedDictionary<string, object?>
            {
                ["tc_ambiguity"] = tc, ["resolved"] = sequences.Resolved, ["ambiguous"] = sequences.Ambiguous.ToList(),
            },
        };
        writer.Notes["occupancy"] = new OrderedDictionary<string, object?> { ["read"] = false, ["reason"] = "DIA: MetaMorpheus's DIA writer only (D79)" };
        var diaNotes = new OrderedDictionary<string, object?>
        {
            ["rule"] = Dia.RuleName,
            ["filter_threshold"] = threshold,
            ["precursor_rows"] = reading.Rows,
            ["precursors"] = reading.DistinctPrecursorCount,
            ["peptide_rows"] = reading.PeptideRows,
            ["quantities"] = (long)quantValues.Count,
            ["blank_quantities"] = reading.BlankQuantities,
            ["quantity_kinds"] = reading.QuantityKinds.Count > 0 ? Counts(reading.QuantityKinds)
                : "none in the file: a blank quantity reads NotLooked (QuantProject DEF-DIA-KIND v3.38)",
            ["colliding_quantities"] = reading.CollidingQuantities,
            ["table_notes"] = reading.Notes.Cast<object?>().ToList(),
            ["library"] = libraryNote,
        };
        // A MetaMorpheus after 1.1.16 lists the decoys that pass (#3028): said only then, so a search without any keeps its notes.
        if (reading.DistinctPrecursorCount > reading.NotDecoyPrecursorCount)
            diaNotes.Insert(diaNotes.IndexOf("peptide_rows"), "decoy_precursors", reading.DistinctPrecursorCount - reading.NotDecoyPrecursorCount);
        if (reading.Ms1QuantityKinds.Count > 0) diaNotes["ms1_quantity_kinds"] = Counts(reading.Ms1QuantityKinds);
        writer.Notes["dia"] = diaNotes;
        writer.Notes["reconciliation"] = checks.Select(x => x.AsDict()).ToList();
        writer.Notes["collapsed_duplicates"] = collapsed.Select(x => new OrderedDictionary<string, object?>
        {
            ["table"] = x.Table, ["key"] = x.Key, ["identifier"] = x.Identifier, ["written"] = (long)x.Written, ["dropped"] = (long)x.Dropped,
        }).ToList();

        var existing = Path.Combine(writer.BundlePath(), BundleWriter.ManifestName);
        var skippedWrite = File.Exists(existing) && !c.Overwrite;
        var output = skippedWrite ? writer.BundlePath() : writer.Write(c.Overwrite);
        using var manifestDoc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(output, BundleWriter.ManifestName)));
        var rowCounts = manifestDoc.RootElement.GetProperty("tables").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetInt64(), StringComparer.Ordinal);
        return new IngestResult(
            datasetId, output, writer.BundleId, rowCounts, checks.Select(x => x.AsDict()).ToList(), findings,
            new Dictionary<string, long>(c.Proforma.Unresolved), new Dictionary<string, long>(c.RunNames.Unmatched), skippedWrite);
    }

    private static OrderedDictionary<string, object?> Counts(SortedDictionary<string, long> counts)
    {
        var note = new OrderedDictionary<string, object?>();
        foreach (var (key, n) in counts) note[key] = n;
        return note;
    }

    private static IEnumerable<IReadOnlyDictionary<string, object?>> Inputs(IReadOnlyDictionary<string, object?> provenance) =>
        List(Get(provenance, "inputs")).Select(Map).Where(m => m is not null).Cast<IReadOnlyDictionary<string, object?>>();

    /// <summary>Where a provenance input is now: under the root it names (<c>roots</c>), else under the manifest's work root,
    /// taken only when its sha256 is the recorded one; null when it is in neither.</summary>
    private static string? ResolveInput(DiaContext c, IReadOnlyDictionary<string, object?> input)
    {
        var path = PyFormat.Str(Get(input, "path") ?? "");
        if (path.Length == 0) return null;
        var roots = Map(Get(c.SearchProvenance, "roots"));
        var candidates = new List<string>();
        if (Path.IsPathRooted(path)) candidates.Add(path);
        else
        {
            candidates.Add(Join(c.Manifest.WorkRoot, path));
            if (Get(roots, S(Get(input, "root"))) is string root) candidates.Add(Join(root, path));
        }
        var recorded = Get(input, "sha256") is { } sha ? PyFormat.Str(sha) : null;
        return candidates.FirstOrDefault(p => File.Exists(p) && (recorded is null || BundleWriter.Sha256File(p) == recorded));
    }

    /// <summary>The searched library's name and sha256 from the provenance, and its build record copied into the bundle.</summary>
    /// <exception cref="IngestException">The provenance names no library, or the record describes another file.</exception>
    private static (string Name, string Sha256, OrderedDictionary<string, object?> Note) SpectralLibrary(DiaContext c, BundleWriter writer, List<Row> findings)
    {
        var datasetId = c.DatasetId;
        var library = Inputs(c.SearchProvenance).FirstOrDefault(i => S(Get(i, "role")) == "spectral_library")
            ?? throw new IngestException($"{datasetId}: the search's provenance names no input of role spectral_library: a DIA library search's library is part of what it measured.");
        var name = Path.GetFileName(PyFormat.Str(Get(library, "path") ?? "").Replace('\\', '/'));
        var sha = S(Get(library, "sha256"));
        var note = new OrderedDictionary<string, object?>
        {
            ["name"] = name, ["sha256"] = sha,
            ["target_entries"] = Get(library, "target_entries"), ["decoy_entries"] = Get(library, "decoy_entries"),
            ["distinct_target_precursors"] = Get(library, "distinct_target_precursors"),
        };
        var record = Inputs(c.SearchProvenance).FirstOrDefault(i => S(Get(i, "role")) == "spectral_library_build_record");
        var recordPath = record is null ? null : ResolveInput(c, record);
        if (recordPath is null)
        {
            note["record"] = null;
            findings.Add(Finding(datasetId, "dia_library_record_missing", "warning",
                record is null
                    ? "The search's provenance names no build record for its spectral library, so the bundle cannot say how the library was built."
                    : $"The library's build record `{S(Get(record, "path"))}` was not found with its recorded sha256, so the bundle cannot say how the library was built."));
            return (name, sha, note);
        }
        var copied = writer.AddSource(recordPath, "spectral_library_build_record", Path.GetFileName(recordPath));
        note["record"] = copied["bundle_path"];
        System.Text.Json.Nodes.JsonNode? doc = null;
        try { doc = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(recordPath)); }
        catch (System.Text.Json.JsonException) { }
        var schema = (doc?["schema"] as System.Text.Json.Nodes.JsonValue)?.TryGetValue<string>(out var s) == true ? s : null;
        note["record_schema"] = schema;
        if (schema is null || !KnownLibraryRecordSchemas.Contains(schema))
        {
            findings.Add(Finding(datasetId, "dia_library_record_unread", "info",
                $"The library's build record is copied into the bundle ({copied["bundle_path"]}), and nothing is read from it: its schema "
                + $"({schema ?? "none named"}) is not one this ingest knows ({string.Join(", ", KnownLibraryRecordSchemas)}), so it is not checked against the library searched."));
            return (name, sha, note);
        }
        var recordSha = (doc?["library"]?["sha256"] as System.Text.Json.Nodes.JsonValue)?.TryGetValue<string>(out var rs) == true ? rs : null;
        if (!string.Equals(recordSha, sha, StringComparison.OrdinalIgnoreCase))
            throw new IngestException($"{datasetId}: the library's build record ({Path.GetFileName(recordPath)}, {schema}) describes a library of sha256 "
                + $"{recordSha ?? "none"}, and the search read {name} of sha256 {sha}. A record of another file cannot stand for this one.");
        note["record_checked"] = true;
        return (name, sha, note);
    }

    /// <summary>What the DIA tables say about themselves: the quantities with no kind, the rows with no accession, and what
    /// could not be stored.</summary>
    private static IEnumerable<Row> DiaFindings(Dia.Reading reading, string datasetId)
    {
        if (reading.QuantityKinds.Count == 0)
            yield return Finding(datasetId, "dia_quantity_kinds_absent", "info",
                $"{Dia.PrecursorFile} carries no quantity kinds: `Quantity State` is blank on every row, as MetaMorpheus 1.1.16 writes it. "
                + $"So its {reading.BlankQuantities} blank `Precursor Quantity` cell(s) are read as NotLooked (QuantProject DEF-DIA-KIND v3.38) and store no "
                + "row in `quant_values`, as an unmeasured LFQ intensity stores none. Such a file cannot tell a precursor below the floor from one not looked for.");
        if (reading.BlankAccessionRows > 0)
            yield return Finding(datasetId, "dia_precursors_without_accession", "info",
                $"{reading.BlankAccessionRows} precursor row(s) ({reading.BlankAccessionPrecursors.Count} precursor(s)) name no protein: their library "
                + "entries had no accession. They are stored with `protein_accessions` NULL, and place no site. E.g. "
                + string.Join(", ", reading.BlankAccessionPrecursors.Order(StringComparer.Ordinal).Take(3).Select(k => $"`{k}`")) + ".");
        if (reading.Unparsed.Count > 0)
            yield return Finding(datasetId, "dia_precursors_unparsed", "warning",
                $"{reading.Unparsed.Values.Sum()} precursor row(s) of {reading.Unparsed.Count} full sequence(s) gave no ProForma, so they are not stored. E.g. "
                + string.Join(", ", reading.Unparsed.Keys.Take(3).Select(k => $"`{k}`")) + ".");
        if (reading.CollidingQuantities > 0)
            yield return Finding(datasetId, "dia_quantities_colliding", "warning",
                $"{reading.CollidingQuantities} precursor quantities are not stored: two engine full sequences that resolve to one ProForma were "
                + "quantified in one run at one charge, and one value per precursor and run cannot be chosen between them. Their `precursors` rows are kept.");
    }

    /// <summary>The bundle's counts against the search's own (its provenance's <c>dia_precursors</c> block).</summary>
    /// <param name="proteinGroupCount">Null when the groups were left out, so there is none to state.</param>
    private static List<Check> DiaChecks(DiaContext c, Dia.Reading reading, long? proteinGroupCount)
    {
        var block = Map(Get(c.SearchProvenance, "dia_precursors"));
        var checks = new List<Check>();
        static double? Number(object? v) => v switch
        {
            null => null,
            long l => l,
            int i => i,
            double d => d,
            string s when double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x) => x,
            _ => null,
        };
        // results.txt counts targets and contaminants; a decoy the table lists (MetaMorpheus #3028) is in neither count (G178).
        checks.Add(new Check("dia_precursors", reading.NotDecoyPrecursorCount, Number(Get(block, "precursors")),
            "provenance dia_precursors.precursors (results.txt's headline)",
            "A library merged without deduplication can count one precursor twice in the headline (dataRepo 179)."));
        foreach (var (file, count) in Map(Get(block, "runs")) ?? new Dictionary<string, object?>())
        {
            var stem = Dia.RunStem(c.RunNames, file) ?? Path.GetFileNameWithoutExtension(file);
            checks.Add(new Check($"dia_precursors_run:{stem}", reading.NotDecoyRowsPerRun.GetValueOrDefault(stem), Number(count),
                $"provenance dia_precursors.runs[{file}]"));
        }
        if (proteinGroupCount is not null)
            checks.Add(new Check("dia_protein_groups", proteinGroupCount, null, "AllDiaProteinGroups.tsv, at or below 0.01"));
        return checks;
    }
}
