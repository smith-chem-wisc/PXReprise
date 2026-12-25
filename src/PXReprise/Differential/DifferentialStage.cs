using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FlashLFQ;
using MassSpectrometry;
using Omics.Modifications;
using PXReprise.Cli;
using PXReprise.Provenance;
using Quantification.Differential;
using Readers;

namespace PXReprise.Differential;

/// <summary>
/// The differential abundance of one finished search (D84; QuantProject 155, PXR-T33): mzLib's
/// <see cref="DifferentialAnalysis.Run"/> once per quantification basis, on the tables the search wrote, with QuantProject's
/// defaults. The methods are QuantProject's (<c>DEF-DIFF v1</c>); this class only reads the search folder, builds the
/// request as 155 rules, and writes mzLib's own files under mzLib's own names.
/// </summary>
/// <remarks>
/// <para><b>Label-free:</b> <c>AllQuantifiedPeptides.tsv</c> through <see cref="FlashLfqObservations.FromPeptideTable"/>
/// (never <c>AllQuantifiedPeaks.tsv</c>, written unfiltered), every row of <c>AllQuantifiedProteinGroups.tsv</c>, the runs
/// of <c>ExperimentalDesign.tsv</c>. One analysis per basis: <c>msms_only</c>, and <c>mbr_kept</c> when the search ran
/// match-between-runs (155: both ship).</para>
/// <para><b>Isobaric:</b> the PSMs MetaMorpheus quantified (<c>RawQuantification.tsv</c>, its own filter), each with its
/// charge from <c>AllPSMs.psmtsv</c> and its protein groups from <c>AllProteinGroups.tsv</c>, through
/// <see cref="IsobaricObservationTable.Build"/>, on the channels of <c>TmtDesign.txt</c>. Reporter values are passed as
/// written: 0 is no value.</para>
/// <para><b>Samples:</b> the design's condition is the only factor; the individual comes from
/// <c>characteristics[individual]</c> of the SDRF the search wrote, or of the corrected SDRF (<c>--sdrf</c>) when one is
/// given; the plex stays the isobaric batch; no strata, no
/// covariates. A sample whose condition is <c>not available</c> or <c>not applicable</c> is left out first, and listed
/// (until mzLib's follow-up does it, 155 step 4).</para>
/// <para><b>Findings, not failures:</b> a search that cannot be analysed (one condition, no replicates, a design or request
/// the runner refuses) is recorded in the provenance with no table, and the call succeeds. An input that cannot be read is
/// an exception.</para>
/// <para><b>Beside the bundle, never in it</b> (dataRepo 145, PXR-R78): the stage's folder is <c>06_differential</c>, its
/// <c>provenance.json</c> says <c>stage: differential</c>, and no search names it upstream, so it moves no bundle id. The
/// analysis binds to a bundle by its inputs: each is named in <c>DifferentialResults.metadata.json</c> under the role the
/// bundle records the same file under (<c>peptide_quant</c>, <c>protein_group_quant</c>, <c>experimental_design</c>;
/// <c>isobaric_design</c>, <c>isobaric_raw_quant</c>, <c>psms</c>, <c>protein_groups</c>), with the sha256 of its bytes.
/// <c>written_sdrf</c>, <c>design_sdrf</c> and <c>corrected_sdrf</c> have no bundle role; <c>observation_table</c> is mzLib's hash of the
/// table it built, not of a file.</para>
/// </remarks>
public static class DifferentialStage
{
    /// <summary>The stage provenance's schema.</summary>
    public const string Schema = "pxreprise-differential/1";

    /// <summary>The note delivered beside <c>StatisticalReport.md</c> until W1 (155).</summary>
    public const string AssumptionsFileName = "DifferentialAssumptions.md";

    /// <summary>The isobaric analysis's folder (a label-free one is named by its basis).</summary>
    public const string IsobaricFolder = "isobaric";

    /// <summary>The PSMs the isobaric table was built from, for QuantProject's comparison with R (155, PXD007683).</summary>
    public const string IsobaricPsmsFileName = "IsobaricPsms.tsv";

    /// <summary>The TMT design written from a corrected SDRF (<c>--sdrf</c>).</summary>
    public const string CorrectedDesignFileName = "TmtDesign.corrected.txt";

    /// <summary>The finding for quantified PSMs left out because they have no full sequence.</summary>
    public const string PsmsWithoutFullSequence = "psms_without_full_sequence";

    /// <summary>155's assumptions note for 1.0.0, word for word.</summary>
    public const string AssumptionsText = """
        **Assumptions of this differential analysis** (QuantProject, 2026-11-21; replaced by the report's own Assumptions and
        References sections in a later mzLib release)

        1. **Missing values.** A peptide with no value in a sample is left out of that sample's fit and treated as missing at
           random. A value below the detection limit is not modelled. Where a protein is absent because it is scarce, the
           estimated change can be smaller than the true one.
        2. **Grouping.** Conditions are the search's experimental design, exactly. Samples whose condition is `not available`
           were left out and are listed in the provenance.
        3. **Match-between-runs.** Rows of `quant_basis` with transfers include transferred values. A file named in the
           provenance as having lost every transfer has no transferred values, though its sibling files do. In those rows its
           samples look absent, not low.
        4. **Independence.** Samples of different individuals are independent. Repeated samples of one individual share a random
           intercept, where the design names the individual.
        5. **One search.** Every number here comes from one search of one deposit. Results from searches under different
           identification filters are compared only with that difference stated.

        """;

    private static readonly string[] OwnOutputs = { "msms_only", "mbr_kept", IsobaricFolder };
    private static readonly string[] OwnFiles = { "provenance.json", CorrectedDesignFileName };

    /// <summary>The SDRF's reserved words for an unknown value (any case).</summary>
    internal static bool IsReserved(string? value) =>
        string.IsNullOrWhiteSpace(value)
        || value.Trim().Equals("not available", StringComparison.OrdinalIgnoreCase)
        || value.Trim().Equals("not applicable", StringComparison.OrdinalIgnoreCase);

