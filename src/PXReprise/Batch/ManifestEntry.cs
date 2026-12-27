using System.Text.Json;
using System.Text.Json.Nodes;
using PXReprise.Config;
using PXReprise.Discovery;
using PXReprise.Fetch;

namespace PXReprise.Batch;

/// <summary>What <see cref="ManifestEntry.Append"/> did with a deposit's entry (G144).</summary>
public enum ManifestWrite
{
    /// <summary>The deposit had no entry: this search's is added.</summary>
    Appended,

    /// <summary>The entry described another search (after a re-search, or an earlier search's entry for a requeued
    /// deposit): this search's replaces it, keeping what its owner wrote.</summary>
    Replaced,

    /// <summary>The entry already describes this search (a restart delivering it again): left as it is.</summary>
    Kept,
}

/// <summary>
/// Appends a dataset's <c>include</c> entry to the question's dataRepo manifest, in the shape `datarepo ingest` reads
/// (the aging batch's entry, field for field). Idempotent: an entry that already describes this search is left alone. One
/// that describes another search is replaced, keeping what was written in it: once after a re-search, and (G144) when a
/// requeued deposit's entry is an earlier search's.
/// </summary>
public static class ManifestEntry
{
    /// <summary>The flag of a DIA delivery: its amounts are not to be used yet (decision 0151).</summary>
    public const string DiaAmountsProvisional = "dia_amounts_provisional";

    /// <summary>
    /// A new question's manifest, written the first time a deposit is delivered: the header dataRepo requires
    /// (<c>work_root</c>, <c>store</c>, <c>datasets</c>). An existing manifest (aging's, written by hand) is never touched.
    /// </summary>
    /// <param name="workRoot">The MACHINE's <c>work_root</c>, never the question's run root. Every provenance record names
    /// its inputs relative to the machine's root (<c>"root": "work_root"</c>: the databases, the upstream stages' records),
    /// and the machine keeps MetaMorpheus's settings under it by default; datarepo resolves all of them against the
    /// manifest's <c>work_root</c>. Until 1.0.0 the run root was written here, and an ingest under it lost the bundle's
    /// databases, its modifications and its fetch and QC records while still exiting 0 (dataRepo's seam test, G139).
    /// The root is written relative to the manifest where one folder holds the other, so that tree can move; otherwise
    /// it is written absolute.</param>
    public static void EnsureExists(string manifestPath, string instance, string workRoot)
    {
        if (File.Exists(manifestPath)) return;
        string dir = Path.GetDirectoryName(Path.GetFullPath(manifestPath))!;
        Directory.CreateDirectory(dir);
        string full = Path.GetFullPath(workRoot);
        // A root on another drive comes back from GetRelativePath already absolute (no ".." in it), and is kept as is.
        string rel = Path.GetRelativePath(dir, full).Replace('\\', '/');
        var parts = rel.Split('/');
        string root = parts.All(p => p == "..") || parts.All(p => p != "..") ? rel : full.Replace('\\', '/');
        File.WriteAllText(manifestPath, $"""
            # dataRepo manifest for the question '{instance}', written by PXReprise. `datarepo ingest` reads it; the batch
            # appends one `include` entry per searched deposit. work_root is the machine's (the root every provenance record
            # names its inputs against); an entry's run is relative to it. A relative root is relative to this file.
            manifest_version: 1
            instance: {instance}
            work_root: {root}
            store: store

            datasets:

            """);
    }

    /// <summary>
    /// The manifest's text with LF line ends, whatever the file holds. EVERY reader of a manifest parses this, never
    /// <c>File.ReadAllText</c>: aging's manifest is CRLF (2026-10-18: all 3,534 lines), and .NET's multiline <c>$</c> never
    /// matches before <c>\r</c>. v0.4.23 and earlier read no <c>status</c>, <c>flags</c> or <c>enrichment</c> from a CRLF
    /// entry, so a re-search dropped the owner's flags (PXD021762's <c>enriched</c>). Writers keep the file's own line ends.
    /// </summary>
    public static string ReadLf(string manifestPath) => File.ReadAllText(manifestPath).ReplaceLineEndings("\n");

