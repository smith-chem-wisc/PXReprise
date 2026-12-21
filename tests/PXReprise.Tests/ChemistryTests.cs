using PXReprise.Discovery;
using Readers;
using UsefulProteomicsDatabases;
using CvParam = MzLibUtil.CvParam;

namespace PXReprise.Tests;

/// <summary>G19, decided 2026-10-05 (D22 to D24): a deposit's protease, alkylation and label, and where each came from.</summary>
public class ChemistryTests
{
    private static PrideProject Project(string protocol, string[]? ptms = null, string[]? quant = null) => new()
    {
        Accession = "PXD000900", Title = "t", SampleProcessingProtocol = protocol,
        IdentifiedPTMStrings = (ptms ?? Array.Empty<string>()).Select(n => new CvParam { Name = n }).ToList(),
        QuantificationMethods = (quant ?? Array.Empty<string>()).Select(n => new CvParam { Name = n }).ToList(),
    };

    private static readonly string[] Files = { "a.raw", "b.raw" };

    // v0.4.19 (PXD036532, pepsin): MetaMorpheus's non-specific protease in a Classic search has no peptide of 7 or more
    // residues, so its probe found 0 PSMs and parked as if the deposit were a puzzle for a person. It is a capability wait.
    [TestCase("The remaining pellet was digested with 100 µg/ml pepsin (Sigma) in 0.5M acetic acid with gentle agitation")]
    [TestCase("Proteins were digested with proteinase K for 1 h")]
    public void ANonSpecificProteaseWaitsForAProfileThatSearchesIt(string protocol)
    {
        var c = ChemistryDetector.Detect(Project(protocol), null, null, Files);
        Assert.That((c.Protease.Value, c.Park), Is.EqualTo(("non-specific", ChemistryDetector.NonspecificCleavagePark)));
        Assert.That(DecisionsNeeded.For(c.Park!), Is.Null, "a capability wait, not a person's decision");
    }

    [Test]
    public void NothingStatedIsTrypsinCarbamidomethylLabelFree()
    {
        var c = ChemistryDetector.Detect(Project("Proteins were digested and analysed."), null, null, Files);
        Assert.That((c.Protease.Value, c.Protease.Source), Is.EqualTo(("trypsin", ChemistrySource.Default)));
        Assert.That(c.CysMods, Is.EqualTo(new[] { new CysMod("Carbamidomethyl", "UNIMOD:4", true) }));
        Assert.That((c.Label.Value, c.AnyGuessed, c.Park), Is.EqualTo(("label_free", false, (string?)null)));
    }

    // PXD001054 / PXD005014 / PXD010091 (aging 033): PRIDE lists light NEM; the protocol names the heavy d5 partner.
    [TestCase("Nethylmaleimide")]                         // PXD001054's spelling
    [TestCase("N-ethylmaleimide derivatized cysteine")]   // PXD005014, PXD010091
    public void TheNemDepositsGetTheLightHeavyPairAsVariable(string prideName)
    {
        var c = ChemistryDetector.Detect(Project("reduced Cys were blocked with d0-NEM; reversibly oxidised Cys were labelled with d5-NEM",
            new[] { prideName, "Oxidation" }), null, null, Files);
        Assert.That(c.Alkylation.Source, Is.EqualTo(ChemistrySource.PridePtm));
        Assert.That(c.CysMods, Is.EqualTo(new[] { new CysMod("Nethylmaleimide", "UNIMOD:108", false), new CysMod("NEM:2H(5)", "UNIMOD:776", false) }));
    }

    // PXD001054's own wording: "d(0) NEM" in a thiol blocking buffer, then "alkylated with ... d(5) NEM".
    [Test]
    public void TheProtocolsOwnSpellingOfTheHeavyPartnerIsRead()
    {
        var c = ChemistryDetector.Detect(Project("thiol blocking buffer containing d(0) NEM ... Cys residues were subsequently alkylated with 10 µl of 200 mM d(5) NEM",
            new[] { "Nethylmaleimide" }), null, null, Files);
        Assert.That(c.CysMods.Select(m => (m.Name, m.Fixed)), Is.EqualTo(new[] { ("Nethylmaleimide", false), ("NEM:2H(5)", false) }));
    }

