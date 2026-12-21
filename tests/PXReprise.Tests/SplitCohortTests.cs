using System.Text.Json.Nodes;
using PXReprise.Batch;
using PXReprise.Config;

namespace PXReprise.Tests;

/// <summary>
/// A split by `cohort` (aging PXR-A240, PXR-A241): one deposit that holds separate experiments on different animals.
/// PXD035171 is an ovariectomy study (17855: eight mice at 14 months, Ovx or Sham) and a young-against-old study (18219:
/// six mice, 4 or 24 months), the same species, tissue and acquisition method, by the depositor's answer. Searched whole, its
/// four groups would be compared across the two studies. No other reason is true of it, and the reason is written to the
/// manifest as datarepo's split_reason. The file names are the deposit's own.
/// </summary>
public class SplitCohortTests
{
    private static readonly IReadOnlyDictionary<string, Profile> Profiles = ProfileLoader.LoadDirectory(TestSupport.ProfilesDir);

    private static readonly string[] Pxd035171Files =
    [
        "17855_LFQ_M01.raw", "17855_LFQ_M02.raw", "17855_LFQ_M03.raw", "17855_LFQ_M04.raw", "17855_LFQ_M06.raw",
        "17855_LFQ_M07.raw", "17855_LFQ_M09.raw", "17855_LFQ_M10.raw", "18219_DDAwInclusion_Y03.raw", "18219_DDAwInclusion_Y09.raw",
        "18219_DDAwInclusion_Y11.raw", "18219_HCDOT_DDAwInclusion_M02.raw", "18219_HCDOT_DDAwInclusion_M06.raw",
        "18219_HCDOT_DDAwInclusion_M08.raw",
    ];

    private const string CohortSplit =
        "[splits.PXD035171]\nreason = \"an ovariectomy study and a young-against-old study on different mice, never compared with each other\"\n"
        + "by = \"cohort\"\n"
        + "[splits.PXD035171.ovx]\ninclude_files = '^17855_'\n"
        + "[splits.PXD035171.age]\ninclude_files = '^18219_'\n";

    private static Question Load(string body) => QuestionLoader.Load(TestSupport.WriteFile(TestSupport.TempDir(), "question.toml",
        TestSupport.MinimalQuestion.Replace("organisms = [\"Homo sapiens (human)\"]", "organisms = [\"Homo sapiens (human)\", \"Mus musculus (mouse)\"]")
        + "\n[batch]\nrun_root = \"runs\"\nstate_dir = \"state\"\nqueue = \"queue.json\"\n" + body));

    [Test]
    public void ADepositSplitsByCohortAndEachRawFileIsInOneGroup()
    {
        // datarepo's own list is checked in PXReprise.Data.Tests (SplitDepositTests: every reason on it loads).
        Assert.That(SplitGroup.Reasons, Does.Contain("cohort"));
        var q = Load(CohortSplit);
        QuestionLoader.CheckAgainstProfiles(q, Profiles);
        var keys = q.SplitKeysOf("PXD035171")!;
        Assert.That(keys, Is.EqualTo(new[] { "PXD035171-ovx", "PXD035171-age" }));
        Assert.Multiple(() =>
        {
            Assert.That(keys.Select(k => Pxd035171Files.Count(q.ExceptionFor(k)!.Keeps)), Is.EqualTo(new[] { 8, 6 }));
            Assert.That(Pxd035171Files.Where(f => keys.Count(k => q.ExceptionFor(k)!.Keeps(f)) != 1), Is.Empty, "each file in exactly one group");
            Assert.That(keys.Select(k => (q.ExceptionFor(k)!.Split!.By, q.ExceptionFor(k)!.Species)),
                Has.All.EqualTo(("cohort", (string?)null)), "a split by cohort names no species");
        });
    }

    [Test]
    public void ACohortSplitsReasonIsWrittenToTheManifest()
    {
        var q = Load(CohortSplit);
        string dir = TestSupport.TempDir();
        string manifest = TestSupport.WriteFile(dir, "manifest.yaml", "manifest_version: 1\ndatasets:\n");
        foreach (string g in new[] { "ovx", "age" })
        {
            string key = $"PXD035171-{g}", run = Path.Combine(dir, "runs", key);
            Directory.CreateDirectory(Path.Combine(run, "02b_qc"));
            Directory.CreateDirectory(Path.Combine(run, "04_search"));
            File.WriteAllText(Path.Combine(run, "02b_qc", "qc_report.json"),
                new JsonObject { [$"{g}_1.raw"] = new JsonObject { ["pass"] = true, ["fail_reasons"] = new JsonArray() } }.ToJsonString());
            File.WriteAllText(Path.Combine(run, "04_search", "provenance.json"), """{"tools":{"MetaMorpheus":{"release":"1.1.16"}}}""");
            ManifestEntry.Append(manifest, new QueueEntry(key, "t", "mouse"), Profiles["label-free-dda@17"], run, new JsonObject(), dir,
                q.ExceptionFor(key)!.Split);
        }
        string text = ManifestEntry.ReadLf(manifest);
        string Entry(string key) { var (s, e) = ManifestEntry.Block(text, key); return text[s..e]; }
        Assert.Multiple(() =>
        {
            Assert.That(Entry("PXD035171-ovx"), Does.Contain("    split_reason: cohort\n").And.Contain("SPLIT (cohort): one of 2 searches of PXD035171"));
            Assert.That(Entry("PXD035171-age"), Does.Contain("    split_reason: cohort\n").And.Contain("SPLIT (cohort): one of 2 searches of PXD035171"));
        });
    }
}
