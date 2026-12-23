using System.Text.Json.Nodes;
using MassSpectrometry;
using PXReprise.Batch;
using PXReprise.Config;
using PXReprise.Qc;
using PXReprise.Search;

namespace PXReprise.Tests;

/// <summary>Decision 0151: a DIA deposit takes the library its runs' collision energy fits, or waits with the energy named.</summary>
public class DiaLibraryChoiceTests
{
    private const string Acc = "PXD000001";
    private static readonly IReadOnlyDictionary<string, Profile> Profiles = ProfileLoader.LoadDirectory(TestSupport.ProfilesDir);
    private static readonly DiaLibraryFile H32 = new("human", 32, "h32.msl"), H35 = new("human", 35, "h35.msl"), M35 = new("mouse", 35, "m35.msl");
    private static readonly DiaLibraryFile[] All = { H35, H32, M35 };

    private static Dictionary<string, double?> Runs(params double?[] energies) => energies.Select((e, i) => (e, i)).ToDictionary(x => $"r{x.i}.raw", x => x.e);

    // The first four are deposits whose energy was read from their raws; dia 062 ruled the 35 library for the runs at 30.
    [TestCase(25, 32, TestName = "PXD063248 at 25")]
    [TestCase(27, 35, TestName = "PXD021821 at 27")]
    [TestCase(27.5, 35, TestName = "PXD050610, stepped, mean 27.5")]
    [TestCase(30, 35, TestName = "PXD050061 at 30")]
    [TestCase(23, 32, TestName = "exactly 2 below")]
    [TestCase(22.9, null, TestName = "just over 2 below")]
    [TestCase(35, null, TestName = "PXD026491 at 35")]
    public void TheNearestLibraryWithinTwoOfTheEnergyPlusSevenIsTaken(double set, int? library) =>
        Assert.That(DiaLibraryChoice.Choose(All, "human", Runs(set, set)).Library?.Energy, Is.EqualTo(library));

    [Test]
    public void ADepositThatNoOneLibraryServesSaysWhy()
    {
        string Why(string organism, params double?[] energies)
        {
            var d = DiaLibraryChoice.Choose(All, organism, Runs(energies));
            Assert.That(d.Library, Is.Null);
            return d.Reason;
        }
        Assert.Multiple(() =>
        {
            Assert.That(Why("human", 35), Is.EqualTo("its runs are set to 35, which wants a library at about 42; this machine's human libraries are at 32, 35"));
            Assert.That(Why("rat", 27), Does.EndWith("this machine names no DIA library for rat"));
            Assert.That(Why("human", 25, 30), Does.Contain("want different libraries (32, 35)"));
            Assert.That(Why("human", 27, null), Does.Contain("could not be read from r1.raw"));
            Assert.That(Why("human"), Does.Contain("could not be read from any run"));
        });
        Assert.That(DiaLibraryChoice.Choose(null, "human", Runs(27)).Reason, Does.EndWith("this machine names no DIA library for human"));
        Assert.That(DiaLibraryChoice.Choose(All, "human", Runs(27, 30)).Library, Is.EqualTo(H35), "two settings one library serves");
    }

    [Test]
    public void TheEnergyComesFromTheScanFiltersOfTheRunsQcPasses()
    {
        Assert.That(SpectraQc.MeanHcdEnergy(new[] { "FTMS + p NSI Full ms2 372.0000@hcd27.50 [300.0000-2000.0000]", "FTMS + c NSI d Full ms2 500.1@hcd28 [1-2]", null, "ITMS + c NSI d Full ms2 500.1@cid35.00 [1-2]" }), Is.EqualTo(27.75));
        Assert.That(SpectraQc.MeanHcdEnergy(new string?[] { null, "" }), Is.Null);
        var report = JsonNode.Parse("""{"a.raw":{"pass":true,"hcd_energy":27.5},"b.raw":{"pass":true,"hcd_energy":null},"c.raw":{"pass":false,"hcd_energy":30}}""")!.AsObject();
        Assert.That(DiaLibraryChoice.Energies(report), Is.EquivalentTo(new Dictionary<string, double?> { ["a.raw"] = 27.5, ["b.raw"] = null }));
    }

