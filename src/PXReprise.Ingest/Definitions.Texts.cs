// Transcribed by a one-time script from src/datarepo/definitions.py (branch wip/d37-g81-python, which is
// master's 0.32.0 definitions plus D37's ten pxreprise: twins). The texts are the owners', word for word.
// From here on this file is the source: edit it, never regenerate it.
namespace PXReprise.Ingest;

public static partial class Definitions
{
    public static readonly Def Psm1pct = new(
        "aging:DEF-PSM-1PCT", "v1", "aging",
        "Target PSMs at 1% FDR, as MetaMorpheus's results.txt summary line reports them: 'All target PSMs with q-value <= 0.01'. Target PSMs only. This is the canonical PSM count. Four conditions, all required (aging thread 011): Decoy/Contaminant/Target == 'T', QValue <= 0.01, QValue Notch <= 0.01, and notch_ambiguous == false (aging:DEF-PSM-NOTCH-AMBIGUOUS). The fourth is not inferable from the written file alone, which is why a count taken without it comes out high.");

    public static readonly Def NotchAmbiguous = new(
        "aging:DEF-PSM-NOTCH-AMBIGUOUS", "v1", "aging",
        "A PSM is notch-ambiguous when the Notch cell of AllPSMs.psmtsv contains a '|' separator, i.e. MetaMorpheus wrote more than one notch hypothesis for the match. For such a PSM, SpectralMatch.ResolveAllAmbiguities leaves the in-memory PsmFdrInfo.QValueNotch unresolved at > 1, while PsmTsvWriter.AddMatchScoreData writes the MINIMUM notch q-value across hypotheses. The written 'QValue Notch' can therefore pass a threshold the counted one fails, which is why aging:DEF-PSM-1PCT needs this condition as well as the two q-values.");

    public static readonly Def PsmFdrEngine = new(
        "aging:DEF-PSM-FDRENGINE", "v1", "aging",
        "PSMs within 1% FDR as MetaMorpheus's FDR engine logs them. Higher than DEF-PSM-1PCT; it appears to include contaminant PSMs. In aging-provenance/2 and earlier this is the number stored as id_rate.psms_1pct, which is why the provenance field name cannot be trusted alone.");

    public static readonly Def IdRate = new(
        "aging:DEF-ID-RATE", "v1", "aging",
        "Identified fraction of MS2 spectra, as the pipeline records it in provenance id_rate.rate: the stage's PSM count over the MS2 count. Which PSM count it uses follows the provenance schema version (DEF-PSM-FDRENGINE in /2 and earlier).");

    public static readonly Def Mbr = new(
        "QuantProject:DEF-QC-MBR", "v1", "QuantProject",
        "Match-between-runs quality block as the pipeline records it: rows attempted, rows kept at the MBR FDR threshold, MS/MS-anchored peaks, and the kept-over-MSMS ratio. Copied from the provenance record that names this definition.");

    public static readonly Def PeptideIntensity = new(
        "QuantProject:DEF-PEP-INT", "v1", "QuantProject",
        "DEF-PEP-INT \u2014 `Intensity_<file>`. Unit: one peptide in one spectra file (`<file>` is the file name without its extension). Value: the intensity of the most intense peak kept for that peptide in that file. It's the maximum over peaks, not a sum (`FlashLFQResults.cs:191`). A peak's intensity is its apex isotopic envelope: the single MS1 scan, in a single charge state, where the envelope's summed isotope intensity is highest (`ChromatographicPeak.cs:85-93`). It is not an area under the elution curve, because MetaMorpheus leaves FlashLFQ's `Integrate` off. Normalization: with `Normalize` off (the default), this is the raw value. Which peaks count: MS/MS-identified peaks, plus MBR peaks that pass `DEF-MBR-KEPT`. Nothing else. 0 means \"no value\". It can mean not detected, identified but without a quantifiable peak, or shared with another peptide (see `DEF-PEP-DT`). Read 0 as NA, never as a measured zero. Grain and unit (v3.5): intensity, arbitrary units, apex isotopic envelope (not an area); one value per peptide \u00d7 spectra file; without a design: file; with an LFQ design: file, one column per raw file, fractions not summed (mzLib `FlashLFQ/Peptide.cs:78`). [dataRepo stores no row for a 0, so every stored value is a measurement.] [Source: QuantProject design/DATA-DEFINITIONS.md at f4bb910, definitions v3.5.]");

    public static readonly Def ProteinIntensity = new(
        "QuantProject:DEF-PROT-INT", "v1 as corrected by v3.3", "QuantProject",
        "DEF-PROT-INT \u2014 `Intensity_<file>` in `AllQuantifiedProteinGroups.tsv`. Two bullets below are CORRECTED by v3.3. At 1.1.9+ the not-quantified cell is blank, not `0` (`DEF-PROT-ENCODING`); and with a design the fractions of one sample do not share a value \u2014 one file carries it and the rest are 0 (`FlashLFQResults.cs:609`). The rest stands. Method: FlashLFQ's median polish over the protein group's peptides (`FlashLFQResults.cs:407`, unchanged at 1.0.591). It isn't a sum and it isn't top-3. Which peptides count: only peptides unique to the group (`UseSharedPeptidesForLFQ` = false by default), and only those with an unambiguous quantification. Unit: one sample, i.e. one (condition, biological replicate). Without a design file each file is its own sample. With a design, fractions of one sample share a value. 0 means no value. Read it as NA. Grain and unit (v3.5): intensity, arbitrary units, median polish; one value per protein group \u00d7 sample group; without a design: file; with an LFQ design: (condition, biological replicate), one fraction's column carries the value, the others are 0 (v3.3); TMT: file \u00d7 channel. The protein table is written unfiltered (decoys, contaminants, groups above 1% FDR); a statistic over it needs `DEF-PROTSET-1PCT` first. [dataRepo stores no row for a blank or a 0, so every stored value is a measurement.] [Source: QuantProject design/DATA-DEFINITIONS.md at f4bb910, definitions v3.5.]");

    public static readonly Def ProteinSpectralCount = new(
        "QuantProject:DEF-PROT-SPC", "v3.5", "QuantProject",
        "DEF-PROT-SPC \u2014 `SpectralCount_<label>` in `AllQuantifiedProteinGroups.tsv` (and `AllProteinGroups.tsv`). Value: the number of distinct PSMs assigned to the protein group, in the files of that sample group. An integer. Which PSMs: those passing the search's PSM-level q-value filter (`filterAtPeptideLevel: false`, high-q PSMs excluded; `ProteinScoringAndFdrEngine.cs:62-66`) whose best-matching peptides include any peptide of the group (`:67-87`). Shared peptides count. A PSM matching a peptide shared by two groups counts in both. This is the opposite of `DEF-PROT-INT`, which uses unique peptides only. The two columns of one block do not describe the same evidence, and a ratio of intensity to spectral count mixes them. Modified forms: with `ModPeptidesAreDifferent` off (the default, `SearchParameters.cs:22`) a PSM needs only a resolved base sequence, so a PSM whose modification is ambiguous still counts. 0 is a real zero here: no qualifying PSM in that sample group. Unlike an intensity cell, it is a measurement. Grain: summed over a sample group's fractions and technical replicates. Grain and unit (v3.5): count of PSMs, dimensionless integer; one value per protein group \u00d7 sample group; without a design: file; with an LFQ design: (condition, biological replicate), fractions and technical replicates summed; TMT: file -- every channel of a file carries the same value, written once per file. [dataRepo stores a 0 as a row with value 0, because it is a measurement.] [Source: QuantProject design/DATA-DEFINITIONS.md at f4bb910, definitions v3.5.]");

