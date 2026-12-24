using System.Text.RegularExpressions;
using PXReprise.Bundle;
using Quantification;

namespace PXReprise.Ingest.Sources;

/// <summary>MetaMorpheus <c>.psmtsv</c> to Psm, Peptidoform, Protein and PtmSite rows.</summary>
/// <remarks>
/// <para>Every PSM the search wrote is stored, decoys and above-threshold matches included. Filtering is a
/// question a caller asks (<c>q_value &lt;= 0.01 and target_decoy = 'target'</c>), not a decision the
/// repository takes for them, and keeping the whole table is what lets a bundle reconcile its own counts
/// against the producer's summary.</para>
/// <para>Ambiguity is carried rather than resolved. MetaMorpheus separates alternatives with <c>|</c> when it
/// cannot place a modification or choose between sequences; the first alternative becomes the stored
/// peptidoform and <c>ambiguity_level</c> says what it is. Ported from <c>sources/identifications.py</c>.</para>
/// </remarks>
public static class Identifications
{
    private static readonly Regex Range = new(@"\[(\d+)\s+to\s+(\d+)\]", RegexOptions.CultureInvariant);

    /// <summary>Producer ambiguity levels, best first. A site is credited with the best level that placed it.</summary>
    public static readonly IReadOnlyList<string> AmbiguityOrder = ["1", "2A", "2B", "2C", "2D", "3", "4", "5"];

    /// <summary>MetaMorpheus prefixes the accessions of its reversed decoy entries.</summary>
    public const string DecoyPrefix = "DECOY_";

    /// <summary>MetaMorpheus accepts a match on BOTH its q-value and its notch q-value, which is why a count
    /// filtered on <c>q_value</c> alone does not reproduce its own results.txt.</summary>
    public const double ProducerThreshold = 0.01;

    /// <summary>A search that cannot settle on one notch reports its candidates separated by this.</summary>
    public const string NotchSeparator = "|";

    private static string PyStr(object? value) => value is null ? "None" : PyFormat.Str(value);

    /// <summary>One producer cell exactly as written, or null when it is absent.</summary>
    internal static string? Verbatim(object? value)
    {
        if (value is null) return null;
        var text = PyFormat.Str(value).Trim();
        return text.Length == 0 ? null : text;
    }

    /// <summary>MetaMorpheus separates alternatives with <c>|</c>; take the first and keep the level column.</summary>
    internal static string First(object? value) =>
        (value is null ? "" : PyFormat.Str(value)).Split('|', 2)[0].Trim();

    private static long? Int(object? value)
    {
        if (!PyFormat.TryParseFloat(First(value), out var v) || double.IsNaN(v)) return null;
        if (double.IsInfinity(v)) throw new OverflowException("cannot convert float infinity to integer");
        return (long)Math.Truncate(v);
    }

    private static double? Float(object? value) =>
        PyFormat.TryParseFloat(First(value), out var v) && !double.IsNaN(v) ? v : null;

    /// <summary><c>D</c>, <c>C</c>, <c>T</c> (possibly <c>|</c>-joined) to the schema's TargetDecoy.</summary>
    /// <remarks>Decoy wins over contaminant, and contaminant over target: the least trustworthy label on an
    /// ambiguous match is the one a reader needs to see.</remarks>
    internal static string TargetDecoy(object? value)
    {
        var text = (value is null ? "" : PyFormat.Str(value)).ToUpperInvariant();
        if (text.Contains('D')) return "decoy";
        if (text.Contains('C')) return "contaminant";
        return "target";
    }

    private static (long? Start, long? End) ResidueRange(object? value)
    {
        var m = Range.Match(value is null ? "" : PyFormat.Str(value));
        return m.Success ? (long.Parse(m.Groups[1].Value), long.Parse(m.Groups[2].Value)) : (null, null);
    }

    /// <summary>The lower of two producer ambiguity levels, tolerating one this list does not know.</summary>
    private static string? BetterLevel(string? current, string? candidate)
    {
        if (candidate is null) return current;
        if (current is null) return candidate;
        int Rank(string name)
        {
            var i = -1;
            for (var k = 0; k < AmbiguityOrder.Count; k++) if (AmbiguityOrder[k] == name) i = k;
            return i < 0 ? AmbiguityOrder.Count : i;
        }
        return Rank(candidate) < Rank(current) ? candidate : current;
    }

    /// <summary>Every start residue in a <c>[a to b]|[c to d]</c> field.</summary>
    /// <remarks><b>Not aligned with the accession column.</b> MetaMorpheus de-duplicates the spans and repeats
    /// one per occurrence, so the list can be shorter or longer than the accessions.</remarks>
    private static List<long> ResidueStarts(object? value) =>
        Range.Matches(value is null ? "" : PyFormat.Str(value)).Select(m => long.Parse(m.Groups[1].Value)).ToList();

    /// <summary>One value per accession from a <c>|</c>-joined producer cell, or null where it cannot be aligned.</summary>
    /// <remarks><b>MetaMorpheus collapses a column to a single entry when every protein on the row shares it</b>,
    /// while <c>Accession</c> keeps them all. Counts match: zip. One entry for many accessions: broadcast, the
    /// producer collapsed it because they agree. Anything else: null for all, because a positional guess would
    /// put a real gene symbol on the wrong protein, and a wrong gene reads as a fact where a null reads as
    /// "not recorded". It cost 2,678 proteins their species once (0.13.0).</remarks>
    private static List<string?> PerAccession(object? value, int count)
    {
        var parts = (IsFalsy(value) ? "" : PyFormat.Str(value!)).Split('|').Select(p => p.Trim()).ToList();
        if (parts.Count == count) return parts.Select(p => p.Length == 0 ? null : p).ToList();
        if (parts.Count == 1) return Enumerable.Repeat(parts[0].Length == 0 ? null : parts[0], count).ToList();
        return Enumerable.Repeat<string?>(null, count).ToList();
    }

    /// <summary>Python truthiness for a cell value.</summary>
    private static bool IsFalsy(object? value) => value switch
    {
        null => true,
        string s => s.Length == 0,
        bool b => !b,
        long l => l == 0,
        double d => d == 0,
        _ => false,
    };

    private static List<string> Accessions(object? value) =>
        (value is null ? "" : PyFormat.Str(value)).Split('|').Select(a => a.Trim()).Where(a => a.Length > 0).ToList();

    /// <summary>The first of several column names a reader uses for one field; an empty column counts as absent.</summary>
    private static List<object?>? Column(IReadOnlyDictionary<string, List<object?>> columns, params string[] names)
    {
        foreach (var name in names)
            if (columns.TryGetValue(name, out var c)) return c;
        return null;
    }

    private static List<object?> Or(List<object?>? column, int n, object? fill) =>
        column is { Count: > 0 } ? column : Enumerable.Repeat(fill, n).ToList();

    private static List<object?> Get(IReadOnlyDictionary<string, List<object?>> columns, string name, int n, object? fill = null) =>
        Or(columns.TryGetValue(name, out var c) ? c : null, n, fill);

    private static int Length(IReadOnlyDictionary<string, List<object?>> columns, string name) =>
        columns.TryGetValue(name, out var c) ? c.Count : 0;

