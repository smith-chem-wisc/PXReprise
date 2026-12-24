using System.Security.Cryptography;
using System.Text;
using PXReprise.Bundle;
using PXReprise.Catalog;
using PXReprise.Ingest;
using PXReprise.Ingest.Sources;
using PXReprise.Mcp;

namespace PXReprise.Data.Tests;

/// <summary>A search's own <c>QuantificationMethods.md</c> (MetaMorpheus #3019) is kept in its bundle, served as written, and named in
/// every answer that reads quantities (QuantProject 134, DATAREPO-M1).</summary>
public class QuantificationMethodsTests
{
    /// <summary>What MetaMorpheus writes, in the shape #3019 gives it: Markdown, a heading, references.</summary>
    private const string Written =
        "# Quantification methods\n\nHow the quantities in this folder were made. Written by MetaMorpheus 1.1.17 with mzLib 1.0.602.\n\n"
        + "## Label-free quantification\n\nPeptide intensities were measured by FlashLFQ [1].\n\nReferences:\n\n1. Millikin RJ et al. J Proteome Res 2018.\n";

    private string _root = "";
    private string _bundle = "";
    private string _bundleId = "";
    private string _catalog = "";

    [OneTimeSetUp]
    public void IngestAndBuild()
    {
        _root = Path.Combine(Path.GetTempPath(), "datarepo-quantmethods-" + Guid.NewGuid().ToString("N")[..8]);
        foreach (var file in Directory.EnumerateFiles(DataPaths.Instance, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(_root, Path.GetRelativePath(DataPaths.Instance, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }
        var task = Path.Combine(_root, "work_root", "run_test", "PXD999999", "04_search", "mm", "Task3SearchTask");
        Assert.That(File.Exists(Path.Combine(task, "results.txt")), "the fixture's search task folder");
        File.WriteAllText(Path.Combine(task, QuantificationMethods.FileName), Written);
        var manifest = Manifest.Load(Path.Combine(_root, "manifest.yaml"));
        var store = Path.Combine(_root, "store");
        var ingested = Ingester.Ingest(Path.Combine(_root, "manifest.yaml"), "PXD999999", store);
        (_bundle, _bundleId) = (ingested.BundlePath, ingested.BundleId);
        _catalog = CatalogBuilder.BuildCatalog(CatalogBuilder.SelectBundles(manifest, ["PXD999999"], store), Path.Combine(_root, "catalog.duckdb"),
            instance: manifest.Instance, manifest: manifest).Path;
    }

    [OneTimeTearDown]
    public void Remove()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private List<object?[]> Query(string path, string sql)
    {
        using var con = CatalogBuilder.Open(path, readOnly: true);
        return CatalogBuilder.Query(con, sql);
    }

    [Test]
    public void TheBundleKeepsTheFileWhole()
    {
        var copy = Path.Combine(_bundle, BundleWriter.SourcesDir, QuantificationMethods.FileName);
        var record = BundleVerifier.Verify(_bundle);
        var text = File.ReadAllText(Path.Combine(_bundle, BundleWriter.ManifestName));
        Assert.Multiple(() =>
        {
            Assert.That(File.ReadAllText(copy), Is.EqualTo(Written));
            Assert.That(text, Does.Contain($"\"role\": \"{QuantificationMethods.Role}\""));
            Assert.That(text, Does.Contain(Sha256(Written)));
            Assert.That(record.Ok, Is.True, string.Join("; ", record.Problems));
        });
    }

    [Test]
    public void TheCatalogServesItAsWritten()
    {
        var rows = Query(_catalog, $"SELECT dataset_id, text, sha256 FROM {CatalogBuilder.QuantificationMethodsTable}");
        var listed = Query(_catalog, $"SELECT rows, kind FROM catalog_tables WHERE table_name = '{CatalogBuilder.QuantificationMethodsTable}'");
        Assert.Multiple(() =>
        {
            Assert.That(rows.Select(r => ((string)r[0]!, (string)r[1]!, (string)r[2]!)), Is.EqualTo(new[] { ("PXD999999", Written, Sha256(Written)) }));
            Assert.That(listed.Select(r => ((long)r[0]!, (string)r[1]!)), Is.EqualTo(new[] { (1L, "derived") }));
        });
    }

    [Test]
    public void AnAnswerThatReadsQuantitiesNamesIt()
    {
        using var server = new CatalogServer(_catalog);
        Assert.Multiple(() =>
        {
            Assert.That(server.Sql("SELECT count(*) FROM quant_values").GetValueOrDefault(CatalogBuilder.QuantificationMethodsTable),
                Is.EqualTo(CatalogBuilder.QuantificationMethodsMean));
            Assert.That(server.Describe("quant_values").GetValueOrDefault(CatalogBuilder.QuantificationMethodsTable),
                Is.EqualTo(CatalogBuilder.QuantificationMethodsMean));
            Assert.That(server.Sql("SELECT count(*) FROM runs").ContainsKey(CatalogBuilder.QuantificationMethodsTable), Is.False);
            Assert.That(server.Describe("runs").ContainsKey(CatalogBuilder.QuantificationMethodsTable), Is.False);
        });
    }

    /// <summary>LAYOUTDEF-1: a label-free dataset's catalog has the text of the definition that a warning about run order names, though no
    /// stored number cites it. The bundle does not carry it, so no bundle id moves.</summary>
    [Test]
    public void ALabelFreeDatasetHasTheRunOrderDefinition()
    {
        var row = Query(_catalog, "SELECT definition_id, version, owner_project, text FROM definitions WHERE definition_id LIKE '%LAYOUT'").Single();
        Assert.That(row[..3], Is.EqualTo(new object?[] { "QuantProject:DEF-RUN-LAYOUT", "v3.56", "QuantProject" }));
        Assert.That((string)row[3]!, Does.Contain("**`caution`** when T is above 2."));
        Assert.That(PXReprise.Bundle.ArrowTables.ReadParquet(Path.Combine(_bundle, "definitions.parquet")).Rows.Select(r => (string)r["definition_id"]!), Has.None.EndWith("LAYOUT"));
        using var server = new CatalogServer(_catalog);
        Assert.That(PydanticJson.Serialize(server.Describe("QuantProject:DEF-RUN-LAYOUT")), Does.Contain("when T is above 2"));
    }

    /// <summary>A catalog whose searches wrote no such file sends no reader to an empty table, and one built before the table
    /// existed (format 18 and earlier) to none at all.</summary>
    [TestCase("DELETE FROM")]
    [TestCase("DROP TABLE")]
    public void ACatalogWithoutOneSaysNothing(string statement)
    {
        var path = Path.Combine(_root, "without.duckdb");
        File.Copy(_catalog, path, overwrite: true);
        using (var con = CatalogBuilder.Open(path, readOnly: false))
            CatalogBuilder.Exec(con, $"{statement} {CatalogBuilder.QuantificationMethodsTable}");
        using var server = new CatalogServer(path);
        Assert.Multiple(() =>
        {
            Assert.That(server.Sql("SELECT count(*) FROM quant_values").ContainsKey(CatalogBuilder.QuantificationMethodsTable), Is.False);
            Assert.That(server.Describe("quant_values").ContainsKey(CatalogBuilder.QuantificationMethodsTable), Is.False);
        });
    }

    /// <summary>A search without the file gives the bundle it always did: no source, and an empty table.</summary>
    [Test]
    public void ASearchWithoutOneKeepsNone()
    {
        var store = Path.Combine(_root, "store-without");
        var task = Path.Combine(_root, "work_root", "run_test", "PXD999999", "04_search", "mm", "Task3SearchTask", QuantificationMethods.FileName);
        var aside = task + ".aside";
        File.Move(task, aside);
        try
        {
            var without = Ingester.Ingest(Path.Combine(_root, "manifest.yaml"), "PXD999999", store);
            Assert.Multiple(() =>
            {
                Assert.That(File.ReadAllText(Path.Combine(without.BundlePath, BundleWriter.ManifestName)), Does.Not.Contain(QuantificationMethods.Role));
                Assert.That(without.BundleId, Is.Not.EqualTo(_bundleId), "the file is an input, so it is in the bundle id");
                Assert.That(CatalogBuilder.QuantificationMethodsRows([BundleRef.Load(without.BundlePath)]), Is.Empty);
            });
        }
        finally
        {
            File.Move(aside, task);
        }
    }

    /// <summary>A bundle that records the file and does not hold it is not served from: it says which, and what to do.</summary>
    [Test]
    public void ACopyThatIsGoneStopsTheBuild()
    {
        var bundle = Path.Combine(_root, "gone", Path.GetFileName(_bundle));
        foreach (var file in Directory.EnumerateFiles(_bundle, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(bundle, Path.GetRelativePath(_bundle, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }
        File.Delete(Path.Combine(bundle, BundleWriter.SourcesDir, QuantificationMethods.FileName));
        var e = Assert.Throws<CatalogException>(() => CatalogBuilder.QuantificationMethodsRows([BundleRef.Load(bundle)]));
        Assert.That(e!.Message, Does.Contain("records QuantificationMethods.md and does not hold it").And.Contain("datarepo verify"));
    }
}
