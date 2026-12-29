using System.Text.Json.Nodes;
using PXReprise.Batch;
using PXReprise.Config;
using PXReprise.Fetch;
using UsefulProteomicsDatabases;

namespace PXReprise.Tests;

/// <summary>
/// Decision 0115: the controller leaves deposits that passed their probe to a search worker, up to <c>search_window</c> at
/// once, and takes one back when the worker goes quiet or its time runs out. No walk here touches a deposit the worker has.
/// </summary>
public class SearchAssignmentTests
{
    private static readonly IReadOnlyDictionary<string, Profile> Profiles = ProfileLoader.LoadDirectory(TestSupport.ProfilesDir);
    private static readonly Profile Dda = Profiles["label-free-dda@1"];
    private static string Self => PXReprise.Provenance.RunRecord.Versions()["pxreprise"];
    private const string Question = TestSupport.MinimalQuestion + "\n[batch]\nrun_root = \"runs\"\nstate_dir = \"state\"\nqueue = \"queue.json\"\n";

    private sealed class Files : IPrideFiles
    {
        public Task<List<PrideArchiveFile>> ListFilesAsync(string a, CancellationToken ct) => Task.FromResult(new List<PrideArchiveFile>
        {
            new() { FileName = "r1.raw", FileSizeBytes = 9 }, new() { FileName = "r2.raw", FileSizeBytes = 11 }, new() { FileName = "sdrf.tsv", FileSizeBytes = 1 },
        });
        public Task<List<string>> ListFtpNamesAsync(string a, CancellationToken ct) => Task.FromResult(new List<string> { "r1.raw", "r2.raw" });
        public Task<string> DownloadAsync(PrideArchiveFile f, string dir, CancellationToken ct) => throw new InvalidOperationException("no downloads in this test");
    }

    /// <summary>A controller whose batch runs in <c>Dir</c>, the search worker's side of its share, and what it did.</summary>
    private sealed record Batch(BatchRunner Runner, string Dir, WorkerShare Share, List<string> Did)
    {
        public string Log => File.ReadAllText(Path.Combine(Dir, "state", "batch.log"));
        public JsonNode Entry(string acc) => Runner.State()["datasets"]![acc]!;
        public void Stop() => File.WriteAllText(Path.Combine(Dir, "state", "STOP"), "test");
        public void Note(string what) { lock (Did) Did.Add(what); }
        public bool Has(string what) { lock (Did) return Did.Contains(what); }
        public Task Run(CancellationToken ct, params string[] accessions) => Runner.RunAsync(accessions.Select(a => new QueueEntry(a, "t", "human")).ToArray(), ct);
    }

    /// <summary>The gap keeps every probe here, so only whole searches can leave. <paramref name="workers"/> replaces the
    /// <c>[workers]</c> table; the release on the share is this build's unless told otherwise.</summary>
    private static Batch Controller(int window = 1, bool alive = true, string? release = null, string? workers = null, string question = "", string names = "", string profiles = "")
    {
        string dir = TestSupport.TempDir(), root = Path.Combine(dir, "share");
        var share = new WorkerShare(root, WorkerConfig.SearchRole);
        Directory.CreateDirectory(share.Control);
        File.WriteAllText(share.CurrentFile, $"generation = 1\npxreprise = \"{release ?? Self}\"\n");
        if (alive) share.WriteHeartbeat(new JsonObject { ["state"] = "waiting for assignments" });
        var machine = Machine.Load(TestSupport.WriteFile(dir, "machine.toml", $"work_root = '{dir}'\nmin_free_gb = 0\n[metamorpheus]\n\"1.1.11\" = 'C:/nowhere/CMD.exe'\n"
            + (workers ?? $"[workers]\nshare = '{root}'\ngap = 99\nsearch_window = {window}\n{names}")));
        var runner = new BatchRunner(QuestionLoader.Load(TestSupport.WriteFile(dir, "question.toml", (profiles == "" ? Question : Question.Replace("\"label-free-dda@1\"", profiles)) + question)), Profiles, machine, new Files(), new FakeSearch(), "2026-12-15")
        {
            WorkerPoll = TimeSpan.FromMilliseconds(50),
        };
        var b = new Batch(runner, dir, share, new List<string>());
        runner.ProbeForTest = (e, ct) => { b.Note($"probe {e.Accession}"); return Task.FromResult<Profile?>(Dda); };
        runner.FetchWholeForTest = (e, p, ct) => { b.Note($"fetch {e.Accession}"); runner.Record(e.Accession, ("status", "fetched")); return Task.FromResult(true); };
        runner.SearchForTest = (e, p, ct) => { b.Note($"search {e.Accession}"); runner.Record(e.Accession, ("status", "skipped_test")); return Task.CompletedTask; };
        return b;
    }

    /// <summary>A deposit left to the search worker by an earlier driver.</summary>
    private static void Assigned(Batch b, string acc, DateTime? utc = null) => b.Runner.Record(acc, ("status", BatchRunner.SearchAssignedStatus), ("title", "t"),
        ("organism", "human"), ("profile", Dda.Key), ("worker_attempt", 1), ("assigned_utc", (utc ?? DateTime.UtcNow).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'")),
        ("search_worker_raws", new JsonObject { [$"{acc}.raw"] = 9 }));

    private static async Task Until(Func<bool> condition, CancellationToken ct)
    {
        // A file read while the other side replaces it is refused on Windows: not yet.
        bool Met() { try { return condition(); } catch (IOException) { return false; } }
        while (!Met())
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(20, ct);
        }
    }

    private const string TwoNames = "search_workers = ['labadmin', 'beefyboy']\n";

    /// <summary>A named search worker's side of the share, alive.</summary>
    private static WorkerShare Alive(Batch b, string name)
    {
        var share = new WorkerShare(b.Share.Root, WorkerConfig.SearchRole, name);
        share.WriteHeartbeat(new JsonObject { ["state"] = "waiting for assignments" });
        return share;
    }

    private static string[] Of(WorkerShare share) => share.ReadAssignments().Select(a => a.Accession).ToArray();

    private static CancellationTokenSource Limit() => new(TimeSpan.FromSeconds(30));

    /// <summary>A finished search keeps its slot until the next one needs it, and must not hold back its species.</summary>
    [Test]
    public void AFinishedSearchNoLongerHoldsItsSpecies()
    {
        var under = new TaskCompletionSource();
        Assert.That(BatchRunner.SpeciesBeingSearched([(Task.CompletedTask, "mouse"), (under.Task, "Human")]), Is.EqualTo(new[] { "Human" }));
    }

