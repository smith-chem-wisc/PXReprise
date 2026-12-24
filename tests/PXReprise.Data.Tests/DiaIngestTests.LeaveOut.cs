using PXReprise.Bundle;
using PXReprise.Catalog;
using PXReprise.Ingest;
using PXReprise.Ingest.Sources;
using PXReprise.Mcp;
using PXReprise.Site;

namespace PXReprise.Data.Tests;

/// <summary>A DIA dataset served without its protein groups (PXR-R98): the manifest's <c>leave_out</c>, and what a reader is told
/// instead of a 0.</summary>
public partial class DiaIngestTests
{
    private const string Reason = "no protein parsimony for DIA yet";
    private const string LeaveOutGroups = $"    leave_out:\n      protein_groups: {Reason}\n";

    private IngestResult? _without;

    /// <summary>The same search, ingested with its groups left out, into its own store.</summary>
    private IngestResult WithoutGroups() => _without ??= Ingest(Build(f =>
    {
        f.LeaveOut = LeaveOutGroups;
        Names(f);
    }));

    /// <summary>Adds entries named as a real UniProt XML names them: a target the search found, a contaminant, and an accession that the two
    /// databases name differently.</summary>
    private static void Names(Folder f)
    {
        static void Entry(string path, string accession, string inner) =>
            Write(path, File.ReadAllText(path).Replace("</uniprot>",
                $"<entry dataset=\"Swiss-Prot\"><accession>{accession}</accession>{inner}<sequence>MAAAAAAAAAK</sequence></entry>\n</uniprot>"));
        Entry(f.HumanDatabase, "P13073",
            "<gene><name type=\"primary\">COX4I1</name><name type=\"synonym\">COX4</name></gene>"
            + "<organism><name type=\"scientific\">Homo sapiens</name><name type=\"common\">Human</name><dbReference type=\"NCBI Taxonomy\" id=\"9606\"/></organism>");
        Entry(f.ContaminantDatabase, "P02769", "<gene/><gene><name/><name type=\"primary\"> ALB </name></gene><organism><name type=\"scientific\">Bos taurus</name></organism>");
        Entry(f.ContaminantDatabase, "Q2KJF1", "<gene><name type=\"primary\">A1BG</name></gene><organism><name type=\"scientific\">Bos taurus</name></organism>");
        Entry(f.HumanDatabase, "Q2KJF1", "<gene><name type=\"primary\">A1BG</name></gene><organism><name type=\"scientific\">Homo sapiens</name></organism>");
    }

    /// <summary>A DIA search's proteins take their own entries' taxon too (PXR-R100), and only then does the bundle's id move for it.</summary>
    [Test]
    public void ADiaProteinOfAnotherSpeciesIsItsOwn()
    {
        var mixed = Ingest(Build(f =>
        {
            Names(f);
            Write(f.HumanDatabase, File.ReadAllText(f.HumanDatabase).Replace("\"NCBI Taxonomy\" id=\"9606\"", "\"NCBI Taxonomy\" id=\"10090\""));
        }));
        var plain = Ingest(Build(Names));
        string? Organism(IngestResult r) => (string?)Table(r, "proteins").Single(p => Equals(p["protein_accession"], "P13073"))["organism"];
        bool Declared(IngestResult r) => File.ReadAllText(Path.Combine(r.BundlePath, BundleWriter.ManifestName)).Contains("\"entry_taxon\"", StringComparison.Ordinal);
        Assert.That((Organism(mixed), Declared(mixed)), Is.EqualTo(("NCBITaxon:10090", true)));
        Assert.That((Organism(plain), Declared(plain)), Is.EqualTo(("NCBITaxon:9606", false)));
    }

    private static string Id(IngestResult result) => Path.GetFileName(result.BundlePath);

    private static long Count(IngestResult result, string table) => result.RowCounts.GetValueOrDefault(table);

    [Test]
    public void GroupsLeftOutAreNotStoredAndTheReasonIsSaid()
    {
        var result = WithoutGroups();
        var full = Ingest(Build(Names));
        var finding = Finding(result, Dia.GroupsLeftOut);
        Assert.Multiple(() =>
        {
            Assert.That(Count(full, "protein_groups"), Is.GreaterThan(0), "the search wrote some");
            Assert.That(Count(result, "protein_groups"), Is.Zero);
            Assert.That(Table(result, "peptidoforms").Select(p => p["protein_group_id"]), Is.All.Null);
            foreach (var table in new[] { "precursors", "peptidoforms", "quant_values" })
                Assert.That(Count(result, table), Is.EqualTo(Count(full, table)).And.GreaterThan(0), table);
            Assert.That(finding["severity"], Is.EqualTo("info"), "it was asked for, so it is no warning");
            Assert.That((string)finding["message"]!, Does.Contain($"out of the bundle: {Reason}. "));
            Assert.That(Codes(result), Does.Not.Contain(Dia.GroupsMissing), "the search did write them");
            Assert.That(SourceRoles(result), Does.Not.Contain("dia_protein_groups"));
            Assert.That(SourceRoles(full), Does.Contain("dia_protein_groups"));
            Assert.That(result.Mismatches, Is.Empty);
        });
    }