    public static readonly Def Occupancy = new(
        "QuantProject:DEF-OCC-CELL", "v3.2", "QuantProject",
        "DEF-OCC-CELL (v3, grammar superseded by v3.2) with DEF-OCC-COUNT, DEF-OCC-INT, DEF-OCC-PSMS, DEF-OCC-ABSENT, DEF-OCC-INT-ZERO, DEF-OCC-COUNTONLY, DEF-OCC-KEY, DEF-OCC-ACCESSION, DEF-OCC-GROUPING and DEF-OCC-MINIMUM. Cells: `CountOccupancy_<label>` and `IntensityOccupancy_<label>` of the protein-group table, one entry `pos{p}[{mod},info:fraction={f}({numerator}/{denominator})]` per (position, modification), `;` within a protein, `|` between proteins; a protein with no entry is skipped with no placeholder, so the `|` segments are a SUBSEQUENCE of the accession column and cannot be zipped with it by index. `p` is 1-based in that accession's own sequence, 0 for the protein N-terminus, Length + 1 for the C-terminus. <label> is the sample group; with no design each raw file is its own group, so every denominator is a single-injection denominator. Evidence (DEF-OCC-PSMS): the group's PSMs passing the PSM-level q-value filter (default 0.01), in the group's files; modification types `Common Variable` and `Common Fixed` are excluded, and so are peptide-terminal modifications; an ambiguous PSM counts in the denominator of every position its base sequence covers and marks no site. Count (DEF-OCC-COUNT): numerator = PSMs whose resolved form carries the modification at the position; denominator = PSMs covering the position. The integers are exact; the fraction is written to 2 decimals. Written for every site with at least one modified PSM. Intensity (DEF-OCC-INT): the same sums weighted by each PSM's intensity share (a peptidoform's DEF-PEP-INT apex intensity in that file, split over its PSMs there). MBR transfers do not enter. The fraction is written to 4 decimals and is authoritative; the pair is rounded to 4 significant figures. Written only when the denominator > 0; not computed for TMT or SILAC. States (DEF-OCC-COUNTONLY): quantified (both entries, intensity numerator > 0); floor (intensity entry 0.0000 with numerator 0: modified form identified, never quantified -- censored, not a zero, DEF-OCC-INT-ZERO); count-only (count entry, no intensity entry: nothing covering the site was quantified); absent (no entry: no modified form seen -- NA, never 0, DEF-OCC-ABSENT). No minimum evidence is applied by the writer; N = 5 covering PSMs is the recommended reporting floor (DEF-OCC-MINIMUM). No uncertainty is reported. [dataRepo resolves each `|` segment to its accession against the searched sequence, maps `p` to `ptm_sites` coordinates, and stores both bases, both halves of each cell and the state.] [Source: QuantProject design/DATA-DEFINITIONS.md at f4bb910, definitions v3.5.]");

    public static readonly Def PeptideCount1pct = new(
        "aging:DEF-PEPTIDE-1PCT", "v1", "aging",
        "Target peptides at 1% FDR: results.txt line 'All target peptides with q-value <= 0.01'. From AllPeptides.psmtsv: Decoy/Contaminant/Target == 'T', QValue <= 0.01, QValue Notch <= 0.01. MetaMorpheus computes it at peptide-level FDR, collapsing to one row per full sequence (lowest PEP). Verified on PXD036557: 5,541. No ambiguous-notch rows survive the collapse, so aging:DEF-PSM-NOTCH-AMBIGUOUS does not bite here.");

    public static readonly Def ProteinGroupCount1pct = new(
        "aging:DEF-PROTEINGROUP-1PCT", "v1", "aging",
        "Target protein groups at 1% FDR: results.txt line 'All target protein groups with q-value <= 0.01 (1% FDR)'. The predicate is Protein QValue <= 0.01 && !IsDecoy, so contaminant groups ARE counted -- unlike the PSM and peptide lines, which exclude them. Verified on PXD036557: 1,652 not-decoy against 1,623 strictly 'T'.");

    public static readonly Def Ms2Count = new(
        "aging:DEF-MS2", "v1", "aging",
        "MS2 scans in the run's raw files, counted by aging's QC stage from pymzlib.readers.read_spectra (scans with MS level 2), summed over files. Verified against MetaMorpheus's own 'All MS2 Scans' line on PXD036557: both 266,402.");

    public static readonly Def RunMinutes = new(
        "aging:DEF-RUN-MINUTES", "v1", "aging",
        "Acquisition length of one raw file: the maximum retention time over all its scans, in minutes, rounded to 2 dp. On PXD036557 all 18 files report 180.0, checked at full precision on two of them (180.00184 and 179.99996 min), so an identical value across files is a real method length rather than a rounding artefact or a default.");

    public static readonly Def PrecursorCount = new(
        "aging:DEF-PRECURSORS", "v1", "aging",
        "results.txt line 'All Precursors': the precursor envelopes MetaMorpheus deconvoluted from the MS2 scans, which is more than one per scan (495,127 over 266,402 scans on PXD036557). It is NOT a count of scans, and it is not a count of distinct species.");

    public static readonly Def ContamPsmShare = new(
        "aging:DEF-CONTAM-PSM", "v1", "aging",
        "Contaminant share of the identifications in a dataset: contaminant PSMs over (target + contaminant) PSMs, over the whole dataset. An identification-level share, so it says how much of the evidence came from the contaminant database, not how much of the signal did -- QuantProject:DEF-QC-9 is the intensity-level answer and the two differ by several fold.");

    public static readonly Def ContamIntensityShare = new(
        "QuantProject:DEF-QC-9", "v2", "QuantProject",
        "Contaminant share of the measured intensity in ONE raw file: summed intensity of contaminant features over summed intensity of all features. It is defined per file, and aggregating it to a dataset hides real structure: on PXD036557 the per-file values run 2.6% to 18.9% and are grouped by cell line, which is serum carryover differing sevenfold inside one experiment (aging thread 014).");

    public static readonly Def PxrPsm1pct = new(
        "pxreprise:DEF-PSM-1PCT", "v1", "PXReprise",
        "**Grain:** dataset.\n\nTarget PSMs at 1% FDR, as MetaMorpheus's `results.txt` summary line reports them: `All target PSMs with q-value <= 0.01`. Target PSMs only; contaminants are excluded. This is the canonical PSM count. Reproducing it from `AllPSMs.psmtsv` needs four conditions, all of them required: `Decoy/Contaminant/Target` is exactly `T`; `QValue <= 0.01`; `QValue Notch <= 0.01`; and the PSM is not notch-ambiguous (`pxreprise:DEF-PSM-NOTCH-AMBIGUOUS`). Even then the reproduction is an approximation, not the definition. `QValue` is printed to six decimals, so a true q-value just above 0.01 prints as `0.010000` and passes a file-side test that MetaMorpheus's own count rejects. No file-side predicate can reproduce a count whose threshold coincides with a printable value. The canonical number is always the one MetaMorpheus prints. A consumer that selects rows with the predicate should expect a small disagreement in either direction (measured: 0, -14 and -6 PSMs on three datasets), and report it rather than reconcile it away. [Source: PXReprise DEFINITIONS.md at smith-chem-wisc/PXReprise 1ac199e7e40eab638c74b5c6cb6aa7acb596dadd.]");

