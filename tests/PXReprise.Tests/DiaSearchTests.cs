using System.Text.Json.Nodes;
using MassSpectrometry;
using Omics.Fragmentation;
using Omics.SpectralMatch.MslSpectralLibrary;
using PXReprise.Batch;
using PXReprise.Cli;
using PXReprise.Config;
using PXReprise.Provenance;
using PXReprise.Qc;
using PXReprise.Search;
using Readers.SpectralLibrary;

namespace PXReprise.Tests;

/// <summary>
/// Decision 0072 (PLAN_dia-1 PR-D1): the DIA search mode, offline. The fixtures are cuts of MetaMorpheus 1.1.16's own DIA
/// output (the PXD050610 smoke search, 2026-11-29): its header lines and rows byte for byte, CRLF as it wrote them.
/// </summary>
[NonParallelizable]   // FAKE_MM_* switches are process environment variables
public class DiaSearchTests
{
    private static string Fixture(string name) => Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "mm-1.1.16-dia", name);

    /// <summary>The two runs of the smoke search, as its tables and results.txt name them.</summary>
    private static readonly string[] Runs = { "20200422_Eclipse_DH_150umCap_60min_BH_EXP1_old_1.raw", "20200422_Eclipse_DH_150umCap_60min_BH_EXP1_old_2.raw" };

    private static readonly IReadOnlyDictionary<string, Profile> Shipped = ProfileLoader.LoadDirectory(TestSupport.ProfilesDir);

    // ---------------------------------------------------------------- the profile and its task file

    [Test]
    public void TheDiaProfileRunsMetaMorpheus1116sDiaTaskAloneAndWaitsForTheBatch()
    {
        var p = Shipped["dia@1"];
        Assert.Multiple(() =>
        {
            Assert.That(DiaSearch.IsDia(p), Is.True);
            Assert.That(p.Tasks, Is.EqualTo(new[] { "DiaLibrarySearch" }));
            Assert.That((p.MetaMorpheus, p.QuantMethod, p.Design, p.Status), Is.EqualTo(("1.1.16", "dia", "sdrf", ProfileStatus.Pending)),
                "pending: the batch routes no DIA deposit to it yet");
            Assert.That(p.Accepts.Modes, Is.EqualTo(new[] { Discovery.AcquisitionMode.Dia }));
            Assert.That((p.SpectralLibrary, p.MatchBetweenRuns, p.ProbeSearch, p.WriteSdrf, p.MetaMorpheusSettings), Is.EqualTo((false, false, false, false, (IReadOnlyList<MetaMorpheusSetting>?)null)),
                "MetaMorpheus's own DIA settings: FilterThreshold stays at its 0.01, and no IdentificationFilter is set");
            Assert.That(p.Databases.Values.Select(d => d.Proteome), Is.EqualTo(Shipped["label-free-dda@17"].Databases.Values.Select(d => d.Proteome)),
                "label-free-dda@17's protein databases");
            Assert.That(p.ContaminantFile, Is.EqualTo("MetaMorpheusContaminants_NoUPS.xml"));
            Assert.That(DiaSearch.IsDia(Shipped["label-free-dda@17"]), Is.False);
        });
    }

    // The task file is MetaMorpheus 1.1.16's own CMD -g output; the engine changes its thread count and nothing else.
    [Test]
    public void TheDiaTaskFileIsMetaMorpheusOwnDefaultButTheThreadCount()
    {
        string defaults = File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "mm-1.1.16", "DiaLibrarySearchTask.toml"));
        Assert.That(TaskFiles.FileName(TaskKind.DiaLibrarySearch), Is.EqualTo("DiaLibrarySearchTask.toml"));
        var (text, added) = TaskFiles.Edit(defaults, TaskKind.DiaLibrarySearch, new TaskSettings(12, false, Array.Empty<string>()), new HashSet<(string, string)>());
        var before = defaults.ReplaceLineEndings("\n").Split('\n');
        var after = text.ReplaceLineEndings("\n").Split('\n');
        Assert.Multiple(() =>
        {
            Assert.That(added, Is.Empty);
            Assert.That(text.Contains("\r\n"), Is.EqualTo(defaults.Contains("\r\n")), "the file's own line ends kept");
            Assert.That(after, Has.Length.EqualTo(before.Length), "no line added");
            Assert.That(after.Zip(before).Where(x => x.First != x.Second).Select(x => (x.Second, x.First)),
                Is.EqualTo(new[] { ("MaxThreadsToUsePerFile = 63", "MaxThreadsToUsePerFile = 12") }));
            Assert.That(after, Does.Contain("FilterThreshold = 0.01"));
        });
    }

    [TestCase("tasks = [\"DiaLibrarySearch\", \"Search\"]", "method = \"dia\"", "", "runs alone")]
    [TestCase("tasks = [\"Search\"]", "method = \"dia\"", "", "goes with engine.tasks")]
    [TestCase("tasks = [\"DiaLibrarySearch\"]", "method = \"flashlfq\"", "", "goes with engine.tasks")]
    [TestCase("tasks = [\"DiaLibrarySearch\"]\nspectral_library = true", "method = \"dia\"", "", "engine.spectral_library shapes the DDA tasks")]
    [TestCase("tasks = [\"DiaLibrarySearch\"]", "method = \"dia\"\nmbr = true", "", "[quant] mbr shapes the DDA tasks")]
    [TestCase("tasks = [\"DiaLibrarySearch\"]", "method = \"dia\"", "[metamorpheus_settings.all]\nFilterThreshold = 0.05", "[metamorpheus_settings.all] shapes the DDA tasks")]
    [TestCase("tasks = [\"DiaLibrarySearch\"]", "method = \"dia\"", "[metamorpheus_settings.search]\nWriteDecoys = true", "names a task engine.tasks does not run")]
    [TestCase("tasks = [\"DiaLibrarySearch\"]", "method = \"dia\"", "[metamorpheus_settings.dia_library_search]\nMaxThreadsToUsePerFile = 4", "is written by the engine from other keys")]
    [TestCase("tasks = [\"DiaLibrarySearch\"]\nmetamorpheus = \"1.1.15\"", "method = \"dia\"", "", "needs MetaMorpheus 1.1.16")]
    [TestCase("tasks = [\"DiaLibrarySearch\"]", "method = \"dia\"", "", "accepts acquisition = [\"dia\"] only", "\"dda\"")]
    [TestCase("tasks = [\"DiaLibrarySearch\"]", "method = \"dia\"", "", "accepts acquisition = [\"dia\"] only", "\"dia\", \"dda\"")]
    [TestCase("tasks = [\"DiaLibrarySearch\"]", "method = \"dia\"", "", "accepts acquisition = [\"dia\"] only", "")]
    public void ADiaProfileThatWouldSilentlyIgnoreAKeyIsRefused(string engine, string quant, string extra, string message, string acquisition = "\"dia\"")
    {
        var e = Assert.Throws<ConfigException>(() => ProfileLoader.Load(DiaProfile(engine, quant, extra, acquisition)));
        Assert.That(e!.Message, Does.Contain(message));
    }

    /// <summary>
    /// dia@2 (decision 0148) is dia@1 on MetaMorpheus 1.1.17 and the agingPTM-v12 proteomes, with its DIA task's settings
    /// written out, and nothing else. Lines, not parsed fields. Each setting must reach the task file 1.1.17 itself writes
    /// (CMD -g), and 1.1.16's, which lacks the key, is refused.
    /// </summary>
    [Test]
    public void Dia2IsAt1OnMetaMorpheus1117WithProteinGroupsFromTheLibrary()
    {
        static List<string> Settings(string name) => File.ReadAllLines(Path.Combine(TestSupport.ProfilesDir, name))
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Where(l => !System.Text.RegularExpressions.Regex.IsMatch(l, @"^(id|version|description|status) = ")).ToList();
        var one = Settings("dia-1.toml").Select(l => l.Replace("agingPTM-v10", "agingPTM-v12").Replace("metamorpheus = \"1.1.16\"", "metamorpheus = \"1.1.17\"")).ToList();
        int at = one.IndexOf("[deposit]");
        Assert.That(Settings("dia-2.toml"), Is.EqualTo(one.Take(at)
            .Concat(new[] { "[metamorpheus_settings.dia_library_search]", "ProteinGroupsFromLibrary = true", "WriteDecoys = true", "FilterThreshold = 0.01" })
            .Concat(one.Skip(at))), "nothing else differs from @1");

        var two = Shipped["dia@2"];
        Assert.That((DiaSearch.IsDia(two), two.MetaMorpheus, two.Status), Is.EqualTo((true, "1.1.17", ProfileStatus.Available)));
        Assert.That(two.Databases.Values.Select(d => d.Proteome), Is.EqualTo(Shipped["label-free-dda@20"].Databases.Values.Select(d => d.Proteome)));

        string Fixture(string release) => File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", release, "DiaLibrarySearchTask.toml"));
        var (text, applied) = TaskFiles.ApplySettings(Fixture("mm-1.1.17"), TaskKind.DiaLibrarySearch, two.MetaMorpheusSettings);
        var changed = text.ReplaceLineEndings("\n").Split('\n').Zip(Fixture("mm-1.1.17").ReplaceLineEndings("\n").Split('\n'))
            .Where(x => x.First != x.Second).Select(x => (x.Second, x.First));
        Assert.That(changed, Is.EqualTo(new[] { ("ProteinGroupsFromLibrary = false", "ProteinGroupsFromLibrary = true") }), "the other two are 1.1.17's defaults");
        Assert.That(applied, Is.EqualTo(two.MetaMorpheusSettings), "every setting found its line");
        Assert.That(() => TaskFiles.ApplySettings(Fixture("mm-1.1.16"), TaskKind.DiaLibrarySearch, two.MetaMorpheusSettings),
            Throws.TypeOf<SearchSetupException>().With.Message.Contains("ProteinGroupsFromLibrary"));
        Assert.That(TaskFiles.ApplySettings(Fixture("mm-1.1.17"), TaskKind.Search, two.MetaMorpheusSettings).Applied, Is.Empty, "no other task's");
    }

    [Test]
    public void ADiaProfileMayPinAMetaMorpheusCommit()
    {
        var p = ProfileLoader.Load(DiaProfile("tasks = [\"DiaLibrarySearch\"]\nmetamorpheus = \"master@3a6a76632\"", "method = \"dia\"", "", "\"dia\""));
        Assert.That((p.MetaMorpheus, DiaSearch.IsDia(p)), Is.EqualTo(("master@3a6a76632", true)), "a commit pin is taken at its word");
    }

    private static string DiaProfile(string engine, string quant, string extra, string acquisition)
    {
        string mm = engine.Contains("metamorpheus = ", StringComparison.Ordinal) ? "" : "metamorpheus = \"1.1.16\"\n";
        return TestSupport.WriteFile(TestSupport.TempDir(), "p.toml",
            $"id = \"x\"\nversion = 1\n[accepts]\nacquisition = [{acquisition}]\n[engine]\n{mm}{engine}\n[contaminants]\npanel = \"MetaMorpheusContaminants.xml\"\n"
            + $"[quant]\n{quant}\n[deposit]\n[qc]\nms2_analyzer = \"orbitrap\"\n{extra}\n");
    }

    // ---------------------------------------------------------------- the task folder, per mode

    [Test]
    public void EachModeReadsItsOwnTaskFolderAndTheManifestNamesItExplicitly()
    {
        string run = TestSupport.TempDir();
        string mm = Directory.CreateDirectory(Path.Combine(run, "04_search", "mm")).FullName;
        Assert.That(ManifestEntry.SearchTaskFolder(Shipped["dia@1"], run), Is.EqualTo("Task1DiaLibrarySearchTask"), "from the profile before the search");
        Assert.That(ManifestEntry.SearchTaskFolder(Shipped["label-free-dda@17"], run), Is.EqualTo("Task3SearchTask"));
        Directory.CreateDirectory(Path.Combine(mm, "Task1DiaLibrarySearchTask"));
        Assert.Multiple(() =>
        {
            Assert.That(Path.GetFileName(DiaSearch.TaskFolder(mm)), Is.EqualTo("Task1DiaLibrarySearchTask"));
            Assert.That(Directory.EnumerateDirectories(mm, "Task*SearchTask").Count(), Is.EqualTo(1), "DDA's pattern also matches the DIA folder");
            Assert.That(DiaSearch.DdaTaskFolders(mm), Is.Empty, "which DDA's readers never take");
            Assert.That(ManifestEntry.SearchTaskFolder(Shipped["dia@1"], run), Is.EqualTo("Task1DiaLibrarySearchTask"));
            Assert.That(ManifestEntry.SearchTaskFolder(Shipped["label-free-dda@17"], run), Is.EqualTo("Task3SearchTask"), "a DIA folder is no DDA search's");
            Assert.That(DiaSearch.TaskFolder(Path.Combine(run, "nowhere")), Is.Null);
        });
        var e = Assert.Throws<InvalidDataException>(() => Differential.DifferentialStage.Run(Path.Combine(run, "04_search"), Path.Combine(run, "06_differential")));
        Assert.That(e!.Message, Does.Contain("is a DIA search's: its differential statistics are not built yet"));

        // Ordinal order puts Task10 before Task2, so "the last folder" would be wrong: a second DIA folder is refused.
        Directory.CreateDirectory(Path.Combine(mm, "Task10DiaLibrarySearchTask"));
        var two = Assert.Throws<InvalidDataException>(() => DiaSearch.TaskFolder(mm));
        Assert.That(two!.Message, Does.Contain("holds 2 DIA task folders (Task10DiaLibrarySearchTask, Task1DiaLibrarySearchTask)"));
    }

    // MetaMorpheus 1.1.16 keys a DIA run by its file name alone (dia's review): two spectra of one name, in any case, are refused.
    [Test]
    public void TwoSpectraOfOneFileNameAreRefusedBeforeADiaSearch()
    {
        DiaSearch.RefuseDuplicateRunNames(new[] { Path.Combine("a", "run1.raw"), Path.Combine("a", "run2.raw") });
        var e = Assert.Throws<SearchSetupException>(() => DiaSearch.RefuseDuplicateRunNames(new[] { Path.Combine("a", "run1.raw"), Path.Combine("b", "RUN1.raw"), Path.Combine("a", "run2.raw") }));
        Assert.That(e!.Message, Does.StartWith($"1 file name(s) are given more than once ({Path.Combine("a", "run1.raw")} and {Path.Combine("b", "RUN1.raw")})")
            .And.Contain("keys a run by its file name alone"));
    }

    // ---------------------------------------------------------------- results.txt

    [Test]
    public void TheHeadlineIsParsedAsANumberAtWhateverThresholdTheSearchPrints()
    {
        var r = DiaSearch.ParseResults(File.ReadLines(Fixture("results.txt")));
        Assert.Multiple(() =>
        {
            Assert.That((r.Precursors, r.Threshold), Is.EqualTo(((int?)48287, (double?)0.01)));
            Assert.That(r.Runs, Is.EqualTo(new Dictionary<string, int> { [Runs[0]] = 39746, [Runs[1]] = 38574 }),
                "each run's line; the engine blocks' \"Target precursors\" lines below Engine Results are not run lines");
            Assert.That(r.Skipped, Is.Empty);
        });

        // FilterThreshold is printed as it is set (dia 026): never matched as "0.01".
        var at5 = DiaSearch.ParseResults(new[]
        {
            "All target precursors with q-value <= 0.05: 51234",
            "All target peptides with q-value <= 0.05: 37000",
            "a.raw: 30000 target precursors with q-value <= 0.05",
            "b.raw: skipped. Too few calibration anchors (12; 50 needed).",
            "Engine Results:",
            "All target precursors with q-value <= 0.01: 1",
            "c.raw: 2 target precursors with q-value <= 0.05",
        });
        Assert.Multiple(() =>
        {
            Assert.That((at5.Precursors, at5.Threshold), Is.EqualTo(((int?)51234, (double?)0.05)));
            Assert.That(at5.Runs, Is.EqualTo(new Dictionary<string, int> { ["a.raw"] = 30000 }), "nothing below Engine Results");
            Assert.That(at5.Skipped, Is.EqualTo(new Dictionary<string, string> { ["b.raw"] = "Too few calibration anchors (12; 50 needed)." }));
        });
        Assert.That(DiaSearch.ParseResults(new[] { "All target PSMs with q-value <= 0.01: 8" }).Precursors, Is.Null, "a DDA line is not the DIA headline");
    }

    // ---------------------------------------------------------------- contamination

    [Test]
    public void ContaminantPrecursorsAreCountedOnlyUnderTheAssessedLine()
    {
        var c = DiaSearch.Contamination(Fixture("AllDiaPrecursors.tsv"));
        Assert.That((c.Assessed, c.ContaminantPrecursors, c.TargetPlusContaminantPrecursors, c.Share), Is.EqualTo((true, 8, 32, (double?)0.25)),
            "the fixture keeps 12 T and 4 C rows of each run");

        string dir = TestSupport.TempDir();
        var lines = File.ReadAllLines(Fixture("AllDiaPrecursors.tsv"));
        string notAssessed = TestSupport.WriteFile(dir, "not.tsv", string.Join("\r\n", new[] { "# contaminants: not assessed" }.Concat(lines.Skip(1))) + "\r\n");
        var n = DiaSearch.Contamination(notAssessed);
        Assert.That((n.Assessed, n.ContaminantPrecursors, n.Share), Is.EqualTo((false, 0, (double?)null)), "C rows under \"not assessed\" are not a count");

        string lf = TestSupport.WriteFile(dir, "lf.tsv", string.Join("\n", lines) + "\n");
        Assert.That(DiaSearch.Contamination(lf).ContaminantPrecursors, Is.EqualTo(8), "LF line ends read the same");

        string headerless = TestSupport.WriteFile(dir, "none.tsv", string.Join("\n", lines.Skip(1)) + "\n");
        Assert.Throws<InvalidDataException>(() => DiaSearch.Contamination(headerless), "a table that does not say is refused, as mzLib refuses it");
    }

    // ---------------------------------------------------------------- the library

    /// <summary>A tiny .msl: three target entries holding two distinct (full sequence, charge) precursors, and two decoys.</summary>
    private static MslLibraryEntry Entry(string seq, int z, bool decoy, string? accession = null) => new()
    {
        FullSequence = seq, BaseSequence = seq, PrecursorMz = 500 + seq.Length, ChargeState = z, RetentionTime = 30, IsDecoy = decoy,
        ProteinAccession = accession ?? (decoy ? "DECOY_P1" : "P1"), DissociationType = DissociationType.HCD, Nce = 27,
        MatchedFragmentIons = new() { new MslFragmentIon { Mz = 300, Intensity = 1, ProductType = ProductType.y, FragmentNumber = 3, Charge = 1 } },
    };

    private static string WriteLibrary(string dir, string name, bool buildRecord = true)
    {
        string path = Path.Combine(Directory.CreateDirectory(dir).FullName, name);
        MslLibrary.Save(path, new List<MslLibraryEntry>
        {
            Entry("PEPTIDEK", 2, false), Entry("PEPTIDEK", 2, false), Entry("PEPTIDEK", 3, false), Entry("KEDITPEP", 2, true), Entry("KEDITPEP", 3, true),
        });
        if (buildRecord) File.WriteAllText(path + ".json", """{"chain":"human v108","fragmentation":"HCD"}""");
        return path;
    }

    // dataRepo reconciles the headline against these counts, and results.txt's DIA target counts include C rows (dia 013).
    // An .msl marks no contaminants, so the contaminant library's entries (serum albumin here) are targets like the rest.
    [Test]
    public void TheContaminantLibrarysEntriesCountAsTargets()
    {
        string path = Path.Combine(TestSupport.TempDir(), "human-cont.msl");
        MslLibrary.Save(path, new List<MslLibraryEntry>
        {
            Entry("PEPTIDEK", 2, false), Entry("LVNELTEFAK", 2, false, "P02769"), Entry("KEDITPEP", 2, true), Entry("KAFETLENVL", 2, true, "DECOY_P02769"),
        });
        Assert.That(DiaSearch.Count(path), Is.EqualTo(new DiaLibraryCounts(2, 2, 2)));
    }

    [Test]
    public void TheLibrarysCountsAndBuildRecordGoIntoItsInputEntry()
    {
        string root = TestSupport.TempDir();
        string msl = WriteLibrary(Path.Combine(root, "libraries"), "human.v108.target-decoy.msl");
        Assert.That(DiaSearch.Count(msl), Is.EqualTo(new DiaLibraryCounts(3, 2, 2)));

        string paramsFile = TestSupport.WriteFile(root, "params.json", "{}");
        var prov = new AgingProvenance("search_metamorpheus", root, paramsFile, new JsonObject(), null);
        DiaSearch.RecordLibrary(prov, msl);
        var inputs = prov.Record["inputs"]!.AsArray();
        var lib = inputs.Single(i => i!["role"]?.GetValue<string>() == DiaSearch.LibraryRole)!;
        var rec = inputs.Single(i => i!["role"]?.GetValue<string>() == DiaSearch.BuildRecordRole)!;
        Assert.Multiple(() =>
        {
            Assert.That(lib["path"]!.GetValue<string>(), Is.EqualTo("libraries/human.v108.target-decoy.msl"));
            Assert.That(lib["sha256"]!.GetValue<string>(), Has.Length.EqualTo(64));
            Assert.That((lib["target_entries"]!.GetValue<int>(), lib["decoy_entries"]!.GetValue<int>(), lib["distinct_target_precursors"]!.GetValue<int>()), Is.EqualTo((3, 2, 2)));
            Assert.That(lib["build_record"]!["path"]!.GetValue<string>(), Is.EqualTo("libraries/human.v108.target-decoy.msl.json"));
            Assert.That(lib["build_record"]!["root"]!.GetValue<string>(), Is.EqualTo("work_root"));
            Assert.That(lib["build_record"]!["sha256"]!.GetValue<string>(), Is.EqualTo(rec["sha256"]!.GetValue<string>()));
        });

        string bare = WriteLibrary(Path.Combine(root, "elsewhere"), "bare.msl", buildRecord: false);
        var p2 = new AgingProvenance("search_metamorpheus", root, paramsFile, new JsonObject(), null);
        DiaSearch.RecordLibrary(p2, bare);
        Assert.That(p2.Record["inputs"]!.AsArray().Single()!["build_record"], Is.Null);
        Assert.That(p2.Record["notes"]!.AsArray().Select(x => x!.GetValue<string>()), Has.Some.Contains("has no build record"));
    }

    // MetaMorpheus flags a -d as a contaminant database when its path, as given, holds "contaminant" or "crap" (dia 026).
    [TestCase("Contaminants/human.msl")]
    [TestCase("libraries/human-contaminants.v108.msl")]
    [TestCase("scrap/human.msl")]
    [TestCase("libraries/CRAP.msl")]
    public void ALibraryWhosePathMetaMorpheusWouldFlagAsContaminantIsRefused(string relative)
    {
        string root = TestSupport.TempDir();
        string msl = WriteLibrary(Path.Combine(root, Path.GetDirectoryName(relative)!), Path.GetFileName(relative), buildRecord: false);
        var e = Assert.Throws<SearchSetupException>(() => DiaSearch.CheckLibrary(Shipped["dia@1"], msl));
        Assert.That(e!.Message, Does.Contain("contains \"contaminant\" or \"crap\""));
    }

    [Test]
    public void ADiaSearchNeedsOneMslAndADdaSearchTakesNone()
    {
        string root = TestSupport.TempDir();
        var dia = Shipped["dia@1"];
        Assert.That(Assert.Throws<UsageException>(() => DiaSearch.CheckLibrary(dia, null))!.Message, Does.Contain("--dia-library"));
        Assert.That(Assert.Throws<UsageException>(() => DiaSearch.CheckLibrary(dia, TestSupport.WriteFile(root, "lib.msp", "")))!.Message, Does.Contain("one .msl library"));
        Assert.That(Assert.Throws<UsageException>(() => DiaSearch.CheckLibrary(dia, Path.Combine(root, "gone.msl")))!.Message, Does.Contain("does not exist"));
        string msl = WriteLibrary(Path.Combine(root, "libraries"), "human.msl");
        Assert.That(DiaSearch.CheckLibrary(dia, msl), Is.EqualTo(Path.GetFullPath(msl)));

        var rig = Setup();
        var dda = new SearchRequest(Shipped["label-free-dda@17"], "human", rig.Machine, rig.Spectra, Path.Combine(rig.Root, "run", "04_dda"), rig.Qc,
            Array.Empty<string>(), Array.Empty<string>(), "2026-11-29", "PXD050610", DiaLibrary: msl);
        var e = Assert.ThrowsAsync<UsageException>(() => SearchStage.RunAsync(dda, CancellationToken.None));
        Assert.That(e!.Message, Does.Contain("--dia-library is for a profile whose task is DiaLibrarySearch"));
    }

    // The verb hands --dia-library to the stage, which checks it before it reads any database.
    [Test]
    public async Task TheSearchVerbGivesTheStageItsLibrary()
    {
        var rig = Setup();
        string flagged = WriteLibrary(Path.Combine(rig.Root, "crap"), "human.msl", buildRecord: false);
        async Task<string> Run(params string[] extra)
        {
            var sw = new StringWriter();
            await Program.RunAsync(new[] { "search", "--profile", "dia@1", "--profiles", TestSupport.ProfilesDir, "--organism", "human",
                "--machine", Path.Combine(rig.Root, "machine.toml"), "--spectra", rig.Spectra, "--qc", rig.Qc, "--out", Path.Combine(rig.Root, "run", "04_verb") }
                .Concat(extra).ToArray(), sw, CancellationToken.None);
            return sw.ToString();
        }
        Assert.That(await Run("--dia-library", flagged), Does.Contain("MetaMorpheus would flag it as a contaminant database"));
        Assert.That(await Run(), Does.Contain("give the prepared .msl with --dia-library"));
    }

    // ---------------------------------------------------------------- the whole stage, against the fake CMD

    private sealed record Rig(string Root, Machine Machine, Profile Profile, string Spectra, string Qc, string Library, string ArgsLog);

    private static Rig Setup()
    {
        string root = TestSupport.TempDir();
        string install = Path.Combine(root, "MetaMorpheus-1.1.16");
        Directory.CreateDirectory(install);
        foreach (string f in Directory.EnumerateFiles(SearchStageTests.FakeBin)) File.Copy(f, Path.Combine(install, Path.GetFileName(f)));
        TestSupport.WriteFile(Directory.CreateDirectory(Path.Combine(install, "Mods")).FullName, "Mods.txt", "ID   Acetylation\nTG   K\nMT   Common Biological\n//\n");
        TestSupport.WriteFile(Directory.CreateDirectory(Path.Combine(install, "Contaminants")).FullName, "MetaMorpheusContaminants.xml",
            "<uniprot>\n<entry>\n<accession>P02769</accession>\n</entry>\n</uniprot>\n");
        string db = Directory.CreateDirectory(Path.Combine(root, "db")).FullName;
        TestSupport.WriteFile(db, "proteome.xml", "<uniprot>\n<entry>\n<accession>P98160</accession>\n</entry>\n</uniprot>\n");
        var machine = Machine.Load(TestSupport.WriteFile(root, "machine.toml",
            $"work_root = '{root}'\ndatabase_dir = '{db}'\nmax_threads = 4\n[metamorpheus]\n\"1.1.16\" = '{Path.Combine(install, "CMD.dll")}'\n"));
        var profile = ProfileLoader.Load(TestSupport.WriteFile(root, "profile.toml", """
            id = "test-dia"
            version = 1
            [accepts]
            acquisition = ["dia"]
            [engine]
            metamorpheus = "1.1.16"
            tasks = ["DiaLibrarySearch"]
            [databases.human]
            proteome = "proteome.xml"
            taxon = 9606
            [contaminants]
            panel = "MetaMorpheusContaminants.xml"
            [quant]
            method = "dia"
            design = "sdrf"
            [deposit]
            max_files = 60
            [qc]
            ms2_analyzer = "orbitrap"
            """));
        string spectra = Directory.CreateDirectory(Path.Combine(root, "run", "02_fetch", "spectra")).FullName;
        foreach (string r in Runs) TestSupport.WriteFile(spectra, r, "x");
        string qc = Directory.CreateDirectory(Path.Combine(root, "run", "02b_qc")).FullName;
        TestSupport.WriteFile(qc, "qc_report.json", new JsonObject(Runs.Select(r => KeyValuePair.Create(r, (JsonNode?)new JsonObject { ["pass"] = true, ["ms2"] = 37460 }))).ToJsonString());
        TestSupport.WriteFile(qc, "provenance.json", """{"schema":"aging-provenance/3","stage":"qc_spectra","outputs":[],"inputs":[]}""");
        string library = WriteLibrary(Path.Combine(root, "libraries"), "human.v108.target-decoy.msl");
        return new Rig(root, machine, profile, spectra, qc, library, Path.Combine(root, "args.log"));
    }

    private static async Task<(SearchOutcome Outcome, JsonNode Prov)> Search(Rig rig, string outName = "04_search", params (string Key, string? Value)[] env)
    {
        var vars = new (string, string?)[] { ("FAKE_MM_RELEASE", "1.1.16"), ("FAKE_MM_REPLAY", Path.GetDirectoryName(Fixture("results.txt"))), ("FAKE_MM_ARGS_LOG", rig.ArgsLog) }.Concat(env).ToList();
        foreach (var (k, v) in vars) Environment.SetEnvironmentVariable(k, v);
        try
        {
            var o = await SearchStage.RunAsync(new SearchRequest(rig.Profile, "human", rig.Machine, rig.Spectra, Path.Combine(rig.Root, "run", outName), rig.Qc,
                Array.Empty<string>(), Array.Empty<string>(), "2026-11-29", "PXD050610", DiaLibrary: rig.Library), CancellationToken.None);
            return (o, JsonNode.Parse(File.ReadAllText(o.ProvenanceFile))!);
        }
        finally
        {
            foreach (var (k, _) in vars) Environment.SetEnvironmentVariable(k, null);
        }
    }

    [Test]
    public async Task ADiaSearchReadsTheDiaTablesAndRecordsTheLibraryTheHeadlineAndTheContamination()
    {
        var rig = Setup();
        var (o, prov) = await Search(rig);
        string args = File.ReadAllText(rig.ArgsLog).Trim();
        string toml = File.ReadAllText(Path.Combine(rig.Root, "run", "04_search", "tasks", "1_DiaLibrarySearchTask.toml"));
        var inputs = prov["inputs"]!.AsArray();
        Assert.Multiple(() =>
        {
            Assert.That(o.Success, Is.True, string.Join(" | ", prov["notes"]!.AsArray()));
            Assert.That(o.Psms1Pct, Is.Null, "a DIA search reports no PSMs");
            Assert.That(toml, Does.Contain("MaxThreadsToUsePerFile = 4").And.Contain("FilterThreshold = 0.01"), "threads from the machine file");
            // Files, never the folder; the library is a -d after the protein databases.
            foreach (string r in Runs) Assert.That(args, Does.Contain(" " + Path.Combine(rig.Spectra, r)));
            Assert.That(args, Does.Not.Contain($"-s {rig.Spectra} "));
            Assert.That(args, Does.Contain($"{Path.Combine(rig.Root, "db", "proteome.xml")} ").And.Contain($" {rig.Library} -o "));
            Assert.That(prov["dia_precursors"]!["precursors"]!.GetValue<int>(), Is.EqualTo(48287));
            Assert.That(prov["dia_precursors"]!["threshold"]!.GetValue<double>(), Is.EqualTo(0.01));
            Assert.That(prov["dia_precursors"]!["definition"]!.GetValue<string>(), Is.EqualTo("pxreprise:DEF-DIA-PRECURSOR-1PCT v1"));
            Assert.That(prov["dia_precursors"]!["runs"]![Runs[1]]!.GetValue<int>(), Is.EqualTo(38574));
            Assert.That(prov["dia_contamination"]!["assessed"]!.GetValue<bool>(), Is.True);
            Assert.That(prov["dia_contamination"]!["precursor_share"]!.GetValue<double>(), Is.EqualTo(0.25));
            Assert.That(prov["design_check"]!["done"]!.GetValue<bool>(), Is.False, "the design check waits");
            // Never pooled with DDA's: no PSM count, identification filter or DDA contamination block.
            foreach (string dda in new[] { "id_rate", "identification_filter", "contamination", "mbr", "cysteine_peptide_share", "spectral_library" })
                Assert.That(prov[dda], Is.Null, dda);
            var lib = inputs.Single(i => i!["role"]?.GetValue<string>() == DiaSearch.LibraryRole)!;
            Assert.That(lib["distinct_target_precursors"]!.GetValue<int>(), Is.EqualTo(2));
            Assert.That(lib["build_record"], Is.Not.Null);
            Assert.That(inputs.Count(i => i!["path"]!.GetValue<string>().EndsWith(".msl", StringComparison.Ordinal)), Is.EqualTo(1), "the library is listed once");
            Assert.That(inputs.Single(i => i!["role"]?.GetValue<string>() == DiaSearch.DesignRole)!["path"]!.GetValue<string>(), Does.EndWith("ExperimentalDesign.tsv"));
            Assert.That(prov["outputs"]!.AsArray().Select(x => Path.GetFileName(x!["path"]!.GetValue<string>())),
                Is.SupersetOf(new[] { DiaSearch.Precursors, DiaSearch.Peptides, DiaSearch.ProteinGroups, DiaSearch.Results, "DiaCalibrationSummary.tsv" }));
            Assert.That(o.Flags, Has.None.StartsWith("no_design_file").And.None.StartsWith("dia_"));
        });
    }

    // 1.1.16 writes no protein-group table when no decoy peptide names a decoy protein: a flag, not a failure (dia 026).
    // A run it could not calibrate is skipped and named, and the search succeeds; a run results.txt does not name fails it.
    [Test]
    public async Task AMissingProteinTableOrASkippedRunIsAFlagButAnUnaccountedRunFailsTheSearch()
    {
        var rig = Setup();
        var (noGroups, _) = await Search(rig, "04_search", ("FAKE_MM_DIA_DROP", DiaSearch.ProteinGroups),
            ("FAKE_MM_WARN", "WARN: No decoy peptide names a decoy protein in the library, so protein q-values would rest on no decoy evidence; AllDiaProteinGroups.tsv is not written."));
        Assert.That(noGroups.Success, Is.True);
        Assert.That(noGroups.Flags, Has.One.StartsWith("dia_protein_groups_missing: MetaMorpheus wrote no AllDiaProteinGroups.tsv (WARN: No decoy peptide"));

        string third = "20200422_Eclipse_DH_150umCap_60min_BH_EXP1_young_1.raw";
        TestSupport.WriteFile(rig.Spectra, third, "z");
        TestSupport.WriteFile(rig.Qc, "qc_report.json", new JsonObject(Runs.Append(third).Select(r => KeyValuePair.Create(r, (JsonNode?)new JsonObject { ["pass"] = true, ["ms2"] = 10 }))).ToJsonString());
        var lines = File.ReadAllLines(Fixture("results.txt")).ToList();
        lines.Insert(lines.FindIndex(l => l.StartsWith(Runs[1], StringComparison.Ordinal)) + 1, $"{third}: skipped. Too few calibration anchors.");
        string skippedResults = TestSupport.WriteFile(rig.Root, "skipped-results.txt", string.Join("\r\n", lines));
        var (skipped, prov) = await Search(rig, "04_search_2", ("FAKE_MM_RESULTS", skippedResults));
        Assert.Multiple(() =>
        {
            Assert.That(skipped.Success, Is.True, "MetaMorpheus searched the other runs");
            Assert.That(skipped.Flags, Has.One.EqualTo($"dia_runs_skipped: MetaMorpheus searched 2 of 3 runs and skipped 1: {third} (Too few calibration anchors.)"));
            Assert.That(prov["dia_precursors"]!["runs_skipped"]![third]!.GetValue<string>(), Is.EqualTo("Too few calibration anchors."));
        });

        var (unaccounted, uprov) = await Search(rig, "04_search_3");
        Assert.That(unaccounted.Success, Is.False);
        Assert.That(uprov["notes"]!.AsArray().Select(n => n!.GetValue<string>()), Has.Some.EqualTo($"FAILED (decision 0072): results.txt has no line for 1 searched run(s): {third}"));
    }

    [Test]
    public async Task ADiaSearchWithoutItsPrecursorTableOrHeadlineFails()
    {
        var rig = Setup();
        var (noTable, _) = await Search(rig, "04_search", ("FAKE_MM_DIA_DROP", DiaSearch.Precursors));
        Assert.That(noTable.Success, Is.False, "AllDiaPrecursors.tsv is required");

        string noHeadline = TestSupport.WriteFile(rig.Root, "no-headline.txt",
            string.Join("\r\n", File.ReadAllLines(Fixture("results.txt")).Where(l => !l.StartsWith("All target precursors", StringComparison.Ordinal))));
        var (o, prov) = await Search(rig, "04_search_2", ("FAKE_MM_RESULTS", noHeadline));
        Assert.That(o.Success, Is.False);
        Assert.That(prov["notes"]!.AsArray().Select(n => n!.GetValue<string>()), Has.Some.StartsWith("FAILED (decision 0072): results.txt has no \"All target precursors"));
    }

    // "assessed" means MetaMorpheus flagged some -d, not that a contaminant protein database was given (dia 026). A table
    // that says so with none given, or that says "not assessed", gives no count.
    [TestCase("# contaminants: assessed", false, "says contaminants were assessed, but no protein database the search was given")]
    [TestCase("# contaminants: not assessed", true, "says contaminants were not assessed")]
    public void ContaminationIsNotMeasuredWithoutAFlaggedProteinDatabase(string firstLine, bool contaminantsGiven, string reason)
    {
        string dir = TestSupport.TempDir();
        var key = DiaSearch.OutputFiles.ToDictionary(n => n, n => File.Exists(Fixture(n)) ? Fixture(n) : null);
        key[DiaSearch.Precursors] = TestSupport.WriteFile(dir, DiaSearch.Precursors,
            string.Join("\r\n", new[] { firstLine }.Concat(File.ReadAllLines(Fixture(DiaSearch.Precursors)).Skip(1))) + "\r\n");
        var prov = new AgingProvenance("search_metamorpheus", dir, TestSupport.WriteFile(dir, "p.json", "{}"), new JsonObject(), null);
        var (ok, flags) = DiaSearch.Check(key, Runs, contaminantsGiven, "", prov);
        Assert.Multiple(() =>
        {
            Assert.That(ok, Is.True, "contamination never fails a search");
            Assert.That(flags, Is.Empty);
            Assert.That(prov.Record["dia_contamination"]!["assessed"]!.GetValue<bool>(), Is.False);
            Assert.That(prov.Record["dia_contamination"]!["reason"]!.GetValue<string>(), Does.Contain(reason));
            Assert.That(prov.Record["dia_contamination"]!["precursor_share"], Is.Null);
        });
    }

    // ---------------------------------------------------------------- the manifest, the QC payload and pruning

    [Test]
    public void TheManifestWritesDiaLabelFreeTheReleaseAndTheTaskFolder()
    {
        string dir = TestSupport.TempDir(), run = Path.Combine(dir, "runs", "PXD050610");
        Directory.CreateDirectory(Path.Combine(run, "02b_qc"));
        Directory.CreateDirectory(Path.Combine(run, "04_search", "mm", "Task1DiaLibrarySearchTask"));
        File.WriteAllText(Path.Combine(run, "02b_qc", "qc_report.json"), new JsonObject(Runs.Select(r => KeyValuePair.Create(r, (JsonNode?)new JsonObject { ["pass"] = true }))).ToJsonString());
        File.WriteAllText(Path.Combine(run, "04_search", "provenance.json"), new JsonObject
        {
            ["tools"] = new JsonObject { ["MetaMorpheus"] = new JsonObject { ["release"] = "1.1.16" } },
            ["inputs"] = new JsonArray(new JsonObject { ["path"] = "libraries/human.v108.target-decoy.msl", ["sha256"] = new string('a', 64), ["role"] = DiaSearch.LibraryRole }),
            ["flags"] = new JsonArray("no_output_sdrf: no reanalysis SDRF written (the profile does not set write_sdrf)"),
        }.ToJsonString());
        string manifest = TestSupport.WriteFile(dir, "manifest.yaml", "manifest_version: 1\ndatasets:\n");
        ManifestEntry.Append(manifest, new QueueEntry("PXD050610", "Human heart", "human"), Shipped["dia@1"], run, new JsonObject(), dir);
        string text = ManifestEntry.ReadLf(manifest);
        var (start, end) = ManifestEntry.Block(text, "PXD050610");
        string entry = text[start..end];
        Assert.Multiple(() =>
        {
            Assert.That(entry, Does.Contain("    search_results: 04_search/mm/Task1DiaLibrarySearchTask\n"));
            Assert.That(entry, Does.Contain("    acquisition: DIA\n    quant_method: label-free\n    metamorpheus: \"1.1.16\"\n"));
            Assert.That(entry, Does.Contain("    files: 2\n"));
            Assert.That(entry, Does.Contain("    flags: [no_output_sdrf, dia_amounts_provisional]\n"));
            Assert.That(entry, Does.Contain("DIA AMOUNTS ARE PROVISIONAL"));
        });
    }

    [Test]
    public void TheQcPayloadOfADiaSearchCarriesNoPsmMetricAndReadsOnlyResultsTxt()
    {
        string run = TestSupport.TempDir();
        string task = Directory.CreateDirectory(Path.Combine(run, "04_search", "mm", "Task1DiaLibrarySearchTask")).FullName;
        var lines = File.ReadAllLines(Fixture("results.txt")).ToList();
        lines.Insert(lines.FindIndex(l => l.StartsWith(Runs[1], StringComparison.Ordinal)) + 1, "c.raw: skipped. Too few calibration anchors.");
        File.WriteAllLines(Path.Combine(task, "results.txt"), lines);
        File.Copy(Fixture(DiaSearch.Precursors), Path.Combine(task, DiaSearch.Precursors));
        string qc = Directory.CreateDirectory(Path.Combine(run, "02b_qc")).FullName;
        var report = new JsonObject(Runs.Append("c.raw").Select(r => KeyValuePair.Create(r, (JsonNode?)new JsonObject { ["pass"] = true, ["ms2"] = 37460, ["run_minutes"] = 55.03 })));
        report["d.raw"] = new JsonObject { ["pass"] = false, ["ms2"] = 10, ["fail_reasons"] = new JsonArray("too_few_ms2") };
        File.WriteAllText(Path.Combine(qc, "qc_report.json"), report.ToJsonString());
        File.WriteAllText(Path.Combine(run, "04_search", "provenance.json"), new JsonObject
        {
            ["inputs"] = new JsonArray(
                new JsonObject { ["path"] = "db/UP000005640_all_genecentric_2026_04_agingPTM-v10.xml", ["sha256"] = new string('b', 64) },
                new JsonObject { ["path"] = "libraries/human.msl", ["sha256"] = new string('c', 64), ["role"] = DiaSearch.LibraryRole }),
            ["excluded_files"] = new JsonObject { ["files"] = new JsonArray("d.raw"), ["reason"] = "r" },
        }.ToJsonString());

        var outcome = QcPayloadStage.Run(Path.Combine(run, "04_search"), qc, Path.Combine(run, "05_qc"), "PXD050610", "2026-11-29", run,
            TestSupport.WriteFile(run, "params.json", "{}"), null, "1.1.16");
        var payload = JsonNode.Parse(File.ReadAllText(outcome.PayloadFile))!;
        var files = payload["files"]!.AsArray().ToDictionary(f => f!["file"]!.GetValue<string>(), f => f!);
        Assert.Multiple(() =>
        {
            Assert.That(payload["schema"]!.GetValue<string>(), Is.EqualTo("qc-payload/2"));
            Assert.That(files.Keys, Is.EquivalentTo(new[] { Path.GetFileNameWithoutExtension(Runs[0]), Path.GetFileNameWithoutExtension(Runs[1]), "c", "d" }));
            Assert.That(files[Path.GetFileNameWithoutExtension(Runs[0])]["metrics"]!.AsObject().Select(kv => kv.Key), Is.EquivalentTo(new[] { "ms2_scans", "calibration_ok" }),
                "no PSM-defined metric for a DIA run");
            Assert.That(files[Path.GetFileNameWithoutExtension(Runs[0])]["metrics"]!["calibration_ok"]!.GetValue<bool>(), Is.True);
            Assert.That(files["c"]["metrics"]!["calibration_ok"]!.GetValue<bool>(), Is.False, "the run the DIA task skipped");
            Assert.That(files["d"]["excluded"]!.GetValue<string>(), Is.EqualTo("qc: too_few_ms2"));
            Assert.That(files["d"]["metrics"]!.AsObject(), Is.Empty);
            Assert.That(payload["dataset_metrics"]!.AsObject(), Is.Empty, "no PSM, peptide or protein-group count under DDA's definitions");
            Assert.That(payload["definitions"]!.AsObject().Select(kv => kv.Key), Is.EqualTo(new[] { "ms2_scans" }));
            Assert.That(payload["dataset"]!["notes"]![0]!.GetValue<string>(), Does.StartWith("A DIA search"));
            Assert.That(payload["dataset"]!["search_databases"]!.AsArray().Select(d => d!["file"]!.GetValue<string>()),
                Is.EqualTo(new[] { "UP000005640_all_genecentric_2026_04_agingPTM-v10.xml" }), "the protein databases, never the library");
            Assert.That(outcome.ProteinGroupsQuantified, Is.Null);
        });
        var inputs = JsonNode.Parse(File.ReadAllText(outcome.ProvenanceFile))!["inputs"]!.AsArray().Select(i => Path.GetFileName(i!["path"]!.GetValue<string>()));
        Assert.That(inputs, Is.EqualTo(new[] { "qc_report.json", "results.txt" }), "no DDA table is looked for");

        // Built as /1 (the port of aging's builder, which writes no search_databases), with the caller's notes, and with no
        // reason for an exclusion the QC report does not explain.
        var v1 = QcPayloadBuilder.Build(Path.Combine(run, "04_search"), qc, "PXD050610", "x", "1.1.16", QcBins.Vendored(),
            new[] { "a note of the caller's" }, new[] { "c.raw" }, null, QcPayloadBuilder.SchemaV1).Payload;
        Assert.Multiple(() =>
        {
            Assert.That(v1["schema"]!.GetValue<string>(), Is.EqualTo("qc-payload/1"));
            Assert.That(v1["dataset"]!["search_databases"], Is.Null);
            Assert.That(v1["dataset"]!["notes"]!.AsArray().Select(n => n!.GetValue<string>()), Does.Contain("a note of the caller's"));
            Assert.That(v1["files"]!.AsArray().Single(f => f!["file"]!.GetValue<string>() == "c")!["excluded"]!.GetValue<string>(), Is.EqualTo("excluded from the search"));
        });
    }

    // MetaMorpheus 1.1.16's DIA task writes neither per-file tables nor a Percolator input, so its folder holds nothing to prune.
    [Test]
    public void PruningLeavesADiaSearchsTablesAlone()
    {
        string run = TestSupport.TempDir();
        string task = Directory.CreateDirectory(Path.Combine(run, "04_search", "mm", "Task1DiaLibrarySearchTask")).FullName;
        foreach (string f in new[] { DiaSearch.Precursors, DiaSearch.Peptides, DiaSearch.ProteinGroups, DiaSearch.Results })
            File.Copy(Fixture(f), Path.Combine(task, f));
        TestSupport.WriteFile(Directory.CreateDirectory(Path.Combine(task, "Individual File Results")).FullName, "x.tsv", "kept");
        File.WriteAllText(Path.Combine(run, "04_search", "provenance.json"), """{"success":true}""");
        var r = PruneStage.Run(run, run, Path.Combine(run, "libraries"));
        Assert.That(r["files"]!.GetValue<int>(), Is.EqualTo(0));
        Assert.That(Directory.EnumerateFiles(task, "*", SearchOption.AllDirectories).Count(), Is.EqualTo(5), "every file kept");
        Assert.That(Directory.Exists(Path.Combine(run, PruneStage.Folder)), Is.False, "no prune record for nothing pruned");
    }
}