    // PXD047288 and nine siblings (aging 043, PXR-A37; the user's D-3): NEM in the lysis buffer inhibits deubiquitinases AND
    // caps every free cysteine (the deposits are 0.2-3.2% Cys). With no other alkylant named, it IS the alkylant, variable.
    [Test]
    public void NemInALysisBufferIsTheAlkylantWhenNoOtherIsNamed()
    {
        var c = ChemistryDetector.Detect(Project("Samples were homogenized in denaturing lysis buffer (0.05% SDS) with 70mM NEM, briefly centrifuged"), null, null, Files);
        Assert.That((c.Alkylation.Value, c.Alkylation.Source), Is.EqualTo(("Nethylmaleimide", ChemistrySource.ProtocolText)));
        Assert.That(c.CysMods, Is.EqualTo(new[] { new CysMod("Nethylmaleimide", "UNIMOD:108", false) }));

        var both = ChemistryDetector.Detect(Project("Tissue was lysed in RIPA buffer with 10 mM NEM to inhibit deubiquitinases. Proteins were "
            + "precipitated overnight, resuspended in urea, digested on beads with Lys-C and then trypsin; peptides were reduced with DTT and "
            + "alkylated with iodoacetamide"), null, null, Files);
        Assert.That(both.CysMods.Select(m => (m.Name, m.Fixed)), Is.EqualTo(new[] { ("Carbamidomethyl", true) }), "another alkylant named wins");
    }

    // PXD013640 (aging 049): "blocked with 200 mM MMTS", searched with carbamidomethyl fixed. PXD053288 the same (aging 055).
    [Test]
    public void MmtsBlockingIsMethylthio()
    {
        var c = ChemistryDetector.Detect(Project("Free thiols were blocked with 200 mM MMTS in HEN buffer"), null, null, Files);
        Assert.That((c.CysMods.Single().Name, c.CysMods.Single().Fixed), Is.EqualTo(("Methylthio", true)));
        Assert.That(c.CysMods.Single().MetaMorpheusId, Does.EndWith("on C"), "MetaMorpheus can search it");
    }

    // PXD058611 (aging 061, S82, PXR-A54): thiols blocked with NBF-Cl, 0.20% cysteine peptides. No modelled modification, so
    // the deposit waits; before, it fell through to the default carbamidomethyl.
    [TestCase("Free thiols were blocked with NBF-Cl before labelling with DCP-Bio1")]
    [TestCase("lysed in buffer containing 4-chloro-7-nitrobenzofurazan")]
    public void AnUnmodelledThiolReagentParksInsteadOfDefaulting(string protocol)
    {
        var c = ChemistryDetector.Detect(Project(protocol), null, null, Files);
        Assert.That((c.Park, c.CysMods.Count, c.Alkylation.Source), Is.EqualTo(("waiting_unknown_alkylant", 0, ChemistrySource.ProtocolText)));
        var both = ChemistryDetector.Detect(Project(protocol + "; peptides were alkylated with iodoacetamide"), null, null, Files);
        Assert.That((both.Park, both.CysMods.Single().Name), Is.EqualTo(((string?)null, "Carbamidomethyl")), "a modelled alkylant named beside it wins");
    }

    // G40 (aging 072 PXR-A69, our 074): a profile that ships a modification for the reagent searches it VARIABLE instead
    // of parking (the PXD058611 probe: NBF on 76-86% of identified cysteines, 14-24% unmodified).
    [TestCase("Free thiols were blocked with NBF-Cl before labelling with DCP-Bio1")]
    [TestCase("lysed in buffer containing 4-chloro-7-nitrobenzofurazan")]
    public void AThiolReagentTheProfileModelsIsSearchedVariable(string protocol)
    {
        var reagents = new Dictionary<string, string> { ["NBF-Cl"] = "PXReprise\tNBF on C" };
        var c = ChemistryDetector.Detect(Project(protocol), null, null, Files, reagents);
        Assert.That(c.Park, Is.Null);
        Assert.That(c.Alkylation.Value, Is.EqualTo("NBF-Cl"), "the reagent's canonical name, however the protocol spells it");
        Assert.That(c.CysMods, Is.EqualTo(new[] { new CysMod("NBF", "", false, "PXReprise\tNBF on C") }));
        Assert.That(c.CysMods.Single().MetaMorpheusId, Is.EqualTo("PXReprise\tNBF on C"));
        Assert.That(c.Alkylation.Evidence, Does.Contain("variable PXReprise NBF on C"));

        var other = ChemistryDetector.Detect(Project(protocol), null, null, Files, new Dictionary<string, string>());
        Assert.That(other.Park, Is.EqualTo("waiting_unknown_alkylant"), "a profile that models no reagent parks it, as before");
        var named = ChemistryDetector.Detect(Project(protocol + "; peptides were alkylated with iodoacetamide"), null, null, Files, reagents);
        Assert.That(named.CysMods.Single().Name, Is.EqualTo("Carbamidomethyl"), "a modelled alkylant named beside it still wins");
    }

