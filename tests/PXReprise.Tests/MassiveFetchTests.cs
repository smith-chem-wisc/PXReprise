using System.Text.Json.Nodes;
using PXReprise.Fetch;
using Readers;
using UsefulProteomicsDatabases;

namespace PXReprise.Tests;

/// <summary>
/// The MassIVE source, part 4b: a deposit MassIVE hosts is fetched into the same folders, manifest and provenance shape
/// as a PRIDE one, with every field a reader requires kept by name, a flat <c>spectra/</c> folder, and MassIVE's own
/// facts under MassIVE's names.
/// </summary>
public class MassiveFetchTests
{
    private const string Msv = "MSV000096226";

    private static MassiveFile F(string path, long size) => new(Msv, "/v07/" + Msv, path, size);

    private static FetchRequest Request(string dir, Pick pick = Pick.All, int maxFileMb = 5000, FileSelection? select = null,
        IReadOnlyDictionary<string, Config.FileReplacement>? replace = null, IReadOnlyDictionary<string, JsonObject>? calibrated = null,
        Action<string>? ready = null, DiskFloor? floor = null) =>
        new("PXD057243", Path.Combine(dir, "02_fetch"), pick, 60, maxFileMb, ".raw", 2, 3, TimeSpan.Zero, TimeSpan.Zero, dir,
            Select: select, Replace: replace, Calibrated: calibrated, OnFileReady: ready, Floor: floor);

    /// <summary>MassIVE's FTP server, offline: it writes each file at its path below the destination, as mzLib does.</summary>
    private sealed class FakeMassive(params MassiveFile[] listing) : IMassiveFiles
    {
        public int FailuresBeforeSuccess;
        /// <summary>Bytes each download falls short by: a copy mzLib should never return, checked here all the same.</summary>
        public int Short;
        public List<string> Downloaded { get; } = new();
        private int _calls;

        public Task<MassiveDataset?> TryGetDatasetAsync(string accession, CancellationToken ct) => throw new InvalidOperationException("a fetch needs no record");

        public Task<IReadOnlyList<MassiveFile>> ListFilesAsync(string accession, CancellationToken ct) => Task.FromResult<IReadOnlyList<MassiveFile>>(listing);

        public Task<string> DownloadAsync(MassiveFile file, string dir, CancellationToken ct)
        {
            if (Interlocked.Increment(ref _calls) <= FailuresBeforeSuccess)
                throw new HttpIOException(HttpRequestError.ResponseEnded, "The response ended prematurely. (ResponseEnded)");
            string p = MassiveFetch.StagedPath(file, dir);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllBytes(p, new byte[file.SizeBytes!.Value - Short]);
            lock (Downloaded) Downloaded.Add(file.Path);
            return Task.FromResult(p);
        }
    }

