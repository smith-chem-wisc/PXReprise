using System.Text.Json.Nodes;
using MzLibUtil;
using PXReprise.Batch;
using PXReprise.Config;
using PXReprise.Fetch;
using UsefulProteomicsDatabases;

namespace PXReprise.Tests;

/// <summary>
/// The MassIVE source in the batch (4b-iii, decision 0150): a queued deposit PRIDE has no record of, which ProteomeXchange says
/// MassIVE hosts, is screened, sized and fetched from MassIVE, and nothing about it is asked of PRIDE.
/// </summary>
public class MassiveBatchTests
{
    private const string Acc = "PXD057243", Msv = "MSV000096226";
    private static readonly IReadOnlyDictionary<string, Profile> Profiles = ProfileLoader.LoadDirectory(TestSupport.ProfilesDir);

    /// <summary>MassIVE offline: one record, one file list, and each download written with its listed size.</summary>
    private sealed class FakeMassive : IMassiveFiles
    {
        public MassiveDataset? Record { get; set; } = Dataset();
        public List<MassiveFile> Listing { get; set; } = new() { F("raw/young_1.raw", 64), F("raw/old_1.raw", 65) };
        public Exception? Failure { get; set; }
        public Exception? SheetFailure { get; set; }
        public readonly List<string> Asked = new(), Downloaded = new();

        public Task<MassiveDataset?> TryGetDatasetAsync(string accession, CancellationToken ct)
        {
            Asked.Add(accession);
            return Failure is null ? Task.FromResult(Record) : throw Failure;
        }

        public Task<IReadOnlyList<MassiveFile>> ListFilesAsync(string accession, CancellationToken ct)
        {
            Asked.Add(accession);
            return Task.FromResult<IReadOnlyList<MassiveFile>>(Listing);
        }

        public Task<string> DownloadAsync(MassiveFile file, string dir, CancellationToken ct)
        {
            if (SheetFailure is not null && file.FileName.EndsWith(".tsv", StringComparison.Ordinal)) throw SheetFailure;
            string p = MassiveFetch.StagedPath(file, dir);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            if (file.FileName.EndsWith(".tsv", StringComparison.Ordinal)) File.WriteAllText(p, Sheet);
            else File.WriteAllBytes(p, new byte[file.SizeBytes!.Value]);
            lock (Downloaded) Downloaded.Add(file.Path);
            return Task.FromResult(p);
        }
    }

    /// <summary>PRIDE, which has nothing of this deposit: any question about its files is a fault.</summary>
    private sealed class NoPride : IPrideFiles
    {
        /// <summary>For the one test whose deposit PRIDE has.</summary>
        public List<PrideArchiveFile>? Listing { get; init; }

        public Task<List<PrideArchiveFile>> ListFilesAsync(string a, CancellationToken ct) => Listing is not null ? Task.FromResult(Listing) : throw new InvalidOperationException($"PRIDE was asked for {a}'s files");
        public Task<List<string>> ListFtpNamesAsync(string a, CancellationToken ct) => throw new InvalidOperationException($"PRIDE was asked for {a}'s files");
        public Task<string> DownloadAsync(PrideArchiveFile f, string dir, CancellationToken ct) => Listing is not null
            ? throw new HttpRequestException("x", null, System.Net.HttpStatusCode.ServiceUnavailable) : throw new InvalidOperationException($"PRIDE was asked for {f.FileName}");
    }

    private const string Sheet = "source name\tcharacteristics[organism]\tcomment[cleavage agent details]\tcomment[label]\tcomment[data file]\n"
        + "s1\tHomo sapiens\tNT=Trypsin;AC=MS:1001251\tlabel free sample\tyoung_1.raw\ns2\tHomo sapiens\tNT=Trypsin;AC=MS:1001251\tlabel free sample\told_1.raw\n";

    private static MassiveFile F(string path, long size) => new(Msv, "/v07/" + Msv, path, size);