    [TestCase("alkylated with 55 mM iodoacetamide", "Carbamidomethyl", true)]
    [TestCase("alkylated with chloroacetamide (CAA)", "Carbamidomethyl", true)]
    [TestCase("cysteines were alkylated with acrylamide", "Propionamide", true)]
    [TestCase("blocked with MMTS", "Methylthio", true)]
    [TestCase("reduced with DTT and alkylated with iodoethanol in 8 M urea", "Ethanolyl", true)]   // PXD057499 (aging 089)
    public void AStatedAlkylantIsReadFromTheProtocol(string protocol, string mod, bool isFixed)
    {
        var c = ChemistryDetector.Detect(Project(protocol), null, null, Files);
        Assert.That((c.CysMods.Single().Name, c.CysMods.Single().Fixed, c.Alkylation.Guessed), Is.EqualTo((mod, isFixed, true)));
    }

    // v0.4.14: PXD000046 says "labeled using dimethyl isotope labeling"; DiLeu's "N,N-dimethyl leucine" is its own label.
    [TestCase("Three time points of control and KO tissue was labeled using dimethyl isotope labeling.", "dimethyl")]
    [TestCase("reductive dimethylation of peptides", "dimethyl")]
    [TestCase("dimethylation labeling with formaldehyde and cyanoborohydride", "dimethyl")]
    [TestCase("labelled with N,N-dimethyl leucine (DiLeu) tags", "dileu")]
    [TestCase("dimethyl sulfoxide was added to the buffer before labelling", "label_free")]
    public void ADimethylLabelIsReadInTheDepositsWords(string text, string label) =>
        Assert.That(ChemistryDetector.Detect(Project(text), null, null, Files).Label.Value, Is.EqualTo(label));

    // v0.4.16: PXD000572 states its dimethyl label only in PRIDE's identified PTMs (its protocols are "Not available");
    // a plain "dimethylated residue" is the natural PTM and no label.
    [TestCase(new[] { "monohydroxylated residue", "dimethylated residue", "iodoacetamide derivatized residue", "4x(2)H labeled dimethylated residue" }, "dimethyl")]
    [TestCase(new[] { "dimethylated residue", "iodoacetamide derivatized residue" }, "label_free")]
    public void AnIsotopeLabelledDimethylAmongPridesPtmsIsALabel(string[] ptms, string label)
    {
        var c = ChemistryDetector.Detect(Project("Not available", ptms), null, null, Files);
        Assert.That(c.Label.Value, Is.EqualTo(label));
        if (label == "dimethyl")
            Assert.That((c.Label.Source, c.Label.Evidence), Is.EqualTo((ChemistrySource.PridePtm, "4x(2)H labeled dimethylated residue")));
    }

    // v0.4.44: iodoTMT tags cysteines. PRIDE files PXD002479 as "TMT" (its quantification and PTM list) and PXD022888 as
    // "TMT intensity 126..."; their protocols name iodoTMT, and their authors searched no amine TMT.
    [TestCase("prior to labeling with isobaric iodoTMT ragent at 1 mM for 2 h at room temperature. TMT-tagged peptides were enriched", new[] { "TMT" })]
    [TestCase("Thiol groups were alkylated and labeled with 2.95 mM iodoTMT (Thermo Scientific #90101) for 1h in the dark.", new[] { "TMT intensity 127", "TMT intensity 126" })]
    [TestCase("labelled with iodoacetyl tandem mass tags", new string[0])]
    public void IodoTmtIsACysteineTagNotTmtOnLysines(string protocol, string[] quant)
    {
        var c = ChemistryDetector.Detect(Project(protocol, new[] { "TMT6plex-126 reporter+balance reagent acylated residue" }, quant), null, null, Files);
        Assert.That(c.Label.Value, Is.EqualTo(ChemistryDetector.IodoTmt));
        Assert.That(c.Label.Evidence, Does.Contain("iodo").IgnoreCase, "the deposit's own words");
    }

