# Definitions

PXReprise's pipeline counts, and what each one means. Every number PXReprise writes into a `provenance.json` carries a
definition ID, `pxreprise:<ID> v<n>`. **PXReprise owns these eighteen.** They describe how the engine counts. They say
nothing about any biological question. Quantitative definitions (intensities, match-between-runs, contaminant
intensity) belong to QuantProject and keep its IDs (`QuantProject:DEF-QC-9`, ...). PXReprise never redefines another
project's number.

**Where they came from.** Each one is the twin of the `aging:` definition with the same short ID, version `v1`, in aging's
register. The meaning is the same. When PXReprise took over running the pipeline (2026-09-29), it took over the
definitions of the pipeline's own numbers. So `pxreprise:DEF-PSM-1PCT v1` and `aging:DEF-PSM-1PCT v1` give the same
number for the same search. Bundles made before the switch keep the `aging:` IDs, and none is rewritten.

**How a record declares them.** A stage's `provenance.json` that holds `"definitions": "pxreprise"` uses the IDs below. A
record that declares nothing is read as `aging:`.

**The grain rule.** A number is stored at the grain at which it was measured, never coarser and never finer. Two grains
of one quantity are two definitions. A scan count is a partition: every MS2 scan belongs to exactly one file, so the
dataset figure is the sum and nothing is invented. A 1% FDR count is not, because the FDR is recomputed on each subset.

**Changing a definition.** The text of a published version never changes. A changed meaning gets a new version
(`v2`), and data keep the version that produced them.

The first ten were checked against MetaMorpheus 1.1.11's source code and its output. The three per-run counts
(`...-1PCT-RUN`, 2026-10-11) were checked against MetaMorpheus 1.1.12's output columns. They have no `aging:` twin with
the same meaning (below).

**v2 of the dataset 1% counts and the ID rate (2026-11-26).** From MetaMorpheus 1.1.15, `results.txt` names the search's
own identification filter in each count line, and v1's rule (the q-value and the notch q-value together) describes no
number a search prints. So `DEF-PSM-1PCT`, `DEF-PEPTIDE-1PCT` and `DEF-PROTEINGROUP-1PCT` have a v2, "at 1% under the
search's own identification filter", each the twin of the `aging:` v2 with the same short ID (aging's D239, thread 353,
option A of PXR-A218). `DEF-ID-RATE` has a v2 built on `DEF-PSM-1PCT v2`. A search under MetaMorpheus 1.1.14 or earlier
keeps v1. The filter is part of the number, so counts are compared only under one filter.

The per-run counts keep v1 for now. The engine still computes them from `AllPSMs.psmtsv` under v1's rule, whatever the
search's filter, so v1 still describes them. PXReprise 1.0.0's profiles take the PEP q-value filter, which is the
pipeline filter their text names (G30, below). So their v2, under the search's own filter, is owed as a change to the
engine's QC payload (G141).

---

## pxreprise:DEF-PSM-1PCT v1

**Grain:** dataset.

Target PSMs at 1% FDR, as MetaMorpheus's `results.txt` summary line reports them: `All target PSMs with q-value <= 0.01`.
Target PSMs only; contaminants are excluded. This is the canonical PSM count. Reproducing it from `AllPSMs.psmtsv` needs
four conditions, all of them required: `Decoy/Contaminant/Target` is exactly `T`; `QValue <= 0.01`; `QValue Notch <= 0.01`;
and the PSM is not notch-ambiguous (`pxreprise:DEF-PSM-NOTCH-AMBIGUOUS`). Even then the reproduction is an approximation,
not the definition. `QValue` is printed to six decimals, so a true q-value just above 0.01 prints as `0.010000` and passes
a file-side test that MetaMorpheus's own count rejects. No file-side predicate can reproduce a count whose threshold
coincides with a printable value. The canonical number is always the one MetaMorpheus prints. A consumer that selects rows
with the predicate should expect a small disagreement in either direction (measured: 0, -14 and -6 PSMs on three datasets),
and report it rather than reconcile it away.

## pxreprise:DEF-PSM-1PCT v2

**Grain:** dataset. **For searches by MetaMorpheus 1.1.15 or later;** an earlier search keeps v1.

Target PSMs at 1% under the search's own identification filter, as MetaMorpheus's `results.txt` summary line reports
them: `All target PSMs with <filter> <= 0.01`. `<filter>` is the filter as MetaMorpheus names it
(`FilteredPsms.Describe`): `pep q-value`, `q-value notch`, or `q-value` (the pooled q-value alone).

