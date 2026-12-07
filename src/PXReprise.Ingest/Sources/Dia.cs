using System.Globalization;
using PXReprise.Bundle;

namespace PXReprise.Ingest.Sources;

/// <summary>
/// A DIA library search's tables, as MetaMorpheus 1.1.16's <c>DiaLibrarySearch</c> task writes them: <c>AllDiaPrecursors.tsv</c>
/// (one row per run and precursor), <c>AllDiaPeptides.tsv</c> (one row per peptide) and <c>AllDiaProteinGroups.tsv</c> (schema
/// 0.0.18, dataRepo G158 (b)).
/// </summary>
/// <remarks>
/// <para>The task writes only the rows that pass its one threshold, <c>FilterThreshold</c>, on every q-value it computes
/// (<c>DiaLibrarySearchTask.cs:182</c> at tag 1.1.16, MetaMorpheus #2982), so the search's 1% rule is <see cref="RuleName"/>
/// and no row is filtered here. It computes no PEP and no notch, and writes no PSMs.</para>
/// <para>The per-run quantity is <c>Precursor Quantity</c> (QuantProject <c>DEF-DIA-PREC</c> v3.38). 1.1.16 writes no kind
/// (<c>Quantity State</c>), no floor and no MS1 quantity. A blank quantity is then read as <c>NotLooked</c>
/// (<c>DEF-DIA-KIND</c> v3.38) and stores no row, as an unmeasured LFQ intensity stores none. A file that fills any of those
/// columns is refused: the kinds have no column here yet, and storing such a file without them would drop what it says.</para>
/// </remarks>
public static class Dia
{
    public const string PrecursorFile = "AllDiaPrecursors.tsv";
    public const string PeptideFile = "AllDiaPeptides.tsv";
    public const string ProteinGroupFile = "AllDiaProteinGroups.tsv";

    /// <summary>The task's calibration tables: copied into the bundle as sources, with no table of their own.</summary>
    public static readonly IReadOnlyList<string> CalibrationFiles = ["DiaCalibrationSummary.tsv", "DiaIrtCalibration.tsv"];

    /// <summary>The <c>ConfidenceRule</c> of a DIA library search.</summary>
    public const string RuleName = "dia_q_value";

    /// <summary>The finding on a dataset whose operator left its protein groups out (the manifest's <c>leave_out</c>).</summary>
    public const string GroupsLeftOut = "protein_groups_left_out";

    /// <summary>The finding on a dataset whose search wrote no protein groups.</summary>
    public const string GroupsMissing = "dia_protein_groups_missing";

    /// <summary>The one threshold the ingest accepts: a search cut elsewhere would make its 1% rows something else.</summary>
    public const double Threshold = 0.01;

    /// <summary>QuantProject's definition of the per-run precursor quantity.</summary>
    public const string QuantityDefinitionId = "QuantProject:DEF-DIA-PREC";

    internal static readonly IReadOnlyList<string> PrecursorColumns =
    [
        "File Name", "Full Sequence", "Base Sequence", "Precursor Charge", "Precursor MZ", "Protein Accession",
        "Decoy/Contaminant/Target", "Score", "QValue_Precursor_Run", "QValue_Precursor_Global", "LibraryIrt", "ApexIrt",
        "ApexRtMin", "ApexScanNumber", "Precursor Quantity",
    ];

    /// <summary>The kind, floor and MS1 columns, read only to refuse a file that fills them.</summary>
    internal static readonly IReadOnlyList<string> KindColumns =
        ["Quantity State", "Quantity Floor", "MS1 Quantity", "MS1 Quantity State", "MS1 Quantity Floor"];

    internal static readonly IReadOnlyList<string> PeptideColumns =
        ["Full Sequence", "Base Sequence", "Protein Accession", "Decoy/Contaminant/Target", "QValue_Peptide_Global"];

