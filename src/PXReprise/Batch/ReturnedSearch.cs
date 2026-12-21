using System.Text.Json.Nodes;
using PXReprise.Config;
using PXReprise.Search;

namespace PXReprise.Batch;

/// <summary>
/// Decision 0115: what the controller asks of a search a search worker ran, before it delivers it as its own.
///
/// The search's provenance names files where the worker had them. The worker keeps its databases and its run root under its
/// <c>work_root</c> at the controller's relative paths, so a path under the work root names the same file here. What else it
/// read is found here by what it is: the library it read in this machine's chains, and a list inside its PXReprise or
/// MetaMorpheus folder (the contaminants) in this machine's, by name. Every database, and the library, must be here with
/// the bytes the search read. The ingest reads each searched database at its recorded path and only counts a missing one,
/// so a wrong path would cost a deposit its sequences without an error.
/// </summary>
public static class ReturnedSearch
{
    /// <summary>The provenance block that says where the search ran, and each path the controller changed.</summary>
    public const string WorkerKey = "worker";

    // What the worker ran it with stays as it says: those programs are on the worker.
    private static readonly HashSet<string> OfTheWorker = new(StringComparer.Ordinal)
        { "host", "pipeline", "tools", "commands", "params", "dotnet_runtime", "notes" };

    /// <summary>A protein database by its name, as the ingest tells one among a search's inputs.</summary>
    public static bool IsDatabase(string path) => new[] { ".xml", ".fasta", ".fa", ".xml.gz", ".fasta.gz", ".fa.gz" }.Any(s => path.EndsWith(s, StringComparison.OrdinalIgnoreCase));

    /// <summary>Why the search in <paramref name="package"/> is not the one assigned: another MetaMorpheus than the profile's,
    /// or other raw files than <paramref name="raws"/> (name and bytes), the listing it was assigned with.</summary>
    public static List<string> Mismatches(string package, JsonObject provenance, Profile profile, JsonObject raws)
    {
        var found = new List<string>();
        string? ran = provenance["tools"]?["MetaMorpheus"]?["expected_release"]?.GetValue<string>();
        if (ran != profile.MetaMorpheus) found.Add($"it ran MetaMorpheus {ran ?? "(not said)"}, and {profile.Key} names {profile.MetaMorpheus}");
        var fetched = JsonNode.Parse(File.ReadAllText(Path.Combine(package, "02_fetch", "fetch_manifest.json")))!["files"]!.AsArray()
            .ToDictionary(f => f!["name"]!.GetValue<string>(), f => f!["local_size_bytes"]!.GetValue<long>(), StringComparer.Ordinal);
        var assigned = raws.ToDictionary(f => f.Key, f => f.Value!.GetValue<long>(), StringComparer.Ordinal);
        var differ = fetched.Except(assigned).Concat(assigned.Except(fetched)).Select(f => f.Key).Distinct().Order(StringComparer.Ordinal).ToList();
        if (differ.Count > 0) found.Add($"{differ.Count} raw file(s) are not as they were listed at its assignment: {string.Join(", ", differ.Take(5))}");
        return found;
    }