    /// <summary>Builds Psm rows from the columns mzLib read out of <c>AllPSMs.psmtsv</c>.</summary>
    /// <param name="search">Which search produced these matches, e.g. <c>gptmd</c>.</param>
    /// <returns>One row per PSM, ordered as the file was.</returns>
    public static List<Row> PsmRows(
        IReadOnlyDictionary<string, List<object?>> columns, string datasetId, ProformaCache proforma, RunNameMap runNames, string search)
    {
        var n = Length(columns, "full_sequence");
        var files = Or(Column(columns, "file_name_without_extension", "file_name"), n, "");
        var scans = Or(Column(columns, "one_based_scan_number", "ms2_scan_number"), n, null);
        var full = columns.TryGetValue("full_sequence", out var f) ? f : Enumerable.Repeat<object?>("", n).ToList();
        var charges = Or(Column(columns, "precursor_charge", "charge_state"), n, null);
        var accession = Or(Column(columns, "accession", "protein_accession"), n, "");
        var ranges = Get(columns, "start_and_end_residues_in_parent_sequence", n, "");
        var precursorMz = Get(columns, "precursor_mz", n);
        var retention = Get(columns, "retention_time", n);
        var score = Get(columns, "score", n);
        var delta = Get(columns, "delta_score", n);
        var q = Get(columns, "q_value", n);
        var qNotch = Get(columns, "q_value_notch", n);
        var notch = Get(columns, "notch", n);
        var pep = Get(columns, "pep", n);
        var pepQ = Get(columns, "pep_q_value", n);
        var massDiff = Get(columns, "mass_diff_ppm", n);
        var status = Get(columns, "decoy_contam_target", n);
        var levels = Get(columns, "ambiguity_level", n);
        var missed = Get(columns, "missed_cleavage", n);

        var seen = new Dictionary<(string, long?), long>();
        var rows = new List<Row>(n);
        // Schema 0.0.17 removed the two reserved matched-ion columns (D56); a parity ingest of Python 0.32.0's schema
        // still writes them, as NULL, as Python did (SchemaContract.RemovedColumns).
        var reservedIonColumns = SchemaContract.Columns(Tables.ByName["psms"]).Any(c => c.Name == "matched_ion_series");
        for (var i = 0; i < n; i++)
        {
            var reportedRun = IsFalsy(files[i]) ? "" : PyFormat.Str(files[i]!);
            var deposited = runNames.Resolve(reportedRun);
            var runId = string.IsNullOrEmpty(deposited) ? $"{datasetId}:{reportedRun}" : $"{datasetId}:{deposited}";
            var scan = Int(scans[i]);
            var key = (runId, scan);
            var rank = seen[key] = seen.GetValueOrDefault(key) + 1;

            var parsed = proforma.Get(First(full[i]));
            var charge = Int(charges[i]);
            var (start, end) = ResidueRange(ranges[i]);
            var usi = !string.IsNullOrEmpty(deposited) && scan is not null && charge is not null && !string.IsNullOrEmpty(parsed.Proforma)
                ? Usi.Mint(datasetId, deposited, scan.Value, parsed.Proforma, charge.Value)
                : null;
            var level = First(levels[i]);
            var row = new Row
            {
                ["psm_id"] = $"{runId}:{(scan is null ? "None" : scan.Value.ToString())}:{rank}",
                ["run_id"] = runId,
                ["scan"] = scan,
                ["usi"] = usi,
                ["peptidoform"] = parsed.Proforma,
                ["base_sequence"] = parsed.BaseSequence,
                ["precursor_charge"] = charge,
                ["precursor_mz"] = Float(precursorMz[i]),
                ["retention_time_min"] = Float(retention[i]),
                ["score"] = Float(score[i]),
                ["delta_score"] = Float(delta[i]),
                ["q_value"] = Float(q[i]),
                ["q_value_notch"] = Float(qNotch[i]),
                // Verbatim, not First(): the whole point of this column is to carry the unresolved candidates
                // that notch_ambiguous is derived from.
                ["notch"] = Verbatim(notch[i]),
                ["notch_ambiguous"] = NotchAmbiguous(notch[i]),
                ["pep"] = Float(pep[i]),
                ["pep_q_value"] = Float(pepQ[i]),
                ["mass_error_ppm"] = Float(massDiff[i]),
                ["target_decoy"] = TargetDecoy(status[i]),
                ["protein_accessions"] = Accessions(accession[i]).Cast<object?>().ToList(),
                ["ambiguity_level"] = level.Length == 0 ? null : level,
                ["localization_score"] = null,
                ["search"] = search,
                ["missed_cleavages"] = Int(missed[i]),
                ["nonspecific_termini"] = null,
                ["start_residue"] = start,
                ["end_residue"] = end,
            };
            if (reservedIonColumns)
            {
                // Never filled: mzLib's projection leaves the composite matched-ion fields out.
                row["matched_ion_series"] = null;
                row["matched_ion_count"] = null;
            }
            rows.Add(row);
        }
        return rows;
    }

    /// <summary>Where an accession came from. Decoy entries are kept, since PSM rows point at them and FDR
    /// cannot be recomputed without them, but they are not UniProt entries.</summary>
    /// <param name="otherSource">Under <see cref="IngestRules.Current"/>, the source and taxon a target accession's own
    /// database entry names when it is not UniProt (<see cref="ProteinSequences.OtherSource"/>); null otherwise.</param>
    private static string SourceDb(string accession, bool contaminant, (string Source, string? Taxon)? otherSource = null)
    {
        if (accession.ToUpperInvariant().StartsWith(DecoyPrefix, StringComparison.Ordinal)) return "decoy";
        // A target entry from another source says so (aging's Ensembl-only isoforms): "uniprot" would be
        // false there. Every entry of every database searched to date is Swiss-Prot or TrEMBL (measured 2026-10-20).
        return contaminant ? "contaminants" : otherSource?.Source ?? "uniprot";
    }

    /// <summary>The NCBITaxon term for one database entry, or null where we do not have one.</summary>
    /// <remarks>The dataset's organism is evidence about the searched proteome and nothing else: a contaminant
    /// is bovine, porcine or bacterial by design, and a reversed decoy is no organism's protein. No
    /// name-to-taxon mapping happens here (D1, G36). A target entry of another source takes the taxon its own entry
    /// names, which is all that is known of it. A UniProt entry's own taxon (<paramref name="uniprotTaxon"/>) comes before the
    /// dataset's, since a search can add a transgene of another species (PXR-R100).</remarks>
    private static string? EntryTaxon(string sourceDb, string? datasetOrganism, (string Source, string? Taxon)? otherSource, string? uniprotTaxon) =>
        sourceDb == "uniprot" ? uniprotTaxon ?? datasetOrganism : otherSource is { } other && sourceDb == other.Source ? other.Taxon : null;

    /// <summary>The version of the rule that reads a UniProt entry's taxon from the entry, declared by a bundle it changed.</summary>
    public const string EntryTaxonVersion = "1";

    /// <summary>Whether any UniProt protein is of another organism than the dataset's: the bundle then declares
    /// <see cref="EntryTaxonVersion"/>, so its id moves and no other bundle's does.</summary>
    public static bool HoldsAnotherOrganism(IEnumerable<Row> proteins, string? datasetOrganism) =>
        proteins.Any(p => Equals(p["source_db"], "uniprot") && !Equals(p["organism"], datasetOrganism));

    private static string Canonical(string acc) => acc.Contains('-') ? acc.Split('-')[0] : acc;

