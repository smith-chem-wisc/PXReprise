using System.Text.Json.Nodes;
using PXReprise.Batch;
using PXReprise.Config;
using PXReprise.Discovery;
using PXReprise.Fetch;
using UsefulProteomicsDatabases;

namespace PXReprise.Tests;

/// <summary>
/// Decision 0115: the search worker's driver. It fetches each deposit the controller assigns it whole, runs the
/// controller's own full QC and search reading the frozen library chains, and hands the search back as a package without
/// raw files. It never ingests, publishes, or builds a library.
/// </summary>
public class SearchWorkerTests
{
    private static readonly IReadOnlyDictionary<string, Profile> Profiles = ProfileLoader.LoadDirectory(TestSupport.ProfilesDir);
    private static string Self => PXReprise.Provenance.RunRecord.Versions()["pxreprise"];
    private const string Question = TestSupport.MinimalQuestion + "\n[batch]\nrun_root = \"runs\"\nstate_dir = \"state\"\nqueue = \"queue.json\"\n";

    private sealed class Files : IPrideFiles
    {
        public Task<List<PrideArchiveFile>> ListFilesAsync(string a, CancellationToken ct) =>
            Task.FromResult(new List<PrideArchiveFile> { new() { FileName = "r1.raw", FileSizeBytes = 9 } });
        public Task<List<string>> ListFtpNamesAsync(string a, CancellationToken ct) => Task.FromResult(new List<string> { "r1.raw" });
        public Task<string> DownloadAsync(PrideArchiveFile f, string dir, CancellationToken ct) => throw new InvalidOperationException("no downloads in this test");
    }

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

    /// <summary>A set on the share (<paramref name="setDir"/>, with its SHA256SUMS) and this machine's copy of it.</summary>
    private static void Set(string setDir, string copy, string name, string text)
    {
        Directory.CreateDirectory(setDir);
        Directory.CreateDirectory(copy);
        File.WriteAllText(Path.Combine(setDir, name), text);
        File.WriteAllText(Path.Combine(copy, name), text);
        Sha256Sums.Write(setDir);
    }

    /// <summary>A search worker whose release names a database set and a library set, each copied here unchanged. A retry
    /// waits 0.12 s (pass_wait_minutes), so a deposit tried again never holds up the next one.</summary>
    private static (BatchRunner Runner, string Dir, WorkerShare Share) SearchWorker(string sets = "database_set = \"db-1\"\nlibrary_set = \"lib-1\"\n", string? name = null)
    {
        string dir = TestSupport.TempDir(), share = Path.Combine(dir, "share");
        var ws = new WorkerShare(share, WorkerConfig.SearchRole, name);
        Directory.CreateDirectory(ws.Control);
        Set(Path.Combine(ws.DatabaseSets, "db-1"), Path.Combine(dir, "db"), "human.xml", "<proteins/>");
        Set(Path.Combine(ws.LibrarySets, "lib-1"), Path.Combine(dir, "spectral_libraries"), "registry.json", "{}");
        File.WriteAllText(ws.CurrentFile, $"generation = 1\npxreprise = \"{Self}\"\n{sets}");
        ws.PublishQuestion(TestSupport.WriteFile(TestSupport.TempDir(), "question.toml", Question), Array.Empty<string>(), Array.Empty<string>());
        var machine = Machine.Load(TestSupport.WriteFile(dir, "machine.toml",
            $"work_root = '{dir}'\nmin_free_gb = 0\npass_wait_minutes = 0.002\n[metamorpheus]\n\"1.1.11\" = 'C:/nowhere/CMD.exe'\n"
            + $"[worker]\nshare = '{share}'\nrun_root = 'runs'\nstate_dir = 'state'\nrole = 'search'\n{(name is null ? "" : $"name = '{name}'\n")}"));
        var runner = new BatchRunner(QuestionLoader.Load(ws.QuestionFile), Profiles, machine, new Files(), new FakeSearch(), "2026-12-14")
        {
            WorkerPoll = TimeSpan.FromMilliseconds(50), HeartbeatEvery = TimeSpan.FromMilliseconds(50),
            ProbeForTest = (e, ct) => throw new AssertionException("a search worker never probes"),
        };
        return (runner, dir, ws);
    }

    /// <summary>The controller's assignment and its facts, as the controller writes them.</summary>
    private static WorkerShare.Assignment Assign(WorkerShare share, string acc, string profile = "label-free-dda@1", string utc = "2026-12-14T00:00:00Z")
    {
        share.WriteAssignmentFacts(acc, new JsonObject
        {
            ["profile"] = profile,
            ["probe_precursor_offsets_ppm"] = new JsonObject { ["r1"] = 4.2 },
            [BatchRunner.RouteClassesKey] = new JsonArray("phospho"),
        });
        return new WorkerShare.Assignment(acc, "Human", 1, utc, "t");
    }

    private static string Runs(string dir, string acc, params string[] rest) => Path.Combine(new[] { dir, "runs", acc }.Concat(rest).ToArray());