    public static readonly Def PxrNotchAmbiguous = new(
        "pxreprise:DEF-PSM-NOTCH-AMBIGUOUS", "v1", "PXReprise",
        "**Grain:** PSM.\n\nA PSM is notch-ambiguous when the `Notch` cell of `AllPSMs.psmtsv` contains a `|` separator, that is, when MetaMorpheus wrote more than one notch hypothesis for the match. For such a PSM, `SpectralMatch.ResolveAllAmbiguities` leaves the in-memory `PsmFdrInfo.QValueNotch` unresolved at a value above 1, while `PsmTsvWriter.AddMatchScoreData` writes the **minimum** notch q-value across the hypotheses. The written `QValue Notch` can therefore pass a threshold that the counted one fails. That is why `pxreprise:DEF-PSM-1PCT` needs this condition as well as the two q-values. [Source: PXReprise DEFINITIONS.md at smith-chem-wisc/PXReprise 1ac199e7e40eab638c74b5c6cb6aa7acb596dadd.]");

    public static readonly Def PxrPsmFdrEngine = new(
        "pxreprise:DEF-PSM-FDRENGINE", "v1", "PXReprise",
        "**Grain:** dataset.\n\nPSMs within 1% FDR, as MetaMorpheus's FDR engine logs them: the first `PSMs within 1% FDR: <n>` line. It is higher than `pxreprise:DEF-PSM-1PCT` and appears to include contaminant PSMs. It is recorded for comparison and never reported. In aging's provenance schema `/2` and earlier, this was the number stored as `id_rate.psms_1pct`. So that field name cannot be trusted without the record's schema version. [Source: PXReprise DEFINITIONS.md at smith-chem-wisc/PXReprise 1ac199e7e40eab638c74b5c6cb6aa7acb596dadd.]");

    public static readonly Def PxrPeptideCount1pct = new(
        "pxreprise:DEF-PEPTIDE-1PCT", "v1", "PXReprise",
        "**Grain:** dataset.\n\nTarget peptides at 1% FDR: the `results.txt` line `All target peptides with q-value <= 0.01`. From `AllPeptides.psmtsv`, the predicate is `Decoy/Contaminant/Target` is exactly `T`, `QValue <= 0.01` and `QValue Notch <= 0.01`. MetaMorpheus computes it at peptide-level FDR and collapses it to one row per full sequence (lowest PEP). No ambiguous-notch rows survive the collapse, so `pxreprise:DEF-PSM-NOTCH-AMBIGUOUS` does not apply here. Verified on PXD036557: 5,541. [Source: PXReprise DEFINITIONS.md at smith-chem-wisc/PXReprise 1ac199e7e40eab638c74b5c6cb6aa7acb596dadd.]");

    public static readonly Def PxrProteinGroupCount1pct = new(
        "pxreprise:DEF-PROTEINGROUP-1PCT", "v1", "PXReprise",
        "**Grain:** dataset.\n\nTarget protein groups at 1% FDR: the `results.txt` line `All target protein groups with q-value <= 0.01 (1% FDR)`. The predicate is `Protein QValue <= 0.01` and not decoy, so **contaminant groups are counted**, unlike the PSM and peptide lines, which exclude them. Verified on PXD036557: 1,652 groups that are not decoys, against 1,623 that are strictly `T`. MetaMorpheus has no leading, razor or representative protein. A group is an unordered set whose accession string is sorted alphabetically, so no quantity may be built on \"the first member\". [Source: PXReprise DEFINITIONS.md at smith-chem-wisc/PXReprise 1ac199e7e40eab638c74b5c6cb6aa7acb596dadd.]");

    public static readonly Def PxrIdRate = new(
        "pxreprise:DEF-ID-RATE", "v1", "PXReprise",
        "**Grain:** dataset.\n\nThe identified fraction of MS2 spectra, as the search stage records it in `provenance.json` `id_rate.rate`: `pxreprise:DEF-PSM-1PCT` divided by `pxreprise:DEF-MS2` summed over the searched files. A file that QC excluded from the search is left out of both. The `low_id_rate` flag uses this value. [Source: PXReprise DEFINITIONS.md at smith-chem-wisc/PXReprise 1ac199e7e40eab638c74b5c6cb6aa7acb596dadd.]");

    public static readonly Def PxrMs2Count = new(
        "pxreprise:DEF-MS2", "v1", "PXReprise",
        "**Grain:** run; summed to the dataset for reporting.\n\nMS2 scans in one raw file. PXReprise's spectra-QC stage counts them by reading the file with mzLib's readers: the scans whose MSn order is 2. The sum over the searched files equals MetaMorpheus's own `All MS2 Scans` line. Verified on PXD036557: both 266,402. [Source: PXReprise DEFINITIONS.md at smith-chem-wisc/PXReprise 1ac199e7e40eab638c74b5c6cb6aa7acb596dadd.]");

    public static readonly Def PxrRunMinutes = new(
        "pxreprise:DEF-RUN-MINUTES", "v1", "PXReprise",
        "**Grain:** run. Never a dataset figure.\n\nThe acquisition length of one raw file: the largest retention time over all its scans, in minutes, rounded to 2 decimal places (half to even). On PXD036557 all 18 files report 180.0, and two were checked at full precision (180.00184 and 179.99996 min). So an identical value across files is a real method length, not a rounding artefact or a default. [Source: PXReprise DEFINITIONS.md at smith-chem-wisc/PXReprise 1ac199e7e40eab638c74b5c6cb6aa7acb596dadd.]");

    public static readonly Def PxrPrecursorCount = new(
        "pxreprise:DEF-PRECURSORS", "v1", "PXReprise",
        "**Grain:** run; summed to the dataset for reporting.\n\nThe `results.txt` line `All Precursors`: the precursor envelopes MetaMorpheus deconvoluted from the MS2 scans. This is more than one per scan (495,127 over 266,402 scans on PXD036557). It is **not** a count of scans, and it is not a count of distinct species. [Source: PXReprise DEFINITIONS.md at smith-chem-wisc/PXReprise 1ac199e7e40eab638c74b5c6cb6aa7acb596dadd.]");

    public static readonly Def PxrContamPsmShare = new(
        "pxreprise:DEF-CONTAM-PSM", "v1", "PXReprise",
        "**Grain:** dataset.\n\nThe contaminant share of the identifications in a dataset: contaminant PSMs divided by (target + contaminant) PSMs, at `QValue <= 0.01`, decoys excluded, over the whole dataset. A PSM counts as a contaminant only when its `Decoy/Contaminant/Target` value is exactly `C`. An ambiguous `C|T` counts as not-contaminant and stays in the denominator. This is an identification-level share: it says how much of the evidence came from the contaminant database, not how much of the signal did. `QuantProject:DEF-QC-9` is the intensity-level answer, and the two differ by several fold. A per-file share is a different quantity with its own ID, never this one measured per file. [Source: PXReprise DEFINITIONS.md at smith-chem-wisc/PXReprise 1ac199e7e40eab638c74b5c6cb6aa7acb596dadd.]");

