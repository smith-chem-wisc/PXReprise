using PXReprise.Config;
using PXReprise.Discovery;

namespace PXReprise.Tests;

public class DiscoveryTests
{
    private static readonly IReadOnlyDictionary<string, Profile> Profiles = ProfileLoader.LoadDirectory(TestSupport.ProfilesDir);

    private static Question Q(string extra = "") =>
        QuestionLoader.Load(TestSupport.WriteFile(TestSupport.TempDir(), "q.toml", TestSupport.MinimalQuestion + extra));

    [Test]
    public void LabelFreeOrbitrapDdaIsRoutedToTheLabelFreeProfile()
    {
        var r = TestSupport.Record("PXD000010", "Muscle proteome in type 2 diabetes");
        var a = AcquisitionClassifier.Classify(r);
        var route = Router.Assign(r.Accession, a, Relevance.Evaluate(r, Q().Relevance), Q(), Profiles);
        Assert.That(route, Is.EqualTo(new Route(RouteKind.Search, "label-free-dda@1", "accepted")));
    }

    // The MassIVE source, part 3: the screen reads a repository's words (DepositWords). PRIDE's give exactly what they
    // gave; another repository's, with no protocols, quantification, experiment types or tags, decide from what is there.
    [Test]
    public void TheScreenReadsAnyRepositorysWordsAsItReadPrides()
    {
        var r = TestSupport.Record("PXD000901", "Aging liver, TMTpro 16-plex", "ubiquitin remnant (K-GG) enrichment",
            instruments: new[] { "Orbitrap Exploris 480" }, files: new[] { "a.raw", "b.raw", "c.d.zip" });
        var viaPride = AcquisitionClassifier.Classify(r);
        var viaWords = AcquisitionClassifier.Classify(DepositWords.From(r));
        Assert.That((viaWords.Mode, viaWords.Labelling, viaWords.Instrument, viaWords.Enrichment, viaWords.Evidence, viaWords.MsFileCount),
            Is.EqualTo((viaPride.Mode, viaPride.Labelling, viaPride.Instrument, viaPride.Enrichment, viaPride.Evidence, viaPride.MsFileCount)));
        Assert.That(AcquisitionClassifier.Text(DepositWords.From(r)), Is.EqualTo(AcquisitionClassifier.Text(r)));

        var other = AcquisitionClassifier.Classify(new DepositWords("Aging liver, TMTpro 16-plex", "", "", "", [], [], [], [],
            ["Orbitrap Exploris 480"], ["a.raw", "b.raw"]));
        Assert.That((other.Mode, other.Labelling, other.Instrument, other.Enrichment, other.MsFileCount),
            Is.EqualTo((AcquisitionMode.Dda, Labelling.Isobaric, InstrumentClass.OrbitrapHcdOnly, "none", 2)));
    }

    [Test]
    public void TmtWaitsOnThePendingTmtProfileAndSaysSo()
    {
        var r = TestSupport.Record("PXD000011", "Islets in type 2 diabetes", "TMTpro 16-plex labelling");
        var route = Router.Assign(r.Accession, AcquisitionClassifier.Classify(r), Relevance.Evaluate(r, Q().Relevance), Q(), Profiles);
        Assert.That(route.Kind, Is.EqualTo(RouteKind.WaitingOnCapability));
        Assert.That(route.Profile, Is.EqualTo("tmt-dda@1"));
    }

