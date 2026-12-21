using System.Text.Json.Nodes;
using PXReprise.Bundle;
using PXReprise.Catalog;
using PXReprise.Ingest;

namespace PXReprise.Data.Tests;

/// <summary><c>datarepo prune</c> (aging DATAREPO-93): what a store holds that no catalog needs goes, and nothing else does.</summary>
/// <remarks>One real bundle of the fixture instance, and copies of it under other ids and dates. A catalog of the real one is
/// built into a folder, which is what makes a copy older or newer than what is served.</remarks>
public class StorePruneTests
{
    private const string Dataset = "PXD999999";
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 1, 2, 3, TimeSpan.Zero);

    private string _root = "";
    private BundleRef _served = null!;
    private readonly List<string> _links = [];
    private string Store => Path.Combine(_root, "store");
    private string Catalogs => Path.Combine(_root, "catalogs");

    [SetUp]
    public void BuildAStoreAndItsCatalog()
    {
        _root = Path.Combine(Path.GetTempPath(), "datarepo-prune-" + Guid.NewGuid().ToString("N")[..12]);
        Copy(DataPaths.Instance, Path.Combine(_root, "data"));
        var result = Ingester.Ingest(Path.Combine(_root, "data", "manifest.yaml"), Dataset, Store, rules: IngestRules.Current);
        _served = BundleRef.Load(result.BundlePath);
        Build(_served);
    }

    [TearDown]
    public void RemoveScratch()
    {
        foreach (var link in _links) Directory.Delete(link);
        _links.Clear();
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private static void Copy(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var path = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Copy(file, path);
        }
    }

    private CatalogResult Build(BundleRef bundle) => CatalogBuilder.BuildCatalog([bundle], Catalogs);

    /// <summary>A copy of the served bundle under another id, written at another time.</summary>
    private BundleRef Bundle(string id, string writtenUtc, string dataset = Dataset, string? folder = null)
    {
        var to = Path.Combine(Store, dataset, folder ?? id);
        Copy(_served.Path, to);
        Stamp(to, writtenUtc, dataset, id);
        return BundleRef.Load(to);
    }

    private static void Stamp(string bundle, string writtenUtc, string? dataset = null, string? id = null)
    {
        var path = Path.Combine(bundle, BundleWriter.ManifestName);
        var doc = JsonNode.Parse(File.ReadAllText(path))!;
        doc["written_utc"] = writtenUtc;
        if (dataset is not null) doc["dataset_id"] = dataset;
        if (id is not null) doc["bundle_id"] = id;
        File.WriteAllText(path, doc.ToJsonString());
    }

    private string Run(string engine, string id)
    {
        var folder = Path.Combine(Store, "_engine", engine, id);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "rows.parquet"), "rows");
        File.WriteAllText(Path.Combine(folder, "run.json"),
            $$"""{"engine": "{{engine}}", "artefact_id": "{{id}}", "schema_version": "0.0.16", "written_utc": "2026-10-01T00:00:00+00:00", "inputs": { }, "tables": { } }""");
        return folder;
    }

    private PrunePlan Plan() => StorePrune.Plan(Store, [Catalogs]);

    private List<string> Everything() =>
        Directory.EnumerateFiles(Store, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(Store, f)).Order(StringComparer.Ordinal).ToList();

    private const string Before = "2020-01-01T00:00:00+00:00", After = "2099-01-01T00:00:00+00:00";

    [Test]
    public void OnlyWhatNothingNeedsIsListedAndNothingIsTouched()
    {
        Bundle("0000000000000001", Before);
        Bundle("0000000000000002", After);
        Bundle("0000000000000003", Before, dataset: "PXD000003");
        Bundle("0000000000000004", "2020-01-02T00:00:00+00:00", dataset: "PXD000003");
        Run("go.annotate_groups", "aaaaaaaaaaaaaaaa");
        Run("logs.resolve_genes", "bbbbbbbbbbbbbbbb");
        var before = Everything();

        var plan = Plan();

        var bundle = plan.Items.Single(i => i.Kind == "bundle");
        var files = new DirectoryInfo(Path.Combine(Store, Dataset, "0000000000000001")).GetFiles("*", SearchOption.AllDirectories);
        Assert.Multiple(() =>
        {
            Assert.That(plan.Items.Select(i => i.Folder),
                Is.EqualTo(new[] { $"{Dataset}/0000000000000001", "_engine/go.annotate_groups/aaaaaaaaaaaaaaaa" }),
                "a newer bundle, a dataset no catalog reads, and another engine's run all stay");
            Assert.That(bundle.Why, Is.EqualTo($"replaced by {_served.BundleId}"));
            Assert.That((bundle.Files, bundle.Bytes), Is.EqualTo(((long)files.Length, files.Sum(f => f.Length))));
            Assert.That((plan.Read, plan.DatasetUnread, plan.Newer, plan.Left.Count), Is.EqualTo((1, 2, 1, 0)));
            Assert.That(Everything(), Is.EqualTo(before), "a plan changes nothing");
        });
    }

    [Test]
    public void ABundleAnyKeptCatalogReadsStays()
    {
        var older = Bundle("0000000000000001", Before);
        Bundle("0000000000000000", "2019-01-01T00:00:00+00:00");
        Build(older);
        Build(_served);
        Assert.That(Directory.EnumerateFiles(Catalogs, "catalog-*.duckdb").Count(), Is.EqualTo(2), "two catalogs, and latest.json names the newer");
        var plan = Plan();
        Assert.That(plan.Items.Select(i => i.Folder), Is.EqualTo(new[] { $"{Dataset}/0000000000000000" }));
        Assert.That((plan.Read, plan.Catalogs.Count), Is.EqualTo((2, 2)));
    }

    [Test]
    public void DeletingLeavesEachRecordAndTheCatalogAnswersAsBefore()
    {
        var old = Bundle("0000000000000001", Before);
        var run = Run("go.annotate_groups", "aaaaaaaaaaaaaaaa");
        File.SetAttributes(Path.Combine(old.Path, "psms.parquet"), FileAttributes.ReadOnly);
        var catalog = CatalogPointer.Resolve(Catalogs);
        const string sql = "SELECT count(*), count(DISTINCT peptidoform_id) FROM peptidoforms";
        var answer = CatalogBuilder.RunQuery(catalog, sql).Rows.Single();

        var result = StorePrune.Delete(Plan(), Now);

        var records = Path.Combine(Store, "_pruned", "20261208T010203Z");
        Assert.Multiple(() =>
        {
            Assert.That(result.Deleted, Has.Count.EqualTo(2));
            Assert.That(result.Left, Is.Empty);
            Assert.That(result.Records, Is.EqualTo(records));
            Assert.That(Directory.Exists(old.Path) || Directory.Exists(run), Is.False);
            Assert.That(Directory.EnumerateFiles(records, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(records, f).Replace('\\', '/')).Order(StringComparer.Ordinal),
                Is.EqualTo(new[] { $"{Dataset}/0000000000000001/bundle.json", "_engine/go.annotate_groups/aaaaaaaaaaaaaaaa/run.json", "pruned.tsv" }));
            Assert.That(File.ReadAllLines(Path.Combine(records, "pruned.tsv"))[1], Does.StartWith($"bundle\t{Dataset}/0000000000000001\treplaced by {_served.BundleId}\t{Before}\t"));
            Assert.That(CatalogBuilder.RunQuery(catalog, sql).Rows.Single(), Is.EqualTo(answer));
            Assert.That(CatalogBuilder.DiscoverBundles(Store, Dataset).Select(b => b.BundleId), Is.EqualTo(new[] { _served.BundleId }), "and a build chooses what it did");
        });
        Assert.That(Plan().Items, Is.Empty, "a second prune has nothing to do, and reads no record as a bundle");
    }

    [Test]
    public void AnEarlierPruneThatWasStoppedIsFinished()
    {
        var aside = Path.Combine(Store, "_pruned", "20261201T000000Z", Dataset, "0000000000000009");
        Copy(_served.Path, aside);
        StorePrune.Delete(Plan(), Now);
        Assert.That(Directory.EnumerateFileSystemEntries(aside).Select(Path.GetFileName), Is.EqualTo(new[] { "bundle.json" }));
    }

    [Test]
    public void AFolderThatChangedOrCannotBeMovedIsLeftWhole()
    {
        var rewritten = Bundle("0000000000000001", Before);
        var gone = Bundle("0000000000000002", Before);
        var blocked = Bundle("0000000000000003", Before);
        var plan = Plan();
        Assert.That(plan.Items, Has.Count.EqualTo(3));
        Stamp(rewritten.Path, After);
        Directory.Delete(gone.Path, true);
        // A folder in use cannot be moved on Windows. Anything already where it would go stops the move everywhere.
        Directory.CreateDirectory(Path.Combine(Store, "_pruned", "20261208T010203Z", Dataset, "0000000000000003"));

        var result = StorePrune.Delete(plan, Now);

        Assert.Multiple(() =>
        {
            Assert.That(result.Deleted, Is.Empty);
            Assert.That(result.Left.Select(l => l.Folder), Is.EqualTo(new[] { $"{Dataset}/0000000000000001", $"{Dataset}/0000000000000002", $"{Dataset}/0000000000000003" }));
            Assert.That(result.Left[0].Why, Is.EqualTo("it was written again after it was listed"));
            Assert.That(result.Left.Skip(1).Select(l => l.Why), Is.All.StartsWith("it could not be moved aside"));
            foreach (var kept in new[] { rewritten, blocked })
                Assert.That(Directory.EnumerateFiles(kept.Path, "*", SearchOption.AllDirectories).Count(),
                    Is.EqualTo(Directory.EnumerateFiles(_served.Path, "*", SearchOption.AllDirectories).Count()), "every file of it");
        });
    }

    [Test]
    [Platform("Win")]
    public void ABundleSomethingHasOpenIsLeftWhole()
    {
        var open = Bundle("0000000000000001", Before);
        using (File.OpenRead(Path.Combine(open.Path, "psms.parquet")))
        {
            var result = StorePrune.Delete(Plan(), Now);
            Assert.That(result.Left.Single().Why, Does.StartWith("it could not be moved aside"));
        }
        Assert.That(StorePrune.Delete(Plan(), Now.AddSeconds(1)).Deleted, Has.Count.EqualTo(1), "and goes once it is closed");
    }

    /// <summary>A link leads out of the store, so nothing is deleted through one: not in a bundle, and not on the way to one.</summary>
    [Test]
    public void ALinkIsNeverFollowed()
    {
        var outside = Path.Combine(_root, "outside");
        var linked = Bundle("0000000000000001", Before);
        Copy(linked.Path, Path.Combine(outside, "kept"));
        Link(Path.Combine(linked.Path, "link"), outside);

        Run("go.annotate_groups", "aaaaaaaaaaaaaaaa");
        var engine = Path.Combine(Store, "_engine", "go.annotate_groups");
        Directory.Move(engine, Path.Combine(_root, "runs"));
        Link(engine, Path.Combine(_root, "runs"));

        Copy(linked.Path.Replace("0000000000000001", _served.BundleId), Path.Combine(_root, "elsewhere", "0000000000000005"));
        Link(Path.Combine(Store, "PXD000005"), Path.Combine(_root, "elsewhere"));

        var result = StorePrune.Delete(Plan(), Now);
        Assert.Multiple(() =>
        {
            Assert.That(result.Deleted, Is.Empty);
            Assert.That(result.Left.Select(l => l.Folder), Is.EqualTo(new[] { $"{Dataset}/0000000000000001", "_engine/go.annotate_groups/aaaaaaaaaaaaaaaa" }));
            Assert.That(result.Left.Select(l => l.Why), Is.All.Contains("a link to another folder"));
            Assert.That(Directory.EnumerateFiles(Path.Combine(outside, "kept")), Is.Not.Empty);
            Assert.That(File.Exists(Path.Combine(_root, "runs", "aaaaaaaaaaaaaaaa", "rows.parquet")));
        });
    }

    [Test]
    public void NothingIsDeletedThroughALinkedRecordsFolder()
    {
        var old = Bundle("0000000000000001", Before);
        var outside = Directory.CreateDirectory(Path.Combine(_root, "outside")).FullName;
        File.WriteAllText(Path.Combine(outside, "someone's.txt"), "kept");
        Link(Path.Combine(Store, "_pruned"), outside);
        Assert.That(() => StorePrune.Delete(Plan(), Now), Throws.InstanceOf<CatalogException>().With.Message.Contains("is a link to another folder"));
        Assert.That(Directory.Exists(old.Path) && File.Exists(Path.Combine(outside, "someone's.txt")));
    }

    /// <summary>A junction on Windows, which needs no privilege; a symbolic link elsewhere.</summary>
    private void Link(string at, string to)
    {
        _links.Add(at);
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(at, to);
            return;
        }
        using var made = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", at, to]) { RedirectStandardOutput = true })!;
        made.WaitForExit();
        Assert.That(made.ExitCode, Is.Zero, "the junction was made");
    }

    [Test]
    public void AFolderNotNamedByItsOwnRecordIsLeft()
    {
        Bundle("0000000000000001", Before, folder: "0000000000000001-backup");
        var plan = Plan();
        Assert.That(plan.Items, Is.Empty);
        Assert.That(plan.Left.Single(), Is.EqualTo(new PruneLeft($"{Dataset}/0000000000000001-backup", $"its bundle.json names it {Dataset}/0000000000000001")));
    }

    /// <summary>Each case leaves what is needed unknown, so nothing is listed and nothing is deleted.</summary>
    [TestCase("no store", "no store at")]
    [TestCase("no catalog folder", "no catalog folder at")]
    [TestCase("no catalog folder named", "needs the catalog folder")]
    [TestCase("a folder nothing was built into", "nothing has been built into it yet")]
    [TestCase("a catalog being built", "a catalog is being built there")]
    [TestCase("a catalog that cannot be read", "cannot be read, so what it needs is not known")]
    [TestCase("a catalog of another store", "which is not in")]
    public void IsRefusedWhenWhatIsNeededIsNotKnown(string what, string message)
    {
        Bundle("0000000000000001", Before);
        var (store, catalogs) = (Store, new List<string> { Catalogs });
        switch (what)
        {
            case "no store": store = Path.Combine(_root, "nowhere"); break;
            case "no catalog folder": catalogs = [Path.Combine(_root, "nowhere")]; break;
            case "no catalog folder named": catalogs = []; break;
            case "a folder nothing was built into": catalogs = [Catalogs, Directory.CreateDirectory(Path.Combine(_root, "empty")).FullName]; break;
            case "a catalog being built": File.WriteAllText(Path.Combine(Catalogs, ".catalog-0123456789abcdef.duckdb.0123456789abcdef.building"), ""); break;
            case "a catalog that cannot be read": File.WriteAllText(Path.Combine(Catalogs, "catalog-0123456789abcdef.duckdb"), "not a database, though it is named as one"); break;
            case "a catalog of another store": store = Directory.CreateDirectory(Path.Combine(_root, "other")).FullName; break;
        }
        var e = Assert.Throws<CatalogException>(() => StorePrune.Plan(store, catalogs));
        Assert.That(e!.Message, Does.Contain(message));
    }

    [Test]
    public void TheCommandChangesNothingUntilToldToDelete()
    {
        var old = Bundle("0000000000000001", Before);
        (int Exit, string Text) Prune(params string[] more)
        {
            var output = new StringWriter();
            var exit = PXReprise.DataCli.StoreCommands.Prune(["--store", Store, "--catalogs", Catalogs, .. more], output);
            return (exit, output.ToString());
        }

        var dry = Prune();
        Assert.Multiple(() =>
        {
            Assert.That(dry.Exit, Is.Zero);
            Assert.That(dry.Text, Does.Match($@"^bundle +\d+\.\d MB  {Dataset}/0000000000000001  replaced by {_served.BundleId}"));
            Assert.That(dry.Text, Does.Contain("keeps 1 bundle(s) that 1 catalog(s) read, 0 of datasets that none reads, and 0 newer than any read"));
            Assert.That(dry.Text, Does.Contain("would delete 1 replaced bundle(s)").And.Contain("Nothing was changed"));
            Assert.That(Directory.Exists(old.Path));
        });

        var done = Prune("--delete");
        Assert.Multiple(() =>
        {
            Assert.That(done.Exit, Is.Zero);
            Assert.That(done.Text, Does.Contain("deleted 1 replaced bundle(s)").And.Contain("_pruned").And.Not.Contain("Nothing was changed"));
            Assert.That(Directory.Exists(old.Path), Is.False);
        });

        Bundle("0000000000000002", Before, folder: "misnamed");
        var left = Prune("--delete");
        Assert.That((left.Exit, left.Text.Contains($"left    {Dataset}/misnamed: ")), Is.EqualTo((1, true)), "something that should have gone could not");
        Assert.That(PXReprise.DataCli.Cli.Run(["prune", "--store", Path.Combine(_root, "nowhere"), "--catalogs", Catalogs]), Is.EqualTo(1));
        Assert.That(PXReprise.DataCli.Cli.Run(["prune", "--store", Store]), Is.EqualTo(2), "a prune that names no catalogs could keep nothing");
    }
}
