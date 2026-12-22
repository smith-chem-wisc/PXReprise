using PXReprise.Config;
using PXReprise.Discovery;
using PXReprise.Search;
using UsefulProteomicsDatabases;
using CvParam = MzLibUtil.CvParam;

namespace PXReprise.Tests;

/// <summary>
/// D110 (the user, 2026-12-09: "add the protease specific mods to the gptmd step so that we can see uquitination. That is
/// when it is appropriate (i.e. matches the protease)"): a profile's <c>[protease_mods]</c> gives GPTMD a protease's own
/// remnant modifications only for a deposit that protease cut. label-free-dda@1 to @17 offered ubiquitin's trypsin GG to
/// every deposit. GG on K is two carbamidomethyls on one lysine by formula, so a GG offer names the alkylating reagent.
/// </summary>
public class ProteaseModsTests
{
    private const string Gg = SearchStage.UbiquitinGg;
    private const string Sumo1 = "AspN Digested\tDVIEVYQEQTGG (SUMO-1 Site human) on K";
    private const string Sumo23 = "AspN Digested\tDVFQQQTGG (SUMO-2/3 Site human) on K";

    private static IReadOnlyDictionary<string, Profile> All => ProfileLoader.LoadDirectory(TestSupport.ProfilesDir);

    private static DepositChemistry Chem(string protease, IReadOnlyDictionary<string, string>? perFile = null,
        string? alkylationEvidence = "alkylated with iodoacetamide", string alkylationSource = ChemistrySource.ProtocolText) =>
        new(new(perFile is null ? protease : "multiple", ChemistrySource.ProtocolText, protease), perFile,
            new("Carbamidomethyl", alkylationSource, alkylationEvidence), new[] { new CysMod("Carbamidomethyl", "UNIMOD:4", true) },
            new("label_free", ChemistrySource.Default), null);

    private static PrideProject Project(string protocol) => new()
    {
        Accession = "PXD000901", Title = "t", SampleProcessingProtocol = protocol,
        IdentifiedPTMStrings = new List<CvParam>(), QuantificationMethods = new List<CvParam>(),
    };

    private static List<string> Settings(string name) => File.ReadAllLines(Path.Combine(TestSupport.ProfilesDir, name))
        .Select(l => System.Text.RegularExpressions.Regex.Replace(l, @"\s+#.*$", "").TrimEnd())
        .Where(l => l.Length > 0 && !l.StartsWith('#'))
        .Where(l => !System.Text.RegularExpressions.Regex.IsMatch(l, @"^(id|version|description) = "))
        .ToList();

    /// <summary>@18 is @17 with GG moved out of gptmd_extra_mods into [protease_mods]: lines, not parsed fields, so a key
    /// the Profile record does not carry is compared too.</summary>
    [Test]
    public void LabelFreeDda18IsAt17WithTheGgMovedIntoProteaseMods()
    {
        const string oldExtra = "gptmd_extra_mods = [\"Trypsin Digested\\tGG (Ubiquitination Site) on K\", \"Less Common\\tFormylation on S\", \"Less Common\\tFormylation on T\"]";
        const string newExtra = "gptmd_extra_mods = [\"Less Common\\tFormylation on S\", \"Less Common\\tFormylation on T\"]";
        var eighteen = Settings("label-free-dda-18.toml");
        int at = eighteen.IndexOf("[protease_mods]");
        Assert.That(at, Is.GreaterThan(0), "@18 has the table");
        int end = eighteen.FindIndex(at + 1, l => l.StartsWith('['));
        var table = eighteen.GetRange(at, end - at);
        Assert.That(table.Skip(1).Select(l => l[..l.IndexOf(" = ", StringComparison.Ordinal)]),
            Is.EqualTo(new[] { "trypsin", "\"Arg-C\"", "\"trypsin+Glu-C\"", "\"trypsin+chymotrypsin\"", "\"Asp-N\"" }));
        Assert.That(eighteen.Where((_, i) => i < at || i >= end), Is.EqualTo(Settings("label-free-dda-17.toml").Select(l => l == oldExtra ? newExtra : l)),
            "nothing else differs from @17");

        var (p18, p17) = (All["label-free-dda@18"], All["label-free-dda@17"]);
        Assert.Multiple(() =>
        {
            Assert.That(p17.ProteaseMods, Is.Null, "a released profile never changes");
            Assert.That(p17.GptmdExtraMods, Does.Contain(Gg));
            Assert.That(p18.GptmdExtraMods, Does.Not.Contain(Gg));
            Assert.That(p18.ProteaseMods!["Asp-N"], Is.EqualTo(new[] { Sumo1, Sumo23 }));
            Assert.That(p18.ProteaseMods.Where(kv => kv.Key != "Asp-N").SelectMany(kv => kv.Value), Is.All.EqualTo(Gg));
            Assert.That(All.Where(kv => kv.Value.ProteaseMods is not null).Select(kv => kv.Key), Is.EqualTo(new[] { "label-free-dda@18", "label-free-dda@19", "label-free-dda@20" }));
        });
    }