    [Test]
    public async Task APassIsLeftToTheSearchWorkerWithItsFactsAndNoWalkHereTakesIt()
    {
        var b = Controller(window: 2);
        // The second deposit stays here (its time ran out there once), so a search runs here while the first is away.
        b.Runner.Record("PXD000902", (BatchRunner.SearchHereKey, "its assignment is older than 72 h"));
        b.Runner.ProbeForTest = (e, ct) =>
        {
            b.Note($"probe {e.Accession}");
            b.Runner.Record(e.Accession, ("probe_precursor_offsets_ppm", new JsonObject { ["r1"] = 4.2 }), ("enrichment_measured", "phospho"));
            if (e.Accession == "PXD000903") b.Stop();   // STOP while the third is probed, with room left in the window
            return Task.FromResult<Profile?>(Dda);
        };
        b.Runner.SearchForTest = async (e, p, ct) => { b.Note($"search {e.Accession}"); await Until(() => b.Has("fetch PXD000903"), ct); };
        using var cts = Limit();

        await b.Run(cts.Token, "PXD000901", "PXD000902", "PXD000903");

        var facts = b.Share.ReadAssignmentFacts("PXD000901")!;
        var row = b.Share.ReadAssignments().Single();
        Assert.Multiple(() =>
        {
            Assert.That(b.Did, Is.EqualTo(new[] { "probe PXD000901", "probe PXD000902", "fetch PXD000902", "probe PXD000903", "fetch PXD000903", "search PXD000902" })
                .Or.EqualTo(new[] { "probe PXD000901", "probe PXD000902", "fetch PXD000902", "search PXD000902", "probe PXD000903", "fetch PXD000903" })
                .Or.EqualTo(new[] { "probe PXD000901", "probe PXD000902", "fetch PXD000902", "probe PXD000903", "search PXD000902", "fetch PXD000903" }),
                "the first is probed once and never fetched, searched or downloaded ahead here; under STOP the third is not left to the worker");
            Assert.That((row.Accession, row.Organism, row.Attempt, row.AssignedUtc), Is.EqualTo(("PXD000901", "human", 1,
                b.Entry("PXD000901")["assigned_utc"]!.GetValue<string>())));
            Assert.That(facts.Select(f => f.Key), Is.EquivalentTo(BatchRunner.SearchFactKeys.Append("profile")), "every fact the worker's search reads, a missing one said to be null");
            Assert.That(facts["profile"]!.GetValue<string>(), Is.EqualTo("label-free-dda@1"));
            Assert.That(facts["probe_precursor_offsets_ppm"]!["r1"]!.GetValue<double>(), Is.EqualTo(4.2));
            Assert.That(facts["label_from_spectra"], Is.Null);
            Assert.That(facts[BatchRunner.RouteClassesKey]!.AsArray().Select(c => c!.GetValue<string>()), Is.Not.Empty, "the enriched classes are worked out here");
            Assert.That(b.Entry("PXD000901")["search_worker_raws"]!.ToJsonString(), Is.EqualTo("{\"r1.raw\":9,\"r2.raw\":11}"));
            Assert.That(new[] { BatchRunner.SearchBuildKey, BatchRunner.SearchQuestionKey, BatchRunner.SearchQuestionStampKey }.Select(k => b.Entry("PXD000901")[k]!.GetValue<string>()),
                Is.EqualTo(new[] { Self, b.Share.QuestionIdentity(), b.Runner.SearchQuestionStamp("PXD000901") }), "what it was assigned under, for the driver that takes its search in");
            Assert.That(b.Log, Does.Contain("up to 2 whole search(es) at a time are left to the search worker").And.Contain("the search worker is alive")
                .And.Contain("PXD000901 ASSIGNED to the search worker (attempt 1, label-free-dda@1)").And.Not.Contain("PXD000903 ASSIGNED"));
        });
    }

    // A pass of the probe worker's goes on to the search worker as one probed here does; the attempt goes on from the probe's.
    [Test]
    public async Task TheProbeWorkersPassGoesToTheSearchWorkerAsTheQuestionSelectsIt()
    {
        const string acc = "PXD000905";
        var b = Controller(question: $"[exceptions.{acc}]\nreason = \"rat, and the first run only\"\nspecies = \"rat\"\ninclude_files = \"^r1\"\n");
        b.Share.WriteHeartbeat(new JsonObject());   // a heartbeat with no state is a heartbeat
        b.Runner.Record(acc, ("status", BatchRunner.ProbedByWorkerStatus), ("probed_by", "WORKER"), ("worker_attempt", 1), ("profile", Dda.Key), ("title", "t"), ("organism", "human"));
        // Something holds assigned.tsv at the assignment: the row is written at the next look.
        Directory.CreateDirectory(b.Share.AssignmentsFile);
        using var cts = Limit();
        var run = b.Run(cts.Token, acc);
        await Until(() => b.Log.Contains("whole-search assignments not written"), cts.Token);
        Directory.Delete(b.Share.AssignmentsFile);
        await Until(() => b.Share.ReadAssignments().Count == 1, cts.Token);
        b.Stop();
        await run;
        var row = b.Share.ReadAssignments().Single();
        Assert.Multiple(() =>
        {
            Assert.That(b.Did, Is.Empty, "nothing is probed, fetched or searched here");
            Assert.That((row.Organism, row.Attempt), Is.EqualTo(("human", 2)), "the worker applies the question's species itself");
            Assert.That(b.Entry(acc)["organism"]!.GetValue<string>(), Is.EqualTo("rat"));
            Assert.That(b.Entry(acc)["probed_by"]!.GetValue<string>(), Is.EqualTo("WORKER"));
            Assert.That(b.Entry(acc)["search_worker_raws"]!.ToJsonString(), Is.EqualTo("{\"r1.raw\":9}"), "only the files the question selects");
        });
    }

    // Settled does not settle an assigned deposit, so each way the driver takes a deposit up is asked on its own.
    [Test]
    public void NoPickHereTakesADepositTheSearchWorkerHas()
    {
        var b = Controller();
        const string acc = "PXD000911";
        Assigned(b, acc);
        b.Runner.Record(acc, ("n_listed", 1));
        string spectra = Path.Combine(b.Dir, "runs", acc, "02_fetch", "spectra");
        Directory.CreateDirectory(spectra);
        TestSupport.WriteFile(spectra, "r1.raw", "every listed raw file is here");
        var queue = new[] { new QueueEntry(acc, "t", "human") };
        var none = new HashSet<string>();
        b.Runner.RecoverInterruptedSearches(queue);
        Assert.Multiple(() =>
        {
            Assert.That(b.Runner.DownloadedFirst(queue, none, none), Is.Null);
            Assert.That(b.Runner.RequestedFirst(queue, none, none), Is.Null);
            Assert.That(b.Runner.WorkerPassFirst(queue, none, none), Is.Null);
            Assert.That(b.Runner.CatchUpCandidate(queue, none, none), Is.Null);
            Assert.That(b.Runner.UpcomingProbes(queue, none), Is.Empty, "nor is the probe worker asked to probe it");
            Assert.That(b.Runner.Retriable(acc), Is.False);
            Assert.That(b.Entry(acc)["status"]!.GetValue<string>(), Is.EqualTo(BatchRunner.SearchAssignedStatus), "nor is it recovered as a search cut off here");
        });
    }

    [Test]
    public async Task ADepositIsTakenBackWhenTheWorkerGoesQuietAndSearchedHereWithNoSecondProbe()
    {
        var b = Controller();
        using var cts = Limit();
        var run = b.Run(cts.Token, "PXD000921");
        await Until(() => b.Share.ReadAssignments().Count == 1 && b.Log.Contains("waiting on the search worker for 1 deposit(s) (PXD000921)"), cts.Token);
        b.Share.WriteHeartbeat(new JsonObject { ["state"] = "stopped: STOP" });
        await run;
        Assert.Multiple(() =>
        {
            Assert.That(b.Did, Is.EqualTo(new[] { "probe PXD000921", "fetch PXD000921", "search PXD000921" }));
            Assert.That(b.Share.ReadAssignments(), Is.Empty, "the worker must not take it up again");
            Assert.That(b.Entry("PXD000921")[BatchRunner.SearchHereKey], Is.Null, "a quiet worker may be given it again");
            Assert.That(b.Log, Does.Contain("PXD000921 taken back from the search worker (the search worker is quiet)")
                .And.Contain("PXD000921 taken next: it passed its probe here").And.Contain("every full search runs here until it is back"));
        });
    }

