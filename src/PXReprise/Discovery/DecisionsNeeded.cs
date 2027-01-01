namespace PXReprise.Discovery;

/// <summary>
/// D34 (the maintainer: "you have to tell the person a call needs to be made. don't just walk away"): every park that needs a
/// person's decision is written to the run's <c>decisions_needed.tsv</c>, one row per deposit and park, saying what must
/// be decided, on what evidence, and the choices. The session that runs the batch reads it, tells the question's owner in
/// a thread message, and shows it in the session brief until it is answered. The answer comes back as question data
/// (decisions.tsv, [designs], [exceptions]), never as an engine change. A park that only waits on a capability we have
/// not built (a profile, a label engine) is not a decision and is counted in the census instead.
/// </summary>
public static class DecisionsNeeded
{
    public const string FileName = "decisions_needed.tsv";

    private const string Header = "utc\taccession\tpark\tquestion\tevidence\tchoices";

    public sealed record Decision(string Question, string Choices);

    private static readonly Dictionary<string, Decision> ByPark = new(StringComparer.Ordinal)
    {
        ["waiting_unknown_protease"] = new("Which protease made these peptides? The one the deposit names is not in mzLib's protease list.",
            "name the protease in a curated SDRF; or exclude the deposit"),
        ["waiting_unknown_modification"] = new("Which cysteine modification should the search use? The deposit names one MetaMorpheus cannot resolve.",
            "name a modelled modification in a curated SDRF; or exclude the deposit"),
        ["waiting_unknown_alkylant"] = new("How were the cysteines blocked? The protocol names a thiol reagent with no modelled modification (e.g. NBF-Cl).",
            "name a modelled alkylant in a curated SDRF; search with no cysteine modification (state it); or exclude the deposit"),
        ["waiting_multi_protease"] = new("Which protease digested each file? The deposit used several and the file names do not say which.",
            "assign a protease per file in a curated SDRF; or exclude the deposit"),
        [ChemistryDetector.UnknownLabelPark] = new("Is the deposit labelled, and with what? Its SDRF's label column names no label we know, and nothing else in the deposit says.",
            "name the label (or label free sample) in a curated SDRF; or exclude the deposit"),
        ["deferred_mixed_labelling"] = new("The spectra show isobaric reporter ions in some files and not others. Which files are searched, and how?",
            "exclude one group of files ([exceptions]); split into one search per group ([splits] by = \"label\"); or exclude the deposit"),
        ["deferred_needs_design_selection"] = new("The deposit is larger than a search takes whole. Which files make the experiment?",
            "select files by name ([exceptions] include/exclude) or lift the cap for it ([exceptions]); or exclude the deposit"),
        ["waiting_species"] = new("The probe runs' own spectra say another species than the deposit's record (D35).",
            "record each run's species in a curated SDRF; approve and search that species; or exclude the deposit"),
        // v0.4.43: also a record naming two of the question's own species (human and mouse), searched whole as one before.
        ["waiting_other_organism"] = new("The deposit's repository record names another organism beside the one it is queued as, outside the question or a second of the question's own (human and mouse): runs of another species, a host and its pathogen, a xenograft, or a mislabel.",
            // v0.4.43 (the maintainer, 2026-11-08: "These dual species repos should be split and that should be an option for the human").
            "split it into one search per species ([splits.<accession>] by = \"species\", one group per species with its include_files and species; each is delivered as <accession>-<group>); say which runs to search ([exceptions] include_files / exclude_files) or what all its runs are ([exceptions] species); or exclude the deposit"),
        // v0.4.43: a raw file is in one group of a split only, checked against PRIDE's file list.
        [Batch.BatchRunner.SplitOverlapStatus] = new("The question splits this deposit, and two of its groups take the same raw file. Which group is the file in?",
            "change the groups' include_files / exclude_files so each raw file is in one group (each group of the split gets one more look by itself); or exclude the file from both"),
        ["waiting_mixed_species"] = new("A probe run holds several species and none dominates: a mixed sample (xenograft, infection, spike-in) or a mislabel.",
            "say what the sample is in a curated SDRF (mixed samples wait for sdrf's plan, sdrf 008); or exclude the deposit"),
        ["waiting_alkylation_check"] = new("Carbamidomethyl was expected, but the probe runs have almost no cysteine peptides: the cysteines were blocked some other way, or not at all.",
            "name the reagent in a curated SDRF; search with no fixed cysteine modification; or exclude the deposit"),
        ["waiting_no_identifications"] = new("The probe search identified (almost) nothing: the peptides are not what the search looks for (a label, chemistry, species or acquisition the text does not state).",
            "say what the deposit is (a curated SDRF naming its label or chemistry, or a profile that takes it); or exclude the deposit"),
        // v0.4.44: after the full search, for every profile (PXD002479 and PXD022888, iodoTMT searched as amine TMT, were delivered).
        [Batch.BatchRunner.LowIdentificationsStatus] = new("The full search identified under 1% of the MS2 spectra, so it is kept but not delivered: the peptides may not be what the search looked for (a label, chemistry, species or acquisition the text does not state), or the sample holds few peptides (a pulldown, a secretome).",
            "say what the deposit is (a curated SDRF naming its label or chemistry, or a profile that takes it) and batch research it; deliver it as it is ([exceptions] min_identification_rate = 0, with the reason); or exclude the deposit"),
        ["unsupported_fragmentation"] =new("Some files' MS2 fragmentation cannot be searched per file (an unsupported type, no header, or ion-trap and Orbitrap MS2 mixed).",
            "exclude those files ([exceptions]); or exclude the deposit until a profile supports them"),
        // v0.4.41: PXD005035, 2026-11-07, 280 GB waiting on one raw file. An exception does not reopen this status (Settled), hence the retry.
        ["skipped_acquisition_full"] = new("QC refused some of the raw files of a whole downloaded deposit, so nothing was searched. Its raw files are kept. What is wrong with those files, and is the rest searched without them?",
            "read the investigation file first; then leave those files out ([exceptions] exclude_files) and batch retry at the next driver start; fetch or ask for a whole copy; or exclude the deposit, and free its disk"),
        // Decision 0167: these two only logged a line, so a failed deposit was not looked at until someone asked.
        [Batch.Investigation.SearchFailed] = new("The full search failed, so nothing was delivered. Its files are kept. What went wrong, and is it searched again?",
            "read the investigation file first; then remove the cause and batch retry at the next driver start; or exclude the deposit, and free its disk"),
        [Batch.Investigation.FetchFailed] = new("The whole deposit could not be downloaded, so nothing was searched. The files that arrived are kept. What stopped it, and is it tried again?",
            "read the investigation file first; then batch retry at the next driver start; leave out a file that cannot be had ([exceptions] exclude_files) and batch retry; or exclude the deposit, and free its disk"),
        // v0.4.39 (the maintainer, 2026-11-04): the disk-floor stop is the machine's call, not the question's, and it stops the whole
        // batch. Unannounced, it left the batch idle for about 13 hours (PXD005035, 2026-11-03/04) until someone asked.
        ["fetch_paused_disk"] = new("The deposit's download needs more free disk than the machine has above its floor (min_free_gb), so the batch starts no new deposit until space is freed. This is the machine operator's call, not the question's.",
            "free disk space (the next driver start takes the deposit up again); lower the machine's min_free_gb; or set the deposit aside ([exceptions] select fewer files, or exclude it)"),
    };

