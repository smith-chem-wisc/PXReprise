using System.Globalization;
using System.Text.Json.Nodes;
using MassSpectrometry;
using Omics.SpectralMatch.MslSpectralLibrary;
using PXReprise.Cli;
using PXReprise.Search;
using Readers.SpectralLibrary;
using SpectralLibrary = PXReprise.Search.SpectralLibrary;

namespace PXReprise.Tests;

/// <summary>
/// A DIA search's library from a DDA chain and the searches that built it, with every step in one build record (dataRepo
/// PXR-R92; decision 0149). The searches are the datarepo seam's real MetaMorpheus task (58 target PSMs at 1% in two runs, 48
/// precursors, and one contaminant precursor, trypsin's, in both runs). The predictors are the real ones: Chronologer, which mzLib
/// ships, and Prosit2026MetaMorpheusPTM's own network on made-up weights, since its real ones ship with nothing.
/// </summary>
public class DiaLibraryTests
{
    private static string FixturePsms => Path.Combine(LibraryFromPsmsTests.Task, "AllPSMs.psmtsv");

    private static readonly string Weights = Path.Combine(TestSupport.TempDir(), DiaPrediction.WeightsFile);
    private static DiaPrediction.Models models = null!;

    /// <summary>mzLib's network class is internal; its tests make their weights the same way.</summary>
    [OneTimeSetUp]
    public void WriteWeights()
    {
        var type = typeof(PredictionClients.LocalModels.Prosit2026MetaMorpheusPTM).Assembly.GetType("PredictionClients.LocalModels.PrositNetwork")!;
        using var network = (TorchSharp.torch.nn.Module)Activator.CreateInstance(type, nonPublic: true)!;
        using (TorchSharp.torch.no_grad())
            foreach (var (_, p) in network.named_parameters())
                p.copy_((TorchSharp.torch.arange(p.numel(), dtype: TorchSharp.torch.ScalarType.Float32) * 1.7).sin().reshape(p.shape) * 0.3);
        network.save(Weights);
        models = DiaPrediction.Local(Weights, 2, DiaLibrary.Sha256(Weights));
    }

    private static string Entry(string sequence, int z) =>
        $"Name: {sequence}/{z}\nMW: 1000\nComment: Parent=1000 RT=10\nNum peaks: 3\n" +
        "101.0\t1\t\"y1^1/0ppm\"\n202.0\t0.5\t\"b2^1/0ppm\"\n303.0\t0.5\t\"y2^1/0ppm\"\n";

    private sealed record Chain(string Root, string RunRoot, string Msp, string Database, JsonObject Registry);

