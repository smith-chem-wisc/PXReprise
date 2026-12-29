using PXReprise.Cli;

namespace PXReprise.Config;

/// <summary>
/// Where things live on THIS machine: the work root (the shared corpus), the prepared databases, each MetaMorpheus
/// release's CMD, its settings directory, and how many threads a search may use. Nothing here changes a result, so
/// none of it belongs in a profile; all of it is recorded in provenance.
/// </summary>
public sealed record Machine(
    string SourceFile,
    string WorkRoot,
    string DatabaseDir,
    IReadOnlyDictionary<string, string> MetaMorpheus,
    string MetaMorpheusSettingsRoot,
    int MaxThreads,
    string Dotnet,
    bool AcceptThermoLicence,
    string SpectralLibraryRoot = "",
    double MinFreeGb = 250,
    string? DataRepo = null,
    int FetchAttempts = 8,
    int ParallelDownloads = 4,
    string? QcPython = null,
    int FetchPasses = 3,
    double PassWaitMinutes = 30,
    double SearchTimeoutHours = 48,
    double SearchStallMinutes = 90,
    string? DotnetRoot = null,
    double FetchStallMinutes = 5,
    int SearchSlots = 1,
    int CatchUpEvery = 0,
    string? AsperaAscp = null,
    string? AsperaKey = null,
    int AsperaAttempts = 3,
    string PrideHttps = "globus",
    DepositLimits? DepositLimits = null,
    double? ProbeSearchMinutes = null,
    WorkerConfig? Worker = null,
    WorkersConfig? Workers = null,
    bool DeleteRawAfterCalibration = true,
    bool DeliverSplitDeposits = false,
    bool OutputSdrfReadOnly = true,
    string? SpectralLibraryRemote = null,
    bool Differential = true,
    PtmQtlConfig? PtmQtl = null,
    string TempDir = "",
    string? PrositWeights = null,
    IReadOnlyList<Search.DiaLibraryFile>? DiaLibraries = null)
{
    /// <summary>The environment variable that holds the shared bucket's name (2026-11-13).</summary>
    public const string BucketVariable = "PXR_S3_BUCKET";

    /// <summary>Replaces <c>$PXR_S3_BUCKET</c> in a remote with <paramref name="bucket"/>, so a committed machine file never
    /// holds the bucket's name. A remote that uses the variable while it is unset is refused; one that does not use it is
    /// returned as written.</summary>
    internal static string? ExpandBucket(string file, string? remote, string? bucket)
    {
        const string token = "$" + BucketVariable;
        if (remote is null || !remote.Contains(token, StringComparison.Ordinal)) return remote;
        if (string.IsNullOrWhiteSpace(bucket))
            throw new ConfigException(file, $"'spectral_library_remote' names ${BucketVariable}, which is not set on this machine");
        return remote.Replace(token, bucket.Trim(), StringComparison.Ordinal);
    }

    public static Machine Load(string file)
    {
        file = Path.GetFullPath(file);
        var root = TomlSection.Load(file);
        string workRoot = root.RequiredString("work_root");
        string dbDir = root.OptionalString("database_dir") ?? Path.Combine(workRoot, "db");
        var mm = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var mmTable = root.RequiredTable("metamorpheus");
        foreach (string release in mmTable.Keys.ToList()) mm[release] = mmTable.RequiredString(release);
        mmTable.RefuseUnknownKeys();
        string settings = root.OptionalString("metamorpheus_settings_root") ?? Path.Combine(workRoot, "mm_settings");
        int threads = checked((int)(root.OptionalInteger("max_threads") ?? Environment.ProcessorCount));
        string dotnet = root.OptionalString("dotnet") ?? "dotnet";
        // The Thermo RawFileReader licence is the operator's to accept, and it is recorded, never assumed.
        bool licence = root.OptionalBool("accept_thermo_licence") ?? false;
        // Under the work root, never beside the spectra: cleanup deletes a run's spectra and must never touch libraries.
        string libraries = root.OptionalString("spectral_library_root") ?? Path.Combine(workRoot, "spectral_libraries");
        // Stop rather than fill a disk other projects share.
        double minFree = root.OptionalNumber("min_free_gb") ?? 250;
        // Where this engine and every program it starts write temporary files (TEMP, TMP and TMPDIR, set by Program.Main
        // before any verb runs). Under the work root by default, so nothing lands on the system drive (G191: the user,
        // 2026-12-11, "nothing is ever written to C:", on every machine).
        string tempDir = root.OptionalString("temp_dir") ?? Path.Combine(workRoot, "temp");
        // The datarepo install used to ingest: the one of this engine's own release, never an editable development checkout
        // (aging D-rule). A batch's start refuses a datarepo from another release (D73, BatchRunner.SameRelease).
        string? datarepo = root.OptionalString("datarepo");
        // Decision 0149: the spectrum model `library dia` predicts with. mzLib ships no weights; the verb checks their sha256.
        string? prositWeights = root.OptionalString("prosit_weights");
        // Decision 0151: the libraries the batch searches DIA deposits against, by organism and collision energy.
        var diaLibraries = Search.DiaLibraryChoice.Load(root.OptionalTable("dia_libraries"));
        int attempts = checked((int)(root.OptionalInteger("fetch_attempts") ?? 8));
        int parallel = checked((int)(root.OptionalInteger("parallel_downloads") ?? 4));
        // A deposit whose downloads exhaust their attempts on unavailability is retried on a later pass, up to this many in all.
        int passes = checked((int)(root.OptionalInteger("fetch_passes") ?? 3));
        double passWait = root.OptionalNumber("pass_wait_minutes") ?? 30;
        // How long a search may take depends on this machine and what else runs on it, not on the method, so the limits
        // live here. The wall clock is only a ceiling; a hung search is caught by the stall check, which kills MetaMorpheus
        // only after it has used no CPU for that long. A slow search on a busy box is never killed for being slow.
        double searchTimeout = root.OptionalNumber("search_timeout_h") ?? 48;
        double stall = root.OptionalNumber("search_stall_minutes") ?? 90;
        // A Python with qc's qctemplates installed: the qc-payload stage runs its validate and render (qc owns them).
        // Optional: without it the payload is still built, with vendored bin edges, and the stage says so.
        string? qcPython = root.OptionalString("qc_python");
        // A private .NET install for MetaMorpheus (G5): a machine-wide runtime update once removed assemblies under a
        // running search (aging S66). Optional; without it MetaMorpheus uses the machine's runtime and the batch watches it.
        string? dotnetRoot = root.OptionalString("dotnet_root");
        // A download whose file has not grown for this long is abandoned and retried (0 = off).
        double fetchStall = root.OptionalNumber("fetch_stall_minutes") ?? 5;
        // Searches run at once (the maintainer, 2026-10-07: a downloaded deposit starts its search at once, never waiting on the
        // previous one). Each search still gets max_threads; one search leaves most of a large machine idle.
        int slots = checked((int)(root.OptionalInteger("search_slots") ?? 1));
        // D39: every Nth search started is a catch-up re-search of a deposit searched under a profile the question no
        // longer names (0 = off).
        int catchUp = checked((int)(root.OptionalInteger("catch_up_every") ?? 0));
        // IBM Aspera, tried before HTTPS for each raw file (2026-10-08): EBI requires ascp >= 4.4.4 with encryption on and
        // its public key (KB0011565). Both or neither; off when absent.
        string? ascp = root.OptionalString("aspera_ascp"), asperaKey = root.OptionalString("aspera_key");
        // How many of a file's attempts go to Aspera before HTTPS; a damaged Aspera copy ends them early. 0 = HTTPS only.
        int asperaAttempts = checked((int)(root.OptionalInteger("aspera_attempts") ?? 3));
        // The HTTPS host for raw files: "globus", EBI's Globus collection over plain HTTPS, which came back
        // clean where ftp.pride.ebi.ac.uk did not; or "ftp", mzLib's own choice.
        string prideHttps = (root.OptionalString("pride_https") ?? "globus").ToLowerInvariant();
        // v0.4.21 (the maintainer, 2026-10-17: "incrementally increase the limits"): how big a deposit this box downloads and
        // searches whole is the box's, like search_timeout_h, not the method's. Each key here replaces the profiles' own
        // [deposit] value; a question's [exceptions] still wins for its deposit.
        var limits = DepositLimits.Load(root.OptionalTable("deposit_limits"));
        // The probe search's wall clock (the profile's probe_search_minutes otherwise): larger files take longer.
        double? probeMinutes = root.OptionalNumber("probe_search_minutes");
        // v0.4.26 (the maintainer, 2026-10-19: "it would only run probes. and the full searches would only
        // be run on this machine"): [worker] makes this machine a probe worker for the controller behind the share, and
        // [workers] makes it that controller. Never both.
        WorkerConfig? worker = null;
        if (root.OptionalTable("worker") is { } wt)
        {
            // The question it runs is the controller's copy on the share, whose [batch] paths are the controller's: the
            // worker's own run root and state directory are named here.
            string Here(string p) => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, p));
            // Decision 0115: role = "search" makes this worker search whole the deposits the controller assigns it.
            string role = (wt.OptionalString("role") ?? WorkerConfig.ProbeRole).ToLowerInvariant();
            if (role is not (WorkerConfig.ProbeRole or WorkerConfig.SearchRole))
                throw new ConfigException(file, $"'worker.role' must be \"{WorkerConfig.ProbeRole}\" or \"{WorkerConfig.SearchRole}\", not \"{role}\"");
            worker = new WorkerConfig(wt.RequiredString("share"), Here(wt.RequiredString("run_root")), Here(wt.RequiredString("state_dir")), role, wt.OptionalString("name"));
            if (worker.Name is { } name && (role != WorkerConfig.SearchRole || !WorkerConfig.IsName(name)))
                throw new ConfigException(file, $"'worker.name' = '{name}': only a search worker has a name, of {WorkerConfig.NameRule}");
            wt.RefuseUnknownKeys();
        }
        WorkersConfig? workers = null;
        if (root.OptionalTable("workers") is { } ws)
        {
            // Decision 0115: search_window deposits assigned to a search worker at once (0, the default: none), and its own
            // quiet and assignment limits; a whole search takes far longer than a probe.
            workers = new WorkersConfig(ws.RequiredString("share"), checked((int)(ws.OptionalInteger("window") ?? 6)),
                ws.OptionalNumber("quiet_hours") ?? 2, ws.OptionalNumber("assignment_hours") ?? 24, checked((int)(ws.OptionalInteger("gap") ?? 5)),
                checked((int)(ws.OptionalInteger("search_window") ?? 0)), ws.OptionalNumber("search_quiet_hours") ?? 2,
                ws.OptionalNumber("search_assignment_hours") ?? 72, ws.Has("search_workers") ? ws.StringList("search_workers") : null,
                WorkersConfig.LoadLimits(ws.OptionalTable("search_max_est_ms2")), ws.OptionalInteger("here_max_est_ms2"));
            if (workers.SearchWorkers is { } names && (names.Count == 0 || names.Distinct(StringComparer.Ordinal).Count() < names.Count || !names.All(WorkerConfig.IsName)))
                throw new ConfigException(file, $"'workers.search_workers' must name each search worker once, by {WorkerConfig.NameRule} (its own [worker] name); it says [{string.Join(", ", names)}]");
            ws.RefuseUnknownKeys();
            // Decision 0160: a limit for a machine that is not named would hold nothing back, and say nothing.
            if (workers.SearchMaxEstimatedMs2?.Keys.Where(n => workers.SearchWorkers?.Contains(n) != true).ToList() is { Count: > 0 } strangers)
                throw new ConfigException(file, $"'workers.search_max_est_ms2' names {string.Join(", ", strangers)}, which 'workers.search_workers' does not");
            if (workers.HereMaxEstimatedMs2 is < 1) throw new ConfigException(file, "'workers.here_max_est_ms2' must be 1 or more; leave it out for no limit");
            if (workers.HereMaxEstimatedMs2 is not null && workers.SearchWindow == 0)
                throw new ConfigException(file, "'workers.here_max_est_ms2' needs 'workers.search_window' above 0: a larger deposit waits for a search worker");
        }
        // v0.4.35 (the maintainer, 2026-11-02): a raw file is deleted as soon as MetaMorpheus has calibrated it (CalibratedRaws).
        bool deleteCalibrated = root.OptionalBool("delete_raw_after_calibration") ?? true;
        // v0.4.43: a split deposit's searches are searched, and their delivery waits until the store
        // can serve them: until dataRepo's roll-up by accession, a served split gets a wrong PRIDE link and counts twice.
        bool deliverSplits = root.OptionalBool("deliver_split_deposits") ?? false;
        // v0.4.46 (the maintainer, 2026-11-11: "make the output sdrf read-only by default"): the SDRF a search writes is the record of the
        // facts its quantities came from; a correction is a new search, never an edit.
        bool sdrfReadOnly = root.OptionalBool("output_sdrf_read_only") ?? true;
        // 2026-11-11 (Alex and the user): the spectral library chains are shared through the cloud, so every machine searches
        // with the same library. A folder (a share) or s3://bucket/prefix; credentials from AWS_PROFILE. Unset: no sync.
        // 2026-11-13: a machine file is often committed (machines/), and the lab's bucket name must never be, so the file
        // may say s3://$PXR_S3_BUCKET/libraries and the name comes from this machine's environment.
        string? libraryRemote = ExpandBucket(file, root.OptionalString("spectral_library_remote"), Environment.GetEnvironmentVariable(BucketVariable));
        // D84 (QuantProject 155): each finished search's differential abundance (stage 06_differential). It can take long on a
        // design of many conditions (every pair is compared), so a machine may turn it off; the verb still runs by hand.
        bool differential = root.OptionalBool("differential") ?? true;
        // D96, G134 (the user, 2026-11-25: "I'd like it to be on by default in pxreprise"): with [ptmqtl], the batch runs
        // ptmQtl's engines unasked, on each label-free delivery and before each publish, under the lists named here
        // (ptmQtl's own, until the run labels reach the bundle, D94). Paths are taken beside this file when relative.
        PtmQtlConfig? ptmqtl = null;
        if (root.OptionalTable("ptmqtl") is { } pt)
        {
            string Beside(string p) => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, p));
            string? captureRuns = pt.OptionalString("capture_runs");
            // D96: site_traits needs the question's curated tables joined to its runs, which the latest catalog holds: a
            // catalog folder (its latest.json) or one .duckdb file. On by default with ptmQtl's DEF-SITE-TRAIT v3 (the user,
            // 2026-11-25: "turns it on by default. that way we won't forget"): it runs wherever a catalog is named, and
            // `site_traits = false` turns it off. Asked for by name without a catalog, it is refused.
            string? catalog = pt.OptionalString("catalog");
            bool? siteTraits = pt.OptionalBool("site_traits");
            ptmqtl = new PtmQtlConfig(Beside(pt.RequiredString("enrichment")), captureRuns is null ? null : Beside(captureRuns),
                Beside(pt.RequiredString("cysteine")), checked((int)(pt.OptionalInteger("catch_up_per_publish") ?? 20)),
                catalog is null ? null : Beside(catalog), siteTraits ?? true);
            pt.RefuseUnknownKeys();
            if (siteTraits == true && ptmqtl.Catalog is null) throw new ConfigException(file, "'ptmqtl.site_traits' needs 'ptmqtl.catalog': the traits come from the latest catalog");
        }
        root.RefuseUnknownKeys();
        if (ptmqtl is not null)
        {
            if (worker is not null) throw new ConfigException(file, "a probe worker ([worker]) runs no ptmQtl engine: remove [ptmqtl]");
            if (datarepo is null) throw new ConfigException(file, "[ptmqtl] needs 'datarepo': the engines run through 'datarepo run'");
            foreach (var (key, path) in new[] { ("enrichment", ptmqtl.Enrichment), ("capture_runs", ptmqtl.CaptureRuns), ("cysteine", ptmqtl.Cysteine) })
                if (path is not null && !File.Exists(path)) throw new ConfigException(file, $"'ptmqtl.{key}' = '{path}' does not exist");
            if (ptmqtl.CatchUpPerPublish < 0) throw new ConfigException(file, "'ptmqtl.catch_up_per_publish' must not be negative (0 turns the catch-up off)");
        }
        if (worker is not null && workers is not null) throw new ConfigException(file, "[worker] and [workers] do not go together: a machine probes for a controller, or controls workers");
        if (worker is not null && datarepo is not null) throw new ConfigException(file, "a probe worker ([worker]) never ingests: remove 'datarepo'");
        if (workers is { Window: < 1 }) throw new ConfigException(file, "'workers.window' must be 1 or more");
        if (workers is { Gap: < 0 }) throw new ConfigException(file, "'workers.gap' must not be negative (0 assigns the very next deposits)");
        if (workers is { QuietHours: <= 0 } or { AssignmentHours: <= 0 }) throw new ConfigException(file, "'workers.quiet_hours' and 'workers.assignment_hours' must be positive");
        if (workers is { SearchWindow: < 0 }) throw new ConfigException(file, "'workers.search_window' must not be negative (0 assigns no whole searches)");
        if (workers is { SearchQuietHours: <= 0 } or { SearchAssignmentHours: <= 0 })
            throw new ConfigException(file, "'workers.search_quiet_hours' and 'workers.search_assignment_hours' must be positive");
        if (probeMinutes is <= 0) throw new ConfigException(file, "'probe_search_minutes' must be positive");
        if (asperaAttempts < 0) throw new ConfigException(file, "'aspera_attempts' must not be negative (0 sends every attempt to HTTPS)");
        if (prideHttps is not ("globus" or "ftp")) throw new ConfigException(file, $"'pride_https' must be \"globus\" or \"ftp\", not \"{prideHttps}\"");
        if ((ascp is null) != (asperaKey is null)) throw new ConfigException(file, "'aspera_ascp' and 'aspera_key' go together");
        if (ascp is not null && !File.Exists(ascp)) throw new ConfigException(file, $"'aspera_ascp' = '{ascp}' does not exist");
        if (asperaKey is not null && !File.Exists(asperaKey)) throw new ConfigException(file, $"'aspera_key' = '{asperaKey}' does not exist");
        if (slots < 1) throw new ConfigException(file, "'search_slots' must be 1 or more");
        if (catchUp is < 0 or 1) throw new ConfigException(file, "'catch_up_every' must be 0 (off) or 2 or more");
        if (fetchStall < 0) throw new ConfigException(file, "'fetch_stall_minutes' must not be negative (0 turns the stall check off)");
        if (dotnetRoot is not null && !Directory.Exists(Path.Combine(dotnetRoot, "shared", "Microsoft.NETCore.App")))
            throw new ConfigException(file, $"'dotnet_root' = '{dotnetRoot}' holds no shared\\Microsoft.NETCore.App: copy a .NET install there (dotnet, host, shared)");
        if (threads < 1) throw new ConfigException(file, "'max_threads' must be 1 or more");
        if (passes < 1) throw new ConfigException(file, "'fetch_passes' must be 1 or more");
        if (passWait < 0) throw new ConfigException(file, "'pass_wait_minutes' must not be negative");
        if (searchTimeout <= 0) throw new ConfigException(file, "'search_timeout_h' must be positive");
        if (stall < 0) throw new ConfigException(file, "'search_stall_minutes' must not be negative (0 turns the stall check off)");
        return new Machine(file, workRoot, dbDir, mm, settings, threads, dotnet, licence, libraries, minFree, datarepo, attempts, parallel, qcPython, passes, passWait, searchTimeout, stall, dotnetRoot, fetchStall, slots, catchUp, ascp, asperaKey, asperaAttempts, prideHttps, limits, probeMinutes, worker, workers, deleteCalibrated, deliverSplits, sdrfReadOnly, libraryRemote, differential, ptmqtl, tempDir, prositWeights, diaLibraries);
    }

    public string CmdFor(string release) =>
        MetaMorpheus.TryGetValue(release, out string? cmd)
            ? cmd
            : throw new UsageException($"{Path.GetFileName(SourceFile)} names no MetaMorpheus {release} (has: {string.Join(", ", MetaMorpheus.Keys)})");
}