    [TestCase("peptides were labelled with TMT10plex reagents", new[] { "TMT" })]
    [TestCase("labelled with TMTpro 16plex; cysteines alkylated with iodoacetamide", new string[0])]
    public void PlainTmtStaysTmt(string protocol, string[] quant) =>
        Assert.That(ChemistryDetector.Detect(Project(protocol, null, quant), null, null, Files).Label.Value, Is.EqualTo("tmt"));

    // v0.4.45 (PXD032900, 2026-11-10): PRIDE's quantification methods were "Label free; TMT", a label-free and a TMT experiment
    // in one deposit. The label read stays the named one; the chemistry also says label-free was named, so the probe's own
    // spectra can decide between them (BatchRunner.LabelFreeBySpectra). Only PRIDE's list says so: an SDRF names each file's label.
    [TestCase(new[] { "Label free", "TMT" }, true)]
    [TestCase(new[] { "TMT", "Spectrum counting" }, true)]
    [TestCase(new[] { "TMT" }, false)]
    public void PridesQuantificationNamingLabelFreeBesideTmtIsKept(string[] quant, bool both)
    {
        var c = ChemistryDetector.Detect(Project("digested with trypsin", null, quant), null, null, Files);
        Assert.That((c.Label.Value, c.Label.Source, c.LabelFreeNamedToo), Is.EqualTo(("tmt", ChemistrySource.PrideQuant, both)));
    }

    [Test]
    public void APolyacrylamideGelIsNotAnAlkylantAndNoAlkylationMeansNoCysMod()
    {
        Assert.That(ChemistryDetector.Detect(Project("separated on a 12% polyacrylamide gel"), null, null, Files).Alkylation.Source,
            Is.EqualTo(ChemistrySource.Default));
        var none = ChemistryDetector.Detect(Project("digested without reduction and alkylation"), null, null, Files);
        Assert.That((none.Alkylation.Value, none.CysMods.Count), Is.EqualTo(("none", 0)));
    }

    [TestCase("digested with Lys-C and then trypsin overnight", "trypsin")]
    [TestCase("cells were detached with trypsin-EDTA; proteins were digested with Glu-C", "Glu-C")]
    [TestCase("cells were harvested by trypsin treatment and digested with chymotrypsin", "chymotrypsin|P")]
    [TestCase("digestion with Asp-N", "Asp-N")]
    public void TheProteaseIsTheOneThatDigested(string protocol, string protease)
    {
        Assert.That(ChemistryDetector.Detect(Project(protocol), null, null, Files).Protease.Value, Is.EqualTo(protease));
    }

    [Test]
    public void SeveralProteasesAreAssignedPerFileByNameElseParked()
    {
        const string text = "aliquots were digested with trypsin or with Glu-C";
        var named = ChemistryDetector.Detect(Project(text), null, null, new[] { "S1_Tryp_1.raw", "S1_GluC_1.raw" });
        Assert.That((named.Protease.Value, named.Park), Is.EqualTo(("multiple", (string?)null)));
        Assert.That(named.ProteasePerFile, Is.EquivalentTo(new Dictionary<string, string> { ["S1_Tryp_1.raw"] = "trypsin", ["S1_GluC_1.raw"] = "Glu-C" }));
        var unnamed = ChemistryDetector.Detect(Project(text), null, null, new[] { "S1_1.raw", "S1_2.raw" });
        Assert.That((unnamed.Park, unnamed.ProteasePerFile), Is.EqualTo(("waiting_multi_protease", (IReadOnlyDictionary<string, string>?)null)));
    }

    [Test]
    public void AnSdrfOutranksPrideAndTheText()
    {
        string dir = TestSupport.TempDir();
        string sdrf = "source name\tcomment[data file]\tcomment[cleavage agent details]\tcomment[modification parameters]\tcomment[label]\n"
            + "s1\ta.raw\tNT=Lys-C;AC=MS:1001309\tNT=Carbamidomethyl;AC=UNIMOD:4;TA=C;MT=Fixed\tlabel free sample\n"
            + "s2\tb.raw\tNT=Lys-C;AC=MS:1001309\tNT=Carbamidomethyl;AC=UNIMOD:4;TA=C;MT=Fixed\tlabel free sample\n";
        var doc = new SdrfDocument(TestSupport.WriteFile(dir, "x.sdrf.tsv", sdrf));
        var c = ChemistryDetector.Detect(Project("digested with trypsin; NEM", new[] { "Nethylmaleimide" }, new[] { "TMT" }), null, doc, Files);
        Assert.That((c.Protease.Value, c.Protease.Source), Is.EqualTo(("Lys-C|P", ChemistrySource.DepositedSdrf)));
        Assert.That((c.Alkylation.Value, c.Alkylation.Source), Is.EqualTo(("Carbamidomethyl", ChemistrySource.DepositedSdrf)));
        Assert.That(c.Label.Source, Is.EqualTo(ChemistrySource.PrideQuant), "a label-free SDRF label says nothing; PRIDE's TMT is next");
    }

