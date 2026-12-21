using System.Security.Cryptography;
using System.Text.Json.Nodes;
using PXReprise.Batch;
using PXReprise.Cli;
using PXReprise.Search;

namespace PXReprise.Tests;

/// <summary>
/// Decision 0115: a search worker reads a frozen copy of the controller's spectral library chains and never writes one.
/// The controller freezes each chain's current version into the share's <c>libraries\&lt;utc&gt;\</c>, and a release names it.
/// </summary>
public class WorkerLibrarySetTests
{
    private static string Sha(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    /// <summary>A library root with human at v1 and v2 (current v2), and mouse registered with no version yet.</summary>
    private static string Libraries(string? wrongSha = null, bool dropV2File = false, bool dropV2Record = false, bool bare = false)
    {
        string root = TestSupport.TempDir();
        Directory.CreateDirectory(Path.Combine(root, "human"));
        string v1 = TestSupport.WriteFile(Path.Combine(root, "human"), "human.v001.msp", "Name: PEPTIDE/2\nNum peaks: 0\n");
        string v2 = TestSupport.WriteFile(Path.Combine(root, "human"), "human.v002.msp", "Name: PEPTIDE/2\nNum peaks: 0\n\nName: PEPTIDEK/2\nNum peaks: 0\n");
        var versions = new JsonArray(
            new JsonObject { ["version"] = 1, ["path"] = "human/human.v001.msp", ["sha256"] = Sha(v1), ["n_spectra"] = 1 });
        if (bare)
            versions.Add(new JsonObject { ["version"] = 2, ["path"] = "human/human.v002.msp" });
        else if (!dropV2Record)
            versions.Add(new JsonObject { ["version"] = 2, ["path"] = "human/human.v002.msp", ["sha256"] = wrongSha ?? Sha(v2), ["n_spectra"] = 2, ["parent"] = 1 });
        if (dropV2File) File.Delete(v2);
        var registry = new JsonObject
        {
            ["schema"] = SpectralLibrary.Schema,
            ["organisms"] = new JsonObject
            {
                ["human"] = new JsonObject { ["current"] = "human/human.v002.msp", ["versions"] = versions },
                ["mouse"] = new JsonObject { ["current"] = null, ["versions"] = new JsonArray() },
            },
        };
        File.WriteAllText(SpectralLibrary.RegistryPath(root), registry.ToJsonString());
        return root;
    }

    [Test]
    public void AFrozenSetHoldsEachChainsCurrentVersionOnlyAndASearchPlansIt()
    {
        string root = Libraries();
        string dest = Path.Combine(TestSupport.TempDir(), "set");
        var chains = SpectralLibrary.Freeze(root, dest);
        var plan = SpectralLibrary.Plan(dest, "human");
        var frozen = SpectralLibrary.ReadRegistry(dest)["organisms"]!.AsObject();
        Assert.Multiple(() =>
        {
            Assert.That((plan.Mode, plan.ParentVersion, plan.LibraryIn), Is.EqualTo(("update", (int?)2, Path.Combine(dest, "human/human.v002.msp"))),
                "the worker plans the version the controller would read now");
            Assert.That(File.Exists(Path.Combine(dest, "human", "human.v001.msp")), Is.False, "older versions stay behind");
            Assert.That(frozen.Select(kv => kv.Key), Is.EqualTo(new[] { "human" }), "a chain with no version is left out");
            Assert.That(frozen["human"]!["versions"]!.AsArray(), Has.Count.EqualTo(1));
            Assert.That(chains.Select(c => (c!["chain"]!.GetValue<string>(), (int)c["version"]!, (int)c["n_spectra"]!)), Is.EqualTo(new[] { ("human", 2, 2) }));
            Assert.That(chains[0]!["sha256"]!.GetValue<string>(), Is.EqualTo(Sha(Path.Combine(root, "human", "human.v002.msp"))));
        });
    }

    [Test]
    public void AFreezeRefusesWhatItCannotCopyAsRegistered()
    {
        string Dest() => Path.Combine(TestSupport.TempDir(), "set");
        Assert.Multiple(() =>
        {
            Assert.That(() => SpectralLibrary.Freeze(Libraries(wrongSha: new string('0', 64)), Dest()),
                Throws.InstanceOf<SearchSetupException>().With.Message.Contains("it is not frozen as it stands"));
            Assert.That(() => SpectralLibrary.Freeze(Libraries(dropV2File: true), Dest()),
                Throws.InstanceOf<SearchSetupException>().With.Message.Contains("does not exist"));
            Assert.That(() => SpectralLibrary.Freeze(Libraries(dropV2Record: true), Dest()),
                Throws.InstanceOf<SearchSetupException>().With.Message.Contains("has no version record"));
            string taken = Dest();
            Directory.CreateDirectory(taken);
            Assert.That(() => SpectralLibrary.Freeze(Libraries(), taken), Throws.InstanceOf<UsageException>().With.Message.Contains("written once"));
        });
    }

    [Test]
    public void ARecordWithoutAHashOrCountIsCopiedAsItStands()
    {
        string dest = Path.Combine(TestSupport.TempDir(), "set");
        var chains = SpectralLibrary.Freeze(Libraries(bare: true), dest);
        Assert.That(File.Exists(Path.Combine(dest, "human", "human.v002.msp")), Is.True);
        Assert.That(chains[0]!["n_spectra"], Is.Null, "nothing to check it against, nothing invented");
    }

    [Test]
    public void ASetLeftHalfCopiedIsReplaced()
    {
        var share = new WorkerShare(TestSupport.TempDir());
        var utc = new DateTime(2026, 12, 12, 17, 0, 0, DateTimeKind.Utc);
        string staging = Path.Combine(share.LibrarySets, "2026-12-12T170000Z.copying");
        Directory.CreateDirectory(staging);
        File.WriteAllText(Path.Combine(staging, "half.msp"), "x");
        var (name, _) = share.PublishLibraries(Libraries(), "after a stop", utc);
        Assert.That(Directory.Exists(staging), Is.False);
        Assert.That(File.Exists(Path.Combine(share.LibrarySets, name, "half.msp")), Is.False);
    }

    [Test]
    public void TheReleaseVerbNamesALibrarySet()
    {
        string share = TestSupport.TempDir();
        string build = TestSupport.TempDir();
        File.WriteAllText(Path.Combine(build, "pxreprise.dll"), "build");
        var (name, _) = new WorkerShare(share).PublishLibraries(Libraries(), "first", new DateTime(2026, 12, 12, 18, 0, 0, DateTimeKind.Utc));
        var data = JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(
            Program.WorkerRelease(new Arguments(["--reason", "libraries", "--library-set", name]), share, build, "1.1.0+abc1234")))!;
        Assert.That((data["generation"]!.GetValue<int>(), data["library_set"]!.GetValue<string>()), Is.EqualTo((1, name)));
    }

