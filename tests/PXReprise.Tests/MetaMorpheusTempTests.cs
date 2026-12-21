using PXReprise.Search;

namespace PXReprise.Tests;

/// <summary>
/// G214 (pep 005 and 007, 2026-12-17): MetaMorpheus's PEP step writes Chronologer's weights to one fixed file name in the
/// temporary folder (mzLib 1.0.602, <c>Chronologer.ExtractEmbedded</c>). Two searches reaching PEP together overwrote each
/// other's file, and one went on with SSRCalc3 instead, without an error: five of pep's 44 runs lost about 2% of their PSMs.
/// Each run now gets a temporary folder of its own, under the engine's, removed when the run ends.
/// </summary>
[NonParallelizable]   // FAKE_MM_* switches are process environment variables
public class MetaMorpheusTempTests
{
    [Test]
    public async Task TwoSearchesAtOnceEachGetATemporaryFolderOfTheirOwnAndItIsRemovedAfter()
    {
        string root = TestSupport.TempDir();
        var runner = new MetaMorpheusRunner(Path.Combine(SearchStageTests.FakeBin, "CMD.dll"), "dotnet");
        Environment.SetEnvironmentVariable("FAKE_MM_TEMP", "1");
        try
        {
            Task<RunResult> Search(string name) => runner.RunAsync(["-o", Path.Combine(root, name)], Path.Combine(root, name + ".log"),
                TimeSpan.FromMinutes(2), CancellationToken.None);
            var results = await Task.WhenAll(Search("a"), Search("b"));
            Assert.That(results.Select(r => r.ExitCode), Is.EqualTo(new[] { 0, 0 }));

            string[] seen = ["a", "b"];
            seen = seen.Select(n => File.ReadAllText(Path.Combine(root, n, "temp_folder.txt")).TrimEnd('\\', '/')).ToArray();
            string ours = Path.GetTempPath().TrimEnd('\\', '/');
            Assert.Multiple(() =>
            {
                Assert.That(seen[0], Is.Not.EqualTo(seen[1]), "each run writes Chronologer's file in a folder of its own");
                Assert.That(seen.Select(Path.GetDirectoryName), Has.All.EqualTo(ours), "under the engine's temporary folder (the machine's temp_dir)");
                Assert.That(seen.Select(Path.GetFileName), Has.All.StartWith(MetaMorpheusRunner.OwnTempFolderPrefix));
                Assert.That(seen.Where(Directory.Exists), Is.Empty, "each folder is removed when its run ends, Chronologer's file with it");
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable("FAKE_MM_TEMP", null);
        }
    }

    /// <summary>A run's folder already gone when it ends (removed by hand, or by a cleanup) does not fail the finished search.</summary>
    [Test]
    public void AFolderAlreadyGoneIsNoFailure() =>
        Assert.DoesNotThrow(() => MetaMorpheusRunner.RemoveOwnTemp(Path.Combine(TestSupport.TempDir(), MetaMorpheusRunner.OwnTempFolderPrefix + "gone")));
}
