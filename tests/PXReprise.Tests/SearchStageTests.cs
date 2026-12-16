using System.Text.Json.Nodes;
using PXReprise.Batch;
using PXReprise.Cli;
using PXReprise.Config;
using PXReprise.Search;

namespace PXReprise.Tests;

/// <summary>The whole search stage, offline, against tests/FakeMetaMorpheus (built as CMD).</summary>
[NonParallelizable]   // FAKE_MM_* switches are process environment variables
public class SearchStageTests
{
    // dataRepo drops excluded runs only from this block (DATAREPO-51); the C# port had lost it, and PXD034059's QC-excluded
    // blank came back as a run. The reason is the exact sentence aging's batch_runner.py wrote (PXD047293).
    [Test]
    public void QcExcludedFilesAreRecordedForDataRepoInTheShapeThePythonWrote()
    {
        var qc = new JsonObject
        {
            ["b.raw"] = new JsonObject { ["pass"] = false, ["fail_reasons"] = new JsonArray("too_few_ms2") },
            ["a.raw"] = new JsonObject { ["pass"] = false, ["fail_reasons"] = new JsonArray("too_few_ms2") },
            ["c.raw"] = new JsonObject { ["pass"] = true, ["fail_reasons"] = new JsonArray() },
        };
        var rec = SearchStage.ExcludedFilesRecord(new[] { "b.raw", "a.raw" }, qc);
        Assert.That(rec["files"]!.AsArray().Select(x => x!.GetValue<string>()), Is.EqualTo(new[] { "a.raw", "b.raw" }));
        Assert.That(rec["reason"]!.GetValue<string>(), Is.EqualTo(
            "D52: failed qc_spectra on too_few_ms2 (a blank or failed injection); excluded with a record instead of dropping the deposit"));
        Assert.That(SearchStage.ExcludedFilesRecord(new[] { "c.raw" }, qc)["reason"]!.GetValue<string>(), Is.EqualTo("excluded from the search by --exclude"));
    }

    // v0.4.34 (reader fix R6; QuantProject 075, ptmQtl 033, go 015): the mzLib MetaMorpheus runs on is recorded, read
    // from the deps file the release ships beside CMD (MetaMorpheus 1.1.13: "mzLib/1.0.596").
    [Test]
    public void MetaMorpheusOwnMzLibVersionIsReadFromItsDepsFile()
    {
        string dir = TestSupport.TempDir();
        string cmd = Path.Combine(dir, "CMD.exe");
        File.WriteAllText(cmd, "");
        Assert.That(SearchStage.MetaMorpheusMzLib(cmd), Is.Null, "no deps file: nothing recorded");
        File.WriteAllText(Path.Combine(dir, "CMD.deps.json"),
            """{"targets":{".NETCoreApp,Version=v10.0":{"mzLib/1.0.596":{}}},"libraries":{"CMD/1.0.0":{"type":"project"},"mzLib/1.0.596":{"type":"package"}}}""");
        Assert.That(SearchStage.MetaMorpheusMzLib(cmd), Is.EqualTo("1.0.596"));
        Assert.That(SearchStage.MetaMorpheusMzLib(Path.Combine(dir, "CMD.dll")), Is.EqualTo("1.0.596"), "the dll form reads the same file");
    }

    // v0.4.34 (reader fix R5): mzLib 1.0.596 keeps an SDRF's numbering gaps; MetaMorpheus 1.1.12 refuses such a design and
    // quantifies without it, which U15 caught only after the search. Now refused before it starts.
    [Test]
    public void DesignNumberingGapsAreFoundAndOnlyOlderReleasesRefuseThem()
    {
        string dir = TestSupport.TempDir();
        string tsv = Path.Combine(dir, "ExperimentalDesign.tsv");
        File.WriteAllText(tsv, "FileName\tCondition\tBiorep\tFraction\tTechrep\r\na.raw\taged\t1\t1\t1\r\nb.raw\taged\t3\t1\t1\r\nc.raw\tyoung\t1\t1\t1\r\nd.raw\tyoung\t2\t2\t1\r\n");
        Assert.That(DesignStage.Gaps(tsv), Is.EqualTo(new[]
        {
            "Condition \"aged\": biological replicates 1, 3; missing 2",
            "Condition \"young\" biorep 2: fractions 2; missing 1",
        }));
        File.WriteAllText(tsv, "FileName\tCondition\tBiorep\tFraction\tTechrep\na.raw\taged\t1\t1\t1\nb.raw\taged\t2\t1\t1\n");
        Assert.That(DesignStage.Gaps(tsv), Is.Empty);
        Assert.That(SearchStage.RefusesDesignGaps("1.1.12"), Is.True);
        Assert.That(SearchStage.RefusesDesignGaps("1.1.11"), Is.True);
        Assert.That(SearchStage.RefusesDesignGaps("1.1.13"), Is.False);
        Assert.That(SearchStage.RefusesDesignGaps("master@315e02b5e"), Is.False, "a commit pin is taken at its word");
    }

    // v0.4.34 (PLAN_tmt-dda-2 stage 5): a TmtDesign.txt MetaMorpheus cannot use only warns, so every design sample must head
    // a reporter column ("<sample>_<file>_<channel>", as the TMT trial's ProteinGroupQuantification.tsv); and "wide"
    // holds ±20 ppm in every task, since the label-free probe cannot measure an isobaric deposit's offset.
    [Test]
    public void AnIsobaricSearchChecksItsDesignWasUsedAndHoldsAWideWindow()
    {
        string dir = TestSupport.TempDir();
        string design = TestSupport.WriteFile(dir, "TmtDesign.txt",
            "File\tPlex\tSample Name\tTMT Channel\tCondition\tBiological Replicate\tFraction\tTechnical Replicate\tSample Type\n"
            + "a.raw\tPlex1\tS126\t126\tx\t1\t1\t1\tstudy sample\na.raw\tPlex1\tS127N\t127N\tx\t2\t1\t1\tstudy sample\n");
        string used = TestSupport.WriteFile(dir, "pg.tsv", "Protein Group\tS126_a_126\tS127N_a_127N\nP1\t1\t2\n");
        string unused = TestSupport.WriteFile(dir, "pg2.tsv", "Protein Group\t126\t127N\nP1\t1\t2\n");
        Assert.That(SearchStage.TmtDesignMissing(design, used), Is.Null);

        // v0.4.41: an empty channel has no sample name, so there is no sample to look for in the table's columns.
        string withEmpty = TestSupport.WriteFile(dir, "TmtDesignWithEmpty.txt",
            File.ReadAllText(design).TrimEnd() + "\na.raw\tp\t\t130C\t\t3\t1\t1\n");
        Assert.That(SearchStage.TmtDesignMissing(withEmpty, used), Is.Null);
        Assert.That(SearchStage.TmtDesignMissing(design, unused), Is.EqualTo("2 of 2 design samples have no reporter column (S126, S127N)"));

        var tmt = ProfileLoader.LoadDirectory(TestSupport.ProfilesDir)["tmt-dda@2"];
        Assert.That((tmt.PrecursorWindow, tmt.QuantMethod, tmt.Status), Is.EqualTo(("wide", "reporter_ion", ProfileStatus.Available)), "available since v0.4.35 (datarepo 1.4.1 ingests it)");
        Assert.That(tmt.Tasks, Is.EqualTo(new[] { "Calibration", "Search" }), "TMT runs no GPTMD (the user, 2026-10-19)");
        Assert.That(SearchStage.PrecursorWindow(tmt, null, null), Is.EqualTo(20));
    }

    internal static string FakeBin
    {
        get
        {
            // tests/PXReprise.Tests/bin/<cfg>/net10.0 -> tests/FakeMetaMorpheus/bin/<cfg>/net10.0
            var test = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            return Path.Combine(test.Parent!.Parent!.Parent!.Parent!.FullName, "FakeMetaMorpheus", "bin", test.Parent.Name, test.Name);
        }
    }

    private sealed record Rig(string Root, Machine Machine, Profile Profile, string Spectra, string Qc);

