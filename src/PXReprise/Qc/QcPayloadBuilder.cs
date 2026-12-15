using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using PXReprise.Search;
using Quantification;

namespace PXReprise.Qc;

/// <summary>
/// The histogram bin rule for the payload's distributions. The rule is qc's (<c>qctemplates.spec</c>): when a
/// Python with qctemplates installed is configured, its constants are read from there; otherwise a vendored copy is
/// used and the payload SAYS so in <c>dataset.notes</c> (the fallback announces itself, never passes silently).
/// </summary>
public sealed record QcBins(double[] Precursor, double[] Fragment, int RtBins, string Source, bool FromQc)
{
    public static QcBins Vendored(string why = "qctemplates not installed") =>
        new(new[] { -10.0, 10.0, 0.5 }, new[] { -30.0, 30.0, 1.0 }, 36, $"vendored copy ({why})", false);

    /// <summary>qc's constants, read from <paramref name="python"/>'s qctemplates; the vendored copy when that fails.</summary>
    public static QcBins FromQcTemplates(string? python)
    {
        if (string.IsNullOrEmpty(python)) return Vendored();
        const string code = "import json; from qctemplates import spec; print(json.dumps({'p': list(spec.PRECURSOR_PPM_BINS), "
                            + "'f': list(spec.FRAGMENT_PPM_BINS), 'n': spec.IDS_OVER_RT_NBINS}))";
        try
        {
            var (rc, output) = QcTemplates.Run(python, new[] { "-c", code }, TimeSpan.FromMinutes(2));
            if (rc != 0) return Vendored($"qctemplates unavailable from {python}: exit {rc}");
            var o = JsonNode.Parse(output.Trim().Split('\n')[^1])!;
            return new QcBins(o["p"]!.AsArray().Select(x => x!.GetValue<double>()).ToArray(),
                o["f"]!.AsArray().Select(x => x!.GetValue<double>()).ToArray(), o["n"]!.GetValue<int>(),
                $"qctemplates.spec constants read via {python}", true);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or JsonException or InvalidOperationException or NullReferenceException)
        {
            return Vendored($"qctemplates unavailable from {python}: {e.Message}");
        }
    }

    /// <summary><c>qctemplates.spec.linear_edges</c>: <c>n = int(round((high - low) / width))</c>, each edge rounded to 9 places.</summary>
    public static double[] LinearEdges(double low, double high, double width)
    {
        int n = (int)Math.Round((high - low) / width, MidpointRounding.ToEven);
        var e = new double[n + 1];
        for (int i = 0; i <= n; i++) e[i] = SearchMetrics.PyRound(low + i * width, 9);
        return e;
    }

    public double[]? EdgesFor(string key, double? runMinutes) => key switch
    {
        "precursor_ppm" => LinearEdges(Precursor[0], Precursor[1], Precursor[2]),
        "fragment_ppm" => LinearEdges(Fragment[0], Fragment[1], Fragment[2]),
        "ids_over_rt" => runMinutes is { } m && m != 0 ? LinearEdges(0.0, m, m / RtBins) : null,
        _ => throw new KeyNotFoundException(key),
    };
}

/// <summary>What one payload build produced.</summary>
public sealed record QcPayloadResult(JsonObject Payload, int Files, int? ProteinGroupsQuantified);

/// <summary>
/// Builds qc's <c>qc-payload/2</c> (or /1) from a finished MetaMorpheus search: a port of aging's
/// <c>pipeline/bin/qc_payload.py</c>, value for value (proven on the aging corpus). qc owns the contract
/// (<c>qc/design/CONTRACT.md</c>); this supplies numbers, never verdicts: gates, outliers and derived ratios
/// (<c>id_rate</c>, <c>mbr_msms_ratio</c>) are qc's to compute. Every value carries the definition it was computed under.
/// The shapes that drive the code:
/// <list type="bullet">
/// <item><c>pg_missing_frac_msms</c> needs the DATASET first, so the build is two-pass. It is DEF-QC-13's <c>_msms</c>
/// variant (SpectralCount_ &gt; 0), and it is OMITTED, never zeroed, when the protein-group table has no SpectralCount_
/// columns (qc's QC-Q8 null rule: absent means not measured). The <c>_any</c> variant is never written.</item>
/// <item>The whole-search counts are results.txt's summary lines, never a sum of the per-file lines.</item>
/// <item><c>id_rt_coverage</c> divides by run minutes, a stage-2b fact, so the build takes the search AND the qc directory.</item>
/// </list>
/// Three bugs the aging render and tests caught are pinned by tests here: <see cref="Stem"/> strips <c>.toml</c> (else
/// <c>calibration_ok</c> is false for every file of a run that calibrated), the RT coverage uses Python's nearest-rank
/// indices (truncation understated coverage ninefold on small n), and a file whose every MBR candidate was rejected gets
/// <c>mbr_kept = 0</c>, not an absent key (qc renders absent as a dash).
/// </summary>
public static class QcPayloadBuilder
{
    /// <summary>
    /// qc-payload/2 (qctemplates 0.3.0): the per-file <c>psms</c>, <c>peptides</c> and
    /// <c>protein_groups</c> are the whole search's 1% set restricted to the file (pxreprise:DEF-*-1PCT-RUN), one cutoff
    /// for every run: the search's own identification filter where its results.txt names one (v2), else the q-value and the
    /// notch together (v1). Every other field means the same as in /1. What new payloads are built as.
    /// </summary>
    public const string Schema = "qc-payload/2";

    /// <summary>qc-payload/1: the per-file counts are MetaMorpheus's per-file lines, an FDR recomputed on each file (aging's
    /// -RUN definitions). The port of aging's builder, kept buildable and proven value for value by its tests.</summary>
    public const string SchemaV1 = "qc-payload/1";

    /// <summary>The definition each value was computed under; for /1 the same block, key for key, as aging's builder.</summary>
    public static JsonObject Definitions(string schema = Schema)
    {
        var d = DefinitionsV1();
        if (schema == Schema)
        {
            d["psms"] = Def("pxreprise:DEF-PSM-1PCT-RUN", "v1", "PXReprise DEFINITIONS.md");
            d["peptides"] = Def("pxreprise:DEF-PEPTIDE-1PCT-RUN", "v1", "PXReprise DEFINITIONS.md");
            d["protein_groups"] = Def("pxreprise:DEF-PROTEINGROUP-1PCT-RUN", "v1", "PXReprise DEFINITIONS.md");
            // qc 019 PXR-C13: aging's builder never named these two. Both count groups seen by MS/MS (SpectralCount_ > 0).
            d["protein_groups_quantified"] = Def("pxreprise:DEF-PROTEINGROUP-1PCT-MSMS", "v1", "PXReprise DEFINITIONS.md");
            d["runs_per_protein_group"] = Def("pxreprise:DEF-PROTEINGROUP-RUNS-MSMS", "v1", "PXReprise DEFINITIONS.md");
        }
        else if (schema != SchemaV1) throw new ArgumentException($"no such payload schema: {schema}", nameof(schema));
        return d;
    }