    [TestCase("data-independent acquisition", null, "dia")]
    [TestCase("", "timsTOF Pro 2", "timstof")]
    [TestCase("SILAC labelled cells", null, "metabolic_labelling")]
    // v0.4.14: PXD000046's own words, searched label-free under "dimethyl label" alone.
    [TestCase("Three time points of control and KO tissue was labeled using dimethyl isotope labeling.", null, "metabolic_labelling")]
    [TestCase("peptides were dimethyl-labelled on column", null, "metabolic_labelling")]
    [TestCase("by stable isotope dimethyl labeling", null, "metabolic_labelling")]
    [TestCase("TMT 11-plex with a SILAC spike-in", null, "mixed_labelling: needs a hand decision")]
    // Aging 017 (PXR-A11): the two deposits the screen let through, in their own PRIDE words.
    [TestCase("Quantitative cross-linking mass spectrometry and proteomics together with a transgenic mouse", null, "crosslinking")]
    [TestCase("Mitochondria Mouse Xl-ms Kidney", null, "crosslinking")]
    [TestCase("isolated mitochondria were crosslinked with the iqPIR reagent", null, "crosslinking")]
    [TestCase("lysates were cross-linked with DSS before digestion", null, "crosslinking")]
    [TestCase("analysed by proteomics using 18O labeled internal standard", null, "o18_labelling")]
    [TestCase("O18 labelling", null, "o18_labelling")]
    public void WhatNoProfileTakesIsNamedByTheCapabilityItNeeds(string text, string? instrument, string capability)
    {
        var r = TestSupport.Record("PXD000012", "Liver in type 2 diabetes", text,
            instruments: instrument is null ? null : new[] { instrument });
        var route = Router.Assign(r.Accession, AcquisitionClassifier.Classify(r), Relevance.Evaluate(r, Q().Relevance), Q(), Profiles);
        Assert.That(route, Is.EqualTo(new Route(RouteKind.WaitingOnCapability, null, capability)));
    }

    [Test]
    public void TypeOneOnlyIsExcludedButAStudyNamingBothIsKept()
    {
        var q = Q();
        var t1 = TestSupport.Record("PXD000013", "Type 1 diabetes in NOD mice");
        var both = TestSupport.Record("PXD000014", "Type 1 and type 2 diabetes plasma");
        Assert.That(Relevance.Evaluate(t1, q.Relevance).Verdict, Is.EqualTo(RelevanceVerdict.NotRelevant).Or.EqualTo(RelevanceVerdict.Excluded));
        Assert.That(Relevance.Evaluate(both, q.Relevance).IsIn, Is.True);
    }

    [Test]
    public void AHandDecisionOverridesTheRules()
    {
        string dir = TestSupport.TempDir();
        TestSupport.WriteFile(dir, "d.tsv", "accession\tverdict\treason\nPXD000015\texclude\tstreptozotocin model\n");
        var q = QuestionLoader.Load(TestSupport.WriteFile(dir, "q.toml",
            TestSupport.MinimalQuestion.Replace("unless_any = [\"type (2|ii) diabet\"]",
                "unless_any = [\"type (2|ii) diabet\"]\ndecisions = \"d.tsv\"")));
        var r = TestSupport.Record("PXD000015", "Type 2 diabetes model");
        var rel = Relevance.Evaluate(r, q.Relevance);
        Assert.That(rel, Is.EqualTo(new RelevanceResult(RelevanceVerdict.DecidedExclude, "streptozotocin model")));
        Assert.That(Router.Assign(r.Accession, AcquisitionClassifier.Classify(r), rel, q, Profiles).Kind, Is.EqualTo(RouteKind.OutOfScope));
    }

    [Test]
    public void AHeldDepositIsNotSearched()
    {
        var q = Q("\n[holds]\nPXD000016 = \"waits for the MetaMorpheus fix\"\n");
        var r = TestSupport.Record("PXD000016", "Type 2 diabetes heart");
        var route = Router.Assign(r.Accession, AcquisitionClassifier.Classify(r), Relevance.Evaluate(r, q.Relevance), q, Profiles);
        Assert.That(route, Is.EqualTo(new Route(RouteKind.Held, null, "waits for the MetaMorpheus fix")));
    }

