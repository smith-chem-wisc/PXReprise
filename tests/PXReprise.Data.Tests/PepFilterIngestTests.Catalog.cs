using System.Text.RegularExpressions;
using DuckDB.NET.Data;
using PXReprise.Catalog;
using PXReprise.Ingest;
using PXReprise.Mcp;
using PXReprise.Site;

namespace PXReprise.Data.Tests;

/// <summary>The counts the ingest leaves out are filed by the catalog's build, under v2 of their definitions (PXR-R84), from
/// the results.txt and the search record each bundle keeps.</summary>
public partial class PepFilterIngestTests
{
    private string Store => Path.Combine(_root, "store");

    /// <summary>The search record as PXReprise writes one for 1.1.15: its own definitions, v1's rate null, the filter's beside it.</summary>
    private void PxrepriseRecord() => Rewrite(Path.Combine(Search, "provenance.json"), t => t
        .Replace("\"stage\": \"search_metamorpheus\"", "\"definitions\": \"pxreprise\", \"stage\": \"search_metamorpheus\"")
        .Replace("\"psms_1pct\": 9", "\"psms_1pct\": null")
        .Replace("\"rate\": 0.03", "\"rate\": null, \"filter\": \"pep q-value\", \"rate_filter\": 0.19"));

    /// <summary>Ingests the deposit and builds a catalog of it: one file, or a folder of views over the store.</summary>
    private string IngestAndBuild(bool folder = false)
    {
        Ingester.Ingest(Manifest, Accession, Store, overwrite: true);
        var manifest = PXReprise.Ingest.Manifest.Load(Manifest);
        return CatalogBuilder.BuildCatalog(CatalogBuilder.SelectBundles(manifest, [Accession], Store),
            Path.Combine(_root, folder ? "catalogs" : "catalog.duckdb"), instance: manifest.Instance, manifest: manifest).Path;
    }