    /// <summary>Builds Protein rows from the accession/name/gene columns of the identification files.</summary>
    /// <remarks>
    /// <para><b>The label is per accession, and the column is not</b> (G66, 0.19.0). MetaMorpheus writes
    /// <c>Decoy/Contaminant/Target</c> once per peptide-protein match and collapses it only when every match
    /// agrees, while <c>Accession</c> is de-duplicated, so the two cells cannot be zipped. One letter holds
    /// for every accession on the row; several are decided per accession by <paramref name="contaminantOf"/>,
    /// and where that cannot say, the row rule is kept and counted in <paramref name="unresolved"/>.</para>
    /// <para><b>The row's own organism wins over the dataset's.</b> All 339 contaminants once read
    /// <c>NCBITaxon:9606</c>, bovine albumin included.</para>
    /// </remarks>
    /// <param name="otherSource">Under <see cref="IngestRules.Current"/>: a target accession's non-UniProt source and
    /// taxon, from its own database entry; null, or returning null, for UniProt's.</param>
    /// <param name="uniprotTaxon">A UniProt target accession's taxon, from its own database entry; null, or returning null, where the
    /// dataset's organism is all there is.</param>
    public static List<Row> ProteinRows(
        IEnumerable<IReadOnlyDictionary<string, List<object?>>> columnsList, string datasetId, string? organism,
        Func<string, bool?>? contaminantOf = null, Dictionary<string, long>? unresolved = null,
        Func<string, (string Source, string? Taxon)?>? otherSource = null, Func<string, string?>? uniprotTaxon = null)
    {
        var output = new Dictionary<string, Row>(StringComparer.Ordinal);
        foreach (var columns in columnsList)
        {
            var n = Length(columns, "accession");
            var accessions = columns.TryGetValue("accession", out var a) && a.Count > 0 ? a : [];
            var names = Get(columns, "name", n, "");
            var genes = Get(columns, "gene_name", n, "");
            var organisms = Get(columns, "organism_name", n, "");
            var status = Get(columns, "decoy_contam_target", n, "");
            for (var i = 0; i < n; i++)
            {
                var rowContaminant = TargetDecoy(status[i]) == "contaminant";
                var letters = (IsFalsy(status[i]) ? "" : PyFormat.Str(status[i]!)).Split('|')
                    .Select(x => x.Trim().ToUpperInvariant()).Where(x => x.Length > 0).ToHashSet();
                var mixed = letters.Count > 1 && contaminantOf is not null;
                var rowAccessions = Accessions(accessions[i]);
                var geneParts = PerAccession(genes[i], rowAccessions.Count);
                var organismParts = PerAccession(organisms[i], rowAccessions.Count);
                for (var j = 0; j < rowAccessions.Count; j++)
                {
                    var acc = rowAccessions[j];
                    if (output.ContainsKey(acc)) continue;
                    var contaminant = rowContaminant;
                    if (mixed)
                    {
                        if (acc.ToUpperInvariant().StartsWith(DecoyPrefix, StringComparison.Ordinal))
                            contaminant = false;
                        else
                        {
                            var decided = contaminantOf!(acc);
                            if (decided is null)
                            {
                                if (unresolved is not null) unresolved[acc] = unresolved.GetValueOrDefault(acc) + 1;
                            }
                            else contaminant = decided.Value;
                        }
                    }
                    // MetaMorpheus writes `primary:TUBA1B, synonym:TUBA3`; the primary name is enough.
                    var gene = geneParts[j] ?? "";
                    var primary = gene.Split(',')[0].Replace("primary:", "").Trim();
                    var organismName = (organismParts[j] ?? "").Trim();
                    var other = otherSource?.Invoke(acc);
                    var sourceDb = SourceDb(acc, contaminant, other);
                    output[acc] = new Row
                    {
                        ["protein_accession"] = acc,
                        ["canonical_accession"] = Canonical(acc),
                        ["gene"] = primary.Length == 0 ? null : primary,
                        ["organism"] = EntryTaxon(sourceDb, organism, other, uniprotTaxon?.Invoke(acc)),
                        // A reversed decoy is no organism's protein, so it carries no species name either (G44).
                        ["organism_name"] = sourceDb == "decoy" ? null : organismName.Length == 0 ? null : organismName,
                        ["length"] = null,
                        ["source_db"] = sourceDb,
                        ["uniprot_release"] = null,
                        ["is_contaminant"] = contaminant,
                    };
                }
            }
        }
        return output.Keys.Order(StringComparer.Ordinal).Select(k => output[k]).ToList();
    }

    /// <summary>Adds any accession that appears only in the protein-group table, so a group's
    /// <c>protein_accessions</c> never point at nothing.</summary>
    public static List<Row> AddGroupProteins(List<Row> proteins, IEnumerable<IReadOnlyDictionary<string, object?>> proteinGroups, string? organism,
        Func<string, (string Source, string? Taxon)?>? otherSource = null, Func<string, string?>? uniprotTaxon = null)
    {
        var known = proteins.Select(r => (string)r["protein_accession"]!).ToHashSet(StringComparer.Ordinal);
        foreach (var group in proteinGroups)
        {
            var accessions = (group.GetValueOrDefault("protein_accessions") as IEnumerable<object?> ?? []).Select(x => (string)x!).ToList();
            // Same alignment hazard as ProteinRows: a group's gene list can be shorter than its accessions.
            var geneList = group.GetValueOrDefault("genes") as IEnumerable<object?> ?? [];
            var genes = PerAccession(string.Join("|", geneList.Select(g => IsFalsy(g) ? "" : PyFormat.Str(g!))), accessions.Count);
            var contaminant = Equals(group.GetValueOrDefault("target_decoy"), "contaminant");
            for (var j = 0; j < accessions.Count; j++)
            {
                var acc = accessions[j];
                if (!known.Add(acc)) continue;
                var other = otherSource?.Invoke(acc);
                var sourceDb = SourceDb(acc, contaminant, other);
                proteins.Add(new Row
                {
                    ["protein_accession"] = acc,
                    ["canonical_accession"] = Canonical(acc),
                    ["gene"] = genes[j],
                    // The group table carries no per-accession species name: the taxon where it is safe, and a
                    // null organism_name, never a species guessed from the group's other members.
                    ["organism"] = EntryTaxon(sourceDb, organism, other, uniprotTaxon?.Invoke(acc)),
                    ["organism_name"] = null,
                    ["length"] = null,
                    ["source_db"] = sourceDb,
                    ["uniprot_release"] = null,
                    ["is_contaminant"] = contaminant,
                });
            }
        }
        proteins.Sort((x, y) => string.CompareOrdinal((string)x["protein_accession"]!, (string)y["protein_accession"]!));
        return proteins;
    }