    private static MassiveDataset Dataset(string title = "Muscle", params MassiveSpecies[] species) => new()
    {
        MassiveAccession = Msv, PxdAccession = Acc, Title = title, Summary = "digested with trypsin",
        Species = species.Length > 0 ? species : new[] { new MassiveSpecies("9606", "Homo sapiens", "human") },
        Instruments = new[] { new CvParam { CvLabel = "MS", Accession = "MS:1002523", Name = "Q Exactive HF" } },
    };

    private static (BatchRunner Runner, FakeMassive Massive, FakeSearch Search, string Dir) Runner(bool sheet = true, string designs = "[designs]\ndir = \"designs\"\n", NoPride? pride = null)
    {
        string dir = TestSupport.TempDir();
        if (sheet) PlaceSheet(dir);
        var question = QuestionLoader.Load(TestSupport.WriteFile(dir, "question.toml",
            "question = \"q\"\nprofiles = [\"label-free-dda-uniprot@1\"]\n[discover]\nkeywords = [\"muscle\"]\norganisms = [\"Homo sapiens (human)\"]\n"
            + $"[batch]\nrun_root = \"runs\"\nstate_dir = \"state\"\nqueue = \"queue.json\"\n{designs}"));
        var machine = Machine.Load(TestSupport.WriteFile(dir, "machine.toml",
            $"work_root = '{dir}'\nmin_free_gb = 0\n[metamorpheus]\n\"1.1.13\" = 'C:/nowhere/CMD.exe'\n"));
        var (massive, search) = (new FakeMassive(), new FakeSearch());
        search.ProteomeXchange[Acc] = FakeSearch.PxXml(Acc, "MassIVE");
        return (new BatchRunner(question, Profiles, machine, pride ?? new NoPride(), search, "2026-12-22")
        {
            Massive = massive,
            ProteomeRetrieveForTest = (id, directory) => { string p = Path.Combine(directory, $"{id}_reviewed.xml"); File.WriteAllText(p, "<uniprot/>"); return p; },
        }, massive, search, dir);
    }

    private static void PlaceSheet(string dir)
    {
        Directory.CreateDirectory(Path.Combine(dir, "designs"));
        File.WriteAllText(Path.Combine(dir, "designs", Acc + ".sdrf.tsv"), Sheet);
    }

    private static Task<Profile?> Probe(BatchRunner r, string organism = "human") => r.ProbeAsync(new QueueEntry(Acc, "t", organism), CancellationToken.None);
    private static JsonNode State(BatchRunner r) => r.State()["datasets"]![Acc]!;
    private static string BatchLog(string dir) => File.ReadAllText(Path.Combine(dir, "state", "batch.log"));

    [Test]
    public async Task WithoutADesignSdrfItWaitsBeforeMassiveIsAskedAndTheSdrfGivesItAnotherLook()
    {
        var (runner, massive, _, dir) = Runner(sheet: false);
        Assert.That(await Probe(runner), Is.Null);
        Assert.Multiple(() =>
        {
            Assert.That(State(runner)["status"]!.GetValue<string>(), Is.EqualTo("waiting_massive_sdrf"));
            Assert.That(State(runner)["hosting_repository"]!.GetValue<string>(), Is.EqualTo("MassIVE"));
            Assert.That(massive.Asked, Is.Empty, "the SDRF comes before anything is read or downloaded");
            Assert.That(runner.Settled(Acc), Is.EqualTo("waiting_massive_sdrf"));
        });
        PlaceSheet(dir);
        Assert.That(runner.Settled(Acc), Is.Empty, "the sheet's arrival gives it another look");
    }

    [Test]
    public void ADepositAnEarlierReleaseSettledForItsHostGetsALookOnlyWhenTheHostIsMassive()
    {
        var (runner, _, _, _) = Runner();
        static JsonObject Settled(string host) => new() { ["status"] = BatchRunner.OtherRepositoryStatus, ["hosting_repository"] = host };
        Assert.That(runner.Settled(Acc, Settled("MassIVE")), Is.Empty);
        Assert.That(runner.Settled(Acc, Settled("iProX")), Is.EqualTo(BatchRunner.OtherRepositoryStatus));
    }