    // The short reagent names have other meanings, and "crosslinked" alone describes hydrogels and ChIP fixation.
    [TestCase("colitis was induced with 3% DSS in drinking water")]
    [TestCase("searched against UniProt and PIR")]
    [TestCase("MSCs grown on soft or stiff crosslinked hydrogels with a PEG crosslinker")]
    [TestCase("chromatin was crosslinked with formaldehyde")]
    [TestCase("searched with PEAKS; O-GlcNAc on S/T")]
    public void WordsThatOnlyResembleCrosslinkingOr18OAreLabelFree(string text)
    {
        var r = TestSupport.Record("PXD000013", "Liver in type 2 diabetes", text, instruments: new[] { "Q Exactive HF" }, files: new[] { "a.raw" });
        var a = AcquisitionClassifier.Classify(r);
        Assert.That((a.Crosslinked, a.Labelling), Is.EqualTo((false, Labelling.LabelFree)));
        Assert.That(Router.Assign(r.Accession, a, Relevance.Evaluate(r, Q().Relevance), Q(), Profiles).Kind, Is.EqualTo(RouteKind.Search));
    }

    // v0.4.44: two pulldowns screened as whole proteomes (enrichment "none"). The sentences are PRIDE's own: PXD037896 (an
    // alkyne isoprenoid analog, clicked to biotin-N3) and PXD002479 (iodoTMT peptides on an anti-TMT resin).
    [TestCase("lysates from cells treated with C15AlkOPP or FPP were subjected to click reaction with biotin-N3 (100 uM biotin-N3 (BroadPharm), 1 mM TCEP)", "chemical_probe")]
    [TestCase("expression changes of prenylated proteins with enrichment for prenylated proteins by an isoprenoid analog", "chemical_probe")]
    [TestCase("TMT-tagged peptides were enriched with immobilized anti-TMT resin and eluted with TMT-elution buffer", "affinity_purification")]
    public void APulldownOnAProbeOrATagIsAnEnrichment(string text, string kind)
    {
        var r = TestSupport.Record("PXD000018", "Muscle in type 2 diabetes", text, instruments: new[] { "Q Exactive HF" }, files: new[] { "a.raw" });
        var a = AcquisitionClassifier.Classify(r);
        Assert.That(a.Enrichment, Is.EqualTo(kind));
        Assert.That(a.EnrichmentEvidence, Is.Not.Null.And.Not.Empty, "the kind's own words");
    }

    // Aging 030 (PXR-A23): immunopeptidomes passed the screen and were searched as tryptic. The sentences are PRIDE's own.
    [TestCase("Bead coupling and immunopurification of MHC class I peptides were performed as previously described")]   // PXD034059
    [TestCase("Native MHC-II-peptide complexes were purified using the InvivoMab anti-mouse MHC-II antibody")]          // PXD058775
    [TestCase("The database search was performed with an unspecified peptide cleavage.")]                                // PXD058775
    [TestCase("Proteomic and immunopeptidomic analyses reveal a distinct MHC-II antigen repertoire")]                     // PXD058775
    [TestCase("HLA-bound peptides were eluted with 0.1% TFA")]
    [TestCase("Endogenous peptides were extracted from the hypothalamus; peptidomics by LC-MS/MS")]
    public void NonTrypticPeptidesWaitForAProfileThatSearchesThem(string text)
    {
        var r = TestSupport.Record("PXD000017", "Liver in type 2 diabetes", text, instruments: new[] { "Q Exactive HF" }, files: new[] { "a.raw" });
        var a = AcquisitionClassifier.Classify(r);
        Assert.That(a.NonspecificCleavage, Is.True);
        var route = Router.Assign(r.Accession, a, Relevance.Evaluate(r, Q().Relevance), Q(), Profiles);
        Assert.That((route.Kind, route.Reason), Is.EqualTo((RouteKind.WaitingOnCapability, "nonspecific_cleavage")));
    }