- **The filter is part of the number.** The search's provenance names it (`id_rate.filter`, `identification_filter`),
  and two counts are compared only under one filter. On PXD031782 (12 files, MetaMorpheus 1.1.16) the same files give
  85,111 PSMs under `pep q-value` and 64,463 under `q-value notch`.
- **Target PSMs only;** decoys and contaminants are excluded (`TargetPsmsAboveThreshold`).
- **Under `pep q-value`,** a match is judged by its PEP q-value where PEP was trained for it, and by its notch q-value
  where it was not. `results.txt` then says how many (`PEP filtering was requested, but ...`), and the provenance's
  `identification_filter.pep_trained` records it.
- **Reproducing it from `AllPSMs.psmtsv`:** `Decoy/Contaminant/Target` is exactly `T`, and the filter's column
  (`PEP_QValue`, `QValue Notch` or `QValue`) is `<= 0.01`. v1's notch-ambiguous exclusion
  (`pxreprise:DEF-PSM-NOTCH-AMBIGUOUS`) does not apply: from 1.1.15 MetaMorpheus counts those matches.
  - Measured on PXD031782 under 1.1.16: `pep q-value` 85,111 printed and 85,111 reproduced; `q-value notch` 64,463
    printed and 64,471 reproduced.
  - So, as in v1, the reproduction is an approximation, and the canonical number is the one MetaMorpheus prints.
- **Why v1 does not describe it.** From 1.1.15 the words `with q-value <= 0.01` mean the pooled q-value alone, and the
  notch filter has a line of its own. On PXD031782 v1's rule gives 64,125 and 64,168 PSMs on the two arms, so it
  describes neither.

## pxreprise:DEF-PSM-NOTCH-AMBIGUOUS v1

**Grain:** PSM.

A PSM is notch-ambiguous when the `Notch` cell of `AllPSMs.psmtsv` contains a `|` separator, that is, when MetaMorpheus
wrote more than one notch hypothesis for the match. For such a PSM, `SpectralMatch.ResolveAllAmbiguities` leaves the
in-memory `PsmFdrInfo.QValueNotch` unresolved at a value above 1, while `PsmTsvWriter.AddMatchScoreData` writes the
**minimum** notch q-value across the hypotheses. The written `QValue Notch` can therefore pass a threshold that the counted
one fails. That is why `pxreprise:DEF-PSM-1PCT` needs this condition as well as the two q-values.

## pxreprise:DEF-PSM-FDRENGINE v1

**Grain:** dataset.

PSMs within 1% FDR, as MetaMorpheus's FDR engine logs them: the first `PSMs within 1% FDR: <n>` line. It is higher than
`pxreprise:DEF-PSM-1PCT` and appears to include contaminant PSMs. It is recorded for comparison and never reported. In
aging's provenance schema `/2` and earlier, this was the number stored as `id_rate.psms_1pct`. So that field name
cannot be trusted without the record's schema version.

## pxreprise:DEF-PEPTIDE-1PCT v1

**Grain:** dataset.

Target peptides at 1% FDR: the `results.txt` line `All target peptides with q-value <= 0.01`. From `AllPeptides.psmtsv`, the
predicate is `Decoy/Contaminant/Target` is exactly `T`, `QValue <= 0.01` and `QValue Notch <= 0.01`. MetaMorpheus computes it
at peptide-level FDR and collapses it to one row per full sequence (lowest PEP). No ambiguous-notch rows survive the
collapse, so `pxreprise:DEF-PSM-NOTCH-AMBIGUOUS` does not apply here. Verified on PXD036557: 5,541.

## pxreprise:DEF-PEPTIDE-1PCT v2

**Grain:** dataset. **For searches by MetaMorpheus 1.1.15 or later;** an earlier search keeps v1.

Target peptides at 1% under the search's own identification filter: the `results.txt` line
`All target peptides with <filter> <= 0.01`, the filter as in `pxreprise:DEF-PSM-1PCT v2`.

- **Judged at peptide level:** one row per full sequence (its first match in MetaMorpheus's default ordering,
  `CollapseToPeptides`), by its peptide-level value.