    /// <summary>What reaches a row is in the id, and what does not is not.</summary>
    [Test]
    public void TheIdHoldsTheChoiceAndItsReasonAndNotTheFileLeftOut()
    {
        // One folder throughout: the provenance names it, so two folders never give one id.
        var f = Build();
        var manifest = File.ReadAllText(f.Manifest);
        string With(string leaveOut)
        {
            Write(f.Manifest, manifest + leaveOut);
            return Id(Ingest(f));
        }
        var (kept, left, otherReason, empty) =
            (With(""), With(LeaveOutGroups), With(LeaveOutGroups.Replace(Reason, "another reason")), With("    leave_out:\n"));
        File.Delete(f.ProteinGroups);
        Assert.Multiple(() =>
        {
            Assert.That(left, Is.Not.EqualTo(kept));
            Assert.That(otherReason, Is.Not.EqualTo(left), "the reason is a finding's text");
            Assert.That(empty, Is.EqualTo(kept), "an empty leave_out declares nothing");
            Assert.That(With(LeaveOutGroups), Is.EqualTo(left), "a file that is not read is not an input");
        });
    }

    /// <summary>Only the group table names genes and species, so leaving it out must not leave every protein nameless.</summary>
    [Test]
    public void AProteinsNamesComeFromTheSearchedDatabases()
    {
        var proteins = Table(WithoutGroups(), "proteins").ToDictionary(p => (string)p["protein_accession"]!);
        Assert.Multiple(() =>
        {
            Assert.That(proteins["P13073"]["gene"], Is.EqualTo("COX4I1"));
            Assert.That(proteins["P13073"]["organism_name"], Is.EqualTo("Homo sapiens"));
            Assert.That(proteins["P02769"]["gene"], Is.EqualTo("ALB"));
            Assert.That(proteins["P02769"]["organism_name"], Is.EqualTo("Bos taurus"), "a contaminant's species, which its taxon does not say");
            Assert.That(proteins["Q2KJF1"]["gene"], Is.EqualTo("A1BG"), "two databases that agree");
            Assert.That(proteins["Q2KJF1"]["organism_name"], Is.Null, "two that do not: neither is chosen");
            Assert.That(proteins.Values.Where(p => p["gene"] is null), Is.Not.Empty, "an entry that names no gene gets none");
        });
        Assert.That(Table(_ok, "proteins").Single(p => (string)p["protein_accession"]! == "P55072")["gene"], Is.EqualTo("VCP"), "with the groups, the search's own");
    }

    [TestCase("protein_groupz: x", "is not a part ('protein_groupz'). The parts are: protein_groups")]
    [TestCase("protein_groups: ''", "must be a non-empty reason, found an empty str")]
    [TestCase("protein_groups: 3", "must be a non-empty reason, found int")]
    public void ALeaveOutTheIngestDoesNotKnowIsRefused(string line, string message)
    {
        var f = Build(f => f.LeaveOut = $"    leave_out:\n      {line}\n");
        Assert.That(() => Manifest.Load(f.Manifest), Throws.TypeOf<ManifestException>().With.Message.Contains(message));
    }

    [Test]
    public void LeaveOutIsAMapOnADiaEntry()
    {
        var list = Build(f => f.LeaveOut = "    leave_out: [protein_groups]\n");
        var dda = Build(f => { f.LeaveOut = LeaveOutGroups; f.Acquisition = "DDA"; });
        Assert.Multiple(() =>
        {
            Assert.That(() => Manifest.Load(list.Manifest), Throws.TypeOf<ManifestException>().With.Message.Contains("leave_out must map a part"));
            Assert.That(() => Manifest.Load(dda.Manifest), Throws.TypeOf<ManifestException>().With.Message.Contains("for a DIA search, and the entry's acquisition is 'DDA'"));
            Assert.That(Manifest.Load(Build(f => f.LeaveOut = LeaveOutGroups).Manifest).Datasets[Accession].LeaveOut, Is.EqualTo(new[] { ("protein_groups", Reason) }));
        });
    }