    private static Rig Setup(bool library = true, string machineExtra = "", bool depositChemistry = false, string mm = "1.1.11", bool design = false, bool writeSdrf = false, bool ionTrapLibrary = false)
    {
        string root = TestSupport.TempDir();
        // A MetaMorpheus "install": the fake CMD, and the Mods and Contaminants folders the engine reads beside it.
        string install = Path.Combine(root, "MetaMorpheus-1.1.11");
        Directory.CreateDirectory(install);
        foreach (string f in Directory.EnumerateFiles(FakeBin)) File.Copy(f, Path.Combine(install, Path.GetFileName(f)));
        TestSupport.WriteFile(Directory.CreateDirectory(Path.Combine(install, "Mods")).FullName, "Mods.txt",
            "ID   Acetylation\nTG   K\nMT   Common Biological\n//\nID   GG (Ubiquitination Site)\nTG   K\nMT   Trypsin Digested\n//\n");
        TestSupport.WriteFile(Directory.CreateDirectory(Path.Combine(install, "Contaminants")).FullName, "MetaMorpheusContaminants.xml",
            "<uniprot>\n<entry>\n<accession>P02769</accession>\n</entry>\n<entry>\n<accession>P04264</accession>\n</entry>\n</uniprot>\n");
        string db = Directory.CreateDirectory(Path.Combine(root, "db")).FullName;
        TestSupport.WriteFile(db, "proteome.xml", "<uniprot>\n<entry>\n<accession>Q8WZ42</accession>\n</entry>\n<entry>\n<accession>P04264</accession>\n</entry>\n</uniprot>\n");
        var machine = Machine.Load(TestSupport.WriteFile(root, "machine.toml",
            // CMD.dll, run as `dotnet CMD.dll`: the one launch that works on every OS (the apphost is CMD.exe only on Windows).
            $"work_root = '{root}'\ndatabase_dir = '{db}'\nmax_threads = 4\n{machineExtra}[metamorpheus]\n\"{mm}\" = '{Path.Combine(install, "CMD.dll")}'\n"));
        var profile = ProfileLoader.Load(TestSupport.WriteFile(root, "profile.toml", $"""
            id = "test-dda"
            version = 1
            [accepts]
            acquisition = ["dda"]
            [engine]
            metamorpheus = "{mm}"
            tasks = ["Calibration", "Gptmd", "Search"]
            gptmd_extra_mods = ["Trypsin Digested\tGG (Ubiquitination Site) on K"]
            spectral_library = {(library ? "true" : "false")}
            {(depositChemistry ? "chemistry = \"deposit\"" : "")}
            {(writeSdrf ? "write_sdrf = true" : "")}
            {(ionTrapLibrary ? "ion_trap_library = true" : "")}
            [databases.human]
            proteome = "proteome.xml"
            taxon = 9606
            [contaminants]
            panel = "MetaMorpheusContaminants.xml"
            [quant]
            method = "flashlfq"
            mbr = true
            {(design ? "design = \"sdrf\"" : "")}
            [deposit]
            max_files = 60
            [qc]
            ms2_analyzer = "orbitrap"
            """));
        string spectra = Directory.CreateDirectory(Path.Combine(root, "run", "02_fetch", "spectra")).FullName;
        TestSupport.WriteFile(spectra, "a.raw", "x");
        TestSupport.WriteFile(spectra, "b.raw", "y");
        string qc = Directory.CreateDirectory(Path.Combine(root, "run", "02b_qc")).FullName;
        TestSupport.WriteFile(qc, "qc_report.json", """{"a.raw":{"pass":true,"ms2":20},"b.raw":{"pass":true,"ms2":20}}""");
        TestSupport.WriteFile(qc, "provenance.json", """{"schema":"aging-provenance/3","stage":"qc_spectra","outputs":[],"inputs":[]}""");
        return new Rig(root, machine, profile, spectra, qc);
    }

    private static SearchRequest Req(Rig r, string outName, string acc = "PXD000301") =>
        new(r.Profile, "human", r.Machine, r.Spectra, Path.Combine(r.Root, "run", outName), r.Qc, Array.Empty<string>(), Array.Empty<string>(), "2026-09-28", acc);

    private static void QcFragmentation(Rig r, string a, string b) => TestSupport.WriteFile(r.Qc, "qc_report.json",
        """{"a.raw":{"pass":true,"ms2":20,"fragmentation":""" + a + """},"b.raw":{"pass":true,"ms2":20,"fragmentation":""" + b + "}}");

    private const string OrbitrapCid = """{"dissociation_type":"CID","low_res":false}""";
    private const string IonTrapCid = """{"dissociation_type":"LowCID","low_res":true}""";

    [Test]
    public void AnIonTrapLibraryNeedsTheProfilesLibrary()
    {
        var e = Assert.Throws<ConfigException>(() => Setup(library: false, ionTrapLibrary: true));
        Assert.That(e!.Message, Does.Contain("engine.ion_trap_library needs engine.spectral_library = true"));
    }

    // Without engine.ion_trap_library (every profile version before decision 0092's), an ion-trap search still has none.
    [Test]
    public async Task WithoutTheProfilesIonTrapLibraryAnIonTrapSearchStillHasNone()
    {
        var rig = Setup();
        QcFragmentation(rig, IonTrapCid, IonTrapCid);
        var o = await SearchStage.RunAsync(Req(rig, "04_search"), CancellationToken.None);
        Assert.That(JsonNode.Parse(File.ReadAllText(o.ProvenanceFile))!["spectral_library"], Is.Null);
    }

    // Decision 0092 (engine.ion_trap_library): an ion-trap deposit's search only READS its chain (neither switch set), and
    // PXReprise builds the next version from the search's PSMs. The fake replays a real MetaMorpheus search task, whose
    // table holds 48 precursors at q <= 0.01.
    [Test]
    public async Task AnIonTrapSearchReadsItsChainAndPxRepriseBuildsTheNextVersionFromItsPsms()
    {
        var rig = Setup(ionTrapLibrary: true);
        QcFragmentation(rig, IonTrapCid, IonTrapCid);
        Environment.SetEnvironmentVariable("FAKE_MM_REPLAY", LibraryFromPsmsTests.Task);
        try
        {
            var first = await SearchStage.RunAsync(Req(rig, "04_search"), CancellationToken.None);
            var second = await SearchStage.RunAsync(Req(rig, "04_search_2", "PXD000302"), CancellationToken.None);
            JsonNode P(SearchOutcome o) => JsonNode.Parse(File.ReadAllText(o.ProvenanceFile))!;
            string Task(string outName) => File.ReadAllText(Path.Combine(rig.Root, "run", outName, "tasks", "3_SearchTask.toml"));
            var l1 = P(first)["spectral_library"]!;
            var l2 = P(second)["spectral_library"]!;
            Assert.Multiple(() =>
            {
                Assert.That((first.Success, second.Success), Is.EqualTo((true, true)));
                Assert.That((l1["organism"]!.GetValue<string>(), l1["mode"]!.GetValue<string>(), l1["metamorpheus_mode"]!.GetValue<string>()),
                    Is.EqualTo(("human_lowcid", "write", "read")));
                Assert.That((int)l1["built_from_psms"]!["added"]!, Is.EqualTo(48));
                Assert.That((int)l1["written"]!["version"]!, Is.EqualTo(1));
                Assert.That(Task("04_search"), Does.Contain("WriteSpectralLibrary = false\r\n").And.Contain("UpdateSpectralLibrary = false\r\n"),
                    "MetaMorpheus never writes an ion-trap library: either switch matches fragments at every charge");
                Assert.That((l2["mode"]!.GetValue<string>(), l2["metamorpheus_mode"]!.GetValue<string>()), Is.EqualTo(("update", "read")));
                Assert.That(l2["library_in"]!.GetValue<string>(), Does.EndWith("human_lowcid.v001.msp"), "the search reads the chain");
                Assert.That(Task("04_search_2"), Does.Contain("WriteSpectralLibrary = false\r\n").And.Contain("UpdateSpectralLibrary = false\r\n"));
                Assert.That((int)l2["built_from_psms"]!["added"]!, Is.EqualTo(0), "the same PSMs again: every precursor is in the parent");
                Assert.That((int)l2["built_from_psms"]!["parent_kept"]! + (int)l2["built_from_psms"]!["replaced"]!, Is.EqualTo((int)l1["written"]!["n_spectra"]!));
                Assert.That((int)l2["written"]!["version"]!, Is.EqualTo(2));
            });
        }
        finally { Environment.SetEnvironmentVariable("FAKE_MM_REPLAY", null); }
    }

    // 2026-11-24 (the maintainer: "make sure each fragmentation type is building and using a spectrum library. When there is
    // no library to begin with ... write spectrum library ... when there is a library ... update spectrum library"): a
    // high-resolution CID deposit writes a chain of its own beside the HCD one, and the next CID deposit updates it.
    // Ion-trap MS2, and files that disagree, get none.
    [Test]
    public async Task EachFragmentationTypeWritesThenUpdatesItsOwnChain()
    {
        var rig = Setup();
        Assume.That((await SearchStage.RunAsync(Req(rig, "04_search"), CancellationToken.None)).Success, "an HCD search writes human v1");

        QcFragmentation(rig, OrbitrapCid, OrbitrapCid);
        var cid1 = await SearchStage.RunAsync(Req(rig, "04_search_2", "PXD000302"), CancellationToken.None);
        var cid2 = await SearchStage.RunAsync(Req(rig, "04_search_3", "PXD000303"), CancellationToken.None);
        QcFragmentation(rig, """{"dissociation_type":"LowCID","low_res":true}""", """{"dissociation_type":"LowCID","low_res":true}""");
        var ionTrap = await SearchStage.RunAsync(Req(rig, "04_search_4", "PXD000304"), CancellationToken.None);
        QcFragmentation(rig, OrbitrapCid, """{"dissociation_type":"HCD","low_res":false}""");
        var mixed = await SearchStage.RunAsync(Req(rig, "04_search_5", "PXD000305"), CancellationToken.None);

        JsonNode P(SearchOutcome o) => JsonNode.Parse(File.ReadAllText(o.ProvenanceFile))!;
        IEnumerable<string> Notes(SearchOutcome o) => P(o)["notes"]!.AsArray().Select(n => n!.GetValue<string>());
        Assert.Multiple(() =>
        {
            Assert.That((cid1.Success, cid2.Success, ionTrap.Success, mixed.Success), Is.EqualTo((true, true, true, true)));
            Assert.That(P(cid1)["spectral_library"]!["organism"]!.GetValue<string>(), Is.EqualTo("human_cid"));
            Assert.That(P(cid1)["spectral_library"]!["mode"]!.GetValue<string>(), Is.EqualTo("write"), "blank, though human (HCD) has v1");
            Assert.That(P(cid1)["spectral_library"]!["fragmentation"]!.GetValue<string>(), Is.EqualTo("CID"));
            Assert.That(P(cid2)["spectral_library"]!["mode"]!.GetValue<string>(), Is.EqualTo("update"));
            Assert.That(P(cid2)["spectral_library"]!["library_in"]!.GetValue<string>(), Does.EndWith("human_cid.v001.msp"));
            Assert.That(P(ionTrap)["spectral_library"], Is.Null);
            Assert.That(Notes(ionTrap), Has.Some.Contains("spectral library OFF for this search: its MS2 is LowCID (low-res MS2)"));
            Assert.That(P(mixed)["spectral_library"], Is.Null);
            Assert.That(Notes(mixed), Has.Some.Contains("a library holds one fragmentation type, and the files differ"));
        });
        Assert.That(SpectralLibrary.Plan(rig.Machine.SpectralLibraryRoot, "human").ParentVersion, Is.EqualTo(1), "the HCD chain was not touched");
    }