/// <summary>
/// The machine's <c>[workers]</c> (v0.4.26): the share it controls probe workers through; how many deposits it assigns
/// ahead (<c>window</c>); how long without a heartbeat before it probes for itself (<c>quiet_hours</c>); how long one
/// assignment may wait for its probe before this machine takes it back (<c>assignment_hours</c>); and (v0.4.29) how many
/// of the deposits it will probe next it keeps for itself, the worker's window being filled from the ones after them
/// (<c>gap</c>). Decision 0160: the largest whole search, in estimated MS2, each search worker is given
/// (<c>search_max_est_ms2</c>, by name) and this machine takes itself (<c>here_max_est_ms2</c>); no entry, no limit of its own.
/// </summary>
public sealed record WorkersConfig(string Share, int Window = 6, double QuietHours = 2, double AssignmentHours = 24, int Gap = 5,
    int SearchWindow = 0, double SearchQuietHours = 2, double SearchAssignmentHours = 72, IReadOnlyList<string>? SearchWorkers = null,
    IReadOnlyDictionary<string, long>? SearchMaxEstimatedMs2 = null, long? HereMaxEstimatedMs2 = null)
{
    internal static IReadOnlyDictionary<string, long>? LoadLimits(TomlSection? t)
    {
        if (t is null) return null;
        var limits = t.Keys.ToList().ToDictionary(k => k, t.RequiredInteger, StringComparer.Ordinal);
        if (limits.Where(l => l.Value < 1).Select(l => l.Key).ToList() is { Count: > 0 } bad)
            throw new ConfigException(t.File, $"'workers.search_max_est_ms2.{bad[0]}' must be 1 or more; leave it out for no limit");
        return limits;
    }

    /// <summary>Whether the search worker <paramref name="name"/> is given a search of <paramref name="ms2"/> estimated MS2. One never estimated passes.</summary>
    public bool SearcherTakes(string? name, double? ms2) =>
        ms2 is null || name is null || SearchMaxEstimatedMs2 is not { } limits || !limits.TryGetValue(name, out long most) || ms2 <= most;
}

