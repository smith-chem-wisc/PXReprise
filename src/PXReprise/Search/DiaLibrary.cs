using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using MassSpectrometry;
using Omics.SpectralMatch.MslSpectralLibrary;
using Omics.SpectrumMatch;
using PredictionClients.Koina.SupportedModels.RetentionTimeModels;
using PredictionClients.SpectralLibraryGeneration;
using PXReprise.Cli;
using PXReprise.Provenance;
using Readers;
using Readers.SpectralLibrary;

namespace PXReprise.Search;

/// <summary>
/// The targets of a DIA search's library, built from a DDA spectral library chain and the searches that built it (PR-D2,
/// <c>design/PLAN_dia-1.md</c>; D102, D104). It takes the trial's steps, as MSL checked them (MSL 016, 017, 021, 024), in
/// one pass over the runs (MSL's check of 2026-11-29: the contaminant library joins the targets before the replay):
/// <list type="number">
/// <item><b>The searches</b> (<see cref="SearchesOf"/>): every search that wrote or updated the chain, in version order,
/// less the deposits a repair took out, each read from the folder it ran in.</item>
/// <item><b>The contaminant library:</b> MetaMorpheus leaves contaminant PSMs out of every library it writes (1.1.16
/// <c>PostSearchAnalysisTask.cs:1907</c>), so the chain holds none. The same searches' contaminant rows at 1% give one,
/// each run once, the best PSM per full sequence and charge, made as <see cref="LibraryFromPsms"/> makes a spectrum.</item>
/// <item><b>The targets:</b> the chain's current <c>.msp</c> plus the contaminant spectra it lacks (the chain's entry is
/// kept for a precursor in both), all measured spectra of one fragmentation type.</item>
/// <item><b>The swap to iRT:</b> every time becomes the iRT predictor's (Prosit 2025 on Koina, <c>ReplaceAll</c>); an
/// unmodified peptide of 31-50 residues takes the long-peptide predictor's (Chronologer on the library's own iRT scale,
/// <c>FillMissing</c>).</item>
/// <item><b>The replay</b> (D104): each search's runs, once and in version order, give their 1% target and contaminant
/// identifications to <see cref="MslLibrary.UpdateRetentionTimesAndSave"/>, which puts each measured time on iRT through
/// its own run's calibration. A run is keyed on its file name alone, so a run two deposits hold is fed once.</item>
/// <item><b>The accessions:</b> each entry takes the union of the accessions of its base sequence's 1% identifications, of
/// its own class (targets from target rows, contaminants from contaminant rows); a target still without one takes every
/// protein of the given databases that contains its base sequence (dataRepo PXR-R89).</item>
/// </list>
/// <b>The decoys come next and are not made here.</b> The augmenter's (mzLib #1631, D103) failed dia's entrapment
/// benchmark (dia 032, 036), so no DIA search reads these targets until a new recipe passes. The build record
/// (<c>.msl.json</c> beside the library) holds every step inline, as dataRepo asked (PXR-R92, our 186): a bundle copies
/// only the record its search names.
/// </summary>
public static class DiaLibrary
{
    public const string Schema = "pxreprise-dia-library-build/1";

    /// <summary>The identifications a step reads: q-value at most this.</summary>
    public const double Threshold = 0.01;

    /// <summary>Chronologer's scale is fitted on the library's unmodified peptides with a Prosit time (IrtCalibration needs
    /// at least 20). A library of modified peptides only keeps NaN for 31-50 residues.</summary>
    public const int LongPeptideFitMinimum = 20;

    /// <summary>
    /// One search that built the chain: the version it made, its deposit, its folder and its PSM table. Also, from the
    /// search's <c>04_search/provenance.json</c> when it is there: when the search started and finished, and each raw
    /// file's sha256 by its name (the PSM table's <c>File Name</c>). <paramref name="LaterSearch"/> marks a search that
    /// started after the version was written: the version's own search is gone (the 88 folders moved aside and deleted on
    /// 2026-10-31), and the deposit's later search of the same runs is read in its place (dataRepo 188). The start, not
    /// the finish, decides: the search stage registers the library version and only then writes its provenance's
    /// <c>finished_utc</c>, so a version's own search always "finishes" after its version was written.
    /// </summary>
    public sealed record ChainSearch(int Version, string Accession, string TaskFolder, string Psms,
        string? VersionWrittenUtc = null, string? SearchStartedUtc = null, string? SearchFinishedUtc = null, bool LaterSearch = false,
        IReadOnlyDictionary<string, string>? RawSha256 = null)
    {
        /// <summary>
        /// How the replay's ledger knows a run: its raw file's sha256 where the provenance gives it (two deposits'
        /// identical raws are one run; two labs' <c>sample1.raw</c> are two), else its file name. A search that
        /// calibrated names each run after its calibrated file (<c>MSB40881Band_01-calib</c>), while the provenance names
        /// the raw (<c>MSB40881Band_01.raw</c>), so a File Name the raws lack is looked up again without its
        /// <c>-calib</c> (dataRepo, 2026-11-30: 1,216 of 1,228 runs of human v108).
        /// </summary>
        public string RunKey(string fileName)
        {
            if (RawSha256 is not null && (RawSha256.TryGetValue(fileName, out var sha)
                || (fileName.EndsWith(CalibratedSuffix, StringComparison.Ordinal)
                    && RawSha256.TryGetValue(fileName[..^CalibratedSuffix.Length], out sha))))
                return "sha256:" + sha;
            return "name:" + fileName;
        }
    }

    /// <summary>What MetaMorpheus's calibration adds to a run's name, which its later tasks report.</summary>
    public const string CalibratedSuffix = "-calib";

    private static JsonObject KeyedOn(ChainSearch s, IEnumerable<string> runNames)
    {
        var keys = runNames.Select(s.RunKey).ToList();
        return new JsonObject
        {
            ["raw_sha256"] = keys.Count(k => k.StartsWith("sha256:", StringComparison.Ordinal)),
            ["file_name"] = keys.Count(k => k.StartsWith("name:", StringComparison.Ordinal)),
        };
    }