    // v0.4.45 (PXD025746, 2026-11-11): its iodoTMT search failed while updating mouse_tmt6plex, and the batch then searched
    // every deposit without a library: PXD027232 (human) and PXD034029 (mouse TMT11) too. Only the chain that failed is off.
    [Test]
    public async Task AChainTheBatchSwitchedOffIsNotReadAndEveryOtherChainIs()
    {
        var rig = Setup();
        Assume.That((await SearchStage.RunAsync(Req(rig, "04_search"), CancellationToken.None)).Success, "the first search writes human v1");

        var off = await SearchStage.RunAsync(Req(rig, "04_search_2", "PXD000302") with { LibraryChainsOff = new[] { "human" } }, CancellationToken.None);
        var other = await SearchStage.RunAsync(Req(rig, "04_search_3", "PXD000303") with { LibraryChainsOff = new[] { "mouse_tmt6plex" } }, CancellationToken.None);

        var pOff = JsonNode.Parse(File.ReadAllText(off.ProvenanceFile))!;
        var pOther = JsonNode.Parse(File.ReadAllText(other.ProvenanceFile))!;
        Assert.Multiple(() =>
        {
            Assert.That((off.Success, other.Success), Is.EqualTo((true, true)));
            Assert.That(pOff["spectral_library"], Is.Null, "the chain that failed is not read");
            Assert.That(pOff["notes"]!.AsArray().Select(n => n!.GetValue<string>()),
                Has.Some.Contains("spectral library human switched OFF for this search by the batch"));
            Assert.That(pOther["spectral_library"]!["organism"]!.GetValue<string>(), Is.EqualTo("human"));
            Assert.That(pOther["spectral_library"]!["mode"]!.GetValue<string>(), Is.EqualTo("update"), "another chain's failure leaves this one on");
        });
    }

    [Test]
    public async Task ASearchWritesTheLibraryAndTheNextOneUpdatesItWithTheRecordIntact()
    {
        var rig = Setup();
        var first = await SearchStage.RunAsync(Req(rig, "04_search"), CancellationToken.None);
        var second = await SearchStage.RunAsync(Req(rig, "04_search_2", "PXD000302"), CancellationToken.None);
        Assert.That((first.Success, second.Success), Is.EqualTo((true, true)));

        var p1 = JsonNode.Parse(File.ReadAllText(first.ProvenanceFile))!;
        var p2 = JsonNode.Parse(File.ReadAllText(second.ProvenanceFile))!;
        Assert.Multiple(() =>
        {
            Assert.That(p1["schema"]!.GetValue<string>(), Is.EqualTo("aging-provenance/3"));
            Assert.That(p1["spectral_library"]!["mode"]!.GetValue<string>(), Is.EqualTo("write"));
            Assert.That((int)p1["spectral_library"]!["written"]!["version"]!, Is.EqualTo(1));
            Assert.That(p2["spectral_library"]!["mode"]!.GetValue<string>(), Is.EqualTo("update"));
            Assert.That((int)p2["spectral_library"]!["written"]!["n_spectra"]!, Is.EqualTo(3), "2 carried + 1 new");
            Assert.That((int)p1["id_rate"]!["psms_1pct"]!, Is.EqualTo(8));
            Assert.That((int)p1["id_rate"]!["ms2"]!, Is.EqualTo(40));
            Assert.That((int)p1["mbr"]!["mbr_kept"]!, Is.EqualTo(1));
            Assert.That((double)p1["contamination"]!["psm_share"]!, Is.EqualTo(0.1111));
            // P04264 is in both the panel and the proteome: the shared list the upper bound uses.
            Assert.That((int)p1["contamination"]!["shared_accessions_n"]!, Is.EqualTo(1));
            Assert.That(p1["gptmd_extra_mods"]!.AsArray(), Has.Count.EqualTo(1));
            // G33: every database GPTMD wrote is an output with its sha256, the proteome the search loaded included,
            // not just the first file found (that was the contaminants).
            var gptmdOutputs = p1["outputs"]!.AsArray().Where(o => o!["path"]!.GetValue<string>().EndsWith("GPTMD.xml", StringComparison.Ordinal)).ToList();
            Assert.That(gptmdOutputs.Select(o => Path.GetFileName(o!["path"]!.GetValue<string>())),
                Is.EquivalentTo(new[] { "db-GPTMD.xml", "MetaMorpheusContaminantsGPTMD.xml" }));
            Assert.That(gptmdOutputs.All(o => o!["sha256"]!.GetValue<string>().Length == 64));
        });
        string search = File.ReadAllText(Path.Combine(rig.Root, "run", "04_search_2", "tasks", "3_SearchTask.toml"));
        Assert.That(search, Does.Contain("UpdateSpectralLibrary = true\r\n").And.Contain("WriteSpectralLibrary = false\r\n")
            .And.Contain("MatchBetweenRuns = true\r\n").And.Contain("MaxThreadsToUsePerFile = 4\r\n"));
    }