    /// <summary>PRIDE with one file listed and nothing to download.</summary>
    private sealed class NoPride : PXReprise.Fetch.IPrideFiles
    {
        public Task<List<UsefulProteomicsDatabases.PrideArchiveFile>> ListFilesAsync(string a, CancellationToken ct) =>
            Task.FromResult(new List<UsefulProteomicsDatabases.PrideArchiveFile> { new() { FileName = "a.raw", FileSizeBytes = 500_000_000 } });
        public Task<List<string>> ListFtpNamesAsync(string a, CancellationToken ct) => throw new InvalidOperationException();
        public Task<string> DownloadAsync(UsefulProteomicsDatabases.PrideArchiveFile f, string dir, CancellationToken ct) => throw new InvalidOperationException();
    }

    [Test]
    public void OnlyADiaProfilesQcReportCarriesTheEnergy()
    {
        string dir = TestSupport.TempDir(), spectra = Directory.CreateDirectory(Path.Combine(dir, "02_fetch", "spectra")).FullName;
        File.WriteAllBytes(Path.Combine(spectra, "a.raw"), new byte[64]);   // unreadable: no energy, and not passed
        JsonObject Entry(string profile) => QcStage.Run(spectra, Path.Combine(dir, profile), Profiles[profile], MachineWith(dir, ""),
            TestSupport.WriteFile(dir, "params.json", "{}"), null).Report["a.raw"]!.AsObject();
        var dia = Entry("dia@2");
        Assert.That((dia.ContainsKey("hcd_energy"), dia["hcd_energy"], dia["pass"]!.GetValue<bool>()), Is.EqualTo((true, (JsonNode?)null, false)));
        Assert.That(Entry("label-free-dda@20").ContainsKey("hcd_energy"), Is.False);
    }

    private static Machine MachineWith(string dir, string libraries) => Machine.Load(TestSupport.WriteFile(dir, "machine.toml",
        $"work_root = '{dir}'\nmin_free_gb = 0\n[metamorpheus]\n\"1.1.18\" = 'C:/nowhere/CMD.exe'\n{libraries}"));

    [Test]
    public void TheMachineFileNamesEachLibraryByOrganismAndEnergy()
    {
        string dir = TestSupport.TempDir(), msl = TestSupport.WriteFile(dir, "h.msl", "x"), other = TestSupport.WriteFile(dir, "h.msp", "x");
        Assert.That(MachineWith(dir, $"[dia_libraries.human]\n32 = '{msl}'\n35 = '{msl}'\n[dia_libraries.mouse]\n35 = '{msl}'\n").DiaLibraries,
            Is.EquivalentTo(new[] { new DiaLibraryFile("human", 32, msl), new DiaLibraryFile("human", 35, msl), new DiaLibraryFile("mouse", 35, msl) }));
        Assert.That(MachineWith(dir, "").DiaLibraries, Is.Empty);
        foreach (var (line, says) in new[] { ($"nce35 = '{msl}'", "whole number from 10 to 60"), ($"7 = '{msl}'", "whole number from 10 to 60"),
                     ($"35 = '{other}'", "full path of a .msl"), ("35 = 'h.msl'", "full path of a .msl"), ($"35 = '{msl}x.msl'", "full path of a .msl") })
            Assert.That(() => MachineWith(dir, $"[dia_libraries.human]\n{line}\n"), Throws.TypeOf<ConfigException>().With.Message.Contains(says), line);
    }

    private static (BatchRunner Runner, string Dir) Runner(string libraries = "", string? dir = null)
    {
        dir ??= TestSupport.TempDir();
        var question = QuestionLoader.Load(TestSupport.WriteFile(dir, "question.toml",
            "question = \"q\"\nprofiles = [\"dia@2\"]\n[discover]\nkeywords = [\"muscle\"]\norganisms = [\"Homo sapiens (human)\"]\n"
            + "[batch]\nrun_root = \"runs\"\nstate_dir = \"state\"\nqueue = \"queue.json\"\n"));
        return (new BatchRunner(question, Profiles, MachineWith(dir, libraries), new NoPride(), new FakeSearch(), "2026-12-22"), dir);
    }

