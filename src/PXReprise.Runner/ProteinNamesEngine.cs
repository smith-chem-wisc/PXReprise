using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using PXReprise.Bundle;
using PXReprise.Catalog;
using PXReprise.Ingest.Sources;
using UsefulProteomicsDatabases;

namespace PXReprise.Runner;

/// <summary>One name a database entry carries.</summary>
/// <param name="Organism">The entry's organism as <c>proteins.organism</c> gives it, <c>NCBITaxon:9606</c>; null where the database names no taxon.</param>
/// <param name="OrganismName">The organism's scientific name, as the database spells it.</param>
/// <param name="Kind">One of <see cref="CatalogBuilder.ProteinNameKinds"/>.</param>
public sealed record ProteinName(string Accession, string? Organism, string? OrganismName, string Name, string Kind);

/// <summary><c>datarepo.protein_names</c>: every name each searched target database gives its entries, one artefact per database file
/// (aging REQ-DATAREPO-10: a search for "tau" found nothing).</summary>
/// <remarks>
/// <para>The names are copied, and nothing is computed, so there is no other project's definition to cite; <see cref="DefinitionId"/> names
/// the reading rule only.</para>
/// <para>A UniProt XML is read here and not through mzLib, whose <c>Protein</c> holds the entry's first full name and its gene names, and no
/// alternative or short name: "p62" is only an alternative name of SQSTM1. Any other database is read through mzLib, with what it holds.
/// So the artefact id carries this reader's version and not mzLib's, and a new mzLib makes no database be read again.</para>
/// <para>A contaminant database is not read, as for GO and Reactome. An entrapment entry under the default identifier is left out: a
/// shuffled partner's names were copied from its target.</para>
/// </remarks>
public static class ProteinNamesEngine
{
    public const string Engine = PXReprise.Catalog.Runner.ProteinNames;

    /// <summary>The reading rule: which elements are names, and what each is called.</summary>
    public const string DefinitionId = "dataRepo:PROTEIN-NAMES v1";

    public const string Attribution =
        "The names are the searched database's. UniProt (https://www.uniprot.org/help/license): \"We have chosen to apply the Creative "
        + "Commons Attribution 4.0 International (CC BY 4.0) License to all copyrightable parts of our databases.\"";

    /// <summary>The artefact's table.</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<ColumnSpec>> Columns =
        new Dictionary<string, IReadOnlyList<ColumnSpec>>(StringComparer.Ordinal)
        {
            [CatalogBuilder.ProteinNamesTable] =
            [
                new("accession", ColumnType.String, false, false), new("organism", ColumnType.String, false, true),
                new("organism_name", ColumnType.String, false, true),
                new("name", ColumnType.String, false, false), new("name_kind", ColumnType.String, false, false),
            ],
        };

    /// <summary>What reaches a row besides the database: this reader.</summary>
    public static Dictionary<string, string> Release() => new(StringComparer.Ordinal) { ["protein_names_reader"] = "1" };

    /// <summary>Every name of every entry of one database file, each once, in the file's order.</summary>
    /// <exception cref="RunnerException">The file is not well-formed XML.</exception>
    public static List<ProteinName> Read(string path)
    {
        var lower = path.ToLowerInvariant();
        var names = lower.EndsWith(".xml", StringComparison.Ordinal) || lower.EndsWith(".xml.gz", StringComparison.Ordinal) ? ReadXml(path) : ReadFasta(path);
        return names.Where(n => !ProteinDbLoader.IsEntrapmentAccession(n.Accession)).Distinct().ToList();
    }

    private static List<ProteinName> ReadFasta(string path)
    {
        var names = new List<ProteinName>();
        foreach (var protein in ProteinDbLoader.LoadProteinFasta(path, generateTargets: true, DecoyType.None, false, out _, maxThreads: 1))
        {
            Add(names, protein.Accession, null, protein.Organism, protein.FullName, "recommended");
            foreach (var (type, name) in protein.GeneNames) Add(names, protein.Accession, null, protein.Organism, name, GeneKind(type));
        }
        return names;
    }