    /// <summary>The whole fetch, stubbed: a raw file and a fetch manifest, recorded fetched.</summary>
    private static Func<QueueEntry, Profile, CancellationToken, Task<bool>> Fetch(BatchRunner runner, string dir, List<string> calls) => (e, p, ct) =>
    {
        lock (calls) calls.Add($"fetch {e.Accession}");
        Directory.CreateDirectory(Runs(dir, e.Accession, "02_fetch", "spectra"));
        File.WriteAllText(Runs(dir, e.Accession, "02_fetch", "spectra", "r1.raw"), "raw bytes");
        File.WriteAllText(Runs(dir, e.Accession, "02_fetch", "fetch_manifest.json"), "{\"files\": []}");
        runner.Record(e.Accession, ("status", "fetched"));
        return Task.FromResult(true);
    };

    /// <summary>The search, stubbed: a provenance and the combined PSMs, recorded with <paramref name="status"/>.</summary>
    private static Func<QueueEntry, Profile, CancellationToken, Task> Search(BatchRunner runner, string dir, List<string> calls, string status = "searched",
        Action<QueueEntry>? during = null) => (e, p, ct) =>
    {
        lock (calls) calls.Add($"search {e.Accession}");
        during?.Invoke(e);
        Directory.CreateDirectory(Runs(dir, e.Accession, "04_search", "mm"));
        File.WriteAllText(Runs(dir, e.Accession, "04_search", "provenance.json"), $"{{\"success\": {(status == "searched" ? "true" : "false")}}}");
        File.WriteAllText(Runs(dir, e.Accession, "04_search", "metamorpheus.log"), "MetaMorpheus said what it said");
        File.WriteAllText(Runs(dir, e.Accession, "04_search", "mm", "AllPSMs.psmtsv"), "psms");
        runner.Record(e.Accession, ("status", status), ("detail", status == "searched" ? null : "MetaMorpheus exited 1"));
        return Task.CompletedTask;
    };

    private static string Log(string dir) => File.ReadAllText(Path.Combine(dir, "state", "batch.log"));

    [Test]
    public async Task TheHeartbeatSaysHowManyFilesTheStageIsThrough()
    {
        var (runner, dir, share) = SearchWorker();
        share.WriteAssignments(new[] { Assign(share, "PXD000801") });
        var beats = new List<(string? Stage, int? Done, int? Of)>();
        async Task Beat()
        {
            await Task.Delay(300);
            var o = JsonNode.Parse(File.ReadAllText(share.HeartbeatFile))!;
            beats.Add((o["stage"]?.GetValue<string>(), o["files_done"]?.GetValue<int>(), o["files"]?.GetValue<int>()));
        }
        var fetch = Fetch(runner, dir, new List<string>());
        runner.FetchWholeForTest = async (e, p, ct) =>
        {
            runner.NowDoing(e.Accession, "fetching", 140, 216);
            runner.NowDoing(e.Accession, "fetching", 139, 216);   // a parallel download reporting late
            runner.NowDoing("PXD000999", "fetching", 1, 2);       // not the deposit under way
            await Beat();
            return await fetch(e, p, ct);
        };
        var search = Search(runner, dir, new List<string>());
        runner.SearchForTest = async (e, p, ct) =>
        {
            runner.NowDoing(e.Accession, "checking files", 3, 216);
            await Beat();
            runner.NowDoing(e.Accession, "searching");
            await Beat();
            await search(e, p, ct);
        };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var run = runner.RunAsync(Array.Empty<QueueEntry>(), cts.Token);
        while (beats.Count < 3 && !cts.IsCancellationRequested) await Task.Delay(50);
        cts.Cancel();
        try { await run; } catch (OperationCanceledException) { }
        Assert.That(beats, Is.EqualTo(new (string?, int?, int?)[] { ("fetching", 140, 216), ("checking files", 3, 216), ("searching", null, null) }));
    }

    [Test]
    public async Task AnAssignmentIsFetchedWholeSearchedAndHandedBackAsAVerifiedPackageWithoutRaws()
    {
        var (runner, dir, share) = SearchWorker();
        share.WriteAssignments(new[] { Assign(share, "PXD000801") });
        var calls = new List<string>();
        string? routeHold = null;
        double? offset = null;
        runner.FetchWholeForTest = Fetch(runner, dir, calls);
        runner.SearchForTest = Search(runner, dir, calls, during: e =>
        {
            // The search reads the controller's facts from its own state, as the controller's search reads its own.
            offset = runner.State()["datasets"]![e.Accession]!["probe_precursor_offsets_ppm"]!["r1"]!.GetValue<double>();
            routeHold = runner.IsobaricEnrichedHold(e.Accession, Profiles["tmt-dda@1"]);
        });
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        var run = runner.RunAsync(Array.Empty<QueueEntry>(), cts.Token);
        await Until(() => share.ReadyPackages().Count == 1, cts.Token);
        File.WriteAllText(share.StopFile, "test");
        await run;

        var (pkg, problems) = WorkerShare.Verify(Path.Combine(share.Deposits, "PXD000801"), WorkerShare.SearchPackageSchema);
        Assert.Multiple(() =>
        {
            Assert.That(problems, Is.Empty);
            Assert.That(calls, Is.EqualTo(new[] { "fetch PXD000801", "search PXD000801" }));
            Assert.That((pkg!.Outcome, pkg.Profile, pkg.Pxreprise), Is.EqualTo(("searched", "label-free-dda@1", Self)));
            Assert.That(pkg.Ready["assigned_utc"]!.GetValue<string>(), Is.EqualTo("2026-12-14T00:00:00Z"));
            Assert.That(pkg.Ready["library_set"]!.GetValue<string>(), Is.EqualTo("lib-1"));
            Assert.That(pkg.Ready["library_set_identity"]!.GetValue<string>(), Is.EqualTo(share.LibrarySetIdentity(share.ReadCurrent()!)));
            Assert.That(pkg.Ready["database_set_identity"]!.GetValue<string>(), Is.EqualTo(share.DatabaseSetIdentity(share.ReadCurrent()!)));
            Assert.That(File.Exists(Path.Combine(pkg.Dir, "04_search", "mm", "AllPSMs.psmtsv")), Is.True);
            Assert.That(File.Exists(Path.Combine(pkg.Dir, "02_fetch", "fetch_manifest.json")), Is.True);
            Assert.That(Directory.EnumerateFiles(pkg.Dir, "*.raw", SearchOption.AllDirectories), Is.Empty, "a search package never carries raws");
            Assert.That(pkg.Entry["probe_precursor_offsets_ppm"]!["r1"]!.GetValue<double>(), Is.EqualTo(4.2));
            Assert.That(offset, Is.EqualTo(4.2), "the controller's probe offsets, in this machine's state for the search");
            Assert.That(routeHold, Does.Contain("enriched for phospho"), "the controller's enriched classes, from the facts");
            Assert.That(runner.State()["datasets"]!["PXD000801"]!["status"]!.GetValue<string>(), Is.EqualTo("handed_off"));
            Assert.That(Log(dir), Does.Contain("search worker for the controller").And.Contain("library set lib-1: all 1 file(s)")
                .And.Contain("PXD000801 HANDED OFF (searched under label-free-dda@1)"));
            Assert.That(share.Heartbeat().State, Does.StartWith("stopped"));
        });
    }