    // D19: PXD065459 (top-down) and PXD030724 (iDiLeu) ranked near the top of the widened scope; no profile searches them.
    [TestCase("CZE-MS/MS-based quantitative top-down proteomics reveals significant proteoform differences", "top_down")]   // PXD065459
    [TestCase("intact protein mass spectrometry of histone variants", "top_down")]
    [TestCase("In-house synthesized 5-plex isotopic N,N-dimethyl leucine (iDiLeu) tags were used", "dileu_labelling")]   // PXD030724
    [TestCase("peptides were labelled with 12-plex DiLeu reagents", "dileu_labelling")]
    public void TopDownAndDiLeuWaitForTheirProfiles(string text, string capability)
    {
        var r = TestSupport.Record("PXD000020", "Liver in type 2 diabetes", text, instruments: new[] { "Q Exactive HF" }, files: new[] { "a.raw" });
        var route = Router.Assign(r.Accession, AcquisitionClassifier.Classify(r), Relevance.Evaluate(r, Q().Relevance), Q(), Profiles);
        Assert.That((route.Kind, route.Reason), Is.EqualTo((RouteKind.WaitingOnCapability, capability)));
    }

    // On 795 real records, PRIDE's "Top-down proteomics" keyword sat on 25 bottom-up deposits (PXD077298, PXD052189, ...).
    [Test]
    public void ThePrideKeywordTopDownProteomicsAloneIsNotEnough()
    {
        var r = TestSupport.Record("PXD000022", "Liver in type 2 diabetes", "digested with trypsin; searched with X! Tandem", instruments: new[] { "Q Exactive HF" }, files: new[] { "a.raw" });
        r.Keywords.Add("Top-down proteomics");
        Assert.That(AcquisitionClassifier.Classify(r).TopDown, Is.False);
    }

    [TestCase("top-down control of feeding by the hypothalamus")]
    [TestCase("a top-down approach to rank candidate genes")]
    [TestCase("leucine and isoleucine were not distinguished")]
    public void WordsThatOnlyResembleTopDownOrDiLeuAreSearched(string text)
    {
        var r = TestSupport.Record("PXD000021", "Liver in type 2 diabetes", text, instruments: new[] { "Q Exactive HF" }, files: new[] { "a.raw" });
        var a = AcquisitionClassifier.Classify(r);
        Assert.That((a.TopDown, a.Labelling), Is.EqualTo((false, Labelling.LabelFree)));
    }

    [Test]
    public void TheHupoHippTagAloneIsEnough()
    {
        var r = TestSupport.Record("PXD000018", "Liver in type 2 diabetes", "senescent cells", instruments: new[] { "Q Exactive HF" }, files: new[] { "a.raw" });
        r.ProjectTags.Add("Human immuno-peptidome project (hupo-hipp) (b/d-hpp)");
        var a = AcquisitionClassifier.Classify(r);
        Assert.That((a.NonspecificCleavage, a.Evidence), Is.EqualTo((true, "project tag: Human immuno-peptidome project (hupo-hipp) (b/d-hpp)")));
    }

    // Proteome biology that names MHC/HLA, and the other senses of "nonspecific", stay searchable.
    [TestCase("MHC class I expression was increased in senescent cells")]
    [TestCase("HLA-B27 transgenic rats develop spondyloarthritis")]
    [TestCase("nonspecific binding was blocked with 5% BSA")]
    [TestCase("unspecific binding to the beads was removed by washing")]
    [TestCase("the phosphopeptidome was enriched with TiO2")]
    [TestCase("proteins were digested with trypsin (enzyme: Trypsin/P, 2 missed cleavages)")]
    public void WordsThatOnlyResembleNonTrypticPeptidesAreSearched(string text)
    {
        var r = TestSupport.Record("PXD000019", "Liver in type 2 diabetes", text, instruments: new[] { "Q Exactive HF" }, files: new[] { "a.raw" });
        Assert.That(AcquisitionClassifier.Classify(r).NonspecificCleavage, Is.False);
    }