    [Test]
    public void ADepositWithNoLibraryWaitsAndANewLibraryGivesItAnotherLook()
    {
        var (runner, dir) = Runner();
        var report = JsonNode.Parse("""{"a.raw":{"pass":true,"hcd_energy":27}}""")!.AsObject();
        var human = new QueueEntry(Acc, "t", "human");
        Assert.That(runner.ParkedForDiaLibrary(human, Profiles["label-free-dda@20"], report), Is.False, "a DDA deposit is never asked");
        Assert.That(runner.ParkedForDiaLibrary(human, Profiles["dia@2"], report), Is.True);
        var entry = runner.State()["datasets"]![Acc]!;
        Assert.Multiple(() =>
        {
            Assert.That(entry["status"]!.GetValue<string>(), Is.EqualTo("waiting_dia_library"));
            Assert.That(entry["detail"]!.GetValue<string>(), Does.Contain("about 34").And.Contain("no DIA library for human"));
            Assert.That(entry["dia_energies"]!["a.raw"]!.GetValue<double>(), Is.EqualTo(27));
            Assert.That(runner.Settled(Acc), Is.EqualTo("waiting_dia_library"), "settled while nothing changes");
        });

        string msl = TestSupport.WriteFile(dir, "h35.msl", "x");
        Assert.That(Runner($"[dia_libraries.mouse]\n35 = '{msl}'\n", dir).Runner.Settled(Acc), Is.EqualTo("waiting_dia_library"), "another organism's");
        var (served, _) = Runner($"[dia_libraries.human]\n35 = '{msl}'\n", dir);
        Assert.That(served.Settled(Acc), Is.Empty);
        Assert.That(served.ParkedForDiaLibrary(human, Profiles["dia@2"], report), Is.False);
        Assert.That(File.ReadAllText(Path.Combine(dir, "state", "batch.log")), Does.Contain($"{Acc} DIA LIBRARY {msl} (runs set to 27, library at 35)"));
    }

    // A run whose energy QC could not read is recorded as null, and no library can serve the deposit until it is probed again.
    [TestCase("""{"status":"waiting_dia_library","organism":"human","dia_energies":{"a.raw":27,"b.raw":null}}""", "waiting_dia_library")]
    [TestCase("""{"status":"waiting_dia_library","organism":"human","dia_energies":{"a.raw":27}}""", "")]
    [TestCase("""{"status":"waiting_dia_library","organism":"human"}""", "waiting_dia_library")]
    [TestCase("""{"status":"waiting_dia_library","dia_energies":{"a.raw":27}}""", "waiting_dia_library")]
    public void AnotherLookNeedsEveryRunsEnergyAndTheOrganism(string entry, string settled)
    {
        string dir = TestSupport.TempDir();
        var (runner, _) = Runner($"[dia_libraries.human]\n35 = '{TestSupport.WriteFile(dir, "h35.msl", "x")}'\n", dir);
        Assert.That(runner.Settled(Acc, JsonNode.Parse(entry)!.AsObject()), Is.EqualTo(settled));
    }

    // A worker's machine file names no libraries, so its pass is asked here, before the whole download.
    [Test]
    public async Task AWorkersPassWithNoLibraryIsNotFetchedWhole()
    {
        var (runner, dir) = Runner();
        runner.Record(Acc, ("status", BatchRunner.ProbedByWorkerStatus), ("profile", "dia@2"), ("title", "t"), ("organism", "human"), ("probed_by", "WORKER"));
        TestSupport.WriteFile(Directory.CreateDirectory(Path.Combine(dir, "runs", Acc, "02b_qc_probe")).FullName, "qc_report.json", """{"a.raw":{"pass":true,"hcd_energy":27}}""");
        runner.FetchWholeForTest = (_, _, _) => throw new AssertionException("not fetched whole");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await runner.RunAsync(new[] { new QueueEntry(Acc, "t", "human") }, cts.Token);
        Assert.That(runner.Settled(Acc), Is.EqualTo("waiting_dia_library"), File.ReadAllText(Path.Combine(dir, "state", "batch.log")));
    }

    [Test]
    public void NoStatisticsFollowADiaSearch()
    {
        var (runner, dir) = Runner();
        runner.Record(Acc, ("status", "searched"), ("profile", "dia@2"));
        runner.Record("PXD000002", ("status", "searched"), ("profile", "label-free-dda@20"));
        runner.Differential(Acc);
        Assert.Multiple(() =>
        {
            Assert.That(runner.DifferentialOff("PXD000002"), Is.Null);
            Assert.That(Directory.Exists(Path.Combine(dir, "runs", Acc, "06_differential")), Is.False);
            Assert.That(File.ReadAllText(Path.Combine(dir, "state", "batch.log")), Does.Contain($"{Acc} DIFFERENTIAL not run: a DIA search's amounts are provisional"));
        });
    }
}
