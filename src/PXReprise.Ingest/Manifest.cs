using PXReprise.Bundle;

namespace PXReprise.Ingest;

/// <summary>One dataset in the producing instance's manifest, with the axes D5 makes real columns.</summary>
/// <remarks>Ported from <c>manifest.py</c>. Values keep their PyYAML types (<see cref="PyYaml"/>), because
/// <see cref="ContentDeclaration"/> is hashed into the bundle id.</remarks>
public sealed record DatasetEntry
{
    public required string Accession { get; init; }
    public required string Status { get; init; }
    public required string Run { get; init; }
    public object? Title { get; init; }
    public IReadOnlyDictionary<string, string> Stages { get; init; } = new Dictionary<string, string>();
    public object? SearchResults { get; init; }
    public object? Files { get; init; }
    public object? Organism { get; init; }
    public object? Acquisition { get; init; }
    public object? QuantMethod { get; init; }
    public string Labelling { get; init; } = "none";
    public object? LabellingPlex { get; init; }
    public IReadOnlyList<string> Enrichment { get; init; } = ["none"];
    /// <summary><c>(run base name, enrichment value)</c> pairs, sorted, from <c>run_enrichment: {value: [run, ...]}</c>.</summary>
    public IReadOnlyList<(string Run, string Value)> RunEnrichment { get; init; } = [];
    public bool MixedEnrichment { get; init; }
    public object? Metamorpheus { get; init; }
    public IReadOnlyList<string> PermittedResponses { get; init; } = [];
    public object? ProvenanceSchema { get; init; }
    public IReadOnlyList<string> Flags { get; init; } = [];
    public object? Sdrf { get; init; }
    /// <summary>The SDRF the instance owner curated for this search (<c>operator_sdrf: &lt;path&gt;</c>, G107), absolute; a
    /// relative path is taken against the manifest's folder. Null when the entry names none.</summary>
    /// <remarks>When named, it describes the samples in place of any other SDRF. Its characteristics are read and its
    /// factor values left out, and its source names must group the searched files exactly as the search's design does
    /// (<c>Ingester</c>). The FILE is a source of the bundle and hashed by its bytes; this path is not.</remarks>
    public string? OperatorSdrf { get; init; }
    public object? Reason { get; init; }
    public object? Notes { get; init; }
    /// <summary><c>(run base name, reason)</c> pairs, sorted by run, from <c>excluded_runs: {run: reason}</c> (G85):
    /// runs the producer leaves out of ANALYSIS. They were searched and stay in the bundle.</summary>
    public IReadOnlyList<(string Run, string Reason)> ExcludedRuns { get; init; } = [];
    /// <summary><c>(use, reason)</c> pairs, sorted by use, from <c>restrictions: {use: reason}</c>:
    /// uses the producer says the WHOLE dataset is unfit for. Each use is one of <see cref="RestrictionUses"/>.</summary>
    public IReadOnlyList<(string Use, string Reason)> Restrictions { get; init; } = [];
    /// <summary>Why the deposit was searched in parts (<c>split_reason</c>): one of <see cref="SplitReasons"/>, on
    /// an entry keyed <c>&lt;accession&gt;-&lt;group&gt;</c>. Null when the entry states none.</summary>
    /// <remarks>The one fact about a split that its key cannot carry: the key already gives the deposit and the group, so
    /// neither is written twice.</remarks>
    public string? SplitReason { get; init; }
    /// <summary><c>(part, reason)</c> pairs, sorted by part, from <c>leave_out: {part: reason}</c>: parts of a DIA search's output
    /// the operator wants left out of the bundle. Each part is one of <see cref="LeaveOutParts"/>.</summary>
    /// <remarks>Content, unlike <see cref="Restrictions"/>: the rows are not written at all, and the reason is in a finding. An
    /// entry that leaves nothing out declares nothing, so no id that came before the field moves.</remarks>
    public IReadOnlyList<(string Part, string Reason)> LeaveOut { get; init; } = [];
    public IReadOnlyDictionary<string, object?> Raw { get; init; } = new Dictionary<string, object?>();