    [TestCase(new[] { "worker", "sums" }, "a folder is missing")]
    [TestCase(new[] { "worker", "frobnicate", "x" }, "no such command")]
    public async Task AnUnknownWorkerCommandIsAUsageError(string[] argv, string why)
    {
        var sw = new StringWriter();
        Assert.That(await Program.RunAsync(argv, sw, CancellationToken.None), Is.EqualTo(2), why);
        Assert.That(sw.ToString(), Does.Contain("worker libraries"), why);
    }

    [Test]
    public void ASetIsPublishedWholeWithItsSumsAndRecord()
    {
        var share = new WorkerShare(TestSupport.TempDir());
        var utc = new DateTime(2026, 12, 12, 16, 0, 0, DateTimeKind.Utc);
        var (name, chains) = share.PublishLibraries(Libraries(), "for the equivalence test", utc);
        string set = Path.Combine(share.LibrarySets, name);
        var record = JsonNode.Parse(File.ReadAllText(Path.Combine(set, "set.json")))!;
        Assert.Multiple(() =>
        {
            Assert.That(name, Is.EqualTo("2026-12-12T160000Z"));
            Assert.That(Sha256Sums.Check(set).Problems, Is.Empty);
            Assert.That(Directory.Exists(set + ".copying"), Is.False, "never half a set");
            Assert.That(record["reason"]!.GetValue<string>(), Is.EqualTo("for the equivalence test"));
            Assert.That(record["chains"]!.AsArray(), Has.Count.EqualTo(chains.Count));
        });
        Assert.That(() => share.PublishLibraries(Libraries(), "again", utc), Throws.InstanceOf<UsageException>().With.Message.Contains("exists already"));
    }