    // Decision 0115: a search worker's search reads the chain's current version and writes none. MetaMorpheus gets neither
    // switch, the shared remote is never opened, and nothing is built or registered after it; the controller builds the next
    // version from the returned PSMs.
    [Test]
    public async Task AReadOnlySearchReadsTheChainAndWritesNone()
    {
        string remote = Path.Combine(TestSupport.TempDir(), "remote");
        var rig = Setup(machineExtra: $"spectral_library_remote = '{remote}'\n");
        var first = await SearchStage.RunAsync(Req(rig, "04_search"), CancellationToken.None);
        Assert.That(first.Success, Is.True);
        string registry = SpectralLibrary.RegistryPath(rig.Machine.SpectralLibraryRoot);
        string registryBefore = File.ReadAllText(registry);
        string[] RemoteFiles() => Directory.Exists(remote) ? Directory.EnumerateFiles(remote, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray() : [];
        var remoteBefore = RemoteFiles();
        string[] libraryFiles = Directory.EnumerateFiles(rig.Machine.SpectralLibraryRoot, "*", SearchOption.AllDirectories).ToArray();

        var read = await SearchStage.RunAsync(Req(rig, "04_search_2", "PXD000302") with { LibraryReadOnly = true }, CancellationToken.None);

        var p = JsonNode.Parse(File.ReadAllText(read.ProvenanceFile))!;
        var lib = p["spectral_library"]!;
        string task = File.ReadAllText(Path.Combine(rig.Root, "run", "04_search_2", "tasks", "3_SearchTask.toml"));
        Assert.Multiple(() =>
        {
            Assert.That(read.Success, Is.True);
            Assert.That(task, Does.Contain("UpdateSpectralLibrary = false\r\n").And.Contain("WriteSpectralLibrary = false\r\n"), "neither switch");
            Assert.That((lib["mode"]!.GetValue<string>(), lib["metamorpheus_mode"]!.GetValue<string>()), Is.EqualTo(("read", "read")));
            Assert.That((int)lib["parent_version"]!, Is.EqualTo(1), "the version it read");
            Assert.That(lib["written"], Is.Null, "nothing registered");
            Assert.That(lib["remote"], Is.Null, "the remote is never opened");
            Assert.That(File.ReadAllText(registry), Is.EqualTo(registryBefore), "the registry is unchanged");
            Assert.That(Directory.EnumerateFiles(rig.Machine.SpectralLibraryRoot, "*", SearchOption.AllDirectories), Is.EquivalentTo(libraryFiles));
            Assert.That(RemoteFiles(), Is.EqualTo(remoteBefore), "nothing claimed in the remote");
            string libraryName = Path.GetFileName(lib["library_in"]!.GetValue<string>());
            var input = p["inputs"]!.AsArray().Single(i => Path.GetFileName(i!["path"]!.GetValue<string>()) == libraryName);
            Assert.That(input!["sha256"]!.GetValue<string>(), Has.Length.EqualTo(64), "the library read is an input with its sha256");
            Assert.That(p["notes"]!.AsArray().Select(n => n!.GetValue<string>()), Has.Some.Contains("read only (decision 0115), v001"));
        });
    }

    [Test]
    public async Task AReadOnlySearchOfAChainWithNoVersionSearchesWithoutALibrary()
    {
        var rig = Setup();
        var read = await SearchStage.RunAsync(Req(rig, "04_search") with { LibraryReadOnly = true }, CancellationToken.None);
        var p = JsonNode.Parse(File.ReadAllText(read.ProvenanceFile))!;
        string task = File.ReadAllText(Path.Combine(rig.Root, "run", "04_search", "tasks", "3_SearchTask.toml"));
        Assert.Multiple(() =>
        {
            Assert.That(read.Success, Is.True);
            Assert.That(p["spectral_library"], Is.Null);
            Assert.That(task, Does.Contain("WriteSpectralLibrary = false\r\n"), "a read-only search never starts a chain");
            Assert.That(File.Exists(SpectralLibrary.RegistryPath(rig.Machine.SpectralLibraryRoot)), Is.False);
            Assert.That(p["notes"]!.AsArray().Select(n => n!.GetValue<string>()), Has.Some.Contains("the chain has no version yet"));
        });
    }

    [Test]
    public void TheLibraryOptionTakesReadOnly()
    {
        Assert.That(Program.LibraryReadOnly(null), Is.False);
        Assert.That(Program.LibraryReadOnly("read"), Is.True);
        Assert.That(() => Program.LibraryReadOnly("write"), Throws.InstanceOf<UsageException>().With.Message.Contains("the only value is read"));
    }

    // G19 (D23, D24, D27): the deposit's chemistry reaches MetaMorpheus: cysteine mods in every task, a protease per raw
    // file in <raw>.toml, and the facts with their sources in the provenance.
    private static PXReprise.Discovery.DepositChemistry Nem(IReadOnlyDictionary<string, string>? perFile = null) => new(
        new("Glu-C", PXReprise.Discovery.ChemistrySource.ProtocolText, "digested with Glu-C"), perFile,
        new("Nethylmaleimide + NEM:2H(5)", PXReprise.Discovery.ChemistrySource.PridePtm),
        new[] { new PXReprise.Discovery.CysMod("Nethylmaleimide", "UNIMOD:108", false), new PXReprise.Discovery.CysMod("NEM:2H(5)", "UNIMOD:776", false) },
        new("label_free", PXReprise.Discovery.ChemistrySource.Default), null);

    // v0.4.28 (PXD006815, a MED-FASP chymotrypsin fraction): a custom protease named per file reaches MetaMorpheus. Its
    // entry is installed into MetaMorpheus's settings folder before the search, and the provenance records it.
    [Test]
    public async Task ACustomProteaseNamedPerFileIsInstalledBeforeTheSearchAndRecorded()
    {
        CustomProteases.Load(Path.Combine(TestSupport.ProfilesDir, "lists", CustomProteases.FileName));
        var rig = Setup(library: false, depositChemistry: true);
        // The fake MetaMorpheus does not seed a settings folder as the real one does (-g --mmsettings): one is made here.
        Directory.CreateDirectory(Path.Combine(rig.Root, "mm_settings", "1.1.11", "Mods"));
        var perFile = new Dictionary<string, string> { ["a.raw"] = "trypsin", ["b.raw"] = CustomProteases.TrypsinChymotrypsin };
        var o = await SearchStage.RunAsync(Req(rig, "04_search") with { Chemistry = Nem(perFile) }, CancellationToken.None);
        Assert.That(o.Success, Is.True);
        Assert.That(File.ReadAllText(Path.Combine(rig.Spectra, "b.toml")), Does.Contain($"DigestionAgent = \"{CustomProteases.TrypsinChymotrypsin}\""));

        var prov = JsonNode.Parse(File.ReadAllText(o.ProvenanceFile))!;
        string installed = prov["inputs"]!.AsArray().Select(i => i!["path"]!.GetValue<string>()).Single(p => p.EndsWith(CustomProteases.MetaMorpheusFileName));
        // Provenance records an input under the work root relative to it.
        Assert.That(File.ReadAllText(Path.Combine(rig.Root, installed)), Does.Contain("trypsin+chymotrypsin\tK|,R|,F[P]|,W[P]|,Y[P]|,L[P]|\tfull"));
        static IEnumerable<string> Notes(JsonNode p) => p["notes"]!.AsArray().Select(n => n!.GetValue<string>());
        Assert.That(Notes(prov), Has.Some.StartsWith($"custom protease(s) {CustomProteases.TrypsinChymotrypsin} from {CustomProteases.FileName}"));

        // A search naming no custom protease installs nothing.
        var plain = await SearchStage.RunAsync(Req(rig, "04_search_2") with { Chemistry = Nem() }, CancellationToken.None);
        Assert.That(Notes(JsonNode.Parse(File.ReadAllText(plain.ProvenanceFile))!), Has.None.Contains("custom protease"));
    }

    // D110 (the user, 2026-12-09): a protease's own remnant reaches the GPTMD task only for a deposit that protease cut. The
    // search records the profile's table in params.json, what it offered in provenance, and the reagent beside a GG offer.
    [Test]
    public async Task AProteasesRemnantGoesToGptmdOnlyForTheDepositItCut()
    {
        var rig = Setup(library: false, depositChemistry: true);
        var table = new SortedDictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal) { ["trypsin"] = new[] { SearchStage.UbiquitinGg } };
        var profile = rig.Profile with { GptmdExtraMods = Array.Empty<string>(), ProteaseMods = table };
        var cam = new PXReprise.Discovery.DepositChemistry(
            new("trypsin", PXReprise.Discovery.ChemistrySource.ProtocolText, "digested with trypsin"), null,
            new("Carbamidomethyl", PXReprise.Discovery.ChemistrySource.ProtocolText, "alkylated with iodoacetamide"),
            new[] { new PXReprise.Discovery.CysMod("Carbamidomethyl", "UNIMOD:4", true) },
            new("label_free", PXReprise.Discovery.ChemistrySource.Default), null);
        static IEnumerable<string> Notes(JsonNode p) => p["notes"]!.AsArray().Select(n => n!.GetValue<string>());
        string Gptmd(string outName) => File.ReadAllText(Path.Combine(rig.Root, "run", outName, "tasks", "2_GptmdTask.toml"));

        var o = await SearchStage.RunAsync(Req(rig, "04_search") with { Profile = profile, Chemistry = cam }, CancellationToken.None);
        Assert.That(o.Success, Is.True);
        Assert.That(Gptmd("04_search"), Does.Contain(@"Trypsin Digested\tGG (Ubiquitination Site) on K"));
        var prov = JsonNode.Parse(File.ReadAllText(o.ProvenanceFile))!;
        Assert.Multiple(() =>
        {
            Assert.That(prov["protease_mods"]!["proteases"]!.AsArray().Select(x => x!.GetValue<string>()), Is.EqualTo(new[] { "trypsin" }));
            Assert.That(prov["protease_mods"]!["gptmd"]![0]!["mod"]!.GetValue<string>(), Is.EqualTo(SearchStage.UbiquitinGg));
            Assert.That(prov["chemistry"]!["alkylation_reagent"]!.GetValue<string>(), Is.EqualTo("iodoacetamide"));
            Assert.That(Notes(prov), Has.Some.EndsWith("left by the deposit's protease (trypsin; D110)"));
            Assert.That(Notes(prov), Has.Some.StartsWith("GG on K is offered to GPTMD on a carbamidomethylated deposit (reagent: iodoacetamide)"));
            var search = JsonNode.Parse(File.ReadAllText(Path.Combine(rig.Root, "run", "04_search", "params.json")))!["search"]!;
            Assert.That(search["protease_mods"]!["trypsin"]![0]!.GetValue<string>(), Is.EqualTo(SearchStage.UbiquitinGg));
        });

        // A Lys-C deposit: no GG, and the provenance says so.
        var lysc = cam with { Protease = new("Lys-C|P", PXReprise.Discovery.ChemistrySource.ProtocolText, "Lys-C") };
        var o2 = await SearchStage.RunAsync(Req(rig, "04_search_2") with { Profile = profile, Chemistry = lysc }, CancellationToken.None);
        Assert.That(o2.Success, Is.True);
        Assert.That(Gptmd("04_search_2"), Does.Not.Contain("GG (Ubiquitination Site)"));
        var prov2 = JsonNode.Parse(File.ReadAllText(o2.ProvenanceFile))!;
        Assert.That(prov2["protease_mods"]!["gptmd"]!.AsArray(), Is.Empty);
        Assert.That(Notes(prov2), Has.Some.StartsWith("no protease remnant offered to GPTMD").And.Some.Contains("Lys-C|P"));
        Assert.That(Notes(prov2), Has.None.StartsWith("GG on K is offered"));
    }