    [TestCase("stop")]
    [TestCase("generation")]
    public async Task StopAndANewReleaseAreTakenUpBetweenDepositsNeverDuringOne(string how)
    {
        var (runner, dir, share) = SearchWorker();
        share.WriteAssignments(new[] { Assign(share, "PXD000811"), Assign(share, "PXD000812") });
        var calls = new List<string>();
        runner.FetchWholeForTest = Fetch(runner, dir, calls);
        runner.SearchForTest = Search(runner, dir, calls, during: _ =>
        {
            if (how == "stop") File.WriteAllText(share.StopFile, "test");
            else File.WriteAllText(share.CurrentFile, File.ReadAllText(share.CurrentFile).Replace("generation = 1", "generation = 2"));
        });
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        await runner.RunAsync(Array.Empty<QueueEntry>(), cts.Token);

        Assert.Multiple(() =>
        {
            Assert.That(calls, Is.EqualTo(new[] { "fetch PXD000811", "search PXD000811" }), "the search under way finished; the next did not start");
            Assert.That(share.ReadyPackages().Select(Path.GetFileName), Is.EqualTo(new[] { "PXD000811" }), "and was handed back first");
            Assert.That(share.Heartbeat().State, how == "stop" ? Is.EqualTo("stopped: STOP") : Does.StartWith("stopped: release generation 1 -> 2"));
            Assert.That(Log(dir), how == "stop" ? Does.Contain("the search worker finishes (no search under way)") : Does.Contain("the search worker stops for the switch"));
        });
    }

    /// <summary>The previous driver took the assignment, fetched it and died during the search: the search is set aside and
    /// run again, as on the controller (G18), unless that has happened three times already, when it is handed back failed.</summary>
    [TestCase(0)]
    [TestCase(3)]
    public async Task ASearchTheLastDriverLeftUnderWayIsSetAsideAndSearchedAgain(int interruptedBefore)
    {
        var (runner, dir, share) = SearchWorker();
        var a = Assign(share, "PXD000821");
        share.WriteAssignments(new[] { a });
        runner.Record("PXD000821", ("status", "searching"), ("profile", "label-free-dda@1"), ("worker_assigned_utc", a.AssignedUtc), ("title", "t"),
            ("organism", "human"), ("driver_interruptions", interruptedBefore));
        Directory.CreateDirectory(Runs(dir, "PXD000821", "04_search"));
        File.WriteAllText(Runs(dir, "PXD000821", "04_search", "half-written.txt"), "cut off");
        var calls = new List<string>();
        string? routeHold = "not asked";
        runner.FetchWholeForTest = Fetch(runner, dir, calls);
        runner.SearchForTest = Search(runner, dir, calls, during: e => routeHold = runner.IsobaricEnrichedHold(e.Accession, Profiles["tmt-dda@1"]));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        var run = runner.RunAsync(Array.Empty<QueueEntry>(), cts.Token);
        await Until(() => share.ReadyPackages().Count == 1, cts.Token);
        File.WriteAllText(share.StopFile, "test");
        await run;

        var outcome = WorkerShare.Verify(Path.Combine(share.Deposits, "PXD000821"), WorkerShare.SearchPackageSchema).Package!.Outcome;
        Assert.Multiple(() =>
        {
            Assert.That(runner.State()["datasets"]!["PXD000821"]!["probe_precursor_offsets_ppm"], Is.Null, "the same assignment's facts are not taken again");
            if (interruptedBefore == 0)
            {
                Assert.That(Log(dir), Does.Contain("PXD000821 SEARCH INTERRUPTED"));
                Assert.That(calls, Is.EqualTo(new[] { "fetch PXD000821", "search PXD000821" }), "the fetch checks the raws on disk; the search runs again");
                Assert.That(Directory.EnumerateDirectories(Runs(dir, "PXD000821"), "04_search.interrupted-*").Count(), Is.EqualTo(1));
                Assert.That(File.Exists(Runs(dir, "PXD000821", "04_search", "half-written.txt")), Is.False);
                Assert.That(outcome, Is.EqualTo("searched"));
                Assert.That(routeHold, Is.Null, "no enriched classes in its state: none read from anywhere else");
            }
            else
            {
                Assert.That(Log(dir), Does.Contain("PXD000821 SEARCH INTERRUPTED again"));
                Assert.That(calls, Is.Empty, "settled: neither fetched nor searched again");
                Assert.That(outcome, Is.EqualTo("search_failed"));
            }
        });
    }