    // 2026-11-20 (PXD015728, PXD019690's Purkinje runs): the question's curated SDRF naming every file label-free decides,
    // over PRIDE's TMT and the text; the same SDRF deposited still decides nothing (above), and a curated one that leaves a
    // file's label empty decides nothing either.
    [Test]
    public void ACuratedSdrfNamingEveryFileLabelFreeDecidesTheLabel()
    {
        string dir = TestSupport.TempDir();
        string LabelFree(string second) => "source name\tcomment[data file]\tcomment[label]\n" + "s1\ta.raw\tlabel free sample\n" + $"s2\tb.raw\t{second}\n";
        var curated = new SdrfDocument(TestSupport.WriteFile(dir, "curated.sdrf.tsv", LabelFree("label free sample")));
        var c = ChemistryDetector.Detect(Project("peptides were labelled with TMT10plex", quant: new[] { "TMT" }), curated, null, Files);
        Assert.That((c.Label.Value, c.Label.Source), Is.EqualTo(("label_free", ChemistrySource.CuratedSdrf)));

        var deposited = ChemistryDetector.Detect(Project("peptides were labelled with TMT10plex", quant: new[] { "TMT" }), null, curated, Files);
        Assert.That((deposited.Label.Value, deposited.Label.Source), Is.EqualTo(("tmt", ChemistrySource.PrideQuant)), "deposited: says nothing");

        var gap = new SdrfDocument(TestSupport.WriteFile(dir, "gap.sdrf.tsv", LabelFree("")));
        var partial = ChemistryDetector.Detect(Project("peptides were labelled with TMT10plex", quant: new[] { "TMT" }), gap, null, Files);
        Assert.That(partial.Label.Value, Is.EqualTo("tmt"), "one file with no label: the curated SDRF does not say every file is label-free");
    }

    // v0.4.45 (aging PXR-A181, PXD080133 at MassIVE): `pxreprise search` under a profile that reads each deposit's chemistry
    // refused every search ("none was given"), so a deposit PRIDE does not host could not be searched under the current
    // profile at all. Outside the batch the chemistry comes from the SDRF given with --design, else the defaults, never PRIDE.
    [Test]
    public void ASearchOutsideTheBatchReadsItsChemistryFromTheSdrfGivenOrTheDefaults()
    {
        var profiles = PXReprise.Config.ProfileLoader.LoadDirectory(TestSupport.ProfilesDir);
        var p14 = profiles["label-free-dda@14"];
        string spectra = TestSupport.TempDir();
        foreach (var f in Files) TestSupport.WriteFile(spectra, f, "");
        string sdrf = TestSupport.WriteFile(TestSupport.TempDir(), "PXD080133.sdrf.tsv",
            "source name\tcomment[data file]\tcomment[cleavage agent details]\tcomment[modification parameters]\tcomment[label]\n"
            + "s1\ta.raw\tNT=Lys-C;AC=MS:1001309\tNT=Carbamidomethyl;AC=UNIMOD:4;TA=C;MT=Fixed\tlabel free sample\n"
            + "s2\tb.raw\tNT=Lys-C;AC=MS:1001309\tNT=Carbamidomethyl;AC=UNIMOD:4;TA=C;MT=Fixed\tlabel free sample\n");

        var given = Search.SearchStage.ChemistryOutsideTheBatch(p14, spectra, sdrf)!;
        Assert.That((given.Protease.Value, given.Protease.Source), Is.EqualTo(("Lys-C|P", ChemistrySource.CuratedSdrf)));
        Assert.That((given.Alkylation.Value, given.Alkylation.Source), Is.EqualTo(("Carbamidomethyl", ChemistrySource.CuratedSdrf)));
        Assert.That((given.Label.Value, given.Park), Is.EqualTo(("label_free", (string?)null)));

        var none = Search.SearchStage.ChemistryOutsideTheBatch(p14, spectra, null)!;
        Assert.That((none.Protease.Value, none.Protease.Source), Is.EqualTo(("trypsin", ChemistrySource.Default)));
        Assert.That(none.CysMods, Is.EqualTo(new[] { new CysMod("Carbamidomethyl", "UNIMOD:4", true) }));

        // An SDRF that states the protease is unknown (the validator wants the column) names none: the default stands.
        string unstated = TestSupport.WriteFile(TestSupport.TempDir(), "u.sdrf.tsv",
            "source name\tcomment[data file]\tcomment[cleavage agent details]\tcomment[label]\n"
            + "s1\ta.raw\tnot available\tlabel free sample\ns2\tb.raw\tnot available\tlabel free sample\n");
        var na = Search.SearchStage.ChemistryOutsideTheBatch(p14, spectra, unstated)!;
        Assert.That((na.Protease.Value, na.Protease.Source, na.Park), Is.EqualTo(("trypsin", ChemistrySource.Default, (string?)null)));

        Assert.That(Search.SearchStage.ChemistryOutsideTheBatch(profiles["label-free-dda@2"], spectra, sdrf), Is.Null,
            "a profile that keeps its own chemistry is given none");
    }

