using System.Text.Json;
using System.Text.Json.Nodes;
using DuckDB.NET.Data;
using PXReprise.Bundle;
using PXReprise.Catalog;
using PXReprise.Ingest;
using YamlDotNet.RepresentationModel;
using CatalogRunner = PXReprise.Catalog.Runner;

namespace PXReprise.Data.Tests;

/// <summary>D75's minor rule, built for G158 (a): a build serves bundles and engine artefacts of an older core schema whose
/// changes since are additions only (<see cref="SchemaContract.ServedOlder"/>), reading a column they lack as NULL and a
/// table they lack as none of their rows.</summary>
public class OlderSchemaTests
{
    private static string Releases => Path.Combine(DataPaths.Root, "schemas", "datarepo", "releases");

    private static SchemaDiff.Shape Frozen(string version) =>
        SchemaDiff.Read(File.ReadAllText(Path.Combine(Releases, version, "datarepo.yaml")));

    private static SchemaDiff.Shape Working => SchemaDiff.Read(File.ReadAllText(DataPaths.Schema));

    /// <summary>Every version a build serves beside its own is frozen, and every change from it to the working schema is
    /// an addition. Its tables and columns are also the ones <see cref="SchemaContract.ColumnsAt"/> and
    /// <see cref="SchemaContract.CoreTablesAt"/> give it, which is what the build reads its bundles with.</summary>
    [Test]
    public void EveryOlderSchemaABuildServesOnlyAddsToTheWorkingOne()
    {
        foreach (var version in SchemaContract.ServedOlder)
        {
            Assert.That(FrozenSchemaTests.Released, Does.Contain(version), $"{version} is served, so it is frozen first");
            Assert.That(System.Version.Parse(version), Is.LessThan(System.Version.Parse(Tables.SchemaVersion)), $"{version} is older");
            Assert.That(SchemaDiff.MajorChanges(Frozen(version), Working), Is.Empty, $"{version} -> {Tables.SchemaVersion}");
            Assert.That(SchemaDiff.HistoryProblems(Frozen(version), version), Is.Empty, $"{version}: the history");
        }
    }

    /// <summary>The history the build reads an older bundle with gives every frozen version since Python 0.32.0's 0.0.13
    /// exactly its tables, its columns in its order, and which of them were required. That holds whether or not the version
    /// is served.</summary>
    [TestCase("0.0.13")]
    [TestCase("0.0.14")]
    [TestCase("0.0.15")]
    [TestCase("0.0.16")]
    public void TheHistoryGivesAFrozenVersionItsTablesAndColumns(string version) =>
        Assert.That(SchemaDiff.HistoryProblems(Frozen(version), version), Is.Empty);

    /// <summary>The diff finds 0.0.17's major changes from 0.0.16, so 0.0.16 can never be listed. 0.0.17 removed psms'
    /// two reserved matched-ion columns (D56).</summary>
    [Test]
    public void TheDiffFindsTheMajorChangesOfARealVersion()
    {
        var major = SchemaDiff.MajorChanges(Frozen("0.0.16"), Working);
        Assert.That(major, Does.Contain("psms.matched_ion_series removed or renamed"));
        Assert.That(major, Does.Contain("psms.matched_ion_count removed or renamed"));
    }

    private static string Base => BaseText.ReplaceLineEndings("\n");

    private const string BaseText = """
        version: 0.0.1
        default_range: string
        enums:
          Kind:
            permissible_values:
              a: {description: first}
              b:
        classes:
          Bundle:
            attributes:
              things: {range: Thing, multivalued: true}
          Thing:
            attributes:
              thing_id: {identifier: true}
              kind: {range: Kind}
              count: {range: integer}
              tags: {multivalued: true}
              name: {required: true}
              note: {description: "optional"}
        """;