    [Test]
    public async Task TheRawRunsAreFetchedFlatWithEveryFieldTheReadersNeedAndNoPrideName()
    {
        string dir = TestSupport.TempDir();
        var massive = new FakeMassive(
            F("raw/Heart/young_1.raw", 100), F("raw/Heart/old_1.raw", 200),
            F("raw/Brain/x.d/analysis.tdf", 50), F("raw/Brain/x.d/analysis.tdf_bin", 60),   // a Bruker folder run
            F("raw/Liver/y.wiff", 30), F("raw/Liver/y.wiff.scan", 40),                      // another vendor
            F("metadata/PXD057243.sdrf.tsv", 10),
            new MassiveFile(Msv, "/v07/" + Msv, "ccms_peak", null, isLink: true));          // a link: never listed into runs
        var manifest = await MassiveFetch.RunAsync(Request(dir), massive, CancellationToken.None);

        string fetch = Path.Combine(dir, "02_fetch");
        var files = manifest["files"]!.AsArray().Select(f => f!.AsObject()).ToList();
        var prov = JsonNode.Parse(File.ReadAllText(Path.Combine(fetch, "provenance.json")))!;
        Assert.Multiple(() =>
        {
            Assert.That(Directory.GetFiles(Path.Combine(fetch, "spectra")).Select(Path.GetFileName), Is.EquivalentTo(new[] { "old_1.raw", "young_1.raw" }));
            Assert.That(Directory.GetDirectories(Path.Combine(fetch, "spectra")), Is.Empty, "spectra/ stays flat");
            Assert.That(Directory.Exists(Path.Combine(fetch, MassiveFetch.StagingFolder)), Is.False, "the staging folder is removed once empty");
            Assert.That(massive.Downloaded, Has.None.Contains(".d/").And.None.Contains(".wiff"));

            // The fields readers require by name (BatchRunner, DuplicateScreen, datarepo's Runs.Build).
            Assert.That((manifest["accession"]!.GetValue<string>(), manifest["rest_raw_count"]!.GetValue<int>()), Is.EqualTo(("PXD057243", 2)));
            Assert.That(files.Select(f => f["name"]!.GetValue<string>()), Is.EqualTo(new[] { "old_1.raw", "young_1.raw" }));
            Assert.That(files.Select(f => f["category"]!.GetValue<string>()), Is.All.EqualTo("RAW"), "datarepo drops an entry whose category is null");
            Assert.That(files.Select(f => f["sha256"]!.GetValue<string>()), Is.All.Matches("^[0-9a-f]{64}$"));
            Assert.That(files.Select(f => f["file"]!.GetValue<string>()), Is.All.StartsWith(Path.Combine(fetch, "spectra")));

            // MassIVE's own facts, under its own names; no PRIDE name is used.
            Assert.That((manifest["repository"]!.GetValue<string>(), manifest["massive_accession"]!.GetValue<string>()), Is.EqualTo(("MassIVE", Msv)));
            Assert.That(files[0]["massive_path"]!.GetValue<string>(), Is.EqualTo("raw/Heart/old_1.raw"));
            Assert.That(files[0]["massive_size_bytes"]!.GetValue<long>(), Is.EqualTo(200));
            Assert.That(files.SelectMany(f => f.Select(kv => kv.Key)), Has.None.StartsWith("pride_"));

            // The deposited SDRF, where the engine and datarepo look for it.
            Assert.That(manifest["sdrf"]!.AsArray().Single()!.GetValue<string>(), Is.EqualTo(Path.Combine(fetch, "metadata", "PXD057243.sdrf.tsv")));

            // The provenance: the stage name the seam test and the ingest need, and how the files were verified.
            Assert.That(prov["stage"]!.GetValue<string>(), Is.EqualTo("fetch"));
            Assert.That(prov["repository"]!.GetValue<string>(), Is.EqualTo("MassIVE"));
            Assert.That(prov.ToJsonString(), Does.Contain("MassIVE gives no checksum"));
            Assert.That(prov["flags"]!.AsArray().Select(f => f!.GetValue<string>()), Has.Some.EqualTo(
                "runs_not_fetched: 2 of 4 run(s) are not single .raw files (1 vendor .wiff, 1 vendor folder .d); only .raw runs are fetched"));
        });
    }

    [Test]
    public void ARawFileNameInTwoFoldersRefusesTheDepositBeforeAnythingDownloads()
    {
        string dir = TestSupport.TempDir();
        var massive = new FakeMassive(F("raw/A/s1.raw", 10), F("raw/B/S1.raw", 20), F("raw/B/s2.raw", 30));
        var e = Assert.ThrowsAsync<InvalidDataException>(() => MassiveFetch.RunAsync(Request(dir), massive, CancellationToken.None))!;
        Assert.That(e.Message, Does.Contain("raw/A/s1.raw and raw/B/S1.raw"), "names differing by case collide on Windows too");
        Assert.That(massive.Downloaded, Is.Empty);
    }