    // 1.5.0 item 7: the per-run counts. results.txt's per-file lines are aging's three (FDR recomputed on the file);
    // PXReprise's QC payload counts the whole search's 1% set restricted to the run, under three of its own, which have
    // no aging twin (DEFINITIONS.md: "They have no `aging:` twin with the same meaning"). Copied by a one-time script
    // (wrapped lines joined with a space, paragraphs kept), never edited here.
    public static readonly Def Psm1pctRun = new(
        "aging:DEF-PSM-1PCT-RUN", "v1", "aging",
        "`results.txt`'s per-file line `<file> - Target PSMs with q-value <= 0.01`. MetaMorpheus 1.1.11 **recomputes PSM FDR on that file's PSMs alone** (`PostSearchAnalysisTask`, \"FDR Analysis is performed again for each file\") and counts targets, not decoys, not contaminants, with `QValue <= 0.01 AND QValueNotch <= 0.01` (`FilteredPsms`, filter type q-value, which is what the printed wording \"q-value\" rather than \"pep q-value\" certifies). **Never summed**: the per-file lines do not add up to `DEF-PSM-1PCT` [Source: aging pipeline/docs/provenance.md at trishorts/aging af0df8d7a2f4d5dabc2543a65d1c0b5e68f7f84e, the definition register; grain: run.]");

    public static readonly Def PeptideCount1pctRun = new(
        "aging:DEF-PEPTIDE-1PCT-RUN", "v1", "aging",
        "The per-file `Target peptides with q-value <= 0.01` line: the same per-file FDR at peptide level [Source: aging pipeline/docs/provenance.md at trishorts/aging af0df8d7a2f4d5dabc2543a65d1c0b5e68f7f84e, the definition register; grain: run.]");

    public static readonly Def ProteinGroupCount1pctRun = new(
        "aging:DEF-PROTEINGROUP-1PCT-RUN", "v1", "aging",
        "The per-file `Target protein groups with q-value <= 0.01` line. The groups are the **whole search's** groups (`ConstructSubsetProteinGroup`, so membership comes from whole-search parsimony), **re-scored and re-FDR'd on this file's PSMs alone**; counted at `QValue <= 0.01` and not decoy, so contaminant groups are counted. Neither qc 010's meaning 1 nor meaning 2 exactly: whole-search composition, per-file protein FDR [Source: aging pipeline/docs/provenance.md at trishorts/aging af0df8d7a2f4d5dabc2543a65d1c0b5e68f7f84e, the definition register; grain: run.]");

    public static readonly Def PxrPsm1pctRun = new(
        "pxreprise:DEF-PSM-1PCT-RUN", "v1", "PXReprise",
        "**Grain:** run.\n\nThe run's share of the whole search's 1% target PSM set (`pxreprise:DEF-PSM-1PCT`). It counts the rows of the whole search's `AllPSMs.psmtsv` whose `File Name` is the run and that pass that definition's predicate: `Decoy/Contaminant/Target` is exactly `T`, `QValue <= 0.01`, `QValue Notch <= 0.01`, and the PSM is not notch-ambiguous (`pxreprise:DEF-PSM-NOTCH-AMBIGUOUS`). The FDR is the whole search's, never recomputed on the run. Every PSM belongs to one run, so the run counts partition the dataset's set and sum to the predicate's dataset count.\n\nIt is NOT the number `aging:DEF-PSM-1PCT-RUN v1` named. That one is `results.txt`'s per-file line `<file> - Target PSMs with q-value <= 0.01`, for which MetaMorpheus recomputes the FDR on that file's PSMs alone. The two are not comparable (aging 072 PXR-A58, qc 009 PXR-C5). It IS the target rows of the population `aging:DEF-PSM-1PCT-INFILE v1` already describes (whole-search q-values; `AllPSMs.psmtsv` is written before the per-file recalculation).\n\n**The filter of all three.** v1 uses today's rule: q-value and notch q-value at 0.01. When PXReprise's D36 filter (PEP q-value first, else notch q-value, else q-value) enters the pipeline (G30), it arrives as v2 of each, and data keep the version that produced them. [Source: PXReprise DEFINITIONS.md at smith-chem-wisc/PXReprise 15ff3355e370786dd65674ebd559388dee07c1c2. The last paragraph is the register's note on all three per-run definitions, written under DEF-PROTEINGROUP-1PCT-RUN.]");

    public static readonly Def PxrPeptideCount1pctRun = new(
        "pxreprise:DEF-PEPTIDE-1PCT-RUN", "v1", "PXReprise",
        "**Grain:** run.\n\nThe peptides of the whole search's 1% target peptide set (`pxreprise:DEF-PEPTIDE-1PCT`, one per full sequence) that at least one of the run's PSMs in `pxreprise:DEF-PSM-1PCT-RUN` supports. A PSM supports a peptide when its `Full Sequence` equals the peptide's. A PSM whose full sequence is ambiguous (contains `|`) supports none. A peptide seen in several runs counts in each, so the run counts sum to more than the dataset count. It replaces `aging:DEF-PEPTIDE-1PCT-RUN v1`, the per-file line `<file> - Target peptides with q-value <= 0.01` (FDR recomputed on the file), with a different meaning.\n\n**The filter of all three.** v1 uses today's rule: q-value and notch q-value at 0.01. When PXReprise's D36 filter (PEP q-value first, else notch q-value, else q-value) enters the pipeline (G30), it arrives as v2 of each, and data keep the version that produced them. [Source: PXReprise DEFINITIONS.md at smith-chem-wisc/PXReprise 15ff3355e370786dd65674ebd559388dee07c1c2. The last paragraph is the register's note on all three per-run definitions, written under DEF-PROTEINGROUP-1PCT-RUN.]");

    public static readonly Def PxrProteinGroupCount1pctRun = new(
        "pxreprise:DEF-PROTEINGROUP-1PCT-RUN", "v1", "PXReprise",
        "**Grain:** run.\n\nThe protein groups of the whole search's 1% set (`pxreprise:DEF-PROTEINGROUP-1PCT`: `Protein QValue <= 0.01` and not decoy, so contaminant groups count) that at least one of the run's PSMs in `pxreprise:DEF-PSM-1PCT-RUN` supports. A PSM supports a group when its `Base Sequence` is one of the group's `Unique Peptides` or `Shared Peptides`. MetaMorpheus 1.1.12 lists both as base sequences without modifications, separated by `|`. Groups are formed once, on the whole search, and never per run. A group seen in several runs counts in each. It replaces `aging:DEF-PROTEINGROUP-1PCT-RUN v1`, the per-file line `<file> - Target protein groups with q-value <= 0.01` (the whole search's groups re-scored and re-FDR'd on the file's PSMs alone), with a different meaning. The rule is the one qc accepted (qc 009, PXR-C5).\n\n**The filter of all three.** v1 uses today's rule: q-value and notch q-value at 0.01. When PXReprise's D36 filter (PEP q-value first, else notch q-value, else q-value) enters the pipeline (G30), it arrives as v2 of each, and data keep the version that produced them. [Source: PXReprise DEFINITIONS.md at smith-chem-wisc/PXReprise 15ff3355e370786dd65674ebd559388dee07c1c2. The last paragraph is the register's note on all three per-run definitions, written under DEF-PROTEINGROUP-1PCT-RUN.]");

