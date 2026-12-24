using System.Globalization;
using PXReprise.Bundle;

namespace PXReprise.Ingest;

/// <summary>One check the operator registers: a question asked of EVERY dataset, so that a dataset nobody asked it of can be told apart.</summary>
/// <param name="AppliesTo">The <c>datasets.quant_method</c> the question makes sense for, or null for every dataset.</param>
/// <param name="Uses">The uses (<see cref="DatasetEntry.RestrictionUses"/>) that need the answer: an answer that reads what such a use reads
/// says when the check did not pass.</param>
public sealed record DatasetCheckKind(string Name, string Question, string? Measures, string? AppliesTo, IReadOnlyList<string> Uses);

/// <summary>One result of a check, for a whole dataset or for one comparison in one tissue.</summary>
public sealed record DatasetCheckRow(
    string DatasetId, string BundleId, string Check, string State, string? Comparison, string? Tissue, string? Method, long? NSamples,
    double? Value, double? Threshold, string? DefinitionId, string? DefinitionVersion, string? Sentence, string? MadeBy);

/// <summary>The checks the manifest registers as <c>dataset_checks</c>, and the results its file gives (aging REQ-DATAREPO-8).</summary>
/// <remarks>Read at build and never at ingest, as the census is (<see cref="CandidateCensus"/>): a result is a judgement made on a catalog,
/// not a part of a bundle. dataRepo defines no check. It holds the results, and writes <c>not_checked</c> where there is none.</remarks>
public sealed record DatasetChecks(string? Path, string? Sha256, IReadOnlyList<DatasetCheckKind> Kinds, IReadOnlyList<DatasetCheckRow> Rows)
{
    public const string Table = "dataset_checks";

    /// <summary>Each state a result can have, worst first: a dataset's own state for a check is the worst of its rows.</summary>
    /// <remarks><c>not_checked</c> stands above <c>pass</c>: a dataset with one tissue passed and another never judged has not passed.</remarks>
    public static readonly IReadOnlyList<string> States = ["fail", "caution", "not_checked", "pass", "not_applicable"];

    public static readonly IReadOnlyList<string> QuantMethods = ["label_free", "isobaric"];

    public static readonly IReadOnlyList<string> Columns =
    [
        "dataset_id", "bundle_id", "check_name", "state", "comparison", "tissue", "method", "n_samples", "value", "threshold", "definition_id",
        "definition_version", "sentence", "made_by",
    ];

    public static readonly IReadOnlyList<string> Required = ["dataset_id", "bundle_id", "check_name", "state", "sentence"];

    private static readonly string[] KindKeys = ["question", "measures", "applies_to", "uses"];

    /// <summary>Reads the manifest's <c>dataset_checks</c> key, or gives null when it has none.</summary>
    /// <param name="resolve">Makes a path in the manifest absolute.</param>
    /// <exception cref="ManifestException">The key, or the file it names, is malformed.</exception>
    internal static DatasetChecks? Load(object? value, string manifest, Func<string, string> resolve)
    {
        if (value is null) return null;
        var where = $"{manifest}: dataset_checks";
        if (value is not Dictionary<string, object?> map || map.GetValueOrDefault("checks") is not Dictionary<string, object?> { Count: > 0 } checks)
            throw new ManifestException($"{where} must be a mapping whose `checks` maps each check's name to its `question`");
        Refuse(map.Keys, ["file", "checks"], where);
        var kinds = checks.Select(kv => Kind(kv.Key, kv.Value, $"{where}.checks.{kv.Key}")).OrderBy(k => k.Name, StringComparer.Ordinal).ToList();
        if (map.GetValueOrDefault("file") is not { } file) return new DatasetChecks(null, null, kinds, []);
        if (file is not string text || text.Trim().Length == 0) throw new ManifestException($"{where}.file must be the path of a TSV");
        var path = resolve(text);
        if (!File.Exists(path)) throw new ManifestException($"no dataset checks at {path}");
        var (sha, rows) = ManifestTsv.Read(path, "a file of checks", Table, Columns, Required);
        var names = kinds.Select(k => k.Name).ToHashSet(StringComparer.Ordinal);
        var seen = new Dictionary<(string, string, string, string?, string?, string?), int>();
        var read = rows.Select(r => Row(r, names, seen)).ToList();
        return new DatasetChecks(path, sha, kinds, read);
    }