- **A peptide without a peptide-level value never passes,** so a few confident peptides can be left out (MetaMorpheus
  #3004).
- **Reproducing it from `AllPeptides.psmtsv`:** `Decoy/Contaminant/Target` is exactly `T`, and the filter's column is
  `<= 0.01`. Measured on PXD031782 under 1.1.16: `pep q-value` 15,541 and `q-value notch` 11,836, both reproduced
  exactly.

## pxreprise:DEF-PROTEINGROUP-1PCT v1

**Grain:** dataset.

Target protein groups at 1% FDR: the `results.txt` line `All target protein groups with q-value <= 0.01 (1% FDR)`. The
predicate is `Protein QValue <= 0.01` and not decoy, so **contaminant groups are counted**, unlike the PSM and peptide
lines, which exclude them. Verified on PXD036557: 1,652 groups that are not decoys, against 1,623 that are strictly `T`.
MetaMorpheus has no leading, razor or representative protein. A group is an unordered set whose accession string is
sorted alphabetically, so no quantity may be built on "the first member".

## pxreprise:DEF-PROTEINGROUP-1PCT v2

**Grain:** dataset. **For searches by MetaMorpheus 1.1.15 or later;** an earlier search keeps v1.

Target protein groups at 1% for a search under its own identification filter: the `results.txt` line
`All target protein groups with <filter> <= 0.01 (1% FDR)`, the filter as in `pxreprise:DEF-PSM-1PCT v2`.

- **The line names the search's filter, but the count's predicate on file is v1's:** `Protein QValue <= 0.01` and not
  decoy, so **contaminant groups are counted**, unlike the PSM and peptide lines.
- Measured on PXD031782 under 1.1.16, from `AllQuantifiedProteinGroups.tsv`: `pep q-value` 2,633 (2,611 strictly `T`)
  and `q-value notch` 1,865 (1,836), both reproduced exactly.
- As in v1, a group has no leading member.

## pxreprise:DEF-PSM-1PCT-RUN v1

**Grain:** run.

The run's share of the whole search's 1% target PSM set (`pxreprise:DEF-PSM-1PCT`). It counts the rows of the whole
search's `AllPSMs.psmtsv` whose `File Name` is the run and that pass that definition's predicate: `Decoy/Contaminant/Target`
is exactly `T`, `QValue <= 0.01`, `QValue Notch <= 0.01`, and the PSM is not notch-ambiguous
(`pxreprise:DEF-PSM-NOTCH-AMBIGUOUS`). The FDR is the whole search's, never recomputed on the run. Every PSM belongs to
one run, so the run counts partition the dataset's set and sum to the predicate's dataset count.

It is NOT the number `aging:DEF-PSM-1PCT-RUN v1` named. That one is `results.txt`'s per-file line
`<file> - Target PSMs with q-value <= 0.01`, for which MetaMorpheus recomputes the FDR on that file's PSMs alone. The two are
not comparable. It IS the target rows of the population `aging:DEF-PSM-1PCT-INFILE v1`
already describes (whole-search q-values; `AllPSMs.psmtsv` is written before the per-file recalculation).

## pxreprise:DEF-PEPTIDE-1PCT-RUN v1

**Grain:** run.

The peptides of the whole search's 1% target peptide set (`pxreprise:DEF-PEPTIDE-1PCT`, one per full sequence) that at
least one of the run's PSMs in `pxreprise:DEF-PSM-1PCT-RUN` supports. A PSM supports a peptide when its `Full Sequence`
equals the peptide's. A PSM whose full sequence is ambiguous (contains `|`) supports none. A peptide seen in several runs
counts in each, so the run counts sum to more than the dataset count. It replaces `aging:DEF-PEPTIDE-1PCT-RUN v1`, the
per-file line `<file> - Target peptides with q-value <= 0.01` (FDR recomputed on the file), with a different meaning.

## pxreprise:DEF-PROTEINGROUP-1PCT-RUN v1

**Grain:** run.

The protein groups of the whole search's 1% set (`pxreprise:DEF-PROTEINGROUP-1PCT`: `Protein QValue <= 0.01` and not
decoy, so contaminant groups count) that at least one of the run's PSMs in `pxreprise:DEF-PSM-1PCT-RUN` supports. A PSM
supports a group when its `Base Sequence` is one of the group's `Unique Peptides` or `Shared Peptides`. MetaMorpheus 1.1.12
lists both as base sequences without modifications, separated by `|`. Groups are formed once, on the whole search, and
never per run. A group seen in several runs counts in each. It replaces `aging:DEF-PROTEINGROUP-1PCT-RUN v1`, the per-file
line `<file> - Target protein groups with q-value <= 0.01` (the whole search's groups re-scored and re-FDR'd on the file's
PSMs alone), with a different meaning. The QC payload uses this rule.

**The filter of all three.** v1 uses the rule of MetaMorpheus up to 1.1.14: q-value and notch q-value at 0.01. A search
whose `results.txt` names its own filter uses v2 of each (below). Data keep the version that produced them.

## pxreprise:DEF-PSM-1PCT-RUN v2

**Grain:** run. **For searches by MetaMorpheus 1.1.15 or later;** an earlier search keeps v1.