    /// <summary>
    /// A human chain whose current version is the fixture search's own library, plus two entries no search saw: PEPTIDEK
    /// (in the database) and WWWWWWWK (in none). v1 is the fixture search; v2 is a second deposit's search of the same two
    /// runs (fed already, so skipped); v3 is a deposit a repair (v4) took out.
    /// </summary>
    private static Chain MakeChain()
    {
        string root = TestSupport.TempDir(), runRoot = TestSupport.TempDir();
        string Task(string deposit)
        {
            string t = Path.Combine(runRoot, deposit, "04_search", "mm", "Task3SearchTask");
            Directory.CreateDirectory(t);
            File.Copy(FixturePsms, Path.Combine(t, "AllPSMs.psmtsv"));
            // Written before the versions were (as a search is), since with no provenance the table's time stands in.
            File.SetLastWriteTimeUtc(Path.Combine(t, "AllPSMs.psmtsv"), new DateTime(2026, 9, 22, 5, 0, 0, DateTimeKind.Utc));
            return t;
        }
        string t1 = Task("PXD999999"), t2 = Task("PXD999998"), t3 = Task("PXD999997");
        Directory.CreateDirectory(Path.Combine(root, "human"));
        string msp = Path.Combine(root, "human", "human.v004.msp");
        LibraryFromPsms.Write(FixturePsms, "QValue", null, msp);
        File.AppendAllText(msp, Entry("PEPTIDEK", 2).Replace("1000", "464.73474") + Entry("WWWWWWWK", 2));
        string db = TestSupport.WriteFile(TestSupport.TempDir(), "human.xml",
            "<?xml version=\"1.0\"?>\n<uniprot xmlns=\"http://uniprot.org/uniprot\">\n" +
            "<entry><accession>Q00001</accession><accession>Q00001-OLD</accession><sequence>MKPEPTIDEKAAR</sequence></entry>\n" +
            "<entry><accession>Q00002</accession><sequence>\n  GGPEPTIDEKGG\n</sequence></entry>\n</uniprot>\n");
        JsonObject V(int v, string mode, string? task, string accession) => new()
        {
            ["version"] = v, ["path"] = $"human/human.v{v:000}.msp", ["mode"] = mode, ["written_utc"] = "2026-09-22T06:14:13+00:00",
            ["produced_by"] = task is null ? new JsonObject { ["repair_of"] = "x", ["reason"] = "quality" }
                : new JsonObject { ["accession"] = accession, ["metamorpheus_path"] = Path.Combine(task, "SpectralLibrary_x.msp") },
        };
        var v4 = V(4, "repair", null, "");
        v4["sha256"] = DiaLibrary.Sha256(msp);
        v4["removed_deposits"] = new JsonObject { ["deposits"] = new JsonArray("PXD999997") };
        var registry = new JsonObject
        {
            ["schema"] = SpectralLibrary.Schema,
            ["organisms"] = new JsonObject
            {
                ["human"] = new JsonObject
                {
                    ["current"] = "human/human.v004.msp",
                    ["versions"] = new JsonArray(V(1, "write", t1, "PXD999999"), V(2, "update", t2, "PXD999998"), V(3, "update", t3, "PXD999997-cortex"), v4),
                },
            },
        };
        File.WriteAllText(SpectralLibrary.RegistryPath(root), registry.ToJsonString());
        return new Chain(root, runRoot, msp, db, registry);
    }

    private static DiaLibrary.Request Request(Chain c, string outDir)
    {
        var entry = c.Registry["organisms"]!["human"]!.AsObject();
        var (listed, skipped) = DiaLibrary.SearchesOf(entry, 4);
        return new DiaLibrary.Request("human", 4, c.Msp, DiaLibrary.Sha256(c.Msp), listed, skipped, new[] { c.Database }, new[] { 27 }, outDir);
    }

    [Test]
    public void TheSearchesAreTheVersionsSearchesInOrderLessRepairsRemovedDepositsAndMissingTables()
    {
        var c = MakeChain();
        var entry = c.Registry["organisms"]!["human"]!.AsObject();
        var (listed, skipped) = DiaLibrary.SearchesOf(entry, 4);
        Assert.That(listed.Select(s => (s.Version, s.Accession)), Is.EqualTo(new[] { (1, "PXD999999"), (2, "PXD999998") }));
        Assert.That(skipped.Select(s => ((int)s!["version"]!, (string)s["reason"]!)),
            Is.EqualTo(new[] { (3, "its deposit was taken out of the chain by the repair that made v004") }), "a split name counts as its deposit");

        // Up to v1 only, and with v1's table gone: nothing listed, and why.
        File.Delete(listed[0].Psms);
        var (none, why) = DiaLibrary.SearchesOf(entry, 1);
        Assert.That(none, Is.Empty);
        Assert.That((string)why[0]!["reason"]!, Does.StartWith("no AllPSMs.psmtsv in "));

        // A version that names no task folder is skipped, and says so.
        entry["versions"]![1]!["produced_by"] = new JsonObject { ["accession"] = "PXD999998" };
        Assert.That(DiaLibrary.SearchesOf(entry, 2).Skipped.Select(s => (string)s!["reason"]!),
            Has.Member("the version names no search task folder"));
    }

