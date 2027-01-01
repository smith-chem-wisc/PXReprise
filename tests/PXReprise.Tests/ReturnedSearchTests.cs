using System.Text.Json.Nodes;
using PXReprise.Batch;
using PXReprise.Config;
using PXReprise.Fetch;
using PXReprise.Search;
using UsefulProteomicsDatabases;

namespace PXReprise.Tests;

/// <summary>
/// Decision 0115: the controller takes a search worker's finished search in, makes it its own, and delivers it as one
/// searched here; what it cannot use it gives back or searches itself.
/// </summary>
public class ReturnedSearchTests
{
    private const string Acc = "PXD000981";
    private static string Self => PXReprise.Provenance.RunRecord.Versions()["pxreprise"];
    private static string Question => TestSupport.MinimalQuestion.Replace("\"label-free-dda@1\", \"tmt-dda@1\"", "\"test-dda@1\"")
        + "\n[batch]\nrun_root = \"runs\"\nstate_dir = \"state\"\nqueue = \"queue.json\"\n[publish]\nmanifest = \"manifest.yaml\"\n";

    private sealed class Files : IPrideFiles
    {
        public Task<List<PrideArchiveFile>> ListFilesAsync(string a, CancellationToken ct) =>
            Task.FromResult(new List<PrideArchiveFile> { new() { FileName = "a.raw", FileSizeBytes = 1 }, new() { FileName = "b.raw", FileSizeBytes = 1 } });
        public Task<List<string>> ListFtpNamesAsync(string a, CancellationToken ct) => Task.FromResult(new List<string> { "a.raw", "b.raw" });
        public Task<string> DownloadAsync(PrideArchiveFile f, string dir, CancellationToken ct) => throw new InvalidOperationException("no downloads in this test");
    }

    private static string FakeBin
    {
        get
        {
            var test = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            return Path.Combine(test.Parent!.Parent!.Parent!.Parent!.FullName, "FakeMetaMorpheus", "bin", test.Parent.Name, test.Name);
        }
    }

    /// <summary>One machine: its work root with the databases, its own MetaMorpheus outside it, and its copy of the profile.</summary>
    private sealed record Box(string Root, Machine Machine, Profile Profile)
    {
        public string Run(params string[] rest) => Path.Combine(new[] { Root, "runs", Acc }.Concat(rest).ToArray());
        public string Log => File.ReadAllText(Path.Combine(Root, "state", "batch.log"));
    }

    private static Box MakeBox(string table)
    {
        string root = TestSupport.TempDir(), install = Path.Combine(TestSupport.TempDir(), "MetaMorpheus-1.1.11");
        Directory.CreateDirectory(install);
        foreach (string f in Directory.EnumerateFiles(FakeBin)) File.Copy(f, Path.Combine(install, Path.GetFileName(f)));
        TestSupport.WriteFile(Directory.CreateDirectory(Path.Combine(install, "Mods")).FullName, "Mods.txt",
            "ID   Acetylation\nTG   K\nMT   Common Biological\n//\nID   GG (Ubiquitination Site)\nTG   K\nMT   Trypsin Digested\n//\n");
        TestSupport.WriteFile(Directory.CreateDirectory(Path.Combine(install, "Contaminants")).FullName, "MetaMorpheusContaminants.xml",
            "<uniprot>\n<entry>\n<accession>P02769</accession>\n</entry>\n</uniprot>\n");
        TestSupport.WriteFile(Directory.CreateDirectory(Path.Combine(root, "db")).FullName, "proteome.xml", "<uniprot>\n<entry>\n<accession>Q8WZ42</accession>\n</entry>\n</uniprot>\n");
        var machine = Machine.Load(TestSupport.WriteFile(root, "machine.toml",
            $"work_root = '{root}'\ndatabase_dir = '{Path.Combine(root, "db")}'\nmin_free_gb = 0\nmax_threads = 4\npass_wait_minutes = 0.002\n"
            + $"[metamorpheus]\n\"1.1.11\" = '{Path.Combine(install, "CMD.dll")}'\n{table}"));
        return new Box(root, machine, ProfileLoader.Load(TestSupport.WriteFile(root, "profile.toml", """
            id = "test-dda"
            version = 1
            [accepts]
            acquisition = ["dda"]
            [engine]
            metamorpheus = "1.1.11"
            tasks = ["Calibration", "Gptmd", "Search"]
            spectral_library = true
            [databases.human]
            proteome = "proteome.xml"
            taxon = 9606
            [contaminants]
            panel = "MetaMorpheusContaminants.xml"
            [quant]
            method = "flashlfq"
            mbr = true
            [deposit]
            max_files = 60
            [qc]
            ms2_analyzer = "orbitrap"
            """)));
    }

    private static BatchRunner Runner(Box box, string question) =>
        new(QuestionLoader.Load(question), new Dictionary<string, Profile> { [box.Profile.Key] = box.Profile }, box.Machine, new Files(), new FakeSearch(), "2026-12-15")
        {
            WorkerPoll = TimeSpan.FromMilliseconds(50), HeartbeatEvery = TimeSpan.FromMilliseconds(50),
        };

    /// <summary>The controller, its share with a release that names a database set, and what it did itself.</summary>
    private sealed record Controller(Box Box, BatchRunner Runner, WorkerShare Share, List<string> Did)
    {
        public JsonNode Entry => Runner.State()["datasets"]![Acc]!;
        public string Status => Entry["status"]!.GetValue<string>();
        public void Stop() => File.WriteAllText(Path.Combine(Box.Root, "state", "STOP"), "test");
        public Task Go(CancellationToken ct) => Runner.RunAsync(new[] { new QueueEntry(Acc, "t", "human") }, ct);
    }