    /// <summary>The long-peptide predictor, fitted on the iRT the library already holds per full sequence; null when it
    /// cannot be fitted.</summary>
    public delegate Func<IReadOnlyList<string>, IReadOnlyList<double>>? LongPeptideFit(IReadOnlyDictionary<string, double> knownIrt);

    /// <summary>The retention-time predictors, and the model and server names the build record gives them as fields.</summary>
    public sealed record Predictors(Func<IReadOnlyList<string>, IReadOnlyList<double>> Irt, string IrtModel, string IrtServer,
        LongPeptideFit LongPeptide, string LongPeptideModel);

    /// <summary>How <see cref="Koina"/> calls the predictors, for the swap's rule.</summary>
    public const string KoinaUse = "Prosit through mzLib MslPredictedRetentionTimes.FromKoina, 4 batches a request (MSL 016: Koina is a public academic service, and MetaMorpheus sends 4 at a time); Chronologer run locally, mapped onto the iRT scale by the library's own Prosit times (MslPredictedRetentionTimes.ChronologerOnIrtScale)";

    /// <summary>MSL 016's: Prosit 2025 iRT (40 PTMs) on Koina, and Chronologer run locally. Nothing is requested until the
    /// build predicts.</summary>
    public static Predictors Koina(CancellationToken ct = default) => new(
        MslPredictedRetentionTimes.FromKoina(new Prosit2025iRT40PTM(maxNumberOfBatchesPerRequest: 4), cancellationToken: ct),
        "Prosit_2025_irt_40PTM", "Koina",
        known => MslPredictedRetentionTimes.ChronologerOnIrtScale(known), "Chronologer");

    /// <summary>What to build: the chain's version and file, its searches, the databases for the accession fill, and the
    /// fragmentation type every spectrum is marked with.</summary>
    public sealed record Request(string Chain, int ChainVersion, string ChainMsp, string? ChainSha256,
        IReadOnlyList<ChainSearch> Searches, JsonArray SearchesSkipped, IReadOnlyList<string> Databases,
        DissociationType Dissociation, string OutputDirectory);

    /// <summary>The library and its record, as named in <paramref name="outputDirectory"/>.</summary>
    public static (string Library, string Record) OutputPaths(string outputDirectory, string chain, int version)
    {
        string lib = Path.Combine(Path.GetFullPath(outputDirectory), $"{chain}.v{version:000}.dia-targets.msl");
        return (lib, lib + ".json");
    }

    /// <summary>
    /// The fragmentation type every spectrum is marked with: HCD (beam-type) unless named, as the plan's DIA is (D92).
    /// </summary>
    public static DissociationType ParseDissociation(string? named)
    {
        if (named is null) return DissociationType.HCD;
        if (Enum.TryParse<DissociationType>(named, ignoreCase: true, out var d) && Enum.IsDefined(d) && !int.TryParse(named, out _)
            && d is not (DissociationType.Unknown or DissociationType.Autodetect))
            return d;
        throw new UsageException($"--dissociation {named} is not a fragmentation type (HCD, CID, LowCID, ETD, EThcD)");
    }

    /// <summary>
    /// The verb: the chain <paramref name="chain"/> of the registry in <paramref name="root"/>, at its current version or
    /// at <paramref name="version"/>, with the searches that built it up to there.
    /// </summary>
    public static JsonObject FromRegistry(string root, string chain, int? version, IReadOnlyList<string> databases, string outputDirectory,
        DissociationType dissociation, Predictors predictors, TextWriter? log = null)
    {
        var entry = SpectralLibrary.ReadRegistry(root)["organisms"]![chain]?.AsObject()
            ?? throw new UsageException($"{SpectralLibrary.RegistryPath(root)} has no chain '{chain}' (`pxreprise library list` names them)");
        var versions = entry["versions"]!.AsArray().Select(v => v!.AsObject()).ToList();
        string? current = (string?)entry["current"];
        var record = version is { } wanted
            ? versions.FirstOrDefault(v => (int)v["version"]! == wanted) ?? throw new UsageException($"{chain} has no version {wanted}")
            : versions.FirstOrDefault(v => (string?)v["path"] == current) ?? throw new SearchSetupException($"{chain}'s current library {current} is not one of its versions");
        int at = (int)record["version"]!;
        string msp = Path.Combine(root, (string)record["path"]!);
        if (!File.Exists(msp))
            throw new SearchSetupException($"{chain} v{at:000}'s library {msp} is not on disk (an older version may be compressed: CompressOldLibraries --restore)");
        if (databases.Count == 0)
            throw new UsageException("library dia needs --databases: the organism's target databases, which give an accession to a target its searches named none for");
        foreach (string db in databases)
            if (!File.Exists(db)) throw new UsageException($"--databases: {db} does not exist");
        var (listed, skipped) = SearchesOf(entry, at);
        return Build(new Request(chain, at, msp, (string?)record["sha256"], listed, skipped, databases, dissociation, outputDirectory),
            predictors, null, log);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // The searches

    private static readonly Regex SupersededStamp = new(@"\.superseded-(\d{8}T\d{6}Z)", RegexOptions.CultureInvariant);

    /// <summary>
    /// The searches that built <paramref name="chain"/> (a registry entry) up to <paramref name="upTo"/>, in version order,
    /// and those left out with the reason. A version a search wrote or updated names that search's task folder
    /// (<c>produced_by.metamorpheus_path</c>). A deposit searched again is moved aside whole
    /// (<c>PXD….superseded-&lt;utc&gt;</c>), so the search behind a version is in the first folder moved aside after the
    /// version was written, or, when none was, still in place. Left out: the repairs (no search), the deposits a repair
    /// took out (<see cref="SpectralLibrary.WithoutDeposits"/>), and a search whose PSM table is gone.
    /// </summary>
    public static (List<ChainSearch> Listed, JsonArray Skipped) SearchesOf(JsonObject chain, int upTo)
    {
        var versions = chain["versions"]!.AsArray().Select(v => v!.AsObject())
            .Where(v => (int)v["version"]! <= upTo).OrderBy(v => (int)v["version"]!).ToList();
        var removed = versions.Where(v => v["removed_deposits"]?["deposits"] is JsonArray)
            .SelectMany(v => v["removed_deposits"]!["deposits"]!.AsArray().Select(d => (Deposit: (string)d!, By: (int)v["version"]!)))
            .ToList();
        var listed = new List<ChainSearch>();
        var skipped = new JsonArray();
        foreach (var v in versions)
        {
            int version = (int)v["version"]!;
            string? mode = (string?)v["mode"];
            if (mode is not ("write" or "update")) continue;
            string accession = (string?)v["produced_by"]?["accession"] ?? "";
            void Skip(string reason) => skipped.Add(new JsonObject { ["version"] = version, ["accession"] = accession, ["reason"] = reason });

            var by = removed.FirstOrDefault(r => accession == r.Deposit || accession.StartsWith(r.Deposit + "-", StringComparison.Ordinal));
            if (by.Deposit is not null) { Skip($"its deposit was taken out of the chain by the repair that made v{by.By:000}"); continue; }
            if ((string?)v["produced_by"]?["metamorpheus_path"] is not { Length: > 0 } written)
            { Skip("the version names no search task folder"); continue; }

            string task = Path.GetDirectoryName(written)!;
            string? writtenUtc = (string?)v["written_utc"];
            string folder = SearchedFolder(task, writtenUtc);
            string psms = Path.Combine(folder, "AllPSMs.psmtsv");
            if (!File.Exists(psms)) { Skip($"no AllPSMs.psmtsv in {folder}"); continue; }
            var (started, finished, raws) = ReadProvenance(folder, psms);
            bool later = Utc(writtenUtc) is { } w && Utc(started) is { } s && s > w;
            listed.Add(new ChainSearch(version, accession, folder, psms, writtenUtc, started, finished, later, raws));
        }
        return (listed, skipped);
    }

    private static DateTime? Utc(string? s) =>
        DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t) ? t : null;