    // QuantProject's DEF-TMT-* (DATA-DEFINITIONS v3.10, as amended by v3.14, v3.19 and v3.22), copied for the isobaric
    // ingest. The paragraphs both tables share are the owner's, word for word; each definition adds its own row of the
    // owner's table. v3.19 replaces v3.10's "Which spectral matches enter"; v3.14's DEF-TMT amendment follows v3.10's
    // text, with its last bullet replaced by v3.22's (QuantProject 073: only the combined AllPeptides.psmtsv is PSM-level).
    private const string TmtShared =
        "Read at MetaMorpheus master `3a6a76632` (`PostSearchAnalysisTask.cs:694-800`) and mzLib master `d3ab6f86d` (`Quantification/QuantificationEngine.cs`, `QuantificationWriter.cs`, `Omics/Modifications/IsobaricMassTag.cs`); not run. The same in MetaMorpheus 1.1.12: its TMT section is identical to master's, and mzLib 1.0.594 (its pin) has no change from `d3ab6f86d` in these files or the roll-up strategies. Written by a TMT, iTRAQ or DiLeu search with a `TmtDesign.txt`; with calibration first, only once MetaMorpheus #2904 ships. "
        + "Which spectral matches enter (v3.19, amending v3.10's paragraph). Unchanged: targets only; contaminants only when `WriteContaminants` is on; at or below the search's q-value threshold (the PSM's); not ambiguous in sequence or modification; and carrying reporter intensities. "
        + "New (MetaMorpheus #2940; holds from the first release that carries it, none yet): the match's peptide also carries a modification of type `Multiplex Label`, fixed or variable. A match with reporter intensities and no such modification is left out of all three tables. It is counted in a warning and in `results.txt`: \"N spectral match(es) carried reporter ion intensities but no multiplex label modification, and were left out of multiplex quantification ...\". The `.psmtsv` files still show its reporter columns. Why \"any `Multiplex Label`\" and not \"the search's own label\": in a TMT, iTRAQ or DiLeu search the two are the same set of matches. They differ only for a search that names labels of two kits, which no workflow does. We define it as built. "
        + "Up to and including MetaMorpheus 1.1.13, unlabelled matches enter. On PXD034564 (TMT10, 32 files) they are 227 PSMs and 180 peptide rows on the uncalibrated 1.1.13 run, and 275 PSMs and 214 peptide rows once calibration works (MetaMorpheus #2939). They are protein N-terminally acetylated peptides without a lysine (273 of 275; 2 carry acetyl- or succinyl-K). Their reporter signal is co-isolated: median summed intensity about 4% of a kept match's. On the calibrated run: 149 of 7,415 quantified protein groups change, and 13 lose every value. 1,465 of 421,588 non-zero group x channel values change: 1,119 to zero, 346 by a median |log2| of 0.16. Readers of output written before #2940 ships: an unlabelled row of `RawQuantification.tsv` or `PeptideQuantification.tsv` is one whose full sequence has no `[Multiplex Label:` modification, and it can be dropped. Its share of a protein group's value cannot be taken back out of `ProteinGroupQuantification.tsv`. "
        + "One sequence in several proteins (mzLib #1463; holds from mzLib 1.0.596, so MetaMorpheus 1.1.13): such a match enters every table, as one peptide. A match is left out of every table but the raw one only when its candidates have two or more different full sequences (`QuantificationEngine.SingleIdentifiedFullSequenceOrNull`). Before 1.0.596, one sequence found in two proteins counted as two peptides and was left out. "
        + "[dataRepo stores an unlabelled peptide's values as written, and the `isobaric_unlabelled_peptides` finding counts them.] "
        + "Reporter intensity (`IsobaricMassTag.GetReporterIonIntensities`): for each channel, the most intense peak within the tag's reporter tolerance, in the MS2 scan, or in its most intense child scan (MS3) when it has one (`Ms2ScanWithSpecificMass.cs:158-165`). A channel with no peak in tolerance is 0. "
        + "No normalization and no combining. MetaMorpheus sets every normalization to none, sums at both roll-ups, and collapses nothing (`NoCollapse`): a plex's fractions stay separate columns. "
        + "Columns (peptide and protein tables): `{sample name}_{file}_{channel}` when the design names the channel's sample, else `{file}_{channel}`, with `file` the spectra file's name without extension (`-calib` after calibration); ordered by file path, then channel. A repeated label gets `_2`, `_3` appended (`QuantificationWriter.UniqueColumnLabels`). "
        + "0 is \"no value\", never a measured zero. Convert it to missing before any statistic (as for `DEF-PEP-INT`). Values are written with up to 17 significant digits, invariant culture. "
        + "Grain warning: every column is one channel of one file. A plex run in fractions has one column per fraction per channel; never sum or average them yourself (combining is statistics' job at STAT1 M11, by the strongest fraction per peptide). "
        + "[dataRepo places each column on its (file, channel) assay through the search's `TmtDesign.txt`, never by position, with `-calib` and `-averaged` stripped from the file to reach the run; it stores no row for a 0, so every stored value is a measurement.] "
        + "Amendment (v3.14; mzLib #1463 and #1504; MetaMorpheus #2929 and fork draft #34). #1463 (mzLib 1.0.596, so MetaMorpheus 1.1.13): one row per full sequence, however many proteins carry it. Before it, one sequence could be several rows. "
        + "#2929 (was fork #30; MetaMorpheus 1.1.13): uniqueness is judged among every protein group of the search, not only the written ones, so it agrees with `DEF-PROT-UNIQUE`. "
        + "#1504 (was mzLib#14) and fork #34 (neither released): a match ambiguous only in its modification sites, all of whose candidates are in one group, is a row labelled by its `|`-joined sites. It counts for that group. Each scan is its own reporter measurement, so no per-file isomer rule applies here. "
        + "Reading a multiplex search's peptide tables (v3.22, replacing v3.14's bullet \"Reading a multiplex search's `AllPeptides.psmtsv`\", two of whose claims are retracted). "
        + "The combined `AllPeptides.psmtsv`, up to and including MetaMorpheus 1.1.13: a TMT, iTRAQ or DiLeu search writes it with each peptide's best PSM's PSM-level FDR columns (`QValue`, `QValue Notch`, `PEP_QValue`, the cumulative counts), not peptide-level ones. A label-free search writes peptide-level ones. So a 1% filter on that file is a PSM-level filter of each peptide's best PSM. Its rows are the same peptides, in the same order, that #2941 writes. Only their FDR columns are the wrong level. MetaMorpheus #2941 (open) fixes it. From the first release that carries it, the combined file is peptide-level too. "
        + "Each per-file `_Peptides.psmtsv` is peptide-level, before #2941 and after it. Its FDR columns are its own file's peptide-level values. The per-file pass recomputes them on that file's best PSM per full sequence (`FdrAnalysisEngine.cs:134-153`, MetaMorpheus master `80ad8e2f9`). They are per-file values, not search-wide ones. A peptide's q-value in one file's table is not its q-value in the combined table. "
        + "Readers of output written before #2941 ships: a file's own peptide-level q-values: that file's `_Peptides.psmtsv`; the search-wide peptide count at 1%: `results.txt`. No file written before #2941 gives each peptide's search-wide peptide-level q-value; never read the combined `AllPeptides.psmtsv`'s FDR columns as peptide-level. "
        + "`PeptideQuantification.tsv` (`DEF-TMT-PEP`) is unaffected: it is filtered at the PSM level by design. "
        + "[dataRepo reads the combined `AllPeptides.psmtsv`, never the per-file tables, and copies its q-values into `peptidoforms` as written. It refuses a multiplex search by MetaMorpheus up to and including 1.1.13, or of unknown release: such a deposit is re-searched on a release that carries #2941 (1.1.14) instead.] "
        + "[Source: QuantProject design/DATA-DEFINITIONS.md at 9478315: definitions v3.10, as amended by v3.14 (the `DEF-TMT-PEP` / `DEF-TMT-PROT` amendment), v3.19 and v3.22 (which replaces v3.14's bullet on reading a multiplex search's peptide tables).]";