    [Test]
    public async Task AFetchPrideCouldNotFinishIsTriedAgainAndOnlyThenSearched()
    {
        var (runner, dir, share) = SearchWorker();
        share.WriteAssignments(new[] { Assign(share, "PXD000825") });
        var calls = new List<string>();
        var fetch = Fetch(runner, dir, calls);
        runner.FetchWholeForTest = (e, p, ct) =>
        {
            if (calls.Contains($"fetch {e.Accession}")) return fetch(e, p, ct);
            lock (calls) calls.Add($"fetch {e.Accession}");
            runner.Record(e.Accession, ("status", "fetch_unavailable"), ("detail", "PRIDE answered 503"));
            return Task.FromResult(false);
        };
        runner.SearchForTest = Search(runner, dir, calls);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        var run = runner.RunAsync(Array.Empty<QueueEntry>(), cts.Token);
        await Until(() => share.ReadyPackages().Count == 1, cts.Token);
        File.WriteAllText(share.StopFile, "test");
        await run;

        Assert.Multiple(() =>
        {
            Assert.That(calls, Is.EqualTo(new[] { "fetch PXD000825", "fetch PXD000825", "search PXD000825" }));
            Assert.That(Log(dir), Does.Contain("PXD000825 whole search not finished (fetch_unavailable): tried again"));
            Assert.That(WorkerShare.Verify(Path.Combine(share.Deposits, "PXD000825"), WorkerShare.SearchPackageSchema).Package!.Outcome, Is.EqualTo("searched"));
        });
    }

    [Test]
    public void AfterASuccessfulSearchTheRawsAndPerFileTablesGoAndAfterAFailedOneNothingDoes()
    {
        var (runner, dir, _) = SearchWorker();
        foreach (string acc in new[] { "PXD000826", "PXD000827" })
        {
            Directory.CreateDirectory(Runs(dir, acc, "02_fetch", "spectra"));
            File.WriteAllText(Runs(dir, acc, "02_fetch", "spectra", "r1.raw"), "raw bytes");
            Directory.CreateDirectory(Runs(dir, acc, "04_search", "mm", "Task1SearchTask", "Individual File Results"));
            File.WriteAllText(Runs(dir, acc, "04_search", "mm", "Task1SearchTask", "AllPSMs.psmtsv"), "psms");
            File.WriteAllText(Runs(dir, acc, "04_search", "mm", "Task1SearchTask", "Individual File Results", "r1_PSMs.psmtsv"), "per file");
            File.WriteAllText(Runs(dir, acc, "04_search", "provenance.json"), $"{{\"success\": {(acc == "PXD000826" ? "true" : "false")}}}");
        }
        runner.TidyForHandOff("PXD000826", success: true);
        runner.TidyForHandOff("PXD000827", success: false);
        Assert.Multiple(() =>
        {
            Assert.That(File.Exists(Runs(dir, "PXD000826", "02_fetch", "spectra", "r1.raw")), Is.False, "cleanup");
            Assert.That(File.Exists(Runs(dir, "PXD000826", "04_search", "mm", "Task1SearchTask", "Individual File Results", "r1_PSMs.psmtsv")), Is.False, "prune");
            Assert.That(File.Exists(Runs(dir, "PXD000826", "04_search", "mm", "Task1SearchTask", "AllPSMs.psmtsv")), Is.True, "what the controller ingests stays");
            Assert.That(File.Exists(Runs(dir, "PXD000827", "02_fetch", "spectra", "r1.raw")), Is.True);
            Assert.That(File.Exists(Runs(dir, "PXD000827", "04_search", "mm", "Task1SearchTask", "Individual File Results", "r1_PSMs.psmtsv")), Is.True);
            Assert.That(runner.IsobaricEnrichedHold("PXD000828", Profiles["tmt-dda@1"]), Is.Null, "a deposit this machine has no entry for");
        });
    }

