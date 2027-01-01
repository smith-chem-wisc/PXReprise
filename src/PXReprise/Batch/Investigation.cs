using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using PXReprise.Config;

namespace PXReprise.Batch;

/// <summary>
/// Decision 0167: what a whole deposit's failure leaves for whoever looks at it. Nothing of the deposit is deleted, and
/// <c>00_investigation\&lt;utc&gt;-&lt;status&gt;.md</c> in its folder asks a person or an AI agent to find the cause before anything is
/// deleted or run again: the facts the batch has, the questions to settle, the ways out with what each costs, and what to tell the
/// person who decides. Its row in <c>decisions_needed.tsv</c> names the file.
/// </summary>
internal static class Investigation
{
    /// <summary>The folder's first characters keep it beside the other stages; a worker's package carries it as it does those.</summary>
    public const string Folder = "00_investigation";

    public const string QcRefused = "skipped_acquisition_full", SearchFailed = "search_failed", FetchFailed = "fetch_failed";

    private const int LogLines = 30, FilesShown = 25;

    /// <summary>What a deposit's folder holds that took hours to fetch or make: its raw files and calibrated spectra, and every byte in it.</summary>
    public sealed record Held(int Files, long Bytes)
    {
        public double Gb => Math.Round(Bytes / 1e9, 2);
        public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Files} spectra file(s), {Bytes / 1e9:0.00} GB in all");
    }

    public static Held HeldIn(string runDir)
    {
        if (!Directory.Exists(runDir)) return new Held(0, 0);
        var files = Directory.EnumerateFiles(runDir, "*", SearchOption.AllDirectories).ToList();
        return new Held(files.Count(IsSpectra), files.Sum(f => new FileInfo(f).Length));
    }

    public static bool IsSpectra(string path) =>
        path.EndsWith(".raw", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".mzML", StringComparison.OrdinalIgnoreCase);

    /// <summary>Writes the file and returns its path relative to <paramref name="runDir"/>, with forward slashes.</summary>
    /// <param name="onWorker">The deposit failed on a search worker, which keeps its files until <c>batch release</c>.</param>
    public static string Write(string runDir, string acc, string status, string reason, string? profile, bool onWorker, JsonObject? qcReport, DateTime utc)
    {
        string rel = $"{Folder}/{utc.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture)}-{status}.md";
        string path = Path.Combine(runDir, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, Text(runDir, acc, status, reason, profile, onWorker, qcReport, utc), new UTF8Encoding(false));
        return rel;
    }

    internal static string Text(string runDir, string acc, string status, string reason, string? profile, bool onWorker, JsonObject? qcReport, DateTime utc)
    {
        var held = HeldIn(runDir);
        var refused = Refused(qcReport);
        var s = new StringBuilder();
        void Line(string text = "") => s.Append(text).Append('\n');

        Line($"# Investigate {acc} before anything is deleted or run again");
        Line();
        Line(status switch
        {
            QcRefused => "The whole deposit was downloaded, and the quality check refused some of its files, so nothing was searched.",
            FetchFailed => "The download of the whole deposit failed, so nothing was searched.",
            _ => "The full search failed, so nothing was delivered.",
        } + " **Nothing has been deleted.**");
        Line();
        Line("You are the person, or the AI agent, who looks after this batch. Find out what happened, then take the person who decides a recommendation.");
        Line("**Until they have chosen, delete nothing and retry nothing.** Checks that only read are fine.");
        Line();
        Line("## What the batch knows");
        Line();
        Line($"- When: {utc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)}");
        Line($"- Machine: {Environment.MachineName}{(onWorker ? " (a search worker)" : "")}");
        Line($"- Status: `{status}`{(profile is null ? "" : $", under `{profile}`")}");
        Line($"- Reason given: {OneLine(reason)}");
        Line($"- Kept: {held}, in `{runDir}` on that machine");
        if (refused.Count > 0) AppendRefused(Line, refused, qcReport!.Count, Listed(runDir));
        if (status == SearchFailed && LogTail(Path.Combine(runDir, "04_search", "metamorpheus.log")) is { Count: > 0 } tail)
        {
            Line();
            Line($"The last {tail.Count} line(s) of `04_search/metamorpheus.log`:");
            Line();
            foreach (string l in tail) Line("    " + l);
        }
        Line();
        Line("## Find the cause");
        Line();
        int n = 0;
        foreach (string q in Questions(status)) Line($"{++n}. {q}");
        Line();
        Line("## What could be done");
        Line();
        Line("| Choice | When it fits | What it costs | How |");
        Line("|---|---|---|---|");
        foreach (var (choice, fits, costs, how) in Mitigations(acc, status, onWorker)) Line($"| {choice} | {fits} | {costs} | {how} |");
        Line();
        // Outside the table: a pattern's bars would need escapes in a cell, and a copied escape makes a pattern that matches nothing.
        Line("To leave a file out, in the question file (keep what it excludes already, and say why in `reason`):");
        Line();
        Line($"    {Table(acc)}");
        Line($"    exclude_files = {(refused.Count is > 0 and <= 10 ? $"'^({string.Join("|", refused.Select(r => Regex.Escape(r.Name)))})$'" : "'...'")}");
        Line();
        Line("The question is read when the batch starts, and `batch retry` is refused while one runs. So: stop the batch, edit, retry, start.");
        Line("A retry checks the files it finds on disk and downloads only what is missing"
             + (onWorker ? ", and the deposit goes back to this machine when it has room." : "."));
        Line();
        Line("## Tell the person who decides");
        Line();
        Line("- What happened, in plain words, and the evidence for the cause. Say so if the cause is a guess.");
        Line("- The choices that fit, each with what it costs: files and samples lost, hours, disk.");
        Line("- The one you recommend, and why.");
        Line("- Whether it can happen to other deposits, and what would prevent it.");
        Line();
        Line("Write the finding at the end of this file, then carry out what they chose.");
        Line();
        Line("## Finding");
        Line();
        return s.ToString();
    }

    private sealed record RefusedFile(string Name, string Why);

    private static List<RefusedFile> Refused(JsonObject? report) =>
        (report ?? new JsonObject()).Where(kv => kv.Value?["pass"]?.GetValue<bool>() != true)
            .Select(kv => new RefusedFile(kv.Key, string.Join("/", kv.Value?["fail_reasons"]?.AsArray().Select(r => r!.GetValue<string>()) ?? [])
                                                  + (kv.Value?["error"]?.GetValue<string>() is { } e ? $" ({e})" : ""))).ToList();

    private sealed record ListedFile(long? Repository, long? Here, bool Checksum);

    /// <summary>The fetch record's files: the size the repository lists, the size on disk, and whether the repository's checksum matched
    /// (one it publishes is checked at the download, which fails on another). Empty when the record does not read.</summary>
    private static Dictionary<string, ListedFile> Listed(string runDir)
    {
        string path = Path.Combine(runDir, "02_fetch", "fetch_manifest.json");
        var listed = new Dictionary<string, ListedFile>(StringComparer.Ordinal);
        try
        {
            if (!File.Exists(path)) return listed;
            foreach (var f in JsonNode.Parse(File.ReadAllText(path))?["files"]?.AsArray() ?? [])
                if (f?["name"]?.GetValue<string>() is { } name)
                    listed[name] = new ListedFile(f["pride_size_bytes"]?.GetValue<long>(), f["local_size_bytes"]?.GetValue<long>(), f["pride_checksum"] is not null);
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException or FormatException) { }
        return listed;
    }

    private static void AppendRefused(Action<string> line, List<RefusedFile> refused, int of, Dictionary<string, ListedFile> listed)
    {
        // What a file of this deposit usually weighs: one cut short stands out.
        var passed = listed.Where(f => refused.All(r => r.Name != f.Key)).Select(f => f.Value.Here ?? 0).Where(b => b > 0).Order().ToList();
        long? usual = passed.Count == 0 ? null : passed[passed.Count / 2];
        line("");
        line($"{refused.Count} of {of} file(s) were refused:");
        line("");
        line("| File | Why | MB here | MB the repository lists | What the sizes say |");
        line("|---|---|---|---|---|");
        foreach (var r in refused.Take(FilesShown))
        {
            listed.TryGetValue(r.Name, out var f);
            line($"| {Cell(r.Name)} | {Cell(r.Why)} | {Mb(f?.Here)} | {Mb(f?.Repository)} | {Cell(Reading(f, usual))} |");
        }
        if (refused.Count > FilesShown) line($"\n{refused.Count - FilesShown} more are in `02b_qc/qc_report.json`.");
    }

    private static string Reading(ListedFile? f, long? usual)
    {
        if (f is not { Here: { } here, Repository: { } there }) return "no record of its download to compare with";
        string say = here != there ? "our copy is not the repository's size: fetch this file again"
            : f.Checksum ? "our copy is the repository's, by size and checksum: fetching it again gives the same file"
            : "our copy has the repository's size; it publishes no checksum, so a changed byte cannot be ruled out";
        return usual is { } u && here < u / 2
            ? say + string.Create(CultureInfo.InvariantCulture, $". It is {100.0 * here / u:0}% of this deposit's usual file size: it may be cut short") : say;
    }

    private static IEnumerable<string> Questions(string status) => status switch
    {
        QcRefused =>
        [
            "**One file or many?** One or two refused files usually mean damaged files. All of them, or all of one kind, usually means the check does not fit the deposit.",
            "**Is our copy the repository's?** The table says what the sizes tell. If the sizes differ, the fault is our download, and only that file is needed again.",
            "**Is the file itself damaged?** Open it with another reader, on another machine. Compare its size with the files of the same batch.",
            "**Was the file only locked or unreadable for a moment?** Run the check on that file again (`pxreprise qc`) with no batch using it.",
            "**What would be lost without it?** A fraction of a sample, a whole sample, or a whole TMT plex are different losses: look it up in the design (the SDRF).",
        ],
        FetchFailed =>
        [
            "**Is it the service or the file?** Look at `batch.log`: many files failing at one time points to the repository or the network, one file failing every time to that file.",
            "**What is here already?** Count the files on disk against the ones listed. They are checked and used by a retry.",
            "**Does the repository still list the file, at the same size?** A replaced or withdrawn file fails its checksum or is not found.",
            "**Was it this machine?** Free disk, a stalled network, or a time limit too short for the files (`fetch_stall_minutes`).",
        ],
        _ =>
        [
            "**Where did it stop?** The log's last lines name the task and the file.",
            "**Did the machine run out of something?** Compare memory and free disk at that time with the size of the deposit, and look for a reboot or an update.",
            "**Is it one file?** An exception that names a raw file points to that file, and not to the search.",
            "**Has it happened before?** Look for other `search_failed` deposits under the same profile, MetaMorpheus release, database or spectral library.",
            "**What would be different the second time?** A retry with nothing changed usually fails again, hours later.",
        ],
    };

    /// <summary>The question's table for this deposit: a split's group has its own.</summary>
    private static string Table(string acc) => SearchKey.Group(acc) is { } group ? $"[splits.{SearchKey.Accession(acc)}.{group}]" : $"[exceptions.{acc}]";

    private static IEnumerable<(string Choice, string Fits, string Costs, string How)> Mitigations(string acc, string status, bool onWorker)
    {
        string retry = $"`pxreprise batch retry <question.toml> {acc} --reason \"...\"`";
        string leaveOut = $"`exclude_files`, as below this table. Then {retry}";
        if (status == QcRefused)
        {
            yield return ("Leave the refused file(s) out", "The file is damaged at the source, and the design stands without it", "What question 5 found", leaveOut);
            yield return ("Fetch the file again", "Our copy differs from the repository's", "One download", $"Move that one file out of `02_fetch/spectra` (do not delete it), then {retry}");
            yield return ("Ask the depositors for a whole copy", "The repository's own copy is damaged, and the file matters", "Days of waiting", $"Write to them; `replace_files` under `{Table(acc)}` takes the file they send");
        }
        else if (status == FetchFailed)
        {
            yield return ("Try again", "The service or the network was down and is back", "Only the files not here yet", retry);
            yield return ("Leave the file out", "One file cannot be had, and the design stands without it", "That file's share of its sample", leaveOut);
        }
        else
        {
            yield return ("Remove the cause and search again", "The cause is known, and is the machine, a file or a setting", "One search", retry);
            yield return ("Leave a file out", "One file stops the search", "That file's share of its sample", leaveOut);
            yield return ("Report it to MetaMorpheus or PXReprise", "The program failed on good input", "Waiting for a release", "Send the command, this file and the log");
        }
        yield return ("Exclude the deposit", "It cannot answer the question without what is lost", "The deposit", "An `exclude` row in the question's `decisions.tsv`, with the reason");
        if (onWorker)
            yield return ("Free the disk", "Only after the person has chosen, and no retry will use the files", "Downloading it all again, if that changes",
                $"`pxreprise batch release <question.toml> {acc} --machine <machine.toml> --reason \"...\"`, on the delivering machine");
    }

    private static List<string> LogTail(string path)
    {
        try { return File.Exists(path) ? File.ReadLines(path).Where(l => l.Trim().Length > 0).TakeLast(LogLines).Select(l => l.Length > 400 ? l[..400] + " ..." : l).ToList() : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    private static string OneLine(string s) => s.ReplaceLineEndings(" ");
    private static string Cell(string s) => OneLine(s).Replace("|", "\\|");
    private static string Mb(long? bytes) => bytes is { } b ? (b / 1e6).ToString("0.0", CultureInfo.InvariantCulture) : "?";
}