    private static List<ProteinName> ReadXml(string path)
    {
        var names = new List<ProteinName>();
        try
        {
            using var file = File.OpenRead(path);
            using Stream stream = path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase) ? new GZipStream(file, CompressionMode.Decompress) : file;
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { IgnoreComments = true, IgnoreWhitespace = true });
            while (reader.Read())
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "entry")
                    using (var entry = reader.ReadSubtree())
                        ReadEntry(entry, names);
        }
        catch (XmlException e)
        {
            throw new RunnerException($"{path}: not a readable XML database: {e.Message}");
        }
        return names;
    }

    /// <summary>One entry: its first accession, as mzLib takes it, and the names in its <c>protein</c> and <c>gene</c> elements. The rest,
    /// nearly all of the file, is skipped unread.</summary>
    private static void ReadEntry(XmlReader entry, List<ProteinName> names)
    {
        string? accession = null, organism = null, organismName = null;
        var found = new List<(string? Name, string Kind)>();
        entry.Read();
        entry.Read();
        while (!entry.EOF)
        {
            if (entry.NodeType != XmlNodeType.Element)
            {
                entry.Read();
                continue;
            }
            switch (entry.LocalName)
            {
                case "accession":
                    var text = ((XElement)XNode.ReadFrom(entry)).Value.Trim();
                    accession ??= text;
                    break;
                case "protein":
                    found.AddRange(NamesOf((XElement)XNode.ReadFrom(entry), null));
                    break;
                case "gene":
                    found.AddRange(((XElement)XNode.ReadFrom(entry)).Elements().Where(e => e.Name.LocalName == "name")
                        .Select(e => ((string?)e.Value, GeneKind((string?)e.Attribute("type")))));
                    break;
                case "organism":
                    // Read whether or not one is known: reading is what moves on to the next element.
                    var parts = ((XElement)XNode.ReadFrom(entry)).Elements().ToList();
                    organismName ??= parts.FirstOrDefault(e => e.Name.LocalName == "name" && (string?)e.Attribute("type") == "scientific")?.Value.Trim();
                    organism ??= parts.FirstOrDefault(e => e.Name.LocalName == "dbReference" && (string?)e.Attribute("type") == "NCBI Taxonomy")?.Attribute("id") is { } taxon
                        ? $"NCBITaxon:{taxon.Value.Trim()}" : null;
                    break;
                default:
                    entry.Skip();
                    break;
            }
        }
        if (string.IsNullOrEmpty(accession)) return;
        foreach (var (name, kind) in found) Add(names, accession, organism, organismName, name, kind);
    }

    /// <summary>The names under a <c>protein</c> element, or under one of its <c>component</c> or <c>domain</c> elements, whose names are of a
    /// piece of the protein and keep that kind.</summary>
    private static IEnumerable<(string? Name, string Kind)> NamesOf(XElement parent, string? part)
    {
        foreach (var element in parent.Elements())
            switch (element.Name.LocalName)
            {
                case "component" or "domain":
                    foreach (var name in NamesOf(element, element.Name.LocalName)) yield return name;
                    break;
                case "recommendedName" or "alternativeName" or "submittedName":
                    var whole = element.Name.LocalName[..^"Name".Length];
                    foreach (var name in element.Elements())
                        if (name.Name.LocalName is "fullName" or "shortName")
                            yield return (name.Value, part ?? (name.Name.LocalName == "shortName" ? "short" : whole));
                    break;
                case "cdAntigenName":
                    yield return (element.Value, part ?? "cd_antigen");
                    break;
                case "innName" or "allergenName" or "biotechName":
                    yield return (element.Value, part ?? "alternative");
                    break;
            }
    }

    private static string GeneKind(string? type) => type switch { "primary" => "gene", "synonym" => "gene_synonym", _ => "gene_locus" };

    private static void Add(List<ProteinName> names, string accession, string? organism, string? organismName, string? name, string kind)
    {
        var text = string.Join(' ', (name ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (text.Length > 0) names.Add(new ProteinName(accession, organism, string.IsNullOrEmpty(organismName) ? null : organismName, text, kind));
    }

    /// <summary>Reads every target database FILE the bundles searched that has not been read yet, one artefact per file.</summary>
    /// <exception cref="RunnerException">Any --input, no bundle, a bundle with no target database, a database that no longer hashes to what
    /// its bundles recorded, a development datarepo, or a database that names nothing.</exception>
    public static RunResult Run(string store, IReadOnlyList<BundleRef> bundles, IReadOnlyDictionary<string, string> inputs,
        IReadOnlyDictionary<string, object?>? install = null)
    {
        if (inputs.Count > 0) throw new RunnerException($"{Engine} takes no --input. The databases come from each bundle's own record.");
        if (bundles.Count == 0) throw new RunnerException($"{Engine} needs at least one bundle whose target databases to read");
        install ??= EngineRunner.InstallIdentity();
        var release = Release();

        var files = new SortedDictionary<string, (GoDatabaseFile File, List<BundleRef> Bundles)>(StringComparer.Ordinal);
        var skipped = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var bundle in bundles)
        {
            var search = CatalogBuilder.GoInputsOf(bundle);
            if (search.Targets.Count == 0)
                throw new RunnerException($"{bundle.DatasetId} bundle {bundle.BundleId} records no searched target database (`protein_database:*` in "
                    + "bundle.json's sources), so there are no names to read.");
            foreach (var c in search.Contaminants) skipped.Add(c.Name);
            foreach (var t in search.Targets)
            {
                if (!files.TryGetValue(t.Sha256, out var entry)) files[t.Sha256] = entry = (t, []);
                entry.Bundles.Add(bundle);
            }
        }

        var result = new RunResult { SkippedContaminant = skipped.ToList() };
        foreach (var (sha, (file, users)) in files)
        {
            var hashed = new Dictionary<string, string>(StringComparer.Ordinal) { [PXReprise.Catalog.Runner.GoDatabaseRole] = sha };
            var aid = EngineRunner.ArtefactId(Engine, release, hashed, DefinitionId);
            var existing = EngineRunner.ArtefactDir(store, Engine, aid);
            if (File.Exists(Path.Combine(existing, PXReprise.Catalog.Runner.RunRecord)))
            {
                result.AlreadyDone.Add(ArtefactRef.Load(existing));
                continue;
            }
            RecordedFile.Require(file.Path, sha, "a searched database", string.Join(", ", users.Select(b => $"{b.DatasetId} bundle {b.BundleId}")));
            var names = Read(file.Path);
            if (names.Count == 0) throw new RunnerException($"{file.Name} ({sha[..12]}): no entry of this database has a name, so nothing was written.");
            var record = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["definition_id"] = DefinitionId,
                ["release"] = release.ToDictionary(kv => kv.Key, kv => (object?)kv.Value),
                ["inputs"] = hashed.ToDictionary(kv => kv.Key, kv => (object?)kv.Value),
                ["input_files"] = new Dictionary<string, object?> { [PXReprise.Catalog.Runner.GoDatabaseRole] = BundleWriter.PathText(file.Path) },
                ["datarepo_install"] = install,
                ["requested_for"] = users.Select(b => (object?)new Dictionary<string, object?> { ["dataset_id"] = b.DatasetId, ["bundle_id"] = b.BundleId }).ToList(),
                ["engine_summary"] = new Dictionary<string, object?>
                {
                    ["database"] = file.Name,
                    ["entries_named"] = (long)names.Select(n => n.Accession).Distinct(StringComparer.Ordinal).Count(),
                    ["names_by_kind"] = names.GroupBy(n => n.Kind, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal)
                        .ToDictionary(g => g.Key, g => (object?)(long)g.Count(), StringComparer.Ordinal),
                    ["attribution"] = Attribution,
                },
            };
            result.Written.Add(EngineRunner.WriteArtefact(store, Engine, aid, record,
                new Dictionary<string, List<IReadOnlyDictionary<string, object?>>>(StringComparer.Ordinal)
                {
                    [CatalogBuilder.ProteinNamesTable] = names.Select(n => (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["accession"] = n.Accession, ["organism"] = n.Organism, ["organism_name"] = n.OrganismName, ["name"] = n.Name, ["name_kind"] = n.Kind,
                    }).ToList(),
                }, null, Columns));
        }
        return result;
    }
}