    /// <summary>Each change D75 calls major is found, and each it calls minor is not.</summary>
    [TestCase("count: {range: integer}", "count: {range: float}", "things.count: range integer -> float")]
    [TestCase("tags: {multivalued: true}", "tags: {}", "things.tags: multivalued True -> False")]
    [TestCase("note: {description: \"optional\"}", "note: {required: true}", "things.note made required")]
    [TestCase("note: {description: \"optional\"}", "remark: {description: \"optional\"}", "things.note removed or renamed")]
    [TestCase("things: {range: Thing, multivalued: true}", "items: {range: Thing, multivalued: true}", "table things removed or renamed")]
    [TestCase("      b:\n", "", "Kind.b removed or renamed")]
    [TestCase("  Kind:", "  Sort:", "enum Kind removed or renamed")]
    [TestCase("note: {description: \"optional\"}", "note: {description: \"optional\"}\n      added: {required: true}", "things.added added as required")]
    public void TheDiffFindsEachMajorChange(string from, string to, string expected)
    {
        var newer = Base.Replace(from, to);
        Assert.That(newer, Is.Not.EqualTo(Base), "the case changes the schema");
        Assert.That(SchemaDiff.MajorChanges(SchemaDiff.Read(Base), SchemaDiff.Read(newer)), Is.EqualTo(new[] { expected }));
    }

    [TestCase("note: {description: \"optional\"}", "note: {description: \"optional\"}\n      added: {range: integer}")]
    [TestCase("      b:\n", "      b:\n      c: {description: new}\n")]
    [TestCase("things: {range: Thing, multivalued: true}", "things: {range: Thing, multivalued: true}\n      others: {range: Other, multivalued: true}\n  Other:\n    attributes:\n      other_id: {identifier: true}\n      size: {required: true}")]
    [TestCase("name: {required: true}", "name: {}")]
    public void TheDiffFindsNoMajorChangeInAnAddition(string from, string to)
    {
        var newer = Base.Replace(from, to);
        Assert.That(newer, Is.Not.EqualTo(Base), "the case changes the schema");
        Assert.That(SchemaDiff.MajorChanges(SchemaDiff.Read(Base), SchemaDiff.Read(newer)), Is.Empty);
    }

    [Test]
    public void AVersionIsServedOnlyWhenItIsInForceOrListed()
    {
        Assert.That(SchemaContract.Serves(Tables.SchemaVersion), Is.True);
        Assert.That(SchemaContract.Serves("0.0.18"), Is.True, "0.0.19 only adds to 0.0.18, so its bundles are served");
        Assert.That(SchemaContract.Serves("0.0.17"), Is.True, "0.0.18 only adds to 0.0.17, so its bundles are served");
        Assert.That(SchemaContract.Serves("0.0.16"), Is.False);
        Assert.That(SchemaContract.ServedText, Is.EqualTo($"{Tables.SchemaVersion}, 0.0.18, 0.0.17"));
        using (SchemaContract.ServingOlder("0.0.16"))
        {
            Assert.That(SchemaContract.Serves("0.0.16"), Is.True);
            Assert.That(SchemaContract.Serves("0.0.15"), Is.False);
            Assert.That(SchemaContract.ServedText, Is.EqualTo($"{Tables.SchemaVersion}, 0.0.16"));
            using (SchemaContract.Python0320())
            {
                Assert.That(SchemaContract.Serves("0.0.16"), Is.False, "a Python 0.32.0 parity build serves 0.0.13 alone");
                Assert.That(SchemaContract.Serves(SchemaContract.Python0320SchemaVersion), Is.True);
                Assert.That(SchemaContract.ServedText, Is.EqualTo(SchemaContract.Python0320SchemaVersion));
            }
        }
        Assert.That(SchemaContract.Serves("0.0.16"), Is.False, "the scope ends");
    }

    // ---------------------------------------------------------------- the build, on a bundle made to look older

    private string _root = "";
    private string Store => Path.Combine(_root, "store");
    private string ManifestPath => Path.Combine(_root, "data", "manifest.yaml");