    private static Controller MakeController(string librarySet = "", string? name = null)
    {
        string root = Path.Combine(TestSupport.TempDir(), "share");
        var share = new WorkerShare(root, WorkerConfig.SearchRole, name);
        var box = MakeBox($"[workers]\nshare = '{root}'\ngap = 99\nsearch_window = 1\n{(name is null ? "" : $"search_workers = ['{name}', 'beefyboy']\n")}");
        Directory.CreateDirectory(share.Control);
        WorkerShare.CopyTree(Path.Combine(box.Root, "db"), Path.Combine(share.DatabaseSets, "db-1"));
        Sha256Sums.Write(Path.Combine(share.DatabaseSets, "db-1"));
        File.WriteAllText(share.CurrentFile, $"generation = 1\npxreprise = \"{Self}\"\ndatabase_set = \"db-1\"\n{librarySet}");
        share.WriteHeartbeat(new JsonObject { ["state"] = "searching" });
        var runner = Runner(box, TestSupport.WriteFile(box.Root, "question.toml", Question));
        var did = new List<string>();
        runner.ProbeForTest = (e, ct) =>
        {
            lock (did) did.Add("probe");
            Directory.CreateDirectory(box.Run("02_fetch", "spectra"));
            File.WriteAllText(box.Run("02_fetch", "spectra", "a.raw"), "x");
            File.WriteAllText(box.Run("02_fetch", "fetch_manifest.json"), "{\"files\": []}");
            return Task.FromResult<Profile?>(box.Profile);
        };
        runner.FetchWholeForTest = (e, p, ct) => { lock (did) did.Add("fetch"); runner.Record(e.Accession, ("status", "fetched")); return Task.FromResult(true); };
        runner.SearchForTest = (e, p, ct) => { lock (did) did.Add("search"); runner.Record(e.Accession, ("status", "skipped_test")); return Task.CompletedTask; };
        return new Controller(box, runner, share, did);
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

    private static CancellationTokenSource Limit() => new(TimeSpan.FromSeconds(120));

    /// <summary>A real MetaMorpheus search task's folder, its PSM table cut to <paramref name="rows"/> rows.</summary>
    private static string SearchTask(int rows)
    {
        string dir = Path.Combine(TestSupport.TempDir(), "Task3SearchTask");
        WorkerShare.CopyTree(LibraryFromPsmsTests.Task, dir);
        File.WriteAllLines(Path.Combine(dir, "AllPSMs.psmtsv"), File.ReadLines(Path.Combine(LibraryFromPsmsTests.Task, "AllPSMs.psmtsv")).Take(rows + 1).ToList());
        return dir;
    }

    // Two machines with different folders. The worker runs the engine's own search stage on the fake MetaMorpheus, which
    // replays a real search task's tables, reading a frozen library; the controller takes the search in.
    [Test]
    public async Task ASearchRunOnAnotherMachineIsDeliveredAsOneRunHere()
    {
        var c = MakeController();
        string chains = c.Box.Machine.SpectralLibraryRoot;
        var cleaning = LibraryCleaning.For(c.Box.Profile, c.Box.Machine.CmdFor("1.1.11"), new[] { Path.Combine(c.Box.Root, "db", "proteome.xml") });
        SpectralLibrary.GrowFromPsms(chains, "human", SearchTask(20), "r/1", "PXD000001", "1.1.11", cleaning, Array.Empty<string>(), null);
        string set = c.Share.PublishLibraries(chains, "test", DateTime.UtcNow).Name;
        File.AppendAllText(c.Share.CurrentFile, $"library_set = \"{set}\"\n");
        // Another search registered here after the set was frozen: the returned one's spectra go onto v2, not onto the v1 it read.
        SpectralLibrary.GrowFromPsms(chains, "human", SearchTask(30), "r/2", "PXD000002", "1.1.11", cleaning, Array.Empty<string>(), null);

        var w = MakeBox($"[worker]\nshare = '{c.Share.Root}'\nrun_root = 'runs'\nstate_dir = 'state'\nrole = 'search'\n");
        WorkerShare.CopyTree(Path.Combine(c.Share.LibrarySets, set), w.Machine.SpectralLibraryRoot);
        using var cts = Limit();
        Environment.SetEnvironmentVariable("FAKE_MM_REPLAY", LibraryFromPsmsTests.Task);
        try
        {
            var here = c.Go(cts.Token);
            await Until(() => c.Share.ReadAssignments().Count == 1, cts.Token);
            var worker = Runner(w, c.Share.QuestionFile);
            worker.FetchWholeForTest = (e, p, ct) =>
            {
                Directory.CreateDirectory(w.Run("02_fetch", "spectra"));
                foreach (string f in new[] { "a.raw", "b.raw" }) File.WriteAllText(w.Run("02_fetch", "spectra", f), "x");
                File.WriteAllText(w.Run("02_fetch", "fetch_manifest.json"),
                    "{\"accession\": \"" + Acc + "\", \"files\": [{\"name\": \"a.raw\", \"pride_size_bytes\": 1, \"local_size_bytes\": 1}, {\"name\": \"b.raw\", \"pride_size_bytes\": 1, \"local_size_bytes\": 1}]}");
                worker.Record(Acc, ("status", "fetched"), ("n_raw", 2));
                return Task.FromResult(true);
            };
            worker.SearchForTest = async (e, p, ct) =>
            {
                string qc = Directory.CreateDirectory(w.Run("02b_qc")).FullName;
                TestSupport.WriteFile(qc, "qc_report.json", """{"a.raw":{"pass":true,"ms2":150},"b.raw":{"pass":true,"ms2":150}}""");
                var o = await SearchStage.RunAsync(new SearchRequest(p, "human", w.Machine, w.Run("02_fetch", "spectra"), w.Run("04_search"), qc,
                    Array.Empty<string>(), Array.Empty<string>(), "2026-12-15", Acc, LibraryReadOnly: true), ct);
                File.SetAttributes(w.Run("04_search", "metamorpheus.log"), FileAttributes.ReadOnly);   // as a search leaves its SDRF
                worker.Record(Acc, ("status", o.Success ? "searched" : "search_failed"), ("psms_1pct", o.Psms1Pct));
                worker.TidyForHandOff(Acc, o.Success);
            };
            var there = worker.RunAsync(Array.Empty<QueueEntry>(), cts.Token);
            await here;
            await Until(() => !Directory.Exists(w.Run()), cts.Token);
            File.WriteAllText(c.Share.StopFile, "test");
            await there;
        }
        finally { Environment.SetEnvironmentVariable("FAKE_MM_REPLAY", null); }

        var prov = JsonNode.Parse(File.ReadAllText(c.Box.Run("04_search", "provenance.json")))!.AsObject();
        var library = prov["spectral_library"]!;
        var where = prov[ReturnedSearch.WorkerKey]!;
        string workersOwn = File.ReadAllText(c.Box.Run("00_worker", "search_provenance.json"));
        var elsewhere = new List<string>();
        void Look(string at, JsonNode? n)
        {
            if (n is JsonObject o) foreach (var (k, v) in o) Look($"{at}/{k}", v);
            else if (n is JsonArray a) foreach (var v in a) Look(at, v);
            else if (n is JsonValue v && v.TryGetValue<string>(out var s) && s.Contains(Path.GetFileName(w.Root))) elsewhere.Add(at);
        }
        foreach (var (k, v) in prov) if (k is not ("worker" or "commands" or "params" or "notes")) Look(k, v);
        Assert.Multiple(() =>
        {
            Assert.That(c.Did, Is.EqualTo(new[] { "probe" }), "nothing is fetched or searched here");
            Assert.That((c.Status, c.Entry["searched_by"]!.GetValue<string>(), (int)c.Entry["psms_1pct"]!), Is.EqualTo(("searched", Environment.MachineName, 58)));
            Assert.That(c.Entry["search_outcome"], Is.Null, "the worker's bookkeeping is not taken");
            Assert.That(elsewhere, Is.Empty, "every path the record names is this machine's");
            Assert.That(where["work_root"]!.GetValue<string>(), Is.EqualTo(w.Root));
            Assert.That(workersOwn, Does.Contain(Path.GetFileName(w.Root)).And.Not.Contain("\"worker\""), "the worker's own record is kept as it wrote it");
            foreach (var i in prov["inputs"]!.AsArray().Where(i => ReturnedSearch.IsDatabase(i!["path"]!.GetValue<string>())))
                Assert.That(WorkerShare.Sha256(Path.Combine(c.Box.Root, i!["path"]!.GetValue<string>())), Is.EqualTo(i["sha256"]!.GetValue<string>()), $"{i["path"]} is here");
            Assert.That(prov["inputs"]!.AsArray().Count(i => ReturnedSearch.IsDatabase(i!["path"]!.GetValue<string>())), Is.EqualTo(2), "the proteome and the contaminants");

            Assert.That((library["mode"]!.GetValue<string>(), (int)library["parent_version"]!), Is.EqualTo(("read", 1)), "what the worker's search read");
            Assert.That(((int)library["written"]!["version"]!, (int)library["written"]!["parent_version"]!), Is.EqualTo((3, 2)), "built on the chain's newest");
            Assert.That((int)library["built_from_psms"]!["added"]!, Is.GreaterThan(0));
            Assert.That((int)library["written"]!["n_spectra"]!, Is.EqualTo(48), "every precursor of the whole table");
            Assert.That(Directory.EnumerateFiles(c.Box.Run("04_search"), "*.msp", SearchOption.AllDirectories), Is.Empty, "the file built is not kept twice");
            Assert.That(SpectralLibrary.ReadRegistry(w.Machine.SpectralLibraryRoot)["organisms"]!["human"]!["versions"]!.AsArray(), Has.Count.EqualTo(1), "the worker never writes one");

            Assert.That(Directory.EnumerateFiles(c.Box.Run(), "*.raw", SearchOption.AllDirectories), Is.Empty, "the probe's raw files go");
            Assert.That(Directory.Exists(c.Box.Run("00_worker", "before_search")), Is.True, "the probe's fetch record is kept");
            Assert.That(Directory.Exists(c.Box.Run("05_qc")), Is.True, "the stages after a search run here");
            Assert.That(File.ReadAllText(Path.Combine(c.Box.Root, "manifest.yaml")), Does.Contain($"accession: {Acc}"), "and it is delivered");
            Assert.That(c.Share.ReadAssignments(), Is.Empty);
            Assert.That(c.Share.ReadyPackages(), Is.Empty);
            Assert.That(w.Log, Does.Contain($"{Acc} local folder deleted (the controller has its package)"), "read-only files and all");
            Assert.That(c.Box.Log, Does.Contain($"{Acc} SEARCH taken in from").And.Contain($"{Acc} LIBRARY human v3 built here from the returned search's PSMs, on v2 (the search read v1)"));
        });
    }

    // ------------------------------------------------------------------ packages written by hand

    private static JsonObject Provenance(Box box) => new()
    {
        ["roots"] = new JsonObject { ["work_root"] = @"W:\pxr" }, ["host"] = new JsonObject { ["node"] = "BEEFY" }, ["success"] = true,
        ["params_file"] = new JsonObject { ["path"] = $@"W:\pxr\runs\{Acc}\04_search\params.json" },
        ["tools"] = new JsonObject { ["MetaMorpheus"] = new JsonObject { ["expected_release"] = "1.1.11" } },
        ["inputs"] = new JsonArray(
            new JsonObject { ["path"] = $"runs/{Acc}/02_fetch/spectra/a.raw", ["root"] = "work_root", ["sha256"] = "gone with the raws" },
            new JsonObject { ["path"] = "db/proteome.xml", ["root"] = "work_root", ["sha256"] = WorkerShare.Sha256(Path.Combine(box.Root, "db", "proteome.xml")) },
            new JsonObject { ["path"] = @"W:\other\a-list.txt", ["sha256"] = "0000" }),
        ["outputs"] = new JsonArray(),
        ["experimental_design"] = new JsonObject { ["sdrf"] = $@"W:\pxr\runs\{Acc}\04_search\design\x.sdrf.tsv", ["files"] = 2 },
    };

    /// <summary>A deposit assigned to the search worker by an earlier driver, and the worker's package for it.</summary>
    private static string Returned(Controller c, string outcome = "searched", Action<JsonObject>? provenance = null, Action<JsonObject>? ready = null, string status = BatchRunner.SearchAssignedStatus,
        int refusals = 0)
    {
        string assigned = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'");
        c.Runner.Record(Acc, ("status", status), ("title", "t"), ("organism", "human"), ("worker_organism", "human"), ("profile", "test-dda@1"), ("worker_attempt", 1),
            ("assigned_utc", assigned), ("search_refusals", refusals), ("search_worker_raws", new JsonObject { ["a.raw"] = 1, ["b.raw"] = 1 }));
        string run = Path.Combine(TestSupport.TempDir(), Acc);
        foreach (string d in new[] { "02_fetch", "02b_qc", "04_search" }) Directory.CreateDirectory(Path.Combine(run, d));
        File.WriteAllText(Path.Combine(run, "02_fetch", "fetch_manifest.json"), "{\"files\": [{\"name\": \"a.raw\", \"local_size_bytes\": 1}, {\"name\": \"b.raw\", \"local_size_bytes\": 1}]}");
        File.WriteAllText(Path.Combine(run, "02b_qc", "qc_report.json"), "{\"a.raw\": {\"pass\": true}, \"b.raw\": {\"pass\": true}}");
        var prov = Provenance(c.Box);
        provenance?.Invoke(prov);
        File.WriteAllText(Path.Combine(run, "04_search", "provenance.json"), prov.ToJsonString());
        File.SetAttributes(Path.Combine(run, "04_search", "provenance.json"), FileAttributes.Normal);
        var meta = new JsonObject
        {
            ["outcome"] = outcome, ["profile"] = "test-dda@1", ["attempt"] = 1, ["machine"] = "BEEFY", ["pxreprise"] = Self, ["generation"] = 1, ["assigned_utc"] = "2026-12-14T00:00:00Z",
            ["database_set"] = "db-1", ["database_set_identity"] = Sha256Sums.Identity(Path.Combine(c.Share.DatabaseSets, "db-1", Sha256Sums.FileName)),
            ["question_identity"] = null,
        };
        // The question the driver publishes at its start is this one, so its identity is known before.
        c.Share.PublishQuestion(Path.Combine(c.Box.Root, "question.toml"), Array.Empty<string>(), Array.Empty<string>());
        meta["question_identity"] = c.Share.QuestionIdentity();
        ready?.Invoke(meta);
        return c.Share.WritePackage(run, Acc, new JsonObject { ["status"] = outcome, ["detail"] = outcome == "searched" ? null : "said so", ["organism"] = "HUMAN", ["psms_1pct"] = 7 },
            new[] { $"2026-12-15T00:00:00Z\t{Acc}\twaiting_species\tq\twhy\tchoices", "another line" }, meta, withRaw: false);
    }

    private static async Task Run(Controller c, Func<bool> until)
    {
        using var cts = Limit();
        var run = c.Go(cts.Token);
        await Until(() => run.IsCompleted || until(), cts.Token);
        Assert.That(until(), Is.True, "before the driver ended");
        c.Stop();
        await run;
    }

    /// <summary>Another deposit the search worker still has, so the driver keeps looking.</summary>
    private static void StillOut(Controller c) => c.Runner.Record("PXD000982", ("status", BatchRunner.SearchAssignedStatus),
        ("assigned_utc", DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'")), ("search_worker_raws", new JsonObject { ["z.raw"] = 5 }));

    [TestCase("build", "it was searched by pxreprise 0.0.1")]
    [TestCase("question", "under another copy of the question (another)")]
    [TestCase("databases", "not db-1")]
    [TestCase("damaged", "it fails its check: 04_search/provenance.json")]
    public async Task APackageOfAnotherReleaseOrADamagedOneIsAssignedAgainAndTheThirdTimeSearchedHere(string what, string why)
    {
        foreach (int refusals in new[] { 0, 2 })
        {
            var c = MakeController();
            string dir = Returned(c, refusals: refusals, ready: r =>
            {
                if (what == "build") r["pxreprise"] = "0.0.1+other";
                if (what == "question") r["question_identity"] = "another";
                if (what == "databases") r["database_set_identity"] = new string('0', 64);
            });
            if (what == "damaged") File.AppendAllText(Path.Combine(dir, "04_search", "provenance.json"), " ");
            string before = c.Entry["assigned_utc"]!.GetValue<string>();
            await Run(c, () => refusals == 0 ? c.Share.ReadAssignments().SingleOrDefault()?.Attempt == 2 : c.Did.Contains("search"));
            Assert.That(c.Box.Log, Does.Contain(why));
            Assert.That(Directory.EnumerateDirectories(c.Share.Deposits).Select(Path.GetFileName).Single(), Does.StartWith($"{Acc}.rejected-"));
            if (refusals == 0) Assert.That((c.Status, (int)c.Entry["search_refusals"]!, c.Entry["assigned_utc"]!.GetValue<string>() != before),
                Is.EqualTo((BatchRunner.SearchAssignedStatus, 1, true)), "a new assignment, which the worker tells by its time");
            else Assert.That(c.Entry[BatchRunner.SearchHereKey]!.GetValue<string>(), Does.Contain(why));
        }
    }

    // PXD014416, 2026-12-24: LabAdmin's search of five hours was refused at the start of 1.4.2, which 1.4.0 had assigned.
    [TestCase("nothing", null)]
    [TestCase("the build it ran", "it was searched by pxreprise 0.0.1")]
    [TestCase("the question it ran under", "it was searched by pxreprise 0.0.1")]
    [TestCase("what the question says of it", "it was searched by pxreprise 0.0.1")]
    public async Task ASearchMadeAsAnEarlierReleaseAssignedItIsTakenInUnlessSomethingDiffers(string differs, string? why)
    {
        var c = MakeController();
        Returned(c, ready: r => { r["pxreprise"] = "0.0.1+other"; r["question_identity"] = "the older question"; });
        c.Runner.Record(Acc, (BatchRunner.SearchBuildKey, differs == "the build it ran" ? "0.0.2+another" : "0.0.1+other"),
            (BatchRunner.SearchQuestionKey, differs == "the question it ran under" ? "another question" : "the older question"),
            (BatchRunner.SearchQuestionStampKey, differs == "what the question says of it" ? "said something else" : c.Runner.SearchQuestionStamp(Acc)));
        await Run(c, () => why is null ? c.Status == "searched" : c.Share.ReadAssignments().SingleOrDefault()?.Attempt == 2);
        Assert.That(c.Did, Is.Empty, "nothing is searched here");
        if (why is null) Assert.That(c.Box.Log, Does.Contain($"{Acc} SEARCH taken in from BEEFY").And.Not.Contain("REFUSED"));
        else
        {
            Assert.That(c.Box.Log, Does.Contain(why));
            Assert.That(c.Entry[BatchRunner.SearchBuildKey]!.GetValue<string>(), Is.EqualTo(Self), "assigned again, under this release");
        }
    }

    // The driver was told to stop. A search handed back before it ends is its own to deliver, not the next release's to refuse.
    [TestCase("while a deposit is prepared")]
    [TestCase("while the last search runs")]
    [TestCase("while the last search runs, the queue at its end")]
    [TestCase("just before the driver ends")]
    public async Task ASearchHandedBackWhileTheDriverStopsIsTakenIn(string when)
    {
        const string other = "PXD000983";
        var c = MakeController();
        using var cts = Limit();
        if (when == "just before the driver ends") c.Runner.WorkerPoll = TimeSpan.FromHours(1);   // no look on the way
        async Task StopAndHandBack()
        {
            c.Stop();
            Returned(c);
            if (when != "just before the driver ends") await Until(() => c.Status == "searched", cts.Token);
        }
        c.Runner.Record(other, (BatchRunner.SearchHereKey, "its time ran out"));
        c.Runner.ProbeForTest = async (e, ct) =>
        {
            if (!when.StartsWith("while the last search runs")) await StopAndHandBack();
            return c.Box.Profile;
        };
        c.Runner.SearchForTest = async (e, p, ct) =>
        {
            if (when.EndsWith("its end")) await Task.Delay(500, ct);   // the walk has found nothing more to start by then, and STOP comes later
            await StopAndHandBack();
            c.Runner.Record(e.Accession, ("status", "skipped_test"));
        };

        await c.Runner.RunAsync(new[] { new QueueEntry(other, "t", "human") }, cts.Token);

        Assert.That(c.Status, Is.EqualTo("searched"));
        Assert.That(File.ReadAllText(Path.Combine(c.Box.Root, "manifest.yaml")), Does.Contain($"accession: {Acc}"), "and delivered");
    }

    [TestCase("metamorpheus", "it ran MetaMorpheus 1.1.10, and test-dda@1 names 1.1.11")]
    [TestCase("no metamorpheus", "it ran MetaMorpheus (not said)")]
    [TestCase("no roots", "its record does not read (NullReferenceException")]
    [TestCase("raws", "1 raw file(s) are not as they were listed at its assignment: b.raw")]
    [TestCase("database", "the database W:/pxr/db/proteome.xml is not on this machine with the same bytes")]
    [TestCase("contaminants", "the database W:/engine/lists/panel.xml is not on this machine with the same bytes")]
    [TestCase("library", "the library it read, W:/pxr/spectral_libraries/human/human.v001.msp, is no version of this machine's chain")]
    [TestCase("folder", "which is not runs/PXD000981/04_search under its work root")]
    [TestCase("fetch_failed", "BEEFY ended it as fetch_failed: said so")]
    [TestCase("assignment_refused", "BEEFY ended it as assignment_refused: said so")]
    public async Task ASearchThisMachineCannotUseIsSearchedHereAtOnce(string what, string why)
    {
        var c = MakeController();
        Returned(c, outcome: what is "fetch_failed" or "assignment_refused" ? what : "searched", provenance: p =>
        {
            if (what == "metamorpheus") p["tools"]!["MetaMorpheus"]!["expected_release"] = "1.1.10";
            if (what == "no metamorpheus") p.Remove("tools");
            if (what == "no roots") p.Remove("roots");
            if (what == "database") p["inputs"]![1]!["sha256"] = "1111";
            if (what == "contaminants") p["inputs"]!.AsArray().Add(new JsonObject { ["path"] = @"W:\engine\lists\panel.xml", ["sha256"] = "2222" });
            if (what == "folder") p["params_file"]!["path"] = @"X:\elsewhere\04_search\params.json";
            if (what != "library") return;
            p["spectral_library"] = new JsonObject { ["organism"] = "human", ["library_in"] = @"W:\pxr\spectral_libraries\human/human.v001.msp" };
            p["inputs"]!.AsArray().Add(new JsonObject { ["path"] = "spectral_libraries/human/human.v001.msp", ["root"] = "work_root", ["sha256"] = "3333" });
        });

        if (what == "raws") c.Runner.Record(Acc, ("search_worker_raws", new JsonObject { ["a.raw"] = 1, ["b.raw"] = 2 }));
        await Run(c, () => c.Did.Contains("search"));
        Assert.That(c.Did, Is.EqualTo(new[] { "fetch", "search" }), "with no second probe");
        Assert.That(c.Entry[BatchRunner.SearchHereKey]!.GetValue<string>(), Does.Contain(why));
        Assert.That(c.Box.Log, Does.Contain("SEARCH PACKAGE NOT USED").And.Not.Contain("ASSIGNED"));
    }

    [TestCase("search_failed")]
    [TestCase("waiting_isobaric_design")]
    public async Task AnyOtherEndIsRecordedAsIfItHadEndedSoHere(string outcome)
    {
        var c = MakeController();
        Returned(c, outcome, provenance: p => p["success"] = false);
        await Run(c, () => c.Status == outcome);
        Assert.Multiple(() =>
        {
            Assert.That(c.Runner.Settled(Acc), Is.EqualTo(outcome), "settled, and not looked at again for a design it had");
            Assert.That((c.Entry["detail"]!.GetValue<string>(), c.Entry["organism"]!.GetValue<string>()), Is.EqualTo(("said so", "human")));
            Assert.That(File.Exists(c.Box.Run("04_search", "provenance.json")), Is.True, "its files are here for whoever looks");
            Assert.That(c.Box.Log, Does.Contain($"{Acc} DECISION NEEDED (waiting_species)").And.Contain($"{Acc} SEARCH PACKAGE taken in from BEEFY (attempt 1): {outcome}: said so"));
            Assert.That(c.Did, Is.Empty);
        });
    }

    [Test]
    public async Task APackageForAnotherProfileOrADepositTakenUpHereIsDeleted()
    {
        var other = MakeController();
        File.SetAttributes(Path.Combine(Returned(other, ready: r => r["profile"] = "test-dda@0"), "04_search", "provenance.json"), FileAttributes.ReadOnly);
        await Run(other, () => other.Box.Log.Contains("as assigned_to_search_worker under test-dda@1, not test-dda@0; package deleted"));
        Assert.That((other.Status, other.Share.ReadyPackages().Count), Is.EqualTo((BatchRunner.SearchAssignedStatus, 0)));

        var mine = MakeController();
        Returned(mine, status: "skipped_test");
        StillOut(mine);
        await Run(mine, () => mine.Box.Log.Contains("this machine has the deposit as skipped_test; package deleted"));
        Assert.That(mine.Share.ReadyPackages(), Is.Empty);
    }

    // The share is busy or away for a moment: the heartbeat does not read, and the worker's hours of work stay its own.
    [Test]
    public void AHeartbeatThatDoesNotReadTakesNothingBack()
    {
        var c = MakeController();
        StillOut(c);
        c.Runner.TendSearchWorker();
        File.WriteAllText(c.Share.HeartbeatFile, "{ half a hea");
        c.Runner.TendSearchWorker();
        Assert.That(c.Runner.State()["datasets"]!["PXD000982"]!["status"]!.GetValue<string>(), Is.EqualTo(BatchRunner.SearchAssignedStatus));
        c.Share.WriteHeartbeat(new JsonObject { ["state"] = "stopped: STOP" });
        c.Runner.TendSearchWorker();
        Assert.That(c.Runner.State()["datasets"]!["PXD000982"]!["status"]!.GetValue<string>(), Is.EqualTo(BatchRunner.ProbedByWorkerStatus), "one that says it stopped is believed");
    }

    // Taken back (the worker was cut off for a while), and its search arrives before this machine started on the deposit.
    [Test]
    public async Task ASearchThatArrivesAfterItsTakeBackIsUsedWhenNothingStartedHere()
    {
        var c = MakeController();
        Returned(c, status: BatchRunner.ProbedByWorkerStatus);
        StillOut(c);
        await Run(c, () => c.Status == "searched");
        Assert.That(c.Did, Is.Empty);
        Assert.That(c.Box.Log, Does.Contain($"{Acc} LIBRARY not grown: the search read none"));

        var refused = MakeController();
        Returned(refused, status: BatchRunner.ProbedByWorkerStatus, ready: r => r["pxreprise"] = "0.0.1+other");
        StillOut(refused);
        await Run(refused, () => refused.Did.Contains("search"));
        Assert.That(refused.Box.Log, Does.Not.Contain("assigned again"), "it is this machine's already");
    }

    // Taken back from labadmin when it went quiet and left to beefyboy, and then labadmin's package arrives.
    [TestCase("a good search", null)]
    [TestCase("another build", "it was searched by pxreprise 0.0.1")]
    [TestCase("no search it can use", "it ran MetaMorpheus 1.1.10")]
    [TestCase("a failed search", "BEEFY ended it as search_failed")]
    public async Task APackageForADepositAnotherSearchWorkerHasByNowIsUsedOrLeavesItAlone(string what, string? why)
    {
        var c = MakeController(name: "labadmin");
        new WorkerShare(c.Share.Root, WorkerConfig.SearchRole, "beefyboy").WriteHeartbeat(new JsonObject { ["state"] = "searching" });
        Returned(c, what == "a failed search" ? "search_failed" : "searched", ready: r => { if (what == "another build") r["pxreprise"] = "0.0.1+other"; },
            provenance: p => { if (what == "no search it can use") p["tools"]!["MetaMorpheus"]!["expected_release"] = "1.1.10"; });
        c.Runner.Record(Acc, (BatchRunner.SearchWorkerKey, "beefyboy"));
        string before = c.Entry["assigned_utc"]!.GetValue<string>();
        await Run(c, () => why is null ? c.Status == "searched" : c.Box.Log.Contains("SEARCH PACKAGE NOT USED"));
        Assert.That(c.Did, Is.Empty);
        Assert.That(c.Share.ReadyPackages(), Is.Empty);
        if (why is null) return;
        Assert.Multiple(() =>
        {
            Assert.That(c.Box.Log, Does.Contain(why).And.Contain("the deposit is left to the search worker beefyboy still"));
            Assert.That((c.Status, c.Entry["assigned_utc"]!.GetValue<string>(), (int)c.Entry["worker_attempt"]!, c.Entry[BatchRunner.SearchHereKey]),
                Is.EqualTo((BatchRunner.SearchAssignedStatus, before, 1, (JsonNode?)null)));
        });
    }

    // Something is in the way of the move: the package stays where it is, and the next look takes it in.
    [Test]
    public async Task APackageThatCannotBeMovedInIsTriedAgain()
    {
        var c = MakeController();
        Returned(c);
        Directory.CreateDirectory(c.Box.Run());
        File.WriteAllText(c.Box.Run("00_worker"), "in the way");
        await Run(c, () =>
        {
            if (File.Exists(c.Box.Run("00_worker")) && c.Box.Log.Contains("a returned search could not be taken in")) File.Delete(c.Box.Run("00_worker"));
            return c.Status == "searched";
        });
        Assert.That(c.Did, Is.Empty);
    }

    // The driver stopped while it made a returned search its own: the next start goes on, whatever was done.
    [Test]
    public async Task AReturnedSearchLeftHalfFinishedIsFinishedAtTheNextStart()
    {
        var c = MakeController();
        string dir = Returned(c, provenance: p =>
        {
            // A library whose version cannot be built: the search is delivered all the same.
            p["spectral_library"] = new JsonObject { ["organism"] = "human", ["library_in"] = null };
        });
        Directory.CreateDirectory(Path.Combine(dir, "04_search", "mm", "Task3SearchTask"));
        File.WriteAllText(Path.Combine(dir, "04_search", "mm", "Task3SearchTask", "results.txt"),
            "PEP filtering was requested, but PEP was not trained for 7 target PSMs (trypsin: 7), so those were filtered by q-value notch <= 0.01.\nAll target PSMs with pep q-value <= 0.01: 7\n");
        string held = c.Box.Run("00_worker", "search");
        Directory.CreateDirectory(c.Box.Run("00_worker"));
        Directory.Move(dir, held);
        Directory.Move(Path.Combine(held, "02_fetch"), c.Box.Run("02_fetch"));   // half unpacked
        c.Runner.Record(Acc, ("status", BatchRunner.SearchReturnedStatus));
        string database = Path.Combine(c.Box.Root, "db", "proteome.xml"), bytes = File.ReadAllText(database);
        File.Delete(database);

        await Run(c, () => c.Box.Log.Contains("could not be finished"));
        Assert.That(c.Status, Is.EqualTo(BatchRunner.SearchReturnedStatus), "a database is missing: left for the next start, never delivered without it");
        Assert.That(c.Did, Is.Empty, "nor taken up as a deposit still to search");
        Assert.That(File.Exists(Path.Combine(c.Box.Root, "manifest.yaml")), Is.False);

        File.WriteAllText(database, bytes);
        File.Delete(Path.Combine(c.Box.Root, "state", "STOP"));
        using var cts = Limit();
        await c.Go(cts.Token);
        var prov = JsonNode.Parse(File.ReadAllText(c.Box.Run("04_search", "provenance.json")))!;
        Assert.Multiple(() =>
        {
            Assert.That(c.Status, Is.EqualTo("searched"));
            Assert.That(c.Did, Is.Empty);
            Assert.That(prov["experimental_design"]!["sdrf"]!.GetValue<string>(), Is.EqualTo(c.Box.Run("04_search", "design", "x.sdrf.tsv")));
            Assert.That(prov["inputs"]![2]!["path"]!.GetValue<string>(), Is.EqualTo(@"W:\other\a-list.txt"), "not a database, not here: the worker's path stays");
            Assert.That(prov["spectral_library"]!["error"], Is.Not.Null);
            Assert.That(c.Box.Log, Does.Contain($"{Acc} LIBRARY human not grown").And.Contain("delivering anyway"));
            Assert.That(File.ReadAllText(Path.Combine(c.Box.Root, "manifest.yaml")), Does.Contain($"accession: {Acc}"));
        });
    }

    // ------------------------------------------------------------------ decision 0167: the files a search worker kept

    private static WorkerShare.KeptFolder Keeps(WorkerShare share, string utc = "2026-12-30T14:59:00.000Z")
    {
        Directory.CreateDirectory(share.SearchDir);
        if (!File.Exists(share.AssignmentsFile)) share.WriteAssignments(Array.Empty<WorkerShare.Assignment>());
        var kept = new WorkerShare.KeptFolder(Acc, utc, "its whole search ended as skipped_acquisition_full", 228, 63.3, "BEEFY", @"W:\pxr\runs\" + Acc);
        share.WriteKept(new[] { kept });
        return kept;
    }

    [TestCase("searched", 0, true)]
    [TestCase("searched", 1, false)]
    [TestCase("searched", null, false)]
    [TestCase("skipped_acquisition_full", null, false)]
    public void ADeliveredDepositsKeptFilesAreReleasedAndNoOthers(string status, int? ingest, bool released)
    {
        var c = MakeController();
        var kept = Keeps(c.Share);
        c.Runner.Record(Acc, ("status", status), ("ingest_rc", ingest));
        c.Runner.TendSearchWorker();
        c.Runner.TendSearchWorker();
        Assert.That(c.Share.Released().ContainsKey((Acc, kept.Utc)), Is.EqualTo(released));
        Assert.That(File.Exists(Path.Combine(c.Box.Root, "state", "batch.log")) && c.Box.Log.Contains("kept files released on the search worker (the deposit is delivered): 63.30 GB"), Is.EqualTo(released));
    }

    // The retry of a deposit one worker still has on disk goes there, though the worker named first has as much room.
    [TestCase(false, "labadmin")]
    [TestCase(true, "beefyboy")]
    public async Task ARetryGoesToTheWorkerThatKeptTheFiles(bool kept, string to)
    {
        var c = MakeController(name: "labadmin");
        var beefy = new WorkerShare(c.Share.Root, WorkerConfig.SearchRole, "beefyboy");
        beefy.WriteHeartbeat(new JsonObject { ["state"] = "waiting for assignments" });
        if (kept) Keeps(beefy);
        await Run(c, () => c.Share.ReadAssignments().Count + beefy.ReadAssignments().Count == 1);
        Assert.That(c.Box.Log, Does.Contain($"{Acc} ASSIGNED to the search worker {to}"));
    }

    [Test]
    public async Task APersonReleasesWhatIsKeptAndStatusShowsWhatWaits()
    {
        var c = MakeController();
        string question = Path.Combine(c.Box.Root, "question.toml"), machine = Path.Combine(c.Box.Root, "machine.toml");
        async Task<(int Rc, JsonNode Json)> Cli(params string[] args)
        {
            var sw = new StringWriter();
            int rc = await Program.RunAsync([.. args, "--profiles", TestSupport.ProfilesDir], sw, CancellationToken.None);
            return (rc, JsonNode.Parse(sw.ToString())!);
        }
        string[] release = ["batch", "release", question, Acc, "--machine", machine, "--reason", "excluded: the plex is lost"];
        Assert.That((await Cli(release)).Json["error"]!["message"]!.GetValue<string>(), Does.Contain("lists files kept for"), "nothing kept");
        var kept = Keeps(c.Share);
        c.Runner.Record(Acc, ("status", "search_failed"));
        c.Runner.Investigate(Acc, "search_failed", "boom");
        c.Runner.Record("PXD000982", ("status", "searched"), (BatchRunner.InvestigationKey, new JsonObject { ["status"] = "search_failed" }));

        var status = (await Cli("batch", "status", question, "--machine", machine)).Json["data"]!;
        Assert.That(status["to_investigate"]!.AsObject().Select(kv => kv.Key), Is.EqualTo(new[] { Acc }), "one delivered since is done with");
        Assert.That(status["kept_on_workers"]!.AsArray().Single()!["files"]!.GetValue<int>(), Is.EqualTo(228));

        Assert.That((await Cli("batch", "release", question, Acc, "--reason", "x")).Rc, Is.EqualTo(2), "it needs the machine file");
        Assert.That((await Cli([.. release[..6], "--reason", " "])).Rc, Is.EqualTo(2), "and a reason");
        Assert.That((await Cli(release)).Rc, Is.Zero);
        Assert.That(c.Share.Released()[(Acc, kept.Utc)], Does.EndWith(": excluded: the plex is lost"));
        Assert.That(c.Box.Log, Does.Contain($"{Acc} kept files RELEASED by").And.Contain("on BEEFY: excluded: the plex is lost"));
    }
}
