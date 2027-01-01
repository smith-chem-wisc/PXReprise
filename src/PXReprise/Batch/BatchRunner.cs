using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PXReprise.Census;
using PXReprise.Cli;
using PXReprise.Config;
using PXReprise.Discovery;
using PXReprise.Fetch;
using PXReprise.Qc;
using PXReprise.Search;

namespace PXReprise.Batch;

/// <summary>
/// A deposit to process. <see cref="QueuedOrganism"/> is the queue's organism when the question's <c>species</c> exception
/// replaced it (v0.4.19), else null.
/// </summary>
public sealed record QueueEntry(string Accession, string Title, string Organism, string? QueuedOrganism = null);

/// <summary>
/// The unattended batch for one question: every queued deposit screened, probed, fetched whole, quality-checked,
/// searched under the profile routing gives it, cleaned up, and delivered to the question's repository. It reproduces
/// aging's batch_runner.py; every gate there was paid for by a real failure, and the reasons are kept beside the code.
///
/// State lives in the question's state directory: state.json (one entry per deposit), batch.log, STOP, driver.pid.
/// A deposit's settled status (deferred, excluded, skipped, failed) is never retried automatically; clear its entry to.
/// Unavailability is not settled: a deposit PRIDE could not serve is retried on later passes (<c>fetch_passes</c>).
/// </summary>
public sealed partial class BatchRunner
{
    private readonly Question _q;
    private readonly IReadOnlyDictionary<string, Profile> _profiles;
    private readonly Machine _m;
    private readonly IPrideFiles _files;
    private readonly IProjectSearch _search;
    private readonly string _runDate;
    private readonly string _stateDir, _runRoot;
    private readonly object _gate = new();
    // G46, per chain since v0.4.45: the library chains an update-mode search failure switched off for this driver (under _gate).
    private readonly HashSet<string> _libraryChainsOff = new(StringComparer.Ordinal);
    private readonly HashSet<string> _searching = new(StringComparer.Ordinal);
    private int _started;

    // v0.4.21: the machine file's [deposit_limits] and probe_search_minutes are read again while the driver runs, so a gate
    // can be raised a step at a time without a drain (the maintainer, 2026-10-17: "incrementally increase the limits"). The
    // rest of the machine file is read once, at start.
    private readonly object _limitsGate = new();
    private DepositLimits? _limits;
    private double? _probeMinutes;
    private DateTime _limitsStamp, _limitsChecked;

    // v0.4.26: the share with a probe worker. On the controller ([workers]) fresh deposits are
    // probed there and only searched here; on the worker ([worker]) the driver only probes what the controller assigns.
    private readonly WorkerShare? _share;
    private bool? _workerWasQuiet;
    private DateTime _waitLogged;

    /// <summary>Decision 0115: on the controller, one search worker's side of the same share (its assignments, outbox and
    /// heartbeat), the last heartbeat that read, and why it is assigned nothing now ("" when it is alive, null before the first look).</summary>
    private sealed class Searcher(string share, string? name)
    {
        public WorkerShare Share { get; } = new(share, WorkerConfig.SearchRole, name);
        public (DateTime? Utc, string? State) Beat { get; set; }
        public string? Off { get; set; }
    }

    // Those [workers] search_workers names, or the one with no name.
    private readonly IReadOnlyList<Searcher> _searchers;
    private readonly int _searchWindow;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _notLeft = new(StringComparer.Ordinal);   // offered to a search worker and not taken: searched here
    private readonly List<Task> _takingIn = new();   // the walk's own, as its searches are
    private readonly SemaphoreSlim _oneReturnedAtATime = new(1, 1);
    // A deposit prepared here can pass its probe while another is left to a search worker: one at a time sees the window's room.
    private readonly SemaphoreSlim _oneLeftAtATime = new(1, 1);
    private readonly object _assignmentsGate = new();

    /// <summary>A deposit assigned to the probe worker, waiting for its package.</summary>
    internal const string AssignedStatus = "assigned_to_worker";
    /// <summary>A deposit the probe worker passed: this machine fetches the rest and searches it, with no probe of its own.</summary>
    internal const string ProbedByWorkerStatus = "probed_by_worker";
    /// <summary>A deposit taken back from the worker (a refused or unusable package): probed here.</summary>
    internal const string WorkerFallbackStatus = "worker_fallback";
    /// <summary>On the worker: a deposit whose package was written to the share.</summary>
    internal const string HandedOffStatus = "handed_off";
    /// <summary>Decision 0115: a deposit that passed its probe and is left whole to the search worker. No walk here takes it
    /// until it is taken back (<see cref="TendSearchWorker"/>).</summary>
    internal const string SearchAssignedStatus = "assigned_to_search_worker";
    /// <summary>Decision 0157: a deposit an idle search worker probes. It is no pass yet, so nothing that reads a whole search's
    /// assignment reads it; no walk here takes it until its package comes or it is taken back.</summary>
    internal const string SearchProbeStatus = "probe_assigned_to_search_worker";
    /// <summary>The state key that keeps, while a search worker probes a deposit, the status and time it had before, so a
    /// take-back puts it where it was.</summary>
    internal const string ProbeTakenFromKey = "probe_taken_from";
    /// <summary>The state key that keeps a deposit's probe from the search workers: why it is not left to one again.</summary>
    internal const string NotProbedAwayKey = "not_probed_by_search_worker";
    /// <summary>Decision 0115: the search worker's finished search is here, and is being made this machine's
    /// (<see cref="FinishReturnedAsync"/>). A driver that stops meanwhile leaves it so, and the next start goes on.</summary>
    internal const string SearchReturnedStatus = "returned_by_search_worker";
    /// <summary>The state key that says which search worker an assigned deposit is left to; null, or none, for one with no name.</summary>
    internal const string SearchWorkerKey = "search_worker";
    /// <summary>The state key that keeps a deposit's whole search here: why it is not left to the search worker again.</summary>
    internal const string SearchHereKey = "search_here";

    /// <summary>A deposit's MS2 estimated from its probe: the mean of the probe files times the number of files.</summary>
    internal const string EstimatedMs2Key = "est_ms2";
    /// <summary>The state keys that say what a whole search was assigned under: the build, the question's copy, and what the
    /// question said of the deposit (<see cref="SearchQuestionStamp"/>).</summary>
    internal const string SearchBuildKey = "search_assigned_pxreprise", SearchQuestionKey = "search_assigned_question", SearchQuestionStampKey = "search_assigned_question_stamp";
    /// <summary>The state key that lists every build and copy of the question a deposit has waited for the worker's probe under, each
    /// with what the question said of the deposit then (<see cref="NoteAssignedUnder"/>).</summary>
    internal const string ProbeAssignedUnderKey = "probe_assigned_under";
    /// <summary>The state key of a passed probe, kept until a person asks for the deposit again (<see cref="TakeKeptPass"/>).</summary>
    internal const string ProbePassedKey = "probe_passed";
    private const int MaxWorkerAttempts = 3;

    /// <summary>How often the controller looks for packages while every deposit left waits on the worker, and how often
    /// the worker looks for assignments while it has none.</summary>
    internal TimeSpan WorkerPoll { get; set; } = TimeSpan.FromMinutes(1);
    /// <summary>What downloads a UniProt proteome, so a test can make one stall. Null is mzLib.</summary>
    internal Search.ProteomeCache.Retrieve? ProteomeRetrieveForTest { get; set; }
    /// <summary>The clock <see cref="WaitAsync"/> reads, so a test can make its deadline pass at an exact moment.</summary>
    internal Func<DateTime> WaitClock { get; set; } = () => DateTime.UtcNow;

    /// <summary>How often the worker writes its heartbeat, during a probe too.</summary>
    internal TimeSpan HeartbeatEvery { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Tests only: replaces the probe (the screen, the gates, the probe fetch, QC and search).</summary>
    internal Func<QueueEntry, CancellationToken, Task<Profile?>>? ProbeForTest { get; set; }

    /// <summary>Tests only: replaces the whole-deposit fetch.</summary>
    internal Func<QueueEntry, Profile, CancellationToken, Task<bool>>? FetchWholeForTest { get; set; }

    /// <summary>The deposits being searched (up to search_slots) while the next one is screened and fetched.</summary>
    internal IReadOnlyList<string> Searching { get { lock (_searching) return _searching.ToList(); } }

    internal void SearchStarted(string acc) { lock (_searching) _searching.Add(acc); }
    internal void SearchEnded(string acc) { lock (_searching) _searching.Remove(acc); }

    public BatchRunner(Question q, IReadOnlyDictionary<string, Profile> profiles, Machine m, IPrideFiles files, IProjectSearch search, string runDate)
    {
        QuestionLoader.CheckAgainstProfiles(q, profiles);
        _q = q;
        _profiles = profiles;
        _m = m;
        _share = m.Workers is { } w ? new WorkerShare(w.Share) : m.Worker is { } wk ? new WorkerShare(wk.Share, wk.Role, wk.Name) : null;
        _searchers = m.Workers is { } sw ? (sw.SearchWorkers ?? [null!]).Select(n => new Searcher(sw.Share, n)).ToList() : [];
        _searchWindow = m.Workers?.SearchWindow ?? 0;
        // A probe worker gates deposits by the controller's limits (control\deposit_limits.toml), read at its start.
        _limits = m.Worker is null ? m.DepositLimits : null;
        _probeMinutes = m.Worker is null ? m.ProbeSearchMinutes : null;
        _limitsStamp = m.Worker is null && File.Exists(m.SourceFile) ? File.GetLastWriteTimeUtc(m.SourceFile) : default;
        // v0.4.43: keyed by search key here, asked by accession at PRIDE (DepositLookups).
        _files = new DepositFiles(files);
        _search = new DepositSearch(search);
        _runDate = runDate;
        // A probe worker runs the controller's copy of the question, whose [batch] is the controller's: its own run root
        // and state directory come from its machine file (v0.4.26).
        if (m.Worker is { } worker) (_stateDir, _runRoot) = (worker.StateDir, worker.RunRoot);
        else
        {
            var b = q.Batch ?? throw new ConfigException(q.SourceFile, "a batch needs a [batch] table (run_root, state_dir, queue)");
            (_stateDir, _runRoot) = (b.StateDir, b.RunRoot);
        }
        Directory.CreateDirectory(_stateDir);
        Directory.CreateDirectory(_runRoot);
    }

    private string StateFile => Path.Combine(_stateDir, "state.json");
    private string StopFile => Path.Combine(_stateDir, "STOP");
    private string PidFile => Path.Combine(_stateDir, "driver.pid");
    private string Run(string acc) => Path.Combine(_runRoot, acc);

    // ------------------------------------------------------------------ state, log

    public void Log(string msg)
    {
        string line = $"{DateTime.UtcNow:yyyy-MM-dd'T'HH:mm:ss'+00:00'}  {msg}";
        lock (_gate)
        {
            Console.Error.WriteLine(line);
            // A line nobody could write in all that time is on stderr: a log is no reason to end a batch.
            try { PastReaders.Do(() => File.AppendAllText(Path.Combine(_stateDir, "batch.log"), line + "\n")); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.Error.WriteLine($"batch.log not written: {ex.Message}"); }
        }
    }

    public JsonObject State()
    {
        lock (_gate)
            return File.Exists(StateFile)
                ? JsonNode.Parse(File.ReadAllText(StateFile))!.AsObject()
                : new JsonObject { ["started_utc"] = DateTime.UtcNow.ToString("o"), ["datasets"] = new JsonObject() };
    }

    public void Record(string acc, params (string Key, JsonNode? Value)[] fields)
    {
        lock (_gate)
        {
            var st = State();
            var ds = st["datasets"]!.AsObject();
            if (ds[acc] is not JsonObject e) ds[acc] = e = new JsonObject();
            // A new status without its own detail retires the old one: the first-run's PXD058082 read "searched" next to a
            // TLS error from a pass that had since succeeded. Kept as earlier_detail, so the history is not lost.
            if (fields.Any(f => f.Key == "status") && fields.All(f => f.Key != "detail") && e["detail"] is { } stale)
            {
                e.Remove("detail");
                e["earlier_detail"] = stale;
            }
            foreach (var (k, v) in fields) e[k] = v?.DeepClone();
            if (fields.All(f => f.Key != "updated_utc")) e["updated_utc"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'+00:00'");
            Save(st);
        }
    }

    /// <summary>Writes state.json beside, then renames it over the old one. Call under <c>_gate</c>.</summary>
    private void Save(JsonObject st)
    {
        string tmp = StateFile + ".tmp";
        File.WriteAllText(tmp, st.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = Envelope.Json.Encoder }));
        PastReaders.Do(() => File.Move(tmp, StateFile, overwrite: true));
    }

    private JsonObject? Entry(string acc) => State()["datasets"]![acc] as JsonObject;

    private static string? StatusOf(JsonNode? entry) => entry?["status"]?.GetValue<string>();

    /// <summary>A search worker has the deposit, for its probe or its whole search, or its search is being taken in: no walk here picks it.</summary>
    private static bool WithASearchWorker(JsonNode? entry) => StatusOf(entry) is SearchAssignedStatus or SearchProbeStatus or SearchReturnedStatus;

    /// <summary>
    /// v0.4.38: the PTM classes a deposit enriches, whose library spectra go to chains of their own (LibraryRouting; the
    /// user, 2026-11-03). Read as the manifest writer reads enrichment: the entry's own <c>enrichment</c> (with its
    /// <c>run_enrichment</c> keys) wins over the screen's, because the owner curates it (PXD026335: screened phospho,
    /// curated none). Without an entry, the curated SDRF wins over the record's text (<see cref="SheetEnrichment"/>). The
    /// probe's measurement is added either way: three probe runs that measured an enrichment are evidence the library must not ignore. Per deposit, not per run: an entry does not say which run a library
    /// spectrum came from, so a mixed deposit's whole-proteome runs route that class too.
    /// </summary>
    /// <summary>v0.4.39: why an enriched deposit must not be searched under this isobaric profile, or null.
    /// v0.4.40 (G66): a profile with <c>engine.enriched_variable</c> (tmt-dda@3) searches the enriched classes as variable,
    /// so it holds nothing.</summary>
    internal string? IsobaricEnrichedHold(string acc, Profile profile) =>
        profile.QuantMethod == "reporter_ion" && !profile.EnrichedVariable && LibraryRouteClasses(acc) is { Count: > 0 } enriched
            ? $"enriched for {string.Join(", ", enriched)}, and {profile.Key} searches no enriched PTM class as a variable modification (waits for tmt-dda@3, G66)"
            : null;

    private IReadOnlyList<string> LibraryRouteClasses(string acc)
    {
        var state = Entry(acc);
        // Decision 0115: a search worker takes the controller's classes from its assignment's facts (SearchFactKeys): the
        // curated manifest they are read from is the controller's.
        if (IsSearchWorker && state?[RouteClassesKey] is JsonArray given)
            return given.Select(c => c!.GetValue<string>()).ToList();
        var names = new List<string>();
        var curated = _q.Publish?.Manifest is { } mf && File.Exists(mf) ? ManifestEntry.EnrichmentsOf(ManifestEntry.ReadLf(mf), acc) : null;
        if (curated is { Count: > 0 }) names.AddRange(curated);
        else if ((SheetEnrichment(acc)?.Kind ?? state?["enrichment"]?.GetValue<string>()) is { } said) names.Add(said);
        if (state?["enrichment_measured"]?.GetValue<string>() is { } measured) names.Add(measured);
        return LibraryRouting.ClassesEnrichedBy(names);
    }

    /// <summary>What the question's curated SDRF says the deposit's samples were enriched for
    /// (<see cref="AcquisitionClassifier.EnrichmentStated"/>), or null when there is no such sheet or it does not decide.</summary>
    private (string Kind, string Evidence)? SheetEnrichment(string acc) =>
        _q.Designs?.For(acc) is { } path && File.Exists(path) ? AcquisitionClassifier.EnrichmentStated(new Readers.SdrfDocument(path)) : null;

    /// <summary>Puts the sheet's enrichment in the deposit's state, over what the record's text gave; the manifest entry is
    /// written from it. Nothing is recorded when no sheet decides.</summary>
    private void RecordSheetEnrichment(string acc)
    {
        if (SheetEnrichment(acc) is { } s)
            Record(acc, ("enrichment", s.Kind), ("enrichment_evidence", s.Evidence), ("enrichment_source", ChemistrySource.CuratedSdrf));
    }

    /// <summary>
    /// One driver at a time. Without this guard, clearing STOP and relaunching once left two drivers fetching into the same
    /// folders and both writing state.json.
    /// </summary>
    private void ClaimOrDie()
    {
        if (LiveDriver(PidFile) is int old)
            throw new UsageException($"a batch driver is already running as pid {old}; stop it first (or delete {PidFile} if it is stale)");
        File.WriteAllText(PidFile, Environment.ProcessId.ToString());
        WriteDriverRecord();
    }

    /// <summary>
    /// The command line <c>batch run</c> was given (set by the CLI). With it, <see cref="DriverRecordFile"/> records how to
    /// start this driver again, which is what a start after a reboot runs (G18, <c>tools/autostart</c>).
    /// </summary>
    public IReadOnlyList<string>? CommandLine { get; set; }

    /// <summary>driver.last.json beside driver.pid: who the driver is (pid and start time) and how to start it again.</summary>
    public const string DriverRecordFile = "driver.last.json";

    private void WriteDriverRecord()
    {
        using var me = Process.GetCurrentProcess();
        var o = new JsonObject
        {
            ["pid"] = me.Id,
            ["start_utc"] = me.StartTime.ToUniversalTime().ToString("o"),
            ["engine"] = Provenance.RunRecord.Versions()["pxreprise"]?.ToString(),
            ["exe"] = Environment.ProcessPath,
            ["args"] = CommandLine is null ? null : new JsonArray(CommandLine.Select(a => (JsonNode?)a).ToArray()),
            ["cwd"] = Environment.CurrentDirectory,
        };
        string f = Path.Combine(_stateDir, DriverRecordFile), tmp = f + ".tmp";
        File.WriteAllText(tmp, o.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = Envelope.Json.Encoder }));
        File.Move(tmp, f, overwrite: true);
    }

    /// <summary>
    /// The pid in <paramref name="pidFile"/> when it names a live process other than this one. After a reboot that number
    /// may belong to some other program, so when driver.last.json records the driver's start time for the same pid, the
    /// process must have started then too (G18); a pid file older than that record is taken on the pid alone.
    /// </summary>
    internal static int? LiveDriver(string pidFile, int? self = null)
    {
        if (!File.Exists(pidFile) || !int.TryParse(File.ReadAllText(pidFile).Trim(), out int pid) || pid == (self ?? Environment.ProcessId)) return null;
        DateTime? started = null;
        try
        {
            var rec = JsonNode.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(pidFile)!, DriverRecordFile)));
            if (rec?["pid"]?.GetValue<int>() == pid && DateTime.TryParse(rec["start_utc"]?.GetValue<string>(), null,
                    System.Globalization.DateTimeStyles.RoundtripKind, out var s))
                started = s.ToUniversalTime();
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException or FormatException) { }
        try
        {
            using var p = Process.GetProcessById(pid);
            if (p.HasExited) return null;
            if (started is { } t && Math.Abs((p.StartTime.ToUniversalTime() - t).TotalSeconds) > 2) return null;   // a reused pid
            return pid;
        }
        catch (ArgumentException) { return null; }   // no such process: the file is stale
    }

    /// <summary>
    /// <c>batch retry</c>: puts a deposit back in the queue (status <c>requeued_user</c>), so a settled status such as
    /// <c>fetch_failed</c> is never undone by hand-editing state.json. The previous status, detail, time, user and reason
    /// are kept in the entry's <c>requeued</c> list and in batch.log. Refused while a driver runs (it owns state.json)
    /// and for a deposit whose search finished.
    /// v0.4.44 (PXD034029, 2026-11-10): a deposit in <paramref name="queueFile"/> that never started (no
    /// state entry) is taken too, so a person can put it first. PXD034029 was queue entry 1 for ten hours and never
    /// started: a deposit the probe worker passed goes ahead of every one still to be probed here, and the worker keeps
    /// refilling its window. A person's request goes ahead of the worker's passes.
    /// </summary>
    public static object Requeue(string stateDir, string runRoot, string acc, string reason, string? queueFile = null)
    {
        string pidFile = Path.Combine(stateDir, "driver.pid"), stateFile = Path.Combine(stateDir, "state.json");
        if (string.IsNullOrWhiteSpace(reason)) throw new UsageException("--reason must say why the deposit is retried");
        if (LiveDriver(pidFile) is int pid) throw new UsageException($"a batch driver is running as pid {pid}; stop it (batch stop) and let it exit first");
        string search = Path.Combine(runRoot, acc, "04_search"), searchProv = Path.Combine(search, "provenance.json");
        bool failedSearch = File.Exists(searchProv) && JsonNode.Parse(File.ReadAllText(searchProv))?["success"]?.GetValue<bool>() != true;
        if (File.Exists(searchProv) && !failedSearch)
            throw new UsageException($"{acc} has a finished search; there is nothing to retry (batch research searches it again)");
        if (!File.Exists(stateFile)) throw new UsageException($"no {stateFile}: the batch has not run");
        var st = JsonNode.Parse(File.ReadAllText(stateFile))!.AsObject();
        string now = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'+00:00'");
        string previous;
        if (st["datasets"]?[acc] is JsonObject known) previous = known["status"]?.GetValue<string>() ?? "?";
        else
        {
            var queued = queueFile is not null && File.Exists(queueFile) ? LoadQueue(queueFile).FirstOrDefault(x => x.Accession == acc) : null;
            if (queued is null) throw new UsageException($"{acc} is not in {stateFile}" + (queueFile is null ? "" : $" nor in the queue ({queueFile})"));
            if (st["datasets"] is not JsonObject datasets) st["datasets"] = datasets = new JsonObject();
            datasets[acc] = new JsonObject { ["title"] = queued.Title, ["organism"] = queued.Organism };
            previous = "not_started";
        }
        var e = st["datasets"]![acc]!.AsObject();
        // v0.4.18: a failed search's output is moved aside, never deleted; the raw files stay and are checked, not fetched again.
        string? movedTo = null;
        if (failedSearch)
        {
            string stamp = search + $".failed-{DateTime.UtcNow:yyyyMMdd'T'HHmmss'Z'}";
            movedTo = stamp;
            for (int k = 2; Directory.Exists(movedTo) || File.Exists(movedTo); k++) movedTo = $"{stamp}-{k}";
            Directory.Move(search, movedTo);
        }
        if (e["requeued"] is not JsonArray history) e["requeued"] = history = new JsonArray();
        history.Add(new JsonObject
        {
            ["utc"] = now, ["previous_status"] = previous, ["previous_detail"] = e["detail"]?.DeepClone(),
            ["by"] = Environment.UserName, ["reason"] = reason,
        });
        if (movedTo is not null) ((JsonObject)history[^1]!)["failed_search_moved_to"] = Path.GetFileName(movedTo);
        e["status"] = "requeued_user";
        e.Remove("detail");
        e.Remove("unavailable_passes");
        e.Remove(InvestigationKey);
        e.Remove(ProbePassedKey);  // a person asked for it again: it is probed again
        e["updated_utc"] = now;
        string tmp = stateFile + ".tmp";
        File.WriteAllText(tmp, st.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = Envelope.Json.Encoder }));
        File.Move(tmp, stateFile, overwrite: true);
        File.AppendAllText(Path.Combine(stateDir, "batch.log"), $"{now}  {acc} REQUEUED by {Environment.UserName} (was {previous})"
            + (movedTo is null ? "" : $"; its failed search moved to {Path.GetFileName(movedTo)}") + $": {reason}\n");
        return new { accession = acc, previous_status = previous, status = "requeued_user", failed_search_moved_to = movedTo };
    }

    /// <summary>
    /// <c>batch research</c>: searches a deposit again whose search finished, e.g. under a profile that reads its chemistry.
    /// The deposit's folder is moved aside whole (<c>PXD….superseded-&lt;utc&gt;</c>), never deleted, and its
    /// state entry is archived in its <c>researched</c> list; the next <c>batch run</c> downloads and searches it again like
    /// a new deposit, under <paramref name="profile"/> when given (one of the question's profiles), else as routing chooses.
    /// The delivery already in the repository is untouched until the new search is ingested; the manifest entry is then
    /// replaced, keeping its status, flags and notes (<see cref="ManifestEntry.Append"/>). Refused while a driver runs, for a
    /// deposit with no finished search (use <c>batch retry</c>), and for one the manifest excludes.
    /// </summary>
    public static object Research(string stateDir, string runRoot, string acc, string reason, string? profile, string? manifest, bool byDriver = false)
    {
        string pidFile = Path.Combine(stateDir, "driver.pid"), stateFile = Path.Combine(stateDir, "state.json");
        if (string.IsNullOrWhiteSpace(reason)) throw new UsageException("--reason must say why the deposit is searched again");
        // The driver itself may re-search (D39 catch-up, under its own state lock); anyone else waits for it to exit.
        if (!byDriver && LiveDriver(pidFile) is int pid) throw new UsageException($"a batch driver is running as pid {pid}; stop it (batch stop) and let it exit first");
        string dir = Path.Combine(runRoot, acc);
        if (!File.Exists(Path.Combine(dir, "04_search", "provenance.json")))
            throw new UsageException($"{acc} has no finished search; use batch retry for a deposit that never searched");
        if (manifest is not null && File.Exists(manifest))
        {
            string text = ManifestEntry.ReadLf(manifest);
            if (text.Contains($"accession: {acc}\n"))
            {
                var (s, end) = ManifestEntry.Block(text, acc);
                if (System.Text.RegularExpressions.Regex.Match(text[s..end], @"(?m)^[ \t]+status:[ \t]*(\S+)") is { Success: true } m && m.Groups[1].Value != "include")
                    throw new UsageException($"{acc} is '{m.Groups[1].Value}' in {manifest}; include it there first");
            }
        }
        if (!File.Exists(stateFile)) throw new UsageException($"no {stateFile}: the batch has not run");
        var st = JsonNode.Parse(File.ReadAllText(stateFile))!.AsObject();
        var ds = st["datasets"]!.AsObject();
        var old = ds[acc] as JsonObject ?? new JsonObject();
        string now = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'+00:00'");
        string stamp = dir + $".superseded-{DateTime.UtcNow:yyyyMMdd'T'HHmmss'Z'}", aside = stamp;
        for (int k = 2; Directory.Exists(aside) || File.Exists(aside); k++) aside = $"{stamp}-{k}";
        Directory.Move(dir, aside);
        var history = old["researched"]?.DeepClone() as JsonArray ?? new JsonArray();
        var previous = old.DeepClone().AsObject();
        previous.Remove("researched");
        history.Add(new JsonObject
        {
            ["utc"] = now, ["by"] = Environment.UserName, ["reason"] = reason, ["profile"] = profile,
            ["previous_status"] = old["status"]?.DeepClone(), ["previous_profile"] = old["profile"]?.DeepClone(),
            ["previous_bundle_id"] = old["bundle_id"]?.DeepClone(), ["moved_to"] = Path.GetFileName(aside),
            ["previous_entry"] = previous,
        });
        var e = new JsonObject
        {
            ["status"] = "requeued_user", ["title"] = old["title"]?.DeepClone(), ["organism"] = old["organism"]?.DeepClone(),
            ["research_profile"] = profile, ["researched"] = history, ["updated_utc"] = now,
        };
        if (old["requeued"] is { } rq) e["requeued"] = rq.DeepClone();
        ds[acc] = e;
        string tmp = stateFile + ".tmp";
        File.WriteAllText(tmp, st.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = Envelope.Json.Encoder }));
        File.Move(tmp, stateFile, overwrite: true);
        File.AppendAllText(Path.Combine(stateDir, "batch.log"),
            $"{now}  {acc} RE-SEARCH requested by {Environment.UserName} (was {old["status"]} under {old["profile"]}; {(profile is null ? "profile as routed" : $"profile {profile}")}); folder moved to {Path.GetFileName(aside)}: {reason}\n");
        return new { accession = acc, previous_status = old["status"]?.GetValue<string>(), status = "requeued_user", moved_to = aside, profile };
    }

    private double FreeGb() => new DriveInfo(Path.GetPathRoot(Path.GetFullPath(_runRoot))!).AvailableFreeSpace / 1e9;

    /// <summary>A fetch stopped at the disk floor (v0.4.18): no new deposit starts; the searches under way finish.</summary>
    private volatile bool _diskShort;

    /// <summary>A status the runner does not spend time on again. Clear the state entry to retry.</summary>
    public string Settled(string acc) => Settled(acc, Entry(acc));

    /// <summary><see cref="Settled(string)"/> on a state entry already read.</summary>
    internal string Settled(string acc, JsonObject? entry0)
    {
        // A hold on a deposit holds each of its split searches too (v0.4.43).
        if (_q.Holds.ContainsKey(acc) || _q.Holds.ContainsKey(SearchKey.Accession(acc))) return "on_hold_user";
        string? s = entry0?["status"]?.GetValue<string>();
        // A deposit deferred by a cap, settled by size, or parked on a second organism (v0.4.19) gets ONE more look when the
        // question adds or changes an exception for it: the exception is recorded on that look, so a deposit that still does
        // not fit settles again (D28). v0.4.43: a split search's whole split is compared (Question.ExceptionStamp), and a
        // split whose groups overlap gets its look the same way.
        if (s is not null && (s.StartsWith("deferred_", StringComparison.Ordinal) || s is "skipped_selection_empty" or "waiting_other_organism" or SplitOverlapStatus)
            && _q.ExceptionStamp(acc) is { } stamp && entry0?["exception"]?.GetValue<string>() != stamp)
            return "";
        // v0.4.21: a deposit a size gate deferred gets ONE more look when the machine's [deposit_limits] change and now fit
        // what its deferral measured; the look records the limits, so a deposit that still does not fit settles again.
        if (s is not null && Limits is { } lim && entry0 is { } entry
            && entry["machine_limits"]?.GetValue<string>() != lim.Describe() && lim.Admits(s, entry))
            return "";
        // v0.4.46 (G69): an isobaric deposit waiting for its design gets ONE more look when the question's design SDRF for it
        // is added or changed; the look records the new stamp, so a design that still gives none settles it again.
        // The same for a MassIVE or jPOST deposit waiting for its design SDRF. One an earlier release settled because it could not
        // fetch from its repository gets its look now; this release never writes that status for such a deposit.
        var otherHost = HostOf(entry0);
        if (s == OtherRepositoryStatus && otherHost is not null)
            return "";
        if (s is not null && (s == IsobaricDesignStatus || s == otherHost?.DesignStatus) && entry0?["design_stamp"]?.GetValue<string>() != DesignStamp(acc))
            return "";
        // Decision 0151: a DIA deposit no library fitted gets another look once the machine names one that does.
        if (s == DiaLibraryChoice.WaitingStatus && entry0?["dia_energies"] is JsonObject set && entry0["organism"]?.GetValue<string>() is { } organism
            && DiaLibraryChoice.Choose(_m.DiaLibraries, organism, set.ToDictionary(kv => kv.Key, kv => kv.Value?.GetValue<double>())).Library is not null)
            return "";
        return s is not null && (s is "fetch_failed" or "probe_fetch_failed" or "search_failed"
                                 || s.StartsWith("deferred_", StringComparison.Ordinal) || s.StartsWith("skipped_", StringComparison.Ordinal)
                                 || s.StartsWith("excluded_", StringComparison.Ordinal) || s.StartsWith("waiting_", StringComparison.Ordinal))
            ? s : "";
    }

    /// <summary>
    /// The question's <c>species</c> exception over the queue's organism (v0.4.19, aging PXR-A109: PXD068498 is rat, filed
    /// as mouse in PRIDE). Everything downstream (database, probe judge, library, manifest taxon) follows the result.
    /// </summary>
    internal QueueEntry WithQuestionSpecies(QueueEntry e) =>
        _q.ExceptionFor(e.Accession)?.Species is { } sp && sp != e.Organism ? e with { Organism = sp, QueuedOrganism = e.Organism } : e;

    /// <summary>A split deposit's park for two groups that take the same raw file (v0.4.43).</summary>
    internal const string SplitOverlapStatus = "waiting_split_overlap";

    /// <summary>The raw files two or more groups of <paramref name="split"/> take, said for the decisions row, or null.</summary>
    internal string? SplitOverlap(SplitGroup split, IEnumerable<UsefulProteomicsDatabases.PrideArchiveFile> all)
    {
        var twice = all.Where(f => f.FileName.EndsWith(".raw", StringComparison.OrdinalIgnoreCase))
            .Select(f => (f.FileName, Groups: split.Keys.Where(k => _q.ExceptionFor(k)?.Keeps(f.FileName) == true).Select(k => SearchKey.Group(k)!).ToList()))
            .Where(x => x.Groups.Count > 1).OrderBy(x => x.FileName, StringComparer.Ordinal).ToList();
        if (twice.Count == 0) return null;
        return $"{twice.Count} raw file(s) of {split.Accession} are in more than one group of its split, and a file is searched in one group only: "
            + string.Join("; ", twice.Take(10).Select(x => $"{x.FileName} ({string.Join(", ", x.Groups)})")) + (twice.Count > 10 ? $"; and {twice.Count - 10} more" : "");
    }

    /// <summary>
    /// v0.4.43 (D33): a deposit the question splits (<c>[splits.PXD...]</c>) is queued as its groups' searches, in its own
    /// place and in the question's order, each keyed <c>&lt;accession&gt;-&lt;group&gt;</c>; <see cref="WithQuestionSpecies"/>
    /// then gives each its group's species. The deposit's own key is no longer queued, so it is neither searched whole nor
    /// caught up again; its earlier search stays on disk, and its manifest entry is retired when the first group is delivered.
    /// </summary>
    /// <remarks>G150 (2026-11-28): a split deposit a person put back with <c>batch retry</c> or <c>batch research</c> (status
    /// <c>requeued_user</c>) that the queue does not list is queued too, ahead of the queue, as its groups.
    /// <see cref="RequestedFirst"/> skips a split deposit, so before this nothing searched it: PXD022694, split by species
    /// (aging D219) and retried on 2026-11-21, waited a week through three driver starts.</remarks>
    internal IReadOnlyList<QueueEntry> Expand(IReadOnlyList<QueueEntry> queue)
    {
        var listed = queue.Select(e => e.Accession).ToHashSet(StringComparer.Ordinal);
        var requeued = State()["datasets"]!.AsObject()
            .Where(kv => !listed.Contains(kv.Key) && _q.SplitKeysOf(kv.Key) is not null)
            .Select(kv => (Acc: kv.Key, O: kv.Value!.AsObject()))
            .Where(x => x.O["status"]?.GetValue<string>() == "requeued_user" && x.O["organism"]?.GetValue<string>() is not null)
            .OrderBy(x => x.O["updated_utc"]?.GetValue<string>() ?? "", StringComparer.Ordinal).ThenBy(x => x.Acc, StringComparer.Ordinal)
            .Select(x => new QueueEntry(x.Acc, x.O["title"]?.GetValue<string>() ?? "", x.O["organism"]!.GetValue<string>()))
            .ToList();
        foreach (var e in requeued) Log($"{e.Accession} queued as its split groups: a person put it back (batch retry or research), and no queue lists it");
        queue = requeued.Concat(queue).ToList();
        var seen = new HashSet<string>(queue.Select(e => e.Accession), StringComparer.Ordinal);
        return queue.SelectMany(e => _q.SplitKeysOf(e.Accession) is { } keys
            ? keys.Where(k => !seen.Contains(k)).Select(k => new QueueEntry(k, e.Title, e.Organism))
            : new[] { e }).ToList();
    }

    /// <summary>
    /// The species a PRIDE organism name stands for: its first two words, without the common name, in lower case.
    /// "Mus musculus (mouse)" and "Mus musculus" are one species; "Rattus rattus (black rat)" is not "Rattus norvegicus".
    /// </summary>
    internal static string Species(string prideOrganism)
    {
        var words = System.Text.RegularExpressions.Regex.Replace(prideOrganism, @"\s*\(.*$", "").Trim().ToLowerInvariant()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', words.Take(2));
    }

    private bool SearchedOk(string acc) =>
        File.Exists(Path.Combine(Run(acc), "04_search", "provenance.json"))
        && JsonNode.Parse(File.ReadAllText(Path.Combine(Run(acc), "04_search", "provenance.json")))?["success"]?.GetValue<bool>() == true;

    // ------------------------------------------------------------------ the loop

    public async Task RunAsync(IReadOnlyList<QueueEntry> queue, CancellationToken ct)
    {
        if (_m.Worker is not null)
        {
            ClaimOrDie();
            try { await WorkerAsync(ct).ConfigureAwait(false); }
            finally { try { File.Delete(PidFile); } catch (IOException) { } }
            return;
        }
        queue = Expand(queue).Select(WithQuestionSpecies).ToList();
        ClaimOrDie();
        Log($"batch start: pid {Environment.ProcessId}, {queue.Count} queued, free {FreeGb():0} GB");
        Log($"  engine   pxreprise {Provenance.RunRecord.Versions()["pxreprise"]}");
        Log($"  question {_q.SourceFile} ({_q.Name}); profiles {string.Join(", ", _q.Profiles)}");
        Log($"  manifest {_q.Publish?.Manifest ?? "(none)"}");
        Log($"  datarepo {_m.DataRepo ?? "(none)"}");
        if (_m.DepositLimits is not null || _m.ProbeSearchMinutes is not null)
            Log($"  limits   machine [deposit_limits] {(_m.DepositLimits?.Describe() is { Length: > 0 } dl ? dl : "(none)")}"
                + (_m.ProbeSearchMinutes is { } pm ? $"; probe_search_minutes {pm:0.#}" : "") + "; the profiles' own values otherwise");
        if (_m.Workers is { } workers) StartControlling(workers);
        CancellationTokenSource? stopPublishing = null;
        Task? publisher = null;
        bool ranOut = false;
        try
        {
            if (_m.DataRepo is not null)
            {
                var (started, vrc, version) = await DataRepoVersionAsync(_m.DataRepo, ct, DataRepoVersionForTest).ConfigureAwait(false);
                // A datarepo of the engine's own release takes --json too: a pair the binaries workflow stamps 0.0.0-dev,
                // which D73 lets run together, is one build of today's code (dataRepo 149)
                _ingestJson = vrc == 0 && (TakesIngestJson(version) || SameRelease(Provenance.RunRecord.Versions()["pxreprise"], version));
                Log($"  datarepo version: {(version.Length > 0 ? version : $"unknown (rc {vrc})")}; ingest reads {(_ingestJson ? "the --json envelope" : "the exit code")}");
                // D73: one release holds both programs, so a datarepo from another release stops the batch before any deposit.
                if (started && OtherRelease(_m.DataRepo, Provenance.RunRecord.Versions()["pxreprise"], vrc, version) is { } refusal)
                {
                    Log($"batch refused: {refusal}");
                    throw new ConfigException(_m.SourceFile, refusal);
                }
            }
            SyncRestrictions();
            await ReconcileAsync(queue, ct).ConfigureAwait(false);
            if (Publishes)
            {
                var pub = _q.Publish!;
                Log($"  publish  at most every {pub.EveryHours:0.#} h, when something was delivered since the last success; limit {pub.TimeoutHours:0.#} h; {AwaitingPublish().Count} deposit(s) waiting, next {PublishWhen()}");
                stopPublishing = new CancellationTokenSource();
                publisher = Task.Run(() => PublishLoopAsync(stopPublishing.Token, ct), CancellationToken.None);
            }
            // Pass 1 walks the queue; each later pass walks only the deposits PRIDE or UniProt failed to serve, after a
            // wait. The pass count bounds the loop: an outage longer than fetch_passes waits leaves them for the next run.
            var walk = queue;
            for (int pass = 1; ; pass++)
            {
                if (!await WalkAsync(walk, ct).ConfigureAwait(false)) return;
                walk = queue.Where(e => Retriable(e.Accession)).ToList();
                if (walk.Count == 0) { Log("queue exhausted"); ranOut = true; return; }
                string which = string.Join(", ", walk.Take(10).Select(e => e.Accession)) + (walk.Count > 10 ? ", ..." : "");
                if (pass >= _m.FetchPasses)
                {
                    Log($"queue exhausted; {walk.Count} deposit(s) still waiting on PRIDE or UniProt after {pass} pass(es) ({which}): run the batch again later");
                    ranOut = true;
                    return;
                }
                Log($"pass {pass} done; {walk.Count} deposit(s) failed on PRIDE or UniProt availability, or on a runtime change ({which}); pass {pass + 1} in {_m.PassWaitMinutes:0} min");
                if (!await WaitAsync(TimeSpan.FromMinutes(_m.PassWaitMinutes), ct).ConfigureAwait(false)) return;
            }
        }
        finally
        {
            await EndPublishingAsync(stopPublishing, publisher, ranOut, ct).ConfigureAwait(false);
            try { File.Delete(PidFile); } catch (IOException) { }
        }
    }

    /// <summary>
    /// The driver's end: a publish under way finishes (STOP drains, it never kills a build). A driver that ran out of
    /// queue publishes what still waits at once, since no search competes for the disk any more; one stopped by STOP or
    /// the disk floor leaves it to the next driver, and says so.
    /// </summary>
    private async Task EndPublishingAsync(CancellationTokenSource? stop, Task? publisher, bool ranOut, CancellationToken ct)
    {
        if (publisher is null) return;
        if (_publishRunning) Log("the publish under way finishes before the driver exits");
        stop!.Cancel();
        await publisher.ConfigureAwait(false);
        stop.Dispose();
        if (ct.IsCancellationRequested || AwaitingPublish() is not { Count: > 0 } waiting) return;
        if (!ranOut)
        {
            Log($"{waiting.Count} deposit(s) delivered but not yet published ({Brief(waiting)}): the next driver publishes them first");
            return;
        }
        Log($"queue done: publishing the {waiting.Count} deposit(s) waiting now, not at the schedule");
        try { await PublishIfDueAsync(true, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or JsonException or InvalidOperationException or OperationCanceledException)
        {
            Log($"PUBLISH could not run: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>One walk of <paramref name="queue"/>. True when it ran out; false when STOP, the disk floor or cancellation ended it.</summary>
    private async Task<bool> WalkAsync(IReadOnlyList<QueueEntry> queue, CancellationToken ct)
    {
        // Up to search_slots searches run at once (the maintainer, 2026-10-07: "start a second search immediately following any
        // complete download"). The next deposit is screened, probed and fetched while they run (network-bound), and starts
        // as soon as it is downloaded and a slot is free. With one slot this is the old rhythm: search one, fetch the next.
        int slots = Math.Max(1, _m.SearchSlots);
        var running = new List<(Task Task, string Organism)>();
        var consumed = new HashSet<string>(StringComparer.Ordinal);
        bool ranOut = false, stopped = false;
        Task<bool>? stocking = null;   // a deposit on its way to a search worker while this walk waits for a slot
        try
        {
            while (!ct.IsCancellationRequested)
            {
                // Begun while the last deposit waited for its slot. One pick at a time: it ends before the next is made.
                if (stocking is not null) { await stocking.ConfigureAwait(false); stocking = null; }
                if (File.Exists(StopFile)) { stopped = true; break; }
                if (FreeGb() < _m.MinFreeGb) { Log($"free space {FreeGb():0} GB below {_m.MinFreeGb:0} GB floor: stopping"); break; }
                var ready = await NextReadyAsync(queue, consumed, running, ct).ConfigureAwait(false);
                if (ready is null && _diskShort)
                {
                    Log($"a fetch reached the disk floor (free {FreeGb():0} GB): stopping once the {running.Count} search(es) under way finish");
                    break;
                }
                if (ready is null) { stopped = File.Exists(StopFile); ranOut = !ct.IsCancellationRequested && !stopped; break; }
                bool nothingToLeave = false;
                while (running.Count >= slots)
                {
                    var searches = running.Select(r => r.Task);
                    // The search workers are looked after meanwhile: this wait can last hours, and they stood idle through it.
                    if (_searchers.Count > 0 && _searchWindow > 0)
                    {
                        if (!nothingToLeave) stocking ??= StockSearchWorkersAsync(queue, consumed, ct);
                        Task look = stocking ?? Task.Delay(WorkerPoll, CancellationToken.None);
                        if (await Task.WhenAny(searches.Append(look)).ConfigureAwait(false) == look)
                        {
                            nothingToLeave = stocking is not null && !await stocking.ConfigureAwait(false);
                            stocking = null;
                            continue;
                        }
                    }
                    var done = await Task.WhenAny(searches).ConfigureAwait(false);
                    running.RemoveAll(r => r.Task == done);
                    await done.ConfigureAwait(false);   // a search that threw ends the driver, as it always did
                }
                var (e, profile) = ready.Value;
                // v0.4.10: STOP written while this deposit downloaded or waited for a slot. It is left fetched for the next
                // driver instead of starting one more search: PXD008934 (2026-10-12) finished downloading 85 min after STOP
                // and its 6 h search held the pin swap until it ended.
                if (File.Exists(StopFile))
                {
                    Log($"{e.Accession} fetched, but STOP is present: not searched by this driver; the next one searches it");
                    stopped = true;
                    break;
                }
                // Task.Run: the search begins with the full-file QC, which is synchronous and must not hold up the next fetch.
                running.Add((Task.Run(() => SearchSlotAsync(e, profile, ct), CancellationToken.None), e.Organism));
            }
            if (stocking is not null) { await stocking.ConfigureAwait(false); stocking = null; }
            if (stopped)
            {
                if (running.Count == 0) Log("STOP file present: finishing (no search under way)");
                else await DownloadWhileDrainingAsync(queue, consumed, running, ct).ConfigureAwait(false);
            }
            // Whatever ended the walk (STOP, the disk, an empty queue), the searches under way can last hours yet. What a search
            // worker hands back until they end is delivered by this driver, whose release it was made under.
            await MeanwhileAsync(Task.WhenAll(running.Select(r => r.Task)), () => { TendSearchWorker(ct); return Task.CompletedTask; }).ConfigureAwait(false);
            TendSearchWorker(ct);
        }
        finally
        {
            // STOP drains: every search under way finishes and is delivered before the walk ends.
            await Task.WhenAll(running.Select(r => r.Task).Append(stocking ?? Task.CompletedTask)).ConfigureAwait(false);
            await Task.WhenAll(_takingIn).ConfigureAwait(false);
            _takingIn.Clear();
        }
        return ranOut;
    }

    private async Task SearchSlotAsync(QueueEntry e, Profile profile, CancellationToken ct)
    {
        SearchStarted(e.Accession);
        try { await (SearchForTest ?? SearchAndDeliverAsync)(e, profile, ct).ConfigureAwait(false); }
        finally { SearchEnded(e.Accession); }
    }

    /// <summary>Tests only: replaces the probe and the whole-deposit fetch (returns the profile, or null to skip).</summary>
    internal Func<QueueEntry, CancellationToken, Task<Profile?>>? PrepareForTest { get; set; }

    /// <summary>Tests only: replaces the search and its delivery (on a search worker, the search and its cleanup).</summary>
    internal Func<QueueEntry, Profile, CancellationToken, Task>? SearchForTest { get; set; }

    /// <summary>Waits between passes, watching for STOP each minute. False when STOP or cancellation ended the wait.</summary>
    internal async Task<bool> WaitAsync(TimeSpan wait, CancellationToken ct)
    {
        var until = WaitClock() + wait;
        while (WaitClock() < until)
        {
            if (File.Exists(StopFile)) { Log("STOP file present: finishing"); return false; }
            var left = until - WaitClock();
            // The deadline can pass after the check above. Task.Delay rounds toward zero, so a time left of -1 ms means
            // "forever" and anything below it throws. Either would end or hang a driver at the end of an ordinary wait.
            if (left <= TimeSpan.Zero) break;
            try { await Task.Delay(left < TimeSpan.FromMinutes(1) ? left : TimeSpan.FromMinutes(1), ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return false; }
        }
        return !File.Exists(StopFile) && !ct.IsCancellationRequested;
    }

    /// <summary>
    /// Left for a later pass by unavailability: downloads that exhausted their attempts (<c>*_unavailable</c>), a
    /// screen, database or listing call that never got an answer (still <c>probing</c>), or a search the .NET runtime
    /// changed under (<c>search_interrupted</c>, G5).
    /// </summary>
    internal bool Retriable(string acc) =>
        !File.Exists(Path.Combine(Run(acc), "04_search", "provenance.json")) && Settled(acc).Length == 0
        && Entry(acc)?["status"]?.GetValue<string>() is "fetch_unavailable" or "probe_fetch_unavailable" or "probing" or "search_interrupted"
            or ProbedByWorkerStatus;

    /// <summary>
    /// A failed probe or whole-deposit fetch. Unavailability that outlasted every attempt (PRIDE down for hours, S52) is
    /// not the deposit's fault: it is left unsettled for a later pass, up to <c>fetch_passes</c> in all, then settled.
    /// Anything else (a checksum mismatch, a 404, a full disk) settles at once, as before.
    /// </summary>
    internal void RecordFetchFailure(string acc, bool probe, Exception ex)
    {
        string what = probe ? "PROBE fetch" : "FETCH";
        if (ex is DiskFloorException)
        {
            // v0.4.18: the deposit is not at fault. It is left unsettled with the files it has, which the next driver checks
            // against PRIDE's checksums instead of downloading again, and this driver stops as it does at the floor.
            _diskShort = true;
            Log($"{acc} {what} paused at the disk floor: {ex.Message}. Left for the next driver; no new deposit starts");
            Record(acc, ("status", "fetch_paused_disk"), ("detail", ex.Message));
            // v0.4.39: the stop needs a person (D34), so it is announced like a park.
            if (DecisionsNeeded.Announce(_runRoot, acc, "fetch_paused_disk", ex.Message) is { } d)
                Log($"{acc} DECISION NEEDED (fetch_paused_disk): {d.Question} Listed in {DecisionsNeeded.FileName}.");
            return;
        }
        string settled = probe ? "probe_fetch_failed" : "fetch_failed";
        string why = FetchStage.Describe(ex);
        if (!FetchStage.IsTransient(ex))
        {
            Log($"{acc} {what} failed: {why}");
            Record(acc, ("status", settled), ("detail", why));
            if (!probe) Investigate(acc, settled, why);
            return;
        }
        int used = (Entry(acc)?["unavailable_passes"]?.GetValue<int>() ?? 0) + 1;
        if (used >= _m.FetchPasses)
        {
            Log($"{acc} {what} failed on availability, pass {used} of {_m.FetchPasses}: settled. {why}");
            Record(acc, ("status", settled), ("detail", why), ("unavailable_passes", used));
            if (!probe) Investigate(acc, settled, why);
            return;
        }
        Log($"{acc} {what} failed on availability, pass {used} of {_m.FetchPasses}: retry next pass. {why}");
        Record(acc, ("status", probe ? "probe_fetch_unavailable" : "fetch_unavailable"), ("detail", why), ("unavailable_passes", used));
    }

    /// <summary>The species of the searches still under way. A slot is emptied only when the next search needs it, so a finished
    /// one stays listed: it held PXD065636 back on 2026-12-23.</summary>
    internal static HashSet<string> SpeciesBeingSearched(IEnumerable<(Task Task, string Organism)> running) =>
        running.Where(r => !r.Task.IsCompleted).Select(r => r.Organism).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The next deposit ready to search: screened, probed and fully fetched. In queue order, except that a deposit of a
    /// species no running search has goes first (the maintainer: "just try to alternate species"), because two searches of one
    /// species cannot both extend its spectral library: the second to finish is refused registration, by design. Every
    /// <c>catch_up_every</c>-th start is a catch-up re-search instead, when one is due (D39). Null when nothing is left.
    /// </summary>
    private async Task<(QueueEntry, Profile)?> NextReadyAsync(IReadOnlyList<QueueEntry> queue, HashSet<string> consumed,
        IReadOnlyList<(Task Task, string Organism)> running, CancellationToken ct)
    {
        // v0.4.26: the deposits left to the probe worker, set aside for this look only.
        var waiting = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            while (!ct.IsCancellationRequested && !File.Exists(StopFile) && !_diskShort)
            {
                if (_m.Workers is not null) TendWorker(queue, consumed);
                TendSearchWorker(ct);
                // Before any other pick: a deposit that passed its probe costs this machine nothing to leave to a search worker with room.
                while (await LeaveAPassAsync(queue, consumed, ct).ConfigureAwait(false)) { }
                // Asked again at each pick: a search can end while a deposit here is probed.
                var busy = SpeciesBeingSearched(running);
                bool catchUpTurn = _m.CatchUpEvery > 0 && (_started + 1) % _m.CatchUpEvery == 0;
                var catchUp = catchUpTurn ? CatchUpCandidate(queue, consumed, busy) : null;
                var e = catchUp ?? PickNext(queue, consumed, busy);
                // v0.4.21: with no new deposit left, every start is a catch-up re-search while one is due. The queue ran out on
                // 2026-10-17 with 91 deposits still searched under profiles the question no longer names.
                if (e is null && _m.CatchUpEvery > 0 && !catchUpTurn) e = catchUp = CatchUpCandidate(queue, consumed, busy);
                if (e is null)
                {
                    // v0.4.29: a deposit assigned outside the queue (a catch-up re-search) is waited for too.
                    if (_m.Workers is not null && !WorkerQuiet()) waiting.UnionWith(AssignedToWorker().Where(a => !consumed.Contains(a)));
                    // Decision 0115: and a whole search left to the search worker, until its quiet or assignment limit takes it back.
                    var away = LeftToSearchers();
                    // Decision 0160: and a pass too large for this machine, until a search worker that takes it has room.
                    var larger = WaitingForALargerSearcher();
                    if (waiting.Count + away.Count + larger.Count == 0) return null;
                    // Everything left waits on the workers: look again in a while (STOP is watched meanwhile).
                    if (DateTime.UtcNow - _waitLogged > TimeSpan.FromMinutes(30))
                    {
                        if (waiting.Count > 0) Log($"waiting on the probe worker for {waiting.Count} deposit(s) ({Brief(waiting.Order(StringComparer.Ordinal).ToList())}); nothing else to start");
                        foreach (var g in away.GroupBy(x => x.Worker, x => x.Accession))
                            Log($"waiting on {SearcherLabel(g.Key)} for {g.Count()} deposit(s) ({Brief(g.Order(StringComparer.Ordinal).ToList())}); nothing else to start");
                        if (larger.Count > 0) Log($"{larger.Count} deposit(s) too large to be searched here wait for a search worker that takes them ({Brief(larger.Order(StringComparer.Ordinal).ToList())})");
                        _waitLogged = DateTime.UtcNow;
                    }
                    consumed.ExceptWith(waiting);
                    consumed.ExceptWith(larger);
                    waiting.Clear();
                    if (!await WaitAsync(WorkerPoll, ct).ConfigureAwait(false)) return null;
                    continue;
                }
                consumed.Add(e.Accession);
                // v0.4.29 (the maintainer, 2026-10-20: "keep the worker stocked with probe sets that are five or 10 spots down the
                // line"): the worker's assignments are made by TendWorker, beyond the next `gap` deposits. Whatever this walk
                // reaches unassigned is probed here; an assigned deposit waits for its package, unless taken back.
                if (_m.Workers is not null && WorkerPassProfile(e.Accession) is null && RouteToWorker(e.Accession) == WorkerRoute.Pending)
                {
                    waiting.Add(e.Accession);
                    continue;
                }
                if (catchUp is not null && !StartCatchUp(e)) continue;
                if (WorkerPassProfile(e.Accession) is null && !TakeKeptPass(e.Accession)) Record(e.Accession, ("status", "probing"), ("title", e.Title), ("organism", e.Organism));
                if (await PrepareWhileStockingAsync(e, queue, consumed, ct).ConfigureAwait(false) is { } profile)
                {
                    _started++;
                    _waitLogged = default;
                    return (e, profile);
                }
                // Decision 0115: left to the search worker, not settled: this walk takes it again if it is taken back.
                if (StatusOf(Entry(e.Accession)) == SearchAssignedStatus || WaitsForALargerSearcher(e.Accession)) consumed.Remove(e.Accession);
            }
            return null;
        }
        finally { consumed.ExceptWith(waiting); }
    }

    /// <summary>
    /// The screen, the probe and the whole-deposit fetch: the profile to search with, or null when settled otherwise. A
    /// deposit the probe worker passed skips the probe (v0.4.26), after this machine's own duplicate screen. Null too when
    /// the search worker has room for it (decision 0115, <see cref="LeaveToSearchWorkerAsync"/>): it fetches the rest and searches.
    /// </summary>
    /// <param name="searchHere">False for a deposit prepared for a search worker only (<see cref="LeaveAsync"/>): one that no
    /// worker takes after all is not fetched, but waits as a pass, to be fetched here in its turn with no second probe.</param>
    private async Task<Profile?> PrepareAsync(QueueEntry e, CancellationToken ct, bool searchHere = true)
    {
        if (PrepareForTest is { } prepare) return await prepare(e, ct).ConfigureAwait(false);
        // v0.4.45: before the probe's fetch rewrites the fetch manifest, an interrupted search's finished calibrations become
        // stand-ins for their raws (CalibratedStandIns), with the manifest entries they need.
        HarvestCalibrations(e.Accession);
        Profile? profile;
        if (WorkerPassProfile(e.Accession) is { } passed)
            profile = await ScreenWorkerPassAsync(e, passed, ct).ConfigureAwait(false) ? passed : null;
        else
            profile = await (ProbeForTest ?? ProbeAsync)(e, ct).ConfigureAwait(false);
        if (profile is not null) KeepPass(e.Accession, profile, WorkerPassProfile(e.Accession) is null ? null : Entry(e.Accession)!["probed_by"]);
        if (profile is not null && await LeaveToSearchWorkerAsync(e, profile, ct).ConfigureAwait(false)) return null;
        if (profile is not null && TooLargeHere(e.Accession) && !_searchers.Any(w => _m.Workers!.SearcherTakes(w.Share.Name, EstimatedMs2(e.Accession))))
        {
            string why = $"estimated {Entry(e.Accession)![EstimatedMs2Key]!.GetValue<double>() / 1e6:0.00}M MS2, above [workers] here_max_est_ms2 and every search worker's search_max_est_ms2";
            Log($"{e.Accession} DEFERRED: {why}. After raising one of them, put it back with `batch retry`.");
            Record(e.Accession, ("status", "deferred_search_too_large"), ("detail", why), LimitsField());
            return null;
        }
        if (profile is not null && (!searchHere || TooLargeHere(e.Accession)))
        {
            // Offered and not taken: searched here in its turn. One only its size kept from the worker with room is offered again.
            if (!TooLargeHere(e.Accession) && !OnlyItsSizeKeepsIt(e.Accession)) _notLeft[e.Accession] = true;
            Record(e.Accession, ("status", ProbedByWorkerStatus), ("profile", profile.Key), ("probed_by", Entry(e.Accession)?["probed_by"]?.DeepClone() ?? Environment.MachineName));
            return null;
        }
        return profile is not null && await (FetchWholeForTest ?? FetchWholeAsync)(e, profile, ct).ConfigureAwait(false) ? profile : null;
    }

    /// <summary>
    /// <see cref="PrepareAsync"/> for this walk, with the workers looked after until it ends: its probe or its download can last
    /// hours. On 2026-12-24 two search workers stood idle beside six passes through one probe, and a search one had handed back
    /// was not taken in for four hours, until a driver of the next release refused it. Deposits that passed are left meanwhile, and
    /// a search worker with nothing at all probes one itself (<see cref="LeaveProbes"/>): a second probe here would slow the
    /// one under way. While STOP drains, finished searches are still taken in.
    /// </summary>
    private async Task<Profile?> PrepareWhileStockingAsync(QueueEntry e, IReadOnlyList<QueueEntry> queue, HashSet<string> consumed, CancellationToken ct, bool searchHere = true)
    {
        if (_searchers.Count == 0) return await PrepareAsync(e, ct, searchHere).ConfigureAwait(false);
        // Task.Run: a probe's QC is synchronous.
        var preparing = Task.Run(() => PrepareAsync(e, ct, searchHere), CancellationToken.None);
        await MeanwhileAsync(preparing, async () =>
        {
            if (_m.Workers is not null && !File.Exists(StopFile)) TendWorker(queue, consumed);
            TendSearchWorker(ct);
            while (!preparing.IsCompleted && await LeaveAPassAsync(queue, consumed, ct).ConfigureAwait(false)) { }
            LeaveProbes(queue, consumed);
        }).ConfigureAwait(false);
        return await preparing.ConfigureAwait(false);
    }

    /// <summary>Waits for <paramref name="work"/> to end, however it ends, and looks (<paramref name="look"/>) every <see cref="WorkerPoll"/> until then.</summary>
    private async Task MeanwhileAsync(Task work, Func<Task> look)
    {
        while (await Task.WhenAny(work, Task.Delay(WorkerPoll, CancellationToken.None)).ConfigureAwait(false) != work) await look().ConfigureAwait(false);
    }

    /// <summary>
    /// STOP drains (v0.4.10; the maintainer, 2026-10-12: "I don't know why we have to stop downloads"). No new search starts, but
    /// downloading goes on while the searches under way finish: each next deposit is screened, probed and fetched whole as
    /// usual and left <c>fetched</c>. The next driver checks those files against PRIDE's checksums instead of downloading
    /// them again, and searches the deposits first, since they lead the queue. When the last search ends, the download in
    /// flight is cut (its deposit stays unsettled, so the next driver takes it up) and the driver exits: the drain lasts no
    /// longer than the searches it waits for.
    /// </summary>
    private async Task DownloadWhileDrainingAsync(IReadOnlyList<QueueEntry> queue, HashSet<string> consumed,
        List<(Task Task, string Organism)> running, CancellationToken ct)
    {
        Log($"STOP file present: no new search; downloading ahead while the {running.Count} search(es) under way finish");
        using var cut = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var searches = Task.WhenAll(running.Select(r => r.Task));
        var ahead = Task.Run(() => DownloadAheadAsync(queue, consumed, cut.Token), CancellationToken.None);
        await MeanwhileAsync(Task.WhenAny(searches, ahead), () => { TendSearchWorker(ct); return Task.CompletedTask; }).ConfigureAwait(false);
        if (!ahead.IsCompleted) Log("the searches under way have finished: the download ahead is cut; the next driver goes on with it");
        cut.Cancel();
        var fetched = await ahead.ConfigureAwait(false);
        Log(fetched.Count == 0 ? "downloaded ahead for the next driver: none"
            : $"downloaded ahead for the next driver: {fetched.Count} deposit(s) ({string.Join(", ", fetched)})");
    }

    private async Task<List<string>> DownloadAheadAsync(IReadOnlyList<QueueEntry> queue, HashSet<string> consumed, CancellationToken cut)
    {
        var fetched = new List<string>();
        var none = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            while (!cut.IsCancellationRequested)
            {
                if (FreeGb() < _m.MinFreeGb || _diskShort) { Log($"free space {FreeGb():0} GB at the {_m.MinFreeGb:0} GB floor: no more downloading ahead"); break; }
                // Queue order only: no catch-up re-search starts here (it moves a delivered search aside), and the species
                // turn is the next driver's to take.
                if (PickNext(queue, consumed, none) is not { } e) break;
                consumed.Add(e.Accession);
                // v0.4.26: the worker probes it. Nothing is assigned while STOP drains: the next driver does that.
                if (_m.Workers is not null && WorkerPassProfile(e.Accession) is null && RouteToWorker(e.Accession) != WorkerRoute.Local) continue;
                if (WorkerPassProfile(e.Accession) is null && !TakeKeptPass(e.Accession)) Record(e.Accession, ("status", "probing"), ("title", e.Title), ("organism", e.Organism));
                if (await PrepareAsync(e, cut).ConfigureAwait(false) is not null)
                {
                    fetched.Add(e.Accession);
                    Log($"{e.Accession} downloaded ahead under STOP: left fetched; the next driver searches it");
                }
            }
        }
        catch (Exception) when (cut.IsCancellationRequested)
        {
            // The cut: the deposit in flight keeps its unsettled status (probing or fetching), and a .partial is deleted
            // by the download itself; an Aspera transfer's ascp is killed with it (Aspera.DownloadAsync).
        }
        return fetched;
    }

    /// <summary>
    /// The first queued deposit not yet done, preferring one whose species no running search has. A deposit downloaded
    /// already goes first, then (v0.4.34) one a person asked for with <c>batch retry</c> or <c>batch research</c>, then
    /// (v0.4.29) one the probe worker passed.
    /// </summary>
    private QueueEntry? PickNext(IReadOnlyList<QueueEntry> queue, HashSet<string> consumed, IReadOnlySet<string> busy)
    {
        if (DownloadedFirst(queue, consumed, busy) is { } ready) return ready;
        if (RequestedFirst(queue, consumed, busy) is { } asked) return asked;
        var larger = WaitingForALargerSearcher();
        if (_m.Workers is not null && WorkerPassFirst(queue, larger.Count == 0 ? consumed : [.. consumed, .. larger], busy) is { } pass) return pass;
        QueueEntry? first = null;
        foreach (var x in queue)
        {
            if (consumed.Contains(x.Accession) || larger.Contains(x.Accession)) continue;
            // Not consumed (v0.4.29): a searched deposit stays a catch-up candidate. Marking it consumed hid every deposit the
            // queue lists from CatchUpCandidate, so from 2026-10-18 no catch-up started and the queue "ran out" on
            // 2026-10-22 with 81 D39 re-searches due; only deposits no longer in the queue had been caught up.
            if (File.Exists(Path.Combine(Run(x.Accession), "04_search", "provenance.json"))) continue;
            var o = Entry(x.Accession);
            if (WithASearchWorker(o)) continue;
            string settled = Settled(x.Accession, o);
            if (settled.Length > 0) { Log($"{x.Accession} skipped: {settled} on a previous pass"); consumed.Add(x.Accession); continue; }
            if (!busy.Contains(x.Organism)) return x;
            first ??= x;
        }
        return first;
    }

    /// <summary>
    /// v0.4.12: a deposit whose selected raw files are all on disk goes ahead of the queue order (another species first, as
    /// in <see cref="PickNext"/>). After the v0.4.11 swap (2026-10-13), PXD015239, PXD026335 and PXD015727 sat downloaded
    /// while the driver fetched PXD009212 (57 x 2.2 GB, about 2 h) with both search slots idle. Null when there is none.
    /// </summary>
    internal QueueEntry? DownloadedFirst(IReadOnlyList<QueueEntry> queue, ISet<string> consumed, IReadOnlySet<string> busy)
    {
        var ds = State()["datasets"]!.AsObject();
        QueueEntry? first = null;
        foreach (var x in queue)
        {
            if (consumed.Contains(x.Accession) || ds[x.Accession]?["n_listed"] is not JsonValue nv || !nv.TryGetValue<int>(out int listed) || listed <= 0)
                continue;
            if (WithASearchWorker(ds[x.Accession])) continue;
            string spectra = Path.Combine(Run(x.Accession), "02_fetch", "spectra");
            if (!Directory.Exists(spectra)) continue;
            // v0.4.45: a raw a calibrated stand-in replaces counts as here (PXD028799: 14 raws and 34 stand-ins of 48).
            var here = Directory.EnumerateFiles(spectra, "*.raw").Select(f => Path.GetFileName(f)).ToHashSet(StringComparer.Ordinal);
            here.UnionWith(Search.CalibratedStandIns.In(spectra).Select(s => s.RawName));
            if (here.Count < listed) continue;
            if (File.Exists(Path.Combine(Run(x.Accession), "04_search", "provenance.json")) || Settled(x.Accession).Length > 0) continue;
            if (!busy.Contains(x.Organism)) return x;
            first ??= x;
        }
        return first;
    }

    /// <summary>
    /// v0.4.34: a deposit a person put back with <c>batch retry</c> or <c>batch research</c> (status <c>requeued_user</c>)
    /// goes ahead of the queue order, oldest request first (another species first, as in <see cref="PickNext"/>). Both
    /// verbs used to leave it at its place in the queue: PXD024633's @12 re-search, asked for 2026-10-29, waited three
    /// days as entry 235 of 295 behind every new deposit. Read from the state, so a deposit the queue does not list is
    /// found too. Null when there is none.
    /// </summary>
    internal QueueEntry? RequestedFirst(IReadOnlyList<QueueEntry> queue, ISet<string> consumed, IReadOnlySet<string> busy)
    {
        var picks = new List<(QueueEntry E, string When)>();
        foreach (var (acc, node) in State()["datasets"]!.AsObject())
        {
            if (consumed.Contains(acc) || node is not JsonObject o || o["status"]?.GetValue<string>() != "requeued_user" || _q.SplitKeysOf(acc) is not null) continue;
            if (File.Exists(Path.Combine(Run(acc), "04_search", "provenance.json"))) continue;
            var qe = queue.FirstOrDefault(x => x.Accession == acc)
                     ?? (o["organism"]?.GetValue<string>() is { } org ? WithQuestionSpecies(new QueueEntry(acc, o["title"]?.GetValue<string>() ?? "", org)) : null);
            if (qe is not null) picks.Add((qe, o["updated_utc"]?.GetValue<string>() ?? ""));
        }
        var pick = picks.OrderBy(p => busy.Contains(p.E.Organism) ? 1 : 0).ThenBy(p => p.When, StringComparer.Ordinal)
            .Select(p => p.E).FirstOrDefault();
        if (pick is not null) Log($"{pick.Accession} taken next: a person asked for it (batch retry or research), so it goes ahead of the queue order");
        return pick;
    }

    /// <summary>
    /// v0.4.29 (the maintainer, 2026-10-20: "when it finishes a probe, then move that repo up the queue on the local box"): a
    /// deposit the probe worker passed goes ahead of every deposit still to be probed here, in queue order (another species
    /// first, as in <see cref="PickNext"/>). It needs no probe here, so this machine's search slots get it soonest. Read
    /// from the state, not the queue, so a catch-up re-search the worker passed is found too. Null when there is none.
    /// </summary>
    internal QueueEntry? WorkerPassFirst(IReadOnlyList<QueueEntry> queue, ISet<string> consumed, IReadOnlySet<string> busy)
    {
        var order = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < queue.Count; i++) order.TryAdd(queue[i].Accession, i);
        var passes = new List<(QueueEntry E, int At, string When)>();
        foreach (var (acc, node) in State()["datasets"]!.AsObject())
        {
            if (consumed.Contains(acc) || node is not JsonObject o || o["status"]?.GetValue<string>() != ProbedByWorkerStatus || _q.SplitKeysOf(acc) is not null) continue;
            if (File.Exists(Path.Combine(Run(acc), "04_search", "provenance.json")) || Settled(acc, o).Length > 0) continue;
            var qe = order.TryGetValue(acc, out int at) ? queue[at]
                : o["organism"]?.GetValue<string>() is { } org ? WithQuestionSpecies(new QueueEntry(acc, o["title"]?.GetValue<string>() ?? "", org)) : null;
            if (qe is not null) passes.Add((qe, order.TryGetValue(acc, out at) ? at : int.MaxValue, o["probe_package_utc"]?.GetValue<string>() ?? ""));
        }
        var pick = passes.OrderBy(p => busy.Contains(p.E.Organism) ? 1 : 0).ThenBy(p => p.At).ThenBy(p => p.When, StringComparer.Ordinal)
            .Select(p => p.E).FirstOrDefault();
        if (pick is not null)
            Log($"{pick.Accession} taken next: {(Entry(pick.Accession)!["probed_by"]?.GetValue<string>() == Environment.MachineName ? "it passed its probe here" : "the probe worker passed it")}, so it goes ahead of the deposits still to be probed here");
        return pick;
    }

    /// <summary>
    /// D39's catch-up: a deposit searched under a profile the question no longer names, ordered by gain (the user,
    /// 2026-10-07): rat first, then a deposit the question now has a curated design for, then the oldest. A species no
    /// running search has goes first among them. Null when none is due.
    /// </summary>
    internal QueueEntry? CatchUpCandidate(IReadOnlyList<QueueEntry> queue, ISet<string> consumed, IReadOnlySet<string> busy)
    {
        var picks = new List<(QueueEntry E, int Rank, string When)>();
        foreach (var (acc, node) in State()["datasets"]!.AsObject())
        {
            // v0.4.43: a deposit the question now splits is searched as its groups (Expand), never caught up whole.
            if (consumed.Contains(acc) || node is not JsonObject o || o["status"]?.GetValue<string>() != "searched" || _q.SplitKeysOf(acc) is not null) continue;
            string? had = o["profile"]?.GetValue<string>();
            if (had is not null && _q.Profiles.Contains(had)) continue;
            if (!File.Exists(Path.Combine(Run(acc), "04_search", "provenance.json"))) continue;
            var qe = queue.FirstOrDefault(x => x.Accession == acc)
                     ?? (o["organism"]?.GetValue<string>() is { } org ? WithQuestionSpecies(new QueueEntry(acc, o["title"]?.GetValue<string>() ?? "", org)) : null);
            if (qe is null) continue;
            int rank = qe.Organism.Equals("rat", StringComparison.OrdinalIgnoreCase) ? 0
                : _q.Designs?.For(acc) is { } design && File.Exists(design) ? 1 : 2;
            picks.Add((qe, rank, o["updated_utc"]?.GetValue<string>() ?? ""));
        }
        return picks.OrderBy(p => busy.Contains(p.E.Organism) ? 1 : 0).ThenBy(p => p.Rank)
            .ThenBy(p => p.When, StringComparer.Ordinal).Select(p => p.E).FirstOrDefault();
    }

    /// <summary>Moves a catch-up deposit's earlier search aside, as <c>batch research</c> does. False when refused.</summary>
    private bool StartCatchUp(QueueEntry e)
    {
        try
        {
            lock (_gate)
                Research(_stateDir, _runRoot, e.Accession, $"D39 catch-up re-search (one in {_m.CatchUpEvery})", null, _q.Publish?.Manifest, byDriver: true);
            Log($"{e.Accession} RE-SEARCH (catch-up, one in {_m.CatchUpEvery}): earlier search moved aside");
            return true;
        }
        catch (UsageException ex)
        {
            Log($"{e.Accession} catch-up refused: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// The screen, the size gates, the probe fetch and its QC. Returns the profile to search with, or null when the
    /// deposit is settled otherwise (or PRIDE could not be reached, which leaves it for the next pass).
    /// </summary>
    public async Task<Profile?> ProbeAsync(QueueEntry e, CancellationToken ct)
    {
        try { return await ProbeCoreAsync(e, ct).ConfigureAwait(false); }
        finally
        {
            // G143: an early search still running when the probe ends, however it ends, is stopped.
            if (_headStarts.TryRemove(e.Accession, out var early)) await early.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>The probe's early searches, by accession, while its files download (G143, <see cref="ProbeHeadStart"/>).</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, ProbeHeadStart> _headStarts = new(StringComparer.Ordinal);

    /// <summary>
    /// Tests only: the head start's QC of one probe file, (file, profile) -> (passes, fragmentation). Null in production
    /// means the probe's own QC on that file alone, into <c>02b_qc_probe_early</c>.
    /// </summary>
    internal Func<string, Profile, (bool Pass, IReadOnlyDictionary<string, Qc.FragmentationCall>? Fragmentation)>? HeadStartQcForTest { get; init; }

    /// <summary>
    /// G143: starts the early searches of <paramref name="acc"/>'s probe files, under the profile and chemistry the probe
    /// has before its download. The fetch names each file to it once that file is verified.
    /// </summary>
    internal ProbeHeadStart StartHeadStart(string acc, Profile profile, DepositChemistry? chemistry, CancellationToken ct)
    {
        string d = Run(acc), spectraDir = Path.Combine(d, "02_fetch", "spectra");
        var probeProfile = ProbeMinutes is { } pm ? profile with { ProbeSearchMinutes = pm } : profile;
        var qc = HeadStartQcForTest is { } test ? file => test(file, profile) : (Func<string, (bool, IReadOnlyDictionary<string, Qc.FragmentationCall>?)>)(file =>
        {
            string name = Path.GetFileName(file);
            var (report, _) = QcStage.Run(spectraDir, Path.Combine(d, "02b_qc_probe_early"), profile, _m, ParamsFile(acc, profile), _runDate,
                new HashSet<string>(StringComparer.Ordinal) { name }, probe: true, gates: QcFor(acc, profile));
            bool pass = report[name]?["pass"]?.GetValue<bool>() == true;
            return (pass, pass ? Search.SearchStage.FragmentationFromQc(report, new[] { file }, profile) : null);
        });
        var early = new ProbeHeadStart(probeProfile, chemistry, qc,
            (file, fragmentation, token) => ProbeSearchRunner(probeProfile, _m, new[] { file }, chemistry, fragmentation,
                Path.Combine(d, "02c_probe_search", Path.GetFileNameWithoutExtension(file)), token),
            m => Log($"{acc} PROBE SEARCH head start: {m}"), ct);
        _headStarts[acc] = early;
        return early;
    }

    private async Task<Profile?> ProbeCoreAsync(QueueEntry e, CancellationToken ct)
    {
        string acc = e.Accession;
        // Screen the LIVE PRIDE record before any download: acquisition, labelling and enrichment are read from every text
        // field (a labelling time course once reached the queue because discovery read only the protocols).
        // The search index is safe here: the screen never reads its organisms, organism parts or diseases, the fields
        // PRIDE's index has carried SDRF headers in, and the organism comes from the queue, which the
        // census fills from the project record (0.3.2).
        PrideProjectSearchResultLike? rec;
        try
        {
            var hits = await _search.SearchAsync(acc, ct).ConfigureAwait(false);
            rec = hits.FirstOrDefault(h => h.Accession == SearchKey.Accession(acc)) is { } h ? new PrideProjectSearchResultLike(h) : null;
        }
        catch (Exception ex) when (Envelope.IsUnavailable(ex)) { Log($"{acc} screen: PRIDE unavailable ({ex.Message}); retry next pass"); return null; }
        DepositWords? words = null;   // MassIVE's or jPOST's, for a deposit one of them hosts
        if (rec is null)
        {
            // PRIDE has no record. A dataset hosted at another repository (MassIVE, iProX, jPOST) never gets one, and was
            // retried every pass for ever. ProteomeXchange names its host: park it by name. A dataset PRIDE hosts (not
            // public yet) or one ProteomeXchange does not know is still tried again next pass.
            string? host;
            try
            {
                host = await _search.TryGetProteomeXchangeXmlAsync(SearchKey.Accession(acc), ct).ConfigureAwait(false) is { } xml
                    ? ProteomeXchangeRecord.HostingRepository(xml) : null;
            }
            catch (Exception ex) when (Envelope.IsUnavailable(ex)) { Log($"{acc} screen: PRIDE has no record and ProteomeXchange is unavailable ({ex.Message}); retry next pass"); return null; }
            if (RepositoryHost.Named(host) is { } other)
            {
                if ((words = await ScreenHostedAsync(e, other, ct).ConfigureAwait(false)) is null) return null;
            }
            else if (host is not null && !host.Equals("PRIDE", StringComparison.OrdinalIgnoreCase))
            {
                string why = $"PRIDE has no record of it, and ProteomeXchange names {host} as its hosting repository; the batch fetches PRIDE's, MassIVE's and jPOST's deposits only";
                Log($"{acc} SCREENED OUT ({OtherRepositoryStatus}): {why}");
                Record(acc, ("status", OtherRepositoryStatus), ("detail", why), ("hosting_repository", host));
                return null;
            }
            else
            {
                Log($"{acc} screen: PRIDE returned no record{(host is null ? "" : " (ProteomeXchange names PRIDE as its host)")}; retry next pass");
                return null;
            }
        }
        else if (HostOf(acc) is not null) Record(acc, ("hosting_repository", null));   // PRIDE has it now

        var acq = AcquisitionClassifier.Classify(words ?? DepositWords.From(rec!.Record));
        // 2026-11-20 (PXD033714): the record's words read non-specific cleavage (an immunopeptidome named beside a tryptic
        // study), but the question's curated SDRF names a protease for every file. The curated SDRF outranks the words (D22):
        // the screen routes the deposit as digested, and the chemistry step reads the protease from that SDRF.
        if (acq.NonspecificCleavage && _q.Designs?.For(acc) is { } designPath && File.Exists(designPath)
            && ChemistryDetector.ProteaseForEveryFile(new Readers.SdrfDocument(designPath)) is { } curatedProtease)
        {
            Log($"{acc} screen: the record reads non-specific cleavage, but the curated SDRF names {curatedProtease} for every file; screened as digested by it");
            acq = acq with { NonspecificCleavage = false };
        }
        // G179 (2026-12-16): the same for enrichment. The record describes the whole deposit, so each group of a split took the
        // enrichment of any other (PXD054205's total proteome, beside its phospho arm, was searched and delivered as phospho).
        var sheetEnrichment = SheetEnrichment(acc);
        if (sheetEnrichment is { } stated && stated.Kind != acq.Enrichment)
        {
            Log($"{acc} screen: the record reads enrichment {acq.Enrichment}, but the curated SDRF says '{stated.Evidence}' for every file; screened as {stated.Kind}");
            acq = acq with { Enrichment = stated.Kind, EnrichmentEvidence = stated.Evidence };
        }
        var route = Router.Assign(SearchKey.Accession(acc), acq, new RelevanceResult(RelevanceVerdict.DecidedInclude, "queued"), _q, _profiles);
        // D30/D32: what experiment this is, fact by fact with sources, written at every exit of this stage.
        var xr = new ExperimentRecord(acc);
        xr.Species(e.Organism, e.QueuedOrganism is { } queued
            ? $"question exception (the queue, from the PRIDE project record, says {queued})"
            : words is null ? "queue (the census reads it from the PRIDE project record)" : "queue");
        string recordWord = words is null ? "pride_record" : HostOf(acc)!.RecordWord;
        xr.Screen(acq, recordWord);
        if (sheetEnrichment is { } fromSheet) xr.Fact("enrichment", fromSheet.Kind, ChemistrySource.CuratedSdrf, fromSheet.Evidence);
        RecordSheetEnrichment(acc);
        if (acq.Enrichment != "none" && sheetEnrichment is null)
        {
            // Searched, and ANNOTATED: an enrichment is not a whole proteome, and its intensities must never be pooled as one.
            Log($"{acc} screened as enriched ({acq.Enrichment}); searching and annotating: ...{acq.EnrichmentEvidence}...");
            Record(acc, ("enrichment", acq.Enrichment), ("enrichment_evidence", acq.EnrichmentEvidence), ("enrichment_source", recordWord + "_text"), ("screen_evidence", acq.Evidence));
        }
        if (route.Kind != RouteKind.Search)
        {
            string status = route.Kind switch
            {
                RouteKind.Held => "on_hold_user",
                _ => "waiting_" + Slug(route.Profile ?? route.Reason),
            };
            Log($"{acc} SCREENED OUT ({status}): {route.Reason}");
            Record(acc, ("status", status), ("screen_evidence", acq.Evidence), ("route", route.Reason));
            Experiment(acc, xr, status, route.Reason);
            return null;
        }
        var profile = _profiles[route.Profile!];
        // batch research --profile: the profile asked for, when the question still names it and it takes this deposit.
        if (Entry(acc)?["research_profile"]?.GetValue<string>() is { } asked && asked != profile.Key)
        {
            string? refusal = !_q.Profiles.Contains(asked) || !_profiles.TryGetValue(asked, out var p) ? "the question no longer names it" : p.Accepts.Refusal(acq);
            if (refusal is null) { profile = _profiles[asked]; Log($"{acc} RE-SEARCH under {asked} (routing chose {route.Profile})"); }
            else Log($"{acc} RE-SEARCH asked for {asked}, which cannot take it ({refusal}); searching under {profile.Key} as routed");
        }
        // 2026-11-20 (PXD032900-lfq): the screen's words chose the isobaric profile. The profile a label-free reading
        // would have had is kept, so the probe's spectra can still decide (LabelFreeBySpectra, D34). v0.4.45 kept one only when
        // the chemistry step routed the deposit, so PXD032900-lfq, whose record text had routed it, was refused under the very
        // release written for it. A label the spectra decided on an earlier pass takes that profile at once: the words would
        // otherwise route it back to the isobaric profile, where its label-free probe fails again.
        Profile? routedFrom = LabelFreeAlternative(acc, acq, profile);
        if (routedFrom is not null && Entry(acc)?["label_from_spectra"]?["value"]?.GetValue<string>() == "label_free")
        {
            Log($"{acc} screen: its probe's spectra decided label-free on an earlier pass; {routedFrom.Key}, not {profile.Key}");
            (profile, routedFrom) = (routedFrom, null);
        }
        Record(acc, ("profile", profile.Key));
        if (routedFrom is not null) Record(acc, ("routed_isobaric", "screen"));
        if (!profile.Databases.ContainsKey(e.Organism))
        {
            Log($"{acc} SKIPPED: {profile.Key} has no database for organism '{e.Organism}'");
            Record(acc, ("status", "skipped_organism"));
            Experiment(acc, xr, "skipped_organism", $"{profile.Key} has no database for '{e.Organism}'");
            return null;
        }
        // v0.4.19 (PXD018399): a project record that names an organism outside the question beside the one
        // queued holds runs of another species (34 killifish runs beside 20 mouse were searched as mouse), or a host and
        // its pathogen. A person says which runs to search or what they all are; an exception that selects files or
        // names the species is that answer.
        if (_q.Organisms.Count > 0 && _q.ExceptionFor(acc) is not ({ SelectsFiles: true } or { Species: not null }))
        {
            List<string> named;
            string? onMassive = null;
            try
            {
                if (words is not null)
                    onMassive = MassiveOrganismPark((await MassiveRecordAsync(acc, ct).ConfigureAwait(false))!, e.Organism, profile.Databases[e.Organism].Taxon, Host(acc)); // the screen read it
                named = words is not null ? new List<string>() : (await _search.TryGetProjectAsync(acc, ct).ConfigureAwait(false))?.Organisms
                    .Select(o => o.Name).Where(n => !string.IsNullOrWhiteSpace(n)).ToList() ?? new List<string>();
            }
            catch (Exception ex) when (Envelope.IsUnavailable(ex) || FetchStage.IsTransient(ex)) { Log($"{acc} organisms: {Host(acc)} unavailable ({ex.Message}); retry next pass"); return null; }
            var outside = named.Where(n => !_q.Organisms.Contains(n)).ToList();
            // v0.4.43: a record naming two of the question's OWN species was searched whole as the
            // one the census queued first. PXD076192 (4 mouse, 2 human raws) and three more would have searched their mouse
            // runs against the human database, and a TMT profile has no probe search to notice. Species, not names: aging
            // lists "Mus musculus (mouse)" and "Mus musculus".
            var species = named.Where(n => _q.Organisms.Contains(n)).Select(Species).Distinct(StringComparer.Ordinal).ToList();
            string? why = onMassive ?? (outside.Count > 0
                ? $"the PRIDE project record names {string.Join("; ", named)}; outside the question: {string.Join("; ", outside)}"
                : species.Count > 1
                    ? $"the PRIDE project record names {string.Join("; ", named)}: {species.Count} of the question's species, and every run would be searched as {e.Organism}"
                    : null);
            if (why is not null)
            {
                Log($"{acc} SCREENED OUT (waiting_other_organism): {why}");
                // The exception as it stands (caps only, or none) is recorded, so a new one gives the deposit one more look (Settled).
                Record(acc, ("status", "waiting_other_organism"), ("detail", why), ("exception", _q.ExceptionStamp(acc)));
                Experiment(acc, xr, "waiting_other_organism", why);
                return null;
            }
        }
        // A UniProt database is downloaded (once) before any PRIDE download, so an outage costs nothing and is retried. A probe
        // search reads every species' database (ProbeSearch.RunAsync), so a profile with one needs them all here: a download
        // failing inside the probe would waste its raw files and park the deposit as probe_search_failed. The deposit's own first.
        foreach (var (organism, db) in profile.Databases.Where(kv => profile.ProbeSearch || kv.Key == e.Organism).OrderBy(kv => kv.Key == e.Organism ? 0 : 1).ThenBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (db.UniProt is not { } up) continue;
            try
            {
                if (!Search.ProteomeCache.IsCached(db, _m.DatabaseDir))
                    Log($"{acc} database: downloading UniProt {up} (reviewed, xml) for {organism}; first use on this machine: minutes when UniProt is well, far longer when UniProt is slow");
                var (dbPath, retrieval) = await Search.ProteomeCache.ResolveAsync(db, _m.DatabaseDir, ct, ProteomeRetrieveForTest).ConfigureAwait(false);
                Log($"{acc} database: {dbPath} (retrieved {retrieval?["retrieved_utc"]}, sha256 {retrieval?["sha256"]?.GetValue<string>()[..12]})");
            }
            catch (Exception ex) when (Envelope.IsUnavailable(ex)) { Log($"{acc} database: UniProt {up} unavailable ({ex.Message}); retry next pass"); return null; }
        }

        // Size gates BEFORE any download: whole deposits only, never subsampled by file size (S43).
        List<UsefulProteomicsDatabases.PrideArchiveFile> all, listing;
        try { all = await ListFilesAsync(acc, ct).ConfigureAwait(false); }
        catch (Exception ex) when (FetchStage.IsTransient(ex)) { Log($"{acc} size listing failed ({ex.Message}); retry next pass"); return null; }
        listing = all.Where(f => f.FileName.EndsWith(".raw", StringComparison.OrdinalIgnoreCase)).ToList();
        // D28 (D-2): the question's exception for this deposit, if any: its own caps and its own choice of runs.
        var exception = _q.ExceptionFor(acc);
        if (exception is not null)
        {
            int before = listing.Count;
            if (exception.SelectsFiles) listing = listing.Where(f => exception.Keeps(f.FileName)).ToList();
            Log($"{acc} EXCEPTION (question): {exception.Describe()}" + (exception.SelectsFiles ? $"; {listing.Count} of {before} raw files selected" : ""));
            Record(acc, ("exception", _q.ExceptionStamp(acc)));
            // A database of its own that is not there would stop the search after the whole download, so nothing is fetched until it is.
            if (MissingExtraDatabases(exception) is { Count: > 0 } missing)
            {
                Log($"{acc} WAITS for its extra_xml: {string.Join(", ", missing)} not found; put it there and the next pass takes the deposit");
                return null;
            }
            // v0.4.43 (plan rule 1): a split's groups are files, so a raw file is in one group only. Checked here, against
            // PRIDE's own list, because the question file alone does not know the deposit's file names.
            if (exception.Split is { } split && SplitOverlap(split, all) is { } overlap)
            {
                Log($"{acc} SCREENED OUT ({SplitOverlapStatus}): {overlap}");
                Record(acc, ("status", SplitOverlapStatus), ("detail", overlap));
                Experiment(acc, xr, SplitOverlapStatus, overlap);
                return null;
            }
            if (listing.Count == 0)
            {
                Log($"{acc} SKIPPED: the question's file selection keeps no raw file");
                Record(acc, ("status", "skipped_selection_empty"));
                Experiment(acc, xr, "skipped_selection_empty", exception.Describe());
                return null;
            }
        }

        // G19: a profile that searches with the deposit's own chemistry reads it before any download, and a deposit it cannot
        // search as read (two proteases with no per-file map, an unknown protease or modification, a label) waits.
        DepositChemistry? chemistry = null;
        // routedFrom (above): the profile before PRIDE's words routed the deposit to the isobaric one, by the screen (2026-11-20)
        // or by the chemistry step below (v0.4.45).
        if (profile.Chemistry == "deposit")
        {
            DepositChemistry chem;
            try { chem = await ChemistryAsync(acc, all, listing.Select(f => f.FileName).ToList(), profile, ct).ConfigureAwait(false); }
            catch (Exception ex) when (Envelope.IsUnavailable(ex) || FetchStage.IsTransient(ex)) { Log($"{acc} chemistry: {Host(acc)} unavailable ({ex.Message}); retry next pass"); return null; }
            // v0.4.35: an isobaric label (PRIDE's quantification methods, the SDRF) that the screen's words missed goes to the
            // question's isobaric profile, when it names an available one that takes the deposit, instead of waiting for it.
            if (chem.Park is null && IsIsobaricLabel(chem.Label.Value) && !profile.Accepts.Labellings.Contains(Labelling.Isobaric)
                && IsobaricTaker(acq) is { } taker && taker.Databases.ContainsKey(e.Organism))
            {
                Log($"{acc} chemistry: label {chem.Label.Value} ({chem.Label.Source}); routing to {taker.Key}");
                routedFrom = profile;
                profile = taker;
                Record(acc, ("profile", profile.Key), ("routed_isobaric", "chemistry"));
                try { chem = await ChemistryAsync(acc, all, listing.Select(f => f.FileName).ToList(), profile, ct).ConfigureAwait(false); }
                catch (Exception ex) when (Envelope.IsUnavailable(ex) || FetchStage.IsTransient(ex)) { Log($"{acc} chemistry: {Host(acc)} unavailable ({ex.Message}); retry next pass"); return null; }
            }
            // 2026-11-20 (PXD015728, PXD019690's Purkinje runs): the record text said TMT and the screen chose the isobaric
            // profile, but the question's curated SDRF names the files label-free. The curated SDRF outranks the words (D22),
            // so the deposit goes back to the profile a label-free reading had, before anything is downloaded. A deposited SDRF
            // does not: community SDRFs have called whole TMT deposits "label free sample" (PXD019316, PXD024356).
            if (routedFrom is not null && chem.Label is { Value: "label_free", Source: ChemistrySource.CuratedSdrf })
            {
                Log($"{acc} chemistry: label label_free (curated SDRF) outranks the words that chose {profile.Key}; back to {routedFrom.Key}");
                (profile, routedFrom) = (routedFrom, null);
                Record(acc, ("profile", profile.Key), ("routed_isobaric", null));
                try { chem = await ChemistryAsync(acc, all, listing.Select(f => f.FileName).ToList(), profile, ct).ConfigureAwait(false); }
                catch (Exception ex) when (Envelope.IsUnavailable(ex) || FetchStage.IsTransient(ex)) { Log($"{acc} chemistry: {Host(acc)} unavailable ({ex.Message}); retry next pass"); return null; }
            }
            xr.Chemistry(chem);
            chemistry = chem;
            string? wait = UnsearchableChemistry(chem)
                ?? (IsIsobaricLabel(chem.Label.Value) && !profile.Accepts.Labellings.Contains(Labelling.Isobaric) ? $"waiting_{Slug(chem.Label.Value)}_labelling" : null);
            if (wait is not null)
            {
                Log($"{acc} SCREENED OUT ({wait}): chemistry {Describe(chem)}");
                Record(acc, ("status", wait), ("detail", Describe(chem)));
                Experiment(acc, xr, wait, Describe(chem));
                return null;
            }
            Log($"{acc} chemistry: {Describe(chem)}");
        }

        if (ExcludedAsDuplicate(acc, listing, xr)) return null;

        var sizes = listing.Select(f => f.FileSizeBytes / 1e6).OrderBy(x => x).ToList();
        var dep = DepositFor(acc, profile);
        var oversize = sizes.Where(s => s > dep.MaxFileMb).ToList();
        if (sizes.Count > dep.MaxFiles || oversize.Count > 0)
        {
            string why = sizes.Count > dep.MaxFiles ? $"{sizes.Count} raw files > {dep.MaxFiles}" : $"{oversize.Count} file(s) above {dep.MaxFileMb} MB";
            Log($"{acc} DEFERRED: {why}. A subset would be a design decision made by file size (S43); it waits for SDRF -> experimental-design selection.");
            Record(acc, ("status", "deferred_needs_design_selection"), ("n_files", sizes.Count), ("total_gb", Math.Round(sizes.Sum() / 1000, 1)), ("detail", why), LimitsField());
            Experiment(acc, xr, "deferred_needs_design_selection", why);
            return null;
        }
        if (sizes.Count > 0 && dep.DeferIfMedianFileMb > 0 && sizes[sizes.Count / 2] > dep.DeferIfMedianFileMb)
        {
            double med = sizes[sizes.Count / 2];
            Log($"{acc} DEFERRED: median file {med:0} MB > {dep.DeferIfMedianFileMb} MB ({sizes.Count} files, {sizes.Sum() / 1000:0.0} GB). EBI drops these mid-transfer and a retry re-pays from zero (S40).");
            Record(acc, ("status", "deferred_large_files"), ("median_file_mb", Math.Round(med)), ("n_files", sizes.Count), LimitsField());
            Experiment(acc, xr, "deferred_large_files", $"median file {med:0} MB");
            return null;
        }

        string d = Run(acc);
        IReadOnlySet<string> probeFiles;
        try
        {
            // G143: under a probe search, each file is searched while the next one downloads (ProbeHeadStart).
            var early = profile.ProbeSearch ? StartHeadStart(acc, profile, chemistry, ct) : null;
            var fetched = await FetchAsync(FetchRequestFor(acc, Pick.ProbeSpread, dep) with { OnFileReady = early is null ? null : early.Ready },
                ct, m => Log($"{acc} PROBE fetch {m}")).ConfigureAwait(false);
            probeFiles = ProbeFileNames(fetched);
        }
        // Not the caller's cancellation: an HttpClient timeout is a TaskCanceledException too, and it is unavailability.
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            RecordFetchFailure(acc, probe: true, ex);
            return null;
        }
        // v0.4.12: the probe's QC and search read its own files only. A deposit downloaded ahead under STOP (v0.4.10) has
        // every file on disk: PXD026335's probe search (2026-10-13) took all 20 and hit its 60-minute limit.
        int onDisk = Directory.EnumerateFiles(Path.Combine(d, "02_fetch", "spectra"), "*.raw").Count();
        if (onDisk > probeFiles.Count)
            Log($"{acc} PROBE reads its {probeFiles.Count} probe files only; {onDisk} raw files are on disk (downloaded ahead)");
        var (report, allPass) = QcStage.Run(Path.Combine(d, "02_fetch", "spectra"), Path.Combine(d, "02b_qc_probe"), profile, _m, ParamsFile(acc, profile), _runDate, probeFiles, probe: true, gates: QcFor(acc, profile));
        xr.Probe(report);
        // v0.4.45 (PXD032900-lfq, 2026-11-10): PRIDE's words routed the deposit to the isobaric profile, but they named label-free
        // too, and not one probe file carries reporter ions: the spectra decide (D34). Back to the profile it had, the label
        // recorded as read from the spectra (kept in the state; ChemistryAsync applies it at every later read), and the probe QC
        // run again under that profile, whose own routes (low-res MS2, reporters after all) then apply as for any deposit.
        if (routedFrom is not null && chemistry is not null && LabelFreeBySpectra(chemistry, report) is { } bySpectra)
        {
            Log($"{acc} PROBE qc: {bySpectra}: the spectra decide, label-free; back to {routedFrom.Key}");
            profile = routedFrom;
            Record(acc, ("profile", profile.Key), ("routed_isobaric", null),
                ("label_from_spectra", new JsonObject { ["value"] = "label_free", ["evidence"] = bySpectra }));
            try { chemistry = await ChemistryAsync(acc, all, listing.Select(f => f.FileName).ToList(), profile, ct).ConfigureAwait(false); }
            catch (Exception ex) when (Envelope.IsUnavailable(ex) || FetchStage.IsTransient(ex)) { Log($"{acc} chemistry: {Host(acc)} unavailable ({ex.Message}); retry next pass"); return null; }
            xr.Chemistry(chemistry);
            Log($"{acc} chemistry: {Describe(chemistry)}");
            (report, allPass) = QcStage.Run(Path.Combine(d, "02_fetch", "spectra"), Path.Combine(d, "02b_qc_probe"), profile, _m, ParamsFile(acc, profile), _runDate, probeFiles, probe: true, gates: QcFor(acc, profile));
            xr.Probe(report);
        }
        // v0.4.35: reporter ions in every probe file, under a profile that refuses them: the question's isobaric profile takes
        // the deposit when it names an available one, and its QC reads the kit from the same files. The chemistry read above
        // stands (protease and cysteine are the deposit's, whichever profile searches it).
        if (!profile.Accepts.Labellings.Contains(Labelling.Isobaric) && report.Count > 0
            && report.All(kv => kv.Value!["isobaric_reporters"] is not null)
            && IsobaricTaker(acq) is { } isoTaker && isoTaker.Databases.ContainsKey(e.Organism))
        {
            Log($"{acc} PROBE qc: isobaric reporter ions in all {report.Count} probe file(s); routing to {isoTaker.Key}");
            profile = isoTaker;
            Record(acc, ("profile", profile.Key), ("routed_isobaric", "spectra"));
            (report, allPass) = QcStage.Run(Path.Combine(d, "02_fetch", "spectra"), Path.Combine(d, "02b_qc_probe"), profile, _m, ParamsFile(acc, profile), _runDate, probeFiles, probe: true, gates: QcFor(acc, profile));
            xr.Probe(report);
        }
        if (RoutedByReporters(acc, report, "PROBE"))
        {
            string status = Entry(acc)?["status"]?.GetValue<string>() ?? "isobaric";
            Experiment(acc, xr, status, "isobaric reporter ions in the probe files' own spectra");
            return null;
        }
        var excl = QcExclusion(report, profile.Qc);
        bool ok = allPass || excl is { Count: > 0 };
        // MS2 read in the ion trap: a question that names a low-res profile (no Orbitrap-HCD gate, per-file fragmentation)
        // searches it there instead of skipping it (the maintainer, 2026-10-07: "Do whatever you can"). The screen never routes to
        // that profile directly; only the spectra can.
        if (!ok && OnlyLowRes(report, profile.Qc) && LowResProfile(acq, profile) is { } low)
        {
            Log($"{acc} PROBE qc: MS2 not read in the Orbitrap (low_res_ms2); routing to {low.Key}");
            profile = low;
            Record(acc, ("profile", profile.Key), ("routed_low_res", true));
            (report, allPass) = QcStage.Run(Path.Combine(d, "02_fetch", "spectra"), Path.Combine(d, "02b_qc_probe"), profile, _m, ParamsFile(acc, profile), _runDate, probeFiles, probe: true, gates: QcFor(acc, profile));
            xr.Probe(report);
            excl = QcExclusion(report, profile.Qc);
            ok = allPass || excl is { Count: > 0 };
        }
        if (!allPass && ok) Log($"{acc} PROBE qc: {string.Join(", ", excl!)} fail only on excludable reasons; continuing (decided at full QC)");
        Log($"{acc} PROBE qc {(ok ? "ok" : "FAILED")} " + string.Join("; ", report.Take(4).Select(kv =>
            $"{kv.Key}: hcd={kv.Value!["fraction_orbitrap_hcd"]} ms2={kv.Value["ms2"]} min={kv.Value["run_minutes"]}")));
        if (!ok)
        {
            Record(acc, ("status", "skipped_acquisition"), ("detail", Reasons(report)));
            bool fragmentation = report.Any(kv => kv.Value!["fail_reasons"]?.AsArray().Any(r => r?.GetValue<string>() == Qc.SpectraQc.UnsupportedFragmentation) == true);
            Experiment(acc, xr, "skipped_acquisition", Reasons(report), fragmentation ? Qc.SpectraQc.UnsupportedFragmentation : null);
            return null;
        }
        var ms2 = report.Select(kv => kv.Value!["ms2"]!.GetValue<int>()).Where(x => x > 0).ToList();
        if (TooManySpectra(acc, ms2, sizes.Count, dep.MaxEstimatedMs2) is { } tooMany)
        {
            Experiment(acc, xr, "deferred_search_too_large", tooMany);
            return null;
        }
        if (profile.ProbeSearch && !await ProbeSearchAsync(e, profile, acq, chemistry, report, xr, ct).ConfigureAwait(false))
            return null;
        // v0.4.39 (the maintainer, 2026-11-04): an isobaric profile searches no enriched PTM class as a
        // variable modification yet, so phospho is found only at the database's annotated sites and an enriched deposit's
        // sites would reach the catalog forced onto them (+39% PSMs and +61% phospho
        // peptidoforms with phospho variable). Such a deposit waits for tmt-dda@3 (G66). A capability wait, not a decision.
        // The classes are the library routing's (the curated manifest enrichment over the screen's, plus the probe's).
        if (IsobaricEnrichedHold(acc, profile) is { } held)
        {
            Log($"{acc} WAITING (waiting_isobaric_enriched): {held}");
            Record(acc, ("status", "waiting_isobaric_enriched"), ("detail", held));
            Experiment(acc, xr, "waiting_isobaric_enriched", held);
            return null;
        }
        if (profile.QuantMethod == "reporter_ion" && IsobaricDesignHold(acc, report, listing.Select(f => f.FileName).ToList()) is { } noDesign)
        {
            Log($"{acc} WAITING ({IsobaricDesignStatus}): {noDesign}");
            Record(acc, ("status", IsobaricDesignStatus), ("detail", noDesign), ("design_stamp", DesignStamp(acc)));
            Experiment(acc, xr, IsobaricDesignStatus, noDesign);
            return null;
        }
        // A worker's machine file names no libraries, so the controller asks this of the worker's pass (<see cref="ScreenWorkerPassAsync"/>).
        bool waits = _m.Worker is null && ParkedForDiaLibrary(e, profile, report);
        Experiment(acc, xr, waits ? DiaLibraryChoice.WaitingStatus : "probed", waits ? "no DIA library here fits its collision energy" : $"to be searched under {profile.Key}");
        return waits ? null : profile;
    }

    /// <summary>
    /// Decision 0151: true when a DIA deposit has to wait because none of the machine's libraries fits its runs' collision
    /// energy. The energies are recorded, so a library named later gives it another look (<see cref="Settled(string)"/>).
    /// </summary>
    internal bool ParkedForDiaLibrary(QueueEntry e, Profile profile, JsonObject qcReport)
    {
        if (!DiaSearch.IsDia(profile)) return false;
        var energies = DiaLibraryChoice.Energies(qcReport);
        var choice = DiaLibraryChoice.Choose(_m.DiaLibraries, e.Organism, energies);
        if (choice.Library is { } library)
        {
            Log($"{e.Accession} DIA LIBRARY {library.Path} ({choice.Reason})");
            return false;
        }
        Log($"{e.Accession} WAITING ({DiaLibraryChoice.WaitingStatus}): {choice.Reason}");
        var read = new JsonObject();
        foreach (var (file, energy) in energies) read[file] = energy;
        Record(e.Accession, ("status", DiaLibraryChoice.WaitingStatus), ("detail", choice.Reason), ("dia_energies", read), ("organism", e.Organism));
        return true;
    }

    /// <summary>
    /// The same raw files already searched under another accession: refused before any download. The deposit
    /// being searched counts too: it is fetched in full, and the next one is screened alongside it. True when
    /// the deposit is excluded as a duplicate. <paramref name="xr"/> is null for a probe worker's pass (v0.4.26), whose
    /// experiment record was written there.
    /// </summary>
    private bool ExcludedAsDuplicate(string acc, IReadOnlyList<UsefulProteomicsDatabases.PrideArchiveFile> listing, ExperimentRecord? xr)
    {
        var searching = Searching;
        // A copy of a split deposit is a copy of each of its groups (v0.4.43): the manifest names the deposit, not the group.
        var copies = _q.Publish?.Manifest is { } mfp && File.Exists(mfp) ? ManifestEntry.ExcludedCopiesOf(ManifestEntry.ReadLf(mfp), SearchKey.Accession(acc)) : null;
        foreach (string copy in copies ?? new HashSet<string>())
            Log($"{acc} duplicate screen: {copy} is excluded in the manifest as this deposit's copy, so it is not compared");
        // Decision 0115: a deposit the search worker has counts as one being searched here does.
        var elsewhere = SearchedElsewhere();
        var dup = DuplicateScreen.Check(acc, listing.Select(f => (f.FileName, f.FileSizeBytes)).ToList(),
            DuplicateScreen.Index(DuplicateRoots(), searching.Count == 0 ? null : searching.Select(Run).ToArray()).Concat(elsewhere), copies);
        string When(string other) => searching.Contains(other) || elsewhere.Any(x => x.Accession == other) ? "being searched now" : "already searched";
        if (dup.DuplicateOf is { } original)
        {
            Log($"{acc} SCREENED OUT (excluded_duplicate): all {listing.Count} raw files (name and size) are in {original}, {When(original)}");
            Record(acc, ("status", "excluded_duplicate"), ("duplicate_of", original));
            if (xr is not null) Experiment(acc, xr, "excluded_duplicate", $"all {listing.Count} raw files are in {original}");
            return true;
        }
        foreach (var (other, shared) in dup.Partial)
            Log($"{acc} shares {shared} of {listing.Count} raw files (name and size) with {other}, {When(other)}; not a duplicate, continuing");
        return false;
    }

    /// <summary>
    /// True when the files fail on <c>low_res_ms2</c> and on nothing else that the gates do not already allow (an
    /// excludable reason such as one blank run). A file that is unreadable or has too few MS2 stays a skip.
    /// </summary>
    internal static bool OnlyLowRes(JsonObject report, QcGates gates)
    {
        var reasons = report.SelectMany(kv => kv.Value!["fail_reasons"]?.AsArray().Select(r => r!.GetValue<string>()) ?? Enumerable.Empty<string>()).ToList();
        return reasons.Contains(Qc.SpectraQc.LowResMs2)
            && reasons.All(r => r == Qc.SpectraQc.LowResMs2 || gates.Excludable.Contains(r));
    }

    /// <summary>The question's low-res profile for this deposit: available, after <paramref name="current"/> in the
    /// question's order, without the Orbitrap-HCD gate, writing fragmentation per file, and accepting the deposit.</summary>
    internal Profile? LowResProfile(Acquisition acq, Profile current) =>
        _q.Profiles.SkipWhile(k => k != current.Key).Skip(1)
            .Select(k => _profiles.TryGetValue(k, out var p) ? p : null)
            .FirstOrDefault(p => p is { Status: ProfileStatus.Available, Fragmentation: "per_file" } && p.Qc.MinFractionOrbitrapHcd == 0
                                 && p.Accepts.Refusal(acq) is null);

    /// <summary>The probe runs' precursor offsets the state recorded for <paramref name="acc"/> (ppm), or null when its probe
    /// measured none: read from state, so a restart between the probe and the search keeps them.</summary>
    private IReadOnlyDictionary<string, double>? ProbeOffsets(string acc) =>
        Entry(acc)?["probe_precursor_offsets_ppm"] is JsonObject o
            ? o.Where(kv => kv.Value is JsonValue).ToDictionary(kv => kv.Key, kv => kv.Value!.GetValue<double>(), StringComparer.Ordinal)
            : null;

    /// <summary>The raw file names a probe fetch chose (its <c>fetch_manifest.json</c> <c>files</c>).</summary>
    internal static IReadOnlySet<string> ProbeFileNames(JsonObject fetchManifest) =>
        fetchManifest["files"]!.AsArray().Select(f => f!["name"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);

    /// <summary>The probe search's spectra: the files its QC report checked, never every raw file in the folder (v0.4.12).</summary>
    internal static List<string> ProbeSpectra(string spectraDir, JsonObject probeQc) =>
        Directory.EnumerateFiles(spectraDir, "*.raw").Where(f => probeQc.ContainsKey(Path.GetFileName(f)))
            .OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal).ToList();

    /// <summary>The probe's contaminant panel accessions (the panel the probe search used), for tests: (profile, machine) -> accessions.
    /// Their PSMs count for no species (v0.4.13).</summary>
    internal Func<Profile, Machine, IReadOnlySet<string>> ProbePanelAccessions { get; init; } =
        (p, m) => Search.SearchMetrics.PrimaryAccessions(Search.SearchStage.Contaminants(p, m).Path);

    /// <summary>The probe search, for tests: (profile, machine, spectra, chemistry, fragmentation, outDir) -> AllPSMs.psmtsv.</summary>
    internal Func<Profile, Machine, IReadOnlyList<string>, DepositChemistry?, IReadOnlyDictionary<string, Qc.FragmentationCall>?, string, CancellationToken, Task<string>>
        ProbeSearchRunner { get; init; } = Search.ProbeSearch.RunAsync;

    /// <summary>The state key that names the probe files whose search did not finish (G143). It is absent when every one
    /// finished.</summary>
    internal const string ProbeUnfinishedKey = "probe_search_unfinished";

    /// <summary>What the per-file probe searches gave:
    /// <list type="bullet">
    /// <item>the runs' measures and precursor offsets;</item>
    /// <item>the files whose search finished;</item>
    /// <item>one line for each file whose search did not.</item>
    /// </list></summary>
    internal sealed record ProbeFileSearches(IReadOnlyDictionary<string, Qc.RunMeasures> Runs, IReadOnlyDictionary<string, double> Offsets,
        IReadOnlyList<string> Finished, IReadOnlyList<string> Unfinished);

    /// <summary>
    /// G143 (the user, 2026-11-27: "it could run three separate 1 file runs ... we don't need the three together
    /// necesseraily"): each probe file is searched in its own MetaMorpheus run, one after another, into
    /// <c>&lt;outRoot&gt;\&lt;file&gt;</c>. Each run has the probe's whole time limit.
    /// <para>
    /// Until now the files were searched together, and a search that ran out of time lost them all. PXD031710's three
    /// ion-trap files did so at 240 min on 2026-11-05.
    /// </para>
    /// <para>
    /// The measures and the judge were already per run, so the runs' measures are the union of the files'. Each file's
    /// FDR is now its own.
    /// </para>
    /// <para>
    /// A file whose search fails is named, and the next is searched. A file that runs out of time ends the searching: the
    /// probe files are alike, so the next would run out of time too, and the probe's wall clock stays near one limit.
    /// </para>
    /// </summary>
    internal async Task<ProbeFileSearches> SearchProbeFilesAsync(string acc, Profile profile, IReadOnlyList<string> spectra,
        DepositChemistry? chemistry, IReadOnlyDictionary<string, Qc.FragmentationCall>? fragmentation, string outRoot, CancellationToken ct)
    {
        var panel = ProbePanelAccessions(profile, _m);
        var runs = new Dictionary<string, Qc.RunMeasures>(StringComparer.Ordinal);
        var offsets = new Dictionary<string, double>(StringComparer.Ordinal);
        var finished = new List<string>();
        var unfinished = new List<string>();
        bool outOfTime = false;
        // Part 2: the files searched while the others downloaded, when they were searched as this probe searches them.
        IReadOnlyDictionary<string, ProbeHeadStart.Outcome>? early = null;
        if (_headStarts.TryRemove(acc, out var headStart))
        {
            if (headStart.Serves(profile, chemistry))
            {
                early = await headStart.FinishAsync().ConfigureAwait(false);
                outOfTime = headStart.RanOutOfTime;
            }
            else Log($"{acc} PROBE SEARCH: the early searches used {headStart.Profile.Key} and the chemistry read before the download, "
                     + $"but the probe searches under {profile.Key} with the chemistry it has now; every file is searched again");
            await headStart.DisposeAsync().ConfigureAwait(false);
        }
        for (int i = 0; i < spectra.Count; i++)
        {
            string file = spectra[i], name = Path.GetFileName(file);
            string head = $"{acc} PROBE SEARCH file {i + 1} of {spectra.Count} ({name})";
            string? psms = null;
            Exception? failure = null;
            double minutes;
            string when = "";
            if (early is not null && early.TryGetValue(name, out var o)
                && Equals(o.Fragmentation?.GetValueOrDefault(name), fragmentation?.GetValueOrDefault(name)))
                (psms, failure, minutes, when) = (o.Psms, o.Failure, o.Minutes, ", while the other probe files downloaded");
            else if (outOfTime)
            {
                unfinished.Add($"{name}: not searched, since an earlier file's search ran out of time");
                continue;
            }
            else
            {
                var clock = Stopwatch.StartNew();
                try
                {
                    psms = await ProbeSearchRunner(profile, _m, new[] { file }, chemistry, fragmentation,
                        Path.Combine(outRoot, Path.GetFileNameWithoutExtension(file)), ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested) { failure = ex; }
                minutes = clock.Elapsed.TotalMinutes;
            }
            if (failure is null)
            {
                try
                {
                    var measured = Qc.ProbeMeasures.FromAllPsms(psms!, panel);
                    foreach (var (run, m) in measured) runs[run] = m;
                    if (profile.PrecursorWindow == "probe")
                        foreach (var (run, ppm) in Qc.ProbeMeasures.PrecursorOffsets(psms!)) offsets[run] = ppm;
                    finished.Add(file);
                    Log($"{head}: {measured.Values.Sum(m => m.Psms)} PSMs at 1% in {minutes:0.0} min{when}");
                    continue;
                }
                catch (Exception ex) when (!ct.IsCancellationRequested) { failure = ex; }
            }
            outOfTime |= failure is TimeoutException;
            string what = failure is TimeoutException ? "ran out of time" : "failed";
            unfinished.Add($"{name}: {what} after {minutes:0.0} min{when} ({failure.GetType().Name}: {failure.Message})");
            Log($"{head} {what.ToUpperInvariant()} after {minutes:0.0} min{when} ({failure.GetType().Name}): {failure.Message}");
        }
        return new ProbeFileSearches(runs, offsets, finished, unfinished);
    }

    /// <summary>
    /// D32/D34/D35 slice 3: a short search of the probe files measures each run's species, cysteine share and phospho/GG
    /// share. A measurement that contradicts the record parks the deposit and is announced; a measured enrichment is
    /// recorded beside the screen's. False when the deposit stops here.
    /// </summary>
    internal async Task<bool> ProbeSearchAsync(QueueEntry e, Profile profile, Acquisition acq, DepositChemistry? chemistry,
        JsonObject probeQc, ExperimentRecord xr, CancellationToken ct)
    {
        string acc = e.Accession, d = Run(acc);
        var spectra = ProbeSpectra(Path.Combine(d, "02_fetch", "spectra"), probeQc);
        ProbeFileSearches searched;
        IReadOnlyDictionary<string, Qc.FragmentationCall>? fragmentation;
        try
        {
            fragmentation = Search.SearchStage.FragmentationFromQc(probeQc, spectra, profile);
            // v0.4.21: the machine's probe_search_minutes over the profile's (larger files take longer).
            var probeProfile = ProbeMinutes is { } pm ? profile with { ProbeSearchMinutes = pm } : profile;
            searched = await SearchProbeFilesAsync(acc, probeProfile, spectra, chemistry, fragmentation, Path.Combine(d, "02c_probe_search"), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Log($"{acc} PROBE SEARCH FAILED ({ex.GetType().Name}): {ex.Message}");
            Record(acc, ("status", "probe_search_failed"), ("detail", ex.Message));
            Experiment(acc, xr, "probe_search_failed", ex.Message);
            return false;
        }
        // A file that did not finish is named in the state, and cleared there by a probe whose every file finished.
        Record(acc, (ProbeUnfinishedKey, searched.Unfinished.Count == 0 ? null
            : new JsonArray(searched.Unfinished.Select(u => (JsonNode?)u).ToArray())));
        if (searched.Finished.Count == 0)
        {
            string why = $"no probe file's search finished: {string.Join("; ", searched.Unfinished)}";
            Log($"{acc} PROBE SEARCH FAILED: {why}");
            Record(acc, ("status", "probe_search_failed"), ("detail", why));
            Experiment(acc, xr, "probe_search_failed", why);
            return false;
        }
        if (searched.Unfinished.Count > 0)
            Log($"{acc} PROBE SEARCH judged on {searched.Finished.Count} of {spectra.Count} probe file(s); not finished: {string.Join("; ", searched.Unfinished)}");
        IReadOnlyDictionary<string, Qc.RunMeasures> runs = searched.Runs;
        IReadOnlyDictionary<string, double>? offsets = profile.PrecursorWindow == "probe" ? searched.Offsets : null;
        xr.ProbeSearch(runs);
        if (offsets is not null)
        {
            // Written on every probe under such a profile, an empty one too, so a re-probe never leaves an earlier offset.
            int? window = Qc.ProbeMeasures.WindowPpm(offsets.Values);
            Log($"{acc} PROBE SEARCH precursor offset: " + (offsets.Count == 0 ? $"not measured (no run has {Qc.ProbeMeasures.MinOffsetPsms} PSMs at 1%)"
                : string.Join("; ", offsets.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key} {kv.Value:+0.00;-0.00} ppm")))
                + (window is { } w ? $"; the search takes precursors within ±{w} ppm" : "; the search keeps MetaMorpheus's windows"));
            Record(acc, ("probe_precursor_offsets_ppm", new JsonObject(offsets.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value)))));
        }
        // D95, D100: when the probe's cysteines are suspicious, the reagent probe names the reagent from the same files. A
        // reagent it names is the chemistry the judge and the full search use; a worker's travels in its package's state.
        // G143: it reads the files whose probe search finished, so a file too slow to search is not searched again here.
        if (await Qc.ReagentProbe.RunAsync(ProbeSearchRunner, profile, _m, searched.Finished, chemistry, fragmentation, runs,
                Path.Combine(d, "02d_reagent_probe"), ct).ConfigureAwait(false) is { } reagent)
        {
            Log($"{acc} REAGENT PROBE ({reagent.Verdict}): {reagent.Evidence}");
            xr.Fact("cysteine_reagent", reagent.Verdict == Qc.ReagentProbe.Reagent ? reagent.Family : reagent.Verdict, ChemistrySource.ProbeSpectra, reagent.Evidence);
            Record(acc, (Qc.ReagentProbe.StateKey, Qc.ReagentProbe.ToJson(reagent)));
            if (Qc.ReagentProbe.AlkylationJson(reagent, chemistry) is { } alkylation)
            {
                Record(acc, (Qc.ReagentProbe.AlkylationKey, alkylation));
                chemistry = Qc.ReagentProbe.Apply(chemistry!, alkylation);
                if (_q.ExceptionFor(acc) is { Alkylation: DepositException.NoAlkylation } noAlk) chemistry = chemistry.Unalkylated(noAlk.Reason);
                _chemistry[acc] = chemistry;
            }
        }
        bool expectCarbamidomethyl = chemistry is null || chemistry.CysMods.Any(c => c.Name == "Carbamidomethyl" && c.Fixed);
        var verdict = Qc.ProbeJudge.Judge(runs, Qc.ProbeJudge.SpeciesName(e.Organism), expectCarbamidomethyl, acq.Enrichment != "none",
            searched.Finished.Select(s => Path.GetFileNameWithoutExtension(s)).ToList());
        foreach (string note in verdict.Notes) Log($"{acc} PROBE SEARCH: {note}");
        Log($"{acc} PROBE SEARCH " + (runs.Count == 0 ? $"no PSM at 1% FDR in any of its {searched.Finished.Count} run(s)" : string.Join("; ", runs.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv =>
            $"{kv.Key}: psms={kv.Value.Psms} species={string.Join("/", kv.Value.SpeciesPsms.OrderByDescending(s => s.Value).Select(s => $"{s.Key}:{s.Value}"))} panel={kv.Value.PanelPsms} cys={kv.Value.CysteineShare:P1}"))));
        if (verdict.MeasuredEnrichment is { } measured)
        {
            // D34: measured beside the screen's call, never overwriting it here; the record says both.
            xr.Fact("enrichment_measured", measured, "probe_search", string.Join("; ", verdict.Notes.Where(n => n.StartsWith("measured", StringComparison.Ordinal))));
            Record(acc, ("enrichment_measured", measured));
        }
        if (verdict.Parks.Count == 0) return true;
        foreach (var extra in verdict.Parks.Skip(1)) DecisionsNeeded.Announce(_runRoot, acc, extra.Park, extra.Evidence);
        var first = verdict.Parks[0];
        Log($"{acc} PROBE SEARCH PARKS ({first.Park}): {first.Evidence}");
        Record(acc, ("status", first.Park), ("detail", first.Evidence));
        Experiment(acc, xr, first.Park, first.Evidence);
        return false;
    }

    /// <summary>
    /// D30/D32/D34: writes the deposit's experiment record and notes, and announces a park that needs a person
    /// (<see cref="DecisionsNeeded"/>; <paramref name="park"/> overrides <paramref name="outcome"/> as the park's name).
    /// Never fails the batch: a record that cannot be written is logged.
    /// </summary>
    /// <summary>
    /// v0.4.46 (G69; the maintainer, 2026-11-11): an isobaric deposit's park when no SDRF states its files' plexes, fractions and
    /// technical replicates. A capability wait, not a person's decision: the SDRF is made for the deposit (D65),
    /// and the deposit gets one more look when the question's design for it changes (<see cref="DesignStamp"/>).
    /// </summary>
    internal const string IsobaricDesignStatus = "waiting_isobaric_design";

    /// <summary>A deposit PRIDE has no record of, which ProteomeXchange says a repository the engine cannot fetch from hosts
    /// (iProX). MassIVE's and jPOST's are taken (<see cref="ScreenHostedAsync"/>, decisions 0150 and 0159).</summary>
    internal const string OtherRepositoryStatus = "waiting_other_repository";

    /// <summary>
    /// v0.4.34 (PLAN_tmt-dda-2 stage 6): which channel design an isobaric deposit will be searched with, said before the full
    /// download (<see cref="Search.DesignStage.FindIsobaric"/> against the selection). v0.4.46 (G69): with no SDRF that gives
    /// one, why the deposit waits, else null. Until v0.4.45 it was searched on a default design that made each file its own
    /// plex, so a fraction or a repeat injection became a new plex and its channels new samples. The user, 2026-11-11: "These
    /// are definitely not plexes ... These fractions also must correctly be collapsed ... I think this must be in SDRF."
    /// Null also when the probe read no single kit: the search refuses that with its own reason.
    /// </summary>
    internal string? IsobaricDesignHold(string acc, JsonObject probeQc, IReadOnlyList<string> selection)
    {
        if (Qc.IsobaricReporters.DepositKit(probeQc.Select(kv => kv.Value?["isobaric_kit"]?.GetValue<string>())) is not { } kit)
            return null;
        string? curated = _q.Designs?.For(acc);
        var columns = _q.Designs is { ConditionColumns.Count: > 0 } ds ? ds.ConditionColumns : null;
        if (Search.DesignStage.FindIsobaric(Path.Combine(Run(acc), "02_fetch", "metadata"), selection, curated, columns, kit, out var rec) is null)
            return Search.DesignStage.MissingDesign(rec);
        Log($"{acc} PROBE isobaric design: {kit}, the {rec["source"]} SDRF ({rec["plex_rule"]}; {rec["files"]} files)");
        return null;
    }

    /// <summary>The sha256 of the question's design SDRF for <paramref name="acc"/>, or <c>none</c>: recorded with an
    /// <see cref="IsobaricDesignStatus"/> park, so a design added or changed later gives the deposit one more look.</summary>
    internal string DesignStamp(string acc) =>
        _q.Designs?.For(acc) is { } path && File.Exists(path) ? Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))) : "none";

    private void Experiment(string acc, ExperimentRecord xr, string outcome, string? detail, string? park = null)
    {
        try
        {
            var decision = DecisionsNeeded.Announce(_runRoot, acc, park ?? outcome, detail);
            if (decision is not null) Log($"{acc} DECISION NEEDED ({park ?? outcome}): {decision.Question} Listed in {DecisionsNeeded.FileName}.");
            xr.Write(Run(acc), outcome, detail, decision);
        }
        catch (IOException ex) { Log($"{acc} experiment record not written: {ex.Message}"); }
        catch (UnauthorizedAccessException ex) { Log($"{acc} experiment record not written: {ex.Message}"); }
    }

    /// <summary>Where a whole-deposit fetch puts the raw files in <c>02_fetch/spectra</c> that its selection does not name.</summary>
    internal const string NotSelectedFolder = "not_selected";

    /// <summary>
    /// Moves every .raw in <paramref name="spectraDir"/> that <paramref name="selected"/> does not name, with its
    /// <c>.partial</c> files, into the sibling <see cref="NotSelectedFolder"/>, and returns the .raw names moved. QC and
    /// the search read every .raw in the folder, so a file left by an earlier attempt under another selection would be
    /// counted, checked and searched with this one (PXD057407, 2026-10-12: five phospho runs from the 10-08 attempt
    /// beside the ten global runs of PXR-A68 gave "15 of 10" and fetch_failed). Cleanup deletes the folder's files.
    /// </summary>
    internal static IReadOnlyList<string> SetAsideUnselected(string spectraDir, IReadOnlyCollection<string> selected)
    {
        var moved = new List<string>();
        if (!Directory.Exists(spectraDir)) return moved;
        var keep = new HashSet<string>(selected, StringComparer.OrdinalIgnoreCase);
        string aside = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(spectraDir))!, NotSelectedFolder);
        foreach (string path in Directory.EnumerateFiles(spectraDir).OrderBy(p => p, StringComparer.Ordinal).ToList())
        {
            string name = Path.GetFileName(path);
            string? rawName = name.EndsWith(".raw", StringComparison.OrdinalIgnoreCase) ? name
                : name.IndexOf(".raw.partial", StringComparison.OrdinalIgnoreCase) is int i and >= 0 ? name[..(i + 4)] : null;
            if (rawName is null || keep.Contains(rawName)) continue;
            Directory.CreateDirectory(aside);
            File.Move(path, Path.Combine(aside, name), overwrite: true);
            if (rawName.Length == name.Length) moved.Add(name);
        }
        return moved;
    }

    /// <summary>
    /// v0.4.45 (the maintainer, 2026-11-11): moves the finished calibrations of <paramref name="acc"/>'s interrupted searches into its
    /// spectra folder as calibrated stand-ins (CalibratedStandIns.Harvest). A failure costs only the stand-ins: the raws are fetched.
    /// </summary>
    internal void HarvestCalibrations(string acc)
    {
        try
        {
            var got = Search.CalibratedStandIns.Harvest(Run(acc));
            if (got.Count > 0)
                Log($"{acc} CALIBRATED STAND-INS: {got.Count} raw file(s) already calibrated by an interrupted search ({string.Join(", ", got.Select(g => g.From).Distinct())}) are kept and not fetched or calibrated again");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"{acc} calibrated stand-ins: could not take them from the interrupted search ({ex.Message}); those raws are fetched again");
        }
    }

    /// <summary>The raw file names the deposit's last full QC report has a verdict for; empty when there is none.</summary>
    private HashSet<string> FullQcVerdicts(string acc)
    {
        string f = Path.Combine(Run(acc), "02b_qc", "qc_report.json");
        try { return File.Exists(f) && JsonNode.Parse(File.ReadAllText(f)) is JsonObject o ? o.Select(kv => kv.Key).ToHashSet(StringComparer.Ordinal) : new(StringComparer.Ordinal); }
        catch (JsonException) { return new(StringComparer.Ordinal); }
    }

    /// <summary>The whole deposit, or nothing: anything short of every listed file is a failure that says what it got (S43).</summary>
    private async Task<bool> FetchWholeAsync(QueueEntry e, Profile profile, CancellationToken ct)
    {
        string acc = e.Accession;
        string spectra = Path.Combine(Run(acc), "02_fetch", "spectra");
        // v0.4.45: a raw with a calibrated stand-in is not fetched when the stand-in carries the raw's fetch entry and the
        // last full QC judged the raw (QC cannot read a raw that is gone).
        var verdicts = FullQcVerdicts(acc);
        var calibrated = Search.CalibratedStandIns.In(spectra).Where(s => s.FetchEntry is not null && verdicts.Contains(s.RawName))
            .ToDictionary(s => s.RawName, s => s.FetchEntry!, StringComparer.Ordinal);
        JsonObject manifest;
        try
        {
            manifest = await FetchAsync(FetchRequestFor(acc, Pick.All, DepositFor(acc, profile)) with { Calibrated = calibrated, OnProgress = (n, of) => NowDoing(acc, "fetching", n, of) },
                ct, m => Log($"{acc} FETCH {m}")).ConfigureAwait(false);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            RecordFetchFailure(acc, probe: false, ex);
            return false;
        }
        int listed = manifest["rest_raw_count"]!.GetValue<int>();
        var selected = manifest["files"]?.AsArray().Select(f => f?["name"]?.GetValue<string>()).OfType<string>().ToList() ?? new List<string>();
        if (selected.Count > 0 && SetAsideUnselected(spectra, selected) is { Count: > 0 } aside)
        {
            Log($"{acc} FETCH set aside {aside.Count} raw file(s) this selection does not name, left by an earlier attempt: "
                + $"{string.Join(", ", aside)} -> 02_fetch/{NotSelectedFolder} (deleted at cleanup)");
            Record(acc, ("set_aside", new JsonArray(aside.Select(n => (JsonNode?)n).ToArray())));
        }
        var standIns = Search.CalibratedStandIns.In(spectra).Select(s => s.RawName).ToList();
        if (selected.Count > 0 && standIns.Where(n => !selected.Contains(n)).ToList() is { Count: > 0 } unselected)
        {
            Search.CalibratedStandIns.Discard(spectra, unselected);
            Log($"{acc} FETCH discarded {unselected.Count} calibrated stand-in(s) this selection does not name: {string.Join(", ", unselected)}");
            standIns = standIns.Except(unselected).ToList();
        }
        var raws = Directory.EnumerateFiles(spectra, "*.raw").Select(f => Path.GetFileName(f)).ToList();
        int got = raws.Union(standIns, StringComparer.Ordinal).Count();
        int asStandIns = standIns.Except(raws, StringComparer.Ordinal).Count();
        Log($"{acc} FETCH raw_files={got} of {listed}" + (asStandIns > 0 ? $" ({asStandIns} as calibrated stand-ins, not fetched again)" : ""));
        if (listed > 0 && got == listed) { Record(acc, ("status", "fetched"), ("n_raw", got), ("n_listed", listed)); return true; }
        Log($"{acc} FETCH INCOMPLETE: {got} of {listed} raw files -- not searched (whole deposits only)");
        Record(acc, ("status", "fetch_failed"), ("n_raw", got), ("n_listed", listed));
        Investigate(acc, Investigation.FetchFailed, $"only {got} of {listed} raw files arrived");
        return false;
    }

    /// <summary>
    /// The search stage threw: before MetaMorpheus ran (setup) or after it (a bug in our own bookkeeping). The message alone
    /// does not say which, so keep the type and where the output stands.
    /// </summary>
    internal void SearchStageThrew(string acc, Exception ex)
    {
        bool ran = Directory.Exists(Path.Combine(Run(acc), "04_search", "mm"));
        Log($"{acc} SEARCH STAGE FAILED ({ex.GetType().Name}, MetaMorpheus {(ran ? "HAD run" : "had not run")}): {ex.Message}");
        Record(acc, ("status", "search_failed"), ("detail", $"{ex.GetType().Name}: {ex.Message}"), ("metamorpheus_ran", ran));
        Investigate(acc, Investigation.SearchFailed, $"{ex.GetType().Name}: {ex.Message} (MetaMorpheus {(ran ? "had run" : "had not run")})");
    }

    /// <summary>Records how a search ended, from its own provenance, and returns its library block. One that failed is for a person to look into.</summary>
    internal JsonNode? RecordSearchEnd(string acc, SearchOutcome outcome)
    {
        var prov = JsonNode.Parse(File.ReadAllText(outcome.ProvenanceFile))!;
        var lib = prov["spectral_library"];
        Log($"{acc} SEARCH rc={outcome.ExitCode} success={outcome.Success} psms={outcome.Psms1Pct} rate={prov["id_rate"]?["rate"]} lib={lib?["mode"]}/v{lib?["written"]?["version"]}");
        Record(acc, ("status", outcome.Success ? "searched" : "search_failed"), ("search_rc", outcome.ExitCode),
            ("psms_1pct", outcome.Psms1Pct), ("id_rate", prov["id_rate"]?["rate"]?.DeepClone()), ("spectral_library", lib?.DeepClone()));
        if (!outcome.Success) Investigate(acc, Investigation.SearchFailed, outcome.TimedOut ? "the search ran out of its time" : $"MetaMorpheus ended with exit code {outcome.ExitCode}");
        return lib;
    }

    /// <summary>
    /// A fetched deposit's full QC and search, then its delivery. Decision 0115: a search worker runs this same code, reading
    /// its library only, and stops after the search: it tidies the search for the hand-off (<see cref="TidyForHandOff"/>),
    /// and the controller delivers it.
    /// </summary>
    private async Task SearchAndDeliverAsync(QueueEntry e, Profile profile, CancellationToken ct)
    {
        string acc = e.Accession, d = Run(acc);
        string spectraDir = Path.Combine(d, "02_fetch", "spectra");
        // v0.4.45: a raw that is gone and has a calibrated stand-in keeps the verdict the last full QC gave it.
        var keptVerdicts = Search.CalibratedStandIns.In(spectraDir).Select(s => s.RawName).Where(n => !File.Exists(Path.Combine(spectraDir, n))).ToList();
        var (report, allPass) = QcStage.Run(spectraDir, Path.Combine(d, "02b_qc"), profile, _m, ParamsFile(acc, profile), _runDate, kept: keptVerdicts,
            gates: QcFor(acc, profile), progress: (n, of) => NowDoing(acc, "checking files", n, of));
        NowDoing(acc, "searching");
        if (RoutedByReporters(acc, report, "QC(full)")) return;
        var excl = new List<string>();
        if (!allPass)
        {
            var x = QcExclusion(report, profile.Qc);
            if (x is null || x.Count == 0)
            {
                SkipOnFullQc(acc, report);
                return;
            }
            excl = x;
            Log($"{acc} QC EXCLUDED {excl.Count} of {report.Count} file(s) on {string.Join("/", profile.Qc.Excludable)}: {string.Join(", ", excl)}");
            Record(acc, ("qc_excluded", new JsonArray(excl.Select(n => (JsonNode?)n).ToArray())), ("qc_excluded_of", report.Count));
        }

        // Every run's energy, now that every run is here: the probe read a few files' only.
        if (ParkedForDiaLibrary(e, profile, report)) return;
        string? diaLibrary = DiaSearch.IsDia(profile) ? DiaLibraryChoice.Choose(_m.DiaLibraries, e.Organism, DiaLibraryChoice.Energies(report)).Library!.Path : null;
        var chainsOff = LibraryChainsOff;
        Log($"{acc} SEARCH starting (profile={profile.Key}, organism={e.Organism}, library=True{(chainsOff.Count == 0 ? "" : $" except {string.Join(", ", chainsOff)}")})");
        Record(acc, ("status", "searching"));
        var overlays = ExtraDatabases(e);
        string? curated = _q.Designs?.For(acc);
        // An isobaric search always takes its channel design from an SDRF (SearchStage, DesignStage.PrepareIsobaric), whatever
        // the profile's label-free `design` says; v0.4.46 logged this note for those too, wrongly (PXD035689, 2026-11-13).
        if (curated is not null && File.Exists(curated) && profile.Design != "sdrf" && profile.QuantMethod != "reporter_ion")
            Log($"{acc} note: the question has a design for it ({curated}), but {profile.Key} does not use designs; searching without it");
        DepositChemistry? chemistry = null;
        if (profile.Chemistry == "deposit" && !_chemistry.TryGetValue(acc, out chemistry))
        {
            // A restart since the probe lost the cache: read it again, from the same sources.
            try
            {
                var all = await ListFilesAsync(acc, ct).ConfigureAwait(false);
                chemistry = await ChemistryAsync(acc, all, all.Where(f => f.FileName.EndsWith(".raw", StringComparison.OrdinalIgnoreCase)).Select(f => f.FileName).ToList(), profile, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (Envelope.IsUnavailable(ex) || FetchStage.IsTransient(ex))
            {
                Log($"{acc} chemistry: {Host(acc)} unavailable before the search ({ex.Message}); retry next pass");
                Record(acc, ("status", "search_interrupted"), ("detail", "chemistry could not be read before the search"));
                return;
            }
        }
        // The limits as the machine file says now (v0.4.21), so provenance records the ones this deposit was admitted under.
        var req = new SearchRequest(profile, e.Organism, _m with { DepositLimits = Limits, ProbeSearchMinutes = ProbeMinutes },
            Path.Combine(d, "02_fetch", "spectra"), Path.Combine(d, "04_search"),
            Path.Combine(d, "02b_qc"), overlays, excl, _runDate, acc, LibraryChainsOff: chainsOff,
            CuratedDesign: curated, DesignConditionColumns: _q.Designs is { ConditionColumns.Count: > 0 } ds ? ds.ConditionColumns : null, Chemistry: chemistry,
            ProbePrecursorOffsets: profile.PrecursorWindow == "probe" ? ProbeOffsets(acc) : null,
            LibraryRouteClasses: LibraryRouteClasses(acc), DiaLibrary: diaLibrary, LibraryReadOnly: IsSearchWorker);
        string runtimeRoot = Search.DotnetRuntimes.Root(_m.DotnetRoot);
        var runtimesBefore = Search.DotnetRuntimes.Snapshot(runtimeRoot);
        SearchOutcome outcome;
        try
        {
            outcome = await SearchStage.RunAsync(req, ct).ConfigureAwait(false);
        }
        catch (Search.IsobaricDesignMissingException ex)
        {
            // v0.4.46 (G69): nothing ran. A deposit probed before this build, or one whose SDRF changed since its probe, waits
            // here as the probe would have parked it; its raws stay for the search its design makes possible.
            Log($"{acc} SEARCH NOT STARTED, WAITING ({IsobaricDesignStatus}): {ex.Message}");
            Record(acc, ("status", IsobaricDesignStatus), ("detail", ex.Message), ("design_stamp", DesignStamp(acc)));
            return;
        }
        catch (Search.CalibrationNotCarriedException ex)
        {
            // v0.4.45: nothing ran. The stand-ins go, and the next pass fetches their raws and calibrates them in the search.
            Search.CalibratedStandIns.Discard(spectraDir, ex.RawNames);
            Log($"{acc} SEARCH NOT STARTED: {ex.Message}. Those stand-ins are discarded; their raws are fetched on a later pass");
            Record(acc, ("status", "search_interrupted"), ("detail", $"calibrated stand-ins refused before the search: {ex.Message}"));
            return;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (InterruptedByRuntime(acc, runtimesBefore, runtimeRoot)) return;
            SearchStageThrew(acc, ex);
            return;
        }
        if (!outcome.Success && InterruptedByRuntime(acc, runtimesBefore, runtimeRoot)) return;
        var lib = RecordSearchEnd(acc, outcome);
        if (IsSearchWorker) { TidyForHandOff(acc, outcome.Success); return; }
        if (outcome.Success)
        {
            QcPayload(acc, profile);
            Differential(acc);
            Cleanup(acc);
            await DeliverAsync(e, profile, ct).ConfigureAwait(false);
        }
        else SwitchOffLibraryAfterFailure(acc, outcome, lib);
    }

    /// <summary>
    /// G46: a search that failed while updating a library may be the library's fault, so this driver stops reading that
    /// library chain until someone looks. A timeout is not evidence against the library (S60), and a search that wrote a
    /// new chain read none. Returns the chain switched off, or null.
    /// </summary>
    /// <remarks>v0.4.45 (PXD025746, 2026-11-11): one chain, not all. PXD025746's iodoTMT search failed on mouse_tmt6plex for
    /// its labelling, not its library, and every later search of driver 69324 ran without one: PXD027232 (human) and PXD034029
    /// (mouse TMT11, 240 files). The list lives in memory only, as before: a new driver starts with every chain on.</remarks>
    internal string? SwitchOffLibraryAfterFailure(string acc, SearchOutcome outcome, JsonNode? lib)
    {
        if (outcome.Success || outcome.TimedOut || lib?["mode"]?.GetValue<string>() != "update" || lib["organism"]?.GetValue<string>() is not { } chain)
            return null;
        lock (_gate) _libraryChainsOff.Add(chain);
        Log($"{acc} SEARCH FAILED IN UPDATE MODE - disabling the spectral library {chain} for the rest of this batch (other chains stay on). Raw files kept. INVESTIGATE.");
        Record(acc, ("library_disabled_after_failure", chain));
        return chain;
    }

    /// <summary>The library chains this driver has switched off (G46).</summary>
    internal IReadOnlyList<string> LibraryChainsOff { get { lock (_gate) return _libraryChainsOff.Order(StringComparer.Ordinal).ToList(); } }

    /// <summary>
    /// qc's payload for the search (stage 05_qc), and qc's validate + render when the machine names a qc_python. Never
    /// fatal: a payload that is rejected, unrenderable or unbuildable is recorded and the deposit is still delivered.
    /// </summary>
    private void QcPayload(string acc, Profile profile)
    {
        string d = Run(acc);
        try
        {
            var o = QcPayloadStage.Run(Path.Combine(d, "04_search"), Path.Combine(d, "02b_qc"), Path.Combine(d, "05_qc"), acc, _runDate,
                _m.WorkRoot, ParamsFile(acc, profile), _m.QcPython);
            Log($"{acc} QC-PAYLOAD files={o.Files} pg_quantified={o.ProteinGroupsQuantified?.ToString() ?? "n/a"} validate={o.Validate} render={(o.Render is null ? "not run" : o.FindingsFile is null ? "FAILED" : "ok")}");
            Record(acc, ("qc_payload", o.PayloadFile), ("qc_payload_validate", o.Validate), ("qc_findings", o.FindingsFile),
                ("qc_payload_flags", new JsonArray(o.Flags.Select(f => (JsonNode?)f).ToArray())));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log($"{acc} QC-PAYLOAD FAILED ({ex.GetType().Name}): {ex.Message}; delivering anyway");
            Record(acc, ("qc_payload_error", $"{ex.GetType().Name}: {ex.Message}"), ("qc_payload_flags", new JsonArray("qc_payload_failed")));
        }
    }

    /// <summary>
    /// D84 (QuantProject 155): the search's differential abundance (stage 06_differential), unless the machine turns it off.
    /// Never fatal: a search the stage cannot analyse is a finding in its provenance, and one it cannot read is recorded;
    /// the deposit is delivered either way. A file that lost every match-between-runs transfer is a notice
    /// (<see cref="Notices"/>): QuantProject's user is told each time one is found.
    /// </summary>
    internal void Differential(string acc)
    {
        if (!_m.Differential) return;
        if (DifferentialOff(acc) is { } why)
        {
            Log($"{acc} DIFFERENTIAL not run: {(_q.ExceptionFor(acc) is { Differential: false } ? $"the question keeps the stage off this deposit ({why})" : why)}");
            Record(acc, ("differential_off", why));
            return;
        }
        string d = Run(acc), outDir = Path.Combine(d, "06_differential");
        try
        {
            var record = PXReprise.Differential.DifferentialStage.Run(Path.Combine(d, "04_search"), outDir, null, _m.MaxThreads, _q.ExceptionFor(acc)?.Strata, _q.GroupOrderOf(acc));
            var summary = PXReprise.Differential.DifferentialStage.Summary(record, outDir);
            var analyses = record["analyses"]!.AsArray();
            string findings = string.Join("; ", record["findings"]!.AsArray().Select(f => $"{f!["kind"]}: {f["detail"]}"));
            Log($"{acc} DIFFERENTIAL analyses={analyses.Count} rows={string.Join("/", analyses.Select(a => a!["rows"]))}"
                + $" left_out={record["samples_left_out"]!.AsArray().Count}"
                + (record["group_order"]!["source"]?.GetValue<string>() == PXReprise.Differential.DifferentialStage.AlphabeticalDirection
                    ? " direction=alphabetical (the question's [group_orders] does not name this deposit)" : "") + (findings.Length > 0 ? $" findings: {findings}" : ""));
            Record(acc, ("differential", summary));
            var lost = record["lost_transfer_files"]!.AsArray();
            if (lost.Count > 0)
            {
                string detail = $"{lost.Count} file(s) lost every match-between-runs transfer: "
                                + string.Join(", ", lost.Select(f => $"{f!["file"]} ({f["mbr_peaks"]} MBR peaks, smallest PIP q {f["min_pip_q_value"]?.ToString() ?? "none"})"));
                Notices.Announce(_runRoot, acc, Notices.LostTransfers, detail);
                Log($"{acc} NOTICE ({Notices.LostTransfers}): {detail}. Tell QuantProject's user and QuantProject; listed in {Notices.FileName}.");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log($"{acc} DIFFERENTIAL FAILED ({ex.GetType().Name}): {ex.Message}; delivering anyway");
            Record(acc, ("differential_error", $"{ex.GetType().Name}: {ex.Message}"));
        }
    }

    /// <summary>The databases the question adds to the profile's for this deposit: its organism's overlays, then its own
    /// exception's or split group's <c>extra_xml</c> (PXR-A237), a file both name once.</summary>
    internal IReadOnlyList<string> ExtraDatabases(QueueEntry e) =>
        (_q.Overlays.TryGetValue(e.Organism, out var ov) ? ov : Array.Empty<string>())
            .Concat(_q.ExceptionFor(e.Accession)?.ExtraXml ?? Array.Empty<string>()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The exception's own databases that are not on disk, as the search stage looks for them.</summary>
    internal IReadOnlyList<string> MissingExtraDatabases(DepositException exception) =>
        (exception.ExtraXml ?? Array.Empty<string>()).Select(x => Path.IsPathRooted(x) ? x : Path.Combine(_m.DatabaseDir, x)).Where(x => !File.Exists(x)).ToList();

    /// <summary>
    /// G176 (QuantProject 221 item 5): the question's reason when its <c>[exceptions]</c> entry or split group says
    /// <c>differential = false</c> for this deposit, else null. Such a deposit gets no stage, and a stage already on disk is
    /// not registered.
    /// </summary>
    internal string? DifferentialOff(string acc) =>
        _q.ExceptionFor(acc) is { Differential: false } e ? e.Reason
        : Entry(acc) is { } entry && ProfileOf(entry) is { } p && DiaSearch.IsDia(p) ? "a DIA search's amounts are provisional (decision 0151)"
        : null;

    /// <summary>How long one registration may take. It copies the stage into the store: on aging's, 1 MB for a stage that
    /// analysed nothing, up to 342 MB for an isobaric one.</summary>
    internal static readonly TimeSpan DifferentialRegisterTimeout = TimeSpan.FromHours(1);

    /// <summary>At most this many deposits a publish registers that were delivered with a stage and no registration
    /// recorded. That covers deposits delivered before the batch registered stages, and stages written outside it.</summary>
    internal const int DifferentialCatchUpPerPublish = 50;

    /// <summary>datarepo's engine that registers a stage (<c>PXReprise.Catalog.Runner.DifferentialEngine</c>, from catalog
    /// format 18).</summary>
    internal const string DifferentialRegisterEngine = "differential.register";

    /// <summary>
    /// <c>datarepo run differential.register &lt;acc&gt; --store &lt;store&gt; (--bundle &lt;acc&gt;=&lt;id&gt; | --latest)
    /// --input stage=&lt;stage&gt; --replace</c>. The bundle is pinned to the one the delivery's ingest wrote, because a
    /// re-searched deposit has several and the stage binds only to the search it read. With no bundle id known, the newest
    /// one, which the catalog serves. G183: <c>--replace</c>, since statistics run again are refused beside the ones their
    /// bundle has; with none registered it changes nothing.
    /// </summary>
    internal static List<string> DifferentialRegisterArgv(string datarepo, string acc, string store, string stage, string? bundleId)
    {
        var argv = new List<string> { datarepo, "run", DifferentialRegisterEngine, acc, "--store", store };
        argv.AddRange(bundleId is null ? ["--latest"] : ["--bundle", $"{acc}={bundleId}"]);
        argv.AddRange(["--input", $"stage={stage}", "--replace"]);
        return argv;
    }

    /// <summary>
    /// After a delivery, and in the publish's catch-up: registers the deposit's differential stage (06_differential)
    /// beside its bundle in the store, so the catalog serves it (datarepo's differential layer, catalog format 18). It
    /// runs under the delivery lock, as the ingest does. A deposit with no stage (the machine turns the stage off, or it
    /// failed) has nothing to register. A failure is logged and recorded, never a failed delivery, and a recorded result
    /// is not retried: a datarepo that refuses a stage says why, and an operator decides. A stage run again since is
    /// registered at the next publish, whoever ran it (<see cref="DifferentialToRegister"/>).
    /// </summary>
    private async Task DifferentialRegisterAsync(string acc, string manifest, string? bundleId, CancellationToken ct)
    {
        string stage = Path.Combine(Run(acc), "06_differential");
        if (_m.DataRepo is null || DifferentialOff(acc) is not null || !File.Exists(Path.Combine(stage, "provenance.json"))) return;
        try
        {
            var argv = DifferentialRegisterArgv(_m.DataRepo, acc, PtmQtlBatch.StoreOf(manifest), stage, bundleId);
            var (exit, stdout, stderr) = await RunProcessFullAsync(argv, DifferentialRegisterTimeout, ct).ConfigureAwait(false);
            string full = KeepOutput(OutputDir, acc, "differential_register", argv, exit, stdout, stderr, DateTime.UtcNow);
            var (written, done) = PtmQtlBatch.ReadOutput(stdout);
            string? artefact = written.Concat(done).FirstOrDefault();
            string tail = Tail((stdout + stderr).Trim());
            Log($"{acc} DIFFERENTIAL registered rc={exit} {(bundleId is null ? "newest bundle" : $"bundle={bundleId}")}"
                + (artefact is null ? "" : $" artefact={artefact}{(written.Count == 0 ? " (already registered)" : "")}") + $" (full output {full})"
                + (exit == 0 ? "" : $"\n{tail}"));
            Record(acc, ("differential_register_rc", exit), ("differential_register_artefact", artefact), ("differential_register_bundle", bundleId),
                ("differential_register_out", tail), ("differential_register_log", full));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log($"{acc} DIFFERENTIAL could not be registered ({ex.GetType().Name}: {ex.Message}); the delivery stands");
            Record(acc, ("differential_register_rc", -1), ("differential_register_out", ex.Message));
        }
    }

    /// <summary>The deposit has a stage on disk with no registration recorded, or written after it (G183): statistics run
    /// again, by the batch or by hand. The registration's kept output says when it was.</summary>
    private bool DifferentialToRegister(string acc, JsonObject o)
    {
        string stage = Path.Combine(Run(acc), "06_differential", "provenance.json");
        if (!File.Exists(stage)) return false;
        return o["differential_register_rc"] is null
               || o["differential_register_log"]?.GetValue<string>() is { } log && File.Exists(log) && File.GetLastWriteTimeUtc(stage) > File.GetLastWriteTimeUtc(log);
    }

    /// <summary>
    /// Before the question's publish builds the catalog, under the delivery lock: registers the stage of at most
    /// <see cref="DifferentialCatchUpPerPublish"/> delivered deposits that have one still to be registered
    /// (<see cref="DifferentialToRegister"/>), each against its newest bundle. Registering a stage already in the store is "already done", and writes nothing.
    /// </summary>
    private async Task DifferentialCatchUpAsync(string manifest, CancellationToken ct)
    {
        if (_m.DataRepo is null) return;
        var behind = State()["datasets"]!.AsObject()
            .Where(kv => kv.Value is JsonObject o && Delivered(o) && DifferentialOff(kv.Key) is null && DifferentialToRegister(kv.Key, o))
            .Select(kv => kv.Key).Order(StringComparer.Ordinal).ToList();
        if (behind.Count == 0) return;
        Log($"DIFFERENTIAL catch-up: registering {Math.Min(behind.Count, DifferentialCatchUpPerPublish)} of {behind.Count} delivered deposit(s) with a stage not yet registered, or run again since");
        foreach (var acc in behind.Take(DifferentialCatchUpPerPublish))
            await DifferentialRegisterAsync(acc, manifest, null, ct).ConfigureAwait(false);
    }

    private void Cleanup(string acc)
    {
        try
        {
            var r = CleanupStage.Run(Run(acc), _m.WorkRoot);
            Log($"{acc} CLEANUP files={r["files"]} freed_gb={r["gb"]}");
            Record(acc, ("deleted_files", r["files"]!.DeepClone()), ("cleanup_gb", r["gb"]!.DeepClone()));
        }
        catch (Exception ex) when (ex is UsageException or IOException)
        {
            Log($"{acc} CLEANUP failed: {ex.Message}");
            Record(acc, ("cleanup_error", ex.Message));
        }
    }

    /// <summary>v0.4.18: once the deposit is ingested, the search outputs nothing reads (<see cref="PruneStage"/>). Never fatal.</summary>
    private void Prune(string acc)
    {
        try
        {
            var r = PruneStage.Run(Run(acc), _m.WorkRoot, _m.SpectralLibraryRoot);
            if ((int)r["files"]! == 0 && (int)r["not_deleted"]! == 0) return;
            Log($"{acc} PRUNE files={r["files"]} freed_gb={r["gb"]}" + ((int)r["not_deleted"]! > 0 ? $" not_deleted={r["not_deleted"]}" : ""));
            Record(acc, ("pruned_files", r["files"]!.DeepClone()), ("pruned_gb", r["gb"]!.DeepClone()));
        }
        catch (Exception ex) when (ex is UsageException or IOException or UnauthorizedAccessException)
        {
            Log($"{acc} PRUNE failed: {ex.Message}");
            Record(acc, ("prune_error", ex.Message));
        }
    }

    /// <summary>Finish anything a previous driver searched but never cleaned up or delivered. A skip that looks like success must not strand a dataset.</summary>
    private async Task ReconcileAsync(IReadOnlyList<QueueEntry> queue, CancellationToken ct)
    {
        RecoverInterruptedSearches(queue);
        foreach (string acc in Assigned(SearchReturnedStatus)) await FinishReturnedAsync(acc, ct).ConfigureAwait(false);
        string manifest = _q.Publish?.Manifest is { } mf && File.Exists(mf) ? ManifestEntry.ReadLf(mf) : "";
        foreach (var e in queue)
        {
            // Decision 0115: a returned search not yet this machine's (above) is never delivered as it came.
            if (!SearchedOk(e.Accession) || StatusOf(Entry(e.Accession)) == SearchReturnedStatus) continue;
            string d = Run(e.Accession);
            bool rawsLeft = Directory.Exists(Path.Combine(d, "02_fetch", "spectra")) && Directory.EnumerateFiles(Path.Combine(d, "02_fetch", "spectra"), "*.raw").Any();
            bool cleaned = File.Exists(Path.Combine(d, "09_cleanup", "provenance.json"));
            bool delivered = Delivered(manifest, e.Accession, Entry(e.Accession));
            var todo = new List<string>();
            if (rawsLeft && !cleaned) todo.Add("cleanup");
            if (_q.Publish?.Manifest is not null && !delivered) todo.Add("ingest");
            if (todo.Count == 0) continue;
            Log($"{e.Accession} RECONCILE: previous run left [{string.Join(", ", todo)}] undone");
            if (todo.Contains("cleanup")) Cleanup(e.Accession);
            if (todo.Contains("ingest"))
            {
                string key = Entry(e.Accession)?["profile"]?.GetValue<string>() ?? _q.Profiles[0];
                await DeliverAsync(e, _profiles[key], ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// In the manifest AND not refused by ingest. The entry is appended before <c>datarepo ingest</c> runs, so the manifest
    /// alone says nothing about ingest: PXD075372 (ingest_rc 1, 2026-09-30) looked delivered to every later pass. No
    /// <c>ingest_rc</c> means ingest never ran here (no datarepo on the machine, or the Python runner delivered it).
    /// </summary>
    internal static bool Delivered(string manifestText, string acc, JsonObject? entry) =>
        (manifestText.Contains($"accession: {acc}\n") || manifestText.Contains($"accession: {acc}\r"))
        && entry?["ingest_rc"]?.GetValue<int>() is null or 0;

    // ------------------------------------------------------------------ delivery

    /// <summary>
    /// v0.4.44 (the maintainer, 2026-11-10: "some qc ... when something looks off, we should automatically dig in"): the share of a
    /// full search's MS2 spectra its 1% PSMs must reach to be delivered (aging DEF-PSM-1PCT v1 over all MS2, the search's
    /// <c>id_rate</c>). Of 234 delivered searches, 8 were under it: our two iodoTMT deposits searched as amine TMT (PXD002479
    /// 0.07%, PXD022888 0.42%), small samples (PXD016932 0.48%, a secretome) and deposits aging later excluded. The median
    /// is 40% label-free, 23% TMT, 19% ion-trap. A deposit's own floor is its question's <c>min_identification_rate</c>.
    /// </summary>
    internal const double MinIdentificationRate = 0.01;

    /// <summary>The park of a full search under the identification floor: searched, kept on disk, not delivered.</summary>
    internal const string LowIdentificationsStatus = "waiting_low_identifications";

    /// <summary>
    /// Why the deposit's finished search is under its identification floor, or null when it is not (or the search records
    /// no rate: searches before v0.4.0's <c>id_rate</c> are delivered as before).
    /// </summary>
    internal string? BelowIdentificationFloor(string acc)
    {
        string prov = Path.Combine(Run(acc), "04_search", "provenance.json");
        // D84: under MetaMorpheus 1.1.15's PEP q-value filter, rate and psms_1pct (the "q-value" line's) are null, and the
        // floor reads the filter's own count and rate.
        if (!File.Exists(prov) || JsonNode.Parse(File.ReadAllText(prov))?["id_rate"] is not JsonObject id
            || (id["rate"] ?? id["rate_filter"])?.GetValue<double>() is not { } rate) return null;
        double floor = _q.ExceptionFor(acc)?.MinIdentificationRate ?? MinIdentificationRate;
        if (rate >= floor) return null;
        // Invariant on purpose: "P2" is "0.07%" on Windows en-US and "0.07 %" on Linux (public CI, v0.4.44).
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        string ms2 = id["ms2"]?.GetValue<long>() is { } n ? $" of {n.ToString("N0", inv)} MS2 spectra" : "";
        string psms = (id["psms_1pct"] ?? id["psms_filter_1pct"])?.GetValue<long>() is { } p ? p.ToString("N0", inv) : "?";
        string filter = id["rate"] is null && id["filter"]?.GetValue<string>() is { } f ? $" ({f})" : "";
        return $"the full search's {psms} PSMs at 1%{filter} are {(rate * 100).ToString("0.00", inv)}%{ms2}, under the identification floor of {(floor * 100).ToString("0.##", inv)}%";
    }

    private readonly SemaphoreSlim _delivering = new(1, 1);

    /// <summary>One delivery at a time: two searches may finish together, and the manifest, the store and the publish
    /// script are shared.</summary>
    internal async Task DeliverAsync(QueueEntry e, Profile profile, CancellationToken ct)
    {
        await _delivering.WaitAsync(ct).ConfigureAwait(false);
        try { await DeliverOneAsync(e, profile, ct).ConfigureAwait(false); }
        finally { _delivering.Release(); }
    }

    private async Task DeliverOneAsync(QueueEntry e, Profile profile, CancellationToken ct)
    {
        if (_q.Publish?.Manifest is not { } manifest) return;
        // v0.4.43: a split search waits, searched, until the store can serve a split (their roll-up by
        // accession, PXR-R32): served before it, its site page links PRIDE to "PXD027754-rat" and every count reads it as
        // two deposits. Nothing is written to the manifest, so each driver start finds it undelivered and asks again here.
        if (SearchKey.IsSplit(e.Accession) && !_m.DeliverSplitDeposits)
        {
            Log($"{e.Accession} DELIVERY HELD: a split deposit's search is delivered once the store serves splits (dataRepo PXR-R32); the machine file's deliver_split_deposits is off");
            Record(e.Accession, ("delivery", "held: a split search, waiting for deliver_split_deposits (dataRepo PXR-R32)"));
            return;
        }
        if (BelowIdentificationFloor(e.Accession) is { } low)
        {
            Log($"{e.Accession} DELIVERY HELD (waiting_low_identifications): {low}");
            Record(e.Accession, ("status", LowIdentificationsStatus), ("detail", low), ("delivery", "held: below the identification floor"));
            if (DecisionsNeeded.Announce(_runRoot, e.Accession, LowIdentificationsStatus, low) is { } d)
                Log($"{e.Accession} DECISION NEEDED ({LowIdentificationsStatus}): {d.Question} Listed in {DecisionsNeeded.FileName}.");
            return;
        }
        if (Entry(e.Accession)?["status"]?.GetValue<string>() == LowIdentificationsStatus)
        {
            // The question lowered the deposit's own floor: delivered as it is, and the manifest note quotes the exception.
            Log($"{e.Accession} DELIVERY RELEASED: the question's exception lowers its identification floor ({_q.ExceptionStamp(e.Accession)})");
            Record(e.Accession, ("status", "searched"), ("exception", _q.ExceptionStamp(e.Accession)));
        }
        try
        {
            ManifestEntry.EnsureExists(manifest, _q.Name, _m.WorkRoot);
            RecordSheetEnrichment(e.Accession);   // a deposit screened before its sheet was placed, or by an earlier release
            var split = _q.ExceptionFor(e.Accession)?.Split;
            // G144: the log says what was written. Until 2026-11-27 it said "appended" also when an earlier search's entry was
            // kept, and the ingest then read that search's outputs (PXD027318, PXD036557: "unchanged").
            var wrote = ManifestEntry.Append(manifest, e, profile, Run(e.Accession), Entry(e.Accession), _m.WorkRoot, split, _q.RestrictionsFor(e.Accession));
            Log($"{e.Accession} MANIFEST entry " + wrote switch
                {
                    ManifestWrite.Replaced => "replaced: it described another search (its notes say which)",
                    ManifestWrite.Kept => "kept: it already describes this search",
                    _ => "appended",
                }
                + (split is null ? "" : $" (split by {split.By}; {split.Accession}'s own entry, if served, retired as superseded)"));
            var qcNames = JsonNode.Parse(File.ReadAllText(Path.Combine(Run(e.Accession), "02b_qc", "qc_report.json")))!.AsObject().Select(kv => kv.Key);
            if (MixedSamples.Detect(qcNames) is { } mixed)
                Log($"{e.Accession} POSSIBLY MIXED SAMPLES (flagged in the manifest; curate run_enrichment): {MixedSamples.Describe(mixed)}");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { Log($"{e.Accession} MANIFEST failed: {ex.Message}"); Record(e.Accession, ("ingest", "manifest_failed")); return; }
        if (_m.DataRepo is null) return;
        // G18: the manifest entry already exists, and an entry with no ingest_rc reads as delivered elsewhere. Mark the
        // ingest as begun, so a driver that dies inside it leaves the deposit undelivered and the next start re-ingests.
        Record(e.Accession, ("ingest_rc", -1), ("ingest_out", $"ingest started {DateTime.UtcNow:yyyy-MM-dd'T'HH:mm:ss'Z'} and has not finished"));
        int rc;
        string? bundleId = null;   // this ingest's bundle, when datarepo's reply names it
        if (_ingestJson)
        {
            // datarepo 1.0+: one JSON envelope on stdout, the human report on stderr.
            var argv = IngestCommand(_m.DataRepo, manifest, e.Accession, json: true);
            var (exit, stdout, stderr) = await RunProcessFullAsync(argv, TimeSpan.FromHours(3), ct).ConfigureAwait(false);
            string full = KeepOutput(OutputDir, e.Accession, "ingest", argv, exit, stdout, stderr, DateTime.UtcNow);
            var o = IngestEnvelope.Read(stdout, e.Accession, exit);
            rc = o.Rc;
            bundleId = o.BundleId;
            string report = Tail(stderr);
            Log($"{e.Accession} INGEST rc={rc} status={o.Status ?? "?"}{(o.BundleId is null ? "" : $" bundle={o.BundleId}")}{(o.Mismatches is > 0 ? $" mismatches={o.Mismatches}" : "")}"
                + (o.Reasons.Count > 0 ? $" reasons: {string.Join(" | ", o.Reasons)}" : "") + $" (full output {full})\n{report}");
            Record(e.Accession, ("ingest_rc", rc), ("ingest_exit_code", exit), ("ingest_status", o.Status), ("bundle_id", o.BundleId),
                ("ingest_reasons", new JsonArray(o.Reasons.Select(r => (JsonNode?)r).ToArray())), ("ingest_out", report), ("ingest_log", full));
        }
        else
        {
            var argv = IngestCommand(_m.DataRepo, manifest, e.Accession, json: false);
            var (exit, stdout, stderr) = await RunProcessFullAsync(argv, TimeSpan.FromHours(3), ct).ConfigureAwait(false);
            string full = KeepOutput(OutputDir, e.Accession, "ingest", argv, exit, stdout, stderr, DateTime.UtcNow);
            rc = exit;
            string tail = Tail((stdout + stderr).Trim());
            Log($"{e.Accession} INGEST rc={rc} (full output {full})\n{tail}");
            Record(e.Accession, ("ingest_rc", rc), ("ingest_out", tail), ("ingest_log", full));
        }
        if (rc == 0)
        {
            // The review's R14: the entry was written before the ingest (as `delivery: pending`), so it says now that the
            // ingest succeeded. A failure to write it is logged, never a failed delivery: state.json's ingest_rc is 0.
            try
            {
                ManifestEntry.MarkDelivered(manifest, e.Accession, DateTime.UtcNow);
                Log($"{e.Accession} MANIFEST delivery: delivered");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                Log($"{e.Accession} MANIFEST delivery not recorded ({ex.GetType().Name}: {ex.Message}); the ingest itself succeeded");
            }
            Prune(e.Accession);
            await PtmQtlSitePairsAsync(e.Accession, profile, manifest, ct).ConfigureAwait(false);
            await DifferentialRegisterAsync(e.Accession, manifest, bundleId, ct).ConfigureAwait(false);
        }
        if (rc != 0 || _q.Publish.Command.Count == 0) return;
        // D41 rule 6: publishing is scheduled (PublishLoopAsync), no longer run after each ingest. A new delivery waits for
        // the next scheduled publish; an earlier publish result belongs to the bundle this ingest replaced.
        Record(e.Accession, ("publish_rc", null), ("publish_out", null), ("publish_log", null));
        Log($"{e.Accession} PUBLISH waits for the next scheduled publish ({PublishWhen()})");
    }

    // ------------------------------------------------------------------ publishing (D41 rule 6)

    /// <summary>
    /// The deposits delivered and not yet served: <c>ingest_rc</c> 0 and no successful publish since (<c>publish_rc</c>
    /// missing or not 0). The question's publish command serves everything ingested, so one success serves them all.
    /// </summary>
    internal IReadOnlyList<string> AwaitingPublish() =>
        State()["datasets"]!.AsObject()
            .Where(kv => kv.Value is JsonObject o && o["ingest_rc"] is JsonValue i && i.TryGetValue<int>(out int irc) && irc == 0
                         && !(o["publish_rc"] is JsonValue p && p.TryGetValue<int>(out int prc) && prc == 0))
            .Select(kv => kv.Key).OrderBy(a => a, StringComparer.Ordinal).ToList();

    /// <summary>When the last publish started (state.json <c>publish.last_started_utc</c>); null before the first.</summary>
    internal DateTime? LastPublishStarted() =>
        State()["publish"]?["last_started_utc"]?.GetValue<string>() is { } s
        && DateTime.TryParse(s, null, System.Globalization.DateTimeStyles.RoundtripKind, out var t) ? t.ToUniversalTime() : null;

    /// <summary>A publish is due when something waits and <paramref name="everyHours"/> have passed since the last one started.</summary>
    internal static bool PublishDue(DateTime nowUtc, DateTime? lastStartedUtc, double everyHours, int waiting) =>
        waiting > 0 && (lastStartedUtc is not { } last || nowUtc - last >= TimeSpan.FromHours(everyHours));

    private string PublishWhen() =>
        _q.Publish is not { } p ? "no publish command"
        : LastPublishStarted() is { } last && DateTime.UtcNow - last < TimeSpan.FromHours(p.EveryHours)
            ? $"not before {last + TimeSpan.FromHours(p.EveryHours):yyyy-MM-dd HH:mm} UTC, every {p.EveryHours:0.#} h"
            : "within a minute";

    private bool Publishes => _q.Publish is { Manifest: not null, Command.Count: > 0 } && _m.DataRepo is not null;

    /// <summary>
    /// v0.4.46: at each start, every manifest entry's <c>restrictions</c> is brought to the rule and the
    /// question's <c>[restrictions]</c> (<see cref="Restrictions"/>). The driver reads the question only at start, so a start
    /// is when a changed declaration can take effect; the first start of v0.4.46 writes them for every delivered entry. A
    /// failure is logged and the batch goes on: a restriction is the catalog's annotation, not a delivery.
    /// </summary>
    private void SyncRestrictions()
    {
        if (_q.Publish?.Manifest is not { } mf || !File.Exists(mf)) return;
        try
        {
            // v0.4.46 (G69): the isobaric entries searched on the default design, from their searches' provenance.
            var noDesign = Restrictions.NoChannelDesignKeys(ManifestEntry.ReadLf(mf), _m.WorkRoot, out var unread);
            var r = Restrictions.Sync(mf, _q.Restrictions, noChannelDesign: noDesign);
            Log($"  restrictions {r.Restricted} entr{(r.Restricted == 1 ? "y" : "ies")} restricted ({noDesign.Count} for no stated isobaric design); {r.Changed.Count} rewritten"
                + (r.Changed.Count > 0 ? $" ({string.Join(", ", r.Changed.Keys.Take(12))}{(r.Changed.Count > 12 ? ", ..." : "")})" : "")
                + (r.Waiting.Count > 0 ? $"; the question's {string.Join(", ", r.Waiting)} wait for their delivery" : "")
                + (unread.Count > 0 ? $"; WARNING: the search provenance of {unread.Count} isobaric entr{(unread.Count == 1 ? "y" : "ies")} did not read ({string.Join(", ", unread.Take(8))}), so their design is not judged" : ""));
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            Log($"  restrictions NOT synced: {ex.Message}");
        }
    }

    private volatile bool _publishRunning;

    /// <summary>
    /// Runs the question's publish command when it is due (or at once with <paramref name="now"/>, when something waits).
    /// It holds the delivery lock, so no ingest writes the store under a build. A failed publish is logged, never fatal:
    /// the bundles exist, and a stale site is a warning, not a reason to stop. The deposits it served are recorded only
    /// when it succeeds; after a failure they wait for the next one. Returns the exit code, or null when nothing ran.
    /// </summary>
    internal async Task<int?> PublishIfDueAsync(bool now, CancellationToken ct)
    {
        if (!Publishes) return null;
        var pub = _q.Publish!;
        if (!now && !PublishDue(DateTime.UtcNow, LastPublishStarted(), pub.EveryHours, AwaitingPublish().Count)) return null;
        await _delivering.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var waiting = AwaitingPublish();   // again, under the lock: an ingest may have finished meanwhile
            if (waiting.Count == 0) return null;
            _publishRunning = true;
            DateTime started = DateTime.UtcNow;
            RecordPublish(("last_started_utc", started.ToString("o")), ("waiting", Names(waiting)));
            Log($"PUBLISH start: {waiting.Count} deposit(s) delivered since the last successful publish ({Brief(waiting)}); limit {pub.TimeoutHours:0.#} h, free {FreeGb():0} GB");
            await DifferentialCatchUpAsync(pub.Manifest!, ct).ConfigureAwait(false);
            await PtmQtlBeforePublishAsync(pub.Manifest!, ct).ConfigureAwait(false);
            // G38 (promised to dataRepo): the whole output goes to a file; batch.log and state keep only the tail.
            var argv = PublishArgv(pub.Command, pub.Manifest!, _m.DataRepo!);
            var (rc, stdout, stderr) = await RunProcessFullAsync(argv, TimeSpan.FromHours(pub.TimeoutHours), ct).ConfigureAwait(false);
            DateTime finished = DateTime.UtcNow;
            string full = KeepOutput(OutputDir, _q.Name, "publish", argv, rc, stdout, stderr, finished);
            string tail = Tail((stdout + stderr).Trim());
            Log($"PUBLISH rc={rc} after {(finished - started).TotalMinutes:0} min{(rc == 0 ? $", served {waiting.Count}" : $"; {waiting.Count} still wait for the next one")} (full output {full})\n{tail}");
            RecordPublish(("last_finished_utc", finished.ToString("o")), ("last_rc", rc), ("last_log", full), ("waiting", null),
                rc == 0 ? ("last_served", Names(waiting)) : ("last_failed", Names(waiting)));
            if (rc == 0) RecordAll(waiting, ("publish_rc", 0), ("publish_out", tail), ("publish_log", full), ("published_utc", finished.ToString("o")));
            else RecordAll(waiting, ("publish_rc", rc), ("publish_out", tail), ("publish_log", full));
            return rc;
        }
        finally { _publishRunning = false; _delivering.Release(); }

        static JsonArray Names(IReadOnlyList<string> a) => new(a.Select(x => (JsonNode?)x).ToArray());
    }

    private static string Brief(IReadOnlyList<string> accs) => string.Join(", ", accs.Take(8)) + (accs.Count > 8 ? $", +{accs.Count - 8} more" : "");

    // ------------------------------------------------------------------ ptmQtl's engines (D96, G134)

    /// <summary>
    /// D96, G134: after a label-free delivery, ptmQtl's <c>site_pairs</c> on the deposit's newest bundle, under the machine's
    /// <c>[ptmqtl]</c> lists. It runs under the delivery lock, as the ingest does. A failure is logged and recorded, never
    /// a failed delivery: the bundle is delivered. A recorded result is not retried by the publish's catch-up; a re-ingest
    /// runs it again.
    /// </summary>
    private async Task PtmQtlSitePairsAsync(string acc, Profile profile, string manifest, CancellationToken ct)
    {
        if (_m.PtmQtl is not { } c || _m.DataRepo is null || !PtmQtlBatch.Runs(profile)) return;
        try
        {
            var argv = PtmQtlBatch.RunArgv(_m.DataRepo, PtmQtlBatch.SitePairs, [acc], PtmQtlBatch.StoreOf(manifest), c);
            var (exit, stdout, stderr) = await RunProcessFullAsync(argv, PtmQtlBatch.SitePairsTimeout, ct).ConfigureAwait(false);
            string full = KeepOutput(OutputDir, acc, "ptmqtl_site_pairs", argv, exit, stdout, stderr, DateTime.UtcNow);
            var (written, done) = PtmQtlBatch.ReadOutput(stdout);
            string? artefact = written.Concat(done).FirstOrDefault();
            string tail = Tail((stdout + stderr).Trim());
            Log($"{acc} PTMQTL site_pairs rc={exit}{(artefact is null ? "" : $" artefact={artefact}{(written.Count == 0 ? " (already written)" : "")}")} (full output {full})"
                + (exit == 0 ? "" : $"\n{tail}"));
            Record(acc, ("ptmqtl_site_pairs_rc", exit), ("ptmqtl_site_pairs_artefact", artefact), ("ptmqtl_site_pairs_out", tail), ("ptmqtl_site_pairs_log", full));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log($"{acc} PTMQTL site_pairs could not run ({ex.GetType().Name}: {ex.Message}); the delivery stands");
            Record(acc, ("ptmqtl_site_pairs_rc", -1), ("ptmqtl_site_pairs_out", ex.Message));
        }
    }

    /// <summary>
    /// D96, G134: before the question's publish builds the catalog, under the delivery lock:
    /// <list type="number">
    /// <item>a bounded catch-up, <c>site_pairs</c> on at most <c>catch_up_per_publish</c> label-free deposits delivered
    /// with no <c>site_pairs</c> result recorded (those delivered before the engines ran);</item>
    /// <item><c>pool_pairs</c> over every served deposit with <c>site_pairs</c> (<see cref="PtmQtlBatch.PoolMembers"/>), one waiting
    /// for a re-search included. It writes one pooled
    /// artefact per species with two or more poolable members, and nothing when they are unchanged.</item>
    /// </list>
    /// A failure is logged and the publish goes on: the catalog serves the artefacts the store holds.
    /// </summary>
    private async Task PtmQtlBeforePublishAsync(string manifest, CancellationToken ct)
    {
        if (_m.PtmQtl is not { } c || _m.DataRepo is null) return;

        var behind = State()["datasets"]!.AsObject()
            .Where(kv => kv.Value is JsonObject o && Delivered(o) && o["ptmqtl_site_pairs_rc"] is null && ProfileOf(o) is { } p && PtmQtlBatch.Runs(p))
            .Select(kv => (kv.Key, Profile: ProfileOf(kv.Value!.AsObject())!)).OrderBy(x => x.Key, StringComparer.Ordinal).ToList();
        if (behind.Count > 0)
            Log($"PTMQTL catch-up: site_pairs on {Math.Min(behind.Count, c.CatchUpPerPublish)} of {behind.Count} label-free deposit(s) delivered without it");
        foreach (var (acc, profile) in behind.Take(c.CatchUpPerPublish))
            await PtmQtlSitePairsAsync(acc, profile, manifest, ct).ConfigureAwait(false);

        var members = State()["datasets"]!.AsObject()
            .Where(kv => kv.Value is JsonObject o && Delivered(o) && o["ptmqtl_site_pairs_rc"] is JsonValue r && r.TryGetValue<int>(out int src) && src == 0)
            .Select(kv => kv.Key).ToList();
        await PtmQtlPoolAsync(manifest, c, members, ct).ConfigureAwait(false);
        if (c.SiteTraits) await PtmQtlSiteTraitsAsync(manifest, c, ct).ConfigureAwait(false);
    }

    private static bool Delivered(JsonObject o) => o["ingest_rc"] is JsonValue i && i.TryGetValue<int>(out int irc) && irc == 0;

    private Profile? ProfileOf(JsonObject o) => o["profile"] is JsonValue v && v.TryGetValue<string>(out var key) && _profiles.TryGetValue(key, out var p) ? p : null;

    private async Task PtmQtlPoolAsync(string manifest, PtmQtlConfig c, IReadOnlyList<string> recorded, CancellationToken ct)
    {
        try
        {
            var members = PtmQtlBatch.PoolMembers(manifest, recorded, c);
            if (members.Count < 2)
            {
                Log($"PTMQTL pool_pairs not run: {members.Count} deposit(s) with site_pairs, and it pools two or more");
                return;
            }
            var argv = PtmQtlBatch.RunArgv(_m.DataRepo!, PtmQtlBatch.PoolPairs, members, PtmQtlBatch.StoreOf(manifest), c);
            var (exit, stdout, stderr) = await RunProcessFullAsync(argv, PtmQtlBatch.PoolPairsTimeout, ct).ConfigureAwait(false);
            string full = KeepOutput(OutputDir, _q.Name, "ptmqtl_pool_pairs", argv, exit, stdout, stderr, DateTime.UtcNow);
            var (written, done) = PtmQtlBatch.ReadOutput(stdout);
            Log($"PTMQTL pool_pairs rc={exit} over {members.Count} deposit(s): {written.Count} pooled artefact(s) written, {done.Count} already written (full output {full})"
                + (exit == 0 ? "" : $"\n{Tail((stdout + stderr).Trim())}"));
            RecordPublish(("ptmqtl_pool_rc", exit), ("ptmqtl_pool_artefacts", new JsonArray(written.Concat(done).Select(a => (JsonNode?)a).ToArray())), ("ptmqtl_pool_log", full));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.ComponentModel.Win32Exception or InvalidOperationException
            or JsonException or KeyNotFoundException or UnauthorizedAccessException)
        {
            Log($"PTMQTL pool_pairs could not run ({ex.GetType().Name}: {ex.Message}); the publish goes on");
            RecordPublish(("ptmqtl_pool_rc", -1), ("ptmqtl_pool_log", ex.Message));
        }
    }

    /// <summary>
    /// D96: with <c>[ptmqtl] site_traits</c> on, for each trait the question sources (<c>[traits.&lt;id&gt;]</c>):
    /// <list type="number">
    /// <item>its traits files, one per delivered label-free deposit, from the latest catalog (<see cref="TraitsWriter"/>,
    /// through <c>datarepo query</c>); a deposit left out is logged with why;</item>
    /// <item><c>ptmqtl.site_traits</c> on each deposit with a file, one at a time, since a refused bundle stops a run of
    /// several (ptmQtl 065). Each result is recorded on the deposit (<c>ptmqtl_site_traits_&lt;id&gt;_*</c>).</item>
    /// </list>
    /// The files are written again at each publish; an unchanged one gives the same artefact, found already written.
    /// A failure is logged and the publish goes on.
    /// </summary>
    private async Task PtmQtlSiteTraitsAsync(string manifest, PtmQtlConfig c, CancellationToken ct)
    {
        if (c.Catalog is null)
        {
            Log("PTMQTL site_traits not run: [ptmqtl] names no catalog (site_traits is on by default; name the catalogs folder, or set site_traits = false)");
            return;
        }
        if (_q.TraitSources is not { Count: > 0 } sources)
        {
            Log("PTMQTL site_traits not run: the question sources no trait ([traits.<id>])");
            return;
        }
        var delivered = State()["datasets"]!.AsObject()
            .Where(kv => kv.Value is JsonObject o && Delivered(o) && ProfileOf(o) is { } p && PtmQtlBatch.Runs(p))
            .Select(kv => kv.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var t in sources.Values)
        {
            try
            {
                string catalog = TraitsWriter.CatalogFile(c.Catalog!), store = PtmQtlBatch.StoreOf(manifest);
                var query = PtmQtlBatch.QueryArgv(_m.DataRepo!, catalog, TraitsWriter.Sql(t));
                var (qrc, qout, qerr) = await RunProcessFullAsync(query, PtmQtlBatch.QueryTimeout, ct).ConfigureAwait(false);
                if (qrc != 0)
                {
                    string qlog = KeepOutput(OutputDir, _q.Name, $"ptmqtl_traits_{t.Id}", query, qrc, qout, qerr, DateTime.UtcNow);
                    Log($"PTMQTL traits ({t.Id}) query rc={qrc} on {Path.GetFileName(catalog)}; site_traits not run (full output {qlog})\n{Tail(qerr.Trim())}");
                    RecordPublish(($"ptmqtl_traits_{t.Id}_rc", qrc), ($"ptmqtl_traits_{t.Id}_log", qlog));
                    continue;
                }
                string? roleOut = null;
                if (TraitsWriter.NeedsRoles(t))
                {
                    var roleQuery = PtmQtlBatch.QueryArgv(_m.DataRepo!, catalog, TraitsWriter.RoleSql(t));
                    var (rrc, rout, rerr) = await RunProcessFullAsync(roleQuery, PtmQtlBatch.QueryTimeout, ct).ConfigureAwait(false);
                    if (rrc != 0)
                    {
                        string rlog = KeepOutput(OutputDir, _q.Name, $"ptmqtl_traits_{t.Id}_roles", roleQuery, rrc, rout, rerr, DateTime.UtcNow);
                        Log($"PTMQTL traits ({t.Id}) role query rc={rrc}; site_traits not run (full output {rlog})\n{Tail(rerr.Trim())}");
                        RecordPublish(($"ptmqtl_traits_{t.Id}_rc", rrc), ($"ptmqtl_traits_{t.Id}_log", rlog));
                        continue;
                    }
                    roleOut = rout;
                }
                var files = TraitsWriter.Write(t, qout, roleOut, Path.Combine(_stateDir, "ptmqtl_traits", t.Id), delivered);
                foreach (var f in files.Where(f => f.Path is null)) Log($"{f.Dataset} PTMQTL site_traits ({t.Id}) left out: {string.Join("; ", f.Notes)}");
                Log($"PTMQTL traits ({t.Id}) from {Path.GetFileName(catalog)}: {files.Count(f => f.Path is not null)} deposit(s) with a file, {files.Count(f => f.Path is null)} left out");
                RecordPublish(($"ptmqtl_traits_{t.Id}_rc", 0), ($"ptmqtl_traits_{t.Id}_catalog", catalog));
                var unchanged = new List<string>();
                foreach (var f in files.Where(f => f.Path is not null))
                {
                    // The same file, datarepo and delivery give the same answer, a refusal included (a capture, ptmQtl
                    // S3): it is not asked again at every publish. A swap or a re-ingest asks again.
                    var state = State()["datasets"]![f.Dataset] as JsonObject;
                    string input = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(
                        $"{Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f.Path!)))}\n{_m.DataRepo}\n{state?["ingest_out"]}")));
                    if (state?[$"ptmqtl_site_traits_{t.Id}_input"] is JsonValue was && was.TryGetValue<string>(out var w) && w == input) { unchanged.Add(f.Dataset); continue; }
                    var argv = PtmQtlBatch.RunArgv(_m.DataRepo!, PtmQtlBatch.SiteTraits, [f.Dataset], store, c, f.Path);
                    var (exit, stdout, stderr) = await RunProcessFullAsync(argv, PtmQtlBatch.SiteTraitsTimeout, ct).ConfigureAwait(false);
                    string full = KeepOutput(OutputDir, f.Dataset, $"ptmqtl_site_traits_{t.Id}", argv, exit, stdout, stderr, DateTime.UtcNow);
                    var (written, done) = PtmQtlBatch.ReadOutput(stdout);
                    string? artefact = written.Concat(done).FirstOrDefault();
                    string tail = Tail((stdout + stderr).Trim());
                    // Which deposits are fitted is the engine's rule (a capture is refused, ptmQtl S3 and S3b): a refusal
                    // says so, so a file on disk is never read as a fit to come (aging 343).
                    Log($"{f.Dataset} PTMQTL site_traits ({t.Id}) rc={exit}{(artefact is null ? "" : $" artefact={artefact}")}"
                        + $"{(exit == 0 ? "" : " file written, no fit: ptmQtl's engine refused it, its reason below")}: {f.Runs} runs, covariates "
                        + $"{(f.Covariates.Count == 0 ? "none" : string.Join(", ", f.Covariates))}{(f.Notes.Count == 0 ? "" : $" ({string.Join("; ", f.Notes)})")} (full output {full})"
                        + (exit == 0 ? "" : $"\n{tail}"));
                    Record(f.Dataset, ($"ptmqtl_site_traits_{t.Id}_rc", exit), ($"ptmqtl_site_traits_{t.Id}_artefact", artefact),
                        ($"ptmqtl_site_traits_{t.Id}_out", tail), ($"ptmqtl_site_traits_{t.Id}_log", full), ($"ptmqtl_site_traits_{t.Id}_input", input));
                }
                if (unchanged.Count > 0)
                    Log($"PTMQTL site_traits ({t.Id}) not run again on {unchanged.Count} deposit(s) whose file, datarepo and delivery are unchanged since their last run: {string.Join(", ", unchanged)}");
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or System.ComponentModel.Win32Exception or InvalidOperationException or FormatException)
            {
                Log($"PTMQTL site_traits ({t.Id}) could not run ({ex.GetType().Name}: {ex.Message}); the publish goes on");
                RecordPublish(($"ptmqtl_traits_{t.Id}_rc", -1), ($"ptmqtl_traits_{t.Id}_log", ex.Message));
            }
        }
    }

    /// <summary>Checks once a minute until <paramref name="stop"/>; a publish under way is never stopped by it (STOP drains).</summary>
    private async Task PublishLoopAsync(CancellationToken stop, CancellationToken ct)
    {
        while (!stop.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            try { await PublishIfDueAsync(false, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or JsonException or InvalidOperationException)
            {
                Log($"PUBLISH could not run: {ex.GetType().Name}: {ex.Message}");
            }
            try { await Task.Delay(TimeSpan.FromMinutes(1), stop).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Writes fields of state.json's top-level <c>publish</c> record.</summary>
    private void RecordPublish(params (string Key, JsonNode? Value)[] fields)
    {
        lock (_gate)
        {
            var st = State();
            if (st["publish"] is not JsonObject p) st["publish"] = p = new JsonObject();
            foreach (var (k, v) in fields) p[k] = v?.DeepClone();
            Save(st);
        }
    }

    /// <summary>The same fields on several deposits' entries, in one write.</summary>
    private void RecordAll(IEnumerable<string> accs, params (string Key, JsonNode? Value)[] fields)
    {
        lock (_gate)
        {
            var st = State();
            var ds = st["datasets"]!.AsObject();
            string now = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'+00:00'");
            foreach (string acc in accs)
            {
                if (ds[acc] is not JsonObject e) continue;
                foreach (var (k, v) in fields) e[k] = v?.DeepClone();
                e["updated_utc"] = now;
            }
            Save(st);
        }
    }

    /// <summary>Where each ingest's and publish's whole output is kept (G38).</summary>
    private string OutputDir => Path.Combine(_stateDir, "outputs");

    /// <summary>
    /// G38: writes a step's whole stdout and stderr, never cut, to <c>&lt;dir&gt;/&lt;accession&gt;_&lt;step&gt;_&lt;utc&gt;.log</c>
    /// and returns the path. batch.log and state.json keep only the tail, which loses a .NET exception's type and message.
    /// A file that cannot be written is reported in the returned text, never thrown: the step itself succeeded.
    /// </summary>
    internal static string KeepOutput(string dir, string accession, string step, IReadOnlyList<string> argv, int rc,
        string stdout, string stderr, DateTime utc)
    {
        string path = Path.Combine(dir, $"{accession}_{step}_{utc:yyyyMMdd'T'HHmmss'Z'}.log");
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(path,
                $"# {step} of {accession}, finished {utc:yyyy-MM-dd'T'HH:mm:ss'Z'}, exit code {rc}\n" +
                $"# command: {string.Join(" ", argv.Select(a => a.Contains(' ') ? $"\"{a}\"" : a))}\n" +
                $"## stdout\n{stdout}\n## stderr\n{stderr}\n");
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"(not kept: {ex.Message})";
        }
    }

    /// <summary>
    /// The question's publish command with its placeholders filled: <c>{manifest}</c>, <c>{manifest_dir}</c>, and
    /// <c>{datarepo}</c> (the machine's install), so a question names no path on anyone's machine.
    /// </summary>
    internal static List<string> PublishArgv(IReadOnlyList<string> command, string manifest, string datarepo) =>
        command.Select(c => c.Replace("{manifest_dir}", Path.GetDirectoryName(Path.GetFullPath(manifest))!.Replace('\\', '/'))
                             .Replace("{manifest}", manifest).Replace("{datarepo}", datarepo)).ToList();

    private static string Tail(string s) => (s = s.Trim()).Length > 1200 ? s[^1200..] : s;

    /// <summary>
    /// Exit code 124 with a TIMEOUT line on stderr when <paramref name="timeout"/> passes (the process tree is killed).
    /// What the process wrote before the kill is kept: on 2026-10-11 four killed publishes left nothing to read.
    /// </summary>
    internal static async Task<(int Rc, string Stdout, string Stderr)> RunProcessFullAsync(IReadOnlyList<string> argv, TimeSpan timeout, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(argv[0]) { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (string a in argv.Skip(1)) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.StandardInput.Close();
        var outTask = p.StandardOutput.ReadToEndAsync(ct);
        var errTask = p.StandardError.ReadToEndAsync(ct);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try { await p.WaitForExitAsync(cts.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            p.Kill(entireProcessTree: true);
            async Task<string> Partial(Task<string> t) =>
                await Task.WhenAny(t, Task.Delay(TimeSpan.FromSeconds(30))).ConfigureAwait(false) == t && t.IsCompletedSuccessfully ? t.Result : "";
            string stdout = await Partial(outTask).ConfigureAwait(false), stderr = await Partial(errTask).ConfigureAwait(false);
            return (124, stdout, (stderr.Length > 0 ? stderr.TrimEnd() + "\n" : "") + $"TIMEOUT after {timeout.TotalSeconds:0} s");
        }
        return (p.ExitCode, await outTask.ConfigureAwait(false), await errTask.ConfigureAwait(false));
    }

    /// <summary>
    /// Whether this machine's datarepo takes <c>ingest --json</c>: 1.0.0 and later (the C# executable). 0.32.0 does
    /// not, and keeps the exit code alone. Read from <c>datarepo --version</c> ("datarepo 1.0.0") once per batch.
    /// </summary>
    internal static bool TakesIngestJson(string versionLine) =>
        System.Text.RegularExpressions.Regex.Match(versionLine, @"datarepo\s+(\d+)\.(\d+)\.(\d+)") is { Success: true } m
        && int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) >= 1;

    /// <summary>
    /// The command a delivery runs to ingest one search: <c>datarepo ingest &lt;manifest&gt; &lt;key&gt;</c>, with
    /// <c>--json</c> when the machine's datarepo takes it (<see cref="TakesIngestJson"/>). The test that runs both
    /// programs together (<c>tests/PXReprise.Seam.Tests</c>) calls it with <c>json: true</c>, so it runs what a batch
    /// runs with a datarepo that takes <c>--json</c>: 1.0.0 or later, or a datarepo of the engine's own release, as a pair
    /// the binaries workflow stamps 0.0.0-dev is.
    /// </summary>
    internal static string[] IngestCommand(string datarepo, string manifest, string key, bool json) =>
        json ? new[] { datarepo, "ingest", manifest, key, "--json" } : new[] { datarepo, "ingest", manifest, key };

    private bool _ingestJson;

    /// <summary>Tests only: whether a delivery's ingest takes <c>--json</c>, which a batch's start otherwise decides from
    /// <c>datarepo --version</c> (<see cref="TakesIngestJson"/>), for a test that delivers without starting a batch.</summary>
    internal bool IngestJsonForTest { set => _ingestJson = value; }

    /// <summary>Tests only: replaces the run of <c>datarepo --version</c> at the batch's start (exit code, stdout, stderr).</summary>
    internal Func<CancellationToken, Task<(int Rc, string Stdout, string Stderr)>>? DataRepoVersionForTest { get; set; }

    /// <summary>
    /// Runs <c>datarepo --version</c> (or <paramref name="run"/>): whether the program started, its exit code and the first line
    /// it printed. A program that cannot be started at all gives its error as the line; its ingest fails and says so.
    /// </summary>
    internal static async Task<(bool Started, int Rc, string Line)> DataRepoVersionAsync(string dataRepo, CancellationToken ct,
        Func<CancellationToken, Task<(int Rc, string Stdout, string Stderr)>>? run = null)
    {
        int rc; string stdout, stderr;
        try
        {
            (rc, stdout, stderr) = await (run ?? (c => RunProcessFullAsync(new[] { dataRepo, "--version" }, TimeSpan.FromMinutes(2), c)))(ct)
                .ConfigureAwait(false);
        }
        catch (System.ComponentModel.Win32Exception ex) { return (false, -1, ex.Message.Split('\n')[0].Trim()); }
        return (true, rc, (stdout + stderr).Trim().Split('\n')[0].Trim());
    }

    /// <summary>
    /// D73: whether <paramref name="datarepoVersionLine"/> (<c>datarepo --version</c>: "datarepo 1.0.0") is the datarepo of the
    /// engine's own release. One release stamps one version on both programs, so its version, a pre-release suffix included,
    /// must equal <paramref name="engineVersion"/> without the engine's <c>+build</c> metadata (the commit it reports).
    /// </summary>
    internal static bool SameRelease(string engineVersion, string datarepoVersionLine) =>
        System.Text.RegularExpressions.Regex.Match(datarepoVersionLine.Trim(), @"^datarepo\s+(\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?)$") is { Success: true } m
        && string.Equals(m.Groups[1].Value, ReleaseOf(engineVersion), StringComparison.Ordinal);

    /// <summary>A version without its <c>+build</c> metadata: "1.0.0+f9483dd" is release 1.0.0.</summary>
    internal static string ReleaseOf(string version) => version.Split('+')[0].Trim();

    /// <summary>
    /// D73: why the datarepo at <paramref name="dataRepo"/> may not deliver for this engine, or null when it is the datarepo of
    /// the engine's own release. Read by a batch's start and by <c>batch status --machine</c>, so a new install is checked
    /// before the old driver is stopped.
    /// </summary>
    internal static string? OtherRelease(string dataRepo, string engineVersion, int rc, string line)
    {
        if (SameRelease(engineVersion, line)) return null;
        string release = ReleaseOf(engineVersion);
        string said = (line.Length > 0 ? $"'{line}'" : "no version") + (rc == 0 ? "" : $" (rc {rc})");
        return $"datarepo {dataRepo} reports {said}, and this engine is pxreprise {release}: use the datarepo from the same "
            + $"PXReprise release (the datarepo folder of the pxreprise-{release} archive; its --version prints 'datarepo {release}')";
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>
    /// Files to exclude, [] when every file passed, or null when the deposit must be skipped. Deliberately narrow: only the
    /// profile's excludable reasons (a blank or failed injection), at most its share of the deposit (one file is always
    /// allowed), and at least one file must pass. An acquisition failure (ion-trap MS2) still drops the deposit.
    /// </summary>
    /// <summary>
    /// G4 (aging S64): the deposit's text never said it was labelled, but its spectra carry isobaric reporter ions.
    /// Every QC'd file labelled: it waits for the profile that takes isobaric labels, as the screen would have routed it.
    /// Some files only: <c>deferred_mixed_labelling</c>, because searching the label-free part alone is a design decision
    /// (PXD052189: 12 label-free runs and 20 TMT fractions in one deposit; whole deposits only, S43).
    /// </summary>
    /// <summary>
    /// G5 (aging S66): a search that failed while the .NET runtimes it loads from changed (a machine-wide update replaced
    /// 10.0.8 with 10.0.10 and PXD021194 died 2 h 21 m in) failed on the environment, not on its data. Its output is moved
    /// aside, the raw files stay (a failed search never cleans up), and it is searched again on a later pass: twice at
    /// most, then it settles as <c>search_failed</c> like any other.
    /// </summary>
    internal bool InterruptedByRuntime(string acc, IReadOnlyList<string> before, string root)
    {
        var after = Search.DotnetRuntimes.Snapshot(root);
        if (after.SequenceEqual(before)) return false;
        string change = $"{string.Join(",", before)} -> {string.Join(",", after)} under {root}";
        int n = (Entry(acc)?["search_interruptions"]?.GetValue<int>() ?? 0) + 1;
        if (n > MaxSearchInterruptions)
        {
            Log($"{acc} SEARCH failed while the .NET runtimes changed again ({change}); interrupted {n - 1} time(s) already: settled");
            Record(acc, ("status", "search_failed"), ("detail", $"runtime changed during the search: {change}"), ("search_interruptions", n));
            Investigate(acc, Investigation.SearchFailed, $"the .NET runtimes changed during the search, {n} times: {change}");
            return true;
        }
        string d = Path.Combine(Run(acc), "04_search"), aside = Aside(d);
        if (Directory.Exists(d)) Directory.Move(d, aside);
        Log($"{acc} SEARCH INTERRUPTED: the .NET runtimes changed during the search ({change}); the environment failed, not the data. Output moved to {Path.GetFileName(aside)}; searched again on a later pass ({n} of {MaxSearchInterruptions}). Set dotnet_root in the machine file to stop this.");
        Record(acc, ("status", "search_interrupted"), ("search_interruptions", n), ("detail", $"runtime changed during the search: {change}"));
        return true;
    }

    private const int MaxSearchInterruptions = 2;

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DepositChemistry> _chemistry = new(StringComparer.Ordinal);

    /// <summary>The chemistry the search will take for <paramref name="acc"/>, if this driver has read it; for tests.</summary>
    internal DepositChemistry? CachedChemistry(string acc) => _chemistry.TryGetValue(acc, out var c) ? c : null;

    /// <summary>
    /// G19: the deposit's chemistry (ChemistryDetector, D22-D24), from PRIDE's project record, the deposit's SDRF (downloaded
    /// into 01_chemistry, kilobytes) and the question's curated SDRF. Written to 01_chemistry/chemistry.json and the state;
    /// cached for the search, and read again if a restart lost the cache.
    /// </summary>
    private async Task<DepositChemistry> ChemistryAsync(string acc, IReadOnlyList<UsefulProteomicsDatabases.PrideArchiveFile> all,
        IReadOnlyList<string> rawFiles, Profile profile, CancellationToken ct)
    {
        string dir = Path.Combine(Run(acc), "01_chemistry");
        Directory.CreateDirectory(dir);
        var record = HostOf(acc) is { } host ? await MassiveRecordAsync(acc, ct).ConfigureAwait(false) is { } hosted ? RepositoryChemistry.From(hosted, host.Key) : null
            : RepositoryChemistry.From(await _search.TryGetProjectAsync(acc, ct).ConfigureAwait(false));
        Readers.SdrfDocument? deposited = null, curated = null;
        var sdrf = all.FirstOrDefault(f => f.FileName.EndsWith(".sdrf.tsv", StringComparison.OrdinalIgnoreCase))
                   ?? all.FirstOrDefault(f => f.FileName.Contains("sdrf", StringComparison.OrdinalIgnoreCase) && f.FileName.EndsWith(".tsv", StringComparison.OrdinalIgnoreCase));
        if (sdrf is not null)
        {
            string path = Path.Combine(dir, sdrf.FileName);
            if (!File.Exists(path)) path = await DownloadAsync(sdrf, dir, ct).ConfigureAwait(false);
            deposited = new Readers.SdrfDocument(path);
        }
        if (_q.Designs?.For(acc) is { } c && File.Exists(c)) curated = new Readers.SdrfDocument(c);
        // G40: a profile that ships a modification for a thiol reagent (NBF-Cl) searches such a deposit instead of parking it.
        var chem = ChemistryDetector.DetectFrom(record, curated, deposited, rawFiles, profile.ThiolReagents);
        // D95, D100: a reagent the probe's own spectra named (Qc.ReagentProbe) outranks every source read above. It is kept
        // in the state, so a restart, a retry or the controller taking a worker's package searches with it.
        chem = Qc.ReagentProbe.Apply(chem, Entry(acc)?[Qc.ReagentProbe.AlkylationKey]);
        // v0.4.15: the question states the cysteines were never alkylated; it outranks every source read above.
        if (_q.ExceptionFor(acc) is { Alkylation: DepositException.NoAlkylation } ex) chem = chem.Unalkylated(ex.Reason);
        // v0.4.45: a label the probe's own spectra decided (LabelFreeBySpectra) outranks PRIDE's words. It is kept in the state,
        // so a restart before the search, or a retry, does not read TMT again and route the deposit back to the TMT profile.
        if (Entry(acc)?["label_from_spectra"] is JsonObject lfs && lfs["value"]?.GetValue<string>() is { } decided)
            chem = chem with { Label = new(decided, ChemistrySource.ProbeSpectra, lfs["evidence"]?.GetValue<string>()), LabelFreeNamedToo = false };
        var json = Search.SearchStage.Chemistry(chem);
        json["sdrf_file"] = sdrf?.FileName;
        json["curated_sdrf"] = curated is not null;
        File.WriteAllText(Path.Combine(dir, "chemistry.json"), json.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = Envelope.Json.Encoder }));
        Record(acc, ("chemistry", json));
        _chemistry[acc] = chem;
        return chem;
    }

    private static string Describe(DepositChemistry c) =>
        $"protease {c.Protease.Value} [{c.Protease.Source}], cysteine {(c.CysMods.Count == 0 ? "unmodified" : string.Join(" + ", c.CysMods.Select(m => $"{m.Name} {(m.Fixed ? "fixed" : "variable")}")))} [{c.Alkylation.Source}], label {c.Label.Value} [{c.Label.Source}]"
        + (c.Park is null ? "" : $"; {c.Park}");

    /// <summary>
    /// G18: a deposit still marked <c>searching</c> when a driver starts was cut off by the previous driver's death (a
    /// reboot, a crash, a kill), never by its data. Its half-written output is moved aside, since MetaMorpheus refuses to
    /// reuse it and the deposit would otherwise settle as <c>search_failed</c>, and it is searched again on this run. Three
    /// such deaths on one deposit settle it: a deposit that keeps taking the machine down is worth a look.
    /// </summary>
    internal void RecoverInterruptedSearches(IEnumerable<QueueEntry> queue)
    {
        foreach (var e in queue)
        {
            string acc = e.Accession;
            string? status = Entry(acc)?["status"]?.GetValue<string>();
            // v0.4.45 (PXD028799): an interrupted search's finished calibrations become stand-ins at the driver's start, so a
            // deposit whose raws are here or stand in counts as downloaded (DownloadedFirst) instead of waiting in the queue.
            if (status == "search_interrupted") { HarvestCalibrations(acc); continue; }
            if (status != "searching") continue;
            string d = Path.Combine(Run(acc), "04_search");
            if (File.Exists(Path.Combine(d, "provenance.json")))
            {
                // v0.4.18: the search ended but its result never reached state.json. PXD008990 (2026-10-15) failed on a full
                // disk, and the same full disk refused the record, so it read "searching" with a failed search on disk,
                // which no later pass takes up. A successful one is delivered by ReconcileAsync.
                if (!SearchedOk(acc))
                {
                    Log($"{acc} SEARCH FAILED (recorded now: the previous driver could not write it to state.json); `batch retry` moves the output aside and searches it again");
                    Record(acc, ("status", "search_failed"), ("detail", "MetaMorpheus failed, and the driver could not record it (see 04_search/metamorpheus.log)"));
                    Investigate(acc, Investigation.SearchFailed, "MetaMorpheus failed, and the driver could not record it then");
                }
                continue;
            }
            int n = (Entry(acc)?["driver_interruptions"]?.GetValue<int>() ?? 0) + 1;
            const string why = "the previous driver stopped during the search (a reboot, a crash or a kill)";
            if (n > MaxDriverInterruptions)
            {
                Log($"{acc} SEARCH INTERRUPTED again: {why}; interrupted {n - 1} time(s) already: settled");
                Record(acc, ("status", "search_failed"), ("detail", $"{why}, {n} times"), ("driver_interruptions", n));
                Investigate(acc, Investigation.SearchFailed, $"{why}, {n} times");
                continue;
            }
            string aside = Aside(d);
            bool moved = Directory.Exists(d);
            if (moved) Directory.Move(d, aside);
            // v0.4.17 (PXD044227): the design the cut-off search wrote beside the spectra goes with its output. Left there,
            // the re-probe of three files read the whole deposit's design and MetaMorpheus refused it.
            string design = Path.Combine(Run(acc), "02_fetch", "spectra", Search.DesignStage.FileName);
            bool designMoved = File.Exists(design);
            if (designMoved)
            {
                string into = Path.Combine(aside, InterruptedSpectraFolder);
                Directory.CreateDirectory(into);
                File.Move(design, Path.Combine(into, Search.DesignStage.FileName));
            }
            Log($"{acc} SEARCH INTERRUPTED: {why}. " + (moved ? $"Output moved to {Path.GetFileName(aside)}; " : "")
                + (designMoved ? $"its {Search.DesignStage.FileName} moved to {Path.GetFileName(aside)}/{InterruptedSpectraFolder}; " : "")
                + $"searched again on this run ({n} of {MaxDriverInterruptions}).");
            Record(acc, ("status", "search_interrupted"), ("driver_interruptions", n), ("detail", why));
            if (moved) HarvestCalibrations(acc);
        }
    }

    private const int MaxDriverInterruptions = 3;

    /// <summary>The folder, inside an interrupted search's set-aside output, that takes what it left beside the spectra.</summary>
    internal const string InterruptedSpectraFolder = "from_02_fetch_spectra";

    /// <summary><c>04_search.interrupted-&lt;utc&gt;</c>, made unique: two interruptions can fall in one second.</summary>
    private static string Aside(string d)
    {
        string stamp = d + $".interrupted-{DateTime.UtcNow:yyyyMMdd'T'HHmmss'Z'}", aside = stamp;
        for (int k = 2; Directory.Exists(aside) || File.Exists(aside); k++) aside = $"{stamp}-{k}";
        return aside;
    }

    private static bool IsIsobaricLabel(string label) => label is "tmt" or "itraq";

    /// <summary>
    /// What a deposit waits for when no profile of this build searches its chemistry as read: the chemistry's own park, or a
    /// label that is neither label-free nor isobaric (iodoTMT, SILAC, dimethyl, ...) as <c>waiting_&lt;label&gt;_labelling</c>.
    /// Null when some profile does. Which profile takes an isobaric label is the screen's to settle (it routes, or parks when
    /// none takes it); the spectra may also decide it (reporter ions, LabelFreeBySpectra).
    /// </summary>
    internal static string? UnsearchableChemistry(DepositChemistry chem) =>
        chem.Park ?? (chem.Label.Value == "label_free" || IsIsobaricLabel(chem.Label.Value) ? null : $"waiting_{Slug(chem.Label.Value)}_labelling");

    /// <summary>
    /// 2026-11-20: when the screen read the deposit as isobaric and routed it to <paramref name="chosen"/>, an isobaric profile,
    /// the profile the question would have routed it to read as label-free; otherwise null. The probe keeps it so that its
    /// spectra can still decide (<see cref="LabelFreeBySpectra"/>), as it keeps the profile the chemistry step routes from.
    /// </summary>
    internal Profile? LabelFreeAlternative(string acc, Acquisition acq, Profile chosen)
    {
        if (acq.Labelling != Labelling.Isobaric || !chosen.Accepts.Labellings.Contains(Labelling.Isobaric)) return null;
        var route = Router.Assign(SearchKey.Accession(acc), acq with { Labelling = Labelling.LabelFree },
            new RelevanceResult(RelevanceVerdict.DecidedInclude, "queued"), _q, _profiles);
        return route is { Kind: RouteKind.Search, Profile: { } key } && !_profiles[key].Accepts.Labellings.Contains(Labelling.Isobaric)
            ? _profiles[key] : null;
    }

    /// <summary>The first profile the question names, in its order, that is available and takes this deposit as isobaric.</summary>
    internal Profile? IsobaricTaker(Acquisition acq) =>
        _q.Profiles.Select(k => _profiles[k]).FirstOrDefault(p => p.Status == ProfileStatus.Available
            && p.Accepts.Labellings.Contains(Labelling.Isobaric) && p.Accepts.Refusal(acq with { Labelling = Labelling.Isobaric }) is null);

    internal bool RoutedByReporters(string acc, JsonObject report, string where)
    {
        var labelled = report.Where(kv => kv.Value!["isobaric_reporters"] is not null)
            .Select(kv => kv.Key).OrderBy(k => k, StringComparer.Ordinal).ToList();
        if (labelled.Count == 0) return false;
        string tags = string.Join("/", labelled.Select(f => report[f]!["isobaric_reporters"]!["tag"]!.GetValue<string>()).Distinct().Order(StringComparer.Ordinal));
        string status;
        if (labelled.Count == report.Count)
        {
            var taker = _q.Profiles.Select(k => _profiles[k]).FirstOrDefault(p => p.Accepts.Labellings.Contains(Labelling.Isobaric));
            status = "waiting_" + Slug(taker?.Key ?? "isobaric");
        }
        else status = "deferred_mixed_labelling";
        Log($"{acc} {where} SPECTRA SAY ISOBARIC ({status}): {tags} reporter ions in {labelled.Count} of {report.Count} file(s): {string.Join(", ", labelled.Take(6))}{(labelled.Count > 6 ? ", ..." : "")}");
        Record(acc, ("status", status), ("isobaric_files", new JsonArray(labelled.Select(n => (JsonNode?)n).ToArray())),
            ("isobaric_of", report.Count), ("isobaric_tag", tags));
        return true;
    }

    /// <summary>
    /// v0.4.45 (PXD032900-lfq, 2026-11-10): why the probe's spectra make a deposit label-free, or null. PRIDE named both
    /// ("Label free; TMT", <see cref="DepositChemistry.LabelFreeNamedToo"/>), its words routed it to the isobaric profile, and
    /// not one probe file carries reporter ions there (every one fails <c>no_isobaric_reporters</c>). D34: spectra beat text.
    /// A probe with a kit in any file is left alone: a mix of labels is a split, not a label-free deposit.
    /// </summary>
    internal static string? LabelFreeBySpectra(DepositChemistry chem, JsonObject report)
    {
        if (!chem.LabelFreeNamedToo || report.Count == 0) return null;
        bool noneCarry = report.All(kv => kv.Value!["fail_reasons"]?.AsArray().Any(r => r?.GetValue<string>() == Qc.SpectraQc.NoReporters) == true);
        return noneCarry
            ? $"no isobaric reporter ions in any of the {report.Count} probe files, and PRIDE's quantification methods name label-free too ({chem.Label.Evidence})"
            : null;
    }

    public static List<string>? QcExclusion(JsonObject report, QcGates gates)
    {
        var failed = report.Where(kv => kv.Value!["pass"]!.GetValue<bool>() != true)
            .ToDictionary(kv => kv.Key, kv => NoMs2AtAll(kv.Value!) ? new HashSet<string> { Qc.SpectraQc.TooFewMs2 }
                : kv.Value!["fail_reasons"]?.AsArray().Select(r => r!.GetValue<string>()).ToHashSet() ?? new HashSet<string> { "unspecified" });
        if (failed.Count == 0) return new List<string>();
        if (failed.Values.Any(rs => rs.Any(r => !gates.Excludable.Contains(r)))) return null;
        if (report.Count - failed.Count < 1) return null;
        if (failed.Count > Math.Max(1, (int)(gates.MaxExcludedFraction * report.Count))) return null;
        return failed.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// v0.4.45 (PXD023647's `90C_10B_12`, a 1 MB re-injection with no scans): a file that was read and holds no MS2 at all
    /// is the plainest blank or failed injection, judged on too_few_ms2 alone. It also fails every gate that judges MS2 (a
    /// 0.0 Orbitrap HCD share, no reporters, no fragmentation to read), and those verdicts kept it from being excluded, so
    /// one empty file held back eleven good ones. A file that could not be read reports 0 MS2 too and is not one of these.
    /// </summary>
    private static bool NoMs2AtAll(JsonNode qc)
    {
        var reasons = qc["fail_reasons"]?.AsArray().Select(r => r?.GetValue<string>()).ToList() ?? new List<string?>();
        return qc["ms2"] is JsonValue v && v.TryGetValue<int>(out int n) && n == 0
            && reasons.Contains(Qc.SpectraQc.TooFewMs2) && !reasons.Contains(Qc.SpectraQc.Unreadable);
    }

    private FetchRequest FetchRequestFor(string acc, Pick pick, DepositPolicy dep) =>
        new(acc, Path.Combine(Run(acc), "02_fetch"), pick, pick == Pick.All ? dep.MaxFiles : 1, dep.MaxFileMb, ".raw",
            _m.ParallelDownloads, _m.FetchAttempts, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(60), _m.WorkRoot,
            TimeSpan.FromMinutes(_m.FetchStallMinutes),
            _q.ExceptionFor(acc) is { SelectsFiles: true } ex ? new FileSelection(ex.Keeps, ex.Describe()) : null,
            Sha1Source ?? Integrity.PrideChecksumsAsync,
            _m.AsperaAscp is { } ascp ? new AsperaClient(ascp, _m.AsperaKey!, _m.AsperaAttempts, StartGap: TimeSpan.FromSeconds(10),
                Stall: TimeSpan.FromMinutes(_m.FetchStallMinutes)) : null,
            PrideHosts.Parse(_m.PrideHttps), FloorForTest ?? new DiskFloor(FreeGb, _m.MinFreeGb),
            _q.ExceptionFor(acc)?.ReplaceFiles, PrideSha1Source);

    /// <summary>Where a fetch gets PRIDE's SHA-1s for a question's file replacements; tests replace it (null in production
    /// means PRIDE's v3 file list, read strictly).</summary>
    internal Func<string, CancellationToken, Task<IReadOnlyDictionary<string, string>>>? PrideSha1Source { get; set; }

    /// <summary>Tests only: the disk floor a fetch checks (null in production means the run root's drive and <c>min_free_gb</c>).</summary>
    internal DiskFloor? FloorForTest { get; set; }

    /// <summary>Where a fetch gets PRIDE's SHA-1s; tests replace it (null in production means PRIDE's v3 file list).</summary>
    internal Func<string, CancellationToken, Task<IReadOnlyDictionary<string, string>>>? Sha1Source { get; set; }

    /// <summary>
    /// The profile's deposit caps, with the machine's <c>[deposit_limits]</c> over them (v0.4.21), then the question's
    /// exception for this deposit (D28).
    /// </summary>
    private DepositPolicy DepositFor(string acc, Profile profile)
    {
        var dep = Limits?.Apply(profile.Deposit) ?? profile.Deposit;
        return _q.ExceptionFor(acc)?.Apply(dep) ?? dep;
    }

    /// <summary>The profile's QC gates with the question's exception for this deposit or split group over them (its own
    /// <c>min_ms2</c>; aging 316, PXR-A217). The probe's QC and the full QC both judge by these.</summary>
    internal QcGates QcFor(string acc, Profile profile) => _q.ExceptionFor(acc)?.Apply(profile.Qc) ?? profile.Qc;

    /// <summary>The machine limits a size deferral was decided under, so a change gives the deposit one more look (Settled).</summary>
    private (string, JsonNode?) LimitsField() => ("machine_limits", Limits?.Describe());

    /// <summary>The machine's <c>[deposit_limits]</c> as its file says now (read again at most every 30 s).</summary>
    internal DepositLimits? Limits { get { RefreshLimits(); lock (_limitsGate) return _limits; } }

    private double? ProbeMinutes { get { RefreshLimits(); lock (_limitsGate) return _probeMinutes; } }

    private static string LimitsText(DepositLimits? l, double? probe) =>
        (l?.Describe() is { Length: > 0 } d ? d : "(none)") + (probe is { } p ? $"; probe_search_minutes {p:0.#}" : "");

    /// <summary>
    /// Takes up a changed <c>[deposit_limits]</c> or <c>probe_search_minutes</c> from the machine file. A file that no longer
    /// loads leaves the limits as they were, and says so.
    /// </summary>
    internal void RefreshLimits(bool now = false)
    {
        string? said = null;
        // v0.4.26: a probe worker takes the controller's limits from the share; the full searches they gate run there.
        string source = _m.Worker is not null ? _share!.LimitsFile : _m.SourceFile;
        lock (_limitsGate)
        {
            var t = DateTime.UtcNow;
            if ((!now && t - _limitsChecked < TimeSpan.FromSeconds(30)) || !File.Exists(source)) return;
            _limitsChecked = t;
            var stamp = File.GetLastWriteTimeUtc(source);
            if (stamp == _limitsStamp) return;
            _limitsStamp = stamp;
            string before = LimitsText(_limits, _probeMinutes);
            try
            {
                if (_m.Worker is not null) (_limits, _probeMinutes) = _share!.ReadLimits();
                else
                {
                    var fresh = Machine.Load(_m.SourceFile);
                    (_limits, _probeMinutes) = (fresh.DepositLimits, fresh.ProbeSearchMinutes);
                }
                string after = LimitsText(_limits, _probeMinutes);
                if (after != before)
                    said = $"limits changed in {Path.GetFileName(source)}: {before} -> {after}"
                           + (_m.Worker is null ? " (the rest of the machine file is read at start only)" : " (the controller's)");
            }
            catch (Exception ex) when (ex is UsageException or IOException or UnauthorizedAccessException)
            {
                said = $"{Path.GetFileName(source)} changed but does not load ({ex.Message}); the limits stay {before}";
            }
        }
        if (said is not null) Log(said);
        if (said is not null && _m.Workers is not null) WriteSharedLimits();
    }

    private string ParamsFile(string acc, Profile profile)
    {
        string p = Path.Combine(_stateDir, $"params_{acc}.json");
        File.WriteAllText(p, JsonSerializer.Serialize(new { accession = acc, profile = profile.Key, question = _q.Name, run_date = _runDate }, Envelope.Json));
        return p;
    }

    /// <summary>
    /// QC refused a file of a whole downloaded deposit, so nothing is searched and its raw files wait on disk. v0.4.41: a person is told
    /// (D34), in the reader's own words. It used to log one line: PXD005035's 142 files and 280 GB waited on one raw file flagged "still
    /// being acquired", and no row said so.
    /// </summary>
    internal void SkipOnFullQc(string acc, JsonObject report)
    {
        Log($"{acc} QC(full) failed: {Reasons(report)}");
        Record(acc, ("status", "skipped_acquisition_full"), ("detail", Reasons(report)));
        string evidence = string.Join("; ", report.Where(kv => kv.Value!["pass"]!.GetValue<bool>() != true).Select(kv =>
            $"{kv.Key}: {string.Join("/", kv.Value!["fail_reasons"]?.AsArray().Select(r => r!.GetValue<string>()) ?? [])}"
            + (kv.Value!["error"]?.GetValue<string>() is { } error ? $" ({error})" : "")));
        Investigate(acc, Investigation.QcRefused, evidence, report);
    }

    // ------------------------------------------------------------------ decision 0167: a failure is looked into before anything goes

    /// <summary>A failed deposit's state key: the investigation file its failure left, the status and reason it is about, and when.</summary>
    internal const string InvestigationKey = "investigation";

    /// <summary>
    /// A whole deposit failed. Writes the file that asks for the cause to be found (<see cref="Investigation"/>) and lists the
    /// deposit for a person, naming it. Once per failure: a <c>batch retry</c>, or a new assignment, makes the next one a new failure.
    /// </summary>
    internal void Investigate(string acc, string status, string reason, JsonObject? qcReport = null)
    {
        var known = Entry(acc)?[InvestigationKey];
        if (known?["status"]?.GetValue<string>() == status && known["reason"]?.GetValue<string>() == reason) return;
        string? file = null;
        var now = DateTime.UtcNow;
        try { file = Investigation.Write(Run(acc), acc, status, reason, Entry(acc)?["profile"]?.GetValue<string>(), IsSearchWorker, qcReport, now); }
        // The full disk that failed the search refuses this file too: the row still tells a person.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log($"{acc} investigation file not written: {ex.Message}"); }
        Record(acc, (InvestigationKey, new JsonObject
        {
            ["file"] = file, ["status"] = status, ["reason"] = reason, ["machine"] = Environment.MachineName,
            ["utc"] = now.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
        }));
        string evidence = $"{reason} [kept on {Environment.MachineName}: {Investigation.HeldIn(Run(acc))}{(file is null ? "" : $"; investigate first: {acc}/{file}")}]";
        if (DecisionsNeeded.Announce(_runRoot, acc, status, evidence) is { } d)
            Log($"{acc} DECISION NEEDED ({status}): {d.Question} Listed in {DecisionsNeeded.FileName}." + (file is null ? "" : $" INVESTIGATE FIRST: {acc}/{file}"));
    }

    private static string Reasons(JsonObject report) => string.Join("; ", report.Where(kv => kv.Value!["pass"]!.GetValue<bool>() != true)
        .Select(kv => $"{kv.Key}: {string.Join("/", kv.Value!["fail_reasons"]?.AsArray().Select(r => r!.GetValue<string>()) ?? Array.Empty<string>())}"));

    private static string Slug(string s) => new(s.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());

    /// <summary>Thin wrappers so the runner's gates read plainly.</summary>
    private sealed record PrideProjectSearchResultLike(UsefulProteomicsDatabases.PrideProjectSearchResult Record);
    /// <summary>Where searched deposits live: this run root, the machine's work root, and the question manifest's root.</summary>
    private IEnumerable<string> DuplicateRoots()
    {
        yield return _runRoot;
        yield return _m.WorkRoot;
        if (_q.Publish?.Manifest is { } mf && File.Exists(mf) && ManifestEntry.WorkRootOf(mf) is { } wr) yield return wr;
    }

    // ------------------------------------------------------------------ v0.4.26: the controller of a probe worker

    /// <summary>The worker's record fields this machine never takes: its own bookkeeping, not facts of the deposit.</summary>
    private static readonly HashSet<string> NotAdopted = new(StringComparer.Ordinal)
    {
        "status", "updated_utc", "earlier_detail", "worker_attempt", "assigned_utc", "handed_off_attempt", "handed_off_utc",
        "probe_outcome", "probe_attempt", "probe_files_deleted", "probe_files_deleted_gb", "local_deleted", "local_deleted_why",
        "probe_assigned_utc", "handed_off_assigned_utc", "worker_organism", "worker_assigned_utc", KeptKey,
    };

    /// <summary>At the driver's start: the limits for the worker's probes, and a loud line when the worker's release is
    /// not this build, so a version change that was not published is seen at once.</summary>
    private void StartControlling(WorkersConfig w)
    {
        Log($"  workers  probes go to the worker behind {w.Share}: the next {w.Gap} deposit(s) are probed here, and the worker's "
            + $"window of {w.Window} is filled from the ones after them; its passes go ahead of the queue (taken back after "
            + $"{w.QuietHours:0.#} h without its heartbeat, or {w.AssignmentHours:0.#} h on one deposit); "
            + (w.SearchWindow == 0 ? "every full search runs here"
                : $"up to {w.SearchWindow} whole search(es) at a time are left to {(w.SearchWorkers is { } names ? $"each of the search workers {string.Join(", ", names)}" : "the search worker")} (taken back after {w.SearchQuietHours:0.#} h without its "
                  + $"heartbeat, or {w.SearchAssignmentHours:0.#} h on one deposit), and the rest run here"));
        if (w.SearchMaxEstimatedMs2 is { Count: > 0 } || w.HereMaxEstimatedMs2 is not null)
            Log("  workers  largest search, in estimated MS2: " + string.Join(", ", (w.SearchMaxEstimatedMs2 ?? new Dictionary<string, long>())
                .Select(l => $"{l.Key} {l.Value / 1e6:0.0#}M").Append(w.HereMaxEstimatedMs2 is { } here ? $"here {here / 1e6:0.0#}M (a larger one waits for a search worker)" : "here no limit")));
        string self = Provenance.RunRecord.Versions()["pxreprise"];
        try
        {
            var current = _share!.ReadCurrent();
            if (current is null)
                Log("  workers  WARNING: the share has no control\\current.toml: the worker runs nothing until `pxreprise worker release` writes one");
            else if (current.Pxreprise != self)
                Log($"  workers  WARNING: control\\current.toml (generation {current.Generation}) names pxreprise {current.Pxreprise}, but this driver is {self}: "
                    + "the worker's packages are not used, and their deposits are probed here, until `pxreprise worker release` publishes this build");
            else
                Log($"  workers  release generation {current.Generation}: pxreprise {current.Pxreprise}" + (current.DatabaseSet is { } set ? $", database set {set}" : ""));
        }
        catch (Exception ex) when (ex is IOException or UsageException or UnauthorizedAccessException)
        {
            Log($"  workers  control\\current.toml does not read: {ex.Message}");
        }
        // The question this driver loaded, with the files it reads, so the worker probes by the same exceptions, holds and
        // designs. A driver reads its question only at start, so this copy changes only at a start; the worker stops
        // between deposits when it does, and every package names the copy it was probed under.
        try
        {
            string? decisions = TomlSection.Load(_q.SourceFile).OptionalTable("relevance")?.OptionalString("decisions");
            var files = decisions is null ? Array.Empty<string>() : new[] { Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_q.SourceFile))!, decisions) };
            var dirs = _q.Designs is { } dg ? new[] { dg.Dir } : Array.Empty<string>();
            var (id, left) = _share!.PublishQuestion(_q.SourceFile, files, dirs);
            _questionIdentity = id;
            Log($"  workers  question published for the worker's probes ({id[..12]})"
                + (left.Count > 0 ? $"; NOT published, being outside the question's folder: {string.Join(", ", left)}" : ""));
        }
        catch (Exception ex) when (ex is IOException or UsageException or UnauthorizedAccessException)
        {
            Log($"  workers  WARNING: the question could not be published to the share ({ex.Message}): the worker's packages are not used until it is");
            _questionIdentity = "unpublished";
        }
        foreach (string acc in State()["datasets"]!.AsObject().Where(kv => StatusOf(kv.Value) is AssignedStatus or SearchProbeStatus).Select(kv => kv.Key).ToList())
            NoteAssignedUnder(acc);
        WriteSharedLimits();
    }

    /// <summary>The identity of the question copy this driver published at its start.</summary>
    private string? _questionIdentity;

    private string? _sharedLimits;

    /// <summary>This machine's deposit limits on the share, for the worker's probes; rewritten only when they change.</summary>
    private void WriteSharedLimits()
    {
        if (_m.Workers is null) return;
        DepositLimits? l;
        double? p;
        lock (_limitsGate) (l, p) = (_limits, _probeMinutes);
        string text = WorkerShare.LimitsText(l, p, Environment.MachineName);
        if (text == _sharedLimits) return;
        try
        {
            _share!.WriteLimits(text);
            _sharedLimits = text;
            Log($"  workers  limits for the worker's probes: {LimitsText(l, p)}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"workers: the limits could not be written to the share: {ex.Message}");
        }
    }

    private bool WorkerQuiet() => _share!.Quiet(TimeSpan.FromHours(_m.Workers!.QuietHours), DateTime.UtcNow);

    /// <summary>
    /// Takes in every finished probe package, says when the worker goes quiet or comes back, and refills its window of
    /// assignments while it is alive, beyond the gap (<see cref="RefillWorker"/>). Never fails the batch: a share that
    /// cannot be read is logged and tried again.
    /// </summary>
    private void TendWorker(IReadOnlyList<QueueEntry> queue, ISet<string> consumed)
    {
        try
        {
            bool quiet = WorkerQuiet();
            if (quiet != _workerWasQuiet)
            {
                string seen = LastSeen(_share!);
                Log(quiet ? $"the probe worker is quiet ({seen}): deposits are probed here until it is back"
                          : $"the probe worker is alive ({seen}): probes are left to it");
                _workerWasQuiet = quiet;
            }
            foreach (string dir in _share!.ReadyPackages()) Adopt(dir);
            if (!quiet) RefillWorker(queue, consumed);
            WriteAssignments();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or UsageException)
        {
            Log($"workers: the share could not be tended ({ex.GetType().Name}: {ex.Message}); trying again at the next look");
        }
    }

    private static string LastSeen(WorkerShare share)
    {
        var (beat, state) = share.Heartbeat();
        return beat is { } b ? $"heartbeat {b:yyyy-MM-dd'T'HH:mm:ss'Z'}" + (state is null ? "" : $": {state}") : "no heartbeat";
    }

    /// <summary>The worker's assignments: every deposit assigned here, oldest first, written to <c>accessions\assigned.tsv</c>.</summary>
    private void WriteAssignments() => WriteAssignments(_share!);

    /// <summary>The deposits left to the search workers, each with its worker's name (null for one with no name), and whether it is
    /// the probe that was left.</summary>
    private List<(string Accession, string? Worker, bool Probe)> LeftToSearchers() => State()["datasets"]!.AsObject()
        .Where(kv => StatusOf(kv.Value) is SearchAssignedStatus or SearchProbeStatus)
        .Select(kv => (kv.Key, SearcherOf(kv.Value), StatusOf(kv.Value) == SearchProbeStatus)).ToList();

    private static string? SearcherOf(JsonNode? entry) => entry![SearchWorkerKey]?.GetValue<string>();

    private static string SearcherLabel(string? name) => name is null ? "the search worker" : $"the search worker {name}";

    private void WriteAssignments(WorkerShare share)
    {
        bool search = share.Role == WorkerConfig.SearchRole;
        var rows = State()["datasets"]!.AsObject()
            .Where(kv => search ? StatusOf(kv.Value) is SearchAssignedStatus or SearchProbeStatus && SearcherOf(kv.Value) == share.Name : StatusOf(kv.Value) == AssignedStatus)
            .Select(kv => (Acc: kv.Key, O: kv.Value!.AsObject()))
            .OrderBy(x => x.O["assigned_utc"]?.GetValue<string>() ?? "", StringComparer.Ordinal).ThenBy(x => x.Acc, StringComparer.Ordinal)
            .Select(x => new WorkerShare.Assignment(x.Acc,
                x.O["worker_organism"]?.GetValue<string>() ?? x.O["organism"]?.GetValue<string>() ?? "human",
                x.O["worker_attempt"]?.GetValue<int>() ?? 1, x.O["assigned_utc"]?.GetValue<string>() ?? "", x.O["title"]?.GetValue<string>() ?? "",
                Probe: StatusOf(x.O) == SearchProbeStatus))
            .ToList();
        share.WriteAssignments(rows);
    }

    // ------------------------------------------------------------------ decision 0115: whole searches left to search workers

    /// <summary>A search worker's heartbeat says it is gone, or is too old. One that does not read (the share busy or away
    /// for a moment) says nothing: the last one read counts, so a look at the wrong moment does not take back hours of work.</summary>
    private bool SearcherQuiet(Searcher w)
    {
        if (w.Share.Heartbeat() is { Utc: not null } beat) w.Beat = beat;
        return WorkerShare.Quiet(w.Beat, TimeSpan.FromHours(_m.Workers!.SearchQuietHours), DateTime.UtcNow);
    }

    /// <summary>
    /// Takes in what the search workers handed back, then takes back the whole searches a search worker is not going to finish:
    /// all of its own when it is quiet, or this machine's file no longer names it or assigns none any more (<c>search_window = 0</c>),
    /// and one older than <c>search_assignment_hours</c>. A deposit taken back waits as a pass does
    /// (<see cref="ProbedByWorkerStatus"/>), so it is fetched here with no second probe, or left to another search worker with
    /// room. One whose time ran out stays here (<see cref="SearchHereKey"/>). A probe taken back is no pass: the deposit goes back
    /// where it was, a person's request at its own place (decision 0157).
    /// </summary>
    internal void TendSearchWorker(CancellationToken ct = default)
    {
        bool open = _searchWindow > 0;
        // Nothing is ever written to a share that assigns no whole searches.
        if (!open && LeftToSearchers().Count == 0) return;
        foreach (var w in _searchers)
        {
            TakeInSearches(w, ct);
            ReleaseDelivered(w.Share);
            string label = SearcherLabel(w.Share.Name), off = !open ? "this machine's file assigns no whole searches" : SearcherQuiet(w) ? $"{label} is quiet" : "";
            if (open && off != w.Off)
                Log(off == "" ? $"{label} is alive ({LastSeen(w.Share)}): whole searches are left to it"
                              : $"{label} is quiet ({LastSeen(w.Share)}): {(_searchers.Count > 1 ? "no whole search is left to it" : "every full search runs here")} until it is back");
            w.Off = off;
        }
        foreach (var (acc, name, probe) in LeftToSearchers())
        {
            var worker = _searchers.FirstOrDefault(w => w.Share.Name == name);
            string off = worker is not null ? worker.Off!
                : _searchers.Count == 0 ? "this machine's file assigns no whole searches" : "this machine's search_workers does not name it";
            var since = DateTime.Parse(Entry(acc)!["assigned_utc"]!.GetValue<string>(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);
            double limit = !open ? 0 : probe ? _m.Workers!.AssignmentHours : _m.Workers!.SearchAssignmentHours;
            bool late = open && DateTime.UtcNow - since > TimeSpan.FromHours(limit);
            string why = late ? $"its assignment is older than {limit:0.#} h and no {(probe ? "package" : "search")} came back" : off;
            if (why == "") continue;
            if (probe)
            {
                // Handed off since the look above, by a worker that then stopped for a switch: taken in at the next look.
                if (open && worker is not null && File.Exists(Path.Combine(worker.Share.Deposits, acc, WorkerShare.ReadyName))) continue;
                Log($"{acc} probe taken back from {SearcherLabel(name)} ({why}): back at its place, to be probed here or by another machine");
                var was = Entry(acc)![ProbeTakenFromKey]!;
                Record(acc, ("status", was["status"]), ("updated_utc", was["updated_utc"]), ("detail", why), (SearchWorkerKey, null), (ProbeTakenFromKey, null),
                    (NotProbedAwayKey, late ? why : null));
                continue;
            }
            Log($"{acc} taken back from {SearcherLabel(name)} ({why}): {(late || _searchers.Count < 2 ? "fetched and searched here" : "left to another search worker with room, or fetched and searched here")}");
            Record(acc, ("status", ProbedByWorkerStatus), ("detail", why));
            if (late) Record(acc, (SearchHereKey, why));
        }
        TryWriteSearchAssignments();
    }

    /// <summary>Decision 0167: a deposit delivered since needs the files of its failed or taken-back search no more.</summary>
    private void ReleaseDelivered(WorkerShare share)
    {
        try
        {
            foreach (var k in share.ReadKept().Where(k => StatusOf(Entry(k.Accession)) == "searched"
                         && (_q.Publish?.Manifest is null || Entry(k.Accession)!["ingest_rc"]?.GetValue<int>() == 0)))
                if (share.Release(k, "the deposit is delivered"))
                    Log($"{k.Accession} kept files released on {SearcherLabel(share.Name)} (the deposit is delivered): {k.Gb:0.00} GB");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"workers: kept files not released ({ex.Message}); tried again at the next look");
        }
    }

    private void TryWriteSearchAssignments()
    {
        if (_searchers.Count == 0) return;
        // One this machine's file no longer names has its list emptied, so it takes up nothing more.
        try
        {
            lock (_assignmentsGate)
                foreach (var share in _searchers.Select(w => w.Share).Concat(WorkerShare.SearchersSeen(_searchers[0].Share.Root)).DistinctBy(s => s.Name ?? ""))
                    WriteAssignments(share);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"workers: whole-search assignments not written ({ex.Message}); written again at the next look");
        }
    }

    /// <summary>
    /// Records a deposit's MS2 as its probe estimates it (decision 0160: which machine can search it), and defers it when that is
    /// above <paramref name="most"/> (0: no limit). What it says when deferred, or null.
    /// </summary>
    internal string? TooManySpectra(string acc, IReadOnlyList<int> ms2, int files, long most)
    {
        if (ms2.Count == 0 || files == 0) return null;
        double est = ms2.Average() * files;
        Record(acc, (EstimatedMs2Key, Math.Round(est)));
        if (most == 0 || est <= most) return null;
        Log($"{acc} DEFERRED: estimated {est / 1e6:0.00}M MS2 ({files} files x {ms2.Average():N0}) > {most / 1e6:0.0}M.");
        Record(acc, ("status", "deferred_search_too_large"), ("n_files", files), LimitsField());
        return $"estimated {est / 1e6:0.00}M MS2";
    }

    /// <summary>The MS2 a deposit's probe estimated, or null for one probed by a release that recorded it only when it was too large.</summary>
    private double? EstimatedMs2(string acc) => Entry(acc)?[EstimatedMs2Key]?.GetValue<double>();

    /// <summary>
    /// Decision 0160: true for a deposit above <c>here_max_est_ms2</c>. Not for one that can go to no search worker whatever its
    /// size: a DIA deposit, one a worker did not manage (<see cref="SearchHereKey"/>), or one downloaded here already.
    /// </summary>
    private bool TooLargeHere(string acc) =>
        _m.Workers?.HereMaxEstimatedMs2 is { } most && EstimatedMs2(acc) > most && Entry(acc)![SearchHereKey] is null
        && !(WorkerPassProfile(acc) is { } p && DiaSearch.IsDia(p)) && !DownloadedBeyondProbe(acc);

    /// <summary>A pass too large for this machine that some search worker takes, though none may have room now.</summary>
    private bool WaitsForALargerSearcher(string acc) =>
        StatusOf(Entry(acc)) == ProbedByWorkerStatus && WorkerPassProfile(acc) is not null && TooLargeHere(acc)
        && _searchers.Any(w => _m.Workers!.SearcherTakes(w.Share.Name, EstimatedMs2(acc)));

    private HashSet<string> WaitingForALargerSearcher() => _m.Workers?.HereMaxEstimatedMs2 is null ? []
        : State()["datasets"]!.AsObject().Select(kv => kv.Key).Where(WaitsForALargerSearcher).ToHashSet(StringComparer.Ordinal);

    /// <summary>A search worker has room, but none with room takes a deposit this large.</summary>
    private bool OnlyItsSizeKeepsIt(string acc) => RoomAtASearchWorker() && !RoomAtASearchWorker(EstimatedMs2(acc));

    /// <summary>The search worker with the most room in <c>search_window</c> (the first named, when equal), or null when none that is alive has any.</summary>
    /// <param name="ms2">The deposit's estimated MS2: only a worker that takes a search this large (decision 0160). Null for any worker.</param>
    /// <param name="acc">The deposit: a worker with room that kept its files goes first (decision 0167).</param>
    private WorkerShare? SearcherWithRoom(double? ms2 = null, string? acc = null)
    {
        if (_searchWindow <= 0) return null;
        // A probe takes no place of a whole search's: a pass goes to a worker that probes too, though to one with nothing first.
        var left = LeftToSearchers();
        return _searchers.Select(w => (Worker: w, Has: left.Where(x => x.Worker == w.Share.Name).ToList())).Where(x => x.Has.Count(h => !h.Probe) < _searchWindow && _m.Workers!.SearcherTakes(x.Worker.Share.Name, ms2) && !SearcherQuiet(x.Worker))
            .OrderBy(x => acc is not null && x.Worker.Share.ReadKept().Any(k => k.Accession == acc) ? 0 : 1).ThenBy(x => x.Has.Count).Select(x => x.Worker.Share).FirstOrDefault();
    }

    /// <summary>False when the share names another build or question: a worker on it is about to be switched, and its search would come back refused, hours later.</summary>
    private bool RunsThisRelease(WorkerShare share) =>
        share.ReadCurrent()?.Pxreprise == Provenance.RunRecord.Versions()["pxreprise"] && share.QuestionIdentity() == _questionIdentity;

    /// <summary>True when a search worker would take a deposit now. A share that does not read has no room.</summary>
    private bool RoomAtASearchWorker(double? ms2 = null)
    {
        if (File.Exists(StopFile) || _diskShort || FreeGb() < _m.MinFreeGb) return false;
        try { return SearcherWithRoom(ms2) is { } share && RunsThisRelease(share); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or UsageException) { return false; }
    }

    /// <summary>
    /// Leaves the next deposit that already passed its probe to a search worker with room, ahead of every other pick, the
    /// deposits a person asked for included: each of those is probed here first, one at a time, and on 2026-12-23 two search
    /// workers would have stood idle beside four passes. The species does not matter: a worker writes no library. False when no worker has room
    /// or no pass is one a worker takes.
    /// </summary>
    private async Task<bool> LeaveAPassAsync(IReadOnlyList<QueueEntry> queue, HashSet<string> consumed, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || !RoomAtASearchWorker()) return false;
        var skip = new HashSet<string>(consumed, StringComparer.Ordinal);
        foreach (var (acc, o) in State()["datasets"]!.AsObject())
            if (StatusOf(o) == ProbedByWorkerStatus && (_notLeft.ContainsKey(acc) || WorkerPassProfile(acc) is not { } p || Search.DiaSearch.IsDia(p)
                                                        || o![SearchHereKey] is not null || DownloadedBeyondProbe(acc) || !RoomAtASearchWorker(EstimatedMs2(acc)))) skip.Add(acc);
        if (WorkerPassFirst(queue, skip, new HashSet<string>()) is not { } e) return false;
        await LeaveAsync(e, consumed, () => PrepareAsync(e, ct, searchHere: false)).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// One look after the search workers while every slot here is taken: their finished searches are taken in, and a worker with
    /// room gets the next deposit that passed its probe, or else the next one is probed for it, a deposit a person asked for
    /// first. One with raw files here, or the probe worker's, is left alone. False when there was nothing to leave.
    /// </summary>
    private async Task<bool> StockSearchWorkersAsync(IReadOnlyList<QueueEntry> queue, HashSet<string> consumed, CancellationToken ct)
    {
        await Task.Yield();
        TendWorker(queue, consumed);
        TendSearchWorker(ct);
        if (await LeaveAPassAsync(queue, consumed, ct).ConfigureAwait(false)) return true;
        LeaveProbes(queue, consumed);
        if (ct.IsCancellationRequested || !RoomAtASearchWorker()) return false;
        if (NextProbeForASearcher(queue, consumed) is not { } next) return false;
        Log($"{next.Accession} probed now for a search worker with room, while the searches here run");
        if (!TakeKeptPass(next.Accession)) Record(next.Accession, ("status", "probing"), ("title", next.Title), ("organism", next.Organism));
        await LeaveAsync(next, consumed, () => PrepareWhileStockingAsync(next, queue, consumed, ct, searchHere: false)).ConfigureAwait(false);
        return true;
    }

    /// <summary>The next deposit to probe for a search worker: one a person asked for first (the oldest request), then the queue's order.
    /// Not a catch-up re-search, nor one whose whole search stays here.</summary>
    private QueueEntry? NextProbeForASearcher(IReadOnlyList<QueueEntry> queue, ISet<string> consumed)
    {
        var ds = State()["datasets"]!.AsObject();
        return UpcomingProbes(queue, consumed).Where(x => !x.CatchUp && ds[x.Entry.Accession]?[SearchHereKey] is null).Select(x => x.Entry)
            .OrderBy(e => StatusOf(ds[e.Accession]) == "requeued_user" ? $"{ds[e.Accession]!["updated_utc"]}" : "~", StringComparer.Ordinal).FirstOrDefault();
    }

    /// <summary>
    /// Decision 0157: a search worker with nothing at all is given one deposit to probe, when no pass is left for it. It probes as a
    /// probe worker does and hands back a probe package (<see cref="Adopt"/>); a pass is then screened here and left like any
    /// other. On 2026-12-24 a search worker stood idle for an hour behind one probe here, with 66 deposits waiting for theirs.
    /// Called only while a deposit is prepared here or waits for a slot, so this machine has made its own pick already.
    /// </summary>
    private void LeaveProbes(IReadOnlyList<QueueEntry> queue, HashSet<string> consumed)
    {
        if (!RoomAtASearchWorker()) return;
        var busy = LeftToSearchers().Select(x => x.Worker ?? "").ToHashSet(StringComparer.Ordinal);
        // Not one with a kept pass, which needs no probe, nor a re-search under a profile a person named, which no worker is told.
        string[] here = [NotProbedAwayKey, ProbePassedKey, "research_profile"];
        var skip = State()["datasets"]!.AsObject().Where(kv => here.Any(k => kv.Value![k] is not null)).Select(kv => kv.Key).Concat(consumed).ToHashSet(StringComparer.Ordinal);
        foreach (var w in _searchers.Where(w => !busy.Contains(w.Share.Name ?? "") && !SearcherQuiet(w)))
        {
            if (NextProbeForASearcher(queue, skip) is not { } e) return;
            AssignProbe(e, w.Share);
            TryWriteSearchAssignments();
        }
    }

    /// <summary>Prepares a deposit for a search worker. It is this walk's until it is settled or left; one no worker took waits as a pass.</summary>
    private async Task LeaveAsync(QueueEntry e, HashSet<string> consumed, Func<Task> prepare)
    {
        consumed.Add(e.Accession);
        await prepare().ConfigureAwait(false);
        if (StatusOf(Entry(e.Accession)) is var now && now == SearchAssignedStatus || _notLeft.ContainsKey(e.Accession)
            || now == ProbedByWorkerStatus && OnlyItsSizeKeepsIt(e.Accession)) consumed.Remove(e.Accession);
    }

    /// <summary>
    /// Leaves a deposit that passed its probe to the search worker with the most room in <c>search_window</c> (the first named, when
    /// equal), when one is alive and the share has this driver's release and question: the worker fetches the deposit whole and searches it. Its facts go to the share
    /// before its row in <c>search\assigned.tsv</c>, so the worker never meets one without the other. False, so fetched and
    /// searched here: no room, a DIA profile (its delivery is not built), a deposit with more raw files here than its probe
    /// read (downloaded already, or partly), one taken back for its time (<see cref="SearchHereKey"/>), and any deposit while
    /// STOP drains.
    /// </summary>
    private async Task<bool> LeaveToSearchWorkerAsync(QueueEntry e, Profile profile, CancellationToken ct)
    {
        if (Search.DiaSearch.IsDia(profile) || _searchers.Count == 0) return false;
        await _oneLeftAtATime.WaitAsync(ct).ConfigureAwait(false);
        try { return await LeaveToTheOneWithRoomAsync(e, profile, ct).ConfigureAwait(false); }
        finally { _oneLeftAtATime.Release(); }
    }

    private async Task<bool> LeaveToTheOneWithRoomAsync(QueueEntry e, Profile profile, CancellationToken ct)
    {
        string acc = e.Accession;
        if (File.Exists(StopFile)) return false;
        if (SearcherWithRoom(EstimatedMs2(acc), acc) is not { } share) return false;
        string label = SearcherLabel(share.Name);
        var o = Entry(acc)!;
        if (o[SearchHereKey] is not null || DownloadedBeyondProbe(acc)) return false;
        int attempt = (o["worker_attempt"]?.GetValue<int>() ?? 0) + 1;
        var raws = new JsonObject();
        try
        {
            if (!RunsThisRelease(share))
            {
                Log($"{acc} not left to {label}: the share's release or question is not this driver's (`pxreprise worker release` publishes this build); searched here");
                return false;
            }
            // The whole deposit's raw files, which never come here: what the duplicate screen compares the next deposits with.
            foreach (var f in (await ListFilesAsync(acc, ct).ConfigureAwait(false)).Where(f => f.FileName.EndsWith(".raw", StringComparison.OrdinalIgnoreCase)
                         && (_q.ExceptionFor(acc) is not { SelectsFiles: true } x || x.Keeps(f.FileName))))
                raws[f.FileName] = f.FileSizeBytes;
            var facts = new JsonObject { ["profile"] = profile.Key };
            foreach (string key in SearchFactKeys) facts[key] = o[key]?.DeepClone();
            facts[RouteClassesKey] = new JsonArray(LibraryRouteClasses(acc).Select(c => (JsonNode?)c).ToArray());
            share.WriteAssignmentFacts(acc, facts);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or UsageException || Envelope.IsUnavailable(ex) || FetchStage.IsTransient(ex))
        {
            Log($"{acc} not left to {label} ({ex.GetType().Name}: {ex.Message}); searched here");
            return false;
        }
        Record(acc, ("status", SearchAssignedStatus), (SearchWorkerKey, share.Name), ("title", e.Title), ("organism", e.Organism), ("worker_organism", e.QueuedOrganism ?? e.Organism),
            ("profile", profile.Key), ("probed_by", o["probed_by"]?.DeepClone() ?? Environment.MachineName), ("worker_attempt", attempt),
            ("search_worker_raws", raws), ("assigned_utc", DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)));
        Record(acc, AssignedUnder(acc));
        Log($"{acc} ASSIGNED to {label} (attempt {attempt}, {profile.Key}): fetched whole and searched there");
        TryWriteSearchAssignments();
        return true;
    }

    private (string, JsonNode?)[] AssignedUnder(string acc) =>
        [(SearchBuildKey, Provenance.RunRecord.Versions()["pxreprise"]), (SearchQuestionKey, _questionIdentity), (SearchQuestionStampKey, SearchQuestionStamp(acc))];

    /// <summary>
    /// True when a search was made by the build, and under the copy of the question, that an earlier driver here assigned it
    /// under, and the question says the same of the deposit now. It is then as good as one that driver had run itself, which
    /// the next release finishes and delivers too. Without this every new release, and every change to any deposit in the
    /// question, threw away the searches the workers were in the middle of (PXD014416, 2026-12-24: five hours).
    /// </summary>
    private bool SearchedAsAssigned(WorkerShare.Package pkg, string acc)
    {
        var o = Entry(acc)!;
        return o[SearchBuildKey]?.GetValue<string>() == pkg.Pxreprise
            && o[SearchQuestionKey]?.GetValue<string>() is { } question && question == pkg.Ready["question_identity"]?.GetValue<string>()
            && o[SearchQuestionStampKey]?.GetValue<string>() == SearchQuestionStamp(acc);
    }

    /// <summary>What the question says of one deposit that its search depends on: its exception or split group, the bytes of its
    /// replaced files and of its design, the columns that give its conditions, and its organism's own databases.</summary>
    internal string SearchQuestionStamp(string acc)
    {
        string organism = Entry(acc)?["organism"]?.GetValue<string>() ?? "";
        var said = new[] { _q.ExceptionStamp(acc) ?? "", DesignStamp(acc) }
            .Concat(_q.ExceptionFor(acc)?.ReplaceFiles?.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => $"{f.Key} {f.Value.Sha256}") ?? [])
            .Append("conditions").Concat(_q.Designs?.ConditionColumns ?? [])
            .Append("overlays").Concat(_q.Overlays.TryGetValue(organism, out var overlays) ? overlays : []);
        return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', said))));
    }

    /// <summary>Takes in every finished package of a search worker's. A package that does not read is tried again at the next look.</summary>
    private void TakeInSearches(Searcher w, CancellationToken ct)
    {
        try
        {
            foreach (string dir in w.Share.ReadyPackages())
                if (StatusOf(Entry(Path.GetFileName(dir))) == SearchProbeStatus || WorkerShare.IsProbe(dir)) Adopt(dir, w.Share);
                else TakeInSearch(dir, w.Share.Name, ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or UsageException)
        {
            Log($"workers: a returned search could not be taken in ({ex.GetType().Name}: {ex.Message}); trying again at the next look");
        }
    }

    /// <summary>
    /// One package of a search worker's. It is used for a deposit that still waits for its whole search, assigned to a search
    /// worker or taken back and not started here, under the profile it waits for. Which assignment it answers does not matter:
    /// a search of the same files by the same build, question and databases is the one wanted. When the deposit is another
    /// search worker's by now, only a search that can be used changes that; anything else is set aside.
    /// <list type="bullet">
    /// <item>Damaged, or made under another build, question or database set: set aside and assigned again, three times at most,
    /// since the worker is then switched or the copy repeated. The build and question it was assigned under are not another
    /// (<see cref="SearchedAsAssigned"/>).</item>
    /// <item>A search that is not the one asked for, or that read a file this machine does not have: set aside and searched here.
    /// The worker would give the same again.</item>
    /// <item>A deposit the worker could not fetch, or a profile it does not have: searched here.</item>
    /// <item>A search: moved here whole, in one step, then finished in the background (<see cref="FinishReturnedAsync"/>).</item>
    /// <item>Any other end (a failed search, a QC refusal): recorded as if it had ended so here, its files with it.</item>
    /// </list>
    /// </summary>
    private void TakeInSearch(string dir, string? worker, CancellationToken ct)
    {
        string acc = Path.GetFileName(dir), label = SearcherLabel(worker);
        var o = Entry(acc);
        string? others = StatusOf(o) == SearchAssignedStatus && SearcherOf(o) != worker ? SearcherLabel(SearcherOf(o)) : null;
        var (pkg, problems) = WorkerShare.Verify(dir, WorkerShare.SearchPackageSchema);
        bool waiting = StatusOf(o) is SearchAssignedStatus or ProbedByWorkerStatus;
        if (!waiting || pkg is not null && pkg.Profile != o!["profile"]?.GetValue<string>())
        {
            Log($"{acc} {label}'s package is not used: this machine has the deposit as {StatusOf(o) ?? "unknown"}{(waiting ? $" under {o!["profile"]}, not {pkg!.Profile}" : "")}; package deleted");
            WorkerShare.DeleteTree(dir);
            return;
        }
        void SearchHere(string why)
        {
            string aside = SetAsideName(dir, "rejected");
            Directory.Move(dir, aside);
            Log($"{acc} SEARCH PACKAGE NOT USED ({why}); set aside as {Path.GetFileName(aside)}; the deposit is {(others is null ? "searched here" : $"left to {others} still")}");
            if (others is not null) return;
            Record(acc, ("status", ProbedByWorkerStatus), ("detail", why), (SearchHereKey, why));
        }
        string? again = pkg is null ? $"it fails its check: {string.Join("; ", problems.Take(5))}{(problems.Count > 5 ? $"; +{problems.Count - 5} more" : "")}"
            : (SearchedAsAssigned(pkg, acc) ? null : OtherRelease(pkg, "searched")) ?? DatabaseSetMismatch(pkg);
        int refusals = (o!["search_refusals"]?.GetValue<int>() ?? 0) + 1;
        if (again is not null && (refusals >= MaxWorkerAttempts || others is not null || StatusOf(o) == ProbedByWorkerStatus)) { SearchHere(again); return; }
        if (again is not null)
        {
            string aside = SetAsideName(dir, "rejected");
            Directory.Move(dir, aside);
            int attempt = o["worker_attempt"]!.GetValue<int>() + 1;
            Log($"{acc} SEARCH PACKAGE REFUSED ({again}); set aside as {Path.GetFileName(aside)}; assigned again (refused {refusals} of {MaxWorkerAttempts} times)");
            Record(acc, ("search_refusals", refusals), ("worker_attempt", attempt),
                ("assigned_utc", DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)));
            Record(acc, AssignedUnder(acc));
            return;
        }
        string outcome = pkg!.Outcome, machine = pkg.Ready["machine"]!.GetValue<string>();
        string detail = pkg.Entry["detail"]?.GetValue<string>() is { } said ? $": {said}" : "";
        if (outcome is "fetch_failed" or AssignmentRefusedStatus || others is not null && outcome != "searched") { SearchHere($"{machine} ended it as {outcome}{detail}"); return; }
        if (outcome == "searched")
        {
            var unfit = new List<string>();
            try
            {
                var profile = _profiles[o["profile"]!.GetValue<string>()];
                var search = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "04_search", "provenance.json")))!.AsObject();
                unfit.AddRange(ReturnedSearch.Mismatches(dir, search, profile, o["search_worker_raws"]!.AsObject()));
                unfit.AddRange(MapReturned(acc, search, profile).Problems);
            }
            // Its files are as the worker wrote them (the check above), so what does not read now never will.
            catch (Exception ex) { unfit.Add($"its record does not read ({ex.GetType().Name}: {ex.Message})"); }
            if (unfit.Count > 0) { SearchHere(string.Join("; ", unfit)); return; }
        }
        string held = HeldSearch(acc);
        Directory.CreateDirectory(Path.GetDirectoryName(held)!);
        if (Directory.Exists(held)) Directory.Move(held, SetAsideName(held, "before"));
        WorkerShare.MoveTree(dir, held);
        // What the worker's search recorded of the deposit, without its bookkeeping and what this machine gave it.
        var fields = pkg.Entry.Where(kv => !NotAdopted.Contains(kv.Key) && !SearchFactKeys.Contains(kv.Key)
                                           && kv.Key is not ("title" or "organism" or "profile" or "worker_assigned_utc" or "search_outcome" or "search_attempt" or "search_assigned_utc"))
            .Select(kv => (kv.Key, kv.Value?.DeepClone())).ToList();
        fields.Add(("searched_by", machine));
        fields.Add(("search_package_utc", pkg.Ready["written_utc"]?.DeepClone()));
        if (outcome == "searched")
        {
            fields.Add(("status", SearchReturnedStatus));
            Record(acc, fields.ToArray());
            Log($"{acc} SEARCH taken in from {machine} (attempt {pkg.Attempt}): psms={pkg.Entry["psms_1pct"]} rate={pkg.Entry["id_rate"]}; finished and delivered here");
            _takingIn.Add(Task.Run(() => FinishReturnedAsync(acc, ct), CancellationToken.None));
            return;
        }
        Unpack(acc);
        fields.Add(("status", outcome));
        if (outcome == IsobaricDesignStatus) fields.Add(("design_stamp", DesignStamp(acc)));
        Record(acc, fields.ToArray());
        AnnounceFrom(pkg, acc);
        Log($"{acc} SEARCH PACKAGE taken in from {machine} (attempt {pkg.Attempt}): {outcome}{detail}");
    }

    /// <summary>Where a returned search waits, whole, until it is made this machine's.</summary>
    private string HeldSearch(string acc) => Path.Combine(Run(acc), "00_worker", "search");

    /// <summary>The returned search's folders into the deposit's own. What the probe left under the same name is kept in
    /// <c>00_worker/before_search</c>. Stopped half-way, it goes on where it was.</summary>
    private void Unpack(string acc)
    {
        string held = HeldSearch(acc), before = Path.Combine(Run(acc), "00_worker", "before_search");
        foreach (string part in Directory.EnumerateDirectories(held))
        {
            string name = Path.GetFileName(part), to = Path.Combine(Run(acc), name);
            if (Directory.Exists(to))
            {
                Directory.CreateDirectory(before);
                Directory.Move(to, SetAsideName(Path.Combine(before, name), "probe"));
            }
            Directory.Move(part, to);
        }
    }

    private (JsonObject Mapped, List<string> Problems) MapReturned(string acc, JsonObject search, Profile profile) =>
        ReturnedSearch.Map(search, Run(acc), _m.WorkRoot, _m.SpectralLibraryRoot,
            new[] { Path.GetDirectoryName(profile.ListPath("any"))!, Path.GetDirectoryName(Search.SearchStage.Contaminants(profile, _m).Path)! });

    /// <summary>
    /// Makes a returned search this machine's, and delivers it as one searched here: its folders into the deposit's, the paths
    /// in its provenance this machine's (the worker's own record is kept in <c>00_worker</c>), the next version of the library
    /// chain from its PSMs, then the stages that follow every search. One at a time. Each step is done once however often
    /// this runs, so a driver that stopped in it goes on at the next start.
    /// </summary>
    internal async Task FinishReturnedAsync(string acc, CancellationToken ct)
    {
        await _oneReturnedAtATime.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var o = Entry(acc)!;
            var profile = _profiles[o["profile"]!.GetValue<string>()];
            var e = WithQuestionSpecies(new QueueEntry(acc, o["title"]!.GetValue<string>(), o["worker_organism"]!.GetValue<string>()));
            if (Directory.EnumerateDirectories(HeldSearch(acc)).Any())
            {
                DeleteProbeFiles(acc, "its whole search came back");
                Unpack(acc);
            }
            string file = Path.Combine(Run(acc), "04_search", "provenance.json");
            var search = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
            if (search[ReturnedSearch.WorkerKey] is null)
            {
                var (mapped, problems) = MapReturned(acc, search, profile);
                if (problems.Count > 0) throw new InvalidDataException(string.Join("; ", problems));
                File.Copy(file, Path.Combine(Run(acc), "00_worker", "search_provenance.json"), overwrite: true);
                WriteProvenance(file, mapped);
            }
            GrowLibrary(acc, profile, file);
            QcPayload(acc, profile);
            Differential(acc);
            Record(acc, ("status", "searched"));
            await DeliverAsync(e, profile, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log($"{acc} the returned search could not be finished ({ex.GetType().Name}: {ex.Message}); the next driver start tries again");
            Record(acc, ("detail", $"{ex.GetType().Name}: {ex.Message}"));
        }
        finally { _oneReturnedAtATime.Release(); }
    }

    private static void WriteProvenance(string file, JsonObject record)
    {
        File.WriteAllText(file + ".tmp", record.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = Envelope.Json.Encoder }));
        File.Move(file + ".tmp", file, overwrite: true);
    }

    /// <summary>
    /// The library chain's next version from a returned search's PSMs, onto the chain's current version, not the frozen one
    /// the worker read: one chain, one writer (decision 0115). Never fatal: the search is delivered either way, as one here whose library could not be registered.
    /// </summary>
    private void GrowLibrary(string acc, Profile profile, string provenanceFile)
    {
        var search = JsonNode.Parse(File.ReadAllText(provenanceFile))!.AsObject();
        if (search["spectral_library"] is not JsonObject library)
        {
            Log($"{acc} LIBRARY not grown: the search read none (a chain's first version comes from a search here)");
            return;
        }
        if (library["written"] is not null) return;
        string chain = library["organism"]!.GetValue<string>(), contaminants = Path.GetFileName(Search.SearchStage.Contaminants(profile, _m).Path);
        try
        {
            string task = Search.DiaSearch.DdaTaskFolders(Path.Combine(Run(acc), "04_search", "mm")).Single();
            var databases = search["inputs"]!.AsArray().Select(i => Path.Combine(_m.WorkRoot, i!["path"]!.GetValue<string>()))
                .Where(p => ReturnedSearch.IsDatabase(p) && Path.GetFileName(p) != contaminants);
            var cleaning = Search.LibraryCleaning.For(profile, _m.CmdFor(profile.MetaMorpheus), databases);
            using var cloud = Search.LibraryCloud.Open(_m.SpectralLibraryRemote);
            var (written, built, parent) = Search.SpectralLibrary.GrowFromPsms(_m.SpectralLibraryRoot, chain, task, $"{_runDate}/{acc}", acc,
                profile.MetaMorpheus, cleaning, LibraryRouteClasses(acc), cloud);
            library["written"] = written.DeepClone();
            library["built_from_psms"] = built;
            Log($"{acc} LIBRARY {chain} v{written["version"]} built here from the returned search's PSMs, on v{parent} (the search read v{library["parent_version"]}): "
                + $"{built["added"]} added, {built["replaced"]} replaced");
        }
        catch (Exception ex) when (ex is Search.SearchSetupException or IOException or UsageException)
        {
            library["error"] = ex.Message;
            Log($"{acc} LIBRARY {chain} not grown: {ex.Message}; delivering anyway");
        }
        WriteProvenance(provenanceFile, search);
        Record(acc, ("spectral_library", library.DeepClone()));
    }

    /// <summary>The deposits the search workers have, by the raw files they were assigned with, for the duplicate screen.</summary>
    private List<DuplicateScreen.Searched> SearchedElsewhere() => State()["datasets"]!.AsObject()
        .Where(kv => StatusOf(kv.Value) is SearchAssignedStatus or SearchReturnedStatus)
        .Select(kv => new DuplicateScreen.Searched(kv.Key, kv.Value!["search_worker_raws"]!.AsObject().Select(f => (f.Key, f.Value!.GetValue<long>())).ToHashSet())).ToList();

    /// <summary>True when raw files beyond the ones the deposit's probe read are here: fetching them all again elsewhere costs more.</summary>
    private bool DownloadedBeyondProbe(string acc)
    {
        string spectra = Path.Combine(Run(acc), "02_fetch", "spectra");
        if (!Directory.Exists(spectra) || WorkerProbeQc(acc) is not { } probe) return false;
        return Directory.EnumerateFiles(spectra, "*.raw").Select(f => Path.GetFileName(f)).Concat(Search.CalibratedStandIns.In(spectra).Select(s => s.RawName))
            .Any(n => !probe.ContainsKey(n));
    }

    /// <summary>Where a deposit this machine's walk reaches goes: probed here, or left to the worker it is assigned to.</summary>
    internal enum WorkerRoute { Local, Pending }

    /// <summary>
    /// v0.4.29: the walk assigns nothing (<see cref="RefillWorker"/> does, beyond the gap). A deposit assigned to the worker
    /// is <see cref="WorkerRoute.Pending"/> until its package comes, unless it is taken back: the worker is quiet, or the
    /// assignment is older than <c>assignment_hours</c>. A take-back rewrites <c>accessions\assigned.tsv</c> at once, so
    /// the worker does not probe the deposit too (PXD028590 was probed on both machines on 2026-10-20). Everything else
    /// the walk reaches is probed here.
    /// </summary>
    internal WorkerRoute RouteToWorker(string acc)
    {
        var w = _m.Workers!;
        var o = Entry(acc);
        if (o?["status"]?.GetValue<string>() != AssignedStatus) return WorkerRoute.Local;
        string? why = WorkerQuiet() ? "the probe worker is quiet"
            : o["assigned_utc"]?.GetValue<string>() is { } at
              && DateTime.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t)
              && DateTime.UtcNow - t > TimeSpan.FromHours(w.AssignmentHours)
                ? $"its assignment is older than {w.AssignmentHours:0.#} h and no package came" : null;
        if (why is null) return WorkerRoute.Pending;
        Log($"{acc} taken back from the probe worker ({why}): probed here");
        Record(acc, ("status", WorkerFallbackStatus), ("detail", why));
        try { WriteAssignments(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"workers: assignments not written ({ex.Message}); written again at the next look");
        }
        return WorkerRoute.Local;
    }

    /// <summary>The deposits assigned to the worker now.</summary>
    private List<string> AssignedToWorker() => Assigned(AssignedStatus);

    private List<string> Assigned(string status) => State()["datasets"]!.AsObject()
        .Where(kv => StatusOf(kv.Value) == status).Select(kv => kv.Key).ToList();

    /// <summary>
    /// v0.4.29 (the maintainer, 2026-10-20: "let's have a bigger gap between the sets the worker is probing and the sets this box
    /// is using. keep the worker stocked with probe sets that are five or 10 spots down the line"). The deposits this
    /// machine would probe next, in the order it takes them (<see cref="UpcomingProbes"/>): the first <c>gap</c> are left
    /// for this machine, and the worker's window is filled from the ones after them. Every new assignment is made at least
    /// <c>gap</c> deposits behind this machine's next, so the two seldom meet on one deposit; and the worker's passes go
    /// ahead of the queue here (<see cref="WorkerPassFirst"/>). Called only while the worker is alive.
    /// </summary>
    private void RefillWorker(IReadOnlyList<QueueEntry> queue, ISet<string> consumed)
    {
        var w = _m.Workers!;
        int room = w.Window - AssignedToWorker().Count;
        if (room <= 0) return;
        foreach (var (e, catchUp) in UpcomingProbes(queue, consumed).Skip(w.Gap))
        {
            if (room == 0) break;
            if (catchUp && !StartCatchUp(e)) continue;
            AssignProbe(e, catchUp: catchUp);
            room--;
        }
    }

    /// <summary>
    /// The deposits this machine would probe next, in order: the queue's, then the catch-up re-searches due (D39), in
    /// <see cref="CatchUpCandidate"/>'s order. Left out, besides what is searched or settled: what this walk took already;
    /// a deposit assigned to the worker, passed by it or taken back from it; one the worker probed and handed back
    /// unsettled (a failed probe: probed here next, not assigned again); and one with raw files here (fetched, searching,
    /// interrupted, or partly downloaded: it costs less here). A catch-up's raw files leave with its earlier search, so
    /// they keep nothing here.
    /// </summary>
    internal IEnumerable<(QueueEntry Entry, bool CatchUp)> UpcomingProbes(IReadOnlyList<QueueEntry> queue, ISet<string> consumed)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var ds = State()["datasets"]!.AsObject();   // one read: Entry() parses state.json at every call
        foreach (var x in queue)
        {
            if (!seen.Add(x.Accession) || consumed.Contains(x.Accession)) continue;
            var o = ds[x.Accession] as JsonObject;
            if (File.Exists(Path.Combine(Run(x.Accession), "04_search", "provenance.json")) || Settled(x.Accession, o).Length > 0) continue;
            string? s = o?["status"]?.GetValue<string>();
            if (s is AssignedStatus or ProbedByWorkerStatus or WorkerFallbackStatus or "fetched" or "searching" or "search_interrupted" or "fetch_paused_disk") continue;
            if (o?["probed_by"] is not null || WithASearchWorker(o)) continue;
            string spectra = Path.Combine(Run(x.Accession), "02_fetch", "spectra");
            if (Directory.Exists(spectra) && Directory.EnumerateFiles(spectra, "*.raw").Any()) continue;
            yield return (x, false);
        }
        if (_m.CatchUpEvery <= 0) yield break;
        var none = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var taken = new HashSet<string>(consumed, StringComparer.Ordinal);
        while (CatchUpCandidate(queue, taken, none) is { } c)
        {
            taken.Add(c.Accession);
            yield return (c, true);
        }
    }

    /// <summary>
    /// Assigns <paramref name="e"/>'s probe to the probe worker, or to <paramref name="searcher"/> (decision 0157). The attempt number
    /// only ever rises for a deposit, and the assignment time is new, so the worker tells a new assignment from one it already
    /// handed off.
    /// </summary>
    private void AssignProbe(QueueEntry e, WorkerShare? searcher = null, bool catchUp = false)
    {
        var was = Entry(e.Accession) ?? new JsonObject();
        int attempt = (was["worker_attempt"]?.GetValue<int>() ?? 0) + 1;
        if (searcher is not null) Record(e.Accession, (SearchWorkerKey, searcher.Name),
            (ProbeTakenFromKey, new JsonObject { ["status"] = was["status"]?.DeepClone(), ["updated_utc"] = was["updated_utc"]?.DeepClone() }));
        Record(e.Accession, ("status", searcher is null ? AssignedStatus : SearchProbeStatus), ("title", e.Title), ("organism", e.Organism), ("worker_organism", e.QueuedOrganism ?? e.Organism),
            ("assigned_utc", DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)), ("worker_attempt", attempt),
            ("probe_refusals", null), (ProbeAssignedUnderKey, null), (ProbePassedKey, null));
        NoteAssignedUnder(e.Accession);
        Log($"{e.Accession} ASSIGNED to {(searcher is null ? "the probe worker" : $"{SearcherLabel(searcher.Name)}, which has nothing to search, for its probe")} (attempt {attempt}{(catchUp ? "; a catch-up re-search" : "")})");
        if (searcher is not null) return;   // its list is written by the caller
        try { WriteAssignments(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"workers: assignments not written ({ex.Message}); written again at the next look");
        }
    }

    /// <summary>Adds this driver's build and copy of the question to those the deposit's assignment has stood under: at the
    /// assignment, and at the start of each later driver that finds it still assigned.</summary>
    private void NoteAssignedUnder(string acc)
    {
        var under = Entry(acc)![ProbeAssignedUnderKey]?.DeepClone() as JsonArray ?? new JsonArray();
        var now = new JsonObject
        {
            ["pxreprise"] = Provenance.RunRecord.Versions()["pxreprise"], ["question"] = _questionIdentity, ["question_stamp"] = SearchQuestionStamp(acc),
        };
        if (under.Any(u => JsonNode.DeepEquals(u, now))) return;
        under.Add(now);
        Record(acc, (ProbeAssignedUnderKey, under));
    }

    /// <summary>
    /// True when a probe was made by a build, and under a copy of the question, that a driver here had it assigned under, and
    /// the question says the same of the deposit now. It is then as good as a pass taken in before the release, which waits
    /// across it and is screened again. Without this every release threw away the probes the worker had just finished
    /// (PXD032757 and PXD027971, 2026-12-24: hours each, mostly downloads). The worker may have switched after the
    /// assignment, so every driver since then counts, not only the one that assigned it.
    /// </summary>
    private bool ProbedAsAssigned(WorkerShare.Package pkg, string acc)
    {
        var made = new JsonObject
        {
            ["pxreprise"] = pkg.Pxreprise, ["question"] = pkg.Ready["question_identity"]?.DeepClone(), ["question_stamp"] = SearchQuestionStamp(acc),
        };
        return Entry(acc)![ProbeAssignedUnderKey] is JsonArray under && under.Any(u => JsonNode.DeepEquals(u, made));
    }

    /// <summary>The profile a probe worker's pass names, when the deposit waits as one (v0.4.26); else null.</summary>
    private Profile? WorkerPassProfile(string acc) =>
        Entry(acc) is { } o && o["status"]?.GetValue<string>() == ProbedByWorkerStatus
        && o["profile"]?.GetValue<string>() is { } key && _q.Profiles.Contains(key) && _profiles.TryGetValue(key, out var p) ? p : null;

    /// <summary>
    /// Records a passed probe beside the status, which the whole download and the search then overwrite. A driver stopped after
    /// the pass left the deposit <c>fetched</c> or <c>probing</c>, and the next one probed it again (PXD017505, 2026-12-24:
    /// three hours, with every file already here).
    /// </summary>
    private void KeepPass(string acc, Profile profile, JsonNode? by) => Record(acc, (ProbePassedKey, new JsonObject
    {
        ["profile"] = profile.Key, ["question_stamp"] = SearchQuestionStamp(acc),
        ["by"] = by?.DeepClone() ?? Environment.MachineName, ["utc"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
    }));

    /// <summary>
    /// Puts a deposit back as a pass (<see cref="ProbedByWorkerStatus"/>) when its kept probe still holds: the question names
    /// the profile and says the same of the deposit, and the probe's QC is here. This build's screens are then asked again, as
    /// for any pass that waits across a release (<see cref="ScreenWorkerPassAsync"/>). False when it is to be probed.
    /// </summary>
    private bool TakeKeptPass(string acc)
    {
        if (Entry(acc)?[ProbePassedKey] is not JsonObject kept) return false;
        string profile = kept["profile"]!.GetValue<string>();
        string? changed = !_q.Profiles.Contains(profile) || !_profiles.ContainsKey(profile) ? $"the question no longer names {profile}"
            : kept["question_stamp"]!.GetValue<string>() != SearchQuestionStamp(acc) ? "the question says something else of it now"
            : !Directory.Exists(Path.Combine(Run(acc), "02b_qc_probe")) ? "the probe's files are gone" : null;
        Log($"{acc} passed its probe on {kept["by"]} at {kept["utc"]} under {profile}: " + (changed is null ? "not probed again" : $"probed again, since {changed}"));
        if (changed is not null) return false;
        Record(acc, ("status", ProbedByWorkerStatus), ("profile", profile), ("probed_by", kept["by"]));
        return true;
    }

    /// <summary>
    /// A worker's pass gets this machine's duplicate screen, since the worker cannot see the searches here, and this build's
    /// chemistry screen. False when the deposit stops: a duplicate, a chemistry no profile here searches, or PRIDE
    /// unavailable (it stays a pass for the next look).
    /// </summary>
    /// <remarks>v0.4.45 (PXD025746, 2026-11-11): a pass waits for its whole fetch across a release. The worker passed it on
    /// 11-09 under v0.4.43, before iodoTMT parked (v0.4.44); with the duplicate screen alone it was fetched and searched as
    /// amine TMT on every lysine and N-terminus (18 PSMs of 44,828 MS2), and the failure turned the spectral library off for
    /// the rest of the driver (G46). Under the build that made the pass, this screen gives the pass's own answer again.</remarks>
    private async Task<bool> ScreenWorkerPassAsync(QueueEntry e, Profile passed, CancellationToken ct)
    {
        string acc = e.Accession;
        List<UsefulProteomicsDatabases.PrideArchiveFile> all, listing;
        try { all = await ListFilesAsync(acc, ct).ConfigureAwait(false); }
        catch (Exception ex) when (FetchStage.IsTransient(ex)) { Log($"{acc} size listing failed ({ex.Message}); retry next pass"); return false; }
        listing = all.Where(f => f.FileName.EndsWith(".raw", StringComparison.OrdinalIgnoreCase)).ToList();
        if (_q.ExceptionFor(acc) is { SelectsFiles: true } exception) listing = listing.Where(f => exception.Keeps(f.FileName)).ToList();
        Log($"{acc} probe passed on {Entry(acc)?["probed_by"]} under {Entry(acc)?["profile"]}: duplicate and chemistry screen here, then the whole fetch");
        if (ExcludedAsDuplicate(acc, listing, null)) return false;
        if (passed.Chemistry == "deposit")
        {
            DepositChemistry chem;
            try { chem = await ChemistryAsync(acc, all, listing.Select(f => f.FileName).ToList(), passed, ct).ConfigureAwait(false); }
            catch (Exception ex) when (Envelope.IsUnavailable(ex) || FetchStage.IsTransient(ex)) { Log($"{acc} chemistry: {Host(acc)} unavailable ({ex.Message}); retry next pass"); return false; }
            if (UnsearchableChemistry(chem) is { } wait)
            {
                Log($"{acc} SCREENED OUT ({wait}): the worker's pass (package {Entry(acc)?["probe_package_utc"]}) is not searched; chemistry {Describe(chem)}");
                Record(acc, ("status", wait), ("detail", Describe(chem)));
                if (DecisionsNeeded.Announce(_runRoot, acc, wait, Describe(chem)) is { } d)
                    Log($"{acc} DECISION NEEDED ({wait}): {d.Question} Listed in {DecisionsNeeded.FileName}.");
                return false;
            }
        }
        // v0.4.46 (G69, 2026-11-11): a pass made under v0.4.45 or before never met the isobaric design rule, and 71 TMT passes
        // waited here at the release. Without this they would be fetched whole and refused only by the search, raws kept: the
        // rule is the probe's, before the whole download, so it is asked here with the worker's probe QC.
        if (passed.QuantMethod == "reporter_ion" && WorkerProbeQc(acc) is { } probeQc
            && IsobaricDesignHold(acc, probeQc, listing.Select(f => f.FileName).ToList()) is { } noDesign)
        {
            Log($"{acc} SCREENED OUT ({IsobaricDesignStatus}): the worker's pass (package {Entry(acc)?["probe_package_utc"]}) is not fetched whole; {noDesign}");
            Record(acc, ("status", IsobaricDesignStatus), ("detail", noDesign), ("design_stamp", DesignStamp(acc)));
            return false;
        }
        return WorkerProbeQc(acc) is not { } diaQc || !ParkedForDiaLibrary(e, passed, diaQc);
    }

    /// <summary>The probe QC report a worker's package brought (<c>02b_qc_probe/qc_report.json</c>), or null when it has none
    /// or it cannot be read; then the search's own refusal stands behind the isobaric design rule.</summary>
    private JsonObject? WorkerProbeQc(string acc)
    {
        string f = Path.Combine(Run(acc), "02b_qc_probe", "qc_report.json");
        if (!File.Exists(f)) return null;
        try { return JsonNode.Parse(File.ReadAllText(f)) as JsonObject; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Log($"{acc} probe QC report not read ({ex.Message}); the isobaric design is checked by the search");
            return null;
        }
    }

    /// <summary>
    /// Takes in one probe package. It is checked, moved into the run root (its own files into <c>00_worker</c>), and the
    /// worker's record of the deposit and its decision rows are taken. A pass waits as <c>probed_by_worker</c> for the
    /// whole fetch and the search here; a park is recorded as the worker left it. A package that fails its check, or was
    /// probed under another build or another copy of the question than it was assigned under (<see cref="ProbedAsAssigned"/>),
    /// a profile the question here does not name or another database set, is set aside without its raw files and the deposit
    /// assigned again; after three refusals it is probed here.
    /// </summary>
    /// <param name="searcher">The search worker that probed it (decision 0157); null for the probe worker.</param>
    private void Adopt(string dir, WorkerShare? searcher = null)
    {
        string acc = Path.GetFileName(dir);
        var o = Entry(acc);
        string? s = o?["status"]?.GetValue<string>();
        if (searcher is null ? s != AssignedStatus : s != SearchProbeStatus || SearcherOf(o) != searcher.Name)
        {
            Log($"{acc} probe package from the worker not used: this machine has the deposit as {s ?? "unknown"}; package deleted");
            Directory.Delete(dir, recursive: true);
            return;
        }
        int attempt = o!["worker_attempt"]?.GetValue<int>() ?? 1;
        var (pkg, problems) = WorkerShare.Verify(dir);
        string? refusal = pkg is null ? $"it fails its check: {string.Join("; ", problems.Take(5))}{(problems.Count > 5 ? $"; +{problems.Count - 5} more" : "")}" : null;
        if (pkg is not null)
        {
            if (pkg.Attempt < attempt)
            {
                Log($"{acc} probe package of attempt {pkg.Attempt} is stale (attempt {attempt} is assigned); deleted");
                Directory.Delete(dir, recursive: true);
                return;
            }
            // Each of these is a worker not yet switched to what this driver runs. It stops between deposits once it sees
            // the change, so the deposit is assigned again rather than probed here at once.
            if (!ProbedAsAssigned(pkg, acc) && OtherRelease(pkg, "probed") is { } other) refusal = other;
            else if (pkg.Outcome == "passed" && (pkg.Profile is not { } key || !_q.Profiles.Contains(key) || !_profiles.ContainsKey(key)))
                refusal = $"it passed under {pkg.Profile ?? "no profile"}, which the question here does not name";
            else if (DatabaseSetMismatch(pkg) is { } db) refusal = db;
        }
        if (refusal is not null)
        {
            string aside = SetAsideName(dir, "rejected");
            Directory.Move(dir, aside);
            foreach (string raw in Directory.EnumerateFiles(aside, "*.raw", SearchOption.AllDirectories)) File.Delete(raw);
            // Refusals are counted, not attempts: a deposit taken back or assigned again for another reason is no nearer its last.
            int refusals = (o["probe_refusals"]?.GetValue<int>() ?? 0) + 1;
            if (refusals >= MaxWorkerAttempts)
            {
                Log($"{acc} PROBE PACKAGE REFUSED ({refusal}); set aside as {Path.GetFileName(aside)} without its raw files; the deposit is probed here");
                Record(acc, ("status", WorkerFallbackStatus), ("detail", $"probe package refused: {refusal}"));
            }
            else
            {
                Log($"{acc} PROBE PACKAGE REFUSED ({refusal}); set aside as {Path.GetFileName(aside)} without its raw files; assigned again (attempt {attempt + 1}; refused {refusals} of {MaxWorkerAttempts} times)");
                Record(acc, ("probe_refusals", refusals), ("worker_attempt", attempt + 1), ("assigned_utc", DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)));
            }
            return;
        }
        string target = Run(acc);
        if (Directory.Exists(target)) Directory.Move(target, SetAsideName(target, "before-worker"));
        WorkerShare.MoveTree(dir, target);
        string meta = Path.Combine(target, "00_worker");
        Directory.CreateDirectory(meta);
        foreach (string name in new[] { WorkerShare.ReadyName, WorkerShare.StateEntryName, WorkerShare.DecisionsName })
            if (File.Exists(Path.Combine(target, name))) File.Move(Path.Combine(target, name), Path.Combine(meta, name), overwrite: true);
        var fields = pkg!.Entry.Where(kv => !NotAdopted.Contains(kv.Key)).Select(kv => (kv.Key, kv.Value?.DeepClone())).ToList();
        fields.Add(("status", pkg.Outcome == "passed" ? ProbedByWorkerStatus : pkg.Outcome));
        fields.Add(("probed_by", pkg.Ready["machine"]?.DeepClone()));
        fields.Add(("probe_package_utc", pkg.Ready["written_utc"]?.DeepClone()));
        Record(acc, fields.ToArray());
        AnnounceFrom(pkg, acc);
        Log($"{acc} PROBE PACKAGE taken from {pkg.Ready["machine"]} (attempt {pkg.Attempt}): " + (pkg.Outcome == "passed"
            ? $"passed under {pkg.Profile}; fetched whole and searched here"
            : pkg.Outcome + (pkg.Entry["detail"]?.GetValue<string>() is { } det ? $": {det}" : "")));
    }

    /// <summary>A package's own decision rows, announced here.</summary>
    private void AnnounceFrom(WorkerShare.Package pkg, string acc)
    {
        foreach (string line in pkg.DecisionLines)
        {
            var c = line.Split('\t');
            if (c.Length < 5 || c[1] != acc) continue;
            if (DecisionsNeeded.Announce(_runRoot, acc, c[2], c[4]) is { } d)
                Log($"{acc} DECISION NEEDED ({c[2]}): {d.Question} Listed in {DecisionsNeeded.FileName}.");
        }
    }

    /// <summary>Why a package was made by a worker not yet switched to this driver's build or question, or null.</summary>
    private string? OtherRelease(WorkerShare.Package pkg, string done)
    {
        string self = Provenance.RunRecord.Versions()["pxreprise"];
        if (pkg.Pxreprise != self) return $"it was {done} by pxreprise {pkg.Pxreprise}, and this machine runs {self}";
        string? question = pkg.Ready["question_identity"]?.GetValue<string>();
        return _questionIdentity is not null && question != _questionIdentity
            ? $"it was {done} under another copy of the question ({(question is null ? "none named" : question[..Math.Min(12, question.Length)])}), "
              + $"not the one this driver loaded ({_questionIdentity[..Math.Min(12, _questionIdentity.Length)]})" : null;
    }

    /// <summary>Why a package's databases are not the release's set, or null when they are (or the release names none).</summary>
    private string? DatabaseSetMismatch(WorkerShare.Package pkg)
    {
        var current = _share!.ReadCurrent();
        if (current?.DatabaseSet is null) return null;
        string? want = _share.DatabaseSetIdentity(current), got = pkg.Ready["database_set_identity"]?.GetValue<string>();
        return got == want ? null
            : $"it was probed on {(pkg.Ready["database_set"]?.GetValue<string>() is { } set ? $"database set {set} ({got?[..12]})" : "an unnamed database set")}, not {current.DatabaseSet} ({want?[..12]})";
    }

    /// <summary><c>&lt;path&gt;.&lt;label&gt;-&lt;utc&gt;</c>, made unique.</summary>
    private static string SetAsideName(string path, string label)
    {
        string stamp = $"{path}.{label}-{DateTime.UtcNow:yyyyMMdd'T'HHmmss'Z'}", aside = stamp;
        for (int k = 2; Directory.Exists(aside) || File.Exists(aside); k++) aside = $"{stamp}-{k}";
        return aside;
    }

    // ------------------------------------------------------------------ v0.4.26: the probe worker

    private sealed record WorkerDoing(string Accession, string Stage, int Done = 0, int Of = 0);
    private volatile WorkerDoing? _doing;
    private readonly object _doingGate = new();

    /// <summary>
    /// The stage a worker's deposit is in and how many of its files that stage is through, for the heartbeat: a count that moves
    /// tells slow work from stuck work. Parallel downloads can report out of order, so a count never goes back. Nothing on the
    /// delivering machine, which writes no heartbeat.
    /// </summary>
    internal void NowDoing(string acc, string stage, int done = 0, int of = 0)
    {
        lock (_doingGate)
        {
            if (_doing is not { } now || now.Accession != acc || (now.Stage == stage && now.Of == of && done < now.Done)) return;
            _doing = new WorkerDoing(acc, stage, done, of);
        }
    }

    private int _workerGeneration;
    private bool _heartbeatFailed;

    /// <summary>Decision 0115: this machine searches whole the deposits the controller assigns it.</summary>
    private bool IsSearchWorker => _m.Worker is { Role: WorkerConfig.SearchRole };

    private string WorkerName => !IsSearchWorker ? "probe worker" : _share!.Name is { } name ? $"search worker {name}" : "search worker";

    /// <summary>
    /// A worker's driver. A probe worker probes the deposits the controller assigns, in its order, and hands each one back
    /// as a package (a pass with its probe files, or a park without them); it never fetches a whole deposit or searches. A
    /// search worker (decision 0115) fetches each assigned deposit whole and searches it, reading the controller's frozen
    /// library chains, and hands the search back; with nothing to search it is given a probe (decision 0157).
    /// Neither ingests or publishes. Both run only the release
    /// <c>control\current.toml</c> names, check their databases (and a search worker its library set) against that release's
    /// sets before anything else, and stop between deposits when the release changes, so a new version is taken up at once
    /// and never half-way through a deposit.
    /// </summary>
    private async Task WorkerAsync(CancellationToken ct)
    {
        var share = _share!;
        string self = Provenance.RunRecord.Versions()["pxreprise"];
        Log($"batch start: pid {Environment.ProcessId}, {WorkerName} for the controller behind {share.Root}; free {FreeGb():0} GB");
        Log($"  engine   pxreprise {self}");
        Log($"  question {_q.SourceFile} ({_q.Name}); profiles {string.Join(", ", _q.Profiles)}");
        string? refusal = null, dbIdentity = null, libraryIdentity = null;
        WorkerShare.Current? current = null;
        try
        {
            current = share.ReadCurrent();
            if (!string.Equals(Path.GetFullPath(_q.SourceFile), Path.GetFullPath(share.QuestionFile), StringComparison.OrdinalIgnoreCase))
                refusal = $"this batch runs {_q.SourceFile}; a {WorkerName} runs the controller's copy of the question, {share.QuestionFile}";
            else if (share.QuestionIdentity() is null || Sha256Sums.Check(share.QuestionDir).Problems.Count > 0)
                refusal = "the controller's copy of the question is missing or changing; start again in a minute";
            else if (current is null) refusal = "the share has no control\\current.toml yet: nothing to run";
            else if (current.Pxreprise != self)
                refusal = $"control\\current.toml (generation {current.Generation}) names pxreprise {current.Pxreprise}, but this build is {self}: "
                          + $"install {current.Software ?? current.Pxreprise} from the share's software folder";
            // Decision 0115: a whole search reads only checked inputs, so a search worker needs both sets named.
            else if (IsSearchWorker && (current.DatabaseSet is null || current.LibrarySet is null))
                refusal = $"control\\current.toml (generation {current.Generation}) names no {(current.DatabaseSet is null ? "database_set" : "library_set")}: "
                          + "a search worker searches only with the controller's checked databases and frozen library chains (worker release --database-set, --library-set)";
            else
            {
                if (current.DatabaseSet is { } set)
                    (dbIdentity, refusal) = CheckSet("database", set, share.DatabaseSets, _m.DatabaseDir);
                if (refusal is null && IsSearchWorker)
                    (libraryIdentity, refusal) = CheckSet("library", current.LibrarySet!, share.LibrarySets, _m.SpectralLibraryRoot);
            }
            // Decision 0115: a search the previous driver left under way is searched again (its output set aside), as here.
            if (refusal is null && IsSearchWorker)
                RecoverInterruptedSearches(share.ReadAssignments().Select(a => new QueueEntry(a.Accession, a.Title, a.Organism.ToLowerInvariant())));
        }
        catch (Exception ex) when (ex is IOException or UsageException or UnauthorizedAccessException or InvalidDataException)
        {
            refusal = $"the release does not read ({ex.Message})";
        }
        if (refusal is not null)
        {
            Log($"{WorkerName}: not starting: {refusal}");
            WriteWorkerHeartbeat($"not started: {refusal}");
            return;
        }
        _workerGeneration = current!.Generation;
        _questionIdentity = share.QuestionIdentity();
        RefreshLimits(now: true);
        Log($"  release  generation {current.Generation}; question copy {_questionIdentity![..12]}; limits the controller's: {LimitsText(Limits, ProbeMinutes)}");
        using var beat = new CancellationTokenSource();
        var heartbeat = Task.Run(() => HeartbeatLoopAsync(beat.Token), CancellationToken.None);
        string why = "cancelled";
        try { why = await WorkerLoopAsync(current, dbIdentity, libraryIdentity, ct).ConfigureAwait(false); }
        finally
        {
            beat.Cancel();
            await heartbeat.ConfigureAwait(false);
            _doing = null;
            WriteWorkerHeartbeat($"stopped: {why}");
        }
    }

    /// <summary>A worker's own copy of a set the release names, checked against the set's SHA256SUMS on the share: the set's
    /// identity, or why the worker does not start.</summary>
    private (string? Identity, string? Refusal) CheckSet(string what, string set, string sets, string copy)
    {
        string sums = Path.Combine(sets, set, Sha256Sums.FileName);
        var (n, bad) = Sha256Sums.Check(copy, sums);
        if (bad.Count > 0) return (null, $"{bad.Count} of {n} file(s) of {what} set {set} do not match in {copy}: {string.Join("; ", bad.Take(5))}");
        Log($"  {what} set {set}: all {n} file(s) in {copy} match its SHA256SUMS");
        return (Sha256Sums.Identity(sums), null);
    }

    /// <summary>The worker's loop; returns why it stopped.</summary>
    private async Task<string> WorkerLoopAsync(WorkerShare.Current current, string? dbIdentity, string? libraryIdentity, CancellationToken ct)
    {
        var share = _share!;
        var retryAfter = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        while (!ct.IsCancellationRequested)
        {
            if (File.Exists(StopFile) || File.Exists(share.StopFile))
            {
                Log($"STOP file present: the {WorkerName} finishes (no {(IsSearchWorker ? "search" : "probe")} under way)");
                return "STOP";
            }
            if (FreeGb() < _m.MinFreeGb)
            {
                var kept = Kept();
                Log($"free space {FreeGb():0} GB below {_m.MinFreeGb:0} GB floor: stopping"
                    + (kept.Count == 0 ? "" : $"; {kept.Sum(k => k.Gb):0.00} GB is kept for a person's decision ({string.Join(", ", kept.Select(k => k.Accession))}): `batch release` frees it"));
                return "disk floor";
            }
            List<WorkerShare.Assignment> rows;
            try
            {
                var now = share.ReadCurrent();
                if (now?.Generation != current.Generation)
                {
                    string to = now is null ? "none" : $"{now.Generation} (pxreprise {now.Pxreprise})";
                    Log($"control\\current.toml changed: generation {current.Generation} -> {to}: the {WorkerName} stops for the switch");
                    return $"release generation {current.Generation} -> {to}";
                }
                // The controller restarted on a changed question (an exception, a hold, a design): probe by the new one.
                if (share.QuestionIdentity() is { } q && q != _questionIdentity)
                {
                    Log($"the controller's question changed ({_questionIdentity![..12]} -> {q[..12]}): the {WorkerName} stops; start it again to work by the new one");
                    return "question changed: start again";
                }
                rows = share.ReadAssignments();
                ForgetReceived(rows);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or UsageException or InvalidDataException)
            {
                Log($"{WorkerName}: the share does not read ({ex.GetType().Name}: {ex.Message}); trying again in {WorkerPoll.TotalMinutes:0.#} min");
                if (!await WaitAsync(WorkerPoll, ct).ConfigureAwait(false)) return "STOP";
                continue;
            }
            var next = rows.FirstOrDefault(r => !HandedOff(r) && !(retryAfter.TryGetValue(r.Accession, out var t) && t > DateTime.UtcNow));
            if (next is null)
            {
                if (!await WaitAsync(WorkerPoll, ct).ConfigureAwait(false)) return ct.IsCancellationRequested ? "cancelled" : "STOP";
                continue;
            }
            if (IsSearchWorker && !next.Probe) await SearchAndHandOffAsync(next, current, dbIdentity, libraryIdentity, retryAfter, ct).ConfigureAwait(false);
            else await ProbeAndHandOffAsync(next, current, dbIdentity, retryAfter, ct).ConfigureAwait(false);
        }
        return "cancelled";
    }

    /// <summary>
    /// This very assignment was handed off. v0.4.27: told by its assignment time, which every new assignment and every
    /// re-assignment changes; an attempt number alone can repeat for a deposit assigned again later (a catch-up re-search
    /// of one the worker probed before).
    /// </summary>
    private bool HandedOff(WorkerShare.Assignment a) => Entry(a.Accession)?["handed_off_assigned_utc"]?.GetValue<string>() == a.AssignedUtc;

    /// <summary>
    /// One assignment: the probe (unless this attempt was already probed and only its hand-off failed), then the package.
    /// A probe PRIDE could not finish is tried again after <c>pass_wait_minutes</c>; it is not handed off. A search worker with
    /// nothing to search does the same (decision 0157), but its raw files stay off the network: this deposit's whole
    /// fetch, on whichever machine searches it, downloads them again.
    /// </summary>
    private async Task ProbeAndHandOffAsync(WorkerShare.Assignment a, WorkerShare.Current current, string? dbIdentity,
        Dictionary<string, DateTime> retryAfter, CancellationToken ct)
    {
        string acc = a.Accession;
        try
        {
            var o = Entry(acc);
            if (!(o?["probe_assigned_utc"]?.GetValue<string>() == a.AssignedUtc && o["probe_outcome"] is not null))
            {
                var e = WithQuestionSpecies(new QueueEntry(acc, a.Title, a.Organism.ToLowerInvariant()));
                _doing = new WorkerDoing(acc, "probing");
                Log($"{acc} PROBE for the controller (attempt {a.Attempt})");
                // An earlier whole search here left its result in the entry, which would travel back as this probe's.
                if (IsSearchWorker && o?["worker_assigned_utc"]?.GetValue<string>() != a.AssignedUtc) StartEntryAnew(acc, a.AssignedUtc);
                // A deposit assigned again (its earlier package refused) is probed into a fresh folder, deleted again once received.
                Record(acc, ("status", "probing"), ("title", e.Title), ("organism", e.Organism), ("worker_attempt", a.Attempt), ("local_deleted", false));
                var profile = await (ProbeForTest ?? ProbeAsync)(e, ct).ConfigureAwait(false);
                string status = Entry(acc)?["status"]?.GetValue<string>() ?? "probing";
                if (profile is null && status is "probing" or "probe_fetch_unavailable" or "fetch_paused_disk")
                {
                    Log($"{acc} probe not finished ({status}): tried again in {_m.PassWaitMinutes:0} min");
                    retryAfter[acc] = DateTime.UtcNow.AddMinutes(_m.PassWaitMinutes);
                    return;
                }
                Record(acc, ("probe_outcome", profile is not null ? "passed" : status), ("probe_attempt", a.Attempt), ("probe_assigned_utc", a.AssignedUtc));
            }
            string outcome = Entry(acc)!["probe_outcome"]!.GetValue<string>();
            // The probe of a retried deposit read files its failed search left here: they stay for the whole search (decision 0167).
            if (HandOff(a, PackageMeta(outcome, a, current, dbIdentity), withRaw: outcome == "passed" && !IsSearchWorker, retryAfter) && Entry(acc)![KeptKey] is null)
                DeleteProbeFiles(acc, "handed off");
        }
        finally { _doing = null; }
    }

    /// <summary>Forgets what this worker's state says of a deposit, but that it handed one off, for a new assignment.</summary>
    private void StartEntryAnew(string acc, string assignedUtc)
    {
        lock (_gate)
        {
            var st = State();
            var fresh = new JsonObject { ["handed_off_attempt"] = st["datasets"]![acc]?["handed_off_attempt"]?.DeepClone(), ["worker_assigned_utc"] = assignedUtc };
            if (st["datasets"]![acc]?[KeptKey] is { } kept) fresh[KeptKey] = kept.DeepClone();
            st["datasets"]![acc] = fresh;
            Save(st);
        }
    }

    /// <summary>What every package's READY.json says of the worker beside its files.</summary>
    private JsonObject PackageMeta(string outcome, WorkerShare.Assignment a, WorkerShare.Current current, string? dbIdentity) => new()
    {
        ["outcome"] = outcome, ["profile"] = Entry(a.Accession)!["profile"]?.GetValue<string>(), ["attempt"] = a.Attempt, ["machine"] = Environment.MachineName,
        ["pxreprise"] = Provenance.RunRecord.Versions()["pxreprise"], ["generation"] = current.Generation,
        ["database_set"] = current.DatabaseSet, ["database_set_identity"] = dbIdentity, ["question_identity"] = _questionIdentity,
    };

    /// <summary>Writes the assignment's package to the share and records it handed off. False when the copy failed: the
    /// deposit is handed off again after <c>pass_wait_minutes</c>, and nothing is probed or searched again.</summary>
    private bool HandOff(WorkerShare.Assignment a, JsonObject meta, bool withRaw, Dictionary<string, DateTime> retryAfter)
    {
        string acc = a.Accession, outcome = meta["outcome"]!.GetValue<string>();
        string? profile = meta["profile"]?.GetValue<string>();
        _doing = new WorkerDoing(acc, "handing off");
        string dest;
        try { dest = _share!.WritePackage(Run(acc), acc, Entry(acc)!, DecisionLinesFor(acc), meta, withRaw, a.Probe); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"{acc} HAND-OFF failed ({ex.GetType().Name}: {ex.Message}); tried again in {_m.PassWaitMinutes:0} min");
            retryAfter[acc] = DateTime.UtcNow.AddMinutes(_m.PassWaitMinutes);
            return false;
        }
        Record(acc, ("status", HandedOffStatus), ("handed_off_attempt", a.Attempt), ("handed_off_assigned_utc", a.AssignedUtc),
            ("handed_off_utc", DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)));
        Log($"{acc} HANDED OFF ({outcome}{(outcome is "passed" or "searched" ? $" under {profile}" : "")}) to {dest}");
        return true;
    }

    // ------------------------------------------------------------------ decision 0115: the search worker

    /// <summary>A search worker's state key for the enriched classes its assignment names (<see cref="LibraryRouteClasses"/>).</summary>
    internal const string RouteClassesKey = "library_route_classes";

    /// <summary>
    /// What an assignment's facts (<c>search\assignments\&lt;acc&gt;\facts.json</c>) carry beside its <c>profile</c>: the
    /// controller's state fields a deposit's search reads (<see cref="ProbeOffsets"/>, <see cref="ChemistryAsync"/>,
    /// <see cref="LibraryRouteClasses"/>). The search worker copies them into its own state entry, so it searches the deposit
    /// as the controller would. A key the facts lack is recorded as null.
    /// </summary>
    internal static readonly IReadOnlyList<string> SearchFactKeys =
        ["probe_precursor_offsets_ppm", Qc.ReagentProbe.AlkylationKey, "label_from_spectra", "hosting_repository", RouteClassesKey];

    /// <summary>A search worker's deposit taken from its assignment, before the fetch.</summary>
    internal const string AssignedForSearchStatus = "assigned_for_search";

    /// <summary>An assignment naming a profile this build or the question does not have: handed back unsearched.</summary>
    internal const string AssignmentRefusedStatus = "assignment_refused";

    /// <summary>A search worker's statuses that are no end: the deposit is taken up again later, never handed back so.</summary>
    private static readonly HashSet<string> UnfinishedSearchStatuses = new(StringComparer.Ordinal)
        { AssignedForSearchStatus, "fetch_unavailable", "fetch_paused_disk", "fetched", "searching", "search_interrupted" };

    /// <summary>
    /// One assignment of the search worker (decision 0115): its facts into the state entry, the whole deposit from PRIDE, the
    /// full QC and search the controller runs (<see cref="SearchDepositAsync"/>, reading the frozen library only), the
    /// cleanup and the prune, then the package, which never carries raw files. A search that already ended for this
    /// assignment (only its hand-off failed) is handed off again, not searched again. A fetch or search that PRIDE, the disk
    /// or a restart left unfinished is taken up again after <c>pass_wait_minutes</c>; any end, a failure included, is handed
    /// back with its logs.
    /// </summary>
    private async Task SearchAndHandOffAsync(WorkerShare.Assignment a, WorkerShare.Current current, string? dbIdentity, string? libraryIdentity,
        Dictionary<string, DateTime> retryAfter, CancellationToken ct)
    {
        string acc = a.Accession;
        try
        {
            var o = Entry(acc);
            if (!(o?["search_assigned_utc"]?.GetValue<string>() == a.AssignedUtc && o["search_outcome"] is not null))
            {
                if (o?["worker_assigned_utc"]?.GetValue<string>() != a.AssignedUtc)
                {
                    if (_share!.ReadAssignmentFacts(acc) is not { } facts)
                    {
                        Log($"{acc} assigned, but its facts are not on the share yet: tried again in {_m.PassWaitMinutes:0} min");
                        retryAfter[acc] = DateTime.UtcNow.AddMinutes(_m.PassWaitMinutes);
                        return;
                    }
                    var fields = new List<(string, JsonNode?)>
                    {
                        ("status", AssignedForSearchStatus), ("title", a.Title), ("organism", a.Organism.ToLowerInvariant()), ("profile", facts["profile"]),
                        ("worker_attempt", a.Attempt), ("worker_assigned_utc", a.AssignedUtc), ("local_deleted", false), (KeptKey, null), (InvestigationKey, null),
                    };
                    fields.AddRange(SearchFactKeys.Select(k => (k, facts[k])));
                    SetFailedSearchAside(acc);
                    Record(acc, fields.ToArray());
                }
                await FetchAndSearchAsync(a, ct).ConfigureAwait(false);
                string status = Entry(acc)!["status"]!.GetValue<string>();
                if (UnfinishedSearchStatuses.Contains(status))
                {
                    Log($"{acc} whole search not finished ({status}): tried again in {_m.PassWaitMinutes:0} min");
                    retryAfter[acc] = DateTime.UtcNow.AddMinutes(_m.PassWaitMinutes);
                    return;
                }
                Record(acc, ("search_outcome", status), ("search_attempt", a.Attempt), ("search_assigned_utc", a.AssignedUtc));
            }
            var meta = PackageMeta(Entry(acc)!["search_outcome"]!.GetValue<string>(), a, current, dbIdentity);
            meta["assigned_utc"] = a.AssignedUtc;
            meta["library_set"] = current.LibrarySet;
            meta["library_set_identity"] = libraryIdentity;
            HandOff(a, meta, withRaw: false, retryAfter);
        }
        finally { _doing = null; }
    }

    /// <summary>The whole fetch and the search of an assignment not yet at an end; one at an end already (a restart that
    /// settled it, say) is left as it is.</summary>
    private async Task FetchAndSearchAsync(WorkerShare.Assignment a, CancellationToken ct)
    {
        string acc = a.Accession;
        var entry = Entry(acc)!;
        if (!UnfinishedSearchStatuses.Contains(entry["status"]!.GetValue<string>())) return;
        string? key = entry["profile"]?.GetValue<string>();
        if (key is null || !_q.Profiles.Contains(key) || !_profiles.TryGetValue(key, out var profile))
        {
            string why = $"the assignment names profile '{key ?? "(none)"}', which {(key is not null && _profiles.ContainsKey(key) ? "the question does not name" : "this build does not have")}";
            Log($"{acc} NOT SEARCHED: {why}");
            Record(acc, ("status", AssignmentRefusedStatus), ("detail", why));
            return;
        }
        var e = WithQuestionSpecies(new QueueEntry(acc, a.Title, a.Organism.ToLowerInvariant()));
        _doing = new WorkerDoing(acc, "fetching");
        Log($"{acc} FETCH whole for the controller (attempt {a.Attempt}, {key})");
        // As on the controller: an interrupted search's finished calibrations stand in for their raws (v0.4.45).
        HarvestCalibrations(acc);
        if (!await (FetchWholeForTest ?? FetchWholeAsync)(e, profile, ct).ConfigureAwait(false)) return;
        _doing = new WorkerDoing(acc, "searching");
        await (SearchForTest ?? SearchAndDeliverAsync)(e, profile, ct).ConfigureAwait(false);
    }

    /// <summary>After a search worker's successful search: the cleanup and the prune the controller runs after delivery, so
    /// neither raws nor per-file tables cross the network. A failed search keeps everything for whoever looks.</summary>
    internal void TidyForHandOff(string acc, bool success)
    {
        if (!success) return;
        Cleanup(acc);
        Prune(acc);
    }

    /// <summary>The deposit's rows in this machine's decisions_needed.tsv, which travel with its package.</summary>
    private List<string> DecisionLinesFor(string acc)
    {
        string path = Path.Combine(_runRoot, DecisionsNeeded.FileName);
        return File.Exists(path)
            ? File.ReadAllText(path).ReplaceLineEndings("\n").Split('\n').Skip(1).Where(l => l.Split('\t') is { Length: > 2 } c && c[1] == acc).ToList()
            : new List<string>();
    }

    /// <summary>
    /// The worker's probe files go as soon as they are handed off (the maintainer, 2026-10-19: "make sure the other box deletes
    /// probe files"): PRIDE is the source, a pass carries them to the controller, and a park needs none.
    /// </summary>
    private void DeleteProbeFiles(string acc, string why)
    {
        string fetch = Path.Combine(Run(acc), "02_fetch");
        var targets = new[] { Path.Combine(fetch, "spectra"), Path.Combine(fetch, NotSelectedFolder) }.Where(Directory.Exists)
            .SelectMany(d => Directory.EnumerateFiles(d).Where(f => f.EndsWith(".raw", StringComparison.OrdinalIgnoreCase)
                                                                   || f.Contains(".raw.partial", StringComparison.OrdinalIgnoreCase)))
            .ToList();
        long bytes = 0;
        int n = 0;
        foreach (string f in targets)
        {
            try
            {
                long size = new FileInfo(f).Length;
                File.Delete(f);
                bytes += size;
                n++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log($"{acc} probe file not deleted ({why}): {Path.GetFileName(f)}: {ex.Message}"); }
        }
        Log($"{acc} PROBE FILES deleted ({why}): {n} file(s), {bytes / 1e9:0.00} GB");
        Record(acc, ("probe_files_deleted", n), ("probe_files_deleted_gb", Math.Round(bytes / 1e9, 2)));
    }

    /// <summary>A search worker's state key for a deposit whose folder waits for a person (decision 0167): since when, why, and how much.</summary>
    internal const string KeptKey = "kept";

    /// <summary>A failed search's output goes aside when the deposit is assigned here again, as <c>batch retry</c> does on the
    /// delivering machine: MetaMorpheus starts in an empty folder, and the failure stays readable.</summary>
    private void SetFailedSearchAside(string acc)
    {
        string d = Path.Combine(Run(acc), "04_search");
        if (!Directory.Exists(d)) return;
        string aside = SetAsideName(d, "failed");
        Directory.Move(d, aside);
        Log($"{acc} assigned again: the output of its last search here moved to {Path.GetFileName(aside)}");
    }

    /// <summary>
    /// A worker deletes what the controller has: the folder of a deposit whose probe, or whose successful search, was taken in
    /// (the package left the share), and of a probe the controller took back. Decision 0167: it keeps the folder of a whole search that
    /// ended any other way, or was taken back, until the controller releases it (the deposit was delivered, or a person ran
    /// <c>batch release</c>), and lists it in <c>kept.json</c>. One refused file of 228 once cost the other 227 (PXD023823,
    /// 2026-12-30: 63 GB, 1 h 45 min to fetch again). The state entry stays as the record.
    /// </summary>
    private void ForgetReceived(IReadOnlyList<WorkerShare.Assignment> rows)
    {
        var assigned = rows.Select(r => r.Accession).ToHashSet(StringComparer.Ordinal);
        var released = IsSearchWorker ? _share!.Released() : new Dictionary<(string, string), string>();
        foreach (var (acc, node) in State()["datasets"]!.AsObject())
        {
            if (node is not JsonObject o || o["local_deleted"]?.GetValue<bool>() == true || !Directory.Exists(Run(acc))) continue;
            string? why;
            if (o[KeptKey]?["utc"]?.GetValue<string>() is { } since)
                why = !assigned.Contains(acc) && released.TryGetValue((acc, since), out string? said) ? $"released: {said}" : null;
            else
            {
                bool handedOff = o["status"]?.GetValue<string>() == HandedOffStatus;
                why = handedOff && !Directory.Exists(Path.Combine(_share!.Deposits, acc)) ? "the controller has its package"
                    : !handedOff && !assigned.Contains(acc) ? "no longer assigned: the controller took it back" : null;
                if (why is not null && Keep(acc, o, handedOff)) continue;
            }
            if (why is null) continue;
            string d = Run(acc);
            if (!Path.GetFullPath(d).StartsWith(Path.GetFullPath(_runRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                long bytes = Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
                WorkerShare.DeleteTree(d);
                Log($"{acc} local folder deleted ({why}): {bytes / 1e9:0.00} GB");
                Record(acc, ("local_deleted", true), ("local_deleted_why", why), (KeptKey, null));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log($"{acc} local folder not deleted ({why}): {ex.Message}"); }
        }
        if (IsSearchWorker) _share!.WriteKept(Kept());
    }

    /// <summary>Keeps the folder of a whole search that did not end in a package the controller uses, when it holds what took hours. True when kept.</summary>
    private bool Keep(string acc, JsonObject o, bool handedOff)
    {
        string? Text(string key) => o[key]?.GetValue<string>();
        string? ended = Text("search_outcome") is { } outcome && Text("search_assigned_utc") == Text(handedOff ? "handed_off_assigned_utc" : "worker_assigned_utc") ? outcome : null;
        string? why = handedOff ? (ended is null or "searched" ? null : $"its whole search ended as {ended}")
            : ended is not null || UnfinishedSearchStatuses.Contains(Text("status") ?? "") ? $"the controller took it back while it was {ended ?? Text("status")}" : null;
        if (!IsSearchWorker || why is null) return false;
        var held = Investigation.HeldIn(Run(acc));
        if (held.Files == 0 && ended != "searched") return false;
        Record(acc, (KeptKey, new JsonObject
        {
            ["utc"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture), ["why"] = why, ["files"] = held.Files, ["gb"] = held.Gb,
        }));
        Log($"{acc} local folder KEPT ({why}): {held}. It goes when the deposit is delivered, or a person runs `batch release`");
        return true;
    }

    /// <summary>The folders this search worker keeps, as its share lists them.</summary>
    private List<WorkerShare.KeptFolder> Kept() => State()["datasets"]!.AsObject()
        .Where(kv => kv.Value?[KeptKey] is JsonObject && Directory.Exists(Run(kv.Key)))
        .Select(kv => (Acc: kv.Key, K: kv.Value![KeptKey]!))
        .Select(x => new WorkerShare.KeptFolder(x.Acc, x.K["utc"]!.GetValue<string>(), x.K["why"]!.GetValue<string>(), x.K["files"]!.GetValue<int>(), x.K["gb"]!.GetValue<double>(),
            Environment.MachineName, Run(x.Acc))).ToList();

    /// <summary>The failures still standing, each with its investigation (<c>batch status</c>).</summary>
    public static IReadOnlyDictionary<string, JsonNode> ToInvestigate(JsonObject datasets) => datasets
        .Where(kv => kv.Value?[InvestigationKey]?["status"]?.GetValue<string>() is { } about && about == StatusOf(kv.Value))
        .ToDictionary(kv => kv.Key, kv => kv.Value![InvestigationKey]!);

    /// <summary>
    /// <c>batch release</c> (decision 0167): a person lets a search worker delete the files it kept of a deposit. It may run beside a
    /// driver: it writes only to the share, and the worker deletes at its next look between deposits.
    /// </summary>
    public static object ReleaseKept(string shareRoot, string stateDir, string acc, string reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new UsageException("--reason must say what was decided about the deposit");
        var found = WorkerShare.SearchersSeen(shareRoot).SelectMany(s => s.ReadKept().Where(k => k.Accession == acc).Select(k => (Share: s, Kept: k))).ToList();
        if (found.Count == 0) throw new UsageException($"no search worker on {shareRoot} lists files kept for {acc} (batch status --machine shows what is kept)");
        foreach (var (share, kept) in found) share.Release(kept, $"{Environment.UserName}: {reason}");
        File.AppendAllText(Path.Combine(stateDir, "batch.log"), $"{DateTime.UtcNow:yyyy-MM-dd'T'HH:mm:ss'+00:00'}  {acc} kept files RELEASED by {Environment.UserName} on "
            + $"{string.Join(", ", found.Select(f => f.Kept.Machine))}: {reason}\n");
        return new { accession = acc, released = found.Select(f => f.Kept).ToList() };
    }

    private async Task HeartbeatLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            WriteWorkerHeartbeat(null);
            try { await Task.Delay(HeartbeatEvery, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>The worker's heartbeat on the share: who, which release, what it is doing, and its free space.</summary>
    private void WriteWorkerHeartbeat(string? state)
    {
        var doing = _doing;
        var o = new JsonObject
        {
            ["machine"] = Environment.MachineName,
            ["pid"] = Environment.ProcessId,
            ["pxreprise"] = Provenance.RunRecord.Versions()["pxreprise"],
            ["generation"] = _workerGeneration,
            ["state"] = state ?? (doing is null ? "waiting for assignments" : "working"),
            ["accession"] = doing?.Accession,
            ["stage"] = doing?.Stage,
            ["files_done"] = doing is { Of: > 0 } ? doing.Done : null,
            ["files"] = doing is { Of: > 0 } ? doing.Of : null,
            ["free_gb"] = Math.Round(FreeGb(), 1),
            ["handed_off"] = State()["datasets"]!.AsObject().Count(kv => kv.Value?["handed_off_attempt"] is not null),
        };
        try
        {
            _share!.WriteHeartbeat(o);
            if (_heartbeatFailed) Log("heartbeat written to the share again");
            _heartbeatFailed = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!_heartbeatFailed) Log($"heartbeat not written to the share ({ex.Message}); the controller probes for itself after its quiet_hours");
            _heartbeatFailed = true;
        }
    }

    public static IReadOnlyList<QueueEntry> LoadQueue(string path) =>
        JsonNode.Parse(File.ReadAllText(path))!.AsArray().Select(x => new QueueEntry(
            x!["accession"]!.GetValue<string>(), x["title"]?.GetValue<string>() ?? "",
            (x["organism"]?.GetValue<string>() ?? "human").ToLowerInvariant())).ToList();
}