    [Test]
    public void ASearchMovedAsideAfterItsVersionIsReadFromTheFolderItRanIn()
    {
        string runRoot = TestSupport.TempDir();
        string live = Path.Combine(runRoot, "PXD032040", "04_search", "mm", "Task3SearchTask");
        Directory.CreateDirectory(live);
        // Moved aside before the version (an earlier search), after it (this one's), and later again (a later one's).
        foreach (string stamp in new[] { "20261001T000000Z", "20261022T180103Z", "20261101T000000Z" })
            Directory.CreateDirectory(Path.Combine(runRoot, $"PXD032040.superseded-{stamp}", "04_search", "mm", "Task3SearchTask"));
        Directory.CreateDirectory(Path.Combine(runRoot, "PXD032040.superseded-notastamp"));
        Assert.That(DiaLibrary.SearchedFolder(live, "2026-10-21T00:00:00+00:00"),
            Is.EqualTo(Path.Combine(runRoot, "PXD032040.superseded-20261022T180103Z", "04_search", "mm", "Task3SearchTask")));
        Assert.That(DiaLibrary.SearchedFolder(live, "2026-11-20T00:00:00+00:00"), Is.EqualTo(live), "none moved aside since: still in place");
        Assert.That(DiaLibrary.SearchedFolder(live, null), Is.EqualTo(live), "no time recorded: the folder named");
        Assert.That(DiaLibrary.SearchedFolder(Path.Combine(runRoot, "nowhere", "a", "b", "c"), "2026-10-21T00:00:00Z"),
            Is.EqualTo(Path.Combine(runRoot, "nowhere", "a", "b", "c")), "a run root no longer on disk");
    }

    /// <summary>A search's provenance as the batch writes it: when it started and finished, and its raws by path and sha256.</summary>
    private static void Provenance(string runRoot, string deposit, string startedUtc, string finishedUtc, params (string Name, string Sha)[] raws)
    {
        var inputs = new JsonArray(raws.Select(r => (JsonNode)new JsonObject { ["path"] = $"run/{deposit}/{r.Name}.raw", ["sha256"] = r.Sha }).ToArray());
        inputs.Add(new JsonObject { ["path"] = $"run/{deposit}/04_search/tasks/1_SearchTask.toml", ["sha256"] = "ff" });
        File.WriteAllText(Path.Combine(runRoot, deposit, "04_search", "provenance.json"),
            new JsonObject { ["schema"] = "aging-provenance/3", ["started_utc"] = startedUtc, ["finished_utc"] = finishedUtc, ["inputs"] = inputs }.ToJsonString());
    }

    [Test]
    public void AVersionWhoseOwnSearchIsGoneIsReadFromTheLaterSearchAndMarkedAndRunsAreKnownByTheirRawsSha256()
    {
        var c = MakeChain();
        // Each version was written 2026-09-22T06:14:13Z. v1's search started before it and, as the batch's do, finished
        // after it (the stage registers the version before it writes finished_utc): it is v1's own. The search now in v2's
        // folder started in October, so v2's own search is gone (dataRepo 188: the 88 folders deleted on 10-31).
        Provenance(c.RunRoot, "PXD999999", "2026-09-22T05:00:00Z", "2026-09-22T06:20:00Z", ("QE-002106_GM1_a", "aa11"), ("QE-002107_GM1_b", "bb22"));
        Provenance(c.RunRoot, "PXD999998", "2026-10-24T14:37:00Z", "2026-10-24T15:01:00Z", ("QE-002106_GM1_a", "cc33"), ("QE-002107_GM1_b", "bb22"));
        var (listed, _) = DiaLibrary.SearchesOf(c.Registry["organisms"]!["human"]!.AsObject(), 4);
        Assert.That(listed.Select(s => (s.Version, s.LaterSearch, s.SearchStartedUtc)),
            Is.EqualTo(new[] { (1, false, (string?)"2026-09-22T05:00:00Z"), (2, true, (string?)"2026-10-24T14:37:00Z") }));
        // The provenance names the raw (QE-002106_GM1_a.raw); the PSM table names the calibrated run (QE-002106_GM1_a-calib).
        Assert.That((listed[1].RunKey("QE-002106_GM1_a-calib"), listed[1].RunKey("QE-002106_GM1_a"), listed[1].RunKey("other-calib"), listed[1].RunKey("other")),
            Is.EqualTo(("sha256:cc33", "sha256:cc33", "name:other-calib", "name:other")));

        string outDir = TestSupport.TempDir();
        var request = new DiaLibrary.Request("human", 4, c.Msp, DiaLibrary.Sha256(c.Msp), listed, new JsonArray(), new[] { c.Database },
            new[] { 27 }, outDir);
        DiaLibrary.Build(request, models);
        var steps = JsonNode.Parse(File.ReadAllText(DiaLibrary.OutputPaths(outDir, "human", 4, 27).Record))!["steps"]!.AsArray();
        var v2 = steps[0]!["listed"]![1]!;
        Assert.Multiple(() =>
        {
            Assert.That(((string)v2["read"]!, (string)v2["own_search"]!, (int)v2["provenance_raw_sha256s"]!), Is.EqualTo(("a later search", "deleted", 2)));
            Assert.That((string)v2["version_written_utc"]!, Is.EqualTo("2026-09-22T06:14:13+00:00"));
            Assert.That(steps[0]!["listed"]![0]!["read"], Is.Null, "v1 is its own search");
            Assert.That((int)steps[0]!["later_searches"]!, Is.EqualTo(1));
            // Run a's raw differs between the two deposits, so v2's trypsin row there is read as well; run b is the same bytes.
            Assert.That((long)steps[1]!["psms"]!, Is.EqualTo(3L));
        });
    }