    [Test]
    public async Task AnAssignmentOlderThanItsLimitIsTakenBackAndNotGivenAgain()
    {
        var b = Controller(window: 2);
        Assigned(b, "PXD000931", DateTime.UtcNow.AddHours(-73));
        Assigned(b, "PXD000932", DateTime.UtcNow.AddHours(-71));
        using var cts = Limit();
        var run = b.Run(cts.Token, "PXD000931", "PXD000932");
        await Until(() => b.Has("search PXD000931"), cts.Token);
        b.Stop();
        await run;
        Assert.Multiple(() =>
        {
            Assert.That(b.Did, Is.EqualTo(new[] { "fetch PXD000931", "search PXD000931" }), "the worker keeps the one still in time");
            Assert.That(b.Share.ReadAssignments().Select(a => a.Accession), Is.EqualTo(new[] { "PXD000932" }));
            Assert.That(b.Entry("PXD000931")[BatchRunner.SearchHereKey]!.GetValue<string>(), Does.Contain("older than 72 h"));
        });
    }

    // search_window = 0, or no [workers] at all, after a driver that did assign: nothing may stay stranded.
    [TestCase("[workers]\nshare = '{0}'\ngap = 99\n")]
    [TestCase("")]
    public async Task TurnedOffWhatWasAssignedComesBackAndNothingMoreIsAssigned(string workers)
    {
        string elsewhere = Path.Combine(TestSupport.TempDir(), "share");
        var b = Controller(workers: string.Format(workers, elsewhere));
        Assigned(b, "PXD000941");
        using var cts = Limit();
        await b.Run(cts.Token, "PXD000941", "PXD000942");
        Assert.Multiple(() =>
        {
            Assert.That(b.Did, Does.Contain("search PXD000941").And.Contain("search PXD000942").And.Not.Contain("probe PXD000941"));
            Assert.That(b.Log, Does.Contain("PXD000941 taken back from the search worker (this machine's file assigns no whole searches)").And.Not.Contain("ASSIGNED"));
        });
    }

    [Test]
    public async Task WithNoSearchWindowTheDriverWritesNothingForASearchWorker()
    {
        var b = Controller(window: 0);
        using var cts = Limit();
        await b.Run(cts.Token, "PXD000951");
        Assert.That(b.Did, Is.EqualTo(new[] { "probe PXD000951", "fetch PXD000951", "search PXD000951" }));
        Assert.That(Directory.Exists(b.Share.SearchDir), Is.False);
        Assert.That(b.Log, Does.Contain("every full search runs here").And.Not.Contain("search worker"));
    }

    [TestCase("dia", "")]
    [TestCase("downloaded", "")]
    [TestCase("quiet", "")]
    [TestCase("release", "the share's release or question is not this driver's")]
    [TestCase("no release", "the share's release or question is not this driver's")]
    [TestCase("question", "the share's release or question is not this driver's")]
    [TestCase("unreadable", "PXD000961 not left to the search worker (ConfigException")]
    public async Task APassTheSearchWorkerCannotTakeIsSearchedHere(string why, string logged)
    {
        var b = Controller(alive: why != "quiet", release: why == "release" ? "0.0.1+another" : null);
        if (why == "no release") File.Delete(b.Share.CurrentFile);
        // Published by this driver at its start, then by another before the probe ended.
        if (why == "question") b.Runner.ProbeForTest = (e, ct) =>
        {
            File.AppendAllText(Path.Combine(b.Share.QuestionDir, Sha256Sums.FileName), $"{new string('0', 64)}  designs/new.tsv\n");
            return Task.FromResult<Profile?>(Dda);
        };
        if (why == "unreadable") File.WriteAllText(b.Share.CurrentFile, "generation = 1\n");
        if (why == "dia") b.Runner.ProbeForTest = (e, ct) => Task.FromResult<Profile?>(Profiles["dia@1"]);
        if (why == "downloaded")
        {
            // The probe read r1; r2 came with an earlier whole fetch.
            string run = Path.Combine(b.Dir, "runs", "PXD000961"), spectra = Path.Combine(run, "02_fetch", "spectra");
            Directory.CreateDirectory(spectra);
            Directory.CreateDirectory(Path.Combine(run, "02b_qc_probe"));
            TestSupport.WriteFile(spectra, "r1.raw", "raw");
            TestSupport.WriteFile(spectra, "r2.raw", "raw");
            TestSupport.WriteFile(Path.Combine(run, "02b_qc_probe"), "qc_report.json", "{\"r1.raw\": {}}");
        }
        using var cts = Limit();
        await b.Run(cts.Token, "PXD000961");
        Assert.That(b.Did, Does.Contain("fetch PXD000961").And.Contain("search PXD000961"));
        Assert.That(b.Share.ReadAssignments(), Is.Empty);
        Assert.That(b.Log, Does.Not.Contain("ASSIGNED").And.Contain(logged));
    }

    [Test]
    public async Task EachOfTwoSearchWorkersIsFilledToTheWindowTheOneWithMoreRoomFirst()
    {
        var b = Controller(window: 2, names: TwoNames);
        // No look at the workers while a probe here is under way: on a slow machine it gave the idle ones probes (decision 0157).
        b.Runner.WorkerPoll = TimeSpan.FromSeconds(3);
        var lab = Alive(b, "labadmin");
        var beefy = Alive(b, "beefyboy");
        using var cts = Limit();
        var run = b.Run(cts.Token, "PXD000991", "PXD000992", "PXD000993", "PXD000994", "PXD000995");
        await Until(() => b.Has("search PXD000995") && b.Log.Contains("waiting on the search worker beefyboy for 2 deposit(s) (PXD000992, PXD000994)"), cts.Token);
        b.Stop();
        await run;
        Assert.Multiple(() =>
        {
            Assert.That(Of(lab), Is.EqualTo(new[] { "PXD000991", "PXD000993" }), "the first named takes the first when both have room");
            Assert.That(Of(beefy), Is.EqualTo(new[] { "PXD000992", "PXD000994" }));
            Assert.That(b.Did.Where(d => !d.StartsWith("probe")), Is.EqualTo(new[] { "fetch PXD000995", "search PXD000995" }), "both are full, so the fifth runs here");
            Assert.That(b.Entry("PXD000992")["search_worker"]!.GetValue<string>(), Is.EqualTo("beefyboy"));
            Assert.That((beefy.ReadAssignmentFacts("PXD000992"), lab.ReadAssignmentFacts("PXD000992")), Is.Not.EqualTo(((JsonObject?)null, (JsonObject?)null)));
            Assert.That(lab.ReadAssignmentFacts("PXD000992"), Is.Null, "each worker finds only its own facts");
            Assert.That(File.Exists(b.Share.AssignmentsFile), Is.False, "no list for a worker with no name");
            Assert.That(b.Log, Does.Contain("left to each of the search workers labadmin, beefyboy").And.Contain("the search worker labadmin is alive")
                .And.Contain("PXD000992 ASSIGNED to the search worker beefyboy (attempt 1"));
        });
    }