    /// <summary>The decision a park needs, or null when the park only waits on a capability.</summary>
    public static Decision? For(string park) => ByPark.GetValueOrDefault(park);

    /// <summary>The parks that are announced; anything else is not.</summary>
    public static IReadOnlyCollection<string> AnnouncedParks => ByPark.Keys;

    /// <summary>
    /// Appends the row for <paramref name="park"/> unless the same deposit and park are already listed (a deposit is
    /// announced once per park, not once per pass). A failure that is investigated (decision 0167) is announced each time, since its evidence
    /// names that failure's own file. Returns the decision, or null when nothing needed announcing.
    /// </summary>
    public static Decision? Announce(string runRoot, string accession, string park, string? evidence)
    {
        if (For(park) is not { } d) return null;
        Directory.CreateDirectory(runRoot);
        string path = Path.Combine(runRoot, FileName);
        bool eachTime = park is Batch.Investigation.QcRefused or Batch.Investigation.SearchFailed or Batch.Investigation.FetchFailed;
        if (File.Exists(path) && File.ReadLines(path).Skip(1).Any(l => l.Split('\t') is { Length: > 2 } c && c[1] == accession && c[2] == park
                                                                       && (!eachTime || c.Length > 4 && c[4] == Clean(evidence))))
            return d;
        if (!File.Exists(path)) File.WriteAllText(path, Header + "\n");
        File.AppendAllText(path, string.Join('\t', DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"), accession, park,
            Clean(d.Question), Clean(evidence), Clean(d.Choices)) + "\n");
        return d;
    }

    private static string Clean(string? s) => (s ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
}