    /// <summary>
    /// The provenance with every path made this machine's, and what it needs that is not here. <paramref name="runDir"/> is
    /// the deposit's folder here, <paramref name="lists"/> the folders a file from outside the worker's work root is looked
    /// for in, by name. An input that is neither a database nor the library, and is not here, keeps the worker's path.
    /// </summary>
    public static (JsonObject Mapped, List<string> Problems) Map(JsonObject provenance, string runDir, string workRoot, string libraryRoot, IReadOnlyList<string> lists)
    {
        var mapped = provenance.DeepClone().AsObject();
        var problems = new List<string>();
        string from = provenance["roots"]!["work_root"]!.GetValue<string>();
        string run = Slashes(Path.GetRelativePath(workRoot, runDir)) + "/";
        var moved = new SortedDictionary<string, string>(StringComparer.Ordinal);   // the worker's path, with '/' -> this machine's

        string ran = Slashes(provenance["params_file"]!["path"]!.GetValue<string>());
        if (Under(from, ran) != run + "04_search/params.json")
            problems.Add($"it ran in {ran}, which is not {run}04_search under its work root {from}");
        string? library = provenance["spectral_library"]?["library_in"]?.GetValue<string>() is { } read ? Slashes(read) : null;
        foreach (var input in mapped["inputs"]!.AsArray().Select(i => i!.AsObject()))
        {
            string path = input["path"]!.GetValue<string>(), sha = input["sha256"]!.GetValue<string>();
            string there = input["root"] is null ? Slashes(path) : $"{Slashes(from).TrimEnd('/')}/{path}";
            string? relative = Under(from, there);
            if (relative?.StartsWith(run, StringComparison.Ordinal) == true) continue;   // in the package, or a raw file of the deposit
            // An older library version may be compressed here: the registry's sha256 says it is the same one.
            string? here = there == library ? LibraryVersion(libraryRoot, provenance["spectral_library"]!["organism"]!.GetValue<string>(), sha)
                : lists.Select(d => Path.Combine(d, there[(there.LastIndexOf('/') + 1)..])).Prepend(Path.Combine(workRoot, relative ?? "."))
                    .FirstOrDefault(f => File.Exists(f) && WorkerShare.Sha256(f) == sha);
            if (here is null)
            {
                if (there == library) problems.Add($"the library it read, {there}, is no version of this machine's chain");
                else if (IsDatabase(there)) problems.Add($"the database {there} is not on this machine with the same bytes");
                continue;
            }
            moved[there] = here;
            string rel = Path.GetRelativePath(workRoot, here);
            bool inside = !rel.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(rel);
            input["path"] = inside ? Slashes(rel) : here;
            input.Remove("root");
            if (inside) input["root"] = "work_root";
        }

        JsonNode? Here(JsonNode? node)
        {
            switch (node)
            {
                case JsonObject o:
                    foreach (string key in o.Select(kv => kv.Key).ToList()) o[key] = Here(o[key]?.DeepClone());
                    return o;
                case JsonArray a:
                    for (int i = 0; i < a.Count; i++) a[i] = Here(a[i]?.DeepClone());
                    return a;
                case JsonValue v when v.TryGetValue<string>(out var text):
                    if (moved.TryGetValue(Slashes(text), out var known)) return known;
                    return Under(from, text) is { } under ? Path.GetFullPath(Path.Combine(workRoot, under)) : text;
                default: return node;
            }
        }
        foreach (string key in mapped.Select(kv => kv.Key).Where(k => k != "inputs" && !OfTheWorker.Contains(k)).ToList())
            mapped[key] = Here(mapped[key]?.DeepClone());
        mapped["roots"]!["work_root"] = workRoot;
        mapped[WorkerKey] = new JsonObject
        {
            ["node"] = provenance["host"]?["node"]?.DeepClone(), ["work_root"] = from,
            ["paths"] = new JsonObject(moved.Select(m => KeyValuePair.Create(m.Key, (JsonNode?)m.Value))),
        };
        return (mapped, problems);
    }

    private static string Slashes(string path) => path.Replace('\\', '/');

    /// <summary><paramref name="path"/> relative to <paramref name="root"/>, with '/', or null when it is not under it. By the
    /// text alone: the worker's drives are not this machine's.</summary>
    private static string? Under(string root, string path)
    {
        string r = Slashes(root).TrimEnd('/') + "/", p = Slashes(path);
        return p.StartsWith(r, StringComparison.OrdinalIgnoreCase) ? p[r.Length..] : null;
    }

    private static string? LibraryVersion(string libraryRoot, string chain, string sha) =>
        (SpectralLibrary.ReadRegistry(libraryRoot)["organisms"]![chain]?["versions"] as JsonArray)?
            .FirstOrDefault(v => v!["sha256"]!.GetValue<string>() == sha) is { } version
            ? Path.Combine(libraryRoot, version["path"]!.GetValue<string>()) : null;
}