    [Test]
    public void TheRemnantsGoToGptmdOnlyForTheProteaseThatLeavesThem()
    {
        var p18 = All["label-free-dda@18"];
        Assert.That(SearchStage.ProteaseMods(p18, Chem("trypsin")).Select(m => m.ModId), Is.EqualTo(new[] { Gg }));
        Assert.That(SearchStage.ProteaseMods(p18, Chem("Asp-N")).Select(m => m.ModId), Is.EqualTo(new[] { Sumo1, Sumo23 }));
        foreach (string other in new[] { "Lys-C|P", "Glu-C", "chymotrypsin|P", "Lys-N", "elastase|P" })
            Assert.That(SearchStage.ProteaseMods(p18, Chem(other)), Is.Empty, $"{other} leaves no remnant MetaMorpheus names");
        Assert.That(SearchStage.ProteaseMods(All["label-free-dda@17"], Chem("Lys-C|P")), Is.Empty, "a profile without the table adds nothing");
        Assert.That(SearchStage.ProteaseMods(p18, null), Is.Empty);

        // The names the chemistry step writes are the table's keys.
        var files = new[] { "a.raw" };
        Assert.That(SearchStage.ProteaseMods(p18, ChemistryDetector.Detect(Project("digested with Asp-N overnight"), null, null, files)).Select(m => m.ModId),
            Is.EqualTo(new[] { Sumo1, Sumo23 }));
        Assert.That(SearchStage.ProteaseMods(p18, ChemistryDetector.Detect(Project("digested with Lys-C overnight"), null, null, files)), Is.Empty);
        Assert.That(SearchStage.ProteaseMods(p18, ChemistryDetector.Detect(Project("no protocol"), null, null, files)).Select(m => m.ModId),
            Is.EqualTo(new[] { Gg }), "trypsin by default");

        // Several proteases, file by file: the union (one GPTMD list per search), each with the proteases that bring it.
        var mixed = SearchStage.ProteaseMods(p18, Chem("multiple", new Dictionary<string, string> { ["a.raw"] = "Asp-N", ["b.raw"] = "trypsin", ["c.raw"] = "Arg-C", ["d.raw"] = "trypsin" }));
        Assert.That(mixed.Select(m => (m.ModId, string.Join(",", m.Proteases))),
            Is.EqualTo(new[] { (Gg, "Arg-C,trypsin"), (Sumo1, "Asp-N"), (Sumo23, "Asp-N") }));
    }

    [Test]
    public void AGgOfferOnACarbamidomethylatedDepositNamesTheReagentUnlessItIsChloroacetamide()
    {
        var p18 = All["label-free-dda@18"];
        var gg = SearchStage.ProteaseMods(p18, Chem("trypsin"));
        Assert.That(SearchStage.GgOnACarbamidomethylDeposit(gg, Chem("trypsin")), Does.Contain("reagent: iodoacetamide").And.Contain("C4H6N2O2"));
        Assert.That(SearchStage.GgOnACarbamidomethylDeposit(gg, Chem("trypsin", alkylationEvidence: null, alkylationSource: ChemistrySource.Default)),
            Does.Contain("reagent: not stated"));
        Assert.That(SearchStage.GgOnACarbamidomethylDeposit(gg, Chem("trypsin", alkylationEvidence: "2-chloroacetamide (CAA)")), Is.Null,
            "chloroacetamide makes far less of the double adduct");
        Assert.That(SearchStage.GgOnACarbamidomethylDeposit(gg, Chem("trypsin") with { Alkylation = new("Nethylmaleimide", ChemistrySource.ProtocolText, "NEM") }),
            Is.Null, "no carbamidomethyl, no double adduct");
        Assert.That(SearchStage.GgOnACarbamidomethylDeposit(SearchStage.ProteaseMods(p18, Chem("Asp-N")), Chem("Asp-N")), Is.Null, "no GG offered");

        // The chemistry record names the reagent in words for every search (state, chemistry.json, provenance).
        Assert.That(SearchStage.Chemistry(Chem("trypsin"))["alkylation_reagent"]!.GetValue<string>(), Is.EqualTo("iodoacetamide"));
        Assert.That(SearchStage.Chemistry(Chem("trypsin", alkylationEvidence: "chloroacetamide"))["alkylation_reagent"]!.GetValue<string>(), Is.EqualTo("chloroacetamide"));
    }