    private static void Passed(Batch b, string acc) => b.Runner.Record(acc, ("status", BatchRunner.ProbedByWorkerStatus), ("probed_by", "WORKER"),
        ("profile", Dda.Key), ("title", "t"), ("organism", "human"));

    // 2026-12-23: 79 deposits a person had asked for were each to be probed here before any of the four that had passed already.
    [Test]
    public async Task APassIsLeftToASearchWorkerBeforeADepositAPersonAskedForIsProbed()
    {
        var b = Controller();
        b.Runner.Record("PXD000901", ("status", "requeued_user"), ("title", "t"), ("organism", "human"));
        Passed(b, "PXD000902");
        b.Runner.ProbeForTest = (e, ct) =>
        {
            b.Note($"probe {e.Accession} with {string.Join(",", Of(b.Share))} left");
            return Task.FromResult<Profile?>(Dda);
        };
        using var cts = Limit();
        var run = b.Run(cts.Token, "PXD000901", "PXD000902");
        await Until(() => b.Has("search PXD000901"), cts.Token);
        b.Stop();
        await run;
        Assert.That(b.Did, Is.EqualTo(new[] { "probe PXD000901 with PXD000902 left", "fetch PXD000901", "search PXD000901" }), "the window is full, so the one asked for runs here");
        Assert.That(Of(b.Share), Is.EqualTo(new[] { "PXD000902" }));
    }

    // One search slot is taken and the next deposit waits for it, fetched: hours, in a real batch.
    [Test]
    public async Task TheSearchWorkersAreStockedWhileADepositHereWaitsForASlot()
    {
        var b = Controller(window: 3, profiles: "\"label-free-dda@1\", \"dia@1\"");
        foreach (string acc in new[] { "PXD000901", "PXD000902" }) b.Runner.Record(acc, (BatchRunner.SearchHereKey, "its assignment is older than 72 h"));
        var release = new TaskCompletionSource();
        b.Runner.ProbeForTest = (e, ct) =>
        {
            b.Note($"probe {e.Accession}");
            // Asked for only now, so that the two searched here are taken first. The third is DIA, which no search worker takes.
            if (e.Accession == "PXD000902") b.Runner.Record("PXD000905", ("status", "requeued_user"), ("title", "t"), ("organism", "human"));
            return Task.FromResult<Profile?>(e.Accession == "PXD000903" ? Profiles["dia@1"] : Dda);
        };
        b.Runner.SearchForTest = async (e, p, ct) =>
        {
            b.Note($"search {e.Accession}");
            if (e.Accession == "PXD000901") await release.Task.WaitAsync(ct);
            b.Runner.Record(e.Accession, ("status", "skipped_test"));
        };
        using var cts = Limit();
        var run = b.Run(cts.Token, "PXD000901", "PXD000902", "PXD000903", "PXD000904", "PXD000905");
        await Until(() => Of(b.Share).Contains("PXD000904"), cts.Token);
        string whileWaiting = string.Join("; ", b.Did);
        string dia = b.Entry("PXD000903")["status"]!.GetValue<string>();
        // Every deposit here lists the same files: without this the duplicate screen takes one for another.
        void OtherFiles(string acc) => b.Runner.Record(acc, ("search_worker_raws", new JsonObject { [$"{acc}.raw"] = 5 }));
        OtherFiles("PXD000904");
        OtherFiles("PXD000905");
        Passed(b, "PXD000906");   // the probe worker's, later: the next look finds it
        await Until(() => Of(b.Share).Contains("PXD000906"), cts.Token);
        OtherFiles("PXD000906");
        bool stillWaiting = !b.Has("search PXD000902");
        release.SetResult();
        await Until(() => b.Has("search PXD000902") && b.Has("search PXD000903"), cts.Token);
        b.Stop();
        await run;
        Assert.Multiple(() =>
        {
            Assert.That(stillWaiting, Is.True, "all of it happened with the slot taken");
            Assert.That(whileWaiting, Does.Contain("probe PXD000903; probe PXD000904").And.Not.Contain("probe PXD000905").And.Not.Contain("search PXD000902"),
                "the worker, with nothing yet, probes the one asked for itself (decision 0157)");
            Assert.That(dia, Is.EqualTo(BatchRunner.ProbedByWorkerStatus), "probed, taken by no worker, and kept as a pass");
            Assert.That(Of(b.Share), Is.EquivalentTo(new[] { "PXD000904", "PXD000905", "PXD000906" }));
            Assert.That(b.Did.Count(d => d == "probe PXD000903"), Is.EqualTo(1), "searched here in its turn with no second probe");
            Assert.That(b.Log, Does.Contain("PXD000904 probed now for a search worker with room, while the searches here run"));
        });
    }

    // 2026-12-24: two search workers stood idle beside six passes while one deposit here was probed for two and a half hours.
    [TestCase("probe")]
    [TestCase("fetch")]
    public async Task TheSearchWorkersAreStockedWhileADepositHereIsProbedOrDownloaded(string during)
    {
        var b = Controller(window: 3);
        b.Runner.Record("PXD000901", (BatchRunner.SearchHereKey, "its assignment is older than 72 h"));
        async Task Hold(string what, CancellationToken ct)
        {
            b.Note(what);
            if (!what.StartsWith(during)) return;
            foreach (string acc in new[] { "PXD000902", "PXD000903" })
            {
                Passed(b, acc);
                await Until(() => Of(b.Share).Contains(acc), ct);
                b.Runner.Record(acc, ("search_worker_raws", new JsonObject { [$"{acc}.raw"] = 5 }));   // or the duplicate screen takes the next for it
            }
            b.Note("both left");
        }
        b.Runner.ProbeForTest = async (e, ct) => { await Hold($"probe {e.Accession}", ct); return Dda; };
        b.Runner.FetchWholeForTest = async (e, p, ct) => { await Hold($"fetch {e.Accession}", ct); return true; };
        using var cts = Limit();
        var run = b.Run(cts.Token, "PXD000901", "PXD000902", "PXD000903");
        await Until(() => b.Has("search PXD000901") || run.IsFaulted, cts.Token);
        b.Stop();
        await run;
        Assert.That(b.Did, Is.EqualTo(during == "probe" ? new[] { "probe PXD000901", "both left", "fetch PXD000901", "search PXD000901" }
            : new[] { "probe PXD000901", "fetch PXD000901", "both left", "search PXD000901" }), "each was left while the first was still at it, and probed by nobody again");
    }

    // A search assigned by one driver is taken in by the next only while the question says the same of its deposit.
    [Test]
    public void WhatTheQuestionSaysOfADepositHasItsOwnStamp()
    {
        const string acc = "PXD000901";
        string Stamp(string question, string? design = null)
        {
            var b = Controller(question: question);
            b.Runner.Record(acc, ("organism", "human"));
            if (design is not null) TestSupport.WriteFile(Directory.CreateDirectory(Path.Combine(b.Dir, "designs")).FullName, $"{acc}.sdrf.tsv", design);
            return b.Runner.SearchQuestionStamp(acc);
        }
        string Exception(string of, string files) => $"[exceptions.{of}]\nreason = \"r\"\ninclude_files = \"{files}\"\n";
        const string designs = "[designs]\ndir = \"designs\"\n";
        string plain = Stamp("");
        Assert.Multiple(() =>
        {
            Assert.That(Stamp(Exception("PXD000999", "^r1")), Is.EqualTo(plain), "another deposit's exception is not its own");
            Assert.That(new[] { plain, Stamp(Exception(acc, "^r1")), Stamp(Exception(acc, "^r2")), Stamp(designs, "one"), Stamp(designs, "two") }, Is.Unique);
        });
    }

