using PXReprise.Bundle;
using PXReprise.Runner;
using Quantification.PtmQtl;

namespace PXReprise.Data.Tests;

/// <summary>ptmQtl's site rules that are not mzLib's (G99): S2c, S2d and S3b's sample types, and the operator lists
/// they read (<c>ptmQtl/design/DEFINITIONS.md</c>, 2026-10-19).</summary>
public class PtmQtlRulesTests
{
    // ---------------------------------------------------------------- full sequences

    [Test]
    public void AFullSequenceIsReadByBracketDepth()
    {
        var (bases, mods) = PtmQtlRules.Parse("[UniProt:N-acetylserine on S]SPEK[Common Biological:Acetylation on K]D[Metal:Cu[I] on D]K");
        Assert.Multiple(() =>
        {
            Assert.That(bases, Is.EqualTo("SPEKDK"));
            Assert.That(mods, Is.EqualTo(new[]
            {
                new PtmQtlRules.Placement("UniProt:N-acetylserine on S", 0, null),
                new PtmQtlRules.Placement("Common Biological:Acetylation on K", 4, 'K'),
                new PtmQtlRules.Placement("Metal:Cu[I] on D", 5, 'D'),
            }));
        });
    }

    // ---------------------------------------------------------------- S7 "Name" (D57)

    [TestCase("PEPTIDEK[Common Biological:Succinylation on K]", "PEPTIDEK[UniProt:N6-succinyllysine on K]", true)]   // one site, two names
    [TestCase("PEPTIDEK[Common Biological:Acetylation on K]", "PEPTIDEK[Common Biological:Acetylation on K]", true)]
    [TestCase("PEPTIDEK[Common Biological:Acetylation on K]", "PEPTIDEK[Common Biological:Methylation on K]", false)] // another modification
    [TestCase("PEK[Common Biological:Acetylation on K]TIDEK", "PEKTIDEK[Common Biological:Acetylation on K]", false)] // another position
    [TestCase("PEPTIDEK[Common Biological:Acetylation on K]", "PEPTIDEK[Nonsense:No such modification on K]", false)] // does not resolve
    public void SeveralNamesAreKeptOnlyWhenTheyAreOneSetOfModifications(string first, string other, bool kept)
    {
        var verdict = PtmQtlRules.SameModifications([first, other]);
        TestContext.Out.WriteLine($"{first} | {other}: {verdict ?? "left out"}");
        Assert.That(verdict is not null, Is.EqualTo(kept));
    }

    // ---------------------------------------------------------------- S3, S3b

    [TestCase(new[] { "none" }, null, "whole_proteome")]
    [TestCase(new[] { "phospho" }, null, "ptm_capture")]
    [TestCase(new[] { "immunoprecipitation" }, null, "protein_pulldown")]
    [TestCase(new[] { "chemical_probe" }, null, "protein_pulldown")]
    [TestCase(new[] { "other" }, null, "unknown")]
    [TestCase(new[] { "none", "phospho" }, null, "unknown")]
    [TestCase(null, null, "unknown")]
    [TestCase(new[] { "none" }, "ptm_capture", "ptm_capture")]
    [TestCase(new[] { "none" }, "held", "ptm_capture")]
    [TestCase(new[] { "none" }, "no_ptm_capture", "whole_proteome")]
    public void ARunsSampleTypeIsTheCaptureListsThenItsOwnLabels(string[]? labels, string? captureClass, string type) =>
        Assert.That(PtmQtlRules.RunType("PXD1:r1", labels, new PtmQtlDeposit(captureClass)), Is.EqualTo(type));

    [Test]
    public void ACaptureRunNamedByTheListIsAPtmCapture()
    {
        var deposit = new PtmQtlDeposit("capture_runs", new HashSet<string> { "PXD1:r2" });
        Assert.Multiple(() =>
        {
            Assert.That(PtmQtlRules.RunType("PXD1:r1", ["none"], deposit), Is.EqualTo(PtmQtlRules.WholeProteome));
            Assert.That(PtmQtlRules.RunType("PXD1:r2", ["none"], deposit), Is.EqualTo(PtmQtlRules.PtmCapture), "the list overrides a wrong label");
        });
    }

