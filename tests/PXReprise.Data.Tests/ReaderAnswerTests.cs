using System.Text.Json;
using PXReprise.Bundle;
using PXReprise.Catalog;
using PXReprise.Ingest;
using PXReprise.Mcp;

namespace PXReprise.Data.Tests;

/// <summary>What an AI reader with the MCP tools and nothing else is told (G166): its first answer is one it can read, every
/// table and column it can ask about is described, a definition it sees named can be looked up, and an error says what to do.</summary>
/// <remarks>On the current rules: inside a <see cref="SchemaContract.Python0320"/> scope the answers stay Python's, which
/// <c>McpParityTests</c> holds.</remarks>
public class ReaderAnswerTests
{
    private string _root = "";
    private string _catalog = "";

    [OneTimeSetUp]
    public void IngestAndBuild()
    {
        _root = Path.Combine(Path.GetTempPath(), "datarepo-reader-" + Guid.NewGuid().ToString("N")[..8]);
        foreach (var file in Directory.EnumerateFiles(DataPaths.Instance, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(_root, Path.GetRelativePath(DataPaths.Instance, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }
        var provenance = Path.Combine(_root, "work_root", "run_test", "PXD999999", "04_search", "provenance.json");
        var flags = File.ReadAllText(provenance);
        Assert.That(flags, Does.Contain("\"low_id_rate: "), "the fixture's flags");
        File.WriteAllText(provenance, flags.Replace("\"low_id_rate: ", "\"low_core_use: 1.1 avg cores of 32 allowed (S5)\", \"low_id_rate: "));
        var manifest = Manifest.Load(Path.Combine(_root, "manifest.yaml"));
        var store = Path.Combine(_root, "store");
        Ingester.Ingest(Path.Combine(_root, "manifest.yaml"), "PXD999999", store);
        _catalog = CatalogBuilder.BuildCatalog(CatalogBuilder.SelectBundles(manifest, ["PXD999999"], store), Path.Combine(_root, "catalog.duckdb"),
            instance: manifest.Instance, manifest: manifest).Path;
    }

    [OneTimeTearDown]
    public void Remove()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    /// <summary>A copy of the catalog, changed by <paramref name="sql"/>.</summary>
    private string Changed(string name, params string[] sql)
    {
        var path = Path.Combine(_root, name);
        File.Copy(_catalog, path, overwrite: true);
        using var con = CatalogBuilder.Open(path, readOnly: false);
        foreach (var statement in sql)
        {
            using var command = con.CreateCommand();
            command.CommandText = statement;
            command.ExecuteNonQuery();
        }
        return path;
    }

    private static List<Dictionary<string, object?>> Rows(object? list) => (List<Dictionary<string, object?>>)list!;

    [Test]
    public void EveryTableAndColumnIsDescribed()
    {
        using var server = new CatalogServer(_catalog);
        var missing = new List<string>();
        foreach (var table in server.TablesInCatalog().Keys)
        {
            var described = server.Describe(table, "detailed");
            if (string.IsNullOrEmpty(described["one_row_is"] as string)) missing.Add(table);
            missing.AddRange(Rows(described["columns"]).Where(c => string.IsNullOrEmpty(c.GetValueOrDefault("means") as string)).Select(c => $"{table}.{c["column"]}"));
        }
        Assert.That(missing, Is.Empty);
        Assert.That(CatalogBuilder.CatalogTableDocs.Keys, Is.EquivalentTo(CatalogBuilder.CatalogTables));
    }

    /// <summary>A view's column takes its base table's description, and never over one of its own.</summary>
    [Test]
    public void AViewsColumnsMeanWhatTheirTablesDo()
    {
        using var server = new CatalogServer(_catalog);
        string Means(string table, string column) => (string)Rows(server.Describe(table, "detailed")["columns"]).Single(c => Equals(c["column"], column))["means"]!;
        Assert.Multiple(() =>
        {
            Assert.That(Means("peptidoforms_1pct", "best_pep"), Is.EqualTo(Means("peptidoforms", "best_pep")));
            Assert.That(Means("ptm_sites_by_chemistry", "sequence_window"), Is.Not.EqualTo(Means("ptm_sites", "sequence_window")));
        });
    }

    /// <summary>aging's 229 datasets made describe() 171,000 characters, 138,000 of them a row per dataset.</summary>
    [Test]
    public void ALargeCatalogIsSummarisedAndASmallOneListed()
    {
        const int added = CatalogServer.DatasetsListed;
        const string id = "'PXD9' || lpad(i::VARCHAR, 5, '0') AS dataset_id";
        var path = Changed("large.duckdb",
            $"INSERT INTO dataset_overview SELECT d.* REPLACE ({id}, CASE WHEN i % 2 = 0 THEN 'isobaric' ELSE quant_method END AS quant_method) FROM dataset_overview d, range({added}) r(i)",
            $"INSERT INTO catalog_bundles SELECT b.* REPLACE ({id}) FROM catalog_bundles b, range({added}) r(i)");
        using var large = new CatalogServer(path);
        var answer = large.Describe();
        var groups = Rows(answer["dataset_groups"]);
        Assert.Multiple(() =>
        {
            Assert.That(answer.ContainsKey("datasets"), Is.False);
            Assert.That(answer["n_datasets"], Is.EqualTo(added + 1L));
            Assert.That(groups.Select(g => ($"{g["quant_method"]}", (long)g["n_datasets"]!, ((string)g["dataset_ids"]!).Split(' ').Length)),
                Is.EqualTo(new[] { ("isobaric", 13L, 13), ("label_free", 13L, 13) }));
            Assert.That(groups[0]["organisms"], Is.EqualTo("NCBITaxon:9606"));
            Assert.That(((Dictionary<string, object?>)answer["provenance"]!).ContainsKey("bundles"), Is.False);
            Assert.That(JsonSerializer.Serialize(answer["provenance"]), Does.Contain("catalog_bundles"));
        });

        using var small = new CatalogServer(_catalog);
        var listed = small.Describe();
        Assert.Multiple(() =>
        {
            Assert.That(Rows(listed["datasets"]).Single()["dataset_id"], Is.EqualTo("PXD999999"));
            Assert.That(listed.ContainsKey("dataset_groups"), Is.False);
            Assert.That(((Dictionary<string, object?>)listed["provenance"]!).ContainsKey("bundles"), Is.True);
        });
    }

    [Test]
    public void AFindingsExampleIsOneLine()
    {
        var path = Changed("long.duckdb", "UPDATE findings SET message = repeat('x', 500) WHERE code = 'low_id_rate'");
        using var server = new CatalogServer(path);
        var example = (string)Rows(server.Describe()["open_findings"]).Single(f => Equals(f["code"], "low_id_rate"))["example"]!;
        Assert.That((example.Length, example.EndsWith("xxx...", StringComparison.Ordinal)), Is.EqualTo((160, true)));
    }

    /// <summary>How busy a search kept its machine says nothing about its data.</summary>
    [Test]
    public void AFlagAboutTheMachineIsNoOpenFinding()
    {
        using var server = new CatalogServer(_catalog);
        long Count(string sql) => Convert.ToInt64(((List<object?>)((System.Collections.IEnumerable)server.Sql(sql)["rows"]!).Cast<object?>().Single()!)[0]);
        Assert.Multiple(() =>
        {
            Assert.That(Count("SELECT count(*) FROM findings WHERE code = 'low_core_use' AND severity = 'warning'"), Is.EqualTo(1), "kept as the producer wrote it");
            Assert.That(Count("SELECT n_open_findings FROM dataset_overview"),
                Is.EqualTo(Count("SELECT count(*) FROM findings WHERE severity IN ('warning', 'error') AND code <> 'low_core_use'")));
            Assert.That(Rows(server.Describe()["open_findings"]).Select(f => f["code"]), Does.Contain("low_id_rate").And.Not.Contain("low_core_use"));
        });
    }

    /// <summary>'Phosphorylation' is MetaMorpheus's name; most phosphosites carry UniProt's, and a search by name missed them.</summary>
    [Test]
    public void AModificationIsFoundUnderEveryNameOfItsAccession()
    {
        static string Site(string id, string name) => $"INSERT INTO ptm_sites SELECT * REPLACE ('{id}' AS ptm_site_id, '{name}' AS modification_name, 'UNIMOD:21' AS modification) FROM (SELECT * FROM ptm_sites LIMIT 1)";
        using var server = new CatalogServer(Changed("phospho.duckdb", Site("a", "Phosphorylation on S"), Site("b", "Phosphoserine on S")));
        var found = Rows(((Dictionary<string, object?>)server.Search("phosphorylation", "modification")["hits"]!)["modification"]);
        Assert.That(found.Select(r => r.GetValueOrDefault("modification_name")), Does.Contain("Phosphorylation on S").And.Contain("Phosphoserine on S"));
    }

    /// <summary>The peptide model's p-values are known to be too small (DATAREPO-108), and nothing in a row says so.</summary>
    [TestCase("lfq", "peptide_mixed_model", "diff-1.0", true)]
    [TestCase("tmt", "peptide_mixed_model_reduced", "diff-1.1", true)]
    [TestCase("dia", "peptide_mixed_model", "diff-1.0", true)]
    [TestCase("tmt", "moderated_t", "diff-1.0", true)]
    [TestCase("tmt", "moderated_t", "diff-1.2", false)]
    [TestCase("lfq", "moderated_t", "diff-1.0", false)]
    [TestCase("tmt", "protein_summary", "diff-1.2", false)]
    [TestCase("lfq", "peptide_mixed_model", "diff-2.0", false)]
    public void AnAnswerFromStatisticsThatAreTooSureSaysSo(string style, string model, string version, bool said)
    {
        using var server = new CatalogServer(Changed("stats.duckdb", "INSERT INTO differential_results BY NAME SELECT 'PXD999999' AS dataset_id, "
            + $"'{style}' AS quant_style, '{model}' AS model_used, '{version}' AS method_version, 1e-9 AS p_value"));
        Assert.Multiple(() =>
        {
            Assert.That(server.Sql("SELECT min(p_value) FROM differential_results").ContainsKey("p_values_too_small"), Is.EqualTo(said));
            Assert.That(server.Describe("differential_results").ContainsKey("p_values_too_small"), Is.EqualTo(said));
            Assert.That(server.Sql("SELECT count(*) FROM runs").ContainsKey("p_values_too_small"), Is.False);
        });
    }

    /// <summary>ptmQtl D99: two thirds of the pairs hold a doubtful modification, so an answer from them says to lead with the
    /// others. A catalog that holds no pair says nothing.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public void AnAnswerFromPairsSaysToLeadWithThoseWithoutADoubtfulModification(bool holdsPairs)
    {
        using var server = new CatalogServer(Changed("pairs.duckdb", holdsPairs
            ? "INSERT INTO ptm_pairs BY NAME SELECT 'A' AS result_type, 'PXD999999' AS scope, 0.14 AS max_share_right" : "DELETE FROM ptm_pairs"));
        Assert.Multiple(() =>
        {
            Assert.That(server.Sql("SELECT count(*) FROM ptm_pairs").ContainsKey("doubtful_modifications"), Is.EqualTo(holdsPairs));
            Assert.That(server.Describe("ptm_pairs").ContainsKey("doubtful_modifications"), Is.EqualTo(holdsPairs));
            Assert.That(server.Sql("SELECT count(*) FROM runs").ContainsKey("doubtful_modifications"), Is.False);
        });
    }

    [TestCase("One raw file.", "One raw file.")]
    [TestCase("What this catalog is: one row. Cite `catalog_id`.", "What this catalog is: one row.")]
    [TestCase("Its rows. `x` names one.", "Its rows.")]
    [TestCase("An accession, e.g. PXD036557. One deposit can have several.", "An accession, e.g. PXD036557.")]
    [TestCase("Schema 0.0.16 added it", "Schema 0.0.16 added it")]
    [TestCase(null, null)]
    public void TheListOfTablesGivesEachOnesFirstSentence(string? text, string? first) =>
        Assert.That(CatalogServer.FirstSentence(text), Is.EqualTo(first));

    [Test]
    public void TheListOfTablesIsShort()
    {
        using var server = new CatalogServer(_catalog);
        var holds = Rows(server.Describe("tables")["tables"]).ToDictionary(t => (string)t["table"]!, t => (string)t["holds"]!);
        Assert.That(holds["peptidoform_ions"], Does.EndWith(".").And.Not.Contain(". "));
        Assert.That(((string)server.Describe("peptidoform_ions")["one_row_is"]!).Length, Is.GreaterThan(holds["peptidoform_ions"].Length), "all of it is one call away");
    }

    [TestCase("aging:DEF-AGE-EFFECT")]
    [TestCase("aging:DEF-AGE-EFFECT v4")]
    [TestCase("DEF-AGE-EFFECT")]
    public void ADefinitionTheCatalogOnlyNamesSaysWhereItIsNamed(string target)
    {
        using var server = new CatalogServer(_catalog);
        var answer = server.Describe(target);
        Assert.Multiple(() =>
        {
            Assert.That((string)answer["definition_id"]!, Does.EndWith("DEF-AGE-EFFECT"));
            Assert.That(answer["text"], Is.Null);
            Assert.That((string)answer["text_is"]!, Does.StartWith("not in this catalog"));
            Assert.That(answer["named_in"], Does.Contain("age_effects.effect_kind").And.Not.Contain("age_effect_meta"), "DEF-AGE-EFFECT-META is another definition");
        });
    }

    [Test]
    public void ADefinitionNoNumberHereCitesIsDatareposOwnCopy()
    {
        using var server = new CatalogServer(_catalog);
        var answer = server.Describe("QuantProject:DEF-DIA-KIND");
        Assert.That((string)answer["text"]!, Does.StartWith("DEF-DIA-KIND"));
        Assert.That((string)answer["text_is"]!, Does.StartWith("datarepo's own copy"));
    }

    [Test]
    public void ADefinitionIsFoundWithoutItsOwner()
    {
        using var server = new CatalogServer(_catalog);
        Assert.That(server.Describe("def-peptide-1pct v1")["definition_id"], Is.EqualTo("aging:DEF-PEPTIDE-1PCT"));
        Assert.Throws<ToolException>(() => server.Describe("QuantProject:DEF-PEPTIDE-1PCT"), "another project's id of that name is not this one");
        Assert.Throws<ToolException>(() => server.Describe("DEF-NO-SUCH-THING"));
    }

    [TestCase("SELECT regexp_matches('a', '(')", "The message is DuckDB's. Fix what it names in the statement.")]
    [TestCase("SELECT CAST('x' AS INTEGER)", "The message is DuckDB's. Fix what it names in the statement.")]
    [TestCase("SELECT * FROM no_such_table", "Call datarepo_describe('tables') to see what this catalog actually has.")]
    [TestCase("SELECT no_such_column FROM runs", "Call datarepo_describe('tables') to see what this catalog actually has.")]
    public void AnErrorsHintIsAboutTheError(string sql, string hint)
    {
        using var server = new CatalogServer(_catalog);
        var answer = Mcp.Mcp.Call(server, "sql", query: sql);
        Assert.That((answer["error"], answer["hint"]), Is.EqualTo(((object?)"CatalogError", (object?)hint)), (string)answer["message"]!);
    }
}
