using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using PXReprise.Cli;
using PXReprise.Provenance;
using Readers;
using UsefulProteomicsDatabases;

namespace PXReprise.Fetch;

/// <summary>The MassIVE calls a fetch and the batch's screen make, behind an interface so tests run offline (the MassIVE source, 4b).</summary>
public interface IMassiveFiles
{
    /// <summary>Every entry below the dataset's folder on MassIVE's FTP server, subfolders and updates included, each with
    /// its exact size. mzLib never returns an empty listing: one that fails, comes back cut short or lists nothing throws.</summary>
    Task<IReadOnlyList<MassiveFile>> ListFilesAsync(string accession, CancellationToken ct);

    /// <summary>One file below <paramref name="dir"/>, at its path below the dataset (<c>raw/a/x.raw</c> lands in
    /// <c>dir/raw/a/x.raw</c>), checked against its size. A copy already there at the listed size is kept.</summary>
    Task<string> DownloadAsync(MassiveFile file, string dir, CancellationToken ct);

    /// <summary>The dataset's record (title, summary, species, instruments, modifications), or null when MassIVE has none.</summary>
    Task<MassiveDataset?> TryGetDatasetAsync(string accession, CancellationToken ct);
}

/// <summary>mzLib's <see cref="MassiveClient"/>. A client runs one FTP operation at a time, so each download has its own
/// client, and so its own connection: parallel downloads stay parallel.</summary>
public sealed class MassiveFiles : IMassiveFiles
{
    public async Task<IReadOnlyList<MassiveFile>> ListFilesAsync(string accession, CancellationToken ct)
    {
        using var client = new MassiveClient();
        return await client.GetDatasetFilesAsync(accession, ct).ConfigureAwait(false);
    }

    public async Task<string> DownloadAsync(MassiveFile file, string dir, CancellationToken ct)
    {
        using var client = new MassiveClient();
        return await client.DownloadFileAsync(file, dir, overwrite: false, ct).ConfigureAwait(false);
    }

    public async Task<MassiveDataset?> TryGetDatasetAsync(string accession, CancellationToken ct)
    {
        using var client = new MassiveClient();
        return (await client.TryGetDatasetAsync(accession, ct).ConfigureAwait(false)).Dataset; // null when not found
    }
}

/// <summary>
/// The MassIVE source, part 4b, and jPOST's (decision 0159; the <see cref="RepositoryHost"/> says which, and jPOST's fields are
/// <c>jpost_*</c>): a deposit the repository hosts, fetched as <see cref="FetchStage"/> fetches one from PRIDE, into
/// the same folders and the same manifest and provenance shape, so the QC, the search and datarepo read it unchanged.
/// <list type="bullet">
/// <item>Runs are mzLib's (<see cref="MassiveRuns.Of"/>): only single-file vendor runs ending in the request's extension
/// are fetched. Folder runs (Bruker <c>.d</c>, Waters <c>.raw</c>) and other vendors are counted and flagged.</item>
/// <item><c>02_fetch/spectra/</c> stays flat, as every reader of it needs. mzLib keeps the dataset's sub-path, so files
/// are downloaded below <c>02_fetch/massive/</c> and moved into <c>spectra/</c>. A raw file name in two folders refuses
/// the deposit before anything is downloaded: downstream a run is known by its file name.</item>
/// <item>MassIVE gives no checksum. mzLib checks each file against the listing's size, the server's SIZE and MDTM, and
/// the bytes written; this fetch adds its own SHA-256, as for PRIDE. No repository checksum is claimed.</item>
/// <item>Every manifest field a reader requires keeps its name (<c>accession</c>, <c>rest_raw_count</c>, <c>files</c>,
/// <c>name</c>, <c>sha256</c>, <c>file</c>), <c>category</c> is written <c>RAW</c> (datarepo drops an entry whose category
/// is null), and MassIVE's own facts carry MassIVE's names (<c>massive_path</c>, <c>massive_size_bytes</c>), never a
/// <c>pride_*</c> one.</item>
/// <item>A question's file replacement is refused: it is matched to PRIDE's SHA-1, which MassIVE has no counterpart for.
/// Aspera, Globus and PRIDE's SHA-1s are PRIDE's, and are not used.</item>
/// </list>
/// </summary>
public static class MassiveFetch
{
    /// <summary>MassIVE's name in <c>hosting_repository</c>, as ProteomeXchange gives it, and in this fetch's records.</summary>
    public static string Repository => RepositoryHost.Massive.Name;

