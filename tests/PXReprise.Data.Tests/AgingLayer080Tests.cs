using DuckDB.NET.Data;
using PXReprise.Bundle;
using PXReprise.Catalog;
using PXReprise.Ingest;
using PXReprise.Study;

namespace PXReprise.Data.Tests;

/// <summary>Aging layer 0.8.0 (aging DATAREPO-92, -104 and -106; <c>aging:DEF-AGE-EFFECT v4</c>, <c>-META v1.7</c>, <c>DEF-LIFE-COURSE v1</c>): a
/// stage contrast is an age effect of its own kind, a row names its species' lifespan and its life stages, a refusal is a
/// status row, and a pooled effect counts its studies. A Python 0.32.0 parity scope keeps the layer it had.</summary>
public class AgingLayer080Tests
{
    private static List<ColumnSpec> Columns(string table) =>
        SchemaContract.StudyTables("aging").Single(t => t.Name == table).Columns.ToList();

    private static List<string> Required(string table) => Columns(table).Where(c => !c.Nullable).Select(c => c.Name).ToList();

    private static List<string> Names(string table) => Columns(table).Select(c => c.Name).ToList();

    private static readonly string[] Added =
        ["effect_kind", "stage_pair", "numerator", "denominator", "reference_lifespan_years", "life_course_version", "stage_min", "stage_max"];

    [Test]
    public void TheLayerHoldsTheColumnsAgreedWithAgingAndAParityScopeHoldsNone()
    {
        Assert.Multiple(() =>
        {
            Assert.That(SchemaContract.StudyVersion("aging"), Is.EqualTo("0.8.0"));
            Assert.That(Names("age_effects"), Is.SupersetOf(Added));
            Assert.That(Names("age_effect_refusals"), Is.SupersetOf(Added).And.Contain("status").And.Contain("status_detail").And.Not.Contain("fit_refused"));
            Assert.That(Names("age_effect_meta"), Does.Contain("effect_kind").And.Contain("stage_pair").And.Not.Contain("numerator"));
            Assert.That(Required("age_effect_meta"), Does.Contain("n_studies").And.Contain("study_ids").And.Contain("n_studies_shared").And.Contain("n_datasets").And.Contain("dataset_ids"));
            Assert.That(Required("age_effects"), Does.Contain("effect_kind").And.Contain("reference_lifespan_years").And.Contain("life_course_version")
                .And.Contain("stage_min").And.Contain("stage_max").And.Not.Contain("model_form").And.Not.Contain("age_centre_years").And.Not.Contain("stage_pair"));
            Assert.That(Required("age_effect_refusals"), Does.Contain("status").And.Not.Contain("effect_kind").And.Not.Contain("model_form"));
            Assert.That(Integrity.StudyCompositeIdentifiers["aging"]["age_effects"][^4..], Is.EqualTo(new[] { "effect_kind", "stage_pair", "numerator", "denominator" }));
            Assert.That(Integrity.StudyCompositeIdentifiers["aging"]["age_effect_meta"][^3..], Is.EqualTo(new[] { "method_scope", "effect_kind", "stage_pair" }));
            Assert.That(SchemaDocs.StudyEnums["aging"]["EffectKind"].Values, Is.EqualTo(new[] { "slope", "stage_contrast" }));
            Assert.That(SchemaDocs.StudyEnums["aging"].ContainsKey("FitRefusal"), Is.False, "the status vocabulary is QuantProject's, and open");
        });
        using (SchemaContract.Python0320())
            Assert.Multiple(() =>
            {
                Assert.That(Names("age_effects").Intersect(Added), Is.Empty);
                Assert.That(Names("age_effect_meta").Intersect(["n_studies", "study_ids", "n_studies_shared"]), Is.Empty);
                Assert.That(Names("age_effect_refusals").Intersect([.. Added, "status", "status_detail"]), Is.Empty);
                var refusals = Names("age_effect_refusals");
                Assert.That(refusals[refusals.IndexOf("stratum") + 1], Is.EqualTo("fit_refused"), "where 0.7.0 had it");
                Assert.That(Required("age_effects"), Does.Contain("model_form").And.Contain("age_centre_years"), "as 0.7.0 required them");
                Assert.That(Required("age_effect_refusals"), Does.Contain("model_form").And.Contain("fit_refused"));
                Assert.That(Integrity.StudyCompositeIdentifiers["aging"]["age_effects"][^1], Is.EqualTo("stratum"));
                Assert.That(CatalogBuilder.StudyViews, Is.Empty);
                Assert.That(Integrity.EmptyCellIsAKeyValue, Is.False);
            });
    }