    private static DatasetCheckKind Kind(string name, object? value, string where)
    {
        if (value is not Dictionary<string, object?> map) throw new ManifestException($"{where} must be a mapping with a `question`");
        Refuse(map.Keys, KindKeys, where);
        string? Text(string key) => map.GetValueOrDefault(key) switch
        {
            null => null,
            string s when s.Trim().Length > 0 => s.Trim(),
            _ => throw new ManifestException($"{where}.{key} must be a non-empty text"),
        };
        var applies = Text("applies_to");
        if (applies is not null && !QuantMethods.Contains(applies))
            throw new ManifestException($"{where}.applies_to is {PyFormat.Repr(applies)}; it must be one of {string.Join(", ", QuantMethods)}, or left out for every dataset");
        var uses = (map.GetValueOrDefault("uses") switch
        {
            null => [],
            List<object?> list => list.Select(u => PyFormat.Str(u ?? "None")),
            var one => [PyFormat.Str(one)],
        }).Distinct(StringComparer.Ordinal).ToList();
        if (uses.FirstOrDefault(u => !DatasetEntry.RestrictionUses.ContainsKey(u)) is { } unknown)
            throw new ManifestException($"{where}.uses names {PyFormat.Repr(unknown)}; the uses are {string.Join(", ", DatasetEntry.RestrictionUses.Keys)}");
        return new DatasetCheckKind(name, Text("question") ?? throw new ManifestException($"{where} has no `question`"), Text("measures"), applies, uses);
    }

    /// <summary>An unknown key is a misspelt one, and what it meant would be lost without a word.</summary>
    private static void Refuse(IEnumerable<string> keys, string[] known, string where)
    {
        if (keys.FirstOrDefault(k => !known.Contains(k)) is { } key)
            throw new ManifestException($"{where} has the key {PyFormat.Repr(key)}; the keys are {string.Join(", ", known)}");
    }

    private static DatasetCheckRow Row(ManifestTsv.Row row, HashSet<string> names, Dictionary<(string, string, string, string?, string?, string?), int> seen)
    {
        string Need(string column) => row.Cell(column)!;
        double? Number(string column) => row.Cell(column) is not { } text ? null
            : double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && !double.IsNaN(n) ? n
            : throw new ManifestException($"{row.Where}: {column} is {PyFormat.Repr(text)}, which is not a number (an infinite one is written Infinity)");
        var check = Need("check_name");
        if (!names.Contains(check))
            throw new ManifestException($"{row.Where}: check {PyFormat.Repr(check)} is not registered in the manifest's dataset_checks.checks");
        if (!States.Contains(Need("state")))
            throw new ManifestException($"{row.Where}: state is {PyFormat.Repr(Need("state"))}; it must be one of {string.Join(", ", States)}");
        long? samples = row.Cell("n_samples") is not { } count ? null
            : long.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n
            : throw new ManifestException($"{row.Where}: n_samples is {PyFormat.Repr(count)}, which is not a count");
        // Two results for one question are the author's contradiction to resolve, never reduced to one here.
        var key = (Need("dataset_id"), Need("bundle_id"), check, row.Cell("comparison"), row.Cell("tissue"), row.Cell("method"));
        if (!seen.TryAdd(key, row.Line))
            throw new ManifestException($"{row.Where}: {key.Item1} has this check, comparison, tissue and method twice (also on line {seen[key]})");
        return new DatasetCheckRow(key.Item1, key.Item2, check, Need("state"), key.Item4, key.Item5, key.Item6, samples, Number("value"), Number("threshold"),
            row.Cell("definition_id"), row.Cell("definition_version"), row.Cell("sentence"), row.Cell("made_by"));
    }
}
