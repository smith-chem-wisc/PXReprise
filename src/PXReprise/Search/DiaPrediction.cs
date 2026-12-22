using System.Text.Json.Nodes;
using Chromatography.RetentionTimePrediction;
using Chromatography.RetentionTimePrediction.Chronologer;
using MassSpectrometry;
using MzLibUtil;
using Omics;
using Omics.Modifications;
using Omics.SequenceConversion;
using Omics.SpectralMatch.MslSpectralLibrary;
using Omics.SpectrumMatch;
using PredictionClients.Koina.AbstractClasses;
using PredictionClients.LocalModels;
using Proteomics.ProteolyticDigestion;
using PXReprise.Cli;
using Readers.SpectralLibrary;
using UsefulProteomicsDatabases.EntrapmentGeneration;

namespace PXReprise.Search;

/// <summary>
/// The last step of a DIA library (decision 0149): every target with one permuted decoy, and all their spectra and
/// retention times predicted on this computer. It is dia's benchmarked tool (<c>design/harness/onefor1_offline</c>,
/// 2026-12-17) with the benchmark's own outputs left out, so the library searched on real data holds the entries the benchmark judged:
/// <list type="bullet">
/// <item><b>Three permutations of each target's base sequence</b> (mzLib <see cref="EntrapmentPeptideGenerator"/>, seed 1; trypsin's
/// K and R stay in place, and no library sequence is drawn, I and L alike; the same for every charge and modified form). One is
/// its decoy. The other two are the benchmark's entrapment partner and that partner's decoy. They are not written, but a target
/// is kept only when all four get a time and a spectrum, as in the benchmark.</item>
/// <item><b>Nothing measured is kept but the target list:</b> a decoy that carries its target's intensities is told from a
/// false target (dia 032, 036), so target and decoy are predicted alike.</item>
/// </list>
/// </summary>
public static class DiaPrediction
{
    /// <summary>The longest peptide the benchmark judged.</summary>
    public const int LongestPeptide = 40;

    public const string WeightsFile = "Prosit2026MetaMorpheusPTM.dat";
    public const string WeightsDoi = "10.5281/zenodo.25064622";

    /// <summary>The weights the benchmark ran with. Others are another method.</summary>
    public const string WeightsSha256 = "b9ef2cd74d1aa24d9fd159ae9fe7ac8eb89a4db472c6f122b3a8e68d2a025a44";

    private const int DecoyFold = 1, EntrapmentFold = 0, EntrapmentDecoyFold = 2, Folds = 3, Seed = 1;

    /// <summary>
    /// The two predictors. <paramref name="Times"/> gives an iRT for each full sequence it can, and the model's name;
    /// <paramref name="Spectra"/> gives a spectrum for each precursor it can, at a collision energy.
    /// </summary>
    public sealed record Models(
        Func<IReadOnlyCollection<string>, (IReadOnlyDictionary<string, double> Times, string Model)> Times,
        Func<IReadOnlyList<(string Sequence, int Charge, double Time)>, int, IEnumerable<LibrarySpectrum>> Spectra,
        string SpectrumModel, string? Weights, string? WeightsSha256);

    /// <summary>
    /// Chronologer for the times and Prosit2026MetaMorpheusPTM for the spectra, both run here on <paramref name="threads"/>
    /// threads. mzLib ships no Prosit weights, so the file is checked against <paramref name="sha256"/> before anything is built.
    /// </summary>
    public static Models Local(string? weights, int threads, string sha256 = WeightsSha256)
    {
        string get = $"Download {WeightsFile} from https://doi.org/{WeightsDoi} and name it in the machine file's 'prosit_weights'";
        if (weights is null) throw new SearchSetupException($"library dia predicts its spectra with weights that ship with neither PXReprise nor mzLib. {get}");
        if (!File.Exists(weights)) throw new SearchSetupException($"'prosit_weights' = '{weights}' does not exist. {get}");
        if (DiaLibrary.Sha256(weights) is var have && have != sha256)
            throw new SearchSetupException($"{weights} has sha256 {have}, not {sha256}, the weights the DIA library was benchmarked with. {get}");
        var spectrumModel = new Prosit2026MetaMorpheusPTM(weights);
        return new Models(sequences => ChronologerTimes(sequences, threads), (precursors, nce) =>
        {
            TorchSharp.torch.set_num_threads(threads);
            spectrumModel.Predict(precursors.Select(p => new FragmentIntensityPredictionInput(p.Sequence, p.Charge, nce, null, "HCD")).ToList());
            return spectrumModel.GenerateLibrarySpectraFromPredictions(precursors.Select(p => (double?)p.Time).ToArray(), out _);
        }, spectrumModel.ModelName, weights, sha256);
    }