    // ---------------------------------------------------------------- S2c

    // S2c v3 (ptmQtl D59): mzLib's own list, as ptmQtl's results/g40_blocking_rule_v3/blocking_mods.tsv classifies these
    // names, plus five lysine acyl amides of theirs.
    [TestCase("Common Biological:Acetylation on K", PtmQtlRules.BlockingByMzLib)]
    [TestCase("UniProt:N6-acetyllysine on K", PtmQtlRules.BlockingByMzLib)]
    [TestCase("Trypsin Digested:GG (Ubiquitination Site) on K", PtmQtlRules.BlockingByMzLib)]
    [TestCase("Common Biological:Citrullination on R", PtmQtlRules.BlockingByMzLib)]
    [TestCase("UniProt:Citrulline on R", PtmQtlRules.BlockingByMzLib)]
    [TestCase("UniProt:N6-succinyllysine on K", PtmQtlRules.BlockingByMzLib)]
    [TestCase("Common Biological:Crotonylation on K", PtmQtlRules.BlockingByMzLib)]
    [TestCase("Common Biological:Hydroxybutyrylation on K", PtmQtlRules.BlockingByMzLib)]
    [TestCase("UniProt:N6-(2-hydroxyisobutyryl)lysine on K", PtmQtlRules.BlockingByMzLib)]
    [TestCase("UniProt:N6-propionyllysine on K", PtmQtlRules.BlockingByMzLib)]
    [TestCase("UniProt:N6-benzoyllysine on K", PtmQtlRules.BlockingByMzLib)]
    [TestCase("Common Artifact:Carbamyl on K", PtmQtlRules.BlockingByMzLib)]
    // ptmQtl's five acyl amides (S2c v3) are on mzLib's own list since #1513 (mzLib 1.0.597), which ptmQtl asked for as
    // CLEAVAGERULES-P3; so are three more (decanoyl, lactoyl, stearoyl). BlockingByPtmQtl no longer fires on any of them.
    [TestCase("UniProt:N6-isonicotinyllysine on K", PtmQtlRules.BlockingByMzLib)]
    [TestCase("UniProt:N6-methacryllysine on K", PtmQtlRules.BlockingByMzLib)]
    [TestCase("UniProt:N6-palmitoyl lysine on K", PtmQtlRules.BlockingByMzLib)]
    [TestCase("Common Biological:Methylation on K", null)]
    // On mzLib's list since #1647 (1.0.602). Mono- and dimethyl-lysine are not: trypsin can still cut there.
    [TestCase("UniProt:N6,N6,N6-trimethyllysine on K", PtmQtlRules.BlockingByMzLib)]
    [TestCase("Common Biological:Trimethylation on K", PtmQtlRules.BlockingByMzLib)]
    [TestCase("Common Biological:Dimethylation on K", null)]
    [TestCase("Common Biological:Phosphorylation on S", null)]
    [TestCase("PXReprise:NBF on C", null)]
    public void TheBlockingModificationsAreMzLibsListAndFiveAcylAmides(string name, string? source) =>
        Assert.That(PtmQtlRules.BlockingSource(name), Is.EqualTo(source));

    [Test]
    public void ABlockingModificationOnAPeptidesLastResidueLeavesItsSiteOut()
    {
        PeptidoformObservation O(string run, string full, int start) => new(run, full, "P1", start, start + 8, 1.0);
        var sites = PtmQtlRules.BlockedSites([
            O("r1", "PEPTIDEAK[Common Biological:Acetylation on K]", 10),     // last residue: K18 out
            O("r2", "PEPTIDEAK[Common Biological:Acetylation on K]", 10),     // the same, another run: once
            O("r1", "PEK[Common Biological:Acetylation on K]TIDEAR", 30),    // internal: K32 stays
            O("r1", "PEPTIDEAR[Common Biological:Citrullination on R]", 50), // R58 out
            O("r1", "PEPTIDEAK[Common Biological:Methylation on K]", 70),     // not blocking
            O("r1", "PEPTIDEAK[UniProt:N6-methacryllysine on K]", 90),        // K98 out: ptmQtl's addition, on mzLib's list since #1513
        ]);
        Assert.That(sites.Select(s => $"{s.Protein}:{s.Residue}{s.Position}:{s.Modification}"),
            Is.EqualTo(new[] { "P1:K18:Acetylation on K", "P1:R58:Citrullination on R", "P1:K98:N6-methacryllysine on K" }));
        Assert.That(sites.All(s => s.Rule == "S2c" && s.Reason.StartsWith("S2c:", StringComparison.Ordinal)));
        Assert.That(sites.Select(s => s.Reason.EndsWith("(mzLib's list)", StringComparison.Ordinal)), Is.EqualTo(new[] { true, true, true }));
    }