    [Test]
    public async Task ADepositsChemistryReachesEveryTaskAndEachRawFile()
    {
        var rig = Setup(library: false, depositChemistry: true);
        var perFile = new Dictionary<string, string> { ["a.raw"] = "Glu-C", ["b.raw"] = "Asp-N" };
        var o = await SearchStage.RunAsync(Req(rig, "04_search") with { Chemistry = Nem(perFile) }, CancellationToken.None);
        Assert.That(o.Success, Is.True);
        foreach (string task in new[] { "1_CalibrationTask.toml", "2_GptmdTask.toml", "3_SearchTask.toml" })
        {
            string text = File.ReadAllText(Path.Combine(rig.Root, "run", "04_search", "tasks", task));
            Assert.That(text, Does.Contain("ListOfModsFixed = \"\"").And.Contain(@"Unimod\tNethylmaleimide on C\t\tUnimod\tNEM:2H(5) on C"), task);
            Assert.That(text, Does.Contain("Protease = \"trypsin\""), "per-file proteases: the task keeps its default");
        }
        Assert.That(File.ReadAllText(Path.Combine(rig.Spectra, "a.toml")), Does.StartWith(SearchStage.PerFileTomlMarker).And.Contain("DigestionAgent = \"Glu-C\""));
        Assert.That(File.ReadAllText(Path.Combine(rig.Spectra, "b.toml")), Does.Contain("DigestionAgent = \"Asp-N\""));
        var prov = JsonNode.Parse(File.ReadAllText(o.ProvenanceFile))!;
        Assert.That(prov["chemistry"]!["cysteine_mods"]![1]!["metamorpheus"]!.GetValue<string>(), Is.EqualTo("Unimod\tNEM:2H(5) on C"));
        Assert.That(prov["chemistry"]!["guessed"]!.GetValue<bool>(), Is.True, "the protease came from protocol text");

        // One protease for the whole deposit goes in the task files, and our stale per-file tomls are removed.
        var single = await SearchStage.RunAsync(Req(rig, "04_search_2") with { Chemistry = Nem() }, CancellationToken.None);
        Assert.That(single.Success, Is.True);
        Assert.That(File.ReadAllText(Path.Combine(rig.Root, "run", "04_search_2", "tasks", "3_SearchTask.toml")), Does.Contain("Protease = \"Glu-C\""));
        Assert.That(File.Exists(Path.Combine(rig.Spectra, "a.toml")), Is.False);
    }

    // v0.4.26 (the user, 2026-10-19: "explore using metamorpheus master instead of the release"): a build of master says
    // "Not a release version." where a release prints its number, so a commit pin is checked by the commit --help names.
    [Test]
    public async Task ACommitPinnedBuildIsCheckedByItsCommitAndRecordsNoRelease()
    {
        var rig = Setup(library: false, mm: "master@0123456789a");
        Environment.SetEnvironmentVariable("FAKE_MM_RELEASE", "Not a release version.");
        try
        {
            var o = await SearchStage.RunAsync(Req(rig, "04_search"), CancellationToken.None);
            Assert.That(o.Success, Is.True);
            var tool = JsonNode.Parse(File.ReadAllText(o.ProvenanceFile))!["tools"]!["MetaMorpheus"]!;
            Assert.Multiple(() =>
            {
                Assert.That(tool["release"], Is.Null, "a commit build is no release");
                Assert.That(tool["commit"]!.GetValue<string>(), Is.EqualTo("0123456789abcdef0123456789abcdef01234567"));
                Assert.That(tool["expected_release"]!.GetValue<string>(), Is.EqualTo("master@0123456789a"));
            });
        }
        finally { Environment.SetEnvironmentVariable("FAKE_MM_RELEASE", null); }
    }

