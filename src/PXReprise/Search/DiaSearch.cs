using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CsvHelper;
using PXReprise.Cli;
using PXReprise.Config;
using PXReprise.Provenance;
using Readers;
using Readers.SpectralLibrary;

namespace PXReprise.Search;

/// <summary>What a DIA search's <c>results.txt</c> says: the headline, each run searched with its count, each run skipped
/// with MetaMorpheus's reason. Run keys are the file names as MetaMorpheus prints them, extension included.</summary>
public sealed record DiaResults(int? Precursors, double? Threshold, IReadOnlyDictionary<string, int> Runs, IReadOnlyDictionary<string, string> Skipped);

/// <summary>The contaminant share of a DIA search's precursor rows (<see cref="DiaSearch.ContaminantDefinition"/>).
/// <see cref="Assessed"/> is the table's own first line; when false, no row could be labelled C and nothing is counted.</summary>
public sealed record DiaContamination(bool Assessed, int ContaminantPrecursors, int TargetPlusContaminantPrecursors)
{
    public double? Share => Assessed && TargetPlusContaminantPrecursors > 0
        ? SearchMetrics.PyRound((double)ContaminantPrecursors / TargetPlusContaminantPrecursors, 4) : null;
}

/// <summary>
/// A spectral library's entries: targets, decoys, and distinct target (full sequence, charge) precursors. A target is every
/// non-decoy entry, the contaminant library's included: an .msl marks no contaminants (MetaMorpheus labels C from the
/// protein databases), so the target counts cover the same entries as results.txt's target counts, C rows included.
/// </summary>
public sealed record DiaLibraryCounts(int TargetEntries, int DecoyEntries, int DistinctTargetPrecursors);

/// <summary>
/// Decision 0072: the DIA search mode, keyed on the DIA task's own tables. A profile whose task is MetaMorpheus's
/// <see cref="TaskType"/> (1.1.16 and later) searches one <c>.msl</c> spectral library; its output is
/// <see cref="Precursors"/>, <see cref="Peptides"/>, <see cref="ProteinGroups"/> and <c>results.txt</c>, never a DDA table,
/// and no reader of one mode reads the other's file names. dia 026 (checked against tag 1.1.16) gives the output contract
/// read here.
/// </summary>
public static partial class DiaSearch
{
    /// <summary>The profile's task, as MetaMorpheus names it (the task file's <c>TaskType</c>, its folder's
    /// <c>Task{N}DiaLibrarySearchTask</c>).</summary>
    public const string TaskType = "DiaLibrarySearch";

    /// <summary>A DIA profile's <c>[quant] method</c>. The manifest writes it as <c>label-free</c>, with
    /// <c>acquisition: DIA</c> (dataRepo's check of PLAN_dia-1: never a new spelling there).</summary>
    public const string QuantMethod = "dia";

    public const string Precursors = "AllDiaPrecursors.tsv", Peptides = "AllDiaPeptides.tsv", ProteinGroups = "AllDiaProteinGroups.tsv", Results = "results.txt";

    /// <summary>The tables whose absence fails the search. <see cref="ProteinGroups"/> is not one: 1.1.16 writes none when no
    /// decoy peptide names a decoy protein, and the search stands (a flag says so).</summary>
    public static readonly string[] RequiredFiles = { Precursors, Peptides, Results };

    /// <summary>Every table of the DIA task's folder the search records as an output, the calibration tables included.</summary>
    public static readonly string[] OutputFiles = { Precursors, Peptides, ProteinGroups, Results, "DiaCalibrationSummary.tsv", "DiaIrtCalibration.tsv" };

    /// <summary>The roles of the DIA search's inputs in its provenance (dataRepo PXR-R88).</summary>
    public const string LibraryRole = "spectral_library", BuildRecordRole = "spectral_library_build_record", DesignRole = "experimental_design";

    public const string HeadlineDefinition = "pxreprise:DEF-DIA-PRECURSOR-1PCT v1";
    public const string RunDefinition = "pxreprise:DEF-DIA-PRECURSOR-1PCT-RUN v1";
    public const string ContaminantDefinition = "pxreprise:DEF-DIA-CONTAM-PRECURSOR v1";

    /// <summary>Whether the profile's task is the DIA library search.</summary>
    public static bool IsDia(Profile p) => p.Tasks.Contains(TaskType);

    /// <summary>A folder name of the DIA task (<c>Task{N}DiaLibrarySearchTask</c>), which DDA's <c>Task*SearchTask</c> also matches.</summary>
    public static bool IsDiaFolder(string folder) => Path.GetFileName(folder).Contains(TaskType, StringComparison.Ordinal);