The run's share of the whole search's 1% target PSMs under the search's own identification filter
(`pxreprise:DEF-PSM-1PCT v2`). It counts the rows of the whole search's `AllPSMs.psmtsv` whose `File Name` is the run,
whose `Decoy/Contaminant/Target` is exactly `T`, and whose filter value is `<= 0.01`:

| the filter `results.txt` names | the value |
|---|---|
| `pep q-value` | `PEP_QValue` |
| `q-value notch` | `QValue Notch` |
| `q-value` | `QValue` |

- **A notch-ambiguous PSM counts,** as MetaMorpheus counts it. A metric that reads the notch leaves it out, because no
  single notch is known for it: the share of PSMs with a precursor offset (`notch_frac`), and the precursor and fragment
  mass errors.
- **The run counts sum to the dataset's.** Under `pep q-value` the rows gave exactly the number MetaMorpheus printed on
  PXD053698 (208,222) and PXD054205-phospho (83,099), both 1.1.16.
- **Where PEP was not trained for some PSMs,** `results.txt` says so (`PEP filtering was requested, but ...`), and
  MetaMorpheus judges those by the notch q-value. The table does not mark them, so a row counts by its `PEP_QValue` where
  that is a probability and by its `QValue Notch` where it is not. The sum can then differ slightly from the printed
  number. Where the search trained no PEP at all, every row counts by its `QValue Notch`.
- **Two runs are compared only under one filter,** as two datasets are.

## pxreprise:DEF-PEPTIDE-1PCT-RUN v2

**Grain:** run. **For searches by MetaMorpheus 1.1.15 or later.**

v1's rule, with the search's own filter at both steps: the peptides of `pxreprise:DEF-PEPTIDE-1PCT v2` (the target rows of
`AllPeptides.psmtsv` whose filter value is `<= 0.01`) that at least one of the run's PSMs in `pxreprise:DEF-PSM-1PCT-RUN v2`
supports.

## pxreprise:DEF-PROTEINGROUP-1PCT-RUN v2

**Grain:** run. **For searches by MetaMorpheus 1.1.15 or later.**

v1's rule, with the run's PSMs from `pxreprise:DEF-PSM-1PCT-RUN v2`. The whole search's protein groups are chosen as in v1:
`Protein QValue <= 0.01` and not decoy.

## pxreprise:DEF-PROTEINGROUP-1PCT-MSMS v1

**Grain:** dataset.

- **What it counts:** the protein groups of `pxreprise:DEF-PROTEINGROUP-1PCT` (`Protein QValue <= 0.01` and not decoy,
  so contaminant groups count) that MS/MS identified in at least one run.
- **How:** in `AllQuantifiedProteinGroups.tsv`, at least one `SpectralCount_` column is above 0.
  - With an experimental design the columns are samples. A sample spanning several runs counts, because a group seen
    in a sample was seen in at least one of its runs.
  - No `SpectralCount_` column: not measurable, and absent.
- **It is identification, not quantification.** It is the dataset-grain companion of the `_msms` variant of
  `QuantProject:DEF-QC-13`. An intensity, which MBR can supply, plays no part.
- **In practice it equals `pxreprise:DEF-PROTEINGROUP-1PCT`.** Every 1% group has spectra somewhere.
- **Where it is written:** the qc payload's `protein_groups_quantified`, a name taken over from aging's builder, which
  never defined it.
- **Before PXReprise 0.4.44** a payload built from a design with multi-run samples counted the single-run columns
  alone. Those payloads carry no definition entry.

## pxreprise:DEF-PROTEINGROUP-RUNS-MSMS v1

**Grain:** dataset (a histogram over runs).

- **What it counts:** for each k >= 1, the number of `pxreprise:DEF-PROTEINGROUP-1PCT-MSMS` groups whose
  `SpectralCount_` is above 0 in exactly k runs.
- **Empty (`{}`) means not measurable.** That is so when any `SpectralCount_` column is a sample spanning several
  runs: a sample's combined column cannot say which of its runs saw the group. It is also so when there is no
  `SpectralCount_` column.
- **It is identification completeness across runs, not quantification completeness.**
- **Where it is written:** the qc payload's `runs_per_protein_group`.

## pxreprise:DEF-ID-RATE v1

**Grain:** dataset.

The identified fraction of MS2 spectra, as the search stage records it in `provenance.json` `id_rate.rate`:
`pxreprise:DEF-PSM-1PCT` divided by `pxreprise:DEF-MS2` summed over the searched files. A file that QC excluded from
the search is left out of both. The `low_id_rate` flag uses this value.

## pxreprise:DEF-ID-RATE v2

**Grain:** dataset. **For searches by MetaMorpheus 1.1.15 or later;** an earlier search keeps v1.

