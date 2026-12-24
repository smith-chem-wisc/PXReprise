using System.Globalization;
using System.Text;
using PXReprise.Bundle;
using PXReprise.Catalog;
using PXReprise.Ingest;
using PXReprise.Mcp;

namespace PXReprise.Data.Tests;

/// <summary>The checks asked of every dataset (<c>dataset_checks</c>, aging REQ-DATAREPO-8): registered in the manifest, their results read from
/// its file, and every gap filled by the build, so that a dataset nobody judged never reads like one that passed.</summary>
[NonParallelizable]
public class DatasetChecksTests
{
    private const string CreditLine = "credit: Test Working Group\n";
    private const string Registered = "dataset_checks:\n  file: checks.tsv\n  checks:\n"
        + "    age_run_order:\n      question: Does age follow the run order?\n      measures: T\n      applies_to: label_free\n      uses: [age_analysis]\n"
        + "    age_channel_order:\n      question: Does age follow the channel?\n      applies_to: isobaric\n      uses: age_analysis\n"
        + "    individuals:\n      question: How many individuals are in each group?\n";
    private const string Header = "dataset_id\tbundle_id\tcheck_name\tstate\tcomparison\ttissue\tn_samples\tvalue\tthreshold\tdefinition_id\tdefinition_version\tsentence\tmade_by\n";

    private string _root = "", _bundle = "";
    private string Store => Path.Combine(_root, "store");
    private string ManifestPath => Path.Combine(_root, "data", "manifest.yaml");