    [Test]
    public async Task AShareThatDoesNotReadStopsTheStartAndIsWaitedOutInTheLoop()
    {
        var (runner, dir, share) = SearchWorker();
        Directory.CreateDirectory(share.SearchDir);
        File.WriteAllText(share.AssignmentsFile, "not\ta header the worker knows\n");
        await runner.RunAsync(Array.Empty<QueueEntry>(), CancellationToken.None);
        Assert.That(Log(dir), Does.Contain("search worker: not starting: the release does not read"));

        File.Delete(share.AssignmentsFile);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var run = runner.RunAsync(Array.Empty<QueueEntry>(), cts.Token);
        await Until(() => share.Heartbeat().State == "waiting for assignments", cts.Token);
        File.WriteAllText(share.AssignmentsFile, "not\ta header the worker knows\n");
        await Until(() => Log(dir).Contains("search worker: the share does not read"), cts.Token);
        File.WriteAllText(share.StopFile, "test");
        await run;
        Assert.That(share.Heartbeat().State, Is.EqualTo("stopped: STOP"));
    }
    // Two search workers behind one share: each works from its own list and hands back to its own outbox.
    [Test]
    public async Task ANamedSearchWorkerTakesOnlyItsOwnAssignments()
    {
        var (runner, dir, share) = SearchWorker(name: "labadmin");
        var beefy = new WorkerShare(share.Root, WorkerConfig.SearchRole, "beefyboy");
        beefy.WriteAssignments(new[] { Assign(beefy, "PXD000842") });
        share.WriteAssignments(new[] { Assign(share, "PXD000841") });
        var calls = new List<string>();
        runner.FetchWholeForTest = Fetch(runner, dir, calls);
        runner.SearchForTest = Search(runner, dir, calls);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var run = runner.RunAsync(Array.Empty<QueueEntry>(), cts.Token);
        await Until(() => share.ReadyPackages().Count == 1 && share.Heartbeat().State == "waiting for assignments", cts.Token);
        File.WriteAllText(share.StopFile, "test");
        await run;
        Assert.That(calls, Is.EqualTo(new[] { "fetch PXD000841", "search PXD000841" }));
        Assert.That((beefy.ReadyPackages().Count, beefy.Heartbeat().Utc), Is.EqualTo((0, (DateTime?)null)));
        Assert.That(Log(dir), Does.Contain("search worker labadmin for the controller behind"));
    }

    [Test]
    public async Task AFailedHandOffIsTriedAgainWithoutSearchingAgain()
    {
        var (runner, dir, share) = SearchWorker();
        share.WriteAssignments(new[] { Assign(share, "PXD000831") });
        // A file where the outbox should be: the copy to the share fails until it goes.
        Directory.CreateDirectory(Path.GetDirectoryName(share.Deposits)!);
        File.WriteAllText(share.Deposits, "in the way");
        var calls = new List<string>();
        runner.FetchWholeForTest = Fetch(runner, dir, calls);
        runner.SearchForTest = Search(runner, dir, calls);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        var run = runner.RunAsync(Array.Empty<QueueEntry>(), cts.Token);
        await Until(() => File.Exists(Path.Combine(dir, "state", "batch.log")) && Log(dir).Contains("PXD000831 HAND-OFF failed"), cts.Token);
        File.Delete(share.Deposits);
        await Until(() => share.ReadyPackages().Count == 1, cts.Token);
        File.WriteAllText(share.StopFile, "test");
        await run;

        Assert.Multiple(() =>
        {
            Assert.That(calls, Is.EqualTo(new[] { "fetch PXD000831", "search PXD000831" }));
            Assert.That(WorkerShare.Verify(Path.Combine(share.Deposits, "PXD000831"), WorkerShare.SearchPackageSchema).Problems, Is.Empty);
        });
    }

    [Test]
    public async Task AFailedSearchIsHandedBackAsSearchFailedWithItsLog()
    {
        var (runner, dir, share) = SearchWorker();
        share.WriteAssignments(new[] { Assign(share, "PXD000841") });
        var calls = new List<string>();
        runner.FetchWholeForTest = Fetch(runner, dir, calls);
        runner.SearchForTest = Search(runner, dir, calls, status: "search_failed");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        var run = runner.RunAsync(Array.Empty<QueueEntry>(), cts.Token);
        await Until(() => share.ReadyPackages().Count == 1, cts.Token);
        File.WriteAllText(share.StopFile, "test");
        await run;

        var pkg = WorkerShare.Verify(Path.Combine(share.Deposits, "PXD000841"), WorkerShare.SearchPackageSchema).Package!;
        Assert.Multiple(() =>
        {
            Assert.That(pkg.Outcome, Is.EqualTo("search_failed"));
            Assert.That(pkg.Entry["detail"]!.GetValue<string>(), Is.EqualTo("MetaMorpheus exited 1"));
            Assert.That(File.ReadAllText(Path.Combine(pkg.Dir, "04_search", "metamorpheus.log")), Does.Contain("MetaMorpheus said"));
            Assert.That(Log(dir), Does.Contain("PXD000841 HANDED OFF (search_failed)"));
        });
    }