/// <summary>
/// The machine's <c>[worker]</c> (v0.4.26): the controller's share as this machine sees it, and this machine's own run
/// root and state directory (the question it runs is the controller's copy, whose <c>[batch]</c> is the controller's).
/// </summary>
public sealed record WorkerConfig(string Share, string RunRoot, string StateDir, string Role = "probe", string? Name = null)
{
    /// <summary>What <see cref="IsName"/> asks, in words.</summary>
    internal const string NameRule = "lower-case letters, digits and inner hyphens";

    /// <summary>A search worker's name (decision 0115) is a folder and part of a file name on the share.</summary>
    public static bool IsName(string name) => System.Text.RegularExpressions.Regex.IsMatch(name, @"\A[a-z0-9]([a-z0-9-]*[a-z0-9])?\z");

    /// <summary>Probes the deposits the controller assigns, and hands back a pass or a park (v0.4.26).</summary>
    public const string ProbeRole = "probe";

    /// <summary>Searches whole the deposits the controller assigns, and hands back the search (decision 0115).</summary>
    public const string SearchRole = "search";
}

/// <summary>
/// The machine's <c>[ptmqtl]</c> (D96, G134): the lists ptmQtl's engines are run under (their <c>--input enrichment</c>,
/// <c>capture_runs</c> and <c>cysteine</c>), and how many deposits delivered before the engines ran get their
/// <c>site_pairs</c> at each publish (<c>catch_up_per_publish</c>, 20 by default; 0 turns it off). With
/// <c>site_traits</c> on (the default), each publish also runs <c>ptmqtl.site_traits</c> on every trait the question
/// sources (<c>[traits.&lt;id&gt;]</c>), from the latest <c>catalog</c>; with no catalog named, it is logged and not run.
/// </summary>
public sealed record PtmQtlConfig(string Enrichment, string? CaptureRuns, string Cysteine, int CatchUpPerPublish = 20,
    string? Catalog = null, bool SiteTraits = true);

