using System.Text;
using System.Text.Json.Nodes;
using NUnit.Framework;
using PXReprise.Bundle;
using PXReprise.Catalog;
using PXReprise.DataCli;
using PXReprise.Ingest;
using PXReprise.Runner;

namespace PXReprise.Data.Tests;

/// <summary><c>differential.register</c> and the differential layer of a catalog (our 145, PXR-R85).</summary>
/// <remarks>
/// <para>The bundle is the fixture deposit PXD999999, ingested into a scratch store. The stage is cut from aging's real
/// PXD036557 and PXD003111 stage folders (<c>Fixtures/differential-stage/PROVENANCE.md</c>): mzLib's own rows, with the
/// input sha256s left as placeholders that <see cref="Stage"/> fills from the fixture bundle's sources, so the stage is bound
/// to it as a real stage is bound to its search.</para>
/// </remarks>
public class DifferentialEngineTests
{
    private static readonly Dictionary<string, object?> StandInInstall = new()
    {
        ["distribution"] = "datarepo", ["version"] = "test", ["source"] = "test-stand-in", ["commit"] = "0",
    };

    private static string FixtureDir => Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "differential-stage");

    private string _root = "";
    private string Store => Path.Combine(_root, "store");
    private string ManifestPath => Path.Combine(_root, "data", "manifest.yaml");
    private string SearchDir => Path.Combine(_root, "data", "work_root", "run_test", "PXD999999", "04_search");

    [SetUp]
    public void MakeScratch() => Directory.CreateDirectory(_root = Path.Combine(Path.GetTempPath(), "datarepo-differential-" + Guid.NewGuid().ToString("N")));

    [TearDown]
    public void RemoveScratch()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)));
    }

    /// <summary>The fixture deposit ingested into the scratch store, after <paramref name="before"/> changes its search.</summary>
    private BundleRef Ingest(Action? before = null)
    {
        CopyTree(DataPaths.Instance, Path.Combine(_root, "data"));
        before?.Invoke();
        return BundleRef.Load(Ingester.Ingest(ManifestPath, "PXD999999", Store, rules: IngestRules.Current).BundlePath);
    }

    private static string ShaOf(BundleRef bundle, string role) =>
        ((IEnumerable<object?>)bundle.Manifest["sources"]!).Cast<IReadOnlyDictionary<string, object?>>()
            .Single(s => (string)s["role"]! == role)["sha256"] as string ?? throw new InvalidOperationException(role);

    /// <summary>A scratch copy of a fixture stage, its sha256 placeholders filled from the bundle's sources, after
    /// <paramref name="edit"/> changes it (paths relative to the stage).</summary>
    private string Stage(BundleRef bundle, string which = "lfq", Action<string>? edit = null)
    {
        var stage = Path.Combine(_root, "stage-" + Guid.NewGuid().ToString("N")[..8], "06_differential");
        CopyTree(Path.Combine(FixtureDir, which), stage);
        foreach (var file in Directory.EnumerateFiles(stage, "*.json", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file, Encoding.UTF8);
            foreach (var role in new[] { "provenance:04_search", "peptide_quant", "protein_group_quant" })
                text = text.Replace("{{sha:" + role + "}}", ShaOf(bundle, role), StringComparison.Ordinal);
            File.WriteAllText(file, text, new UTF8Encoding(false));
        }
        edit?.Invoke(stage);
        return stage;
    }

    private RunResult Register(BundleRef bundle, string stage, bool replace = false) =>
        DifferentialEngine.Run(Store, [bundle], new Dictionary<string, string> { ["stage"] = stage }, StandInInstall, replace);

    /// <summary>Makes a registered artefact one an older schema wrote: its own version, and so an id of its own (the id hashes the
    /// schema version).</summary>
    private static string AsOfSchema(ArtefactRef artefact, string version)
    {
        var id = new string(artefact.ArtefactId.Reverse().ToArray());
        var dir = Path.Combine(Path.GetDirectoryName(artefact.Path)!, id);
        Directory.Move(artefact.Path, dir);
        EditJson(Path.Combine(dir, PXReprise.Catalog.Runner.RunRecord), r =>
        {
            r["schema_version"] = version;
            r["artefact_id"] = id;
        });
        return id;
    }

    /// <summary>Registers into a store of its own, for a test that registers more than one stage of the bundle (a store
    /// takes one per bundle).</summary>
    private RunResult RegisterElsewhere(BundleRef bundle, string stage) =>
        DifferentialEngine.Run(Path.Combine(_root, "store-" + Guid.NewGuid().ToString("N")[..8]), [bundle],
            new Dictionary<string, string> { ["stage"] = stage }, StandInInstall);

    private static void EditJson(string path, Action<JsonNode> edit)
    {
        var node = JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8))!;
        edit(node);
        File.WriteAllText(path, node.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
    }

    private static string Metadata(string stage) => Path.Combine(stage, "mbr_kept", DifferentialEngine.MetadataFile);

    private static string Results(string stage) => Path.Combine(stage, "mbr_kept", DifferentialEngine.ResultsFile);

    // --- registration ----------------------------------------------------------------------------------------

    [Test]
    public void AStageBoundToItsBundleIsRegisteredWithEveryRowAndFile()
    {
        var bundle = Ingest();
        var stage = Stage(bundle);
        var artefact = Register(bundle, stage).Written.Single();
        Assert.That(artefact.Inputs["bundle"], Is.EqualTo(bundle.BundleId));
        Assert.That(artefact.RowCounts, Is.EquivalentTo(new Dictionary<string, long>
        {
            ["differential_stages"] = 1, ["differential_analyses"] = 1, ["differential_results"] = 12, ["differential_decisions"] = 6,
            ["differential_exclusions"] = 0, ["differential_findings"] = 0, ["differential_files"] = 8,
        }));

        var results = ArrowTables.ReadParquet(artefact.TablePath("differential_results")!).Rows;
        var fitted = results.First(r => (string?)r["status"] == "fitted");
        Assert.That(fitted["log2_effect"], Is.TypeOf<double>());
        Assert.That(fitted["family_size"], Is.TypeOf<long>());
        Assert.That(fitted["robust"], Is.TypeOf<bool>());
        Assert.That(fitted["covariate"], Is.Null, "a blank cell is NULL");
        var absent = results.First(r => (string?)r["status"] == "absent_in_denominator");
        Assert.That((absent["log2_effect"], absent["p_value"]), Is.EqualTo(((object?)null, (object?)null)), "an absent side has no number");
        Assert.That((string?)absent["status_detail"], Does.StartWith("samples with a value:"), "and says why");

        var analysis = ArrowTables.ReadParquet(artefact.TablePath("differential_analyses")!).Rows.Single();
        Assert.That(analysis["name"], Is.EqualTo("mbr_kept"));
        Assert.That((IEnumerable<object?>)analysis["bound_roles"]!, Is.EqualTo(new[] { "peptide_quant", "protein_group_quant" }));
        Assert.That(analysis["observation_table_sha256"], Is.Not.Null, "recorded, not bound (option A)");
        Assert.That((string)analysis["settings_json"]!, Does.Contain("\"method\": \"moderated\""), "the metadata's settings, verbatim");

        var stageRow = ArrowTables.ReadParquet(artefact.TablePath("differential_stages")!).Rows.Single();
        Assert.That((stageRow["analysed"], stageRow["n_analyses"], stageRow["quant_style"], stageRow["identification_filter"]),
            Is.EqualTo(((object?)true, (object?)1L, (object?)"lfq", (object?)"pep q-value")));

        // Every file of the stage is kept, byte for byte, at its path in the stage.
        var files = ArrowTables.ReadParquet(artefact.TablePath("differential_files")!).Rows;
        Assert.That(files.Select(f => $"{f["path"]}:{f["role"]}"), Is.EqualTo(new[]
        {
            "mbr_kept/DifferentialAssumptions.md:assumptions", "mbr_kept/DifferentialDecisions.tsv:decisions",
            "mbr_kept/DifferentialResults.metadata.json:metadata", "mbr_kept/DifferentialResults.tsv:results",
            "mbr_kept/StatisticalReport.md:report", "mbr_kept/figures/figure_07_global_shift.svg:figure",
            "mbr_kept/figures/figure_07_global_shift.tsv:figure_table", "provenance.json:provenance",
        }));
        foreach (var f in files)
        {
            var kept = Path.Combine(artefact.Path, DifferentialEngine.FilesDir, (string)f["path"]!);
            Assert.That(BundleWriter.Sha256File(kept), Is.EqualTo(f["sha256"]), (string)f["path"]!);
            Assert.That(BundleWriter.Sha256File(kept), Is.EqualTo(BundleWriter.Sha256File(Path.Combine(stage, (string)f["path"]!))));
        }

        var again = Register(bundle, stage);
        Assert.That((again.Written.Count, again.AlreadyDone.Single().ArtefactId), Is.EqualTo((0, artefact.ArtefactId)), "the same folder is already done");
    }

    [Test]
    public void AStageThatAnalysedNothingIsRegisteredWithItsFinding()
    {
        var bundle = Ingest();
        var artefact = Register(bundle, Stage(bundle, "one_condition")).Written.Single();
        Assert.That((artefact.RowCounts["differential_stages"], artefact.RowCounts["differential_results"], artefact.RowCounts["differential_findings"]),
            Is.EqualTo((1L, 0L, 1L)));
        var row = ArrowTables.ReadParquet(artefact.TablePath("differential_stages")!).Rows.Single();
        Assert.That((row["analysed"], row["quant_style"]), Is.EqualTo(((object?)false, (object?)"tmt")));
        Assert.That((IEnumerable<object?>)row["finding_kinds"]!, Is.EqualTo(new[] { "one_condition" }));
        var finding = ArrowTables.ReadParquet(artefact.TablePath("differential_findings")!).Rows.Single();
        Assert.That((string)finding["detail"]!, Does.Contain("there is nothing to compare"));
    }

    [Test]
    public void AStageThatDidNotReadTheBundlesSearchIsRefused()
    {
        var bundle = Ingest();
        var stage = Stage(bundle, edit: s => EditJson(Path.Combine(s, DifferentialEngine.ProvenanceFile),
            p => p["inputs"]![1]!["sha256"] = new string('0', 64)));
        Assert.That(() => Register(bundle, stage), Throws.TypeOf<RunnerException>()
            .With.Message.Contains("was not computed from this bundle's search").And.Message.Contains("No bundle in the store holds its inputs"));
        Assert.That(PXReprise.Catalog.Runner.DiscoverArtefacts(Store, DifferentialEngine.Engine), Is.Empty, "nothing written");
    }

    [Test]
    public void AnAnalysisInputThatIsNotTheBundlesFileIsRefused()
    {
        var bundle = Ingest();
        var stage = Stage(bundle, edit: s => EditJson(Metadata(s), m =>
        {
            foreach (var input in m["inputs"]!.AsArray())
                if ((string?)input!["role"] == "peptide_quant") input["sha256"] = new string('1', 64);
        }));
        Assert.That(() => Register(bundle, stage), Throws.TypeOf<RunnerException>()
            .With.Message.Contains("input peptide_quant is AllQuantifiedPeptides.tsv").And.Message.Contains("not computed from this bundle's files"));
    }

    [Test]
    public void OnlyTheObservationTableMayNameNoFile()
    {
        var bundle = Ingest();
        var stage = Stage(bundle, edit: s => EditJson(Metadata(s), m =>
            m["inputs"]!.AsArray().Add(new JsonObject { ["role"] = "imputation_table", ["file"] = "", ["sha256"] = new string('2', 64) })));
        Assert.That(() => Register(bundle, stage), Throws.TypeOf<RunnerException>().With.Message.Contains("Only observation_table may"));
    }

    /// <summary>MetaMorpheus's written SDRF is no source of the bundle, and the bundle's copy of the search record lists it
    /// by name and sha256: the stage's input binds through the record, and another file of that name does not.</summary>
    [Test]
    public void AFileTheSearchRecordListsBindsThroughTheRecord()
    {
        const string sdrf = "experiment.sdrf.tsv";
        var written = Path.Combine(_root, "data", "work_root", "run_test", "PXD999999", "04_search", "mm", "Task3SearchTask", sdrf);
        var bundle = Ingest(() =>
        {
            File.WriteAllText(written, "source name\tcharacteristics[individual]\nS1\tD1\n", new UTF8Encoding(false));
            EditJson(Path.Combine(SearchDir, "provenance.json"), p => p["outputs"]!.AsArray().Add(new JsonObject
            {
                ["path"] = $"run_test/PXD999999/04_search/mm/Task3SearchTask/{sdrf}", ["root"] = "work_root",
                ["size_bytes"] = new FileInfo(written).Length, ["sha256"] = BundleWriter.Sha256File(written),
            }));
        });
        var sha = BundleWriter.Sha256File(written);
        string WithSdrf(string inputSha) => Stage(bundle, edit: s =>
        {
            EditJson(Path.Combine(s, DifferentialEngine.ProvenanceFile), p => p["inputs"]!.AsArray().Add(new JsonObject { ["path"] = written, ["sha256"] = inputSha }));
            EditJson(Metadata(s), m => m["inputs"]!.AsArray().Add(new JsonObject { ["role"] = "written_sdrf", ["file"] = sdrf, ["sha256"] = inputSha }));
        });
        var artefact = Register(bundle, WithSdrf(sha)).Written.Single();
        var analysis = ArrowTables.ReadParquet(artefact.TablePath("differential_analyses")!).Rows.Single();
        Assert.That((IEnumerable<object?>)analysis["bound_roles"]!, Is.EqualTo(new[] { "peptide_quant", "protein_group_quant", "written_sdrf" }));
        Assert.That(() => Register(bundle, WithSdrf(new string('3', 64))), Throws.TypeOf<RunnerException>().With.Message.Contains("was not computed"));
    }

    /// <summary>The SDRF the search was given is an input of the search record: the stage's <c>design_sdrf</c> binds through it (G218).</summary>
    [Test]
    public void TheSdrfTheSearchWasGivenBindsThroughTheRecordsInputs()
    {
        const string sdrf = "PXD999999.sdrf.tsv";
        var sha = new string('5', 64);
        var bundle = Ingest(() => EditJson(Path.Combine(SearchDir, "provenance.json"), p => p["inputs"]!.AsArray().Add(new JsonObject
        {
            ["path"] = $"run_test/PXD999999/04_search/design/{sdrf}", ["root"] = "work_root", ["size_bytes"] = 1, ["sha256"] = sha,
        })));
        string WithDesign(string inputSha) => Stage(bundle, edit: s =>
        {
            EditJson(Path.Combine(s, DifferentialEngine.ProvenanceFile), p => p["inputs"]!.AsArray().Add(new JsonObject { ["path"] = sdrf, ["sha256"] = sha }));
            EditJson(Metadata(s), m => m["inputs"]!.AsArray().Add(new JsonObject { ["role"] = "design_sdrf", ["file"] = sdrf, ["sha256"] = inputSha }));
        });
        var artefact = Register(bundle, WithDesign(sha)).Written.Single();
        var analysis = ArrowTables.ReadParquet(artefact.TablePath("differential_analyses")!).Rows.Single();
        Assert.That((IEnumerable<object?>)analysis["bound_roles"]!, Is.EqualTo(new[] { "peptide_quant", "protein_group_quant", "design_sdrf" }));
        Assert.That(() => RegisterElsewhere(bundle, WithDesign(new string('6', 64))), Throws.TypeOf<RunnerException>().With.Message.Contains("its search record lists no such file"));
    }

    /// <summary>The stage names the operator's SDRF <c>corrected_sdrf</c>, and the bundle keeps it as its <c>sdrf</c> source
    /// (G107): it binds to that source when it is the same file, by name and sha256, and to nothing else (PXR-R95).</summary>
    [Test]
    public void ACorrectedSdrfBindsToTheBundlesSdrfSourceWhenItIsTheSameFile()
    {
        var bundle = Ingest();
        var source = ((IEnumerable<object?>)bundle.Manifest["sources"]!).Cast<IReadOnlyDictionary<string, object?>>()
            .Single(s => (string)s["role"]! == "sdrf");
        var (name, sha) = (Path.GetFileName((string)source["path"]!), (string)source["sha256"]!);
        string WithCorrected(string file, string inputSha) => Stage(bundle, edit: s =>
        {
            EditJson(Path.Combine(s, DifferentialEngine.ProvenanceFile), p => p["inputs"]!.AsArray().Add(new JsonObject { ["path"] = name, ["sha256"] = sha }));
            EditJson(Metadata(s), m => m["inputs"]!.AsArray().Add(new JsonObject { ["role"] = "corrected_sdrf", ["file"] = file, ["sha256"] = inputSha }));
        });

        var artefact = RegisterElsewhere(bundle, WithCorrected(name, sha)).Written.Single();
        var analysis = ArrowTables.ReadParquet(artefact.TablePath("differential_analyses")!).Rows.Single();
        Assert.That((IEnumerable<object?>)analysis["bound_roles"]!, Is.EqualTo(new[] { "peptide_quant", "protein_group_quant", "corrected_sdrf" }));

        Assert.That(() => RegisterElsewhere(bundle, WithCorrected(name, new string('4', 64))), Throws.TypeOf<RunnerException>()
            .With.Message.Contains($"input corrected_sdrf is {name} (4444444444444444), and the bundle has no corrected_sdrf source, and its sdrf source is {name} ({sha[..16]})"));
        Assert.That(() => RegisterElsewhere(bundle, WithCorrected("other.sdrf.tsv", sha)), Throws.TypeOf<RunnerException>()
            .With.Message.Contains("input corrected_sdrf is other.sdrf.tsv").And.Message.Contains("not computed from this bundle's files"));
    }

    [Test]
    public void ACellThatDoesNotReadOrAnotherHeaderIsRefused()
    {
        var bundle = Ingest();
        var bad = Stage(bundle, edit: s =>
        {
            var lines = File.ReadAllLines(Results(s));
            var p = Array.IndexOf(lines[0].Split('\t'), "family_size");
            var cells = lines[1].Split('\t');
            cells[p] = "many";
            lines[1] = string.Join('\t', cells);
            File.WriteAllLines(Results(s), lines);
        });
        Assert.That(() => Register(bundle, bad), Throws.TypeOf<RunnerException>().With.Message.Contains("family_size is 'many', which is not a Int64"));
        var header = Stage(bundle, edit: s =>
        {
            var lines = File.ReadAllLines(Results(s)).Select(l => l + "\tx").ToArray();
            lines[0] = lines[0][..^1] + "new_column";
            File.WriteAllLines(Results(s), lines);
        });
        Assert.That(() => Register(bundle, header), Throws.TypeOf<RunnerException>().With.Message.Contains("not known: new_column"));
    }

    private static readonly string[] CovariateColumns = ["n_covariate_values", "covariate_min", "covariate_max"];

    private static List<string[]> Cells(string path) => File.ReadAllLines(path).Select(l => l.Split('\t')).ToList();

    /// <summary>Makes a fixture stage's results as mzLib #1632 writes them: the covariate's columns after <c>n_samples_total</c>, and its
    /// first fitted row a slope over ages.</summary>
    private static void AsASlope(string stage)
    {
        var rows = Cells(Results(stage));
        var header = rows[0].ToList();
        var (at, status) = (header.IndexOf("n_samples_total") + 1, header.IndexOf("status"));
        var slope = rows.FindIndex(r => r[status] == "fitted");
        File.WriteAllLines(Results(stage), rows.Select((row, i) =>
        {
            var cells = row.ToList();
            if (i == slope) cells[header.IndexOf("covariate")] = "age";
            cells.InsertRange(at, i == 0 ? CovariateColumns : i == slope ? ["9", "25", "75.5"] : ["", "", ""]);
            return string.Join('\t', cells);
        }));
    }

    /// <summary>mzLib's own file, its golden of #1632, holds exactly the columns read here: a header worked out from the PR's text would
    /// agree with itself.</summary>
    [Test]
    public void MzLibsOwnFileWithTheCovariateColumnsReads()
    {
        var rows = DifferentialEngine.ReadTsv(Path.Combine(FixtureDir, "golden-1632", DifferentialEngine.ResultsFile), CatalogBuilder.DifferentialResultColumns, "golden",
            CatalogBuilder.DifferentialLaterColumns);
        Assert.That(rows, Has.Count.EqualTo(9));
        Assert.That(rows.Select(r => r["covariate"]).OfType<string>(), Is.EqualTo(new[] { "age" }), "one slope, and eight contrasts of two levels");
        foreach (var row in rows)
            Assert.That(CovariateColumns.Select(c => row[c]), Is.EqualTo(row["covariate"] is null ? new object?[] { null, null, null } : [9L, 25.0, 75.5]));
    }

    private static readonly string[] IndividualColumns = ["n_individuals_numerator", "n_individuals_denominator"];

    /// <summary>mzLib's own file, its golden of #1711: a count, a side where nobody has a value (0), and a slope (blank). The golden of
    /// #1632 is the same rows from before, and has no count at all.</summary>
    [Test]
    public void MzLibsOwnFileWithTheCountsOfIndividualsReads()
    {
        List<IReadOnlyDictionary<string, object?>> Golden(string folder) => DifferentialEngine.ReadTsv(
            Path.Combine(FixtureDir, folder, DifferentialEngine.ResultsFile), CatalogBuilder.DifferentialResultColumns, folder, CatalogBuilder.DifferentialLaterColumns);
        var (rows, before) = (Golden("golden-1711"), Golden("golden-1632"));
        Assert.That(rows.Select(r => (r[IndividualColumns[0]], r[IndividualColumns[1]])).Distinct(),
            Is.EquivalentTo(new (object?, object?)[] { (4L, 5L), (0L, 5L), (null, null) }));
        Assert.That(rows.Where(r => r[IndividualColumns[0]] is null).Select(r => r["covariate"]), Is.EqualTo(new[] { "age" }));
        Assert.That(before.SelectMany(r => IndividualColumns.Select(c => r[c])), Is.All.Null);
        foreach (var (now, then) in rows.Zip(before))
            Assert.That(now.Where(c => !IndividualColumns.Contains(c.Key)), Is.EquivalentTo(then.Where(c => !IndividualColumns.Contains(c.Key))));
    }

    /// <summary>A stage whose file counts individuals is registered and served, blank as NULL; a file with one of the two is refused.</summary>
    [Test]
    public void CountsOfIndividualsAreServedWhereTheFileHasThem()
    {
        void Count(string stage, params string[] columns)
        {
            var rows = Cells(Results(stage));
            var at = Array.IndexOf(rows[0], "n_samples_total") + 1;
            File.WriteAllLines(Results(stage), rows.Select((row, i) =>
            {
                var cells = row.ToList();
                cells.InsertRange(at, i == 0 ? columns : columns.Select((_, c) => i == 1 ? "" : c == 0 ? "0" : "4"));
                return string.Join('\t', cells);
            }));
        }
        var bundle = Ingest();
        foreach (var (one, other) in new[] { (0, 1), (1, 0) })
            Assert.That(() => Register(bundle, Stage(bundle, edit: s => Count(s, IndividualColumns[one]))),
                Throws.TypeOf<RunnerException>().With.Message.Contains($"the header is not mzLib's; missing {IndividualColumns[other]}."));

        Register(bundle, Stage(bundle, edit: s => Count(s, IndividualColumns)));
        Assert.That(Rows(Build(Path.Combine(_root, "individuals.duckdb")).Path,
            "SELECT n_individuals_numerator, n_individuals_denominator, count(n_covariate_values), count(*) FROM differential_results GROUP BY ALL ORDER BY 1 NULLS LAST"),
            Is.EqualTo(new[] { "0|4|0|11", "NULL|NULL|0|1" }));
    }

    /// <summary>A file of mzLib 1.0.601, without the covariate's columns, and one with them are both registered, and one catalog serves
    /// both; a file with only some of them is neither.</summary>
    [Test]
    public void AResultsFileIsReadWithOrWithoutTheCovariateColumns()
    {
        var bundle = Ingest();
        foreach (var column in CovariateColumns)
        {
            var some = Stage(bundle, edit: s =>
            {
                AsASlope(s);
                var rows = Cells(Results(s));
                var at = Array.IndexOf(rows[0], column);
                File.WriteAllLines(Results(s), rows.Select(r => string.Join('\t', r.Where((_, i) => i != at))));
            });
            Assert.That(() => Register(bundle, some), Throws.TypeOf<RunnerException>().With.Message.Contains($"the header is not mzLib's; missing {column}."));
        }

        var without = RegisterElsewhere(bundle, Stage(bundle)).Written.Single();
        Assert.That(ArrowTables.ReadParquet(without.TablePath("differential_results")!).Rows.SelectMany(r => CovariateColumns.Select(c => r[c])), Is.All.Null);

        var with = Register(bundle, Stage(bundle, edit: AsASlope)).Written.Single();
        const string Read = "SELECT covariate, n_covariate_values, covariate_min, covariate_max, count(*) FROM differential_results GROUP BY ALL ORDER BY 1 NULLS LAST";
        Assert.That(Rows(Build(Path.Combine(_root, "with.duckdb")).Path, Read), Is.EqualTo(new[] { "age|9|25|75.5|1", "NULL|NULL|NULL|NULL|11" }));
        Assert.That(with.ArtefactId, Is.Not.EqualTo(without.ArtefactId));
    }

    /// <summary>A stage registered by 1.1.0 has no such columns in its Parquet. The catalog's table has them all the same, in their place.</summary>
    [Test]
    public void AStageRegisteredBeforeTheColumnsIsServedWithThemNull()
    {
        var bundle = Ingest();
        var artefact = Register(bundle, Stage(bundle)).Written.Single();
        var path = artefact.TablePath("differential_results")!;
        var earlier = CatalogBuilder.DifferentialResultColumns.Where(c => !CovariateColumns.Concat(IndividualColumns).Contains(c.Name)).ToList();
        var rows = ArrowTables.ReadParquet(path).Rows.Select(r => earlier.ToDictionary(c => c.Name, c => r[c.Name])).ToList();
        ArrowTables.WriteParquet(ArrowTables.FromRows("differential_results", earlier, rows), path);

        foreach (var name in new[] { "earlier.duckdb", "folder" })
        {
            var catalog = Build(Path.Combine(_root, name)).Path;
            Assert.That(Rows(catalog, "SELECT count(*), count(n_covariate_values), count(covariate_min), count(covariate_max), count(n_individuals_numerator), "
                + "count(n_individuals_denominator) FROM differential_results").Single(), Is.EqualTo("12|0|0|0|0|0"), name);
            Assert.That(Rows(catalog, "SELECT column_name FROM information_schema.columns WHERE table_name = 'differential_results' ORDER BY ordinal_position"),
                Is.EqualTo((string[])["dataset_id", "bundle_id", .. CatalogBuilder.DifferentialResultColumns.Select(c => c.Name), "artefact_id"]), name);
        }
    }

    [Test]
    public void TheCountsTheStageRecordedMustBeTheFiles()
    {
        var bundle = Ingest();
        var total = Stage(bundle, edit: s => EditJson(Metadata(s), m => m["row_count"]!["total"] = 13));
        Assert.That(() => Register(bundle, total), Throws.TypeOf<RunnerException>().With.Message.Contains("row_count.total 13"));
        var byStatus = Stage(bundle, edit: s => EditJson(Metadata(s), m =>
        {
            m["row_count"]!["by_status"]!["fitted"] = 3;
            m["row_count"]!["by_status"]!["absent_in_numerator"] = 1;
        }));
        Assert.That(() => Register(bundle, byStatus), Throws.TypeOf<RunnerException>().With.Message.Contains("are not the metadata's row_count.by_status"));
        var decisions = Stage(bundle, edit: s => EditJson(Path.Combine(s, DifferentialEngine.ProvenanceFile), p => p["analyses"]![0]!["decisions"] = 7));
        Assert.That(() => Register(bundle, decisions), Throws.TypeOf<RunnerException>().With.Message.Contains("holds 6 rows; the stage's record says 7"));
    }

    [Test]
    public void AnUnfinishedOrForeignStageIsRefused()
    {
        var bundle = Ingest();
        var unfinished = Stage(bundle, edit: s => File.Delete(Path.Combine(s, DifferentialEngine.ProvenanceFile)));
        Assert.That(() => Register(bundle, unfinished), Throws.TypeOf<RunnerException>().With.Message.Contains("the stage has not finished"));
        var later = Stage(bundle, edit: s => EditJson(Path.Combine(s, DifferentialEngine.ProvenanceFile), p => p["schema"] = "pxreprise-differential/2"));
        Assert.That(() => Register(bundle, later), Throws.TypeOf<RunnerException>().With.Message.Contains("reads pxreprise-differential/1 only"));
        Assert.That(() => DifferentialEngine.Run(Store, [bundle], new Dictionary<string, string> { ["stage"] = Stage(bundle), ["extra"] = "x" }, StandInInstall),
            Throws.TypeOf<RunnerException>().With.Message.Contains("not extra"));
        Assert.That(() => DifferentialEngine.Run(Store, [bundle], new Dictionary<string, string>(), StandInInstall),
            Throws.TypeOf<RunnerException>().With.Message.Contains("takes one input, --input stage="));
        Assert.That(() => DifferentialEngine.Run(Store, [bundle, bundle], new Dictionary<string, string> { ["stage"] = Stage(bundle) }, StandInInstall),
            Throws.TypeOf<RunnerException>().With.Message.Contains("one deposit's stage at a time"));
    }

    [Test]
    public void ARecordOrRowThatDisagreesWithTheStageIsRefused()
    {
        var bundle = Ingest();
        static string Record(string stage) => Path.Combine(stage, DifferentialEngine.ProvenanceFile);
        void Refused(string stage, string message) =>
            Assert.That(() => Register(bundle, stage), Throws.TypeOf<RunnerException>().With.Message.Contains(message), message);
        string WithCell(string file, string column, string value) => Stage(bundle, edit: s =>
        {
            var path = Path.Combine(s, "mbr_kept", file);
            var lines = File.ReadAllLines(path);
            var cells = lines[1].Split('\t');
            cells[Array.IndexOf(lines[0].Split('\t'), column)] = value;
            lines[1] = string.Join('\t', cells);
            File.WriteAllLines(path, lines);
        });

        Refused(Stage(bundle, edit: s => EditJson(Record(s), p => p["stage"] = "qc")), "says stage 'qc', not \"differential\"");
        Refused(Stage(bundle, "one_condition", s => EditJson(Record(s), p => p["analysed"] = true)), "analysed is True with 0 analyses");
        Refused(Stage(bundle, edit: s => EditJson(Record(s), p => p["tools"]!.AsObject().Remove("mzlib"))), "tools.mzlib is not recorded");
        Refused(Stage(bundle, edit: s => EditJson(Record(s), p => p["analyses"]![0]!["name"] = "../mbr_kept")), "is not one folder of the stage");
        Refused(Stage(bundle, edit: s => EditJson(Metadata(s), m => m["analysis_id"] = "0000000000000000")),
            "analysis_id '0000000000000000', and the stage's record says");
        Refused(WithCell(DifferentialEngine.ResultsFile, "analysis_id", "ffffffffffffffff"), "row 1 names analysis 'ffffffffffffffff'");
        Refused(WithCell(DifferentialEngine.ResultsFile, "definition_id", "QuantProject:DEF-DIFF-ABUNDANCE v2"), "row 1 is under 'QuantProject:DEF-DIFF-ABUNDANCE v2'");
        Refused(WithCell(DifferentialEngine.DecisionsFile, "analysis_id", "ffffffffffffffff"), "has a row of analysis 'ffffffffffffffff'");
        Refused(Stage(bundle, edit: s =>
        {
            var lines = File.ReadAllLines(Results(s));
            lines[1] = lines[1][..lines[1].LastIndexOf('\t')];
            File.WriteAllLines(Results(s), lines);
        }), "line 2: 56 cells, and the header has 57");
        Assert.That(PXReprise.Catalog.Runner.DiscoverArtefacts(Store, DifferentialEngine.Engine), Is.Empty, "nothing written");
    }

    /// <summary>A label-free sample the stage left out names its files, and an isobaric one its channels, as the stage writes
    /// them (<c>DifferentialStage.cs</c>, the two <c>LeftOut.Add</c>). A file that lost its transfers keeps its MBR peaks
    /// and smallest PIP q-value, which is null when no peak had one; the first file is PXD031782's real entry.</summary>
    [Test]
    public void WhatTheStageLeftOutIsOneRowInTheShapeItWasRecorded()
    {
        var bundle = Ingest();
        var lfq = Stage(bundle, edit: s => EditJson(Path.Combine(s, DifferentialEngine.ProvenanceFile), p =>
        {
            p["samples_left_out"] = new JsonArray(new JsonObject
            {
                ["sample"] = "not available_1", ["condition"] = "not available", ["files"] = new JsonArray("run_07.raw", "run_08.raw"),
            });
            p["lost_transfer_files"] = new JsonArray(
                new JsonObject { ["file"] = "20160523_LSantambrogio_S10-calib", ["mbr_peaks"] = 2773, ["min_pip_q_value"] = 0.038961 },
                new JsonObject { ["file"] = "run_09", ["mbr_peaks"] = 0, ["min_pip_q_value"] = null });
        }));
        var artefact = Register(bundle, lfq).Written.Single();
        var rows = ArrowTables.ReadParquet(artefact.TablePath("differential_exclusions")!).Rows.ToList();
        Assert.That(rows.Select(r => r["kind"]), Is.EqualTo(new[] { "sample_left_out", "lost_transfer_file", "lost_transfer_file" }));
        Assert.That((rows[0]["sample"], rows[0]["condition"], rows[0]["channels"]),
            Is.EqualTo(((object?)"not available_1", (object?)"not available", (object?)null)), "a label-free sample has no channels");
        Assert.That((IEnumerable<object?>)rows[0]["files"]!, Is.EqualTo(new[] { "run_07.raw", "run_08.raw" }));
        Assert.That((rows[1]["file"], rows[1]["mbr_peaks"], rows[1]["min_pip_q_value"]),
            Is.EqualTo(((object?)"20160523_LSantambrogio_S10-calib", (object?)2773L, (object?)0.038961)));
        Assert.That((rows[2]["mbr_peaks"], rows[2]["min_pip_q_value"]), Is.EqualTo(((object?)0L, (object?)null)), "no peak had a PIP q-value");
        var stageRow = ArrowTables.ReadParquet(artefact.TablePath("differential_stages")!).Rows.Single();
        Assert.That((stageRow["n_samples_left_out"], stageRow["n_lost_transfer_files"]), Is.EqualTo(((object?)1L, (object?)2L)));

        var tmt = Stage(bundle, "one_condition", s => EditJson(Path.Combine(s, DifferentialEngine.ProvenanceFile), p =>
            p["samples_left_out"] = new JsonArray(new JsonObject
            {
                ["sample"] = "not available_1", ["condition"] = "not available", ["channels"] = new JsonArray("fraction_01 126", "fraction_02 126"),
            })));
        var isobaric = ArrowTables.ReadParquet(RegisterElsewhere(bundle, tmt).Written.Single().TablePath("differential_exclusions")!).Rows.Single();
        Assert.That((IEnumerable<object?>)isobaric["channels"]!, Is.EqualTo(new[] { "fraction_01 126", "fraction_02 126" }));
        Assert.That(isobaric["files"], Is.Null, "an isobaric sample is recorded by channel");

        var other = Stage(bundle, edit: s => EditJson(Path.Combine(s, DifferentialEngine.ProvenanceFile), p =>
            p["samples_left_out"] = new JsonArray(new JsonObject { ["sample"] = "x_1", ["condition"] = "not available", ["reason"] = "outlier" })));
        Assert.That(() => Register(bundle, other), Throws.TypeOf<RunnerException>().With.Message.Contains("an entry of samples_left_out holds reason"));
        var lost = Stage(bundle, edit: s => EditJson(Path.Combine(s, DifferentialEngine.ProvenanceFile), p =>
            p["lost_transfer_files"] = new JsonArray(new JsonObject { ["file"] = "run_09", ["mbr_peaks"] = 1, ["msms_peaks"] = 4 })));
        Assert.That(() => Register(bundle, lost), Throws.TypeOf<RunnerException>().With.Message.Contains("an entry of lost_transfer_files holds msms_peaks"));
    }

    [Test]
    public void TheCommandLinePrintsWhatWasRegistered()
    {
        var bundle = Ingest();
        var stage = Stage(bundle);
        var nothing = Stage(bundle, "one_condition");
        // This tree is a development build, which the runner refuses before writing anything (aging 063, by design).
        Assert.That(() => RunCommand.Run(["differential.register", "PXD999999", "--store", Store, "--input", $"stage={stage}"]),
            Throws.TypeOf<RunnerException>().With.Message.Contains("development build"));

        var printed = new StringWriter();
        var registered = Register(bundle, stage);
        RunCommand.ReportRegistered(registered, printed);
        RunCommand.ReportRegistered(RegisterElsewhere(bundle, nothing), printed);
        Assert.That(printed.ToString(), Does.Not.Contain("replaces"));
        var aid = registered.Written.Single().ArtefactId;
        Assert.That(printed.ToString(), Does.Contain($"written  differential.register artefact {aid}")
            .And.Contain($"  bound    PXD999999 bundle {bundle.BundleId}")
            .And.Contain("'differential_results': 12")
            .And.Contain("  analysed none: ['one_condition']"));

        // Registered already: the command answers from the store, without asking what build it is.
        var stdout = new StringWriter();
        var before = Console.Out;
        Console.SetOut(stdout);
        try
        {
            Assert.That(RunCommand.Run(["differential.register", "PXD999999", "--store", Store, "--input", $"stage={stage}"]), Is.EqualTo(0));
        }
        finally
        {
            Console.SetOut(before);
        }
        Assert.That(stdout.ToString(), Does.Contain($"done     differential.register artefact {aid} already exists; nothing re-run"));
    }

    // --- the catalog ------------------------------------------------------------------------------------------

    private CatalogResult Build(string output)
    {
        var bundles = CatalogBuilder.SelectBundles(Manifest.Load(ManifestPath), ["PXD999999"], Store);
        var (artefacts, checks) = CatalogBuilder.SelectArtefacts(Store, bundles);
        return CatalogBuilder.BuildCatalog(bundles, output, instance: Manifest.Load(ManifestPath).Instance, artefacts: artefacts, engineChecks: checks);
    }

    private static List<string> Rows(string catalog, string sql) =>
        CatalogBuilder.RunQuery(catalog, sql).Rows.Select(r => string.Join("|", r.Select(v => v switch
        {
            null => "NULL",
            bool b => b ? "true" : "false",
            _ => Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture),
        }))).ToList();

    [Test]
    public void ACatalogServesTheLayerAndRefusesTwoStagesForOneBundle()
    {
        var bundle = Ingest();
        var empty = Build(Path.Combine(_root, "empty.duckdb"));
        Assert.That(Rows(empty.Path, "SELECT table_name, rows, kind FROM catalog_tables WHERE table_name LIKE 'differential%' ORDER BY 1"),
            Is.EqualTo(CatalogBuilder.DifferentialTables.Order(StringComparer.Ordinal).Select(t => $"{t}|0|engine:differential.register")),
            "every table, typed and empty, when no stage is registered");
        Assert.That(Rows(empty.Path, "SELECT data_type FROM information_schema.columns WHERE table_name = 'differential_results' AND column_name IN ('robust', 'p_value', 'artefact_id') ORDER BY column_name"),
            Is.EqualTo(new[] { "VARCHAR", "DOUBLE", "BOOLEAN" }));
        Assert.That(empty.Checks.Single(c => c.Name.StartsWith("differential.register coverage", StringComparison.Ordinal)).Detail, Is.EqualTo("no stage registered for PXD999999"));

        var artefact = Register(bundle, Stage(bundle)).Written.Single();
        var built = Build(Path.Combine(_root, "catalog.duckdb"));
        Assert.That(Rows(built.Path, "SELECT table_name, rows FROM catalog_tables WHERE table_name LIKE 'differential%' AND rows > 0 ORDER BY 1"), Is.EqualTo(new[]
        {
            "differential_analyses|1", "differential_decisions|6", "differential_files|8", "differential_results|12", "differential_stages|1",
        }));
        Assert.That(Rows(built.Path, "SELECT DISTINCT dataset_id, bundle_id, artefact_id FROM differential_results"),
            Is.EqualTo(new[] { $"PXD999999|{bundle.BundleId}|{artefact.ArtefactId}" }));
        Assert.That(Rows(built.Path, "SELECT engine, artefact_id FROM catalog_engine_artefacts WHERE engine = 'differential.register'"),
            Is.EqualTo(new[] { $"differential.register|{artefact.ArtefactId}" }));
        Assert.That(built.Checks.Where(c => c.Name.StartsWith($"differential.register/{artefact.ArtefactId}/", StringComparison.Ordinal)).Select(c => c.Ok).ToList(),
            Has.Count.EqualTo(7).And.All.True, "each of the artefact's tables whole");
        Assert.That(Rows(built.Path, "SELECT catalog_version FROM catalog_meta").Single(), Is.EqualTo("22"));

        var folder = Build(Path.Combine(_root, "folder"));
        Assert.That(Rows(folder.Path, "SELECT count(*) FROM differential_results").Single(), Is.EqualTo("12"), "the folder layout's view reads the artefact's file");

        // Registering a second stage is refused (ASecondStageForABundleIsRefusedAtRegistration), but the build still refuses
        // two it finds: here one registered into another store and copied in by hand.
        var copied = RegisterElsewhere(bundle, Stage(bundle, "one_condition")).Written.Single();
        CopyTree(copied.Path, Path.Combine(Path.GetDirectoryName(artefact.Path)!, copied.ArtefactId));
        Assert.That(() => Build(Path.Combine(_root, "two.duckdb")), Throws.TypeOf<CatalogException>().With.Message.Contains("the stage was registered more than once"));
    }

    /// <summary>Format 20: a protein-group row mzLib gave no gene name has its group's, in either layout. A name mzLib wrote is kept, and a row
    /// with no such group, or of another grain, stays blank. No row is added or lost.</summary>
    [Test]
    public void ABlankGeneIsFilledFromTheProteinGroup()
    {
        var bundle = Ingest();
        var plain = Build(Path.Combine(_root, "plain.duckdb"));
        var group = Rows(plain.Path, "SELECT split_part(protein_group_id, ':', 2), array_to_string(genes, ';') FROM protein_groups WHERE len(genes) > 0 ORDER BY len(genes) DESC, 1 LIMIT 1")
            .Single().Split('|');
        Register(bundle, Stage(bundle, edit: stage =>
        {
            var file = Path.Combine(stage, "mbr_kept", "DifferentialResults.tsv");
            var lines = File.ReadAllLines(file);
            var header = lines[0].Split('\t').ToList();
            int accessions = header.IndexOf("feature_accessions"), genes = header.IndexOf("genes"), grain = header.IndexOf("grain");
            for (var i = 1; i < lines.Length; i++)
            {
                var cells = lines[i].Split('\t');
                if (i <= 3) cells[accessions] = group[0];
                if (i == 2) cells[genes] = "mzLibs";
                if (i == 3) cells[grain] = "peptidoform";
                lines[i] = string.Join('\t', cells);
            }
            File.WriteAllLines(file, lines);
        }));
        foreach (var output in new[] { "genes.duckdb", "genes-folder" })
        {
            var built = Build(Path.Combine(_root, output));
            Assert.Multiple(() =>
            {
                Assert.That(Rows(built.Path, "SELECT genes FROM differential_results WHERE genes IS NOT NULL ORDER BY genes = 'mzLibs'"),
                    Is.EqualTo(new[] { group[1], "mzLibs" }), output);
                Assert.That(Rows(built.Path, "SELECT count(*) FROM differential_results").Single(), Is.EqualTo("12"), output);
            });
        }
    }

    [Test]
    public void ASecondStageForABundleIsRefusedAtRegistration()
    {
        var bundle = Ingest();
        var firstStage = Stage(bundle);
        var first = Register(bundle, firstStage).Written.Single();
        var second = Stage(bundle, "one_condition");
        Assert.That(() => Register(bundle, second), Throws.TypeOf<RunnerException>().With.Message.EqualTo(
            $"PXD999999's bundle {bundle.BundleId} already has a registered stage: {first.ArtefactId} (from {BundleWriter.PathText(Path.GetFullPath(firstStage))}). "
            + "A catalog serves one stage per bundle, so this one is not registered. To serve it instead, run this again with --replace. "
            + $"The other stays in {BundleWriter.PathText(Path.Combine(Store, "_engine", "differential.register"))}, and no build serves it."),
            "the refusal names the stage already registered, and how to serve this one");
        Assert.That(PXReprise.Catalog.Runner.DiscoverArtefacts(Store, DifferentialEngine.Engine).Select(a => a.ArtefactId), Is.EqualTo(new[] { first.ArtefactId }),
            "nothing written");

        // A registered artefact whose record names no stage folder (one made by hand) is named by its id alone.
        var runRecord = Path.Combine(first.Path, PXReprise.Catalog.Runner.RunRecord);
        EditJson(runRecord, r => r.AsObject().Remove("input_files"));
        Assert.That(() => Register(bundle, second), Throws.TypeOf<RunnerException>().With.Message.Contains(
            $"already has a registered stage: {first.ArtefactId}. A catalog serves one stage per bundle"));

        // An artefact of another schema version does not count, as the build skips it.
        EditJson(runRecord, r => r["schema_version"] = "0.0.16");
        var registered = Register(bundle, second).Written.Single();
        var built = Build(Path.Combine(_root, "catalog.duckdb"));
        Assert.That(Rows(built.Path, "SELECT DISTINCT artefact_id FROM differential_stages"), Is.EqualTo(new[] { registered.ArtefactId }));
        Assert.That(built.Checks.Single(c => c.Name.StartsWith("differential.register coverage", StringComparison.Ordinal)).Detail,
            Is.EqualTo($"skipped, other schema: {first.ArtefactId} (schema 0.0.16)"));
    }

    [Test]
    public void AStageRegisteredForAnotherBundleDoesNotCount()
    {
        var bundle = Ingest();
        var first = Register(bundle, Stage(bundle)).Written.Single();
        // The same store's artefact, as if registered for the deposit's other (older) bundle.
        EditJson(Path.Combine(first.Path, PXReprise.Catalog.Runner.RunRecord), r => r["inputs"]!["bundle"] = "0123456789abcdef");
        var second = Register(bundle, Stage(bundle, "one_condition"));
        Assert.That(second.Written.Single().Inputs["bundle"], Is.EqualTo(bundle.BundleId), "one stage per bundle, not per deposit");
    }

    /// <summary>Under the minor rule (D75), a stage registered under an older schema the build serves counts when it was
    /// registered from other inputs, because the build would serve the two. One registered from the same inputs does not:
    /// the new registration replaces it, and the build serves the new one alone.</summary>
    [Test]
    public void AStageOfAnOlderServedSchemaCountsUnlessItIsTheSameStage()
    {
        var bundle = Ingest();
        var firstStage = Stage(bundle);
        var first = Register(bundle, firstStage).Written.Single();
        var olderId = AsOfSchema(first, "0.0.16");

        using (SchemaContract.ServingOlder("0.0.16"))
        {
            Assert.That(() => Register(bundle, Stage(bundle, "one_condition")), Throws.TypeOf<RunnerException>().With.Message.Contains(
                $"already has a registered stage: {olderId} (from {BundleWriter.PathText(Path.GetFullPath(firstStage))})"),
                "a stage from other inputs would be served beside it");
            var again = Register(bundle, firstStage).Written.Single();
            Assert.That(again.ArtefactId, Is.EqualTo(first.ArtefactId), "the same stage, registered under the schema in force");
            var built = Build(Path.Combine(_root, "catalog.duckdb"));
            Assert.That(Rows(built.Path, "SELECT DISTINCT artefact_id FROM differential_stages"), Is.EqualTo(new[] { again.ArtefactId }));
            Assert.That(built.Checks.Single(c => c.Name.StartsWith("differential.register coverage", StringComparison.Ordinal)).Detail,
                Is.EqualTo($"skipped, other schema: {olderId} (schema 0.0.16)"), "replaced by the new registration");
        }
    }

    /// <summary>The artefact a catalog built now serves, and what its coverage check says.</summary>
    private (string Artefact, string? Detail) Served()
    {
        var built = Build(Path.Combine(_root, $"served-{Guid.NewGuid():N}.duckdb"));
        return (Rows(built.Path, "SELECT DISTINCT artefact_id FROM differential_stages").Single(),
            built.Checks.Single(c => c.Name.StartsWith("differential.register coverage", StringComparison.Ordinal)).Detail);
    }

    /// <summary>Statistics run again over the same search, as a new method asks for, take the place of the old.</summary>
    [Test]
    public void AStageRunAgainReplacesTheOneRegistered()
    {
        var bundle = Ingest();
        var oldStage = Stage(bundle);
        var newStage = Stage(bundle, "one_condition");
        var old = Register(bundle, oldStage, replace: true).Written.Single();
        Assert.That(old.Replaces, Is.Empty, "nothing to replace is no mistake, so a batch can always ask for it");

        var written = Register(bundle, newStage, replace: true);
        var replacement = written.Written.Single();
        Assert.That(replacement.Replaces, Is.EqualTo(new[] { old.ArtefactId }));
        Assert.That(File.Exists(Path.Combine(old.Path, PXReprise.Catalog.Runner.RunRecord)), "nothing is deleted");
        Assert.That(Served(), Is.EqualTo((replacement.ArtefactId, "replaced by a later stage, and not served: 1")));
        var printed = new StringWriter();
        RunCommand.ReportRegistered(written, printed);
        Assert.That(printed.ToString(), Does.Contain($"  replaces {old.ArtefactId} (still in the store, and not served)"));

        Assert.That(Register(bundle, newStage).AlreadyDone.Single().ArtefactId, Is.EqualTo(replacement.ArtefactId));
        foreach (var replace in new[] { false, true })
            Assert.That(() => Register(bundle, oldStage, replace), Throws.TypeOf<RunnerException>().With.Message.EqualTo(
                $"PXD999999: this stage is registered as {old.ArtefactId}, and was replaced by {replacement.ArtefactId} (from {BundleWriter.PathText(Path.GetFullPath(newStage))}). "
                + $"To serve it again, the operator first moves that artefact out of {BundleWriter.PathText(Path.Combine(Store, "_engine", "differential.register"))}."),
                "already done would say it is served");
        var third = Stage(bundle, edit: s => File.WriteAllText(Path.Combine(s, "note.txt"), "a third"));
        Assert.That(() => Register(bundle, third), Throws.TypeOf<RunnerException>().With.Message.Contains($"already has a registered stage: {replacement.ArtefactId} (from"),
            "one replacement does not let the next one in, and the refusal names the stage that is served");

        var last = Register(bundle, third, replace: true).Written.Single();
        Assert.That(() => Register(bundle, oldStage), Throws.TypeOf<RunnerException>().With.Message.Contains("first moves those artefacts out of"),
            "each of the two replaces the old one");
        Directory.Move(last.Path, Path.Combine(_root, "moved-out-last"));
        Assert.That(Served().Artefact, Is.EqualTo(replacement.ArtefactId));

        Directory.Move(replacement.Path, Path.Combine(_root, "moved-out"));
        Assert.That(Served(), Is.EqualTo((old.ArtefactId, (string?)null)), "moving the replacement out brings the old one back");
    }

    /// <summary>A stage registered under two schemas is two artefacts, of which a build serves the newer. Most of aging's are. Replacing
    /// only the one served would leave the build serving the other beside the replacement, and so refusing both.</summary>
    [Test]
    public void AReplacementReplacesEveryEarlierRegistration()
    {
        var bundle = Ingest();
        var stage = Stage(bundle);
        using (SchemaContract.ServingOlder("0.0.16"))
        {
            var olderId = AsOfSchema(Register(bundle, stage).Written.Single(), "0.0.16");
            var newer = Register(bundle, stage).Written.Single();
            var replacement = Register(bundle, Stage(bundle, "one_condition"), replace: true).Written.Single();
            Assert.That(replacement.Replaces, Is.EquivalentTo(new[] { olderId, newer.ArtefactId }));
            Assert.That(Served(), Is.EqualTo((replacement.ArtefactId, "replaced by a later stage, and not served: 2")));
        }
    }

    /// <summary>The replacement registered again under a newer schema: what it replaced stays replaced, with the older artefact there or gone.</summary>
    [Test]
    public void WhatWasReplacedStaysReplacedUnderANewerSchema()
    {
        var bundle = Ingest();
        var newStage = Stage(bundle, "one_condition");
        using (SchemaContract.ServingOlder("0.0.16"))
        {
            var old = Register(bundle, Stage(bundle)).Written.Single();
            var olderId = AsOfSchema(Register(bundle, newStage, replace: true).Written.Single(), "0.0.16");
            var again = Register(bundle, newStage).Written.Single();
            Assert.That(again.Replaces, Is.EqualTo(new[] { old.ArtefactId }));
            Assert.That(Served(), Is.EqualTo((again.ArtefactId, $"skipped, other schema: {olderId} (schema 0.0.16); replaced by a later stage, and not served: 1")));
            Directory.Delete(Path.Combine(Path.GetDirectoryName(again.Path)!, olderId), true);
            Assert.That(Served(), Is.EqualTo((again.ArtefactId, "replaced by a later stage, and not served: 1")));
        }
    }

    [TestCase("argument --replace: only for differential.register, not logs.resolve_genes", "logs.resolve_genes", "PXD999999", "--replace")]
    [TestCase("differential.register needs at least one accession", "differential.register", "--replace")]
    [TestCase("argument engine: invalid choice: 'differential.replace'", "differential.replace", "PXD999999")]
    public void ACommandThatNamesNoStageSaysWhatItTakes(string message, params string[] argv) =>
        Assert.That(() => RunCommand.Run([.. argv, "--store", Store]), Throws.TypeOf<Args.UsageException>().With.Message.Contains(message)
            .And.Property("Usage").Contains("[--replace] engine"));

    [Test]
    public void EveryDifferentialColumnIsDocumented()
    {
        foreach (var table in CatalogBuilder.DifferentialTables)
            Assert.That(CatalogBuilder.DerivedDocs[table].Columns.Keys, Is.EquivalentTo(
                new[] { "dataset_id", "bundle_id", "artefact_id" }.Concat(CatalogBuilder.DifferentialColumns[table].Select(c => c.Name))),
                $"{table}: every column is documented, and only those");
    }
}