The identified fraction of MS2 spectra under the search's own identification filter, as the search stage records it in
`provenance.json` `id_rate.rate_filter`, beside the filter's name (`id_rate.filter`): `pxreprise:DEF-PSM-1PCT v2`
(`id_rate.psms_filter_1pct`) divided by `pxreprise:DEF-MS2` summed over the searched files. A file that QC excluded from
the search is left out of both. For such a search v1's `id_rate.rate` is null, and the `low_id_rate` flag uses this value
and names the filter.

## pxreprise:DEF-MS2 v1

**Grain:** run; summed to the dataset for reporting.

MS2 scans in one raw file. PXReprise's spectra-QC stage counts them by reading the file with mzLib's readers: the scans
whose MSn order is 2. The sum over the searched files equals MetaMorpheus's own `All MS2 Scans` line. Verified on
PXD036557: both 266,402.

## pxreprise:DEF-RUN-MINUTES v1

**Grain:** run. Never a dataset figure.

The acquisition length of one raw file: the largest retention time over all its scans, in minutes, rounded to 2 decimal
places (half to even). On PXD036557 all 18 files report 180.0, and two were checked at full precision (180.00184 and
179.99996 min). So an identical value across files is a real method length, not a rounding artefact or a default.

## pxreprise:DEF-PRECURSORS v1

**Grain:** run; summed to the dataset for reporting.

The `results.txt` line `All Precursors`: the precursor envelopes MetaMorpheus deconvoluted from the MS2 scans. This is more
than one per scan (495,127 over 266,402 scans on PXD036557). It is **not** a count of scans, and it is not a count of
distinct species.

## pxreprise:DEF-CONTAM-PSM v1

**Grain:** dataset.

The contaminant share of the identifications in a dataset: contaminant PSMs divided by (target + contaminant) PSMs, at
`QValue <= 0.01`, decoys excluded, over the whole dataset. A PSM counts as a contaminant only when its
`Decoy/Contaminant/Target` value is exactly `C`. An ambiguous `C|T` counts as not-contaminant and stays in the
denominator. This is an identification-level share: it says how much of the evidence came from the contaminant
database, not how much of the signal did. `QuantProject:DEF-QC-9` is the intensity-level answer, and the two differ by
several fold. A per-file share is a different quantity with its own ID, never this one measured per file.

## pxreprise:DEF-DIA-PRECURSOR-1PCT v1

**Grain:** dataset. **For DIA searches only** (decision 0072); never pooled with a DDA count.

The headline of a DIA library search, as MetaMorpheus's `results.txt` prints it:
`All target precursors with q-value <= <t>: N`, recorded with `t` in a search's `provenance.json` (`dia_precursors`). `t`
is the search's `FilterThreshold` (0.01 by default) and is read from the line, never assumed. A precursor counts when both
its run q-value and its global q-value pass `t`; N is the number of distinct library entries reported over all runs. It
counts entries, so a precursor the library holds twice counts twice, and it includes contaminant (`C`) and entrapment (`ET`)
entries. A DIA precursor is scored on co-eluting fragment traces across many scans: it is not a PSM, and this is not
`pxreprise:DEF-PSM-1PCT` or `pxreprise:DEF-PRECURSORS`. Checked against MetaMorpheus 1.1.16's code and output.

## pxreprise:DEF-DIA-PRECURSOR-1PCT-RUN v1

**Grain:** run. Never summed to a dataset figure.

One run's line in a DIA search's `results.txt`: `<file>: N target precursors with q-value <= <t>`, the precursors of
`pxreprise:DEF-DIA-PRECURSOR-1PCT` reported in that run. A precursor reported in several runs counts in each, so the run
counts sum to more than the headline. A run MetaMorpheus skipped (its calibration failed) has no count; its line says
`<file>: skipped. <reason>`, and the search records the reason (`dia_precursors.runs_skipped`).

## pxreprise:DEF-DIA-CONTAM-PRECURSOR v1

**Grain:** dataset. **For DIA searches only.**

The contaminant share of a DIA search's identifications: the rows of `AllDiaPrecursors.tsv` labelled exactly `C`, divided
by its rows labelled `T` or `C`. Every row is one precursor in one run, reported at the search's threshold. Entrapment
rows (`ET`) are in neither count. It is measured only when the table's first line is `# contaminants: assessed` and the
search was given a protein database MetaMorpheus flags as contaminant (its path holds "contaminant" or "crap"): a `C`
label comes only from that database's accessions. Otherwise it is not measured, never 0. It is the twin of
`pxreprise:DEF-CONTAM-PSM` for precursors, and the two are never compared as one number.