    // aging PXR-A294 (job 004, 2026-12-21): PXD035171's reagent probe found 79.4% of 717 cysteines unmodified, while its protocol
    // names chloroacetamide. The batch searches such a deposit unalkylated only under the question's [exceptions]
    // alkylation = "none", which a search run by hand cannot read: --alkylation none says it there, and outranks the SDRF.
    [Test]
    public void ASearchOutsideTheBatchTakesNoAlkylationFromThePersonRunningIt()
    {
        var profiles = PXReprise.Config.ProfileLoader.LoadDirectory(TestSupport.ProfilesDir);
        var p14 = profiles["label-free-dda@14"];
        string spectra = TestSupport.TempDir();
        foreach (var f in Files) TestSupport.WriteFile(spectra, f, "");
        string sdrf = TestSupport.WriteFile(TestSupport.TempDir(), "PXD035171.sdrf.tsv",
            "source name\tcomment[data file]\tcomment[cleavage agent details]\tcomment[modification parameters]\tcomment[label]\n"
            + "s1\ta.raw\tNT=Lys-C;AC=MS:1001309\tNT=Carbamidomethyl;AC=UNIMOD:4;TA=C;MT=Fixed\tlabel free sample\n"
            + "s2\tb.raw\tNT=Lys-C;AC=MS:1001309\tNT=Carbamidomethyl;AC=UNIMOD:4;TA=C;MT=Fixed\tlabel free sample\n");

        var said = Search.SearchStage.ChemistryOutsideTheBatch(p14, spectra, sdrf, "none")!;
        Assert.That((said.Alkylation.Value, said.Alkylation.Source, said.Alkylation.Evidence),
            Is.EqualTo(("none", ChemistrySource.QuestionException, Search.SearchStage.SaidUnalkylated)), "it outranks the SDRF's carbamidomethyl");
        Assert.That(said.CysMods, Is.Empty, "no cysteine modification is searched");
        Assert.That((said.Protease.Value, said.Protease.Source), Is.EqualTo(("Lys-C|P", ChemistrySource.CuratedSdrf)), "the rest of the SDRF's chemistry stands");
        Assert.That(Search.SearchStage.ChemistryOutsideTheBatch(p14, spectra, null, "none")!.CysMods, Is.Empty, "over the default carbamidomethyl too");

        Assert.That(Assert.Throws<Cli.UsageException>(() => Search.SearchStage.ChemistryOutsideTheBatch(p14, spectra, sdrf, "iodoacetamide"))!.Message,
            Does.Contain("its only value is none"));
        Assert.That(Assert.Throws<Cli.UsageException>(() => Search.SearchStage.ChemistryOutsideTheBatch(profiles["label-free-dda@2"], spectra, sdrf, "none"))!.Message,
            Does.Contain("label-free-dda@2 keeps its own"), "a profile that keeps its own chemistry cannot be told");
    }

    // v0.4.25 (PXD022954, PXD022956): a community-annotated SDRF says "NT=isotope labeling;AC=PRIDE:0000310" on every row,
    // while PRIDE's record says label-free. v0.4.24 took the cell as the label and parked the deposit under a status made of
    // its text, with no decisions row.
    private const string UnknownLabelCell = "NT=isotope labeling;AC=PRIDE:0000310";