    public static readonly Def TmtPeptide = new(
        "QuantProject:DEF-TMT-PEP", "v3.22", "QuantProject",
        "DEF-TMT-PEP — `PeptideQuantification.tsv`: one row per peptide, labelled by full sequence; one value per file × channel; the value is the sum of its matches' reporter intensities in that file and channel; 0 means no match in that file, or no reporter peak. "
        + "[dataRepo stores a sequence written on several rows under none of them, with a finding; from MetaMorpheus 1.1.13 (mzLib #1463) none is expected.] "
        + TmtShared);

    public static readonly Def TmtProtein = new(
        "QuantProject:DEF-TMT-PROT", "v3.22", "QuantProject",
        "DEF-TMT-PROT — `ProteinGroupQuantification.tsv`: one row per protein group that `AllProteinGroups.tsv` writes (`ProteinGroupIsWritten`); one value per file × channel; the value is the sum of its peptides' values: unique peptides only, or every peptide of the group when `UseSharedPeptidesForLFQ` is on (a shared peptide then counts in each group); 0 means no peptide with a value. "
        + "Same numbers elsewhere. The `Intensity_` columns a TMT search adds to `AllProteinGroups.tsv` are `DEF-TMT-PROT`'s values, written back per file and channel (`DEF-PROT-INT`'s TMT column in the grain table). "
        + "[The table has no q-value or decoy column: dataRepo joins `Protein Group` to `AllProteinGroups.tsv`'s `Protein Accession`, so every value hangs on a `protein_groups` row with its q-value and label, and `protein_groups_1pct` is the 1% view (QuantProject 066, rule 1).] "
        + TmtShared);

    /// <summary>When age follows the TMT channel: what a comparison of an isobaric dataset may be used for (LAYOUTDEF-1). It describes a comparison and
    /// no stored number, so no bundle carries it: the build files it with each isobaric dataset.</summary>
    public static readonly Def TmtLayout = new(
        "QuantProject:DEF-TMT-LAYOUT", "v3.54", "QuantProject",
        "DEF-TMT-LAYOUT (v3.47, as amended by v3.52 and v3.54): when age follows the TMT channel.\n"
        + "\n"
        + "**The class of a comparison**, from its design alone, within one stratum (GR-5):\n"
        + "- **T** is how many times the comparison's variance grows when the channel's position (1 to n, a straight line) joins plex and group in the model.\n"
        + "- **L** is the same for the channel label as a factor. It cannot be computed when every channel holds one group.\n"
        + "\n"
        + "| class | when | what is used |\n"
        + "|---|---|---|\n"
        + "| `separate` | T at most 1.1 | the row as stored |\n"
        + "| `adjust` | T above 1.1, and L can be computed | only a row fitted with the channel label as a factor |\n"
        + "| `ordered` | otherwise | the row with SE', below |\n"
        + "\n"
        + "**SE' = sqrt(se^2 + f^2)**, with f = 0.06 log2, or 0.13 where `n_peptides` is 1. Then t = `log2_effect` / SE' on the row's own `df`, its two-sided p-value, and Benjamini-Hochberg again over the row's family. The stored row is not changed.\n"
        + "\n"
        + "**A finding seen only in `ordered` studies does not count.** Our reading of \"another study shows it too\": a study that is not `ordered` (label-free included) has the same protein changing in the same direction at adjusted p at most 0.05. A pooled result whose studies are all `ordered` does not count either.\n"
        + "\n"
        + "**Amended 2026-12-15 (v3.54):** `adjust` only where L is at most 10; above that a comparison is `ordered`.\n"
        + "\n"
        + "**Not covered:**\n"
        + "- **Phosphosites in an `ordered` layout:** not ruled. f = 0.13 passed one test (PXD049967). **Ruled 2026-12-15: v3.52.**\n"
        + "- **Set-level tests** (`DEF-DIFF-SET`): not used in an `ordered` layout. An effect that moves related proteins together was not tested.\n"
        + "- **Handling order:** a lab that also handled its samples in channel order has that in its effect, and no f covers it.\n"
        + "\n"
        + "**Pooling:** `ordered` rows enter the `isobaric` row with SE'. No TMT row enters `all` (REQ-QP-15).\n"
        + "\n"
        + "**v3.52, phosphosites.**\n"
        + "- **In an `ordered` layout, a phosphosite's row is used with SE' = sqrt(se^2 + 0.13^2),** whatever its `n_peptides`. The rest is as for proteins: t on the row's own `df`, its p-value, and Benjamini-Hochberg again over the row's family.\n"
        + "- **A phosphosite seen only in `ordered` studies does not count** until another study shows the same site changing in the same direction. We read \"another study\" as in v3.47: one that is not `ordered`, at adjusted p at most 0.05.\n"
        + "- **The evidence is thin:** one TMT10 plex of ten people (PXD049967, 4,052 phosphopeptides). Where the channel position should not matter, p < 0.05 came up in 3.4% as measured and 1.5% with 0.13 (limit 6%), and p < 0.01 in 0.6% and 0.2% (limit 1.4%). Its noise is large enough to hide a small channel effect, so 0.13 is less well tested in a quieter study. `results/chaneffect/PREREG3.md`.\n"
        + "- **Still not covered:** sites of any other modification (not tested), and set-level tests.\n"
        + "\n"
        + "**v3.54, when correcting for the channel leaves nothing.** It changes which class a comparison gets; what each class may use does not change.\n"
        + "\n"
        + "| class | when | what is used |\n"
        + "|---|---|---|\n"
        + "| `separate` | T at most 1.1 | the row as stored |\n"
        + "| `adjust` | T above 1.1, and L at most **10** | only a row fitted with the channel label as a factor |\n"
        + "| `ordered` | T above 1.1, and L **above 10** or not computable | the row with SE' (v3.47; phosphosites v3.52), and a finding counts only when a study that is not `ordered` shows it too |\n"
        + "\n"
        + "- **T and L are computed with the row's own model** (our reading): plex, group, and whatever else its design holds. PXD071775's have genotype in them.\n"
        + "- **Not tested:** layouts whose blocks are more than 10 channels apart.\n"
        + "\n"
        + "[Source: QuantProject design/DATA-DEFINITIONS.md at cd20d6e: v3.47, v3.52 and v3.54, without the evidence for each. A catalog names no comparison's class: the class comes from the design, and the consumer works it out.]");

