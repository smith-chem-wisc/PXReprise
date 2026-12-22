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
using PXReprise.Cli;
using PXReprise.Provenance;
using Readers;
using Readers.SpectralLibrary;

namespace PXReprise.Search;

/// <summary>
/// A DIA search's library, built from a DDA spectral library chain and the searches that built it (PR-D2,
/// <c>design/PLAN_dia-1.md</c>; D102, D104). Its steps:
/// <list type="number">
/// <item><b>The searches</b> (<see cref="SearchesOf"/>): every search that wrote or updated the chain, in version order,
/// less the deposits a repair took out, each read from the folder it ran in.</item>
/// <item><b>The contaminant library:</b> MetaMorpheus leaves contaminant PSMs out of every library it writes (1.1.16
/// <c>PostSearchAnalysisTask.cs:1907</c>), so the chain holds none. The same searches' contaminant rows at 1% give one,
/// each run once, the best PSM per full sequence and charge, made as <see cref="LibraryFromPsms"/> makes a spectrum.</item>
/// <item><b>The targets:</b> the chain's current <c>.msp</c> plus the contaminant spectra it lacks (the chain's entry is
/// kept for a precursor in both), all measured spectra of one fragmentation type.</item>
/// <item><b>The accessions:</b> each entry takes the union of the accessions of its base sequence's 1% identifications, of
/// its own class (targets from target rows, contaminants from contaminant rows); a target still without one takes every
/// protein of the given databases that contains its base sequence (dataRepo PXR-R89).</item>
/// <item><b>The decoys and the prediction</b> (<see cref="DiaPrediction"/>, decision 0149): one permuted decoy per target, and
/// every spectrum and time predicted on this computer, at each collision energy asked for. Nothing is sent to a server.</item>
/// </list>
/// The measured spectra and times choose the targets and are then dropped, so the swap to Koina's iRT and the replay of
/// measured times (D104) that earlier builds made are gone. The build record
/// (<c>.msl.json</c> beside the library) holds every step inline, as dataRepo asked (PXR-R92, our 186): a bundle copies
/// only the record its search names.
/// </summary>
public static class DiaLibrary
{
    public const string Schema = "pxreprise-dia-library-build/2";

    /// <summary>The identifications a step reads: q-value at most this.</summary>
    public const double Threshold = 0.01;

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
        /// How the contaminant read knows a run: its raw file's sha256 where the provenance gives it (two deposits'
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

    /// <summary>What to build: the chain's version and file, its searches, the databases for the accession fill, and the
    /// collision energies, one library each.</summary>
    public sealed record Request(string Chain, int ChainVersion, string ChainMsp, string? ChainSha256,
        IReadOnlyList<ChainSearch> Searches, JsonArray SearchesSkipped, IReadOnlyList<string> Databases,
        IReadOnlyList<int> Energies, string OutputDirectory);

    /// <summary>The library of one collision energy and its record, as named in <paramref name="outputDirectory"/>.</summary>
    public static (string Library, string Record) OutputPaths(string outputDirectory, string chain, int version, int nce)
    {
        string lib = Path.Combine(Path.GetFullPath(outputDirectory), $"{chain}.v{version:000}.dia-nce{nce}.msl");
        return (lib, lib + ".json");
    }

    /// <summary>The energies of <c>--nce 27,30</c>: whole normalized collision energies, each once.</summary>
    public static IReadOnlyList<int> ParseEnergies(string named)
    {
        var energies = named.Split(',', StringSplitOptions.TrimEntries).Select(n =>
            int.TryParse(n, NumberStyles.None, CultureInfo.InvariantCulture, out int nce) && nce is >= 10 and <= 60 ? nce
                : throw new UsageException($"--nce {named}: '{n}' is not a normalized collision energy, a whole number from 10 to 60")).ToList();
        return energies.Distinct().Count() == energies.Count ? energies : throw new UsageException($"--nce {named} names an energy twice");
    }