    [SetUp]
    public void MakeScratch()
    {
        _root = Path.Combine(Path.GetTempPath(), "datarepo-older-" + Guid.NewGuid().ToString("N")[..8]);
    }

    [TearDown]
    public void RemoveScratch()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private BundleRef IngestFixture()
    {
        var from = DataPaths.Instance;
        var to = Path.Combine(_root, "data");
        foreach (var dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)));
        Ingester.Ingest(ManifestPath, "PXD999999", Store, rules: IngestRules.Current);
        return CatalogBuilder.SelectBundles(Manifest.Load(ManifestPath), ["PXD999999"], Store).Single();
    }

    /// <summary>A copy of <paramref name="bundle"/> as schema <paramref name="version"/> would have written it: without the
    /// columns and tables added since (by <see cref="SchemaContract.ColumnsAt"/>), and recording that version. Nothing else
    /// changes, the bundle id included.</summary>
    private BundleRef AsVersion(BundleRef bundle, string version)
    {
        var dir = Path.Combine(_root, "older", bundle.BundleId);
        Directory.CreateDirectory(dir);
        foreach (var file in Directory.EnumerateFiles(bundle.Path))
            File.Copy(file, Path.Combine(dir, Path.GetFileName(file)));
        var json = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, BundleWriter.ManifestName)))!.AsObject();
        var kept = SchemaContract.CoreTablesAt(version).Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        using var con = new DuckDBConnection("DataSource=:memory:");
        con.Open();
        foreach (var spec in Tables.Core)
        {
            var path = Path.Combine(dir, spec.Name + ".parquet");
            if (!File.Exists(path)) continue;
            if (!kept.Contains(spec.Name))
            {
                File.Delete(path);
                json["tables"]!.AsObject().Remove(spec.Name);
                json[BundleVerifier.TableHashesKey]?.AsObject().Remove(spec.Name);
                continue;
            }
            var had = SchemaContract.ColumnsAt(spec, version).Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
            var added = spec.Columns.Where(c => !had.Contains(c.Name)).Select(c => $"\"{c.Name}\"").ToList();
            if (added.Count == 0) continue;
            var copy = path + ".tmp";
            using (var cmd = con.CreateCommand())
            {
                cmd.CommandText = $"COPY (SELECT * EXCLUDE ({string.Join(", ", added)}) FROM read_parquet('{path.Replace('\\', '/')}')) "
                    + $"TO '{copy.Replace('\\', '/')}' (FORMAT parquet)";
                cmd.ExecuteNonQuery();
            }
            File.Move(copy, path, overwrite: true);
        }
        json["schema_version"] = version;
        File.WriteAllText(Path.Combine(dir, BundleWriter.ManifestName), json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return BundleRef.Load(dir);
    }

    private static CatalogResult Build(BundleRef bundle, string output) =>
        CatalogBuilder.BuildCatalog([bundle], output, manifest: null);

    private static List<object?[]> Rows(string catalog, string sql, string? attach = null)
    {
        using var con = new DuckDBConnection($"DataSource={catalog};ACCESS_MODE=READ_ONLY");
        con.Open();
        if (attach is not null)
            using (var at = con.CreateCommand())
            {
                at.CommandText = $"ATTACH '{attach.Replace('\\', '/')}' AS baseline (READ_ONLY)";
                at.ExecuteNonQuery();
            }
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

    /// <summary>A bundle of an older schema is refused unless the build serves that version. Served, every core table holds
    /// what a current bundle gives it, with each column added since NULL and each table added since empty. The columns stay
    /// in this schema's order, the bundle keeps its own version in <c>catalog_bundles</c>, and a passing check names it.</summary>
    /// <remarks>The scope serves 0.0.16, which 0.0.17's removals make major. So no build would list it: this tests the
    /// build's path, and <see cref="EveryOlderSchemaABuildServesOnlyAddsToTheWorkingOne"/> tests the list.</remarks>
    [TestCase(false)]
    [TestCase(true)]
    public void AnOlderBundleIsServedWithWhatItLacksNull(bool folder)
    {
        var current = IngestFixture();
        var older = AsVersion(current, "0.0.16");
        Assert.That(older.SchemaVersion, Is.EqualTo("0.0.16"));
        Assert.That(older.BundleId, Is.EqualTo(current.BundleId));

        var refused = Assert.Throws<CatalogException>(() => Build(older, Path.Combine(_root, "refused.duckdb")))!;
        Assert.That(refused.Message, Is.EqualTo(
            $"PXD999999 bundle {older.BundleId} was written against schema 0.0.16, and this build serves schema "
            + $"{SchemaContract.ServedText}. Re-ingest it, or build with the ingester that wrote it."));

        string Out(string name) => folder ? Path.Combine(_root, name) : Path.Combine(_root, name + ".duckdb");
        var baseline = Build(current, Out("current"));
        CatalogResult served;
        using (SchemaContract.ServingOlder("0.0.16"))
            served = Build(older, Out("older"));
        var a = baseline.Path;
        var b = served.Path;

        var compared = 0;
        foreach (var spec in SchemaContract.CoreTablesAt("0.0.16"))
        {
            var columns = Rows(b, $"SELECT column_name FROM information_schema.columns WHERE table_name = '{spec.Name}' ORDER BY ordinal_position")
                .Select(r => (string)r[0]!).ToList();
            var expected = Rows(a, $"SELECT column_name FROM information_schema.columns WHERE table_name = '{spec.Name}' ORDER BY ordinal_position")
                .Select(r => (string)r[0]!).ToList();
            Assert.That(columns, Is.EqualTo(expected), $"{spec.Name}: the columns, in this schema's order");
            if (columns.Count == 0) continue;  // filled from engine artefacts or derived, not from bundles
            var had = SchemaContract.ColumnsAt(spec, "0.0.16").Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
            var added = spec.Columns.Where(c => !had.Contains(c.Name)).Select(c => c.Name).ToList();
            foreach (var column in added)
                Assert.That(Rows(b, $"SELECT count(*) FROM \"{spec.Name}\" WHERE \"{column}\" IS NOT NULL")[0][0], Is.EqualTo(0L),
                    $"{spec.Name}.{column} was added after 0.0.16, so it reads NULL");
            var kept = string.Join(", ", columns.Where(c => !added.Contains(c)).Select(c => $"\"{c}\""));
            var differ = Rows(b,
                $"SELECT (SELECT count(*) FROM (SELECT {kept} FROM \"{spec.Name}\" EXCEPT ALL SELECT {kept} FROM baseline.\"{spec.Name}\")) "
                + $"+ (SELECT count(*) FROM (SELECT {kept} FROM baseline.\"{spec.Name}\" EXCEPT ALL SELECT {kept} FROM \"{spec.Name}\"))", attach: a);
            Assert.That(differ[0][0], Is.EqualTo(0L), $"{spec.Name}: every other value is the current bundle's");
            if (current.RowCounts.ContainsKey(spec.Name)) compared++;
        }
        Assert.That(compared, Is.GreaterThan(10), "the fixture fills most tables");
        Assert.That(current.RowCounts.Keys.Except(SchemaContract.CoreTablesAt("0.0.16").Select(t => t.Name)), Is.Not.Empty,
            "the fixture fills a table added after 0.0.16");
        foreach (var table in current.RowCounts.Keys.Except(SchemaContract.CoreTablesAt("0.0.16").Select(t => t.Name)))
            Assert.That(Rows(b, $"SELECT count(*) FROM \"{table}\"")[0][0], Is.EqualTo(0L), $"{table} was added after 0.0.16");

        Assert.That(Rows(b, "SELECT schema_version FROM catalog_bundles")[0][0], Is.EqualTo("0.0.16"));
        var check = Rows(b, "SELECT name, ok, observed, expected, detail FROM catalog_checks WHERE kind = 'schema'").Single();
        Assert.That(check[0], Is.EqualTo($"schema {Tables.SchemaVersion} (bundles and engine artefacts of an older schema served)"));
        Assert.That(check[1], Is.EqualTo(true));
        Assert.That(check[2], Is.EqualTo(1L));
        Assert.That(check[4], Is.EqualTo("a column added since their schema reads NULL in their rows, and a table added since holds "
            + $"none of them: PXD999999 {older.BundleId} (schema 0.0.16)"));
        Assert.That(Rows(a, "SELECT count(*) FROM catalog_checks WHERE kind = 'schema'")[0][0], Is.EqualTo(0L),
            "a catalog of current bundles has no such row");
    }

    // ---------------------------------------------------------------- engine artefacts

    private static ArtefactRef Artefact(string id, string engine, string version, string inputs, params string[] tables) =>
        new($"/store/_engine/{engine}/{id}", new Dictionary<string, object?>
        {
            ["engine"] = engine,
            ["artefact_id"] = id,
            ["schema_version"] = version,
            ["inputs"] = new Dictionary<string, object?> { ["search_database"] = inputs },
            ["tables"] = tables.ToDictionary(t => t, _ => (object?)1L),
        });

    /// <summary>An artefact of an older schema is served when the build serves that schema and every core table it wrote is
    /// unchanged since. A re-run of its engine on the same inputs under a newer served schema replaces it. Of two of one
    /// schema, definition and set of inputs (a release moved mzLib), the newest is served.</summary>
    [Test]
    public void AnOlderArtefactIsServedWhenItsTablesAreUnchangedAndNotReRun()
    {
        var now = Tables.SchemaVersion;
        var current = Artefact("a1", "differential.register", now, "x", "differential_samples");
        var olderSame = Artefact("a2", "differential.register", "0.0.16", "x", "differential_samples");
        var olderOther = Artefact("a3", "differential.register", "0.0.16", "y", "differential_samples");
        var olderGenes = Artefact("a4", "logs.resolve_genes", "0.0.16", "z", "gene_resolutions");
        var unknown = Artefact("a5", "logs.resolve_genes", "?", "w", "gene_resolutions");
        var twinA = Artefact("a6", "go.annotate_databases", now, "v");
        var twinB = Artefact("a7", "go.annotate_databases", now, "v");
        // The same engine, inputs and definition written again by a release on another mzLib, and one under another definition.
        static ArtefactRef Written(ArtefactRef a, string utc, string definition) =>
            a with { Record = new Dictionary<string, object?>(a.Record) { ["written_utc"] = utc, ["definition_id"] = definition } };
        twinA = Written(twinA, "2026-12-23T00:00:00Z", "v2");
        twinB = Written(twinB, "2026-11-01T00:00:00Z", "v2");
        var otherDefinition = Written(Artefact("a8", "go.annotate_databases", now, "v"), "2026-10-01T00:00:00Z", "v1");
        ArtefactRef[] all = [current, olderSame, olderOther, olderGenes, unknown, twinA, twinB, otherDefinition];

        static string[] Ids(IEnumerable<ArtefactRef> list) => list.Select(a => a.ArtefactId).ToArray();
        var (served, skipped) = CatalogRunner.ServedArtefacts(all);
        Assert.That(Ids(served), Is.EqualTo(new[] { "a1", "a6", "a8" }),
            "only the schema in force; a6 was written after a7; a8 is of another definition, so the caller still refuses it beside a6");
        Assert.That(Ids(skipped), Is.EqualTo(new[] { "a2", "a3", "a4", "a5" }));

        using (SchemaContract.ServingOlder("0.0.16"))
        {
            (served, skipped) = CatalogRunner.ServedArtefacts(all);
            Assert.That(Ids(served), Is.EqualTo(new[] { "a1", "a3", "a6", "a8" }));
            Assert.That(Ids(skipped), Is.EqualTo(new[] { "a2", "a4", "a5" }),
                "a2 was re-run as a1; gene_resolutions gained a column in 0.0.17; '?' is no version");
            Assert.That(CatalogRunner.Serves(olderSame), Is.True, "served, until a re-run replaces it");
            Assert.That(CatalogRunner.Serves(olderGenes), Is.False);
        }
    }

    /// <summary>The build refuses an artefact it does not serve, and says why when the schema is served and a table is
    /// not.</summary>
    [Test]
    public void TheBuildRefusesAnArtefactItDoesNotServe()
    {
        var bundle = IngestFixture();
        var genes = Artefact("a4", "logs.resolve_genes", "0.0.16", "z", "gene_resolutions");
        var message = Assert.Throws<CatalogException>(() => CatalogBuilder.BuildCatalog([bundle], Path.Combine(_root, "c.duckdb"), artefacts: [genes]))!.Message;
        Assert.That(message, Is.EqualTo($"engine artefact a4 (logs.resolve_genes) was written against schema 0.0.16, and this build serves {SchemaContract.ServedText}. Re-run it."));
        using (SchemaContract.ServingOlder("0.0.16"))
        {
            message = Assert.Throws<CatalogException>(() => CatalogBuilder.BuildCatalog([bundle], Path.Combine(_root, "c.duckdb"), artefacts: [genes]))!.Message;
            Assert.That(message, Is.EqualTo($"engine artefact a4 (logs.resolve_genes) was written against schema 0.0.16, and this build serves "
                + $"{Tables.SchemaVersion}, 0.0.16, but a table it wrote has changed since. Re-run it."));
        }
    }
}

