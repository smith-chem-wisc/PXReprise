using PXReprise.Bundle;
using PXReprise.Catalog;
using PXReprise.Ingest;
using PXReprise.Ingest.Sources;

namespace PXReprise.Data.Tests;

/// <summary>MetaMorpheus's flag on a modified precursor that is probably its unmodified form's signal (PXR-R101) is kept, served, and
/// removes nothing.</summary>
public partial class DiaIngestTests
{
    private static string CoElutingPath(Folder f) => Path.Combine(Path.GetDirectoryName(f.Precursors)!, CoElutingForms.FileName);

    /// <summary>Writes the file with a row for each of the search's first <paramref name="flagged"/> target precursors, and one for a
    /// sequence that no precursor has.</summary>
    private static void Flag(Folder f, int flagged, string? run = null)
    {
        var lines = File.ReadAllLines(f.Precursors).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).ToList();
        int At(string column) => Array.IndexOf(lines[0], column);
        var rows = lines.Skip(1).Where(c => c[At("Decoy/Contaminant/Target")] == "T").Take(flagged)
            .Select(c => $"{run ?? c[At("File Name")]}\t{c[At("Full Sequence")]}\t{c[At("Precursor Charge")]}\tUNMODIFIED\t2\t0.05\t0\t0.9\t5\t").ToList();
        if (flagged > 0) rows.Add($"{lines[1][At("File Name")]}\tNOTSTOREDK\t2\tNOTSTORED\t2\t0\t0\t0.8\t5\t5.5");
        File.WriteAllLines(CoElutingPath(f), ["# a comment, as the search's other tables have", string.Join('\t', CoElutingForms.Columns), .. rows]);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void AFlaggedPrecursorIsMarkedAndNothingIsRemoved(bool folder)
    {
        var flagged = Ingest(Build(f => Flag(f, 3)));
        var catalog = Catalog(folder, BundleRef.Load(flagged.BundlePath));
        var plain = Catalog(folder, DiaBundle);
        const string view = CatalogBuilder.PrecursorsOnePercentView, table = CatalogBuilder.CoElutingFormsTable, flag = CatalogBuilder.CoElutesColumn;
        Assert.Multiple(() =>
        {
            Assert.That(One(catalog, $"SELECT count(*) FROM {view} WHERE {flag}"), Is.EqualTo(3L));
            Assert.That(One(catalog, $"SELECT count(*) FROM {view} WHERE NOT {flag}"), Is.GreaterThan(0L), "the others were assessed and not flagged");
            Assert.That(One(catalog, $"SELECT count(*) FROM {table}"), Is.EqualTo(4L), "every row of the file");
            Assert.That(One(catalog, $"SELECT count(*) FROM {table} t JOIN precursors p USING (dataset_id, run_id, precursor_id)"), Is.EqualTo(3L));
            Assert.That(One(catalog, $"SELECT count(*) FROM {table} WHERE precursor_id IS NULL AND full_sequence = 'NOTSTOREDK' AND run_id IS NOT NULL"), Is.EqualTo(1L));
            Assert.That(One(catalog, $"SELECT count(*) FROM {table} WHERE ms1_mass_error_limit_ppm IS NULL"), Is.EqualTo(3L), "no limit is a blank cell");
            foreach (var count in new[] { "SELECT count(*) FROM precursors", $"SELECT count(*) FROM {view}", "SELECT count(*) FROM peptidoforms_1pct",
                         "SELECT n_precursors_1pct FROM dataset_overview WHERE acquisition = 'DIA'" })
                Assert.That(One(catalog, count), Is.EqualTo(One(plain, count)).And.GreaterThan(0L), count);
            Assert.That(flagged.BundleId, Is.Not.EqualTo(DiaBundle.BundleId), "the file is an input, so it is in the bundle id");

            // The search that wrote no file: not assessed, never "none flagged".
            Assert.That(One(plain, $"SELECT count(*) FROM {table}"), Is.EqualTo(0L));
            Assert.That(One(plain, $"SELECT count(*) FROM {view} WHERE {flag} IS NOT NULL"), Is.EqualTo(0L));
        });
    }

    [Test]
    public void AFileWithNoRowsSaysNoneWasFlagged()
    {
        var catalog = Catalog(false, BundleRef.Load(Ingest(Build(f => Flag(f, 0))).BundlePath));
        Assert.That(One(catalog, $"SELECT count(*) FROM {CatalogBuilder.PrecursorsOnePercentView} WHERE {CatalogBuilder.CoElutesColumn} IS DISTINCT FROM false"), Is.EqualTo(0L));
    }

    [Test]
    public void AFlagFileThatCannotBeReadRefusesTheIngest()
    {
        Assert.That(() => Ingest(Build(f => Flag(f, 2, run: "another_run.raw"))), Throws.TypeOf<IngestException>().With.Message.Contains("'another_run.raw' is not one of"));
        Assert.That(() => Ingest(Build(f => File.WriteAllText(CoElutingPath(f), "File Name\tFull Sequence\n"))),
            Throws.TypeOf<IngestException>().With.Message.Contains("lacks `Precursor Charge`"));
    }

    [Test]
    public void ABundleThatLostItsFlagFileStopsTheBuild()
    {
        var bundle = Ingest(Build(f => Flag(f, 1))).BundlePath;
        File.Delete(Path.Combine(bundle, BundleWriter.SourcesDir, CoElutingForms.FileName));
        Assert.That(() => Catalog(false, BundleRef.Load(bundle)), Throws.TypeOf<CatalogException>().With.Message.Contains("does not hold it").And.Message.Contains("datarepo verify"));
    }
}