    [Test]
    public async Task ItIsScreenedSizedAndFetchedFromMassive()
    {
        var (runner, massive, search, dir) = Runner();
        massive.Listing.Add(F("metadata/deposit.sdrf.tsv", Sheet.Length));
        massive.Listing.Add(F("raw/x.wiff", 30));
        Assert.That(await Probe(runner), Is.Null, "the probe file is zeros, which QC cannot read");

        string run = Path.Combine(dir, "runs", Acc);
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(run, "02_fetch", "fetch_manifest.json")))!;
        var chemistry = JsonNode.Parse(File.ReadAllText(Path.Combine(run, "01_chemistry", "chemistry.json")))!;
        Assert.Multiple(() =>
        {
            Assert.That(State(runner)["status"]!.GetValue<string>(), Is.EqualTo("skipped_acquisition"), BatchLog(dir));
            Assert.That((manifest["repository"]!.GetValue<string>(), manifest["massive_accession"]!.GetValue<string>()), Is.EqualTo(("MassIVE", Msv)));
            Assert.That(massive.Downloaded, Does.Contain("raw/old_1.raw").And.Not.Contain("raw/x.wiff"));
            Assert.That(chemistry["sdrf_file"]!.GetValue<string>(), Is.EqualTo("deposit.sdrf.tsv"), "the deposited SDRF is read from MassIVE too");
            Assert.That(chemistry["protease"]!["source"]!.GetValue<string>(), Is.EqualTo("curated_sdrf"));
            Assert.That(Directory.GetFileSystemEntries(Path.Combine(run, "01_chemistry")).Select(Path.GetFileName), Is.EquivalentTo(new[] { "chemistry.json", "deposit.sdrf.tsv" }));
            Assert.That(search.ProjectCalls, Is.Empty, "PRIDE has no project record to ask for");
            Assert.That(BatchLog(dir), Does.Contain($"hosted by MassIVE ({Msv}); 2 raw file(s); not fetched: 1 run(s) that are not single .raw files (1 vendor .wiff)"));
        });
    }

    [Test]
    public async Task TheSizeGateReadsMassivesOwnSizes()
    {
        var (runner, massive, _, _) = Runner();
        massive.Listing = new() { F("raw/huge.raw", 900_000_000_000) };
        Assert.That(await Probe(runner), Is.Null);
        Assert.That(State(runner)["status"]!.GetValue<string>(), Is.EqualTo("deferred_needs_design_selection"));
        Assert.That(massive.Downloaded, Is.Empty);
    }

    [Test]
    public async Task TheScreenReadsMassivesWordsAndFilesThemAsMassives()
    {
        var (runner, massive, _, dir) = Runner();
        massive.Record = Dataset("DIA-NN library-free analysis of phosphopeptides enriched with TiO2");
        Assert.That(await Probe(runner), Is.Null);
        string record = File.ReadAllText(Directory.GetFiles(Path.Combine(dir, "runs", Acc, "01_experiment"), "*.json").Single());
        Assert.Multiple(() =>
        {
            Assert.That(State(runner)["status"]!.GetValue<string>(), Is.EqualTo("waiting_dia"));
            Assert.That(State(runner)["enrichment_source"]!.GetValue<string>(), Is.EqualTo("massive_record_text"));
            Assert.That(record, Does.Contain("massive_record_text").And.Contain("massive_record_instruments").And.Not.Contain("pride_record"));
            Assert.That(massive.Downloaded, Is.Empty);
        });
    }

    [Test]
    public async Task ADepositWithNoRawRunWaitsByName()
    {
        var (runner, massive, _, _) = Runner();
        massive.Listing = new() { F("raw/x.d/analysis.tdf", 50), F("raw/x.d/analysis.tdf_bin", 60), F("raw/y.wiff", 30) };
        Assert.That(await Probe(runner), Is.Null);
        Assert.That(State(runner)["status"]!.GetValue<string>(), Is.EqualTo("waiting_massive_format"));
        Assert.That(State(runner)["detail"]!.GetValue<string>(), Does.Contain("1 vendor .wiff").And.Contain("1 vendor folder .d"));
        Assert.That(runner.Settled(Acc), Is.EqualTo("waiting_massive_format"));
    }

    [Test]
    public async Task AnOutageOrAMissingRecordIsTriedAgainNextPass()
    {
        var (runner, massive, _, dir) = Runner();
        massive.Failure = new HttpRequestException("x", null, System.Net.HttpStatusCode.ServiceUnavailable);
        Assert.That(await Probe(runner), Is.Null);
        Assert.That(runner.Settled(Acc), Is.Empty);
        (massive.Failure, massive.Record) = (null, null);
        Assert.That(await Probe(runner), Is.Null);
        Assert.That(runner.Settled(Acc), Is.Empty);
        Assert.That(BatchLog(dir), Does.Contain("screen: MassIVE unavailable").And.Contain("MassIVE has no record of it; retry next pass"));
    }

    [Test]
    public async Task TheWholeFetchAsksMassiveToo()
    {
        var (runner, massive, _, dir) = Runner();
        runner.Record(Acc, ("hosting_repository", "MassIVE"));
        runner.ProbeForTest = (_, _) => Task.FromResult<Profile?>(Profiles["label-free-dda-uniprot@1"]);
        await runner.RunAsync(new[] { new QueueEntry(Acc, "t", "human") }, CancellationToken.None);
        Assert.That(massive.Downloaded, Is.EquivalentTo(new[] { "raw/young_1.raw", "raw/old_1.raw" }));
        Assert.That(BatchLog(dir), Does.Contain("FETCH raw_files=2 of 2"));
        Assert.That(State(runner)["status"]!.GetValue<string>(), Does.StartWith("skipped_"), "the files are zeros: the full QC stops them");
    }

    [Test]
    public async Task APrideDepositsSdrfIsReadFromPride()
    {
        var pride = new NoPride { Listing = new() { new() { FileName = "a.raw", FileSizeBytes = 64 }, new() { FileName = "a.sdrf.tsv", FileSizeBytes = 10 } } };
        var (runner, massive, search, dir) = Runner(pride: pride);
        search.Results[Acc] = new() { TestSupport.Record(Acc, "Muscle", "digested with trypsin") };
        Assert.That(await Probe(runner), Is.Null);
        Assert.That(BatchLog(dir), Does.Contain("chemistry: PRIDE unavailable"));
        Assert.That(massive.Asked.Concat(massive.Downloaded), Is.Empty);
    }

    [TestCase("peak/x.mgf")]
    [TestCase("readme.txt")]
    public async Task ADepositWithNoRunAtAllWaitsByName(string only)
    {
        var (runner, massive, _, _) = Runner();
        massive.Listing = new() { F(only, 50) };
        Assert.That(await Probe(runner), Is.Null);
        Assert.That(State(runner)["status"]!.GetValue<string>(), Is.EqualTo("waiting_massive_format"));
    }

    [Test]
    public async Task AQuestionWithNoDesignsFolderWaitsForTheSdrfToo()
    {
        var (runner, massive, _, _) = Runner(designs: "");
        Assert.That(await Probe(runner), Is.Null);
        Assert.That(State(runner)["status"]!.GetValue<string>(), Is.EqualTo("waiting_massive_sdrf"));
        Assert.That(massive.Asked, Is.Empty);
    }

    [Test]
    public async Task APrideDepositsOutageIsStillNamedPrides()
    {
        var (runner, massive, search, dir) = Runner();
        search.Results[Acc] = new() { TestSupport.Record(Acc, "Muscle", "digested with trypsin") };
        search.ProjectFailures[Acc] = new HttpRequestException("x", null, System.Net.HttpStatusCode.ServiceUnavailable);
        Assert.That(await Probe(runner), Is.Null);
        Assert.That(BatchLog(dir), Does.Contain("organisms: PRIDE unavailable"));
        Assert.That(massive.Asked, Is.Empty);
    }

    [Test]
    public async Task AnOutageWhileItsSdrfIsReadIsNamedMassivesAndTriedAgain()
    {
        var (runner, massive, _, dir) = Runner();
        massive.Listing.Add(F("metadata/deposit.sdrf.tsv", Sheet.Length));
        massive.SheetFailure = new HttpRequestException("x", null, System.Net.HttpStatusCode.ServiceUnavailable);
        Assert.That(await Probe(runner), Is.Null);
        Assert.That(BatchLog(dir), Does.Contain("chemistry: MassIVE unavailable"));
        Assert.That(runner.Settled(Acc), Is.Empty);
        Assert.That(massive.Downloaded, Is.Empty);
    }

    [TestCase("10090", "Mus musculus", TestName = "TheRecordNamesOnlyAnotherSpecies")]
    [TestCase("9606,10090", "Homo sapiens,Mus musculus", TestName = "TheRecordNamesASecondSpecies")]
    public async Task AnySpeciesButTheQueuedOneStopsTheDeposit(string taxa, string names)
    {
        var (runner, massive, _, _) = Runner();
        massive.Record = Dataset("Muscle", taxa.Split(',').Zip(names.Split(','), (t, n) => new MassiveSpecies(t, n, null!)).ToArray());
        Assert.That(await Probe(runner), Is.Null);
        Assert.That(State(runner)["status"]!.GetValue<string>(), Is.EqualTo("waiting_other_organism"));
        Assert.That(State(runner)["detail"]!.GetValue<string>(), Does.Contain("Mus musculus (taxon 10090)").And.Contain("searched as human (taxon 9606)"));
        Assert.That(massive.Downloaded, Is.Empty);
    }

    [Test]
    public void SpeciesAreComparedByTaxonAndARecordThatNamesNoneDecidesNothing()
    {
        Assert.That(BatchRunner.MassiveOrganismPark(new MassiveDataset { Species = null! }, "human", null), Is.Null);
        Assert.That(BatchRunner.MassiveOrganismPark(Dataset("t", new MassiveSpecies("9606", "Homo sapiens (some other spelling)", null!)), "human", 9606), Is.Null);
        Assert.That(BatchRunner.MassiveOrganismPark(Dataset("t", new MassiveSpecies(null!, null!, null!)), "human", 9606), Does.Contain("a species (taxon not given)"));
    }

    [Test]
    public async Task ADepositPrideHasNowIsPridesAgain()
    {
        var (runner, _, search, _) = Runner(sheet: false);
        await Probe(runner);
        search.Results[Acc] = new() { TestSupport.Record(Acc, "Muscle", "DIA-NN library-free") };
        Assert.That(await Probe(runner), Is.Null);
        Assert.That(State(runner)["status"]!.GetValue<string>(), Is.EqualTo("waiting_dia"));
        Assert.That(State(runner)["hosting_repository"], Is.Null);
    }

    [Test]
    public void ASearchWorkerIsToldTheHost() => Assert.That(BatchRunner.SearchFactKeys, Does.Contain("hosting_repository"));

    [Test]
    public void TheManifestEntryNamesMassiveAsTheSource()
    {
        string dir = TestSupport.TempDir(), run = Path.Combine(dir, "runs", Acc);
        foreach (string f in new[] { "02b_qc", "02_fetch", "04_search" }) Directory.CreateDirectory(Path.Combine(run, f));
        File.WriteAllText(Path.Combine(run, "02b_qc", "qc_report.json"), """{"a.raw":{"pass":true,"fail_reasons":[]}}""");
        File.WriteAllText(Path.Combine(run, "04_search", "provenance.json"), """{"tools":{"MetaMorpheus":{"release":"1.1.13"}}}""");
        File.WriteAllText(Path.Combine(run, "02_fetch", "fetch_manifest.json"), $$"""{"repository":"MassIVE","massive_accession":"{{Msv}}","files":[{"name":"a.raw"}]}""");
        string manifest = TestSupport.WriteFile(dir, "manifest.yaml", "manifest_version: 1\ndatasets:\n");
        ManifestEntry.Append(manifest, new QueueEntry(Acc, "t", "mouse"), Profiles["label-free-dda@12"], run, null, dir);
        Assert.That(File.ReadAllText(manifest), Does.Contain($"MassIVE ({Msv}) is the source of truth").And.Not.Contain("PRIDE is the source"));
    }
}