    /// <summary>The reasons a <c>split_reason</c> may give, each with what it means.</summary>
    /// <remarks>A fixed list for <see cref="RestrictionUses"/>' reason: a value from a list can be filtered on. PXReprise
    /// owns the list; a new reason is added when they ask.</remarks>
    public static readonly IReadOnlyDictionary<string, string> SplitReasons = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["species"] = "the deposit's runs come from more than one species, each searched against its own proteome",
        ["enrichment"] = "the deposit's runs differ in enrichment (e.g. whole proteome and a phospho enrichment), each searched on its own",
        ["label"] = "the deposit's runs differ in labelling (e.g. label-free and TMT), each searched on its own",
        ["chemistry"] = "the deposit's runs differ in sample chemistry (e.g. digestion or alkylation), each searched on its own",
        ["tissue"] = "the deposit's runs come from different tissues (a group may also be one sex), each searched on its own, so protein inference and site localisation stay within a tissue",
        ["plex"] = "the deposit's runs come from several isobaric plexes (TMT or iTRAQ sets) of one design, each searched on its own because the deposit is too large to search whole",
        ["acquisition"] = "the deposit's runs differ in acquisition (DDA and DIA, or MS2 and SPS-MS3 reporter scans), each searched on its own",
        ["cohort"] = "the deposit holds separate experiments on different animals or donors (e.g. a surgery study and an age study), each searched and compared on its own, never with each other",
    };

    /// <summary>The <see cref="LeaveOut"/> part that is a DIA search's protein groups.</summary>
    public const string ProteinGroupsPart = "protein_groups";

    /// <summary>The parts a <c>leave_out</c> entry may name, each with what it leaves out.</summary>
    public static readonly IReadOnlyDictionary<string, string> LeaveOutParts = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [ProteinGroupsPart] = "a DIA search's protein groups (AllDiaProteinGroups.tsv), which MetaMorpheus writes whether or not they are wanted",
    };

    /// <summary>The uses a <c>restrictions</c> entry may name, each with what it rules out.</summary>
    /// <remarks>A short fixed list, and the reason this is a field rather than a sentence in <c>notes</c>: a key from a
    /// list can be filtered on, and free text cannot. aging owns the list; a new key is added when they ask.</remarks>
    public static readonly IReadOnlyDictionary<string, string> RestrictionUses = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["protein_statistics"] = "protein-level statistics: abundance comparisons and their tests",
        ["quantitation"] = "any quantity from the dataset",
        ["age_analysis"] = "any analysis of age",
        ["any_analysis"] = "any analysis at all",
        ["occupancy"] = "PTM site occupancy, e.g. from a pulldown that inflates the modified form on purpose",
        ["cysteine"] = "cysteine peptides and sites, e.g. from a search that fixed carbamidomethyl where the lab used another alkylant",
    };

    /// <summary>Manifest fields that shape what a bundle CONTAINS, so they go into its content hash.</summary>
    /// <remarks>Anything that reaches a written row is an input to the content hash, and nothing else
    /// is: rewording a <c>reason</c> must not move a bundle id. The order and the
    /// reasons are <c>manifest.CONTENT_FIELDS</c>'s.</remarks>
    public static readonly IReadOnlyList<string> ContentFields =
    [
        "accession", "run", "stages", "search_results", "title", "files", "organism", "acquisition",
        "quant_method", "labelling", "labelling_plex", "enrichment", "run_enrichment", "mixed_enrichment",
        "metamorpheus", "permitted_responses", "leave_out",
    ];

    /// <summary>Fields that do NOT go into the content hash, each with the reason.</summary>
    public static readonly IReadOnlyDictionary<string, string> NonContentFields = new Dictionary<string, string>
    {
        ["status"] = "gates whether a bundle is written at all; every bundle that exists was 'include'",
        ["reason"] = "the producer's prose for a status; never read into a row",
        ["notes"] = "the producer's prose; never read into a row",
        ["flags"] = "shown by `datarepo manifest`; the ingest reads none of them except `mixed_enrichment`, which is lifted into its own content field so the rest stay prose",
        ["provenance_schema"] = "the producer's declared expectation; the ingest reads the schema from provenance.json itself and refuses a version it cannot map",
        ["sdrf"] = "declared but not read -- the SDRF is found under the run folder and hashed as a file",
        ["operator_sdrf"] = "a path, which is site-specific; the file it names is read in place of any other SDRF and is a source of the bundle, hashed by its bytes (G107)",
        ["excluded_runs"] = "the producer's judgement of which runs an ANALYSIS should leave out (G85); every run is still searched, ingested and counted the same, so no row changes, and the catalog takes the field at build (run_exclusions)",
        ["restrictions"] = "the producer's judgement of which USES the whole dataset is unfit for (DATAREPO-74); no row changes, and the catalog takes the field at build (dataset_restrictions, dataset_overview.restrictions)",
        ["delivery"] = "the producer's record of whether this entry's ingest succeeded (pending, then delivered); written after the ingest it describes, so it can never be part of that bundle",
        ["delivered_utc"] = "when the producer recorded the delivery; written after the ingest, as `delivery` is",
        ["split_reason"] = "why the producer searched the deposit in parts (PXR-R32); the key already names the deposit and the group, every row is the same under any reason, and the catalog takes the field at build (dataset_annotations, dataset_overview.split_reason, deposits)",
        ["raw"] = "the source row itself, which is the container for every field above",
    };

    public bool Ingestable => Status == "include";

    /// <summary>The manifest's contribution to the bundle's content hash: <see cref="ContentFields"/> only.</summary>
    /// <remarks><c>leave_out</c> is declared only when it names something, so every id written before the field stands.</remarks>
    public Dictionary<string, object?> ContentDeclaration()
    {
        var declaration = DeclarationOfEveryEntry();
        if (LeaveOut.Count > 0) declaration["leave_out"] = LeaveOut.Select(p => new List<object?> { p.Part, p.Reason }).ToList();
        return declaration;
    }

    private Dictionary<string, object?> DeclarationOfEveryEntry() => new()
    {
        ["accession"] = Accession,
        ["run"] = Run,
        ["stages"] = Stages.ToDictionary(kv => kv.Key, kv => (object?)kv.Value),
        ["search_results"] = SearchResults,
        ["title"] = Title,
        ["files"] = Files,
        ["organism"] = Organism,
        ["acquisition"] = Acquisition,
        ["quant_method"] = QuantMethod,
        ["labelling"] = Labelling,
        ["labelling_plex"] = LabellingPlex,
        ["enrichment"] = Enrichment.ToList(),
        ["run_enrichment"] = RunEnrichment.Select(p => new List<object?> { p.Run, p.Value }).ToList(),
        ["mixed_enrichment"] = MixedEnrichment,
        ["metamorpheus"] = Metamorpheus,
        ["permitted_responses"] = PermittedResponses.ToList(),
    };

    /// <summary>A string field's value as Python's <c>str()</c>, or null.</summary>
    public static string? Text(object? value) => value is null ? null : PyFormat.Str(value);
}