    [Test]
    public void AReleaseNamesTheLibrarySetAndTheNextKeepsIt()
    {
        var share = new WorkerShare(TestSupport.TempDir());
        string build = TestSupport.TempDir();
        File.WriteAllText(Path.Combine(build, "pxreprise.dll"), "build");
        var plain = share.Release(build, "1.1.0+abc1234", null, null, null, "no libraries yet");
        Assert.That(File.ReadAllText(share.CurrentFile), Does.Not.Contain("library_set"), "an older worker refuses a key it does not know");
        Assert.That(share.LibrarySetIdentity(plain), Is.Null);

        var (name, _) = share.PublishLibraries(Libraries(), "first", new DateTime(2026, 12, 12, 16, 0, 0, DateTimeKind.Utc));
        var named = share.Release(build, "1.1.0+abc1234", null, null, null, "libraries", librarySet: name);
        var kept = share.Release(build, "1.1.0+abc1234", null, null, null, "again");
        Assert.Multiple(() =>
        {
            Assert.That(named.LibrarySet, Is.EqualTo(name));
            Assert.That(kept.LibrarySet, Is.EqualTo(name), "a value not given keeps the release's");
            Assert.That(share.ReadCurrent(), Is.EqualTo(kept));
            Assert.That(share.LibrarySetIdentity(kept), Is.EqualTo(Sha256Sums.Identity(Path.Combine(share.LibrarySets, name, Sha256Sums.FileName))));
            Assert.That(File.ReadAllLines(share.ReleasesFile).Last().Split('\t').Last(), Is.EqualTo(name));
        });
        Assert.That(() => share.Release(build, "1.1.0+abc1234", null, null, null, "x", librarySet: "no-such-set"),
            Throws.InstanceOf<UsageException>().With.Message.Contains("worker libraries"));
    }

    [Test]
    public void AnOlderReleasesFileGainsTheLibrarySetColumnAndKeepsItsRows()
    {
        var share = new WorkerShare(TestSupport.TempDir());
        string build = TestSupport.TempDir();
        File.WriteAllText(Path.Combine(build, "pxreprise.dll"), "build");
        Directory.CreateDirectory(share.Control);
        const string old = "utc\tgeneration\tpxreprise\tsoftware\tmetamorpheus\tdotnet\tdatabase_set\treason";
        const string row = "2026-11-24T00:00:00Z\t25\t1.0.3+def5678\tpxreprise-def5678\t\t\t\tswap";
        File.WriteAllText(share.ReleasesFile, old + "\r\n" + row + "\r\n");
        share.Release(build, "1.1.0+abc1234", null, null, null, "after");
        var lines = File.ReadAllLines(share.ReleasesFile);
        Assert.Multiple(() =>
        {
            Assert.That(lines[0], Is.EqualTo(old + "\tlibrary_set"));
            Assert.That(lines[1], Is.EqualTo(row), "an earlier row is left as it was");
            Assert.That(lines, Has.Length.EqualTo(3));
            Assert.That(lines[2].Split('\t'), Has.Length.EqualTo(9));
        });
    }

    [Test]
    public async Task TheLibrariesVerbFreezesTheMachinesChainsOntoTheShare()
    {
        string root = Libraries();
        string dir = TestSupport.TempDir();
        string machine = TestSupport.WriteFile(dir, "m.toml", $"work_root = '{dir}'\nspectral_library_root = '{root}'\n[metamorpheus]\n\"1.1.16\" = 'x'\n");
        string share = Path.Combine(dir, "share");
        var sw = new StringWriter();
        int rc = await Program.RunAsync(["worker", "libraries", share, "--machine", machine, "--reason", "first set"], sw, CancellationToken.None);
        var data = JsonNode.Parse(sw.ToString())!["data"]!;
        Assert.Multiple(() =>
        {
            Assert.That(rc, Is.EqualTo(0), sw.ToString());
            Assert.That(Directory.Exists(Path.Combine(share, "libraries", data["library_set"]!.GetValue<string>())), Is.True);
            Assert.That(data["chains"]!.AsArray(), Has.Count.EqualTo(1));
        });
    }
}