    [TestCase("Q Exactive HF", InstrumentClass.OrbitrapHcdOnly)]
    [TestCase("Orbitrap Exploris 480", InstrumentClass.OrbitrapHcdOnly)]
    [TestCase("Orbitrap Fusion Lumos", InstrumentClass.OrbitrapHybrid)]
    [TestCase("Orbitrap Astral", InstrumentClass.Astral)]
    [TestCase("timsTOF Pro", InstrumentClass.Timstof)]
    [TestCase("LTQ", InstrumentClass.ThermoLowRes)]
    [TestCase("TripleTOF 6600", InstrumentClass.Sciex)]
    [TestCase("Synapt G2-Si", InstrumentClass.Waters)]
    [TestCase("something else", InstrumentClass.Unknown)]
    public void InstrumentsAreClassedAsTheAgingPipelineClassedThem(string instrument, InstrumentClass expected) =>
        Assert.That(AcquisitionClassifier.ClassifyInstrument(new[] { instrument }), Is.EqualTo(expected));

    [Test]
    public void EnrichmentUsesTheFirstMatchingKindInDataRepoOrder()
    {
        // A TurboID capture IS a streptavidin pulldown; proximity labelling must win over affinity purification.
        var r = TestSupport.Record("PXD000017", "LAMP1-TurboID proximity labelling", "streptavidin pulldown of biotinylated proteins");
        Assert.That(AcquisitionClassifier.Classify(r).Enrichment, Is.EqualTo("proximity_labelling"));
        Assert.That(AcquisitionClassifier.Classify(TestSupport.Record("PXD000018", "Whole proteome")).Enrichment, Is.EqualTo("none"));
    }

    // PXR-A88 (aging 082): the two acetylomes screened as whole proteomes, in their own words, and acetyl phrases that
    // name no enrichment.
    [TestCase("MS sample preparation and acetyl-lysine enrichment", "", "acetyl")]
    [TestCase("Lysates were digested and enriched for acetylated peptides using a specific antibody", "", "acetyl")]
    [TestCase("", "The mammalian longevity associated acetylome", "acetyl")]
    [TestCase("Peptides were captured with anti-acetyllysine antibody beads", "", "acetyl")]
    [TestCase("Succinyl-lysine enrichment with PTMScan beads", "", "succinyl")]
    [TestCase("Acetyl (Protein N-term) and oxidation (M) were set as variable modifications", "", "none")]
    [TestCase("GO enrichment of acetylated proteins was tested", "", "none")]
    public void AcylLysineCapturesAreScreenedAsEnrichments(string protocol, string description, string expected) =>
        Assert.That(AcquisitionClassifier.Classify(TestSupport.Record("PXD000019", "Liver", description, protocol: protocol)).Enrichment,
            Is.EqualTo(expected));

    // v0.4.17 (aging 108, PXR-A107): PXD038718, a FLAG/HA immunoprecipitation, was screened glyco: "lectin" inside
    // "collecting", and glyco comes before immunoprecipitation. Lectin now counts only as a word.
    [TestCase("Nuclear extracts were immunoprecipitated with anti-FLAG M2 resin; immunoprecipitation using HA was performed by collecting the FLAG peptide eluate", "immunoprecipitation")]
    [TestCase("immunoprecipitation of the complex, selecting bands and reflecting the input", "immunoprecipitation")]
    [TestCase("Glycopeptides were captured by lectin affinity enrichment", "glyco")]
    [TestCase("N-glycoproteins were enriched by affinity capture with lectins (ConA, WGA)", "glyco")]
    public void LectinCountsOnlyAsAWord(string protocol, string expected)
    {
        var a = AcquisitionClassifier.Classify(TestSupport.Record("PXD000020", "Brain", protocol: protocol));
        Assert.That(a.Enrichment, Is.EqualTo(expected));
        Assert.That(a.EnrichmentEvidence, Does.Contain(expected == "glyco" ? "lectin" : "immunoprecipitat"));
    }