    // --- deliveries -----------------------------------------------------------------------------------------------------

    private string _root = "";

    [SetUp]
    public void MakeScratch() => _root = Path.Combine(Path.GetTempPath(), "datarepo-aging080-" + Guid.NewGuid().ToString("N")[..8]);

    [TearDown]
    public void RemoveScratch()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private static Dictionary<string, string> Slope(string feature = "P12345") => new(StringComparer.Ordinal)
    {
        ["dataset_id"] = "PXD999999", ["organism"] = "NCBITaxon:10116", ["effect_kind"] = "slope", ["age_centre_years"] = "1.5",
        ["feature_type"] = "protein_group", ["feature_id"] = feature, ["response"] = "abundance", ["estimator"] = "n/a",
        ["quant_basis"] = "msms_only", ["model_form"] = "linear", ["stratum"] = "all", ["beta"] = "-2", ["se"] = "0.5", ["ci_low"] = "-3",
        ["ci_high"] = "-1", ["n_samples"] = "2", ["age_min"] = "0.25", ["age_max"] = "2", ["age_span_years"] = "1.75",
        ["reference_lifespan_years"] = "3", ["life_course_version"] = "v1", ["stage_min"] = "young_adult", ["stage_max"] = "old",
        ["covariates"] = "sex", ["normalization"] = "shared_peptide_median", ["method"] = "mzLib", ["method_version"] = "diff-1.1",
        ["definition_id"] = "aging:DEF-AGE-EFFECT v4",
    };

    private static Dictionary<string, string> Contrast(string older = "condition=old", string younger = "condition=young")
    {
        var row = Slope();
        row["effect_kind"] = "stage_contrast";
        row["age_centre_years"] = row["model_form"] = "";
        row["stage_pair"] = "young_adult|old";
        row["numerator"] = older;
        row["denominator"] = younger;
        return row;
    }

    private static Dictionary<string, string> Refusal(string status = "below_support:min_3_ages") => new(StringComparer.Ordinal)
    {
        ["dataset_id"] = "PXD999999", ["organism"] = "NCBITaxon:10116", ["effect_kind"] = "slope", ["feature_type"] = "protein_group",
        ["feature_id"] = "P12345", ["response"] = "abundance", ["estimator"] = "n/a", ["quant_basis"] = "msms_only", ["model_form"] = "linear",
        ["stratum"] = "all", ["status"] = status, ["status_detail"] = "2 ages: 3 and 24 months (young_adult, old)",
        ["definition_id"] = "aging:DEF-AGE-EFFECT v4",
    };

    private static Dictionary<string, string> Meta(string kind = "slope", string pair = "") => new(StringComparer.Ordinal)
    {
        ["organism"] = "NCBITaxon:10116", ["effect_kind"] = kind, ["stage_pair"] = pair, ["feature_type"] = "protein_group", ["feature_id"] = "P12345",
        ["response"] = "abundance", ["estimator"] = "n/a", ["quant_basis"] = "msms_only", ["stratum"] = "all", ["tissue"] = "UBERON:0000948",
        ["acquisition"] = "DDA", ["method_scope"] = "label_free", ["beta_meta"] = "-2", ["se_meta"] = "0.5", ["n_datasets"] = "1",
        ["dataset_ids"] = "PXD999999", ["n_studies"] = "1", ["study_ids"] = "study 1", ["n_studies_shared"] = "0", ["n_datasets_label_free"] = "1", ["n_datasets_isobaric"] = "0",
        ["definition_id"] = "aging:DEF-AGE-EFFECT-META v1.7",
    };