    private static List<string> Lines(string catalog, string sql)
    {
        using var con = CatalogBuilder.Open(catalog, readOnly: true);
        using var command = con.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        var lines = new List<string>();
        while (reader.Read())
            lines.Add(string.Join(" | ", Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "NULL" : Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture))));
        return lines;
    }

    private const string Counts =
        "SELECT name, value, definition_id, definition_version, source FROM metrics WHERE scope = 'dataset' "
        + "AND name IN ('psms_1pct', 'peptides', 'protein_groups', 'id_rate') ORDER BY name, source";

    private string DatasetPage(string catalog)
    {
        var site = Path.Combine(_root, "site");
        SiteGenerator.BuildSite(catalog, site);
        return File.ReadAllText(Directory.EnumerateFiles(site, $"{Accession}.html", SearchOption.AllDirectories).Single());
    }

    [TestCase(false)]
    [TestCase(true)]
    public void TheCatalogHoldsAPepFilteredSearchsCountsUnderV2(bool folder)
    {
        PepResults(57);
        PxrepriseRecord();
        var catalog = IngestAndBuild(folder);
        Assert.That(Lines(catalog, Counts), Is.EqualTo(new[]
        {
            "id_rate | 0.19 | pxreprise:DEF-ID-RATE | v2 | provenance.json id_rate.rate_filter (pep q-value)",
            "peptides | 40 | pxreprise:DEF-PEPTIDE-1PCT | v2 | results.txt: All target peptides with pep q-value <= 0.01",
            "protein_groups | 3 | pxreprise:DEF-PROTEINGROUP-1PCT | v2 | results.txt: All target protein groups with pep q-value <= 0.01 (1% FDR)",
            "psms_1pct | 57 | pxreprise:DEF-PSM-1PCT | v2 | results.txt: All target PSMs with pep q-value <= 0.01",
        }));
        Assert.Multiple(() =>
        {
            Assert.That(Lines(catalog, "SELECT text FROM definitions WHERE definition_id = 'pxreprise:DEF-PSM-1PCT'"), Is.EqualTo(new[] { Definitions.PxrPsm1pctV2.Text }));
            Assert.That(Lines(catalog, "SELECT DISTINCT definition_id FROM metrics WHERE definition_version IS NULL"), Is.Empty, "every number says which version it follows");
            Assert.That(Lines(catalog, "SELECT rows FROM catalog_tables WHERE table_name = 'metrics'"), Is.EqualTo(Lines(catalog, "SELECT count(*) FROM metrics")));
            Assert.That(DatasetPage(catalog), Does.Contain("(pxreprise:DEF-ID-RATE v2)"));
        });
    }

    [Test]
    public void ASearchUnderTheOldRuleKeepsTheCountsTheIngestFiled()
    {
        var catalog = IngestAndBuild();
        Assert.That(Lines(catalog, Counts), Is.EqualTo(new[]
        {
            "id_rate | 0.03 | aging:DEF-ID-RATE | v1 | provenance.json id_rate.rate",
            "peptides | 40 | aging:DEF-PEPTIDE-1PCT | v1 | results.txt",
            "protein_groups | 3 | aging:DEF-PROTEINGROUP-1PCT | v1 | results.txt",
            "psms_1pct | 58 | aging:DEF-PSM-1PCT | v1 | results.txt",
        }));
        Assert.That(DatasetPage(catalog), Does.Contain("(aging:DEF-ID-RATE)"), "v1 goes unsaid");
    }

    /// <summary>The v2 the build files is PXReprise's, so a record that declares no namespace, which is aging's, gets none.</summary>
    [Test]
    public void OnlyPxreprisesOwnRecordsAreFiledUnderItsDefinitions()
    {
        PepResults(57);
        Rewrite(Path.Combine(Search, "provenance.json"), t => t.Replace("\"rate\": 0.03", "\"rate\": null"));
        Assert.That(Lines(IngestAndBuild(), Counts), Is.Empty);
    }

    /// <summary>A line results.txt lacks, and a rate the record lacks, are no row: never a zero.</summary>
    [Test]
    public void ACountTheSearchDidNotWriteIsNoRow()
    {
        PepResults(57);
        PxrepriseRecord();
        Rewrite(ResultsTxt, t => Regex.Replace(t, "All target protein groups[^\n]*\n", ""));
        Rewrite(Path.Combine(Search, "provenance.json"), t => t.Replace("\"rate_filter\": 0.19", "\"rate_filter\": null"));
        Assert.That(Lines(IngestAndBuild(), Counts).Select(l => l.Split(" | ")[0]), Is.EqualTo(new[] { "peptides", "psms_1pct" }));
    }

    /// <summary>A bundle written before cs-1.7.0 can hold a contaminant share of 0 that nobody computed: its search recorded no file's.
    /// With a file's share there, the 0 is a measurement and stays.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public void AContaminantShareNobodyComputedIsLeftOut(bool measured)
    {
        var bundle = Ingester.Ingest(Manifest, Accession, Store, overwrite: true).BundlePath;
        var metrics = Path.Combine(bundle, "metrics.parquet").Replace('\\', '/');
        const string share = "0.0 AS value, 'aging:DEF-MS2' AS definition_id, 'old' AS source";
        using (var con = new DuckDBConnection("Data Source=:memory:"))
        {
            con.Open();
            using var command = con.CreateCommand();
            foreach (var sql in new[]
                     {
                         $"CREATE TABLE t AS SELECT * FROM read_parquet('{metrics}') WHERE name NOT LIKE 'contamination_intensity_share%'",
                         $"INSERT INTO t BY NAME SELECT 'dataset' AS scope, '{Accession}' AS scope_id, 'contamination_intensity_share_max' AS name, {share}",
                         measured ? $"INSERT INTO t BY NAME SELECT 'run' AS scope, '{Accession}:QE-002106_GM1_a' AS scope_id, 'contamination_intensity_share' AS name, {share}" : "SELECT 1",
                         $"COPY t TO '{metrics}' (FORMAT parquet)",
                     })
            {
                command.CommandText = sql;
                command.ExecuteNonQuery();
            }
            command.CommandText = "SELECT count(*) FROM t";
            var n = Convert.ToInt64(command.ExecuteScalar());
            Rewrite(Path.Combine(bundle, "bundle.json"), t => Regex.Replace(t, @"(""metrics"": )\d+", $"${{1}}{n}"));
        }
        var manifest = PXReprise.Ingest.Manifest.Load(Manifest);
        var catalog = CatalogBuilder.BuildCatalog(CatalogBuilder.SelectBundles(manifest, [Accession], Store), Path.Combine(_root, "catalog.duckdb"), manifest: manifest).Path;
        Assert.That(Lines(catalog, "SELECT value FROM metrics WHERE name = 'contamination_intensity_share_max'"), Is.EqualTo(measured ? new[] { "0" } : []));
        Assert.That(Lines(catalog, "SELECT rows FROM catalog_tables WHERE table_name = 'metrics'"), Is.EqualTo(Lines(catalog, "SELECT count(*) FROM metrics")));
    }

    /// <summary>One id with two meanings: an agent asking for the definition is given both, and told which number follows which.</summary>
    [Test]
    public void DescribeGivesEveryVersionOfADefinitionThatChanged()
    {
        PepResults(57);
        PxrepriseRecord();
        var catalog = IngestAndBuild();
        using (var con = CatalogBuilder.Open(catalog, readOnly: false))
        {
            using var insert = con.CreateCommand();
            insert.CommandText = "INSERT INTO definitions (dataset_id, bundle_id, definition_id, version, owner_project, text) VALUES "
                + "('PXD000001', 'b1', 'pxreprise:DEF-PSM-1PCT', 'v1', 'PXReprise', 'the first text'), "
                + "('PXD000002', 'b2', 'pxreprise:DEF-PSM-1PCT', 'v1', 'PXReprise', 'the first text'), "
                + "('PXD000003', 'b3', 'pxreprise:DEF-PSM-1PCT', 'v10', 'PXReprise', 'the tenth text')";
            insert.ExecuteNonQuery();
        }
        using var server = new CatalogServer(catalog);
        var described = server.Describe("pxreprise:DEF-PSM-1PCT");
        var texts = ((List<Dictionary<string, object?>>)described["other_texts"]!).Select(t => ($"{t["version"]}", Convert.ToInt32(t["n_datasets"]), (string)t["text"]!));
        Assert.Multiple(() =>
        {
            Assert.That(described["versions"], Is.EqualTo(new object[] { "v10", "v2", "v1" }));
            Assert.That(described["text"], Is.EqualTo("the tenth text"));
            Assert.That((string)described["text_is"]!, Does.StartWith("v10's, which 1 dataset(s) here follow").And.Contain("`metrics.definition_version`"));
            Assert.That(texts, Is.EqualTo(new[] { ("v2", 1, Definitions.PxrPsm1pctV2.Text), ("v1", 2, "the first text") }));
            Assert.That(server.Describe("pxreprise:DEF-ID-RATE").ContainsKey("other_texts"), Is.False, "one version");
            Assert.That(System.Text.Json.JsonSerializer.Serialize(server.Describe("metrics")), Does.Contain("Compare them only under one version"));
        });
    }

    /// <summary>The copies are the register's own words: <c>DEFINITIONS.md</c>, in this repository.</summary>
    [Test]
    public void TheV2TextsAreTheRegistersOwn()
    {
        var register = File.ReadAllText(Path.Combine(DataPaths.Root, "DEFINITIONS.md")).ReplaceLineEndings("\n");
        static string Words(string text) => Regex.Replace(text, @"\s+", " ").Trim();
        Assert.Multiple(() =>
        {
            foreach (var copy in new[] { Definitions.PxrPsm1pctV2, Definitions.PxrPeptideCount1pctV2, Definitions.PxrProteinGroupCount1pctV2, Definitions.PxrIdRateV2 })
            {
                var section = Regex.Match(register, $@"^## {Regex.Escape(copy.DefinitionId)} {copy.Version}$(.*?)(?=^## |^---$)", RegexOptions.Singleline | RegexOptions.Multiline);
                Assert.That(Words(Regex.Replace(copy.Text, @" \[Source: [^\]]*\]$", "")), Is.EqualTo(Words(section.Groups[1].Value)), copy.DefinitionId);
            }
        });
    }
}