    [Test]
    public async Task OneQuietSearchWorkersDepositsGoToTheOtherWhichKeepsItsOwn()
    {
        var b = Controller(window: 2, names: TwoNames);
        // No look at the workers while a probe here is under way: on a slow machine it gave the idle ones probes (decision 0157).
        b.Runner.WorkerPoll = TimeSpan.FromSeconds(3);
        var lab = Alive(b, "labadmin");
        var beefy = Alive(b, "beefyboy");
        using var cts = Limit();
        var run = b.Run(cts.Token, "PXD000991", "PXD000992");
        await Until(() => Of(lab).Length == 1 && Of(beefy).Length == 1, cts.Token);
        string before = b.Entry("PXD000992")["assigned_utc"]!.GetValue<string>();
        b.Runner.Record("PXD000992", ("search_worker_raws", new JsonObject { ["another.raw"] = 5 }));   // or the duplicate screen takes the one for the other
        lab.WriteHeartbeat(new JsonObject { ["state"] = "stopped: STOP" });
        await Until(() => Of(beefy).Length == 2, cts.Token);
        b.Stop();
        await run;
        Assert.Multiple(() =>
        {
            Assert.That(b.Did, Is.EqualTo(new[] { "probe PXD000991", "probe PXD000992" }), "nothing is probed twice, nor fetched here");
            Assert.That(Of(lab), Is.Empty);
            Assert.That(b.Entry("PXD000992")["assigned_utc"]!.GetValue<string>(), Is.EqualTo(before), "the other's work is not touched");
            Assert.That(b.Log, Does.Contain("no whole search is left to it until it is back").And.Not.Contain("PXD000992 taken back")
                .And.Contain("PXD000991 taken back from the search worker labadmin (the search worker labadmin is quiet): left to another search worker with room"));
        });
    }

    // The machine file changed between two drivers: from one worker with no name to two named, then one of those was dropped.
    [Test]
    public void WhatAWorkerNoLongerNamedHasIsTakenBackAndItsListEmptied()
    {
        var b = Controller(names: "search_workers = ['labadmin']\n");
        var lab = Alive(b, "labadmin");
        var beefy = Alive(b, "beefyboy");
        foreach (var (acc, name) in new[] { ("PXD000991", "labadmin"), ("PXD000992", "beefyboy") })
        {
            Assigned(b, acc);
            b.Runner.Record(acc, (BatchRunner.SearchWorkerKey, name));
        }
        Assigned(b, "PXD000993");   // an entry of a driver that knew no names
        foreach (var share in new[] { beefy, b.Share }) share.WriteAssignments(new[] { new WorkerShare.Assignment("PXD000992", "human", 1, "2026-12-15T00:00:00Z", "t") });
        Directory.CreateDirectory(Path.Combine(b.Share.Root, "search", "workers", "Not a worker's"));

        b.Runner.TendSearchWorker();

        Assert.Multiple(() =>
        {
            Assert.That((Of(lab), Of(beefy).Length, Of(b.Share).Length), Is.EqualTo((new[] { "PXD000991" }, 0, 0)));
            foreach (string acc in new[] { "PXD000992", "PXD000993" }) Assert.That(b.Entry(acc)["status"]!.GetValue<string>(), Is.EqualTo(BatchRunner.ProbedByWorkerStatus));
            Assert.That(b.Log, Does.Contain("PXD000992 taken back from the search worker beefyboy (this machine's search_workers does not name it)")
                .And.Contain("PXD000993 taken back from the search worker (this machine's search_workers does not name it)"));
        });
    }

    // PXD042302 (PXD042301 deposited again) was screened seconds after PXD042301's search started. One that is searched on the
    // other machine has only its probe's files here, so it is compared by the listing it was assigned with.
    [Test]
    public async Task ACopyOfADepositTheSearchWorkerHasIsScreenedOut()
    {
        var b = Controller();
        b.Runner.Record("PXD000972", ("status", BatchRunner.ProbedByWorkerStatus), ("probed_by", "WORKER"), ("profile", Dda.Key), ("title", "t"), ("organism", "human"));
        Assigned(b, "PXD000971");
        b.Runner.Record("PXD000971", ("search_worker_raws", new JsonObject { ["r1.raw"] = 9, ["r2.raw"] = 11 }));
        using var cts = Limit();
        var run = b.Run(cts.Token, "PXD000971", "PXD000972");
        await Until(() => b.Runner.Settled("PXD000972").Length > 0, cts.Token);
        b.Stop();
        await run;
        Assert.That(b.Entry("PXD000972")["duplicate_of"]!.GetValue<string>(), Is.EqualTo("PXD000971"));
        Assert.That(b.Log, Does.Contain("PXD000972 SCREENED OUT (excluded_duplicate): all 2 raw files (name and size) are in PXD000971, being searched now"));
    }

    // ------------------------------------------------------------------ decision 0157: an idle search worker probes

    /// <summary>What a search worker hands back for a probe.</summary>
    private static void ProbePackage(Batch b, WorkerShare share, string acc, string outcome = "passed", string? version = null)
    {
        string run = Path.Combine(TestSupport.TempDir(), acc);
        Directory.CreateDirectory(Path.Combine(run, "02b_qc_probe"));
        File.WriteAllText(Path.Combine(run, "02b_qc_probe", "qc_report.json"), "{\"r1.raw\": {}}");
        share.WritePackage(run, acc, new JsonObject { ["status"] = "probing", ["profile"] = Dda.Key, ["detail"] = outcome == "passed" ? null : "said so", ["worker_assigned_utc"] = "x" },
            Array.Empty<string>(), new JsonObject
            {
                ["outcome"] = outcome, ["profile"] = Dda.Key, ["attempt"] = b.Entry(acc)["worker_attempt"]!.GetValue<int>(), ["machine"] = "LAB",
                ["pxreprise"] = version ?? Self, ["question_identity"] = b.Share.QuestionIdentity(),
            }, withRaw: false, probe: true);
    }

    /// <summary>The first deposit is held in its probe here until <paramref name="release"/>; its whole search stays here too.</summary>
    private static void HoldTheFirst(Batch b, TaskCompletionSource release)
    {
        b.Runner.Record("PXD000901", (BatchRunner.SearchHereKey, "its assignment is older than 72 h"));
        b.Runner.ProbeForTest = async (e, ct) => { b.Note($"probe {e.Accession}"); await release.Task.WaitAsync(ct); return Dda; };
    }

    private static void Asked(Batch b, string acc, string utc) =>
        b.Runner.Record(acc, ("status", "requeued_user"), ("updated_utc", utc), ("title", "t"), ("organism", "human"), ("researched", new JsonArray("why")));

    private static (string, bool)[] Rows(WorkerShare share) => share.ReadAssignments().Select(a => (a.Accession, a.Probe)).ToArray();

