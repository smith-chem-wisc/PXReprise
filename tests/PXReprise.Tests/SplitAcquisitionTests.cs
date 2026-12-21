using System.Text.Json.Nodes;
using PXReprise.Batch;
using PXReprise.Config;

namespace PXReprise.Tests;

/// <summary>
/// A split by `acquisition`, and a group's own `by` (aging G162, for two MassIVE deposits). PXD052072 acquired each TMT
/// fraction twice, with SPS-MS3 and with MS2 reporter scans, which are never quantified together. PXD070000 holds a DDA
/// regional map, split by region (tissue), and a DIA cohort (acquisition). The fixture is aging's pending question blocks,
/// byte for byte, and the deposits' raw file names as MassIVE lists them.
/// </summary>
public class SplitAcquisitionTests
{
    private static readonly IReadOnlyDictionary<string, Profile> Profiles = ProfileLoader.LoadDirectory(TestSupport.ProfilesDir);

    private static string Fixture(string name) => Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "splits", name);

    private const string AgingBlocks = "2026-11-29_massive-splits_PXD052072_PXD070000.toml";

    /// <summary>aging's blocks, LF line ends whatever the checkout's.</summary>
    private static string Blocks() => File.ReadAllText(Fixture(AgingBlocks)).ReplaceLineEndings("\n");

    private static string QuestionText(string body) =>
        TestSupport.MinimalQuestion.Replace("organisms = [\"Homo sapiens (human)\"]", "organisms = [\"Homo sapiens (human)\", \"Mus musculus (mouse)\"]")
        + "\n[batch]\nrun_root = \"runs\"\nstate_dir = \"state\"\nqueue = \"queue.json\"\n" + body;

    private static Question Load(string body) => QuestionLoader.Load(TestSupport.WriteFile(TestSupport.TempDir(), "question.toml", QuestionText(body)));

    [Test]
    public void AcquisitionIsASplitKind()
    {
        Assert.That(SplitGroup.Reasons, Does.Contain("acquisition"));
        var q = Load("[splits.PXD052072]\nreason = \"MS3 and MS2 reporter scans\"\nby = \"acquisition\"\n"
            + "[splits.PXD052072.ms3]\ninclude_files = \"_MS3_\"\n[splits.PXD052072.ms2]\ninclude_files = \"_MS2_\"\n");
        Assert.That(q.SplitKeysOf("PXD052072")!.Select(k => q.ExceptionFor(k)!.Split!.By), Is.EqualTo(new[] { "acquisition", "acquisition" }));
    }

    // aging's blocks as they will write them: every group takes the files the SDRF gives it, and no file is in two groups.
    [Test]
    public void AgingsPendingBlocksLoadAndEachGroupTakesItsOwnFiles()
    {
        var q = Load(Blocks());
        QuestionLoader.CheckAgainstProfiles(q, Profiles);

        var regional = q.SplitKeysOf("PXD070000")!;
        Assert.That(regional, Is.EqualTo(new[] { "PXD070000-midbrain", "PXD070000-striatum", "PXD070000-dia" }));
        Assert.That(regional.Select(k => q.ExceptionFor(k)!.Split!.By), Is.EqualTo(new[] { "tissue", "tissue", "acquisition" }),
            "the dia group gives its own by; the others take the deposit's");
        var files = File.ReadAllLines(Fixture("PXD070000.raw-files.txt")).Where(l => l.Length > 0).ToList();
        Assert.That(files, Has.Count.EqualTo(137));
        var taken = regional.ToDictionary(k => k, k => files.Where(q.ExceptionFor(k)!.Keeps).ToList());
        var none = files.Where(f => regional.All(k => !q.ExceptionFor(k)!.Keeps(f))).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(regional.Select(k => taken[k].Count), Is.EqualTo(new[] { 39, 39, 54 }));
            Assert.That(files.Where(f => regional.Count(k => q.ExceptionFor(k)!.Keeps(f)) > 1), Is.Empty, "no file in two groups");
            Assert.That(none, Has.Count.EqualTo(5), "the five superseded runs of 2022-12-19");
            Assert.That(none, Has.All.StartsWith("2022-12-19-"));
        });

        var reporter = q.SplitKeysOf("PXD052072")!;
        Assert.That(reporter, Is.EqualTo(new[] { "PXD052072-ms3", "PXD052072-ms2" }));
        var tmt = File.ReadAllLines(Fixture("PXD052072.raw-files.txt")).Where(l => l.Length > 0).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(tmt, Has.Count.EqualTo(32));
            Assert.That(reporter.Select(k => tmt.Count(q.ExceptionFor(k)!.Keeps)), Is.EqualTo(new[] { 16, 16 }));
            Assert.That(tmt.Where(f => reporter.Count(k => q.ExceptionFor(k)!.Keeps(f)) != 1), Is.Empty, "each file in exactly one group");
            Assert.That(reporter.Select(k => q.ExceptionFor(k)!.Split!.By), Has.All.EqualTo("acquisition"));
        });
    }

    // The manifest's split_reason is the group's own: one deposit's entries can give two.
    [Test]
    public void AGroupsOwnByIsItsSplitReasonInTheManifest()
    {
        var q = Load(Blocks());
        string dir = TestSupport.TempDir();
        string manifest = TestSupport.WriteFile(dir, "manifest.yaml", "manifest_version: 1\ndatasets:\n");
        foreach (string g in new[] { "midbrain", "dia" })
        {
            string key = $"PXD070000-{g}", run = Path.Combine(dir, "runs", key);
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
            Assert.That(Entry("PXD070000-midbrain"), Does.Contain("    split_reason: tissue\n").And.Contain("SPLIT (tissue): one of 3 searches of PXD070000"));
            Assert.That(Entry("PXD070000-dia"), Does.Contain("    split_reason: acquisition\n").And.Contain("SPLIT (acquisition): one of 3 searches of PXD070000"));
        });
    }

    [Test]
    public void AGroupsOwnByMustBeAKindAndTheSpeciesRulesFollowIt()
    {
        string blocks = Blocks();
        string Refused(string body) => Assert.Throws<ConfigException>(() => Load(body))!.Message;
        Assert.That(Refused(blocks.Replace("[splits.PXD070000.dia]\nby = \"acquisition\"", "[splits.PXD070000.dia]\nby = \"region\"")),
            Does.Contain("splits.PXD070000.dia.by must be one of species, enrichment, label, chemistry, tissue, plex, acquisition, cohort (got 'region')"));
        // A group split off by species names its species, whatever the deposit's by; the other groups need none.
        Assert.That(Refused(blocks.Replace("[splits.PXD070000.dia]\nby = \"acquisition\"", "[splits.PXD070000.dia]\nby = \"species\"")),
            Does.Contain("splits.PXD070000.dia: a split by species names each group's species"));
        var q = Load(blocks.Replace("[splits.PXD070000.dia]\nby = \"acquisition\"", "[splits.PXD070000.dia]\nby = \"species\"\nspecies = \"human\""));
        Assert.That((q.ExceptionFor("PXD070000-dia")!.Split!.By, q.ExceptionFor("PXD070000-dia")!.Species, q.ExceptionFor("PXD070000-midbrain")!.Species),
            Is.EqualTo(("species", (string?)"human", (string?)null)));
    }
}