/// <summary>
/// The machine's <c>[deposit_limits]</c> (v0.4.21): the profiles' deposit gates as this box sets them. Each key left out
/// keeps the profile's value. A gate changes which deposits are searched, never how, so a profile keeps its version.
/// </summary>
public sealed record DepositLimits(int? MaxFiles = null, int? MaxFileMb = null, long? MaxEstimatedMs2 = null, int? DeferIfMedianFileMb = null)
{
    public static DepositLimits? Load(TomlSection? t)
    {
        if (t is null) return null;
        int? Int(string key) => t.OptionalInteger(key) is { } v ? checked((int)v) : null;
        var l = new DepositLimits(Int("max_files"), Int("max_file_mb"), t.OptionalInteger("max_est_ms2"), Int("defer_if_median_file_mb"));
        t.RefuseUnknownKeys();
        if (l.MaxFiles is < 1) throw new ConfigException(t.File, "'deposit_limits.max_files' must be 1 or more");
        if (l.MaxFileMb is < 1) throw new ConfigException(t.File, "'deposit_limits.max_file_mb' must be 1 or more");
        if (l.MaxEstimatedMs2 is < 0) throw new ConfigException(t.File, "'deposit_limits.max_est_ms2' must not be negative (0 turns the gate off)");
        if (l.DeferIfMedianFileMb is < 0) throw new ConfigException(t.File, "'deposit_limits.defer_if_median_file_mb' must not be negative (0 turns the gate off)");
        return l.Describe().Length == 0 ? null : l;
    }