    /// <summary>The controller's own search code on the worker: a raw no reader can open fails the full QC, and the
    /// deposit is handed back as the controller would record it, with its decision row.</summary>
    [Test]
    public async Task AWholeQcRefusalIsHandedBackAsTheControllerWouldRecordIt()
    {
        var (runner, dir, share) = SearchWorker();
        share.WriteAssignments(new[] { Assign(share, "PXD000851") });
        var calls = new List<string>();
        runner.FetchWholeForTest = Fetch(runner, dir, calls);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));

        var run = runner.RunAsync(Array.Empty<QueueEntry>(), cts.Token);
        await Until(() => share.ReadyPackages().Count == 1, cts.Token);
        File.WriteAllText(share.StopFile, "test");
        await run;

        var pkg = WorkerShare.Verify(Path.Combine(share.Deposits, "PXD000851"), WorkerShare.SearchPackageSchema).Package!;
        Assert.Multiple(() =>
        {
            Assert.That(pkg.Outcome, Is.EqualTo("skipped_acquisition_full"));
            Assert.That(pkg.DecisionLines.Single(), Does.Contain("PXD000851\tskipped_acquisition_full"));
            Assert.That(pkg.DecisionLines.Single(), Does.Contain("investigate first: PXD000851/" + pkg.Entry[BatchRunner.InvestigationKey]!["file"]!.GetValue<string>()));
            Assert.That(File.ReadAllText(Path.Combine(pkg.Dir, pkg.Entry[BatchRunner.InvestigationKey]!["file"]!.GetValue<string>())), Does.Contain("(a search worker)").And.Contain("| r1.raw |")
                .And.Contain("pxreprise batch release"), "the question to look into travels with it");
            Assert.That(Directory.Exists(Path.Combine(pkg.Dir, "02b_qc")), Is.True, "the QC report travels");
        });
    }

    [Test]
    public async Task AnAssignmentWithoutFactsWaitsAndOneNamingAProfileTheQuestionLacksIsHandedBackUnsearched()
    {
        var (runner, dir, share) = SearchWorker();
        var refused = Assign(share, "PXD000862", profile: "label-free-dda@18");
        var unknown = Assign(share, "PXD000863", profile: "label-free-dda@999");
        share.WriteAssignmentFacts("PXD000864", new JsonObject { ["probe_precursor_offsets_ppm"] = null });
        // An entry from before, without this assignment: its facts are taken.
        runner.Record("PXD000863", ("title", "an earlier look"));
        share.WriteAssignments(new[]
        {
            new WorkerShare.Assignment("PXD000861", "human", 1, "2026-12-14T00:00:00Z", "no facts yet"), refused, unknown,
            new WorkerShare.Assignment("PXD000864", "human", 1, "2026-12-14T00:00:00Z", "facts without a profile"),
        });
        var calls = new List<string>();
        runner.FetchWholeForTest = Fetch(runner, dir, calls);
        runner.SearchForTest = Search(runner, dir, calls);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        var run = runner.RunAsync(Array.Empty<QueueEntry>(), cts.Token);
        await Until(() => share.ReadyPackages().Count == 3, cts.Token);
        File.WriteAllText(share.StopFile, "test");
        await run;

        var pkg = WorkerShare.Verify(Path.Combine(share.Deposits, "PXD000862"), WorkerShare.SearchPackageSchema).Package!;
        string Detail(string acc) => WorkerShare.Verify(Path.Combine(share.Deposits, acc), WorkerShare.SearchPackageSchema).Package!.Entry["detail"]!.GetValue<string>();
        Assert.Multiple(() =>
        {
            Assert.That(calls, Is.Empty, "nothing fetched or searched");
            Assert.That(pkg.Outcome, Is.EqualTo(BatchRunner.AssignmentRefusedStatus));
            Assert.That(pkg.Entry["detail"]!.GetValue<string>(), Does.Contain("'label-free-dda@18', which the question does not name"));
            Assert.That(Log(dir), Does.Contain("PXD000861 assigned, but its facts are not on the share yet"));
            Assert.That(share.ReadyPackages().Select(Path.GetFileName), Is.EqualTo(new[] { "PXD000862", "PXD000863", "PXD000864" }));
            Assert.That(Detail("PXD000863"), Does.Contain("'label-free-dda@999', which this build does not have"));
            Assert.That(Detail("PXD000864"), Does.Contain("'(none)', which this build does not have"));
        });
    }

    [TestCase("database_set = \"db-1\"\n", "names no library_set")]
    [TestCase("library_set = \"lib-1\"\n", "names no database_set")]
    [TestCase("database_set = \"db-1\"\nlibrary_set = \"lib-1\"\n", "1 of 1 file(s) of library set lib-1 do not match")]
    public async Task ASearchWorkerStartsOnlyOnTheReleasesCheckedSets(string sets, string why)
    {
        var (runner, dir, share) = SearchWorker(sets);
        if (why.Contains("do not match")) File.WriteAllText(Path.Combine(dir, "spectral_libraries", "registry.json"), "{\"changed\": true}");
        share.WriteAssignments(new[] { Assign(share, "PXD000871") });
        runner.FetchWholeForTest = (e, p, ct) => throw new AssertionException("nothing is fetched by a worker that did not start");
        await runner.RunAsync(Array.Empty<QueueEntry>(), CancellationToken.None);
        Assert.That(Log(dir), Does.Contain("search worker: not starting").And.Contain(why));
        Assert.That(share.Heartbeat().State, Does.StartWith("not started"));
    }

    // Decision 0157: with nothing to search it probes, and then searches the same deposit whole when the pass comes back to it.
    [TestCase("passed")]
    [TestCase("excluded_dia")]
    public async Task AProbeAssignmentIsHandedBackAsAProbePackageWithoutRaws(string outcome)
    {
        const string acc = "PXD000851";
        var (runner, dir, share) = SearchWorker();
        // It searched this deposit whole once: nothing of that may travel back as the probe's.
        runner.Record(acc, ("status", "handed_off"), ("handed_off_attempt", 1), ("handed_off_assigned_utc", "2026-12-01T00:00:00Z"), ("worker_assigned_utc", "2026-12-01T00:00:00Z"),
            ("psms_1pct", 5), (BatchRunner.RouteClassesKey, new JsonArray("phospho")));
        share.WriteAssignments(new[] { new WorkerShare.Assignment(acc, "Human", 2, "2026-12-14T00:00:00Z", "t", Probe: true) });
        var calls = new List<string>();
        int probes = 0;
        runner.ProbeForTest = (e, ct) =>
        {
            Assert.That(e.Organism, Is.EqualTo("human"));
            Directory.CreateDirectory(Runs(dir, acc, "02_fetch", "spectra"));
            File.WriteAllText(Runs(dir, acc, "02_fetch", "spectra", "r1.raw"), "raw bytes");
            if (++probes == 1) { runner.Record(acc, ("status", "probe_fetch_unavailable"), ("unavailable_passes", 1)); return Task.FromResult<Profile?>(null); }
            runner.Record(acc, ("status", outcome == "passed" ? "probing" : outcome), ("profile", "label-free-dda@1"));
            return Task.FromResult(outcome == "passed" ? Profiles["label-free-dda@1"] : null);
        };
        runner.FetchWholeForTest = Fetch(runner, dir, calls);
        runner.SearchForTest = Search(runner, dir, calls);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        var run = runner.RunAsync(Array.Empty<QueueEntry>(), cts.Token);
        await Until(() => share.ReadyPackages().Count == 1 && Log(dir).Contains("PROBE FILES deleted"), cts.Token);
        var (pkg, problems) = WorkerShare.Verify(Path.Combine(share.Deposits, acc));
        Assert.Multiple(() =>
        {
            Assert.That(problems, Is.Empty);
            Assert.That((pkg!.Outcome, pkg.Attempt, probes), Is.EqualTo((outcome, 2, 2)), "a probe PRIDE could not finish is tried again");
            Assert.That(pkg.Entry["unavailable_passes"]!.GetValue<int>(), Is.EqualTo(1), "within one assignment the entry goes on");
            Assert.That((pkg.Entry["psms_1pct"], pkg.Entry[BatchRunner.RouteClassesKey]), Is.EqualTo(((JsonNode?)null, (JsonNode?)null)));
            Assert.That(Directory.EnumerateFiles(share.Deposits, "*.raw", SearchOption.AllDirectories), Is.Empty);
            Assert.That(Directory.EnumerateFiles(Runs(dir, acc), "*.raw", SearchOption.AllDirectories), Is.Empty);
        });
        // The controller takes it in and leaves the whole search here.
        WorkerShare.DeleteTree(pkg!.Dir);
        share.WriteAssignments(new[] { Assign(share, acc, utc: "2026-12-14T09:00:00Z") });
        await Until(() => share.ReadyPackages().Count == 1, cts.Token);
        File.WriteAllText(share.StopFile, "test");
        await run;
        Assert.That(calls, Is.EqualTo(new[] { $"fetch {acc}", $"search {acc}" }));
        Assert.That(WorkerShare.IsProbe(Path.Combine(share.Deposits, acc)), Is.False);
    }

    // ------------------------------------------------------------------ decision 0167: a failure keeps its files until someone has looked

    /// <summary>Two raws and a calibrated one: what a failed whole search leaves behind.</summary>
    private static void TwoMoreSpectra(string dir, string acc)
    {
        File.WriteAllText(Runs(dir, acc, "02_fetch", "spectra", "r2.raw"), "good bytes");
        Directory.CreateDirectory(Runs(dir, acc, "04_search", "mm", "Task1CalibrationTask"));
        File.WriteAllText(Runs(dir, acc, "04_search", "mm", "Task1CalibrationTask", "r2-calib.mzML"), "calibrated");
    }

    // PXD023823, 2026-12-30: one unreadable file of 228, and the other 227 were deleted a minute after the hand-off.
    [Test]
    public async Task AFailedDepositsFilesStayThroughARetrysProbeAndGoOnlyWhenThatFailureIsReleased()
    {
        const string acc = "PXD000861";
        var (runner, dir, share) = SearchWorker();
        share.WriteAssignments(new[] { Assign(share, acc) });
        var calls = new List<string>();
        runner.FetchWholeForTest = Fetch(runner, dir, calls);
        runner.SearchForTest = Search(runner, dir, calls, status: "search_failed", during: e => TwoMoreSpectra(dir, acc));
        runner.ProbeForTest = (e, ct) => { runner.Record(acc, ("profile", "label-free-dda@1")); return Task.FromResult<Profile?>(Profiles["label-free-dda@1"]); };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        int Raws() => Directory.Exists(Runs(dir, acc)) ? Directory.EnumerateFiles(Runs(dir, acc), "*.raw", SearchOption.AllDirectories).Count() : 0;
        void TakeIn() => WorkerShare.DeleteTree(Path.Combine(share.Deposits, acc));

        var run = runner.RunAsync(Array.Empty<QueueEntry>(), cts.Token);
        await Until(() => share.ReadyPackages().Count == 1, cts.Token);
        Assert.That(Directory.EnumerateFiles(share.Deposits, "*.mzML", SearchOption.AllDirectories), Is.Empty, "a failed search's spectra stay with the worker");
        TakeIn();
        share.WriteAssignments(Array.Empty<WorkerShare.Assignment>());
        await Until(() => share.ReadKept().Count == 1, cts.Token);
        var first = share.ReadKept().Single();
        Assert.That((first.Accession, first.Files, first.Why, first.Path), Is.EqualTo((acc, 3, "its whole search ended as search_failed", Runs(dir, acc))));
        Assert.That(Raws(), Is.EqualTo(2));

        // A person retries it: it is probed again, and by this very worker.
        share.WriteAssignments(new[] { new WorkerShare.Assignment(acc, "Human", 2, "2026-12-14T05:00:00Z", "t", Probe: true) });
        await Until(() => share.ReadyPackages().Count == 1 && Log(dir).Contains($"{acc} HANDED OFF (passed"), cts.Token);
        TakeIn();
        Assert.That((Raws(), share.ReadKept().Count), Is.EqualTo((2, 1)), "the probe's hand-off deletes nothing that was kept");

        // And left here whole again: the last output goes aside, and it fails once more.
        share.WriteAssignments(new[] { Assign(share, acc, utc: "2026-12-14T09:00:00Z") });
        await Until(() => share.ReadyPackages().Count == 1, cts.Token);
        Assert.That(Directory.EnumerateDirectories(Runs(dir, acc), "04_search.failed-*").Count(), Is.EqualTo(1));
        Assert.That(Directory.EnumerateDirectories(Path.Combine(share.Deposits, acc), "04_search.failed-*"), Is.Empty, "an earlier failure does not travel again");
        TakeIn();
        share.WriteAssignments(Array.Empty<WorkerShare.Assignment>());
        await Until(() => share.ReadKept().SingleOrDefault() is { } k && k.Utc != first.Utc, cts.Token);

        Assert.That(share.Release(first, "the first failure"), Is.True);
        await Task.Delay(300, cts.Token);
        Assert.That(Raws(), Is.EqualTo(2), "a release is for one failure, not for a later one");
        var second = share.ReadKept().Single();
        Assert.That((share.Release(second, "excluded"), share.Release(second, "again")), Is.EqualTo((true, false)));
        await Until(() => !Directory.Exists(Runs(dir, acc)), cts.Token);
        await Until(() => share.ReadKept().Count == 0, cts.Token);
        File.WriteAllText(share.StopFile, "test");
        await run;
        Assert.That(Log(dir), Does.Contain($"{acc} local folder KEPT (its whole search ended as search_failed): 3 spectra file(s)")
            .And.Contain($"{acc} local folder deleted (released: excluded)"));
    }

    // Two hours without a heartbeat take a deposit back; what the worker had downloaded was deleted when it came back.
    [TestCase("fetched", true)]
    [TestCase("fetched", false)]
    [TestCase("probing", true)]
    public async Task ATakenBackSearchKeepsItsDownloadAndATakenBackProbeDoesNot(string status, bool downloaded)
    {
        const string acc = "PXD000862";
        var (runner, dir, share) = SearchWorker();
        runner.Record(acc, ("status", status), ("worker_assigned_utc", "2026-12-14T00:00:00Z"));
        Directory.CreateDirectory(Runs(dir, acc, "02_fetch", "spectra"));
        if (downloaded) File.WriteAllText(Runs(dir, acc, "02_fetch", "spectra", "r1.raw"), "raw bytes");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var run = runner.RunAsync(Array.Empty<QueueEntry>(), cts.Token);
        bool keeps = status == "fetched" && downloaded;
        await Until(() => keeps ? share.ReadKept().Count == 1 : !Directory.Exists(Runs(dir, acc)), cts.Token);
        File.WriteAllText(share.StopFile, "test");
        await run;
        Assert.That(Directory.Exists(Runs(dir, acc)), Is.EqualTo(keeps));
        if (keeps) Assert.That(share.ReadKept().Single().Why, Is.EqualTo("the controller took it back while it was fetched"));
    }

    [Test]
    public async Task AWorkerThatStopsAtTheDiskFloorSaysWhatItKeeps()
    {
        const string acc = "PXD000863";
        var (_, dir, share) = SearchWorker();
        string file = Path.Combine(dir, "machine.toml");
        File.WriteAllText(file, File.ReadAllText(file).Replace("min_free_gb = 0", "min_free_gb = 999999999"));
        var runner = new BatchRunner(QuestionLoader.Load(share.QuestionFile), Profiles, Machine.Load(file), new Files(), new FakeSearch(), "2026-12-14");
        Directory.CreateDirectory(Runs(dir, acc));
        runner.Record(acc, (BatchRunner.KeptKey, new JsonObject { ["utc"] = "u", ["why"] = "w", ["files"] = 227, ["gb"] = 63.0 }));
        await runner.RunAsync(Array.Empty<QueueEntry>(), CancellationToken.None);
        Assert.That(Log(dir), Does.Contain($"floor: stopping; 63.00 GB is kept for a person's decision ({acc})"));
    }

    [Test]
    public void AKeptListOrAReleaseThatDoesNotReadFreesNothing()
    {
        var (_, _, share) = SearchWorker();
        Assert.That((share.ReadKept().Count, share.Released().Count), Is.EqualTo((0, 0)));
        share.WriteKept(Array.Empty<WorkerShare.KeptFolder>());
        Assert.That(File.Exists(Path.Combine(share.SearchDir, "kept.json")), Is.False, "a worker that keeps nothing writes no list");
        Directory.CreateDirectory(share.SearchDir);
        File.WriteAllText(Path.Combine(share.SearchDir, "kept.json"), "[{");
        File.WriteAllText(Path.Combine(share.SearchDir, "released.tsv"), "accession\tkept_utc\treleased_utc\twhy\r\nPXD1\tu\tr\tdone\r\nnot a row\nPXD2\tu\tr\thalf writ");
        Assert.That(share.ReadKept(), Is.Empty);
        Assert.That(share.Released().Keys, Is.EqualTo(new[] { ("PXD1", "u") }));
    }
}