    // 2026-12-24: LabAdmin stood idle for an hour behind one probe here, with 66 deposits waiting for theirs.
    [Test]
    public async Task AnIdleSearchWorkerProbesOneDepositAndItsPassIsThenLeftToItWhole()
    {
        var b = Controller(window: 3);
        var release = new TaskCompletionSource();
        HoldTheFirst(b, release);
        b.Runner.Record("PXD000902", (BatchRunner.SearchHereKey, "why"));
        b.Runner.Record("PXD000903", ("status", "requeued_user"), ("updated_utc", "2026-12-01T00:00:00+00:00"), ("research_profile", Dda.Key));
        Asked(b, "PXD000905", "2026-12-22T00:00:00+00:00");
        Asked(b, "PXD000906", "2026-12-21T00:00:00+00:00");
        // PXD000901 is asked for before them all, so this machine takes it.
        Asked(b, "PXD000901", "2026-11-01T00:00:00+00:00");
        using var cts = Limit();
        var run = b.Run(cts.Token, "PXD000901", "PXD000902", "PXD000903", "PXD000904", "PXD000905", "PXD000906");
        await Until(() => b.Share.ReadAssignments().Count > 0, cts.Token);
        await Task.Delay(300, cts.Token);   // several looks: the second deposit is not given while the first is out
        var first = Rows(b.Share);
        ProbePackage(b, b.Share, "PXD000906");
        await Until(() => Rows(b.Share) is [("PXD000906", false)], cts.Token);
        await Task.Delay(300, cts.Token);
        var second = Rows(b.Share);
        b.Stop();
        release.SetResult();
        await run;
        Assert.Multiple(() =>
        {
            Assert.That(first, Is.EqualTo(new[] { ("PXD000906", true) }), "the oldest request it may have, and one at a time");
            Assert.That(second, Is.EqualTo(new[] { ("PXD000906", false) }), "its pass is left whole, and no probe beside a search");
            Assert.That(b.Did.Where(d => d.StartsWith("probe")), Is.EqualTo(new[] { "probe PXD000901" }));
            Assert.That(b.Entry("PXD000906")["probed_by"]!.GetValue<string>(), Is.EqualTo("LAB"));
            Assert.That(b.Entry("PXD000906")["researched"], Is.Not.Null, "the record of its re-search stays");
            Assert.That(b.Entry("PXD000906")["worker_assigned_utc"], Is.Null);
            Assert.That(b.Log, Does.Contain("PXD000906 ASSIGNED to the search worker, which has nothing to search, for its probe (attempt 1)")
                .And.Contain("PXD000906 PROBE PACKAGE taken from LAB (attempt 1): passed").And.Contain("PXD000906 ASSIGNED to the search worker (attempt 2, label-free-dda@1)"));
        });
    }

    [Test]
    public async Task APassGoesToAWorkerThatProbesAndToOneWithNothingFirst()
    {
        var b = Controller(window: 1, names: TwoNames);
        var lab = Alive(b, "labadmin");
        var beefy = Alive(b, "beefyboy");
        var release = new TaskCompletionSource();
        HoldTheFirst(b, release);
        using var cts = Limit();
        var run = b.Run(cts.Token, "PXD000901", "PXD000902");
        await Until(() => Rows(lab).Length == 1, cts.Token);
        foreach (string acc in new[] { "PXD000903", "PXD000904" })
        {
            Passed(b, acc);
            await Until(() => Of(lab).Concat(Of(beefy)).Contains(acc), cts.Token);
            b.Runner.Record(acc, ("search_worker_raws", new JsonObject { [$"{acc}.raw"] = 5 }));   // or the duplicate screen takes the next for it
        }
        b.Stop();
        release.SetResult();
        await run;
        Assert.That(Rows(lab), Is.EqualTo(new[] { ("PXD000902", true), ("PXD000904", false) }), "a probe takes no place of a whole search's");
        Assert.That(Rows(beefy), Is.EqualTo(new[] { ("PXD000903", false) }));
    }