    /// <summary>Whether the search folder holds a DIA library search's tables.</summary>
    public static bool Wrote(string resultsDir) => File.Exists(Path.Combine(resultsDir, PrecursorFile));

    /// <summary>What the precursor and peptide tables gave.</summary>
    public sealed class Reading
    {
        /// <summary>One <c>precursors</c> row per table row the ingest could key.</summary>
        public List<Row> Precursors { get; } = [];

        /// <summary>One <c>quant_values</c> row per filled <c>Precursor Quantity</c>.</summary>
        public List<Row> Quantities { get; } = [];

        /// <summary>One entry per distinct precursor (full sequence and charge), first row's cells, in the column names
        /// <see cref="Identifications"/> reads: <c>full_sequence</c>, <c>accession</c>, <c>q_value</c> (the global precursor
        /// q-value) and <c>decoy_contam_target</c>. Sites and peptidoforms are built from these.</summary>
        public Dictionary<string, List<object?>> DistinctPrecursors { get; } = NewColumns();

        /// <summary>The peptide table's rows in the same names, with no <c>q_value</c>: a peptide's q-value is not a precursor's.</summary>
        public Dictionary<string, List<object?>> Peptides { get; } = NewColumns();

        /// <summary>The lowest <c>QValue_Peptide_Global</c> per engine full sequence.</summary>
        public Dictionary<string, double> PeptideQByFullSequence { get; } = new(StringComparer.Ordinal);

        /// <summary>The writer's note lines above the header (<c># contaminants: assessed</c>), verbatim.</summary>
        public List<string> Notes { get; } = [];

        public long Rows { get; set; }
        public long PeptideRows { get; set; }
        public long BlankQuantities { get; set; }
        public long BlankAccessionRows { get; set; }
        public HashSet<string> BlankAccessionPrecursors { get; } = new(StringComparer.Ordinal);

        /// <summary>Rows whose full sequence gave no ProForma: not stored, and counted.</summary>
        public SortedDictionary<string, long> Unparsed { get; } = new(StringComparer.Ordinal);

        /// <summary>Quantities of one precursor in one run from two engine full sequences that resolve to one ProForma: none of
        /// them is stored, since one cannot be chosen.</summary>
        public long CollidingQuantities { get; set; }

        /// <summary>Precursor rows per run (the run's deposited stem), and distinct precursors overall.</summary>
        public SortedDictionary<string, long> RowsPerRun { get; } = new(StringComparer.Ordinal);
        public long DistinctPrecursorCount => DistinctPrecursors["full_sequence"].Count;
    }

    private static Dictionary<string, List<object?>> NewColumns() => new(StringComparer.Ordinal)
    {
        ["full_sequence"] = [], ["base_sequence"] = [], ["accession"] = [], ["q_value"] = [], ["decoy_contam_target"] = [],
    };

    /// <summary>Opens a DIA table: the lines above the header that start with <c>#</c> are the writer's notes, and every
    /// row is split on tabs (MetaMorpheus quotes nothing).</summary>
    internal static (List<string> Notes, List<string> Header, IEnumerable<string[]> Rows) Open(string path)
    {
        var notes = new List<string>();
        using (var reader = new StreamReader(path))
        {
            string? line;
            while ((line = reader.ReadLine()) is not null && line.StartsWith('#')) notes.Add(line);
            if (line is null) throw new IngestException($"{path}: no header line");
            var header = line.Split('\t').Select(c => c.Trim()).ToList();
            return (notes, header, File.ReadLines(path).Skip(notes.Count + 1).Where(l => l.Length > 0).Select(l => l.Split('\t')));
        }
    }

    private static Func<string[], string> Column(List<string> header, string name, string path)
    {
        var at = header.IndexOf(name);
        if (at < 0) throw new IngestException($"{path}: no `{name}` column. Its header is not MetaMorpheus 1.1.16's DIA header, which this ingest reads.");
        return cells => at < cells.Length ? cells[at].Trim() : "";
    }