    /// <summary>Runs the stage and returns its provenance, also written to <c>provenance.json</c> in <paramref name="outDir"/>.</summary>
    /// <param name="searchDir">A finished search's folder (<c>04_search</c>): <c>provenance.json</c> and <c>mm/Task*SearchTask</c>.</param>
    /// <param name="outDir">Where to write (<c>06_differential</c>); this stage's earlier outputs there are replaced.</param>
    /// <param name="correctedSdrf">The search's corrected SDRF; see <see cref="CorrectedDesign"/> (isobaric) and
    /// <see cref="CorrectedLabelFreeDesign"/>.</param>
    /// <param name="maxThreads">As <see cref="DifferentialAnalysis.Run"/>; the output does not depend on it.</param>
    /// <param name="strata">The question's strata for this deposit (<see cref="PlanStrata"/>): SDRF columns or
    /// <see cref="PlexStratum"/>; empty for none; null for GR-5's <see cref="DefaultStrata"/>.</param>
    /// <param name="groupOrder">The question's order of this deposit's groups (<see cref="OrderedContrasts"/>): each is put over
    /// every group after it. Null for every pair in mzLib's alphabetical direction.</param>
    /// <exception cref="InvalidDataException">A search folder whose tables cannot be read.</exception>
    /// <exception cref="UsageException">A corrected SDRF whose design the search's stored values do not cover.</exception>
    public static JsonObject Run(string searchDir, string outDir, string? correctedSdrf = null, int maxThreads = -1, IReadOnlyList<string>? strata = null,
        IReadOnlyList<string>? groupOrder = null)
    {
        string started = Now();
        searchDir = Path.GetFullPath(searchDir);
        string mm = Path.Combine(searchDir, "mm");
        // Decision 0072: a DIA search's tables are not DDA's, and their statistics are not built yet.
        if (Search.DiaSearch.TaskFolder(mm) is { } diaTask)
            throw new InvalidDataException($"{diaTask} is a DIA search's: its differential statistics are not built yet");
        string task = Search.DiaSearch.DdaTaskFolders(mm).Order(StringComparer.Ordinal).LastOrDefault()
                      ?? throw new InvalidDataException($"no Task*SearchTask under {mm}: the search has not run");
        string searchProvFile = Path.Combine(searchDir, "provenance.json");
        if (!File.Exists(searchProvFile)) throw new InvalidDataException($"{searchProvFile} does not exist: not a finished search");
        var searchProv = JsonNode.Parse(File.ReadAllText(searchProvFile)) as JsonObject
                         ?? throw new InvalidDataException($"{searchProvFile} is not a JSON object");
        bool isobaric = File.Exists(Path.Combine(task, "TmtDesign.txt"));
        if (correctedSdrf is not null && !File.Exists(correctedSdrf)) throw new UsageException($"--sdrf {correctedSdrf} does not exist");

        Directory.CreateDirectory(outDir);
        foreach (string d in OwnOutputs.Select(o => Path.Combine(outDir, o)).Where(Directory.Exists)) Directory.Delete(d, recursive: true);
        foreach (string f in OwnFiles.Select(o => Path.Combine(outDir, o)).Where(File.Exists)) File.Delete(f);

        var run = new StageRun(searchDir, task, searchProv, Path.GetFullPath(outDir), maxThreads, strata, groupOrder);
        run.Input(searchProvFile);
        try
        {
            if (isobaric) run.Isobaric(correctedSdrf);
            else run.LabelFree(correctedSdrf);
        }
        catch (StageRefusal r)
        {
            run.Findings.Add(new JsonObject { ["kind"] = r.Kind, ["detail"] = r.Message });
        }

        var record = new JsonObject
        {
            ["schema"] = Schema,
            ["stage"] = "differential",
            ["started_utc"] = started,
            ["host"] = Environment.MachineName,
            ["tools"] = JsonSerializer.SerializeToNode(RunRecord.Versions()),
            ["definition"] = DifferentialConstants.DefinitionId,
            ["method_version"] = DifferentialConstants.MethodVersion,
            ["search"] = new JsonObject
            {
                ["dir"] = searchDir,
                ["task_folder"] = Path.GetFileName(task),
                ["pipeline"] = searchProv["pipeline"]?["version"]?.DeepClone(),
                ["metamorpheus"] = searchProv["tools"]?["MetaMorpheus"]?["release"]?.DeepClone(),
                ["identification_filter"] = searchProv["identification_filter"]?.DeepClone(),
            },
            ["quant_style"] = isobaric ? "tmt" : "lfq",
            ["match_between_runs"] = run.MatchBetweenRuns,
            ["design"] = run.Design,
            ["corrected_sdrf"] = run.Corrected,
            ["individuals"] = run.IndividualsRecord,
            ["strata"] = run.StrataRecord,
            ["group_order"] = run.GroupOrderRecord,
            ["samples_left_out"] = run.LeftOut,
            ["lost_transfer_files"] = run.LostTransfers,
            ["analysed"] = run.Analyses.Count > 0,
            ["analyses"] = run.Analyses,
            ["findings"] = run.Findings,
            ["assumptions"] = run.Analyses.Count > 0 ? AssumptionsFileName : null,
            ["inputs"] = new JsonArray(run.Inputs.Values.Select(e => (JsonNode?)JsonSerializer.SerializeToNode(e, Envelope.Json)).ToArray()),
            ["finished_utc"] = Now(),
        };
        File.WriteAllText(Path.Combine(outDir, "provenance.json"), record.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = Envelope.Json.Encoder }));
        return record;
    }

    /// <summary>
    /// The channel design an isobaric search's corrected SDRF gives, written by mzLib's <see cref="SdrfIsobaricDesign"/> as
    /// the search's own was, and checked against the search's <c>TmtDesign.txt</c> by its keys: every (file, channel) of the
    /// search must be in it, and nothing else. Every other column may change: the sample type (QuantProject 155: a pooled
    /// standard written <c>pooled</c>), and the plex, sample name, condition, replicates and fraction (QuantProject 210,
    /// PXR-T38: a search designed with one plex per file, regrouped into the deposit's plexes of fractions). The stage reads
    /// each PSM's reporter values per file and groups channels into plexes itself, and MetaMorpheus normalizes nothing by
    /// plex (155), so a (file, channel)'s stored values are the same whatever plex the design puts it in: the stage given the
    /// corrected design computes what a search run with it would. A design that adds or leaves out a (file, channel) is not
    /// covered by the stored values.
    /// <para>The condition is built from <paramref name="conditionColumns"/>, the search's, when the corrected SDRF has every
    /// one of them, so a correction of a curated design keeps its conditions. Otherwise, or when none is given (the caller
    /// gives none for a search the engine's default designed: one group, <c>factor value[group]</c> = <c>all</c>), from the
    /// corrected SDRF's own factor value columns, as mzLib chooses them (AGING-D19: age, treatment).</para>
    /// </summary>
    /// <para>PXR-T41 (QuantProject 221: "an unknown channel stays a sample and is never compared"): the SDRF is read with mzLib's
    /// <c>UnknownFactorIsOwnCondition</c>, so a channel whose condition factor is <c>not available</c> (or <c>not applicable</c>,
    /// or empty) no longer refuses the whole design. Such channels are returned in <c>UnknownFactors</c>, with the columns
    /// that are unknown, and the stage leaves them out of every comparison. A pooled reference's unknown factor is a
    /// reference's, and is not listed.</para>
    /// </summary>
    /// <returns>The rows to analyse: the corrected design's, under the search's file names and in the search's order; per
    /// column, how many (file, channel)s the correction changed; the columns the condition was built from, with where
    /// they came from (<c>search</c> or <c>corrected_sdrf</c>); and the study channels with an unknown condition factor, keyed
    /// <c>file&lt;TAB&gt;channel</c> (the file normalized), each with its unknown columns.</returns>
    /// <exception cref="UsageException">The SDRF gives no design, or a design that adds or leaves out a (file, channel).</exception>
    internal static (List<TmtRow> Rows, SortedDictionary<string, int> Changed, IReadOnlyList<string> ConditionColumns, string ConditionSource,
        SortedDictionary<string, List<string>> UnknownFactors)
        CorrectedDesign(string correctedSdrf, IReadOnlyList<TmtRow> searchRows, string kit, IReadOnlyList<string>? conditionColumns, string writeTo)
    {
        // The SDRF names the raw files; the search's design names the calibrated ones it read.
        var searched = searchRows.Select(r => Normalize(r.File)).Distinct(StringComparer.OrdinalIgnoreCase).Select(s => s + ".raw").ToList();
        string none = Path.Combine(Path.GetDirectoryName(writeTo)!, "no-deposit-sdrfs");
        // Run has checked that the file exists.
        var header = string.Concat(File.ReadLines(correctedSdrf).Take(1)).TrimStart('﻿').TrimEnd('\r').Split('\t')
            .Select(h => h.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool searchs = conditionColumns is { Count: > 0 } && conditionColumns.All(header.Contains);
        var d = Search.DesignStage.FindIsobaric(none, searched, correctedSdrf, searchs ? conditionColumns : null, kit, out var rec,
            unknownFactorIsOwnCondition: true);
        if (d is null)
            throw new UsageException($"--sdrf {correctedSdrf} gives no channel design: "
                + string.Join(" | ", rec["sdrfs_refused"]?.AsArray().SelectMany(x => x!["refusals"]!.AsArray()).Select(x => x!.GetValue<string>()) ?? []));
        d.WriteTmtDesign(writeTo);
        Search.DesignStage.MarkUnnamedChannelsEmpty(writeTo, kit);
        var corrected = ReadTmtRows(writeTo);

        string Key(TmtRow r) => $"{Normalize(r.File)}\t{r.Channel}";
        var byKey = corrected.ToDictionary(Key, StringComparer.OrdinalIgnoreCase);
        var searchKeys = searchRows.Select(Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var notCovered = searchRows.Where(s => !byKey.ContainsKey(Key(s)))
            .Select(s => $"{Path.GetFileName(s.File)} channel {s.Channel}: not in the corrected design")
            .Concat(corrected.Where(c => !searchKeys.Contains(Key(c))).Select(c => $"{Path.GetFileName(c.File)} channel {c.Channel}: not in the search's design"))
            .ToList();
        if (notCovered.Count > 0)
            throw new UsageException($"--sdrf {correctedSdrf} does not name this search's files and channels, so the stored values do not cover its design: "
                + string.Join("; ", notCovered.Take(5)) + (notCovered.Count > 5 ? $"; and {notCovered.Count - 5} more" : ""));

        var changed = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var s in searchRows)
        {
            var c = byKey[Key(s)];
            foreach (var (name, same) in new[]
                     {
                         ("Plex", string.Equals(s.Plex, c.Plex, StringComparison.Ordinal)),
                         ("Sample Name", string.Equals(s.SampleName, c.SampleName, StringComparison.Ordinal)),
                         ("Condition", string.Equals(s.Condition, c.Condition, StringComparison.Ordinal)),
                         ("Biological Replicate", s.Biorep == c.Biorep), ("Fraction", s.Fraction == c.Fraction),
                         ("Technical Replicate", s.Techrep == c.Techrep),
                         ("Sample Type", ParseType(writeTo, s.SampleType) == ParseType(writeTo, c.SampleType)),
                     })
                if (!same) changed[name] = changed.GetValueOrDefault(name) + 1;
        }
        // Study channels only: a pooled reference's `not applicable` is a reference's, and a reference is never compared anyway.
        var inSdrf = UnknownFactors(correctedSdrf, d.ConditionColumns, kit);
        var unknown = new SortedDictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, row) in byKey)
            if (inSdrf.TryGetValue(k, out var columns) && ParseType(writeTo, row.SampleType) == ChannelType.Study) unknown[k] = columns;
        return (searchRows.Select(s => byKey[Key(s)] with { File = s.File }).ToList(), changed, d.ConditionColumns.ToList(),
            searchs ? "search" : "corrected_sdrf", unknown);
    }

    /// <summary>
    /// PXR-T41: each (file, channel) of <paramref name="sdrf"/> whose value in any of <paramref name="conditionColumns"/> is
    /// unknown (<see cref="IsReserved"/>), keyed <c>file&lt;TAB&gt;channel</c> as <see cref="CorrectedDesign"/> keys rows, with
    /// those columns. Read from the SDRF's own cells, since mzLib joins a condition's values into one name. A label-free
    /// SDRF (<paramref name="kit"/> null) has no channels, and its keys are the files alone.
    /// </summary>
    internal static SortedDictionary<string, List<string>> UnknownFactors(string sdrf, IReadOnlyList<string> conditionColumns, string? kit)
    {
        var found = new SortedDictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        IsobaricMassTag? tag = null;
        if (kit is not null && (!IsobaricMassTag.TryGetIsobaricMassTag(kit, out tag) || tag is null)) return found;
        var lines = File.ReadAllLines(sdrf).Where(l => l.Length > 0).Select(l => l.TrimEnd('\r').Split('\t')).ToList();
        int Col(string name) => Array.FindIndex(lines[0], h => h.Trim().TrimStart('\uFEFF').Equals(name, StringComparison.OrdinalIgnoreCase));
        int file = Col("comment[data file]"), label = Col("comment[label]");
        var columns = conditionColumns.Select(c => (Name: c, Index: Col(c))).Where(c => c.Index >= 0).ToList();
        if (file < 0 || (tag is not null && label < 0)) return found;
        foreach (var row in lines.Skip(1))
        {
            string Cell(int i) => i < row.Length ? row[i].Trim() : "";
            var unknown = columns.Where(c => IsReserved(Cell(c.Index))).Select(c => c.Name).ToList();
            if (unknown.Count > 0) found[Normalize(Cell(file)) + (tag is null ? "" : $"\t{Channel(tag, Cell(label))}")] = unknown;
        }
        return found;
    }

    /// <summary>
    /// A label-free search's design with the groups a corrected SDRF gives its samples (G234). A search on the engine's
    /// default design puts every file in one group, so it has nothing to compare; its quantities are the same whatever the
    /// groups are called. What the quantities do depend on may not change: the files, which files are one sample, and
    /// each file's fraction and technical replicate. A sample is one (condition, biological replicate), as FlashLFQ has it.
    /// </summary>
    /// <returns>The design, under the search's file names; the columns the condition was built from; the files whose
    /// group is unknown in any of them, each with those columns; and how many files changed group.</returns>
    /// <exception cref="UsageException">The SDRF gives no design, or one the stored quantities do not cover.</exception>
    internal static (SampleExperimentalDesign Design, IReadOnlyList<string> ConditionColumns, SortedDictionary<string, List<string>> UnknownFactors, int Changed)
        CorrectedLabelFreeDesign(string correctedSdrf, SampleExperimentalDesign search)
    {
        var searched = search.FileNameSampleInfoDictionary.Select(kv => (File: kv.Key, Info: (SpectraFileInfo)kv.Value.Single())).ToList();
        // The SDRF names the raw files; the search's design names the calibrated ones it read.
        var d = SdrfLabelFreeDesign.Read(correctedSdrf, new SdrfLabelFreeDesignOptions
        {
            SearchedFiles = searched.Select(s => Normalize(s.File) + ".raw").ToList(), UnknownFactorIsOwnCondition = true,
        });
        if (!d.IsValid) throw new UsageException($"--sdrf {correctedSdrf} gives no design: {string.Join(" | ", d.Refusals)}");
        var corrected = d.Files.ToDictionary(f => Normalize(f.FullFilePathWithExtension), StringComparer.OrdinalIgnoreCase);
        var problems = searched.Where(s => !corrected.ContainsKey(Normalize(s.File))).Select(s => $"it has no row for {s.File}").ToList();
        if (problems.Count == 0)
        {
            var pairs = searched.Select(s => (s.File, Search: s.Info, Sheet: corrected[Normalize(s.File)])).ToList();
            static string Sample(SpectraFileInfo f) => $"{f.Condition} {f.BiologicalReplicate + 1}";
            problems.AddRange(pairs.GroupBy(p => Sample(p.Sheet)).Where(g => g.Select(p => Sample(p.Search)).Distinct().Count() > 1)
                .Select(g => $"sample {g.Key} joins files the search quantified as {string.Join(" and ", g.Select(p => Sample(p.Search)).Distinct())}"));
            problems.AddRange(pairs.GroupBy(p => Sample(p.Search)).Where(g => g.Select(p => Sample(p.Sheet)).Distinct().Count() > 1)
                .Select(g => $"the search's sample {g.Key} is split into {string.Join(" and ", g.Select(p => Sample(p.Sheet)).Distinct())}"));
            problems.AddRange(pairs.Where(p => (p.Search.Fraction, p.Search.TechnicalReplicate) != (p.Sheet.Fraction, p.Sheet.TechnicalReplicate))
                .Select(p => $"{p.File} is fraction {p.Search.Fraction + 1}, technical replicate {p.Search.TechnicalReplicate + 1} in the search, "
                    + $"and fraction {p.Sheet.Fraction + 1}, technical replicate {p.Sheet.TechnicalReplicate + 1} in the SDRF"));
        }
        if (problems.Count > 0)
            throw new UsageException($"--sdrf {correctedSdrf} does not describe the samples this search quantified, so its stored quantities do not cover it: "
                + string.Join("; ", problems.Take(5)) + (problems.Count > 5 ? $"; and {problems.Count - 5} more" : "") + ". It needs a new quantification");

        var design = new SampleExperimentalDesign();
        int changed = 0;
        foreach (var (file, info) in searched)
        {
            var sheet = corrected[Normalize(file)];
            if (!string.Equals(sheet.Condition, info.Condition, StringComparison.Ordinal)) changed++;
            design.Add(file, new SpectraFileInfo(file, sheet.Condition, sheet.BiologicalReplicate, info.TechnicalReplicate, info.Fraction) { IsReference = sheet.IsReference });
        }
        return (design, d.ConditionColumns, UnknownFactors(correctedSdrf, d.ConditionColumns, null), changed);
    }

    // ------------------------------------------------------------------ strata (GR-5; PXR-T40, PXR-T43)

    /// <summary>
    /// GR-5's default strata (QuantProject 221, PXR-T40; 227, PXR-T43): what a sample is. Each is read from
    /// <c>characteristics[name]</c>, else <c>factor value[name]</c>, and is a stratum only where its known values differ among
    /// the samples analysed. <c>preparation</c> and <c>fraction type</c> are GR-5's own names; <c>subcellular fraction</c> and
    /// <c>cellular component</c> are its fraction type as our SDRFs write it (PXD025618, PXD014929).
    /// </summary>
    internal static readonly IReadOnlyList<string> DefaultStrata = ["organism part", "cell type", "preparation", "fraction type", "subcellular fraction", "cellular component"];

    /// <summary>The question's name for an isobaric sample's plex as its stratum (PXD059562: the same rats in several plexes).</summary>
    public const string PlexStratum = "plex";

    /// <summary>The <c>StratumSource</c> of strata the question names (<c>[exceptions]</c> <c>strata</c>).</summary>
    internal const string CuratedMarking = "curated_marking";

    /// <summary>One analysed sample's place in the SDRF: its id, a file it is in, and (isobaric) its channel and plex.</summary>
    internal readonly record struct SampleKey(string SampleId, string File, string? Channel = null, string? Plex = null);

    /// <summary>The <c>group_order.source</c> of a deposit whose question names no order: which group is over which says
    /// nothing but how their names are spelled.</summary>
    public const string AlphabeticalDirection = "alphabetical";

    /// <summary>
    /// G163: every pair of the deposit's <paramref name="groups"/>, each group over every group after it in the question's
    /// <paramref name="order"/> (oldest first, a control last, says aging's). A name with no group here (its samples were left
    /// out) is passed over. A group the order does not name is refused: nothing says which side of a comparison it belongs on.
    /// </summary>
    internal static IReadOnlyList<DifferentialContrastRequest> OrderedContrasts(IReadOnlyList<string> order, IReadOnlyList<string> groups)
    {
        if (groups.Except(order, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList() is { Count: > 0 } unnamed)
            throw new StageRefusal("group_order_refused", $"the question's group order does not name {string.Join(", ", unnamed.Select(u => $"'{u}'"))}; "
                + $"this deposit's groups are {string.Join(", ", groups.Select(g => $"'{g}'"))}, and the order names {string.Join(", ", order.Select(o => $"'{o}'"))}");
        var present = order.Where(o => groups.Contains(o, StringComparer.Ordinal)).ToList();
        return present.SelectMany((over, i) => present.Skip(i + 1).Select(under => DifferentialContrastRequest.Between(AnalysisSample.ConditionFactor, over, under))).ToList();
    }

    /// <summary>
    /// The groups an earlier run of the stage compared, from its <c>provenance.json</c>: <c>validate</c> checks a question's
    /// order against them. Null when there is no record, or it found nothing to group.
    /// </summary>
    internal static IReadOnlyList<string>? GroupsOf(string stageDir)
    {
        string file = Path.Combine(stageDir, "provenance.json");
        if (!File.Exists(file) || JsonNode.Parse(File.ReadAllText(file)) is not JsonObject p) return null;
        // Before group_order was written: the design's conditions, or those left once the strata were taken out of them.
        var names = p["group_order"]?["groups"] ?? p["strata"]?["conditions"] ?? p["design"]?["conditions"];
        return names is JsonArray a ? a.Select(x => x!.GetValue<string>()).Where(x => !IsReserved(x)).ToList() : null;
    }

    /// <summary>What <see cref="PlanStrata"/> decided.</summary>
    /// <param name="Strata">The strata in effect: each name, the SDRF column read (or <see cref="PlexStratum"/>) and its levels.</param>
    /// <param name="Constant">Strata of the list present in the SDRF with fewer than two known values: they change nothing.</param>
    /// <param name="BySample">Each kept sample's value of each stratum in effect.</param>
    /// <param name="Unknown">Each sample left out, with the strata its SDRF rows leave unknown where other samples have a value.</param>
    /// <param name="ConditionColumnsRemoved">The condition columns that are strata, so are no longer part of the condition.</param>
    /// <param name="Conditions">Each kept sample's condition without those columns; empty when none was removed.</param>
    internal sealed record StrataPlan(string Source, IReadOnlyList<(string Name, string Column, int Levels)> Strata, IReadOnlyList<string> Constant,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> BySample, IReadOnlyDictionary<string, IReadOnlyList<string>> Unknown,
        IReadOnlyList<string> ConditionColumnsRemoved, IReadOnlyDictionary<string, string> Conditions);

    /// <summary>A column's name inside its brackets (<c>characteristics[organism part]</c> is <c>organism part</c>).</summary>
    internal static string BareName(string column) =>
        column.IndexOf('[') is int open and >= 0 && column.LastIndexOf(']') is int close && close > open ? column[(open + 1)..close].Trim() : column.Trim();

    /// <summary>
    /// The strata of one analysis (GR-5). <paramref name="marked"/> is the question's list (<see cref="CuratedMarking"/>),
    /// which replaces <see cref="DefaultStrata"/>; empty means no strata. Each sample's value is read from its rows of
    /// <paramref name="sdrf"/>, joined by file (and, isobaric, channel) as its individuals are. A sample whose value of a
    /// stratum in effect is unknown is left out (QuantProject 227: it does not become a stratum of its own). A stratum is
    /// never part of the condition: a condition column that is one is removed, and each kept sample's condition is rebuilt
    /// from the others, as mzLib joins them, after checking that all of them give the condition the search wrote.
    /// </summary>
    /// <exception cref="StageRefusal">A stratum the question names that the search cannot give, a sample with two values of one
    /// stratum, a condition the SDRF does not rebuild, or a condition made of strata alone.</exception>
    internal static StrataPlan PlanStrata(string? sdrf, IReadOnlyList<SampleKey> keys, IsobaricMassTag? tag, IReadOnlyList<string>? marked,
        IReadOnlyList<string> conditionColumns, IReadOnlyDictionary<string, string> conditionOf)
    {
        var lines = sdrf is not null && File.Exists(sdrf)
            ? File.ReadAllLines(sdrf).Where(l => l.Length > 0).Select(l => l.TrimEnd('\r').Split('\t')).ToList()
            : [];
        var header = lines.Count > 0 ? lines[0].Select(h => h.Trim().TrimStart('﻿')).ToArray() : [];
        string? Find(string column) => header.FirstOrDefault(h => h.Equals(column, StringComparison.OrdinalIgnoreCase));

        var wanted = new List<(string Name, string Column)>();
        if (marked is null)
        {
            foreach (string name in DefaultStrata)
                if ((Find($"characteristics[{name}]") ?? Find($"factor value[{name}]")) is { } column) wanted.Add((name, column));
        }
        else
            foreach (string m in marked)
            {
                if (m.Equals(PlexStratum, StringComparison.OrdinalIgnoreCase))
                {
                    if (tag is null) throw new StageRefusal("strata_refused", "the question makes the plex a stratum, but this search is label-free: it has no plex");
                    wanted.Add((PlexStratum, PlexStratum));
                }
                else if (Find(m) is { } column) wanted.Add((BareName(column), column));
                else throw new StageRefusal("strata_refused", lines.Count == 0
                    ? $"the question makes {m} a stratum, but the search wrote no SDRF to read it from"
                    : $"the question makes {m} a stratum, but {Path.GetFileName(sdrf)} has no such column");
            }

        // Every known value each sample's rows give each column read: the strata's and the condition's.
        var read = wanted.Where(w => w.Column != PlexStratum).Select(w => w.Column).Concat(conditionColumns).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var ids = keys.Select(k => k.SampleId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var cells = ids.ToDictionary(id => id, _ => read.ToDictionary(c => c, _ => new SortedSet<string>(StringComparer.Ordinal), StringComparer.OrdinalIgnoreCase), StringComparer.Ordinal);
        if (lines.Count > 0 && read.Count > 0)
        {
            int Col(string name) => Array.FindIndex(header, h => h.Equals(name, StringComparison.OrdinalIgnoreCase));
            int searched = Col("comment[searched data file]"), file = searched >= 0 ? searched : Col("comment[data file]"), label = Col("comment[label]");
            if (file < 0 || (tag is not null && label < 0))
                throw new InvalidDataException($"{sdrf} names no data file{(tag is not null ? " or label" : "")} to join its samples by");
            var at = read.Select(c => (Column: c, Index: Col(c))).ToList();
            var rowsByKey = new Dictionary<string, List<string[]>>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in lines.Skip(1))
            {
                string Cell(int i) => i < row.Length ? row[i].Trim() : "";
                string key = Normalize(Cell(file)) + (tag is not null ? "\t" + Channel(tag, Cell(label)) : "");
                if (!rowsByKey.TryGetValue(key, out var list)) rowsByKey[key] = list = [];
                list.Add(row);
            }
            foreach (var k in keys)
                foreach (var row in rowsByKey.GetValueOrDefault(Normalize(k.File) + (tag is not null ? "\t" + k.Channel : "")) ?? [])
                    foreach (var (column, index) in at)
                        if (index >= 0 && index < row.Length && !IsReserved(row[index])) cells[k.SampleId][column].Add(row[index].Trim());
        }

        var strata = new List<(string Name, string Column, int Levels)>();
        var constant = new List<string>();
        var values = new Dictionary<string, Dictionary<string, string?>>(StringComparer.Ordinal);
        foreach (var (name, column) in wanted)
        {
            var bySample = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (string id in ids)
            {
                var found = column == PlexStratum
                    ? keys.Where(k => k.SampleId == id).Select(k => k.Plex).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList()
                    : cells[id][column].ToList();
                if (found.Count > 1)
                    throw new StageRefusal("stratum_conflict", $"sample {id} is {name} {string.Join(" and ", found)} in different runs; every run of one sample must give one");
                bySample[id] = found.Count == 1 ? found[0] : null;
            }
            int levels = bySample.Values.OfType<string>().Distinct(StringComparer.Ordinal).Count();
            if (levels < 2) { constant.Add(name); continue; }
            strata.Add((name, column, levels));
            values[name] = bySample;
        }

        var unknown = new SortedDictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (string id in ids)
            if (strata.Where(s => values[s.Name][id] is null).Select(s => s.Name).ToList() is { Count: > 0 } names) unknown[id] = names;
        var kept = ids.Where(id => !unknown.ContainsKey(id)).ToList();
        var bySampleStrata = kept.ToDictionary(id => id,
            id => (IReadOnlyDictionary<string, string>)strata.ToDictionary(s => s.Name, s => values[s.Name][id]!, StringComparer.Ordinal), StringComparer.Ordinal);

        var removed = conditionColumns.Where(c => strata.Any(s => s.Name.Equals(BareName(c), StringComparison.OrdinalIgnoreCase))).ToList();
        var conditions = new Dictionary<string, string>(StringComparer.Ordinal);
        if (removed.Count > 0)
        {
            var left = conditionColumns.Except(removed, StringComparer.Ordinal).ToList();
            if (left.Count == 0)
                throw new StageRefusal("one_condition", $"every condition column ({string.Join(", ", conditionColumns)}) is a stratum, so nothing is left to compare within one");
            foreach (string id in kept)
            {
                string Value(string column) => cells[id][column] is { Count: 1 } one ? one.Min!
                    : throw new StageRefusal("strata_condition_mismatch", $"sample {id} has {cells[id][column].Count} known values of {column} in the SDRF, so its condition cannot be rebuilt without {string.Join(", ", removed)}");
                string whole = string.Join("_", conditionColumns.Select(Value));
                if (!string.Equals(whole, conditionOf.GetValueOrDefault(id), StringComparison.Ordinal))
                    throw new StageRefusal("strata_condition_mismatch", $"sample {id}'s condition is {conditionOf.GetValueOrDefault(id)}, but its SDRF rows give {whole}: its condition cannot be rebuilt without {string.Join(", ", removed)}");
                conditions[id] = string.Join("_", left.Select(Value));
            }
        }
        return new StrataPlan(marked is null ? "default_list" : CuratedMarking, strata, constant, bySampleStrata, unknown, removed, conditions);
    }

    /// <summary>The kit's channel an SDRF label names, as mzLib reads it (TMT10's <c>TMT131</c> is <c>131N</c>).</summary>
    private static string Channel(IsobaricMassTag tag, string label) =>
        SdrfIsobaricLabels.TryGetChannel(tag.TagType, label, out string? channel) && channel is not null ? channel : label;

    /// <summary>A table's file cell without its folder, whichever separator it was written with (CI runs on Linux).</summary>
    internal static string FileName(string cell) => cell.Replace('\\', '/').Split('/')[^1];

    /// <summary>What the verb prints and the batch records: the stage's provenance without its inputs and per-row detail.</summary>
    public static JsonObject Summary(JsonObject record, string outDir) => new()
    {
        ["out_dir"] = Path.GetFullPath(outDir),
        ["provenance"] = Path.GetFullPath(Path.Combine(outDir, "provenance.json")),
        ["quant_style"] = record["quant_style"]?.DeepClone(),
        ["analysed"] = record["analysed"]?.DeepClone(),
        ["analyses"] = new JsonArray(record["analyses"]!.AsArray().Select(a => (JsonNode?)new JsonObject
        {
            ["name"] = a!["name"]?.DeepClone(), ["rows"] = a["rows"]?.DeepClone(), ["contrasts"] = a["contrasts"]?.DeepClone(),
            ["by_status"] = a["by_status"]?.DeepClone(), ["analysis_id"] = a["analysis_id"]?.DeepClone(),
        }).ToArray()),
        // Each finding's kind and detail; its per-row list (psms_without_full_sequence) stays in the provenance.
        ["findings"] = new JsonArray(record["findings"]!.AsArray().Select(f => (JsonNode?)new JsonObject
        {
            ["kind"] = f!["kind"]!.DeepClone(), ["detail"] = f["detail"]!.DeepClone(),
        }).ToArray()),
        ["samples_left_out"] = record["samples_left_out"]!.AsArray().Count,
        ["group_order"] = record["group_order"]?["source"]?.DeepClone(),
        ["lost_transfer_files"] = new JsonArray(record["lost_transfer_files"]!.AsArray().Select(f => (JsonNode?)f!["file"]!.GetValue<string>()).ToArray()),
    };

    /// <summary>A file's name without folder, extension or MetaMorpheus's <c>-calib</c> / <c>-averaged</c> suffixes.</summary>
    internal static string Normalize(string file)
    {
        string stem = Path.GetFileNameWithoutExtension(FileName(file));
        foreach (string suffix in new[] { "-averaged", "-calib" })
            if (stem.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) stem = stem[..^suffix.Length];
        return stem;
    }

    // ------------------------------------------------------------------ the search's tables

    /// <summary>One row of a <c>TmtDesign.txt</c>.</summary>
    internal sealed record TmtRow(string File, string Plex, string SampleName, string Channel, string Condition, int Biorep,
        int Fraction, int Techrep, string SampleType);

    /// <summary>Reads a <c>TmtDesign.txt</c> by its header (<c>Sample Type</c> optional, as MetaMorpheus reads it).</summary>
    internal static List<TmtRow> ReadTmtRows(string path)
    {
        var header = Search.Tsv.Header(path);
        foreach (string c in new[] { "File", "Plex", "Sample Name", "TMT Channel", "Condition", "Biological Replicate", "Fraction", "Technical Replicate" })
            if (!header.Contains(c)) throw new InvalidDataException($"{path} has no '{c}' column");
        return Search.Tsv.Read(path).Select(r => new TmtRow(r["File"], r["Plex"], r["Sample Name"], r["TMT Channel"], r["Condition"],
            Int(path, r["Biological Replicate"]), Int(path, r["Fraction"]), Int(path, r["Technical Replicate"]),
            r.GetValueOrDefault("Sample Type") ?? "")).ToList();
    }

    /// <summary>A TMT sample type as MetaMorpheus 1.1.15 reads it (<c>TmtExperimentalDesign.TryParseSampleType</c>).</summary>
    internal enum ChannelType { Study, Reference, Empty }

    internal static ChannelType ParseType(string path, string value) => value.Trim().ToLowerInvariant() switch
    {
        "" or "study sample" or "studysample" or "sample" or "carrier" or "carrier channel" => ChannelType.Study,
        "reference" or "reference channel" or "pooled" or "bridge" or "bridge channel" => ChannelType.Reference,
        "empty" or "unused" => ChannelType.Empty,
        _ => throw new InvalidDataException($"{path}: '{value}' is not a Sample Type MetaMorpheus reads"),
    };

    /// <summary>
    /// The isobaric design MetaMorpheus 1.1.15 builds from these rows (<c>TmtExperimentalDesign.ToMzLibDesign</c>): every
    /// channel of the kit in the kit's order, which is the order of a match's reporter intensities; plexes numbered by their
    /// names in order; a reference or bridge channel a reference; an empty one, or one not annotated, unused.
    /// <paramref name="leaveOut"/> channels become unused too.
    /// </summary>
    internal static SampleExperimentalDesign IsobaricDesign(string path, IReadOnlyList<TmtRow> rows, IsobaricMassTag tag,
        IReadOnlySet<(string File, string Channel)> leaveOut)
    {
        var plexIds = rows.Select(r => r.Plex).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)
            .Select((p, i) => (p, i + 1)).ToDictionary(x => x.p, x => x.Item2, StringComparer.OrdinalIgnoreCase);
        var design = new SampleExperimentalDesign();
        foreach (var file in rows.GroupBy(r => FileName(r.File), StringComparer.OrdinalIgnoreCase))
        {
            var byChannel = new Dictionary<string, TmtRow>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in file)
                if (!byChannel.TryAdd(r.Channel, r)) throw new InvalidDataException($"{path}: {file.Key} names channel {r.Channel} twice");
            if (byChannel.Keys.FirstOrDefault(c => !tag.ChannelLabels.Contains(c, StringComparer.OrdinalIgnoreCase)) is { } unknown)
                throw new InvalidDataException($"{path}: {file.Key} names channel {unknown}, which the kit {tag.TagType} has not");
            var first = file.First();
            var samples = new ISampleInfo[tag.ChannelLabels.Count];
            for (int i = 0; i < samples.Length; i++)
            {
                string label = tag.ChannelLabels[i];
                byChannel.TryGetValue(label, out var a);
                var type = a is null ? ChannelType.Empty : ParseType(path, a.SampleType);
                bool unused = a is null || type == ChannelType.Empty || leaveOut.Contains((file.Key, label));
                samples[i] = new IsobaricQuantSampleInfo(file.Key, unused ? "" : a!.Condition, a?.Biorep ?? 0, first.Techrep, first.Fraction,
                    plexIds[first.Plex], label, tag.ReporterIonMzs[i], !unused && type == ChannelType.Reference)
                { SampleName = unused || string.IsNullOrWhiteSpace(a!.SampleName) ? null : a.SampleName };
            }
            design.Add(file.Key, samples);
        }
        return design;
    }

    /// <summary>
    /// A label-free <c>ExperimentalDesign.tsv</c> as MetaMorpheus reads it (1-based replicates and fractions, stored 0-based),
    /// with mzLib's optional <c>Sample Type</c> column marking a pooled reference file.
    /// </summary>
    internal static SampleExperimentalDesign LabelFreeDesign(string path)
    {
        var header = Search.Tsv.Header(path);
        foreach (string c in new[] { "FileName", "Condition", "Biorep", "Fraction", "Techrep" })
            if (!header.Contains(c)) throw new InvalidDataException($"{path} has no '{c}' column");
        var design = new SampleExperimentalDesign();
        foreach (var r in Search.Tsv.Read(path))
        {
            string type = (r.GetValueOrDefault(SdrfLabelFreeDesign.ExperimentalDesignSampleTypeColumn) ?? "").Trim();
            var info = new SpectraFileInfo(r["FileName"], r["Condition"], Int(path, r["Biorep"]) - 1, Int(path, r["Techrep"]) - 1, Int(path, r["Fraction"]) - 1)
            {
                IsReference = type.Equals("reference", StringComparison.OrdinalIgnoreCase) || type.Equals("pooled", StringComparison.OrdinalIgnoreCase),
            };
            try { design.Add(r["FileName"], info); }
            catch (ArgumentException e) { throw new InvalidDataException($"{path}: {e.Message}", e); }
        }
        return design;
    }

    /// <summary>Whether the search ran match-between-runs: its task's settings, else whether any value was transferred.</summary>
    internal static bool MatchBetweenRunsOn(string task, QuantifiedPeptideFile peptides)
    {
        string settings = Path.Combine(Path.GetDirectoryName(task)!, "Task Settings", Path.GetFileName(task) + "config.toml");
        if (File.Exists(settings) && Regex.Match(File.ReadAllText(settings), @"(?m)^\s*MatchBetweenRuns\s*=\s*(true|false)\s*$") is { Success: true } m)
            return m.Groups[1].Value == "true";
        return peptides.Results.Any(p => p.Samples.Values.Any(s => s.DetectionType == "MBR"));
    }

    /// <summary>
    /// The files that lost every transfer (155, PXR-T19): match-between-runs was on, the file has no value of detection type
    /// MBR in the peptide table, and another file of the search has at least one. Each with its MBR peaks in
    /// <c>AllQuantifiedPeaks.tsv</c> and the smallest PIP q-value among them.
    /// </summary>
    internal static JsonArray LostTransfers(QuantifiedPeptideFile peptides, string? peaks)
    {
        var transfers = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var row in peptides.Results)
            foreach (var (label, s) in row.Samples)
                transfers[label] = transfers.GetValueOrDefault(label) + (s.DetectionType == "MBR" && s.Intensity > 0 ? 1 : 0);
        var lost = new JsonArray();
        if (!transfers.Values.Any(n => n > 0)) return lost;
        var none = transfers.Where(kv => kv.Value == 0).Select(kv => kv.Key).ToList();
        if (none.Count == 0) return lost;
        var mbrPeaks = none.ToDictionary(f => f, _ => (Peaks: 0, MinQ: double.NaN), StringComparer.Ordinal);
        if (peaks is not null && File.Exists(peaks))
            foreach (var r in Search.Tsv.Read(peaks))
            {
                if (r.GetValueOrDefault("Peak Detection Type") != "MBR") continue;
                // FlashLFQ writes the label the peptide table's columns carry; a name with an extension is taken without it.
                string file = r.GetValueOrDefault("File Name") ?? "";
                if (!mbrPeaks.ContainsKey(file)) file = Path.GetFileNameWithoutExtension(FileName(file));
                if (!mbrPeaks.TryGetValue(file, out var c)) continue;
                double q = Search.Tsv.Number(r.GetValueOrDefault("PIP Q-Value"));
                mbrPeaks[file] = (c.Peaks + 1, double.IsFinite(q) && !(q >= c.MinQ) ? q : c.MinQ);
            }
        foreach (string f in none)
            lost.Add(new JsonObject
            {
                ["file"] = f, ["mbr_peaks"] = mbrPeaks[f].Peaks,
                ["min_pip_q_value"] = double.IsFinite(mbrPeaks[f].MinQ) ? mbrPeaks[f].MinQ : null,
            });
        return lost;
    }

    private static int Int(string path, string s) =>
        int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i) ? i : throw new InvalidDataException($"{path}: '{s}' is not a whole number");

    private static string Now() => DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    /// <summary>The SDRF MetaMorpheus writes of its search.</summary>
    private const string WrittenSdrfFileName = "experiment.sdrf.tsv";

    /// <summary>
    /// The SDRF the search's design was read from, as its provenance records it (<c>experimental_design.sdrf</c>, with its
    /// sha256), or null when it records none or wrote no design from it (one it refused). MetaMorpheus writes no SDRF of its own for a TMT search whose SDRF leaves out the
    /// kit's unused channels, and the samples' individuals would be lost with it: repeated samples of one person would be
    /// fitted as independent people. A run folder moved since is looked in at its own <c>design</c> folder.
    /// </summary>
    /// <exception cref="InvalidDataException">The recorded SDRF is gone, or is not the file the search read.</exception>
    private static string? DesignSdrf(string searchDir, JsonObject searchProv)
    {
        if (searchProv["experimental_design"] is not JsonObject design || (bool?)design["written"] != true || (string?)design["sdrf"] is not { } recorded) return null;
        string sdrf = File.Exists(recorded) ? recorded : Path.Combine(searchDir, "design", recorded.Split('/', '\\')[^1]);
        if (!File.Exists(sdrf)) throw new InvalidDataException($"{searchDir}: the search wrote no SDRF, and the one its design was read from, {recorded}, does not exist");
        if ((string?)design["sdrf_sha256"] != RunRecord.Entry(sdrf).Sha256)
            throw new InvalidDataException($"{sdrf} is not the SDRF the search's design was read from: its sha256 is not the recorded {design["sdrf_sha256"]}");
        return sdrf;
    }

    /// <summary>A search the stage cannot analyse: recorded as a finding, never a failure.</summary>
    internal sealed class StageRefusal(string kind, string message) : Exception(message)
    {
        public string Kind { get; } = kind;
    }

    /// <summary>One run of the stage over one search folder.</summary>
    private sealed class StageRun(string searchDir, string task, JsonObject searchProv, string outDir, int maxThreads, IReadOnlyList<string>? markedStrata,
        IReadOnlyList<string>? groupOrder)
    {
        /// <summary>The columns the search built each sample's condition from (the corrected SDRF's, when it gives its own).</summary>
        private IReadOnlyList<string> _conditionColumns = searchProv["experimental_design"]?["condition_columns"] is JsonArray a
            ? a.Select(x => x!.GetValue<string>()).ToList() : [];
        private StrataPlan? _strata;
        public JsonObject StrataRecord { get; private set; } = new() { ["source"] = null };
        /// <summary>Which group is over which, and who said so: the question's order, or the alphabet.</summary>
        public JsonObject GroupOrderRecord { get; private set; } = new() { ["source"] = null };
        private IReadOnlyList<DifferentialContrastRequest>? _contrasts;
        public JsonArray Analyses { get; } = new();
        public JsonArray Findings { get; } = new();
        public JsonArray LeftOut { get; } = new();
        public JsonArray LostTransfers { get; private set; } = new();
        public JsonObject? Design { get; private set; }
        public JsonObject? Corrected { get; private set; }
        public JsonObject IndividualsRecord { get; private set; } = new() { ["source"] = null };
        public bool? MatchBetweenRuns { get; private set; }
        private bool _individualsUsed;
        private (string Role, string Path)? _samplesSdrf;
        /// <summary>The SDRF the individuals and strata are read from, and its role: a corrected one (<see cref="Isobaric"/> sets
        /// it), else the one the search wrote, else the one it was given (<see cref="DesignSdrf"/>).</summary>
        private (string Role, string Path) SamplesSdrf => _samplesSdrf ??=
            File.Exists(Path.Combine(task, WrittenSdrfFileName)) || DesignSdrf(searchDir, searchProv) is not { } given
                ? ("written_sdrf", Path.Combine(task, WrittenSdrfFileName)) : ("design_sdrf", given);
        public Dictionary<string, FileEntry> Inputs { get; } = new(StringComparer.Ordinal);

        /// <summary>A corrected label-free SDRF's files with an unknown factor in a condition column (PXR-T41); never compared.</summary>
        private SortedDictionary<string, List<string>> _unknownFactors = new(StringComparer.OrdinalIgnoreCase);

        private static int Groups(SampleExperimentalDesign design) =>
            design.FileNameSampleInfoDictionary.Values.SelectMany(s => s).Select(s => s.Condition).Distinct(StringComparer.Ordinal).Count();

        private static int Plexes(IEnumerable<TmtRow> rows) => rows.Select(r => r.Plex).Distinct(StringComparer.OrdinalIgnoreCase).Count();

        private static readonly DesignSpec Spec = new() { Factors = new[] { new FactorSpec(AnalysisSample.ConditionFactor) } };

        public FileEntry Input(string path)
        {
            path = Path.GetFullPath(path);
            if (!Inputs.TryGetValue(path, out var e)) Inputs[path] = e = RunRecord.Entry(path);
            return e;
        }

        private DifferentialInput Role(string role, string path) => new(role, Path.GetFileName(path), Input(path).Sha256);

        public void LabelFree(string? correctedSdrf)
        {
            string designFile = Path.Combine(task, "ExperimentalDesign.tsv"), peptidesFile = Path.Combine(task, "AllQuantifiedPeptides.tsv"),
                groupsFile = Path.Combine(task, "AllQuantifiedProteinGroups.tsv"), peaks = Path.Combine(task, "AllQuantifiedPeaks.tsv");
            var missing = new[] { designFile, peptidesFile, groupsFile }.Where(f => !File.Exists(f)).Select(Path.GetFileName).ToList();
            if (missing.Count > 0) throw new StageRefusal("no_quantification", $"the search wrote no label-free quantification table ({string.Join(", ", missing)})");

            var design = LabelFreeDesign(designFile);
            if (correctedSdrf is not null)
            {
                int groups0 = Groups(design);
                (design, _conditionColumns, _unknownFactors, int changed) = CorrectedLabelFreeDesign(correctedSdrf, design);
                // The corrected SDRF is the design analysed, so it names the individuals and strata too.
                _samplesSdrf = ("corrected_sdrf", Path.GetFullPath(correctedSdrf));
                Corrected = new JsonObject
                {
                    ["sdrf"] = Path.GetFullPath(correctedSdrf), ["sdrf_sha256"] = Input(correctedSdrf).Sha256,
                    ["changed"] = new JsonObject { ["Condition"] = changed },
                    ["groups"] = new JsonObject { ["search"] = groups0, ["corrected"] = Groups(design) },
                    ["condition_columns"] = new JsonArray(_conditionColumns.Select(c => (JsonNode?)c).ToArray()),
                    ["condition_columns_from"] = "corrected_sdrf",
                    ["unknown_factor_files"] = _unknownFactors.Count,
                };
            }
            var entries = design.FileNameSampleInfoDictionary.Values.SelectMany(s => s).ToList();
            var samples = Samples(design, entries, designFile, tag: null);
            var peptides = new QuantifiedPeptideFile(peptidesFile);
            IReadOnlyList<ProteinGroupInfo> groups;
            try
            {
                _ = peptides.Results;
                groups = FlashLfqObservations.ReadProteinGroups(new ProteinGroupFromTsvFile(groupsFile));
            }
            catch (Exception e) when (e is not OperationCanceledException and not StageRefusal)
            {
                throw new InvalidDataException($"{task}: the quantification tables cannot be read: {e.Message}", e);
            }
            MatchBetweenRuns = MatchBetweenRunsOn(task, peptides);
            if (MatchBetweenRuns == true) LostTransfers = DifferentialStage.LostTransfers(peptides, peaks);

            var runs = ObservationRun.FromExperimentalDesign(design);
            var inputs = new List<DifferentialInput>
            {
                Role("experimental_design", designFile), Role("peptide_quant", peptidesFile), Role("protein_group_quant", groupsFile),
            };
            if (correctedSdrf is not null || _individualsUsed) inputs.Add(Role(SamplesSdrf.Role, SamplesSdrf.Path));
            if (Corrected is not null && MatchBetweenRuns == true)
                Findings.Add(new JsonObject
                {
                    ["kind"] = "transfers_scored_in_one_group",
                    ["detail"] = "the groups come from a corrected SDRF, and the search did not know them: FlashLFQ scored each transfer between "
                        + "two groups as it scores one within a group, so mbr_kept may hold other transfers than a search with these groups; msms_only is not affected",
                });
            foreach (var basis in MatchBetweenRuns == true ? new[] { QuantBasis.MsmsOnly, QuantBasis.MbrKept } : new[] { QuantBasis.MsmsOnly })
            {
                ObservationTable table;
                try
                {
                    table = FlashLfqObservations.FromPeptideTable(peptides, runs, groups, basis).ForSamples(samples.Select(s => s.SampleId));
                }
                catch (ArgumentException e)
                {
                    throw new InvalidDataException($"{peptidesFile} does not fit {Path.GetFileName(designFile)}: {e.Message}", e);
                }
                Analyse(basis.ToMachineName(), new DifferentialRequest { Table = table, Samples = samples, Spec = Spec, Contrasts = _contrasts, Inputs = inputs, StratumSource = StratumSource });
            }
        }

        public void Isobaric(string? correctedSdrf)
        {
            string designFile = Path.Combine(task, "TmtDesign.txt"), raw = Path.Combine(task, "RawQuantification.tsv"),
                psmsFile = Path.Combine(task, "AllPSMs.psmtsv"), groupsFile = Path.Combine(task, "AllProteinGroups.tsv");
            var missing = new[] { raw, psmsFile, groupsFile }.Where(f => !File.Exists(f)).Select(Path.GetFileName).ToList();
            if (missing.Count > 0) throw new StageRefusal("no_quantification", $"the search wrote no isobaric quantification table ({string.Join(", ", missing)})");
            string kit = (searchProv["isobaric"]?["kit"] ?? searchProv["experimental_design"]?["kit"])?.GetValue<string>()
                         ?? throw new InvalidDataException($"{searchDir}: the search's provenance names no isobaric kit");
            if (!IsobaricMassTag.TryGetIsobaricMassTag(kit, out var tag) || tag is null)
                throw new InvalidDataException($"{searchDir}: the kit {kit} is not one mzLib defines");

            var rows = ReadTmtRows(designFile);
            var inputs = new List<DifferentialInput> { Role("isobaric_design", designFile) };
            SortedDictionary<string, List<string>> unknownFactors = new(StringComparer.OrdinalIgnoreCase);
            if (correctedSdrf is not null)
            {
                string written = Path.Combine(outDir, CorrectedDesignFileName);
                // The engine's default design puts every channel in one group: its column says nothing of the deposit, so a
                // corrected SDRF of a default-designed search builds its condition from its own factors (AGING-D19).
                var columns = searchProv["experimental_design"]?["source"]?.GetValue<string>() == Search.DesignStage.DefaultSource ? null
                    : searchProv["experimental_design"]?["condition_columns"]?.AsArray().Select(x => x!.GetValue<string>()).ToList();
                int searchPlexes = Plexes(rows);
                (rows, var changed, var conditionColumns, string conditionSource, unknownFactors) = CorrectedDesign(correctedSdrf, rows, kit, columns, written);
                _conditionColumns = conditionColumns;
                // The corrected SDRF is the design analysed, so it names the individuals too (210: Keele's 20 mice, each in
                // every tissue's plex).
                _samplesSdrf = ("corrected_sdrf", Path.GetFullPath(correctedSdrf));
                Corrected = new JsonObject
                {
                    ["sdrf"] = Path.GetFullPath(correctedSdrf), ["sdrf_sha256"] = Input(correctedSdrf).Sha256,
                    ["design"] = written, ["design_sha256"] = RunRecord.Entry(written).Sha256,
                    ["references"] = new JsonArray(rows.Where(r => ParseType(written, r.SampleType) == ChannelType.Reference)
                        .Select(r => (JsonNode?)$"{Normalize(r.File)} {r.Channel}").ToArray()),
                    // 210: which columns the correction changed, in how many (file, channel)s, and the plexes before and after.
                    ["changed"] = new JsonObject(changed.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value))),
                    ["plexes"] = new JsonObject { ["search"] = searchPlexes, ["corrected"] = Plexes(rows) },
                    // The columns the condition was built from: the search's, or the corrected SDRF's own when it lacks them.
                    ["condition_columns"] = new JsonArray(conditionColumns.Select(c => (JsonNode?)c).ToArray()),
                    ["condition_columns_from"] = conditionSource,
                    // PXR-T41: study channels whose condition factor the SDRF does not know; left out of every comparison below.
                    ["unknown_factor_channels"] = unknownFactors.Count,
                };
                inputs.Add(Role("corrected_sdrf", correctedSdrf));
            }

            // `not available` channels: unused, so they hold no sample (155 step 4, until mzLib's follow-up). PXR-T41: so is a
            // channel the corrected SDRF gives an unknown factor in any condition column (its condition is a name of its own).
            var leaveOut = new HashSet<(string, string)>();
            var full = IsobaricDesign(designFile, rows, tag, leaveOut);
            var all = full.FileNameSampleInfoDictionary.Values.SelectMany(s => s).OfType<IsobaricQuantSampleInfo>().ToList();
            List<string>? Unknown(IsobaricQuantSampleInfo c) => unknownFactors.GetValueOrDefault($"{Normalize(c.FullFilePathWithExtension)}	{c.ChannelLabel}");
            var dropped = all.Where(c => !string.IsNullOrWhiteSpace(c.Condition) && (IsReserved(c.Condition) || Unknown(c) is not null) && !c.IsReferenceChannel).ToList();
            foreach (var c in dropped) leaveOut.Add((c.FullFilePathWithExtension, c.ChannelLabel));
            foreach (var g in dropped.GroupBy(AnalysisSample.IdFor, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var entry = new JsonObject
                {
                    ["sample"] = g.Key, ["condition"] = g.First().Condition,
                    ["channels"] = new JsonArray(g.Select(c => (JsonNode?)$"{Normalize(c.FullFilePathWithExtension)} {c.ChannelLabel}").ToArray()),
                };
                var columns = g.SelectMany(c => Unknown(c) ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
                if (columns.Count > 0) entry["unknown_factors"] = new JsonArray(columns.Select(x => (JsonNode?)x).ToArray());
                LeftOut.Add(entry);
            }
            // GR-5: the strata of the study channels still in; a channel whose stratum is unknown holds no sample either.
            var study = all.Where(c => !string.IsNullOrWhiteSpace(c.Condition) && !c.IsReferenceChannel && !leaveOut.Contains((c.FullFilePathWithExtension, c.ChannelLabel))).ToList();
            var plan = Plan(study.Select(c => new SampleKey(AnalysisSample.IdFor(c), c.FullFilePathWithExtension, c.ChannelLabel, Convert.ToString(c.PlexId, CultureInfo.InvariantCulture))).ToList(),
                tag, study.GroupBy(AnalysisSample.IdFor, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Condition, StringComparer.Ordinal));
            foreach (var g in study.Where(c => plan.Unknown.ContainsKey(AnalysisSample.IdFor(c))).GroupBy(AnalysisSample.IdFor, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                foreach (var c in g) leaveOut.Add((c.FullFilePathWithExtension, c.ChannelLabel));
                LeftOut.Add(new JsonObject
                {
                    ["sample"] = g.Key, ["condition"] = g.First().Condition,
                    ["channels"] = new JsonArray(g.Select(c => (JsonNode?)$"{Normalize(c.FullFilePathWithExtension)} {c.ChannelLabel}").ToArray()),
                    ["unknown_strata"] = new JsonArray(plan.Unknown[g.Key].Select(x => (JsonNode?)x).ToArray()),
                });
            }
            var design = leaveOut.Count > 0 ? IsobaricDesign(designFile, rows, tag, leaveOut) : full;
            var entries = design.FileNameSampleInfoDictionary.Values.SelectMany(s => s).ToList();
            var samples = Samples(design, entries, designFile, tag, leftOutAlready: true);

            var (psms, groups, noFullSequence) = ReadPsms(raw, psmsFile, groupsFile, tag);
            if (noFullSequence.Count > 0)
                Findings.Add(new JsonObject
                {
                    ["kind"] = PsmsWithoutFullSequence,
                    ["detail"] = $"{noFullSequence.Count} quantified PSM(s) in {Path.GetFileName(raw)} have a base sequence but no full sequence "
                                 + $"(MetaMorpheus resolved no single modified form), so they are left out of the isobaric table and of {IsobaricPsmsFileName}",
                    ["psms"] = new JsonArray(noFullSequence.Select(p => (JsonNode?)new JsonObject
                    {
                        ["file"] = p.File, ["scan"] = p.Scan, ["base_sequence"] = p.Base,
                    }).ToArray()),
                });
            inputs.AddRange(new[] { Role("isobaric_raw_quant", raw), Role("psms", psmsFile), Role("protein_groups", groupsFile) });
            if (_individualsUsed && correctedSdrf is null) inputs.Add(Role(SamplesSdrf.Role, SamplesSdrf.Path));
            IsobaricObservationTable table;
            try { table = IsobaricObservationTable.Build(design, psms, groups); }
            catch (ArgumentException e) { throw new InvalidDataException($"{raw} does not fit {Path.GetFileName(designFile)}: {e.Message}", e); }
            bool ms3 = searchProv["isobaric"]?["sps_ms3"]?.GetValue<bool>() == true;
            string dir = Analyse(IsobaricFolder, new DifferentialRequest
            {
                IsobaricTable = table, Samples = samples, Spec = Spec, Contrasts = _contrasts, Inputs = inputs, ReporterAcquisition = ms3 ? "ms3_sps" : "ms2",
                StratumSource = StratumSource,
            });
            WritePsms(Path.Combine(dir, IsobaricPsmsFileName), psms, tag);
        }

        /// <summary>
        /// The design's samples with their individuals, after leaving out the <c>not available</c> ones (label-free; the
        /// isobaric design has left them out already). Refuses what the runner cannot analyse.
        /// </summary>
        private IReadOnlyList<AnalysisSample> Samples(IExperimentalDesign design, IReadOnlyList<ISampleInfo> entries, string designFile,
            IsobaricMassTag? tag, bool leftOutAlready = false)
        {
            IReadOnlyList<AnalysisSample> samples;
            try { samples = AnalysisSample.FromExperimentalDesign(design); }
            catch (ArgumentException e) { throw new StageRefusal("design_refused", $"{Path.GetFileName(designFile)}: {e.Message}"); }
            Design = new JsonObject
            {
                ["file"] = designFile, ["sha256"] = Input(designFile).Sha256,
                ["samples"] = samples.Count,
                ["conditions"] = new JsonArray(samples.Select(s => s.Factors[AnalysisSample.ConditionFactor]).Distinct(StringComparer.Ordinal)
                    .Order(StringComparer.Ordinal).Select(c => (JsonNode?)c).ToArray()),
            };
            if (!leftOutAlready)
            {
                var unknownFactor = entries.Where(e => _unknownFactors.ContainsKey(Normalize(e.FullFilePathWithExtension))).Select(AnalysisSample.IdFor).ToHashSet(StringComparer.Ordinal);
                bool NotKnown(AnalysisSample s) => IsReserved(s.Factors[AnalysisSample.ConditionFactor]) || unknownFactor.Contains(s.SampleId);
                var drop = samples.Where(NotKnown).ToList();
                foreach (var s in drop)
                    LeftOut.Add(new JsonObject
                    {
                        ["sample"] = s.SampleId, ["condition"] = s.Factors[AnalysisSample.ConditionFactor],
                        ["files"] = new JsonArray(entries.Where(e => AnalysisSample.IdFor(e) == s.SampleId).Select(e => (JsonNode?)Path.GetFileName(e.FullFilePathWithExtension)).ToArray()),
                    });
                samples = samples.Where(s => !NotKnown(s)).ToList();

                // GR-5 (the isobaric strata are planned on its channels, before its design is rebuilt).
                var ids = samples.Select(s => s.SampleId).ToHashSet(StringComparer.Ordinal);
                var plan = Plan(entries.Where(e => ids.Contains(AnalysisSample.IdFor(e))).Select(e => new SampleKey(AnalysisSample.IdFor(e), e.FullFilePathWithExtension)).ToList(),
                    tag, samples.ToDictionary(s => s.SampleId, s => s.Factors[AnalysisSample.ConditionFactor], StringComparer.Ordinal));
                foreach (var s in samples.Where(s => plan.Unknown.ContainsKey(s.SampleId)))
                    LeftOut.Add(new JsonObject
                    {
                        ["sample"] = s.SampleId, ["condition"] = s.Factors[AnalysisSample.ConditionFactor],
                        ["files"] = new JsonArray(entries.Where(e => AnalysisSample.IdFor(e) == s.SampleId).Select(e => (JsonNode?)Path.GetFileName(e.FullFilePathWithExtension)).ToArray()),
                        ["unknown_strata"] = new JsonArray(plan.Unknown[s.SampleId].Select(x => (JsonNode?)x).ToArray()),
                    });
                samples = samples.Where(s => !plan.Unknown.ContainsKey(s.SampleId)).ToList();
            }

            // GR-5: each sample's strata, and its condition without the condition columns that are strata (planned above, or
            // on the isobaric channels).
            var strata = _strata!;
            samples = samples.Select(s => s with
            {
                Strata = strata.BySample[s.SampleId],
                Factors = strata.Conditions.TryGetValue(s.SampleId, out string? condition)
                    ? new Dictionary<string, string>(s.Factors) { [AnalysisSample.ConditionFactor] = condition } : s.Factors,
            }).ToList();
            StrataRecord["samples"] = new JsonObject(samples.GroupBy(s => AnalysisDesign.StratumKey(s.Strata), StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => KeyValuePair.Create(g.Key, (JsonNode?)g.Count())));
            if (strata.Conditions.Count > 0)
                StrataRecord["conditions"] = new JsonArray(samples.Select(s => s.Factors[AnalysisSample.ConditionFactor]).Distinct(StringComparer.Ordinal)
                    .Order(StringComparer.Ordinal).Select(c => (JsonNode?)c).ToArray());

            var kept = samples.Select(s => s.SampleId).ToHashSet(StringComparer.Ordinal);
            var individuals = Individuals(entries.Where(e => kept.Contains(AnalysisSample.IdFor(e))).ToList(), tag);
            if (individuals is not null)
            {
                samples = samples.Select(s => s with { Individual = individuals[s.SampleId] }).ToList();
                _individualsUsed = true;
            }

            var byCondition = samples.GroupBy(s => s.Factors[AnalysisSample.ConditionFactor], StringComparer.Ordinal).ToList();
            if (byCondition.Count < 2)
                throw new StageRefusal("one_condition", $"{samples.Count} sample(s) in {byCondition.Count} condition(s) after {LeftOut.Count} left out: there is nothing to compare");
            if (byCondition.Count(g => g.Count() >= 2) < 2)
                throw new StageRefusal("no_replicates", $"no two conditions have 2 samples each ({string.Join(", ", byCondition.Select(g => $"{g.Key}: {g.Count()}"))}): no comparison has a variance");

            var groups = byCondition.Select(g => g.Key).Order(StringComparer.Ordinal).ToList();
            GroupOrderRecord = new JsonObject
            {
                ["source"] = groupOrder is null ? AlphabeticalDirection : "question",
                ["order"] = groupOrder is null ? null : Names(groupOrder),
                ["groups"] = Names(groups),
                ["not_in_the_data"] = groupOrder is null ? null : Names(groupOrder.Except(groups, StringComparer.Ordinal)),
            };
            _contrasts = groupOrder is null ? null : OrderedContrasts(groupOrder, groups);
            return samples;

            static JsonArray Names(IEnumerable<string> names) => new(names.Select(n => (JsonNode?)n).ToArray());
        }

        /// <summary>The <c>StratumSource</c> mzLib writes on each stratum.</summary>
        private string StratumSource => _strata!.Source;

        /// <summary>
        /// GR-5's strata of these samples (<see cref="PlanStrata"/>), from the SDRF their individuals are read from, and their
        /// record: the strata in effect with their levels, those of the list that change nothing, the condition columns taken
        /// out, and (once applied) the samples in each stratum.
        /// </summary>
        private StrataPlan Plan(IReadOnlyList<SampleKey> keys, IsobaricMassTag? tag, IReadOnlyDictionary<string, string> conditionOf)
        {
            string sdrf = SamplesSdrf.Path;
            var plan = PlanStrata(sdrf, keys, tag, markedStrata, _conditionColumns, conditionOf);
            _strata = plan;
            StrataRecord = new JsonObject
            {
                ["source"] = plan.Source,
                ["sdrf"] = File.Exists(sdrf) ? sdrf : null,
                ["marked"] = markedStrata is null ? null : new JsonArray(markedStrata.Select(x => (JsonNode?)x).ToArray()),
                ["strata"] = new JsonArray(plan.Strata.Select(s => (JsonNode?)new JsonObject { ["name"] = s.Name, ["column"] = s.Column, ["levels"] = s.Levels }).ToArray()),
                ["constant"] = new JsonArray(plan.Constant.Select(x => (JsonNode?)x).ToArray()),
                ["condition_columns_removed"] = new JsonArray(plan.ConditionColumnsRemoved.Select(x => (JsonNode?)x).ToArray()),
                ["samples_left_out"] = plan.Unknown.Count,
            };
            return plan;
        }

        /// <summary>
        /// Each sample's individual from <c>characteristics[individual]</c> of <see cref="SamplesSdrf"/>, joined by file (and,
        /// isobaric, channel). Null when the SDRF names none. A
        /// sample with two, or a deposit naming some samples' and not others', is refused: the runner takes an individual on
        /// every sample or none.
        /// </summary>
        private Dictionary<string, string>? Individuals(IReadOnlyList<ISampleInfo> entries, IsobaricMassTag? tag)
        {
            bool isobaric = tag is not null;
            var (source, sdrf) = SamplesSdrf;
            if (!File.Exists(sdrf)) { IndividualsRecord = new JsonObject { ["source"] = null, ["reason"] = "the search wrote no SDRF, and its record names none it was given" }; return null; }
            var lines = File.ReadAllLines(sdrf).Where(l => l.Length > 0).Select(l => l.Split('\t')).ToList();
            int Col(string name) => Array.FindIndex(lines[0], h => h.Trim().Equals(name, StringComparison.OrdinalIgnoreCase));
            int individual = Col("characteristics[individual]"), searched = Col("comment[searched data file]"), data = Col("comment[data file]"), label = Col("comment[label]");
            if (individual < 0) { IndividualsRecord = new JsonObject { ["source"] = null, ["reason"] = "the SDRF has no characteristics[individual]" }; return null; }
            int file = searched >= 0 ? searched : data;
            if (file < 0 || (isobaric && label < 0)) throw new InvalidDataException($"{sdrf} names no data file{(isobaric ? " or label" : "")} to join its individuals by");

            var byKey = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in lines.Skip(1))
            {
                string Cell(int i) => i < row.Length ? row[i].Trim() : "";
                if (IsReserved(Cell(individual))) continue;
                string key = Normalize(Cell(file)) + (isobaric ? "\t" + Channel(tag!, Cell(label)) : "");
                if (!byKey.TryGetValue(key, out var set)) byKey[key] = set = new HashSet<string>(StringComparer.Ordinal);
                set.Add(Cell(individual));
            }
            var bySample = new SortedDictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var e in entries)
            {
                string id = AnalysisSample.IdFor(e);
                if (!bySample.TryGetValue(id, out var set)) bySample[id] = set = new HashSet<string>(StringComparer.Ordinal);
                string key = Normalize(e.FullFilePathWithExtension) + (e is IsobaricQuantSampleInfo c ? "\t" + c.ChannelLabel : "");
                if (byKey.TryGetValue(key, out var found)) set.UnionWith(found);
            }
            IndividualsRecord = new JsonObject { ["source"] = source, ["sdrf"] = sdrf, ["column"] = "characteristics[individual]" };
            if (bySample.Values.All(s => s.Count == 0)) { IndividualsRecord["source"] = null; IndividualsRecord["reason"] = "every individual is not available"; return null; }
            if (bySample.FirstOrDefault(kv => kv.Value.Count > 1) is { Key: not null } two)
                throw new StageRefusal("individual_conflict", $"sample {two.Key} is individual {string.Join(" and ", two.Value.Order(StringComparer.Ordinal))} in different runs; every run of one sample must give one individual");
            var none = bySample.Where(kv => kv.Value.Count == 0).Select(kv => kv.Key).ToList();
            if (none.Count > 0)
                throw new StageRefusal("individual_partial", $"the SDRF names the individual of {bySample.Count - none.Count} of {bySample.Count} samples, not of {string.Join(", ", none.Take(5))}{(none.Count > 5 ? ", ..." : "")}; the runner takes one on every sample or none");
            IndividualsRecord["individuals"] = bySample.Values.Select(s => s.Single()).Distinct(StringComparer.Ordinal).Count();
            return bySample.ToDictionary(kv => kv.Key, kv => kv.Value.Single(), StringComparer.Ordinal);
        }

        /// <summary>Runs one analysis into its folder and records it; a request the runner refuses is a finding.</summary>
        private string Analyse(string name, DifferentialRequest request)
        {
            DifferentialAnalysisResult result;
            try { result = DifferentialAnalysis.Run(request, maxThreads); }
            catch (ArgumentException e) { throw new StageRefusal("runner_refused", $"{name}: {e.Message}"); }
            string dir = Path.Combine(outDir, name);
            result.Write(dir);
            File.WriteAllText(Path.Combine(dir, AssumptionsFileName), AssumptionsText.ReplaceLineEndings("\n"), new System.Text.UTF8Encoding(false));
            Analyses.Add(new JsonObject
            {
                ["name"] = name,
                ["quant_basis"] = request.Table?.Basis.ToMachineName(),
                ["dir"] = dir,
                ["analysis_id"] = result.Metadata.AnalysisId,
                ["samples"] = request.Samples.Count,
                ["rows"] = result.Rows.Count,
                ["by_status"] = new JsonObject(result.Rows.GroupBy(r => r.Status, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal)
                    .Select(g => KeyValuePair.Create(g.Key, (JsonNode?)g.Count()))),
                ["contrasts"] = result.Rows.Select(r => r.ContrastId).Distinct(StringComparer.Ordinal).Count(),
                ["decisions"] = result.Decisions.Count,
                ["design_warnings"] = new JsonArray(result.Metadata.DesignWarnings.Select(w => (JsonNode?)w).ToArray()),
            });
            return dir;
        }

        /// <summary>
        /// The PSMs MetaMorpheus quantified (<c>RawQuantification.tsv</c>), each with its charge from <c>AllPSMs.psmtsv</c> and
        /// the protein groups whose unique or shared peptides list it in <c>AllProteinGroups.tsv</c>, read unfiltered. A row with
        /// no full sequence (MetaMorpheus resolved no single modified form: on PXD007683, 24 of 103,545 rows, all
        /// methionine-rich) cannot be a peptide of the table, so it is left out and returned, for the provenance's findings.
        /// </summary>
        private static (List<IsobaricPsm> Psms, IReadOnlyList<ProteinGroupInfo> Groups, List<(string File, int Scan, string Base)> NoFullSequence) ReadPsms(
            string raw, string psmsFile, string groupsFile, IsobaricMassTag tag)
        {
            var header = Search.Tsv.Header(raw);
            foreach (string c in new[] { "File", "Scan", "BaseSequence", "FullSequence" })
                if (!header.Contains(c)) throw new InvalidDataException($"{raw} has no '{c}' column");
            var reporters = header.Where(h => h.StartsWith("Reporter_", StringComparison.Ordinal)).ToList();
            if (reporters.Count != tag.ChannelLabels.Count)
                throw new InvalidDataException($"{raw} has {reporters.Count} reporter column(s), but the kit {tag.TagType} has {tag.ChannelLabels.Count} channels");
            var quantified = new List<(string File, int Scan, string Full, string Base, double[] Values)>();
            var noFullSequence = new List<(string File, int Scan, string Base)>();
            foreach (var r in Search.Tsv.Read(raw))
            {
                string file = Path.GetFileNameWithoutExtension(FileName(r["File"]));
                int scan = Int(raw, r["Scan"]);
                if (string.IsNullOrWhiteSpace(r["FullSequence"]))
                {
                    noFullSequence.Add((file, scan, r["BaseSequence"]));
                    continue;
                }
                var values = reporters.Select(c => Search.Tsv.Number(r[c])).ToArray();
                if (values.Any(v => !double.IsFinite(v))) throw new InvalidDataException($"{raw}: scan {r["Scan"]} of {r["File"]} has a reporter that is not a number");
                quantified.Add((file, scan, r["FullSequence"], r["BaseSequence"], values));
            }

            var wanted = quantified.Select(q => (q.File, q.Scan)).ToHashSet();
            var charges = new Dictionary<(string, int), List<(string Full, int Charge)>>();
            foreach (var r in Search.Tsv.Read(psmsFile))
            {
                // MetaMorpheus writes the file's name without extension here.
                string file = FileName(r.GetValueOrDefault("File Name") ?? "");
                if (!int.TryParse(r.GetValueOrDefault("Scan Number"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int scan) || !wanted.Contains((file, scan))) continue;
                double charge = Search.Tsv.Number(r.GetValueOrDefault("Precursor Charge"));
                if (!double.IsFinite(charge)) continue;
                if (!charges.TryGetValue((file, scan), out var list)) charges[(file, scan)] = list = new();
                list.Add((r.GetValueOrDefault("Full Sequence") ?? "", (int)charge));
            }

            var table = new ProteinGroupFromTsvFile(groupsFile);
            IReadOnlyList<ProteinGroupInfo> groups;
            var bySequence = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
            try
            {
                groups = FlashLfqObservations.ReadProteinGroups(table);
                foreach (var g in table.Results)
                    foreach (string seq in $"{g.UniqueSequences}|{g.SharedSequences}".Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        if (!bySequence.TryGetValue(seq, out var set)) bySequence[seq] = set = new SortedSet<string>(StringComparer.Ordinal);
                        set.Add(g.ProteinGroupName);
                    }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                throw new InvalidDataException($"{groupsFile} cannot be read: {e.Message}", e);
            }

            var psms = new List<IsobaricPsm>(quantified.Count);
            foreach (var q in quantified)
            {
                if (!charges.TryGetValue((q.File, q.Scan), out var candidates))
                    throw new InvalidDataException($"{raw}: scan {q.Scan} of {q.File} is not in {Path.GetFileName(psmsFile)}, so its charge is unknown");
                // A scan can hold several precursors' matches: the one of this peptide, else the scan's first.
                var same = candidates.Where(c => c.Full == q.Full).ToList();
                int charge = (same.Count > 0 ? same[0] : candidates[0]).Charge;
                var names = bySequence.GetValueOrDefault(q.Full) ?? bySequence.GetValueOrDefault(q.Base) ?? new SortedSet<string>();
                psms.Add(new IsobaricPsm(q.File, q.Scan, q.Full, q.Base, charge, names.ToList(), q.Values));
            }
            return (psms, groups, noFullSequence);
        }

        /// <summary>The PSMs the table was built from, one line each, reporters in the kit's channel order.</summary>
        private static void WritePsms(string path, IReadOnlyList<IsobaricPsm> psms, IsobaricMassTag tag)
        {
            using var w = new StreamWriter(path, false, new System.Text.UTF8Encoding(false)) { NewLine = "\n" };
            w.WriteLine(string.Join('\t', new[] { "File", "Scan", "FullSequence", "BaseSequence", "Charge", "ProteinGroups" }.Concat(tag.ChannelLabels)));
            foreach (var p in psms)
                w.WriteLine(string.Join('\t', new[] { p.FileName, p.ScanNumber.ToString(CultureInfo.InvariantCulture), p.FullSequence, p.BaseSequence,
                    p.Charge.ToString(CultureInfo.InvariantCulture), string.Join(';', p.ProteinGroups) }
                    .Concat(p.ReporterIntensities.Select(v => v.ToString("R", CultureInfo.InvariantCulture)))));
        }
    }
}