    private static (IReadOnlyDictionary<string, double>, string) ChronologerTimes(IReadOnlyCollection<string> sequences, int threads)
    {
        var known = Mods.AllKnownProteinModsDictionary;
        var times = new Dictionary<string, double>(StringComparer.Ordinal);
        using var predictor = ChronologerRetentionTimePredictor.CreatePtmOnIrtScale(SequenceConversionHandlingMode.ReturnNull);
        foreach (var chunk in sequences.Chunk(200_000))
        {
            var sequenceOf = new Dictionary<IRetentionPredictable, string>(ReferenceEqualityComparer.Instance);
            foreach (string sequence in chunk) sequenceOf[new PeptideWithSetModifications(sequence, known)] = sequence;
            foreach (var (value, peptide, _) in predictor.PredictRetentionTimeEquivalents(sequenceOf.Keys.ToArray(), threads))
                if (value is { } time && double.IsFinite(time)) times[sequenceOf[peptide]] = time;
        }
        return (times, predictor.PredictorName);
    }

    /// <summary>A target and its members' full sequences: itself, its decoy, its entrapment partner, the partner's decoy.</summary>
    private sealed record Quartet(MslLibraryEntry Target, string[] Members);

    /// <summary>A library written at one energy, not yet moved into place.</summary>
    public sealed record Written(int Nce, string Path, int Targets, int Decoys, JsonObject Step);

    /// <summary>
    /// Writes one library per energy in <paramref name="nces"/> to <paramref name="pathOf"/>, targets then decoys, from the
    /// targets in <paramref name="targetsMsl"/>, and reads each back. Permutations and times do not depend on the energy, so they
    /// are made once.
    /// </summary>
    public static IEnumerable<Written> Write(string targetsMsl, IReadOnlyList<int> nces, Models models, Func<int, string> pathOf, TextWriter log)
    {
        List<MslLibraryEntry> targets;
        using (var library = MslLibrary.LoadIndexOnly(targetsMsl))
            targets = Enumerable.Range(0, library.PrecursorCount).Select(i => library.GetEntry(i, includeFragments: false)!).ToList();
        var leftOut = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var quartets = Quartets(targets, leftOut);
        log.WriteLine($"{Now()} {quartets.Count:N0} of {targets.Count:N0} targets have a decoy; predicting times");

        var (times, timeModel) = models.Times(quartets.SelectMany(q => q.Members).Distinct(StringComparer.Ordinal).ToList());
        LeaveOut(leftOut, "no time for a member", quartets.RemoveAll(q => !q.Members.All(times.ContainsKey)));
        var wanted = quartets.SelectMany(q => q.Members.Select(m => (Sequence: m, Charge: q.Target.ChargeState))).Distinct()
            .Select(w => (w.Sequence, w.Charge, Time: times[w.Sequence])).ToList();

        foreach (int nce in nces)
        {
            var predicted = Spectra(wanted, nce, models, log);
            var kept = quartets.Where(q => q.Members.All(m => predicted.ContainsKey((m, q.Target.ChargeState)))).ToList();
            // Per energy: one energy's refusals never shrink another's library.
            var leftOutHere = new SortedDictionary<string, int>(leftOut, StringComparer.Ordinal);
            LeaveOut(leftOutHere, "no spectrum for a member", quartets.Count - kept.Count);
            if (kept.Count == 0)
                throw new SearchSetupException($"no target of {targets.Count} has a predicted decoy at energy {nce}: {string.Join(", ", leftOutHere.Select(kv => $"{kv.Key} {kv.Value}"))}");
            string path = pathOf(nce);
            MslWriter.WriteStreaming(path, Entries(kept, predicted, decoys: false).Concat(Entries(kept, predicted, decoys: true)));
            CheckWritten(path, kept);
            log.WriteLine($"{Now()} energy {nce}: {kept.Count:N0} targets, each with its decoy");
            yield return new Written(nce, path, kept.Count, kept.Count, Step(nce, targets.Count, kept.Count, leftOutHere, timeModel, models));
        }
    }