    private static Func<string[], string>? OptionalColumn(List<string> header, string name)
    {
        var at = header.IndexOf(name);
        return at < 0 ? null : cells => at < cells.Length ? cells[at].Trim() : "";
    }

    internal static double? Number(string cell)
    {
        if (cell.Length == 0) return null;
        if (!double.TryParse(cell, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || !double.IsFinite(v)) return null;
        return v;
    }

    /// <summary>Reads <c>AllDiaPrecursors.tsv</c> and <c>AllDiaPeptides.tsv</c>.</summary>
    /// <exception cref="IngestException">A column this ingest reads is missing; a kind, floor or MS1 cell is filled; a filled
    /// quantity is not finite and above 0 (<c>DEF-DIA-KIND</c> v3.38); or a row names a run that is not this dataset's.</exception>
    public static Reading Read(string resultsDir, string datasetId, ProformaCache proforma, RunNameMap runNames, ReaderLog? log = null)
    {
        var reading = new Reading();
        var precursorPath = Path.Combine(resultsDir, PrecursorFile);
        var (notes, header, rows) = Open(precursorPath);
        reading.Notes.AddRange(notes);
        var file = Column(header, "File Name", precursorPath);
        var full = Column(header, "Full Sequence", precursorPath);
        var bases = Column(header, "Base Sequence", precursorPath);
        var charge = Column(header, "Precursor Charge", precursorPath);
        var mz = Column(header, "Precursor MZ", precursorPath);
        var accession = Column(header, "Protein Accession", precursorPath);
        var label = Column(header, "Decoy/Contaminant/Target", precursorPath);
        var score = Column(header, "Score", precursorPath);
        var qRun = Column(header, "QValue_Precursor_Run", precursorPath);
        var qGlobal = Column(header, "QValue_Precursor_Global", precursorPath);
        var libraryIrt = Column(header, "LibraryIrt", precursorPath);
        var apexIrt = Column(header, "ApexIrt", precursorPath);
        var apexRt = Column(header, "ApexRtMin", precursorPath);
        var apexScan = Column(header, "ApexScanNumber", precursorPath);
        var quantity = Column(header, "Precursor Quantity", precursorPath);
        var kinds = KindColumns.Select(c => (Name: c, Cell: OptionalColumn(header, c))).Where(c => c.Cell is not null).ToList();

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var stems = new Dictionary<string, string>(StringComparer.Ordinal);
        var quantityAt = new Dictionary<(string Assay, string Feature), int>();
        var colliding = new HashSet<int>();
        long line = notes.Count + 1;
        foreach (var cells in rows)
        {
            line++;
            reading.Rows++;
            foreach (var (name, cell) in kinds)
                if (cell!(cells).Length > 0)
                    throw new IngestException(
                        $"{precursorPath}, line {line}: `{name}` is filled ('{cell(cells)}'). MetaMorpheus 1.1.16 writes no quantity kind, "
                        + "floor or MS1 quantity, and this ingest has no column for them yet (QuantProject DEF-DIA-KIND, DEF-DIA-MS1): "
                        + "storing the file without them would drop what it says. A datarepo that stores them is needed.");
            var reported = file(cells);
            if (!stems.TryGetValue(reported, out var stem))
                stems[reported] = stem = RunStem(runNames, reported)
                    ?? throw new IngestException($"{precursorPath}, line {line}: `File Name` '{reported}' is not one of this dataset's runs.");
            var runId = $"{datasetId}:{stem}";
            var engine = full(cells);
            var parsed = proforma.Get(engine);
            if (string.IsNullOrEmpty(parsed.Proforma))
            {
                reading.Unparsed[engine] = reading.Unparsed.GetValueOrDefault(engine) + 1;
                continue;
            }
            var z = long.Parse(charge(cells), CultureInfo.InvariantCulture);
            var accessionCell = accession(cells);
            var accessions = accessionCell.Split('|').Select(a => a.Trim()).Where(a => a.Length > 0).Cast<object?>().ToList();
            var key = $"{engine}/{z}";
            if (accessions.Count == 0)
            {
                reading.BlankAccessionRows++;
                reading.BlankAccessionPrecursors.Add(key);
            }
            var global = Number(qGlobal(cells));
            var status = label(cells);
            if (seen.Add(key))
            {
                var d = reading.DistinctPrecursors;
                d["full_sequence"].Add(engine);
                d["base_sequence"].Add(bases(cells));
                d["accession"].Add(accessionCell);
                d["q_value"].Add(global);
                d["decoy_contam_target"].Add(status);
            }
            var precursorId = $"{datasetId}:{parsed.Proforma}/{z}";
            var scan = apexScan(cells);
            reading.Precursors.Add(new Row
            {
                ["precursor_id"] = precursorId,
                ["dataset_id"] = datasetId,
                ["run_id"] = runId,
                ["peptidoform_id"] = $"{datasetId}:{parsed.Proforma}",
                ["full_sequence"] = engine,
                ["base_sequence"] = bases(cells),
                ["precursor_charge"] = z,
                ["precursor_mz"] = Number(mz(cells)),
                ["protein_accessions"] = accessions,
                ["target_decoy"] = Identifications.TargetDecoy(status),
                ["score"] = Number(score(cells)),
                ["q_value_run"] = Number(qRun(cells)),
                ["q_value_global"] = global,
                ["library_irt"] = Number(libraryIrt(cells)),
                ["apex_irt"] = Number(apexIrt(cells)),
                ["apex_rt_min"] = Number(apexRt(cells)),
                ["apex_scan"] = scan.Length == 0 ? null : long.Parse(scan, CultureInfo.InvariantCulture),
            });
            reading.RowsPerRun[stem] = reading.RowsPerRun.GetValueOrDefault(stem) + 1;

            var quantityCell = quantity(cells);
            if (quantityCell.Length == 0)
            {
                reading.BlankQuantities++;
                continue;
            }
            if (!double.TryParse(quantityCell, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value) || value <= 0)
                throw new IngestException(
                    $"{precursorPath}, line {line}: `Precursor Quantity` is '{quantityCell}'. A filled DIA quantity must be finite and above 0 "
                    + "(QuantProject DEF-DIA-KIND v3.38); a blank is how the search says it has none.");
            var assay = $"{runId}:label_free";
            if (quantityAt.TryGetValue((assay, precursorId), out var earlier))
            {
                colliding.Add(earlier);
                colliding.Add(reading.Quantities.Count);
            }
            else quantityAt[(assay, precursorId)] = reading.Quantities.Count;
            reading.Quantities.Add(new Row
            {
                ["assay_id"] = assay,
                ["feature_type"] = "precursor",
                ["feature_id"] = precursorId,
                ["value"] = value,
                ["detection_type"] = null,
                ["pip_q_value"] = null,
                ["mbr_kept"] = null,
                ["definition_id"] = QuantityDefinitionId,
            });
        }
        log?.Record(precursorPath, "datarepo-dia", reading.Rows, null);
        if (colliding.Count > 0)
        {
            reading.CollidingQuantities = colliding.Count;
            var kept = reading.Quantities.Where((_, i) => !colliding.Contains(i)).ToList();
            reading.Quantities.Clear();
            reading.Quantities.AddRange(kept);
        }

        var peptidePath = Path.Combine(resultsDir, PeptideFile);
        if (File.Exists(peptidePath))
        {
            var (_, pHeader, pRows) = Open(peptidePath);
            var pFull = Column(pHeader, "Full Sequence", peptidePath);
            var pBase = Column(pHeader, "Base Sequence", peptidePath);
            var pAccession = Column(pHeader, "Protein Accession", peptidePath);
            var pLabel = Column(pHeader, "Decoy/Contaminant/Target", peptidePath);
            var pQ = Column(pHeader, "QValue_Peptide_Global", peptidePath);
            foreach (var cells in pRows)
            {
                reading.PeptideRows++;
                var engine = pFull(cells);
                var p = reading.Peptides;
                p["full_sequence"].Add(engine);
                p["base_sequence"].Add(pBase(cells));
                p["accession"].Add(pAccession(cells));
                p["q_value"].Add(null);
                p["decoy_contam_target"].Add(pLabel(cells));
                if (Number(pQ(cells)) is { } q && (!reading.PeptideQByFullSequence.TryGetValue(engine, out var best) || q < best))
                    reading.PeptideQByFullSequence[engine] = q;
            }
            log?.Record(peptidePath, "datarepo-dia", reading.PeptideRows, null);
        }
        return reading;
    }

    /// <summary>The deposited run a DIA table's <c>File Name</c> names. The DIA task writes the spectra file's name with its
    /// extension (<c>X.raw</c>), where a psmtsv read by mzLib gives it without, so the name is resolved without it, once.</summary>
    public static string? RunStem(RunNameMap runNames, string reported) => runNames.Resolve(Path.GetFileNameWithoutExtension(reported));

    /// <summary>The peptidoforms of a DIA search, from both tables: every precursor that passed, and every peptide.</summary>
    /// <remarks>Built by <see cref="Identifications.PeptidoformRows"/> over the distinct precursors first (each with its global
    /// q-value) and then the peptide rows (with none), so <c>best_q_value</c> is the lowest global precursor q-value. Then
    /// <c>peptide_q_value</c> is the lowest peptide q-value of the peptidoform's engine full sequences, and the DDA columns the
    /// search has nothing for are NULL.</remarks>
    public static List<Row> PeptidoformRows(Reading reading, string datasetId, ProformaCache proforma, IReadOnlySet<string> proteinGroups)
    {
        var columns = NewColumns();
        foreach (var source in new[] { reading.DistinctPrecursors, reading.Peptides })
            foreach (var (name, values) in source)
                columns[name].AddRange(values);
        var rows = Identifications.PeptidoformRows(columns, datasetId, proforma, new Dictionary<string, long>(), proteinGroups, pepQValue: true);
        foreach (var row in rows)
        {
            double? q = null;
            foreach (var engine in (List<object?>)row["engine_full_sequences"]!)
                if (reading.PeptideQByFullSequence.TryGetValue((string)engine!, out var v) && (q is null || v < q)) q = v;
            row["peptide_q_value"] = q;
            row["n_psms"] = null;
            row["best_q_value_notch"] = null;
            row["best_pep"] = null;
            row["best_pep_q_value"] = null;
        }
        return rows;
    }

    /// <summary>The sites of a DIA search: from its distinct precursors at a global q-value at or below 0.01, placed where the
    /// library entry put the modification (the search does not localize).</summary>
    public static List<Row> PtmSiteRows(Reading reading, string datasetId, ProformaCache proforma, ProteinSequences sequences,
        OrderedDictionary<string, long> unplaced)
    {
        var rows = Identifications.PtmSiteRows(reading.DistinctPrecursors, datasetId, proforma, sequences, unplaced, Threshold);
        foreach (var row in rows)
        {
            row["n_psms"] = null;
            row["best_ambiguity_level"] = null;
        }
        return rows;
    }

    /// <summary>The search's <c>FilterThreshold</c>, from its task file; null when no task file names one.</summary>
    public static double? FilterThreshold(IEnumerable<string> taskFiles)
    {
        foreach (var path in taskFiles)
            foreach (var line in File.ReadLines(path))
            {
                var t = line.Trim();
                if (!t.StartsWith("FilterThreshold", StringComparison.Ordinal)) continue;
                var eq = t.IndexOf('=');
                if (eq > 0 && double.TryParse(t[(eq + 1)..].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return v;
            }
        return null;
    }
}