    public DepositPolicy Apply(DepositPolicy p) => p with
    {
        MaxFiles = MaxFiles ?? p.MaxFiles,
        MaxFileMb = MaxFileMb ?? p.MaxFileMb,
        MaxEstimatedMs2 = MaxEstimatedMs2 ?? p.MaxEstimatedMs2,
        DeferIfMedianFileMb = DeferIfMedianFileMb ?? p.DeferIfMedianFileMb,
    };

    /// <summary>One line for the log and for the state entry of a deposit these limits deferred.</summary>
    public string Describe()
    {
        var parts = new List<string>();
        if (MaxFiles is { } mf) parts.Add($"max_files {mf}");
        if (MaxFileMb is { } mm) parts.Add($"max_file_mb {mm}");
        if (MaxEstimatedMs2 is { } me) parts.Add($"max_est_ms2 {me}");
        if (DeferIfMedianFileMb is { } dm) parts.Add($"defer_if_median_file_mb {dm}");
        return string.Join(", ", parts);
    }

    /// <summary>
    /// Whether a deposit deferred by a size gate now fits these limits, read from what its deferral measured
    /// (<c>median_file_mb</c>, <c>est_ms2</c>, <c>n_files</c>, the detail's MB cap). A gate these limits leave to the
    /// profile admits nothing: the profile has not changed.
    /// </summary>
    public bool Admits(string status, System.Text.Json.Nodes.JsonObject entry)
    {
        double? Num(string key) => entry[key] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue(out double d) ? d : null;
        switch (status)
        {
            case "deferred_large_files":
                return DeferIfMedianFileMb is { } gate && Num("median_file_mb") is { } med && (gate == 0 || med <= gate);
            case "deferred_search_too_large":
                return MaxEstimatedMs2 is { } cap && Num("est_ms2") is { } est && (cap == 0 || est <= cap);
            case "deferred_needs_design_selection":
                string detail = entry["detail"]?.GetValue<string>() ?? "";
                if (detail.Contains("raw files >", StringComparison.Ordinal))
                    return MaxFiles is { } mf && Num("n_files") is { } n && n <= mf;
                var above = System.Text.RegularExpressions.Regex.Match(detail, @"above (\d+) MB");
                return above.Success && MaxFileMb is { } mb && mb > int.Parse(above.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            default:
                return false;
        }
    }
}