    // PXR-R80 (dataRepo): a MetaMorpheus 1.1.15 search records, in its identification_filter, whether PEP was trained under
    // the PEP q-value filter, and none under another; and its id_rate files no count under the q-value-and-notch
    // definition, a bare "q-value" one included. results.txt is 1.1.15's own (ResultsTxtSamples).
    [Test]
    public async Task A1115SearchRecordsWhetherPepTrainedAndFilesNoCountUnderTheOldDefinition()
    {
        var rig = Setup(library: false, mm: "1.1.15");
        Environment.SetEnvironmentVariable("FAKE_MM_RELEASE", "1.1.15");
        try
        {
            async Task<JsonNode> Search(string outName, string results)
            {
                Environment.SetEnvironmentVariable("FAKE_MM_RESULTS", TestSupport.WriteFile(rig.Root, outName + ".results.txt", results));
                var o = await SearchStage.RunAsync(Req(rig, outName), CancellationToken.None);
                Assert.That(o.Success, Is.True);
                return JsonNode.Parse(File.ReadAllText(o.ProvenanceFile))!;
            }

            var pep = await Search("04_search_pep", ResultsTxtSamples.Lfq1115PepNotTrained);
            var q = await Search("04_search_q", ResultsTxtSamples.Lfq1115QValue);
            Assert.Multiple(() =>
            {
                Assert.That(pep["identification_filter"]!["pep_trained"]!.ToJsonString(), Is.EqualTo("""{"trypsin":false}"""));
                Assert.That(pep["identification_filter"]!["notes"]!.AsArray(), Has.Count.EqualTo(2), "the sentences stay in the notes");
                Assert.That(pep["id_rate"]!["psms_1pct"], Is.Null);
                Assert.That((pep["id_rate"]!["filter"]!.GetValue<string>(), (int)pep["id_rate"]!["psms_filter_1pct"]!), Is.EqualTo(("pep q-value", 332)));

                Assert.That(q["identification_filter"]!.AsObject().TryGetPropertyValue("pep_trained", out var none) && none is null, Is.True,
                    "another filter: null");
                Assert.That(q["id_rate"]!["psms_1pct"], Is.Null, "1.1.15's bare q-value is not the definition's rule");
                Assert.That((q["id_rate"]!["filter"]!.GetValue<string>(), (int)q["id_rate"]!["psms_filter_1pct"]!), Is.EqualTo(("q-value", 332)));
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable("FAKE_MM_RELEASE", null);
            Environment.SetEnvironmentVariable("FAKE_MM_RESULTS", null);
        }
    }

    // Decision 0123 (QuantProject PXR-M1): from the release after 1.1.16 every search asked to quantify writes how it did. One
    // without the file fails, says so apart from any other failure, and its library never becomes the next search's parent.
    [Test]
    public async Task ASearchWithoutItsQuantificationMethodsFailsForThatAlone()
    {
        var rig = Setup(mm: "1.1.17");
        Environment.SetEnvironmentVariable("FAKE_MM_RELEASE", "1.1.17");
        try
        {
            Environment.SetEnvironmentVariable("FAKE_MM_NO_METHODS", "1");
            var without = await SearchStage.RunAsync(Req(rig, "04_search"), CancellationToken.None);
            Environment.SetEnvironmentVariable("FAKE_MM_NO_PROTEIN_GROUPS", "1");
            var noQuant = await SearchStage.RunAsync(Req(rig, "04_search_2"), CancellationToken.None);
            Environment.SetEnvironmentVariable("FAKE_MM_NO_PROTEIN_GROUPS", null);
            Environment.SetEnvironmentVariable("FAKE_MM_NO_METHODS", null);
            var with = await SearchStage.RunAsync(Req(rig, "04_search_3"), CancellationToken.None);

            string record = File.ReadAllText(without.ProvenanceFile);
            Assert.Multiple(() =>
            {
                Assert.That((without.Success, without.ExitCode, without.NoQuantificationMethods), Is.EqualTo((false, 0, true)));
                Assert.That(record, Does.Contain("MetaMorpheus 1.1.17 writes QuantificationMethods.md").And.Contain("spectral library NOT registered"));
                Assert.That((noQuant.Success, noQuant.NoQuantificationMethods), Is.EqualTo((false, false)), "FlashLFQ failed: not for the file");
                Assert.That((with.Success, with.NoQuantificationMethods), Is.EqualTo((true, false)));
                Assert.That((int)JsonNode.Parse(File.ReadAllText(with.ProvenanceFile))!["spectral_library"]!["written"]!["version"]!, Is.EqualTo(1),
                    "the first library version is the first search's that had the file");
            });
        }
        finally
        {
            foreach (string v in new[] { "FAKE_MM_RELEASE", "FAKE_MM_NO_METHODS", "FAKE_MM_NO_PROTEIN_GROUPS" }) Environment.SetEnvironmentVariable(v, null);
        }
    }

    // The same through the batch's own path, from the search that lacks the file to its end. Each raw is a finished calibration,
    // so the full QC keeps its verdict and neither search calibrates anything.
    [TestCase(true)]
    [TestCase(false)]
    public async Task TheBatchSearchesItAgainFromItsCalibrationsAndDeliversNothingWithoutTheFile(bool secondHasIt)
    {
        const string acc = "PXD000301";
        var rig = Setup(mm: "1.1.17");
        string argsLog = Path.Combine(rig.Root, "args.log"), run = Path.Combine(rig.Root, "runs", acc);
        void Env(string name, string? value) => Environment.SetEnvironmentVariable(name, value);
        Env("FAKE_MM_RELEASE", "1.1.17");
        try
        {
            Env("FAKE_MM_CALIBRATE", "all");
            Assume.That((await SearchStage.RunAsync(Req(rig, "04_search"), CancellationToken.None)).Success);
            Directory.CreateDirectory(Path.GetDirectoryName(run)!);
            Directory.Move(Path.Combine(rig.Root, "run"), run);
            Directory.Move(Path.Combine(run, "04_search"), Path.Combine(run, "04_search.interrupted-20261111T133322Z"));
            Assume.That(CalibratedStandIns.Harvest(run), Has.Count.EqualTo(2));

            var question = QuestionLoader.Load(TestSupport.WriteFile(rig.Root, "question.toml",
                TestSupport.MinimalQuestion.Replace("\"label-free-dda@1\", \"tmt-dda@1\"", "\"test-dda@1\"")
                + "\n[batch]\nrun_root = \"runs\"\nstate_dir = \"state\"\nqueue = \"queue.json\"\n"));
            var runner = new BatchRunner(question, new Dictionary<string, Profile> { ["test-dda@1"] = rig.Profile }, rig.Machine, new DifferentialStageTests.NoFiles(), new FakeSearch(), "2026-12-15")
            {
                FetchWholeForTest = (e, p, ct) => { if (secondHasIt) Env("FAKE_MM_NO_METHODS", null); return Task.FromResult(true); },
            };
            Env("FAKE_MM_NO_METHODS", "1");
            Env("FAKE_MM_ARGS_LOG", argsLog);
            await runner.SearchAndDeliverAsync(new QueueEntry(acc, "t", "human"), rig.Profile, CancellationToken.None);

            var entry = runner.State()["datasets"]![acc]!;
            string notices = Path.Combine(rig.Root, "runs", PXReprise.Discovery.Notices.FileName);
            Assert.Multiple(() =>
            {
                Assert.That(File.ReadAllLines(argsLog), Has.Length.EqualTo(2).And.All.Not.Contains("CalibrationTask.toml"), "two searches, no calibration");
                Assert.That(Directory.Exists(Path.Combine(run, entry["methods_file_again"]!.GetValue<string>())), Is.True, "the first search is kept aside");
                Assert.That((bool)JsonNode.Parse(File.ReadAllText(Path.Combine(run, "04_search", "provenance.json")))!["success"]!, Is.EqualTo(secondHasIt));
                Assert.That(File.Exists(notices), Is.EqualTo(!secondHasIt));
                if (secondHasIt) return;
                Assert.That(entry["status"]!.GetValue<string>(), Is.EqualTo("search_failed"));
                Assert.That(entry["detail"]!.GetValue<string>(), Does.EndWith("wrote no QuantificationMethods.md, twice"));
                Assert.That(runner.LibraryChainsOff, Is.Empty, "the library is not at fault");
            });
        }
        finally
        {
            foreach (string v in new[] { "FAKE_MM_RELEASE", "FAKE_MM_CALIBRATE", "FAKE_MM_NO_METHODS", "FAKE_MM_ARGS_LOG" }) Env(v, null);
        }
    }

    [TestCase("1.1.16", false)]
    [TestCase("1.1.17", true)]
    [TestCase("1.2.0", true)]
    [TestCase("master@609df503d", false)]
    public void OnlyAReleaseAfter1116IsHeldToTheMethodsFile(string metamorpheus, bool writes) =>
        Assert.That(SearchStage.WritesQuantificationMethods(metamorpheus), Is.EqualTo(writes));

    [TestCase("master@fedcba9876", null, "built from commit 0123456789abcdef")]
    [TestCase("1.1.11", "Not a release version.", "MetaMorpheus is unknown, test-dda@1 expects 1.1.11")]
    public void ABuildOtherThanTheOnePinnedIsRefused(string mm, string? banner, string message)
    {
        var rig = Setup(library: false, mm: mm);
        Environment.SetEnvironmentVariable("FAKE_MM_RELEASE", banner);
        try
        {
            Assert.That(async () => await SearchStage.RunAsync(Req(rig, "04_search"), CancellationToken.None),
                Throws.TypeOf<SearchSetupException>().With.Message.Contains(message));
        }
        finally { Environment.SetEnvironmentVariable("FAKE_MM_RELEASE", null); }
    }

    [TestCase("1.1.12", true)]
    [TestCase("master@3a6a766", false)]
    [TestCase("pxr-integration@d49de5f87281bfb7418d46a9f7f260b39fab538a", false)]
    public void APinNamesAReleaseOrACommit(string value, bool release)
    {
        var pin = MetaMorpheusPin.Parse(value);
        Assert.That((pin.Name, pin.IsRelease), Is.EqualTo((value, release)));
    }

    [TestCase("master")]
    [TestCase("master@3a6a76")]       // fewer than 7 hex digits
    [TestCase("master@3A6A76632")]    // git prints commits in lower case
    [TestCase("@3a6a76632")]
    [TestCase("1.1.12+3a6a76632")]
    public void AValueThatNamesNoBuildIsRefusedWhenTheProfileLoads(string value)
    {
        Assert.That(MetaMorpheusPin.TryParse(value, out _), Is.False);
        string root = TestSupport.TempDir();
        string file = TestSupport.WriteFile(root, "profile.toml", $"id = \"x\"\nversion = 1\n[accepts]\n[engine]\nmetamorpheus = \"{value}\"\ntasks = [\"Search\"]\n");
        Assert.That(() => ProfileLoader.Load(file), Throws.TypeOf<ConfigException>().With.Message.Contains("commit pin"));
    }

    [Test]
    public void ADepositChemistryProfileRefusesASearchWithoutOneAndAForeignPerFileToml()
    {
        var rig = Setup(library: false, depositChemistry: true);
        Assert.That(async () => await SearchStage.RunAsync(Req(rig, "04_search"), CancellationToken.None),
            Throws.TypeOf<PXReprise.Cli.UsageException>().With.Message.Contains("chemistry"));
        TestSupport.WriteFile(rig.Spectra, "a.toml", "Protease = \"trypsin\"\n");
        Assert.That(async () => await SearchStage.RunAsync(Req(rig, "04_search_x") with { Chemistry = Nem(new Dictionary<string, string> { ["a.raw"] = "Glu-C", ["b.raw"] = "Glu-C" }) }, CancellationToken.None),
            Throws.TypeOf<SearchSetupException>().With.Message.Contains("not written by PXReprise"));
    }

    // D27: MetaMorpheus only warns when it cannot use a modification, and searches on without it.
    [TestCase("Unrecognized mod Unimod\tBogus on C; are you using an old .toml?")]
    [TestCase("Problem parsing the file-specific toml a.toml: Unrecognized digestion agent")]
    public async Task ASilentlyIgnoredModificationOrPerFileTomlFailsTheSearch(string warning)
    {
        var rig = Setup(library: false, depositChemistry: true);
        Environment.SetEnvironmentVariable("FAKE_MM_WARN", warning);
        try
        {
            var o = await SearchStage.RunAsync(Req(rig, "04_search") with { Chemistry = Nem() }, CancellationToken.None);
            Assert.That(o.Success, Is.False);
            Assert.That(JsonNode.Parse(File.ReadAllText(o.ProvenanceFile))!["notes"]!.AsArray().Select(n => n!.GetValue<string>()),
                Has.Some.Contains("FAILED (G19/D27)"));
        }
        finally { Environment.SetEnvironmentVariable("FAKE_MM_WARN", null); }
    }

    [Test]
    public async Task ARawIsDeletedOnceItsCalibrationIsFinishedAndOneWithoutIsKept()
    {
        var rig = Setup();
        Environment.SetEnvironmentVariable("FAKE_MM_CALIBRATE", "a");
        try
        {
            var o = await SearchStage.RunAsync(Req(rig, "04_search"), CancellationToken.None);
            Assert.That(o.Success, Is.True);
            var p = JsonNode.Parse(File.ReadAllText(o.ProvenanceFile))!;
            Assert.Multiple(() =>
            {
                Assert.That(File.Exists(Path.Combine(rig.Spectra, "a.raw")), Is.False, "a was calibrated");
                Assert.That(File.Exists(Path.Combine(rig.Spectra, "b.raw")), Is.True, "b's calibration did not finish");
                Assert.That(p["raw_deleted_after_calibration"]!.AsArray().Select(n => n!.GetValue<string>()), Is.EqualTo(new[] { "a.raw" }));
                Assert.That(p["inputs"]!.AsArray().Select(n => n!["path"]!.GetValue<string>()), Has.Some.EndsWith("a.raw"), "hashed before the run");
            });
        }
        finally { Environment.SetEnvironmentVariable("FAKE_MM_CALIBRATE", null); }
    }

    [Test]
    public async Task TheMachineCanKeepCalibratedRaws()
    {
        var rig = Setup(machineExtra: "delete_raw_after_calibration = false\n");
        Environment.SetEnvironmentVariable("FAKE_MM_CALIBRATE", "all");
        try
        {
            var o = await SearchStage.RunAsync(Req(rig, "04_search"), CancellationToken.None);
            Assert.That(o.Success, Is.True);
            Assert.That(Directory.EnumerateFiles(rig.Spectra, "*.raw").Count(), Is.EqualTo(2));
            Assert.That(JsonNode.Parse(File.ReadAllText(o.ProvenanceFile))!["raw_deleted_after_calibration"], Is.Null);
        }
        finally { Environment.SetEnvironmentVariable("FAKE_MM_CALIBRATE", null); }
    }

    [Test]
    public void ASweepNeedsBothTheCalibratedFileAndItsSettingsFile()
    {
        string root = TestSupport.TempDir();
        string cal = Directory.CreateDirectory(Path.Combine(root, "mm", "Task1CalibrationTask")).FullName;
        string spectra = Directory.CreateDirectory(Path.Combine(root, "spectra")).FullName;
        var raws = new[] { "done", "notoml", "empty", "none" }.Select(n => TestSupport.WriteFile(spectra, n + ".raw", "r")).ToList();
        TestSupport.WriteFile(cal, "done-calib.mzML", "<mzML/>");
        TestSupport.WriteFile(cal, "done-calib.toml", "");
        TestSupport.WriteFile(cal, "notoml-calib.mzML", "<mzML/>");
        File.WriteAllText(Path.Combine(cal, "empty-calib.mzML"), "");
        TestSupport.WriteFile(cal, "empty-calib.toml", "");

        var gone = CalibratedRaws.Sweep(Path.Combine(root, "mm"), raws);

        Assert.That(gone.Select(Path.GetFileName), Is.EqualTo(new[] { "done.raw" }));
        Assert.That(Directory.EnumerateFiles(spectra).Select(Path.GetFileName).Order(), Is.EqualTo(new[] { "empty.raw", "none.raw", "notoml.raw" }));
        Assert.That(CalibratedRaws.Sweep(Path.Combine(root, "nothing"), raws), Is.Empty, "no output folder yet");
    }

    [Test]
    public async Task FlashLfqFailingSilentlyIsNotSuccessAndTheLibraryIsNotAdvanced()
    {
        var rig = Setup();
        Environment.SetEnvironmentVariable("FAKE_MM_NO_PROTEIN_GROUPS", "1");
        try
        {
            var o = await SearchStage.RunAsync(Req(rig, "04_search"), CancellationToken.None);
            Assert.That(o.Success, Is.False);
            var p = JsonNode.Parse(File.ReadAllText(o.ProvenanceFile))!;
            Assert.That(p["notes"]!.AsArray().Select(n => n!.GetValue<string>()), Has.Some.Contains("FlashLFQ failed silently").And.Some.Contains("NOT registered"));
            Assert.That(File.Exists(SpectralLibrary.RegistryPath(rig.Machine.SpectralLibraryRoot)), Is.False);
        }
        finally { Environment.SetEnvironmentVariable("FAKE_MM_NO_PROTEIN_GROUPS", null); }
    }

    [Test]
    public async Task ADesignTheEngineCouldNotUseFailsTheSearch()
    {
        var rig = Setup(library: false);
        TestSupport.WriteFile(rig.Spectra, "ExperimentalDesign.tsv", "FileName\tCondition\tBiorep\tFraction\tTechrep\n");
        Environment.SetEnvironmentVariable("FAKE_MM_SKIP_QUANT", "1");
        try
        {
            var o = await SearchStage.RunAsync(Req(rig, "04_search"), CancellationToken.None);
            Assert.That(o.Success, Is.False);
            Assert.That(o.Flags, Has.Some.StartsWith("quantification_skipped"));
        }
        finally { Environment.SetEnvironmentVariable("FAKE_MM_SKIP_QUANT", null); }
    }

    // QuantProject 049 (PXR-T8): MetaMorpheus 1.1.12 (fix #2784, unmerged) drops label-free quantification in
    // Calibrate -> GPTMD -> Search when a file fails calibration and its name is inside another file's (A1 and A10). Its
    // only sign is this warning; AllQuantifiedProteinGroups.tsv is still written. A search that logs it is never delivered.
    [Test]
    public async Task TheCalibrationNameCollisionThatSkipsQuantificationFailsTheSearch()
    {
        var rig = Setup(library: false);
        TestSupport.WriteFile(rig.Spectra, "ExperimentalDesign.tsv", "FileName\tCondition\tBiorep\tFraction\tTechrep\n");
        Environment.SetEnvironmentVariable("FAKE_MM_WARN",
            "Error reading experimental design file: Experimental design file did not contain the file(s): 20160312_02_A1-calib.mzML. Skipping quantification");
        try
        {
            var o = await SearchStage.RunAsync(Req(rig, "04_search"), CancellationToken.None);
            Assert.That(o.Success, Is.False);
            Assert.That(o.Flags, Has.Some.StartsWith("quantification_skipped"));
            Assert.That(JsonNode.Parse(File.ReadAllText(o.ProvenanceFile))!["notes"]!.AsArray().Select(n => n!.GetValue<string>()),
                Has.Some.Contains("FAILED (D48)").And.Some.Contains("A1-calib.mzML"));
        }
        finally { Environment.SetEnvironmentVariable("FAKE_MM_WARN", null); }
    }

    // QuantProject U15: MetaMorpheus can drop an invalid design after one Warn and quantify design-less, with no marker.
    [Test]
    public async Task ADesignQuantificationSilentlyIgnoredFailsTheSearch()
    {
        var rig = Setup(library: false);
        var names = Directory.GetFiles(rig.Spectra, "*.raw").Select(Path.GetFileNameWithoutExtension).Order(StringComparer.Ordinal).ToList();
        TestSupport.WriteFile(rig.Spectra, "ExperimentalDesign.tsv", "FileName\tCondition\tBiorep\tFraction\tTechrep\n"
            + string.Concat(names.Select((n, i) => $"{n}\t{(i % 2 == 0 ? "young" : "old")}\t{i / 2 + 1}\t1\t1\n")));
        var used = await SearchStage.RunAsync(Req(rig, "04_search_used"), CancellationToken.None);
        Assert.That(used.Success, Is.True, "a design the search used passes");

        Environment.SetEnvironmentVariable("FAKE_MM_IGNORE_DESIGN", "1");
        try
        {
            var o = await SearchStage.RunAsync(Req(rig, "04_search_ignored"), CancellationToken.None);
            Assert.That(o.Success, Is.False);
            string prov = File.ReadAllText(Path.Combine(rig.Root, "run", "04_search_ignored", "provenance.json"));
            Assert.That(prov, Does.Contain("QuantProject U15"));
        }
        finally { Environment.SetEnvironmentVariable("FAKE_MM_IGNORE_DESIGN", null); }
    }

    // v0.4.27 (dataRepo 052, PXR-R28): seven of aging's question SDRFs were edited after their searches, and no search
    // folder kept the bytes it used. The search now keeps a copy, and its record names the copy.
    [Test]
    public async Task TheSearchKeepsACopyOfTheSdrfItsDesignCameFrom()
    {
        var rig = Setup(library: false, design: true);
        string curated = TestSupport.WriteFile(TestSupport.TempDir(), "PXD000301.sdrf.tsv",
            "source name\tcharacteristics[organism]\tcharacteristics[biological replicate]\tassay name\tcomment[label]\tcomment[data file]\t"
            + "comment[technical replicate]\tcomment[fraction identifier]\tfactor value[age group]\n"
            + "young 1\thomo sapiens\t1\trun 1\tlabel free sample\ta.raw\t1\t1\tyoung\n"
            + "old 1\thomo sapiens\t1\trun 2\tlabel free sample\tb.raw\t1\t1\told\n");
        var o = await SearchStage.RunAsync(Req(rig, "04_search") with { CuratedDesign = curated }, CancellationToken.None);
        Assert.That(o.Success, Is.True);
        File.AppendAllText(curated, "edited after the search\n");

        var design = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(o.ProvenanceFile))!["experimental_design"]!;
        string kept = design["sdrf"]!.GetValue<string>();
        Assert.Multiple(() =>
        {
            Assert.That(design["source"]!.GetValue<string>(), Is.EqualTo("question"));
            Assert.That(kept, Is.EqualTo(Path.Combine(rig.Root, "run", "04_search", "design", "PXD000301.sdrf.tsv")));
            Assert.That(design["sdrf_origin"]!.GetValue<string>(), Is.EqualTo(curated));
            Assert.That(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(kept))),
                Is.EqualTo(design["sdrf_sha256"]!.GetValue<string>()), "the copy is the bytes the search used, though the question's file changed since");
        });
    }

    // aging 043 (PXR-A37): the Jarome NEM deposits ran 0.2-3.2% Cys; whole proteomes 12-26%.
    [Test]
    public void CysteineShareCountsTargetPeptidesAtOnePercent()
    {
        string dir = TestSupport.TempDir();
        string f = TestSupport.WriteFile(dir, "AllPeptides.psmtsv", "Base Sequence\tQValue\tDecoy/Contaminant/Target\n"
            + "PEPCK\t0.001\tT\nPEPTIDEK\t0.001\tT\nPEPTIDER\t0.001\tT\nAAAAK\t0.001\tT\nCCCK\t0.001\tD\nCCCR\t0.5\tT\nCCK\t0.001\tC\n");
        Assert.That(SearchStage.CysteineShare(f), Is.EqualTo(0.25), "1 of 4 target peptides at 1%; decoys, contaminants and q > 1% left out");
        Assert.That(SearchStage.CysteineShare(TestSupport.WriteFile(dir, "old.psmtsv", "QValue\n0.001\n")), Is.Null, "not measurable is null, not 0");
    }

    [Test]
    public void QuantMissesDesignCountsSamplesNotFiles()
    {
        string dir = TestSupport.TempDir();
        string design = TestSupport.WriteFile(dir, "ExperimentalDesign.tsv", "FileName\tCondition\tBiorep\tFraction\tTechrep\n"
            + "a1\tyoung\t1\t1\t1\na2\tyoung\t1\t2\t1\nb1\told\t1\t1\t1\nb2\told\t2\t1\t1\n");
        string ok = TestSupport.WriteFile(dir, "ok.tsv", "Protein Accession\tIntensity_young_1\tIntensity_old_1\tIntensity_old_2\n");
        string perFile = TestSupport.WriteFile(dir, "files.tsv", "Protein Accession\tIntensity_a1\tIntensity_a2\tIntensity_b1\tIntensity_b2\n");
        Assert.That(SearchStage.QuantMissesDesign(design, ok), Is.Null, "two fractions of one sample are one column");
        Assert.That(SearchStage.QuantMissesDesign(design, perFile), Does.Contain("4 Intensity_ columns for 3 design samples"));
    }

    // 2026-09-29: PXD069093 sat in MetaMorpheus's PEP step for hours on a busy box, silent but using ~49 cores, and a
    // wall-clock limit was about to kill it. Slow is not hung: only a search that uses no CPU is killed early.
    [Test]
    public async Task ASilentButWorkingSearchOutlivesTheStallWindow()
    {
        var rig = Setup(library: false, machineExtra: "search_stall_minutes = 0.05\n");   // 3 s
        Environment.SetEnvironmentVariable("FAKE_MM_BUSY_SECONDS", "8");
        try
        {
            var o = await SearchStage.RunAsync(Req(rig, "04_search"), CancellationToken.None);
            Assert.That((o.Success, o.TimedOut), Is.EqualTo((true, false)));
        }
        finally { Environment.SetEnvironmentVariable("FAKE_MM_BUSY_SECONDS", null); }
    }

    [Test]
    public async Task AHungSearchIsKilledByTheStallCheckAndSaysSo()
    {
        var rig = Setup(library: false, machineExtra: "search_stall_minutes = 0.05\n");
        Environment.SetEnvironmentVariable("FAKE_MM_HANG", "1");
        try
        {
            var o = await SearchStage.RunAsync(Req(rig, "04_search"), CancellationToken.None);
            Assert.That((o.Success, o.TimedOut), Is.EqualTo((false, true)));
            var p = JsonNode.Parse(File.ReadAllText(o.ProvenanceFile))!;
            Assert.That(p["stalled_after_s"], Is.Not.Null);
            Assert.That(p["notes"]!.AsArray().Select(n => n!.GetValue<string>()), Has.Some.Contains("used no CPU"));
            Assert.That((int)p["params"]!["stall_s"]!, Is.EqualTo(3));
        }
        finally { Environment.SetEnvironmentVariable("FAKE_MM_HANG", null); }
    }

    [Test]
    public async Task AnOutputFolderIsNeverReused()
    {
        var rig = Setup(library: false);
        await SearchStage.RunAsync(Req(rig, "04_search"), CancellationToken.None);
        Assert.ThrowsAsync<PXReprise.Cli.UsageException>(() => SearchStage.RunAsync(Req(rig, "04_search"), CancellationToken.None));
    }

    // v0.4.45 (the user, 2026-11-11: "once a file is calibrated, we don't need to calibrate it again ... they can split"). PXD028799:
    // a reboot cut its search after 34 of 48 raws were calibrated and deleted (D59). The raw an interrupted search calibrated is
    // searched from that calibration: MetaMorpheus calibrates only the raw still here, then runs GPTMD and the search on both.
    [Test]
    public async Task ARawAnInterruptedSearchCalibratedIsSearchedFromThatCalibration()
    {
        var rig = Setup(library: false);
        string run = Path.Combine(rig.Root, "run"), argsLog = Path.Combine(rig.Root, "args.log");
        Environment.SetEnvironmentVariable("FAKE_MM_CALIBRATE", "b");
        try
        {
            // The interrupted search: b.raw calibrated, then deleted for it (D59); a.raw never reached.
            Assume.That((await SearchStage.RunAsync(Req(rig, "04_search"), CancellationToken.None)).Success);
            Assume.That(File.Exists(Path.Combine(rig.Spectra, "b.raw")), Is.False, "D59 deleted the calibrated raw");
            Directory.Move(Path.Combine(run, "04_search"), Path.Combine(run, "04_search.interrupted-20261111T133322Z"));
            Assert.That(CalibratedStandIns.Harvest(run).Select(s => s.RawName), Is.EqualTo(new[] { "b.raw" }));

            Environment.SetEnvironmentVariable("FAKE_MM_CALIBRATE", "all");
            Environment.SetEnvironmentVariable("FAKE_MM_ARGS_LOG", argsLog);
            var o = await SearchStage.RunAsync(Req(rig, "04_search"), CancellationToken.None);

            Assert.That(o.Success, Is.True);
            var runs = File.ReadAllLines(argsLog);
            Assert.That(runs, Has.Length.EqualTo(2), "a calibration run, then the rest of the chain");
            Assert.That(runs[0], Does.Contain("1_CalibrationTask.toml").And.Contain("a.raw").And.Not.Contain("b.raw").And.Not.Contain("GptmdTask"));
            Assert.That(runs[1], Does.Contain("2_GptmdTask.toml").And.Contain("3_SearchTask.toml").And.Not.Contain("CalibrationTask.toml"));
            Assert.That(runs[1], Does.Contain("a-calib.mzML").And.Contain("b-calib.mzML").And.Not.Contain("b.raw"));
            string mm = Path.Combine(run, "04_search", "mm");
            Assert.That(File.Exists(Path.Combine(mm, "Task1CalibrationTask", "b-calib.mzML")), Is.True, "the stand-in joined this search's calibrations");
            Assert.That(File.Exists(Path.Combine(mm, "allResults.calibration.txt")), Is.True, "the calibration run's record is kept beside the chain's");
            Assert.That(ManifestEntry.SearchTaskFolder(rig.Profile, run), Is.EqualTo("Task2SearchTask"));
            Assert.That(CalibratedStandIns.In(rig.Spectra), Is.Empty);
            Assert.That(File.Exists(Path.Combine(run, "04_search", "carried_calibrations", "b.calibration.json")), Is.True);
            var prov = JsonNode.Parse(File.ReadAllText(o.ProvenanceFile))!;
            Assert.That(prov["calibration_carried_over"]!["files"]![0]!["raw"]!.GetValue<string>(), Is.EqualTo("b.raw"));
            Assert.That(prov["calibration_run"]!["files"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That(prov["per_task_resources"]!.AsObject().Select(kv => kv.Key),
                Is.EquivalentTo(new[] { "Task1CalibrationTask", "Task1GptmdTask", "Task2SearchTask" }), "both runs' tasks");
        }
        finally
        {
            Environment.SetEnvironmentVariable("FAKE_MM_CALIBRATE", null);
            Environment.SetEnvironmentVariable("FAKE_MM_ARGS_LOG", null);
        }
    }

    // v0.4.46 (the user, 2026-11-11: "make the output sdrf read-only by default"): the SDRF a search writes is the record of the
    // facts its quantities came from; a corrected fact is a new search (dataRepo PXR-R58), so nobody edits this file by hand.
    [Test]
    public async Task TheSearchsOwnSdrfIsReadOnlyUnlessTheMachineSaysOtherwise()
    {
        static string OutputSdrf(Rig r) =>
            Directory.EnumerateFiles(Path.Combine(r.Root, "run", "04_search", "mm"), "*.sdrf.tsv", SearchOption.AllDirectories).Single();

        var rig = Setup(library: false, writeSdrf: true);
        var o = await SearchStage.RunAsync(Req(rig, "04_search"), CancellationToken.None);
        Assert.That(o.Success, Is.True);
        string sdrf = OutputSdrf(rig);
        Assert.That(File.GetAttributes(sdrf).HasFlag(FileAttributes.ReadOnly), Is.True);
        Assert.Throws<UnauthorizedAccessException>(() => File.AppendAllText(sdrf, "an edit after the fact\n"));
        Assert.That(File.ReadAllText(o.ProvenanceFile), Does.Contain("output SDRF made read-only"));

        var open = Setup(library: false, writeSdrf: true, machineExtra: "output_sdrf_read_only = false\n");
        Assume.That((await SearchStage.RunAsync(Req(open, "04_search"), CancellationToken.None)).Success);
        Assert.That(File.GetAttributes(OutputSdrf(open)).HasFlag(FileAttributes.ReadOnly), Is.False, "the machine file can turn it off");
    }

    // A stand-in made under other settings is never searched: with its raw here the raw is calibrated in one run as before;
    // with its raw gone nothing runs, and the batch fetches the raw.
    [Test]
    public async Task AStandInMadeUnderOtherSettingsIsIgnoredWhenItsRawIsHereAndRefusedWhenItIsGone()
    {
        var rig = Setup(library: false);
        string run = Path.Combine(rig.Root, "run"), argsLog = Path.Combine(rig.Root, "args.log");
        string cal = Directory.CreateDirectory(Path.Combine(rig.Spectra, CalibratedStandIns.Folder)).FullName;
        File.WriteAllText(Path.Combine(cal, "b-calib.mzML"), "<indexedmzML/>");
        File.WriteAllText(Path.Combine(cal, "b-calib.toml"), "");
        File.WriteAllText(Path.Combine(cal, "b.calibration.json"),
            """{"raw":"b.raw","mzml":"b-calib.mzML","toml":"b-calib.toml","identity":{"profile":"test-dda@0"},"from":"04_search.interrupted-x"}""");
        Environment.SetEnvironmentVariable("FAKE_MM_ARGS_LOG", argsLog);
        try
        {
            var o = await SearchStage.RunAsync(Req(rig, "04_search"), CancellationToken.None);
            Assert.That(o.Success, Is.True);
            Assert.That(File.ReadAllLines(argsLog), Has.Length.EqualTo(1), "one run, as with no stand-in");
            Assert.That(File.ReadAllText(o.ProvenanceFile), Does.Contain("not used (made under other settings: "));

            File.Delete(Path.Combine(rig.Spectra, "b.raw"));
            var refused = Assert.ThrowsAsync<CalibrationNotCarriedException>(() => SearchStage.RunAsync(Req(rig, "04_search_2"), CancellationToken.None))!;
            Assert.That(refused.RawNames, Is.EqualTo(new[] { "b.raw" }));
            Assert.That(refused.Message, Does.Contain("calibration_task_sha256").And.Contain("profile"));
            Assert.That(Directory.Exists(Path.Combine(run, "04_search_2", "mm")), Is.False, "MetaMorpheus never ran");
            Assert.That(File.ReadAllLines(argsLog), Has.Length.EqualTo(1));
        }
        finally { Environment.SetEnvironmentVariable("FAKE_MM_ARGS_LOG", null); }
    }
}
