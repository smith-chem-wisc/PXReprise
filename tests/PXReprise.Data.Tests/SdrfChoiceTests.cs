using System.Text.Json.Nodes;
using PXReprise.Bundle;
using PXReprise.Ingest;
using PXReprise.Ingest.Sources;

namespace PXReprise.Data.Tests;

/// <summary>Which SDRF describes the samples (G107, PXR-R22): the instance owner's <c>operator_sdrf</c>, else the SDRF
/// the search's design came from (sha256-checked), else the deposit's <c>metadata/</c> SDRF.</summary>
/// <remarks>Built on this repository's test dataset (two runs) with PXReprise's design mocks
/// (<c>Fixtures/design-labels</c>): <c>A_one_file_per_sample</c> (samples all_1, all_2, one file each) and
/// <c>B_one_sample_two_fractions</c> (one sample, both files). Each test names the class of input it covers.</remarks>
public class SdrfChoiceTests
{
    private const string Accession = "PXD999999";
    private const string RunA = "QE-002106_GM1_a";
    private const string RunB = "QE-002107_GM1_b";
    private string _root = "";

    private string Manifest => Path.Combine(_root, "manifest.yaml");
    private string Store => Path.Combine(_root, "store");
    private string SearchDir => Path.Combine(_root, "work_root", "run_test", Accession, "04_search");
    private string Results => Path.Combine(SearchDir, "mm", "Task3SearchTask");

    private static string RepoRoot() => DataPaths.Root;

