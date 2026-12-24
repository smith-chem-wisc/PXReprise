using PXReprise.Bundle;
using PXReprise.Catalog;
using PXReprise.Ingest;
using PXReprise.Mcp;

namespace PXReprise.Data.Tests;

/// <summary>G84: the catalog takes each dataset's NON-content manifest fields (notes, flags, status, ...) from the
/// manifest it is built with, so a reworded note reaches readers at the next build, with no re-ingest.</summary>
/// <remarks>Runs on the current rules, outside any <see cref="SchemaContract.Python0320"/> scope: a parity build
/// writes no <c>dataset_annotations</c>, which <c>CatalogTests</c> proves by matching Python 0.32.0's catalogs.</remarks>
public class CatalogAnnotationTests
{
    private static string RepoRoot() => DataPaths.Root;

    private string _root = "";
    private string Store => Path.Combine(_root, "store");
    private string ManifestPath => Path.Combine(_root, "data", "manifest.yaml");

    [SetUp]
    public void MakeScratch()
    {
        _root = Path.Combine(Path.GetTempPath(), "datarepo-annotations-" + Guid.NewGuid().ToString("N"));
        var from = DataPaths.Instance;
        var to = Path.Combine(_root, "data");
        Directory.CreateDirectory(to);
        foreach (var dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)));
    }

    [TearDown]
    public void RemoveScratch()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    /// <summary>Rewrites one line of the scratch manifest; fails if the line is not there, so a fixture change
    /// cannot turn an edit into a no-op.</summary>
    private void EditManifest(string line, string replacement)
    {
        var text = File.ReadAllText(ManifestPath);
        Assert.That(text, Does.Contain(line), "the fixture manifest changed under this test");
        File.WriteAllText(ManifestPath, text.Replace(line, replacement, StringComparison.Ordinal));
    }

    private const string FlagsLine = "    flags: [low_id_rate, no_design_file]\n";

    private (BundleRef Bundle, string BundleJsonSha) Ingest()
    {
        var result = Ingester.Ingest(ManifestPath, "PXD999999", Store, rules: IngestRules.Current);
        var bundle = BundleRef.Load(result.BundlePath);
        return (bundle, BundleWriter.Sha256File(Path.Combine(bundle.Path, BundleWriter.ManifestName)));
    }

    private CatalogResult Build(string name)
    {
        var manifest = Manifest.Load(ManifestPath);
        var bundles = CatalogBuilder.SelectBundles(manifest, ["PXD999999"], Store);
        var (artefacts, checks) = CatalogBuilder.SelectArtefacts(Store, bundles);
        return CatalogBuilder.BuildCatalog(bundles, Path.Combine(_root, name), instance: manifest.Instance,
            artefacts: artefacts, engineChecks: checks, manifest: manifest);
    }

    private static object?[] Annotation(CatalogResult built) =>
        CatalogBuilder.RunQuery(built.Path,
            $"SELECT in_manifest, status, notes, flags, provenance_schema FROM {CatalogBuilder.AnnotationsTable}").Rows.Single();

    [Test]
    public void EveryNonContentFieldIsAnAnnotationOrARunExclusionExceptTheRawRow()
    {
        var expected = DatasetEntry.NonContentFields.Keys.Where(k => k != "raw").Order(StringComparer.Ordinal);
        var served = CatalogBuilder.AnnotationFields.Concat(CatalogBuilder.RunExclusionFields).Concat(CatalogBuilder.RestrictionFields).ToList();
        var decided = served.Concat(CatalogBuilder.NotCarriedFields.Keys).ToList();
        Assert.That(decided.Order(StringComparer.Ordinal), Is.EqualTo(expected),
            "a non-content manifest field must be decided: carried in dataset_annotations, run_exclusions or dataset_restrictions, or not and why");
        Assert.That(served.Distinct(StringComparer.Ordinal).Count(), Is.EqualTo(served.Count), "each field is served once");
        Assert.That(decided.Distinct(StringComparer.Ordinal).Count(), Is.EqualTo(decided.Count), "a field is served or not carried, never both");
        Assert.That(CatalogBuilder.NotCarriedFields.Values, Has.All.Matches<string>(why => !string.IsNullOrWhiteSpace(why)),
            "a field the catalog does not carry says why");
        Assert.That(CatalogBuilder.AnnotationFields.Concat(CatalogBuilder.RunExclusionFields).Intersect(DatasetEntry.ContentFields), Is.Empty);
        var columns = CatalogBuilder.DerivedDocs[CatalogBuilder.AnnotationsTable].Columns.Keys;
        Assert.That(CatalogBuilder.AnnotationFields, Is.SubsetOf(columns), "every annotation column is described");
    }

    [Test]
    public void ARewordedNoteReachesTheCatalogAndMovesItsIdWithoutTouchingTheBundle()
    {
        var (bundle, bundleSha) = Ingest();

        var before = Build("before.duckdb");
        Assert.That(before.FailedChecks, Is.Empty);
        var row = Annotation(before);
        Assert.That(row[0], Is.EqualTo(true));
        Assert.That(row[1], Is.EqualTo("include"));
        Assert.That(row[2], Is.Null, "the fixture entry has no notes");
        Assert.That(row[3], Is.EqualTo(new List<string> { "low_id_rate", "no_design_file" }));
        Assert.That(row[4], Is.EqualTo("aging-provenance/2"));
        Assert.That(CatalogBuilder.RunQuery(before.Path, "SELECT catalog_version FROM catalog_meta").Rows.Single()[0], Is.EqualTo("20"));
        var check = before.Checks.Single(c => c.Kind == "manifest");
        Assert.That((check.Ok, check.Observed, check.Expected, check.Detail), Is.EqualTo((true, (long?)1, (long?)1, (string?)null)));

        EditManifest(FlagsLine, FlagsLine + "    notes: Runs VM_17 and VM_18 are excluded from analysis.\n");
        var noted = Build("noted.duckdb");
        Assert.That(Annotation(noted)[2], Is.EqualTo("Runs VM_17 and VM_18 are excluded from analysis."));
        Assert.That(noted.CatalogId, Is.Not.EqualTo(before.CatalogId), "a catalog telling a reader a different note is a different catalog");

        EditManifest("Runs VM_17 and VM_18 are excluded", "Runs VM_17 and VM_18 (failed QC) are excluded");
        var reworded = Build("reworded.duckdb");
        Assert.That(Annotation(reworded)[2], Is.EqualTo("Runs VM_17 and VM_18 (failed QC) are excluded from analysis."));
        Assert.That(reworded.CatalogId, Is.Not.EqualTo(noted.CatalogId));

        // The bundle is the same bundle, byte for byte, and still the only one: no re-ingest happened or was needed.
        foreach (var built in new[] { before, noted, reworded })
            Assert.That(built.Bundles.Single().BundleId, Is.EqualTo(bundle.BundleId));
        Assert.That(CatalogBuilder.DiscoverBundles(Store, "PXD999999").Select(b => b.BundleId), Is.EqualTo(new[] { bundle.BundleId }));
        Assert.That(BundleWriter.Sha256File(Path.Combine(bundle.Path, BundleWriter.ManifestName)), Is.EqualTo(bundleSha));

        // And the id is a function of what was built from: the recomputation agrees with the build.
        var manifest = Manifest.Load(ManifestPath);
        var (artefacts, _) = CatalogBuilder.SelectArtefacts(Store, reworded.Bundles);
        Assert.That(CatalogBuilder.CatalogId(reworded.Bundles, [], artefacts, manifest: manifest), Is.EqualTo(reworded.CatalogId));
    }

    /// <summary>DATAREPO-74: a dataset's restrictions reach <c>dataset_restrictions</c> and its <c>dataset_overview</c>
    /// row at the next build, move the catalog id and not the bundle's, and an empty entry is told from a missing one.</summary>
    [Test]
    public void ARestrictionReachesTheTableAndTheOverviewRow()
    {
        var (bundle, _) = Ingest();
        static object? Overview(CatalogResult built) =>
            CatalogBuilder.RunQuery(built.Path, "SELECT restrictions FROM dataset_overview").Rows.Single()[0];

        var plain = Build("plain.duckdb");
        Assert.That(Overview(plain), Is.EqualTo(new List<string>()), "an entry with no restrictions restricts nothing");
        Assert.That(CatalogBuilder.RunQuery(plain.Path, $"SELECT count(*) FROM {CatalogBuilder.RestrictionsTable}").Rows.Single()[0], Is.EqualTo(0L));

        EditManifest(FlagsLine, FlagsLine
            + "    restrictions:\n      protein_statistics: \"5 of 10 runs under 400 PSMs\"\n      occupancy: \"a phospho pulldown\"\n");
        var restricted = Build("restricted.duckdb");
        Assert.Multiple(() =>
        {
            Assert.That(Overview(restricted), Is.EqualTo(new List<string> { "occupancy", "protein_statistics" }), "sorted by use");
            Assert.That(CatalogBuilder.RunQuery(restricted.Path,
                    $"SELECT dataset_id, bundle_id, \"use\", reason FROM {CatalogBuilder.RestrictionsTable} ORDER BY \"use\"").Rows,
                Is.EqualTo(new[]
                {
                    new object?[] { "PXD999999", bundle.BundleId, "occupancy", "a phospho pulldown" },
                    new object?[] { "PXD999999", bundle.BundleId, "protein_statistics", "5 of 10 runs under 400 PSMs" },
                }));
            Assert.That(restricted.CatalogId, Is.Not.EqualTo(plain.CatalogId), "a catalog restricting a dataset is a different catalog");
            Assert.That(restricted.Bundles.Single().BundleId, Is.EqualTo(bundle.BundleId), "no re-ingest");
            var manifest = Manifest.Load(ManifestPath);
            var (artefacts, _) = CatalogBuilder.SelectArtefacts(Store, restricted.Bundles);
            Assert.That(CatalogBuilder.CatalogId(restricted.Bundles, [], artefacts, manifest: manifest), Is.EqualTo(restricted.CatalogId));
        });

        // No entry at all: not stated, which is not the same answer as "no restriction".
        var bundles = restricted.Bundles;
        var (noArtefacts, noChecks) = CatalogBuilder.SelectArtefacts(Store, bundles);
        var unlisted = CatalogBuilder.BuildCatalog(bundles, Path.Combine(_root, "unlisted.duckdb"), artefacts: noArtefacts, engineChecks: noChecks);
        Assert.That(Overview(unlisted), Is.Null);
    }

    private const string Run1 = "QE-002106_GM1_a", Run2 = "QE-002107_GM1_b";

    /// <summary>A ruling on the data filters no row, so an answer that reads what it rules on says so itself (D19), and no other does.</summary>
    [Test]
    public void AnAnswerNamesTheRulingsOnTheTablesItRead()
    {
        Ingest();
        EditManifest(FlagsLine, FlagsLine + "    restrictions:\n      occupancy: \"a phospho pulldown\"\n      age_analysis: \"age follows the channel\"\n"
            + $"    excluded_runs:\n      {Run2}: a failed injection\n      {Run1}: a failed injection\n");
        using var server = new CatalogServer(Build("ruled.duckdb").Path);
        List<(string Use, string Reason, string Datasets)> Restricted(string sql) =>
            server.Sql(sql).GetValueOrDefault("restricted_datasets") is List<Dictionary<string, object?>> rows
                ? rows.Select(r => ((string)r["use"]!, (string)r["reason"]!, string.Join(" ", ((System.Collections.IEnumerable)r["datasets"]!).Cast<object>()))).ToList() : [];
        var occupancy = ("occupancy", "a phospho pulldown", "PXD999999");
        var age = ("age_analysis", "age follows the channel", "PXD999999");

        Assert.Multiple(() =>
        {
            Assert.That(Restricted("SELECT dataset_id, count(*) FROM ptm_stoichiometry GROUP BY 1"), Is.EqualTo(new[] { age, occupancy }), "worst first");
            Assert.That(Restricted("SELECT median(value) FROM quant_values WHERE dataset_id = 'PXD999999'"), Is.EqualTo(new[] { age }), "occupancy is not read from a quantity");
            Assert.That(Restricted("WITH q AS (SELECT * FROM quant_values) SELECT DISTINCT dataset_id FROM q"), Is.EqualTo(new[] { age }), "whatever the query calls it");
            Assert.That(Restricted("SELECT DISTINCT dataset_id FROM peptidoforms_1pct"), Is.Empty, "an identification is neither");
            Assert.That(Restricted("SELECT 1"), Is.Empty);
        });

        var answer = server.Sql("SELECT count(*) FROM quant_values WHERE dataset_id = 'PXD999999'");
        var runs = ((List<Dictionary<string, object?>>)answer["excluded_runs"]!).Single();
        Assert.Multiple(() =>
        {
            Assert.That((string)answer["restricted_datasets_mean"]!, Does.Contain("were NOT left out").And.Contain("terms"));
            Assert.That((runs["dataset_id"], runs["reason"]), Is.EqualTo(((object?)"PXD999999", (object?)"a failed injection")));
            Assert.That(((System.Collections.IEnumerable)runs["runs"]!).Cast<object>(), Is.EqualTo(new[] { Run1, Run2 }));
            Assert.That((string)answer["excluded_runs_mean"]!, Does.Contain("were NOT left out"));
            Assert.That(server.Sql("SELECT DISTINCT dataset_id FROM peptidoforms").ContainsKey("excluded_runs"), Is.False);
            Assert.That(System.Text.Json.JsonSerializer.Serialize(answer["restricted_datasets"]), Does.Contain("\"datasets\":[\"PXD999999\"]"), "a list, as an agent reads it");
            Assert.That(answer.Keys.Where(k => k.StartsWith("other_", StringComparison.Ordinal)), Is.Empty, "every ruled dataset is named");
        });

        // It names no dataset, and an average does not say what went into it: the reasons are left out, the fact never is.
        var pooled = server.Sql("SELECT median(value) FROM quant_values");
        Assert.Multiple(() =>
        {
            Assert.That(pooled.Keys, Does.Not.Contain("restricted_datasets").And.Not.Contain("excluded_runs"));
            Assert.That((string)pooled["other_restricted_datasets"]!, Does.StartWith("1 dataset(s) that this answer does not name").And.Contain("FROM dataset_restrictions WHERE \"use\" IN ("));
            Assert.That((string)pooled["other_excluded_runs"]!, Does.StartWith("1 dataset(s) that this answer does not name").And.Contain("FROM run_exclusions"));
        });
        foreach (var said in new[] { "other_restricted_datasets", "other_excluded_runs" })
        {
            var text = (string)pooled[said]!;
            Assert.That(server.Sql(text[text.IndexOf("SELECT ", StringComparison.Ordinal)..])["row_count"], Is.GreaterThan(0L), "the statement it gives runs");
        }
    }

    private static readonly string[] Corpus = ["PXD1", "PXD10", "PXD2-heart", "PXD2-liver"];

    /// <summary>What names a dataset: the statement or a returned value, by the dataset's id, an id made from it, or a split deposit's accession.</summary>
    [TestCase("SELECT avg(x) FROM t", "")]
    [TestCase("SELECT avg(x) FROM t WHERE dataset_id = 'PXD1'", "PXD1")]
    [TestCase("SELECT avg(x) FROM t WHERE dataset_id = 'pxd2-heart'", "PXD2-heart")]
    [TestCase("SELECT avg(x) FROM t WHERE dataset_id LIKE 'PXD2%'", "PXD2-heart PXD2-liver")]
    [TestCase("SELECT 1", "PXD10", "PXD10")]
    [TestCase("SELECT 1", "PXD10", "PXD10:run_1")]
    [TestCase("SELECT 1", "PXD2-heart PXD2-liver", "PXD2")]
    [TestCase("SELECT 1", "", "see PXD1", null, 3L)]
    public void ADatasetIsNamedByTheStatementOrAValue(string query, string expected, params object?[] cells) =>
        Assert.That(string.Join(" ", CatalogServer.NamedDatasets(query, [cells], Corpus).Order(StringComparer.Ordinal)), Is.EqualTo(expected));

    [Test]
    public void ADatasetIsNamedInsideAListOrAStruct()
    {
        object?[] row = [new List<string> { "PXD1" }, new Dictionary<string, object?> { ["d"] = new object?[] { "PXD10" } }];
        Assert.That(CatalogServer.NamedDatasets("SELECT 1", [row], Corpus), Is.EquivalentTo(new[] { "PXD1", "PXD10" }));
    }

    /// <summary>The reasons are in every answer, so a use with many gives its datasets and where to read them.</summary>
    [Test]
    public void AUseWithManyReasonsNamesItsDatasetsAndWhereTheReasonsAre()
    {
        static Dictionary<string, object?> Ruling(string use, string reason, params string[] datasets) => new() { ["use"] = use, ["reason"] = reason, ["datasets"] = datasets.ToList() };
        var few = Enumerable.Range(0, CatalogServer.MostReasons).Select(i => Ruling("age_analysis", $"reason {i}", $"PXD{i}")).ToList();
        var many = Enumerable.Range(0, CatalogServer.MostReasons + 1).Select(i => Ruling("occupancy", $"reason {i}", $"PXD{9 - i}", $"PXD{9 - i}-b")).ToList();
        var shortened = CatalogServer.Shortened([.. few, .. many]);
        Assert.That(shortened.Take(few.Count), Is.EqualTo(few));
        var last = shortened.Skip(few.Count).Single();
        Assert.That(last["use"], Is.EqualTo("occupancy"));
        Assert.That(last["reason"], Is.EqualTo("4 different reasons: SELECT dataset_id, reason FROM dataset_restrictions WHERE \"use\" = 'occupancy'"));
        Assert.That(last["datasets"], Is.EqualTo(new[] { "PXD6", "PXD6-b", "PXD7", "PXD7-b", "PXD8", "PXD8-b", "PXD9", "PXD9-b" }));
    }

    [Test]
    public void ADatasetUnfitForAnyAnalysisIsNamedWhateverIsMeasured()
    {
        Ingest();
        EditManifest(FlagsLine, FlagsLine + "    restrictions:\n      any_analysis: \"searched with the wrong enzyme\"\n");
        using var server = new CatalogServer(Build("unfit.duckdb").Path);
        foreach (var table in new[] { "quant_values", "peptidoforms_1pct", "protein_groups", "ptm_sites_by_chemistry", "protein_index" })
            Assert.That(server.Sql($"SELECT count(*), 'PXD999999' FROM {table}").ContainsKey("restricted_datasets"), table);
        Assert.That(server.Sql("SELECT DISTINCT dataset_id FROM runs").ContainsKey("restricted_datasets"), Is.False, "what was acquired is not an analysis");
    }

    [Test]
    public void AnAnswerAboutDataNobodyRuledOnSaysNothingOfRulings()
    {
        Ingest();
        using var server = new CatalogServer(Build("plain.duckdb").Path);
        var answer = server.Sql("SELECT count(*) FROM quant_values JOIN ptm_stoichiometry USING (dataset_id)");
        Assert.That(answer.Keys.Where(k => k.Contains("restricted") || k.Contains("excluded")), Is.Empty);
    }

    /// <summary>Each use a manifest may name has the tables it bears on, and each of those is a table a catalog holds: a use or a table
    /// missed here would be ruled on and never said.</summary>
    [Test]
    public void EveryUseNamesTablesThatACatalogHolds()
    {
        Ingest();
        var catalog = Build("tables.duckdb").Path;
        var held = CatalogBuilder.RunQuery(catalog, "SELECT table_name FROM information_schema.tables").Rows.Select(r => (string)r[0]!).ToHashSet();
        Assert.That(CatalogServer.RestrictedTables.Keys, Is.EquivalentTo(DatasetEntry.RestrictionUses.Keys));
        Assert.That(CatalogServer.RestrictedTables.Values.SelectMany(t => t).Except(held), Is.Empty);
    }

    /// <summary>DATAREPO-74: a use outside the fixed list, or one with no reason, refuses the manifest by name. A misspelt
    /// key would sit where no filter on the real key finds it, and the dataset would look unrestricted.</summary>
    [TestCase("      protein_stats: \"few PSMs\"\n", "restrictions has a key that is not a use ('protein_stats')")]
    [TestCase("      occupancy: \"\"\n", "restrictions['occupancy'] must be a non-empty reason, found an empty str")]
    public void AnUnknownOrUnexplainedRestrictionIsRefused(string entry, string message)
    {
        EditManifest(FlagsLine, FlagsLine + "    restrictions:\n" + entry);
        var e = Assert.Throws<ManifestException>(() => Manifest.Load(ManifestPath));
        Assert.That(e!.Message, Does.Contain(message));
    }

    [Test]
    public void ContentFieldsAreNotTakenFromTheBuildManifest()
    {
        Ingest();
        var before = Build("before.duckdb");
        // acquisition is a CONTENT field: it reached the bundle's rows and its hash, so only a re-ingest changes it.
        EditManifest("    acquisition: DDA\n", "    acquisition: DIA\n");
        var after = Build("after.duckdb");
        foreach (var built in new[] { before, after })
            Assert.That(CatalogBuilder.RunQuery(built.Path, "SELECT acquisition FROM datasets").Rows.Single()[0], Is.EqualTo("DDA"));
        Assert.That(after.CatalogId, Is.EqualTo(before.CatalogId), "a content field in the manifest does not move the catalog; the bundle does");
        var columns = CatalogBuilder.RunQuery(after.Path,
            $"SELECT column_name FROM information_schema.columns WHERE table_name = '{CatalogBuilder.AnnotationsTable}'").Rows.Select(r => r[0]);
        Assert.That(columns, Has.None.EqualTo("acquisition"));
    }

    [Test]
    public void ADatasetTheManifestDoesNotListKeepsNullsAndSaysSo()
    {
        var (bundle, _) = Ingest();
        var manifest = Manifest.Load(ManifestPath);
        var bundles = CatalogBuilder.SelectBundles(manifest, ["PXD999999"], Store);
        var (artefacts, checks) = CatalogBuilder.SelectArtefacts(Store, bundles);
        var withEntry = CatalogBuilder.BuildCatalog(bundles, Path.Combine(_root, "with.duckdb"), instance: manifest.Instance,
            artefacts: artefacts, engineChecks: checks, manifest: manifest);
        var orphan = CatalogBuilder.BuildCatalog(bundles, Path.Combine(_root, "orphan.duckdb"), instance: manifest.Instance,
            artefacts: artefacts, engineChecks: checks, manifest: manifest with { Datasets = new Dictionary<string, DatasetEntry>() });

        Assert.That(orphan.FailedChecks, Is.Empty, "a dataset without an entry builds");
        Assert.That(Annotation(orphan), Is.EqualTo(new object?[] { false, null, null, null, null }));
        var check = orphan.Checks.Single(c => c.Kind == "manifest");
        Assert.That((check.Ok, check.Observed, check.Expected), Is.EqualTo((true, (long?)0, (long?)1)));
        Assert.That(check.Detail, Does.Contain($"PXD999999 ({bundle.BundleId})"));
        Assert.That(CatalogBuilder.RunQuery(orphan.Path, "SELECT detail FROM catalog_checks WHERE kind = 'manifest'").Rows.Single()[0],
            Is.EqualTo(check.Detail));
        Assert.That(orphan.CatalogId, Is.Not.EqualTo(withEntry.CatalogId));
    }
}