    [TestCase("Common Biological:Trimethylation on K", true)]
    [TestCase("UniProt:N6,N6,N6-trimethyllysine on K", true)]
    [TestCase("Common Biological:Methylation on K", false)]
    [TestCase("Common Biological:Dimethylation on K", false)]
    [TestCase("Common Biological:Acetylation on K", false)]
    [TestCase("", false)]
    public void TrimethylLysineIsNamedAsMzLibNamesIt(string name, bool trimethyl) =>
        Assert.That(PtmQtlRules.IsTrimethylLysine(name), Is.EqualTo(trimethyl));

    /// <summary>ptmQtl D97 (their 098): a search that respected blocking from 1.1.13 to 1.1.16 still leaves out a
    /// trimethyl-lysine at a cut, since its mzLib did not list it; from 1.1.17 the lift covers it, as it covers the rest.</summary>
    [Test]
    public void ALiftedSearchLeavesOutTrimethylLysineAtACutUntilMetaMorpheus1117()
    {
        PeptidoformObservation O(string full, int start) => new("r1", full, "P1", start, start + 8, 1.0);
        PeptidoformObservation[] observations =
        [
            O("PEPTIDEAK[Common Biological:Trimethylation on K]", 10),     // K18
            O("PEPTIDEAK[Common Biological:Acetylation on K]", 30),        // K38
            O("PEPTIDEAK[UniProt:N6,N6,N6-trimethyllysine on K]", 50),     // K58
        ];
        string[] Sites(PtmQtlRules.S2cGate gate) => PtmQtlRules.BlockedSites(observations, gate).Select(s => $"{s.Residue}{s.Position}").ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(Sites(new("trypsin", "Full", null, false, "KR")), Is.EqualTo(new[] { "K18", "K38", "K58" }), "not lifted: every one out");
            Assert.That(Sites(new("trypsin", "Full", null, true, "KR", TrimethylLysineLifted: false)), Is.EqualTo(new[] { "K18", "K58" }),
                "1.1.13 to 1.1.16: acetyl-K lifted, trimethyl-K still out under either name");
            Assert.That(Sites(new("trypsin", "Full", null, true, "KR", TrimethylLysineLifted: true)), Is.Empty, "1.1.17 on: all lifted");
        });
    }

    // ---------------------------------------------------------------- S2e

    [TestCase("PEPK[UNIMOD:34]TIDE", "PEPKTIDE", "3:UNIMOD:34")]
    [TestCase("[UNIMOD:5]-PEPK[UNIMOD:34]TIDE", "PEPKTIDE", "-1:UNIMOD:5 3:UNIMOD:34")]
    [TestCase("M[UNIMOD:5]EPR[UNIMOD:36][UNIMOD:21]K-[UNIMOD:2]", "MEPRK", "0:UNIMOD:5 3:UNIMOD:36 3:UNIMOD:21 5:UNIMOD:2")]
    [TestCase("PEPC[Metal:Cu[I]]K", "PEPCK", "3:Metal:Cu[I]")]
    public void AProFormaIsReadAsItsResiduesAndTheirModifications(string proforma, string sequence, string mods)
    {
        var (bases, found) = PtmQtlRules.ParseProforma(proforma);
        Assert.That(bases, Is.EqualTo(sequence));
        Assert.That(string.Join(" ", found.Select(m => $"{m.Index}:{m.Accession}")), Is.EqualTo(mods));
    }

    [Test]
    public void AMethylSiteWhosePsmsMostlyCarryACarbamylIsLeftOutUnderEachStoredName()
    {
        var methyl = PtmQtlRules.MethylSites([
            ("PEPK[UNIMOD:34]TIDE", "P1", 10, 3),             // K13: 3 PSMs, no carbamyl
            ("[UNIMOD:5]-PEPK[UNIMOD:34]TIDE", "P1", 10, 2),  // K13: 2 with a carbamyl on the N-terminus
            ("PEPK[UNIMOD:34]TIDEK[UNIMOD:5]", "P1", 10, 1),  // K13: 1 with a carbamyl on K
            ("M[UNIMOD:5]EPR[UNIMOD:36]K", "P1", 20, 1),      // R23: 1 of 1
            ("PEPK[UNIMOD:34]TIDE", "P2", 5, 1),              // K8: 0 of 1
        ]);
        Assert.That(methyl.Select(s => $"{s.Protein}:{s.Residue}{s.Position}:{s.Modification}:{s.WithCarbamyl}/{s.MethylPsms}"),
            Is.EqualTo(new[] { "P1:K13:UNIMOD:34:3/6", "P1:R23:UNIMOD:36:1/1", "P2:K8:UNIMOD:34:0/1" }));

        var excluded = PtmQtlRules.CarbamylSites(methyl, [
            ("P1", 13, 'K', "Methylation on K", "UNIMOD:34"),
            ("P1", 13, 'K', "N6-methyllysine on K", "UNIMOD:34"),
            ("P1", 13, 'K', "Dimethylation on K", "UNIMOD:36"),       // another methyl at the place: its own count
            ("P1", 23, 'R', "Dimethylation on R", "UNIMOD:36"),
            ("P2", 8, 'K', "Methylation on K", "UNIMOD:34"),
        ]);
        Assert.That(excluded.Select(s => $"{s.Protein}:{s.Residue}{s.Position}:{s.Modification}"),
            Is.EqualTo(new[] { "P1:K13:Methylation on K", "P1:K13:N6-methyllysine on K", "P1:R23:Dimethylation on R" }),
            "at least half: 3 of 6 is out");
        Assert.That(excluded[0].Rule, Is.EqualTo("S2e"));
        Assert.That(excluded[0].Reason, Is.EqualTo("S2e: methyl-K/R whose PSMs mostly also carry a carbamyl (50 % of 6): carbamidomethyl written as carbamyl + methyl"));
    }

    [Test]
    public void S2eLiftsOnlyForASearchOfferingCarbamidomethylOnMetLysAndTheNTerminus()
    {
        Assert.Multiple(() =>
        {
            Assert.That(PtmQtlRules.CarbamidomethylOffered([("UNIMOD:4", "C"), ("UNIMOD:5", "M"), ("UNIMOD:5", "X")]), Is.False);
            Assert.That(PtmQtlRules.CarbamidomethylOffered([("UNIMOD:4", "C"), ("UNIMOD:4", "M"), ("UNIMOD:4", "K")]), Is.False);
            Assert.That(PtmQtlRules.CarbamidomethylOffered([("UNIMOD:4", "C"), ("UNIMOD:4", "M"), ("UNIMOD:4", "K"), ("UNIMOD:4", "X")]), Is.True);
        });
    }

    // ---------------------------------------------------------------- S2d

    [Test]
    public void AnNemDepositLosesEverySiteACysPeptideCovers()
    {
        var sites = PtmQtlRules.CoveredSites([("P1", 10, 20), ("P2", 5, 9)],
            [("P1", 9, 'K'), ("P1", 10, 'K'), ("P1", 20, 'S'), ("P1", 21, 'K'), ("P2", 7, 'C'), ("P3", 12, 'K')]);
        Assert.That(sites.Select(s => $"{s.Protein}:{s.Position}"), Is.EqualTo(new[] { "P1:10", "P1:20", "P2:7" }));
        Assert.That(sites.All(s => s.Modification is null && s.Rule == "S2d (a)"), "every modification at a covered place");
    }

    [Test]
    public void ACysteinePoorDepositLosesItsResidueCysteineSitesOnly()
    {
        var sites = PtmQtlRules.CysteineSites([("P1", 4, 'C', "residue"), ("P1", 4, 'C', "residue"), ("P1", 1, 'C', "protein_n_term"), ("P1", 9, 'K', "residue")],
            PtmQtlRules.CysteinePoorReason("MMTS"));
        Assert.That(sites.Select(s => $"{s.Protein}:{s.Position}"), Is.EqualTo(new[] { "P1:4" }));
        Assert.That(sites[0].Reason, Is.EqualTo("S2d (a): cysteine-poor deposit (MMTS), cysteine site"));
    }

    [TestCase(68.026215, "NEM")]                          // UNIMOD:1363 crotonyl, NEM's leftover
    [TestCase(86.036779, "NEM, ring opened by water")]    // hydroxybutyryl
    [TestCase(14.015650, "acrylamide (propionamide)")]    // methyl
    [TestCase(0.984016, "carboxymethyl")]                 // deamidation, citrullination's mass
    [TestCase(42.010565, null)]                           // acetyl matches no label
    [TestCase(68.02815, "NEM")]                           // 0.00194 off: within 0.002
    [TestCase(68.0283, null)]                             // 0.00209 off: not
    public void AModificationMatchesALabelLessCarbamidomethyl(double mass, string? label) =>
        Assert.That(PtmQtlRules.LabelOf(mass), Is.EqualTo(label));

    [Test]
    public void TheScreenFlagsAModificationOverRepresentedOnCysPeptides()
    {
        const string crot = "[Common Biological:Crotonylation on K]";
        var rows = new List<(string, string)>();
        // 12 crotonyl peptidoforms, 6 with a C over 6 sequences: 50 %. Baseline: 100 unmodified, 10 with a C: 10 %.
        for (var i = 0; i < 6; i++) rows.Add(($"PEC{(char)('A' + i)}K", $"PEC{(char)('A' + i)}K{crot}"));
        for (var i = 0; i < 6; i++) rows.Add(($"PEA{(char)('D' + i)}K", $"PEA{(char)('D' + i)}K{crot}"));
        for (var i = 0; i < 100; i++) rows.Add((i < 10 ? $"C{i}" : $"A{i}", i < 10 ? $"C{i}" : $"A{i}"));
        // Methylation: 10 peptidoforms, all with a C but over 4 sequences only: not flagged.
        for (var i = 0; i < 10; i++) rows.Add(($"PCM{i % 4}K", $"PCM{i % 4}K[Common Biological:Methylation on K]"));
        var screened = PtmQtlRules.Screen(rows).ToDictionary(s => s.Name);
        var c = screened["Common Biological:Crotonylation on K"];
        Assert.Multiple(() =>
        {
            Assert.That((c.Peptidoforms, c.WithC, c.SequencesWithC, c.Share, c.BaselineShare, c.Flag), Is.EqualTo((12L, 6L, 6L, 0.5, 0.1, true)));
            Assert.That(screened["Common Biological:Methylation on K"].Flag, Is.False, "fewer than 5 Cys-containing sequences");
        });
    }

    [Test]
    public void AFlaggedMatchedModificationLeavesTheSitesCysPeptidesCarryItOn()
    {
        const string name = "Common Biological:Crotonylation on K";
        var sites = PtmQtlRules.CarriedSites([
            ("P1", 10, $"PEPCK[{name}]AR"),       // K14
            ("P2", 10, $"PEPCK[{name}]AR"),       // a shared PSM: its one start for each accession
            ("P3", 10, $"PEPCK[{name}]AR"),       // P3 K14 is no stored site of that modification
            ("P1", 30, $"PEPCK[Common Biological:Methylation on K]AR"),
        ], name, "NEM", new HashSet<(string, int, string)>
        {
            ("P1", 14, "Crotonylation on K"), ("P2", 14, "Crotonylation on K"), ("P3", 14, "Methylation on K"), ("P1", 34, "Methylation on K"),
        });
        Assert.That(sites.Select(s => $"{s.Protein}:{s.Position}:{s.Modification}"), Is.EqualTo(new[] { "P1:14:Crotonylation on K", "P2:14:Crotonylation on K" }));
        Assert.That(sites[0].Reason, Is.EqualTo("S2d (b): Crotonylation on K = NEM - carbamidomethyl, carried by a Cys-containing peptidoform"));
    }

    // ---------------------------------------------------------------- the operator's lists

    private static string Write(string dir, string name, string text)
    {
        var path = Path.Combine(dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    [Test]
    public void TheListsDescribeEachDeposit()
    {
        var dir = Directory.CreateTempSubdirectory("datarepo-ptmqtl-lists-").FullName;
        try
        {
            var inputs = new Dictionary<string, string>
            {
                ["enrichment"] = Write(dir, "deposits.tsv", "dataset\tclass\tenriched_ptm\nPXD1\tptm_capture\tphospho\nPXD2\tcapture_runs\tacetyl\nPXD3\tno_ptm_capture\t\n"),
                ["capture_runs"] = Write(dir, "capture_runs.tsv", "dataset\trun_id\tlabel\nPXD2\tPXD2:r1\tacetyl\n"),
                ["cysteine"] = Write(dir, "cysteine.tsv", "dataset\tclass\treason\nPXD3\tnem\t\nPXD4\tcysteine_poor\tMMTS\n"),
            };
            var deposits = PtmQtlEngine.Deposits(inputs);
            Assert.Multiple(() =>
            {
                Assert.That(deposits["PXD1"].Enriched);
                Assert.That(deposits["PXD2"].CaptureRuns, Is.EquivalentTo(new[] { "PXD2:r1" }));
                Assert.That((deposits["PXD3"].CaptureClass, deposits["PXD3"].CysteineClass, deposits["PXD3"].CysteineReason), Is.EqualTo(("no_ptm_capture", "nem", (string?)null)));
                Assert.That((deposits["PXD4"].CaptureClass, deposits["PXD4"].CysteineClass, deposits["PXD4"].CysteineReason), Is.EqualTo(((string?)null, "cysteine_poor", "MMTS")));
                Assert.That(PtmQtlEngine.DepositOf(deposits, "PXD4-g2").CysteineClass, Is.EqualTo("cysteine_poor"), "a split search is its deposit's");
                Assert.That(PtmQtlEngine.DepositOf(deposits, "PXD9").CaptureClass, Is.Null);
            });

            var oldList = new Dictionary<string, string>(inputs) { ["enrichment"] = Write(dir, "v3.tsv", "dataset\tenriched_ptm\nPXD1\tphospho\n") };
            oldList.Remove("capture_runs");
            Assert.That(PtmQtlEngine.Deposits(oldList)["PXD1"].Enriched, "a list without classes names captures (v1-v3)");

            var unnamed = new Dictionary<string, string>(inputs);
            unnamed.Remove("capture_runs");
            Assert.That(() => PtmQtlEngine.Deposits(unnamed), Throws.TypeOf<RunnerException>().With.Message.Contains("names none of their runs"));
            var badClass = new Dictionary<string, string>(inputs) { ["cysteine"] = Write(dir, "bad.tsv", "dataset\tclass\nPXD3\tiodoacetamide\n") };
            Assert.That(() => PtmQtlEngine.Deposits(badClass), Throws.TypeOf<RunnerException>().With.Message.Contains("not nem or cysteine_poor"));
        }
        finally { Directory.Delete(dir, true); }
    }

    // ---------------------------------------------------------------- S9: doubtful modifications

    [TestCase("Common Biological:Citrullination on R", null, null, 0.14)]
    [TestCase("UniProt:Citrulline on R", null, null, null, TestName = "{m}(UniProt's own site)")]
    [TestCase("Common Biological:Hydroxylation on K", null, null, 0.48)]
    [TestCase("Common Biological:Phosphorylation on S", null, null, null)]
    [TestCase("Common Biological:Acetylation on K", null, null, null)]
    [TestCase("Common Biological:Trimethylation on K", null, "Eef1a1", 0.41)]
    [TestCase("Common Biological:Trimethylation on K", null, "H3c1", null)]
    [TestCase("Common Biological:Trimethylation on K", null, null, 0.41, TestName = "{m}(trimethyl-K, no gene)")]
    [TestCase("Common Biological:Hydroxylation on P", "PAGPKGAPGAKGPAG", "Vim", null, TestName = "{m}(before a repeat's glycine, any protein)")]
    [TestCase("Common Biological:Hydroxylation on P", "AGPSKGEPAAKGPAG", "Col1a1", 0.50, TestName = "{m}(a collagen gene, not before the glycine)")]
    [TestCase("Common Biological:Hydroxylation on P", null, "Col1a1", 0.50, TestName = "{m}(hydroxy-P, no window)")]
    public void ADoubtfulModificationHasTheShareThatCanBeRight(string modification, string? window, string? gene, double? share) =>
        Assert.That(PtmQtlRules.MaxShareRight(modification, window, gene), Is.EqualTo(share));

    /// <summary>The glycine after the site is the first, the middle or the last of three in G-x-x-G-x-x-G, never one of two.</summary>
    [TestCase("AAAAAAAPGAAGAAG", true)]
    [TestCase("AAAAAGAPGAAGAAA", true)]
    [TestCase("AAGAAGAPGAAAAAA", true)]
    [TestCase("AAAAAGAPGAAAAAG", false)]
    [TestCase("AAGAAGAPAAAGAAG", false)]
    [TestCase("APGAAGAAG", false)]
    [TestCase(null, false)]
    public void ACollagenRepeatIsReadFromTheSequence(string? window, bool before) =>
        Assert.That(PtmQtlRules.BeforeCollagenGlycine(window), Is.EqualTo(before));

    [TestCase("H3C1", true)]
    [TestCase("H3f3a", true)]
    [TestCase("H3-3B", true)]
    [TestCase("Hist1h4a", true)]
    [TestCase("H1-0", true)]
    [TestCase("H1f0", true)]
    [TestCase("H2AZ1", true)]
    [TestCase("H2bc4", true)]
    [TestCase("H4C1", true)]
    [TestCase("MACROH2A1", true)]
    [TestCase("H2-K1", false)]
    [TestCase("H2-Ab1", false)]
    [TestCase("H6PD", false)]
    [TestCase("HDAC1", false)]
    [TestCase(null, false)]
    public void AHistoneIsReadFromItsGeneName(string? gene, bool histone) => Assert.That(PtmQtlRules.IsHistone(gene), Is.EqualTo(histone));

    // ---------------------------------------------------------------- S1: peptides several proteins share

    /// <summary>D101: a shared peptide is placed by the windows of each protein's sites. One that disagrees with a window, covers no
    /// site, or fits at two starts gives nothing there; a peptide from residue 2 says whether the initiator Met was removed.</summary>
    [TestCase("PEPTSK", "P1", 11)]                                           // the site is S15
    [TestCase("PEPTS[Common Biological:Phosphorylation on S]K", "P1", 11)]
    [TestCase("SKAAAAAAAR", "P1", 15)]                                       // from the site itself, past the window's end
    [TestCase("AAAPEPTS", "P1", 8)]                                          // to the site itself
    [TestCase("PEPTTK", "P1", null)]                                         // another sequence there
    [TestCase("PEPTSK", "P9", null)]                                         // no site of that protein is stored
    [TestCase("GAGAGAG", "P2", null)]                                        // a repeat, at more than one start
    [TestCase("[UniProt:N-acetylalanine on A]AGVKR", "P3", 2)]
    public void ASharedPeptideIsPlacedByTheWindowsOfTheSitesItCovers(string sequence, string protein, int? start)
    {
        var windows = new Dictionary<(string, int), string?>
        {
            [("P1", 15)] = "AAAPEPTSKAAAAAA", [("P1", 40)] = null, [("P2", 20)] = "GAGAGAGAGAGAGAG", [("P3", 2)] = "______MAGVKRLLL",
        };
        var placed = PtmQtlRules.LocateShared([("r", sequence, protein)], windows, new HashSet<(string, int)> { ("P3", 2) });
        Assert.That(placed.Select(o => (int?)o.StartResidue), Is.EqualTo(start is null ? Array.Empty<int?>() : new[] { start }));
        if (placed.Count == 0) return;
        Assert.Multiple(() =>
        {
            Assert.That((placed[0].Run, placed[0].FullSequence, placed[0].ProteinAccession), Is.EqualTo(("r", sequence, protein)));
            Assert.That(double.IsNaN(placed[0].Intensity), "counted, never measured");
            Assert.That(placed[0].PreviousResidue, Is.EqualTo(start == 2 ? 'M' : null));
        });
    }
}