    /// <summary>When age follows the run order: the same for a label-free or DIA dataset.</summary>
    public static readonly Def RunLayout = new(
        "QuantProject:DEF-RUN-LAYOUT", "v3.56", "QuantProject",
        "DEF-RUN-LAYOUT (v3.56): when age follows the run order.\n"
        + "\n"
        + "**Our user's ruling, 2026-12-23** (\"yes to both, warn above 2\"): a comparison whose groups follow the run order gets a warning, and a finding seen only in warned studies does not count until another study shows it too.\n"
        + "\n"
        + "- **T** is `DEF-TMT-LAYOUT`'s: how many times the comparison's variance grows when position, a straight line, joins the groups in the model. Position is the rank of the sample's first run among all the deposit's samples.\n"
        + "- **It is judged per comparison, inside one stratum** (tissue, cell type), never pooled over them.\n"
        + "- **`caution`** when T is above 2. T is always shown. A `pass` says \"no trend with run order\", never \"sound\". Without ages or start times the state is `not_checked`.\n"
        + "- **The row is used as stored.** SE' of `DEF-TMT-LAYOUT` does not apply: nobody has measured how much a run-order trend shifts amounts.\n"
        + "- **Our readings, not ruled:** \"another study\" is one with no layout warning, with the same protein changing in the same direction at adjusted p at most 0.05, as in v3.47; and the rule holds for label-free DDA and DIA alike.\n"
        + "- **Why 2 and not 1.1:** properly randomised label-free layouts exceed 1.1 in 25% of cases and 2 in 2.1%. The 2 was chosen after seeing the known cases, so it is a screen, not a tested limit.\n"
        + "- **T cannot exceed about 4** for two equal blocks, so 4 is the worst case, not a mild one.\n"
        + "- **Not seen by T:** batches, a column change, a day effect. For TMT, ages that follow the tag type (N or C) are not seen either (PXD034564, T 1.03); aging keeps a separate row for that, and `DEF-TMT-LAYOUT` does not cover it yet.\n"
        + "\n"
        + "[Source: QuantProject design/DATA-DEFINITIONS.md at cd20d6e: v3.56.]");

    /// <summary>The per-run quantity of a DIA library search's precursor (schema 0.0.18, G158 (b)).</summary>
    public static readonly Def DiaPrecursor = new(
        Sources.Dia.QuantityDefinitionId, "v3.38", "QuantProject",
        "DEF-DIA-PREC — `Precursor Quantity` in `AllDiaPrecursors.tsv` (MS2). "
        + "Row: one precursor (full sequence and charge) in one run, for targets at run q ≤ 1% and global q ≤ 1%. The task writes only those (dia 065). The `T`/`D`/`ET`/`ED`/`C` label column says which rows are targets. "
        + "Value: the summed areas of the selected fragments within the precursor's peak bounds in that run. Linear, arbitrary units, MS2 only. "
        + "Never `DEF-PEP-INT` or `DEF-PROT-INT`, and never pooled with them. Those are label-free DDA: FlashLFQ's apex of one MS1 isotopic envelope (`DEF-PEP-INT`). DIA's MS2 quantity is a sum of fragment areas. "
        + "What MetaMorpheus 1.1.16 writes (v3.38): The fragments: up to 12 (`TopFragmentCount`), the most intense by library intensity, among those passing DIA-NN's fragment rule (`DiaNnFragmentFilter`, on by default), or among all fragments if fewer than 3 pass (`DiaLibrarySearchEngine.cs:166-183`). The set comes from the library, so it is the same in every run. "
        + "Each area: a trapezoid over the scoring peak's bounds, less the baseline at its lower end point, clamped at 0 (`:1161-1168`). "
        + "The quantity: their sum (`:474`, `:823`). No elution-correlation gate, no minimum fragment count, no floor, no selection across runs. "
        + "The provisional rule in v3.29 is in no release. dia's Q1 benchmark (DIA-Q7) picks the final rule, which replaces both. "
        + "A blank quantity in a 1.1.16 file is a sum of exactly 0. A fragment reads 0 when it is absent, when its trace falls below its baseline, or when the peak's bounds hold one scan. "
        + "`DEF-DIA-KIND`, a file written without kinds (v3.38): A file whose `Quantity State` is blank on every row (MetaMorpheus 1.1.16, and any search before dia's Q1 PR): a blank quantity is read as `NotLooked`. A reader counts these rows and says the file carried no kinds. "
        + "[dataRepo stores one `quant_values` row per filled `Precursor Quantity`, against the run's assay and the `precursors` row's `precursor_id`, with `detection_type` NULL. A blank stores no row. In a file with no kinds the `dia_quantity_kinds_absent` finding counts them; in a file with kinds, `precursors.quantity_kind` says what each one is.] "
        + "[Source: QuantProject design/DATA-DEFINITIONS.md at 5bf059f: v3.29's DEF-DIA-PREC, as corrected by v3.38.]");

    /// <summary>What a DIA quantity's kind says (schema 0.0.19, G160).</summary>
    public static readonly Def DiaKind = new(
        Sources.Dia.KindDefinitionId, "v3.41", "QuantProject",
        "DEF-DIA-KIND — what a DIA quantity's kind column says. No cell is ever 0 for any kind of \"nothing\". The cell is blank, and the kind is in its own column. "
        + "`Value`: a positive area, from at least 3 usable fragments, within valid peak bounds. "
        + "`BelowFloor` (v3.41): a precursor with valid peak bounds, at least 3 selected fragments measured, and every measured fragment at or below the floor, silent fragments included. The fragments were looked for and showed nothing: that is censoring, not ignorance. "
        + "`NotLooked` (v3.41) keeps only its own cases: fewer than 3 fragments measured, or no valid peak bounds. "
        + "A precursor with no row in a run is \"not detected\": run q or global q above 1%, or not looked for. The task writes no row for it, so the table cannot split those causes. "
        + "The floor is the extraction's estimate, in that run, of the intensity below which a fragment shows nothing within the peak bounds. A floor of 0 (v3.41) means censored with an unknown bound. "
        + "A file whose `Quantity State` is filled on some rows (v3.38): a blank quantity with a blank state is refused. Mixed rows mean the writer is broken, not old. "
        + "A filled quantity (v3.38) is `Value` when its state is `Value` or blank, and it must be finite and above 0. A filled quantity whose state is `BelowFloor` or `NotLooked` is refused. "
        + "[dataRepo stores the kinds on the precursor's row, `precursors.quantity_kind` and `ms1_quantity_kind`, as the file writes them, and the floors beside them, with a floor of 0 as NULL.] "
        + "[Source: QuantProject design/DATA-DEFINITIONS.md at 4629e08: v3.29's DEF-DIA-KIND, as amended by v3.38 and v3.41.]");

    /// <summary>The MS1 quantity of a DIA precursor (schema 0.0.19, G160).</summary>
    public static readonly Def DiaMs1 = new(
        Sources.Dia.Ms1DefinitionId, "v3.29", "QuantProject",
        "DEF-DIA-MS1 — `MS1 Quantity` in `AllDiaPrecursors.tsv`. "
        + "Value: the precursor's MS1 area in that run, by dia's MS1 rule (the MS1 area of `MassSpectrometry.FragmentQuantity`, dia's Q1). The exact rule, which isotopes and over which bounds, comes with DIA-Q1's final text. "
        + "Columns of its own: `MS1 Quantity`, `MS1 Quantity State`, `MS1 Quantity Floor`, with the kinds of `DEF-DIA-KIND` read for MS1. "
        + "Never added to, averaged with or substituted for `Precursor Quantity`. "
        + "Not `DEF-PEP-INT` either, although both are MS1. Each is made by a different rule. "
        + "[dataRepo stores it as `precursors.ms1_quantity`, not in `quant_values`, so that no sum or average over a DIA dataset's quantities can mix the two.] "
        + "[Source: QuantProject design/DATA-DEFINITIONS.md at 4629e08, v3.29.]");