    private static JsonObject DefinitionsV1() => new()
    {
        ["psms"] = Def("aging:DEF-PSM-1PCT-RUN", "v1", "pipeline/docs/provenance.md"),
        ["peptides"] = Def("aging:DEF-PEPTIDE-1PCT-RUN", "v1", "pipeline/docs/provenance.md"),
        ["protein_groups"] = Def("aging:DEF-PROTEINGROUP-1PCT-RUN", "v1", "pipeline/docs/provenance.md"),
        ["ms2_scans"] = Def("aging:DEF-MS2", "v1", "pipeline/docs/provenance.md"),
        ["msms_peaks"] = Def("QuantProject:DEF-QC-MBR", "v1", "QuantProject/design/DATA-DEFINITIONS.md"),
        ["mbr_kept"] = Def("QuantProject:DEF-MBR-KEPT", "v1", "QuantProject/design/DATA-DEFINITIONS.md"),
        ["pg_missing_frac_msms"] = Def("QuantProject:DEF-QC-13", "v1",
            "QuantProject/design/DATA-DEFINITIONS.md - the _msms variant (SpectralCount_ > 0), per file"),
        ["dataset_psms"] = Def("aging:DEF-PSM-1PCT", "v1", "pipeline/docs/provenance.md"),
        ["dataset_peptides"] = Def("aging:DEF-PEPTIDE-1PCT", "v1", "pipeline/docs/provenance.md"),
        ["dataset_protein_groups"] = Def("aging:DEF-PROTEINGROUP-1PCT", "v1", "pipeline/docs/provenance.md"),
        // Run grain, NOT the dataset-grain aging:DEF-CONTAM-PSM: a number is stored at the grain it was measured at.
        ["contaminant_psm_share"] = Def("aging:DEF-CONTAM-PSM-RUN", "v2", "pipeline/docs/provenance.md"),
        ["contaminant_intensity_frac"] = Def("QuantProject:DEF-QC-9", "v3.5", "QuantProject/design/DATA-DEFINITIONS.md"),
    };

    private static JsonObject Def(string id, string version, string source) => new() { ["id"] = id, ["version"] = version, ["source"] = source };

    // ------------------------------------------------------------------ small rules, each pinned by a test

    private static readonly string[] Exts = { ".raw", ".mzml", ".toml", ".mzxml" };

    /// <summary>The contract's file key: no extension (one of .raw/.mzML/.toml/.mzXML, any case), no <c>-calib</c> suffix.
    /// Not Path.GetFileNameWithoutExtension: a run name may contain a dot.</summary>
    public static string Stem(string? name)
    {
        // Both separators, not Path.GetFileName: a results file written on Windows is read on Linux too.
        string n = (name ?? "None").Split('\\', '/')[^1];
        foreach (string ext in Exts)
            if (n.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) { n = n[..^ext.Length]; break; }
        return n.EndsWith("-calib", StringComparison.Ordinal) ? n[..^"-calib".Length] : n;
    }

    /// <summary>A number or null: blank, unparsable, NaN and ambiguous <c>a|b</c> cells have no single value.</summary>
    public static double? Num(string? v)
    {
        if (v is null) return null;
        string s = v.Trim();
        if (s.Length == 0 || s.Contains('|')) return null;
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && !double.IsNaN(d) ? d : null;
    }

