using System.Text.Json.Nodes;
using PXReprise.Batch;
using PXReprise.Config;
using PXReprise.Discovery;
using PXReprise.Fetch;
using PXReprise.Search;

namespace PXReprise.Tests;

/// <summary>Decision 0167: a failed deposit leaves a file that asks for its cause, with what the batch knows and the ways out.</summary>
public class InvestigationTests
{
    private const string Acc = "PXD000971";
    private static readonly DateTime Utc = new(2026, 12, 30, 14, 59, 0, DateTimeKind.Utc);

    private static string RunDir(string? manifest = null)
    {
        string run = Path.Combine(TestSupport.TempDir(), Acc);
        Directory.CreateDirectory(Path.Combine(run, "02_fetch", "spectra"));
        File.WriteAllText(Path.Combine(run, "02_fetch", "spectra", "a.raw"), "raw bytes");
        if (manifest is not null) File.WriteAllText(Path.Combine(run, "02_fetch", "fetch_manifest.json"), manifest);
        return run;
    }

    private static JsonObject Report(params string[] refused)
    {
        var o = new JsonObject { ["good1.raw"] = new JsonObject { ["pass"] = true }, ["good2.raw"] = new JsonObject { ["pass"] = true } };
        foreach (string f in refused)
            o[f] = new JsonObject { ["pass"] = false, ["fail_reasons"] = new JsonArray("unreadable"), ["error"] = "Error opening RAW file!" };
        return o;
    }

    private static string FileRow(string name, long repository, long here, string checksum) =>
        $"{{\"name\": \"{name}\", \"pride_size_bytes\": {repository}, \"local_size_bytes\": {here}, \"pride_checksum\": {checksum}}}";