    /// <summary>
    /// The verb: the chain <paramref name="chain"/> of the registry in <paramref name="root"/>, at its current version or
    /// at <paramref name="version"/>, with the searches that built it up to there.
    /// </summary>
    public static JsonObject FromRegistry(string root, string chain, int? version, IReadOnlyList<string> databases, string outputDirectory,
        IReadOnlyList<int> energies, DiaPrediction.Models models, TextWriter? log = null)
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
        return Build(new Request(chain, at, msp, (string?)record["sha256"], listed, skipped, databases, energies, outputDirectory),
            models, log);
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
    /// Builds one library and its record per energy in <see cref="Request.OutputDirectory"/>, never over an existing file.
    /// A step that fails leaves no part of a library behind; an energy already finished stays.
    /// </summary>
    public static JsonObject Build(Request request, DiaPrediction.Models models, TextWriter? log = null)
    {
        log ??= TextWriter.Null;
        var clock = Stopwatch.StartNew();
        string outputDirectory = Path.GetFullPath(request.OutputDirectory);
        foreach (int nce in request.Energies)
        {
            var (library, recordPath) = OutputPaths(outputDirectory, request.Chain, request.ChainVersion, nce);
            if (DiaSearch.MarksContaminant(library))
                throw new UsageException($"{library} contains \"contaminant\" or \"crap\": MetaMorpheus would flag the library as a contaminant database. Choose another --out");
            if (File.Exists(library) || File.Exists(recordPath))
                throw new SearchSetupException($"{library} or its record exists already; a library is never written over. Move it aside to build it again");
        }
        if (request.Searches.Count == 0)
            throw new SearchSetupException($"{request.Chain} v{request.ChainVersion:000}: no search that built the chain can be read, so its targets have no accessions");
        if (request.ChainSha256 is { } want && Sha256(request.ChainMsp) is var have && have != want)
            throw new SearchSetupException($"{request.ChainMsp} has sha256 {have}, but the registry recorded {want}: the chain's file changed on disk");

        Directory.CreateDirectory(outputDirectory);
        string work = Path.Combine(outputDirectory, $".dia-build-{Guid.NewGuid():N}");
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

            steps.Add(Accessions(entries, contaminantKeys, evidence, request.Databases));

            // Written and read back, so the order the decoys are drawn in is the file's, as in the benchmark.
            string targets = Path.Combine(work, "targets.msl");
            MslLibrary.Save(targets, entries);
            int entryCount = entries.Count, contaminants = contaminantKeys.Count;
            int withoutAccession = entries.Count(e => string.IsNullOrEmpty(e.ProteinAccession));
            entries.Clear();   // a chain's spectra are gigabytes, and the prediction needs none of them

            string chainSha = request.ChainSha256 ?? Sha256(request.ChainMsp);
            var libraries = new JsonArray();
            foreach (var w in DiaPrediction.Write(targets, request.Energies, models, nce => Path.Combine(work, $"nce{nce}.msl"), log))
            {
                var (library, recordPath) = OutputPaths(outputDirectory, request.Chain, request.ChainVersion, w.Nce);
                var record = new JsonObject
                {
                    ["schema"] = Schema,
                    ["library"] = new JsonObject
                    {
                        ["path"] = library, ["sha256"] = Sha256(w.Path), ["entries"] = w.Targets + w.Decoys,
                        ["targets"] = w.Targets, ["decoys"] = w.Decoys,
                        ["nce"] = w.Nce, ["dissociation_type"] = nameof(DissociationType.HCD),
                    },
                    ["chain"] = new JsonObject
                    {
                        ["key"] = request.Chain, ["version"] = request.ChainVersion, ["msp"] = request.ChainMsp, ["sha256"] = chainSha,
                    },
                    ["built_by"] = new JsonObject
                    {
                        ["pxreprise"] = RunRecord.Versions()["pxreprise"], ["mzlib"] = MzLibVersion(),
                        ["host"] = Environment.MachineName, ["finished_utc"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),
                        ["seconds"] = Math.Round(clock.Elapsed.TotalSeconds),
                    },
                    ["steps"] = new JsonArray(steps.Select(s => s!.DeepClone()).Append(w.Step).ToArray()),
                };
                string recordPartial = Path.Combine(work, "record.json");
                File.WriteAllText(recordPartial, record.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = Envelope.Json.Encoder }) + "\n");
                File.Move(w.Path, library);
                File.Move(recordPartial, recordPath);
                log.WriteLine($"{Now()} wrote {library}");
                libraries.Add(new JsonObject { ["nce"] = w.Nce, ["library"] = library, ["record"] = recordPath, ["targets"] = w.Targets, ["decoys"] = w.Decoys });
            }

            return new JsonObject
            {
                ["chain"] = request.Chain, ["chain_version"] = request.ChainVersion,
                ["targets_in"] = entryCount, ["contaminant_entries"] = contaminants, ["without_accession"] = withoutAccession,
                ["searches_read"] = request.Searches.Count, ["searches_skipped"] = request.SearchesSkipped.Count,
                ["libraries"] = libraries,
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
                    // Every run with an identification at 1% counts as this search's, whether or not it holds a contaminant.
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
                // Each run once: a later search's contaminant rows of a run read here are not read again.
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
            e.DissociationType = DissociationType.HCD;
        }
        var step = new JsonObject
        {
            ["step"] = "targets",
            ["rule"] = "the chain's .msp (mzLib MslConverter.FromMspFile) plus each contaminant spectrum whose full sequence and charge the chain lacks (the chain's entry is kept for a precursor in both); their measured spectra and times are not used further",
            ["chain_entries"] = chainEntries, ["reader_warnings"] = warnings.Count,
            ["contaminant_entries"] = contaminantKeys.Count, ["contaminant_in_chain"] = inBoth, ["contaminant_unconvertible"] = refused,
            ["entries"] = entries.Count,
        };
        return (entries, contaminantKeys, step);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Step 3: the accessions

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