/// <summary>A producing instance's whole manifest: the ingest contract.</summary>
public sealed record Manifest(
    string Path,
    int ManifestVersion,
    string Instance,
    string WorkRoot,
    string Store,
    object? Licence,
    object? Credit,
    IReadOnlyDictionary<string, DatasetEntry> Datasets)
{
    /// <summary>The discovery census the manifest names as <c>candidates</c> (absolute; a relative path is taken
    /// against the manifest's folder), or null when it names none.</summary>
    /// <remarks>Only the path is read here: the file is parsed by <see cref="Candidates"/>, which <c>build</c> and
    /// <c>datarepo manifest</c> call. Ingest never does -- the census is an instance-level fact, no row of a bundle,
    /// so a malformed one must not change an ingest's outcome.</remarks>
    public string? CandidatesPath { get; init; }

    /// <summary>The census at <see cref="CandidatesPath"/>, read and checked, or null when the manifest names none.</summary>
    /// <exception cref="ManifestException">The file is missing or malformed (<see cref="CandidateCensus.Load"/>).</exception>
    public CandidateCensus? Candidates() => CandidatesPath is null ? null : CandidateCensus.Load(CandidatesPath);

    /// <summary>The manifest's <c>dataset_checks</c> value as YAML gave it: read by <see cref="Checks"/>, for <see cref="CandidatesPath"/>'s reason.</summary>
    internal object? DatasetChecksValue { get; init; }

    /// <summary>The checks the manifest registers and the results it names, read and checked, or null when it registers none.</summary>
    /// <exception cref="ManifestException">The key or its file is malformed (<see cref="DatasetChecks.Load"/>).</exception>
    public DatasetChecks? Checks() => DatasetChecks.Load(DatasetChecksValue, Path, p => Resolve(p, Path));

    /// <summary>One dataset, refusing the ones the producer marked unfit.</summary>
    /// <exception cref="ManifestException">The accession is not in the manifest.</exception>
    /// <exception cref="DatasetExcludedException">Its status is not <c>include</c>.</exception>
    public DatasetEntry Dataset(string accession)
    {
        if (!Datasets.TryGetValue(accession, out var entry))
        {
            var known = Datasets.Count == 0 ? "(none)" : string.Join(", ", Datasets.Keys.Order(StringComparer.Ordinal));
            throw new ManifestException($"{accession} is not in {Path}. Datasets listed: {known}");
        }
        if (!entry.Ingestable)
        {
            var reason = (DatasetEntry.Text(entry.Reason) ?? "no reason given").Trim();
            throw new DatasetExcludedException(
                $"{accession} has status '{entry.Status}' in {Path} and will not be loaded. The producer's reason: {reason}");
        }
        return entry;
    }

    public IEnumerable<DatasetEntry> IngestableEntries() => Datasets.Values.Where(e => e.Ingestable);

    public string RunDir(DatasetEntry entry) => System.IO.Path.Combine(WorkRoot, entry.Run);

    /// <summary>Absolute path of one pipeline stage folder, or null if the manifest omits it.</summary>
    public string? StageDir(DatasetEntry entry, string stage) =>
        entry.Stages.TryGetValue(stage, out var rel) ? System.IO.Path.Combine(RunDir(entry), rel) : null;

    public string SearchResultsDir(DatasetEntry entry)
    {
        var rel = DatasetEntry.Text(entry.SearchResults)
            ?? $"{(entry.Stages.TryGetValue("search", out var s) ? s : "")}/mm/Task3SearchTask";
        return System.IO.Path.Combine(RunDir(entry), rel);
    }

    public static readonly IReadOnlySet<int> SupportedVersions = new HashSet<int> { 1 };

    /// <summary>Reads and checks an instance manifest.</summary>
    /// <exception cref="ManifestException">The file is missing, is not a mapping, uses an unknown
    /// <c>manifest_version</c>, or has a dataset entry without the fields an ingest needs.</exception>
    public static Manifest Load(string path)
    {
        if (!File.Exists(path)) throw new ManifestException($"no ingest manifest at {path}");
        object? doc;
        YamlDotNet.RepresentationModel.YamlNode? root;
        try
        {
            root = PyYaml.LoadRoot(path);
            doc = root is null ? null : PyYaml.Plain(root);
        }
        catch (YamlDotNet.Core.YamlException e)
        {
            throw new ManifestException($"{path} is not valid YAML: {e.Message}");
        }
        if (doc is not Dictionary<string, object?> map)
            throw new ManifestException($"{path} must contain a mapping, found {PyTypeName(doc)}");

        var version = map.GetValueOrDefault("manifest_version");
        if (version is not long v || !SupportedVersions.Contains((int)v))
            throw new ManifestException(
                $"{path} declares manifest_version {PyRepr(version)}; this ingester reads {string.Join(", ", SupportedVersions.Order())}");

        foreach (var required in new[] { "work_root", "store", "datasets" })
            if (map.GetValueOrDefault(required) is null)
                throw new ManifestException($"{path} is missing '{required}'");

        var entries = new Dictionary<string, DatasetEntry>(StringComparer.Ordinal);
        var datasets = map["datasets"] as List<object?> ?? throw new ManifestException($"{path}: datasets must be a list");
        for (var i = 0; i < datasets.Count; i++)
        {
            if (datasets[i] is not Dictionary<string, object?> row)
                throw new ManifestException($"{path}: datasets[{i}] must be a mapping");
            var accessionValue = row.GetValueOrDefault("accession");
            if (accessionValue is null || (accessionValue is string a && a.Length == 0))
                throw new ManifestException($"{path}: datasets[{i}] has no accession");
            var accession = PyFormat.Str(accessionValue);
            var status = row.TryGetValue("status", out var st) ? PyFormat.Str(st ?? "None") : "include";
            var run = row.GetValueOrDefault("run");
            if (status == "include" && (run is null || (run is string r && r.Length == 0)))
                throw new ManifestException($"{path}: {accession} has status '{status}' but no 'run'");
            if (entries.ContainsKey(accession))
                throw new ManifestException($"{path}: {accession} appears twice");
            var flags = AsTuple(row.GetValueOrDefault("flags"), []);
            entries[accession] = new DatasetEntry
            {
                Accession = accession,
                Status = status,
                Run = row.TryGetValue("run", out var runValue) ? PyFormat.Str(runValue ?? "None") : "",
                Title = row.GetValueOrDefault("title"),
                Stages = (row.GetValueOrDefault("stages") as Dictionary<string, object?> ?? [])
                    .ToDictionary(kv => kv.Key, kv => PyFormat.Str(kv.Value ?? "None")),
                SearchResults = row.GetValueOrDefault("search_results"),
                Files = row.GetValueOrDefault("files"),
                Organism = row.GetValueOrDefault("organism"),
                Acquisition = row.GetValueOrDefault("acquisition"),
                QuantMethod = row.GetValueOrDefault("quant_method"),
                Labelling = row.TryGetValue("labelling", out var lab) ? PyFormat.Str(lab ?? "None") : "none",
                LabellingPlex = row.GetValueOrDefault("labelling_plex"),
                Enrichment = AsTuple(row.GetValueOrDefault("enrichment"), ["none"]),
                RunEnrichment = RunEnrichmentPairs(row.GetValueOrDefault("run_enrichment"), $"{path}: {accession}"),
                MixedEnrichment = flags.Contains("mixed_enrichment"),
                Metamorpheus = row.GetValueOrDefault("metamorpheus"),
                PermittedResponses = AsTuple(row.GetValueOrDefault("permitted_responses"), []),
                ProvenanceSchema = row.GetValueOrDefault("provenance_schema"),
                Flags = flags,
                Sdrf = row.GetValueOrDefault("sdrf"),
                OperatorSdrf = OperatorSdrfPath(row.GetValueOrDefault("operator_sdrf"), path, accession),
                Reason = row.GetValueOrDefault("reason"),
                Notes = row.GetValueOrDefault("notes"),
                ExcludedRuns = ExcludedRunPairs(DatasetNode(root, i, "excluded_runs"), $"{path}: {accession}"),
                Restrictions = RestrictionPairs(DatasetNode(root, i, "restrictions"), $"{path}: {accession}"),
                SplitReason = SplitReasonOf(DatasetNode(root, i, "split_reason"), $"{path}: {accession}", accession),
                LeaveOut = LeaveOutPairs(DatasetNode(root, i, "leave_out"), $"{path}: {accession}", DatasetEntry.Text(row.GetValueOrDefault("acquisition"))),
                Raw = row,
            };
        }

        return new Manifest(
            Path: path,
            ManifestVersion: (int)v,
            Instance: map.TryGetValue("instance", out var inst) ? PyFormat.Str(inst ?? "None") : "unknown",
            WorkRoot: Resolve(map["work_root"]!, path),
            Store: Resolve(map["store"]!, path),
            Licence: map.GetValueOrDefault("licence"),
            Credit: map.GetValueOrDefault("credit"),
            Datasets: entries)
        {
            CandidatesPath = CandidatesPathOf(map, path),
            DatasetChecksValue = map.GetValueOrDefault("dataset_checks"),
        };
    }

    /// <summary>The <c>candidates</c> key, resolved, or null when absent. A value that is not a path is refused here.</summary>
    private static string? CandidatesPathOf(Dictionary<string, object?> map, string path)
    {
        if (!map.TryGetValue("candidates", out var value) || value is null) return null;
        if (value is not string text || text.Trim().Length == 0)
            throw new ManifestException(
                $"{path}: candidates must be the path of the discovery census TSV, found {(value is string ? "an empty str" : PyTypeName(value))}");
        return Resolve(text, path);
    }

    /// <summary>An entry's <c>operator_sdrf</c> as an absolute path, or null when it names none.</summary>
    /// <exception cref="ManifestException">The value is not a non-empty path.</exception>
    private static string? OperatorSdrfPath(object? value, string path, string accession)
    {
        if (value is null) return null;
        if (value is not string text || text.Trim().Length == 0)
            throw new ManifestException(
                $"{path}: {accession}'s operator_sdrf must be the path of an SDRF, found {(value is string ? "an empty str" : PyTypeName(value))}");
        return Resolve(text.Trim(), path);
    }

    private static IReadOnlyList<string> AsTuple(object? value, IReadOnlyList<string> fallback) => value switch
    {
        null => fallback,
        string s => [s],
        System.Collections.IEnumerable e => e.Cast<object?>().Select(x => PyFormat.Str(x ?? "None")).ToList(),
        _ => [PyFormat.Str(value)],
    };

    /// <summary><c>{value: [run, ...]}</c> to sorted <c>(run, value)</c> pairs, refusing a run named twice.</summary>
    private static IReadOnlyList<(string Run, string Value)> RunEnrichmentPairs(object? value, string where)
    {
        if (value is null) return [];
        if (value is not Dictionary<string, object?> map)
            throw new ManifestException($"{where}: run_enrichment must map an enrichment value to a list of runs");
        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (enrichment, runs) in map)
        {
            if (runs is not List<object?> list)
                throw new ManifestException(
                    $"{where}: run_enrichment[{PyRepr(enrichment)}] must be a list of run names, found {PyTypeName(runs)}");
            foreach (var runValue in list)
            {
                var name = PyFormat.Str(runValue ?? "None");
                if (seen.TryGetValue(name, out var earlier))
                    throw new ManifestException(
                        $"{where}: run {PyRepr(name)} appears twice in run_enrichment (under {PyRepr(earlier)} and {PyRepr(enrichment)}). Each run has one entry.");
                seen[name] = enrichment;
            }
        }
        return seen.OrderBy(kv => kv.Key, StringComparer.Ordinal).ThenBy(kv => kv.Value, StringComparer.Ordinal)
            .Select(kv => (kv.Key, kv.Value)).ToList();
    }

    /// <summary>The node of one field of <c>datasets[index]</c>, or null when the entry does not write it.</summary>
    private static YamlDotNet.RepresentationModel.YamlNode? DatasetNode(YamlDotNet.RepresentationModel.YamlNode? root, int index, string field)
    {
        if (root is not YamlDotNet.RepresentationModel.YamlMappingNode map) return null;
        var datasets = map.Children.LastOrDefault(kv => kv.Key is YamlDotNet.RepresentationModel.YamlScalarNode { Value: "datasets" }).Value
            as YamlDotNet.RepresentationModel.YamlSequenceNode;
        if (datasets is null || index >= datasets.Children.Count) return null;
        if (datasets.Children[index] is not YamlDotNet.RepresentationModel.YamlMappingNode entry) return null;
        return entry.Children.LastOrDefault(kv => kv.Key is YamlDotNet.RepresentationModel.YamlScalarNode s && s.Value == field).Value;
    }

    /// <summary><c>{run: reason}</c> to <c>(run, reason)</c> pairs sorted by run (G85).</summary>
    /// <remarks>Read from the YAML node, not from <see cref="PyYaml.Plain"/>'s dictionary, because a run name is the
    /// key's TEXT: PyYAML's typing would read <c>2017_03</c> as the integer 201703, which names no run. A run listed
    /// twice never gets here: YamlDotNet refuses a duplicate key in any mapping ("Duplicate key"), so the manifest
    /// is refused as invalid YAML, and two reasons for one run are never silently reduced to one.</remarks>
    private static IReadOnlyList<(string Run, string Reason)> ExcludedRunPairs(YamlDotNet.RepresentationModel.YamlNode? node, string where)
    {
        if (node is null || PyYaml.Plain(node) is null) return [];
        if (node is not YamlDotNet.RepresentationModel.YamlMappingNode map)
            throw new ManifestException(
                $"{where}: excluded_runs must map a run name to the reason it is excluded from analysis, found {PyTypeName(PyYaml.Plain(node))}");
        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in map.Children)
        {
            if (key is not YamlDotNet.RepresentationModel.YamlScalarNode { Value: { Length: > 0 } name } || name.Trim().Length == 0)
                throw new ManifestException($"{where}: excluded_runs has a key that is not a run name ({PyRepr(PyYaml.Plain(key))})");
            var reason = PyYaml.Plain(value);
            if (reason is not string text || text.Trim().Length == 0)
                throw new ManifestException(
                    $"{where}: excluded_runs[{PyRepr(name)}] must be a non-empty reason, found {(reason is string ? "an empty str" : PyTypeName(reason))}. "
                    + "A reader is owed why a searched run is left out of analysis.");
            seen[name] = text;
        }
        return seen.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => (kv.Key, kv.Value)).ToList();
    }

    /// <summary><c>{use: reason}</c> to <c>(use, reason)</c> pairs sorted by use.</summary>
    /// <remarks>Read from the YAML node, as <see cref="ExcludedRunPairs"/> is, so a use is the key's text. A use not in
    /// <see cref="DatasetEntry.RestrictionUses"/> is refused rather than kept: a misspelt key would sit in the catalog
    /// where no filter on the real key finds it, and the dataset would look unrestricted.</remarks>
    private static IReadOnlyList<(string Use, string Reason)> RestrictionPairs(YamlDotNet.RepresentationModel.YamlNode? node, string where)
    {
        if (node is null || PyYaml.Plain(node) is null) return [];
        if (node is not YamlDotNet.RepresentationModel.YamlMappingNode map)
            throw new ManifestException(
                $"{where}: restrictions must map a use to the reason the dataset is unfit for it, found {PyTypeName(PyYaml.Plain(node))}");
        var known = string.Join(", ", DatasetEntry.RestrictionUses.Keys.Order(StringComparer.Ordinal));
        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in map.Children)
        {
            if (key is not YamlDotNet.RepresentationModel.YamlScalarNode { Value: { } use } || !DatasetEntry.RestrictionUses.ContainsKey(use))
                throw new ManifestException(
                    $"{where}: restrictions has a key that is not a use ({PyRepr(PyYaml.Plain(key))}). The uses are: {known}. "
                    + "Ask dataRepo to add one rather than write another: a key no filter knows leaves the dataset looking unrestricted.");
            var reason = PyYaml.Plain(value);
            if (reason is not string text || text.Trim().Length == 0)
                throw new ManifestException(
                    $"{where}: restrictions[{PyRepr(use)}] must be a non-empty reason, found {(reason is string ? "an empty str" : PyTypeName(reason))}. "
                    + "A reader is owed why a dataset is unfit for a use.");
            seen[use] = text;
        }
        return seen.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => (kv.Key, kv.Value)).ToList();
    }

    /// <summary><c>{part: reason}</c> to <c>(part, reason)</c> pairs sorted by part.</summary>
    /// <remarks>A part not in <see cref="DatasetEntry.LeaveOutParts"/> is refused, as an unknown restriction is: a misspelt one would
    /// leave nothing out and say nothing. So is any part on an entry that is not DIA, whose ingest has no such switch.</remarks>
    private static IReadOnlyList<(string Part, string Reason)> LeaveOutPairs(YamlDotNet.RepresentationModel.YamlNode? node, string where, string? acquisition)
    {
        if (node is null || PyYaml.Plain(node) is null) return [];
        if (node is not YamlDotNet.RepresentationModel.YamlMappingNode map)
            throw new ManifestException($"{where}: leave_out must map a part of the search's output to the reason it is left out, found {PyTypeName(PyYaml.Plain(node))}");
        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in map.Children)
        {
            if (key is not YamlDotNet.RepresentationModel.YamlScalarNode { Value: { } part } || !DatasetEntry.LeaveOutParts.ContainsKey(part))
                throw new ManifestException(
                    $"{where}: leave_out has a key that is not a part ({PyRepr(PyYaml.Plain(key))}). The parts are: "
                    + $"{string.Join(", ", DatasetEntry.LeaveOutParts.Keys.Order(StringComparer.Ordinal))}. A misspelt one would leave nothing out.");
            var reason = PyYaml.Plain(value);
            if (reason is not string text || text.Trim().Length == 0)
                throw new ManifestException(
                    $"{where}: leave_out[{PyRepr(part)}] must be a non-empty reason, found {(reason is string ? "an empty str" : PyTypeName(reason))}. "
                    + "A reader is owed why a part of the search is not here.");
            seen[part] = text.Trim();
        }
        if (seen.Count > 0 && !string.Equals(acquisition, "DIA", StringComparison.Ordinal))
            throw new ManifestException($"{where}: leave_out is for a DIA search, and the entry's acquisition is {PyRepr(acquisition)}.");
        return seen.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => (kv.Key, kv.Value)).ToList();
    }

    /// <summary>An entry's <c>split_reason</c>, or null when it writes none.</summary>
    /// <remarks>Read from the YAML node, as <see cref="RestrictionPairs"/> is, so the reason is the text written. A reason
    /// not in <see cref="DatasetEntry.SplitReasons"/> is refused, as an unknown use is. So is a reason on an entry whose
    /// key names no group: a bare accession is a deposit searched whole, and a reason there would say a split happened
    /// where the key says it did not.</remarks>
    private static string? SplitReasonOf(YamlDotNet.RepresentationModel.YamlNode? node, string where, string accession)
    {
        if (node is null || PyYaml.Plain(node) is null) return null;
        var known = string.Join(", ", DatasetEntry.SplitReasons.Keys.Order(StringComparer.Ordinal));
        if (node is not YamlDotNet.RepresentationModel.YamlScalarNode { Value: { } reason } || !DatasetEntry.SplitReasons.ContainsKey(reason))
            throw new ManifestException(
                $"{where}: split_reason {PyRepr(PyYaml.Plain(node))} is not one of {known}. "
                + "Ask dataRepo to add one rather than write another: a reason no filter knows hides the split.");
        if (Usi.DepositAccession(accession) == accession)
            throw new ManifestException(
                $"{where}: split_reason {PyRepr(reason)} is written on a key that names no group. A split deposit's searches "
                + $"are keyed <accession>-<group> (e.g. {accession}-human); the bare accession is a deposit searched whole.");
        return reason;
    }

    /// <summary>A manifest path, with a relative one taken against the manifest's own directory.</summary>
    private static string Resolve(object value, string manifestPath)
    {
        var candidate = PyFormat.Str(value);
        return System.IO.Path.IsPathRooted(candidate)
            ? candidate
            : System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(manifestPath))!, candidate));
    }

    private static string PyRepr(object? value) => value switch
    {
        null => "None",
        string s => "'" + s.Replace("\\", "\\\\").Replace("'", "\\'") + "'",
        _ => PyFormat.Str(value),
    };

    private static string PyTypeName(object? value) => value switch
    {
        null => "NoneType",
        string => "str",
        long => "int",
        double => "float",
        bool => "bool",
        List<object?> => "list",
        Dictionary<string, object?> => "dict",
        DateOnly => "date",
        _ => value.GetType().Name,
    };
}
