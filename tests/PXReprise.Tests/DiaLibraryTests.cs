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
/// PR-D2 (design/PLAN_dia-1.md): a DIA search's targets from a DDA chain and the searches that built it, with every step
/// in one build record (dataRepo PXR-R92). The searches are the datarepo seam's real MetaMorpheus task (58 target PSMs at
/// 1% in two runs, 48 precursors, and one contaminant precursor, trypsin's, in both runs). The predictors are stubs: the
/// iRT predictor knows each sequence's measured time, so the replay's calibration is a straight line.
/// </summary>
public class DiaLibraryTests
{
    private static string FixturePsms => Path.Combine(LibraryFromPsmsTests.Task, "AllPSMs.psmtsv");

    /// <summary>Each fixture sequence's first measured time, in minutes.</summary>
    private static readonly Lazy<Dictionary<string, double>> Minutes = new(() =>
    {
        var lines = File.ReadAllLines(FixturePsms);
        var h = lines[0].Split('\t');
        int full = Array.IndexOf(h, "Full Sequence"), rt = Array.IndexOf(h, "Scan Retention Time");
        var d = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var l in lines.Skip(1)) { var c = l.Split('\t'); d.TryAdd(c[full], double.Parse(c[rt], CultureInfo.InvariantCulture)); }
        return d;
    });

    /// <summary>iRT = 2 x minutes - 100 for a fixture sequence, none for any other.</summary>
    private static IReadOnlyList<double> Irt(IReadOnlyList<string> sequences) =>
        sequences.Select(s => Minutes.Value.TryGetValue(s, out double m) ? 2 * m - 100 : double.NaN).ToList();

    private static int longFits;

    private static DiaLibrary.Predictors Stubs() => new(Irt, "stub iRT", "stub server", known =>
    {
        longFits++;
        return seqs => seqs.Select(s => Minutes.Value.TryGetValue(s, out double m) ? 2 * m - 100 : 42.0).ToList();
    }, "stub long-peptide");

    /// <summary>Small runs: calibrate on 5 anchors, with no length offsets, so the stub's line is the fit.</summary>
    private static MslRetentionTimeUpdateOptions Small => new() { MinimumAnchors = 5, PredictionOffsetByLength = new double[5] };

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
        File.AppendAllText(msp, Entry("PEPTIDEK", 2) + Entry("WWWWWWWK", 2));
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
        return new DiaLibrary.Request("human", 4, c.Msp, DiaLibrary.Sha256(c.Msp), listed, skipped, new[] { c.Database }, DissociationType.HCD, outDir);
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
            DissociationType.HCD, outDir);
        DiaLibrary.Build(request, Stubs() with { IrtServer = "Koina" }, Small);
        var steps = JsonNode.Parse(File.ReadAllText(DiaLibrary.OutputPaths(outDir, "human", 4).Record))!["steps"]!.AsArray();
        var v2 = steps[0]!["listed"]![1]!;
        Assert.Multiple(() =>
        {
            Assert.That(((string)v2["read"]!, (string)v2["own_search"]!, (int)v2["provenance_raw_sha256s"]!), Is.EqualTo(("a later search", "deleted", 2)));
            Assert.That((string)v2["version_written_utc"]!, Is.EqualTo("2026-09-22T06:14:13+00:00"));
            Assert.That(steps[0]!["listed"]![0]!["read"], Is.Null, "v1 is its own search");
            Assert.That((int)steps[0]!["later_searches"]!, Is.EqualTo(1));
            // Run a's raw differs between the two deposits, so v2 feeds it; run b is the same bytes, which v1 fed.
            var replay = steps[4]!["searches"]!.AsArray();
            Assert.That(((int)replay[1]!["runs"]!, (int)replay[1]!["runs_already_fed"]!), Is.EqualTo((1, 1)));
            Assert.That(replay.Select(x => ((int)x!["runs_keyed_on"]!["raw_sha256"]!, (int)x["runs_keyed_on"]!["file_name"]!)),
                Is.EqualTo(new[] { (2, 0), (2, 0) }), "every calibrated run name found among the raws");
            Assert.That(((string)replay[1]!["already_fed"]![0]!["run"]!, (int)replay[1]!["already_fed"]![0]!["fed_by_version"]!),
                Is.EqualTo(("QE-002107_GM1_b-calib", 1)));
            // The contaminant read keys runs the same way, so v2's trypsin row in run a is read as well.
            Assert.That((long)steps[1]!["psms"]!, Is.EqualTo(3L));
            Assert.That((string)steps[3]!["rule"]!, Does.Contain("4 batches a request"), "Koina's calls are in the rule");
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
    public void KoinasPredictorsNameTheirModelsAsFields()
    {
        var k = DiaLibrary.Koina();
        Assert.That((k.IrtModel, k.IrtServer, k.LongPeptideModel), Is.EqualTo(("Prosit_2025_irt_40PTM", "Koina", "Chronologer")));
    }

    [Test]
    public void TheTargetsAreTheChainAndItsSearchesContaminantsOnIrtWithAccessionsAndOneRecordHoldsEveryStep()
    {
        var c = MakeChain();
        string outDir = TestSupport.TempDir();
        longFits = 0;
        var log = new StringWriter();
        var r = DiaLibrary.Build(Request(c, outDir), Stubs(), Small, log);

        var (library, recordPath) = DiaLibrary.OutputPaths(outDir, "human", 4);
        Assert.That(((string)r["library"]!, (string)r["record"]!), Is.EqualTo((library, recordPath)));
        Assert.That(Directory.GetFileSystemEntries(outDir).Select(Path.GetFileName), Is.EquivalentTo(new[] { "human.v004.dia-targets.msl", "human.v004.dia-targets.msl.json" }),
            "the work folder is gone");
        Assert.That(log.ToString(), Does.Contain("no decoys"));

        List<MslLibraryEntry> entries;
        using (var lib = MslLibrary.Load(library)) entries = lib.GetAllEntries().ToList();
        Assert.Multiple(() =>
        {
            // 48 of the chain's + PEPTIDEK + WWWWWWWK + trypsin's precursor from the contaminant rows.
            Assert.That(entries, Has.Count.EqualTo(51));
            Assert.That(entries.All(e => !e.IsDecoy && e.Source == MslFormat.SourceType.Empirical && e.DissociationType == DissociationType.HCD));
            var trypsin = entries.Single(e => e.BaseSequence.StartsWith("LGEHNIDVLEG", StringComparison.Ordinal));
            Assert.That((trypsin.ChargeState, trypsin.ProteinAccession), Is.EqualTo((5, "P00761")), "a contaminant takes the contaminant rows' accessions");
            var shared = entries.Single(e => e.FullSequence == "VGATAAVYSAAILEYLTAEVLELAGNASK");
            Assert.That(shared.ProteinAccession, Is.EqualTo("P0C0S5|Q71UI9"), "the union of its rows' accessions, sorted");
            Assert.That(entries.Single(e => e.BaseSequence == "PEPTIDEK").ProteinAccession, Is.EqualTo("Q00001|Q00002"), "from the databases, by the first accession");
            Assert.That(entries.Single(e => e.BaseSequence == "WWWWWWWK").ProteinAccession, Is.Empty, "in no database");
            // Every fixture sequence of up to 30 residues takes the stub's iRT (2 x minutes - 100), through the replay.
            foreach (var e in entries.Where(e => e.BaseSequence.Length <= 30 && Minutes.Value.ContainsKey(e.FullSequence)))
                Assert.That(e.RetentionTime, Is.EqualTo(2 * Minutes.Value[e.FullSequence] - 100).Within(2.0), e.FullSequence);
            Assert.That(entries.Single(e => e.BaseSequence == "PEPTIDEK").RetentionTime, Is.NaN, "no prediction, never seen");
            Assert.That(longFits, Is.EqualTo(1), "the long-peptide predictor is fitted once, on the swap's iRT");
        });

        var record = JsonNode.Parse(File.ReadAllText(recordPath))!.AsObject();
        var steps = record["steps"]!.AsArray().Select(s => s!.AsObject()).ToList();
        Assert.Multiple(() =>
        {
            Assert.That((string)record["schema"]!, Is.EqualTo(DiaLibrary.Schema));
            Assert.That(steps.Select(s => (string)s["step"]!), Is.EqualTo(new[] { "searches", "contaminant_library", "targets", "swap", "replay", "accessions", "decoys" }));
            Assert.That((string)record["library"]!["sha256"]!, Is.EqualTo(DiaLibrary.Sha256(library)));
            Assert.That(((int)record["library"]!["entries"]!, (int)record["library"]!["contaminant_entries"]!, (int)record["library"]!["decoys"]!), Is.EqualTo((51, 1, 0)));
            Assert.That((string)record["chain"]!["sha256"]!, Is.EqualTo(DiaLibrary.Sha256(c.Msp)));
            var listed = steps[0]["listed"]!.AsArray();
            Assert.That(listed.Select(s => (string)s!["sha256"]!), Is.All.EqualTo(DiaLibrary.Sha256(FixturePsms)), "each table's sha256, taken as it is read");
            Assert.That(steps[0]["skipped"]!.AsArray(), Has.Count.EqualTo(1));
            Assert.That(((long)steps[1]["psms"]!, (int)steps[1]["spectra"]!), Is.EqualTo((2L, 1)), "trypsin, in both runs, read from the first search only");
            Assert.That(((int)steps[2]["chain_entries"]!, (int)steps[2]["contaminant_entries"]!), Is.EqualTo((50, 1)));
            Assert.That((string)steps[3]["irt_model"]!, Is.EqualTo("stub iRT"));
            Assert.That((int?)steps[3]["long_peptide_entries"], Is.GreaterThan(0));
            var searches = steps[4]["searches"]!.AsArray();
            // mzLib's own fit refuses run a's 16 anchors and takes run b's 21: each run's outcome is in the record.
            Assert.That(((int)searches[0]!["runs"]!, (int)searches[0]!["calibrated_runs"]!), Is.EqualTo((2, 1)));
            var runReports = searches[0]!["run_reports"]!.AsArray();
            Assert.That(runReports.Select(x => ((string)x!["run"]!, (int)x["psms"]!, (bool)x["calibrated"]!, (string?)x["gate"])),
                Is.EqualTo(new[] { ("QE-002106_GM1_a-calib", 24, false, (string?)"fit failed"), ("QE-002107_GM1_b-calib", 36, true, null) }));
            Assert.That((double)runReports[1]!["residual_sd"]!, Is.LessThan(1.0), "the stub's straight line");
            Assert.That(((int)searches[1]!["runs"]!, (string)searches[1]!["skipped"]!), Is.EqualTo((0, "every run was fed by an earlier search")));
            Assert.That(searches[1]!["already_fed"]!.AsArray().Select(x => ((string)x!["run"]!, (int)x["fed_by_version"]!)),
                Is.EqualTo(new[] { ("QE-002106_GM1_a-calib", 1), ("QE-002107_GM1_b-calib", 1) }), "each unfed run, and the version that fed it");
            Assert.That(listed.Select(s => (int)s!["provenance_raw_sha256s"]!), Is.All.EqualTo(0), "no provenance");
            Assert.That(searches.Select(x => ((int)x!["runs_keyed_on"]!["raw_sha256"]!, (int)x["runs_keyed_on"]!["file_name"]!)),
                Is.EqualTo(new[] { (0, 2), (0, 2) }), "so every run is known by its name");
            Assert.That((int)steps[0]["later_searches"]!, Is.EqualTo(0));
            Assert.That((string)steps[3]["irt_server"]!, Is.EqualTo("stub server"));
            Assert.That((string)steps[4]["options_source"]!, Is.EqualTo("given"));
            Assert.That((int)steps[4]["options"]!["MinimumAnchors"]!, Is.EqualTo(5));
            Assert.That((string)steps[4]["counts"]!["filled"]!, Does.Contain("first measurements"));
            Assert.That(((int)steps[5]["filled_from_databases"]!, (int)steps[5]["still_without"]!), Is.EqualTo((1, 1)));
            Assert.That((bool)steps[6]["made"]!, Is.False);
        });
    }

    [Test]
    public void ALibraryIsNeverWrittenOverAndAContaminantNamedPathIsRefused()
    {
        var c = MakeChain();
        string outDir = TestSupport.TempDir();
        var (library, _) = DiaLibrary.OutputPaths(outDir, "human", 4);
        File.WriteAllText(library, "x");
        Assert.That(() => DiaLibrary.Build(Request(c, outDir), Stubs(), Small), Throws.TypeOf<SearchSetupException>().With.Message.Contains("never written over"));
        Assert.That(File.ReadAllText(library), Is.EqualTo("x"));

        string crap = Path.Combine(TestSupport.TempDir(), "crap-libraries");
        Assert.That(() => DiaLibrary.Build(Request(c, crap), Stubs(), Small), Throws.TypeOf<UsageException>().With.Message.Contains("contaminant"));
        Assert.That(Directory.Exists(crap), Is.False);
    }

    [Test]
    public void AChangedChainNoSearchOrAPredictorOutageLeavesNothingBehind()
    {
        var c = MakeChain();
        string outDir = TestSupport.TempDir();
        var good = Request(c, outDir);

        Assert.That(() => DiaLibrary.Build(good with { ChainSha256 = new string('0', 64) }, Stubs(), Small),
            Throws.TypeOf<SearchSetupException>().With.Message.Contains("changed on disk"));
        Assert.That(() => DiaLibrary.Build(good with { Searches = Array.Empty<DiaLibrary.ChainSearch>() }, Stubs(), Small),
            Throws.TypeOf<SearchSetupException>().With.Message.Contains("no search that built the chain"));

        var outage = new DiaLibrary.Predictors(_ => throw new HttpRequestException("Koina is down"), "down", "none", _ => null, "none");
        Assert.That(() => DiaLibrary.Build(good, outage, Small), Throws.TypeOf<HttpRequestException>());
        Assert.That(Directory.GetFileSystemEntries(outDir), Is.Empty, "no library, no record, no work folder");
    }

    [Test]
    public void ASearchWhoseRunsGiveNothingAndATableWithoutAColumnAreRefused()
    {
        var c = MakeChain();
        var good = Request(c, TestSupport.TempDir());
        // A table whose rows all fail 1%: listed, read, and nothing to replay.
        string t = TestSupport.TempDir();
        var lines = File.ReadAllLines(FixturePsms);
        int q = Array.IndexOf(lines[0].Split('\t'), "QValue");
        string weak = Path.Combine(t, "AllPSMs.psmtsv");
        File.WriteAllLines(weak, lines.Take(1).Concat(lines.Skip(1).Select(l => { var x = l.Split('\t'); x[q] = "0.5"; return string.Join('\t', x); })));
        Assert.That(() => DiaLibrary.Build(good with { Searches = new[] { new DiaLibrary.ChainSearch(1, "PXD1", t, weak) } }, Stubs(), Small),
            Throws.TypeOf<SearchSetupException>().With.Message.Contains("no search gave a run to replay"));

        string bare = TestSupport.WriteFile(TestSupport.TempDir(), "AllPSMs.psmtsv", "File Name\tQValue\nx\t0\n");
        Assert.That(() => DiaLibrary.Build(good with { Searches = new[] { new DiaLibrary.ChainSearch(1, "PXD1", t, bare) } }, Stubs(), Small),
            Throws.TypeOf<SearchSetupException>().With.Message.Contains("has no 'Scan Retention Time' column"));
    }

    [Test]
    public void TheFragmentationTypeIsHcdUnlessNamed()
    {
        Assert.Multiple(() =>
        {
            Assert.That(DiaLibrary.ParseDissociation(null), Is.EqualTo(DissociationType.HCD));
            Assert.That(DiaLibrary.ParseDissociation("ethcd"), Is.EqualTo(DissociationType.EThcD));
            foreach (string bad in new[] { "Unknown", "Autodetect", "7", "beam" })
                Assert.That(() => DiaLibrary.ParseDissociation(bad), Throws.TypeOf<UsageException>(), bad);
        });
    }

    private static string Machine(Chain c, string dir) => TestSupport.WriteFile(dir, "machine.toml",
        $"work_root = '{dir}'\nmin_free_gb = 0\nmax_threads = 2\nspectral_library_root = '{c.Root}'\ndatabase_dir = '{Path.GetDirectoryName(c.Database)}'\n[metamorpheus]\n\"1.1.16\" = 'C:/nowhere/CMD.exe'\n");

    [Test]
    public async Task TheVerbBuildsTheCurrentVersionWithTheMachinesDatabases()
    {
        var c = MakeChain();
        string dir = TestSupport.TempDir(), outDir = Path.Combine(dir, "dia");
        var sw = new StringWriter();
        int exit = await Program.RunAsync(new[] { "library", "dia", "human", "--machine", Machine(c, dir), "--databases", "human.xml",
            "--out", outDir }, sw, CancellationToken.None, diaPredictors: Stubs);
        // The verb runs on mzLib's own replay thresholds, which two small runs cannot meet: built, uncalibrated.
        Assert.That(exit, Is.EqualTo(0), sw.ToString());
        var data = JsonNode.Parse(sw.ToString())!["data"]!;
        Assert.That(((int)data["chain_version"]!, (int)data["entries"]!, (int)data["searches_skipped"]!), Is.EqualTo((4, 51, 1)));
        Assert.That((string)data["decoys"]!, Does.StartWith("not made"));
        Assert.That(File.Exists((string)data["record"]!));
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
            int exit = await Program.RunAsync(new[] { "library", "dia" }.Concat(extra).Append("--machine").Append(machine).ToArray(), sw, CancellationToken.None, diaPredictors: Stubs);
            Assert.That(exit, Is.Not.EqualTo(0), sw.ToString());
            return (string)JsonNode.Parse(sw.ToString())!["error"]!["message"]!;
        }
        Assert.That(await Run("human", "--out", outDir), Does.Contain("needs --databases"));
        Assert.That(await Run("human", "--out", outDir, "--databases", "human.xml", "--version", "x"), Does.Contain("positive whole number"));
        Assert.That(await Run("human", "--out", outDir, "--databases", "human.xml", "--version", "9"), Does.Contain("has no version 9"));
        Assert.That(await Run("human", "--out", outDir, "--databases", "absent.xml"), Does.Contain("does not exist"));
        Assert.That(await Run("human", "--out", outDir, "--databases", " , "), Does.Contain("needs --databases"));
        Assert.That(await Run("mouse", "--out", outDir, "--databases", "human.xml"), Does.Contain("no chain 'mouse'"));
        Assert.That(await Run("human", "--out", outDir, "--databases", "human.xml", "--dissociation", "beam"), Does.Contain("not a fragmentation type"));
        Assert.That(await Run("human", "extra", "--out", outDir, "--databases", "human.xml"), Does.Contain("usage:"));

        // An older version's file not on disk; and a current library the registry does not list.
        Assert.That(await Run("human", "--out", outDir, "--databases", "human.xml", "--version", "1"), Does.Contain("is not on disk"));
        c.Registry["organisms"]!["human"]!["current"] = "human/human.v009.msp";
        File.WriteAllText(SpectralLibrary.RegistryPath(c.Root), c.Registry.ToJsonString());
        Assert.That(await Run("human", "--out", outDir, "--databases", "human.xml"), Does.Contain("is not one of its versions"));
    }

    [Test]
    public async Task WithoutAFactoryTheVerbUsesKoinaWhichIsNotCalledBeforeTheBuildsChecks()
    {
        var c = MakeChain();
        string dir = TestSupport.TempDir(), outDir = Path.Combine(dir, "dia");
        Directory.CreateDirectory(outDir);
        File.WriteAllText(DiaLibrary.OutputPaths(outDir, "human", 4).Library, "x");
        var sw = new StringWriter();
        int exit = await Program.RunAsync(new[] { "library", "dia", "human", "--machine", Machine(c, dir), "--databases", "human.xml",
            "--out", outDir }, sw, CancellationToken.None);
        Assert.That(exit, Is.EqualTo(1), sw.ToString());
        Assert.That((string)JsonNode.Parse(sw.ToString())!["error"]!["message"]!, Does.Contain("never written over"));
    }
}