    [OneTimeSetUp]
    public void MakeScratch()
    {
        _root = Path.Combine(Path.GetTempPath(), "datarepo-checks-" + Guid.NewGuid().ToString("N"));
        var from = DataPaths.Instance;
        var to = Path.Combine(_root, "data");
        Directory.CreateDirectory(to);
        foreach (var dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)));
        _bundle = BundleRef.Load(Ingester.Ingest(ManifestPath, "PXD999999", Store, rules: IngestRules.Current).BundlePath).BundleId;
        _plainManifest = File.ReadAllText(ManifestPath).Replace("\r\n", "\n");
        Assert.That(_plainManifest, Does.Contain(CreditLine), "the fixture manifest changed under this test");
    }

    private string _plainManifest = "";

    [OneTimeTearDown]
    public void RemoveScratch()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private Manifest Write(string registered, string rows)
    {
        File.WriteAllText(ManifestPath, _plainManifest.Replace(CreditLine, CreditLine + registered));
        File.WriteAllText(Path.Combine(_root, "data", "checks.tsv"), rows, new UTF8Encoding(false));
        return Manifest.Load(ManifestPath);
    }

    private CatalogResult Build(string name, Manifest manifest)
    {
        var bundles = CatalogBuilder.SelectBundles(manifest, ["PXD999999"], Store);
        var (artefacts, checks) = CatalogBuilder.SelectArtefacts(Store, bundles);
        var built = CatalogBuilder.BuildCatalog(bundles, Path.Combine(_root, name), instance: manifest.Instance, artefacts: artefacts, engineChecks: checks, manifest: manifest);
        Assert.That(CatalogBuilder.CatalogId(bundles, [], artefacts, manifest: manifest), Is.EqualTo(built.CatalogId));
        return built;
    }

    private static List<object?[]> Rows(CatalogResult built, string sql) => CatalogBuilder.RunQuery(built.Path, sql).Rows.ToList();

    [Test]
    public void EveryDatasetHasARowForEveryCheckAndTheWorstResultStands()
    {
        var plain = Build("plain.duckdb", Write("", ""));
        Assert.That(Rows(plain, "SELECT (SELECT count(*) FROM dataset_checks), (SELECT count(*) FROM dataset_fitness), checks FROM dataset_overview").Single(),
            Is.EqualTo(new object?[] { 0L, 0L, null }), "no check is registered, which is not 'nothing is wrong'");

        var rows = Header
            + $"PXD999999\t{_bundle}\tage_run_order\tpass\told v young\tliver\t24\t1.01\t2\tX:DEF\tv1\tno trend\tcard.cs\n"
            + $"PXD999999\t{_bundle}\tage_run_order\tcaution\told v young\tbrain\t24\t4.09\t2\tX:DEF\tv1\tage follows the run order\tcard.cs\n"
            + "PXD000001\taaaa\tage_run_order\tpass\t\t\t\t\t\t\t\tno trend\t\n";
        var built = Build("judged.duckdb", Write(Registered, rows));
        Assert.Multiple(() =>
        {
            Assert.That(Rows(built, "SELECT check_name, state, n_results, n_in_state, comparisons, sentences, needed_for FROM dataset_fitness ORDER BY 1"), Is.EqualTo(new[]
            {
                new object?[] { "age_channel_order", "not_applicable", 1L, 1L, new List<string>(), new List<string> { "This check is for isobaric datasets." }, new List<string> { "age_analysis" } },
                new object?[] { "age_run_order", "caution", 2L, 1L, new List<string> { "old v young, brain" }, new List<string> { "age follows the run order" }, new List<string> { "age_analysis" } },
                new object?[] { "individuals", "not_checked", 1L, 1L, new List<string>(), new List<string> { "Nobody has judged this dataset for it." }, null },
            }));
            Assert.That(Rows(built, "SELECT checks FROM dataset_overview").Single()[0],
                Is.EqualTo(new List<string> { "age_channel_order: not_applicable", "age_run_order: caution", "individuals: not_checked" }));
            Assert.That(Rows(built, "SELECT tissue, n_samples, value, threshold, measures, definition_id, definition_version, made_by, question FROM dataset_checks WHERE state = 'caution'").Single(),
                Is.EqualTo(new object?[] { "brain", 24L, 4.09, 2.0, "T", "X:DEF", "v1", "card.cs", "Does age follow the run order?" }));
            Assert.That(Rows(built, "SELECT DISTINCT made_by FROM dataset_checks WHERE check_name <> 'age_run_order'").Single()[0], Is.EqualTo(CatalogBuilder.FilledByBuild));
            Assert.That(built.FailedChecks, Is.Empty);
            Assert.That(Rows(built, "SELECT count(*) FROM catalog_meta WHERE notes::VARCHAR LIKE '%checks.tsv%'").Single()[0], Is.EqualTo(1L), "where the results came from");
            Assert.That(built.CatalogId, Is.Not.EqualTo(plain.CatalogId));
            Assert.That(Build("asked.duckdb", Write(Registered.Replace("the run order?", "the order?"), rows)).CatalogId, Is.Not.EqualTo(built.CatalogId), "another question");
            Assert.That(Build("worded.duckdb", Write(Registered, rows.Replace("no trend", "none"))).CatalogId, Is.Not.EqualTo(built.CatalogId), "another result");
        });
        var said = built.Checks.Single(c => c.Name.StartsWith("dataset_checks (", StringComparison.Ordinal));
        Assert.That((said.Ok, said.Observed, said.Expected, said.Detail), Is.EqualTo((true, (object?)1, (object?)2,
            "1 read not_checked, 0 of them because the result given is for another bundle of the dataset; results are given for 1 dataset(s) this catalog does not hold: PXD000001")));
    }

    /// <summary>A result was made on a bundle. After a re-search it says nothing about the data served.</summary>
    [Test]
    public void AResultForAnotherBundleIsNotServed()
    {
        var built = Build("stale.duckdb", Write(Registered, Header + "PXD999999\t0000000000000000\tage_run_order\tpass\t\t\t\t\t\t\t\tno trend\t\n"));
        Assert.That(Rows(built, "SELECT state, bundle_id, sentence FROM dataset_checks WHERE check_name = 'age_run_order'").Single(),
            Is.EqualTo(new object?[] { "not_checked", _bundle, "It was judged on an earlier version of this dataset's results, not on the one served here." }));
        Assert.That(built.Checks.Single(c => c.Name.StartsWith("dataset_checks (", StringComparison.Ordinal)).Detail, Does.Contain("1 of them because"));
    }

    /// <summary>An answer says what did not pass, or was never judged, for a use of the tables it read (D19), and says nothing of what passed.</summary>
    [Test]
    public void AnAnswerNamesTheChecksThatDidNotPass()
    {
        string Row(string state, string tissue, string sentence) => $"PXD999999\t{_bundle}\tage_run_order\t{state}\told v young\t{tissue}\t\t\t\t\t\t{sentence}\t\n";
        Dictionary<string, object?> Entry(CatalogServer server, string sql) => ((List<Dictionary<string, object?>>)server.Sql(sql)["checks_not_passed"]!).Single();
        const string values = "SELECT dataset_id, count(*) FROM quant_values GROUP BY 1";

        using (var server = new CatalogServer(Build("answers.duckdb", Write(Registered, Header + Row("caution", "liver", "age follows the run order"))).Path))
        {
            var entry = Entry(server, values);
            var pooled = server.Sql("SELECT median(value) FROM quant_values");
            Assert.Multiple(() =>
            {
                Assert.That((entry["check"], entry["state"], entry["reason"]), Is.EqualTo(((object?)"age_run_order", (object?)"caution", (object?)"age follows the run order")));
                Assert.That(entry["datasets"], Is.EqualTo(new List<string> { "PXD999999" }));
                Assert.That(server.Sql("SELECT DISTINCT dataset_id FROM peptidoforms_1pct").Keys, Has.None.Contain("checks_not_passed"), "no use of it needs an age check");
                Assert.That(pooled.Keys, Does.Not.Contain("checks_not_passed"));
                Assert.That((string)pooled["other_checks_not_passed"]!, Does.StartWith("1 dataset(s) that this answer does not name"));
            });
            var text = (string)pooled["other_checks_not_passed"]!;
            Assert.That(server.Sql(text[text.IndexOf("SELECT ", StringComparison.Ordinal)..])["row_count"], Is.EqualTo(1L), "the statement it gives runs");
        }
        using (var server = new CatalogServer(Build("silent.duckdb", Write(Registered, Header)).Path))
            Assert.That(Entry(server, values)["state"], Is.EqualTo("not_checked"), "silence is not approval");
        using (var server = new CatalogServer(Build("passed.duckdb", Write(Registered, Header + Row("pass", "liver", "no trend"))).Path))
            Assert.That(server.Sql(values).Keys, Has.None.Contain("checks_not_passed"));
        var many = string.Concat(Enumerable.Range(1, 4).Select(i => Row("caution", $"tissue {i}", $"reason {i}")));
        using (var server = new CatalogServer(Build("many.duckdb", Write(Registered, Header + many)).Path))
        {
            var reason = (string)Entry(server, values)["reason"]!;
            Assert.That(reason, Does.StartWith("4 different reasons: "));
            Assert.That(server.Sql(reason[reason.IndexOf("SELECT ", StringComparison.Ordinal)..])["row_count"], Is.EqualTo(1L));
        }
    }

    [TestCase("dataset_checks: checks.tsv\n", "must be a mapping whose `checks`")]
    [TestCase("dataset_checks:\n  file: checks.tsv\n", "must be a mapping whose `checks`")]
    [TestCase("dataset_checks:\n  files: x\n  checks:\n    a:\n      question: Q\n", "has the key 'files'; the keys are file, checks")]
    [TestCase("dataset_checks:\n  file: \"\"\n  checks:\n    a:\n      question: Q\n", "file must be the path of a TSV")]
    [TestCase("dataset_checks:\n  file: none.tsv\n  checks:\n    a:\n      question: Q\n", "no dataset checks at")]
    [TestCase("dataset_checks:\n  checks:\n    a: Q\n", "checks.a must be a mapping with a `question`")]
    [TestCase("dataset_checks:\n  checks:\n    a:\n      measures: T\n", "checks.a has no `question`")]
    [TestCase("dataset_checks:\n  checks:\n    a:\n      question: \" \"\n", "question must be a non-empty text")]
    [TestCase("dataset_checks:\n  checks:\n    a:\n      question: Q\n      applies_to: TMT\n", "applies_to is 'TMT'; it must be one of label_free, isobaric")]
    [TestCase("dataset_checks:\n  checks:\n    a:\n      question: Q\n      uses: [ageing]\n", "uses names 'ageing'; the uses are ")]
    public void AMalformedKeyIsRefused(string registered, string message) =>
        Assert.That(() => Write(registered, Header).Checks(), Throws.TypeOf<ManifestException>().With.Message.Contains(message));

    [TestCase("PXD1\tb\tindividual\tpass\t\t\t\t\t\t\t\ts\t\n", ":2: check 'individual' is not registered")]
    [TestCase("PXD1\tb\tindividuals\tok\t\t\t\t\t\t\t\ts\t\n", ":2: state is 'ok'; it must be one of fail, caution, not_checked, pass, not_applicable")]
    [TestCase("PXD1\tb\tindividuals\tpass\t\t\t\t\t\t\t\t\t\n", ":2: sentence is empty, and every row must give one")]
    [TestCase("PXD1\tb\tindividuals\tpass\t\t\t2.5\t\t\t\t\ts\t\n", ":2: n_samples is '2.5', which is not a count")]
    [TestCase("PXD1\tb\tindividuals\tpass\t\t\t\tinf.\t\t\t\ts\t\n", ":2: value is 'inf.', which is not a number")]
    [TestCase("PXD1\tb\tindividuals\tpass\t\t\t\t\t\t\t\ts\t\nPXD1\tb\tindividuals\tfail\t\t\t\t\t\t\t\ts\t\n", ":3: PXD1 has this check, comparison, tissue and method twice (also on line 2)")]
    public void AMalformedRowIsRefused(string rows, string message) =>
        Assert.That(() => Write(Registered, Header + rows).Checks(), Throws.TypeOf<ManifestException>().With.Message.Contains(message));

    [Test]
    public void TheManifestCommandReadsTheChecksAndExitsOneOnAMalformedOne()
    {
        Write(Registered, Header + "PXD1\tb\tindividuals\tpass\t\t\t\t\t\t\t\ts\t\n");
        var ok = Datarepo("manifest", ManifestPath);
        Assert.That(ok.Code, Is.EqualTo(0), ok.Stderr);
        Assert.That(ok.Stdout, Does.Contain("checks   age_channel_order, age_run_order, individuals\n     1 result(s) for 1 dataset(s) in "));
        Write(Registered, Header + "PXD1\tb\tindividuals\tgood\t\t\t\t\t\t\t\ts\t\n");
        var bad = Datarepo("manifest", ManifestPath);
        Assert.That((bad.Code, bad.Stdout.Contains("checks   REFUSED ")), Is.EqualTo((1, true)));
        Assert.That(bad.Stderr, Does.Contain("dataset_checks is malformed; build would refuse it"));
    }

    private static (int Code, string Stdout, string Stderr) Datarepo(params string[] argv)
    {
        var (stdout, stderr) = (new StringWriter(), new StringWriter());
        var (oldOut, oldErr, oldCulture) = (Console.Out, Console.Error, CultureInfo.CurrentCulture);
        Console.SetOut(stdout);
        Console.SetError(stderr);
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            var code = PXReprise.DataCli.Cli.Run(argv);
            return (code, stdout.ToString().Replace("\r\n", "\n"), stderr.ToString().Replace("\r\n", "\n"));
        }
        finally
        {
            Console.SetOut(oldOut);
            Console.SetError(oldErr);
            CultureInfo.CurrentCulture = oldCulture;
        }
    }

    [Test]
    public void ARegisteredCheckNeedsNoFile() =>
        Assert.That(Write(Registered.Replace("  file: checks.tsv\n", ""), "").Checks()!.Rows, Is.Empty);
}