    /// <summary>Builds Peptidoform rows from <c>AllPeptides.psmtsv</c>, the producer's peptide-level FDR output.</summary>
    /// <param name="proteinGroups">The group ids that exist in this bundle. A peptidoform is linked to a group only
    /// when its accession set IS one of them: grouping is the producer's parsimony result, and a link invented
    /// here would dangle.</param>
    /// <param name="pepQValue">Write <c>best_pep_q_value</c> (schema 0.0.17), the lowest <c>PEP_QValue</c> as written; a
    /// parity ingest of Python 0.32.0's schema has no such column.</param>
    public static List<Row> PeptidoformRows(
        IReadOnlyDictionary<string, List<object?>> columns, string datasetId, ProformaCache proforma,
        IReadOnlyDictionary<string, long> psmCounts, IReadOnlySet<string>? proteinGroups = null, bool pepQValue = false)
    {
        var n = Length(columns, "full_sequence");
        var full = columns.TryGetValue("full_sequence", out var f) ? f : [];
        var accession = Or(Column(columns, "accession", "protein_accession"), n, "");
        var qs = Get(columns, "q_value", n);
        var qNotches = Get(columns, "q_value_notch", n);
        var peps = Get(columns, "pep", n);
        var pepQs = Get(columns, "pep_q_value", n);
        var statuses = Get(columns, "decoy_contam_target", n);
        var output = new Dictionary<string, Row>(StringComparer.Ordinal);
        for (var i = 0; i < n; i++)
        {
            var engine = First(full[i]);
            var parsed = proforma.Get(engine);
            if (string.IsNullOrEmpty(parsed.Proforma)) continue;
            var pid = $"{datasetId}:{parsed.Proforma}";
            var accessions = Accessions(accession[i]);
            var q = Float(qs[i]);
            var qNotch = Float(qNotches[i]);
            var pep = Float(peps[i]);
            var pepQ = Float(pepQs[i]);
            var status = TargetDecoy(statuses[i]);
            if (!output.TryGetValue(pid, out var row))
            {
                row = output[pid] = new Row
                {
                    ["peptidoform_id"] = pid,
                    ["dataset_id"] = datasetId,
                    ["peptidoform"] = parsed.Proforma,
                    ["base_sequence"] = parsed.BaseSequence,
                    ["best_q_value"] = q,
                    ["best_q_value_notch"] = qNotch,
                    ["target_decoy"] = status,
                    ["best_pep"] = pep,
                    ["n_psms"] = psmCounts.GetValueOrDefault(parsed.Proforma),
                    ["protein_group_id"] = GroupId(datasetId, accessions, proteinGroups),
                    ["protein_accessions"] = accessions.Cast<object?>().ToList(),
                    ["is_unique"] = accessions.Count > 0 ? accessions.Count == 1 : null,
                    ["is_isoform_specific"] = null,
                    ["engine_full_sequences"] = new List<object?> { engine },
                };
                if (pepQValue) row["best_pep_q_value"] = pepQ;
                continue;
            }
            // Kept as a set, not a pick: two engine names that resolve to one UNIMOD accession make one
            // peptidoform id from two producer strings, and that must stay visible.
            var engines = (List<object?>)row["engine_full_sequences"]!;
            if (!engines.Contains(engine))
                row["engine_full_sequences"] = engines.Append(engine).Cast<string>().Order(StringComparer.Ordinal).Cast<object?>().ToList();
            if (q is not null && (row["best_q_value"] is null || q < (double)row["best_q_value"]!)) row["best_q_value"] = q;
            if (qNotch is not null && (row["best_q_value_notch"] is null || qNotch < (double)row["best_q_value_notch"]!)) row["best_q_value_notch"] = qNotch;
            if (pep is not null && (row["best_pep"] is null || pep < (double)row["best_pep"]!)) row["best_pep"] = pep;
            if (pepQValue && pepQ is not null && (row["best_pep_q_value"] is null || pepQ < (double)row["best_pep_q_value"]!))
                row["best_pep_q_value"] = pepQ;
            if (Equals(row["target_decoy"], "decoy") || status == "target")
                row["target_decoy"] = status == "target" ? status : row["target_decoy"];
        }
        return output.Keys.Order(StringComparer.Ordinal).Select(k => output[k]).ToList();
    }

    /// <summary>Derives PtmSite rows from accepted, non-decoy PSMs that place a modification.</summary>
    /// <remarks>
    /// <para>A site is emitted when the match is not a decoy and is at or below <paramref name="qThreshold"/>, and
    /// the peptide's position in the protein is known from the searched database's sequence, never by pairing
    /// the producer's spans with its accessions (<see cref="Placements"/>).</para>
    /// <para>No UNIMOD requirement (the key ends in the engine's own name), no ambiguity-level filter
    /// (<c>best_ambiguity_level</c> keeps it answerable), no target-only filter (contaminant sites are real
    /// measurements and kept), and no terminal-placement skip (2,091 terminal sites at q &lt;= 0.01 on the corpus,
    /// aging 028; 958 of the 1,220 protein N-termini sit at position 2 after initiator-Met excision).</para>
    /// </remarks>
    /// <param name="unplaced">Filled with <c>{reason: count}</c> of (PSM, accession) pairs that could not be placed.</param>
    /// <param name="rule">The search's own 1% rule (<c>datasets.confidence_rule</c>): a PSM places sites when it passes it
    /// (<see cref="PassesRule(string?, double?, double?, double?, double)"/>), as the search accepted it (PXR-R86, schema
    /// 0.0.18). Null keeps the plain q-value at or below <paramref name="qThreshold"/>, which every bundle before 0.0.18 used
    /// and a PEP search's accepted PSMs can fail.</param>
    public static List<Row> PtmSiteRows(
        IReadOnlyDictionary<string, List<object?>> columns, string datasetId, ProformaCache proforma,
        ProteinSequences? sequences = null, OrderedDictionary<string, long>? unplaced = null, double qThreshold = 0.01,
        string? rule = null)
    {
        var n = Length(columns, "full_sequence");
        var full = columns.TryGetValue("full_sequence", out var f) ? f : [];
        var accession = Or(Column(columns, "accession", "protein_accession"), n, "");
        var ranges = Get(columns, "start_and_end_residues_in_parent_sequence", n, "");
        var levels = Get(columns, "ambiguity_level", n, "");
        var qs = Get(columns, "q_value", n);
        var notches = Get(columns, "q_value_notch", n);
        var pepQs = Get(columns, "pep_q_value", n);
        var status = Get(columns, "decoy_contam_target", n, "");
        // The residue before the peptide, which is how the producer says an initiator methionine was excised;
        // read only for a single-accession PSM with no sequence, otherwise the sequence itself says.
        var prevResidues = Or(Column(columns, "previous_residue", "previous_amino_acid"), n, "");
        sequences ??= new ProteinSequences();

        var sites = new Dictionary<string, Row>(StringComparer.Ordinal);
        for (var i = 0; i < n; i++)
        {
            var q = Float(qs[i]);
            if (rule is null ? q is null || q > qThreshold : !PassesRule(rule, q, Float(notches[i]), Float(pepQs[i])))
                continue;
            var state = TargetDecoy(status[i]);
            if (state == "decoy") continue;
            var levelText = (IsFalsy(levels[i]) ? "" : PyFormat.Str(levels[i]!)).Trim();
            var level = levelText.Length == 0 ? null : levelText;
            var parsed = proforma.Get(First(full[i]));
            if (parsed.Mods.Count == 0) continue;
            var placements = Placements(parsed.BaseSequence, Accessions(accession[i]), ranges[i], prevResidues[i], sequences, unplaced);
            foreach (var mod in parsed.Mods)
            {
                var name = SiteKeyName(mod, PyStr(full[i]), proforma.Rules);
                var nTerminal = mod.Position == Proforma.NTerminus;
                var cTerminal = mod.Position == Proforma.CTerminus;
                // A terminus is a POSITION; the thing modified there is still a residue, so a terminal mod is keyed
                // on the residue it sits on, never on a sentinel or on length + 1.
                string? residue;
                long offset;
                var bases = parsed.BaseSequence ?? "";
                if (nTerminal) (residue, offset) = (bases.Length > 0 ? bases[..1] : null, 1);
                else if (cTerminal) (residue, offset) = (bases.Length > 0 ? bases[^1..] : null, bases.Length);
                else (residue, offset) = (mod.Residue, mod.Position);
                foreach (var (acc, start, previous, length) in placements)
                {
                    var position = start + offset - 1;
                    string siteType;
                    if (cTerminal)
                    {
                        if (length is null)
                        {
                            // Protein or peptide C-terminus is a question only the sequence answers.
                            if (unplaced is not null) unplaced["c_term_no_sequence"] = unplaced.GetValueOrDefault("c_term_no_sequence") + 1;
                            continue;
                        }
                        siteType = position == length ? "protein_c_term" : "peptide_c_term";
                    }
                    else siteType = SiteType(nTerminal, start, previous);
                    var suffix = siteType == "residue" ? "" : $"@{siteType}";
                    var key = $"{datasetId}:{acc}:{residue ?? "None"}{position}:{name}{suffix}";
                    if (!sites.TryGetValue(key, out var row))
                    {
                        sites[key] = new Row
                        {
                            ["ptm_site_id"] = key,
                            ["dataset_id"] = datasetId,
                            ["protein_accession"] = acc,
                            ["position"] = position,
                            ["residue"] = residue,
                            ["site_type"] = siteType,
                            ["modification"] = mod.Unimod,
                            ["modification_name"] = name,
                            ["target_decoy"] = state,
                            ["best_ambiguity_level"] = level,
                            ["localization_score"] = null,
                            ["n_psms"] = 1L,
                            ["best_q_value"] = q,
                        };
                    }
                    else
                    {
                        row["n_psms"] = (long)row["n_psms"]! + 1;
                        if (q < (double)row["best_q_value"]!) row["best_q_value"] = q;
                        // A site seen by both a target and a contaminant PSM is a target site: the contaminant
                        // database also contains real proteins.
                        if (state == "target") row["target_decoy"] = "target";
                        row["best_ambiguity_level"] = BetterLevel((string?)row["best_ambiguity_level"], level);
                    }
                }
            }
        }
        return sites.Keys.Order(StringComparer.Ordinal).Select(k => sites[k]).ToList();
    }