    /// <summary>The manifest's own <c>work_root</c>, resolved as dataRepo resolves it (relative to the manifest), or null.</summary>
    public static string? WorkRootOf(string manifestPath)
    {
        var m = System.Text.RegularExpressions.Regex.Match(ReadLf(manifestPath), @"(?m)^work_root:\s*([^#\n]+)");
        if (!m.Success) return null;
        string v = m.Groups[1].Value.Trim().Trim('"', '\'');
        return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(manifestPath))!, v));
    }

    /// <summary>
    /// <paramref name="workRoot"/> is the fallback for a manifest that names none; an entry's <c>run</c> is relative to the
    /// manifest's own <c>work_root</c>, because that is what dataRepo joins it to.
    /// </summary>
    /// <param name="split">v0.4.43 (D33): the group this search is of a split deposit, or null for a whole deposit. Its entry
    /// is keyed by the search key and carries <c>split_reason</c> (dataRepo 093: the one fact the key cannot carry), and the
    /// deposit's own entry, if still served, is retired in the same write (<c>status: superseded</c>), because the store
    /// serves the bare bundle and both halves side by side, silently, while it is not (R31).</param>
    /// <param name="restrictions">v0.4.46: the uses the question declares for this entry (<c>[restrictions.&lt;key&gt;]</c>);
    /// <see cref="Restrictions"/> adds its rule and writes the key in the same write as the entry.</param>
    /// <returns>What it did (G144): the batch logs it, so the log never says an entry was appended when it was not.</returns>
    public static ManifestWrite Append(string manifestPath, QueueEntry e, Profile profile, string runDir, JsonObject? state, string workRoot, SplitGroup? split = null,
        IReadOnlyDictionary<string, string>? restrictions = null)
    {
        workRoot = WorkRootOf(manifestPath) ?? workRoot;
        // Parsed as LF, written back in the file's own line ends (aging's is CRLF).
        bool crlf = File.ReadAllText(manifestPath).Contains("\r\n");
        string text = ReadLf(manifestPath);
        // Count from qc_report.json, never from the raw files: cleanup has already deleted them (dataRepo hashes `files`
        // into the bundle id and reconciles it against the runs, and caught `files: 0` on the very first dataset).
        var qc = JsonNode.Parse(File.ReadAllText(Path.Combine(runDir, "02b_qc", "qc_report.json")))!.AsObject();
        var excluded = state?["qc_excluded"]?.AsArray().Select(x => x!.GetValue<string>()).ToList() ?? new List<string>();
        int nfiles = qc.Count - excluded.Count;
        var search = JsonNode.Parse(File.ReadAllText(Path.Combine(runDir, "04_search", "provenance.json")))!;
        string mm = search["tools"]?["MetaMorpheus"]?["release"]?.GetValue<string>() ?? profile.MetaMorpheus;
        string run = Path.GetRelativePath(workRoot, runDir).Replace('\\', '/');
        string results = $"04_search/mm/{SearchTaskFolder(profile, runDir)}";
        // A re-search (batch research) replaces the deposit's entry once, keeping what its owner wrote in it: the old
        // status, any flags, its enrichment (v0.4.24), and the old notes, quoted as what the entry said before (aging
        // curates notes by hand).
        var research = state?["researched"] is JsonArray rs && rs.Count > 0 ? rs[^1] as JsonObject : null;
        string marker = research is null ? "" : $"RE-SEARCHED {research["utc"]}";
        bool reSearch = research is not null;
        (string Status, List<string> Flags, string Enrichment, string Notes, string Kept)? earlier = null;
        string? replacing = null;
        if (text.Contains($"accession: {e.Accession}\n"))
        {
            var (start, end) = Block(text, e.Accession);
            string old = text[start..end];
            // The first write after a research replaces the entry, whatever it says. Otherwise an entry that describes this
            // search (a restart delivering it again) is kept. G144 (2026-11-27): until now every other entry was kept too, so
            // a requeued deposit whose entry an earlier search wrote (PXD027318 and PXD036557: the Python batch's, under
            // MetaMorpheus 1.1.11) was ingested from that search's outputs, "unchanged", while the log said "appended".
            reSearch = research is not null && !old.Contains(marker, StringComparison.Ordinal);
            if (!reSearch && DescribesSearch(old, run, results, mm, nfiles)) return ManifestWrite.Kept;
            if (!reSearch)
                replacing = $"run {Value(Field(old, "run")) ?? "none"}, MetaMorpheus {Value(Field(old, "metamorpheus")) ?? "none"}, {Value(Field(old, "files")) ?? "no"} files";
            earlier = (Field(old, "status") ?? "include",
                       (Field(old, "flags") ?? "").Trim('[', ']').Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList(),
                       (Field(old, "enrichment") ?? "").Trim('[', ']').Trim(),
                       Notes(old), Unowned(old));
            text = text[..start].TrimEnd('\n') + (end < text.Length ? "\n\n" : "\n") + text[end..];
        }
        int taxon = profile.Databases[e.Organism].Taxon
                    ?? throw new InvalidOperationException($"{profile.Key} gives no taxon for '{e.Organism}'");
        // v0.4.24: a re-search keeps the entry's enrichment. The screen reads only the deposit's text, which has not changed,
        // and the owner curates the value: PXD021762's isolated mitochondria are 'other', PXD057407's
        // global arm 'none', and v0.4.23's re-search wrote back the screen's 'none' and 'phospho'.
        string screened = state?["enrichment"]?.GetValue<string>() ?? "none";
        string enrichment = earlier?.Enrichment is { Length: > 0 } curated ? curated : screened;
        bool sheetSaysIt = state?["enrichment_source"]?.GetValue<string>() == ChemistrySource.CuratedSdrf;   // G179: not the record's text
        // v0.4.26: an overlay keeps its name when its content changes, so the note gives
        // each one's sha256 prefix from the search's own inputs: that is what tells two versions apart.
        string Sha12(string name) =>
            search["inputs"]?.AsArray().FirstOrDefault(i => i?["path"]?.GetValue<string>() is { } p
                && string.Equals(Path.GetFileName(p.Replace('\\', '/')), name, StringComparison.OrdinalIgnoreCase))?["sha256"]?.GetValue<string>() is { Length: >= 12 } s
                ? $"{name} (sha {s[..12]})" : name;
        var extras = search["extra_databases"]?.AsArray().Select(x => Sha12(Path.GetFileName(x!.GetValue<string>().Replace('\\', '/')))).ToList() ?? new List<string>();

        var notes = new List<string>();
        // The repository the raw files came from, as the fetch recorded it; a record that names none is PRIDE's.
        string fetchManifest = Path.Combine(runDir, "02_fetch", "fetch_manifest.json");
        var fetch = File.Exists(fetchManifest) ? JsonNode.Parse(File.ReadAllText(fetchManifest)) : null;
        string repository = fetch?["repository"]?.GetValue<string>() ?? "PRIDE";
        if (split is not null)
            notes.Add($"SPLIT ({split.By}): one of {split.Keys.Count} searches of {split.Accession}, each delivered under its own key "
                + $"({string.Join(", ", split.Keys)}); this one searches group '{split.Group}' only. A raw file is in one group; {repository} holds them all under {split.Accession}. "
                + $"The question's reason: {split.Reason.Replace('"', '\'')}.");
        // From what the search did (its provenance flags), no longer assumed: an SDRF design and the search's own SDRF exist
        // since label-free-dda@4 (D28).
        var searchFlags = search["flags"]?.AsArray().Select(x => x!.GetValue<string>()).ToList() ?? new List<string> { "no_design_file", "no_output_sdrf" };
        var flags = new[] { "no_design_file", "no_output_sdrf" }.Where(f => searchFlags.Any(x => x.StartsWith(f + ":", StringComparison.Ordinal) || x == f)).ToList();
        // D28 (D-2): a question exception changed this deposit's caps or chose its runs; never silent.
        if (state?["exception"]?.GetValue<string>() is { } exception)
        {
            notes.Add($"QUESTION EXCEPTION: {exception}.");
            flags.Add("question_exception");
        }
        // v0.4.39: raw files the question replaced are not PRIDE's bytes; each is named with PRIDE's
        // SHA-1, the replacement's SHA-256 and why, from the fetch's own record.
        if (fetch?["files"] is JsonArray fetched)
        {
            var replaced = fetched.Where(f => f?["replaced"] is JsonObject).Select(f => f!).OrderBy(f => f["name"]!.GetValue<string>(), StringComparer.Ordinal).ToList();
            if (replaced.Count > 0)
                notes.Add($"REPLACED RAW FILES: {replaced.Count} of {fetched.Count} raw files searched are the question's replacements, not PRIDE's bytes: "
                    + string.Join("; ", replaced.Select(f => $"{f["name"]} (PRIDE SHA-1 {f["replaced"]!["pride_sha1"]}, replacement SHA-256 {f["replaced"]!["sha256"]}: {f["replaced"]!["note"]})")) + ".");
        }
        // Too few cysteine peptides for a whole proteome points to an alkylant the search did not use.
        if (enrichment == "none" && searchFlags.FirstOrDefault(f => f.StartsWith("cysteine_poor:", StringComparison.Ordinal)) is { } cysPoor)
        {
            flags.Add("cysteine_poor");
            // With no alkylation, only free cysteines are found and disulfide-bonded ones stay invisible,
            // so a low share is what the chemistry predicts, not a missed alkylant.
            bool unalkylated = state?["chemistry"]?["alkylation"]?["value"]?.GetValue<string>() == "none";
            notes.Add($"CYSTEINE-POOR: {cysPoor["cysteine_poor: ".Length..]}."
                + (unalkylated ? $" Expected here: the cysteines were not alkylated (alkylation none, {state!["chemistry"]!["alkylation"]!["source"]}), so only free cysteines are identified and disulfide-bonded ones are not." : ""));
        }
        if (enrichment != "none")
        {
            // v0.4.17: the enrichment's own words (enrichment_evidence); screen_evidence is the acquisition call's, which a
            // state written before 0.4.17 holds instead, usually empty.
            string ev = (state?["enrichment_evidence"]?.GetValue<string>() ?? state?["screen_evidence"]?.GetValue<string>() ?? "").Replace('"', '\'');
            string says = enrichment != screened ? "this entry said so before the re-search (ENRICHMENT KEPT below)"
                : sheetSaysIt ? $"the question's curated SDRF says '{ev}' for every file"
                : ev.Length > 0 ? $"the deposit's own text says '...{ev}...'" : "the deposit's own text names an enrichment";
            notes.Add($"ENRICHED ({enrichment}): {says}. Intensities describe the enriched material, not the whole proteome; never pool them with whole proteomes as abundance.");
            flags.Add("enriched");
        }
        // The probe search's measurement used to stop at state.json, so an enrichment the text did not
        // state reached the store as a whole proteome. It is a prose flag and a note, like G16 below: which run is which is
        // curation (`enrichment`, `run_enrichment`, `mixed_enrichment`), because three probe runs are not every run.
        if (enrichment == "none" && state?["enrichment_measured"]?.GetValue<string>() is { Length: > 0 } measured)
        {
            notes.Add($"MEASURED ENRICHMENT ({measured}): the probe search found it in at least one probe run (01_experiment), but the text states none. Curate `enrichment` and, if only some runs are enriched, `run_enrichment` before pooling.");
            flags.Add("possibly_mixed_enrichment");
        }
        if (excluded.Count > 0)
        {
            notes.Add($"QC-EXCLUDED FILES: {string.Join(", ", excluded)} failed QC on {string.Join("/", profile.Qc.Excludable)} (a blank or failed injection) and were not searched; the deposit has {qc.Count} raw files.");
            flags.Add("qc_excluded_files");
        }
        // G16: a prose flag and a note only. `mixed_enrichment` itself changes what the ingest does with every run, so it
        // is set by hand with the per-run map, never guessed from file names.
        if (MixedSamples.Detect(qc.Select(kv => kv.Key)) is { } mixed)
        {
            notes.Add($"POSSIBLY MIXED SAMPLES: the raw file names hold {MixedSamples.Describe(mixed)}. If these are different enrichments, the dataset-level `enrichment` cannot say which run is which; curate `run_enrichment` and the `mixed_enrichment` flag before pooling.");
            if (!flags.Contains("possibly_mixed_enrichment")) flags.Add("possibly_mixed_enrichment");
        }
        // G19: a deposit searched with its own chemistry says what was used and where each fact came from (D22). A fact read
        // from protocol text is a guess, flagged as one; the flag is prose (no ingest change).
        if (state?["chemistry"] is JsonObject chem)
        {
            string F(string k) => $"{chem[k]?["value"]} ({chem[k]?["source"]})";
            var cys = chem["cysteine_mods"]?.AsArray().Select(m => $"{m!["name"]} {(m["fixed"]!.GetValue<bool>() ? "fixed" : "variable")}").ToList() ?? new List<string>();
            notes.Add($"CHEMISTRY (G19): protease {F("protease")}; cysteine {(cys.Count == 0 ? "unmodified" : string.Join(" + ", cys))} ({chem["alkylation"]?["source"]}); label {F("label")}.");
            if (chem["guessed"]?.GetValue<bool>() == true) flags.Add("chemistry_guessed");
        }
        var qcFlags = state?["qc_payload_flags"]?.AsArray().Select(x => x!.GetValue<string>()).ToList() ?? new List<string>();
        if (qcFlags.Count > 0)
            // A note, not a manifest flag: QC reporting is not a property of the data dataRepo stores (05_qc is not ingested).
            notes.Add($"QC REPORT: the qc-payload stage recorded {string.Join(", ", qcFlags)}; see 05_qc/provenance.json. The search and its results are unaffected.");
        if (Search.DiaSearch.IsDia(profile))
        {
            // Decision 0151: the identifications stand, the amounts failed the accuracy test of 2026-11-30.
            flags.Add(DiaAmountsProvisional);
            notes.Add("DIA AMOUNTS ARE PROVISIONAL: MetaMorpheus's DIA amounts failed our accuracy test, so no differential statistics were run. What was identified stands. The deposit is to be searched again when the amounts are fixed.");
        }
        notes.Add($"Searched by PXReprise under profile {profile.Key}" + (extras.Count > 0 ? $", with extra databases {string.Join(", ", extras)}" : "") + ".");
        notes.Add($"{Capitalise(e.Organism)}; {Uncapitalise(profile.Description)}. Raw spectra were deleted after the search; {repository}{(fetch?[(RepositoryHost.Named(repository)?.AccessionField) ?? ""]?.GetValue<string>() is { Length: > 0 } msv ? $" ({msv})" : "")} is the source of truth and the fetch provenance holds every SHA-256.");
        if (reSearch)
            notes.Add($"{marker} (was {research!["previous_profile"] ?? "?"}; the earlier output is in {research["moved_to"]}): {research["reason"]}.");
        if (replacing is not null)
            notes.Add($"REPLACED: this entry described an earlier search ({replacing}). The deposit was searched again without `batch research`, and this search's entry replaces it, keeping what its owner wrote (G144).");
        if (earlier is { } was)
        {
            string since = reSearch ? "the re-search" : "this search";
            // The two the search decides are the NEW search's, never carried over.
            foreach (string f in was.Flags) if (!flags.Contains(f) && f is not ("no_design_file" or "no_output_sdrf")) flags.Add(f);
            if (enrichment != screened)
                notes.Add($"ENRICHMENT KEPT: this entry said [{enrichment}] before {since} and keeps it; {(sheetSaysIt ? "the question's curated SDRF says" : "the screen of the deposit's text reads")} [{screened}]. Change `enrichment` here if the screen is right.");
            if (was.Notes.Length > 0) notes.Add($"BEFORE {since.ToUpperInvariant()} this entry said: \"{was.Notes.Replace('"', '\'')}\"");
        }

        // v0.4.37 (our 074 promised it): an isobaric search's entry names the reagent and its plex, which
        // name the channels; datarepo 1.4.1 refuses reporter tables under `labelling: none` (PXD043296, PXD034564 were).
        // Decision 0072: a DIA search is label-free too, and `acquisition: DIA` sends the ingest down its DIA path; the entry
        // never spells a new quant method (dataRepo's check of PLAN_dia-1).
        bool dia = Search.DiaSearch.IsDia(profile);
        string quant = profile.QuantMethod is "flashlfq" or Search.DiaSearch.QuantMethod ? "label-free" : profile.QuantMethod;
        if (profile.QuantMethod == "reporter_ion")
        {
            string kit = search["isobaric"]?["kit"]?.GetValue<string>()
                         ?? throw new InvalidOperationException($"{e.Accession}: an isobaric search's provenance names no kit");
            var (labelling, plex) = Qc.IsobaricReporters.Labelling(kit)
                                    ?? throw new InvalidOperationException($"{e.Accession}: no kit is searched as '{kit}'");
            quant = $"{labelling}\n    labelling: {labelling}\n    labelling_plex: {plex}";
        }

        string entry = $"""

  - accession: {e.Accession}
    status: {earlier?.Status ?? "include"}
{(split is null ? "" : $"    split_reason: {split.By}\n")}    delivery: pending
    title: {JsonSerializer.Serialize(e.Title)}
    run: {run}
    stages:
      qc: 02b_qc
      search: 04_search
    search_results: {results}
    files: {nfiles}
    organism: NCBITaxon:{taxon}
    acquisition: {(dia ? "DIA" : "DDA")}
    quant_method: {quant}
    metamorpheus: "{mm}"
    provenance_schema: aging-provenance/3
    enrichment: [{enrichment}]
    flags: [{string.Join(", ", flags)}]
{earlier?.Kept ?? ""}    notes: >
      {string.Join(" ", notes)}

""";
        // Write beside it and rename over it: a reader (dataRepo, aging's publish) must never see a half-written manifest
        // (dataRepo 010 caught one). On one volume the rename is atomic.
        // The raw string above carries the line ends of the checkout it was compiled from, so it is normalised too.
        if (split is not null) text = RetireSplitDeposit(text, split);
        string tmp = manifestPath + ".pxreprise-tmp";
        string written = text.TrimEnd('\n') + "\n" + entry.ReplaceLineEndings("\n").TrimEnd('\n') + "\n";
        written = Restrictions.ApplyTo(written, e.Accession, restrictions,
            search["experimental_design"]?["flag"]?.GetValue<string>() == Search.DesignStage.NoChannelDesign);
        File.WriteAllText(tmp, crlf ? written.ReplaceLineEndings("\r\n") : written);
        PastReaders.Do(() => File.Move(tmp, manifestPath, overwrite: true));
        return earlier is null ? ManifestWrite.Appended : ManifestWrite.Replaced;
    }

    /// <summary>
    /// G144: whether an entry describes the search in <paramref name="run"/>: the same run folder and search results, the
    /// same MetaMorpheus release and the same file count, as this writer writes them. An entry an earlier search wrote
    /// does not (PXD036557's names the Python batch's <c>run_2026-09-18/PXD036557_n18</c> and MetaMorpheus 1.1.11).
    /// </summary>
    internal static bool DescribesSearch(string block, string run, string results, string mm, int files) =>
        SamePath(Value(Field(block, "run")), run) && SamePath(Value(Field(block, "search_results")), results)
        && Value(Field(block, "metamorpheus")) == mm
        && Value(Field(block, "files")) == files.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static bool SamePath(string? a, string b) => a is not null
        && string.Equals(a.Replace('\\', '/').TrimEnd('/'), b.Replace('\\', '/').TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

    /// <summary>A scalar as an entry holds it: a trailing YAML comment and the quotes removed (aging's hand-written
    /// entries carry both: <c>metamorpheus: "1.1.11"</c>, <c>provenance_schema: aging-provenance/3   # re-derived ...</c>).</summary>
    private static string? Value(string? raw)
    {
        if (raw is null) return null;
        int hash = raw.IndexOf(" #", StringComparison.Ordinal);
        return (hash >= 0 ? raw[..hash] : raw).Trim().Trim('"', '\'');
    }

    /// <summary>
    /// Records that <paramref name="key"/>'s ingest succeeded: its entry's <c>delivery: pending</c> becomes
    /// <c>delivery: delivered</c> with <c>delivered_utc</c>. The batch writes an entry before it ingests it, so an entry
    /// alone never proved a delivery; this field does. An entry written before the field existed (by an older engine, or
    /// by hand) gains both lines where <see cref="Append"/> writes them: after <c>split_reason</c>, else after <c>status</c>. Neither field enters the bundle (they are not content fields), and
    /// the file keeps its own line ends and is replaced whole, as <see cref="Append"/> replaces it.
    /// </summary>
    /// <exception cref="InvalidOperationException">The manifest has no entry for <paramref name="key"/>.</exception>
    public static void MarkDelivered(string manifestPath, string key, DateTime utc)
    {
        bool crlf = File.ReadAllText(manifestPath).Contains("\r\n");
        string text = ReadLf(manifestPath);
        var (start, end) = Block(text, key);
        string block = text[start..end];
        var status = System.Text.RegularExpressions.Regex.Match(block, @"(?m)^([ \t]+)status:[^\n]*$");
        string indent = status.Success ? status.Groups[1].Value : "    ";
        string stamp = $"{indent}delivered_utc: {utc.ToUniversalTime():yyyy-MM-dd'T'HH:mm:ss'Z'}";
        // Any earlier record of this entry's delivery is replaced, never stacked.
        block = System.Text.RegularExpressions.Regex.Replace(block, @"(?m)^[ \t]+delivered_utc:[^\n]*\n", "");
        var delivery = System.Text.RegularExpressions.Regex.Match(block, @"(?m)^[ \t]+delivery:[^\n]*$");
        string lines = $"{indent}delivery: delivered\n{stamp}";
        // Without one, the record goes where Append writes it: after split_reason if the entry has one, else after status.
        var anchor = System.Text.RegularExpressions.Regex.Match(block, @"(?m)^[ \t]+split_reason:[^\n]*$");
        if (!anchor.Success) anchor = System.Text.RegularExpressions.Regex.Match(block, @"(?m)^[ \t]+status:[^\n]*$");
        if (delivery.Success) block = block[..delivery.Index] + lines + block[(delivery.Index + delivery.Length)..];
        else if (anchor.Success) block = block.Insert(anchor.Index + anchor.Length, "\n" + lines);
        else
        {
            int eol = block.IndexOf('\n');
            block = eol < 0 ? block + "\n" + lines : block.Insert(eol, "\n" + lines);
        }
        string written = text[..start] + block + text[end..];
        string tmp = manifestPath + ".pxreprise-tmp";
        File.WriteAllText(tmp, crlf ? written.ReplaceLineEndings("\r\n") : written);
        PastReaders.Do(() => File.Move(tmp, manifestPath, overwrite: true));
    }

    /// <summary>
    /// v0.4.43 (dataRepo 093, R31, their (a)): the deposit's own entry, while it is <c>status: include</c>, becomes
    /// <c>status: superseded</c> with <c>reason: split into ...</c>. Its bundle stays in the store; a default build no longer
    /// serves it, and <c>include</c> brings it back. Any other status (an exclusion, an earlier retirement) is left alone.
    /// </summary>
    internal static string RetireSplitDeposit(string textLf, SplitGroup split)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(textLf, $@"(?m)^[ \t]*- accession: {split.Accession}$")) return textLf;
        var (start, end) = Block(textLf, split.Accession);
        string block = textLf[start..end];
        var status = System.Text.RegularExpressions.Regex.Match(block, @"(?m)^([ \t]+)status: include[ \t]*$");
        if (!status.Success) return textLf;
        string indent = status.Groups[1].Value;
        string reason = $"{indent}reason: {JsonSerializer.Serialize($"split into {string.Join(" and ", split.Keys)}")}";
        string retired = block[..status.Index] + $"{indent}status: superseded" + block[(status.Index + status.Length)..];
        var old = System.Text.RegularExpressions.Regex.Match(retired, @"(?m)^[ \t]+reason: .*$");
        retired = old.Success
            ? retired[..old.Index] + reason + retired[(old.Index + old.Length)..]
            : retired.Insert(retired.IndexOf($"{indent}status: superseded", StringComparison.Ordinal) + $"{indent}status: superseded".Length, "\n" + reason);
        return textLf[..start] + retired + textLf[end..];
    }

    /// <summary>
    /// The folder MetaMorpheus writes the Search task's results to: <c>Task{N}SearchTask</c>, N the Search task's place in
    /// the profile's task list, numbered as <c>SearchStage</c> numbers the TOMLs. A Search-only profile
    /// (label-free-dda-lowres@1) writes <c>Task1SearchTask</c>, which a hard-coded Task3 sent dataRepo looking past (G34).
    /// A DIA profile's is its DiaLibrarySearch task's, <c>Task{N}DiaLibrarySearchTask</c> (decision 0072): written explicitly,
    /// or the ingest would fall back to DDA's folder and refuse (dataRepo's check of PLAN_dia-1).
    /// </summary>
    internal static string SearchTaskFolder(Profile profile)
    {
        string kind = Search.DiaSearch.IsDia(profile) ? Search.DiaSearch.TaskType : "Search";
        int n = profile.Tasks.ToList().LastIndexOf(kind) + 1;
        if (n == 0) throw new InvalidOperationException($"{profile.Key} has no Search task, so it has no search results to ingest");
        return $"Task{n}{kind}Task";
    }

    /// <summary>
    /// v0.4.45: the Search task's folder as MetaMorpheus wrote it under <c>04_search/mm</c> of <paramref name="runDir"/>, else
    /// <see cref="SearchTaskFolder(Profile)"/>. A search split in two by calibrated stand-ins (SearchStage) runs the tasks
    /// after Calibration on their own, so a Calibration, Gptmd, Search profile writes <c>Task2SearchTask</c>.
    /// </summary>
    internal static string SearchTaskFolder(Profile profile, string runDir)
    {
        string mm = Path.Combine(runDir, "04_search", "mm");
        string? onDisk = Search.DiaSearch.IsDia(profile)
            ? Path.GetFileName(Search.DiaSearch.TaskFolder(mm))
            : Search.DiaSearch.DdaTaskFolders(mm).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal).LastOrDefault();
        return onDisk ?? SearchTaskFolder(profile);
    }

    /// <summary>The span of <paramref name="acc"/>'s entry: from its <c>- accession:</c> line to the next entry or the end.</summary>
    /// <summary>
    /// v0.4.38: the enrichment names an entry holds, curated or written: its <c>enrichment</c> list and the keys of its
    /// <c>run_enrichment</c> map (PXD030939's <c>phospho</c> and <c>none</c>). Null when the manifest has no entry for
    /// <paramref name="acc"/>. <paramref name="manifestLf"/> is <see cref="ReadLf"/>'s text.
    /// </summary>
    public static IReadOnlyList<string>? EnrichmentsOf(string manifestLf, string acc)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(manifestLf, $@"(?m)^[ \t]*- accession: {acc}$")) return null;
        var (start, end) = Block(manifestLf, acc);
        string block = manifestLf[start..end];
        var names = (Field(block, "enrichment") ?? "").Trim('[', ']')
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
        var lines = block.Split('\n');
        int at = Array.FindIndex(lines, l => System.Text.RegularExpressions.Regex.IsMatch(l, @"^[ \t]+run_enrichment:[ \t]*$"));
        if (at >= 0)
        {
            int indent = lines[at].Length - lines[at].TrimStart().Length;
            for (int i = at + 1; i < lines.Length; i++)
            {
                string l = lines[i];
                if (l.Trim().Length == 0) continue;
                if (l.Length - l.TrimStart().Length <= indent) break;
                var m = System.Text.RegularExpressions.Regex.Match(l, @"^[ \t]+([A-Za-z_][\w-]*):");
                if (m.Success) names.Add(m.Groups[1].Value);
            }
        }
        return names;
    }

    internal static (int Start, int End) Block(string text, string acc)
    {
        var m = System.Text.RegularExpressions.Regex.Match(text, $@"(?m)^[ \t]*- accession: {acc}\r?$");
        if (!m.Success) throw new InvalidOperationException($"{acc} has no manifest entry");
        int start = m.Index;
        var next = System.Text.RegularExpressions.Regex.Match(text[(m.Index + m.Length)..], @"(?m)^[ \t]*- accession: ");
        return (start, next.Success ? m.Index + m.Length + next.Index : text.Length);
    }

    /// <summary>
    /// The deposits the manifest excludes as copies of <paramref name="acc"/>: <c>status: exclude</c> with a <c>reason</c>
    /// that opens <c>duplicate_of: &lt;acc&gt;</c>, the form of aging's exclusion of PXD012985. Such a copy is not
    /// an original that <paramref name="acc"/> duplicates. v0.4.16: PXD011740's re-search was refused as a
    /// duplicate of PXD012985, its own excluded copy, searched in September before the duplicate screen existed.
    /// </summary>
    internal static IReadOnlySet<string> ExcludedCopiesOf(string text, string acc)
    {
        var copies = new HashSet<string>(StringComparer.Ordinal);
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, @"(?m)^[ \t]*- accession: (\S+?)\r?$"))
        {
            var (start, end) = Block(text, m.Groups[1].Value);
            string block = text[start..end];
            if (System.Text.RegularExpressions.Regex.IsMatch(block, @"(?m)^[ \t]+status: exclude\r?$")
                && System.Text.RegularExpressions.Regex.IsMatch(block, $@"(?m)^[ \t]+reason:[ \t]*([>|]-?)?[ \t]*(\r?\n[ \t]+)?duplicate_of: {System.Text.RegularExpressions.Regex.Escape(acc)}\b"))
                copies.Add(m.Groups[1].Value);
        }
        return copies;
    }

    /// <summary>The keys this writer produces; any other key of an entry belongs to its owner (aging's `excluded_runs`,
    /// `run_enrichment`, ...) and survives a re-search verbatim. v0.4.46: `restrictions` is the engine's
    /// (<see cref="Restrictions"/>), written from the entry and the question, so a re-search writes it afresh.</summary>
    private static readonly HashSet<string> Owned = new(StringComparer.Ordinal)
    {
        "accession", "status", "title", "run", "stages", "search_results", "files", "organism", "acquisition", "quant_method",
        "metamorpheus", "provenance_schema", "enrichment", "flags", "notes", "labelling", "labelling_plex", "restrictions",
        // The engine's record of whether this entry's ingest succeeded (MarkDelivered): a re-search starts it afresh.
        "delivery", "delivered_utc",
        // G211: a split set's entry carries the question's reason, written by Append itself. Unowned, a re-search kept the old
        // line beside its own, and datarepo refused the whole manifest as a duplicate key.
        "split_reason",
    };

    /// <summary>Every key of the entry this writer does not own, with its nested lines, as written (LF line ends).</summary>
    internal static string Unowned(string block)
    {
        var lines = block.Replace("\r", "").Split('\n');
        var key = System.Text.RegularExpressions.Regex.Match(block, @"(?m)^([ \t]+)status:");
        int indent = key.Success ? key.Groups[1].Value.Length : 4;
        var kept = new System.Text.StringBuilder();
        bool keeping = false;
        foreach (string l in lines.Skip(1))
        {
            int ind = l.Length - l.TrimStart().Length;
            if (l.Trim().Length > 0 && ind == indent && System.Text.RegularExpressions.Regex.Match(l.Trim(), @"^([A-Za-z_][\w-]*):") is { Success: true } m)
                keeping = !Owned.Contains(m.Groups[1].Value);
            else if (l.Trim().Length > 0 && ind < indent) keeping = false;
            if (keeping && l.Trim().Length > 0) kept.Append(new string(' ', 4)).Append(l[indent..]).Append('\n');
        }
        return kept.ToString();
    }

    private static string? Field(string block, string key) =>
        System.Text.RegularExpressions.Regex.Match(block.ReplaceLineEndings("\n"), $@"(?m)^[ \t]+{key}:[ \t]*([^\n]*)$") is { Success: true } m ? m.Groups[1].Value.Trim() : null;

    /// <summary>A folded <c>notes: &gt;</c> block (or a one-line <c>notes:</c>) as one line of text.</summary>
    private static string Notes(string block)
    {
        var lines = block.Replace("\r", "").Split('\n');
        int i = Array.FindIndex(lines, l => System.Text.RegularExpressions.Regex.IsMatch(l, @"^[ \t]+notes:"));
        if (i < 0) return "";
        string first = lines[i][(lines[i].IndexOf("notes:", StringComparison.Ordinal) + 6)..].Trim();
        if (first is not (">" or ">-" or "|" or "|-")) return first.Trim('"');
        int indent = lines[i].Length - lines[i].TrimStart().Length;
        var body = lines.Skip(i + 1).TakeWhile(l => l.Trim().Length == 0 || l.Length - l.TrimStart().Length > indent).Select(l => l.Trim());
        return string.Join(" ", body.Where(l => l.Length > 0));
    }

    private static string Capitalise(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>Lower-cases a leading capital unless the word is an acronym ("Label-free" but not "DDA").</summary>
    private static string Uncapitalise(string s) =>
        s.Length > 1 && char.IsUpper(s[0]) && !char.IsUpper(s[1]) ? char.ToLowerInvariant(s[0]) + s[1..] : s;
}