    /// <summary>The folder below <c>02_fetch</c> that mzLib downloads into before a file is moved into <c>spectra/</c>.</summary>
    public const string StagingFolder = "massive";

    public static async Task<JsonObject> RunAsync(FetchRequest r, IMassiveFiles massive, CancellationToken ct, Action<string>? log = null, RepositoryHost? host = null)
    {
        host ??= RepositoryHost.Massive;
        string outDir = Path.GetFullPath(r.OutDir);
        Directory.CreateDirectory(outDir);
        string paramsFile = Path.Combine(outDir, "params.json");
        File.WriteAllText(paramsFile, JsonSerializer.Serialize(r, Envelope.Json));
        var prov = new AgingProvenance("fetch", r.WorkRoot, paramsFile,
            JsonSerializer.SerializeToNode(new { repository = host.Key, pick = FetchStage.Snake(r.Pick), max_files = r.MaxFiles,
                max_file_mb = r.MaxFileMb, extension = r.Extension, parallel_downloads = r.ParallelDownloads, max_attempts = r.MaxAttempts })!, null);
        prov.Set("accession", (JsonNode)r.Accession);
        prov.Set("repository", (JsonNode)host.Name);
        // A split search's key (PXD027754-mouse) names the search; the repository is asked for the deposit.
        string deposit = Config.SearchKey.Accession(r.Accession);
        if (deposit != r.Accession) prov.Set("deposit_accession", (JsonNode)deposit);
        string discover = Path.Combine(Path.GetDirectoryName(outDir)!, "..", "01_discover", "provenance.json");
        if (File.Exists(discover)) prov.Upstream(discover);
        prov.Command(new[] { host == RepositoryHost.Massive ? "mzLib.MassiveClient.GetDatasetFilesAsync" : "PXReprise.JPostFiles.ListFilesAsync", deposit });
        var flags = new List<string>();

        var (listing, nListing) = await FetchStage.ListWithRetry(async () => (await massive.ListFilesAsync(deposit, ct).ConfigureAwait(false)).ToList(),
            Math.Min(r.MaxAttempts, 4), r.ListingBackoff, ct).ConfigureAwait(false);
        prov.Set("listing_attempts", (JsonNode)nListing);
        if (nListing > 1) flags.Add($"listing_retried: x{nListing}");
        string msv = listing.Count > 0 ? listing[0].DatasetAccession : "";
        prov.Set(host.AccessionField, (JsonNode)msv);

        var (raws, others) = Runs(listing, r.Extension);
        int nRuns = raws.Count + others.Count;
        prov.Set(host.Key + "_runs", new JsonObject { ["listed"] = nRuns, ["fetchable"] = raws.Count, ["not_fetched"] = others.Count });
        if (others.Count > 0)
            flags.Add($"runs_not_fetched: {others.Count} of {nRuns} run(s) are not single {r.Extension} files ({Kinds(others)}); only {r.Extension} runs are fetched");

        int nDeposit = raws.Count;
        if (r.Select is { } sel)
        {
            // The question's choice of runs (D28), as for PRIDE: by file name, before any other rule.
            raws = raws.Where(f => sel.Keeps(f.FileName)).ToList();
            prov.Set("question_file_selection", new JsonObject { ["reason"] = sel.Reason, ["selected"] = raws.Count, ["of"] = nDeposit });
            flags.Add($"subset_by_question: {raws.Count} of {nDeposit} raw files, chosen by the question ({sel.Reason})");
        }
        // Windows folds case, so two names differing only by case would collide on disk too.
        var repeated = raws.GroupBy(f => f.FileName, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).ToList();
        if (repeated.Count > 0)
            throw new InvalidDataException($"{r.Accession}: {host.Name} holds {repeated.Count} raw file name(s) in more than one folder ("
                + string.Join("; ", repeated.Select(g => string.Join(" and ", g.Select(f => f.Path))))
                + "). A run is known by its file name from the fetch on, so a person chooses which to search (an [exceptions] selection)");
        int nListed = raws.Count;
        raws = raws.Where(f => f.SizeBytes <= (long)r.MaxFileMb * 1_000_000).ToList();
        int nOversize = nListed - raws.Count;
        var chosen = FetchStage.Choose(raws, r.Pick, r.MaxFiles, f => f.FileName, f => f.SizeBytes ?? 0);
        prov.Set("raw_files_listed", (JsonNode)nListed);
        prov.Set("raw_files_chosen", (JsonNode)chosen.Count);
        if (chosen.Count < nListed)
            flags.Add($"subset_of_deposit: {chosen.Count} of {nListed} raw files (pick={FetchStage.Snake(r.Pick)}"
                      + (nOversize > 0 ? $", {nOversize} above max_file_mb={r.MaxFileMb}" : "") + "); results describe this subset, not the experiment");
        if (chosen.FirstOrDefault(f => r.Replace?.ContainsKey(f.FileName) == true) is { } replaced)
            throw new InvalidDataException($"{replaced.FileName}: the question replaces it, but a replacement is matched to PRIDE's SHA-1, and {host.Name} "
                + "gives no checksum to match it to. A person decides (drop the replacement, or the file)");

        var sdrfs = listing.Where(f => f.IsDepositedSdrf()).ToList();
        var sdrfRepeated = sdrfs.GroupBy(f => f.FileName, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).SelectMany(g => g).ToList();
        if (sdrfRepeated.Count > 0)
        {
            flags.Add($"sdrf_name_repeated: {string.Join(", ", sdrfRepeated.Select(f => f.Path))} (one name in more than one folder; none of them fetched)");
            sdrfs = sdrfs.Except(sdrfRepeated).ToList();
        }

        string spectraDir = Path.Combine(outDir, "spectra"), metaDir = Path.Combine(outDir, "metadata"), staging = Path.Combine(outDir, StagingFolder);
        Directory.CreateDirectory(spectraDir);
        string manifestFile = Path.Combine(outDir, "fetch_manifest.json");
        // A chosen raw that is not on disk and has a calibrated stand-in is not fetched again (v0.4.45), as for PRIDE.
        var earlier = r.Calibrated ?? new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        var standIn = chosen.Where(f => earlier.ContainsKey(f.FileName) && !File.Exists(Path.Combine(spectraDir, f.FileName)))
            .Select(f => f.FileName).ToHashSet(StringComparer.Ordinal);
        r.Floor?.Check(chosen.Where(f => !standIn.Contains(f.FileName)).Sum(f => StillToFetch(f, spectraDir)), $"{r.Accession}'s {chosen.Count} raw file(s)");
        prov.Command(new[] { host == RepositoryHost.Massive ? "mzLib.MassiveClient.DownloadFileAsync" : "mzLib.PrideArchiveClient.DownloadFileAsync" }.Concat(chosen.Where(f => !standIn.Contains(f.FileName)).Concat(sdrfs).Select(f => f.Path))
            .Append("overwrite=False"));
        var results = new (string Path, double Seconds, int Attempts)[chosen.Count];
        int done = 0;
        using (var gate = new SemaphoreSlim(Math.Max(1, r.ParallelDownloads)))
        {
            await Task.WhenAll(chosen.Select(async (f, i) =>
            {
                await gate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    if (standIn.Contains(f.FileName))
                    {
                        results[i] = (Path.Combine(spectraDir, f.FileName), 0, 0);
                        log?.Invoke($"{Interlocked.Increment(ref done)} of {chosen.Count} done: {f.FileName} has a calibrated stand-in (not fetched again)");
                        return;
                    }
                    r.Floor?.Check(StillToFetch(f, spectraDir), f.FileName);
                    results[i] = await DownloadWithRetry(massive, f, spectraDir, staging, r.MaxAttempts, r.Backoff, ct, r.StallAfter, log, host: host).ConfigureAwait(false);
                    r.OnFileReady?.Invoke(results[i].Path);
                    var (_, s, a) = results[i];
                    log?.Invoke($"{Interlocked.Increment(ref done)} of {chosen.Count} done: {f.FileName} {f.SizeBytes / 1e6:0} MB in {s:0} s" + (a > 1 ? $", attempt {a}" : ""));
                }
                finally
                {
                    if (results[i].Path is not null) r.OnProgress?.Invoke(results.Count(x => x.Path is not null), chosen.Count);
                    gate.Release();
                }
            })).ConfigureAwait(false);
        }
        var seconds = new JsonObject();
        var attempts = new JsonObject();
        for (int i = 0; i < chosen.Count; i++) { seconds[chosen[i].FileName] = results[i].Seconds; attempts[chosen[i].FileName] = results[i].Attempts; }
        prov.Set("download_seconds", seconds);
        prov.Set("download_attempts", attempts);
        prov.Set("max_attempts", (JsonNode)r.MaxAttempts);
        prov.Set("parallel_downloads", (JsonNode)r.ParallelDownloads);
        var retried = chosen.Select((f, i) => (f.FileName, results[i].Attempts)).Where(x => x.Attempts > 1).OrderBy(x => x.FileName, StringComparer.Ordinal).ToList();
        if (retried.Count > 0)
            flags.Add($"download_retried: {retried.Count} of {chosen.Count} files needed more than one attempt ({string.Join(", ", retried.Select(x => $"{x.FileName} x{x.Attempts}"))})");