    /// <summary>Checks every site against the searched sequence: is its residue really at its position?</summary>
    /// <remarks>The check aging ran from outside to find DATAREPO-32, run inside every ingest, because the one path
    /// that still trusts the producer's spans is exactly where a wrong position could come back.</remarks>
    public static OrderedDictionary<string, long> VerifySiteResidues(IEnumerable<IReadOnlyDictionary<string, object?>> sites, ProteinSequences sequences)
    {
        var counts = new OrderedDictionary<string, long> { ["residue_matches"] = 0, ["wrong_residue"] = 0, ["beyond_length"] = 0, ["no_sequence"] = 0 };
        foreach (var site in sites)
        {
            var candidates = sequences.Get((string)site["protein_accession"]!);
            var position = (long)site["position"]!;
            var residue = site["residue"] as string;
            if (candidates.Count == 0) counts["no_sequence"]++;
            else if (candidates.All(s => position < 1 || position > s.Length)) counts["beyond_length"]++;
            else if (residue is null || candidates.Any(s => 1 <= position && position <= s.Length && s[(int)position - 1].ToString() == residue))
                counts["residue_matches"]++;
            else counts["wrong_residue"]++;
        }
        return counts;
    }

    /// <summary>The site's 15-residue window: the residue at <paramref name="position"/> and 7 on
    /// each side, <c>_</c> past either end, from <paramref name="sequence"/>; null when the position is outside it.</summary>
    public static string? SequenceWindow(string sequence, long position)
    {
        if (position < 1 || position > sequence.Length) return null;
        var window = new char[15];
        for (int i = 0; i < 15; i++)
        {
            var at = position - 8 + i;  // 0-based index into the sequence
            window[i] = at >= 0 && at < sequence.Length ? sequence[(int)at] : '_';
        }
        return new string(window);
    }

    /// <summary>Writes each site's <c>sequence_window</c> (schema 0.0.16) from the accession's one searched
    /// sequence; NULL when the databases give it none, or several (G101 left an ambiguous accession with none).</summary>
    /// <remarks>A protein N-terminal site takes the window of residue 1 (ptmQtl S5, D35), whichever residue it is keyed
    /// on: residue 2 when the initiator Met was removed, as for 377 of PXD022196's 494. MetaMorpheus pools the Met-kept
    /// and Met-removed forms in one cell (<c>pos0</c>), and pooling keys the site with no position
    /// (<c>@protein_n_term</c>), so a window centred on the keyed residue would keep one protein's N-terminus apart
    /// between two searches that keyed it on different residues. Our ptmQtl 040 assumed every such site was keyed on
    /// residue 1.</remarks>
    public static void AddSequenceWindows(IEnumerable<Row> sites, ProteinSequences sequences)
    {
        foreach (var site in sites)
        {
            var candidates = sequences.Get((string)site["protein_accession"]!);
            var position = site.GetValueOrDefault("site_type") as string == "protein_n_term" ? 1L : (long)site["position"]!;
            site["sequence_window"] = candidates.Count == 1 ? SequenceWindow(candidates[0], position) : null;
        }
    }