    /// <summary>
    /// The DIA search's task folder under <paramref name="mm"/>: its one <c>Task*DiaLibrarySearch*</c>, or null. A DIA profile
    /// runs one DiaLibrarySearch task, so more than one such folder is refused: folder names sort <c>Task10</c> before
    /// <c>Task2</c>, so no order among them would say which is the search's (dia's review of PR-D1).
    /// </summary>
    /// <exception cref="InvalidDataException">More than one DIA task folder.</exception>
    public static string? TaskFolder(string mm)
    {
        var found = Directory.Exists(mm) ? Directory.EnumerateDirectories(mm, $"Task*{TaskType}*").Order(StringComparer.Ordinal).ToList() : new List<string>();
        if (found.Count > 1)
            throw new InvalidDataException($"{mm} holds {found.Count} DIA task folders ({string.Join(", ", found.Select(Path.GetFileName))}), and a DIA search runs one {TaskType} task: which one is the search's is not known");
        return found.SingleOrDefault();
    }

    /// <summary>
    /// MetaMorpheus 1.1.16's DIA task keys a run by its file name alone, in its tables and in results.txt, so two spectra
    /// files of one name would be one run, silently (dia's review of PR-D1). Refused before the search starts; names are
    /// compared without case, as Windows compares them.
    /// </summary>
    /// <exception cref="SearchSetupException">Two of <paramref name="spectra"/> share a file name.</exception>
    public static void RefuseDuplicateRunNames(IEnumerable<string> spectra)
    {
        var shared = spectra.GroupBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).ToList();
        if (shared.Count > 0)
            throw new SearchSetupException($"{shared.Count} file name(s) are given more than once ({string.Join("; ", shared.Select(g => string.Join(" and ", g)))}): MetaMorpheus's DIA task keys a run by its file name alone, so they would be searched as one run");
    }

    /// <summary>A DDA search's <c>Task*SearchTask</c> folders, unordered, never a DIA task's folder.</summary>
    public static IEnumerable<string> DdaTaskFolders(string mm) => Directory.Exists(mm)
        ? Directory.EnumerateDirectories(mm, "Task*SearchTask").Where(d => !IsDiaFolder(d))
        : Enumerable.Empty<string>();

    /// <summary>
    /// MetaMorpheus's CMD flags a <c>-d</c> as a contaminant database when its path, as given, contains "contaminant" or
    /// "crap" in any case, folders and "scrap" included (CMD/Program.cs <c>IsContaminant</c>, tag 1.1.16).
    /// </summary>
    public static bool MarksContaminant(string path) =>
        path.Contains("contaminant", StringComparison.OrdinalIgnoreCase) || path.Contains("crap", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The spectral library a DIA search is given, as a full path, or why it cannot be searched. MetaMorpheus 1.1.16's DIA
    /// task takes exactly one <c>.msl</c>. A path MetaMorpheus would flag as a contaminant database is refused: the task then
    /// writes <c># contaminants: assessed</c> even with no contaminant protein database, and a C count of 0 looks real
    /// (dia 026; the trial's <c>human-contaminants...msl</c>).
    /// </summary>
    public static string CheckLibrary(Profile p, string? library)
    {
        if (library is null)
            throw new UsageException($"{p.Key} searches a spectral library: give the prepared .msl with --dia-library");
        string full = Path.GetFullPath(library);
        if (!full.EndsWith(".msl", StringComparison.OrdinalIgnoreCase))
            throw new UsageException($"--dia-library {library}: MetaMorpheus's DIA task searches one .msl library, and this is not one");
        if (!File.Exists(full)) throw new UsageException($"--dia-library {full} does not exist");
        if (MarksContaminant(full))
            throw new SearchSetupException($"the spectral library's path {full} contains \"contaminant\" or \"crap\": MetaMorpheus would flag it as a contaminant database, and its DIA task would then say contaminants were assessed whatever the protein databases are. Rename the library or its folders");
        return full;
    }

    /// <summary>The library's entry counts, read with mzLib's index-only load: dataRepo's three (PLAN_dia-1, its 6). The
    /// headline counts entries, so a precursor the library holds twice counts twice there (dia 026). The target counts are
    /// every non-decoy entry, the contaminant library's included (<see cref="DiaLibraryCounts"/>).</summary>
    public static DiaLibraryCounts Count(string msl)
    {
        using var library = MslLibrary.LoadIndexOnly(msl, 0);   // each entry is read once: no cache
        var distinct = new HashSet<(string, int)>();
        for (int i = 0; i < library.PrecursorCount; i++)
            if (library.GetEntry(i, includeFragments: false) is { IsDecoy: false } e) distinct.Add((e.FullSequence, e.ChargeState));
        return new DiaLibraryCounts(library.TargetCount, library.DecoyCount, distinct.Count);
    }

    /// <summary>
    /// Records the library as an input with role <see cref="LibraryRole"/> (path, sha256, the three counts; the targets are
    /// every non-decoy entry, the contaminant library's included, as results.txt's target counts include C rows), and its build
    /// record, the <c>&lt;library&gt;.json</c> beside it that gives the chain version, organism, fragmentation type and RT
    /// models (PXR-R88), by reference: an input of its own, whose path and sha256 the library's entry repeats. A library
    /// with no build record is still searched; the entry's <c>build_record</c> is null and a note says so.
    /// </summary>
    public static void RecordLibrary(AgingProvenance prov, string msl)
    {
        var counts = Count(msl);
        var entry = prov.Input(msl, LibraryRole);
        entry["target_entries"] = counts.TargetEntries;
        entry["decoy_entries"] = counts.DecoyEntries;
        entry["distinct_target_precursors"] = counts.DistinctTargetPrecursors;
        string record = msl + ".json";
        if (File.Exists(record))
        {
            var r = prov.Input(record, BuildRecordRole);
            var reference = new JsonObject { ["path"] = r["path"]!.DeepClone() };
            if (r["root"] is { } root) reference["root"] = root.DeepClone();
            reference["sha256"] = r["sha256"]!.DeepClone();
            entry["build_record"] = reference;
        }
        else
        {
            entry["build_record"] = null;
            prov.Note($"spectral library {Path.GetFileName(msl)} has no build record beside it ({Path.GetFileName(record)}): its origin is not recorded");
        }
        prov.Note($"DIA spectral library {Path.GetFileName(msl)}: {counts.TargetEntries:N0} target and {counts.DecoyEntries:N0} decoy entries, {counts.DistinctTargetPrecursors:N0} distinct target precursors");
    }

    [GeneratedRegex(@"^All target precursors with q-value <= (?<t>[0-9.eE+-]+): (?<n>\d+)$")]
    private static partial Regex Headline();

    [GeneratedRegex(@"^(?<file>.+): (?<n>\d+) target precursors with q-value <= [0-9.eE+-]+$")]
    private static partial Regex RunLine();

    [GeneratedRegex(@"^(?<file>.+): skipped\. (?<why>.*)$")]
    private static partial Regex SkippedLine();

    /// <summary>
    /// The DIA task's summary lines (above "Engine Results:"): the headline, whose threshold is the search's
    /// <c>FilterThreshold</c> as printed, so it is parsed, never matched as "0.01"; each run's count; each run skipped.
    /// </summary>
    public static DiaResults ParseResults(IEnumerable<string> resultsLines)
    {
        int? total = null;
        double? threshold = null;
        var runs = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var skipped = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (string raw in resultsLines)
        {
            string line = raw.TrimEnd('\r');
            if (line.StartsWith("Engine Results:", StringComparison.Ordinal)) break;
            if (Headline().Match(line) is { Success: true } h)
            {
                total ??= int.Parse(h.Groups["n"].Value, CultureInfo.InvariantCulture);
                threshold ??= double.Parse(h.Groups["t"].Value, NumberStyles.Float, CultureInfo.InvariantCulture);
            }
            else if (RunLine().Match(line) is { Success: true } r) runs[r.Groups["file"].Value] = int.Parse(r.Groups["n"].Value, CultureInfo.InvariantCulture);
            else if (SkippedLine().Match(line) is { Success: true } s) skipped[s.Groups["file"].Value] = s.Groups["why"].Value.Trim();
        }
        return new DiaResults(total, threshold, runs, skipped);
    }

    /// <summary>
    /// <see cref="ContaminantDefinition"/>: the precursor table's rows labelled exactly C over its rows labelled T or C, when
    /// its first line says contaminants were assessed. Every row is a precursor in a run at the search's threshold (only
    /// passing targets are written); an entrapment row (ET) is neither. Read through mzLib's own row type and settings,
    /// streamed, since the table holds one row per precursor per run.
    /// </summary>
    /// <exception cref="InvalidDataException">The first line does not say whether contaminants were assessed (mzLib refuses
    /// such a table too).</exception>
    public static DiaContamination Contamination(string precursorsTsv)
    {
        using var reader = new StreamReader(precursorsTsv);
        bool assessed = (reader.ReadLine() ?? "") switch
        {
            "# contaminants: assessed" => true,
            "# contaminants: not assessed" => false,
            _ => throw new InvalidDataException($"{precursorsTsv}: its first line must say whether contaminants were assessed"),
        };
        if (!assessed) return new DiaContamination(false, 0, 0);
        int c = 0, n = 0;
        using var csv = new CsvReader(reader, DiaPrecursorFromTsv.CsvConfiguration);
        foreach (var row in csv.GetRecords<DiaPrecursorFromTsv>())
        {
            if (row.Label is not ("T" or "C")) continue;
            n++;
            if (row.Label == "C") c++;
        }
        return new DiaContamination(true, c, n);
    }

    /// <summary>
    /// The DIA branch of the search stage's checks and measurements, after MetaMorpheus ran: the headline and each run's
    /// line, the contamination count, the protein-group table, and the design check, which waits. Writes the provenance
    /// blocks and notes; returns whether the DIA checks passed, and the flags to raise (they never fail the stage).
    /// </summary>
    /// <param name="key">The DIA task's tables by name, null where the task wrote none.</param>
    /// <param name="searched">The spectra files given to the search.</param>
    /// <param name="contaminantsGiven">Whether a protein database MetaMorpheus flags as a contaminant one was given.</param>
    internal static (bool Ok, List<string> Flags) Check(IReadOnlyDictionary<string, string?> key, IEnumerable<string> searched,
        bool contaminantsGiven, string log, AgingProvenance prov)
    {
        bool ok = true;
        var flags = new List<string>();
        if (key[Results] is { } resultsTxt)
        {
            var dia = ParseResults(File.ReadLines(resultsTxt));
            prov.Set("dia_precursors", new JsonObject
            {
                ["definition"] = HeadlineDefinition, ["precursors"] = dia.Precursors, ["threshold"] = dia.Threshold,
                ["run_definition"] = RunDefinition,
                ["runs"] = new JsonObject(dia.Runs.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value))),
                ["runs_skipped"] = new JsonObject(dia.Skipped.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value))),
            });
            if (dia.Precursors is null)
            {
                ok = false;
                prov.Note("FAILED (decision 0072): results.txt has no \"All target precursors with q-value <= t: N\" line");
            }
            // dia 026: a run whose calibration fails is skipped and named, and the search still succeeds. A run with no line at
            // all is not accounted for.
            var names = searched.Select(Path.GetFileName).OfType<string>().ToList();
            var unaccounted = names.Where(f => !dia.Runs.ContainsKey(f) && !dia.Skipped.ContainsKey(f)).ToList();
            if (unaccounted.Count > 0)
            {
                ok = false;
                prov.Note($"FAILED (decision 0072): results.txt has no line for {unaccounted.Count} searched run(s): {string.Join(", ", unaccounted.Take(5))}");
            }
            if (dia.Skipped.Count > 0)
            {
                string which = string.Join("; ", dia.Skipped.Take(5).Select(kv => $"{kv.Key} ({kv.Value})"));
                flags.Add($"dia_runs_skipped: MetaMorpheus searched {names.Count - dia.Skipped.Count} of {names.Count} runs and skipped {dia.Skipped.Count}: {which}");
                prov.Note($"{dia.Skipped.Count} run(s) skipped by the DIA task, which searched the others: {which}");
            }
        }
        if (key[Precursors] is { } precursors)
        {
            var c = Contamination(precursors);
            // "assessed" means MetaMorpheus flagged some -d. With the library's path checked, only a protein database can be
            // flagged, and its accessions are the only source of C (dia 026).
            if (c.Assessed && contaminantsGiven)
                prov.Set("dia_contamination", new JsonObject
                {
                    ["assessed"] = true, ["definition"] = ContaminantDefinition, ["precursor_share"] = c.Share,
                    ["contaminant_precursors"] = c.ContaminantPrecursors, ["target_plus_contaminant_precursors"] = c.TargetPlusContaminantPrecursors,
                });
            else
            {
                string why = c.Assessed
                    ? "the precursor table says contaminants were assessed, but no protein database the search was given is one MetaMorpheus flags as contaminant"
                    : "the precursor table says contaminants were not assessed: no database the search was given is one MetaMorpheus flags as contaminant";
                prov.Set("dia_contamination", new JsonObject { ["assessed"] = false, ["reason"] = why });
                prov.Note($"contamination not measured: {why}");
            }
        }
        if (key[ProteinGroups] is null && key[Precursors] is not null)
        {
            // The runner's log lines are "<seconds>\t<MetaMorpheus's line>".
            string? warn = log.Split('\n').Select(l => l.Split('\t', 2)[^1].Trim()).FirstOrDefault(l => l.Contains($"{ProteinGroups} is not written", StringComparison.Ordinal));
            flags.Add($"dia_protein_groups_missing: MetaMorpheus wrote no {ProteinGroups}{(warn is null ? "" : $" ({warn})")}; the precursor and peptide tables stand");
        }
        // QuantProject U15's check reads one sample column per design sample; 1.1.16's protein-group table has none (dia 026, Q2).
        const string waits = "MetaMorpheus's DIA task reads no ExperimentalDesign.tsv and its protein-group table has no per-sample columns (1.1.16; dia 026), so the check that quantification used the design waits for DIA quantification";
        prov.Set("design_check", new JsonObject { ["done"] = false, ["reason"] = waits });
        prov.Note($"design check not done: {waits}");
        return (ok, flags);
    }
}
