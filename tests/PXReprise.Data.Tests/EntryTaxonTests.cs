using System.Text;
using PXReprise.Bundle;
using PXReprise.Ingest;
using PXReprise.Ingest.Sources;

namespace PXReprise.Data.Tests;

/// <summary>A UniProt protein takes the taxon its own database entry names (PXR-R100): a human transgene searched beside the mouse
/// proteome is human. Only a bundle the rule changes gets another id.</summary>
[TestFixture]
public class EntryTaxonTests
{
    private string _root = "";

    [SetUp]
    public void CopyTheInstance()
    {
        _root = Path.Combine(Path.GetTempPath(), "datarepo-entry-taxon-" + Guid.NewGuid().ToString("N"));
        foreach (var file in Directory.EnumerateFiles(DataPaths.Instance, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(_root, Path.GetRelativePath(DataPaths.Instance, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }
    }

    [TearDown]
    public void Remove()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    /// <summary>Ingests the instance, whose dataset is human, with P05141's entry naming this taxon (null: none, as the fixture has it).
    /// The database's hash is recorded as the search's, so two results differ by the rule alone when the hash is given back.</summary>
    private (IngestResult Result, IReadOnlyDictionary<string, string?> Organisms) Ingest(string? taxon)
    {
        var database = Path.Combine(_root, "work_root", "db", "test_human.xml");
        var provenance = Path.Combine(_root, "work_root", "run_test", "PXD999999", "04_search", "provenance.json");
        var before = BundleWriter.Sha256File(database);
        if (taxon is not null)
        {
            const string entry = "<entry>\n  <accession>P05141</accession>\n";
            var xml = File.ReadAllText(database);
            Assert.That(xml, Does.Contain(entry));
            File.WriteAllText(database, xml.Replace(entry, "<entry dataset=\"Swiss-Prot\">\n  <accession>P05141</accession>\n"
                + $"  <organism><name type=\"scientific\">A species</name><dbReference type=\"NCBI Taxonomy\" id=\"{taxon}\"/></organism>\n"), new UTF8Encoding(false));
            File.WriteAllText(provenance, File.ReadAllText(provenance).Replace(before, BundleWriter.Sha256File(database)), new UTF8Encoding(false));
        }
        var result = Ingester.Ingest(Path.Combine(_root, "manifest.yaml"), "PXD999999", Path.Combine(_root, "store"));
        return (result, ArrowTables.ReadParquet(Path.Combine(result.BundlePath, "proteins.parquet")).Rows
            .ToDictionary(r => (string)r["protein_accession"]!, r => (string?)r["organism"]));
    }

    private static string Manifest(IngestResult result) => File.ReadAllText(Path.Combine(result.BundlePath, BundleWriter.ManifestName));

    [Test]
    public void ATransgenesProteinIsItsOwnSpeciesAndTheBundleSaysSo()
    {
        var (result, organisms) = Ingest("10090");
        Assert.Multiple(() =>
        {
            Assert.That(organisms["P05141"], Is.EqualTo("NCBITaxon:10090"));
            Assert.That(organisms["P68363"], Is.EqualTo("NCBITaxon:9606"), "an entry that names no taxon keeps the dataset's");
            Assert.That(organisms.Where(o => o.Key.StartsWith("DECOY_", StringComparison.Ordinal)).Select(o => o.Value), Is.All.Null);
            Assert.That(Manifest(result), Does.Contain("\"entry_taxon\""), "the rule is among the bundle's inputs, so its id moves");
        });
    }

    [TestCase("9606")]
    [TestCase(null)]
    public void ABundleOfOneSpeciesKeepsItsId(string? taxon)
    {
        var (result, organisms) = Ingest(taxon);
        Assert.Multiple(() =>
        {
            Assert.That(organisms["P05141"], Is.EqualTo("NCBITaxon:9606"));
            Assert.That(Manifest(result), Does.Not.Contain("entry_taxon"));
        });
    }

    [Test]
    public void OnlyOneUniProtTaxonIsTaken()
    {
        var sequences = new ProteinSequences();
        sequences.NoteEntry("P1", "Swiss-Prot", "9606");
        sequences.NoteEntry("P2", "Swiss-Prot", "9606");
        sequences.NoteEntry("P2", "TrEMBL", "10090");
        sequences.NoteEntry("P3", "Swiss-Prot", null);
        sequences.NoteEntry("E1", "Ensembl", "10090");
        Assert.That(new[] { "P1", "P2", "P3", "E1", "P4" }.Select(sequences.UniprotTaxon), Is.EqualTo(new[] { "NCBITaxon:9606", null, null, null, null }),
            "entries that disagree, name no taxon, are another source's, or are not there, give none");
    }
}
