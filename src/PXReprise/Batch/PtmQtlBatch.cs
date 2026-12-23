using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using PXReprise.Config;

namespace PXReprise.Batch;

/// <summary>
/// D96, G134: what the batch needs to run ptmQtl's engines through <c>datarepo run</c>. The command, the store the
/// question's manifest names, and what the run printed. Pure, so the batch's two steps
/// (<see cref="BatchRunner.DeliverAsync"/>, <see cref="BatchRunner.PublishIfDueAsync"/>) stay small.
/// </summary>
public static partial class PtmQtlBatch
{
    public const string SitePairs = "ptmqtl.site_pairs";
    public const string PoolPairs = "ptmqtl.pool_pairs";
    public const string SiteTraits = "ptmqtl.site_traits";

    /// <summary>How long one engine run may take. site_pairs takes seconds to minutes a deposit (its depth null fits it
    /// three more times); pool_pairs reads every member's artefact; a bounded site_traits fit took about 16 minutes on
    /// ptmQtl's largest timed deposit (their 053).</summary>
    public static readonly TimeSpan SitePairsTimeout = TimeSpan.FromHours(1), PoolPairsTimeout = TimeSpan.FromHours(2),
        SiteTraitsTimeout = TimeSpan.FromHours(2), QueryTimeout = TimeSpan.FromMinutes(30);

    /// <summary><c>datarepo query &lt;catalog&gt; &lt;sql&gt; --format tsv --limit 0</c>: every row, as TSV.</summary>
    public static List<string> QueryArgv(string datarepo, string catalogFile, string sql) =>
        [datarepo, "query", catalogFile, sql, "--format", "tsv", "--limit", "0"];

    /// <summary>Whether a profile's deliveries get ptmQtl's engines: label-free only. An isobaric bundle has no
    /// <c>ptm_stoichiometry</c> table, which every ptmQtl engine reads.</summary>
    public static bool Runs(Profile p) => p.QuantMethod == "flashlfq";

    /// <summary>
    /// <c>datarepo run &lt;engine&gt; &lt;datasets&gt; --store &lt;store&gt; --latest --input ...</c>. <c>--latest</c>
    /// takes each dataset's newest bundle, the one the catalog serves (the store's newest-written rule).
    /// </summary>
    public static List<string> RunArgv(string datarepo, string engine, IEnumerable<string> datasets, string store, PtmQtlConfig c, string? traits = null)
    {
        var argv = new List<string> { datarepo, "run", engine };
        argv.AddRange(datasets);
        argv.AddRange(new[] { "--store", store, "--latest", "--input", $"enrichment={c.Enrichment}", "--input", $"cysteine={c.Cysteine}" });
        if (c.CaptureRuns is { } runs) argv.AddRange(new[] { "--input", $"capture_runs={runs}" });
        if (traits is not null) argv.AddRange(new[] { "--input", $"traits={traits}" });
        return argv;
    }