    private static SdrfDocument SdrfWithLabel(string name, string label) => new(TestSupport.WriteFile(TestSupport.TempDir(), name,
        "source name\tcomment[data file]\tcomment[modification parameters]\tcomment[label]\n"
        + $"s1\ta.raw\tNT=Carbamidomethyl;AC=UNIMOD:4;TA=C;MT=Fixed\t{label}\n"
        + $"s2\tb.raw\tNT=Carbamidomethyl;AC=UNIMOD:4;TA=C;MT=Fixed\t{label}\n"));

    [TestCase("MS1 intensity based label-free quantification method")]
    [TestCase("Spectrum counting")]
    public void AnSdrfLabelThatNamesNoLabelYieldsToPridesLabelFreeRecord(string quant)
    {
        var c = ChemistryDetector.Detect(Project("Proteins were digested with trypsin.", null, new[] { quant }), null,
            SdrfWithLabel("d.sdrf.tsv", UnknownLabelCell), Files);
        Assert.That((c.Label.Value, c.Label.Source, c.Park), Is.EqualTo(("label_free", ChemistrySource.PrideQuant, (string?)null)));
        Assert.That(c.Label.Evidence, Does.Contain(quant).And.Contain(UnknownLabelCell).And.Contain("names no label"));
    }

    [Test]
    public void AnSdrfLabelThatNamesNoLabelAndNothingElseWaitsForAPerson()
    {
        var c = ChemistryDetector.Detect(Project("Proteins were digested with trypsin."), null, SdrfWithLabel("d.sdrf.tsv", UnknownLabelCell), Files);
        Assert.That((c.Label.Value, c.Label.Source, c.Label.Evidence, c.Park),
            Is.EqualTo((ChemistryDetector.UnknownLabel, ChemistrySource.DepositedSdrf, UnknownLabelCell, ChemistryDetector.UnknownLabelPark)));
        Assert.That(DecisionsNeeded.For(ChemistryDetector.UnknownLabelPark), Is.Not.Null, "D34: a person is told");
    }

    [Test]
    public void ACuratedLabelFreeSdrfAnswersAnUnknownDepositedLabel()
    {
        var c = ChemistryDetector.Detect(Project("Proteins were digested with trypsin."), SdrfWithLabel("c.sdrf.tsv", "label free sample"),
            SdrfWithLabel("d.sdrf.tsv", UnknownLabelCell), Files);
        Assert.That((c.Label.Value, c.Label.Source, c.Park), Is.EqualTo(("label_free", ChemistrySource.CuratedSdrf, (string?)null)));
    }

    [Test]
    public void AKnownSdrfLabelStillWinsAndAnUnknownOneYieldsToPridesNamedLabel()
    {
        var silac = ChemistryDetector.Detect(Project("x", null, new[] { "MS1 intensity based label-free quantification method" }), null,
            SdrfWithLabel("s.sdrf.tsv", "SILAC heavy"), Files);
        Assert.That((silac.Label.Value, silac.Label.Source), Is.EqualTo(("silac", ChemistrySource.DepositedSdrf)));
        var tmt = ChemistryDetector.Detect(Project("x", null, new[] { "TMT" }), null, SdrfWithLabel("d.sdrf.tsv", UnknownLabelCell), Files);
        Assert.That((tmt.Label.Value, tmt.Label.Source, tmt.Park), Is.EqualTo(("tmt", ChemistrySource.PrideQuant, (string?)null)));
    }

    // Oracle 2026-10-05: MetaMorpheus's mod strings come from mzLib's lookups, never from a table of ours.
    [TestCase("UNIMOD:4", "Common Fixed\tCarbamidomethyl on C")]
    [TestCase("UNIMOD:108", "Unimod\tNethylmaleimide on C")]
    [TestCase("UNIMOD:776", "Unimod\tNEM:2H(5) on C")]
    [TestCase("UNIMOD:39", "Unimod\tMethylthio on C")]
    [TestCase("Unimod:24", "Less Common\tPropionamidation on C")]   // mzLib's own entry; MetaMorpheus 1.1.11's Mods.txt has it too
    [TestCase("UNIMOD:278", "Unimod\tEthanolyl on C")]   // iodoethanol (aging 089)
    [TestCase("4", "Common Fixed\tCarbamidomethyl on C")]
    public void CysteineModsResolveToMetaMorpheusStringsThroughMzLib(string unimod, string expected) =>
        Assert.That(ChemistryDetector.MetaMorpheusModId(unimod, 'C'), Is.EqualTo(expected));