/// <summary>The core schema's tables, columns and enums as its YAML states them, and the changes D75 calls major.</summary>
/// <remarks>Read as <c>PXReprise.SchemaGen</c> reads it: the tables are the <c>Bundle</c> class's attributes, each a class
/// whose attributes are its columns, and a column is required when it is <c>required</c> or an <c>identifier</c>.</remarks>
internal static class SchemaDiff
{
    internal sealed record Column(string Range, bool Multivalued, bool Required);

    internal sealed record Shape(
        IReadOnlyDictionary<string, IReadOnlyList<(string Name, Column Column)>> Tables,
        IReadOnlyDictionary<string, IReadOnlySet<string>> Enums);

    internal static Shape Read(string yamlText)
    {
        var yaml = new YamlStream();
        yaml.Load(new StringReader(yamlText));
        var root = (YamlMappingNode)yaml.Documents[0].RootNode;
        var defaultRange = Scalar(root, "default_range") ?? "string";
        var classes = Map(root, "classes").ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        var tables = new Dictionary<string, IReadOnlyList<(string, Column)>>(StringComparer.Ordinal);
        foreach (var (table, slot) in Map(classes["Bundle"], "attributes"))
            tables[table] = Map(classes[Scalar(slot, "range")!], "attributes")
                .Select(kv => (kv.Key, new Column(Scalar(kv.Value, "range") ?? defaultRange, Flag(kv.Value, "multivalued"),
                    Flag(kv.Value, "required") || Flag(kv.Value, "identifier"))))
                .ToList();
        var enums = Map(root, "enums").ToDictionary(kv => kv.Key,
            kv => (IReadOnlySet<string>)Map(kv.Value, "permissible_values").Select(v => v.Key).ToHashSet(StringComparer.Ordinal),
            StringComparer.Ordinal);
        return new Shape(tables, enums);
    }

