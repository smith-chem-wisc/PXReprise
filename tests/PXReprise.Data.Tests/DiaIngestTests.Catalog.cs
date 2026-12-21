using DuckDB.NET.Data;
using PXReprise.Bundle;
using PXReprise.Catalog;
using PXReprise.Ingest;
using PXReprise.Ingest.Sources;
using PXReprise.Mcp;
using PXReprise.Runner;
using PXReprise.Site;

namespace PXReprise.Data.Tests;

/// <summary>Catalog format 19: a DIA dataset served beside a DDA one. Format 18 took the DIA bundle and served it as a dataset
/// in which no peptide passed, because <c>peptidoforms_1pct</c> named no DIA rule.</summary>
public partial class DiaIngestTests
{
    private static List<object?[]> Rows(string catalog, string sql)
    {
        using var con = new DuckDBConnection($"DataSource={catalog};ACCESS_MODE=READ_ONLY");
        con.Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = sql;
        using var reader = cmd.ExecuteReader();
        var rows = new List<object?[]>();
        while (reader.Read())
        {
            var row = new object?[reader.FieldCount];
            for (var i = 0; i < row.Length; i++) row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            rows.Add(row);
        }
        return rows;
    }

    private static object? One(string catalog, string sql) => Rows(catalog, sql).Single()[0];

