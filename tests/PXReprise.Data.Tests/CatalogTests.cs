using System.Text.Json;
using PXReprise.Bundle;
using PXReprise.Catalog;
using PXReprise.Ingest;
using DuckDB.NET.Data;

namespace PXReprise.Data.Tests;

/// <summary>The C# catalog builder against catalogs the Python 0.32.0 built from the same bundles.</summary>
/// <remarks>Rows are compared as DuckDB's own <c>to_json</c> renders them, with the same SQL on both sides
/// (<c>Fixtures/catalog/PROVENANCE.md</c>), so a float or a list is printed by the engine, not by either
/// language. Both sides run DuckDB 1.5.5.</remarks>
public class CatalogTests
{
    // Every expectation here was written by Python 0.32.0, on schema 0.0.13.
    private IDisposable? _schema;
    [SetUp] public void PinPythonSchema() => _schema = SchemaContract.Python0320();
    [TearDown] public void UnpinPythonSchema() => _schema?.Dispose();

    private static readonly string FixtureDir = Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "catalog");

    private static string RepoRoot() => DataPaths.Root;

    // --- the dump: mirrors dump.py in PROVENANCE.md word for word ----------------------------------------

    private static readonly Dictionary<string, string[]> Volatile = new()
    {
        ["catalog_meta"] = ["catalog_id", "builder_version", "built_utc", "notes"],
        ["catalog_bundles"] = ["path"],
        ["catalog_study_bundles"] = ["path"],
        ["catalog_engine_artefacts"] = ["path"],
    };

    private static readonly Dictionary<string, string[]> PlatformColumns = new()
    {
        ["dataset_databases"] = ["database"],
        ["protein_genes"] = ["database"],
    };

    /// <summary>A view column DuckDB builds as <c>list(DISTINCT ...)</c> with no ORDER BY: its order can change
    /// between two evaluations of the same view, in either language, so it is sorted before comparing.</summary>
    private static readonly Dictionary<string, string[]> UnorderedLists = new()
    {
        ["ptm_sites_by_chemistry"] = ["modification_names"],
    };

    private static readonly string[] Ordered =
        ["catalog_bundles", "catalog_study_bundles", "catalog_engine_artefacts", "catalog_tables", "catalog_checks"];

    private static string Q(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";

    private static List<object?[]> Rows(DuckDBConnection con, string sql, params object[] args)
    {
        using var cmd = con.CreateCommand();
        cmd.CommandText = sql;
        foreach (var a in args) cmd.Parameters.Add(new DuckDBParameter(a));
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

    private sealed record TableDump(
        string Kind, List<List<string>> Columns, long Count, List<string> Rows, string? RowsHashSum, Dictionary<string, List<string>> Platform);

    private sealed record CatalogDump(
        SortedDictionary<string, TableDump> Tables, SortedDictionary<string, string> ViewsSql, List<List<string>> Indexes);

    /// <param name="fullLimit">A table with more rows is summarised as its count and the sum of DuckDB's
    /// <c>hash()</c> of each row's JSON, as <c>expected_real.json</c> was.</param>
    private static CatalogDump Dump(string path, long? fullLimit = null)
    {
        using var con = new DuckDBConnection($"Data Source={path};ACCESS_MODE=READ_ONLY");
        con.Open();
        // to_json renders a TIMESTAMPTZ in the session's time zone, which is the machine's: the expected dumps were
        // written by Python in America/Chicago, and CI runs in UTC. Same instants, different text, so the dump
        // pins the zone the fixtures were written in (found by CI on Linux, 2026-10-04).
        using (var tz = con.CreateCommand())
        {
            tz.CommandText = "SET TimeZone = 'America/Chicago'";
            tz.ExecuteNonQuery();
        }
        var tables = new SortedDictionary<string, TableDump>(StringComparer.Ordinal);
        foreach (var obj in Rows(con,
            "SELECT table_name, table_type FROM information_schema.tables "
            + "WHERE table_schema = 'main' ORDER BY table_name"))
        {
            var name = (string)obj[0]!;
            var columns = Rows(con,
                "SELECT column_name, data_type FROM information_schema.columns "
                + "WHERE table_schema = 'main' AND table_name = ? ORDER BY ordinal_position", name)
                .Select(r => new List<string> { (string)r[0]!, (string)r[1]! }).ToList();
            var drop = Volatile.GetValueOrDefault(name, []).Concat(PlatformColumns.GetValueOrDefault(name, [])).ToArray();
            var star = drop.Length > 0 ? $"* EXCLUDE ({string.Join(", ", drop.Select(Q))})" : "*";
            var lists = UnorderedLists.GetValueOrDefault(name, []);
            if (lists.Length > 0) star += $" REPLACE ({string.Join(", ", lists.Select(c => $"list_sort({Q(c)}) AS {Q(c)}"))})";
            var body = $"SELECT {star} FROM {Q(name)}";
            if (Ordered.Contains(name)) body += " ORDER BY rowid";
            var count = Convert.ToInt64(Rows(con, $"SELECT count(*) FROM {Q(name)}")[0][0]);
            string? summary = null;
            List<string> rows;
            if (fullLimit is not null && count > fullLimit)
            {
                rows = [];
                summary = Convert.ToString(Rows(con, $"SELECT sum(hash(to_json(t)::VARCHAR)::HUGEINT)::VARCHAR FROM ({body}) t")[0][0]);
            }
            else
            {
                rows = Rows(con, $"SELECT to_json(t)::VARCHAR FROM ({body}) t").Select(r => (string)r[0]!).ToList();
                if (!Ordered.Contains(name)) rows.Sort(StringComparer.Ordinal);
            }
            var platform = new Dictionary<string, List<string>>();
            foreach (var c in PlatformColumns.GetValueOrDefault(name, []))
                platform[c] = summary is null
                    ? Rows(con, $"SELECT {Q(c)} FROM {Q(name)}").Select(r => (string)r[0]!).Order(StringComparer.Ordinal).ToList()
                    : [Convert.ToString(Rows(con, $"SELECT sum(hash({Q(c)})::HUGEINT)::VARCHAR FROM {Q(name)}")[0][0])!];
            tables[name] = new TableDump((string)obj[1]!, columns, count, rows, summary, platform);
        }
        var views = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var r in Rows(con, "SELECT view_name, sql FROM duckdb_views() WHERE NOT internal ORDER BY view_name"))
            views[(string)r[0]!] = (string)r[1]!;
        var indexes = Rows(con, "SELECT index_name, table_name, sql FROM duckdb_indexes() ORDER BY index_name")
            .Select(r => r.Select(v => (string)v!).ToList()).ToList();
        return new CatalogDump(tables, views, indexes);
    }

    // --- the fixture build -------------------------------------------------------------------------------

    private static string NewScratch(string what) =>
        Path.Combine(Path.GetTempPath(), $"datarepo-catalog-{what}-" + Guid.NewGuid().ToString("N"));

    private static void CopyTree(string from, string to)
    {
        foreach (var dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)));
    }

    /// <summary>The scratch store the Python fixture was built from: PXD999999, a study delivery and a logs
    /// artefact.</summary>
    private static string FixtureStore()
    {
        var store = NewScratch("store");
        CopyTree(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "python-0.32.0", "PXD999999"), Path.Combine(store, "PXD999999"));
        CopyTree(Path.Combine(FixtureDir, "store", "_study"), Path.Combine(store, "_study"));
        CopyTree(Path.Combine(FixtureDir, "store", "_engine"), Path.Combine(store, "_engine"));
        return store;
    }

    private static Manifest FixtureManifest() => Manifest.Load(Path.Combine(DataPaths.Instance, "manifest.yaml"));

    private static CatalogResult BuildFixture(string store, string output, bool overwrite = false)
    {
        var manifest = FixtureManifest();
        var bundles = CatalogBuilder.SelectBundles(manifest, ["PXD999999"], store);
        var study = CatalogBuilder.SelectStudyBundles(store, latest: ["aging"]);
        var (artefacts, engineChecks) = CatalogBuilder.SelectArtefacts(store, bundles);
        var notes = new Dictionary<string, object?>
        {
            ["manifest"] = manifest.Path,
            ["study"] = study.ToDictionary(r => r.Layer, r => (object?)r.BundleId),
        };
        return CatalogBuilder.BuildCatalog(bundles, output, overwrite, manifest.Instance, notes, study, artefacts, engineChecks, manifest);
    }

    private static JsonElement Expected()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(FixtureDir, "expected_fixture.json")));
        return doc.RootElement.Clone();
    }

    private static void AssertSameAsPython(CatalogDump actual, JsonElement expected, bool comparePlatform)
    {
        var tables = expected.GetProperty("tables");
        var names = tables.EnumerateObject().Select(p => p.Name).ToList();
        Assert.That(actual.Tables.Keys, Is.EqualTo(names), "the catalog's tables and views");
        foreach (var name in names)
        {
            var e = tables.GetProperty(name);
            var a = actual.Tables[name];
            Assert.That(a.Kind, Is.EqualTo(e.GetProperty("kind").GetString()), $"{name}: kind");
            var columns = e.GetProperty("columns").EnumerateArray().Select(c => c.EnumerateArray().Select(x => x.GetString()!).ToList()).ToList();
            Assert.That(a.Columns, Is.EqualTo(columns), $"{name}: columns and their DuckDB types");
            Assert.That(a.Count, Is.EqualTo(e.GetProperty("count").GetInt64()), $"{name}: row count");
            var rows = e.GetProperty("rows").EnumerateArray().Select(r => r.GetString()!).ToList();
            Assert.That(a.Rows, Is.EqualTo(rows), $"{name}: rows");
            var hash = e.GetProperty("rows_hash_sum");
            Assert.That(a.RowsHashSum, Is.EqualTo(hash.ValueKind == JsonValueKind.Null ? null : hash.GetString()), $"{name}: rows (hash of each row's JSON, summed)");
            if (comparePlatform)
                foreach (var p in e.GetProperty("platform").EnumerateObject())
                    Assert.That(a.Platform[p.Name], Is.EqualTo(p.Value.EnumerateArray().Select(x => x.GetString()!).ToList()), $"{name}.{p.Name}");
        }
        var views = expected.GetProperty("views_sql").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);
        Assert.That(actual.ViewsSql, Is.EqualTo(views), "view definitions");
        var indexes = expected.GetProperty("indexes").EnumerateArray().Select(r => r.EnumerateArray().Select(x => x.GetString()!).ToList()).ToList();
        Assert.That(actual.Indexes, Is.EqualTo(indexes), "indexes");
    }

    [Test]
    public void TheFixtureCatalogHoldsThePythonRows()
    {
        var store = FixtureStore();
        try
        {
            var output = Path.Combine(store, "..", Path.GetFileName(store) + "-cs.duckdb");
            var result = BuildFixture(store, output);
            var expected = Expected();
            var about = expected.GetProperty("_about");
            Assert.That(result.Skipped, Is.False);
            Assert.That(result.Checks, Has.Count.EqualTo(expected.GetProperty("tables").GetProperty("catalog_checks").GetProperty("rows").GetArrayLength()));
            Assert.That(result.FailedChecks, Is.Empty);
            Assert.That(result.Indexes, Is.EqualTo(about.GetProperty("indexes").GetInt32()));
            Assert.That(result.StudyBundles.Single().BundleId, Is.EqualTo(about.GetProperty("study_bundle").GetString()));
            Assert.That(result.Artefacts.Single().ArtefactId, Is.EqualTo(about.GetProperty("artefact").GetString()));
            // `database` is `Path(p).name` of a Windows path: the Python's answer depends on its platform too.
            AssertSameAsPython(Dump(output), expected, comparePlatform: OperatingSystem.IsWindows());

            var meta = CatalogBuilder.DescribeCatalog(output)["meta"] as Dictionary<string, object?>;
            Assert.That(meta!["catalog_id"], Is.EqualTo(result.CatalogId));
            Assert.That(meta["builder_version"], Is.EqualTo(CatalogBuilder.PackageVersion));
            Assert.That((string)meta["built_utc"]!, Does.Match(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\+00:00$"));
            Assert.That(meta["notes"], Is.EqualTo(
                $"{{\"manifest\": {PyFormat.Json(FixtureManifest().Path, ensureAscii: true)}, \"study\": {{\"aging\": \"{result.StudyBundles[0].BundleId}\"}}}}"));
            var paths = CatalogBuilder.RunQuery(output, "SELECT path FROM catalog_bundles").Rows;
            Assert.That((string)paths.Single()[0]!, Does.EndWith("/PXD999999/aeb10630abbcaf72"));
        }
        finally
        {
            Directory.Delete(store, recursive: true);
            foreach (var f in Directory.EnumerateFiles(Path.GetDirectoryName(store)!, Path.GetFileName(store) + "-cs.duckdb*")) File.Delete(f);
        }
    }

    /// <summary>G74: <c>samples.&lt;column&gt;_name</c> from <c>sample_characteristics</c>, on the fixture bundle
    /// with its eight cells rewritten to names (<c>Fixtures/catalog/g74/</c>), against the Python's samples.</summary>
    [Test]
    public void SampleNamesComeFromTheSdrfCellsAsPythonReadsThem()
    {
        var store = NewScratch("g74");
        var output = store + ".duckdb";
        try
        {
            CopyTree(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "python-0.32.0", "PXD999999"), Path.Combine(store, "PXD999999"));
            File.Copy(Path.Combine(FixtureDir, "g74", "sample_characteristics.parquet"),
                Path.Combine(store, "PXD999999", "aeb10630abbcaf72", "sample_characteristics.parquet"), overwrite: true);
            var manifest = FixtureManifest();
            var bundles = CatalogBuilder.SelectBundles(manifest, ["PXD999999"], store);
            CatalogBuilder.BuildCatalog(bundles, output, instance: manifest.Instance,
                notes: new Dictionary<string, object?> { ["manifest"] = manifest.Path });
            var actual = Dump(output);
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(FixtureDir, "expected_g74.json")));
            foreach (var table in doc.RootElement.GetProperty("tables").EnumerateObject())
            {
                var rows = table.Value.GetProperty("rows").EnumerateArray().Select(r => r.GetString()!).ToList();
                Assert.That(actual.Tables[table.Name].Rows, Is.EqualTo(rows), table.Name);
            }
            Assert.That(actual.Tables["samples"].Rows.Any(r => r.Contains("\"sex_name\":\"female; male\"")), "two names under one header are both kept");
        }
        finally
        {
            Directory.Delete(store, recursive: true);
            foreach (var f in Directory.EnumerateFiles(Path.GetDirectoryName(output)!, Path.GetFileName(output) + "*")) File.Delete(f);
        }
    }

    [Test]
    public void RebuildingFromTheSameBundlesIsANoOpAndOverwriteRebuilds()
    {
        var store = FixtureStore();
        var output = Path.Combine(store, "catalog.duckdb");
        try
        {
            var first = BuildFixture(store, output);
            var second = BuildFixture(store, output);
            Assert.That(second.Skipped, Is.True);
            Assert.That(second.CatalogId, Is.EqualTo(first.CatalogId));
            Assert.That(CatalogBuilder.ReadCatalogId(output), Is.EqualTo(first.CatalogId));
            var third = BuildFixture(store, output, overwrite: true);
            Assert.That(third.Skipped, Is.False);
            Assert.That(Directory.EnumerateFiles(store, "*.building*"), Is.Empty, "no staging file is left behind");
        }
        finally
        {
            Directory.Delete(store, recursive: true);
        }
    }

    [Test]
    public void TheCatalogIdHashesWhatPythonHashesWithThisBuildsVersion()
    {
        var store = FixtureStore();
        try
        {
            var bundles = CatalogBuilder.SelectBundles(FixtureManifest(), ["PXD999999"], store);
            var study = CatalogBuilder.SelectStudyBundles(store, latest: ["aging"]);
            var (artefacts, _) = CatalogBuilder.SelectArtefacts(store, bundles);
            // The Python's hash input, with `datarepo/0.32.0` replaced by this build's version.
            var text = $"datarepo/{CatalogBuilder.PackageVersion}\ncatalog/8\nschema/0.0.13\nstudy/aging/0.5.0\n"
                + "PXD999999\taeb10630abbcaf72\n"
                + $"study-bundle/aging\t{study[0].BundleId}\n"
                + $"engine/logs.resolve_genes\t{artefacts[0].ArtefactId}\n";
            var expected = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)))[..16];
            Assert.That(CatalogBuilder.CatalogId(bundles, study, artefacts), Is.EqualTo(expected));
            var python = text.Replace($"datarepo/{CatalogBuilder.PackageVersion}\n", "datarepo/0.32.0\n");
            var pythonId = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(python)))[..16];
            Assert.That(pythonId, Is.EqualTo(Expected().GetProperty("_about").GetProperty("catalog_id_python").GetString()),
                "the same rule, fed Python's version, gives Python's id");
        }
        finally
        {
            Directory.Delete(store, recursive: true);
        }
    }

    [Test]
    public void ATruncatedBundleIsRefusedAndTheOldCatalogKeepsServing()
    {
        var store = FixtureStore();
        var output = Path.Combine(store, "catalog.duckdb");
        try
        {
            var first = BuildFixture(store, output);
            var manifestPath = Path.Combine(store, "PXD999999", "aeb10630abbcaf72", "bundle.json");
            File.WriteAllText(manifestPath, File.ReadAllText(manifestPath).Replace("\"psms\": 60", "\"psms\": 61"));
            var e = Assert.Throws<CatalogException>(() => BuildFixture(store, output, overwrite: true));
            Assert.That(e!.Message, Does.StartWith("the bundles do not hold together as one catalog, so nothing was written:\n  - PXD999999/psms: 60 vs 61 (bundle aeb10630abbcaf72)"));
            Assert.That(CatalogBuilder.ReadCatalogId(output), Is.EqualTo(first.CatalogId));
            Assert.That(Directory.EnumerateFiles(store, "*.building*"), Is.Empty);
        }
        finally
        {
            Directory.Delete(store, recursive: true);
        }
    }

    /// <summary>aging DATAREPO-78, PXReprise PXR-R14: a DuckDB reader of the catalog (an MCP server, a script) does not
    /// stop a rebuild, and keeps answering from the catalog it opened. On Windows 1.3.0 crashed here and left the new
    /// catalog behind (30 GB on aging's), because a file held open cannot be replaced there, only deleted.</summary>
    [Test]
    public void ARebuildReplacesTheCatalogUnderAReader()
    {
        var store = FixtureStore();
        var output = Path.Combine(store, "catalog.duckdb");
        try
        {
            BuildFixture(store, output);
            using (var reader = CatalogBuilder.Open(output, readOnly: true))
            {
                var rebuilt = BuildFixture(store, output, overwrite: true);
                Assert.That(rebuilt.Skipped, Is.False);
                using var cmd = reader.CreateCommand();
                cmd.CommandText = "SELECT count(*) FROM peptidoforms";
                Assert.That(cmd.ExecuteScalar(), Is.EqualTo(40L), "the reader still answers from the catalog it opened");
            }
            Assert.That(Directory.EnumerateFiles(store, "*.building*"), Is.Empty, "no staging file is left behind");
            Assert.That(CatalogBuilder.RunQuery(output, "SELECT count(*) FROM peptidoforms").Rows.Single()[0], Is.EqualTo(40L));
        }
        finally
        {
            Directory.Delete(store, recursive: true);
        }
    }

    /// <summary>PXR-R14: a holder that refuses even deletion and never lets go gets a refusal, with the old catalog in
    /// place and no staging file left.</summary>
    [Test]
    public void ABuildThatCannotReplaceTheCatalogRefusesAndLeavesNoStagingFile()
    {
        if (!OperatingSystem.IsWindows()) Assert.Ignore("only Windows refuses to replace a file another handle holds open");
        var store = FixtureStore();
        var output = Path.Combine(store, "catalog.duckdb");
        var budget = CatalogBuilder.ReplaceBudget;
        try
        {
            var first = BuildFixture(store, output);
            CatalogBuilder.ReplaceBudget = TimeSpan.FromSeconds(1);
            using (new FileStream(output, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var e = Assert.Throws<CatalogException>(() => BuildFixture(store, output, overwrite: true));
                Assert.That(e!.Message, Does.StartWith($"{Path.GetFullPath(output)} could not be replaced by the new catalog within 1 s: "));
                Assert.That(e.Message, Does.Contain($"(pid {Environment.ProcessId})"), "the holder, this test, is named");
                Assert.That(e.Message, Does.EndWith("The new one was deleted; build again once nothing holds the catalog."));
            }
            Assert.That(Directory.EnumerateFiles(store, "*.building*"), Is.Empty, "no staging file is left behind");
            Assert.That(CatalogBuilder.ReadCatalogId(output), Is.EqualTo(first.CatalogId));
        }
        finally
        {
            CatalogBuilder.ReplaceBudget = budget;
            Directory.Delete(store, recursive: true);
        }
    }

    /// <summary>DATAREPO-83 a: a killed build leaves its staged catalog, and the next build removes it, because its
    /// owner record names a process that is no longer running. A pid now running another program counts as gone.</summary>
    [Test]
    public void ABuildRemovesWhatAKilledBuildStaged()
    {
        var store = FixtureStore();
        var output = Path.GetFullPath(Path.Combine(store, "catalog.duckdb"));
        try
        {
            BuildFixture(store, output);
            // No process has this id: Windows' ids are multiples of 4, and it is far above Linux's pid_max.
            const int exited = int.MaxValue - 2;
            var dead = StagedCatalogs.PathFor(output, "0000000000000001");
            var reused = StagedCatalogs.PathFor(output, "0000000000000002");
            File.WriteAllText(dead, "staged");
            File.WriteAllText(dead + ".wal", "wal");
            File.WriteAllText(dead + StagedCatalogs.OwnerSuffix, $"{exited} 638000000000000000\n");
            File.WriteAllText(reused, "staged");
            File.WriteAllText(reused + StagedCatalogs.OwnerSuffix, $"{Environment.ProcessId} 1\n");

            var rebuilt = BuildFixture(store, output, overwrite: true);
            Assert.Multiple(() =>
            {
                Assert.That(rebuilt.StagedRemoved, Is.EqualTo(new[] { new StagedCatalog(dead, 9), new StagedCatalog(reused, 6) }));
                Assert.That(rebuilt.StagedKept, Is.Empty);
                Assert.That(Directory.EnumerateFiles(store, "*.building*"), Is.Empty, "staged files, WALs and owner records");
            });
        }
        finally
        {
            Directory.Delete(store, recursive: true);
        }
    }

    /// <summary>DATAREPO-83 a: a running build's staged file is left alone and not reported, and a second build of the same
    /// catalog refuses instead of deleting the first one's file under it.</summary>
    [Test]
    public void ARunningBuildsStagedCatalogIsLeftAlone()
    {
        var store = FixtureStore();
        var output = Path.GetFullPath(Path.Combine(store, "catalog.duckdb"));
        try
        {
            var first = BuildFixture(store, output);
            var other = StagedCatalogs.PathFor(output, "0000000000000003");
            File.WriteAllText(other, "staged");
            StagedCatalogs.Claim(other);
            var rebuilt = BuildFixture(store, output, overwrite: true);
            Assert.That(rebuilt.StagedRemoved, Is.Empty);
            Assert.That(rebuilt.StagedKept, Is.Empty);
            Assert.That(File.Exists(other), "another catalog's build is running");

            var same = StagedCatalogs.PathFor(output, first.CatalogId);
            File.WriteAllText(same, "staged");
            StagedCatalogs.Claim(same);
            var e = Assert.Throws<CatalogException>(() => BuildFixture(store, output, overwrite: true));
            Assert.That(e!.Message, Does.StartWith($"another build of this catalog is running (pid {Environment.ProcessId}) and writing {same}."));
            Assert.That(File.ReadAllText(same), Is.EqualTo("staged"), "not deleted under the running build");
            Assert.That(CatalogBuilder.ReadCatalogId(output), Is.EqualTo(first.CatalogId));
        }
        finally
        {
            Directory.Delete(store, recursive: true);
        }
    }

    /// <summary>DATAREPO-83 a: a file staged by 1.3.2 or earlier has no owner record. On Windows it is removed when nothing
    /// holds it open and left alone while something does; elsewhere it is left in place and named.</summary>
    [Test]
    public void AStagedCatalogWithNoOwnerRecord()
    {
        var store = FixtureStore();
        var output = Path.GetFullPath(Path.Combine(store, "catalog.duckdb"));
        try
        {
            BuildFixture(store, output);
            var free = StagedCatalogs.PathFor(output, "0000000000000004");
            var held = StagedCatalogs.PathFor(output, "0000000000000005");
            File.WriteAllText(free, "staged");
            File.WriteAllText(held, "staged");
            using (new FileStream(held, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
            {
                var rebuilt = BuildFixture(store, output, overwrite: true);
                if (OperatingSystem.IsWindows())
                {
                    Assert.That(rebuilt.StagedRemoved, Is.EqualTo(new[] { new StagedCatalog(free, 6) }));
                    Assert.That(rebuilt.StagedKept, Is.Empty, "the held one is a running build's");
                    Assert.That(File.Exists(held));
                }
                else
                {
                    Assert.That(rebuilt.StagedRemoved, Is.Empty);
                    Assert.That(rebuilt.StagedKept, Is.EqualTo(new[] { new StagedCatalog(free, 6), new StagedCatalog(held, 6) }));
                }
            }
        }
        finally
        {
            Directory.Delete(store, recursive: true);
        }
    }

    /// <summary>aging 107: a DuckDB file that lost its tail. Its metadata sits in freed low blocks, as in a large build,
    /// so DuckDB opens it and answers until a query reaches the missing block, which is aging's symptom exactly.</summary>
    private static string CutShort(string dir, long cut)
    {
        var path = Path.Combine(dir, $"cut{cut}.duckdb");
        using (var con = CatalogBuilder.Open(path, readOnly: false))
            foreach (var sql in new[]
            {
                "CREATE TABLE early AS SELECT range AS i, md5(range::VARCHAR) AS s FROM range(1000000)", "CHECKPOINT",
                "CREATE TABLE late AS SELECT range AS i, md5(range::VARCHAR) AS s FROM range(1000000)", "CHECKPOINT",
                "DROP TABLE early", "CREATE TABLE small AS SELECT 1 AS i", "CHECKPOINT",
            })
                CatalogBuilder.Exec(con, sql);
        if (cut > 0)
            using (var f = new FileStream(path, FileMode.Open, FileAccess.ReadWrite))
                f.SetLength(f.Length - cut);
        return path;
    }

    /// <summary>aging 107: a whole file is exactly as long as its header says (the canary for DuckDB's layout), and one
    /// cut short is named before any query reaches the missing part, and refused by the MCP server.</summary>
    [Test]
    public void AFileShorterThanItsHeaderSaysIsNamed()
    {
        var dir = NewScratch("short");
        Directory.CreateDirectory(dir);
        try
        {
            var whole = CutShort(dir, 0);
            using (var con = CatalogBuilder.Open(whole, readOnly: true))
            {
                var (expected, actual) = CatalogFile.Lengths(con, whole);
                Assert.That(actual, Is.EqualTo(expected), "DuckDB 1.5's layout: 12288 + total_blocks * block_size");
                Assert.That(CatalogFile.Shortfall(con, whole), Is.Null);
            }

            var cut = CutShort(dir, 3 * 262144);
            using (var con = CatalogBuilder.Open(cut, readOnly: true))
            {
                Assert.That(CatalogBuilder.Query(con, "SELECT count(*) FROM small").Single()[0], Is.EqualTo(1L), "it opens and answers");
                // Windows words it "Reached the end of the file", aging's message; Linux and macOS word it otherwise.
                Assert.Throws<DuckDBException>(() => CatalogBuilder.Query(con, "SELECT max(s) FROM late"), "until a query reaches the tail");
                Assert.That(CatalogFile.Shortfall(con, cut), Does.Contain("786,432 short of the"));
            }
            var refused = Assert.Throws<CatalogException>(() => new PXReprise.Mcp.Sandbox(cut).Dispose());
            Assert.That(refused!.Message, Does.StartWith("refusing to serve a damaged catalog: "));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>DATAREPO-81 b: Windows' Restart Manager names the process holding a file, and nobody for a free one.</summary>
    [Test]
    public void TheHolderOfAFileIsNamed()
    {
        if (!OperatingSystem.IsWindows()) Assert.Ignore("the Restart Manager is Windows'");
        var dir = NewScratch("holders");
        Directory.CreateDirectory(dir);
        try
        {
            var held = Path.Combine(dir, "held");
            var free = Path.Combine(dir, "free");
            File.WriteAllText(held, "x");
            File.WriteAllText(free, "x");
            using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert.That(FileHolders.Of(held), Has.One.EndsWith($"(pid {Environment.ProcessId})"));
                Assert.That(FileHolders.Of(free), Is.Empty);
            }
            Assert.That(FileHolders.Of(held), Is.Empty, "let go");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>PXR-R14: a holder that lets go (antivirus reading the new file) is waited for, not reported.</summary>
    [Test]
    public void TheReplaceWaitsForAHolderThatLetsGo()
    {
        if (!OperatingSystem.IsWindows()) Assert.Ignore("only Windows refuses to replace a file another handle holds open");
        var dir = NewScratch("replace");
        Directory.CreateDirectory(dir);
        try
        {
            var source = Path.Combine(dir, "new");
            var destination = Path.Combine(dir, "old");
            File.WriteAllText(source, "new");
            File.WriteAllText(destination, "old");
            var held = new FileStream(destination, FileMode.Open, FileAccess.Read, FileShare.Read);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var release = Task.Delay(TimeSpan.FromSeconds(1)).ContinueWith(_ => held.Dispose());
            CatalogBuilder.ReplaceFile(source, destination, TimeSpan.FromSeconds(30));
            release.Wait();
            Assert.That(clock.Elapsed, Is.GreaterThan(TimeSpan.FromMilliseconds(900)), "it was refused while the file was held");
            Assert.That(File.ReadAllText(destination), Is.EqualTo("new"));
            Assert.That(File.Exists(source), Is.False);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>PXReprise PXR-R26: a folder is a bundle exactly when it holds <c>bundle.json</c>, which ingest writes last.
    /// A killed ingest, or an upload still sending its Parquet, leaves tables without one, and nothing sees them.</summary>
    [Test]
    public void AFolderWithTablesButNoBundleJsonIsNotABundle()
    {
        var store = FixtureStore();
        try
        {
            var manifest = FixtureManifest();
            var real = Path.Combine(store, "PXD999999", "aeb10630abbcaf72");
            var partial = Path.Combine(store, "PXD999999", "ffff000000000000");
            Directory.CreateDirectory(partial);
            foreach (var table in Directory.EnumerateFiles(real, "*.parquet"))
                File.Copy(table, Path.Combine(partial, Path.GetFileName(table)));
            Assert.That(CatalogBuilder.DiscoverBundles(store, "PXD999999").Select(b => b.BundleId), Is.EqualTo(new[] { "aeb10630abbcaf72" }));
            Assert.That(CatalogBuilder.SelectBundles(manifest, ["PXD999999"], store).Single().BundleId, Is.EqualTo("aeb10630abbcaf72"),
                "no 'two bundles' refusal: the partial folder is not one");
            var built = BuildFixture(store, Path.Combine(store, "catalog.duckdb"));
            Assert.That(built.Bundles.Select(b => b.BundleId), Is.EqualTo(new[] { "aeb10630abbcaf72" }));
        }
        finally
        {
            Directory.Delete(store, recursive: true);
        }
    }

    [Test]
    public void SelectionRefusesToGuess()
    {
        var store = FixtureStore();
        try
        {
            var manifest = FixtureManifest();
            var original = Path.Combine(store, "PXD999999", "aeb10630abbcaf72");
            CopyTree(original, Path.Combine(store, "PXD999999", "ffff000000000000"));
            var copy = Path.Combine(store, "PXD999999", "ffff000000000000", "bundle.json");
            File.WriteAllText(copy, File.ReadAllText(copy).Replace("aeb10630abbcaf72", "ffff000000000000"));
            File.SetLastWriteTimeUtc(copy, File.GetLastWriteTimeUtc(Path.Combine(original, "bundle.json")).AddSeconds(5));

            var e = Assert.Throws<CatalogException>(() => CatalogBuilder.SelectBundles(manifest, ["PXD999999"], store));
            Assert.That(e!.Message, Does.StartWith("PXD999999 has 2 bundles and nothing says which one this catalog is of:\n    aeb10630abbcaf72  written "));
            Assert.That(CatalogBuilder.SelectBundles(manifest, ["PXD999999"], store, latest: true).Single().BundleId, Is.EqualTo("ffff000000000000"),
                "same written_utc, so the newer manifest mtime decides");
            Assert.That(CatalogBuilder.SelectBundles(manifest, ["PXD999999"], store, new Dictionary<string, string> { ["PXD999999"] = "aeb" }).Single().BundleId,
                Is.EqualTo("aeb10630abbcaf72"));
            e = Assert.Throws<CatalogException>(() => CatalogBuilder.SelectBundles(manifest, ["PXD999999"], store, new Dictionary<string, string> { ["PXD999999"] = "0" }));
            Assert.That(e!.Message, Is.EqualTo("PXD999999: --bundle 0 matches 0 of the bundles on disk (aeb10630abbcaf72, ffff000000000000)"));
            e = Assert.Throws<CatalogException>(() => CatalogBuilder.SelectBundles(manifest, ["PXD999999"], store, latest: true, release: "r1"));
            Assert.That(e!.Message, Does.StartWith("--release r1 and --latest are mutually exclusive."));
            e = Assert.Throws<CatalogException>(() => CatalogBuilder.SelectBundles(manifest, ["PXD999999"], store, release: "r1"));
            Assert.That(e!.Message, Does.StartWith("--release r1 needs every dataset pinned, and PXD999999 is not."));

            var excluded = manifest.Datasets.Values.FirstOrDefault(d => !d.Ingestable);
            if (excluded is not null)
                Assert.Throws<DatasetExcludedException>(() => CatalogBuilder.SelectBundles(manifest, [excluded.Accession], store));

            e = Assert.Throws<CatalogException>(() => CatalogBuilder.SelectStudyBundles(store, new Dictionary<string, string> { ["aging"] = "x" }, ["aging"]));
            Assert.That(e!.Message, Does.StartWith("study layer aging is both pinned with --study and asked for with --study-latest."));
            Assert.That(CatalogBuilder.SelectStudyBundles(store), Is.Empty, "study bundles are opt-in");
            Assert.That(CatalogBuilder.AvailableStudyLayers(store).Keys, Is.EqualTo(new[] { "aging" }));
        }
        finally
        {
            Directory.Delete(store, recursive: true);
        }
    }

    [Test]
    public void AQueryCannotWriteAndTheLimitCapsIt()
    {
        var store = FixtureStore();
        var output = Path.Combine(store, "catalog.duckdb");
        try
        {
            BuildFixture(store, output);
            Assert.Throws<CatalogException>(() => CatalogBuilder.RunQuery(output, "DELETE FROM peptidoforms"));
            var (columns, rows) = CatalogBuilder.RunQuery(output, "SELECT dataset_id, n_psms_all, organisms FROM dataset_overview;", limit: 1);
            Assert.That(columns, Is.EqualTo(new[] { "dataset_id", "n_psms_all", "organisms" }));
            Assert.That(rows.Single(), Is.EqualTo(new object?[] { "PXD999999", 60L, new List<object?> { "NCBITaxon:9606" } }));
            Assert.That(CatalogBuilder.FormatRows(columns, rows, "tsv"), Is.EqualTo("dataset_id\tn_psms_all\torganisms\nPXD999999\t60\t['NCBITaxon:9606']"));
            Assert.That(CatalogBuilder.FormatRows(columns, rows, "json"), Is.EqualTo("{\"dataset_id\": \"PXD999999\", \"n_psms_all\": 60, \"organisms\": [\"NCBITaxon:9606\"]}"));
            Assert.That(CatalogBuilder.FormatRows(columns, rows), Is.EqualTo(
                "dataset_id  n_psms_all  organisms         \n"
                + "----------  ----------  ------------------\n"
                + "PXD999999   60          ['NCBITaxon:9606']"));
            Assert.Throws<CatalogException>(() => CatalogBuilder.RunQuery(Path.Combine(store, "missing.duckdb"), "SELECT 1"));
            var described = CatalogBuilder.DescribeCatalog(output);
            Assert.That(((List<Dictionary<string, object?>>)described["bundles"]!).Single()["reconciliation_ok"], Is.EqualTo(true));
            Assert.That(((List<Dictionary<string, object?>>)described["study_bundles"]!).Single()["layer"], Is.EqualTo("aging"));
        }
        finally
        {
            Directory.Delete(store, recursive: true);
        }
    }

    [Test]
    public void EveryDerivedTableAndViewIsDocumented()
    {
        var documented = CatalogBuilder.DerivedDocs.Keys.Order(StringComparer.Ordinal);
        var derived = CatalogBuilder.DerivedTables
            .Concat(CatalogBuilder.AcceptedViews.Select(kv => kv.Key))
            .Concat(CatalogBuilder.GrainViews.Select(kv => kv.Key))
            .Concat(CatalogBuilder.RunViewNames)
            .Concat(CatalogBuilder.StudyViewNames)
            .Concat(CatalogBuilder.OrthologyTables)
            .Concat(CatalogBuilder.GoReferenceTables)
            .Concat(CatalogBuilder.ReactomeTables)
            .Concat(CatalogBuilder.DifferentialTables)
            .Append(CatalogBuilder.ProteinNamesTable)
            .Order(StringComparer.Ordinal);
        Assert.That(documented, Is.EqualTo(derived));
        Assert.That(CatalogBuilder.DerivedColumnDocs["samples"]["organism_part_name"], Does.StartWith(
            "The NAME the SDRF gives for `organism_part`, as written (from characteristics[organism part] or factor value[organism part]), "));
    }

    // --- real data ---------------------------------------------------------------------------------------

    private const string AgingStore = "F:/aging_data/repo/store";
    private const string AgingManifest = "F:/aging_data/batch/manifest.yaml";

    /// <summary>Thirteen of aging's datasets (ten of them the ones the aging study layer delivers for), the
    /// latest study delivery and every logs artefact for their databases, built by C# and dumped exactly as
    /// <c>expected_real.json</c> was from the Python's catalog of the same bundles.</summary>
    [Test, Category("RealData")]
    public void ARealCatalogHoldsThePythonRows()
    {
        if (!Directory.Exists(AgingStore) || !File.Exists(AgingManifest)) Assert.Ignore($"{AgingStore} is not on this machine");
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(FixtureDir, "expected_real.json")));
        var expected = doc.RootElement;
        var about = expected.GetProperty("_about");
        // In the order the Python build was given them, which is the order of catalog_bundles and the checks.
        var order = about.GetProperty("bundles").EnumerateArray()
            .Select(p => (Accession: p[0].GetString()!, Id: p[1].GetString()!)).ToList();
        var pins = order.ToDictionary(p => p.Accession, p => p.Id);
        foreach (var (accession, id) in order)
            if (!Directory.Exists(Path.Combine(AgingStore, accession, id))) Assert.Ignore($"{accession} bundle {id} is no longer in the store");
        var studyId = about.GetProperty("study_bundle").GetString()!;
        if (!Directory.Exists(Path.Combine(AgingStore, "_study", "aging", studyId))) Assert.Ignore($"study bundle {studyId} is no longer in the store");

        var manifest = Manifest.Load(AgingManifest);
        var output = NewScratch("real") + ".duckdb";
        try
        {
            var bundles = CatalogBuilder.SelectBundles(manifest, order.Select(p => p.Accession).ToList(), AgingStore, pins);
            var study = CatalogBuilder.SelectStudyBundles(AgingStore, new Dictionary<string, string> { ["aging"] = studyId });
            var (artefacts, engineChecks) = CatalogBuilder.SelectArtefacts(AgingStore, bundles);
            Assert.That(artefacts.Select(a => a.ArtefactId).Order(StringComparer.Ordinal),
                Is.EqualTo(about.GetProperty("artefacts").EnumerateArray().Select(a => a.GetString()!)), "the artefacts on offer changed since the fixture");
            var notes = new Dictionary<string, object?>
            {
                ["manifest"] = manifest.Path,
                ["study"] = new Dictionary<string, object?> { ["aging"] = studyId },
            };
            var result = CatalogBuilder.BuildCatalog(bundles, output, false, manifest.Instance, notes, study, artefacts, engineChecks);
            Assert.That(result.FailedChecks, Is.Empty);
            AssertSameAsPython(Dump(output, about.GetProperty("full_limit").GetInt64()), expected, comparePlatform: true);
        }
        finally
        {
            foreach (var f in Directory.EnumerateFiles(Path.GetDirectoryName(output)!, Path.GetFileName(output) + "*")) File.Delete(f);
        }
    }
}