    /// <summary>Every change from <paramref name="older"/> to <paramref name="newer"/> that is not an addition: a table,
    /// column, enum or value removed or renamed; a column's range or multiplicity changed; a column made required; a required
    /// column added to an existing table. A change in what a value means cannot be seen here.</summary>
    internal static List<string> MajorChanges(Shape older, Shape newer)
    {
        var major = new List<string>();
        foreach (var (table, columns) in older.Tables)
        {
            if (!newer.Tables.TryGetValue(table, out var now))
            {
                major.Add($"table {table} removed or renamed");
                continue;
            }
            var then = columns.ToDictionary(c => c.Name, c => c.Column, StringComparer.Ordinal);
            var byName = now.ToDictionary(c => c.Name, c => c.Column, StringComparer.Ordinal);
            foreach (var (name, was) in columns)
            {
                if (!byName.TryGetValue(name, out var @is))
                {
                    major.Add($"{table}.{name} removed or renamed");
                    continue;
                }
                if (was.Range != @is.Range) major.Add($"{table}.{name}: range {was.Range} -> {@is.Range}");
                if (was.Multivalued != @is.Multivalued) major.Add($"{table}.{name}: multivalued {was.Multivalued} -> {@is.Multivalued}");
                if (!was.Required && @is.Required) major.Add($"{table}.{name} made required");
            }
            foreach (var (name, @is) in now)
                if (!then.ContainsKey(name) && @is.Required) major.Add($"{table}.{name} added as required");
        }
        foreach (var (name, values) in older.Enums)
        {
            if (!newer.Enums.TryGetValue(name, out var now))
            {
                major.Add($"enum {name} removed or renamed");
                continue;
            }
            major.AddRange(values.Where(v => !now.Contains(v)).Order(StringComparer.Ordinal).Select(v => $"{name}.{v} removed or renamed"));
        }
        return major;
    }