    [Test]
    public void WithoutAReadableProvenanceTheTablesTimeStandsInAndRunsAreKnownByName()
    {
        string task = Path.Combine(TestSupport.TempDir(), "PXD1", "04_search", "mm", "Task3SearchTask");
        Directory.CreateDirectory(task);
        string psms = TestSupport.WriteFile(task, "AllPSMs.psmtsv", "x");
        File.SetLastWriteTimeUtc(psms, new DateTime(2026, 10, 1, 12, 0, 0, DateTimeKind.Utc));
        Assert.That(DiaLibrary.ReadProvenance(task, psms), Is.EqualTo(("2026-10-01T12:00:00Z", "2026-10-01T12:00:00Z", (IReadOnlyDictionary<string, string>?)null)), "none");
        string provenance = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(task))!, "provenance.json");
        File.WriteAllText(provenance, "{ not json");
        Assert.That(DiaLibrary.ReadProvenance(task, psms), Is.EqualTo(("2026-10-01T12:00:00Z", "2026-10-01T12:00:00Z", (IReadOnlyDictionary<string, string>?)null)), "unreadable");
        File.WriteAllText(provenance, "{\"inputs\":[{\"path\":\"a/x.toml\",\"sha256\":\"1\"},{\"path\":\"a/r.mzML\"},{\"sha256\":\"2\"}]}");
        Assert.That(DiaLibrary.ReadProvenance(task, psms), Is.EqualTo(("2026-10-01T12:00:00Z", "2026-10-01T12:00:00Z", (IReadOnlyDictionary<string, string>?)null)),
            "no finish time, and no raw with a sha256");
    }

    [Test]
    public void WeightsThatAreMissingOrNotTheBenchmarksAreRefused()
    {
        Assert.That(() => DiaPrediction.Local(null, 2), Throws.TypeOf<SearchSetupException>().With.Message.Contains("'prosit_weights'"));
        Assert.That(() => DiaPrediction.Local(Weights + ".absent", 2), Throws.TypeOf<SearchSetupException>().With.Message.Contains("does not exist"));
        Assert.That(() => DiaPrediction.Local(Weights, 2), Throws.TypeOf<SearchSetupException>().With.Message.Contains("not " + DiaPrediction.WeightsSha256));
    }

    [Test]
    public void TheLibraryIsTheChainAndItsSearchesContaminantsEachWithAPermutedDecoyAllPredicted()
    {
        var c = MakeChain();
        string outDir = TestSupport.TempDir();
        var log = new StringWriter();
        var r = DiaLibrary.Build(Request(c, outDir) with { Energies = new[] { 27, 32 } }, models, log);

        var (library, recordPath) = DiaLibrary.OutputPaths(outDir, "human", 4, 27);
        Assert.That(Directory.GetFileSystemEntries(outDir).Select(Path.GetFileName), Is.EquivalentTo(new[]
            { "human.v004.dia-nce27.msl", "human.v004.dia-nce27.msl.json", "human.v004.dia-nce32.msl", "human.v004.dia-nce32.msl.json" }), "the work folder is gone");
        Assert.That(r["libraries"]!.AsArray().Select(x => (int)x!["nce"]!), Is.EqualTo(new[] { 27, 32 }));
        Assert.That(((int)r["targets_in"]!, (int)r["contaminant_entries"]!, (int)r["without_accession"]!), Is.EqualTo((51, 1, 1)),
            "48 of the chain's, PEPTIDEK, WWWWWWWK and trypsin's precursor; WWWWWWWK is in no database");

        static List<MslLibraryEntry> Read(string path) { using var lib = MslLibrary.Load(path); return lib.GetAllEntries().ToList(); }
        var entries = Read(library);
        var targets = entries.Where(e => !e.IsDecoy).ToList();
        var decoys = entries.Where(e => e.IsDecoy).ToList();
        var record = JsonNode.Parse(File.ReadAllText(recordPath))!.AsObject();
        var steps = record["steps"]!.AsArray().Select(s => s!.AsObject()).ToList();
        var last = steps[^1];
        int left = last["left_out"]!.AsObject().Sum(kv => (int)kv.Value!);
        Assert.Multiple(() =>
        {
            Assert.That(targets, Has.Count.EqualTo(51 - left).And.Count.GreaterThan(40), last["left_out"]!.ToJsonString());
            Assert.That((int)last["left_out"]!["no accession"]!, Is.EqualTo(1));
            Assert.That(decoys, Has.Count.EqualTo(targets.Count));
            Assert.That(entries.All(e => e.Source == MslFormat.SourceType.Predicted && e.DissociationType == DissociationType.HCD && e.Nce == 27
                && double.IsFinite(e.RetentionTime) && e.MatchedFragmentIons.Count > 0));

            Assert.That((int)last["left_out"]!["over 40 residues"]!, Is.GreaterThanOrEqualTo(1), "trypsin's 50-residue precursor is longer than the benchmark judged");
            Assert.That(targets.All(e => e.BaseSequence.Length <= 40));
            Assert.That((int)steps[3]["with_accession"]!, Is.EqualTo(49), "every chain target from the target rows, and trypsin from the contaminant rows");
            Assert.That(targets.Single(e => e.FullSequence == "VGATAAVYSAAILEYLTAEVLELAGNASK").ProteinAccession, Is.EqualTo("P0C0S5|Q71UI9"), "the union of its rows' accessions, sorted");
            var peptidek = targets.Single(e => e.BaseSequence == "PEPTIDEK");
            Assert.That(peptidek.ProteinAccession, Is.EqualTo("Q00001|Q00002"), "from the databases, by the first accession");
            var itsDecoy = decoys.Single(e => e.ProteinAccession == "DECOY_Q00001_f1|DECOY_Q00002_f1");
            Assert.That(string.Concat(itsDecoy.BaseSequence.Order()), Is.EqualTo(string.Concat("PEPTIDEK".Order())), "the same residues");
            Assert.That(itsDecoy.BaseSequence, Is.Not.EqualTo("PEPTIDEK").And.EndsWith("K"), "in another order, its cleavage site in place");

            // Every decoy is a target's residues, charge and mass in an order no target has.
            static string Composition(MslLibraryEntry e) => $"{e.ChargeState} {string.Concat(e.BaseSequence.Order())} {e.FullSequence.Count(x => x == '[')}";
            Assert.That(decoys.Select(Composition), Is.EquivalentTo(targets.Select(Composition)));
            Assert.That(decoys.Select(e => e.BaseSequence).Intersect(targets.Select(e => e.BaseSequence)), Is.Empty);
        });
        Assert.Multiple(() =>
        {
            Assert.That((string)record["schema"]!, Is.EqualTo("pxreprise-dia-library-build/2"));
            Assert.That(steps.Select(s => (string)s["step"]!), Is.EqualTo(new[] { "searches", "contaminant_library", "targets", "accessions", "decoys_and_prediction" }));
            Assert.That((string)record["library"]!["sha256"]!, Is.EqualTo(DiaLibrary.Sha256(library)));
            Assert.That(((int)record["library"]!["entries"]!, (int)record["library"]!["targets"]!, (int)record["library"]!["decoys"]!, (int)record["library"]!["nce"]!),
                Is.EqualTo((entries.Count, targets.Count, decoys.Count, 27)));
            Assert.That((string)record["chain"]!["sha256"]!, Is.EqualTo(DiaLibrary.Sha256(c.Msp)));
            Assert.That(steps[0]["listed"]!.AsArray().Select(s => (string)s!["sha256"]!), Is.All.EqualTo(DiaLibrary.Sha256(FixturePsms)), "each table's sha256, taken as it is read");
            Assert.That(steps[0]["skipped"]!.AsArray(), Has.Count.EqualTo(1));
            Assert.That(((long)steps[1]["psms"]!, (int)steps[1]["spectra"]!), Is.EqualTo((2L, 1)), "trypsin, in both runs, read from the first search only");
            Assert.That(((int)steps[2]["chain_entries"]!, (int)steps[2]["contaminant_entries"]!), Is.EqualTo((50, 1)));
            Assert.That(((int)steps[3]["filled_from_databases"]!, (int)steps[3]["still_without"]!), Is.EqualTo((1, 1)));
            Assert.That(((string)last["spectra"]!["model"]!, (string)last["spectra"]!["weights_sha256"]!, (int)last["spectra"]!["nce"]!),
                Is.EqualTo(("Prosit2026MetaMorpheusPTM", DiaLibrary.Sha256(Weights), 27)));
            Assert.That((string)last["times"]!["model"]!, Does.StartWith("Chronologer"));
        });

        // The energy changes the spectra, and neither the entries nor their times.
        var other = Read(DiaLibrary.OutputPaths(outDir, "human", 4, 32).Library);
        Assert.That(other.Select(e => (e.FullSequence, e.ChargeState, e.IsDecoy, e.RetentionTime)), Is.EquivalentTo(entries.Select(e => (e.FullSequence, e.ChargeState, e.IsDecoy, e.RetentionTime))));
        static double Total(List<MslLibraryEntry> all) => all.Sum(e => e.MatchedFragmentIons.Sum(f => (double)f.Intensity));
        Assert.That(Math.Abs(Total(other) - Total(entries)), Is.GreaterThan(1e-3));
    }

    [Test]
    public void AModificationMovesWithItsResidueAndIsWrittenAsTheTargetWritesIt()
    {
        var known = Omics.Modifications.Mods.AllKnownProteinModsDictionary;
        const string target = "[Common Biological:Acetylation on X]PEPS[Common Biological:Phosphorylation on S]TIDEK";
        var mods = Omics.IBioPolymerWithSetMods.GetModificationDictionaryFromFullSequence(target, known);
        // Residues 0 and 3 trade places; the N-terminus keeps its own.
        var moved = DiaPrediction.PermuteModifications(mods, new[] { 3, 1, 2, 0, 4, 5, 6, 7, 8 });
        Assert.That(moved.Keys, Is.EquivalentTo(new[] { 1, 2 }));
        Assert.That(DiaPrediction.AsTheTargetWritesThem("S[Other:Phosphorylation on S]EPPTIDEK",
            new[] { new Omics.Modifications.Modification(_originalId: "Phosphorylation", _modificationType: "Other", _target: Motif("S"), _locationRestriction: "Anywhere.", _monoisotopicMass: 79.966) }, target),
            Is.EqualTo("S[Common Biological:Phosphorylation on S]EPPTIDEK"));
        static Omics.Modifications.ModificationMotif Motif(string s) { Omics.Modifications.ModificationMotif.TryGetMotif(s, out var m); return m; }
    }

    [Test]
    public void ATargetWithoutAPredictionForEveryMemberIsLeftOutAndALibraryOfNoneIsRefused()
    {
        var c = MakeChain();
        string outDir = TestSupport.TempDir();
        // No spectrum for PEPTIDEK's decoy or partners: the target itself has one, and goes all the same.
        var partial = models with { Spectra = (wanted, nce) => models.Spectra(wanted, nce).Where(s => !(s.Sequence.Length == 8 && s.Sequence != "PEPTIDEK")) };
        DiaLibrary.Build(Request(c, outDir), partial);
        var (library, record) = DiaLibrary.OutputPaths(outDir, "human", 4, 27);
        using (var lib = MslLibrary.Load(library)) Assert.That(lib.GetAllEntries().Any(e => e.BaseSequence == "PEPTIDEK"), Is.False);
        Assert.That((int)JsonNode.Parse(File.ReadAllText(record))!["steps"]!.AsArray()[^1]!["left_out"]!["no spectrum for a member"]!, Is.GreaterThanOrEqualTo(1));

        string none = TestSupport.TempDir();
        Assert.That(() => DiaLibrary.Build(Request(c, none), models with { Times = _ => (new Dictionary<string, double>(), "none") }),
            Throws.TypeOf<SearchSetupException>().With.Message.Contains("no time for a member"));
        Assert.That(Directory.GetFileSystemEntries(none), Is.Empty);
    }

    [Test]
    public void ALibraryThatDoesNotReadBackAsWrittenIsRefused()
    {
        var c = MakeChain();
        string outDir = TestSupport.TempDir();
        // A spectrum whose precursor is not its peptide's mass.
        var heavy = models with
        {
            Spectra = (wanted, nce) => models.Spectra(wanted, nce).Select(s =>
                new Omics.SpectrumMatch.LibrarySpectrum(s.Sequence, s.PrecursorMz + 1, s.ChargeState, s.MatchedFragmentIons, s.RetentionTime ?? 0)),
        };
        Assert.That(() => DiaLibrary.Build(Request(c, outDir), heavy), Throws.TypeOf<SearchSetupException>().With.Message.Contains("does not read back as written"));
        Assert.That(Directory.GetFileSystemEntries(outDir), Is.Empty);
    }

    [Test]
    public void ALibraryIsNeverWrittenOverAndAContaminantNamedPathIsRefused()
    {
        var c = MakeChain();
        string outDir = TestSupport.TempDir();
        var (library, _) = DiaLibrary.OutputPaths(outDir, "human", 4, 27);
        File.WriteAllText(library, "x");
        Assert.That(() => DiaLibrary.Build(Request(c, outDir), models), Throws.TypeOf<SearchSetupException>().With.Message.Contains("never written over"));
        Assert.That(File.ReadAllText(library), Is.EqualTo("x"));

        string crap = Path.Combine(TestSupport.TempDir(), "crap-libraries");
        Assert.That(() => DiaLibrary.Build(Request(c, crap), models), Throws.TypeOf<UsageException>().With.Message.Contains("contaminant"));
        Assert.That(Directory.Exists(crap), Is.False);
    }

    [Test]
    public void AChangedChainNoSearchOrAFailedPredictionLeavesNothingBehind()
    {
        var c = MakeChain();
        string outDir = TestSupport.TempDir();
        var good = Request(c, outDir);

        Assert.That(() => DiaLibrary.Build(good with { ChainSha256 = new string('0', 64) }, models),
            Throws.TypeOf<SearchSetupException>().With.Message.Contains("changed on disk"));
        Assert.That(() => DiaLibrary.Build(good with { Searches = Array.Empty<DiaLibrary.ChainSearch>() }, models),
            Throws.TypeOf<SearchSetupException>().With.Message.Contains("no search that built the chain"));

        var broken = models with { Spectra = (_, _) => throw new InvalidOperationException("the network failed") };
        Assert.That(() => DiaLibrary.Build(good, broken), Throws.TypeOf<InvalidOperationException>());
        Assert.That(Directory.GetFileSystemEntries(outDir), Is.Empty, "no library, no record, no work folder");
    }

    [Test]
    public void ATableWithoutAColumnIsRefused()
    {
        var c = MakeChain();
        var good = Request(c, TestSupport.TempDir());
        string t = TestSupport.TempDir();
        string bare = TestSupport.WriteFile(TestSupport.TempDir(), "AllPSMs.psmtsv", "File Name\tQValue\nx\t0\n");
        Assert.That(() => DiaLibrary.Build(good with { Searches = new[] { new DiaLibrary.ChainSearch(1, "PXD1", t, bare) } }, models),
            Throws.TypeOf<SearchSetupException>().With.Message.Contains("has no 'Scan Retention Time' column"));
    }

    [Test]
    public void TheEnergiesAreWholeNumbersEachOnce()
    {
        Assert.That(DiaLibrary.ParseEnergies("27, 30"), Is.EqualTo(new[] { 27, 30 }));
        foreach (string bad in new[] { "", "27.5", "9", "61", "27,", "27,27", "HCD" })
            Assert.That(() => DiaLibrary.ParseEnergies(bad), Throws.TypeOf<UsageException>(), bad);
    }

    private static string Machine(Chain c, string dir) => TestSupport.WriteFile(dir, "machine.toml",
        $"work_root = '{dir}'\nmin_free_gb = 0\nmax_threads = 2\nspectral_library_root = '{c.Root}'\ndatabase_dir = '{Path.GetDirectoryName(c.Database)}'\nprosit_weights = '{Weights}'\n[metamorpheus]\n\"1.1.16\" = 'C:/nowhere/CMD.exe'\n");

    [Test]
    public async Task TheVerbBuildsTheCurrentVersionWithTheMachinesDatabases()
    {
        var c = MakeChain();
        string dir = TestSupport.TempDir(), outDir = Path.Combine(dir, "dia");
        var sw = new StringWriter();
        int exit = await Program.RunAsync(new[] { "library", "dia", "human", "--machine", Machine(c, dir), "--databases", "human.xml",
            "--nce", "27", "--out", outDir }, sw, CancellationToken.None, diaModels: () => models);
        Assert.That(exit, Is.EqualTo(0), sw.ToString());
        var data = JsonNode.Parse(sw.ToString())!["data"]!;
        Assert.That(((int)data["chain_version"]!, (int)data["targets_in"]!, (int)data["searches_skipped"]!), Is.EqualTo((4, 51, 1)));
        Assert.That(File.Exists((string)data["libraries"]![0]!["record"]!));
    }

    [Test]
    public async Task TheVerbRefusesWhatItCannotBuild()
    {
        var c = MakeChain();
        string dir = TestSupport.TempDir(), outDir = Path.Combine(dir, "dia");
        string machine = Machine(c, dir);
        async Task<string> Run(params string[] extra)
        {
            var sw = new StringWriter();
            int exit = await Program.RunAsync(new[] { "library", "dia" }.Concat(extra).Append("--machine").Append(machine).ToArray(), sw, CancellationToken.None, diaModels: () => models);
            Assert.That(exit, Is.Not.EqualTo(0), sw.ToString());
            return (string)JsonNode.Parse(sw.ToString())!["error"]!["message"]!;
        }
        Assert.That(await Run("human", "--out", outDir), Does.Contain("needs --databases"));
        Assert.That(await Run("human", "--out", outDir, "--databases", "human.xml", "--version", "x"), Does.Contain("positive whole number"));
        Assert.That(await Run("human", "--out", outDir, "--databases", "human.xml", "--nce", "27", "--version", "9"), Does.Contain("has no version 9"));
        Assert.That(await Run("human", "--out", outDir, "--databases", "absent.xml", "--nce", "27"), Does.Contain("does not exist"));
        Assert.That(await Run("human", "--out", outDir, "--databases", " , ", "--nce", "27"), Does.Contain("needs --databases"));
        Assert.That(await Run("mouse", "--out", outDir, "--databases", "human.xml", "--nce", "27"), Does.Contain("no chain 'mouse'"));
        Assert.That(await Run("human", "--out", outDir, "--databases", "human.xml", "--nce", "beam"), Does.Contain("not a normalized collision energy"));
        Assert.That(await Run("human", "--out", outDir, "--databases", "human.xml"), Does.Contain("needs --nce"));
        Assert.That(await Run("human", "extra", "--out", outDir, "--databases", "human.xml"), Does.Contain("usage:"));

        // An older version's file not on disk; and a current library the registry does not list.
        Assert.That(await Run("human", "--out", outDir, "--databases", "human.xml", "--nce", "27", "--version", "1"), Does.Contain("is not on disk"));
        c.Registry["organisms"]!["human"]!["current"] = "human/human.v009.msp";
        File.WriteAllText(SpectralLibrary.RegistryPath(c.Root), c.Registry.ToJsonString());
        Assert.That(await Run("human", "--out", outDir, "--databases", "human.xml", "--nce", "27"), Does.Contain("is not one of its versions"));
    }

    [Test]
    public async Task WithoutAFactoryTheVerbUsesTheMachinesWeightsOnlyIfTheyAreTheBenchmarks()
    {
        var c = MakeChain();
        string dir = TestSupport.TempDir(), outDir = Path.Combine(dir, "dia");
        var sw = new StringWriter();
        int exit = await Program.RunAsync(new[] { "library", "dia", "human", "--machine", Machine(c, dir), "--databases", "human.xml",
            "--nce", "27", "--out", outDir }, sw, CancellationToken.None);
        Assert.That(exit, Is.EqualTo(1), sw.ToString());
        Assert.That((string)JsonNode.Parse(sw.ToString())!["error"]!["message"]!, Does.Contain("the weights the DIA library was benchmarked with"));
    }
}