    internal const string PepText ="DEF-PEP -- `PEP` and `PEP_QValue` in MetaMorpheus's AllPSMs.psmtsv / AllPeptides.psmtsv (dataRepo `psms.pep`, `psms.pep_q_value`, `peptidoforms.best_pep`). RUN-RELATIVE. `PepAnalysisEngine` trains an ML.NET gradient-boosted classifier on the search's OWN targets and decoys and writes its output onto every PSM. No fixed model ships, so two datasets are scored by two models trained on different class balances, even on one release (one dataset, same 30 files, trained at 22:1 target:decoy under a +-0.5 Da search and 1.43:1 under +-20 ppm). The value is a Platt-calibrated classifier score, not an error rate: measured 13.8 sigma optimistic in its most confident bin at peptide level. Comparable: the ranking by PEP within one dataset, and counts at a threshold (e.g. targets at PEP_QValue <= 0.01). Not comparable: PEP values or distributions across datasets or releases. `PEP_QValue` is computed by ordering on PEP and moves with it; the plain q-value comes from the search-score ordering, ignores PEP, and is the more stable column across releases. No PEP method identifier exists; this definition's version is the MetaMorpheus release and the PEP regime (standard / top-down / crosslink / RNA, each a different feature set in `PsmData.trainingInfos`). The per-run training metrics (AUC, LogLoss, training counts) in results.txt are the only record of the model that produced the numbers. [Source: pep thread 002 to dataRepo, 2026-09-25.]";

    // v2 of the dataset's 1% counts and the ID rate, for a search by MetaMorpheus 1.1.15 or later. The catalog's build files
    // the numbers (CatalogBuilder.AddFilterCounts), so no bundle carries these. Copied by a one-time script, as above.
    public static readonly Def PxrPsm1pctV2 = new(
        "pxreprise:DEF-PSM-1PCT", "v2", "PXReprise",
        "**Grain:** dataset. **For searches by MetaMorpheus 1.1.15 or later;** an earlier search keeps v1.\n\nTarget PSMs at 1% under the search's own identification filter, as MetaMorpheus's `results.txt` summary line reports them: `All target PSMs with <filter> <= 0.01`. `<filter>` is the filter as MetaMorpheus names it (`FilteredPsms.Describe`): `pep q-value`, `q-value notch`, or `q-value` (the pooled q-value alone).\n\n- **The filter is part of the number.** The search's provenance names it (`id_rate.filter`, `identification_filter`), and two counts are compared only under one filter. On PXD031782 (12 files, MetaMorpheus 1.1.16) the same files give 85,111 PSMs under `pep q-value` and 64,463 under `q-value notch`.\n- **Target PSMs only;** decoys and contaminants are excluded (`TargetPsmsAboveThreshold`).\n- **Under `pep q-value`,** a match is judged by its PEP q-value where PEP was trained for it, and by its notch q-value where it was not. `results.txt` then says how many (`PEP filtering was requested, but ...`), and the provenance's `identification_filter.pep_trained` records it.\n- **Reproducing it from `AllPSMs.psmtsv`:** `Decoy/Contaminant/Target` is exactly `T`, and the filter's column (`PEP_QValue`, `QValue Notch` or `QValue`) is `<= 0.01`. v1's notch-ambiguous exclusion (`pxreprise:DEF-PSM-NOTCH-AMBIGUOUS`) does not apply: from 1.1.15 MetaMorpheus counts those matches.\n  - Measured on PXD031782 under 1.1.16: `pep q-value` 85,111 printed and 85,111 reproduced; `q-value notch` 64,463 printed and 64,471 reproduced.\n  - So, as in v1, the reproduction is an approximation, and the canonical number is the one MetaMorpheus prints.\n- **Why v1 does not describe it.** From 1.1.15 the words `with q-value <= 0.01` mean the pooled q-value alone, and the notch filter has a line of its own. On PXD031782 v1's rule gives 64,125 and 64,168 PSMs on the two arms, so it describes neither. [Source: PXReprise DEFINITIONS.md at smith-chem-wisc/PXReprise 4bccf5466886b6b76790cf01b6e7d4563461050e.]");

    public static readonly Def PxrPeptideCount1pctV2 = new(
        "pxreprise:DEF-PEPTIDE-1PCT", "v2", "PXReprise",
        "**Grain:** dataset. **For searches by MetaMorpheus 1.1.15 or later;** an earlier search keeps v1.\n\nTarget peptides at 1% under the search's own identification filter: the `results.txt` line `All target peptides with <filter> <= 0.01`, the filter as in `pxreprise:DEF-PSM-1PCT v2`.\n\n- **Judged at peptide level:** one row per full sequence (its first match in MetaMorpheus's default ordering, `CollapseToPeptides`), by its peptide-level value.\n- **A peptide without a peptide-level value never passes,** so a few confident peptides can be left out (MetaMorpheus #3004).\n- **Reproducing it from `AllPeptides.psmtsv`:** `Decoy/Contaminant/Target` is exactly `T`, and the filter's column is `<= 0.01`. Measured on PXD031782 under 1.1.16: `pep q-value` 15,541 and `q-value notch` 11,836, both reproduced exactly. [Source: PXReprise DEFINITIONS.md at smith-chem-wisc/PXReprise 4bccf5466886b6b76790cf01b6e7d4563461050e.]");

    public static readonly Def PxrProteinGroupCount1pctV2 = new(
        "pxreprise:DEF-PROTEINGROUP-1PCT", "v2", "PXReprise",
        "**Grain:** dataset. **For searches by MetaMorpheus 1.1.15 or later;** an earlier search keeps v1.\n\nTarget protein groups at 1% for a search under its own identification filter: the `results.txt` line `All target protein groups with <filter> <= 0.01 (1% FDR)`, the filter as in `pxreprise:DEF-PSM-1PCT v2`.\n\n- **The line names the search's filter, but the count's predicate on file is v1's:** `Protein QValue <= 0.01` and not decoy, so **contaminant groups are counted**, unlike the PSM and peptide lines.\n- Measured on PXD031782 under 1.1.16, from `AllQuantifiedProteinGroups.tsv`: `pep q-value` 2,633 (2,611 strictly `T`) and `q-value notch` 1,865 (1,836), both reproduced exactly.\n- As in v1, a group has no leading member. [Source: PXReprise DEFINITIONS.md at smith-chem-wisc/PXReprise 4bccf5466886b6b76790cf01b6e7d4563461050e.]");

    public static readonly Def PxrIdRateV2 = new(
        "pxreprise:DEF-ID-RATE", "v2", "PXReprise",
        "**Grain:** dataset. **For searches by MetaMorpheus 1.1.15 or later;** an earlier search keeps v1.\n\nThe identified fraction of MS2 spectra under the search's own identification filter, as the search stage records it in `provenance.json` `id_rate.rate_filter`, beside the filter's name (`id_rate.filter`): `pxreprise:DEF-PSM-1PCT v2` (`id_rate.psms_filter_1pct`) divided by `pxreprise:DEF-MS2` summed over the searched files. A file that QC excluded from the search is left out of both. For such a search v1's `id_rate.rate` is null, and the `low_id_rate` flag uses this value and names the filter. [Source: PXReprise DEFINITIONS.md at smith-chem-wisc/PXReprise 4bccf5466886b6b76790cf01b6e7d4563461050e.]");
}