    private static Dictionary<string, string> With(Dictionary<string, string> row, params (string Column, string Value)[] edits)
    {
        foreach (var (column, value) in edits) row[column] = value;
        return row;
    }

    private StudyBundleRef Deliver(string table, params Dictionary<string, string>[] rows)
    {
        var delivery = Path.Combine(_root, "delivery-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(delivery);
        var columns = rows.SelectMany(r => r.Keys).Distinct().ToList();
        File.WriteAllText(Path.Combine(delivery, "rows.tsv"), string.Join("\n",
            [string.Join('\t', columns), .. rows.Select(r => string.Join('\t', columns.Select(c => r.GetValueOrDefault(c, ""))))]) + "\n");
        File.WriteAllText(Path.Combine(delivery, "study.yaml"),
            $"study_manifest_version: 1\nlayer: aging\nstore: ../store\ntables:\n  {table}: rows.tsv\n");
        var result = StudyWriter.WriteStudyBundle(StudyWriter.LoadStudyManifest(Path.Combine(delivery, "study.yaml")));
        return StudyBundleRef.Load(result.BundlePath);
    }

    /// <summary>One dataset's slope and its contrasts stand together, and so do two contrasts of one stage pair: groups at 3, 6
    /// and 24 months give two <c>young_adult|old</c>, told apart by their levels.</summary>
    [Test]
    public void ASlopeAndEveryContrastOfItsAgesAreDeliveredTogether()
    {
        var bundle = Deliver("age_effects", Slope(), Contrast(), Contrast(younger: "condition=adult"));
        var (_, rows) = ArrowTables.ReadParquet(bundle.TablePath("age_effects")!);
        Assert.Multiple(() =>
        {
            Assert.That(rows, Has.Count.EqualTo(3));
            Assert.That(rows.Select(r => r["effect_kind"]), Is.EqualTo(new[] { "slope", "stage_contrast", "stage_contrast" }));
            Assert.That(rows[0]["stage_pair"], Is.Null);
            Assert.That(rows[1]["model_form"], Is.Null);
            Assert.That(rows[1]["age_centre_years"], Is.Null);
            Assert.That(rows[1]["reference_lifespan_years"], Is.EqualTo(3.0));
        });
    }

    /// <summary>An empty key cell is a value of the key. A slope's <c>stage_pair</c> is always empty, so skipping such a row, as
    /// Python 0.32.0 did, would leave every slope's key unchecked.</summary>
    [Test]
    public void TwoRowsForOneEffectAreRefusedThoughTheirKeyHasEmptyCells()
    {
        void Refused(string table, params Dictionary<string, string>[] rows) =>
            Assert.That(() => Deliver(table, rows), Throws.InstanceOf<IngestException>().With.Message.Contains("duplicate key"), table);
        Refused("age_effects", Slope(), With(Slope(), ("beta", "1")));
        Refused("age_effects", Contrast(), With(Contrast(), ("beta", "1")));
        Refused("age_effect_refusals", Refusal(), Refusal("no_life_course"));
        Refused("age_effect_meta", Meta(), With(Meta(), ("beta_meta", "1")));
        Assert.That(() => Deliver("age_effect_meta", Meta(), Meta("stage_contrast", "young_adult|old"), Meta("stage_contrast", "middle_age|old")), Throws.Nothing,
            "a slope and each stage pair pool apart");
    }

    private static IEnumerable<TestCaseData> BrokenRules()
    {
        TestCaseData Case(string table, Dictionary<string, string> row, string rule) => new TestCaseData(table, row, rule).SetName($"{table}: {rule}");
        yield return Case("age_effects", With(Slope(), ("effect_kind", "rate")), "`effect_kind` is `slope` or `stage_contrast`");
        yield return Case("age_effect_refusals", With(Refusal(), ("effect_kind", "rate")), "`effect_kind` is `slope` or `stage_contrast`");
        foreach (var column in new[] { "stage_pair", "numerator", "denominator" })
        {
            yield return Case("age_effects", With(Contrast(), (column, "")), $"a `stage_contrast` has a `{column}`");
            yield return Case("age_effects", With(Slope(), (column, "x")), $"a `slope` has no `{column}`");
        }
        foreach (var column in new[] { "model_form", "age_centre_years" })
        {
            yield return Case("age_effects", With(Slope(), (column, "")), $"a `slope` has `{column}`");
            yield return Case("age_effects", With(Contrast(), (column, column == "model_form" ? "linear" : "1.5")), $"a `stage_contrast` has no `{column}`");
        }
        yield return Case("age_effect_meta", Meta("stage_contrast"), "a `stage_contrast` has a `stage_pair`");
        yield return Case("age_effect_meta", Meta("slope", "young_adult|old"), "a `slope` has no `stage_pair`");
        foreach (var (n, ids) in new[] { ("1", "study 1;study 2"), ("2", "study 1"), ("2", "study 1;study 1"), ("1", "study 1;study 1") })
            yield return new TestCaseData("age_effect_meta", With(Meta(), ("n_datasets", "2"), ("n_studies", n), ("study_ids", ids)), "`n_studies` counts the `study_ids`, each named once")
                .SetName($"age_effect_meta: n_studies {n} with {ids}");
        yield return Case("age_effect_meta", With(Meta(), ("n_studies", "2"), ("study_ids", "study 1;study 2")), "`n_studies` is no more than `n_datasets`");
        foreach (var shared in new[] { "-1", "2" })
            yield return new TestCaseData("age_effect_meta", With(Meta(), ("n_studies_shared", shared)), "`n_studies_shared` is from 0 to `n_studies`")
                .SetName($"age_effect_meta: n_studies_shared {shared} of 1");
        yield return Case("age_effect_refusals", Refusal("fitted"), "`status` is not `fitted`");
        yield return Case("age_effect_refusals", Refusal("fitted_single_peptide"), "`status` is not `fitted`");
    }

    [TestCaseSource(nameof(BrokenRules))]
    public void ARowThatBreaksItsKindsRuleIsRefused(string table, Dictionary<string, string> row, string rule) =>
        Assert.That(() => Deliver(table, row), Throws.InstanceOf<IngestException>().With.Message.Contains(rule));

    /// <summary>Two datasets of one study are one vote, so a pool can hold more datasets than studies.</summary>
    [Test]
    public void APoolCountsItsStudiesApartFromItsDatasets()
    {
        var bundle = Deliver("age_effect_meta", With(Meta(), ("n_datasets", "3"), ("dataset_ids", "PXD1-liver;PXD1-heart;PXD2"), ("n_studies", "2"),
            ("study_ids", "PXD1;PXD2"), ("n_studies_shared", "2"), ("n_datasets_label_free", "3")));
        var (_, rows) = ArrowTables.ReadParquet(bundle.TablePath("age_effect_meta")!);
        Assert.That((rows.Single()["n_studies"], rows.Single()["n_studies_shared"], rows.Single()["n_datasets"]), Is.EqualTo(((object?)2L, (object?)2L, (object?)3L)));
        Assert.That(rows.Single()["study_ids"], Is.EqualTo(new List<object?> { "PXD1", "PXD2" }));
    }

    /// <summary>The statuses are QuantProject's and aging's to add to (D24): one this build never heard of is stored as written.
    /// A dataset-level refusal names no feature and no kind.</summary>
    [Test]
    public void AnyStatusIsStoredAsWritten()
    {
        var level = With(Refusal("no_age_metadata"), ("effect_kind", ""), ("feature_type", ""), ("feature_id", ""), ("model_form", ""));
        var unoriented = With(Refusal("not_estimable:unoriented"), ("effect_kind", "stage_contrast"), ("model_form", ""), ("numerator", "condition=B"), ("denominator", "condition=A"));
        var bundle = Deliver("age_effect_refusals", Refusal("a status:of 2027"), level, unoriented);
        var (_, rows) = ArrowTables.ReadParquet(bundle.TablePath("age_effect_refusals")!);
        Assert.Multiple(() =>
        {
            Assert.That(rows.Select(r => r["status"]), Is.EqualTo(new[] { "a status:of 2027", "no_age_metadata", "not_estimable:unoriented" }));
            Assert.That(rows[0]["status_detail"], Is.EqualTo("2 ages: 3 and 24 months (young_adult, old)"));
            Assert.That(rows[1]["effect_kind"], Is.Null);
        });
    }

    // --- the catalog ----------------------------------------------------------------------------------------------------

    /// <summary>The fixture deposit, as a rat's: the rows above are.</summary>
    private BundleRef Search()
    {
        var instance = Path.Combine(_root, "instance-" + Guid.NewGuid().ToString("N")[..8]);
        foreach (var file in Directory.EnumerateFiles(DataPaths.Instance, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(instance, Path.GetRelativePath(DataPaths.Instance, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }
        foreach (var (path, human, rat) in new[] { ("manifest.yaml", "NCBITaxon:9606", "NCBITaxon:10116"),
            ("work_root/run_test/PXD999999/02_fetch/metadata/PXD999999.sdrf.tsv", "Homo sapiens", "Rattus norvegicus") })
        {
            var file = Path.Combine(instance, path);
            var text = File.ReadAllText(file);
            Assert.That(text, Does.Contain(human), path);
            File.WriteAllText(file, text.Replace(human, rat));
        }
        return BundleRef.Load(Ingester.Ingest(Path.Combine(instance, "manifest.yaml"), "PXD999999", Path.Combine(_root, "search")).BundlePath);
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

    /// <summary>A rat's slope of -2 per decade, over a 3-year life, is -0.06 per tenth of that life. A contrast is a difference,
    /// not a rate, so it is not in the view.</summary>
    [Test]
    public void ASlopeIsReadPerTenthOfItsSpeciesLifespanAndAContrastIsNot()
    {
        var study = Deliver("age_effects", Slope(), Contrast(), With(Slope("P99999"), ("ci_low", ""), ("ci_high", "")));
        var catalog = Path.Combine(_root, "c.duckdb");
        CatalogBuilder.BuildCatalog([Search()], catalog, studyBundles: [study]);
        var rows = Rows(catalog, "SELECT feature_id, beta, beta_per_tenth_lifespan, se_per_tenth_lifespan, ci_low_per_tenth_lifespan, ci_high_per_tenth_lifespan "
            + "FROM age_effects_by_lifespan ORDER BY feature_id");
        Assert.Multiple(() =>
        {
            Assert.That(Rows(catalog, "SELECT count(*) FROM age_effects").Single()[0], Is.EqualTo(3L));
            Assert.That(rows.Select(r => r[0]), Is.EqualTo(new[] { "P12345", "P99999" }), "the two slopes alone");
            Assert.That(rows[0].Skip(1).Select(v => Math.Round((double)v!, 9)), Is.EqualTo(new[] { -2, -0.06, 0.015, -0.09, -0.03 }));
            Assert.That(rows[1][4], Is.Null);
            Assert.That(Rows(catalog, "SELECT rows, kind FROM catalog_tables WHERE table_name = 'age_effects_by_lifespan'").Single(), Is.EqualTo(new object[] { 2L, "view" }));
        });
        var empty = Path.Combine(_root, "empty.duckdb");
        CatalogBuilder.BuildCatalog([Search()], empty);
        Assert.That(Rows(empty, "SELECT count(*) FROM age_effects_by_lifespan").Single()[0], Is.Zero, "a catalog with no delivery has it, empty");
    }

    private CatalogResult BuildWith(StudyBundleRef study) =>
        CatalogBuilder.BuildCatalog([Search()], Path.Combine(_root, Guid.NewGuid().ToString("N")[..8] + ".duckdb"), studyBundles: [study]);

    private static readonly (string Column, string Value)[] Mouse = [("organism", "NCBITaxon:10090")];

    /// <summary>G166: an effect its dataset could not have given refuses the build, naming the dataset and what is wrong with it.</summary>
    [Test]
    public void TheBuildRefusesAnEffectItsDatasetCouldNotHaveGiven()
    {
        void Refused(string table, Dictionary<string, string> row, string check, string example) =>
            Assert.That(() => BuildWith(Deliver(table, row)), Throws.InstanceOf<CatalogException>().With.Message.Contains(check).And.Message.Contains($"e.g. {example}"), check);
        Refused("age_effects", With(Slope(), Mouse), "aging.age_effects.organism is its datasets' own", "PXD999999 NCBITaxon:10090");
        Refused("age_effect_refusals", With(Refusal(), Mouse), "aging.age_effect_refusals.organism is its datasets' own", "PXD999999 NCBITaxon:10090");
        Refused("age_effect_meta", With(Meta(), Mouse), "aging.age_effect_meta.organism is its datasets' own", "PXD999999 NCBITaxon:10090");
        Refused("age_effect_meta", With(Meta(), ("n_datasets", "2"), ("dataset_ids", "PXD999999;PXD000001"), ("n_datasets_label_free", "2")),
            "aging.age_effect_meta.organism is its datasets' own", "PXD000001 NCBITaxon:10116");
        Refused("age_effects", With(Slope(), ("n_samples", "3")), "aging.age_effects.n_samples is at most the dataset's assays", "PXD999999 3");
    }

    /// <summary>Only a table the delivery fills is checked: a check that nothing could fail would vouch for rows nobody sent.</summary>
    [Test]
    public void AnEffectsChecksAreRunOnlyOnWhatWasDelivered()
    {
        List<string> Checks(StudyBundleRef study) => BuildWith(study).Checks.Where(c => c.Kind == "study-effect").Select(c => c.Name).ToList();
        Assert.That(Checks(Deliver("age_effects", Slope(), Contrast())),
            Is.EqualTo(new[] { "aging.age_effects.organism is its datasets' own", "aging.age_effects.n_samples is at most the dataset's assays" }));
        Assert.That(Checks(Deliver("age_effect_meta", Meta())), Is.EqualTo(new[] { "aging.age_effect_meta.organism is its datasets' own" }));
        Assert.That(Checks(Deliver("age_effect_refusals", Refusal())), Is.EqualTo(new[] { "aging.age_effect_refusals.organism is its datasets' own" }));
    }

    // --- which delivery ---------------------------------------------------------------------------------------------------

    /// <summary>A copy of a delivery, as another datarepo would have left it: a later one, of another layer version.</summary>
    private static StudyBundleRef Later(StudyBundleRef delivery, string id, string version)
    {
        var to = Path.Combine(Path.GetDirectoryName(delivery.Path)!, id);
        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(delivery.Path)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        var json = Path.Combine(to, "study.json");
        File.WriteAllText(json, File.ReadAllText(json).Replace(delivery.BundleId, id).Replace("\"layer_version\": \"0.8.0\"", $"\"layer_version\": \"{version}\"")
            .Replace(delivery.WrittenUtc, "2099-01-01T00:00:00+00:00"));
        return StudyBundleRef.Load(to);
    }

    /// <summary>G168: while an instance moves between releases its store holds both layer versions, and each program takes its own.</summary>
    [Test]
    public void TheNewestDeliveryIsTheNewestThisBuildCanLoad()
    {
        var older = Deliver("age_effects", Slope());
        var own = Later(older, "0000000000000001", "0.8.0");
        var newer = Later(own, "0000000000000002", "0.9.0");
        var store = Path.Combine(_root, "store");
        Assert.That(CatalogBuilder.DiscoverStudyBundles(store, "aging").Select(d => d.BundleId), Is.EqualTo(new[] { older.BundleId, own.BundleId, newer.BundleId }));
        Assert.That(CatalogBuilder.SelectStudyBundles(store, latest: ["aging"]).Single().BundleId, Is.EqualTo(own.BundleId));
        Assert.That(CatalogBuilder.SelectStudyBundles(store, new Dictionary<string, string> { ["aging"] = newer.BundleId }).Single().BundleId, Is.EqualTo(newer.BundleId),
            "a pin is taken at its word, and the build refuses it");
    }

    /// <summary>With none it can load, it takes the newest, so that the build's own refusal says what to do.</summary>
    [Test]
    public void WithNoDeliveryItCanLoadTheBuildRefusesTheNewest()
    {
        var newer = Later(Deliver("age_effects", Slope()), "0000000000000002", "0.9.0");
        Directory.Delete(CatalogBuilder.DiscoverStudyBundles(Path.Combine(_root, "store"), "aging")[0].Path, true);
        var taken = CatalogBuilder.SelectStudyBundles(Path.Combine(_root, "store"), latest: ["aging"]).Single();
        Assert.That(taken.BundleId, Is.EqualTo(newer.BundleId));
        Assert.That(() => BuildWith(taken), Throws.InstanceOf<CatalogException>().With.Message.Contains(
            "study bundle 0000000000000002 was written against aging 0.9.0, and this build carries 0.8.0").And.Message.Contains("re-run `datarepo study`"));
        Assert.That(CatalogBuilder.NewestDelivery("a layer this build does not carry", [taken]), Is.SameAs(taken));
    }

    private static string Datarepo(params string[] argv)
    {
        var (stdout, oldOut) = (new StringWriter(), Console.Out);
        Console.SetOut(stdout);
        try
        {
            Assert.That(PXReprise.DataCli.Cli.Run(argv), Is.Zero);
            return stdout.ToString().Replace("\r\n", "\n");
        }
        finally
        {
            Console.SetOut(oldOut);
        }
    }

    /// <summary>A delivery passed over is said, also by a build that finds its catalog unchanged: an older fit is being served.</summary>
    [Test]
    public void ABuildSaysWhichNewerDeliveryItPassedOver()
    {
        var search = Search();
        var own = Deliver("age_effects", Slope());
        Later(own, "0000000000000002", "0.9.0");
        Directory.Move(Path.Combine(_root, "store", "_study"), Path.Combine(_root, "search", "_study"));
        var manifest = Directory.EnumerateFiles(Directory.EnumerateDirectories(_root, "instance-*").Single(), "manifest.yaml").Single();
        string Build(params string[] options) =>
            Datarepo(["build", manifest, search.DatasetId, "--store", Path.Combine(_root, "search"), "--out", Path.Combine(_root, "c.duckdb"), .. options]);

        const string Note = "note     study layer 'aging': delivery 0000000000000002 is newer and was not loaded. It is of layer version 0.9.0, and this build carries 0.8.0\n";
        var first = Build("--study-latest", "aging");
        Assert.That(first, Does.StartWith(Note).And.Contain($"bundle {own.BundleId}  (0.8.0)"));
        Assert.That(Build("--study-latest", "aging"), Does.StartWith(Note).And.Contain("unchanged:"));
        Assert.That(Build("--study", "aging=" + own.BundleId), Does.Not.Contain("is newer"), "one pinned is not asked for its newest");
        Assert.That(Build("--overwrite"), Does.Contain($"--study aging={own.BundleId} to include it"), "the one on offer is one it can load");
    }

    /// <summary>The build re-checks the key on what it loaded: two slopes alike, whose stage pair is empty, refuse it.</summary>
    [Test]
    public void TheBuildRefusesTwoSlopesForOneEffect()
    {
        var study = Deliver("age_effects", Slope(), Contrast());
        var path = study.TablePath("age_effects")!;
        var (_, rows) = ArrowTables.ReadParquet(path);
        ArrowTables.WriteParquet(ArrowTables.FromRows("age_effects", Columns("age_effects"), [.. rows, rows[0]]), path);
        Assert.That(() => CatalogBuilder.BuildCatalog([Search()], Path.Combine(_root, "c.duckdb"), studyBundles: [study]),
            Throws.InstanceOf<CatalogException>().With.Message.Contains("aging.age_effects (dataset_id"));
    }
}