    /// <summary>Both ways a DIA dataset has no groups read NULL, in both layouts. A 0 would be taken as a result.</summary>
    [TestCase(false, true)]
    [TestCase(true, true)]
    [TestCase(false, false)]
    public void AMissingGroupCountIsNullAndNeverZero(bool folder, bool leftOut)
    {
        var dia = BundleRef.Load((leftOut ? WithoutGroups() : Ingest(Build(f => File.Delete(f.ProteinGroups)))).BundlePath);
        var catalog = Catalog(folder, dia);
        var evidence = (long)One(catalog, "SELECT count(*) FROM protein_datasets WHERE n_peptidoforms > 0")!;
        var full = Catalog(folder, DiaBundle);
        Assert.Multiple(() =>
        {
            Assert.That(One(catalog, "SELECT n_protein_groups_1pct FROM dataset_overview"), Is.Null);
            Assert.That(One(catalog, "SELECT count(n_protein_groups) FROM protein_datasets"), Is.Zero);
            Assert.That(evidence, Is.GreaterThan(0L), "the peptides are still served");
            Assert.That(One(catalog, "SELECT count(*) FROM protein_index WHERE n_datasets_1pct = 1"), Is.EqualTo(evidence), "and still find their proteins");
            Assert.That(One(full, "SELECT n_protein_groups_1pct FROM dataset_overview"), Is.GreaterThan(0L));
            Assert.That(One(full, "SELECT count(*) FROM protein_datasets WHERE n_protein_groups IS NULL"), Is.Zero);
        });
    }

    [Test]
    public void TheSiteSaysGroupsAreNotIncludedAndCountsNoProteinsThere()
    {
        string Build(params BundleRef[] bundles)
        {
            var site = Path.Combine(Scratch("site"), "out");
            SiteGenerator.BuildSite(Catalog(false, bundles), site);
            return site;
        }
        string Index(string site) => File.ReadAllText(Path.Combine(site, "index.html"));
        static string Proteins(string html) => System.Text.RegularExpressions.Regex.Match(html, "Proteins identified</div><div class=\"tile-value\" title=\"([^\"]*)\"").Groups[1].Value;

        var mixed = Build(BundleRef.Load(WithoutGroups().BundlePath), Dda());
        var dda = Build(Dda());
        var page = File.ReadAllText(Path.Combine(mixed, "datasets", $"{Accession}.html"));
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(mixed, "datasets.json")))!["datasets"]!.AsArray();
        Assert.Multiple(() =>
        {
            Assert.That(page, Does.Contain("target precursors (its protein groups are not included); "));
            Assert.That(page, Does.Contain("<td>Protein groups at 1% FDR</td><td class=\"num\">not included</td>"));
            Assert.That(page, Does.Not.Contain("0 protein groups").And.Not.Contain("unknown protein groups"));
            Assert.That(json.Single(d => (string)d!["dataset_id"]! == Accession)!["n_protein_groups_1pct"], Is.Null);
            Assert.That(Proteins(Index(dda)), Is.Not.Empty);
            Assert.That(Proteins(Index(mixed)), Is.EqualTo(Proteins(Index(dda))), "the DDA dataset's proteins, and no more");
            Assert.That(Index(mixed), Does.Contain("leaves out 1 dataset without protein groups").And.Contain("not included"));
            Assert.That(Index(dda), Does.Not.Contain("without protein groups").And.Not.Contain("not included"));
        });
    }

    [Test]
    public void AnAnswerReadFromProteinGroupsNamesTheDatasetsWithNone()
    {
        const string key = "datasets_without_protein_groups";
        using var server = new CatalogServer(Catalog(false, BundleRef.Load(WithoutGroups().BundlePath), Dda()));
        using var full = new CatalogServer(Catalog(false, DiaBundle, Dda()));
        var answer = server.Sql("SELECT count(*) FROM protein_groups_1pct");
        Assert.Multiple(() =>
        {
            Assert.That(answer[key], Is.EqualTo(new[] { Accession }));
            Assert.That((string)answer[key + "_mean"]!, Does.Contain($"{Accession} has none in this catalog").And.Contain("not evidence that a protein is absent"));
            Assert.That(server.Sql("SELECT count(*) FROM peptidoforms_1pct").ContainsKey(key), Is.False);
            Assert.That(full.Sql("SELECT count(*) FROM protein_groups_1pct").ContainsKey(key), Is.False);
        });
    }
}