    /// <summary>Every way <see cref="SchemaContract.CoreTablesAt"/> and <see cref="SchemaContract.ColumnsAt"/> differ from the
    /// frozen schema of <paramref name="version"/>: its tables, its columns in order, and which may be NULL.</summary>
    internal static List<string> HistoryProblems(Shape frozen, string version)
    {
        var problems = new List<string>();
        var tables = SchemaContract.CoreTablesAt(version).ToDictionary(t => t.Name, StringComparer.Ordinal);
        foreach (var name in frozen.Tables.Keys.Except(tables.Keys)) problems.Add($"{version} has table {name}, and the history does not");
        foreach (var name in tables.Keys.Except(frozen.Tables.Keys)) problems.Add($"the history gives {version} table {name}, which it lacks");
        foreach (var (name, columns) in frozen.Tables)
        {
            if (!tables.TryGetValue(name, out var spec)) continue;
            var history = SchemaContract.ColumnsAt(spec, version).Select(c => (c.Name, Required: !c.Nullable)).ToList();
            var stated = columns.Select(c => (c.Name, c.Column.Required)).ToList();
            if (!history.SequenceEqual(stated))
                problems.Add($"{name}: the history gives ({string.Join(", ", history.Select(Text))}), and {version} has ({string.Join(", ", stated.Select(Text))})");
        }
        return problems;

        static string Text((string Name, bool Required) c) => c.Required ? c.Name + " required" : c.Name;
    }

    private static IEnumerable<KeyValuePair<string, YamlNode>> Map(YamlNode node, string key) =>
        node is YamlMappingNode m && m.Children.TryGetValue(new YamlScalarNode(key), out var child) && child is YamlMappingNode map
            ? map.Children.Select(kv => new KeyValuePair<string, YamlNode>(((YamlScalarNode)kv.Key).Value!, kv.Value))
            : [];

    private static string? Scalar(YamlNode node, string key) =>
        node is YamlMappingNode m && m.Children.TryGetValue(new YamlScalarNode(key), out var child) && child is YamlScalarNode s ? s.Value : null;

    private static bool Flag(YamlNode node, string key) => Scalar(node, key) is { } v && v.Equals("true", StringComparison.OrdinalIgnoreCase);
}