    // v0.4.17: an enrichment's log line and manifest note quoted the acquisition call's evidence, which is empty for nearly
    // every enriched deposit ("searching and annotating: ......"). The enrichment now carries its own words.
    [Test]
    public void AnEnrichmentQuotesTheWordsThatMadeIt()
    {
        var ip = AcquisitionClassifier.Classify(TestSupport.Record("PXD000021", "Npas4 interactors", protocol: "Proteins were immunoprecipitated with anti-FLAG M2 resin"));
        Assert.That((ip.Enrichment, ip.Evidence), Is.EqualTo(("immunoprecipitation", (string?)null)), "the acquisition evidence is unchanged: nothing to say");
        Assert.That(ip.EnrichmentEvidence, Does.Contain("immunoprecipitated with anti-FLAG"));
        // Enriched, but no kind names it: "other", quoting the words that said enriched.
        var other = AcquisitionClassifier.Classify(TestSupport.Record("PXD000022", "Mitochondria", protocol: "followed by organelle isolation on a density gradient"));
        Assert.That(other.Enrichment, Is.EqualTo("other"));
        Assert.That(other.EnrichmentEvidence, Does.Contain("organelle isolation"));
        Assert.That(AcquisitionClassifier.Classify(TestSupport.Record("PXD000023", "Whole proteome")).EnrichmentEvidence, Is.Null);
    }

    [Test]
    public void MsFilesAreCountedByType()
    {
        var counts = AcquisitionClassifier.CountMsFiles(new[] { "a.raw", "B.RAW", "c.d.zip", "d.mzML", "e.txt", "f.d" });
        Assert.That(counts, Is.EquivalentTo(new Dictionary<string, int> { [".raw"] = 2, [".d.zip"] = 1, [".mzml"] = 1, [".d"] = 1 }));
    }

    // G179: an SDRF's enrichment column in the screen's vocabulary. The cells are those of aging's curated sheets.
    [TestCase("no enrichment", "none")]
    [TestCase("None", "none")]
    [TestCase("enrichment of phosphorylated protein", "phospho")]
    [TestCase("K-epsilon-GG remnant peptide immunoaffinity enrichment (PTMScan HS Ubiquitin/SUMO Remnant Motif kit)", "ubiquitin_GG")]
    [TestCase("enrichment of acetylated protein", "acetyl")]
    [TestCase("acetyl-lysine enrichment", "acetyl")]
    [TestCase("enrichment of succinylated protein", "succinyl")]
    [TestCase("enrichment of glycosylated protein", "glyco")]
    [TestCase("streptavidin affinity purification of ER-BioID-HA biotinylated proteins", "proximity_labelling")]
    [TestCase("NT=enrichment of biotinylated protein;AC=EFO:0000000", "affinity_purification")]
    [TestCase("enrichment of lipofuscin granules", "other")]
    public void AnSdrfsEnrichmentIsReadInTheScreensVocabulary(string cell, string kind)
    {
        var said = AcquisitionClassifier.EnrichmentStated(EnrichmentSheet(cell, cell));
        Assert.That(said!.Value.Kind, Is.EqualTo(kind));
        Assert.That(cell, Does.Contain(said.Value.Evidence));
    }

    [Test]
    public void AnSdrfThatDoesNotSayOneEnrichmentForEveryRowDecidesNothing()
    {
        Assert.That(AcquisitionClassifier.EnrichmentStated(EnrichmentSheet("no enrichment", "enrichment of phosphorylated protein")), Is.Null, "two kinds");
        Assert.That(AcquisitionClassifier.EnrichmentStated(EnrichmentSheet("no enrichment", "not available")), Is.Null, "one row not known");
        Assert.That(AcquisitionClassifier.EnrichmentStated(EnrichmentSheet("no enrichment", "")), Is.Null, "one row empty");
        Assert.That(AcquisitionClassifier.EnrichmentStated(new Readers.SdrfDocument(TestSupport.WriteFile(TestSupport.TempDir(), "none.sdrf.tsv",
            "source name\tcomment[data file]\ns1\ta.raw\n"))), Is.Null, "no such column");
    }

    private static Readers.SdrfDocument EnrichmentSheet(params string[] cells) => new(TestSupport.WriteFile(TestSupport.TempDir(), "e.sdrf.tsv",
        $"source name\t{AcquisitionClassifier.SdrfEnrichmentColumn}\tcomment[data file]\n" + string.Concat(cells.Select((c, i) => $"s{i}\t{c}\trun{i}.raw\n"))));
}
