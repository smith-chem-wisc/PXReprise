using Chemistry;
using PXReprise.Search;
using LibraryReader = Readers.SpectralLibrary.SpectralLibrary;

namespace PXReprise.Tests;

/// <summary>
/// Decision 0092: the library a search of low-resolution MS2 adds is built by PXReprise from its PSM table, by
/// MetaMorpheus 1.1.15's own update rule, because MetaMorpheus cannot write or update one there. The table is a real
/// MetaMorpheus search task's (the datarepo seam's fixture): 58 target PSMs at q <= 0.01, 48 precursors.
/// </summary>
public class LibraryFromPsmsTests
{
    internal static string RepoRoot()
    {
        for (var d = new DirectoryInfo(TestContext.CurrentContext.TestDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "PXReprise.slnx"))) return d.FullName;
        throw new InvalidOperationException("repository root not found above the test directory");
    }

    /// <summary>A real MetaMorpheus search task's folder (tests/datarepo-instance, the seam fixture).</summary>
    internal static string Task => Path.Combine(RepoRoot(), "tests", "datarepo-instance", "work_root", "run_test",
        "PXD999999", "04_search", "mm", "Task3SearchTask");
    private static string Psms => Path.Combine(Task, "AllPSMs.psmtsv");

    /// <summary>The best passing PSM's matched fragments, as mzLib parses them.</summary>
    private static int Fragments(string sequence, int z) =>
        LibraryFromPsms.BestPerPrecursor(Psms, "QValue", 0.01, out _)[(sequence, z)].MatchedIons.Count;

    /// <summary>A library spectrum with <paramref name="fragments"/> b/y ions, as MetaMorpheus writes one.</summary>
    private static string Entry(string sequence, int z, int fragments) =>
        $"Name: {sequence}/{z}\nMW: 1000\nComment: Parent=1000 RT=10\nNum peaks: {fragments}\n" +
        string.Concat(Enumerable.Range(1, fragments).Select(i => $"{100 + i}.0\t{(i == 1 ? 1 : 0.5)}\t\"{(i % 2 == 0 ? "b" : "y")}{(i + 1) / 2}^1/0ppm\"\n"));

    [Test]
    public void AChainsFirstVersionHoldsEachPrecursorsBestPsmAsMetaMorpheusWritesIt()
    {
        string out1 = Path.Combine(TestSupport.TempDir(), "SpectralLibrary_x.msp");
        var r = LibraryFromPsms.Write(Psms, LibraryFromPsms.FilterColumnNamed("q-value"), null, out1);
        Assert.That((r.PsmsPassing, r.Precursors, r.ParentKept, r.Replaced, r.Added, r.Spectra), Is.EqualTo((58, 48, 0, 0, 48, 48)));

        using var lib = new LibraryReader(out1);
        var all = lib.GetAllLibrarySpectra().ToList();
        Assert.That(all, Has.Count.EqualTo(48));
        Assert.That(lib.TryGetSpectrum("VGATAAVYSAAILEYLTAEVLELAGNASK", 3, out var s), Is.True);
        Assert.Multiple(() =>
        {
            // MetaMorpheus's own: the theoretical precursor m/z (SpectralMatch.ToLibrarySpectrum), not the measured one ...
            Assert.That(s!.PrecursorMz, Is.EqualTo(2894.52770.ToMz(3)).Within(1e-6));
            int n = Fragments("VGATAAVYSAAILEYLTAEVLELAGNASK", 3);
            Assert.That(s.MatchedFragmentIons, Has.Count.EqualTo(n));
            // ... and intensities scaled to the most intense on writing, not divided by their sum.
            Assert.That(File.ReadLines(out1).SkipWhile(l => !l.StartsWith("Name: VGATAAVYSAAILEYLTAEVLELAGNASK/3", StringComparison.Ordinal))
                .Skip(4).Take(n).Max(l => double.Parse(l.Split('\t')[1], System.Globalization.CultureInfo.InvariantCulture)), Is.EqualTo(1));
        });
    }

    [Test]
    public void AParentSpectrumStaysWhenItHoldsMoreFragmentsThanTheNewBestScoreAndIsReplacedOtherwise()
    {
        string dir = TestSupport.TempDir();
        string parent = TestSupport.WriteFile(dir, "mouse_lowcid.v001.msp",
            Entry("VGATAAVYSAAILEYLTAEVLELAGNASK", 3, 30)        // 30 fragments > Truncate(27.229): kept
            + Entry("DDEAAAVALSSLIHALDDLDMVAIVR", 2, 1)          // 1 fragment, best score 25.337: replaced
            + Entry("PEPTIDEK", 2, 3));                          // not seen by this search: kept
        var r = LibraryFromPsms.Write(Psms, LibraryFromPsms.FilterColumnNamed("q-value"), parent, Path.Combine(dir, "updateSpectralLibrary_x.msp"));
        Assert.That((r.ParentKept, r.Replaced, r.Added, r.Spectra), Is.EqualTo((2, 1, 46, 49)));

        using var lib = new LibraryReader(r.Path);
        Assert.That(lib.TryGetSpectrum("VGATAAVYSAAILEYLTAEVLELAGNASK", 3, out var kept) && kept!.MatchedFragmentIons.Count == 30, "the parent's");
        Assert.That(lib.TryGetSpectrum("DDEAAAVALSSLIHALDDLDMVAIVR", 2, out var replaced), Is.True);
        Assert.That(replaced!.MatchedFragmentIons, Has.Count.EqualTo(Fragments("DDEAAAVALSSLIHALDDLDMVAIVR", 2)), "this search's");
        Assert.That(lib.TryGetSpectrum("PEPTIDEK", 2, out _), Is.True);
    }

    [Test]
    public void TheFilterIsTheOneResultsTxtNamesAndATableWithoutItsColumnsIsRefused()
    {
        Assert.Multiple(() =>
        {
            Assert.That(MetaMorpheusResults.FilterNamed(File.ReadLines(Path.Combine(Task, "results.txt"))), Is.EqualTo("q-value"));
            Assert.That(MetaMorpheusResults.FilterNamed(new[] { "All target peptides with pep q-value <= 0.01: 3", "All target PSMs with q-value notch <= 0.01: 5" }),
                Is.EqualTo("q-value notch"), "the PSM line, not the peptide one");
            Assert.That(LibraryFromPsms.FilterColumnNamed("pep q-value"), Is.EqualTo("PEP_QValue"));
            Assert.That(LibraryFromPsms.FilterColumnNamed("q-value notch"), Is.EqualTo("QValue Notch"));
            Assert.That(LibraryFromPsms.FilterColumnNamed(null), Is.EqualTo("QValue"), "every MetaMorpheus before 1.1.15");
            Assert.That(LibraryFromPsms.FilterColumn("QValueNotch"), Is.EqualTo("QValue Notch"));
            Assert.Throws<SearchSetupException>(() => LibraryFromPsms.FilterColumnNamed("score"));
            Assert.Throws<SearchSetupException>(() => LibraryFromPsms.FilterColumn("Score"));
        });
        string thin = TestSupport.WriteFile(TestSupport.TempDir(), "AllPSMs.psmtsv", "QValue\tDecoy/Contaminant/Target\n0.001\tT\n");
        var e = Assert.Throws<SearchSetupException>(() => LibraryFromPsms.Write(thin, "QValue", null, Path.Combine(TestSupport.TempDir(), "x.msp")));
        Assert.That(e!.Message, Does.Contain("has no 'Full Sequence' column"));
    }
    // G200: mzLib 1.0.601 gives a neutral-loss ion its charge for an intensity, so its peak came out near zero. A real row of
    // PXD053698 (MetaMorpheus 1.1.16), whose b11 without phosphoric acid is the most intense ion.
    [Test]
    public void ANeutralLossIonKeepsItsOwnIntensity()
    {
        const string header = "File Name\tScan Number\tScan Retention Time\tNum Experimental Peaks\tTotal Ion Current\tPrecursor Scan Number\tPrecursor Charge\tPrecursor Intensity\tPrecursor MZ\tPrecursor Mass\tScore\tDelta Score\tNotch\tBase Sequence\tFull Sequence\tEssential Sequence\tAmbiguity Level\tSpectrum Match Count\tMods\tMods Chemical Formulas\tMods Combined Chemical Formula\tNum Variable Mods\tMissed Cleavages\tMonoisotopic Mass\tMass Diff (Da)\tMass Diff (ppm)\tAccession\tName\tGene Name\tOrganism Name\tIdentified Sequence Variations\tSplice Sites\tContaminant\tDecoy\tDescription\tStart and End Residues In Full Sequence\tPrevious Residue\tNext Residue\tTheoreticals Searched\tDecoy/Contaminant/Target\tMatched Ion Series\tMatched Ion Mass-To-Charge Ratios\tMatched Ion Mass Diff (Da)\tMatched Ion Mass Diff (Ppm)\tMatched Ion Intensities\tMatched Ion Counts\tNormalized Spectral Angle\tLocalization Score\tImprovement Possible\tCumulative Target\tCumulative Decoy\tQValue\tCumulative Target Notch\tCumulative Decoy Notch\tQValue Notch\tPEP\tPEP_QValue";
        const string row = "CSF_03M_8-calib\t10166\t42.11405\t39.00000\t96250.17078\t10163\t2.00000\t253094.62500\t749.30936\t1496.60417\t5.174\t0.174\t0\tISHELESSSSEVN\tISHELESS[Common Biological:Phosphorylation on S]SSEVN\tISHELESS[Common Biological:Phosphorylation on S]SSEVN\t1\t5\tPhosphorylation on S\tHO3P\tHO3P\t1\t0\t1496.60320\t0\t0.65000\tP10923\tOsteopontin\tprimary:Spp1, synonym:Eta-1, synonym:Op, synonym:Spp-1\tMus musculus\t\t\tN\tN\tfull\t[282 to 294]\tR\t-\t\tT\t[y2+1];[b4+1, b5+1, b6+1, (b11-97.98)+1]\t[y2+1:232.13008];[b4+1:467.22146, b5+1:580.31178, b6+1:709.35077, (b11-97.98)+1:1168.51198]\t[y2+1:0.00089];[b4+1:-0.00342, b5+1:0.00284, b6+1:-0.00076, (b11-97.98)+1:0.00031]\t[y2+1:3.86];[b4+1:-7.33, b5+1:4.90, b6+1:-1.07, (b11-97.98)+1:0.27]\t[y2+1:2919];[b4+1:1809, b5+1:2295, b6+1:2486, (b11-97.98)+1:7277]\t5\t0.4418\t\t\t213347.92218614745\t7756.077813852818\t0.036359\t194550.177589\t5516.911147\t0.028362\t0.7657271176576614\t0.008492451267156597";
        string dir = TestSupport.TempDir(), table = TestSupport.WriteFile(dir, "AllPSMs.psmtsv", header + "\n" + row + "\n");
        var ions = LibraryFromPsms.BestPerPrecursor(table, "PEP_QValue", 0.01, out _).Values.Single().MatchedIons;
        var loss = ions.Single(i => i.NeutralTheoreticalProduct.NeutralLoss != 0);
        Assert.Multiple(() =>
        {
            Assert.That(ions.Select(i => i.Intensity), Is.EqualTo(new[] { 2919.0, 1809, 2295, 2486, 7277 }));
            Assert.That((loss.NeutralTheoreticalProduct.FragmentNumber, loss.NeutralTheoreticalProduct.NeutralLoss, loss.Charge, loss.Mz), Is.EqualTo((11, 97.98, 1, 1168.51198)));
            Assert.That(loss.NeutralTheoreticalProduct.NeutralMass, Is.EqualTo(1168.51198.ToMass(1) - 0.00031).Within(1e-9), "its mass error too");
        });
        LibraryFromPsms.Write(table, "PEP_QValue", null, Path.Combine(dir, "x.msp"));
        Assert.That(File.ReadLines(Path.Combine(dir, "x.msp")).Single(l => l.Contains("b11")).Split('\t')[1], Is.EqualTo("1"), "the most intense ion of the spectrum");
    }

    [Test]
    public void ASearchWhosePepWasNotTrainedForEveryPsmGivesNoLibrary()
    {
        const string count = "All target PSMs with pep q-value <= 0.01: 7";
        const string notTrained = "PEP filtering was requested, but PEP was not trained for 7 target PSMs (trypsin: 7), so those were filtered by q-value notch <= 0.01.";
        Assert.That(LibraryFromPsms.FilterColumnOf(new[] { count }), Is.EqualTo("PEP_QValue"));
        Assert.That(LibraryFromPsms.FilterColumnOf(File.ReadAllLines(Path.Combine(Task, "results.txt"))), Is.EqualTo("QValue"));
        Assert.That(Assert.Throws<SearchSetupException>(() => LibraryFromPsms.FilterColumnOf(new[] { notTrained, count }))!.Message, Does.Contain("PEP was not trained for all of them"));
    }
}
