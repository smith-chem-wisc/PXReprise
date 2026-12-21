using System.Text.Json.Nodes;
using PXReprise.Batch;
using PXReprise.Config;
using PXReprise.Ingest;

namespace PXReprise.Seam.Tests;

/// <summary>
/// G211 (2026-12-17): a split set searched again, as `batch research` searches it. The engine writes the new search's entry in
/// place of the old one and keeps every key the old one held that the engine does not write itself, since those are the owner's.
/// <c>split_reason</c> was not on the engine's list, so the old line stayed beside the new one, and datarepo refused the whole
/// manifest ("Duplicate key"): every later ingest and publish stopped, not only this deposit's. Reproduced on a copy of aging's
/// manifest with the engine of 1.1.0 (ee781ab) before any split set had been searched again. Read here with datarepo's own reader.
/// </summary>
public class SplitResearchTests
{
    private static string RepoRoot { get; } = FindRoot();

    private static readonly SplitGroup Ovx = new("PXD035171", "ovx", "cohort",
        "an ovariectomy study and a young-against-old study on different mice, never compared with each other",
        ["PXD035171-ovx", "PXD035171-age"]);

    [Test]
    public void ASplitSetSearchedAgainKeepsOneSplitReasonAndTheManifestStillLoads()
    {
        var profile = ProfileLoader.LoadDirectory(Path.Combine(RepoRoot, "profiles"))["label-free-dda@17"];
        string dir = Path.Combine(Path.GetTempPath(), "pxr-seam-split-" + Guid.NewGuid().ToString("N"));
        string run = Path.Combine(dir, "runs", Ovx.Keys[0]);
        Directory.CreateDirectory(Path.Combine(run, "02b_qc"));
        Directory.CreateDirectory(Path.Combine(run, "04_search"));
        File.WriteAllText(Path.Combine(run, "02b_qc", "qc_report.json"),
            new JsonObject { ["17855_LFQ_M01.raw"] = new JsonObject { ["pass"] = true, ["fail_reasons"] = new JsonArray() } }.ToJsonString());
        string manifest = Path.Combine(dir, "manifest.yaml");
        File.WriteAllText(manifest, $"manifest_version: 1\ninstance: seam\nwork_root: {dir.Replace('\\', '/')}\nstore: {dir.Replace('\\', '/')}/store\ndatasets:\n");
        var e = new QueueEntry(Ovx.Keys[0], "Ovariectomy and age", "mouse");
        void SearchedUnder(string release) => File.WriteAllText(Path.Combine(run, "04_search", "provenance.json"),
            "{\"tools\":{\"MetaMorpheus\":{\"release\":\"" + release + "\"}}}");

        SearchedUnder("1.1.16");
        Assert.That(ManifestEntry.Append(manifest, e, profile, run, new JsonObject(), dir, Ovx), Is.EqualTo(ManifestWrite.Appended));
        // The owner adds a key of its own between the two searches, as aging does (excluded_runs, operator_sdrf).
        File.WriteAllText(manifest, ManifestEntry.ReadLf(manifest).Replace("    split_reason: cohort\n", "    split_reason: cohort\n    operator_sdrf: designs/PXD035171-ovx.sdrf.tsv\n"));
        SearchedUnder("1.1.17");
        Assert.That(ManifestEntry.Append(manifest, e, profile, run, new JsonObject(), dir, Ovx), Is.EqualTo(ManifestWrite.Replaced),
            "a search under another MetaMorpheus release replaces the entry");

        string text = ManifestEntry.ReadLf(manifest);
        var (start, end) = ManifestEntry.Block(text, Ovx.Keys[0]);
        string entry = text[start..end];
        Assert.Multiple(() =>
        {
            Assert.That(entry.Split("split_reason:").Length - 1, Is.EqualTo(1), "one split_reason, the new search's");
            Assert.That(entry, Does.Contain("    split_reason: cohort\n").And.Contain("metamorpheus: \"1.1.17\""));
            Assert.That(entry, Does.Contain("    operator_sdrf: designs/PXD035171-ovx.sdrf.tsv\n"), "the owner's key is kept");
        });
        var loaded = Manifest.Load(manifest);
        Assert.That(loaded.Datasets[Ovx.Keys[0]].SplitReason, Is.EqualTo("cohort"), "datarepo reads the manifest");
        Directory.Delete(dir, recursive: true);
    }

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "PXReprise.slnx"))) return dir.FullName;
        throw new InvalidOperationException("no PXReprise.slnx above " + TestContext.CurrentContext.TestDirectory);
    }
}