    [SetUp]
    public void CopyTheTestDataset()
    {
        _root = Path.Combine(Path.GetTempPath(), "datarepo-sdrfchoice-" + Guid.NewGuid().ToString("N"));
        var from = DataPaths.Instance;
        foreach (var dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(_root, Path.GetRelativePath(from, dir)));
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(_root, Path.GetRelativePath(from, file)));
    }

    [TearDown]
    public void RemoveTheCopy()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private void Design(string variant)
    {
        var from = Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "design-labels", variant);
        foreach (var file in Directory.EnumerateFiles(from))
            File.Copy(file, Path.Combine(Results, Path.GetFileName(file)), overwrite: true);
    }

    /// <summary>An SDRF in the real grammar: one label-free row per (source name, data file), with an age characteristic
    /// and a factor value.</summary>
    private string WriteSdrf(string name, params (string Source, string Age, string File)[] rows)
    {
        var path = Path.Combine(_root, "curated", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var lines = new List<string> { "source name\tcharacteristics[organism]\tcharacteristics[age]\tassay name\tcomment[label]\tcomment[data file]\tfactor value[age]" };
        lines.AddRange(rows.Select(r => $"{r.Source}\tHomo sapiens\t{r.Age}\t{r.File}\tNT=label free sample;AC=MS:1002038\t{r.File}.raw\t{r.Age}"));
        File.WriteAllText(path, string.Join("\n", lines) + "\n", new System.Text.UTF8Encoding(false));
        return path;
    }

    private string TwoSamples(string name = "operator.sdrf.tsv") => WriteSdrf(name, ("donor A", "24M", RunA), ("donor B", "3M", RunB));

    private void NameOperatorSdrf(string path)
    {
        var text = File.ReadAllText(Manifest);
        var anchor = "    flags: [low_id_rate, no_design_file]\n";
        Assert.That(text, Does.Contain(anchor), "the fixture manifest changed; find the PXD999999 entry another way");
        File.WriteAllText(Manifest, text.Replace(anchor, anchor + $"    operator_sdrf: '{path.Replace("'", "''")}'\n"), new System.Text.UTF8Encoding(false));
    }

    private void RecordDesignSdrf(string source, string path, string? sha256 = null)
    {
        var provenancePath = Path.Combine(SearchDir, "provenance.json");
        var doc = JsonNode.Parse(File.ReadAllText(provenancePath))!.AsObject();
        doc["experimental_design"] = new JsonObject
        {
            ["source"] = source,
            ["sdrf"] = path,
            ["sdrf_sha256"] = sha256 ?? BundleWriter.Sha256File(path),
            ["sdrf_origin"] = @"E:\somewhere\the-original.sdrf.tsv",
        };
        File.WriteAllText(provenancePath, doc.ToJsonString(), new System.Text.UTF8Encoding(false));
    }

    private IngestResult Ingest(IngestRules rules = IngestRules.Current) =>
        Ingester.Ingest(Manifest, Accession, Store, rules: rules, overwrite: true);

    private static List<Row> Rows(IngestResult result, string table)
    {
        var path = Path.Combine(result.BundlePath, table + ".parquet");
        return File.Exists(path) ? ArrowTables.ReadParquet(path).Rows : [];
    }

    private static JsonNode BundleJson(IngestResult result) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(result.BundlePath, BundleWriter.ManifestName)))!;

    private static List<string> Characteristics(IngestResult result) =>
        Rows(result, "sample_characteristics").Select(r => $"{r["sample_id"]}|{r["name"]}|{r["value"]}").Order(StringComparer.Ordinal).ToList();

    private static string? SdrfSource(IngestResult result) =>
        BundleJson(result)["sources"]!.AsArray().FirstOrDefault(s => (string?)s!["role"] == "sdrf")?["bundle_path"]?.GetValue<string>();

    // ---------------------------------------------------------------- G107: operator_sdrf

    [Test]
    public void AnOperatorSdrfIsReadForItsCharacteristicsOnly()
    {
        Design("A_one_file_per_sample");
        NameOperatorSdrf(TwoSamples());
        var result = Ingest();
        Assert.Multiple(() =>
        {
            Assert.That(Rows(result, "samples").Select(r => (string)r["source_name"]!).Order(), Is.EqualTo(new[] { "donor A", "donor B" }));
            Assert.That(Characteristics(result), Does.Contain($"{Accession}:donor A|characteristics[age]|24M"));
            Assert.That(Characteristics(result).Where(c => c.Contains("factor value[")), Is.Empty, "a curated SDRF's grouping is the question's");
            Assert.That(SdrfSource(result), Is.EqualTo("sources/operator.sdrf.tsv"), "the file is a source of the bundle");
            Assert.That((string?)BundleJson(result)["sdrf"]!["chosen_by"], Is.EqualTo("operator_sdrf"));
            Assert.That(result.Findings.Select(f => f["code"]), Does.Not.Contain("no_sdrf").And.Not.Contain("sdrf_unmatched"));
        });
    }

    /// <summary>The path is not content (it is site-specific); the bytes are.</summary>
    [Test]
    public void TheBundleIdHashesTheOperatorSdrfsBytesNotItsPath()
    {
        Design("A_one_file_per_sample");
        NameOperatorSdrf(TwoSamples("first.sdrf.tsv"));
        var first = Ingest();
        var moved = Path.Combine(_root, "elsewhere", "second.sdrf.tsv");
        Directory.CreateDirectory(Path.GetDirectoryName(moved)!);
        File.Copy(Path.Combine(_root, "curated", "first.sdrf.tsv"), moved);
        File.WriteAllText(Manifest, File.ReadAllText(Manifest).Replace(Path.Combine(_root, "curated", "first.sdrf.tsv"), moved));
        var same = Ingest();
        File.AppendAllText(moved, "\n");
        var changed = Ingest();
        Assert.Multiple(() =>
        {
            Assert.That(same.BundleId, Is.EqualTo(first.BundleId), "same bytes under another path and name");
            Assert.That(changed.BundleId, Is.Not.EqualTo(first.BundleId), "other bytes");
        });
    }

    [Test]
    public void AnOperatorSdrfWinsOverTheSearchsOwn()
    {
        Design("A_one_file_per_sample");
        RecordDesignSdrf("question", WriteSdrf("question.sdrf.tsv", ("q A", "1M", RunA), ("q B", "2M", RunB)));
        NameOperatorSdrf(TwoSamples());
        var result = Ingest();
        Assert.That(Rows(result, "samples").Select(r => (string)r["source_name"]!).Order(), Is.EqualTo(new[] { "donor A", "donor B" }));
    }

    /// <summary>Every way an SDRF can describe other samples than the search's.</summary>
    [TestCase("A_one_file_per_sample", "one source name", "holds files of design samples")]
    [TestCase("B_one_sample_two_fractions", "two source names", "is split over source names")]
    [TestCase("A_one_file_per_sample", "a missing row", "no row for searched file")]
    [TestCase("A_one_file_per_sample", "a doubled row", "several rows for")]
    [TestCase(null, "no design", "no ExperimentalDesign.tsv")]
    public void AnOperatorSdrfThatGroupsOtherwiseIsRefused(string? design, string shape, string message)
    {
        if (design is not null) Design(design);
        var path = shape switch
        {
            "one source name" => WriteSdrf("x.sdrf.tsv", ("donor", "24M", RunA), ("donor", "24M", RunB)),
            "a missing row" => WriteSdrf("x.sdrf.tsv", ("donor A", "24M", RunA)),
            "a doubled row" => WriteSdrf("x.sdrf.tsv", ("donor A", "24M", RunA), ("donor A", "24M", RunA), ("donor B", "3M", RunB)),
            _ => TwoSamples("x.sdrf.tsv"),
        };
        NameOperatorSdrf(path);
        Assert.That(() => Ingest(), Throws.TypeOf<IngestException>().With.Message.Contains(message).And.Message.Contains("x.sdrf.tsv"));
    }

    [Test]
    public void ASampleOfTwoFractionsIsOneSourceName()
    {
        Design("B_one_sample_two_fractions");
        NameOperatorSdrf(WriteSdrf("x.sdrf.tsv", ("donor", "24M", RunA), ("donor", "24M", RunB)));
        Assert.That(Rows(Ingest(), "samples").Select(r => (string)r["source_name"]!), Is.EqualTo(new[] { "donor" }));
    }

    [Test]
    public void AMissingOperatorSdrfIsRefused()
    {
        NameOperatorSdrf(Path.Combine(_root, "curated", "nowhere.sdrf.tsv"));
        Assert.That(() => Ingest(), Throws.TypeOf<IngestException>().With.Message.Contains("no file there"));
    }

    [Test]
    public void AnOperatorSdrfThatIsNotAPathIsRefusedByTheManifest()
    {
        var text = File.ReadAllText(Manifest);
        File.WriteAllText(Manifest, text.Replace("    flags: [low_id_rate, no_design_file]\n", "    flags: [low_id_rate, no_design_file]\n    operator_sdrf: 3\n"));
        Assert.That(() => PXReprise.Ingest.Manifest.Load(Manifest), Throws.TypeOf<ManifestException>().With.Message.Contains("operator_sdrf"));
    }

    // ---------------------------------------------------------------- PXR-R23: pooled assays (schema 0.0.16)

    private const string Pooled = $"{Accession}:design:all_1";

    /// <summary>A design sample of two fractions that is one SDRF sample's files: its values have a sample to belong to.</summary>
    [Test]
    public void ASampleOfSeveralFilesThatIsOneSdrfSamplesIsAPooledAssay()
    {
        Design("B_one_sample_two_fractions");
        NameOperatorSdrf(WriteSdrf("x.sdrf.tsv", ("donor", "24M", RunA), ("donor", "24M", RunB)));
        var result = Ingest();
        var assays = Rows(result, "assays");
        var pooled = assays.Single(a => (string)a["assay_id"]! == Pooled);
        var quants = Rows(result, "quant_values");
        var occupancy = Rows(result, "ptm_stoichiometry");
        Assert.Multiple(() =>
        {
            Assert.That(pooled["assay_kind"], Is.EqualTo("design_sample"));
            Assert.That(pooled["run_id"], Is.Null, "a pooled sample has no single run");
            Assert.That(pooled["sample_id"], Is.EqualTo($"{Accession}:donor"));
            Assert.That(pooled["design_label"], Is.EqualTo("all_1"));
            Assert.That(assays.Where(a => (string)a["assay_kind"]! == "run").Select(a => a["run_id"]),
                Is.EquivalentTo(new[] { $"{Accession}:{RunA}", $"{Accession}:{RunB}" }), "the runs keep their own assays");
            Assert.That(Rows(result, "assay_runs").Select(r => $"{r["assay_id"]}|{r["run_id"]}|{r["fraction"]}|{r["technical_replicate"]}"),
                Is.EquivalentTo(new[] { $"{Pooled}|{Accession}:{RunA}|1|1", $"{Pooled}|{Accession}:{RunB}|2|1" }));
            var protein = quants.Where(q => (string)q["feature_type"]! == "protein_group").ToList();
            Assert.That(protein, Is.Not.Empty);
            Assert.That(protein.Select(q => q["assay_id"]).Distinct(), Is.EqualTo(new[] { Pooled }), "protein values are the sample's");
            Assert.That(quants.Where(q => (string)q["feature_type"]! == "peptidoform").Select(q => q["assay_id"]),
                Has.None.EqualTo(Pooled), "no peptide value names a pooled assay");
            Assert.That(occupancy, Is.Not.Empty);
            Assert.That(occupancy.Select(o => $"{o["assay_id"]}|{o["denominator_grouping"]}").Distinct(), Is.EqualTo(new[] { $"{Pooled}|sample_group" }));
            Assert.That(result.Findings.Select(f => f["code"]), Does.Not.Contain("sample_quant_not_stored"));
            Assert.That((string?)BundleJson(result)["protein_group_columns"]!["pooled_samples"]!["all_1"]!["assay_id"], Is.EqualTo(Pooled));
        });
    }

    /// <summary>A catalog over a pooled bundle holds the pooled assay and its files, and counts its values.</summary>
    [Test]
    public void ACatalogCountsAndHoldsAPooledSample()
    {
        Design("B_one_sample_two_fractions");
        NameOperatorSdrf(WriteSdrf("x.sdrf.tsv", ("donor", "24M", RunA), ("donor", "24M", RunB)));
        Ingest();
        var manifest = PXReprise.Ingest.Manifest.Load(Manifest);
        var bundles = PXReprise.Catalog.CatalogBuilder.SelectBundles(manifest, [Accession], Store);
        var (artefacts, checks) = PXReprise.Catalog.CatalogBuilder.SelectArtefacts(Store, bundles);
        var built = PXReprise.Catalog.CatalogBuilder.BuildCatalog(bundles, Path.Combine(_root, "catalog.duckdb"),
            instance: manifest.Instance, artefacts: artefacts, engineChecks: checks, manifest: manifest);
        object? One(string sql) => PXReprise.Catalog.CatalogBuilder.RunQuery(built.Path, sql).Rows.Single()[0];
        Assert.Multiple(() =>
        {
            Assert.That(built.FailedChecks, Is.Empty);
            Assert.That(One("SELECT n_quant_values FROM dataset_overview"), Is.EqualTo(One("SELECT count(*) FROM quant_values")),
                "pooled values are counted");
            Assert.That(One($"SELECT count(*) FROM quant_values WHERE assay_id = '{Pooled}'"), Is.GreaterThan(0L));
            Assert.That(One($"SELECT count(*) FROM assay_runs WHERE assay_id = '{Pooled}'"), Is.EqualTo(2L));
            Assert.That(One("SELECT count(*) FROM assays WHERE assay_kind = 'run'"), Is.EqualTo(2L), "two runs, counted as runs");
        });
    }

    /// <summary>DATAREPO-P32: the ptmQtl engines read a pooled sample of fractions as one S4 sample, its runs combined
    /// into it and its cells under the sample's key.</summary>
    [Test]
    public void ThePtmQtlEnginesReadAPooledSampleAsOneSample()
    {
        Design("B_one_sample_two_fractions");
        NameOperatorSdrf(WriteSdrf("x.sdrf.tsv", ("donor", "24M", RunA), ("donor", "24M", RunB)));
        var result = Ingest();
        // The fixture's two pooled cells are on level-2D sites, which S1 leaves out; here they are made level 1.
        var sitesPath = Path.Combine(result.BundlePath, "ptm_sites.parquet");
        var siteRows = ArrowTables.ReadParquet(sitesPath).Rows;
        foreach (var s in siteRows) s["best_ambiguity_level"] = "1";
        ArrowTables.WriteParquet(ArrowTables.FromRows("ptm_sites", siteRows.Cast<IReadOnlyDictionary<string, object?>>().ToList()), sitesPath);
        // The fixture's task file names no digestion; ptmQtl D60 refuses a search whose protease is unknown, so this
        // copy gets a real search task's DigestionParams lines.
        File.AppendAllText(Path.Combine(result.BundlePath, "sources", "3_SearchTask.toml"),
            "\n[CommonParameters.DigestionParams]\nSearchModeType = \"Full\"\nProtease = \"trypsin\"\n");
        var (dataset, counts) = PXReprise.Runner.PtmQtlBundle.Read(PXReprise.Catalog.BundleRef.Load(result.BundlePath), enriched: false);
        var sample = $"{Accession}:donor";
        var eligible = Rows(result, "ptm_stoichiometry").Count(o => (string)o["assay_id"]! == Pooled);
        // D40: the fixture's search is up to 1.1.14, so S7 keeps target PSMs with q-value and notch at or below 0.01
        // and a resolved notch; the pooled sample's depth counts both of its files' PSMs.
        static bool Kept(Row p) => (string)p["target_decoy"]! == "target" && p["q_value"] is double q && q <= 0.01
            && (p["q_value_notch"] is not double n || n <= 0.01) && p["notch_ambiguous"] is not true;
        var kept = Rows(result, "psms").Where(Kept).GroupBy(p => (string)p["run_id"]!).ToDictionary(g => g.Key, g => (long)g.Count());
        Assert.Multiple(() =>
        {
            Assert.That(counts["P32 pooled samples read"], Is.EqualTo(1));
            Assert.That(dataset.RunToSample[$"{Accession}:{RunA}"], Is.EqualTo(sample));
            Assert.That(dataset.RunToSample[$"{Accession}:{RunB}"], Is.EqualTo(sample));
            Assert.That(dataset.Occupancy.Select(c => c.Run).Distinct(), Is.EqualTo(new[] { sample }));
            Assert.That(dataset.Occupancy, Has.Count.EqualTo(eligible).And.Count.GreaterThan(0));
            Assert.That(dataset.IdentificationFilter, Is.EqualTo("QValueAndNotch"));
            // D101: a level-2D PSM names two proteins and one clear form; the fixture has them, and each is placed or left.
            Assert.That(counts["shared-peptide observations (D101, site-trait counts only)"], Is.EqualTo(dataset.SharedObservations.Count).And.EqualTo(2));
            Assert.That(dataset.TargetPsms, Is.EquivalentTo(kept));
            Assert.That(kept.Keys, Is.EquivalentTo(new[] { $"{Accession}:{RunA}", $"{Accession}:{RunB}" }), "both files have kept PSMs");
            Assert.That(PXReprise.Runner.PtmQtlCore.Depth(dataset), Is.EquivalentTo(new Dictionary<string, double>
            {
                [sample] = Math.Log2(kept.Values.Sum()),
            }));
        });
    }

    /// <summary>The same sample whose files are two SDRF samples' has no sample to belong to, and stays left out.</summary>
    [Test]
    public void ASampleOfSeveralFilesOverTwoSdrfSamplesIsLeftOut()
    {
        Design("B_one_sample_two_fractions");
        var result = Ingest();  // the deposit's metadata SDRF: one sample per file
        Assert.Multiple(() =>
        {
            Assert.That(Rows(result, "assays").Select(a => a["assay_kind"]).Distinct(), Is.EqualTo(new[] { "run" }));
            Assert.That(Rows(result, "assay_runs"), Is.Empty);
            Assert.That(Rows(result, "quant_values").Where(q => (string)q["feature_type"]! == "protein_group"), Is.Empty);
            var finding = result.Findings.Single(f => (string)f["code"]! == "sample_quant_not_stored");
            Assert.That((string)finding["message"]!, Does.Contain("its files are 2 SDRF samples'"));
        });
    }

    /// <summary>A sample of one file stays on its run's assay, which says the design placed it.</summary>
    [Test]
    public void ASampleOfOneFileKeepsItsRunsAssayWithItsLabel()
    {
        Design("A_one_file_per_sample");
        NameOperatorSdrf(TwoSamples());
        var assays = Rows(Ingest(), "assays");
        Assert.Multiple(() =>
        {
            Assert.That(assays.Select(a => $"{a["run_id"]}|{a["assay_kind"]}|{a["design_label"]}"), Is.EquivalentTo(new[]
            {
                $"{Accession}:{RunA}|run|all_1", $"{Accession}:{RunB}|run|all_2",
            }));
        });
    }

    [Test]
    public void APerRunTableLabelsNoAssay()
    {
        var assays = Rows(Ingest(), "assays");
        Assert.That(assays.Select(a => $"{a["assay_kind"]}|{a["design_label"]}"), Is.EqualTo(new[] { "run|", "run|" }));
    }

    // ---------------------------------------------------------------- PXR-R22: the SDRF the search's design came from

    [TestCase("question", false)]
    [TestCase("deposit", true)]
    public void TheSdrfTheDesignCameFromIsRead(string source, bool factorValuesKept)
    {
        RecordDesignSdrf(source, WriteSdrf("design.sdrf.tsv", ("q A", "1M", RunA), ("q B", "2M", RunB)));
        var result = Ingest();
        var factors = Characteristics(result).Where(c => c.Contains("factor value[")).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(Rows(result, "samples").Select(r => (string)r["source_name"]!).Order(), Is.EqualTo(new[] { "q A", "q B" }));
            Assert.That(factors, factorValuesKept ? Is.Not.Empty : Is.Empty);
            Assert.That((string?)BundleJson(result)["sdrf"]!["chosen_by"], Is.EqualTo($"experimental_design ({source})"));
            Assert.That((string?)BundleJson(result)["sdrf"]!["sdrf_origin"], Is.EqualTo(@"E:\somewhere\the-original.sdrf.tsv"), "recorded, never read");
        });
    }

    /// <summary>The seven of PXReprise 052: aging corrected the file after the search, so it is not the search's record.</summary>
    [Test]
    public void ADesignSdrfEditedAfterTheSearchIsRefused()
    {
        var path = WriteSdrf("design.sdrf.tsv", ("q A", "1M", RunA), ("q B", "2M", RunB));
        RecordDesignSdrf("question", path);
        File.AppendAllText(path, "\n");
        Assert.That(() => Ingest(), Throws.TypeOf<IngestException>()
            .With.Message.Contains("design.sdrf.tsv").And.Message.Contains("not the file the search read").And.Message.Contains("operator_sdrf"));
    }

    [Test]
    public void APxrepriseDefaultDesignReadsTheMetadataSdrfAsBefore()
    {
        var before = Ingest();
        RecordDesignSdrf("pxreprise_default", WriteSdrf("default.sdrf.tsv", ("q A", "1M", RunA), ("q B", "2M", RunB)));
        var after = Ingest();
        Assert.Multiple(() =>
        {
            Assert.That(Rows(after, "samples").Select(r => (string)r["source_name"]!).Order(),
                Is.EqualTo(Rows(before, "samples").Select(r => (string)r["source_name"]!).Order()));
            Assert.That((string?)BundleJson(after)["sdrf"]!["chosen_by"], Is.EqualTo("metadata"));
        });
    }

    [Test]
    public void Python0320ReadsTheMetadataSdrfWhateverIsNamed()
    {
        // No design overlay: 0.32.0 had no sample mode, and under it the operator SDRF is never read to be checked.
        var before = Ingest(IngestRules.Python0320);
        NameOperatorSdrf(TwoSamples());
        RecordDesignSdrf("question", WriteSdrf("design.sdrf.tsv", ("q A", "1M", RunA), ("q B", "2M", RunB)));
        var after = Ingest(IngestRules.Python0320);
        Assert.That(Rows(after, "samples").Select(r => (string)r["source_name"]!).Order(),
            Is.EqualTo(Rows(before, "samples").Select(r => (string)r["source_name"]!).Order()));
    }
}