    private string Scratch(string name)
    {
        var root = Path.Combine(Path.GetTempPath(), $"datarepo-dia-{name}-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        _roots.Add(root);
        return root;
    }

    private BundleRef? _dda;

    /// <summary>The fixture instance's DDA search, ingested once, into the DIA bundle's store: a catalog folder reads one.</summary>
    private BundleRef Dda()
    {
        if (_dda is not null) return _dda;
        var root = Scratch("dda");
        var instance = Path.Combine(root, "instance");
        foreach (var file in Directory.EnumerateFiles(DataPaths.Instance, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(instance, Path.GetRelativePath(DataPaths.Instance, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }
        var result = Ingester.Ingest(Path.Combine(instance, "manifest.yaml"), "PXD999999",
            Path.GetDirectoryName(Path.GetDirectoryName(_ok.BundlePath))!);
        return _dda = BundleRef.Load(result.BundlePath);
    }

    private BundleRef DiaBundle => BundleRef.Load(_ok.BundlePath);

    private string Catalog(bool folder, params BundleRef[] bundles)
    {
        var root = Scratch("cat");
        var result = CatalogBuilder.BuildCatalog(bundles, folder ? Path.Combine(root, "catalogs") : Path.Combine(root, "c.duckdb"));
        return folder ? Path.GetFullPath(result.Path) : result.Path;
    }

    /// <summary>A copy of the DIA bundle with one table rewritten by <paramref name="select"/> over <c>{t}</c>, its rows.</summary>
    private BundleRef Tampered(string table, string select)
    {
        var dir = Path.Combine(Scratch("bad"), Accession, DiaBundle.BundleId);
        Directory.CreateDirectory(dir);
        foreach (var file in Directory.EnumerateFiles(_ok.BundlePath)) File.Copy(file, Path.Combine(dir, Path.GetFileName(file)));
        var path = Path.Combine(dir, table + ".parquet").Replace('\\', '/');
        using (var con = new DuckDBConnection("DataSource=:memory:"))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText = $"COPY ({select.Replace("{t}", $"read_parquet('{path}')")}) TO '{path}.new' (FORMAT parquet)";
            cmd.ExecuteNonQuery();
        }
        File.Move(path + ".new", path, overwrite: true);
        return BundleRef.Load(dir);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ADiaDatasetsOnePercentRowsAreServed(bool folder)
    {
        var catalog = Catalog(folder, DiaBundle, Dda());
        // What the bundle holds, by the rule the schema states: a target whose peptide-level q-value is at or below 0.01.
        var accepted = Table(_ok, "peptidoforms")
            .Where(p => (string)p["target_decoy"]! == "target" && p["peptide_q_value"] is double q && q <= 0.01)
            .Select(p => (string)p["peptidoform_id"]!).Order(StringComparer.Ordinal).ToList();
        var precursors = Table(_ok, "precursors").Where(p => (string)p["target_decoy"]! == "target").ToList();
        Assert.That(accepted, Is.Not.Empty, "the slice has peptides that pass");
        Assert.Multiple(() =>
        {
            Assert.That(Rows(catalog, $"SELECT peptidoform_id FROM peptidoforms_1pct WHERE dataset_id = '{Accession}'").Select(r => (string)r[0]!)
                .Order(StringComparer.Ordinal), Is.EqualTo(accepted));
            Assert.That(One(catalog, "SELECT count(*) FROM precursors_1pct"), Is.EqualTo((long)precursors.Count));
            Assert.That(One(catalog, $"SELECT count(*) FROM peptide_index WHERE list_contains(dataset_ids, '{Accession}')"), Is.GreaterThan(0L),
                "what is read from peptidoforms_1pct follows it");
            Assert.That(One(catalog, $"SELECT sum(n_peptidoforms) > 0 FROM protein_datasets WHERE dataset_id = '{Accession}'"), Is.EqualTo(true));
        });

        const string columns = "acquisition, quant_scale, n_psms_1pct, n_psms_all, n_peptidoforms_1pct, n_precursors_1pct, confidence_rule";
        var dia = Rows(catalog, $"SELECT {columns} FROM dataset_overview WHERE dataset_id = '{Accession}'").Single();
        var dda = Rows(catalog, $"SELECT {columns} FROM dataset_overview WHERE dataset_id = 'PXD999999'").Single();
        Assert.Multiple(() =>
        {
            Assert.That(dia, Is.EqualTo(new object?[]
            {
                "DIA", "dia_fragment_area", null, null, (long)accepted.Count,
                (long)precursors.Select(p => (string)p["precursor_id"]!).Distinct().Count(), "dia_q_value",
            }));
            Assert.That(dda[0], Is.EqualTo("DDA"));
            Assert.That(dda[1], Is.EqualTo("label_free_apex"), "a DDA label-free search keeps its scale");
            Assert.That(dda[3], Is.GreaterThan(0L), "and its PSMs");
            Assert.That(dda[5], Is.Null, "and has no precursors to count");
        });

        Assert.That(Rows(catalog, "SELECT name, ok FROM catalog_checks WHERE kind = 'dia'").Select(r => (bool)r[1]!), Is.EqualTo(new[] { true, true, true, true, true }));
        Assert.That(One(Catalog(folder, Dda()), "SELECT count(*) FROM catalog_checks WHERE kind = 'dia'"), Is.Zero, "a catalog with no DIA dataset has no such rows");
    }

    /// <summary>Each DIA check refuses the bundle that breaks it, in both layouts: the folder layout skips the checks an
    /// ingest has already made, and these are not among them.</summary>
    [TestCase("precursors", "SELECT * REPLACE (0.5::DOUBLE AS q_value_run) FROM {t}", "run and global q-value at or below 0.01")]
    [TestCase("precursors", "SELECT * REPLACE (NULL::DOUBLE AS q_value_global) FROM {t}", "run and global q-value at or below 0.01")]
    [TestCase("precursors", "SELECT * FROM {t} WHERE false", "every DIA dataset has some")]
    [TestCase("precursors", "SELECT * REPLACE (CASE WHEN run_id LIKE '%old_1' THEN replace(run_id, 'old_1', 'old_2') ELSE run_id END AS run_id) FROM {t}",
        "quantified only in a run that identified it")]
    [TestCase("precursors", "SELECT * REPLACE ('NotLooked' AS quantity_kind) FROM {t}", "none where the search says it measured none")]
    [TestCase("datasets", "SELECT * REPLACE ('DDA' AS acquisition) FROM {t}", "a DIA acquisition is read by the DIA rule")]
    [TestCase("datasets", "SELECT * REPLACE ('q_value' AS confidence_rule) FROM {t}", "a DIA acquisition is read by the DIA rule")]
    public void ABundleThatBreaksADiaRuleIsRefused(string table, string select, string check)
    {
        var bad = Tampered(table, select);
        foreach (var folder in new[] { false, true })
            Assert.That(() => Catalog(folder, bad), Throws.InstanceOf<CatalogException>().With.Message.Contains(check), $"folder {folder}");
    }

    [Test]
    public void TheSiteSaysADiaDatasetHasPrecursorsAndNoPsms()
    {
        var catalog = Catalog(false, DiaBundle, Dda());
        var site = Path.Combine(Scratch("site"), "out");
        SiteGenerator.BuildSite(catalog, site);
        var page = File.ReadAllText(Path.Combine(site, "datasets", $"{Accession}.html"));
        var ddaPage = File.ReadAllText(Path.Combine(site, "datasets", "PXD999999.html"));
        var index = File.ReadAllText(Path.Combine(site, "index.html"));
        var llms = File.ReadAllText(Path.Combine(site, "llms.txt"));
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(site, "datasets.json")))!["datasets"]!.AsArray();
        var precursors = (long)One(catalog, $"SELECT n_precursors_1pct FROM dataset_overview WHERE dataset_id = '{Accession}'")!;
        Assert.Multiple(() =>
        {
            Assert.That(page, Does.Contain($"At 1% FDR the search finds {precursors} target precursors and "));
            Assert.That(page, Does.Contain("pass 1% on its DIA peptide q-value"));
            Assert.That(page, Does.Contain("<td>Precursors at 1% FDR (DIA)</td>"));
            Assert.That(page, Does.Not.Contain("PSMs at 1% FDR").And.Not.Contain("unknown PSMs").And.Not.Contain("PSMs, all"));
            Assert.That(ddaPage, Does.Contain("PSMs at 1% FDR").And.Contain("PSMs, all").And.Not.Contain("recursors at 1%"));
            Assert.That(index, Does.Contain("none (DIA)").And.Contain("a DIA search has none"));
            Assert.That(llms, Does.Contain("- A DIA dataset (`dataset_overview.acquisition = 'DIA'`) has no PSMs."));
            Assert.That((long?)json.Single(d => (string)d!["dataset_id"]! == Accession)!["n_precursors_1pct"], Is.EqualTo(precursors));
            Assert.That(json.Single(d => (string)d!["dataset_id"]! == "PXD999999")!.AsObject().ContainsKey("n_precursors_1pct"), Is.False);
        });

        var ddaOnly = Path.Combine(Scratch("site"), "out");
        SiteGenerator.BuildSite(Catalog(false, Dda()), ddaOnly);
        Assert.That(File.ReadAllText(Path.Combine(ddaOnly, "llms.txt")), Does.Not.Contain("A DIA dataset ("), "said only where one is served");
    }

    [Test]
    public void TheToolsCountADiaDatasetsPrecursors()
    {
        var catalog = Catalog(false, DiaBundle, Dda());
        using (var server = new CatalogServer(catalog))
        {
            var listed = ((List<Dictionary<string, object?>>)server.Describe()["datasets"]!).ToDictionary(d => (string)d["dataset_id"]!);
            var precursors = PyValues.Str(server.Describe("precursors")["see_also"]);
            Assert.Multiple(() =>
            {
                Assert.That(listed[Accession]["n_precursors_1pct"], Is.GreaterThan(0L));
                Assert.That(listed["PXD999999"]["n_precursors_1pct"], Is.Null);
                Assert.That(precursors, Does.StartWith("precursors_1pct applies"));
            });
            var found = System.Text.Json.JsonSerializer.Serialize(server.Search(Accession, "dataset"));
            Assert.That(found, Does.Contain("n_precursors_1pct"));
        }
        var printed = new StringWriter();
        Assert.That(McpCommand.Run(["--catalog", catalog, "--check"], printed, new StringWriter()), Is.Zero);
        Assert.That(printed.ToString(), Does.Contain("precursors at 1% (DIA)").And.Contain("PSMs at 1%").And.Not.Contain("None"));

        using var ddaOnly = new CatalogServer(Catalog(false, Dda()));
        Assert.That(((List<Dictionary<string, object?>>)ddaOnly.Describe()["datasets"]!).Single().ContainsKey("n_precursors_1pct"), Is.False,
            "a catalog with no DIA dataset answers as it did");
    }

    /// <summary>No GO engine reads a DIA search's groups yet. The build and the engine say that, not that it is isobaric.</summary>
    [Test]
    public void AMissingGoAnnotationSaysTheSearchIsDia()
    {
        var store = Scratch("store");
        var (_, checks) = CatalogBuilder.SelectArtefacts(store, [DiaBundle]);
        var members = checks.Single(c => c.Name.StartsWith("go.resolve_members", StringComparison.Ordinal));
        var refused = Assert.Throws<RunnerException>(() => GoReferenceEngines.ResolveMembersRun(store, [DiaBundle], new Dictionary<string, string>(),
            GoReferenceEngines.MemberDefinitionId, new Dictionary<string, object?>(), new Dictionary<string, string>()));
        Assert.Multiple(() =>
        {
            Assert.That(CatalogBuilder.IsDiaBundle(DiaBundle), Is.True);
            Assert.That(CatalogBuilder.IsDiaBundle(Dda()), Is.False);
            Assert.That(members.Detail, Does.Contain("a DIA search").And.Not.Contain("isobaric"));
            Assert.That(refused!.Message, Does.Contain("is a DIA search").And.Not.Contain("isobaric"));
        });
    }

    /// <summary>The CLASS behind format 18's fault: a rule the schema holds and the view does not name passes nothing, so a
    /// dataset on it is served as having no peptide. Every value of <c>ConfidenceRule</c> is named.</summary>
    [Test]
    public void EveryRuleTheSchemaHoldsIsReadByThePeptideView()
    {
        var view = CatalogBuilder.AcceptedViews.Single(kv => kv.Key == "peptidoforms_1pct").Value;
        var rules = SchemaDocs.Enums["ConfidenceRule"].Values;
        Assert.That(rules, Does.Contain(Dia.RuleName).And.Contain("pep_q_value"));
        Assert.That(rules.Where(r => !view.Contains($"WHEN '{r}' THEN", StringComparison.Ordinal)), Is.Empty);
    }
}