    /// <summary>When the search in <paramref name="task"/> started and finished, and its raw files' sha256 by name, from its
    /// <c>04_search/provenance.json</c>. A time the provenance lacks, or all of them with no provenance, is the PSM
    /// table's last write, which MetaMorpheus makes before the version is registered.</summary>
    internal static (string Started, string Finished, IReadOnlyDictionary<string, string>? Raws) ReadProvenance(string task, string psms)
    {
        string fallback = File.GetLastWriteTimeUtc(psms).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        string? provenance = Directory.GetParent(task)?.Parent is { } searchDir ? Path.Combine(searchDir.FullName, "provenance.json") : null;
        if (provenance is null || !File.Exists(provenance)) return (fallback, fallback, null);
        JsonObject p;
        try { p = JsonNode.Parse(File.ReadAllText(provenance))!.AsObject(); }
        catch (JsonException) { return (fallback, fallback, null); }
        var raws = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var input in p["inputs"]?.AsArray().OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>())
        {
            string? path = (string?)input["path"], sha = (string?)input["sha256"];
            if (path is null || sha is null || !RawExtensions.Contains(Path.GetExtension(path))) continue;
            raws[Path.GetFileNameWithoutExtension(path)] = sha;
        }
        return ((string?)p["started_utc"] ?? fallback, (string?)p["finished_utc"] ?? fallback, raws.Count > 0 ? raws : null);
    }

    /// <summary>The spectra a MetaMorpheus search reads, whose names (without extension) are the PSM table's File Names.</summary>
    private static readonly HashSet<string> RawExtensions = new(StringComparer.OrdinalIgnoreCase) { ".raw", ".mzml", ".mgf", ".d" };

    /// <summary>Where a search task folder's search is now: the same task folder inside the first deposit folder moved
    /// aside after <paramref name="writtenUtc"/>, or <paramref name="task"/> itself.</summary>
    internal static string SearchedFolder(string task, string? writtenUtc)
    {
        // <deposit>/04_search/mm/<Task N>
        var mm = Directory.GetParent(task);
        var search = mm?.Parent;
        var deposit = search?.Parent;
        if (deposit?.Parent is null || !DateTime.TryParse(writtenUtc, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var written))
            return task;
        var aside = Directory.Exists(deposit.Parent.FullName)
            ? Directory.EnumerateDirectories(deposit.Parent.FullName, deposit.Name + ".superseded-*")
                .Select(d => (Dir: d, Stamp: SupersededStamp.Match(Path.GetFileName(d))))
                .Where(x => x.Stamp.Success)
                .Select(x => (x.Dir, At: DateTime.ParseExact(x.Stamp.Groups[1].Value, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal)))
                .Where(x => x.At > written).OrderBy(x => x.At).ThenBy(x => x.Dir, StringComparer.Ordinal).FirstOrDefault()
            : default;
        return aside.Dir is null ? task : Path.Combine(aside.Dir, search!.Name, mm!.Name, Path.GetFileName(task));
    }

    // ---------------------------------------------------------------------------------------------------------------
    // The build

    /// <summary>
    /// Builds the targets and their record in <see cref="Request.OutputDirectory"/>, never over an existing file. Nothing
    /// is left behind when a step fails (a Koina outage throws): run it again.
    /// </summary>
    /// <param name="replayOptions">mzLib's defaults unless given (a test's small runs calibrate on fewer anchors).</param>
    public static JsonObject Build(Request request, Predictors predictors, MslRetentionTimeUpdateOptions? replayOptions = null, TextWriter? log = null)
    {
        log ??= TextWriter.Null;
        var clock = Stopwatch.StartNew();
        var (library, recordPath) = OutputPaths(request.OutputDirectory, request.Chain, request.ChainVersion);
        if (DiaSearch.MarksContaminant(library))
            throw new UsageException($"{library} contains \"contaminant\" or \"crap\": MetaMorpheus would flag the library as a contaminant database. Choose another --out");
        if (File.Exists(library) || File.Exists(recordPath))
            throw new SearchSetupException($"{library} or its record exists already; a library is never written over. Move it aside to build it again");
        if (request.Searches.Count == 0)
            throw new SearchSetupException($"{request.Chain} v{request.ChainVersion:000}: no search that built the chain can be read, so its times cannot be replayed");
        if (request.ChainSha256 is { } want && Sha256(request.ChainMsp) is var have && have != want)
            throw new SearchSetupException($"{request.ChainMsp} has sha256 {have}, but the registry recorded {want}: the chain's file changed on disk");

        Directory.CreateDirectory(Path.GetDirectoryName(library)!);
        string work = Path.Combine(Path.GetDirectoryName(library)!, $".dia-build-{Guid.NewGuid():N}");
        Directory.CreateDirectory(work);
        try
        {
            var steps = new JsonArray();
            log.WriteLine($"{Now()} reading {request.Searches.Count} searches' identifications");
            var evidence = ReadEvidence(request.Searches);
            steps.Add(SearchesStep(request, evidence));
            steps.Add(evidence.ContaminantStep);

            log.WriteLine($"{Now()} targets: {request.ChainMsp} and {evidence.Contaminants.Count:N0} contaminant spectra");
            var (entries, contaminantKeys, targetsStep) = Targets(request, evidence.Contaminants);
            steps.Add(targetsStep);

            log.WriteLine($"{Now()} swap: {entries.Count:N0} entries to iRT");
            var (swapped, longPeptide, swapStep) = Swap(entries, predictors);
            steps.Add(swapStep);
            string swappedFile = Path.Combine(work, "swap.msl");
            MslLibrary.Save(swappedFile, swapped);

            log.WriteLine($"{Now()} replay");
            var (replayed, replayStep) = Replay(swappedFile, request.Searches, predictors.Irt, longPeptide, replayOptions, work, log);
            steps.Add(replayStep);

            List<MslLibraryEntry> final;
            using (var lib = MslLibrary.Load(replayed)) final = lib.GetAllEntries().ToList();
            steps.Add(Accessions(final, contaminantKeys, evidence, request.Databases));

            string partial = Path.Combine(work, "targets.msl");
            MslLibrary.Save(partial, final);
            steps.Add(new JsonObject
            {
                ["step"] = "decoys",
                ["made"] = false,
                ["why"] = "the augmenter's decoys (mzLib #1631, D103) failed dia's entrapment benchmark (dia 032, 036): a decoy that carries its target's intensities is told from a false target. No DIA search reads these targets until a new recipe passes and its decoys are made for exactly this target set",
            });

            int untimed = final.Count(e => !double.IsFinite(e.RetentionTime));
            int withoutAccession = final.Count(e => string.IsNullOrEmpty(e.ProteinAccession));
            int contaminants = final.Count(e => contaminantKeys.Contains(Key(e)));
            File.Move(partial, library);
            var record = new JsonObject
            {
                ["schema"] = Schema,
                ["library"] = new JsonObject
                {
                    ["path"] = library, ["sha256"] = Sha256(library), ["entries"] = final.Count,
                    ["chain_entries"] = final.Count - contaminants, ["contaminant_entries"] = contaminants,
                    ["distinct_precursors"] = final.Select(Key).Distinct().Count(), ["decoys"] = 0,
                    ["without_irt"] = untimed, ["without_accession"] = withoutAccession,
                    ["dissociation_type"] = request.Dissociation.ToString(),
                },
                ["chain"] = new JsonObject
                {
                    ["key"] = request.Chain, ["version"] = request.ChainVersion, ["msp"] = request.ChainMsp,
                    ["sha256"] = request.ChainSha256 ?? Sha256(request.ChainMsp),
                },
                ["built_by"] = new JsonObject
                {
                    ["pxreprise"] = RunRecord.Versions()["pxreprise"], ["mzlib"] = MzLibVersion(),
                    ["host"] = Environment.MachineName, ["finished_utc"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),
                    ["seconds"] = Math.Round(clock.Elapsed.TotalSeconds),
                },
                ["steps"] = steps,
            };
            string recordPartial = Path.Combine(work, "record.json");
            File.WriteAllText(recordPartial, record.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = Envelope.Json.Encoder }) + "\n");
            File.Move(recordPartial, recordPath);
            log.WriteLine($"{Now()} wrote {library}: {final.Count:N0} targets, {untimed:N0} without an iRT, {withoutAccession:N0} without an accession; no decoys");

            return new JsonObject
            {
                ["chain"] = request.Chain, ["chain_version"] = request.ChainVersion,
                ["library"] = library, ["record"] = recordPath, ["entries"] = final.Count,
                ["contaminant_entries"] = contaminants, ["without_irt"] = untimed, ["without_accession"] = withoutAccession,
                ["searches_replayed"] = request.Searches.Count, ["searches_skipped"] = request.SearchesSkipped.Count,
                ["decoys"] = "not made: the decoy recipe waits for one that passes dia's entrapment benchmark (dia 032, 036). No DIA search reads these targets until then",
            };
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }
    }

    private static JsonObject SearchesStep(Request request, Evidence evidence) => new()
    {
        ["step"] = "searches",
        ["rule"] = "every version the chain's searches wrote or updated, in version order, up to the chain's version; less the deposits a repair took out. Each is read from the folder its search ran in: the first deposit folder moved aside after the version was written, or the folder the version names. When that search started after the version was written (its provenance's started_utc, else its PSM table's last write; not finished_utc, which the stage writes after registering the version), the version's own search is gone and the deposit's later search of the same runs is read in its place: such an entry says read 'a later search' and own_search 'deleted'",
        ["later_searches"] = request.Searches.Count(s => s.LaterSearch),
        ["listed"] = new JsonArray(request.Searches.Select(s =>
        {
            var o = new JsonObject
            {
                ["version"] = s.Version, ["accession"] = s.Accession, ["psms"] = s.Psms, ["sha256"] = evidence.Sha256[s.Psms],
                ["version_written_utc"] = s.VersionWrittenUtc, ["search_started_utc"] = s.SearchStartedUtc, ["search_finished_utc"] = s.SearchFinishedUtc,
                ["provenance_raw_sha256s"] = s.RawSha256?.Count ?? 0,
            };
            if (s.LaterSearch) { o["read"] = "a later search"; o["own_search"] = "deleted"; }
            return (JsonNode)o;
        }).ToArray()),
        ["skipped"] = request.SearchesSkipped.DeepClone(),
    };

    // ---------------------------------------------------------------------------------------------------------------
    // Step 1: one read of every PSM table, for the contaminant spectra and the accessions

    private sealed record Evidence(IReadOnlyList<LibrarySpectrum> Contaminants, JsonObject ContaminantStep,
        Dictionary<string, SortedSet<string>> TargetAccessions, Dictionary<string, SortedSet<string>> ContaminantAccessions,
        Dictionary<string, string> Sha256);

    private static Evidence ReadEvidence(IReadOnlyList<ChainSearch> searches)
    {
        var fed = new HashSet<string>(StringComparer.Ordinal);
        var best = new Dictionary<(string, int), (double Score, string Line, int Header)>();
        var headers = new List<Dictionary<string, int>>();
        var byBaseT = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        var byBaseC = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        var shas = new Dictionary<string, string>(StringComparer.Ordinal);
        long contaminantPsms = 0;
        foreach (var s in searches)
        {
            using var sha = SHA256.Create();
            using (var file = File.OpenRead(s.Psms))
            using (var hashed = new CryptoStream(file, sha, CryptoStreamMode.Read))
            using (var r = new StreamReader(hashed))
            {
                string header = (r.ReadLine() ?? throw new SearchSetupException($"{s.Psms} is empty")).TrimEnd('\r');
                headers.Add(SpectrumMatchTsvReader.ParseHeader(header));
                var cols = new Columns(s.Psms, header);
                var runsHere = new HashSet<string>(StringComparer.Ordinal);
                string? line;
                while ((line = r.ReadLine()) is not null)
                {
                    line = line.TrimEnd('\r');
                    var c = line.Split('\t');
                    if (c.Length <= cols.Last || c[cols.Class].Length != 1 || c[cols.Class][0] is not ('T' or 'C')) continue;
                    if (!double.TryParse(c[cols.Q], NumberStyles.Float, CultureInfo.InvariantCulture, out double q) || q > Threshold) continue;
                    bool contaminant = c[cols.Class][0] == 'C';
                    // The ledger is the replay's: every run with an identification at 1% is fed by this search.
                    runsHere.Add(s.RunKey(c[cols.File]));
                    // A row ambiguous in its full sequence still names its proteins when its base sequence is one (PXR-R89).
                    if (!c[cols.Base].Contains('|') && c[cols.Accession].Length > 0)
                    {
                        var map = contaminant ? byBaseC : byBaseT;
                        if (!map.TryGetValue(c[cols.Base], out var set)) map[c[cols.Base]] = set = new SortedSet<string>(StringComparer.Ordinal);
                        foreach (string a in c[cols.Accession].Split('|')) if (a.Length > 0) set.Add(a);
                    }
                    if (!contaminant || fed.Contains(s.RunKey(c[cols.File]))) continue;
                    if (c[cols.Full].Length == 0 || c[cols.Full].Contains('|') || c[cols.Base].Contains('|') || c[cols.Mass].Contains('|')) continue;
                    if (!double.TryParse(c[cols.Charge], NumberStyles.Float, CultureInfo.InvariantCulture, out double z) || z < 1) continue;
                    if (!double.TryParse(c[cols.Score], NumberStyles.Float, CultureInfo.InvariantCulture, out double score)) continue;
                    contaminantPsms++;
                    var key = (c[cols.Full], (int)Math.Round(z));
                    if (!best.TryGetValue(key, out var have) || score > have.Score) best[key] = (score, line, headers.Count - 1);
                }
                // Each run once, as the replay feeds it: a later search's rows of a run fed here are not read again.
                fed.UnionWith(runsHere);
            }
            shas[s.Psms] = Convert.ToHexString(sha.Hash!).ToLowerInvariant();
        }

        var split = new[] { '\t' };
        var spectra = best.OrderBy(kv => kv.Key.Item1, StringComparer.Ordinal).ThenBy(kv => kv.Key.Item2)
            .Select(kv => LibraryFromPsms.ToLibrarySpectrum(new PsmFromTsv(kv.Value.Line, split, headers[kv.Value.Header])))
            .ToList();
        var step = new JsonObject
        {
            ["step"] = "contaminant_library",
            ["rule"] = $"the searches' contaminant rows (Decoy/Contaminant/Target C) at QValue <= {Threshold.ToString(CultureInfo.InvariantCulture)} with one full sequence, base sequence and mass, each run once (keyed on its File Name, in version order); the best-scoring PSM per full sequence and charge, made as PXReprise's LibraryFromPsms makes a spectrum (MetaMorpheus's own: the theoretical precursor m/z, the matched fragments, the scan's time)",
            ["psms"] = contaminantPsms, ["spectra"] = spectra.Count,
        };
        return new Evidence(spectra, step, byBaseT, byBaseC, shas);
    }

    /// <summary>The PSM table's columns the build reads, refused when one is missing.</summary>
    private sealed class Columns
    {
        public readonly int File, Rt, Charge, Base, Full, Class, Q, Accession, Score, Mass, Last;

        public Columns(string path, string header)
        {
            var names = header.Split('\t');
            int Col(string name)
            {
                int i = Array.IndexOf(names, name);
                if (i < 0) throw new SearchSetupException($"{path} has no '{name}' column, so the DIA library cannot read it");
                return i;
            }
            File = Col(SpectrumMatchFromTsvHeader.FileName); Rt = Col(SpectrumMatchFromTsvHeader.Ms2ScanRetentionTime);
            Charge = Col(SpectrumMatchFromTsvHeader.PrecursorCharge); Base = Col(SpectrumMatchFromTsvHeader.BaseSequence);
            Full = Col(SpectrumMatchFromTsvHeader.FullSequence); Class = Col(SpectrumMatchFromTsvHeader.DecoyContaminantTarget);
            Q = Col(SpectrumMatchFromTsvHeader.QValue); Accession = Col(SpectrumMatchFromTsvHeader.Accession);
            Score = Col(SpectrumMatchFromTsvHeader.Score); Mass = Col(SpectrumMatchFromTsvHeader.MonoisotopicMass);
            Last = new[] { File, Rt, Charge, Base, Full, Class, Q, Accession, Score, Mass }.Max();
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Step 2: the targets

    private static (string, int) Key(MslLibraryEntry e) => (e.FullSequence, e.ChargeState);

    private static (List<MslLibraryEntry> Entries, HashSet<(string, int)> ContaminantKeys, JsonObject Step) Targets(
        Request request, IReadOnlyList<LibrarySpectrum> contaminantSpectra)
    {
        List<MslLibraryEntry> entries;
        List<string> warnings;
        using (var chain = MslConverter.FromMspFile(request.ChainMsp, out warnings)) entries = chain.GetAllEntries().ToList();
        if (entries.Any(e => e.IsDecoy))
            throw new SearchSetupException($"{request.ChainMsp} holds decoys; a chain holds targets only");
        int chainEntries = entries.Count;
        var keys = entries.Select(Key).ToHashSet();
        var contaminantKeys = new HashSet<(string, int)>();
        int inBoth = 0, refused = 0;
        foreach (var s in contaminantSpectra)
        {
            var e = MslLibraryEntry.FromLibrarySpectrum(s);
            if (e is null) { refused++; continue; }
            if (!keys.Add(Key(e))) { inBoth++; continue; }
            contaminantKeys.Add(Key(e));
            entries.Add(e);
        }
        foreach (var e in entries)
        {
            e.Source = MslFormat.SourceType.Empirical;
            e.DissociationType = request.Dissociation;
        }
        var step = new JsonObject
        {
            ["step"] = "targets",
            ["rule"] = "the chain's .msp (mzLib MslConverter.FromMspFile) plus each contaminant spectrum whose full sequence and charge the chain lacks (the chain's entry is kept for a precursor in both); every entry marked as a measured spectrum of the chain's fragmentation type",
            ["chain_entries"] = chainEntries, ["reader_warnings"] = warnings.Count,
            ["contaminant_entries"] = contaminantKeys.Count, ["contaminant_in_chain"] = inBoth, ["contaminant_unconvertible"] = refused,
            ["entries"] = entries.Count, ["dissociation_type"] = request.Dissociation.ToString(),
        };
        return (entries, contaminantKeys, step);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Step 3: the swap to iRT

    private static (List<MslLibraryEntry> Entries, Func<IReadOnlyList<string>, IReadOnlyList<double>>? LongPeptide, JsonObject Step) Swap(
        List<MslLibraryEntry> entries, Predictors predictors)
    {
        var swapped = MslPredictedRetentionTimes.Assign(entries, predictors.Irt, MslPredictedIrtMode.ReplaceAll, out var first);
        var known = swapped.Where(e => double.IsFinite(e.RetentionTime)).GroupBy(e => e.FullSequence)
            .ToDictionary(g => g.Key, g => g.First().RetentionTime, StringComparer.Ordinal);
        int unmodified = known.Keys.Count(s => !s.Contains('['));
        var longPeptide = unmodified >= LongPeptideFitMinimum ? predictors.LongPeptide(known) : null;
        MslPredictedIrtResult? second = null;
        if (longPeptide is not null)
        {
            swapped = MslPredictedRetentionTimes.Assign(swapped, predictors.Irt, MslPredictedIrtMode.FillMissing, out var r2, longPeptide);
            second = r2;
        }
        var step = new JsonObject
        {
            ["step"] = "swap",
            ["rule"] = "every entry's time becomes its predicted iRT (ReplaceAll; up to 30 residues, any modification); then an unmodified peptide of 31-50 residues still without one takes the long-peptide predictor's (FillMissing). The .msp's minutes are discarded: each is one run's, from many runs (MSL 016)"
                + (predictors.IrtServer == "Koina" ? ". The calls: " + KoinaUse : ""),
            ["irt_model"] = predictors.IrtModel, ["irt_server"] = predictors.IrtServer,
            ["irt_entries"] = first.FromIrtPredictor, ["irt_sequences"] = first.SequencesPredicted,
            ["long_peptide_model"] = predictors.LongPeptideModel,
            ["long_peptide_entries"] = second?.FromLongPeptidePredictor,
            ["long_peptide_skipped"] = longPeptide is null
                ? $"{unmodified} unmodified peptides have an iRT; {LongPeptideFitMinimum} are needed to fit the long-peptide predictor's scale, or it could not be fitted"
                : null,
            ["without_irt"] = swapped.Count(e => !double.IsFinite(e.RetentionTime)),
        };
        return (swapped, longPeptide, step);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Step 4: the replay

    private static (string Library, JsonObject Step) Replay(string swapped, IReadOnlyList<ChainSearch> searches,
        Func<IReadOnlyList<string>, IReadOnlyList<double>> irt, Func<IReadOnlyList<string>, IReadOnlyList<double>>? longPeptide,
        MslRetentionTimeUpdateOptions? options, string work, TextWriter log)
    {
        var inv = CultureInfo.InvariantCulture;
        var fedBy = new Dictionary<string, int>(StringComparer.Ordinal);   // run key -> the version whose search fed it
        var reports = new JsonArray();
        string current = swapped;
        int written = 0;
        foreach (var s in searches)
        {
            var all = RunsOf(s.Psms);
            var runs = all.Where(r => !fedBy.ContainsKey(s.RunKey(r.RunName))).ToList();
            var unfed = new JsonArray(all.Where(r => fedBy.ContainsKey(s.RunKey(r.RunName)))
                .Select(r => (JsonNode)new JsonObject { ["run"] = r.RunName, ["fed_by_version"] = fedBy[s.RunKey(r.RunName)] }).ToArray());
            if (runs.Count == 0)
            {
                reports.Add(new JsonObject
                {
                    ["version"] = s.Version, ["accession"] = s.Accession, ["runs"] = 0, ["runs_already_fed"] = all.Count,
                    ["skipped"] = all.Count == 0 ? "no identification passed" : "every run was fed by an earlier search",
                    ["already_fed"] = unfed, ["runs_keyed_on"] = KeyedOn(s, all.Select(r => r.RunName)),
                });
                continue;
            }
            string next = Path.Combine(work, $"step-{written % 2}.msl");
            MslRetentionTimeUpdateResult result;
            using (var lib = MslLibrary.Load(current))
                result = lib.UpdateRetentionTimesAndSave(runs, irt, next, longPeptide, options);
            current = next;
            written++;
            foreach (var r in runs) fedBy[s.RunKey(r.RunName)] = s.Version;
            reports.Add(new JsonObject
            {
                ["version"] = s.Version, ["accession"] = s.Accession, ["runs"] = runs.Count, ["runs_already_fed"] = all.Count - runs.Count,
                ["already_fed"] = unfed, ["runs_keyed_on"] = KeyedOn(s, all.Select(r => r.RunName)),
                ["identifications"] = runs.Sum(r => r.Psms.Count), ["calibrated_runs"] = result.Runs.Count(r => r.Calibrated),
                ["filled"] = result.Filled, ["filled_challenged"] = result.FilledChallenged, ["confirmed"] = result.Confirmed,
                ["already_confirmed"] = result.AlreadyConfirmed, ["challenged"] = result.Challenged,
                ["replaced_second_strike"] = result.ReplacedSecondStrike, ["replaced_tiebreak"] = result.ReplacedTiebreak,
                ["inconclusive"] = result.Inconclusive, ["refused_single_run_times"] = result.RefusedSingleRunTimes,
                ["held_back"] = result.HeldBack, ["not_in_library"] = result.NotInLibrary, ["only_confirmations"] = result.OnlyConfirmations,
                ["entries_changed"] = result.EntriesChanged,
                ["run_reports"] = new JsonArray(runs.Zip(result.Runs).Select(x => (JsonNode)new JsonObject
                {
                    ["run"] = x.Second.RunName, ["psms"] = x.First.Psms.Count, ["anchors"] = x.Second.AnchorsSelected,
                    ["calibrated"] = x.Second.Calibrated, ["gate"] = x.Second.Gate,
                    ["residual_sd"] = double.IsFinite(x.Second.ResidualSd) ? Math.Round(x.Second.ResidualSd, 3) : null,
                    ["times_accepted"] = x.Second.TimesAccepted,
                }).ToArray()),
            });
            log.WriteLine($"{Now()} v{s.Version:000} {s.Accession}: {runs.Count} runs, {result.Runs.Count(r => r.Calibrated)} calibrated; filled {result.Filled.ToString("N0", inv)}, confirmed {result.Confirmed.ToString("N0", inv)}");
        }
        if (written == 0)
            throw new SearchSetupException("no search gave a run to replay: every listed search had no identification at 1%");
        var step = new JsonObject
        {
            ["step"] = "replay",
            ["rule"] = $"each search, in version order, gives its runs' identifications (Decoy/Contaminant/Target T or C, QValue <= {Threshold.ToString(CultureInfo.InvariantCulture)}, one full sequence, base sequence and charge, grouped by File Name) to mzLib MslLibrary.UpdateRetentionTimesAndSave with the swap's predictors. A run an earlier search already fed is not fed again; a run is known by its raw file's sha256 where the search's provenance gives it (a calibrated run's File Name, which ends in '-calib', is looked up without it), else by its File Name (D104; MSL 017, 021, 024; dataRepo 188). Each search counts its runs by the key used (runs_keyed_on), and lists the runs it did not feed and the version whose search fed them",
            ["options_source"] = options is null ? "mzLib's defaults" : "given",
            ["options"] = JsonSerializer.SerializeToNode(options ?? new MslRetentionTimeUpdateOptions()),
            ["counts"] = new JsonObject
            {
                ["runs"] = "this search's runs fed here",
                ["runs_already_fed"] = "this search's runs an earlier search fed (listed in already_fed)",
                ["identifications"] = "the fed runs' identifications read",
                ["calibrated_runs"] = "fed runs whose calibration onto iRT passed mzLib's gates (only these give times)",
                ["filled"] = "entries with no measured time yet (a predicted iRT, or none) that took this search's calibrated time; each entry is filled once at most, so the sum over searches counts first measurements, not entries given a first time of any kind (mzLib Filled)",
                ["filled_challenged"] = "of those, times from a single run that the prediction disagreed with: stored as measured, but challenged (mzLib FilledChallenged)",
                ["confirmed"] = "measured times newly confirmed by this search; the time becomes the mean of the two (mzLib Confirmed)",
                ["already_confirmed"] = "confirmed times this search agreed with again, unchanged (mzLib AlreadyConfirmed)",
                ["challenged"] = "measured times kept but marked, after a strong disagreement (mzLib Challenged)",
                ["replaced_second_strike"] = "challenged times replaced on a second strong disagreement (mzLib ReplacedSecondStrike)",
                ["replaced_tiebreak"] = "stored times far from the prediction replaced by a new time near it (mzLib ReplacedTiebreak)",
                ["inconclusive"] = "times between the agreement and disagreement tolerances, unchanged (mzLib Inconclusive)",
                ["refused_single_run_times"] = "single-run times refused for an entry with a stored time (mzLib RefusedSingleRunTimes)",
                ["held_back"] = "times held back because this search only confirms (mzLib HeldBack, OnlyConfirmations)",
                ["not_in_library"] = "this search's precursors (full sequence and charge) not in the library (mzLib NotInLibrary)",
                ["entries_changed"] = "library entries whose time or status changed (mzLib EntriesChanged)",
            },
            ["searches"] = reports,
        };
        return (current, step);
    }

    /// <summary>A PSM table's 1% target and contaminant identifications, grouped by run (the replay's input).</summary>
    internal static List<MslRunObservations> RunsOf(string psms)
    {
        using var r = new StreamReader(psms);
        string header = (r.ReadLine() ?? throw new SearchSetupException($"{psms} is empty")).TrimEnd('\r');
        var cols = new Columns(psms, header);
        var byRun = new Dictionary<string, List<MslRunPsm>>(StringComparer.Ordinal);
        string? line;
        while ((line = r.ReadLine()) is not null)
        {
            var c = line.TrimEnd('\r').Split('\t');
            if (c.Length <= cols.Last || c[cols.Class].Length != 1 || c[cols.Class][0] is not ('T' or 'C')) continue;
            if (!double.TryParse(c[cols.Q], NumberStyles.Float, CultureInfo.InvariantCulture, out double q) || q > Threshold) continue;
            if (c[cols.Full].Contains('|') || c[cols.Base].Contains('|') || c[cols.Charge].Contains('|')) continue;
            // MetaMorpheus writes the charge as a decimal ("3.00000"): an integer parse would drop every row.
            if (!double.TryParse(c[cols.Charge], NumberStyles.Float, CultureInfo.InvariantCulture, out double z) || z < 1 || z != Math.Round(z)) continue;
            if (!double.TryParse(c[cols.Rt], NumberStyles.Float, CultureInfo.InvariantCulture, out double minutes)) continue;
            if (!byRun.TryGetValue(c[cols.File], out var list)) byRun[c[cols.File]] = list = new List<MslRunPsm>();
            list.Add(new MslRunPsm(c[cols.Full], c[cols.Base], (int)z, minutes));
        }
        return byRun.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => new MslRunObservations(kv.Key, kv.Value)).ToList();
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Step 5: the accessions

    private static JsonObject Accessions(List<MslLibraryEntry> entries, HashSet<(string, int)> contaminantKeys, Evidence evidence,
        IReadOnlyList<string> databases)
    {
        int with = 0, shared = 0;
        foreach (var e in entries)
        {
            var map = contaminantKeys.Contains(Key(e)) ? evidence.ContaminantAccessions : evidence.TargetAccessions;
            if (map.TryGetValue(e.BaseSequence, out var set) && set.Count > 0)
            {
                e.ProteinAccession = string.Join('|', set);
                with++;
                if (set.Count > 1) shared++;
            }
            else e.ProteinAccession = "";
        }
        var empty = entries.Where(e => e.ProteinAccession.Length == 0).ToList();
        var (filled, stillEmpty, proteins) = FillFromDatabases(empty, databases);
        return new JsonObject
        {
            ["step"] = "accessions",
            ["rule"] = $"each entry takes the union of the Accession values of its base sequence's identifications at QValue <= {Threshold.ToString(CultureInfo.InvariantCulture)} in the listed searches, of its own class (chain entries from target rows, contaminant entries from contaminant rows; a row with one Base Sequence, whatever its Full Sequence), sorted and joined with '|'. An entry still without one takes every protein of the databases whose sequence contains its base sequence exactly (I and L distinct; dataRepo PXR-R89)",
            ["with_accession"] = with, ["shared_between_proteins"] = shared,
            ["without_before_databases"] = empty.Count, ["filled_from_databases"] = filled, ["still_without"] = stillEmpty,
            ["databases"] = new JsonArray(databases.Select(d => (JsonNode)new JsonObject { ["path"] = d, ["sha256"] = Sha256(d) }).ToArray()),
            ["database_proteins"] = proteins,
        };
    }

    /// <summary>Gives each entry every protein of <paramref name="databases"/> (UniProt XML, entry by its first accession)
    /// whose sequence contains its base sequence.</summary>
    internal static (int Filled, int StillEmpty, int Proteins) FillFromDatabases(IReadOnlyList<MslLibraryEntry> entries, IReadOnlyList<string> databases)
    {
        if (entries.Count == 0) return (0, 0, 0);
        // Every protein's sequence, joined with a separator so no match spans two proteins.
        var accessions = new List<string>();
        var starts = new List<int>();
        var all = new StringBuilder();
        foreach (string db in databases)
        {
            using var reader = XmlReader.Create(db, new XmlReaderSettings { IgnoreWhitespace = true, DtdProcessing = DtdProcessing.Ignore });
            string? accession = null;
            reader.MoveToContent();
            // ReadElementContentAsString leaves the reader on the next node, so it must not be read past (the trial's
            // FillAccessionsFromDatabase.cs did, which skipped the element after the first accession: harmless there,
            // where a name or second accession follows, but a sequence directly after one accession was lost).
            while (!reader.EOF)
            {
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "entry") accession = null;
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "accession" && accession is null)
                {
                    accession = reader.ReadElementContentAsString().Trim();
                    continue;
                }
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "sequence" && accession is not null && reader.Depth == 2)
                {
                    accessions.Add(accession);
                    starts.Add(all.Length);
                    all.Append(reader.ReadElementContentAsString().Where(char.IsLetter).ToArray()).Append('#');
                    continue;
                }
                reader.Read();
            }
        }
        string text = all.ToString();
        int ProteinAt(int offset) { int i = starts.BinarySearch(offset); return i >= 0 ? i : ~i - 1; }
        var cache = new Dictionary<string, string>(StringComparer.Ordinal);
        int filled = 0, stillEmpty = 0;
        foreach (var e in entries)
        {
            if (!cache.TryGetValue(e.BaseSequence, out string? found))
            {
                var set = new SortedSet<string>(StringComparer.Ordinal);
                for (int at = text.IndexOf(e.BaseSequence, StringComparison.Ordinal); at >= 0; at = text.IndexOf(e.BaseSequence, at + 1, StringComparison.Ordinal))
                    set.Add(accessions[ProteinAt(at)]);
                cache[e.BaseSequence] = found = string.Join('|', set);
            }
            e.ProteinAccession = found;
            if (found.Length > 0) filled++; else stillEmpty++;
        }
        return (filled, stillEmpty, accessions.Count);
    }

    // ---------------------------------------------------------------------------------------------------------------

    private static string Now() => DateTime.UtcNow.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    internal static string Sha256(string path)
    {
        using var s = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();
    }

    private static string MzLibVersion() =>
        typeof(MslLibrary).Assembly.GetName().Version?.ToString(3) ?? "unknown";
}