        var gotSdrf = new List<string>();
        foreach (var s in sdrfs)
            gotSdrf.Add((await DownloadWithRetry(massive, s, metaDir, staging, r.MaxAttempts, r.Backoff, ct, r.StallAfter, log, host: host).ConfigureAwait(false)).Path);
        // Nothing is left below the staging folder once every file has moved; a partial from a failed file keeps it.
        if (Directory.Exists(staging) && !Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories).Any())
            Directory.Delete(staging, recursive: true);

        var sha256 = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var files = new JsonArray();
        for (int i = 0; i < chosen.Count; i++)
        {
            var f = chosen[i];
            if (standIn.Contains(f.FileName))
            {
                var kept = (JsonObject)earlier[f.FileName].DeepClone();
                kept["calibrated_stand_in"] = true;
                files.Add(kept);
                continue;
            }
            files.Add(new JsonObject
            {
                ["file"] = results[i].Path, ["name"] = f.FileName, [host.Key + "_path"] = f.Path, [host.Key + "_size_bytes"] = f.SizeBytes,
                ["local_size_bytes"] = new FileInfo(results[i].Path).Length, ["sha256"] = sha256[results[i].Path] = FetchStage.Sha(results[i].Path),
                // datarepo keeps a manifest entry only when its category is RAW; a null drops it, and its SHA-256 with it.
                ["category"] = "RAW",
            });
        }
        var manifest = new JsonObject
        {
            // rest_raw_count is PRIDE's name for the raw files this fetch is responsible for (after the question's
            // selection), kept because the batch reads it by that name.
            ["accession"] = r.Accession, ["repository"] = host.Name, [host.AccessionField] = msv,
            ["rest_raw_count"] = nListed, ["deposit_raw_count"] = nDeposit,
            ["files"] = files, ["sdrf"] = new JsonArray(gotSdrf.Select(n => (JsonNode?)n).ToArray()),
        };
        File.WriteAllText(manifestFile, manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        if (standIn.Count > 0)
            prov.Set("calibrated_stand_ins", new JsonArray(standIn.Order(StringComparer.Ordinal).Select(n => (JsonNode?)n).ToArray()));
        prov.Note($"{host.Name} gives no checksum for its files. {host.SizeCheck}; the sha256 of each file is this fetch's own, taken after the "
                  + "download. No repository checksum is claimed, so the manifest has no pride_checksum.");
        foreach (var (p, _, _) in results.Where(x => !standIn.Contains(Path.GetFileName(x.Path)))) prov.Output(p, sha256[p]);
        foreach (string s in gotSdrf) prov.Output(s);
        prov.Output(manifestFile);
        if (flags.Count > 0) prov.Set("flags", new JsonArray(flags.Select(x => (JsonNode?)x).ToArray()));
        prov.Write(outDir);
        return manifest;
    }

    /// <summary>A listing's runs (<see cref="MassiveRuns.Of"/>), in two: the single-file vendor runs ending in
    /// <paramref name="extension"/>, which a fetch takes, and every other run.</summary>
    internal static (List<MassiveFile> Fetchable, List<MassiveRun> Others) Runs(IReadOnlyList<MassiveFile> listing, string extension)
    {
        bool Fetchable(MassiveRun run) => run.Kind == MassiveRunKind.Vendor && !run.IsFolder
                                         && run.Primary!.FileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase);
        var runs = MassiveRuns.Of(listing);
        return (runs.Where(Fetchable).Select(run => run.Primary!).ToList(), runs.Where(run => !Fetchable(run)).ToList());
    }

    /// <summary>Runs that are not fetched, counted by kind: "2 vendor .wiff, 5 vendor folder .d".</summary>
    internal static string Kinds(IEnumerable<MassiveRun> others) =>
        string.Join(", ", others.GroupBy(Kind).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Count()} {g.Key}"));

    /// <summary>One small file (an SDRF) into <paramref name="dir"/> under its own name, outside a fetch.</summary>
    internal static async Task<string> DownloadOneAsync(IMassiveFiles massive, MassiveFile file, string dir, CancellationToken ct)
    {
        string staging = Path.Combine(dir, StagingFolder), target = Path.Combine(dir, file.FileName);
        File.Move(await massive.DownloadAsync(file, staging, ct).ConfigureAwait(false), target, overwrite: true);
        Directory.Delete(staging, recursive: true);
        return target;
    }

    /// <summary>A run that is not fetched, by what it is: "vendor folder .d", "vendor .wiff", "peaklist .mgf", "archive .zip".</summary>
    private static string Kind(MassiveRun run)
    {
        string leaf = run.FileName;
        string ext = Path.GetExtension(leaf).ToLowerInvariant();
        if (ext is ".zip" or ".gz") ext = Path.GetExtension(Path.GetFileNameWithoutExtension(leaf)).ToLowerInvariant() + ext;
        return $"{run.Kind.ToString().ToLowerInvariant()}{(run.IsFolder ? " folder" : "")} {(ext.Length == 0 ? "(no extension)" : ext)}";
    }

    /// <summary>What a file still adds to the disk: all of it, less a copy already in place.</summary>
    internal static long StillToFetch(MassiveFile f, string targetDir)
    {
        string p = Path.Combine(targetDir, f.FileName);
        return Math.Max(0, (f.SizeBytes ?? 0) - (File.Exists(p) ? new FileInfo(p).Length : 0));
    }

    /// <summary>Where mzLib writes <paramref name="f"/> below <paramref name="staging"/>: its path below the dataset.</summary>
    internal static string StagedPath(MassiveFile f, string staging) =>
        Path.Combine(new[] { Path.GetFullPath(staging) }.Concat(f.Path.Split('/')).ToArray());

    /// <summary>
    /// One file into <paramref name="targetDir"/> under its own name, retried on transient failures. A file already there
    /// at the listed size is kept (the repository gives nothing more to check it by); one of another size is deleted and
    /// fetched again. mzLib downloads below <paramref name="staging"/>, resuming its own <c>.partial</c>; the stall watch
    /// reads that <c>.partial</c>.
    /// </summary>
    internal static async Task<(string Path, double Seconds, int Attempts)> DownloadWithRetry(IMassiveFiles massive, MassiveFile f, string targetDir,
        string staging, int attempts, TimeSpan backoff, CancellationToken ct, TimeSpan stallAfter = default, Action<string>? log = null,
        TimeSpan? poll = null, TimeSpan? abandonGrace = null, RepositoryHost? host = null)
    {
        host ??= RepositoryHost.Massive;
        var sw = Stopwatch.StartNew();
        Directory.CreateDirectory(targetDir);
        string target = Path.Combine(targetDir, f.FileName);
        long size = f.SizeBytes ?? 0;
        Exception? last = null;
        for (int a = 1; a <= attempts; a++)
        {
            if (File.Exists(target))
            {
                long had = new FileInfo(target).Length;
                if (had == size) return (target, Math.Round(sw.Elapsed.TotalSeconds, 1), a);
                log?.Invoke($"{f.FileName} on disk is {had:N0} bytes, {host.Name} lists {size:N0}: deleted, downloading again");
                File.Delete(target);
            }
            var transfer = Stopwatch.StartNew();
            try
            {
                string staged = await FetchStage.Watched(t => massive.DownloadAsync(f, staging, t), f.FileName, StagedPath(f, staging) + ".partial",
                    stallAfter, poll ?? TimeSpan.FromSeconds(15), abandonGrace ?? TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
                long got = new FileInfo(staged).Length;
                if (got != size)
                {
                    File.Delete(staged);
                    throw new HttpIOException(HttpRequestError.ResponseEnded, $"{f.FileName}: received {got:N0} bytes, {host.Name} lists {size:N0}");
                }
                File.Move(staged, target);
                log?.Invoke($"{f.FileName} arrived from {host.Server} (attempt {a}): {got / 1048576.0:F0} MB in {transfer.Elapsed.TotalSeconds:F0} s, size checked by mzLib");
                return (target, Math.Round(sw.Elapsed.TotalSeconds, 1), a);
            }
            catch (Exception e) when (FetchStage.IsTransient(e))
            {
                last = e;
                log?.Invoke($"retry {f.FileName} attempt {a} of {attempts}: {FetchStage.Describe(e)}");
                if (a < attempts) await Task.Delay(backoff * a, ct).ConfigureAwait(false);
            }
        }
        throw new HttpRequestException($"{f.FileName}: {attempts} attempts all failed; last error: {(last is null ? "none" : FetchStage.Describe(last))}", last);
    }
}