    [TestCase("quiet")]
    [TestCase("late")]
    public async Task AProbeTakenBackPutsTheDepositWhereItWas(string why)
    {
        var b = Controller(names: "search_workers = ['labadmin']\n");
        var lab = Alive(b, "labadmin");
        var release = new TaskCompletionSource();
        HoldTheFirst(b, release);
        Asked(b, "PXD000901", "2026-11-01T00:00:00+00:00");
        Asked(b, "PXD000902", "2026-12-21T00:00:00+00:00");
        using var cts = Limit();
        var run = b.Run(cts.Token, "PXD000901", "PXD000902");
        await Until(() => Rows(lab).Length == 1, cts.Token);
        if (why == "quiet") lab.WriteHeartbeat(new JsonObject { ["state"] = "stopped: STOP" });
        else b.Runner.Record("PXD000902", ("assigned_utc", DateTime.UtcNow.AddHours(-25).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'")));
        await Until(() => Rows(lab).Length == 0, cts.Token);
        await Task.Delay(200, cts.Token);
        var e = b.Entry("PXD000902").DeepClone();
        // It hands the probe back after all: too late, and nothing here waits for it.
        ProbePackage(b, lab, "PXD000902");
        await Until(() => b.Log.Contains("PXD000902 probe package from the worker not used: this machine has the deposit as requeued_user"), cts.Token);
        b.Stop();
        release.SetResult();
        await run;
        Assert.Multiple(() =>
        {
            Assert.That((e["status"]!.GetValue<string>(), e["updated_utc"]!.GetValue<string>()), Is.EqualTo(("requeued_user", "2026-12-21T00:00:00+00:00")), "its own place among the requests");
            Assert.That(e["researched"], Is.Not.Null);
            Assert.That(e[BatchRunner.NotProbedAwayKey]?.GetValue<string>(), why == "late" ? Does.Contain("older than 24 h and no package came back") : Is.Null);
            Assert.That(Rows(lab), Is.Empty, "and one that ran out of time is not given again");
        });
    }

    // A driver that starts finds what an earlier one, on another release, left for its probe.
    [TestCase("made before", true)]
    [TestCase("made by another build", false)]
    [TestCase("damaged", false)]
    [TestCase("not JSON", false)]
    [TestCase("not an object", false)]
    public void AProbeHandedBackAcrossAReleaseIsTakenAndOneThatDoesNotFitIsAssignedAgain(string what, bool taken)
    {
        const string acc = "PXD000902";
        var b = Controller();
        b.Runner.Record(acc, ("status", BatchRunner.SearchProbeStatus), ("title", "t"), ("organism", "human"), ("worker_attempt", 1),
            ("assigned_utc", DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'")), (BatchRunner.ProbeTakenFromKey, new JsonObject { ["status"] = null, ["updated_utc"] = null }));
        b.Runner.Record(acc, (BatchRunner.ProbeAssignedUnderKey, new JsonArray(new JsonObject
            { ["pxreprise"] = "0.0.0+before", ["question"] = b.Share.QuestionIdentity(), ["question_stamp"] = b.Runner.SearchQuestionStamp(acc) })));
        ProbePackage(b, b.Share, acc, version: what == "made by another build" ? "0.0.0+never-here" : "0.0.0+before");
        string dir = Path.Combine(b.Share.Deposits, acc);
        if (what == "damaged") File.AppendAllText(Path.Combine(dir, "02b_qc_probe", "qc_report.json"), "x");
        if (what == "not JSON") File.WriteAllText(Path.Combine(dir, WorkerShare.ReadyName), "{");
        if (what == "not an object") File.WriteAllText(Path.Combine(dir, WorkerShare.ReadyName), "[]");
        Assert.That(WorkerShare.IsProbe(dir), Is.EqualTo(!what.StartsWith("not")));
        b.Runner.TendSearchWorker();
        Assert.That(b.Entry(acc)["status"]!.GetValue<string>(), Is.EqualTo(taken ? BatchRunner.ProbedByWorkerStatus : BatchRunner.SearchProbeStatus));
        Assert.That(Rows(b.Share), Is.EqualTo(taken ? Array.Empty<(string, bool)>() : new[] { (acc, true) }));
        Assert.That(b.Entry(acc)["worker_attempt"]!.GetValue<int>(), Is.EqualTo(taken ? 1 : 2));
        if (taken) return;
        foreach (int _ in new[] { 2, 3 }) { ProbePackage(b, b.Share, acc, version: "0.0.0+never-here"); b.Runner.TendSearchWorker(); }
        Assert.That(b.Entry(acc)["status"]!.GetValue<string>(), Is.EqualTo(BatchRunner.WorkerFallbackStatus), "after three refusals it is probed here");
    }

    // A search worker switched to a new release stops as soon as it has handed off.
    [Test]
    public void AProbeHandedOffByAWorkerThatThenStoppedIsNotTakenBack()
    {
        var b = Controller();
        b.Runner.Record("PXD000902", ("status", BatchRunner.SearchProbeStatus), ("title", "t"), ("organism", "human"), ("worker_attempt", 1),
            ("assigned_utc", DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'")), (BatchRunner.ProbeTakenFromKey, new JsonObject()));
        ProbePackage(b, b.Share, "PXD000902", "excluded_dia");
        b.Share.WriteHeartbeat(new JsonObject { ["state"] = "stopped: STOP" });
        // It cannot be moved in at this look: a file stands where its folder goes.
        string inTheWay = Path.Combine(Directory.CreateDirectory(Path.Combine(b.Dir, "runs")).FullName, "PXD000902");
        File.WriteAllText(inTheWay, "");
        b.Runner.TendSearchWorker();
        File.Delete(inTheWay);
        Assert.That(b.Entry("PXD000902")["status"]!.GetValue<string>(), Is.EqualTo(BatchRunner.SearchProbeStatus));
        b.Runner.TendSearchWorker();
        Assert.That(b.Entry("PXD000902")["status"]!.GetValue<string>(), Is.EqualTo("excluded_dia"), "a park is recorded as the worker left it");
        Assert.That(b.Entry("PXD000902")["detail"]!.GetValue<string>(), Is.EqualTo("said so"));
    }

    [TestCase("stop")]
    [TestCase("release")]
    public async Task NoProbeIsLeftWhileStopDrainsOrToAWorkerOnAnotherRelease(string why)
    {
        var b = Controller(release: why == "release" ? "0.0.1+another" : null);
        var release = new TaskCompletionSource();
        HoldTheFirst(b, release);
        if (why == "stop") b.Runner.ProbeForTest = async (e, ct) => { b.Stop(); await release.Task.WaitAsync(ct); return Dda; };
        using var cts = Limit();
        var run = b.Run(cts.Token, "PXD000901", "PXD000902");
        await Task.Delay(400, cts.Token);
        Assert.That(b.Share.ReadAssignments(), Is.Empty);
        b.Stop();
        release.SetResult();
        await run;
        Assert.That(b.Log, Does.Not.Contain("ASSIGNED"));
    }

    // ------------------------------------------------------------------ decision 0160: a size limit for each machine

    /// <summary>beefyboy takes up to 5 M estimated MS2, labadmin any; beefyboy is named first, so it is offered a deposit first.</summary>
    private static string Limits(string here = "") =>
        "search_workers = ['beefyboy', 'labadmin']\n" + here + "[workers.search_max_est_ms2]\nbeefyboy = 5_000_000\n";

    private const string HereFiveMillion = "here_max_est_ms2 = 5_000_000\n";

    private static void Sized(Batch b, string acc, double ms2)
    {
        Passed(b, acc);
        b.Runner.Record(acc, (BatchRunner.EstimatedMs2Key, ms2));
    }

    // PXD058684, 2026-12-28: about 6.75 M estimated MS2 went to the machine with 128 GB, since it had the most room.
    [Test]
    public async Task ADepositAboveAWorkersLimitGoesToAnotherThatTakesIt()
    {
        var b = Controller(window: 3, names: Limits());
        var beefy = Alive(b, "beefyboy");
        var lab = Alive(b, "labadmin");
        Sized(b, "PXD000901", 6_750_000);
        using var cts = Limit();
        var run = b.Run(cts.Token, "PXD000901");
        async Task Left(string acc)
        {
            await Until(() => Of(beefy).Concat(Of(lab)).Contains(acc), cts.Token);
            b.Runner.Record(acc, ("search_worker_raws", new JsonObject { [$"{acc}.raw"] = 5 }));   // or the duplicate screen takes the next for it
        }
        await Left("PXD000901");
        Sized(b, "PXD000902", 5_000_000);
        await Left("PXD000902");
        Passed(b, "PXD000903");   // passed under a release that recorded no estimate
        await Left("PXD000903");
        b.Stop();
        await run;
        Assert.Multiple(() =>
        {
            Assert.That(Of(lab), Is.EqualTo(new[] { "PXD000901" }), "beefyboy is named first and as empty, but does not take one this large");
            Assert.That(Of(beefy), Is.EqualTo(new[] { "PXD000902", "PXD000903" }), "at the limit is within it, and one never estimated is held back by none");
            Assert.That(b.Did, Is.Empty);
            Assert.That(b.Log, Does.Contain("largest search, in estimated MS2: beefyboy 5.0M, here no limit"));
        });
    }

    [Test]
    public async Task ADepositTooLargeForThisMachineWaitsForTheWorkerThatTakesItWhileSmallerOnesGoOn()
    {
        var b = Controller(window: 1, names: Limits(HereFiveMillion));
        var beefy = Alive(b, "beefyboy");
        var lab = Alive(b, "labadmin");
        foreach (var (acc, name) in new[] { ("PXD000991", "beefyboy"), ("PXD000992", "labadmin") })
        {
            Assigned(b, acc);
            b.Runner.Record(acc, ("search_worker", name));
        }
        Sized(b, "PXD000901", 6_750_000);
        Sized(b, "PXD000902", 1_000_000);
        using var cts = Limit();
        var run = b.Run(cts.Token, "PXD000901", "PXD000902");
        await Until(() => b.Has("search PXD000902") && b.Log.Contains("1 deposit(s) too large to be searched here wait for a search worker that takes them (PXD000901)"), cts.Token);
        // beefyboy gets room first: still not the one for it.
        b.Runner.Record("PXD000991", ("status", "skipped_test"));
        await Until(() => Of(beefy).Length == 0, cts.Token);
        await Task.Delay(300, cts.Token);
        string whileOnlyBeefyHasRoom = b.Entry("PXD000901")["status"]!.GetValue<string>();
        b.Runner.Record("PXD000992", ("status", "skipped_test"));
        await Until(() => Of(lab).Contains("PXD000901"), cts.Token);
        b.Stop();
        await run;
        Assert.That(whileOnlyBeefyHasRoom, Is.EqualTo(BatchRunner.ProbedByWorkerStatus));
        Assert.That(b.Did, Is.EqualTo(new[] { "fetch PXD000902", "search PXD000902" }), "the large one is never fetched here");
        Assert.That(b.Log, Does.Contain("here 5.0M (a larger one waits for a search worker)"));
    }

    // With no limit here, one the worker with room does not take runs here, as one does when every worker is full.
    [Test]
    public async Task WithNoLimitHereALargeDepositIsSearchedHereWhenTheWorkerThatTakesItIsFull()
    {
        var b = Controller(window: 1, names: Limits());
        var beefy = Alive(b, "beefyboy");
        Alive(b, "labadmin");
        Assigned(b, "PXD000992");
        b.Runner.Record("PXD000992", ("search_worker", "labadmin"));
        Sized(b, "PXD000901", 6_750_000);
        using var cts = Limit();
        var run = b.Run(cts.Token, "PXD000901");
        await Until(() => b.Has("search PXD000901"), cts.Token);
        b.Stop();
        await run;
        Assert.That(Of(beefy), Is.Empty);
    }

    // Probed for a worker while the slot here is taken: only its size kept it from the one with room, so another may still have it.
    [Test]
    public async Task OneOnlyItsSizeKeptFromAWorkerIsOfferedAgain()
    {
        var b = Controller(window: 1, names: Limits());
        var beefy = Alive(b, "beefyboy");
        var lab = Alive(b, "labadmin");
        Assigned(b, "PXD000992");
        b.Runner.Record("PXD000992", ("search_worker", "labadmin"));
        foreach (string acc in new[] { "PXD000901", "PXD000902" }) b.Runner.Record(acc, (BatchRunner.SearchHereKey, "its assignment is older than 72 h"));
        b.Runner.Record("PXD000903", (BatchRunner.NotProbedAwayKey, "so that it is probed here"));
        var release = new TaskCompletionSource();
        b.Runner.ProbeForTest = (e, ct) =>
        {
            b.Note($"probe {e.Accession}");
            if (e.Accession == "PXD000903") b.Runner.Record(e.Accession, (BatchRunner.EstimatedMs2Key, 6_750_000.0));
            return Task.FromResult<Profile?>(Dda);
        };
        b.Runner.SearchForTest = async (e, p, ct) =>
        {
            b.Note($"search {e.Accession}");
            if (e.Accession == "PXD000901") await release.Task.WaitAsync(ct);
            b.Runner.Record(e.Accession, ("status", "skipped_test"));
        };
        using var cts = Limit();
        var run = b.Run(cts.Token, "PXD000901", "PXD000902", "PXD000903");
        await Until(() => b.Has("probe PXD000903") && b.Entry("PXD000903")["status"]?.GetValue<string>() == BatchRunner.ProbedByWorkerStatus, cts.Token);
        b.Runner.Record("PXD000992", ("status", "skipped_test"));   // labadmin has room now
        await Until(() => Of(lab).Contains("PXD000903"), cts.Token);
        release.SetResult();
        b.Stop();
        await run;
        Assert.That(Of(lab), Is.EqualTo(new[] { "PXD000903" }));
        Assert.That(Of(beefy), Is.Empty);
        Assert.That(b.Did.Count(d => d == "probe PXD000903"), Is.EqualTo(1));
    }

    [Test]
    public async Task ADepositNoMachineTakesIsDeferredAndOneAWorkerDidNotManageIsSearchedHereWhateverItsSize()
    {
        var b = Controller(window: 1, names: Limits(HereFiveMillion) + "labadmin = 10_000_000\n");
        Alive(b, "beefyboy");
        Alive(b, "labadmin");
        Sized(b, "PXD000901", 12_000_000);
        Sized(b, "PXD000902", 6_750_000);
        b.Runner.Record("PXD000902", (BatchRunner.SearchHereKey, "its assignment is older than 72 h"));
        using var cts = Limit();
        await b.Run(cts.Token, "PXD000901", "PXD000902");
        Assert.Multiple(() =>
        {
            Assert.That(b.Did, Is.EqualTo(new[] { "fetch PXD000902", "search PXD000902" }));
            Assert.That(b.Entry("PXD000901")["status"]!.GetValue<string>(), Is.EqualTo("deferred_search_too_large"));
            Assert.That(b.Log, Does.Contain("PXD000901 DEFERRED: estimated 12.00M MS2, above [workers] here_max_est_ms2 and every search worker's search_max_est_ms2"));
        });
    }

    // One search worker needs no name, and so has no limit of its own: the limit here alone sends it the large ones.
    [Test]
    public async Task WithOneUnnamedSearchWorkerALimitHereSendsItTheLargeOnes()
    {
        var b = Controller(window: 1, names: HereFiveMillion);
        Assigned(b, "PXD000991");
        Sized(b, "PXD000901", 6_750_000);
        using var cts = Limit();
        var run = b.Run(cts.Token, "PXD000901");
        await Until(() => b.Log.Contains("too large to be searched here wait for a search worker that takes them (PXD000901)"), cts.Token);
        b.Runner.Record("PXD000991", ("status", "skipped_test"));
        await Until(() => Of(b.Share).Contains("PXD000901"), cts.Token);
        b.Stop();
        await run;
        Assert.That(b.Did, Is.Empty);
        Assert.That(b.Log, Does.Contain("largest search, in estimated MS2: here 5.0M (a larger one waits for a search worker)"));
    }

    // Until now only a deposit put aside for its size had its estimate recorded, so no other could be sent by its size.
    [TestCase(0, null)]
    [TestCase(300, null)]
    [TestCase(299, "estimated 0.00M MS2")]
    public void TheEstimateIsRecordedWhetherOrNotTheDepositIsPutAside(long most, string? says)
    {
        var b = Controller();
        Assert.That(b.Runner.TooManySpectra("PXD000901", [90, 110], 3, most), Is.EqualTo(says));
        Assert.That(b.Entry("PXD000901")[BatchRunner.EstimatedMs2Key]!.GetValue<double>(), Is.EqualTo(300));
        Assert.That(b.Entry("PXD000901")["status"]?.GetValue<string>(), Is.EqualTo(says is null ? null : "deferred_search_too_large"));
        Assert.That(b.Runner.TooManySpectra("PXD000902", [], 3, 1), Is.Null, "a probe that read no MS2 estimates nothing");
        Assert.That(b.Runner.State()["datasets"]!["PXD000902"], Is.Null);
    }

    [TestCase("search_window = 1\nsearch_workers = ['labadmin']\n[workers.search_max_est_ms2]\nbeefyboy = 5\n", "names beefyboy, which 'workers.search_workers' does not")]
    [TestCase("search_window = 1\n[workers.search_max_est_ms2]\nlabadmin = 5\n", "names labadmin")]
    [TestCase("search_window = 1\nsearch_workers = ['labadmin']\n[workers.search_max_est_ms2]\nlabadmin = 0\n", "'workers.search_max_est_ms2.labadmin' must be 1 or more")]
    [TestCase("search_window = 1\nhere_max_est_ms2 = 0\n", "'workers.here_max_est_ms2' must be 1 or more")]
    [TestCase("here_max_est_ms2 = 5\n", "needs 'workers.search_window' above 0")]
    public void ALimitThatWouldHoldNothingBackIsRefused(string workers, string says) =>
        Assert.That(Assert.Throws<ConfigException>(() => Controller(workers: "[workers]\nshare = 'T'\n" + workers))!.Message, Does.Contain(says));
}