    [Test]
    public async Task AFileAtMassivesSizeIsKeptAndOneOfAnotherSizeIsFetchedAgain()
    {
        string dir = TestSupport.TempDir();
        string spectra = Directory.CreateDirectory(Path.Combine(dir, "02_fetch", "spectra")).FullName;
        File.WriteAllBytes(Path.Combine(spectra, "a.raw"), new byte[100]);
        File.WriteAllBytes(Path.Combine(spectra, "b.raw"), new byte[7]);   // cut short
        var massive = new FakeMassive(F("raw/a.raw", 100), F("raw/b.raw", 200));
        var lines = new List<string>();
        await MassiveFetch.RunAsync(Request(dir), massive, CancellationToken.None, lines.Add);
        Assert.Multiple(() =>
        {
            Assert.That(massive.Downloaded, Is.EqualTo(new[] { "raw/b.raw" }));
            Assert.That(new FileInfo(Path.Combine(spectra, "b.raw")).Length, Is.EqualTo(200));
            Assert.That(lines, Has.Some.EqualTo("b.raw on disk is 7 bytes, MassIVE lists 200: deleted, downloading again"));
        });
    }

    [Test]
    public async Task ADroppedTransferIsRetriedAndCounted()
    {
        string dir = TestSupport.TempDir();
        var massive = new FakeMassive(F("raw/a.raw", 100)) { FailuresBeforeSuccess = 1 };
        var lines = new List<string>();
        await MassiveFetch.RunAsync(Request(dir), massive, CancellationToken.None, lines.Add);
        var prov = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "02_fetch", "provenance.json")))!;
        Assert.Multiple(() =>
        {
            Assert.That(prov["download_attempts"]!["a.raw"]!.GetValue<int>(), Is.EqualTo(2));
            Assert.That(lines, Has.Some.StartsWith("retry a.raw attempt 1 of 3: HttpIOException"));
            Assert.That(prov["flags"]!.AsArray().Select(f => f!.GetValue<string>()), Has.Some.StartsWith("download_retried: 1 of 1"));
        });
    }

    [Test]
    public void ATransferThatFailsEveryAttemptFailsTheFetch()
    {
        string dir = TestSupport.TempDir();
        var massive = new FakeMassive(F("raw/a.raw", 100)) { FailuresBeforeSuccess = 9 };
        var e = Assert.ThrowsAsync<HttpRequestException>(() => MassiveFetch.RunAsync(Request(dir), massive, CancellationToken.None))!;
        Assert.That(e.Message, Does.StartWith("a.raw: 3 attempts all failed; last error: HttpIOException"));
    }

    [Test]
    public void ACopyOfTheWrongSizeIsNeverMovedIntoSpectra()
    {
        string dir = TestSupport.TempDir();
        var e = Assert.ThrowsAsync<HttpRequestException>(() =>
            MassiveFetch.RunAsync(Request(dir), new FakeMassive(F("raw/a.raw", 100)) { Short = 1 }, CancellationToken.None))!;
        Assert.Multiple(() =>
        {
            Assert.That(e.Message, Does.Contain("a.raw: received 99 bytes, MassIVE lists 100"));
            Assert.That(File.Exists(Path.Combine(dir, "02_fetch", "spectra", "a.raw")), Is.False);
        });
    }

    [Test]
    public void TheDiskFloorIsCheckedBeforeAnythingDownloads()
    {
        string dir = TestSupport.TempDir();
        var massive = new FakeMassive(F("raw/a.raw", 3_000_000_000));
        var e = Assert.ThrowsAsync<DiskFloorException>(() =>
            MassiveFetch.RunAsync(Request(dir, floor: new DiskFloor(() => 10, 8)), massive, CancellationToken.None))!;
        Assert.That(e.Message, Does.StartWith("PXD057243's 1 raw file(s) need 3.0 GB more"));
        Assert.That(massive.Downloaded, Is.Empty);
    }

    [Test]
    public void ThePicksAreThePrideOnesOverMassivesNamesAndSizes()
    {
        var files = new[] { F("raw/c.raw", 1), F("raw/a.raw", 3), F("raw/b.raw", 2) };
        Assert.Multiple(() =>
        {
            Assert.That(FetchStage.Choose(files, Pick.FirstByName, 2, f => f.FileName, f => f.SizeBytes ?? 0).Select(f => f.FileName),
                Is.EqualTo(new[] { "a.raw", "b.raw" }));
            Assert.That(FetchStage.Choose(files, Pick.MedianSize, 1, f => f.FileName, f => f.SizeBytes ?? 0).Single().FileName, Is.EqualTo("b.raw"));
        });
    }

    [Test]
    public async Task TheProbePickTheQuestionsSelectionAndTheSizeCapApplyAsForPride()
    {
        string dir = TestSupport.TempDir();
        var massive = new FakeMassive(F("raw/blank.raw", 1), F("raw/b.raw", 5), F("raw/a.raw", 6), F("raw/c.raw", 7), F("raw/z.raw", 9),
            F("raw/huge.raw", 9_000_000), F("raw/skip_me.raw", 3));
        var select = new FileSelection(n => !n.StartsWith("skip", StringComparison.Ordinal), "the question leaves out skip_me");
        var manifest = await MassiveFetch.RunAsync(Request(dir, Pick.ProbeSpread, maxFileMb: 1, select: select), massive, CancellationToken.None);
        var flags = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "02_fetch", "provenance.json")))!["flags"]!.AsArray().Select(f => f!.GetValue<string>()).ToList();
        Assert.Multiple(() =>
        {
            // ProbeSpread over the five under the cap: the median (a), and both ends by name once the smallest is left out.
            Assert.That(manifest["files"]!.AsArray().Select(f => f!["name"]!.GetValue<string>()), Is.EquivalentTo(new[] { "a.raw", "z.raw" }));
            Assert.That(manifest["rest_raw_count"]!.GetValue<int>(), Is.EqualTo(6), "after the question's selection, before the cap");
            Assert.That(manifest["deposit_raw_count"]!.GetValue<int>(), Is.EqualTo(7));
            Assert.That(flags, Has.Some.EqualTo("subset_by_question: 6 of 7 raw files, chosen by the question (the question leaves out skip_me)"));
            Assert.That(flags, Has.Some.StartsWith("subset_of_deposit: 2 of 6 raw files (pick=probe_spread, 1 above max_file_mb=1)"));
        });
    }

    [Test]
    public void AQuestionsReplacementIsRefusedSinceMassiveHasNoChecksumToMatchItTo()
    {
        string dir = TestSupport.TempDir();
        var replace = new Dictionary<string, Config.FileReplacement> { ["a.raw"] = new("F:/fixed/a.raw", new string('0', 40), new string('1', 64), "repaired") };
        var e = Assert.ThrowsAsync<InvalidDataException>(() =>
            MassiveFetch.RunAsync(Request(dir, replace: replace), new FakeMassive(F("raw/a.raw", 100)), CancellationToken.None))!;
        Assert.That(e.Message, Does.StartWith("a.raw: the question replaces it, but a replacement is matched to PRIDE's SHA-1"));
    }

    [Test]
    public async Task ACalibratedStandInIsNotFetchedAgainAndTheOtherFilesAreReadyAsTheyArrive()
    {
        string dir = TestSupport.TempDir();
        var earlier = new Dictionary<string, JsonObject> { ["a.raw"] = new() { ["name"] = "a.raw", ["sha256"] = new string('a', 64), ["category"] = "RAW" } };
        var ready = new List<string>();
        var massive = new FakeMassive(F("raw/a.raw", 100), F("raw/b.raw", 200));
        var manifest = await MassiveFetch.RunAsync(Request(dir, calibrated: earlier, ready: p => { lock (ready) ready.Add(p); }), massive, CancellationToken.None);
        var a = manifest["files"]!.AsArray().Single(f => f!["name"]!.GetValue<string>() == "a.raw")!;
        var prov = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "02_fetch", "provenance.json")))!;
        Assert.Multiple(() =>
        {
            Assert.That(massive.Downloaded, Is.EqualTo(new[] { "raw/b.raw" }));
            Assert.That((a["calibrated_stand_in"]!.GetValue<bool>(), a["sha256"]!.GetValue<string>()), Is.EqualTo((true, new string('a', 64))));
            Assert.That(ready.Select(Path.GetFileName), Is.EqualTo(new[] { "b.raw" }), "a stand-in is not a file on disk, so it is never named");
            Assert.That(prov["calibrated_stand_ins"]!.AsArray().Single()!.GetValue<string>(), Is.EqualTo("a.raw"));
        });
    }

    [Test]
    public async Task ASplitSearchsKeyAsksMassiveForTheDepositAndARepeatedSdrfNameIsLeftOut()
    {
        string dir = TestSupport.TempDir();
        string? asked = null;
        var massive = new AskedFor(a => asked = a, F("raw/a.raw", 10), F("sdrf/x.sdrf.tsv", 1), F("updates/2024-01-01_u/sdrf/x.sdrf.tsv", 2));
        var r = Request(dir) with { Accession = "PXD057243-mouse" };
        var manifest = await MassiveFetch.RunAsync(r, massive, CancellationToken.None);
        var prov = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "02_fetch", "provenance.json")))!;
        Assert.Multiple(() =>
        {
            Assert.That(asked, Is.EqualTo("PXD057243"));
            Assert.That(manifest["accession"]!.GetValue<string>(), Is.EqualTo("PXD057243-mouse"));
            Assert.That(prov["deposit_accession"]!.GetValue<string>(), Is.EqualTo("PXD057243"));
            Assert.That(manifest["sdrf"]!.AsArray(), Is.Empty);
            Assert.That(prov["flags"]!.AsArray().Select(f => f!.GetValue<string>()), Has.Some.StartsWith("sdrf_name_repeated: sdrf/x.sdrf.tsv, updates/2024-01-01_u/sdrf/x.sdrf.tsv"));
        });
    }

    /// <summary>The fake, also recording the accession MassIVE was asked for.</summary>
    private sealed class AskedFor(Action<string> asked, params MassiveFile[] listing) : IMassiveFiles
    {
        private readonly FakeMassive _inner = new(listing);
        public Task<MassiveDataset?> TryGetDatasetAsync(string accession, CancellationToken ct) => throw new InvalidOperationException("a fetch needs no record");

        public Task<IReadOnlyList<MassiveFile>> ListFilesAsync(string accession, CancellationToken ct) { asked(accession); return _inner.ListFilesAsync(accession, ct); }
        public Task<string> DownloadAsync(MassiveFile file, string dir, CancellationToken ct) => _inner.DownloadAsync(file, dir, ct);
    }

    [TestCase(null, "pride")]
    [TestCase("PRIDE", "pride")]
    [TestCase("massive", "massive")]
    [TestCase("MassIVE", "massive")]
    [TestCase("jPOST", "jpost")]
    public void FetchsRepositoryIsPrideByDefaultOrMassive(string? option, string repository) =>
        Assert.That(Program.FetchRepository(option), Is.EqualTo(repository));

    [Test]
    public async Task AnotherRepositoryIsAUsageErrorBeforeTheMachineFileIsRead()
    {
        string root = TestSupport.TempDir();
        var output = new StringWriter();
        int exit = await Program.RunAsync(new[] { "fetch", "PXD063780", "--out", Path.Combine(root, "fetch"), "--machine", Path.Combine(root, "none.toml"),
            "--repository", "iprox" }, output, CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(exit, Is.EqualTo(2));
            Assert.That(output.ToString(), Does.Contain("--repository is pride (the default), massive or jpost, not 'iprox'").And.Not.Contain("none.toml"));
        });
    }

    private static string MachineFile(string root) => TestSupport.WriteFile(root, "machine.toml",
        $"work_root = '{root}'\n[metamorpheus]\n\"1.1.16\" = 'C:/nowhere/CMD.exe'\n");

    /// <summary>The verb end to end: <c>fetch --repository massive</c> runs the MassIVE fetch into <c>--out</c>, and its
    /// envelope names the repository, the files fetched and the manifest.</summary>
    [Test]
    public async Task FetchRepositoryMassiveRunsTheMassiveFetchIntoOut()
    {
        string root = TestSupport.TempDir();
        string outDir = Path.Combine(root, "run", "PXD057243", "02_fetch");
        var massive = new FakeMassive(F("raw/A/a.raw", 100), F("raw/B/b.raw", 200), F("metadata/PXD057243.sdrf.tsv", 10));
        var output = new StringWriter();
        int exit = await Program.RunAsync(new[] { "fetch", "PXD057243", "--repository", "massive", "--out", outDir, "--machine", MachineFile(root) },
            output, CancellationToken.None, massiveFiles: () => massive);
        var data = JsonNode.Parse(output.ToString())?["data"];
        string manifest = Path.GetFullPath(Path.Combine(outDir, "fetch_manifest.json"));
        Assert.Multiple(() =>
        {
            Assert.That(exit, Is.EqualTo(0), output.ToString());
            Assert.That((string?)data?["accession"], Is.EqualTo("PXD057243"));
            Assert.That((string?)data?["repository"], Is.EqualTo(MassiveFetch.Repository));
            Assert.That((int?)data?["files"], Is.EqualTo(2));
            Assert.That((string?)data?["manifest"], Is.EqualTo(manifest));
            Assert.That(File.Exists(manifest));
            Assert.That(Directory.GetFiles(Path.Combine(outDir, "spectra")).Select(Path.GetFileName), Is.EquivalentTo(new[] { "a.raw", "b.raw" }));
        });
    }

    /// <summary>Which files each repository is fetched through, stopped before any request by a token cancelled first. The
    /// default is PRIDE's fetch, and never asks for MassIVE's files. <c>massive</c> with no files given is mzLib's
    /// <c>MassiveClient</c>, which checks the token before its first request.</summary>
    [TestCase(null)]
    [TestCase("massive")]
    public async Task EachRepositoryIsFetchedThroughItsOwnClient(string? repository)
    {
        string root = TestSupport.TempDir();
        var argv = new List<string> { "fetch", "PXD057243", "--out", Path.Combine(root, "02_fetch"), "--machine", MachineFile(root) };
        if (repository is not null) argv.AddRange(new[] { "--repository", repository });
        bool askedForMassive = false;
        Func<IMassiveFiles>? massiveFiles = repository is null ? () => { askedForMassive = true; return new FakeMassive(); } : null;
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var output = new StringWriter();
        int exit = await Program.RunAsync(argv.ToArray(), output, cancelled.Token, massiveFiles: massiveFiles);
        Assert.Multiple(() =>
        {
            Assert.That(exit, Is.EqualTo(1), output.ToString());
            Assert.That(output.ToString(), Does.Contain("cancel").IgnoreCase);
            Assert.That(askedForMassive, Is.False, "the default repository is PRIDE");
            Assert.That(Directory.Exists(Path.Combine(root, "02_fetch", "spectra")), Is.False, "nothing was downloaded");
        });
    }

    // The listing only: MassIVE's raw files are hundreds of MB. PXD057243 (aging, ubiquitylation) is the trial's first deposit.
    [Test, Category("ExternalService")]
    public async Task LiveMassiveListsPxd057243sRawRuns() =>
        await ExternalServiceTestHelper.RunAsync("MassIVE", async () =>
        {
            var listing = await new MassiveFiles().ListFilesAsync("PXD057243", CancellationToken.None);
            var raws = MassiveRuns.Of(listing).Where(r => !r.IsFolder && r.FileName.EndsWith(".raw", StringComparison.OrdinalIgnoreCase)).ToList();
            Assert.That(raws, Is.Not.Empty);
            Assert.That(raws.All(r => r.Primary!.SizeBytes > 0), "every raw file has its size from the listing");
        });
}
