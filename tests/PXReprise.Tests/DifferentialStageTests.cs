using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Omics.Modifications;
using PXReprise.Batch;
using PXReprise.Cli;
using PXReprise.Config;
using PXReprise.Differential;
using PXReprise.Discovery;
using PXReprise.Fetch;
using PXReprise.Provenance;
using UsefulProteomicsDatabases;

namespace PXReprise.Tests;

/// <summary>
/// D84 (QuantProject 155, PXR-T33): the <c>differential</c> verb and its batch stage, on small search folders written here
/// in MetaMorpheus 1.1.15's layout. The statistics are mzLib's and tested there; these test what the stage feeds them and
/// what it records.
/// </summary>
public class DifferentialStageTests
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly string[] Tmt10 = { "126", "127N", "127C", "128N", "128C", "129N", "129C", "130N", "130C", "131N" };

    // ------------------------------------------------------------------ fixtures

    /// <summary>A finished search's provenance, as the batch writes it.</summary>
    private static void SearchProvenance(string search, string? isobaricKit = null, string[]? conditionColumns = null)
    {
        var p = new JsonObject
        {
            ["pipeline"] = new JsonObject { ["version"] = "0.4.50+test" },
            ["tools"] = new JsonObject { ["MetaMorpheus"] = new JsonObject { ["release"] = "1.1.15" } },
            ["identification_filter"] = new JsonObject { ["counts"] = new JsonArray(new JsonObject { ["of"] = "PSMs", ["filter"] = "pep q-value", ["threshold"] = 0.01 }) },
            ["experimental_design"] = new JsonObject
            {
                ["condition_columns"] = new JsonArray((conditionColumns ?? ["factor value[condition]"]).Select(c => (JsonNode?)c).ToArray()), ["kit"] = isobaricKit,
            },
        };
        if (isobaricKit is not null) p["isobaric"] = new JsonObject { ["kit"] = isobaricKit, ["sps_ms3"] = true };
        Directory.CreateDirectory(search);
        File.WriteAllText(Path.Combine(search, "provenance.json"), p.ToJsonString());
    }

    /// <summary>
    /// A label-free search: one file per sample, <paramref name="conditions"/> one per file; 8 protein groups of 3 peptides,
    /// P1 four times as abundant in B as in A. With <paramref name="mbr"/>, each file but <paramref name="lostFile"/> holds a
    /// transferred value; the peaks table gives the lost file two MBR peaks that failed. The SDRF the search wrote holds
    /// <paramref name="individual"/> and <paramref name="sdrfColumns"/>, one value per file; <paramref name="conditionColumns"/>
    /// are the columns the search's provenance says the condition was built from. With <paramref name="oneGroup"/> the
    /// search ran on the engine's default design: the same quantities, every file its own sample of the group <c>all</c>.
    /// </summary>
    private static string LabelFree(string[] conditions, bool mbr = true, int? lostFile = null, Func<int, string>? individual = null,
        (string Column, Func<int, string> Value)[]? sdrfColumns = null, string[]? conditionColumns = null, bool oneGroup = false)
    {
        string search = Path.Combine(TestSupport.TempDir(), "04_search"), task = Path.Combine(search, "mm", "Task3SearchTask");
        Directory.CreateDirectory(task);
        Directory.CreateDirectory(Path.Combine(search, "mm", "Task Settings"));
        File.WriteAllText(Path.Combine(search, "mm", "Task Settings", "Task3SearchTaskconfig.toml"), $"[SearchParameters]\nMatchBetweenRuns = {(mbr ? "true" : "false")}\n");
        SearchProvenance(search, conditionColumns: conditionColumns);
        int n = conditions.Length;
        var files = Enumerable.Range(1, n).Select(i => $"f{i}-calib").ToArray();
        var bioreps = new Dictionary<string, int>();
        var design = new List<string> { "FileName\tCondition\tBiorep\tFraction\tTechrep" };
        for (int i = 0; i < n; i++)
        {
            string group = oneGroup ? "all" : conditions[i];
            design.Add($"{files[i]}.mzML\t{group}\t{bioreps[group] = bioreps.GetValueOrDefault(group) + 1}\t1\t1");
        }
        File.WriteAllLines(Path.Combine(task, "ExperimentalDesign.tsv"), design);

        var rnd = new Random(7);
        var peptides = new List<string> { string.Join('\t', new[] { "Sequence", "Base Sequence", "Protein Groups", "Gene Names", "Organism" }
            .Concat(files.Select(f => $"Intensity_{f}")).Concat(files.Select(f => $"Detection Type_{f}"))) };
        var groups = new List<string> { "Protein Accession\tGene\tOrganism\tUnique Peptides\tShared Peptides\tProtein Decoy/Contaminant/Target\tProtein QValue" };
        for (int p = 1; p <= 8; p++)
        {
            var seqs = new List<string>();
            for (int k = 0; k < 3; k++)
            {
                string seq = $"PEPTIDE{(char)('A' + p)}{(char)('A' + k)}K";
                seqs.Add(seq);
                var values = new string[n];
                var types = new string[n];
                for (int i = 0; i < n; i++)
                {
                    double log2 = 20 + k + p * 0.3 + (p == 1 && conditions[i] == "B" ? 2 : 0) + (rnd.NextDouble() - 0.5) * 0.4;
                    bool transferred = mbr && lostFile != i + 1 && p == 2 && k == 0;
                    values[i] = Math.Pow(2, log2).ToString("R", Inv);
                    types[i] = transferred ? "MBR" : "MSMS";
                }
                peptides.Add(string.Join('\t', new[] { seq, seq, $"P{p}", $"G{p}", "Mus musculus" }.Concat(values).Concat(types)));
            }
            groups.Add($"P{p}\tG{p}\tMus musculus\t{string.Join('|', seqs)}\t\tT\t0");
        }
        File.WriteAllLines(Path.Combine(task, "AllQuantifiedPeptides.tsv"), peptides);
        File.WriteAllLines(Path.Combine(task, "AllQuantifiedProteinGroups.tsv"), groups);
        var peaks = new List<string> { "File Name\tFull Sequence\tPeak Detection Type\tPIP Q-Value\tDecoy Peptide\tRandom RT" };
        for (int i = 0; i < n; i++)
        {
            peaks.Add($"{files[i]}\tPEPTIDECAK\tMSMS\t\tFalse\tFalse");
            if (lostFile == i + 1) { peaks.Add($"{files[i]}\tPEPTIDECAK\tMBR\t0.2\tFalse\tFalse"); peaks.Add($"{files[i]}\tPEPTIDECBK\tMBR\t0.05\tFalse\tFalse"); }
            else if (mbr) peaks.Add($"{files[i]}\tPEPTIDECAK\tMBR\t0.001\tFalse\tFalse");
        }
        File.WriteAllLines(Path.Combine(task, "AllQuantifiedPeaks.tsv"), peaks);
        if (individual is not null || sdrfColumns is not null)
        {
            var extra = sdrfColumns ?? [];
            if (individual is not null) extra = [("characteristics[individual]", individual), .. extra];
            var sdrf = new List<string> { string.Join('\t', ["source name", .. extra.Select(c => c.Column), "comment[label]", "comment[data file]", "comment[searched data file]"]) };
            for (int i = 0; i < n; i++)
                sdrf.Add(string.Join('\t', [$"s{i + 1}", .. extra.Select(c => c.Value(i)), "label free sample", $"f{i + 1}.raw", $"{files[i]}.mzML"]));
            File.WriteAllLines(Path.Combine(task, "experiment.sdrf.tsv"), sdrf);
        }
        return search;
    }

    /// <summary>
    /// A TMT10 search of one plex in two fraction files (or two plexes, one file each). <paramref name="conditionOf"/> gives
    /// each channel's condition and <paramref name="sampleOf"/> its sample name; <paramref name="typeOf"/> its Sample Type.
    /// Six protein groups of three peptides, one PSM each per file; P1 four times as abundant in B.
    /// </summary>
    private static string Isobaric(Func<string, string> conditionOf, Func<int, string, string>? sampleOf = null, Func<string, string>? typeOf = null,
        bool twoPlexes = false, string? tmtDesign = null)
    {
        string search = Path.Combine(TestSupport.TempDir(), "04_search"), task = Path.Combine(search, "mm", "Task2SearchTask");
        Directory.CreateDirectory(task);
        SearchProvenance(search, "TMT10");
        var files = new[] { "f1-calib", "f2-calib" };
        sampleOf ??= (_, c) => $"s{c}";
        if (tmtDesign is not null) File.WriteAllText(Path.Combine(task, "TmtDesign.txt"), tmtDesign);
        else
        {
            var design = new List<string> { "File\tPlex\tSample Name\tTMT Channel\tCondition\tBiological Replicate\tFraction\tTechnical Replicate\tSample Type" };
            for (int f = 0; f < files.Length; f++)
                for (int c = 0; c < Tmt10.Length; c++)
                    design.Add($"F:\\run\\04_search\\mm\\Task1CalibrationTask\\{files[f]}.mzML\t{(twoPlexes ? $"plex{f + 1}" : "plexA")}\t{sampleOf(f, Tmt10[c])}\t{Tmt10[c]}\t{conditionOf(Tmt10[c])}\t{c + 1}\t{(twoPlexes ? 1 : f + 1)}\t1\t{typeOf?.Invoke(Tmt10[c]) ?? "study sample"}");
            File.WriteAllLines(Path.Combine(task, "TmtDesign.txt"), design);
        }
        var rnd = new Random(11);
        var raw = new List<string> { "File\tScan\tBaseSequence\tFullSequence\tAccession\tIsDecoy\tScore\t" + string.Join('\t', Enumerable.Range(1, 10).Select(i => $"Reporter_{i}")) };
        var psms = new List<string> { "File Name\tScan Number\tPrecursor Charge\tFull Sequence\tBase Sequence" };
        var groups = new List<string> { "Protein Accession\tGene\tUnique Peptides\tShared Peptides\tProtein Decoy/Contaminant/Target\tProtein QValue" };
        int scan = 0;
        for (int p = 1; p <= 6; p++)
        {
            var seqs = new List<string>();
            for (int k = 0; k < 3; k++)
            {
                string seq = $"TMTPEP{(char)('A' + p)}{(char)('A' + k)}K";
                seqs.Add(seq);
                foreach (string f in files)
                {
                    scan++;
                    var values = Tmt10.Select(c => Math.Pow(2, 12 + k + (p == 1 && conditionOf(c) == "B" ? 2 : 0) + (rnd.NextDouble() - 0.5) * 0.3).ToString("R", Inv)).ToArray();
                    if (p == 3 && k == 1) values[2] = "0";   // a reporter not measured: no value, never a zero
                    raw.Add($"F:\\run\\04_search\\mm\\Task1CalibrationTask\\{f}.mzML\t{scan}\t{seq}\t{seq}\tP{p}\tT\t30\t{string.Join('\t', values)}");
                    psms.Add($"{f}\t{scan}\t2\t{seq}\t{seq}");
                    psms.Add($"{f}\t{scan}\t3\tOTHER{seq}\tOTHER{seq}");   // a second precursor in the same scan
                }
            }
            groups.Add($"P{p}\tG{p}\t{string.Join('|', seqs)}\t\tT\t0");
        }
        File.WriteAllLines(Path.Combine(task, "RawQuantification.tsv"), raw);
        File.WriteAllLines(Path.Combine(task, "AllPSMs.psmtsv"), psms);
        File.WriteAllLines(Path.Combine(task, "AllProteinGroups.tsv"), groups);
        return search;
    }

    private static async Task<(int Exit, JsonElement Data)> Verb(params string[] argv)
    {
        var sw = new StringWriter();
        int exit = await Program.RunAsync(argv, sw, CancellationToken.None);
        var doc = JsonDocument.Parse(sw.ToString());
        return (exit, doc.RootElement.TryGetProperty("data", out var d) ? d.Clone() : doc.RootElement.Clone());
    }

    private static string Out() => Path.Combine(TestSupport.TempDir(), "06_differential");

    private static string[] Header(string tsv) => File.ReadLines(tsv).First().Split('\t');

    // ------------------------------------------------------------------ label-free

    // 155 step 7: four files under mzLib's names, and the assumptions note word for word, for each basis; step 3 of the
    // plan: msms_only and mbr_kept both ship when the search ran match-between-runs.
    [Test]
    public async Task ALabelFreeSearchGetsBothBasesUnderMzLibsNames()
    {
        string search = LabelFree(new[] { "A", "A", "A", "B", "B", "B" });
        string outDir = Out();
        var (exit, data) = await Verb("differential", "--search", search, "--out", outDir, "--threads", "2");
        Assert.That(exit, Is.EqualTo(0), data.ToString());
        Assert.That(data.GetProperty("analysed").GetBoolean(), Is.True);
        Assert.That(data.GetProperty("analyses").EnumerateArray().Select(a => a.GetProperty("name").GetString()), Is.EqualTo(new[] { "msms_only", "mbr_kept" }));
        foreach (string basis in new[] { "msms_only", "mbr_kept" })
        {
            string dir = Path.Combine(outDir, basis);
            foreach (string f in new[] { "DifferentialResults.tsv", "DifferentialResults.metadata.json", "DifferentialDecisions.tsv", "StatisticalReport.md", DifferentialStage.AssumptionsFileName })
                Assert.That(File.Exists(Path.Combine(dir, f)), Is.True, $"{basis}/{f}");
            Assert.That(File.ReadAllText(Path.Combine(dir, DifferentialStage.AssumptionsFileName)), Does.StartWith("**Assumptions of this differential analysis** (QuantProject, 2026-11-21;")
                .And.Contain("5. **One search.**").And.Not.Contain("\r"));
        }
        var prov = JsonNode.Parse(File.ReadAllText(Path.Combine(outDir, "provenance.json")))!;
        Assert.That(prov["schema"]!.GetValue<string>(), Is.EqualTo(DifferentialStage.Schema));
        Assert.That(prov["search"]!["metamorpheus"]!.GetValue<string>(), Is.EqualTo("1.1.15"));
        Assert.That(prov["search"]!["identification_filter"]!["counts"]![0]!["filter"]!.GetValue<string>(), Is.EqualTo("pep q-value"));
        Assert.That(prov["match_between_runs"]!.GetValue<bool>(), Is.True);
        Assert.That(prov["design"]!["conditions"]!.AsArray().Select(c => c!.GetValue<string>()), Is.EqualTo(new[] { "A", "B" }));
        Assert.That(prov["inputs"]!.AsArray().Select(i => Path.GetFileName(i!["path"]!.GetValue<string>())),
            Is.SupersetOf(new[] { "provenance.json", "ExperimentalDesign.tsv", "AllQuantifiedPeptides.tsv", "AllQuantifiedProteinGroups.tsv" }));
        // dataRepo 145 (PXR-R78): the analysis binds to a bundle by its inputs' sha256 under the bundle's own source roles.
        var meta = JsonNode.Parse(File.ReadAllText(Path.Combine(outDir, "msms_only", "DifferentialResults.metadata.json")))!;
        Assert.That(meta["inputs"]!.AsArray().Select(i => (i!["role"]!.GetValue<string>(), i["file"]!.GetValue<string>())), Is.EqualTo(new[]
        {
            ("observation_table", ""), ("experimental_design", "ExperimentalDesign.tsv"), ("peptide_quant", "AllQuantifiedPeptides.tsv"),
            ("protein_group_quant", "AllQuantifiedProteinGroups.tsv"),
        }));
        Assert.That(meta["inputs"]![2]!["sha256"]!.GetValue<string>(),
            Is.EqualTo(Provenance.RunRecord.Entry(Path.Combine(search, "mm", "Task3SearchTask", "AllQuantifiedPeptides.tsv")).Sha256), "the file's bytes, as the bundle hashes them");

        // The rows: one comparison, B against A, and P1 is up by about log2 4.
        var rows = File.ReadAllLines(Path.Combine(outDir, "msms_only", "DifferentialResults.tsv")).Select(l => l.Split('\t')).ToList();
        var h = rows[0].ToList();
        var p1 = rows.Skip(1).Single(r => r[h.IndexOf("feature_id")] == "P1");
        Assert.That(p1[h.IndexOf("quant_basis")], Is.EqualTo("msms_only"));
        double effect = double.Parse(p1[h.IndexOf("log2_effect")], Inv);
        bool bOverA = p1[h.IndexOf("numerator")].EndsWith("=B", StringComparison.Ordinal);
        Assert.That(bOverA ? effect : -effect, Is.EqualTo(2).Within(0.5), "P1 is four times as abundant in B");

        // Run again: the earlier outputs are replaced, not left beside new ones.
        File.WriteAllText(Path.Combine(outDir, "mbr_kept", "stale.txt"), "x");
        var again = DifferentialStage.Run(LabelFree(new[] { "A", "A", "A", "B", "B", "B" }, mbr: false), outDir, maxThreads: 2);
        Assert.That(Directory.Exists(Path.Combine(outDir, "mbr_kept")), Is.False, "no match-between-runs: msms_only only");
        Assert.That(again["match_between_runs"]!.GetValue<bool>(), Is.False);
    }

    // 155 step 4 (PXD033714's design): a sample whose condition is `not available` never becomes a group. It is left out
    // before the table is built, and listed.
    [Test]
    public void NotAvailableSamplesAreLeftOutAndListed()
    {
        string search = LabelFree(new[] { "A", "A", "A", "Not Available", "B", "B", "B", "not applicable" }, mbr: false);
        var r = DifferentialStage.Run(search, Out(), maxThreads: 2);
        Assert.That(r["analysed"]!.GetValue<bool>(), Is.True, r.ToJsonString());
        var left = r["samples_left_out"]!.AsArray();
        Assert.That(left.Select(x => (x!["sample"]!.GetValue<string>(), x["condition"]!.GetValue<string>())),
            Is.EquivalentTo(new[] { ("Not Available_1", "Not Available"), ("not applicable_1", "not applicable") }));
        Assert.That(left.First()!["files"]!.AsArray().Select(f => f!.GetValue<string>()), Is.EqualTo(new[] { "f4-calib.mzML" }));
        Assert.That(r["analyses"]![0]!["samples"]!.GetValue<int>(), Is.EqualTo(6));
        var rows = File.ReadAllLines(Path.Combine(r["analyses"]![0]!["dir"]!.GetValue<string>(), "DifferentialResults.tsv"));
        Assert.That(rows.Skip(1), Has.None.Contain("Not Available").And.None.Contain("not applicable"), "no comparison names them");
    }

    /// <summary>A label-free SDRF of f1.raw, f2.raw, ...: one row per file, its group, replicate, fraction and individual.</summary>
    private static string LabelFreeSdrf(params (string Group, int Biorep, int Fraction, string Individual)[] files)
    {
        string path = Path.Combine(TestSupport.TempDir(), "corrected.sdrf.tsv");
        File.WriteAllLines(path, files.Select((f, i) => string.Join('\t', $"{f.Group} {f.Biorep}", f.Individual, f.Biorep, "label free sample", f.Fraction, 1, $"f{i + 1}.raw", f.Group))
            .Prepend(string.Join('\t', "source name", "characteristics[individual]", "characteristics[biological replicate]", "comment[label]",
                "comment[fraction identifier]", "comment[technical replicate]", "comment[data file]", "factor value[age]")));
        return path;
    }

    // G234: a search on the default design has one group, so nothing to compare. A corrected SDRF names its groups, and the
    // stage computes what a search with those groups in its design gives from the same quantities.
    [Test]
    public void ACorrectedSdrfGivesALabelFreeSearchItsGroups()
    {
        var groups = new[] { "A", "A", "A", "B", "B", "B" };
        string search = LabelFree(groups, oneGroup: true);
        Assert.That(DifferentialStage.Run(search, Out(), maxThreads: 2)["analysed"]!.GetValue<bool>(), Is.False, "one group: nothing to compare");

        string sdrf = LabelFreeSdrf([("A", 1, 1, "m1"), ("A", 2, 1, "m2"), ("A", 3, 1, "m3"), ("B", 1, 1, "m4"), ("B", 2, 1, "m5"), ("B", 3, 1, "m6")]);
        var r = DifferentialStage.Run(search, Out(), sdrf, maxThreads: 2);
        Assert.That(r["analyses"]!.AsArray().Select(a => a!["name"]!.GetValue<string>()), Is.EqualTo(new[] { "msms_only", "mbr_kept" }), r.ToJsonString());
        Assert.That(r["corrected_sdrf"]!["groups"]!.ToJsonString(), Is.EqualTo("""{"search":1,"corrected":2}"""));
        Assert.That(r["corrected_sdrf"]!["changed"]!["Condition"]!.GetValue<int>(), Is.EqualTo(6));
        Assert.That(r["individuals"]!["source"]!.GetValue<string>(), Is.EqualTo("corrected_sdrf"));
        Assert.That(r["findings"]!.AsArray().Select(f => f!["kind"]!.GetValue<string>()), Is.EqualTo(new[] { "transfers_scored_in_one_group" }));

        static double[] Effects(JsonObject record) => File.ReadAllLines(Path.Combine(record["analyses"]![0]!["dir"]!.GetValue<string>(), "DifferentialResults.tsv"))
            .Select(l => l.Split('\t')).ToList() is var rows
            ? rows.Skip(1).Select(x => double.Parse(x[Array.IndexOf(rows[0], "log2_effect")], Inv)).ToArray() : [];
        var named = DifferentialStage.Run(LabelFree(groups), Out(), maxThreads: 2);
        Assert.That(Effects(r), Is.EqualTo(Effects(named)).Within(1e-9), "the same quantities, searched with the groups named");

        var noTransfers = DifferentialStage.Run(LabelFree(groups, mbr: false, oneGroup: true), Out(), sdrf, maxThreads: 2);
        Assert.That(noTransfers["findings"]!.AsArray(), Is.Empty, "no match-between-runs: no transfer was scored");
    }

    // PXR-T41, label-free: a file whose group nobody knows keeps its quantities and is never compared.
    [Test]
    public void AFileOfUnknownGroupIsLeftOutOfALabelFreeCorrection()
    {
        string search = LabelFree(["A", "A", "A", "B", "B", "B", "B"], mbr: false, oneGroup: true);
        var r = DifferentialStage.Run(search, Out(), LabelFreeSdrf([("A", 1, 1, "m1"), ("A", 2, 1, "m2"), ("A", 3, 1, "m3"), ("B", 1, 1, "m4"),
            ("B", 2, 1, "m5"), ("B", 3, 1, "m6"), ("not available", 1, 1, "m7")]), maxThreads: 2);
        Assert.That(r["analyses"]![0]!["samples"]!.GetValue<int>(), Is.EqualTo(6), r.ToJsonString());
        Assert.That(r["samples_left_out"]!.AsArray().Single()!["files"]!.AsArray().Single()!.GetValue<string>(), Is.EqualTo("f7-calib.mzML"));
        Assert.That(r["corrected_sdrf"]!["unknown_factor_files"]!.GetValue<int>(), Is.EqualTo(1));
    }

    // The stored quantities belong to the samples the search had: an SDRF that groups its files into others needs a new one.
    [Test]
    public void ALabelFreeCorrectionMayNotChangeWhatWasQuantified()
    {
        string search = LabelFree(["A", "A", "B", "B"], mbr: false, oneGroup: true);
        string Refusal(string sdrf) => Assert.Throws<UsageException>(() => DifferentialStage.Run(search, Out(), sdrf, maxThreads: 2))!.Message;
        Assert.That(Refusal(LabelFreeSdrf([("A", 1, 1, "m1"), ("A", 1, 2, "m1"), ("B", 1, 1, "m2"), ("B", 1, 2, "m2")])),
            Does.Contain("sample A 1 joins files the search quantified as all 1 and all 2").And.Contain("needs a new quantification"), "two fractions of one sample");
        Assert.That(Refusal(LabelFreeSdrf([("A", 1, 2, "m1"), ("A", 2, 1, "m2"), ("B", 1, 1, "m3"), ("B", 2, 1, "m4")])),
            Does.Contain("f1-calib.mzML is fraction 1, technical replicate 1 in the search, and fraction 2"));
        Assert.That(Refusal(LabelFreeSdrf([("A", 1, 1, "m1"), ("A", 2, 1, "m2"), ("B", 1, 1, "m3")])), Does.Contain("f4"), "a file the SDRF leaves out");
        string twoRuns = LabelFree(["A", "A", "B", "B"], mbr: false, oneGroup: true);
        string design = Path.Combine(twoRuns, "mm", "Task3SearchTask", "ExperimentalDesign.tsv");
        File.WriteAllText(design, File.ReadAllText(design).Replace("f2-calib.mzML\tall\t2\t1\t1", "f2-calib.mzML\tall\t1\t1\t2"));
        Assert.That(Assert.Throws<UsageException>(() => DifferentialStage.Run(twoRuns, Out(), LabelFreeSdrf([("A", 1, 1, "m1"), ("A", 2, 1, "m2"), ("B", 1, 1, "m3"), ("B", 2, 1, "m4")]), maxThreads: 2))!.Message,
            Does.Contain("the search's sample all 1 is split into A 1 and A 2"));
        string words = LabelFreeSdrf([("A", 1, 1, "m1"), ("A", 2, 1, "m2"), ("B", 1, 1, "m3"), ("B", 2, 1, "m4")]);
        File.WriteAllText(words, File.ReadAllText(words).Replace("\t1\tf1.raw", "\trun 1\tf1.raw"));
        Assert.That(Refusal(words), Does.Contain("gives no design").And.Contain("run 1"));
    }

    // PXR-T19: a file that lost every transfer while its siblings kept theirs is named, with its MBR peaks and the smallest
    // PIP q-value among them.
    [Test]
    public void AFileThatLostEveryTransferIsNamed()
    {
        string search = LabelFree(new[] { "A", "A", "A", "B", "B", "B" }, lostFile: 3);
        var r = DifferentialStage.Run(search, Out(), maxThreads: 2);
        var lost = r["lost_transfer_files"]!.AsArray();
        Assert.That(lost, Has.Count.EqualTo(1));
        Assert.That(lost[0]!["file"]!.GetValue<string>(), Is.EqualTo("f3-calib"));
        Assert.That(lost[0]!["mbr_peaks"]!.GetValue<int>(), Is.EqualTo(2));
        Assert.That(lost[0]!["min_pip_q_value"]!.GetValue<double>(), Is.EqualTo(0.05));
        Assert.That(DifferentialStage.Summary(r, Out())["lost_transfer_files"]!.AsArray().Select(x => x!.GetValue<string>()), Is.EqualTo(new[] { "f3-calib" }));

        // No file kept a transfer: nothing lost, nothing named.
        Assert.That(DifferentialStage.Run(LabelFree(new[] { "A", "A", "B", "B" }, lostFile: 99, mbr: true), Out(), maxThreads: 2)["lost_transfer_files"]!.AsArray(), Has.Count.EqualTo(4 - 4));
    }

    // 155 step 4: the individual is read from the SDRF the search wrote; on every sample or none.
    [Test]
    public void IndividualsComeFromTheWrittenSdrfOnEverySampleOrNone()
    {
        var used = DifferentialStage.Run(LabelFree(new[] { "A", "A", "A", "B", "B", "B" }, mbr: false, individual: i => $"mouse{i % 3}"), Out(), maxThreads: 2);
        Assert.That(used["analysed"]!.GetValue<bool>(), Is.True, used.ToJsonString());
        Assert.That(used["individuals"]!["source"]!.GetValue<string>(), Is.EqualTo("written_sdrf"));
        Assert.That(used["individuals"]!["individuals"]!.GetValue<int>(), Is.EqualTo(3));

        var partial = DifferentialStage.Run(LabelFree(new[] { "A", "A", "A", "B", "B", "B" }, mbr: false, individual: i => i == 0 ? "not available" : $"mouse{i}"), Out(), maxThreads: 2);
        Assert.That(partial["analysed"]!.GetValue<bool>(), Is.False);
        Assert.That(partial["findings"]![0]!["kind"]!.GetValue<string>(), Is.EqualTo("individual_partial"));

        // G184 (QuantProject 231, PXR-T44): only the samples analysed count, so a sample left out for its unknown condition may
        // lack an individual too.
        var leftOut = DifferentialStage.Run(LabelFree(new[] { "not available", "A", "A", "B", "B" }, mbr: false, individual: i => i == 0 ? "not available" : $"mouse{i}"), Out(), maxThreads: 2);
        Assert.That((leftOut["analysed"]!.GetValue<bool>(), leftOut["samples_left_out"]!.AsArray().Count, (int)leftOut["individuals"]!["individuals"]!), Is.EqualTo((true, 1, 4)));

        var none = DifferentialStage.Run(LabelFree(new[] { "A", "A", "B", "B" }, mbr: false, individual: _ => "not available"), Out(), maxThreads: 2);
        Assert.That((none["analysed"]!.GetValue<bool>(), none["individuals"]!["source"]), Is.EqualTo((true, (JsonNode?)null)));
    }

    /// <summary>Records <paramref name="sdrf"/> as the one the search's design was read from, as the search stage does.</summary>
    private static void RecordDesignSdrf(string search, string sdrf, string? sha256 = null, bool written = true)
    {
        string path = Path.Combine(search, "provenance.json");
        var p = JsonNode.Parse(File.ReadAllText(path))!;
        p["experimental_design"]!["written"] = written;
        p["experimental_design"]!["sdrf"] = sdrf;
        p["experimental_design"]!["sdrf_sha256"] = sha256 ?? RunRecord.Entry(sdrf).Sha256;
        File.WriteAllText(path, p.ToJsonString());
    }

    private static List<string> InputRoles(JsonNode record) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(record["analyses"]![0]!["dir"]!.GetValue<string>(), "DifferentialResults.metadata.json")))!["inputs"]!
            .AsArray().Select(i => i!["role"]!.GetValue<string>()).ToList();

    // G218 (PXD056507, 28 women before and after training): MetaMorpheus writes no SDRF when the search's own leaves unused
    // channels out, and the samples were then fitted as 56 people. The individuals come from the SDRF the search was given.
    [Test]
    public void ASearchThatWroteNoSdrfTakesItsIndividualsFromTheOneItWasGiven()
    {
        string search = Isobaric(c => Array.IndexOf(Tmt10, c) < 5 ? "A" : "B"), design = Path.Combine(search, "design");
        Directory.CreateDirectory(design);
        // Each mouse is one channel of A and one of B.
        string sdrf = CorrectedSdrf(design, "PXD1.sdrf.tsv", _ => "single animal", individualOf: c => $"mouse{Array.IndexOf(Tmt10, c) % 5}");
        RecordDesignSdrf(search, sdrf);
        var r = DifferentialStage.Run(search, Out(), maxThreads: 2);
        Assert.That(r["analysed"]!.GetValue<bool>(), Is.True, r.ToJsonString());
        Assert.That((r["individuals"]!["source"]!.GetValue<string>(), r["individuals"]!["individuals"]!.GetValue<int>()), Is.EqualTo(("design_sdrf", 5)));
        Assert.That(r["corrected_sdrf"], Is.Null);
        Assert.That(InputRoles(r), Does.Contain("design_sdrf").And.No.Contain("written_sdrf"));

        // The run folder was moved: its own copy is read.
        RecordDesignSdrf(search, Path.Combine(TestSupport.TempDir(), "gone", "PXD1.sdrf.tsv"), RunRecord.Entry(sdrf).Sha256);
        Assert.That(DifferentialStage.Run(search, Out(), maxThreads: 2)["individuals"]!["source"]!.GetValue<string>(), Is.EqualTo("design_sdrf"));

        // An SDRF the search refused for its design says nothing of its samples.
        RecordDesignSdrf(search, sdrf, written: false);
        Assert.That(DifferentialStage.Run(search, Out(), maxThreads: 2)["individuals"]!["source"], Is.Null);
        RecordDesignSdrf(search, sdrf);

        // Not the bytes the search read, or gone: never fitted without the individuals.
        File.AppendAllText(sdrf, "\n");
        Assert.That(() => DifferentialStage.Run(search, Out(), maxThreads: 2), Throws.TypeOf<InvalidDataException>().With.Message.Contains("is not the SDRF the search's design was read from"));
        File.Delete(sdrf);
        Assert.That(() => DifferentialStage.Run(search, Out(), maxThreads: 2), Throws.TypeOf<InvalidDataException>().With.Message.Contains("does not exist"));

        // A corrected SDRF is read in its place, so the search's own is not missed.
        string corrected = CorrectedSdrf(TestSupport.TempDir(), "corrected.sdrf.tsv", _ => "single animal", individualOf: c => $"mouse{Array.IndexOf(Tmt10, c) % 5}");
        Assert.That(DifferentialStage.Run(search, Out(), corrected, maxThreads: 2)["individuals"]!["source"]!.GetValue<string>(), Is.EqualTo("corrected_sdrf"));
    }

    // The SDRF the search wrote still comes first, label-free searches fall back too, and a search with neither says so.
    [Test]
    public void TheWrittenSdrfComesBeforeTheDesignsAndNeitherIsRecorded()
    {
        string search = LabelFree(new[] { "A", "A", "A", "B", "B", "B" }, mbr: false, individual: i => $"mouse{i % 3}");
        string written = Path.Combine(search, "mm", "Task3SearchTask", "experiment.sdrf.tsv"), given = Path.Combine(search, "design", "PXD1.sdrf.tsv");
        Directory.CreateDirectory(Path.GetDirectoryName(given)!);
        File.Copy(written, given);
        RecordDesignSdrf(search, given);
        Assert.That(DifferentialStage.Run(search, Out(), maxThreads: 2)["individuals"]!["source"]!.GetValue<string>(), Is.EqualTo("written_sdrf"));

        File.Delete(written);
        var r = DifferentialStage.Run(search, Out(), maxThreads: 2);
        Assert.That((r["individuals"]!["source"]!.GetValue<string>(), r["individuals"]!["individuals"]!.GetValue<int>()), Is.EqualTo(("design_sdrf", 3)));
        Assert.That(InputRoles(r), Does.Contain("design_sdrf"));

        var neither = DifferentialStage.Run(LabelFree(new[] { "A", "A", "B", "B" }, mbr: false), Out(), maxThreads: 2);
        Assert.That(neither["individuals"]!["source"], Is.Null);
        Assert.That(neither["individuals"]!["reason"]!.GetValue<string>(), Does.Contain("names none it was given"));
    }

    // Step 6 of the plan: a search that cannot be analysed is a finding, the call succeeds and no table is written.
    [Test]
    public async Task ASearchThatCannotBeAnalysedIsAFindingNotAFailure()
    {
        foreach (var (conditions, kind) in new[] { (new[] { "A", "A", "A" }, "one_condition"), (new[] { "A", "B", "C", "C" }, "no_replicates") })
        {
            string outDir = Out();
            var (exit, data) = await Verb("differential", "--search", LabelFree(conditions, mbr: false), "--out", outDir);
            Assert.That(exit, Is.EqualTo(0), data.ToString());
            Assert.That(data.GetProperty("analysed").GetBoolean(), Is.False);
            Assert.That(data.GetProperty("findings")[0].GetProperty("kind").GetString(), Is.EqualTo(kind));
            Assert.That(Directory.EnumerateDirectories(outDir), Is.Empty, "no table");
            Assert.That(File.Exists(Path.Combine(outDir, "provenance.json")), Is.True, "but the reason, on record");
        }

        // A search that wrote no quantification table.
        string search = LabelFree(new[] { "A", "A", "B", "B" });
        File.Delete(Path.Combine(search, "mm", "Task3SearchTask", "AllQuantifiedPeptides.tsv"));
        Assert.That(DifferentialStage.Run(search, Out())["findings"]![0]!["kind"]!.GetValue<string>(), Is.EqualTo("no_quantification"));
    }

    // Exit 1 is for inputs that cannot be read, 2 for a wrong call.
    [Test]
    public async Task BrokenInputsFailAndWrongCallsAreUsageErrors()
    {
        string search = LabelFree(new[] { "A", "A", "B", "B" });
        Assert.That((await Verb("differential", "--out", Out())).Exit, Is.EqualTo(2), "--search is required");
        Assert.That((await Verb("differential", "--search", Path.Combine(search, "nowhere"), "--out", Out())).Exit, Is.EqualTo(2));
        Assert.That((await Verb("differential", "--search", search, "--out", Out(), "--threads", "0")).Exit, Is.EqualTo(2));
        Assert.That((await Verb("differential", "--search", search, "--out", Out(), "--sdrf", "x.tsv")).Exit, Is.EqualTo(2), "the corrected SDRF does not exist");
        Assert.That((await Verb("differential", "x", "--search", search, "--out", Out())).Exit, Is.EqualTo(2));

        string noTask = Path.Combine(TestSupport.TempDir(), "04_search");
        SearchProvenance(noTask);
        var (exit, data) = await Verb("differential", "--search", noTask, "--out", Out());
        Assert.That((exit, data.GetProperty("error").GetProperty("type").GetString()), Is.EqualTo((1, "InvalidDataException")));

        File.Delete(Path.Combine(search, "provenance.json"));
        Assert.That((await Verb("differential", "--search", search, "--out", Out())).Exit, Is.EqualTo(1), "not a finished search");

        string damaged = LabelFree(new[] { "A", "A", "B", "B" });
        File.AppendAllText(Path.Combine(damaged, "mm", "Task3SearchTask", "ExperimentalDesign.tsv"), "f9-calib.mzML\tB\tthree\t1\t1\n");
        Assert.Throws<InvalidDataException>(() => DifferentialStage.Run(damaged, Out()));
        string extra = LabelFree(new[] { "A", "A", "B", "B" });
        File.AppendAllText(Path.Combine(extra, "mm", "Task3SearchTask", "ExperimentalDesign.tsv"), "f9-calib.mzML\tB\t3\t1\t1\n");
        Assert.That(Assert.Throws<InvalidDataException>(() => DifferentialStage.Run(extra, Out()))!.Message, Does.Contain("does not fit"));
    }

    // ------------------------------------------------------------------ isobaric

    // Step 3: the PSMs MetaMorpheus quantified, with their charges and groups; reference and empty channels hold no sample;
    // a `not available` channel is left out; the PSMs fed are written for QuantProject's comparison with R.
    [Test]
    public void AnIsobaricSearchIsAnalysedOnItsQuantifiedPsms()
    {
        string search = Isobaric(c => c switch
        {
            "126" or "127N" or "127C" or "128N" => "A",
            "128C" or "129N" or "129C" or "130N" => "B",
            "130C" => "not available",
            _ => "pool",
        }, typeOf: c => c == "131N" ? "reference" : "study sample");
        string outDir = Out();
        var r = DifferentialStage.Run(search, outDir, maxThreads: 2);
        Assert.That(r["analysed"]!.GetValue<bool>(), Is.True, r.ToJsonString());
        Assert.That(r["quant_style"]!.GetValue<string>(), Is.EqualTo("tmt"));
        Assert.That(r["design"]!["conditions"]!.AsArray().Select(c => c!.GetValue<string>()), Is.EqualTo(new[] { "A", "B" }), "the pool is a reference; 130C is left out");
        Assert.That(r["samples_left_out"]!.AsArray().Single()!["channels"]!.AsArray().Select(c => c!.GetValue<string>()), Is.EqualTo(new[] { "f1 130C", "f2 130C" }));
        var a = r["analyses"]![0]!;
        Assert.That((a["name"]!.GetValue<string>(), a["samples"]!.GetValue<int>()), Is.EqualTo((DifferentialStage.IsobaricFolder, 8)));

        string dir = Path.Combine(outDir, DifferentialStage.IsobaricFolder);
        var meta = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "DifferentialResults.metadata.json")))!;
        Assert.That(meta["inputs"]!.AsArray().Select(i => i!["role"]!.GetValue<string>()),
            Is.EqualTo(new[] { "observation_table", "isobaric_design", "isobaric_raw_quant", "psms", "protein_groups" }));
        Assert.That(File.ReadLines(Path.Combine(dir, "DifferentialResults.tsv")).Skip(1).First(), Does.Contain("ms3_sps"));
        var psms = File.ReadAllLines(Path.Combine(dir, DifferentialStage.IsobaricPsmsFileName));
        Assert.That(psms[0].Split('\t'), Is.EqualTo(new[] { "File", "Scan", "FullSequence", "BaseSequence", "Charge", "ProteinGroups" }.Concat(Tmt10)));
        Assert.That(psms, Has.Length.EqualTo(1 + 6 * 3 * 2));
        var first = psms[1].Split('\t');
        Assert.That((first[0], first[4], first[5]), Is.EqualTo(("f1-calib", "2", "P1")), "the charge of this peptide's match, not the scan's other precursor");
        Assert.That(psms.Count(l => l.Split('\t')[8] == "0"), Is.EqualTo(2), "a reporter written as 0 is passed as written");
    }

    // PXD007683 (1.1.15, tmt-dda@6): 24 of 103,545 quantified PSMs have a base sequence and no full sequence, all
    // methionine-rich, and mzLib's table refuses such a PSM. It is left out, listed as a finding, and kept out of the PSMs
    // written for QuantProject's comparison with R; the analysis runs on the rest.
    [Test]
    public void AQuantifiedPsmWithNoFullSequenceIsLeftOutAndListed()
    {
        string search = Isobaric(c => c.StartsWith("12", StringComparison.Ordinal) ? "A" : "B");
        string task = Path.Combine(search, "mm", "Task2SearchTask");
        string reporters = string.Join('\t', Tmt10.Select(_ => "5000"));
        File.AppendAllText(Path.Combine(task, "RawQuantification.tsv"),
            $"F:\\run\\04_search\\mm\\Task1CalibrationTask\\f1-calib.mzML\t62683\tMEDTEPFSAELLSAMMR\t\tP1\tT\t30\t{reporters}\n");
        File.AppendAllText(Path.Combine(task, "AllPSMs.psmtsv"), "f1-calib\t62683\t2\t\tMEDTEPFSAELLSAMMR\n");

        string outDir = Out();
        var r = DifferentialStage.Run(search, outDir, maxThreads: 2);
        Assert.That(r["analysed"]!.GetValue<bool>(), Is.True, r.ToJsonString());
        var finding = r["findings"]!.AsArray().Single()!;
        Assert.That(finding["kind"]!.GetValue<string>(), Is.EqualTo(DifferentialStage.PsmsWithoutFullSequence));
        Assert.That(finding["detail"]!.GetValue<string>(), Does.StartWith("1 quantified PSM(s) in RawQuantification.tsv have a base sequence but no full sequence"));
        Assert.That(finding["psms"]!.ToJsonString(), Is.EqualTo("""[{"file":"f1-calib","scan":62683,"base_sequence":"MEDTEPFSAELLSAMMR"}]"""));
        var psms = File.ReadAllLines(Path.Combine(outDir, DifferentialStage.IsobaricFolder, DifferentialStage.IsobaricPsmsFileName));
        Assert.That(psms, Has.Length.EqualTo(1 + 6 * 3 * 2), "the row is not among the PSMs fed");
        Assert.That(psms, Has.None.Contains("MEDTEPFSAELLSAMMR"));
        var summary = DifferentialStage.Summary(r, outDir)["findings"]!.AsArray().Single()!.AsObject();
        Assert.That(summary.Select(kv => kv.Key), Is.EqualTo(new[] { "kind", "detail" }), "the summary leaves the per-row list in the provenance");
    }

    // PXD015616: one sample named in two plexes. The runner's design step refuses it, and that is a finding.
    [Test]
    public void ASampleNamedInTwoPlexesIsARecordedRefusal()
    {
        string search = Isobaric(c => c.StartsWith("12", StringComparison.Ordinal) ? "A" : "B", sampleOf: (f, c) => c == "126" ? "young1" : $"s{f}{c}", twoPlexes: true);
        var r = DifferentialStage.Run(search, Out(), maxThreads: 2);
        Assert.That(r["analysed"]!.GetValue<bool>(), Is.False);
        Assert.That(r["findings"]![0]!["kind"]!.GetValue<string>(), Is.EqualTo("design_refused"));
        Assert.That(r["findings"]![0]!["detail"]!.GetValue<string>(), Does.Contain("young1").And.Contain("display text"));
    }

    /// <summary>
    /// A TMT10 SDRF of one plex in two fractions, f1.raw and f2.raw: <paramref name="typeOf"/> gives each channel's sample
    /// type, <paramref name="conditionOf"/> its condition (131N a pooled standard, 12x A, the rest B, by default), and
    /// <paramref name="individualOf"/>, when given, its <c>characteristics[individual]</c>. <paramref name="factors"/>, when
    /// given, replaces the one <c>factor value[condition]</c> column with its own factor columns.
    /// </summary>
    private static string CorrectedSdrf(string dir, string name, Func<string, string> typeOf, Func<string, string>? conditionOf = null,
        Func<string, string>? individualOf = null, (string Column, Func<string, string> ValueOf)[]? factors = null)
    {
        conditionOf ??= c => c == "131N" ? "internal pooled standard" : c.StartsWith("12", StringComparison.Ordinal) ? "A" : "B";
        factors ??= new[] { ("factor value[condition]", conditionOf) };
        var lines = new List<string> { "source name\tcharacteristics[organism]\tcharacteristics[biological replicate]\tcharacteristics[sample type]"
            + (individualOf is null ? "" : "\tcharacteristics[individual]")
            + "\tassay name\tcomment[label]\tcomment[data file]\tcomment[technical replicate]\tcomment[fraction identifier]\t"
            + string.Join('\t', factors.Select(f => f.Column)) };
        foreach (var (file, fraction) in new[] { ("f1.raw", 1), ("f2.raw", 2) })
            for (int c = 0; c < Tmt10.Length; c++)
                lines.Add($"s{Tmt10[c]}\tMus musculus\t{c + 1}\t{typeOf(Tmt10[c])}" + (individualOf is null ? "" : $"\t{individualOf(Tmt10[c])}")
                          + $"\trun {fraction}\tTMT{Tmt10[c]}\t{file}\t1\t{fraction}\t" + string.Join('\t', factors.Select(f => f.ValueOf(Tmt10[c]))));
        return TestSupport.WriteFile(dir, name, string.Join('\n', lines) + "\n");
    }

    // 155 (the sweep's four deposits): a corrected SDRF writing `pooled` feeds the differential step only. 210 (PXR-T38): every
    // column but the keys may change, and the provenance counts what did; one that adds a (file, channel) is refused.
    [Test]
    public async Task ACorrectedSdrfMayChangeAnyColumnButTheFilesAndChannels()
    {
        string sdrfDir = TestSupport.TempDir();
        string Sdrf(string name, Func<string, string> typeOf, Func<string, string>? conditionOf = null) => CorrectedSdrf(sdrfDir, name, typeOf, conditionOf);
        string asSearched = Sdrf("searched.sdrf.tsv", c => c == "131N" ? "internal pooled standard" : "single animal");
        // The search's TmtDesign.txt, written from its SDRF as the search writes it, then renamed to the calibrated files.
        string written = Path.Combine(TestSupport.TempDir(), "TmtDesign.txt");
        Search.DesignStage.FindIsobaric(Path.Combine(sdrfDir, "none"), new[] { "f1.raw", "f2.raw" }, asSearched, null, "TMT10", out _)!.WriteTmtDesign(written);
        Search.DesignStage.MarkUnnamedChannelsEmpty(written, "TMT10");
        string design = File.ReadAllText(written).Replace("f1.raw", "f1-calib.mzML").Replace("f2.raw", "f2-calib.mzML");
        string search = Isobaric(c => "x", tmtDesign: design);

        var plain = DifferentialStage.Run(search, Out(), maxThreads: 2);
        Assert.That(plain["design"]!["conditions"]!.AsArray().Select(c => c!.GetValue<string>()), Does.Contain("internal pooled standard"),
            "as searched, the pool is a study sample: its channel would be a group");

        string outDir = Out();
        var (exit, data) = await Verb("differential", "--search", search, "--out", outDir, "--sdrf", Sdrf("pooled.sdrf.tsv", c => c == "131N" ? "pooled" : "single animal"));
        Assert.That(exit, Is.EqualTo(0), data.ToString());
        var r = JsonNode.Parse(File.ReadAllText(Path.Combine(outDir, "provenance.json")))!;
        Assert.That(r["design"]!["conditions"]!.AsArray().Select(c => c!.GetValue<string>()), Is.EqualTo(new[] { "A", "B" }));
        Assert.That(r["corrected_sdrf"]!["references"]!.AsArray().Select(x => x!.GetValue<string>()), Is.EqualTo(new[] { "f1 131N", "f2 131N" }));
        Assert.That(r["corrected_sdrf"]!["changed"]!.ToJsonString(), Is.EqualTo("""{"Sample Type":2}"""), "131N in each file, and nothing else");
        Assert.That(r["corrected_sdrf"]!["plexes"]!.ToJsonString(), Is.EqualTo("""{"search":1,"corrected":1}"""));
        Assert.That(r["corrected_sdrf"]!["condition_columns_from"]!.GetValue<string>(), Is.EqualTo("search"), "it has the search's column, so keeps it");
        Assert.That(File.Exists(Path.Combine(outDir, DifferentialStage.CorrectedDesignFileName)), Is.True);

        // A condition may change too now, and is analysed as corrected (126 moved from A to B).
        string moved = Out();
        var (changedExit, changedData) = await Verb("differential", "--search", search, "--out", moved, "--sdrf",
            Sdrf("changed.sdrf.tsv", c => c == "131N" ? "pooled" : "single animal", c => c == "126" ? "B" : c == "131N" ? "internal pooled standard" : c.StartsWith("12", StringComparison.Ordinal) ? "A" : "B"));
        Assert.That(changedExit, Is.EqualTo(0), changedData.ToString());
        var m = JsonNode.Parse(File.ReadAllText(Path.Combine(moved, "provenance.json")))!;
        Assert.That(m["corrected_sdrf"]!["changed"]!.ToJsonString(), Is.EqualTo("""{"Condition":2,"Sample Type":2}"""));
        Assert.That(m["design"]!["samples"]!.GetValue<int>(), Is.EqualTo(r["design"]!["samples"]!.GetValue<int>()));

        // A search whose design has no 131N rows: the corrected design names channels the stored values do not cover.
        string without131N = Isobaric(c => "x", tmtDesign: string.Join('\n', design.Split('\n').Where(l => !l.Contains("\t131N\t", StringComparison.Ordinal))));
        var (refused, error) = await Verb("differential", "--search", without131N, "--out", Out(), "--sdrf", Sdrf("pooled2.sdrf.tsv", c => c == "131N" ? "pooled" : "single animal"));
        Assert.That(refused, Is.EqualTo(2));
        Assert.That(error.GetProperty("error").GetProperty("message").GetString(),
            Does.Contain("does not name this search's files and channels").And.Contain("f1.raw channel 131N: not in the search's design"));
        Assert.That((await Verb("differential", "--search", search, "--out", Out(), "--sdrf", Path.Combine(sdrfDir, "absent.tsv"))).Exit, Is.EqualTo(2));
    }

    // 210 (PXR-T38, Keele 2023): a search designed with one plex per file is regrouped by its corrected SDRF into one plex of
    // two fractions, from the stored values; the individuals come from the corrected SDRF, and the pool, a reference, needs none.
    [Test]
    public async Task ACorrectedSdrfRegroupsOnePlexPerFileIntoOnePlexOfFractions()
    {
        string search = Isobaric(c => c == "131N" ? "internal pooled standard" : c.StartsWith("12", StringComparison.Ordinal) ? "A" : "B", twoPlexes: true);
        string sdrf = CorrectedSdrf(TestSupport.TempDir(), "keele-like.sdrf.tsv", c => c == "131N" ? "pooled" : "single animal",
            individualOf: c => c == "131N" ? "not applicable" : $"mouse{c}");
        string outDir = Out();
        var (exit, data) = await Verb("differential", "--search", search, "--out", outDir, "--sdrf", sdrf);
        Assert.That(exit, Is.EqualTo(0), data.ToString());
        var r = JsonNode.Parse(File.ReadAllText(Path.Combine(outDir, "provenance.json")))!;
        Assert.That(r["analysed"]!.GetValue<bool>(), Is.True, r.ToJsonString());
        var changed = r["corrected_sdrf"]!["changed"]!;
        Assert.That(changed["Plex"]!.GetValue<int>(), Is.EqualTo(20), changed.ToJsonString());
        Assert.That(changed["Fraction"]!.GetValue<int>(), Is.EqualTo(10), "f2 was fraction 1 of its own plex; it is fraction 2 now");
        Assert.That(changed["Sample Type"]!.GetValue<int>(), Is.EqualTo(2));
        Assert.That(r["corrected_sdrf"]!["plexes"]!.ToJsonString(), Is.EqualTo("""{"search":2,"corrected":1}"""));
        Assert.That(r["design"]!["conditions"]!.AsArray().Select(c => c!.GetValue<string>()), Is.EqualTo(new[] { "A", "B" }));

        Assert.That(r["individuals"]!["source"]!.GetValue<string>(), Is.EqualTo("corrected_sdrf"));
        Assert.That(r["individuals"]!["individuals"]!.GetValue<int>(), Is.EqualTo(9), "one mouse per study channel; the pool has none");
        var roles = JsonNode.Parse(File.ReadAllText(Path.Combine(outDir, DifferentialStage.IsobaricFolder, "DifferentialResults.metadata.json")))!["inputs"]!
            .AsArray().Select(i => i!["role"]!.GetValue<string>()).ToList();
        Assert.That(roles, Does.Contain("corrected_sdrf").And.No.Contain("written_sdrf"));
    }

    // AGING-D19 (PXR-T39): a search designed by the engine's default has one condition column, factor value[group], holding one
    // group; the curated SDRF that corrects it states the deposit's real factors instead, and the condition is built from them.
    // Before, the search's column was demanded of the corrected SDRF, which refused every such design.
    [Test]
    public async Task ACorrectedSdrfWithoutTheSearchsConditionColumnStatesItsOwnFactors()
    {
        string search = Isobaric(c => c == "131N" ? "internal pooled standard" : c.StartsWith("12", StringComparison.Ordinal) ? "A" : "B", twoPlexes: true);
        string sdrf = CorrectedSdrf(TestSupport.TempDir(), "own-factors.sdrf.tsv", c => c == "131N" ? "pooled" : "single animal",
            factors: new (string, Func<string, string>)[]
            {
                ("factor value[age]", c => c == "131N" ? "not applicable" : c.StartsWith("12", StringComparison.Ordinal) ? "3M" : "21M"),
                ("factor value[treatment]", c => c == "131N" ? "not applicable" : c == "126" || c.EndsWith('N') ? "bleomycin" : "NaCl"),
            });
        string outDir = Out();
        var (exit, data) = await Verb("differential", "--search", search, "--out", outDir, "--sdrf", sdrf);
        Assert.That(exit, Is.EqualTo(0), data.ToString());
        var r = JsonNode.Parse(File.ReadAllText(Path.Combine(outDir, "provenance.json")))!;
        Assert.That(r["corrected_sdrf"]!["condition_columns_from"]!.GetValue<string>(), Is.EqualTo("corrected_sdrf"));
        Assert.That(r["corrected_sdrf"]!["condition_columns"]!.AsArray().Select(c => c!.GetValue<string>()),
            Is.EqualTo(new[] { "factor value[age]", "factor value[treatment]" }));
        Assert.That(r["design"]!["conditions"]!.AsArray().Count, Is.EqualTo(4), r["design"]!.ToJsonString());
    }

    // A search the engine's default designed (factor value[group], one group): its column never binds the corrected SDRF, even
    // when the curated SDRF has a factor of that name among its own (PXD013172: group and age).
    [Test]
    public async Task ADefaultDesignedSearchsConditionColumnNeverBindsTheCorrectedSdrf()
    {
        string search = Isobaric(c => "x", twoPlexes: true);
        string provenance = Path.Combine(search, "provenance.json");
        var prov = JsonNode.Parse(File.ReadAllText(provenance))!;
        prov["experimental_design"]!["source"] = Search.DesignStage.DefaultSource;
        prov["experimental_design"]!["condition_columns"] = new JsonArray("factor value[group]");
        File.WriteAllText(provenance, prov.ToJsonString());
        string sdrf = CorrectedSdrf(TestSupport.TempDir(), "group-and-age.sdrf.tsv", c => c == "131N" ? "pooled" : "single animal",
            factors: new (string, Func<string, string>)[]
            {
                ("factor value[group]", c => c == "131N" ? "not applicable" : c.StartsWith("12", StringComparison.Ordinal) ? "young" : "aged"),
                ("factor value[age]", c => c == "131N" ? "not applicable" : c.StartsWith("12", StringComparison.Ordinal) ? "6M" : c.EndsWith('N') ? "22M" : "24M"),
            });
        string outDir = Out();
        var (exit, data) = await Verb("differential", "--search", search, "--out", outDir, "--sdrf", sdrf);
        Assert.That(exit, Is.EqualTo(0), data.ToString());
        var r = JsonNode.Parse(File.ReadAllText(Path.Combine(outDir, "provenance.json")))!;
        Assert.That(r["corrected_sdrf"]!["condition_columns_from"]!.GetValue<string>(), Is.EqualTo("corrected_sdrf"));
        Assert.That(r["corrected_sdrf"]!["condition_columns"]!.AsArray().Select(c => c!.GetValue<string>()),
            Is.EqualTo(new[] { "factor value[group]", "factor value[age]" }));
        Assert.That(r["design"]!["conditions"]!.AsArray().Count, Is.EqualTo(3), "young 6M, aged 22M, aged 24M: " + r["design"]!.ToJsonString());
    }

    // PXR-T41 (QuantProject 221: "an unknown channel stays a sample and is never compared"; PXD005953, PXD017786, PXD032900-tmt):
    // a corrected SDRF giving some channels an unknown factor was refused whole by mzLib. It is read with
    // UnknownFactorIsOwnCondition now, and those channels are left out of every comparison, named in the provenance with the
    // columns that are unknown; the pool's `not applicable` is a reference's and is not counted.
    [Test]
    public async Task ACorrectedSdrfWithAnUnknownFactorLeavesThoseChannelsOutOfEveryComparison()
    {
        string search = Isobaric(c => c == "131N" ? "internal pooled standard" : c.StartsWith("12", StringComparison.Ordinal) ? "A" : "B", twoPlexes: true);
        string sdrf = CorrectedSdrf(TestSupport.TempDir(), "unknown-treatment.sdrf.tsv", c => c == "131N" ? "pooled" : "single animal",
            factors: new (string, Func<string, string>)[]
            {
                ("factor value[age]", c => c == "131N" ? "not applicable" : c.StartsWith("12", StringComparison.Ordinal) ? "3M" : "21M"),
                ("factor value[treatment]", c => c == "131N" ? "not applicable" : c == "127C" ? "not available" : c == "126" || c.EndsWith('N') ? "bleomycin" : "NaCl"),
            });
        string outDir = Out();
        var (exit, data) = await Verb("differential", "--search", search, "--out", outDir, "--sdrf", sdrf);
        Assert.That(exit, Is.EqualTo(0), data.ToString());
        var r = JsonNode.Parse(File.ReadAllText(Path.Combine(outDir, "provenance.json")))!;
        Assert.That(r["analysed"]!.GetValue<bool>(), Is.True, r.ToJsonString());
        Assert.That(r["corrected_sdrf"]!["unknown_factor_channels"]!.GetValue<int>(), Is.EqualTo(2), "127C in both fractions; not the pool");
        var left = r["samples_left_out"]!.AsArray().Single()!;
        Assert.That(left["channels"]!.AsArray().Select(c => c!.GetValue<string>()), Is.EqualTo(new[] { "f1 127C", "f2 127C" }));
        Assert.That(left["unknown_factors"]!.AsArray().Select(c => c!.GetValue<string>()), Is.EqualTo(new[] { "factor value[treatment]" }));
        var conditions = r["design"]!["conditions"]!.AsArray().Select(c => c!.GetValue<string>()).ToList();
        Assert.That(conditions, Has.Count.EqualTo(4).And.None.Contains("not available"), "the other 3M NaCl channels still make their group");

        // One condition column: the channel's condition is `not available` itself, left out as before, and now named too.
        string single = CorrectedSdrf(TestSupport.TempDir(), "unknown-group.sdrf.tsv", c => c == "131N" ? "pooled" : "single animal",
            c => c == "131N" ? "not applicable" : c == "129C" ? "not available" : c.StartsWith("12", StringComparison.Ordinal) ? "A" : "B");
        string singleOut = Out();
        var (singleExit, singleData) = await Verb("differential", "--search", search, "--out", singleOut, "--sdrf", single);
        Assert.That(singleExit, Is.EqualTo(0), singleData.ToString());
        var s = JsonNode.Parse(File.ReadAllText(Path.Combine(singleOut, "provenance.json")))!;
        var singleLeft = s["samples_left_out"]!.AsArray().Single()!;
        Assert.That(singleLeft["condition"]!.GetValue<string>(), Is.EqualTo("not available"));
        Assert.That(singleLeft["unknown_factors"]!.AsArray().Select(c => c!.GetValue<string>()), Is.EqualTo(new[] { "factor value[condition]" }));
    }

    [Test]
    public void UnknownFactorsReadsTheSdrfsOwnCells()
    {
        string dir = TestSupport.TempDir();
        string sdrf = TestSupport.WriteFile(dir, "u.sdrf.tsv",
            "source name\tcomment[label]\tcomment[data file]\tfactor value[age]\tfactor value[sex]\n"
            + "a\tTMT126\tf1.raw\t3M\tmale\nb\tTMT127C\tf1.raw\tnot available\t\nc\tTMTzzz\tf1.raw\tnot applicable\tfemale\nd\tTMT128N\tf1.raw\t3M\n");
        var found = DifferentialStage.UnknownFactors(sdrf, new[] { "factor value[age]", "factor value[sex]", "factor value[absent]" }, "TMT10");
        Assert.That(found.Keys, Is.EqualTo(new[] { "f1\t127C", "f1\t128N", "f1\tTMTzzz" }), "a label the kit does not know keeps its own text");
        Assert.That(found["f1\t128N"], Is.EqualTo(new[] { "factor value[sex]" }), "a row cut short has no value there");
        Assert.That(found["f1\t127C"], Is.EqualTo(new[] { "factor value[age]", "factor value[sex]" }), "an empty cell is unknown too");
        Assert.That(DifferentialStage.UnknownFactors(sdrf, new[] { "factor value[age]" }, "TMT99"), Is.Empty, "a kit mzLib does not define");
        string noLabel = TestSupport.WriteFile(dir, "n.sdrf.tsv", "source name\tcomment[data file]\tfactor value[age]\na\tf1.raw\tnot available\n");
        Assert.That(DifferentialStage.UnknownFactors(noLabel, new[] { "factor value[age]" }, "TMT10"), Is.Empty, "no label to key a channel by");
    }

    // A search whose provenance names no condition column (or an empty list): the corrected SDRF's own factors decide.
    [Test]
    public void ACorrectedDesignForASearchNamingNoConditionColumnUsesTheSdrfsOwn()
    {
        string dir = TestSupport.TempDir();
        string sdrf = CorrectedSdrf(dir, "c.sdrf.tsv", c => c == "131N" ? "pooled" : "single animal");
        string written = Path.Combine(dir, "TmtDesign.txt");
        Search.DesignStage.FindIsobaric(Path.Combine(dir, "none"), new[] { "f1.raw", "f2.raw" }, sdrf, null, "TMT10", out _)!.WriteTmtDesign(written);
        var rows = DifferentialStage.ReadTmtRows(written);
        foreach (var columns in new string[]?[] { null, Array.Empty<string>() })
        {
            var (_, _, used, from, _) = DifferentialStage.CorrectedDesign(sdrf, rows, "TMT10", columns, Path.Combine(TestSupport.TempDir(), "TmtDesign.corrected.txt"));
            Assert.That(used, Is.EqualTo(new[] { "factor value[condition]" }));
            Assert.That(from, Is.EqualTo("corrected_sdrf"));
        }
    }

    // The design MetaMorpheus 1.1.15 writes when an SDRF marks a reference: mzLib's own Sample Type column. It used to be
    // refused at search setup, so a curated SDRF writing `pooled` could not be searched.
    [Test]
    public void ADesignWithAReferenceChannelGetsItsEmptyRowsToo()
    {
        string dir = TestSupport.TempDir();
        string design = TestSupport.WriteFile(dir, "TmtDesign.txt",
            "File\tPlex\tSample Name\tTMT Channel\tCondition\tBiological Replicate\tFraction\tTechnical Replicate\tSample Type\n"
            + string.Join("", Tmt10.Take(9).Select((c, i) => $"a.raw\t1\ts{c}\t{c}\t{(c == "130C" ? "pool" : "A")}\t{i + 1}\t1\t1\t{(c == "130C" ? "reference" : "study sample")}\n")));
        var marked = Search.DesignStage.MarkUnnamedChannelsEmpty(design, "TMT10");
        Assert.That(marked["a.raw"], Is.EqualTo(new[] { "131N" }));
        var rows = File.ReadAllLines(design).Select(l => l.Split('\t')).ToList();
        Assert.That(rows[0].Count(h => h == "Sample Type"), Is.EqualTo(1), "mzLib's column is kept, not added twice");
        Assert.That(rows.Skip(1).Select(r => (r[3], r[8])), Is.EqualTo(Tmt10.Select(c => (c, c == "130C" ? "reference" : c == "131N" ? "empty" : "study sample"))));
    }

    [Test]
    public void ReadersRefuseWhatTheyCannotRead()
    {
        string dir = TestSupport.TempDir();
        Assert.Throws<InvalidDataException>(() => DifferentialStage.ReadTmtRows(TestSupport.WriteFile(dir, "t.txt", "File\tPlex\n")));
        Assert.Throws<InvalidDataException>(() => DifferentialStage.LabelFreeDesign(TestSupport.WriteFile(dir, "e.tsv", "FileName\tCondition\n")));
        Assert.Throws<InvalidDataException>(() => DifferentialStage.ParseType("t", "spike"));
        Assert.That(DifferentialStage.ParseType("t", "Pooled"), Is.EqualTo(DifferentialStage.ChannelType.Reference));
        Assert.That(DifferentialStage.ParseType("t", "unused"), Is.EqualTo(DifferentialStage.ChannelType.Empty));
        Assert.That(DifferentialStage.Normalize(@"F:\x\run_7-calib-averaged.mzML"), Is.EqualTo("run_7"));
        Assert.That((DifferentialStage.IsReserved(" Not Applicable "), DifferentialStage.IsReserved("aged")), Is.EqualTo((true, false)));

        // A design naming a channel twice, or one the kit has not.
        Omics.Modifications.IsobaricMassTag.TryGetIsobaricMassTag("TMT10", out var tag);
        var row = new DifferentialStage.TmtRow("a.raw", "1", "s", "126", "A", 1, 1, 1, "");
        Assert.Throws<InvalidDataException>(() => DifferentialStage.IsobaricDesign("t", new[] { row, row }, tag!, new HashSet<(string, string)>()));
        Assert.Throws<InvalidDataException>(() => DifferentialStage.IsobaricDesign("t", new[] { row with { Channel = "135N" } }, tag!, new HashSet<(string, string)>()));

        // Reporter columns that do not match the kit, and a match AllPSMs.psmtsv does not have.
        string search = Isobaric(c => c.StartsWith("12", StringComparison.Ordinal) ? "A" : "B");
        string raw = Path.Combine(search, "mm", "Task2SearchTask", "RawQuantification.tsv");
        var lines = File.ReadAllLines(raw);
        File.WriteAllLines(raw, lines.Append(lines[1].Replace("\t1\t", "\t999\t")));
        Assert.That(Assert.Throws<InvalidDataException>(() => DifferentialStage.Run(search, Out()))!.Message, Does.Contain("charge is unknown"));
        File.WriteAllLines(raw, lines.Select(l => l[..l.LastIndexOf('\t')]));
        Assert.That(Assert.Throws<InvalidDataException>(() => DifferentialStage.Run(search, Out()))!.Message, Does.Contain("reporter column"));
    }

    // The inputs' other shapes: no task settings, individuals in a TMT SDRF or none, and the refusals of each reader.
    [Test]
    public void TheInputsOtherShapes()
    {
        // No task settings: match-between-runs is read from the peptide table's detection types.
        string noSettings = LabelFree(new[] { "A", "A", "B", "B" });
        Directory.Delete(Path.Combine(noSettings, "mm", "Task Settings"), recursive: true);
        Assert.That(DifferentialStage.Run(noSettings, Out(), maxThreads: 2)["match_between_runs"]!.GetValue<bool>(), Is.True);

        // An SDRF without the column names no individuals; one naming two for a sample is refused.
        string noColumn = LabelFree(new[] { "A", "A", "B", "B" }, mbr: false, individual: i => $"m{i}");
        string sdrf = Path.Combine(noColumn, "mm", "Task3SearchTask", "experiment.sdrf.tsv");
        File.WriteAllText(sdrf, File.ReadAllText(sdrf).Replace("characteristics[individual]", "characteristics[strain]"));
        Assert.That(DifferentialStage.Run(noColumn, Out(), maxThreads: 2)["individuals"]!["reason"]!.GetValue<string>(), Does.Contain("no characteristics[individual]"));
        string two = LabelFree(new[] { "A", "A", "B", "B" }, mbr: false, individual: i => $"m{i}");
        sdrf = Path.Combine(two, "mm", "Task3SearchTask", "experiment.sdrf.tsv");
        File.AppendAllText(sdrf, "s1b\tm9\tlabel free sample\tf1.raw\tf1-calib.mzML\n");
        Assert.That(DifferentialStage.Run(two, Out(), maxThreads: 2)["findings"]![0]!["kind"]!.GetValue<string>(), Is.EqualTo("individual_conflict"));
        string noFile = LabelFree(new[] { "A", "A", "B", "B" }, mbr: false, individual: i => $"m{i}");
        sdrf = Path.Combine(noFile, "mm", "Task3SearchTask", "experiment.sdrf.tsv");
        File.WriteAllText(sdrf, File.ReadAllText(sdrf).Replace("comment[data file]", "comment[x]").Replace("comment[searched data file]", "comment[y]"));
        Assert.Throws<InvalidDataException>(() => DifferentialStage.Run(noFile, Out(), maxThreads: 2));

        // A TMT search's individuals, joined by file and channel; TMT10's SDRF label TMT131 is channel 131N.
        string tmt = Isobaric(c => c.StartsWith("12", StringComparison.Ordinal) ? "A" : "B");
        var lines = new List<string> { "source name\tcharacteristics[individual]\tcomment[label]\tcomment[data file]" };
        foreach (string f in new[] { "f1", "f2" })
            foreach (string c in Tmt10) lines.Add($"s{c}\tmouse{c}\t{(c == "131N" ? "TMT131" : $"TMT{c}")}\t{f}.raw");
        File.WriteAllLines(Path.Combine(tmt, "mm", "Task2SearchTask", "experiment.sdrf.tsv"), lines);
        var withIndividuals = DifferentialStage.Run(tmt, Out(), maxThreads: 2);
        Assert.That(withIndividuals["individuals"]!["individuals"]!.GetValue<int>(), Is.EqualTo(10), withIndividuals.ToJsonString());

        // A TMT search with no reporter table is a finding; one whose provenance names no kit cannot be read.
        string noRaw = Isobaric(c => c.StartsWith("12", StringComparison.Ordinal) ? "A" : "B");
        File.Delete(Path.Combine(noRaw, "mm", "Task2SearchTask", "RawQuantification.tsv"));
        Assert.That(DifferentialStage.Run(noRaw, Out())["findings"]![0]!["kind"]!.GetValue<string>(), Is.EqualTo("no_quantification"));
        string noKit = Isobaric(c => c.StartsWith("12", StringComparison.Ordinal) ? "A" : "B");
        SearchProvenance(noKit);
        Assert.That(Assert.Throws<InvalidDataException>(() => DifferentialStage.Run(noKit, Out()))!.Message, Does.Contain("names no isobaric kit"));
        string badKit = Isobaric(c => c.StartsWith("12", StringComparison.Ordinal) ? "A" : "B");
        SearchProvenance(badKit, "TMT99");
        Assert.That(Assert.Throws<InvalidDataException>(() => DifferentialStage.Run(badKit, Out()))!.Message, Does.Contain("not one mzLib defines"));

        // A reporter that is not a number, and a reporter table without its scan column.
        string notNumber = Isobaric(c => c.StartsWith("12", StringComparison.Ordinal) ? "A" : "B");
        string raw = Path.Combine(notNumber, "mm", "Task2SearchTask", "RawQuantification.tsv");
        var rawLines = File.ReadAllLines(raw);
        File.WriteAllLines(raw, rawLines.Take(1).Append(rawLines[1][..rawLines[1].LastIndexOf('\t')] + "\tabc"));
        Assert.That(Assert.Throws<InvalidDataException>(() => DifferentialStage.Run(notNumber, Out()))!.Message, Does.Contain("not a number"));
        File.WriteAllLines(raw, rawLines.Select(l => l.Replace("File\tScan\t", "File\tScanNo\t")));
        Assert.That(Assert.Throws<InvalidDataException>(() => DifferentialStage.Run(notNumber, Out()))!.Message, Does.Contain("no 'Scan' column"));

        // Protein-group tables mzLib cannot read, and matches from a file the design does not have.
        string badGroups = LabelFree(new[] { "A", "A", "B", "B" });
        File.WriteAllText(Path.Combine(badGroups, "mm", "Task3SearchTask", "AllQuantifiedProteinGroups.tsv"), "Gene\nG1\n");
        Assert.That(Assert.Throws<InvalidDataException>(() => DifferentialStage.Run(badGroups, Out()))!.Message, Does.Contain("cannot be read"));
        string badTmtGroups = Isobaric(c => c.StartsWith("12", StringComparison.Ordinal) ? "A" : "B");
        File.WriteAllText(Path.Combine(badTmtGroups, "mm", "Task2SearchTask", "AllProteinGroups.tsv"), "Gene\nG1\n");
        Assert.That(Assert.Throws<InvalidDataException>(() => DifferentialStage.Run(badTmtGroups, Out()))!.Message, Does.Contain("cannot be read"));
        string otherFile = Isobaric(c => c.StartsWith("12", StringComparison.Ordinal) ? "A" : "B");
        string task = Path.Combine(otherFile, "mm", "Task2SearchTask");
        File.WriteAllText(Path.Combine(task, "RawQuantification.tsv"), File.ReadAllText(Path.Combine(task, "RawQuantification.tsv")).Replace("f2-calib.mzML", "f9-calib.mzML"));
        File.WriteAllText(Path.Combine(task, "AllPSMs.psmtsv"), File.ReadAllText(Path.Combine(task, "AllPSMs.psmtsv")).Replace("f2-calib\t", "f9-calib\t"));
        Assert.That(Assert.Throws<InvalidDataException>(() => DifferentialStage.Run(otherFile, Out()))!.Message, Does.Contain("does not fit"));

        // A design naming one file twice; a corrected SDRF that gives no design at all.
        string twice = TestSupport.WriteFile(TestSupport.TempDir(), "ExperimentalDesign.tsv", "FileName\tCondition\tBiorep\tFraction\tTechrep\na.mzML\tA\t1\t1\t1\na.mzML\tB\t1\t1\t1\n");
        Assert.Throws<InvalidDataException>(() => DifferentialStage.LabelFreeDesign(twice));
        string search = Isobaric(c => c.StartsWith("12", StringComparison.Ordinal) ? "A" : "B");
        string bad = TestSupport.WriteFile(TestSupport.TempDir(), "bad.sdrf.tsv", "source name\tcomment[data file]\ns1\tf1.raw\n");
        Assert.That(Assert.Throws<Cli.UsageException>(() => DifferentialStage.Run(search, Out(), bad))!.Message, Does.Contain("gives no channel design"));
    }

    // ------------------------------------------------------------------ strata (GR-5; PXR-T40, PXR-T43)

    // Two tissues, old and young in each, and a ninth sample whose tissue is not known. The condition was built from age and
    // tissue; the tissue is a stratum, so it leaves the condition.
    private static readonly string[] Tissues = { "old_liver", "old_liver", "young_liver", "young_liver", "old_kidney", "old_kidney", "young_kidney", "young_kidney", "old_kidney" };

    private static string TwoTissues() => LabelFree(Tissues, mbr: false, sdrfColumns:
    [
        ("characteristics[organism part]", i => i == 8 ? "not available" : Tissues[i].Split('_')[1]),
        ("characteristics[cell type]", _ => "not applicable"),
        ("factor value[age]", i => Tissues[i].Split('_')[0]),
        ("factor value[organism part]", i => i == 8 ? "not available" : Tissues[i].Split('_')[1]),
    ], conditionColumns: ["factor value[age]", "factor value[organism part]"]);

    private static List<string[]> Rows(JsonNode record) =>
        File.ReadAllLines(Path.Combine(record["analyses"]![0]!["dir"]!.GetValue<string>(), "DifferentialResults.tsv")).Select(l => l.Split('\t')).ToList();

    // QuantProject 221 and 227: each organism part is analysed on its own, old against young, and never compared with another;
    // the sample whose organism part is not known is left out, not made a stratum of its own.
    [Test]
    public void ADepositOfTwoTissuesIsAnalysedOneTissueAtATime()
    {
        var r = DifferentialStage.Run(TwoTissues(), Out(), maxThreads: 2);
        Assert.That(r["analysed"]!.GetValue<bool>(), Is.True, r.ToJsonString());
        var strata = r["strata"]!;
        Assert.That(strata["source"]!.GetValue<string>(), Is.EqualTo("default_list"));
        Assert.That(strata["strata"]!.AsArray().Select(s => (s!["name"]!.GetValue<string>(), s["column"]!.GetValue<string>(), s["levels"]!.GetValue<int>())),
            Is.EqualTo(new[] { ("organism part", "characteristics[organism part]", 2) }));
        Assert.That(strata["constant"]!.AsArray().Select(x => x!.GetValue<string>()), Is.EqualTo(new[] { "cell type" }), "every cell type unknown: no stratum");
        Assert.That(strata["condition_columns_removed"]!.AsArray().Select(x => x!.GetValue<string>()), Is.EqualTo(new[] { "factor value[organism part]" }));
        Assert.That(strata["conditions"]!.AsArray().Select(x => x!.GetValue<string>()), Is.EqualTo(new[] { "old", "young" }));
        Assert.That(strata["samples"]!.ToJsonString(), Is.EqualTo("{\"organism part=kidney\":4,\"organism part=liver\":4}"));
        Assert.That(strata["sdrf"]!.GetValue<string>(), Does.EndWith("experiment.sdrf.tsv"));

        var left = r["samples_left_out"]!.AsArray().Single()!;
        Assert.That((left["sample"]!.GetValue<string>(), left["unknown_strata"]![0]!.GetValue<string>()), Is.EqualTo(("old_kidney_3", "organism part")));
        Assert.That(r["analyses"]![0]!["samples"]!.GetValue<int>(), Is.EqualTo(8));

        var rows = Rows(r);
        var h = rows[0].ToList();
        Assert.That(rows.Skip(1).Select(x => x[h.IndexOf("stratum")]).Distinct().Order(), Is.EqualTo(new[] { "organism part=kidney", "organism part=liver" }));
        Assert.That(rows.Skip(1).Select(x => x[h.IndexOf("numerator")] + " " + x[h.IndexOf("denominator")]), Has.None.Contain("liver").And.None.Contain("kidney"),
            "old against young within each organism part, never one organism part against another");
    }

    // The question's list replaces the default one: `[]` analyses every sample together, a column must be the SDRF's, and
    // `plex` is for an isobaric search.
    [Test]
    public async Task TheQuestionNamesTheStrataOrNone()
    {
        var none = DifferentialStage.Run(TwoTissues(), Out(), maxThreads: 2, strata: []);
        Assert.That(none["analysed"]!.GetValue<bool>(), Is.True, none.ToJsonString());
        Assert.That((none["strata"]!["source"]!.GetValue<string>(), none["strata"]!["marked"]!.AsArray().Count, none["strata"]!["strata"]!.AsArray().Count),
            Is.EqualTo(("curated_marking", 0, 0)));
        Assert.That(none["samples_left_out"]!.AsArray(), Is.Empty, "no stratum, so no sample's stratum is unknown");
        Assert.That(Rows(none).Skip(1).Select(x => x[Rows(none)[0].ToList().IndexOf("stratum")]).Distinct(), Is.EqualTo(new[] { "all" }));

        var named = DifferentialStage.Run(TwoTissues(), Out(), maxThreads: 2, strata: ["characteristics[organism part]"]);
        Assert.That((named["strata"]!["source"]!.GetValue<string>(), named["strata"]!["strata"]!.AsArray().Count, named["samples_left_out"]!.AsArray().Count),
            Is.EqualTo(("curated_marking", 1, 1)));

        // By hand: --strata none, and a column the SDRF lacks or a plex on a label-free search, each a recorded refusal.
        var (exit, data) = await Verb("differential", "--search", TwoTissues(), "--out", Out(), "--strata", "none", "--threads", "2");
        Assert.That((exit, data.GetProperty("analysed").GetBoolean()), Is.EqualTo((0, true)), data.ToString());
        foreach (var (strata, says) in new[] { ("characteristics[tissue]", "has no such column"), ("plex", "label-free") })
        {
            (exit, data) = await Verb("differential", "--search", TwoTissues(), "--out", Out(), "--strata", strata);
            Assert.That(exit, Is.EqualTo(0), data.ToString());
            var finding = data.GetProperty("findings")[0];
            Assert.That(finding.GetProperty("kind").GetString(), Is.EqualTo("strata_refused"));
            Assert.That(finding.GetProperty("detail").GetString(), Does.Contain(says));
        }
    }

    // PlanStrata's refusals and edges, on an SDRF written here.
    [Test]
    public void PlanStrataRefusesWhatItCannotRebuild()
    {
        string sdrf = TestSupport.WriteFile(TestSupport.TempDir(), "x.sdrf.tsv", string.Join('\n',
            "﻿comment[data file]\tcharacteristics[organism part]\tfactor value[cell type]\tfactor value[age]\tfactor value[organism part]",
            "f1.raw\tliver\tneuron\told\tliver",
            "f1.raw\tliver\tneuron\told\tliver",     // a second row of one file
            "f2.raw\tkidney\tneuron\told\tkidney",
            "f3.raw\tliver\tglia\tyoung\tliver",
            "f4.raw\tkidney\tglia\t\tkidney",         // no age
            "f5.raw\tliver") + "\n");                // a short row
        string[] both = ["factor value[age]", "factor value[organism part]"];
        static DifferentialStage.SampleKey K(string id, string file) => new(id, file);
        var conditions = new Dictionary<string, string> { ["a"] = "old_liver", ["b"] = "old_kidney", ["c"] = "young_liver", ["d"] = "young_kidney" };

        // The default list finds a factor value column where there is no characteristics one (cell type), and the plan keys
        // each sample by its own file.
        var plan = DifferentialStage.PlanStrata(sdrf, [K("a", "f1-calib.mzML"), K("b", "f2.mzML"), K("c", "f3.mzML")], null, null, both, conditions);
        Assert.That(plan.Strata.Select(s => s.Column), Is.EqualTo(new[] { "characteristics[organism part]", "factor value[cell type]" }));
        Assert.That(plan.Conditions, Is.EqualTo(new Dictionary<string, string> { ["a"] = "old", ["b"] = "old", ["c"] = "young" }));

        DifferentialStage.StageRefusal Refused(Func<DifferentialStage.StrataPlan> f) => Assert.Throws<DifferentialStage.StageRefusal>(() => f())!;
        Assert.That(Refused(() => DifferentialStage.PlanStrata(sdrf, [K("a", "f1.raw"), K("a", "f2.raw")], null, null, [], conditions)).Kind, Is.EqualTo("stratum_conflict"));
        var lung = new Dictionary<string, string> { ["a"] = "old_lung", ["b"] = "old_kidney" };
        Assert.That(Refused(() => DifferentialStage.PlanStrata(sdrf, [K("a", "f1.raw"), K("b", "f2.raw")], null, ["characteristics[organism part]"], both, lung)).Message,
            Does.Contain("but its SDRF rows give old_liver"));
        Assert.That(Refused(() => DifferentialStage.PlanStrata(sdrf, [K("c", "f3.raw"), K("d", "f4.raw")], null, ["characteristics[organism part]"], both, conditions)).Message,
            Does.Contain("0 known values of factor value[age]"));
        Assert.That(Refused(() => DifferentialStage.PlanStrata(sdrf, [K("a", "f1.raw"), K("b", "f2.raw")], null, ["characteristics[organism part]"], ["factor value[organism part]"], conditions)).Kind,
            Is.EqualTo("one_condition"));
        Assert.That(Refused(() => DifferentialStage.PlanStrata(null, [K("a", "f1.raw")], null, ["characteristics[organism part]"], [], conditions)).Message,
            Does.Contain("wrote no SDRF"));

        // A file the SDRF does not name, a short row, and a condition column the SDRF lacks give no value; with nothing to
        // read, the SDRF's rows are not read at all.
        var unread = DifferentialStage.PlanStrata(sdrf, [K("a", "f1.raw"), K("e", "f5.raw"), K("x", "f9.raw")], null, ["factor value[cell type]"], ["factor value[batch]"], conditions);
        Assert.That((unread.Strata.Count, unread.Constant.Single()), Is.EqualTo((0, "cell type")));
        string bare = TestSupport.WriteFile(TestSupport.TempDir(), "bare.sdrf.tsv", "comment[data file]\tcharacteristics[age]\nf1.raw\told\n");
        Assert.That(DifferentialStage.PlanStrata(bare, [K("a", "f1.raw")], null, null, [], conditions).Strata, Is.Empty);

        // An SDRF it cannot join by.
        string noFile = TestSupport.WriteFile(TestSupport.TempDir(), "nofile.sdrf.tsv", "source name\tcharacteristics[organism part]\ns1\tliver\n");
        Assert.Throws<InvalidDataException>(() => DifferentialStage.PlanStrata(noFile, [K("a", "f1.raw")], null, null, [], conditions));
        IsobaricMassTag.TryGetIsobaricMassTag("TMT10", out var tmt10);
        Assert.Throws<InvalidDataException>(() => DifferentialStage.PlanStrata(sdrf, [K("a", "f1.raw")], tmt10, null, [], conditions), "isobaric, and no label");

        Assert.That((DifferentialStage.BareName("factor value[organism part]"), DifferentialStage.BareName("plex"), DifferentialStage.BareName("broken[")),
            Is.EqualTo(("organism part", "plex", "broken[")));
    }

    // GR-5 on an isobaric search: a channel whose organism part is unknown holds no sample; with the question's `plex`, each
    // plex is analysed on its own (PXD059562: the same rats in several plexes).
    [Test]
    public void AnIsobaricSearchIsStratifiedByItsSdrfOrByPlex()
    {
        string[] liver = { "126", "127N", "129N", "129C" };
        string search = Isobaric(c => Array.IndexOf(Tmt10, c) < 5 ? "A" : "B", sampleOf: (f, c) => $"p{f}s{c}", twoPlexes: true);
        string task = Path.Combine(search, "mm", "Task2SearchTask");
        var sdrf = new List<string> { "source name\tcharacteristics[organism part]\tcomment[label]\tcomment[data file]" };
        foreach (string f in new[] { "f1", "f2" })
            foreach (string c in Tmt10)
                sdrf.Add($"{f}{c}\t{(c == "128C" ? "not available" : liver.Contains(c) ? "liver" : "kidney")}\tTMT{c}\t{f}.raw");
        File.WriteAllLines(Path.Combine(task, "experiment.sdrf.tsv"), sdrf);

        var r = DifferentialStage.Run(search, Out(), maxThreads: 2);
        Assert.That(r["analysed"]!.GetValue<bool>(), Is.True, r.ToJsonString());
        Assert.That(r["strata"]!["samples"]!.ToJsonString(), Is.EqualTo("{\"organism part=kidney\":10,\"organism part=liver\":8}"));
        var left = r["samples_left_out"]!.AsArray();
        Assert.That(left.Select(x => x!["sample"]!.GetValue<string>()), Is.EqualTo(new[] { "p0s128C", "p1s128C" }));
        Assert.That(left[0]!["channels"]![0]!.GetValue<string>(), Is.EqualTo("f1 128C"));
        Assert.That(left[0]!["unknown_strata"]![0]!.GetValue<string>(), Is.EqualTo("organism part"));

        var byPlex = DifferentialStage.Run(search, Out(), maxThreads: 2, strata: [DifferentialStage.PlexStratum]);
        Assert.That(byPlex["analysed"]!.GetValue<bool>(), Is.True, byPlex.ToJsonString());
        Assert.That(byPlex["strata"]!["strata"]![0]!["column"]!.GetValue<string>(), Is.EqualTo("plex"));
        Assert.That(byPlex["strata"]!["samples"]!.ToJsonString(), Is.EqualTo("{\"plex=1\":10,\"plex=2\":10}"), "mzLib's plex ids");
        Assert.That(byPlex["samples_left_out"]!.AsArray(), Is.Empty);
        var rows = Rows(byPlex);
        Assert.That(rows.Skip(1).Select(x => x[rows[0].ToList().IndexOf("stratum")]).Distinct().Order(), Is.EqualTo(new[] { "plex=1", "plex=2" }));
    }

    // ------------------------------------------------------------------ the batch stage

    // A refusal never fails the deposit; a lost-transfer file is a notice; a machine may turn the stage off.
    [Test]
    public void TheBatchStageRecordsItsResultAndAnnouncesLostTransfers()
    {
        var (runner, dir) = Runner("");
        string acc = "PXD000001", run = Path.Combine(dir, "runs", acc);
        Directory.CreateDirectory(run);
        CopyDirectory(LabelFree(new[] { "A", "A", "A", "B", "B", "B" }, lostFile: 2), Path.Combine(run, "04_search"));
        runner.Differential(acc);
        var entry = runner.State()["datasets"]![acc]!;
        Assert.That(entry["differential"]!["analysed"]!.GetValue<bool>(), Is.True, entry.ToJsonString());
        Assert.That(File.Exists(Path.Combine(run, "06_differential", "msms_only", "DifferentialResults.tsv")), Is.True);
        string notices = Path.Combine(dir, "runs", Notices.FileName);
        Assert.That(File.ReadAllLines(notices), Has.Length.EqualTo(2));
        Assert.That(File.ReadAllLines(notices)[1], Does.Contain(acc).And.Contain(Notices.LostTransfers).And.Contain("f2-calib (2 MBR peaks"));
        runner.Differential(acc);
        Assert.That(File.ReadAllLines(notices), Has.Length.EqualTo(2), "the same search announces nothing new");
        Assert.That(File.ReadAllText(Path.Combine(dir, "state", "batch.log")), Does.Contain($"{acc} NOTICE (lost_transfers)"));

        // A search it cannot read is recorded, and the deposit goes on.
        string other = "PXD000002";
        Directory.CreateDirectory(Path.Combine(dir, "runs", other, "04_search"));
        runner.Differential(other);
        Assert.That(runner.State()["datasets"]![other]!["differential_error"]!.GetValue<string>(), Does.StartWith("InvalidDataException"));

        var (off, offDir) = Runner("differential = false\n");
        Directory.CreateDirectory(Path.Combine(offDir, "runs", acc));
        CopyDirectory(Path.Combine(run, "04_search"), Path.Combine(offDir, "runs", acc, "04_search"));
        off.Differential(acc);
        Assert.That(Directory.Exists(Path.Combine(offDir, "runs", acc, "06_differential")), Is.False, "turned off");
    }

    // G176 (QuantProject 221 item 5, aging REQ-QP-19: "please keep the stage off PXD005184 and PXD027232"): the question keeps the
    // stage off one deposit, or one group of a split, whatever the machine says. The deposit is recorded as such and goes on.
    [Test]
    public void TheQuestionKeepsTheStageOffOneDeposit()
    {
        var (runner, dir) = Runner("", "[exceptions.PXD000001]\nreason = \"no statistics (REQ-QP-19)\"\ndifferential = false\n");
        foreach (var acc in new[] { "PXD000001", "PXD000002" })
            CopyDirectory(LabelFree(new[] { "A", "A", "A", "B", "B", "B" }), Path.Combine(dir, "runs", acc, "04_search"));

        runner.Differential("PXD000001");
        runner.Differential("PXD000002");

        Assert.That(Directory.Exists(Path.Combine(dir, "runs", "PXD000001", "06_differential")), Is.False, "kept off");
        Assert.That(Directory.Exists(Path.Combine(dir, "runs", "PXD000002", "06_differential")), Is.True, "every other deposit follows the machine");
        var ds = runner.State()["datasets"]!;
        Assert.That(ds["PXD000001"]!["differential_off"]!.GetValue<string>(), Is.EqualTo("no statistics (REQ-QP-19)"));
        Assert.That(ds["PXD000002"]!["differential_off"], Is.Null);
        Assert.That(File.ReadAllText(Path.Combine(dir, "state", "batch.log")),
            Does.Contain("PXD000001 DIFFERENTIAL not run: the question keeps the stage off this deposit (no statistics (REQ-QP-19))"));
    }

    [Test]
    public void TheQuestionKeyIsFalseOnlyAndCountsAsAChange()
    {
        string dir = TestSupport.TempDir();
        Question Load(string block) => QuestionLoader.Load(TestSupport.WriteFile(dir, "q.toml", TestSupport.MinimalQuestion + "\n" + block));
        var alone = Load("[exceptions.PXD005184]\nreason = \"x\"\ndifferential = false\n").ExceptionFor("PXD005184")!;
        Assert.That(alone.Differential, Is.False);
        Assert.That(alone.Describe(), Is.EqualTo("differential off (x)"), "a change on its own, and the manifest note quotes it");
        Assert.That(Assert.Throws<ConfigException>(() => Load("[exceptions.PXD005184]\nreason = \"x\"\ndifferential = true\n"))!.Message,
            Does.Contain("differential = true changes nothing"));
        Assert.Throws<ConfigException>(() => Load("[exceptions.PXD005184]\nreason = \"x\"\ndifferential = \"no\"\n"));
        Assert.That(Assert.Throws<ConfigException>(() => Load("[exceptions.PXD005184]\nreason = \"x\"\n"))!.Message, Does.Contain("differential = false"),
            "the empty entry's message names the new key");

        // A split group takes it like every other exception key (PXD011967's twelve sets: no statistics per set, QuantProject 164).
        var split = Load("[splits.PXD011967]\nreason = \"x\"\nby = \"plex\"\n"
            + "[splits.PXD011967.set01]\ninclude_files = \"_set01_\"\ndifferential = false\n[splits.PXD011967.set02]\ninclude_files = \"_set02_\"\n");
        Assert.That((split.ExceptionFor("PXD011967-set01")!.Differential, split.ExceptionFor("PXD011967-set02")!.Differential),
            Is.EqualTo(((bool?)false, (bool?)null)));
    }

    // PXR-T40: the question's strata are SDRF columns or `plex`, each once; `[]` is a change of its own (no strata).
    [Test]
    public void TheQuestionNamesStrataAsColumnsOrPlex()
    {
        string dir = TestSupport.TempDir();
        Question Load(string strata) => QuestionLoader.Load(TestSupport.WriteFile(dir, "q.toml", TestSupport.MinimalQuestion + "\n[exceptions.PXD059562]\nreason = \"x\"\nstrata = " + strata + "\n"));
        var e = Load("[\"characteristics[organism part]\", \"plex\"]").ExceptionFor("PXD059562")!;
        Assert.That(e.Strata, Is.EqualTo(new[] { "characteristics[organism part]", "plex" }));
        Assert.That(e.Describe(), Is.EqualTo("strata characteristics[organism part], plex (x)"));
        Assert.That(Load("[]").ExceptionFor("PXD059562")!.Describe(), Is.EqualTo("strata none (x)"), "a change on its own");
        Assert.That(Assert.Throws<ConfigException>(() => Load("[\"organism part\"]"))!.Message, Does.Contain("names SDRF columns"));
        Assert.That(Assert.Throws<ConfigException>(() => Load("[\"plex\", \"plex\"]"))!.Message, Does.Contain("twice"));
    }

    // The batch passes the question's strata to the stage.
    [Test]
    public void TheBatchStageTakesTheQuestionsStrata()
    {
        var (runner, dir) = Runner("", "[exceptions.PXD000001]\nreason = \"one model\"\nstrata = []\n");
        CopyDirectory(TwoTissues(), Path.Combine(dir, "runs", "PXD000001", "04_search"));
        runner.Differential("PXD000001");
        var prov = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "runs", "PXD000001", "06_differential", "provenance.json")))!;
        Assert.That((prov["analysed"]!.GetValue<bool>(), prov["strata"]!["source"]!.GetValue<string>()), Is.EqualTo((true, "curated_marking")), prov.ToJsonString());
    }

    // ------------------------------------------------------------------ G163: which group is on top

    // The order turns a comparison round and changes nothing else: the same rows, the same p-values, the effect's sign.
    [Test]
    public void TheGroupOrderTurnsAComparisonRoundAndChangesNothingElse()
    {
        string search = LabelFree(new[] { "A", "A", "A", "B", "B", "B" }, mbr: false);
        var plain = DifferentialStage.Run(search, Out(), maxThreads: 2);
        Assert.That(plain["group_order"]!["source"]!.GetValue<string>(), Is.EqualTo(DifferentialStage.AlphabeticalDirection));
        var turned = DifferentialStage.Run(search, Out(), maxThreads: 2, groupOrder: ["A", "gone", "B"]);
        var record = turned["group_order"]!;
        Assert.That((record["source"]!.GetValue<string>(), record["not_in_the_data"]!.ToJsonString(), record["groups"]!.ToJsonString()),
            Is.EqualTo(("question", "[\"gone\"]", "[\"A\",\"B\"]")));

        var (p, t) = (Rows(plain), Rows(turned));
        var h = p[0].ToList();
        string Of(string[] row, string column) => row[h.IndexOf(column)];
        Assert.That(t, Has.Count.EqualTo(p.Count));
        foreach (var (a, b) in p.Skip(1).Zip(t.Skip(1)))
        {
            Assert.That(Of(b, "feature_id"), Is.EqualTo(Of(a, "feature_id")));
            Assert.That((Of(a, "numerator"), Of(a, "denominator")), Is.EqualTo(("condition=B", "condition=A")), "the alphabet's");
            Assert.That((Of(b, "numerator"), Of(b, "denominator")), Is.EqualTo(("condition=A", "condition=B")), "the question's");
            Assert.That(double.Parse(Of(b, "log2_effect"), Inv), Is.EqualTo(-double.Parse(Of(a, "log2_effect"), Inv)).Within(1e-9));
            Assert.That(double.Parse(Of(b, "p_value"), Inv), Is.EqualTo(double.Parse(Of(a, "p_value"), Inv)).Within(1e-9));
        }
    }

    // Each group over every group after it, in each tissue; the names are the groups the stage compares, without the tissue.
    [Test]
    public void TheGroupOrderHoldsInEveryStratum()
    {
        var rows = Rows(DifferentialStage.Run(TwoTissues(), Out(), maxThreads: 2, groupOrder: ["old", "young"]));
        var h = rows[0].ToList();
        Assert.That(rows.Skip(1).Select(r => (r[h.IndexOf("stratum")], r[h.IndexOf("numerator")], r[h.IndexOf("denominator")])).Distinct().Order(),
            Is.EqualTo(new[] { ("organism part=kidney", "condition=old", "condition=young"), ("organism part=liver", "condition=old", "condition=young") }));
        Assert.That(DifferentialStage.OrderedContrasts(["c", "a", "b"], ["a", "b", "c"]).Select(c => (c.Numerator, c.Denominator)),
            Is.EqualTo(new[] { ("c", "a"), ("c", "b"), ("a", "b") }));
    }

    // A group the order does not name stops the stage with both lists; it is never compared in a guessed direction. From the
    // verb, the question's order and strata are those of the key it is given.
    [Test]
    public async Task AGroupTheOrderDoesNotNameStopsTheStage()
    {
        string q = TestSupport.WriteFile(TestSupport.TempDir(), "q.toml", TestSupport.MinimalQuestion
            + "\n[exceptions.PXD000003]\nreason = \"none\"\ndifferential = false\n"
            + "[group_orders.PXD000001]\nnumerator_first = [\"A\", \"B\"]\n[group_orders.PXD000002]\nnumerator_first = [\"A\", \"b\"]\n");
        string search = LabelFree(new[] { "A", "A", "B", "B" }, mbr: false);
        var (exit, data) = await Verb("differential", "--search", search, "--out", Out(), "--question", q, "--accession", "PXD000001", "--threads", "2");
        Assert.That((exit, data.GetProperty("analysed").GetBoolean(), data.GetProperty("group_order").GetString()), Is.EqualTo((0, true, "question")), data.ToString());
        (exit, data) = await Verb("differential", "--search", search, "--out", Out(), "--question", q, "--accession", "PXD000002");
        Assert.That((exit, data.GetProperty("analysed").GetBoolean()), Is.EqualTo((0, false)), data.ToString());
        var finding = data.GetProperty("findings")[0];
        Assert.That(finding.GetProperty("kind").GetString(), Is.EqualTo("group_order_refused"));
        Assert.That(finding.GetProperty("detail").GetString(), Does.Contain("does not name 'B'").And.Contain("the order names 'A', 'b'"));

        foreach (string[] bad in new[] { new[] { "--question", q }, ["--accession", "PXD000001"], ["--question", q, "--accession", "PXD000001", "--strata", "none"], ["--question", q, "--accession", "PXD000003"] })
            Assert.That((await Verb(["differential", "--search", search, "--out", Out(), .. bad])).Exit, Is.EqualTo(2), string.Join(' ', bad));
    }

    [Test]
    public void TheBatchStageTakesTheQuestionsOrderAndSaysWhenThereIsNone()
    {
        var (runner, dir) = Runner("", "[group_orders.PXD000001]\nnumerator_first = [\"A\", \"B\"]\n");
        foreach (string acc in new[] { "PXD000001", "PXD000002" })
        {
            CopyDirectory(LabelFree(new[] { "A", "A", "B", "B" }, mbr: false), Path.Combine(dir, "runs", acc, "04_search"));
            runner.Differential(acc);
        }
        JsonNode Order(string acc) => JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "runs", acc, "06_differential", "provenance.json")))!["group_order"]!;
        Assert.That((Order("PXD000001")["source"]!.GetValue<string>(), Order("PXD000002")["source"]!.GetValue<string>()), Is.EqualTo(("question", "alphabetical")));
        var log = File.ReadAllLines(Path.Combine(dir, "state", "batch.log")).Where(l => l.Contains("direction=alphabetical")).ToList();
        Assert.That(log, Has.Count.EqualTo(1));
        Assert.That(log[0], Does.Contain("PXD000002 DIFFERENTIAL"));
    }

    [Test]
    public void AGroupOrderIsReadStrictly()
    {
        string dir = TestSupport.TempDir();
        Question Load(string key, string body) => QuestionLoader.Load(TestSupport.WriteFile(dir, "q.toml", TestSupport.MinimalQuestion + $"\n[group_orders.{key}]\n{body}\n"));
        var q = Load("PXD011741-cortex", "numerator_first = [\"mutator, exercised\", \"wild type\"]");
        Assert.That(q.GroupOrderOf("PXD011741-cortex"), Is.EqualTo(new[] { "mutator, exercised", "wild type" }));
        Assert.That(q.GroupOrderOf("PXD011741"), Is.Null, "a split deposit's orders are its search keys'");
        foreach (var (key, body, says) in new[]
                 {
                     ("cortex", "numerator_first = [\"a\", \"b\"]", "not a PXD accession"), ("PXD1", "numerator_first = [\"a\"]", "two groups or more"),
                     ("PXD1", "numerator_first = [\"a\", \"a\"]", "twice"), ("PXD1", "numerator_first = [\"a\", \"b \"]", "ends with a space"),
                     ("PXD1", "order = [\"a\", \"b\"]", "group_orders.PXD1"),
                 })
            Assert.That(Assert.Throws<ConfigException>(() => Load(key == "PXD1" ? "PXD000001" : key, body))!.Message, Does.Contain(says.Replace("PXD1", "PXD000001")));
    }

    // validate checks an order against the groups the dataset's stage compared, where this machine has it.
    [Test]
    public async Task ValidateChecksAnOrderAgainstTheStagesGroups()
    {
        string dir = TestSupport.TempDir();
        async Task<(int Exit, JsonElement Data)> Validate(string order) => await Verb("validate", TestSupport.WriteFile(dir, "q.toml", TestSupport.MinimalQuestion
            + "\n[batch]\nrun_root = \"runs\"\nstate_dir = \"state\"\nqueue = \"queue.json\"\n"
            + $"[group_orders.PXD000001]\nnumerator_first = {order}\n[group_orders.PXD000002]\nnumerator_first = [\"x\", \"y\"]\n"), "--profiles", TestSupport.ProfilesDir);
        string stage = Path.Combine(dir, "runs", "PXD000001", "06_differential");
        DifferentialStage.Run(TwoTissues(), stage, maxThreads: 2);
        var (exit, data) = await Validate("[\"old\", \"young\"]");
        Assert.That(exit, Is.EqualTo(0), data.ToString());
        Assert.That((data.GetProperty("group_orders").GetProperty("orders").GetInt32(), data.GetProperty("group_orders").GetProperty("not_checked")[0].GetString()), Is.EqualTo((2, "PXD000002")));
        (exit, data) = await Validate("[\"old\", \"yuong\"]");
        Assert.That((exit, data.ToString().Contains("yuong") && data.ToString().Contains("its groups are")), Is.EqualTo((2, true)), data.ToString());

        // A stage written before group_order was recorded: its strata's conditions, or its design's without the unknown ones.
        void Record(string json) => File.WriteAllText(Path.Combine(stage, "provenance.json"), json);
        Record("""{"design":{"conditions":["old_liver","young_liver"]},"strata":{"conditions":["old","young"]}}""");
        Assert.That(DifferentialStage.GroupsOf(stage), Is.EqualTo(new[] { "old", "young" }));
        Record("""{"design":{"conditions":["A","B","not available"]},"strata":{"source":"default_list"}}""");
        Assert.That(DifferentialStage.GroupsOf(stage), Is.EqualTo(new[] { "A", "B" }));
        Record("""{"design":null}""");
        Assert.That(DifferentialStage.GroupsOf(stage), Is.Null);
    }

    private static (BatchRunner Runner, string Dir) Runner(string extraMachine, string extraQuestion = "")
    {
        string dir = TestSupport.TempDir();
        string q = TestSupport.MinimalQuestion + "\n[batch]\nrun_root = \"runs\"\nstate_dir = \"state\"\nqueue = \"queue.json\"\n" + extraQuestion;
        var question = QuestionLoader.Load(TestSupport.WriteFile(dir, "question.toml", q));
        var machine = Machine.Load(TestSupport.WriteFile(dir, "machine.toml",
            $"work_root = '{dir}'\nmin_free_gb = 0\nmax_threads = 2\n{extraMachine}[metamorpheus]\n\"1.1.11\" = 'C:/nowhere/CMD.exe'\n"));
        Directory.CreateDirectory(Path.Combine(dir, "state"));
        return (new BatchRunner(question, ProfileLoader.LoadDirectory(TestSupport.ProfilesDir), machine, new NoFiles(), new FakeSearch(), "2026-11-22"), dir);
    }

    private static void CopyDirectory(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (string f in Directory.EnumerateFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
        foreach (string d in Directory.EnumerateDirectories(from)) CopyDirectory(d, Path.Combine(to, Path.GetFileName(d)));
    }

    private sealed class NoFiles : IPrideFiles
    {
        public Task<List<PrideArchiveFile>> ListFilesAsync(string a, CancellationToken ct) => throw new InvalidOperationException("offline");
        public Task<List<string>> ListFtpNamesAsync(string a, CancellationToken ct) => throw new InvalidOperationException("offline");
        public Task<string> DownloadAsync(PrideArchiveFile f, string dir, CancellationToken ct) => throw new InvalidOperationException("offline");
    }
}