    private static JsonObject Step(int nce, int targets, int kept, IReadOnlyDictionary<string, int> leftOut, string timeModel, Models models) => new()
    {
        ["step"] = "decoys_and_prediction",
        ["rule"] = $"each target of up to {LongestPeptide} residues with one decoy, a permutation of its base sequence; every spectrum and time predicted, none measured. A target is kept only when it, its decoy, and the benchmark's two further permutations all get a time and a spectrum. Targets first, then decoys",
        ["targets_in"] = targets, ["targets_kept"] = kept,
        ["left_out"] = new JsonObject(leftOut.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value))),
        ["decoys"] = new JsonObject
        {
            ["generator"] = "mzLib EntrapmentPeptideGenerator", ["seed"] = Seed, ["fold_count"] = Folds, ["decoy_fold"] = DecoyFold,
            ["held"] = "trypsin's cleavage residues", ["names"] = $"DECOY_<accession>_f{DecoyFold}",
        },
        ["spectra"] = new JsonObject
        {
            ["model"] = models.SpectrumModel, ["weights"] = models.Weights, ["weights_sha256"] = models.WeightsSha256,
            ["weights_doi"] = models.Weights is null ? null : WeightsDoi,
            ["nce"] = nce, ["dissociation_type"] = nameof(DissociationType.HCD), ["longest_peptide"] = LongestPeptide,
        },
        ["times"] = new JsonObject { ["model"] = timeModel, ["scale"] = "iRT, the Biognosys kit's" },
    };

    private static void LeaveOut(SortedDictionary<string, int> leftOut, string why, int n = 1)
    {
        if (n > 0) leftOut[why] = leftOut.GetValueOrDefault(why) + n;
    }

    private static List<Quartet> Quartets(List<MslLibraryEntry> targets, SortedDictionary<string, int> leftOut)
    {
        var motifs = ProteaseDictionary.Dictionary["trypsin"].DigestionMotifs;
        var sequences = targets.Select(t => t.BaseSequence).ToHashSet(StringComparer.Ordinal);
        var leucine = sequences.Select(LeucineEquivalent).ToHashSet(StringComparer.Ordinal);
        var permutations = sequences.AsParallel()
            .SelectMany(s => Enumerable.Range(0, Folds).Select(fold => (Key: (s, fold), Made: EntrapmentPeptideGenerator.Create(s, motifs, sequences,
                fold: fold, foldCount: Folds, seed: Seed, rejectInContext: c => leucine.Contains(LeucineEquivalent(c))))))
            .ToDictionary(x => x.Key, x => x.Made);

        var known = Mods.AllKnownProteinModsDictionary;
        var quartets = new List<Quartet>();
        var drawn = new HashSet<(string, int)>();
        foreach (var target in targets)
        {
            if (string.IsNullOrEmpty(target.ProteinAccession)) { LeaveOut(leftOut, "no accession"); continue; }
            Dictionary<int, Modification>? modifications = null;
            try { modifications = IBioPolymerWithSetMods.GetModificationDictionaryFromFullSequence(target.FullSequence, known); }
            catch (MzLibException) { }
            if (modifications is null) { LeaveOut(leftOut, "a modification mzLib does not know"); continue; }
            var made = new[] { DecoyFold, EntrapmentFold, EntrapmentDecoyFold }.Select(fold => permutations[(target.BaseSequence, fold)]).ToArray();
            if (made.FirstOrDefault(p => !p.Succeeded) is { } failed) { LeaveOut(leftOut, $"no permutation: {failed.Failure}"); continue; }
            var members = made.Select(p =>
            {
                var moved = PermuteModifications(modifications, p.SwappedPositions!);
                return AsTheTargetWritesThem(IBioPolymerWithSetMods.DetermineFullSequence(p.EntrapmentSequence!, moved), moved.Values, target.FullSequence);
            }).Prepend(target.FullSequence).ToArray();
            if (members.Skip(1).Any(m => drawn.Contains((m, target.ChargeState)))) { LeaveOut(leftOut, "a permutation another target already drew"); continue; }
            foreach (string m in members) drawn.Add((m, target.ChargeState));
            quartets.Add(new Quartet(target, members));
        }
        // After the draw, so which target keeps a shared permutation does not depend on the length limit.
        LeaveOut(leftOut, $"over {LongestPeptide} residues", quartets.RemoveAll(q => q.Target.BaseSequence.Length > LongestPeptide));
        return quartets;
    }

    private static Dictionary<(string, int), MslLibraryEntry> Spectra(IReadOnlyList<(string Sequence, int Charge, double Time)> wanted, int nce, Models models, TextWriter log)
    {
        var predicted = new Dictionary<(string, int), MslLibraryEntry>();
        int asked = 0;
        foreach (var chunk in wanted.Chunk(100_000))
        {
            var timeOf = chunk.ToDictionary(w => (w.Sequence, w.Charge), w => w.Time);
            foreach (var spectrum in models.Spectra(chunk, nce))
            {
                var key = (spectrum.Sequence, spectrum.ChargeState);
                if (!timeOf.TryGetValue(key, out double time) || predicted.ContainsKey(key)) continue;
                var entry = MslLibraryEntry.FromLibrarySpectrum(spectrum);
                if (entry is null || entry.MatchedFragmentIons.Count == 0) continue;
                entry.RetentionTime = time;
                entry.Nce = nce;
                entry.DissociationType = DissociationType.HCD;
                entry.Source = MslFormat.SourceType.Predicted;
                predicted[key] = entry;
            }
            asked += chunk.Length;
            log.WriteLine($"{Now()} energy {nce}: {predicted.Count:N0} spectra for {asked:N0} of {wanted.Count:N0} precursors");
        }
        return predicted;
    }

    private static IEnumerable<MslLibraryEntry> Entries(IReadOnlyList<Quartet> kept, Dictionary<(string, int), MslLibraryEntry> predicted, bool decoys) => kept.Select(q =>
    {
        var spectrum = predicted[(q.Members[decoys ? 1 : 0], q.Target.ChargeState)];
        var entry = spectrum.WithFragments(spectrum.MatchedFragmentIons);
        entry.IsDecoy = decoys;
        entry.ProteinAccession = decoys ? DecoyName(q.Target.ProteinAccession) : q.Target.ProteinAccession;
        entry.GeneName = q.Target.GeneName;
        return entry;
    });

    /// <summary>Reads back what a search will read: refused when a decoy lacks its target's mass, a target follows a decoy, an
    /// entry has no accession, or the counts differ from what was kept.</summary>
    private static void CheckWritten(string path, IReadOnlyList<Quartet> kept)
    {
        int targets = 0, decoys = 0, wrongMass = 0, outOfOrder = 0, unnamed = 0;
        string? example = null;
        var massOf = new Dictionary<(string, int), double>();
        foreach (var q in kept)
            foreach (string m in q.Members.Take(2)) massOf[(m, q.Target.ChargeState)] = q.Target.PrecursorMz;
        using var written = MslLibrary.LoadIndexOnly(path);
        for (int i = 0; i < written.PrecursorCount; i++)
        {
            var e = written.GetEntry(i, includeFragments: false)!;
            if (e.IsDecoy) decoys++;
            else { targets++; if (decoys > 0) outOfOrder++; }
            if (string.IsNullOrEmpty(e.ProteinAccession)) unnamed++;
            if (!massOf.TryGetValue((e.FullSequence, e.ChargeState), out double mz) || Math.Abs(mz - e.PrecursorMz) > 0.002)
            {
                wrongMass++;
                example ??= $" ({e.FullSequence}/{e.ChargeState}: m/z {e.PrecursorMz:F4}, its target {mz:F4})";
            }
        }
        if (targets != kept.Count || decoys != kept.Count || wrongMass + outOfOrder + unnamed > 0)
            throw new SearchSetupException($"{path} does not read back as written: {targets} targets and {decoys} decoys of {kept.Count} each, {wrongMass} with another mass than the target's{example}, {outOfOrder} targets after a decoy, {unnamed} with no accession");
    }

    private static string DecoyName(string accessions) => string.Join('|', accessions.Split('|', StringSplitOptions.RemoveEmptyEntries)
        .Select(a => EntrapmentAccession.Format(a, DecoyFold, "DECOY")));

    private static string LeucineEquivalent(string baseSequence) => baseSequence.Replace('I', 'L');

    /// <summary>Moves each modification with its residue. Keys: 1 is the N-terminus, r + 2 is residue r (from 0), length + 2 the
    /// C-terminus; a terminal modification stays on its terminus.</summary>
    internal static Dictionary<int, Modification> PermuteModifications(Dictionary<int, Modification> modifications, int[] swappedPositions) =>
        modifications.ToDictionary(m => m.Key - 2 is var residue && residue >= 0 && residue < swappedPositions.Length ? swappedPositions[residue] + 2 : m.Key, m => m.Value);

    /// <summary>Writes a permutation's modifications as its target writes them. mzLib looks a modification up by its id alone, and
    /// two catalogs can hold one id under different types.</summary>
    internal static string AsTheTargetWritesThem(string permuted, IEnumerable<Modification> modifications, string target)
    {
        var written = new Dictionary<string, string>(StringComparer.Ordinal);
        int depth = 0, start = 0;
        for (int i = 0; i < target.Length; i++)
        {
            if (target[i] == '[' && depth++ == 0) start = i + 1;
            else if (target[i] == ']' && --depth == 0)
            {
                string text = target[start..i];
                int colon = text.IndexOf(':');
                written.TryAdd((colon > 0 ? text[(colon + 1)..] : text).Trim(), text);
            }
        }
        foreach (var m in modifications.DistinctBy(m => m.IdWithMotif))
            permuted = permuted.Replace($"[{m.ModificationType}:{m.IdWithMotif}]", $"[{written[m.IdWithMotif]}]");
        return permuted;
    }

    private static string Now() => DateTime.UtcNow.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
}
