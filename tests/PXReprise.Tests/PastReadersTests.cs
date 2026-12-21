using PXReprise.Batch;
using PXReprise.Config;

namespace PXReprise.Tests;

/// <summary>
/// A program that reads the batch's files while it runs (a status script, a tail, an editor) never ends the batch. On
/// 2026-12-15 a test that read batch.log at the moment the driver wrote to it ended the driver.
/// </summary>
public class PastReadersTests
{
    private static readonly IReadOnlyDictionary<string, Profile> Profiles = ProfileLoader.LoadDirectory(TestSupport.ProfilesDir);

    private static (BatchRunner Runner, string State) Runner()
    {
        string dir = TestSupport.TempDir();
        var question = QuestionLoader.Load(TestSupport.WriteFile(dir, "question.toml",
            TestSupport.MinimalQuestion + "\n[batch]\nrun_root = \"runs\"\nstate_dir = \"state\"\nqueue = \"queue.json\"\n"));
        var machine = Machine.Load(TestSupport.WriteFile(dir, "machine.toml", $"work_root = '{dir}'\n[metamorpheus]\n\"1.1.11\" = 'C:/nowhere/CMD.exe'\n"));
        return (new BatchRunner(question, Profiles, machine, new NoFiles(), new FakeSearch(), "2026-12-15"), Path.Combine(dir, "state"));
    }

    private sealed class NoFiles : PXReprise.Fetch.IPrideFiles
    {
        public Task<List<UsefulProteomicsDatabases.PrideArchiveFile>> ListFilesAsync(string a, CancellationToken ct) => throw new InvalidOperationException();
        public Task<List<string>> ListFtpNamesAsync(string a, CancellationToken ct) => throw new InvalidOperationException();
        public Task<string> DownloadAsync(UsefulProteomicsDatabases.PrideArchiveFile f, string dir, CancellationToken ct) => throw new InvalidOperationException();
    }

    /// <summary>Opens a file as File.ReadAllText does, and closes it after <paramref name="ms"/>.</summary>
    private static Task Reading(string file, int ms)
    {
        var held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Task.Run(async () => { await Task.Delay(ms); held.Dispose(); });
    }

    [Test]
    public async Task ALineAndARecordWrittenWhileTheirFilesAreReadWaitForTheReader()
    {
        var (runner, state) = Runner();
        runner.Log("first");
        runner.Record("PXD000001", ("status", "probing"));
        var readers = new[] { Reading(Path.Combine(state, "batch.log"), 300), Reading(Path.Combine(state, "state.json"), 300) };
        runner.Log("second");
        runner.Record("PXD000001", ("status", "fetched"));
        await Task.WhenAll(readers);
        Assert.That(File.ReadAllLines(Path.Combine(state, "batch.log")).Select(l => l[(l.LastIndexOf(' ') + 1)..]), Is.EqualTo(new[] { "first", "second" }));
        Assert.That(runner.State()["datasets"]!["PXD000001"]!["status"]!.GetValue<string>(), Is.EqualTo("fetched"));
    }

    [Test]
    public void AFileNeverReleasedCostsALogLineButARecordIsRefusedAloud()
    {
        var (runner, state) = Runner();
        runner.Log("first");
        string log = Path.Combine(state, "batch.log");
        var patience = PastReaders.Patience;
        PastReaders.Patience = TimeSpan.FromMilliseconds(120);
        try
        {
            File.Delete(log);
            Directory.CreateDirectory(log);   // refused for good, on every system
            Assert.DoesNotThrow(() => runner.Log("second"));
            Directory.CreateDirectory(Path.Combine(state, "state.json"));
            Assert.That(() => runner.Record("PXD000001", ("status", "probing")), Throws.InstanceOf<IOException>().Or.InstanceOf<UnauthorizedAccessException>());
        }
        finally { PastReaders.Patience = patience; }
    }
}
