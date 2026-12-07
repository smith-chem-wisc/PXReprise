using DuckDB.NET.Data;
using PXReprise.Bundle;
using PXReprise.Catalog;
using PXReprise.Ingest;

namespace PXReprise.Data.Tests;

/// <summary>PXR-R55 (catalog format 19): each modification name's mzLib category, read at build from the names MetaMorpheus
/// wrote, so no bundle is ingested again for it.</summary>
public class ModificationCategoryTests
{
    private string _root = "";
    private BundleRef _bundle = null!;

    [OneTimeSetUp]
    public void IngestTheFixture()
    {
        _root = Path.Combine(Path.GetTempPath(), "datarepo-modcat-" + Guid.NewGuid().ToString("N")[..8]);
        var instance = Path.Combine(_root, "instance");
        foreach (var file in Directory.EnumerateFiles(DataPaths.Instance, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(instance, Path.GetRelativePath(DataPaths.Instance, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }
        _bundle = BundleRef.Load(Ingester.Ingest(Path.Combine(instance, "manifest.yaml"), "PXD999999", Path.Combine(_root, "store")).BundlePath);
    }

    [OneTimeTearDown]
    public void RemoveScratch()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private static void Exec(string sql)
    {
        using var con = new DuckDBConnection("DataSource=:memory:");
        con.Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static List<object?[]> Rows(string catalog, string sql)
    {
        using var con = new DuckDBConnection($"DataSource={catalog};ACCESS_MODE=READ_ONLY");
        con.Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = sql;
        using var reader = cmd.ExecuteReader();
        var rows = new List<object?[]>();
        while (reader.Read()) rows.Add(Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? null : reader.GetValue(i)).ToArray());
        return rows;
    }

    private string Build(BundleRef bundle, bool folder)
    {
        var dir = Path.Combine(_root, "out-" + Guid.NewGuid().ToString("N")[..8]);
        var result = CatalogBuilder.BuildCatalog([bundle], folder ? dir : dir + ".duckdb");
        return folder ? Path.GetFullPath(result.Path) : result.Path;
    }

    private static Dictionary<string, string?> Categories(string catalog) =>
        Rows(catalog, "SELECT modification_name, mzlib_category FROM modification_categories").ToDictionary(r => (string)r[0]!, r => (string?)r[1]);

    [TestCase(false)]
    [TestCase(true)]
    public void ASitesCategoryIsTheOneMetaMorpheusWrote(bool folder)
    {
        var catalog = Build(_bundle, folder);
        var sites = Rows(catalog, "SELECT protein_accession, position, modification_names[1], mzlib_category, sequence_window FROM ptm_sites_by_chemistry")
            .ToDictionary(r => $"{r[0]}:{r[1]}:{r[2]}");
        Assert.Multiple(() =>
        {
            Assert.That(Categories(catalog), Is.EquivalentTo(new Dictionary<string, string?>
            {
                ["Carbamidomethyl on C"] = "Common Fixed", ["Oxidation on M"] = "Common Variable", ["Deamidation on N"] = "Common Artifact",
                ["Ammonia loss on C"] = "Common Artifact", ["N-acetylglutamate on E"] = "UniProt",
            }));
            Assert.That(sites["P60709:257:Carbamidomethyl on C"][3..], Is.EqualTo(new object[] { "Common Fixed", "IGNERFRCPEALFQP" }));
            Assert.That(sites["P04844:124:Deamidation on Q"][3], Is.Null, "no stored peptidoform carries the name, so nothing says its category");
            Assert.That(sites["P04844:124:Deamidation on Q"][4], Is.EqualTo("SEDSSVTQIYHAVAA"));
            Assert.That(sites, Has.Count.EqualTo(36), "the join neither drops nor repeats a site");
            Assert.That(Rows(catalog, "SELECT 1 FROM catalog_checks WHERE kind = 'modification_category'"), Is.Empty);
        });
    }

    /// <summary>A name may hold brackets (<c>Cu[I]</c>) or a colon (<c>NEM:2H(5)</c>), which a flat pattern and a split at the last
    /// colon both lose. A name under two categories in one dataset has none, and a check that passes names it.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public void ANameWithBracketsOrAColonIsReadAndOneInTwoCategoriesIsNot(bool folder)
    {
        var dir = Path.Combine(_root, "edited-" + folder, "PXD999999", _bundle.BundleId);
        Directory.CreateDirectory(dir);
        foreach (var file in Directory.EnumerateFiles(_bundle.Path)) File.Copy(file, Path.Combine(dir, Path.GetFileName(file)));
        var path = Path.Combine(dir, "peptidoforms.parquet").Replace('\\', '/');
        Exec($"COPY (SELECT * REPLACE (list_concat(engine_full_sequences, ['PED[Metal:Cu[I] on D]TIDEC[Unimod:NEM:2H(5) on C]K', "
            + "'M[Common Artifact:Oxidation on M]K[no category here]']) AS engine_full_sequences) "
            + $"FROM read_parquet('{path}')) TO '{path}.new' (FORMAT parquet)");
        File.Move(path + ".new", path, overwrite: true);

        var catalog = Build(BundleRef.Load(dir), folder);
        var categories = Categories(catalog);
        var check = Rows(catalog, "SELECT ok, observed, detail FROM catalog_checks WHERE kind = 'modification_category'").Single();
        Assert.Multiple(() =>
        {
            Assert.That(categories["Cu[I] on D"], Is.EqualTo("Metal"));
            Assert.That(categories["NEM:2H(5) on C"], Is.EqualTo("Unimod"));
            Assert.That(categories["Oxidation on M"], Is.Null, "Common Variable and Common Artifact");
            Assert.That(categories.Keys, Has.None.Contains("no category"));
            Assert.That(check[0], Is.EqualTo(true));
            Assert.That(check[1], Is.EqualTo(1L));
            Assert.That(check[2], Does.Contain("PXD999999 Oxidation on M"));
        });
    }

    /// <summary>A chemistry row over names of different categories, or of one whose category nothing says, has none: its names
    /// are listed, and neither's class is picked for the row.</summary>
    [Test]
    public void AChemistryRowTakesACategoryOnlyWhenItsNamesAgree()
    {
        var view = CatalogBuilder.GrainViews.Single().Value;
        var path = Path.Combine(_root, "view.duckdb");
        using (var con = new DuckDBConnection($"DataSource={path}"))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText = "CREATE TABLE ptm_sites AS SELECT 'D' AS dataset_id, 'P1' AS protein_accession, p AS position, 'S' AS residue, 'UNIMOD:21' AS modification, "
                + "n AS modification_name, w AS sequence_window, 1 AS n_psms, 0.0 AS best_q_value, '1' AS best_ambiguity_level, 'target' AS target_decoy "
                + "FROM (VALUES (1, 'a', 'W1'), (1, 'b', 'W1'), (2, 'a', 'W1'), (2, 'c', 'W2'), (3, 'a', 'W1'), (3, 'unknown', 'W1')) t(p, n, w);"
                + "CREATE TABLE modification_categories AS SELECT 'D' AS dataset_id, * FROM (VALUES ('a', 'UniProt'), ('b', 'UniProt'), ('c', 'Metal')) t(modification_name, mzlib_category);"
                + $"CREATE VIEW v AS {view}";
            cmd.ExecuteNonQuery();
        }
        Assert.That(Rows(path, "SELECT position, mzlib_category, sequence_window, n_names, array_to_string(modification_names, ' '), array_to_string(mzlib_categories, ' ') FROM v ORDER BY 1"), Is.EqualTo(new[]
        {
            new object?[] { 1, "UniProt", "W1", 2L, "a b", "UniProt" }, [2, null, null, 2L, "a c", "Metal UniProt"], [3, null, "W1", 2L, "a unknown", "UniProt"],
        }));
    }

    [Test]
    public void AParityCatalogKeepsPythonsView()
    {
        using (SchemaContract.Python0320())
            Assert.That(CatalogBuilder.GrainViews.Single().Value, Does.Not.Contain("mzlib_category").And.Not.Contain("sequence_window"));
    }
}