    /// <summary>
    /// The store the manifest names (its top-level <c>store:</c>), taken beside the manifest when relative, as datarepo
    /// resolves it (<c>Manifest.Load</c>).
    /// </summary>
    /// <exception cref="InvalidDataException">The manifest names no store.</exception>
    public static string StoreOf(string manifest)
    {
        foreach (string line in File.ReadAllText(manifest).Replace("\r\n", "\n").Split('\n'))
        {
            if (!line.StartsWith("store:", StringComparison.Ordinal)) continue;
            string value = line["store:".Length..].Trim().Trim('"', '\'');
            if (value.Length == 0) break;
            return Path.IsPathRooted(value) ? value : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(manifest))!, value));
        }
        throw new InvalidDataException($"{manifest} names no store");
    }

    /// <summary>
    /// The deposits <c>pool_pairs</c> takes: those the site serves. The state alone cannot say, since a retry or a re-search
    /// clears a deposit's record while its bundle is still served; pools that lose such a deposit and gain a new one do not
    /// nest, and the catalog build refuses the two. So:
    /// <list type="bullet">
    /// <item><paramref name="recorded"/>, the deposits the state calls paired, less those whose manifest entry is not
    /// <c>include</c> (a deposit split into groups, an exclusion);</item>
    /// <item>and each <c>include</c> entry whose newest bundle has a <c>site_pairs</c> artefact under these lists and the
    /// newest definition: the engine refuses the whole pool for one member without.</item>
    /// </list>
    /// </summary>
    public static List<string> PoolMembers(string manifest, IEnumerable<string> recorded, PtmQtlConfig c)
    {
        var included = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (string entry in EntryStart().Split(ManifestEntry.ReadLf(manifest)).Skip(1))
            included[EntryKey().Match(entry).Groups["key"].Value] = EntryIncluded().IsMatch(entry);
        var members = recorded.Where(a => included.GetValueOrDefault(a, true)).ToHashSet(StringComparer.Ordinal);

        string store = StoreOf(manifest), engine = Path.Combine(store, "_engine", SitePairs);
        if (!Directory.Exists(engine)) return Sorted(members);
        var lists = new Dictionary<string, string> { ["enrichment"] = Sha(c.Enrichment), ["cysteine"] = Sha(c.Cysteine) };
        if (c.CaptureRuns is { } runs) lists["capture_runs"] = Sha(runs);
        var pairs = new List<(string Bundle, string? Definition, string? Written)>();
        foreach (string run in Directory.EnumerateDirectories(engine).Select(d => Path.Combine(d, "run.json")).Where(File.Exists))
        {
            using var record = JsonDocument.Parse(File.ReadAllBytes(run));
            var inputs = record.RootElement.GetProperty("inputs");
            if (new[] { "enrichment", "cysteine", "capture_runs" }.All(r => Text(inputs, r) == lists.GetValueOrDefault(r)) && Text(inputs, "bundle") is { } bundle)
                pairs.Add((bundle, Text(record.RootElement, "definition_id"), Text(record.RootElement, "written_utc")));
        }
        string? definition = pairs.MaxBy(p => p.Written, StringComparer.Ordinal).Definition;
        var paired = pairs.Where(p => p.Definition == definition).Select(p => p.Bundle).ToHashSet(StringComparer.Ordinal);
        members.UnionWith(included.Where(e => e.Value && NewestBundle(Path.Combine(store, e.Key)) is { } b && paired.Contains(b)).Select(e => e.Key));
        return Sorted(members);

        static List<string> Sorted(IEnumerable<string> a) => a.Order(StringComparer.Ordinal).ToList();
        static string Sha(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
        static string? Text(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        // The store's newest-written rule, which --latest follows.
        static string? NewestBundle(string dir) => !Directory.Exists(dir) ? null
            : Directory.EnumerateDirectories(dir).Where(b => File.Exists(Path.Combine(b, "bundle.json"))).Select(b =>
            {
                using var record = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(b, "bundle.json")));
                return (Id: Path.GetFileName(b), Written: Text(record.RootElement, "written_utc"));
            }).OrderBy(b => b.Written, StringComparer.Ordinal).ThenBy(b => b.Id, StringComparer.Ordinal).LastOrDefault().Id;
    }

    [GeneratedRegex(@"^(?=[ \t]*- accession:)", RegexOptions.Multiline)]
    private static partial Regex EntryStart();

    [GeneratedRegex(@"- accession:[ \t]*[""']?(?<key>[^\s""']+)")]
    private static partial Regex EntryKey();

    [GeneratedRegex(@"^[ \t]+status:[ \t]*[""']?include\b", RegexOptions.Multiline)]
    private static partial Regex EntryIncluded();

    /// <summary>The artefacts a run wrote and the ones it found already written, from its stdout
    /// (<c>written  &lt;engine&gt; artefact &lt;id&gt;  &lt;path&gt;</c>, <c>done     &lt;engine&gt; artefact &lt;id&gt; already exists</c>).</summary>
    public static (IReadOnlyList<string> Written, IReadOnlyList<string> AlreadyDone) ReadOutput(string stdout)
    {
        var written = new List<string>();
        var done = new List<string>();
        foreach (Match m in RunLine().Matches(stdout.Replace("\r\n", "\n")))
            (m.Groups["kind"].Value == "written" ? written : done).Add(m.Groups["id"].Value);
        return (written, done);
    }

    [GeneratedRegex(@"^(?<kind>written|done)\s+\S+\s+artefact\s+(?<id>[0-9a-f]+)\b", RegexOptions.Multiline)]
    private static partial Regex RunLine();
}