    private const string Minimal = """
        id = "test-dda"
        version = 1
        [accepts]
        acquisition = ["dda"]
        [engine]
        metamorpheus = "1.1.16"
        tasks = ["Calibration", "Gptmd", "Search"]
        chemistry = "deposit"
        gptmd_extra_mods = ["Less Common\tFormylation on S"]
        gptmd_drop_mods = ["Common Biological\tMalonylation on K"]
        [protease_mods]
        trypsin = ["Trypsin Digested\tGG (Ubiquitination Site) on K"]
        "trypsin+Glu-C" = ["Trypsin Digested\tGG (Ubiquitination Site) on K"]
        [databases.human]
        proteome = "proteome.xml"
        taxon = 9606
        [contaminants]
        panel = "MetaMorpheusContaminants.xml"
        [quant]
        method = "flashlfq"
        mbr = true
        [deposit]
        max_files = 60
        [qc]
        ms2_analyzer = "orbitrap"
        """;

    [Test]
    public void AProteaseModsTableIsReadWithARealTabAndRefusedWhereItCouldNeverWork()
    {
        string dir = TestSupport.TempDir();
        string lists = Directory.CreateDirectory(Path.Combine(dir, "lists")).FullName;
        File.Copy(Path.Combine(TestSupport.ProfilesDir, "lists", CustomProteases.FileName), Path.Combine(lists, CustomProteases.FileName));
        var p = ProfileLoader.Load(TestSupport.WriteFile(dir, "p.toml", Minimal));
        Assert.That(p.ProteaseMods!.Keys, Is.EqualTo(new[] { "trypsin", "trypsin+Glu-C" }), "a custom protease from the profile's own lists");
        Assert.That(p.ProteaseMods["trypsin"], Is.EqualTo(new[] { Gg }));

        string Error(string from, string to)
        {
            Assert.That(Minimal.Contains(from, StringComparison.Ordinal), Is.True, $"the minimal profile holds {from}");
            return Assert.Throws<ConfigException>(() => ProfileLoader.Load(TestSupport.WriteFile(dir, "p.toml", Minimal.Replace(from, to))))!.Message;
        }
        Assert.Multiple(() =>
        {
            Assert.That(Error("chemistry = \"deposit\"", ""), Does.Contain("needs engine.chemistry = \"deposit\""));
            Assert.That(Error("\"trypsin+Glu-C\" =", "\"trypsine\" ="), Does.Contain("'trypsine' is not a protease the chemistry writes"));
            Assert.That(Error("trypsin = [\"Trypsin Digested\\tGG", "trypsin = [\"Trypsin Digested GG"), Does.Contain("is not \"<category>\\t<IdWithMotif>\""));
            Assert.That(Error("[\"Less Common\\tFormylation on S\"]", "[\"Trypsin Digested\\tGG (Ubiquitination Site) on K\"]"),
                Does.Contain("engine.gptmd_extra_mods both name"));
            Assert.That(Error("[\"Common Biological\\tMalonylation on K\"]", "[\"Trypsin Digested\\tGG (Ubiquitination Site) on K\"]"),
                Does.Contain("engine.gptmd_drop_mods both name"));
        });
        // Without a Gptmd task (and so without the drops, which need one too) the table has nowhere to go.
        string noGptmd = Minimal.Replace("\"Calibration\", \"Gptmd\", \"Search\"", "\"Calibration\", \"Search\"").Replace("gptmd_drop_mods = [\"Common Biological\\tMalonylation on K\"]", "");
        Assert.That(Assert.Throws<ConfigException>(() => ProfileLoader.Load(TestSupport.WriteFile(dir, "p.toml", noGptmd)))!.Message, Does.Contain("no Gptmd task"));
    }
}
