using System.IO.Compression;
using System.Text;
using PXReprise.Bundle;
using PXReprise.Catalog;
using PXReprise.DataCli;
using PXReprise.Ingest;
using PXReprise.Mcp;
using PXReprise.Runner;

namespace PXReprise.Data.Tests;

/// <summary>Protein names (aging REQ-DATAREPO-10): read from each searched database by <c>datarepo.protein_names</c>, served in
/// <c>protein_names</c>, and matched by <c>datarepo_search</c>. The names are UniProt's own, put on the fixture database's entries.</summary>
[TestFixture]
public class ProteinNamesTests
{
    private static readonly Dictionary<string, object?> StandInInstall = new()
    {
        ["distribution"] = "datarepo", ["version"] = "test", ["source"] = "test-stand-in", ["commit"] = "0",
    };

    private const string Human = "<organism><name type=\"scientific\">Homo sapiens</name><name type=\"common\">Human</name><dbReference type=\"NCBI Taxonomy\" id=\"9606\"/></organism>";

    /// <summary>What each fixture entry is given: names in every form UniProt writes them.</summary>
    private static readonly Dictionary<string, string> Named = new()
    {
        ["P04406"] = """
            <accession>Q00000</accession><name>G3P_HUMAN</name>
            <protein><recommendedName><fullName evidence="1">Glyceraldehyde-3-phosphate   dehydrogenase</fullName><shortName>GAPDH</shortName><ecNumber>1.2.1.12</ecNumber></recommendedName>
            <alternativeName><fullName>Peptidyl-cysteine S-nitrosylase GAPDH</fullName></alternativeName></protein>
            <gene><name type="primary">GAPDH</name><name type="synonym">GAPD</name><name type="ORF">CDABP0047</name></gene>
            """ + Human,
        ["P05141"] = """
            <protein><recommendedName><fullName>Microtubule-associated protein tau</fullName></recommendedName><alternativeName><fullName>Paired helical filament-tau</fullName><shortName>PHF-tau</shortName></alternativeName>
            <cdAntigenName>CD999</cdAntigenName><innName>Inn name</innName>
            <component><recommendedName><fullName>Amyloid-beta protein 42</fullName><shortName>Abeta42</shortName></recommendedName><cdAntigenName>Piece antigen</cdAntigenName></component>
            <domain><recommendedName><fullName>A domain name</fullName></recommendedName></domain></protein>
            """ + Human + Human,
        ["P04843"] = "<protein><submittedName><fullName>Taurine transporter</fullName></submittedName></protein>",
        ["P04844"] = "<protein><recommendedName><fullName>Glutaurine peroxidase IL-6</fullName></recommendedName></protein>",
    };

    private string _root = "";
    private string Store => Path.Combine(_root, "store");
    private string ManifestPath => Path.Combine(_root, "data", "manifest.yaml");
    private string Database => Path.Combine(_root, "data", "work_root", "db", "test_human.xml");

    [SetUp]
    public void MakeScratch() => Directory.CreateDirectory(_root = Path.Combine(Path.GetTempPath(), "datarepo-names-" + Guid.NewGuid().ToString("N")));