    // What decides the way out is whose copy is bad: ours is fetched again, the depositors' is left out or asked for.
    [Test]
    public void ARefusedFilesSizesSayWhoseCopyIsBad()
    {
        string manifest = "{\"files\": [" + string.Join(", ",
            FileRow("good1.raw", 300_000_000, 300_000_000, "null"), FileRow("good2.raw", 310_000_000, 310_000_000, "null"),
            FileRow("cut.raw", 80_000_000, 80_000_000, "\"ab\""), FileRow("same.raw", 290_000_000, 290_000_000, "null"), FileRow("ours.raw", 300_000_000, 200_000_000, "null")) + "]}";
        string text = Investigation.Text(RunDir(manifest), Acc, Investigation.QcRefused, "why", "tmt-dda@10", onWorker: false, Report("cut.raw", "same.raw", "ours.raw", "un|known.raw"), Utc);
        string Row(string file) => text.Split('\n').Single(l => l.StartsWith($"| {file} |"));
        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain("4 of 6 file(s) were refused").And.Contain("**Nothing has been deleted.**").And.Contain("delete nothing and retry nothing"));
            Assert.That(Row("cut.raw"), Does.Contain("fetching it again gives the same file. It is 26% of this deposit's usual file size: it may be cut short"));
            Assert.That(Row("same.raw"), Does.Contain("it publishes no checksum").And.Not.Contain("cut short"));
            Assert.That(Row("ours.raw"), Does.Contain("| 200.0 | 300.0 | our copy is not the repository's size: fetch this file again"));
            Assert.That(Row(@"un\|known.raw"), Does.Contain("| ? | ? | no record of its download"));
            Assert.That(text, Does.Contain($"    [exceptions.{Acc}]\n" + @"    exclude_files = '^(cut\.raw|same\.raw|ours\.raw|un\|known\.raw)$'"), "copied as it stands, it matches these files");
            Assert.That(text, Does.Not.Contain("batch release"), "nothing on the delivering machine is released to a worker");
        });
    }

    [Test]
    public void ManyRefusedFilesAreCountedAndASplitsGroupNamesItsOwnTable()
    {
        string run = RunDir("not json");
        string text = Investigation.Text(run, Acc + "-liver", Investigation.QcRefused, "why", null, onWorker: true, Report(Enumerable.Range(1, 30).Select(i => $"f{i:00}.raw").ToArray()), Utc);
        Assert.That(text, Does.Contain("30 of 32 file(s) were refused").And.Contain("5 more are in `02b_qc/qc_report.json`").And.Contain($"    [splits.{Acc}.liver]\n")
            .And.Contain("    exclude_files = '...'\n").And.Contain($"pxreprise batch release <question.toml> {Acc}-liver --machine").And.Contain("Kept: 1 spectra file(s), 0.00 GB in all"));
    }

    [Test]
    public void AFailedSearchShowsItsLogsEndAndAFailedFetchItsOwnQuestions()
    {
        string run = RunDir();
        Directory.CreateDirectory(Path.Combine(run, "04_search"));
        File.WriteAllLines(Path.Combine(run, "04_search", "metamorpheus.log"), Enumerable.Range(1, 40).Select(i => $"line {i}").Append("").Append(new string('x', 900)));
        string search = Investigation.Text(run, Acc, Investigation.SearchFailed, "exit\n1", "label-free-dda@1", onWorker: false, null, Utc);
        string fetch = Investigation.Text(run, Acc, Investigation.FetchFailed, "404", null, onWorker: false, null, Utc);
        string rel = Investigation.Write(run, Acc, Investigation.FetchFailed, "404", null, onWorker: false, null, Utc);
        Assert.Multiple(() =>
        {
            Assert.That(search, Does.Contain("The last 30 line(s)").And.Contain("    line 40\n").And.Not.Contain("    line 11\n").And.Contain("Reason given: exit 1").And.Contain("xxx ..."));
            Assert.That(search, Does.Contain("What would be different the second time?"));
            Assert.That(fetch, Does.Contain("Is it the service or the file?").And.Not.Contain("metamorpheus.log"));
            Assert.That(rel, Is.EqualTo("00_investigation/20261230T145900Z-fetch_failed.md"));
            Assert.That(File.ReadAllText(Path.Combine(run, rel)), Is.EqualTo(fetch));
            Assert.That(Investigation.HeldIn(Path.Combine(run, "nowhere")).Files, Is.Zero);
        });
    }

    private static (BatchRunner Runner, string Dir) Batch()
    {
        string dir = TestSupport.TempDir();
        string question = TestSupport.WriteFile(dir, "question.toml", TestSupport.MinimalQuestion + "\n[batch]\nrun_root = \"runs\"\nstate_dir = \"state\"\nqueue = \"queue.json\"\n");
        var machine = Machine.Load(TestSupport.WriteFile(dir, "machine.toml", $"work_root = '{dir}'\nmin_free_gb = 0\nfetch_passes = 1\n[metamorpheus]\n\"1.1.11\" = 'C:/nowhere/CMD.exe'\n"));
        return (new BatchRunner(QuestionLoader.Load(question), ProfileLoader.LoadDirectory(TestSupport.ProfilesDir), machine, new NoFiles(), new FakeSearch(), "2026-12-30"), dir);
    }

    private sealed class NoFiles : IPrideFiles
    {
        public Task<List<UsefulProteomicsDatabases.PrideArchiveFile>> ListFilesAsync(string a, CancellationToken ct) => Task.FromResult(new List<UsefulProteomicsDatabases.PrideArchiveFile>());
        public Task<List<string>> ListFtpNamesAsync(string a, CancellationToken ct) => Task.FromResult(new List<string>());
        public Task<string> DownloadAsync(UsefulProteomicsDatabases.PrideArchiveFile f, string dir, CancellationToken ct) => throw new InvalidOperationException("no downloads in this test");
    }

    private static string[] Rows(string dir) => File.Exists(Path.Combine(dir, "runs", DecisionsNeeded.FileName)) ? File.ReadAllLines(Path.Combine(dir, "runs", DecisionsNeeded.FileName))[1..] : [];

    // A failed search or download only logged a line: nobody was told.
    [TestCase(false)]
    [TestCase(true)]
    public void AFailedDownloadIsListedForAPersonUnlessItIsAProbes(bool probe)
    {
        var (runner, dir) = Batch();
        runner.RecordFetchFailure(Acc, probe, new InvalidOperationException("checksum mismatch"));
        runner.RecordFetchFailure(Acc + "1", probe, new HttpRequestException("down"));
        Assert.That(Rows(dir), Has.Length.EqualTo(probe ? 0 : 2));
        if (probe) return;
        string file = runner.State()["datasets"]![Acc]![BatchRunner.InvestigationKey]!["file"]!.GetValue<string>();
        Assert.That(Rows(dir)[0].Split('\t')[4], Does.Contain("checksum mismatch").And.Contain($"investigate first: {Acc}/{file}"));
        Assert.That(File.Exists(Path.Combine(dir, "runs", Acc, file)), Is.True);
        Assert.That(File.ReadAllText(Path.Combine(dir, "state", "batch.log")), Does.Contain($"INVESTIGATE FIRST: {Acc}/{file}"));
    }

    [Test]
    public void TheSameFailureIsToldOnceAndAgainAfterARetry()
    {
        var (runner, dir) = Batch();
        void Fail() { runner.Record(Acc, ("status", "search_failed")); runner.Investigate(Acc, "search_failed", "exit code 1"); }
        Fail();
        Fail();
        Assert.That(Rows(dir), Has.Length.EqualTo(1));
        BatchRunner.Requeue(Path.Combine(dir, "state"), Path.Combine(dir, "runs"), Acc, "more memory");
        Assert.That(BatchRunner.ToInvestigate(runner.State()["datasets"]!.AsObject()), Is.Empty);
        // The file is named by the second, and a retry takes longer than one.
        Thread.Sleep(1100);
        Fail();
        Assert.That(Rows(dir), Has.Length.EqualTo(2));
        Assert.That(BatchRunner.ToInvestigate(runner.State()["datasets"]!.AsObject()).Keys, Is.EqualTo(new[] { Acc }));
    }

    [TestCase(0, false, null)]
    [TestCase(5, false, "MetaMorpheus ended with exit code 5")]
    [TestCase(-1, true, "the search ran out of its time")]
    public void ASearchThatEndedIsInvestigatedOnlyWhenItFailed(int exit, bool timedOut, string? told)
    {
        var (runner, dir) = Batch();
        string provenance = TestSupport.WriteFile(dir, "provenance.json", "{\"id_rate\": {\"rate\": 0.2}}");
        runner.RecordSearchEnd(Acc, new SearchOutcome(ExitCode: exit, Success: told is null, TimedOut: timedOut, Psms1Pct: 7, Flags: [], ProvenanceFile: provenance));
        Assert.That(runner.State()["datasets"]![Acc]!["status"]!.GetValue<string>(), Is.EqualTo(told is null ? "searched" : "search_failed"));
        Assert.That(Rows(dir), Has.Length.EqualTo(told is null ? 0 : 1));
        if (told is not null) Assert.That(Rows(dir)[0], Does.Contain(told).And.Contain("investigate first"));
    }

    [TestCase(true, "(MetaMorpheus had run)")]
    [TestCase(false, "(MetaMorpheus had not run)")]
    public void ASearchStageThatThrewSaysWhetherMetaMorpheusRan(bool ran, string told)
    {
        var (runner, dir) = Batch();
        if (ran) Directory.CreateDirectory(Path.Combine(dir, "runs", Acc, "04_search", "mm"));
        runner.SearchStageThrew(Acc, new FileNotFoundException("no database"));
        Assert.That(Rows(dir).Single(), Does.Contain($"FileNotFoundException: no database {told}"));
        Assert.That(BatchRunner.ToInvestigate(runner.State()["datasets"]!.AsObject()).Keys, Is.EqualTo(new[] { Acc }));
    }

    [Test]
    public void AFileThatCannotBeWrittenStillLeavesTheRow()
    {
        var (runner, dir) = Batch();
        Directory.CreateDirectory(Path.Combine(dir, "runs", Acc));
        File.WriteAllText(Path.Combine(dir, "runs", Acc, Investigation.Folder), "a file where the folder should be");
        runner.Investigate(Acc, "search_failed", "the disk was full");
        Assert.That(Rows(dir).Single(), Does.Contain("the disk was full").And.Not.Contain("investigate first"));
        Assert.That(File.ReadAllText(Path.Combine(dir, "state", "batch.log")), Does.Contain($"{Acc} investigation file not written"));
    }
}