    /// <summary>Python's <c>bisect.bisect_right</c>.</summary>
    private static int BisectRight(double[] a, double x)
    {
        int lo = 0, hi = a.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (x < a[mid]) hi = mid; else lo = mid + 1;
        }
        return lo;
    }

    /// <summary>Counts over <paramref name="edges"/>, values CLIPPED into range (a tail is still a count).</summary>
    public static JsonObject Histogram(IEnumerable<double> values, double[] edges)
    {
        double lo = edges[0], hi = edges[^1];
        var counts = new int[edges.Length - 1];
        foreach (double v in values)
        {
            int i = BisectRight(edges, Math.Min(Math.Max(v, lo), hi)) - 1;
            counts[Math.Min(Math.Max(i, 0), counts.Length - 1)]++;
        }
        return new JsonObject
        {
            ["edges"] = new JsonArray(edges.Select(e => (JsonNode?)e).ToArray()),
            ["counts"] = new JsonArray(counts.Select(c => (JsonNode?)c).ToArray()),
        };
    }

    /// <summary><c>statistics.median</c>.</summary>
    public static double Median(IReadOnlyList<double> xs)
    {
        var d = xs.OrderBy(x => x).ToList();
        int n = d.Count;
        return n % 2 == 1 ? d[n / 2] : (d[n / 2 - 1] + d[n / 2]) / 2;
    }

    /// <summary>Q3 - Q1 by <c>statistics.quantiles(xs, n=4, method="inclusive")</c>, rounded to 4; null below two values.</summary>
    public static double? Iqr(IReadOnlyList<double> xs)
    {
        if (xs.Count < 2) return null;
        var d = xs.OrderBy(x => x).ToList();
        int m = d.Count - 1;
        double Q(int i)
        {
            int j = Math.DivRem(i * m, 4, out int delta);
            return (d[j] * (4 - delta) + d[j + 1] * delta) / 4;
        }
        return SearchMetrics.PyRound(Q(3) - Q(1), 4);
    }

    /// <summary>
    /// The span of retention times that holds the IDs, as a fraction of the run: nearest-rank 1st and 99th percentiles
    /// (<c>ceil(p*n/100) - 1</c>). Truncating <c>int(0.99*(n-1))</c> collapses towards the median on small n.
    /// </summary>
    public static double IdRtCoverage(IReadOnlyList<double> rts, double runMinutes)
    {
        var s = rts.OrderBy(x => x).ToList();
        int n = s.Count;
        double lo = s[Math.Max(0, (n + 99) / 100 - 1)];
        double hi = s[Math.Min(n - 1, (99 * n + 99) / 100 - 1)];
        return SearchMetrics.PyRound(Math.Max(0.0, (hi - lo) / runMinutes), 4);
    }

    private static string ReadText(string path) => File.ReadAllText(path, Encoding.UTF8).Replace("\r\n", "\n").Replace('\r', '\n');

    // ------------------------------------------------------------------ parsers

    private static readonly (string Key, Regex Re)[] PerFileLines =
    {
        ("ms2_scans", new Regex(@"^(.+?) - MS2 Scans: (\d+)$", RegexOptions.Multiline)),
        ("psms", new Regex(@"^(.+?) - Target PSMs with q-value <= 0\.01: (\d+)$", RegexOptions.Multiline)),
        ("peptides", new Regex(@"^(.+?) - Target peptides with q-value <= 0\.01: (\d+)$", RegexOptions.Multiline)),
        ("protein_groups", new Regex(@"^(.+?) - Target protein groups with q-value <= 0\.01: (\d+)$", RegexOptions.Multiline)),
    };

    /// <summary>Per-file counts from results.txt: each from an FDR recomputed on that file alone, never summed (the -RUN definitions).</summary>
    public static Dictionary<string, JsonObject> ParseResultsTxt(string path)
    {
        string text = ReadText(path);
        var o = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var (key, re) in PerFileLines)
            foreach (Match m in re.Matches(text))
            {
                string f = Stem(m.Groups[1].Value);
                if (!o.TryGetValue(f, out var rec)) o[f] = rec = new JsonObject();
                rec[key] = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            }
        return o;
    }

    // PXR-C16: since 1.1.15 MetaMorpheus names the search's identification filter here ("pep q-value", "q-value notch").
    private static readonly (string Key, Regex Re)[] DatasetLines =
    {
        ("dataset_psms", new Regex(@"^All target PSMs with (?:pep q-value|q-value notch|q-value) <= 0\.01: (\d+)", RegexOptions.Multiline)),
        ("dataset_peptides", new Regex(@"^All target peptides with (?:pep q-value|q-value notch|q-value) <= 0\.01: (\d+)", RegexOptions.Multiline)),
        ("dataset_protein_groups", new Regex(@"^All target protein groups with (?:pep q-value|q-value notch|q-value) <= 0\.01[^:]*: (\d+)", RegexOptions.Multiline)),
    };

    /// <summary>The definitions of the counts of a search that names its own identification filter (MetaMorpheus 1.1.15 and
    /// later): v2 of each, in place of v1, which describes the q-value and the notch together.</summary>
    private static void NameCountsByFilter(JsonObject definitions, string schema)
    {
        if (schema == Schema)
        {
            definitions["psms"] = Def("pxreprise:DEF-PSM-1PCT-RUN", "v2", "PXReprise DEFINITIONS.md");
            definitions["peptides"] = Def("pxreprise:DEF-PEPTIDE-1PCT-RUN", "v2", "PXReprise DEFINITIONS.md");
            definitions["protein_groups"] = Def("pxreprise:DEF-PROTEINGROUP-1PCT-RUN", "v2", "PXReprise DEFINITIONS.md");
        }
        definitions["dataset_psms"] = Def("pxreprise:DEF-PSM-1PCT", "v2", "PXReprise DEFINITIONS.md");
        definitions["dataset_peptides"] = Def("pxreprise:DEF-PEPTIDE-1PCT", "v2", "PXReprise DEFINITIONS.md");
        definitions["dataset_protein_groups"] = Def("pxreprise:DEF-PROTEINGROUP-1PCT", "v2", "PXReprise DEFINITIONS.md");
    }

    /// <summary>The whole-search counts: results.txt's SUMMARY lines. An absent line gives no key, not a zero.</summary>
    public static JsonObject ParseDatasetCounts(string path)
    {
        string text = ReadText(path);
        var o = new JsonObject();
        foreach (var (key, re) in DatasetLines)
            if (re.Match(text) is { Success: true } m) o[key] = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        return o;
    }

    /// <summary>
    /// <c>calibration_ok</c> keys on the <c>-calib.toml</c> existing (MetaMorpheus writes it only on success). The tolerances
    /// are strings like <c>"±3.1000 PPM"</c>: a U+00B1 in UTF-8, so the file is read as UTF-8 and the NUMBER is matched,
    /// never the sign (a decode without the encoding turns the sign into mojibake on Windows).
    /// </summary>
    public static Dictionary<string, JsonObject> ParseCalibration(string calDir)
    {
        var o = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        if (!Directory.Exists(calDir)) return o;
        foreach (string toml in Directory.EnumerateFiles(calDir, "*-calib.toml").Where(f => f.EndsWith("-calib.toml", StringComparison.Ordinal)))
        {
            string body = ReadText(toml);
            var rec = new JsonObject { ["calibration_ok"] = true };
            foreach (var (key, field) in new[] { ("cal_precursor_tol_ppm", "PrecursorMassTolerance"), ("cal_product_tol_ppm", "ProductMassTolerance") })
                if (new Regex($"^{field}\\s*=\\s*\"[^0-9-]*(-?[0-9.]+)", RegexOptions.Multiline).Match(body) is { Success: true } m)
                    rec[key] = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            o[Stem(Path.GetFileName(toml))] = rec;
        }
        return o;
    }

    /// <summary>How a row of a search's PSM or peptide table is judged to be in its 1% set.</summary>
    public enum OnePercentRule
    {
        /// <summary>QValue and QValue Notch both: every MetaMorpheus up to 1.1.14 (v1 of the counts).</summary>
        QValueAndNotch,
        /// <summary>QValue alone ("q-value" from 1.1.15).</summary>
        QValue,
        /// <summary>QValue Notch alone ("q-value notch").</summary>
        QValueNotch,
        /// <summary>PEP_QValue ("pep q-value"), where PEP was trained for every match.</summary>
        PepQValue,
        /// <summary>PEP_QValue where it is a probability, else QValue Notch: "pep q-value" where PEP was not trained for some
        /// matches. The table does not say which MetaMorpheus judged by the notch, so this is close, not exact.</summary>
        PepQValueOrNotch,
    }

    /// <summary>
    /// The rule of a search's own 1% counts at one level, the same choice as datarepo's <c>confidence_rule</c>: the filter
    /// results.txt names, and, under "pep q-value", what it says of the matches PEP was not trained for.
    /// </summary>
    /// <param name="level">"PSMs" or "peptides", as results.txt's count line and the sentence above it name them.</param>
    /// <param name="pepUsable">Whether the search trained PEP at all (<see cref="PepIsUsable"/>). Asked only when results.txt
    /// says that some matches had none.</param>
    internal static OnePercentRule RuleOf(string results, string? metamorpheusRelease, string level, Func<bool> pepUsable) =>
        SearchSummary.Read(results, metamorpheusRelease) is not { Psms1Pct: null, Filter: { } filter } ? OnePercentRule.QValueAndNotch
        : filter == "q-value" ? OnePercentRule.QValue
        : filter == "q-value notch" ? OnePercentRule.QValueNotch
        : MetaMorpheusResults.PepTrained(File.ReadLines(results), level)?.ToJsonString() is null or "true" ? OnePercentRule.PepQValue
        : pepUsable() ? OnePercentRule.PepQValueOrNotch : OnePercentRule.QValueNotch;

    /// <summary>mzLib's test of whether a search trained PEP, over its target PSMs: a search that failed to still writes PEP
    /// q-values that look usable.</summary>
    internal static bool PepIsUsable(string psmTable)
    {
        IEnumerable<double> Targets(string column) => Tsv.Read(psmTable)
            .Where(r => (r.GetValueOrDefault("Decoy/Contaminant/Target") ?? "").Trim() == "T")
            .Select(r => Num(r.GetValueOrDefault(column)) ?? double.NaN);
        return QuantifiedPsmRule.PepIsUsable(Targets("PEP_QValue"), Targets("PEP").Where(double.IsFinite).Distinct().Take(2));
    }

    /// <summary>Whether a row passes <paramref name="rule"/> at 1%, by its q-values alone.</summary>
    private static bool Passes(IReadOnlyDictionary<string, string> row, OnePercentRule rule)
    {
        double? q = Num(row.GetValueOrDefault("QValue")), notch = Num(row.GetValueOrDefault("QValue Notch")), pep = Num(row.GetValueOrDefault("PEP_QValue"));
        return rule switch
        {
            OnePercentRule.QValueAndNotch => q <= 0.01 && notch <= 0.01,
            OnePercentRule.QValue => q <= 0.01,
            OnePercentRule.QValueNotch => notch <= 0.01,
            OnePercentRule.PepQValue => pep <= 0.01,
            _ => (pep <= 1 ? pep : notch) <= 0.01,
        };
    }

    /// <summary>
    /// The whole-search 1% set as a file-side test reproduces it. Under <see cref="OnePercentRule.QValueAndNotch"/>
    /// (aging:DEF-PSM-1PCT-INFILE v1) the Notch must be unambiguous too (an ambiguous one fails in memory, S22). From 1.1.15
    /// MetaMorpheus counts those matches.
    /// </summary>
    public static bool Accepted1Pct(IReadOnlyDictionary<string, string> row, OnePercentRule rule = OnePercentRule.QValueAndNotch) =>
        Passes(row, rule) && (rule != OnePercentRule.QValueAndNotch || !(row.GetValueOrDefault("Notch") ?? "").Contains('|'));

    /// <summary>The rule in the words of the payload's note.</summary>
    private static string RuleText(OnePercentRule rule) => rule switch
    {
        OnePercentRule.QValueAndNotch => "QValue <= 0.01 and QValue Notch <= 0.01, unambiguous notch,",
        OnePercentRule.QValue => "QValue <= 0.01 (the search's own filter)",
        OnePercentRule.QValueNotch => "QValue Notch <= 0.01 (the search's own filter)",
        OnePercentRule.PepQValue => "PEP_QValue <= 0.01 (the search's own filter)",
        _ => "PEP_QValue <= 0.01, or QValue Notch <= 0.01 where PEP was not trained (the search's own filter; the PSM table does not mark "
            + "those PSMs, so the counts can differ slightly from MetaMorpheus's),",
    };

    private sealed class PsmAcc
    {
        public readonly Dictionary<int, int> Charges = new();
        public int Missed, MissedN, Notch, NotchN, Contam, ContamN;
        public readonly List<double> Prec = new(), Frag = new(), Rts = new();
        public readonly RunSupport Support = new();
    }

    /// <summary>
    /// A run's PSMs in pxreprise:DEF-PSM-1PCT-RUN (the whole search's 1% target PSMs from that file), and what they can
    /// support: the full sequences (none for an ambiguous one, a <c>|</c>) and the base sequences.
    /// </summary>
    public sealed class RunSupport
    {
        public int Psms { get; internal set; }
        public HashSet<string> FullSequences { get; } = new(StringComparer.Ordinal);
        public HashSet<string> BaseSequences { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>
    /// pxreprise:DEF-PEPTIDE-1PCT, the whole search's 1% target peptides: the full sequences of <c>AllPeptides.psmtsv</c>
    /// rows that are exactly <c>T</c> and pass the search's rule. Null when the table is absent (not measurable).
    /// </summary>
    public static HashSet<string>? ParsePeptideSet(string path, OnePercentRule rule = OnePercentRule.QValueAndNotch)
    {
        if (!File.Exists(path)) return null;
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in Tsv.Read(path))
        {
            if ((row.GetValueOrDefault("Decoy/Contaminant/Target") ?? "").Trim() != "T") continue;
            if (!Passes(row, rule)) continue;
            if ((row.GetValueOrDefault("Full Sequence") ?? "").Trim() is { Length: > 0 } fs && !fs.Contains('|')) set.Add(fs);
        }
        return set;
    }

    /// <summary>
    /// pxreprise:DEF-PROTEINGROUP-1PCT v1, the whole search's 1% groups (Protein QValue &lt;= 0.01, not decoy, so contaminant
    /// groups count), each as the base sequences of its Unique and Shared Peptides (MetaMorpheus lists both, <c>|</c>-separated).
    /// Null when the table or those columns are absent (not measurable).
    /// </summary>
    public static List<HashSet<string>>? ParseProteinGroupPeptides(string path)
    {
        // Both tables carry Unique Peptides, Shared Peptides, Protein QValue and the decoy column.
        if (!File.Exists(path)) return null;
        var head = Tsv.Header(path);
        if (!head.Contains("Unique Peptides") || !head.Contains("Shared Peptides")) return null;
        var groups = new List<HashSet<string>>();
        foreach (var row in Tsv.Read(path))
        {
            string td = (row.GetValueOrDefault("Protein Decoy/Contaminant/Target") ?? "").Trim().ToUpperInvariant();
            if (td.StartsWith('D')) continue;
            if (Num(row.GetValueOrDefault("Protein QValue")) is not { } q || q > 0.01) continue;
            var peptides = new HashSet<string>(StringComparer.Ordinal);
            foreach (string col in new[] { "Unique Peptides", "Shared Peptides" })
                foreach (string p in (row.GetValueOrDefault(col) ?? "").Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                    peptides.Add(p);
            groups.Add(peptides);
        }
        return groups;
    }

    /// <summary>
    /// The search's protein-group table: <c>AllQuantifiedProteinGroups.tsv</c> when label-free quantification wrote it,
    /// else <c>AllProteinGroups.tsv</c>, the only one an isobaric search writes (dataRepo 110, PXR-R60: 43 TMT and iTRAQ
    /// payloads had no per-run protein_groups). Null when the search wrote neither.
    /// </summary>
    public static string? ProteinGroupTable(string task)
    {
        foreach (string name in new[] { "AllQuantifiedProteinGroups.tsv", "AllProteinGroups.tsv" })
            if (File.Exists(Path.Combine(task, name))) return Path.Combine(task, name);
        return null;
    }

    /// <summary>
    /// The /2 per-file counts (pxreprise:DEF-*-1PCT-RUN): the run's PSMs; the 1% peptides one of them supports (same full
    /// sequence); the 1% groups one of them supports (its base sequence among the group's peptides). A count whose
    /// whole-search set was not measurable is left out, never zeroed.
    /// </summary>
    public static JsonObject RunCounts(RunSupport? run, HashSet<string>? peptideSet, IReadOnlyList<HashSet<string>>? groups,
        IReadOnlyDictionary<string, List<int>>? groupsByPeptide)
    {
        run ??= new RunSupport();
        var o = new JsonObject { ["psms"] = run.Psms };
        if (peptideSet is not null) o["peptides"] = run.FullSequences.Count(peptideSet.Contains);
        if (groups is not null && groupsByPeptide is not null)
        {
            var hit = new HashSet<int>();
            foreach (string b in run.BaseSequences)
                if (groupsByPeptide.TryGetValue(b, out var gs)) hit.UnionWith(gs);
            o["protein_groups"] = hit.Count;
        }
        return o;
    }

    /// <summary>Base sequence -> the indices of the groups that list it.</summary>
    public static Dictionary<string, List<int>> IndexGroups(IReadOnlyList<HashSet<string>> groups)
    {
        var o = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (int i = 0; i < groups.Count; i++)
            foreach (string p in groups[i])
                (o.TryGetValue(p, out var l) ? l : o[p] = new List<int>()).Add(i);
        return o;
    }

    /// <summary>
    /// qc's <c>dataset.search_databases</c>: one entry per database file the search read, from the search
    /// provenance's <c>inputs[]</c> (each with its own sha256). <c>kind</c> and <c>uniprot_release</c> are named only where
    /// the file name says so: <c>uniprot_canonical</c> for UniProt's gene-centric proteome, <c>uniprot_reviewed</c> for the
    /// reviewed download, the release from a <c>_YYYY_MM</c> token; a derived build (our agingPTM sites) keeps its source's
    /// kind and release, since its sequences are UniProt's. Null where nothing is known. Empty when there is no provenance.
    /// </summary>
    public static JsonArray SearchDatabases(JsonNode? provenance)
    {
        var o = new JsonArray();
        foreach (var input in provenance?["inputs"]?.AsArray() ?? new JsonArray())
        {
            string path = input?["path"]?.GetValue<string>() ?? "";
            string file = path.Split('\\', '/')[^1];
            string lower = file.ToLowerInvariant();
            if (!(lower.EndsWith(".xml") || lower.EndsWith(".xml.gz") || lower.EndsWith(".fasta") || lower.EndsWith(".fasta.gz") || lower.EndsWith(".fa")))
                continue;
            if (input?["sha256"]?.GetValue<string>() is not { Length: 64 } sha) continue;
            string? kind = lower.Contains("_all_genecentric_") ? "uniprot_canonical"
                : lower.StartsWith("uniprotkb_proteome_") && lower.Contains("_and_revi") ? "uniprot_reviewed" : null;
            var release = Regex.Match(file, @"_(\d{4})_(\d{2})(?=[_.])");
            o.Add(new JsonObject
            {
                ["file"] = file, ["sha256"] = sha, ["kind"] = kind,
                ["uniprot_release"] = kind is not null && release.Success ? $"{release.Groups[1].Value}_{release.Groups[2].Value}" : null,
            });
        }
        return o;
    }

    private static readonly Regex IonPpm = new(@":\s*(-?\d+\.?\d*)");

    /// <summary>The PSMs <c>contaminant_psm_share</c> is a share of: <c>aging:DEF-CONTAM-PSM-RUN</c> v3 follows the search's own
    /// filter, and v2, the q-value and the notch together, stays for a search that names none or is filtered by the notch (aging 461).</summary>
    private static OnePercentRule ContaminantRule(OnePercentRule rule) => rule == OnePercentRule.QValueNotch ? OnePercentRule.QValueAndNotch : rule;

    /// <summary>Per-file PSM metrics and distributions over the accepted 1% target PSMs; mass errors from Notch 0 only.</summary>
    public static (Dictionary<string, JsonObject> Metrics, Dictionary<string, JsonObject> Dists) ParsePsms(
        string path, IReadOnlyDictionary<string, double?> runMinutes, QcBins bins) => ParsePsms(path, runMinutes, bins, out _);

    /// <inheritdoc cref="ParsePsms(string, IReadOnlyDictionary{string, double?}, QcBins)"/>
    /// <param name="support">Each run's pxreprise:DEF-PSM-1PCT-RUN PSMs: the same rows the metrics describe.</param>
    /// <param name="rule">What puts a PSM in the search's 1% set.</param>
    public static (Dictionary<string, JsonObject> Metrics, Dictionary<string, JsonObject> Dists) ParsePsms(
        string path, IReadOnlyDictionary<string, double?> runMinutes, QcBins bins, out Dictionary<string, RunSupport> support,
        OnePercentRule rule = OnePercentRule.QValueAndNotch)
    {
        // Without its filter's column the population silently changes. Refuse rather than describe other PSMs.
        var header = Tsv.Header(path);
        foreach (string column in rule is OnePercentRule.PepQValue or OnePercentRule.PepQValueOrNotch ? new[] { "QValue Notch", "PEP_QValue" } : new[] { "QValue Notch" })
            if (!header.Contains(column))
                throw new InvalidDataException($"{path} has no `{column}` column: cannot apply the 1% filter MetaMorpheus uses");
        var per = new Dictionary<string, PsmAcc>(StringComparer.Ordinal);
        PsmAcc For(string? file)
        {
            string k = Stem(file);
            if (!per.TryGetValue(k, out var a)) per[k] = a = new PsmAcc();
            return a;
        }
        foreach (var row in Tsv.Read(path))
        {
            string td = (row.GetValueOrDefault("Decoy/Contaminant/Target") ?? "").Trim();
            // The contaminant share (M13) is counted BEFORE the target-only filter, over target + contaminant; an ambiguous
            // C|T counts as not-contaminant and stays in the denominator (aging:DEF-CONTAM-PSM-RUN).
            if (td.Length > 0 && !td.ToUpperInvariant().Contains('D') && Accepted1Pct(row, ContaminantRule(rule)))
            {
                var cf = For(row.GetValueOrDefault("File Name"));
                if (td == "C") cf.Contam++;
                cf.ContamN++;
            }
            if (td != "T" || !Accepted1Pct(row, rule)) continue;
            var f = For(row.GetValueOrDefault("File Name"));
            f.Support.Psms++;
            if ((row.GetValueOrDefault("Full Sequence") ?? "").Trim() is { Length: > 0 } fs && !fs.Contains('|')) f.Support.FullSequences.Add(fs);
            if ((row.GetValueOrDefault("Base Sequence") ?? "").Trim() is { Length: > 0 } bs && !bs.Contains('|')) f.Support.BaseSequences.Add(bs);
            if (Num(row.GetValueOrDefault("Precursor Charge")) is { } ch)
            {
                int c = (int)ch;
                f.Charges[c] = f.Charges.GetValueOrDefault(c) + 1;
            }
            if (Num(row.GetValueOrDefault("Missed Cleavages")) is { } mc)
            {
                if (mc >= 1) f.Missed++;
                f.MissedN++;
            }
            string notch = (row.GetValueOrDefault("Notch") ?? "").Trim();
            if (notch.Length > 0 && !notch.Contains('|'))
            {
                if (notch != "0") f.Notch++;
                f.NotchN++;
            }
            if (Num(row.GetValueOrDefault("Scan Retention Time")) is { } rt) f.Rts.Add(rt);
            if (notch != "0") continue;
            if (Num(row.GetValueOrDefault("Mass Diff (ppm)")) is { } p) f.Prec.Add(p);
            foreach (Match m in IonPpm.Matches(row.GetValueOrDefault("Matched Ion Mass Diff (Ppm)") ?? ""))
                f.Frag.Add(double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
        }

        var metrics = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        var dists = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var (name, f) in per)
        {
            int total = f.Charges.Values.Sum();
            var m = new JsonObject();
            if (total > 0)
            {
                m["charge_1_frac"] = SearchMetrics.PyRound((double)f.Charges.GetValueOrDefault(1) / total, 4);
                m["charge_2_frac"] = SearchMetrics.PyRound((double)f.Charges.GetValueOrDefault(2) / total, 4);
                m["charge_3_frac"] = SearchMetrics.PyRound((double)f.Charges.GetValueOrDefault(3) / total, 4);
                m["charge_4plus_frac"] = SearchMetrics.PyRound((double)f.Charges.Where(kv => kv.Key >= 4).Sum(kv => kv.Value) / total, 4);
            }
            if (f.MissedN > 0) m["missed_cleavage_frac"] = SearchMetrics.PyRound((double)f.Missed / f.MissedN, 4);
            if (f.NotchN > 0) m["notch_frac"] = SearchMetrics.PyRound((double)f.Notch / f.NotchN, 4);
            if (f.ContamN > 0) m["contaminant_psm_share"] = SearchMetrics.PyRound((double)f.Contam / f.ContamN, 4);
            if (f.Prec.Count > 0)
            {
                m["precursor_ppm_median"] = SearchMetrics.PyRound(Median(f.Prec), 4);
                m["precursor_ppm_iqr"] = Iqr(f.Prec);
            }
            if (f.Frag.Count > 0)
            {
                m["fragment_ppm_median"] = SearchMetrics.PyRound(Median(f.Frag), 4);
                m["fragment_ppm_iqr"] = Iqr(f.Frag);
            }
            double? minutes = runMinutes.GetValueOrDefault(name);
            bool hasMinutes = minutes is { } mm && mm != 0;
            if (f.Rts.Count > 0 && hasMinutes) m["id_rt_coverage"] = IdRtCoverage(f.Rts, minutes!.Value);
            metrics[name] = m;
            var d = new JsonObject
            {
                ["precursor_ppm"] = Histogram(f.Prec, bins.EdgesFor("precursor_ppm", null)!),
                ["fragment_ppm"] = Histogram(f.Frag, bins.EdgesFor("fragment_ppm", null)!),
            };
            if (hasMinutes)
            {
                d["ids_over_rt"] = Histogram(f.Rts, bins.EdgesFor("ids_over_rt", minutes)!);
                d["run_minutes"] = minutes;
            }
            dists[name] = d;
        }
        support = per.ToDictionary(kv => kv.Key, kv => kv.Value.Support, StringComparer.Ordinal);
        return (metrics, dists);
    }

    /// <summary><c>msms_peaks</c> and <c>mbr_kept</c> per file through the ONE DEF-MBR-KEPT rule (<see cref="SearchMetrics.ClassifyPeak"/>).
    /// A file with any MSMS or MBR row gets both keys, so "no transfer survived" is 0, not "not measured".</summary>
    public static Dictionary<string, JsonObject> ParsePeaks(string path, double mbrFdrThreshold = SearchMetrics.MbrFdrThreshold)
    {
        var per = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        if (!File.Exists(path)) return per;
        foreach (var row in Tsv.Read(path))
        {
            var (kind, _) = SearchMetrics.ClassifyPeak(row, mbrFdrThreshold);
            if (kind == SearchMetrics.PeakKind.None) continue;
            string k = Stem(row.GetValueOrDefault("File Name"));
            if (!per.TryGetValue(k, out var f)) per[k] = f = new JsonObject { ["msms_peaks"] = 0, ["mbr_kept"] = 0 };
            if (kind == SearchMetrics.PeakKind.Msms) f["msms_peaks"] = f["msms_peaks"]!.GetValue<int>() + 1;
            else if (kind == SearchMetrics.PeakKind.MbrKept) f["mbr_kept"] = f["mbr_kept"]!.GetValue<int>() + 1;
        }
        return per;
    }

    /// <summary>What pass one of the protein-group table gives: null <see cref="Quantified"/> means not measurable.</summary>
    public sealed record ProteinGroupPass(int? Quantified, IReadOnlyDictionary<string, int> Present, JsonObject RunsPer,
        IReadOnlyDictionary<string, double> ContaminantIntensity, IReadOnlyList<string>? MultiFileSamples = null,
        IReadOnlySet<string>? Runs = null)
    {
        /// <summary>Whether the table has a column for this run alone (G27): only then is a run-grain metric measurable.</summary>
        public bool Measures(string run) => Runs is null || Runs.Contains(run);
    }

    /// <summary>
    /// Pass one: the dataset's quantified protein groups (not decoy, Protein QValue &lt;= 0.01, the DEF-PROTEINGROUP-1PCT
    /// predicate, which INCLUDES contaminants), the files each is present in by the <c>_msms</c> variant (SpectralCount_ &gt; 0,
    /// the file identified it itself; the <c>_any</c> variant would depend on the other files through MBR), and the per-file
    /// contaminant intensity fraction (QuantProject DEF-QC-9 v3.5, run grain, same filter). No SpectralCount_ columns:
    /// not measurable, so everything is empty rather than a quantified count of zero.
    /// <para>A group is quantified when ANY SpectralCount_ column has it, a sample spanning several files included: seen in
    /// a sample is seen in at least one run. The runs-per-group histogram counts runs, so it is empty (not measurable) once
    /// any sample spans several files. Before qc 016 both were counted over the single-file columns alone, as if
    /// those were the whole table: PXD051203, 39 runs and 19 multi-run samples, read 236 groups, all {"1": 236}.</para>
    /// </summary>
    public static ProteinGroupPass ParseProteinGroups(string path)
    {
        var empty = new ProteinGroupPass(null, new Dictionary<string, int>(), new JsonObject(), new Dictionary<string, double>());
        if (!File.Exists(path)) return empty;
        var fields = Tsv.Header(path);
        // G27: with a design the columns are samples; each is mapped to its one file, or left out when it spans several.
        var columns = ProteinGroupColumns.ForTable(path);
        List<(string c, string)> Runs(string prefix) => fields.Where(c => c.StartsWith(prefix, StringComparison.Ordinal))
            .Select(c => (c, f: columns.FileOf(c[prefix.Length..]))).Where(x => x.f is not null).Select(x => (x.c, Stem(x.f))).ToList();
        var everyCount = fields.Where(c => c.StartsWith("SpectralCount_", StringComparison.Ordinal)).ToList();
        var counts = Runs("SpectralCount_");
        var inten = Runs("Intensity_");
        if (everyCount.Count == 0) return empty;
        bool runGrain = counts.Count == everyCount.Count;
        var present = new Dictionary<string, int>(StringComparer.Ordinal);
        var runsPer = new SortedDictionary<int, int>();
        var contamInt = new Dictionary<string, double>(StringComparer.Ordinal);
        var totalInt = new Dictionary<string, double>(StringComparer.Ordinal);
        int quantified = 0;
        foreach (var row in Tsv.Read(path))
        {
            string td = (row.GetValueOrDefault("Protein Decoy/Contaminant/Target") ?? "").Trim().ToUpperInvariant();
            if (td.StartsWith('D')) continue;
            if (Num(row.GetValueOrDefault("Protein QValue")) is not { } q || q > 0.01) continue;
            // A not-quantified cell is BLANK at MM 1.1.9+, not 0: it reads as absent and contributes nothing.
            foreach (var (c, f) in inten)
            {
                if (Num(row.GetValueOrDefault(c)) is not { } v || v <= 0) continue;
                totalInt[f] = totalInt.GetValueOrDefault(f) + v;
                if (td == "C") contamInt[f] = contamInt.GetValueOrDefault(f) + v;
            }
            if (!everyCount.Any(c => (Num(row.GetValueOrDefault(c)) ?? 0) > 0)) continue;
            quantified++;
            var hits = counts.Where(x => (Num(row.GetValueOrDefault(x.c)) ?? 0) > 0).Select(x => x.Item2).ToList();
            if (runGrain) runsPer[hits.Count] = runsPer.GetValueOrDefault(hits.Count) + 1;
            foreach (string f in hits) present[f] = present.GetValueOrDefault(f) + 1;
        }
        var contam = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (f, t) in totalInt)
            if (t > 0) contam[f] = SearchMetrics.PyRound(contamInt.GetValueOrDefault(f) / t, 4);
        var rp = new JsonObject();
        foreach (var (k, v) in runsPer) rp[k.ToString(CultureInfo.InvariantCulture)] = v;
        return new ProteinGroupPass(quantified, present, rp, contam, columns.MultiFileSamples,
            counts.Select(x => x.Item2).ToHashSet(StringComparer.Ordinal));
    }

    // ------------------------------------------------------------------ the payload

    /// <summary>
    /// Builds the payload for one dataset. <paramref name="searchDir"/> holds <c>mm/Task*SearchTask</c>;
    /// <paramref name="qcDir"/> holds <c>qc_report.json</c> (its <c>run_minutes</c>, and the <c>fail_reasons</c> that say
    /// why an excluded file was left out). <paramref name="excludedReason"/> is the search's <c>excluded_files.reason</c>,
    /// used for an excluded file the QC report gives no reason for.
    /// </summary>
    /// <param name="schema"><see cref="Schema"/> (/2, the default) or <see cref="SchemaV1"/>. A payload is built as one or the
    /// other, never mixed: whole-search counts never go out under /1.</param>
    public static QcPayloadResult Build(string searchDir, string qcDir, string accession, string runLabel,
        string? metamorpheusVersion, QcBins bins, IEnumerable<string>? extraNotes = null, IEnumerable<string>? excludedFiles = null,
        string? excludedReason = null, string schema = Schema)
    {
        if (string.IsNullOrEmpty(accession)) throw new ArgumentException("an accession is required: an unnamed payload is useless once two datasets exist");
        if (schema != Schema && schema != SchemaV1) throw new ArgumentException($"no such payload schema: {schema}", nameof(schema));
        bool v2 = schema == Schema;
        string mm = Path.Combine(searchDir, "mm");
        // Decision 0072: a DIA search's folder is its own (DiaPayload); DDA's Task*SearchTask never means it.
        string? diaTask = DiaSearch.TaskFolder(mm);
        string task = diaTask ?? DiaSearch.DdaTaskFolders(mm).OrderBy(x => x, StringComparer.Ordinal).LastOrDefault()
                      ?? throw new InvalidDataException($"no Task*SearchTask under {mm}: the search has not run");
        string qcReport = Path.Combine(qcDir, "qc_report.json");
        if (!File.Exists(qcReport)) throw new InvalidDataException($"no QC report at {qcReport}: it carries run_minutes");
        var report = JsonNode.Parse(File.ReadAllText(qcReport, Encoding.UTF8))!.AsObject();
        var runMinutes = new Dictionary<string, double?>(StringComparer.Ordinal);
        var failReasons = new Dictionary<string, string>(StringComparer.Ordinal);
        var qcMs2 = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (k, v) in report)
        {
            runMinutes[Stem(k)] = v?["run_minutes"] is JsonValue jv && jv.TryGetValue<double>(out double rm) ? rm : null;
            if (v?["ms2"] is JsonValue mv && mv.TryGetValue<int>(out int ms2Count)) qcMs2[Stem(k)] = ms2Count;
            if (v?["fail_reasons"] is JsonArray fr && fr.Select(x => x?.GetValue<string>()).OfType<string>().ToList() is { Count: > 0 } why)
                failReasons[Stem(k)] = string.Join(", ", why);
        }
        var excluded = (excludedFiles ?? Array.Empty<string>()).Select(Stem).ToHashSet(StringComparer.Ordinal);
        if (diaTask is not null)
            return DiaPayload(diaTask, searchDir, schema, accession, runLabel, metamorpheusVersion, runMinutes.Keys, qcMs2, failReasons, excluded, excludedReason, extraNotes);

        string results = Path.Combine(task, "results.txt");
        var counts = ParseResultsTxt(results);
        var datasetCounts = ParseDatasetCounts(results);
        var calib = ParseCalibration(Path.Combine(mm, "Task1CalibrationTask"));
        // /2 counts under the search's own filter; /1 stays the port of aging's builder.
        string psmTable = Path.Combine(task, "AllPSMs.psmtsv");
        OnePercentRule RuleAt(string level) => v2 ? RuleOf(results, metamorpheusVersion, level, () => PepIsUsable(psmTable)) : OnePercentRule.QValueAndNotch;
        var rule = RuleAt("PSMs");
        var (psmMetrics, dists) = ParsePsms(psmTable, runMinutes, bins, out var support, rule);
        string provFile = Path.Combine(searchDir, "provenance.json");
        var searchProvenance = File.Exists(provFile) ? JsonNode.Parse(File.ReadAllText(provFile, Encoding.UTF8)) : null;
        // Kept transfers at the threshold the search ran with, as its provenance records it (and dataRepo reads it)
        var peaks = ParsePeaks(Path.Combine(task, "AllQuantifiedPeaks.tsv"),
            searchProvenance?["mbr"]?["mbr_fdr_threshold"]?.GetValue<double>() ?? SearchMetrics.MbrFdrThreshold);
        var pg = ParseProteinGroups(Path.Combine(task, "AllQuantifiedProteinGroups.tsv"));
        // /2: the whole search's 1% peptide and group sets, each run's share of them taken from its own 1% PSMs.
        var peptideSet = v2 ? ParsePeptideSet(Path.Combine(task, "AllPeptides.psmtsv"), RuleAt("peptides")) : null;
        string? groupTable = v2 ? ProteinGroupTable(task) : null;
        var groups = groupTable is null ? null : ParseProteinGroupPeptides(groupTable);
        var groupsByPeptide = groups is null ? null : IndexGroups(groups);

        var names = new SortedSet<string>(counts.Keys, StringComparer.Ordinal);
        names.UnionWith(psmMetrics.Keys);
        names.UnionWith(runMinutes.Keys);
        var files = new JsonArray();
        foreach (string name in names)
        {
            var m = new JsonObject();
            void Merge(JsonObject? src)
            {
                if (src is null) return;
                foreach (var (k, v) in src) m[k] = v?.DeepClone();
            }
            if (v2)
            {
                // ms2_scans (aging:DEF-MS2): MetaMorpheus's per-file results.txt line when the search wrote one, else the
                // spectra QC's MS2 count for a searched file. The same count, scans with MS order 2: equal on all 858 files
                // of the 24 deposits searched 2026-10-29 to 11-05. A search without WriteIndividualFiles (label-free-dda@14)
                // has no per-file line. The three counts are the whole search's.
                if (counts.GetValueOrDefault(name)?["ms2_scans"] is { } ms2) m["ms2_scans"] = ms2.DeepClone();
                else if (!excluded.Contains(name) && qcMs2.TryGetValue(name, out int qcCount)) m["ms2_scans"] = qcCount;
                if (!excluded.Contains(name)) Merge(RunCounts(support.GetValueOrDefault(name), peptideSet, groups, groupsByPeptide));
            }
            else Merge(counts.GetValueOrDefault(name));
            Merge(calib.GetValueOrDefault(name) ?? new JsonObject { ["calibration_ok"] = false });
            Merge(psmMetrics.GetValueOrDefault(name));
            Merge(peaks.GetValueOrDefault(name));
            // Pass two: per-file metrics that needed the dataset first. Omitted, never zeroed, when not measurable.
            if (pg.Quantified is int qn and > 0 && pg.Measures(name))
                m["pg_missing_frac_msms"] = SearchMetrics.PyRound((double)(qn - pg.Present.GetValueOrDefault(name)) / qn, 4);
            if (pg.ContaminantIntensity.TryGetValue(name, out double ci)) m["contaminant_intensity_frac"] = ci;
            var entry = new JsonObject { ["file"] = name, ["metrics"] = m, ["distributions"] = dists.GetValueOrDefault(name)?.DeepClone() ?? new JsonObject() };
            // qc D12 (qctemplates 0.2.0): a file left OUT of the search stays listed, with `excluded` set
            // to WHY, so it trips no gate, counts toward no dataset number, and the report gives the reason. qc's schema takes
            // a non-empty string; qc 001 said `true`, which the schema rejects (PXD014274, 2026-10-12). A file searched with
            // zero results is a real 0, never this.
            if (excluded.Contains(name)) entry["excluded"] = Excluded(name, failReasons, excludedReason);
            files.Add(entry);
        }

        string runVersion = rule == OnePercentRule.QValueAndNotch ? "v1" : "v2";
        var notes = new JsonArray
        {
            v2
                ? "One PSM population per file (qc-payload/2, qc D13). The psms / peptides / protein_groups counts and "
                  + "the PSM-derived metrics and distributions all describe the WHOLE-SEARCH 1% set restricted to the "
                  + $"file: target PSMs with {RuleText(rule)} at whole-search q "
                  + $"(pxreprise:DEF-PSM-1PCT-RUN {runVersion}), and the whole search's 1% peptides and protein groups those PSMs "
                  + $"support (pxreprise:DEF-PEPTIDE-1PCT-RUN, DEF-PROTEINGROUP-1PCT-RUN {runVersion}). One cutoff for every run: "
                  + "the PSM counts sum to the dataset's. ms2_scans is the file's MS2 scan count: MetaMorpheus's per-file "
                  + "line, else, when the search wrote none, the spectra QC's count of the same scans."
                : "Two PSM populations appear per file, on purpose (qc 010 QC-Q12). The psms / peptides / "
                  + "protein_groups counts are MetaMorpheus's per-file lines, each from an FDR recomputed on that "
                  + "file alone (the -RUN definitions). The PSM-derived metrics and distributions describe the "
                  + "WHOLE-SEARCH 1% set restricted to the file: QValue <= 0.01 and QValue Notch <= 0.01 at "
                  + "whole-search q, unambiguous notch (aging:DEF-PSM-1PCT-INFILE v1). Neither is a sum of the other.",
        };
        if (rule != OnePercentRule.QValueAndNotch)
            notes.Add("A PSM whose notch is ambiguous counts, as MetaMorpheus counts it, but notch_frac and the precursor and "
                + "fragment mass errors leave it out: no single notch is known for it. "
                + (ContaminantRule(rule) == OnePercentRule.QValueAndNotch
                    ? "contaminant_psm_share keeps its own population (aging:DEF-CONTAM-PSM-RUN v2: QValue <= 0.01 and QValue Notch <= 0.01, unambiguous notch)."
                    : "contaminant_psm_share is over the target and contaminant PSMs the same filter accepts (aging:DEF-CONTAM-PSM-RUN v3)."));
        if (v2 && peptideSet is null)
            notes.Add("peptides is NOT REPORTED per file: the search has no AllPeptides.psmtsv. Absent means not measured.");
        if (v2 && groups is null)
            notes.Add(groupTable is null
                ? "protein_groups is NOT REPORTED per file: the search wrote no protein-group table. Absent means not measured."
                : "protein_groups is NOT REPORTED per file: the protein-group table has no Unique Peptides and Shared "
                  + "Peptides columns. Absent means not measured.");
        notes.Add(pg.Quantified is > 0
            ? "pg_missing_frac_msms is DEF-QC-13's _msms variant (SpectralCount_ > 0). The _any variant "
              + "(pg_missing_frac) is not computed and is absent: MBR is on in every run, so an "
              + "intensity-based completeness for one file would depend on the other files in the run. "
              + "See mbr_kept for the transfer contribution."
            : "pg_missing_frac_msms is NOT REPORTED for this run: the protein-group table carries no "
              + "SpectralCount_ columns, so the _msms variant is not measurable. Absent means not "
              + "measured, not zero.");
        if (pg.MultiFileSamples is { Count: > 0 } multi)
            notes.Add("The protein-group table is labelled by sample (the experimental design), and "
                      + $"{multi.Count} sample(s) span several runs ({string.Join(", ", multi.Take(5))}): their runs have no "
                      + "pg_missing_frac_msms or contaminant_intensity_frac, because a sample's combined value is not a run's. "
                      + "Absent means not measurable, not zero. For the same reason runs_per_protein_group is empty: runs "
                      + "per group cannot be counted. protein_groups_quantified counts every sample, since a group seen in a "
                      + "sample was seen in at least one of its runs.");
        if (!bins.FromQc)
            notes.Add("Histogram bins came from a VENDORED copy of qc's canonical edges, because qctemplates "
                      + "is not installed here. The payload is valid and renders, but its figures may not line "
                      + "up bin-for-bin with reports built where qctemplates is installed.");
        foreach (string n in extraNotes ?? Array.Empty<string>()) notes.Add(n);

        var dm = datasetCounts.DeepClone().AsObject();
        dm["protein_groups_quantified"] = pg.Quantified;
        dm["runs_per_protein_group"] = pg.RunsPer.DeepClone();
        var dataset = new JsonObject
        {
            ["accession"] = accession,
            ["run_label"] = runLabel,
            ["search_engine"] = new JsonObject { ["name"] = "MetaMorpheus", ["version"] = metamorpheusVersion },
        };
        // Valid under /1 and /2. Written with /2 only, so a /1 payload stays the proven port of aging's builder.
        if (v2 && SearchDatabases(searchProvenance) is { Count: > 0 } dbs) dataset["search_databases"] = dbs;
        // The search's own filter, by the name results.txt prints (qc D17, qctemplates 0.5.0). A search that names none has no key.
        string? ownFilter = SearchSummary.Read(results, metamorpheusVersion) is { Psms1Pct: null, Filter: { } named } ? named : null;
        if (v2 && ownFilter is not null) dataset["identification_filter"] = new JsonObject { ["filter"] = ownFilter, ["threshold"] = 0.01 };
        dataset["notes"] = notes;
        var definitions = Definitions(schema);
        if (ownFilter is not null) NameCountsByFilter(definitions, schema);
        if (ContaminantRule(rule) != OnePercentRule.QValueAndNotch)
            definitions["contaminant_psm_share"] = Def("aging:DEF-CONTAM-PSM-RUN", "v3", "pipeline/docs/provenance.md");
        var payload = new JsonObject
        {
            ["schema"] = schema,
            ["dataset"] = dataset,
            ["files"] = files,
            ["definitions"] = definitions,
            ["dataset_metrics"] = dm,
        };
        return new QcPayloadResult(payload, files.Count, pg.Quantified);
    }

    /// <summary>qc D12: why a file was left out of the search, QC's reasons first.</summary>
    private static string Excluded(string name, IReadOnlyDictionary<string, string> failReasons, string? excludedReason) =>
        failReasons.TryGetValue(name, out string? why) ? $"qc: {why}"
        : string.IsNullOrWhiteSpace(excludedReason) ? "excluded from the search" : excludedReason;

    /// <summary>
    /// Decision 0072: a DIA search's payload. qc-payload's identification metrics and distributions are defined on PSMs, and
    /// a DIA precursor is not one, so none is written: a DIA count under a PSM key would pool with DDA's. Each run gets its
    /// MS2 scan count (aging:DEF-MS2, from the spectra QC) and <c>calibration_ok</c> from the DIA task's own line for it in
    /// <c>results.txt</c>: true for a run it calibrated and searched, false for one it skipped (dia 026). The DIA counts are
    /// in the search's provenance (<c>dia_precursors</c>).
    /// </summary>
    private static QcPayloadResult DiaPayload(string task, string searchDir, string schema, string accession, string runLabel,
        string? metamorpheusVersion, IEnumerable<string> qcRuns, IReadOnlyDictionary<string, int> qcMs2,
        IReadOnlyDictionary<string, string> failReasons, IReadOnlySet<string> excluded, string? excludedReason, IEnumerable<string>? extraNotes)
    {
        var dia = DiaSearch.ParseResults(File.ReadLines(Path.Combine(task, DiaSearch.Results)));
        var calibrated = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (string run in dia.Runs.Keys) calibrated[Stem(run)] = true;
        foreach (string run in dia.Skipped.Keys) calibrated[Stem(run)] = false;
        var names = new SortedSet<string>(qcRuns, StringComparer.Ordinal);
        names.UnionWith(calibrated.Keys);
        var files = new JsonArray();
        foreach (string name in names)
        {
            var m = new JsonObject();
            if (!excluded.Contains(name) && qcMs2.TryGetValue(name, out int ms2)) m["ms2_scans"] = ms2;
            if (calibrated.TryGetValue(name, out bool ok)) m["calibration_ok"] = ok;
            var entry = new JsonObject { ["file"] = name, ["metrics"] = m, ["distributions"] = new JsonObject() };
            if (excluded.Contains(name)) entry["excluded"] = Excluded(name, failReasons, excludedReason);
            files.Add(entry);
        }
        var notes = new JsonArray
        {
            "A DIA search (MetaMorpheus's DIA library search, PXReprise decision 0072). Its identifications are precursors "
            + "scored on co-eluting fragment traces, not PSMs, and this payload's identification metrics and distributions are "
            + "defined on PSMs, so none is reported: absent means not measured. ms2_scans is the spectra QC's count of the file's "
            + "MS2 scans. calibration_ok is the DIA task's own calibration of the run: true when it calibrated and searched the "
            + "run, false when it skipped it (results.txt names it). The search's precursor counts are in its provenance "
            + "(dia_precursors, pxreprise:DEF-DIA-PRECURSOR-1PCT).",
        };
        foreach (string n in extraNotes ?? Array.Empty<string>()) notes.Add(n);
        var dataset = new JsonObject
        {
            ["accession"] = accession,
            ["run_label"] = runLabel,
            ["search_engine"] = new JsonObject { ["name"] = "MetaMorpheus", ["version"] = metamorpheusVersion },
        };
        string provFile = Path.Combine(searchDir, "provenance.json");
        if (schema == Schema && File.Exists(provFile) && SearchDatabases(JsonNode.Parse(File.ReadAllText(provFile, Encoding.UTF8))) is { Count: > 0 } dbs)
            dataset["search_databases"] = dbs;
        dataset["notes"] = notes;
        var payload = new JsonObject
        {
            ["schema"] = schema,
            ["dataset"] = dataset,
            ["files"] = files,
            ["definitions"] = new JsonObject { ["ms2_scans"] = Definitions(schema)["ms2_scans"]!.DeepClone() },
            ["dataset_metrics"] = new JsonObject(),
        };
        return new QcPayloadResult(payload, files.Count, null);
    }
}

/// <summary>qc's own tool, run as a process: <c>&lt;python&gt; -m qctemplates validate|render</c>. qc owns it (it ships a pyproject.toml).</summary>
public static class QcTemplates
{
    public static (int Rc, string Output) Run(string python, IReadOnlyList<string> args, TimeSpan timeout)
    {
        var psi = new ProcessStartInfo(python)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        foreach (string a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"could not start {python}");
        p.StandardInput.Close();
        var so = p.StandardOutput.ReadToEndAsync();
        var se = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeout))
        {
            p.Kill(entireProcessTree: true);
            return (124, $"TIMEOUT after {timeout.TotalSeconds:0} s");
        }
        p.WaitForExit();
        string all = (so.Result + se.Result).Trim();
        return (p.ExitCode, all.Length > 2000 ? all[^2000..] : all);
    }
}