    [TearDown]
    public void RemoveScratch()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private BundleRef IngestWithNames(bool named = true)
    {
        foreach (var file in Directory.EnumerateFiles(DataPaths.Instance, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(_root, "data", Path.GetRelativePath(DataPaths.Instance, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }
        var before = BundleWriter.Sha256File(Database);
        var text = File.ReadAllText(Database, Encoding.UTF8);
        if (named)
            foreach (var (accession, xml) in Named)
            {
                var anchor = $"<accession>{accession}</accession>\n";
                Assert.That(text, Does.Contain(anchor), accession);
                text = text.Replace(anchor, anchor + xml + "\n", StringComparison.Ordinal);
            }
        // An entry that the search's results do not list.
        if (named)
            text = text[..text.LastIndexOf("</entry>", StringComparison.Ordinal)] + "</entry>\n<entry>\n<accession>Q9BYP8</accession>\n<protein><recommendedName><fullName>Keratin-associated protein 17-1"
                + "</fullName></recommendedName></protein>\n" + Human + "\n<sequence>MCGSYYGNYYGK</sequence>\n" + text[text.LastIndexOf("</entry>", StringComparison.Ordinal)..];
        File.WriteAllBytes(Database, Encoding.UTF8.GetBytes(text));
        var provenance = Path.Combine(_root, "data", "work_root", "run_test", "PXD999999", "04_search", "provenance.json");
        File.WriteAllText(provenance, File.ReadAllText(provenance).Replace(before, BundleWriter.Sha256File(Database), StringComparison.Ordinal));
        return BundleRef.Load(Ingester.Ingest(ManifestPath, "PXD999999", Store, rules: IngestRules.Current).BundlePath);
    }

    private static RunResult Read(string store, BundleRef bundle) => ProteinNamesEngine.Run(store, [bundle], new Dictionary<string, string>(), StandInInstall);

    private string Build(BundleRef bundle, string name)
    {
        var (artefacts, checks) = CatalogBuilder.SelectArtefacts(Store, [bundle]);
        var coverage = checks.Single(c => c.Name.StartsWith("datarepo.protein_names coverage", StringComparison.Ordinal));
        Assert.That(coverage.Detail is null, Is.EqualTo(artefacts.Any(a => a.Engine == "datarepo.protein_names")), "a database with no names is named");
        return CatalogBuilder.BuildCatalog([bundle], Path.Combine(_root, name), instance: Manifest.Load(ManifestPath).Instance, artefacts: artefacts, engineChecks: checks).Path;
    }

    private static List<Dictionary<string, object?>> Hits(CatalogServer server, string query) =>
        ((Dictionary<string, object?>)server.Search(query, "protein")["hits"]!).GetValueOrDefault("protein") as List<Dictionary<string, object?>> ?? [];

    private static string[] Found(CatalogServer server, string query) => Hits(server, query).Select(h => (string)h["protein_accession"]!).ToArray();

    [Test]
    public void EveryNameOfAnEntryIsReadWithItsKind()
    {
        IngestWithNames();
        var names = ProteinNamesEngine.Read(Database);
        string[] Of(string accession) => names.Where(n => n.Accession == accession).Select(n => $"{n.Kind}: {n.Name}").ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(Of("P04406"), Is.EqualTo(new[]
            {
                "recommended: Glyceraldehyde-3-phosphate dehydrogenase", "short: GAPDH", "alternative: Peptidyl-cysteine S-nitrosylase GAPDH",
                "gene: GAPDH", "gene_synonym: GAPD", "gene_locus: CDABP0047",
            }), "the EC number is no name");
            Assert.That(Of("P05141"), Is.EqualTo(new[]
            {
                "recommended: Microtubule-associated protein tau", "alternative: Paired helical filament-tau", "short: PHF-tau", "cd_antigen: CD999", "alternative: Inn name",
                "component: Amyloid-beta protein 42", "component: Abeta42", "component: Piece antigen", "domain: A domain name",
            }));
            Assert.That(Of("P04843"), Is.EqualTo(new[] { "submitted: Taurine transporter" }));
            Assert.That(names.Select(n => n.Accession).Distinct(), Is.EquivalentTo(Named.Keys.Append("Q9BYP8")), "the entry's first accession only");
            Assert.That(names.First(n => n.Accession == "P05141").Organism, Is.EqualTo("NCBITaxon:9606"));
            Assert.That(names.First(n => n.Accession == "P05141").OrganismName, Is.EqualTo("Homo sapiens"));
            Assert.That(names.First(n => n.Accession == "P04843").Organism, Is.Null);
            Assert.That(names.Select(n => n.Kind).Distinct().Except(CatalogBuilder.ProteinNameKinds), Is.Empty);
        });
    }

    [Test]
    public void AZippedDatabaseAndAFastaAreReadAndADamagedOneIsRefused()
    {
        const string entry = "<uniprot><entry><accession>P1</accession><protein><recommendedName><fullName>One</fullName></recommendedName></protein></entry>"
            + "<entry><accession>Random_P1</accession><protein><recommendedName><fullName>One</fullName></recommendedName></protein></entry>"
            + "<entry><protein><recommendedName><fullName>No accession</fullName></recommendedName></protein></entry></uniprot>";
        var zipped = Path.Combine(_root, "a.xml.gz");
        using (var gz = new GZipStream(File.Create(zipped), CompressionMode.Compress)) gz.Write(Encoding.UTF8.GetBytes(entry));
        var fasta = Path.Combine(_root, "a.fasta");
        File.WriteAllText(fasta, ">sp|P10636|TAU_HUMAN Microtubule-associated protein tau OS=Homo sapiens OX=9606 GN=MAPT PE=1 SV=5\nMAEPRQEFEVMEDHAGTYGLGDRK\n");
        var broken = Path.Combine(_root, "broken.xml");
        File.WriteAllText(broken, entry[..100]);
        Assert.Multiple(() =>
        {
            Assert.That(ProteinNamesEngine.Read(zipped).Single(), Is.EqualTo(new ProteinName("P1", null, null, "One", "recommended")), "a shuffled partner's names are its target's");
            Assert.That(ProteinNamesEngine.Read(fasta).Select(n => $"{n.Accession} {n.Kind}: {n.Name}"),
                Is.EqualTo(new[] { "P10636 recommended: Microtubule-associated protein tau", "P10636 gene: MAPT" }));
            Assert.That(() => ProteinNamesEngine.Read(broken), Throws.TypeOf<RunnerException>().With.Message.Contains("not a readable XML database"));
        });
    }

    [Test]
    public void AProteinIsFoundByAnyOfItsNames()
    {
        var bundle = IngestWithNames();
        var written = Read(Store, bundle).Written.Single();
        Assert.That(Read(Store, bundle).AlreadyDone.Single().ArtefactId, Is.EqualTo(written.ArtefactId));
        using var server = new CatalogServer(Build(bundle, "named.duckdb"));
        var tau = Hits(server, "tau");
        Assert.Multiple(() =>
        {
            Assert.That(tau.Select(h => h["protein_accession"]), Is.EqualTo(new[] { "P05141", "P04843" }),
                "the whole word first, then a word that starts with it; never the middle of one (Glutaurine)");
            Assert.That(tau[0]["protein_name"], Is.EqualTo("Microtubule-associated protein tau"));
            Assert.That(tau[0]["matched_name"], Is.EqualTo("PHF-tau"), "the shortest name that matched");
            Assert.That(tau[0]["organism_name"], Is.EqualTo("Homo sapiens"));
            Assert.That(tau[0]["matched_name_kind"], Is.EqualTo("short"));
            Assert.That(tau[1]["protein_name"], Is.EqualTo("Taurine transporter"), "an unreviewed entry's submitted name is its main one");
            Assert.That(Found(server, "τ"), Is.EqualTo(new[] { "P05141", "P04843" }), "a Greek letter as UniProt spells it");
            Assert.That(Found(server, "amyloid beta"), Is.EqualTo(new[] { "P05141" }), "a peptide cut from the protein");
            Assert.That(Found(server, "IL6"), Is.EqualTo(new string[0]), "a name that only contains the query is matched by its words");
            Assert.That(Found(server, "phftau"), Is.EqualTo(new[] { "P05141" }), "a whole name, its punctuation aside");
            Assert.That(Found(server, "dehydrogenase glyceraldehyde"), Is.EqualTo(new[] { "P04406" }), "the words in any order");
            Assert.That(Found(server, "oxidase"), Is.Empty);
            Assert.That(Found(server, "P04406"), Is.EqualTo(new[] { "P04406" }));
            Assert.That(Found(server, "%"), Is.Empty, "nothing to match on");
        });
        var never = Hits(server, "keratin associated protein 17").Single();
        Assert.That(new[] { never["protein_accession"], never["protein_name"], never["organism"], never["n_datasets"] },
            Is.EqualTo(new object?[] { "Q9BYP8", "Keratin-associated protein 17-1", "NCBITaxon:9606", 0L }), "in the database, and in no dataset");
        Assert.That(((List<Dictionary<string, object?>>)server.Search("keratin associated protein 17", "protein")["searched"]!)[0]["note"], Does.Contain("searched for and not found"));
        var searched = ((List<Dictionary<string, object?>>)server.Search("tau", "protein")["searched"]!);
        Assert.That(searched.Select(s => s["source"]), Is.EqualTo(new[] { "protein_index", "protein_names" }));
        var main = (List<object?>)server.Sql("SELECT count(*), count(DISTINCT accession), min(n_databases) FROM protein_names WHERE is_main")["rows"]!;
        Assert.That((List<object?>)main.Single()!, Is.EqualTo(new object?[] { 5L, 5L, 1L }), "one main name per protein");
    }

    [Test]
    public void ACatalogWithoutNamesSaysTheyWereNeverRead()
    {
        var bundle = IngestWithNames(named: false);
        Assert.That(() => Read(Store, bundle), Throws.TypeOf<RunnerException>().With.Message.Contains("no entry of this database has a name"));
        using var server = new CatalogServer(Build(bundle, "none.duckdb"));
        var source = ((List<Dictionary<string, object?>>)server.Search("tau", "protein")["searched"]!).Single();
        Assert.That(source["note"], Does.Contain("were not read").And.Contain("never searched"));
        Assert.That(Found(server, "P04406"), Is.EqualTo(new[] { "P04406" }));
    }

    [Test]
    public void WhatIsNotAllowedIsRefused()
    {
        var bundle = IngestWithNames();
        Assert.Multiple(() =>
        {
            Assert.That(() => ProteinNamesEngine.Run(Store, [bundle], new Dictionary<string, string> { ["x"] = "y" }, StandInInstall),
                Throws.TypeOf<RunnerException>().With.Message.Contains("takes no --input"));
            Assert.That(() => ProteinNamesEngine.Run(Store, [], new Dictionary<string, string>(), StandInInstall), Throws.TypeOf<RunnerException>());
            Assert.That(() => RunCommand.Run(["datarepo.protein_names", "PXD999999", "--store", Store]), Throws.TypeOf<RunnerException>().With.Message.Contains("development build"));
        });
        File.AppendAllText(Database, "\n");
        Assert.That(() => Read(Store, bundle), Throws.TypeOf<RunnerException>().With.Message.Contains("now hashes to"));
    }
}