    /// <summary><c>(accession, 1-based peptide start, residue before it, protein length)</c> for every place a PSM's
    /// peptide sits; the length is null when no sequence was available.</summary>
    /// <remarks><b>The spans cell is never paired with the accession cell.</b> MetaMorpheus de-duplicates it and lists a
    /// repeated peptide once per occurrence, so an index pairing is wrong in both directions, including when the
    /// counts agree. Positions come from the searched database instead; without a sequence the spans are used
    /// only for a single-accession PSM, and anything else is counted in <paramref name="unplaced"/>.</remarks>
    private static List<(string Acc, long Start, string Previous, long? Length)> Placements(
        string? baseSequence, List<string> accessions, object? ranges, object? previousCell,
        ProteinSequences sequences, OrderedDictionary<string, long>? unplaced)
    {
        var output = new List<(string, long, string, long?)>();
        var missed = new OrderedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var acc in accessions)
        {
            var candidates = sequences.Get(acc);
            if (candidates.Count == 0)
            {
                // Several sequences, and which one the search held is not known (G101): no site, counted apart.
                missed[acc] = sequences.Ambiguous.Contains(acc) ? "ambiguous_sequence" : "no_sequence";
                continue;
            }
            var found = false;
            foreach (var sequence in candidates)
            {
                foreach (var start in ProteinDb.Occurrences(baseSequence ?? "", sequence))
                {
                    var previous = start >= 2 ? sequence[(int)start - 2].ToString() : "";
                    var placement = (acc, (long)start, previous, (long?)sequence.Length);
                    if (!output.Contains(placement)) output.Add(placement);
                    found = true;
                }
            }
            if (!found) missed[acc] = "peptide_not_in_sequence";
        }
        if (missed.Count == 0) return output;
        if (accessions.Count == 1)
        {
            var starts = ResidueStarts(ranges);
            var previous = starts.Count > 0 ? PerAccession(previousCell, starts.Count) : [];
            return starts.Select((s, k) => (accessions[0], s, previous[k] ?? "", (long?)null)).ToList();
        }
        if (unplaced is not null)
            foreach (var reason in missed.Values)
                unplaced[reason] = unplaced.GetValueOrDefault(reason) + 1;
        return output;
    }

    /// <summary>Which SiteType an N-terminal placement is. The initiator-methionine case is why this is not
    /// <c>start == 1</c>: co-translational N-terminal acetylation follows Met excision, so the modified residue is
    /// residue 2 and the previous residue is the excised <c>M</c>.</summary>
    private static string SiteType(bool terminal, long start, string previousResidue)
    {
        if (!terminal) return "residue";
        if (start == 1) return "protein_n_term";
        if (start == 2 && previousResidue.Trim().ToUpperInvariant() == "M") return "protein_n_term";
        return "peptide_n_term";
    }

    /// <summary>The modification name, refused when its token did not parse.</summary>
    /// <remarks>MetaMorpheus writes <c>[Category:Name on X]</c>. A token that does not match keeps its whole text as
    /// the name, category included, so it is not a modification name and cannot key a site. Python 0.32.0 took any
    /// <c>:</c> as that sign, but Unimod's names for isotope labels hold one (<c>NEM:2H(5)</c>, <c>Label:13C(6)</c>),
    /// so 1.3.2 refused PXD011740 and PXD010091 over a token that had parsed. The name is the key's
    /// last part, so a <c>:</c> in it is still unambiguous to a reader that splits at most three times. Only inputs
    /// 1.3.2 refused change, so no bundle id moves (D47). <see cref="IngestRules.Python0320"/> keeps the old rule.</remarks>
    /// <exception cref="IngestException">The token did not parse and the name holds <c>:</c>, or the name holds
    /// <c>:</c> under <see cref="IngestRules.Python0320"/>.</exception>
    private static string SiteKeyName(ModPlacement mod, string fullSequence, IngestRules rules)
    {
        var name = mod.Name;
        if (!name.Contains(':')) return name;
        if (rules == IngestRules.Python0320)
            throw new IngestException(
                $"modification name {PyRepr(name)} (from full sequence {PyRepr(fullSequence)}) contains ':', "
                + "which is the ptm_site_id separator. The mod token did not parse, so the name is not "
                + "trustworthy as a site key; fix the token's parsing rather than storing this row.");
        // A matched token always has a category (`[^:]+`), so an empty one means the token did not parse.
        if (mod.Category.Length == 0)
            throw new IngestException(
                $"modification token {PyRepr(name)} (from full sequence {PyRepr(fullSequence)}) is not "
                + "`Category:Name on X`, so it is not a modification name and cannot key a site; fix the token's "
                + "parsing rather than storing this row.");
        return name;
    }

    private static string PyRepr(string s) =>
        s.Contains('\'') && !s.Contains('"') ? "\"" + s.Replace("\\", "\\\\") + "\"" : "'" + s.Replace("\\", "\\\\").Replace("'", "\\'") + "'";

    /// <summary>The protein group this peptide's accession set names, if the producer built that group.</summary>
    private static string? GroupId(string datasetId, List<string> accessions, IReadOnlySet<string>? groups)
    {
        if (accessions.Count == 0) return null;
        var candidate = $"{datasetId}:{string.Join(";", accessions.Order(StringComparer.Ordinal))}";
        if (groups is null) return candidate;
        return groups.Contains(candidate) ? candidate : null;
    }

    /// <summary>What mzLib's whole-search PEP test makes of a search's target PSMs (<see cref="ChooseConfidence"/>).</summary>
    /// <param name="Tier">mzLib's tier for the whole search.</param>
    /// <param name="TargetPsms">How many target PSMs it was decided from.</param>
    /// <param name="PepQValueInRange">Whether any target PSM's PEP q-value is in [0, 1].</param>
    /// <param name="NotchQValueInRange">Whether any target PSM's notch q-value is in [0, 1].</param>
    /// <param name="SolePep">The one PEP every target PSM carries, when they carry one value only (PEP not trained);
    /// otherwise null.</param>
    public sealed record ConfidenceChoice(QuantifiedPsmTier Tier, long TargetPsms, bool PepQValueInRange, bool NotchQValueInRange, double? SolePep);

    /// <summary>mzLib's <see cref="QuantifiedPsmRule.ChooseTier"/> over a search's target PSMs. It no longer chooses the
    /// 1% rule (D78 replaced D55: the rule is the search's own filter, <see cref="RuleOf"/>). It is kept for one question
    /// the filter cannot answer: under the PEP q-value filter, whether the search's PEP training failed as a whole
    /// (<see cref="PepIsUsable"/>).</summary>
    /// <remarks>
    /// <para>Target PSMs only, PEPs included, as ptmQtl's S7 reads them for the same question (<c>PtmQtlBundle.Filter</c>,
    /// ptmQtl D82). mzLib's own comment asks for every match's PEP, decoys included; on every served deposit the two give
    /// the same tier. The values are reduced to what the rule reads before it is called: whether any PEP q-value or notch
    /// q-value is a probability, and up to two distinct finite PEPs. A row's own PEP q-value never decides: PXD058775
    /// trained no PEP and still wrote 229 target rows at or below 1% in <c>PEP_QValue</c>.</para>
    /// </remarks>
    public static ConfidenceChoice ChooseConfidence(IEnumerable<IReadOnlyDictionary<string, object?>> psmRows)
    {
        long targets = 0;
        bool pepQ = false, notch = false;
        var peps = new List<double>(2);
        foreach (var row in psmRows)
        {
            if (!Equals(row.GetValueOrDefault("target_decoy"), "target")) continue;
            targets++;
            pepQ |= row.GetValueOrDefault("pep_q_value") is double p && p >= 0 && p <= 1;
            notch |= row.GetValueOrDefault("q_value_notch") is double q && q >= 0 && q <= 1;
            if (peps.Count < 2 && row.GetValueOrDefault("pep") is double pep && double.IsFinite(pep) && !peps.Contains(pep))
                peps.Add(pep);
        }
        var tier = QuantifiedPsmRule.ChooseTier(pepQ ? [0.0] : [], notch ? [0.0] : [], peps);
        return new ConfidenceChoice(tier, targets, pepQ, notch, peps.Count == 1 ? peps[0] : null);
    }

    /// <summary>Whether a search's PEP training failed as a whole, by mzLib's test (<see cref="QuantifiedPsmRule.PepIsUsable"/>
    /// through <see cref="ChooseConfidence"/>): false when no target PSM has a PEP q-value in [0, 1], or every one
    /// carries the same PEP.</summary>
    public static bool PepIsUsable(IEnumerable<IReadOnlyDictionary<string, object?>> psmRows) =>
        ChooseConfidence(psmRows).Tier == QuantifiedPsmTier.PepQValue;

    // --- the search's own 1% rule (D78, PXR-R81) --------------------------------------------------------------------

    /// <summary><c>ConfidenceRule</c> values (<c>datasets.confidence_rule</c>, <c>peptidoform_ions.selected_by</c>). Each
    /// names one row test (<see cref="PassesRule"/>), at or below the threshold as the search cuts.</summary>
    public const string RuleQValueAndNotch = "q_value_and_notch", RuleQValue = "q_value", RuleQValueNotch = "q_value_notch",
        RulePepQValue = "pep_q_value", RulePepQValueOrNotch = "pep_q_value_or_notch";

    /// <summary>Every <c>ConfidenceRule</c> value, in the schema's order.</summary>
    public static readonly IReadOnlyList<string> RuleValues = [RuleQValueAndNotch, RuleQValueNotch, RuleQValue, RulePepQValue, RulePepQValueOrNotch];

    /// <summary>
    /// A search's 1% rule: the identification filter its results.txt names (<see cref="FilterOf(string?, string?, bool?)"/>),
    /// read as MetaMorpheus applies it (D78, the user 2026-11-22: "just setting the one notch filter in the search should
    /// accomplish everything ideally"). It replaces D55's choice by mzLib's <c>ChooseTier</c>.
    /// </summary>
    /// <param name="training">Under the PEP q-value filter, for how many target matches at the level the rule serves PEP
    /// was trained (<see cref="PepTrainingOf"/>). MetaMorpheus judges a trained match by its PEP q-value and the others by
    /// their notch, so the training decides the row test. Ignored under the other filters.</param>
    public static string RuleOf(ProducerFilter filter, PepTraining training = PepTraining.Every) => filter switch
    {
        ProducerFilter.QValue => RuleQValue,
        ProducerFilter.QValueNotch => RuleQValueNotch,
        ProducerFilter.PepQValue => training switch
        {
            PepTraining.Every => RulePepQValue,
            PepTraining.None => RuleQValueNotch,
            _ => RulePepQValueOrNotch,
        },
        _ => RuleQValueAndNotch,
    };

    /// <summary>Whether a row passes <paramref name="rule"/>: the search's own test, at or below
    /// <paramref name="threshold"/> as MetaMorpheus cuts. It is <see cref="ProducerCounts"/>' per-row test, without the notch
    /// clauses: those are PSM rules (<see cref="PsmPassesSql"/> adds the one the stored columns allow). A rule this does not
    /// name passes nothing.</summary>
    /// <param name="q">The row's q-value (<c>q_value</c>, or a peptidoform's <c>best_q_value</c>).</param>
    /// <param name="notch">Its notch q-value, or null where there is none.</param>
    /// <param name="pepQ">Its PEP q-value, or null.</param>
    public static bool PassesRule(string? rule, double? q, double? notch, double? pepQ, double threshold = ProducerThreshold) => rule switch
    {
        RuleQValueAndNotch => q is { } v && v <= threshold && (notch is null || notch <= threshold),
        RuleQValue => q is { } v && v <= threshold,
        RuleQValueNotch => (notch ?? q) is { } v && v <= threshold,
        RulePepQValue => pepQ is { } v && v >= 0 && v <= threshold,
        RulePepQValueOrNotch => (pepQ is { } p && p is >= 0 and <= 1 ? p : notch ?? q) is { } v && v <= threshold,
        _ => false,
    };

    /// <summary><see cref="PassesRule"/> over a peptidoform row (<c>best_q_value</c>, <c>best_q_value_notch</c>,
    /// <c>best_pep_q_value</c>).</summary>
    public static bool PassesRule(string? rule, IReadOnlyDictionary<string, object?> peptidoform) =>
        PassesRule(rule, peptidoform.GetValueOrDefault("best_q_value") as double?,
            peptidoform.GetValueOrDefault("best_q_value_notch") as double?, peptidoform.GetValueOrDefault("best_pep_q_value") as double?);

    /// <summary><see cref="PassesRule"/> as SQL: <c>coalesce(&lt;test&gt;, false)</c>, so a NULL value fails. The caller
    /// adds the target test.</summary>
    /// <param name="columnPrefix">Prefixed to <c>q_value</c>, <c>q_value_notch</c> and <c>pep_q_value</c>: <c>""</c> over
    /// <c>psms</c>, <c>"best_"</c> over <c>peptidoforms</c>, with any table alias (<c>"p.best_"</c>).</param>
    /// <param name="threshold">The threshold as SQL text: a number, or a placeholder the caller replaces (<c>{t}</c>).</param>
    public static string PassesRuleSql(string rule, string columnPrefix = "", string? threshold = null)
    {
        var t = threshold ?? ProducerThreshold.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        string q = columnPrefix + "q_value", notch = columnPrefix + "q_value_notch", pep = columnPrefix + "pep_q_value";
        var test = rule switch
        {
            RuleQValueAndNotch => $"({q} <= {t} AND ({notch} IS NULL OR {notch} <= {t}))",
            RuleQValue => $"{q} <= {t}",
            RuleQValueNotch => $"coalesce({notch}, {q}) <= {t}",
            RulePepQValue => $"({pep} >= 0 AND {pep} <= {t})",
            RulePepQValueOrNotch => $"(CASE WHEN {pep} BETWEEN 0 AND 1 THEN {pep} ELSE coalesce({notch}, {q}) END) <= {t}",
            _ => "false",
        };
        return $"coalesce({test}, false)";
    }

    /// <summary>How many PSMs support each peptidoform, for <c>Peptidoform.n_psms</c>.</summary>
    public static Dictionary<string, long> PsmCountsByPeptidoform(IEnumerable<IReadOnlyDictionary<string, object?>> rows)
    {
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var row in rows)
            if (row.GetValueOrDefault("peptidoform") is string key && key.Length > 0)
                counts[key] = counts.GetValueOrDefault(key) + 1;
        return counts;
    }

    /// <summary>Did the notch fail to resolve to a single value? Null when the producer reported no notch at all,
    /// which is not the same as a notch that resolved.</summary>
    public static bool? NotchAmbiguous(object? raw)
    {
        if (raw is null) return null;
        var text = PyFormat.Str(raw).Trim();
        return text.Length == 0 ? null : text.Contains(NotchSeparator);
    }

    /// <summary>Does a psmtsv cell hold several values, joined with <c>|</c> as MetaMorpheus joins a match's candidates'?</summary>
    private static bool SeveralValues(object? raw) => NotchAmbiguous(raw) == true;

    /// <summary>
    /// Counts target matches the way the producing search engine counts them, under its identification filter: target,
    /// and the filter's value <c>&lt;= threshold</c>. Under <see cref="ProducerFilter.QValueAndNotch"/> (every MetaMorpheus
    /// up to 1.1.14) that is <c>q_value</c> and <c>q_value_notch</c> both, and, for PSMs only, a notch that resolved.
    /// </summary>
    /// <remarks>
    /// <para><b>The notch clauses are PSM rules, and differ by filter.</b> None is ever carried to peptidoforms: on PXD032202
    /// the producer's peptide count agrees with the un-clause number exactly, and so does every 1.1.15 trial arm's.
    /// <list type="bullet">
    /// <item>Under <see cref="ProducerFilter.QValueAndNotch"/>, a notch-ambiguous match is left out. On eight served 1.1.11
    /// and 1.1.12 searches (2026-11-21) that reproduces results.txt's PSM count exactly, with 1 to 124 such matches
    /// each.</item>
    /// <item>Where 1.1.15 judges a match by its notch (<see cref="ProducerFilter.QValueNotch"/>, and the PEP q-value where
    /// PEP was not trained), only a match whose own candidates sat at different notches with different full sequences is
    /// left out: MetaMorpheus sets each candidate's notch q-value but leaves the match's at its default, 2
    /// (<c>FdrAnalysisEngine.QValueInverted</c>; <c>SpectralMatch.ResolveAllAmbiguities</c> resolves it only when every
    /// candidate's notch q-value is the same), while the psmtsv prints the best candidate's. The psmtsv shows it as a
    /// <c>Notch</c> and a <c>Mass Diff (Da)</c> that both hold several values. A match that became notch-ambiguous only at
    /// parsimony keeps its notch q-value and counts. On the three 1.1.15 notch arms (PXD031782, PXD019690, PXD007683;
    /// PXReprise's trial, review of smith #42) this gives 64,457, 34,044 and 104,274 exactly. No clause gave PXD031782 8
    /// over, and the notch alone 2 short.</item>
    /// <item>Under the pooled q-value, and the PEP q-value where PEP was trained, no clause: 1.1.15 counts every
    /// notch-ambiguous match (<c>TargetPsmsAboveThreshold</c> over a list filtered with <c>includeAmbiguous: true</c>).
    /// On PXD058082's filter trial (2026-11-18, #2982's builds) the filter's own column reproduces results.txt exactly:
    /// 42,392 (notch) and 52,778 (PEP q-value). PXD031782's trained PEP arm (84,532) includes the matches the notch arm
    /// leaves out.</item>
    /// </list></para>
    /// <para><b>Under the PEP q-value, whether PEP was trained is the search's, never the row's</b> (<paramref name="pepTraining"/>).
    /// MetaMorpheus judges a match by its PEP q-value where PEP was trained for it and by its notch where it was not
    /// (<c>FilteredPsms.Value</c>), and the psmtsv does not say which. A trained match can still read PEP q-value 2 and fail:
    /// on the trial's PEP arm one such peptide passes on its notch, and the per-row reading counted it (6,773, against
    /// results.txt's 6,772).</para>
    /// </remarks>
    /// <param name="pepTraining">Under <see cref="ProducerFilter.PepQValue"/>, whether PEP was trained for the target
    /// matches at this level (<see cref="PepTrainingOf"/>). Ignored under the other filters.</param>
    public static long ProducerCounts(
        IReadOnlyDictionary<string, List<object?>> columns, double threshold = ProducerThreshold, bool requireResolvedNotch = true,
        ProducerFilter filter = ProducerFilter.QValueAndNotch, PepTraining pepTraining = PepTraining.Every)
    {
        var n = Length(columns, "q_value");
        var qs = columns.TryGetValue("q_value", out var c) ? c : [];
        var notches = Get(columns, "q_value_notch", n);
        var peps = Get(columns, "pep_q_value", n);
        var rawNotches = Get(columns, "notch", n);
        var massDiffs = Get(columns, "mass_diff_da", n);
        var status = Get(columns, "decoy_contam_target", n, "");
        long total = 0;
        for (var i = 0; i < n; i++)
        {
            if ((IsFalsy(status[i]) ? "" : PyFormat.Str(status[i]!)).Trim() != "T") continue;
            var q = Float(qs[i]);
            var notch = Float(notches[i]);
            // Whether 1.1.15 judges this match by its notch q-value: the notch filter, and the PEP q-value where PEP was
            // not trained for it (for some: a PEP q-value outside [0, 1], as below).
            bool judgedByNotch = filter switch
            {
                ProducerFilter.QValueNotch => true,
                ProducerFilter.PepQValue => pepTraining switch
                {
                    PepTraining.Every => false,
                    PepTraining.None => true,
                    _ => !(Float(peps[i]) is >= 0 and <= 1),
                },
                _ => false,
            };
            bool passes = filter switch
            {
                ProducerFilter.QValue => q is not null && q <= threshold,
                ProducerFilter.QValueNotch => (notch ?? q) is { } v && v <= threshold,
                ProducerFilter.PepQValue => pepTraining switch
                {
                    // Trained for every match: its PEP q-value alone, so a 2 ("not computed") fails. A negative value is
                    // none MetaMorpheus writes, and is no value.
                    PepTraining.Every => Float(peps[i]) is { } pq && pq >= 0 && pq <= threshold,
                    // Trained for none: MetaMorpheus judges every match by its notch.
                    PepTraining.None => (notch ?? q) is { } v && v <= threshold,
                    // Trained for some, and the psmtsv does not say which: a PEP q-value in [0, 1] is taken as trained,
                    // anything else is judged by the notch. Approximate; the reconciliation's note says so.
                    _ => (Float(peps[i]) is { } pq && pq is >= 0 and <= 1 ? pq : notch ?? q) is { } v && v <= threshold,
                },
                _ => q is not null && q <= threshold && (notch is null || notch <= threshold),
            };
            if (!passes) continue;
            if (requireResolvedNotch && filter == ProducerFilter.QValueAndNotch && NotchAmbiguous(rawNotches[i]) == true) continue;
            if (requireResolvedNotch && judgedByNotch && SeveralValues(rawNotches[i]) && SeveralValues(massDiffs[i])) continue;
            total++;
        }
        return total;
    }

    /// <summary>
    /// <see cref="ProducerCounts"/>'s PSM test as SQL over a bundle's <c>psms</c> row: whether the search's own
    /// identification filter keeps the match, with the filter's value <c>&lt;= threshold</c>. The caller says which rows
    /// are targets. A NULL value fails.
    /// </summary>
    /// <remarks>
    /// <para>Under <see cref="ProducerFilter.QValueAndNotch"/> it is <c>psms_1pct</c>'s predicate, the notch-ambiguous
    /// clause included (the bundle's <c>notch_ambiguous</c> is <see cref="NotchAmbiguous"/> of the psmtsv's notch).</para>
    /// <para>1.1.15's clause for a match judged by its notch (a <c>Notch</c> and a <c>Mass Diff (Da)</c> that both hold
    /// several values) is not applied: <c>psms</c> stores no mass difference. It concerns a match whose candidates have
    /// different full sequences, which a match at ambiguity level 1 does not have.</para>
    /// <para>It is the bundle's 1% rule (D78, <see cref="RuleOf"/> and <see cref="PassesRuleSql"/>) with the PSM clause
    /// added, so ptmQtl's S7, <c>peptidoforms_1pct</c> and <c>peptidoform_ions</c> rest on one predicate.</para>
    /// </remarks>
    /// <param name="pepTraining">Under <see cref="ProducerFilter.PepQValue"/>, whether PEP was trained for the search's
    /// target PSMs (<see cref="PepTrainingOf"/>). Ignored under the other filters.</param>
    public static string PsmPassesSql(ProducerFilter filter, PepTraining pepTraining = PepTraining.Every, double threshold = ProducerThreshold)
    {
        var passes = PassesRuleSql(RuleOf(filter, pepTraining), "", threshold.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
        return filter == ProducerFilter.QValueAndNotch ? $"coalesce({passes} AND coalesce(notch_ambiguous, false) = false, false)" : passes;
    }

    /// <summary>
    /// The filter a search's counts follow, from the filter its results.txt count lines name (<paramref name="named"/>)
    /// and the MetaMorpheus release that wrote them. "q-value" is the q-value AND notch rule up to 1.1.14, and the pooled
    /// q-value alone from 1.1.15 (#2989), so a commit pin, which names no release, keeps the older rule. No named filter
    /// (a search before the count lines named one, or no results.txt) is the older rule too.
    /// </summary>
    public static ProducerFilter FilterOf(string? named, string? metamorpheusRelease) => FilterOf(named, metamorpheusRelease, null);

    /// <summary>As <see cref="FilterOf(string?, string?)"/>, with the FDR engine line's wording
    /// (<see cref="ResultsTxtFilter.FdrEngineLineNamesFilter"/>) deciding what a bare "q-value" means wherever results.txt has
    /// that line. The wording does not depend on how the release was written: "v1.1.15", "1.1.15-rc" or a commit pin after
    /// #2989 fail <see cref="Version.TryParse(string?, out Version?)"/>, and would read as the older rule.</summary>
    public static ProducerFilter FilterOf(string? named, string? metamorpheusRelease, bool? fdrEngineLineNamesFilter) => named switch
    {
        "pep q-value" => ProducerFilter.PepQValue,
        "q-value notch" => ProducerFilter.QValueNotch,
        "q-value" when fdrEngineLineNamesFilter ?? (Version.TryParse(metamorpheusRelease, out var v) && v >= new Version(1, 1, 15))
            => ProducerFilter.QValue,
        _ => ProducerFilter.QValueAndNotch,
    };

    /// <summary>Whether PEP was trained for a search's target matches at one level, under the PEP q-value filter.</summary>
    /// <param name="sentenceAbove">results.txt has MetaMorpheus's "PEP filtering was requested, but ..." sentence above
    /// this level's dataset-wide count (<see cref="ResultsTxtFilter.PepNotTrained"/>): some or all of its matches were
    /// judged by the notch.</param>
    /// <param name="pepUsable">mzLib's whole-search test (<see cref="QuantifiedPsmRule.PepIsUsable"/>, as
    /// <see cref="ChooseConfidence"/> applies it) passes: some PEP q-value is in [0, 1] and the PEPs are not all one value.
    /// It fails on a search too small to train (every PEP q-value 2) and on one whose training failed (every PEP 0).</param>
    public static PepTraining PepTrainingOf(bool sentenceAbove, bool pepUsable) =>
        !sentenceAbove ? PepTraining.Every : pepUsable ? PepTraining.Some : PepTraining.None;
}