    [Test]
    public void ProteaseNamesResolveThroughMzLibsDictionary()
    {
        foreach (string p in new[] { "trypsin", "Lys-C|P", "Glu-C", "Asp-N", "chymotrypsin|P", "Arg-C", "Lys-N", "non-specific" })
            Assert.That(ChemistryDetector.ResolveProtease(p), Is.Not.Null, p);
        Assert.That(ChemistryDetector.ResolveProtease("no such enzyme"), Is.Null);
    }

    [Test]
    public void AnSdrfsOwnFixedOrVariableIsKeptAndATmtLabelIsReadByMzLibsAuditor()
    {
        string dir = TestSupport.TempDir();
        string sdrf = "source name\tcomment[data file]\tcomment[modification parameters]\tcomment[modification parameters]\tcomment[label]\n"
            + "s1\ta.raw\tNT=Nethylmaleimide;AC=UNIMOD:108;TA=C;MT=Variable\tNT=Oxidation;AC=UNIMOD:35;TA=M;MT=Variable\tTMT126\n"
            + "s2\ta.raw\tNT=Nethylmaleimide;AC=UNIMOD:108;TA=C;MT=Variable\tNT=Oxidation;AC=UNIMOD:35;TA=M;MT=Variable\tTMT127\n";
        var c = ChemistryDetector.Detect(Project("x"), null, new SdrfDocument(TestSupport.WriteFile(dir, "y.sdrf.tsv", sdrf)), Files);
        Assert.That(c.CysMods.Select(m => (m.MetaMorpheusId, m.Fixed)), Is.EqualTo(new[] { ("Unimod\tNethylmaleimide on C", false) }), "only cysteine mods, as the SDRF says");
        Assert.That((c.Label.Value, c.Label.Source), Is.EqualTo(("tmt", ChemistrySource.DepositedSdrf)));
    }

    [Test]
    public void SdrfCellFieldsAreRead() =>
        Assert.That(ChemistryDetector.Field("NT=Carbamidomethyl; AC=UNIMOD:4;TA=C;MT=Fixed", "AC"), Is.EqualTo("UNIMOD:4"));

    // The MassIVE source, part 3: the detector reads a repository-neutral record (RepositoryChemistry). PRIDE's record
    // gives the same facts under PRIDE's words as before; another repository's gives them under its own words, so a fact
    // from MassIVE can never be filed as PRIDE's.
    [Test]
    public void AnotherRepositorysRecordGivesTheSameFactsUnderItsOwnWords()
    {
        var pride = ChemistryDetector.Detect(Project("t", ptms: new[] { "Carbamidomethyl" }, quant: new[] { "TMT" }), null, null, Files);
        var other = ChemistryDetector.DetectFrom(
            new RepositoryChemistry("t", new[] { "Carbamidomethyl" }, "repository_ptms", new[] { "TMT" }, "repository_quantification"),
            null, null, Files);
        Assert.Multiple(() =>
        {
            Assert.That((pride.Alkylation.Source, pride.Label.Source), Is.EqualTo((ChemistrySource.PridePtm, ChemistrySource.PrideQuant)));
            Assert.That((other.Alkylation.Source, other.Label.Source), Is.EqualTo(("repository_ptms", "repository_quantification")));
            Assert.That((other.Alkylation.Value, other.Label.Value, other.Protease.Value), Is.EqualTo((pride.Alkylation.Value, pride.Label.Value, pride.Protease.Value)));
            Assert.That(other.CysMods, Is.EqualTo(pride.CysMods));
        });
    }

    // A record that gives no modifications and no quantification (MassIVE's has neither protocols nor quantification
    // methods) decides nothing from them: the text, then the defaults, decide, as for a search with no record at all.
    [Test]
    public void ARecordWithNoModificationsOrQuantificationDecidesNothingFromThem()
    {
        var none = ChemistryDetector.Detect(null, null, null, Files);
        var empty = ChemistryDetector.DetectFrom(new RepositoryChemistry("", [], "repository_ptms", [], "repository_quantification"), null, null, Files);
        Assert.Multiple(() =>
        {
            Assert.That((empty.Alkylation.Value, empty.Alkylation.Source), Is.EqualTo((none.Alkylation.Value, none.Alkylation.Source)));
            Assert.That((empty.Label.Value, empty.Label.Source), Is.EqualTo((none.Label.Value, none.Label.Source)));
            Assert.That((empty.Protease.Value, empty.Protease.Source), Is.EqualTo((none.Protease.Value, none.Protease.Source)));
        });
    }
}