/// <summary>The identification filter a search's own counts follow (MetaMorpheus's <c>IdentificationFilter</c>).</summary>
public enum ProducerFilter
{
    /// <summary><c>q_value</c> and <c>q_value_notch</c> both: every MetaMorpheus up to 1.1.14.</summary>
    QValueAndNotch,
    /// <summary><c>q_value_notch</c> alone (1.1.15's "q-value notch").</summary>
    QValueNotch,
    /// <summary><c>q_value</c> alone (1.1.15's "q-value", the pooled q-value).</summary>
    QValue,
    /// <summary><c>pep_q_value</c> where PEP was trained, else <c>q_value_notch</c> (1.1.15's "pep q-value").</summary>
    PepQValue,
}

/// <summary>Under the PEP q-value filter, for how many of a search's target matches at one level PEP was trained. MetaMorpheus
/// records it per match (<c>FdrInfo.PepTrained</c>, set per digestion agent and cleavage-specificity category) and writes it
/// to no psmtsv column, so the ingest reads it from results.txt (<see cref="Identifications.PepTrainingOf"/>).</summary>
public enum PepTraining
{
    /// <summary>Every match: no "PEP filtering was requested, but ..." sentence above the level's count.</summary>
    Every,
    /// <summary>None: the sentence is there, and the search's PEP is not usable at all.</summary>
    None,
    /// <summary>Some: the sentence is there, but the search's PEP is usable, so one agent or category trained and another
    /// did not. Which rows were which is not recorded.</summary>
    Some,
}
