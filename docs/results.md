---
title: Reading the results
nav_order: 8
---

# Reading the results

## Where everything is

A question's `[batch]` settings name two folders:

- **`state_dir`** holds the batch's own records: `batch.log` (what happened, in order, with times in UTC),
  `state.json` (every deposit's status), `driver.pid` (while a batch runs) and `driver.last.json` (the last batch's exact
  command).
- **`run_root`** holds one folder per deposit, named by its PRIDE accession, and `decisions_needed.tsv`: one row for each
  deposit waiting on a person, with the question, the evidence and the choices. **Read this file regularly.** Each deposit's
  `01_experiment/experiment_notes.md` has the facts behind its row.

A deposit searched again leaves its old folder beside the new one, as `PXD012345.superseded-<time>`. Delete it only when you
no longer need it.

A deposit the question splits (`[splits]`, since 0.4.43) has one folder per group, `PXD012345-mouse` and
`PXD012345-human`, each a search of its own, with its own status in `state.json` and its own manifest entry. Until the
machine file sets `deliver_split_deposits`, `batch.log` says `DELIVERY HELD` for each searched group, and nothing of it is
in the manifest.

Inside a deposit's folder (which ones exist depends on the profile):

| Folder | Contents |
|---|---|
| `01_chemistry/`, `01_experiment/` | Under a profile that reads the deposit's chemistry: what was read, and from where. The experiment record holds what the probe measured. |
| `02_fetch/` | `fetch_manifest.json`: every downloaded file, with its size and SHA-256. The raw files themselves are deleted, each as soon as it has been calibrated where the profile calibrates, otherwise after the search. |
| `02c_probe_search/` | Under a profile with a probe search: the short search of the probe files. |
| `02b_qc_probe/`, `02b_qc/` | Quality checks on the probe files, then on every file (`qc_report.json`). Each file's entry also records what the file says about itself, while it still exists: `start_time`, `instrument_model`, `instrument_model_accession` and `instrument_serial`, each only when the reader gives it. A Thermo RAW `start_time` is the instrument's local clock with no time zone, written as read and never converted. |
| `04_search/` | The MetaMorpheus run: `metamorpheus.log`, the exact task settings (`mm/Task Settings/`), and the results. |
| `04_search/mm/Task<N>SearchTask/` | **The results.** N is the search task's place in the profile's tasks: `Task3SearchTask` for a `label-free-dda` profile, `Task1SearchTask` for `lowres`, `Task2SearchTask` for `tmt-dda`. `AllPSMs.psmtsv` (every peptide-spectrum match), `AllPeptides.psmtsv`, `results.txt` (the summary), and the quantification: label-free, `AllQuantifiedProteinGroups.tsv` and `AllQuantifiedPeptides.tsv` (intensities per file) with `ExperimentalDesign.tsv`; isobaric, `AllProteinGroups.tsv`, `ProteinGroupQuantification.tsv`, `PeptideQuantification.tsv` and `RawQuantification.tsv` with `TmtDesign.txt`. |
| `05_qc/` | The quality data (`qc_payload.json`). Where the machine file names the optional `qc_python`, also `report.html`, a quality report to open in a browser, with `tables/` and `figures/`. |
| `06_differential/` | The differential abundance of the search (`pxreprise differential`; QuantProject's definition, computed by mzLib): one folder per analysis, and `provenance.json`, which says why when there is nothing to compare (one condition, for example). From the release after 1.0.3, the batch registers it in the store after the deposit's ingest, against the bundle that ingest wrote (`datarepo run differential.register`), so the catalog serves it in its `differential_*` tables. Each publish first registers, against the newest bundle, up to 50 delivered deposits whose stage has none recorded. `state.json` keeps the result as `differential_register_rc`, and a refusal is not retried. |
| `09_cleanup/` | What was deleted, and how much space it freed. |
| `09b_prune/` | Since 0.4.18, after the deposit is delivered: the search outputs nothing reads that were deleted. These are MetaMorpheus's per-file copies (`Individual File Results`, which `label-free-dda@14`, `lowres@7`, `lowres@8`, `tmt-dda@3`, `tmt-dda@4` and `tmt-dda@5` no longer write), the Percolator input and the run's copy of the spectral library. Each deleted file is listed with its size. |

Every folder has a `provenance.json`: the exact inputs with checksums, the commands, the tool versions, and notes on
anything unusual.

**Delivered or not?** With dataRepo, a deposit's manifest entry is written before its ingest runs, so an entry alone proves
nothing. The entry says so itself:
- `delivery: pending` when the batch writes it;
- `delivery: delivered`, with `delivered_utc`, once `datarepo ingest` succeeds.

An entry written before an engine wrote this field has none. For it, delivered still means `INGEST rc=0` in `batch.log`
(`ingest_rc` 0 in `state.json`), which stays the record either way. A delivery reaches a website at the next scheduled
publish (`PUBLISH rc=0`).

**One entry per deposit, for its latest search.** When a deposit is searched again, the batch keeps its entry only if
the entry already describes this search: the same run folder and search results, MetaMorpheus release and file count.
Any other entry is replaced, keeping what its owner wrote in it (status, flags, enrichment, fields of their own) and
quoting its old notes. `batch.log` says which: `MANIFEST entry appended`, `replaced` or `kept`. Before 1.0.2,
an entry was replaced only after `batch research`, so a deposit requeued another way was delivered again from the
search its old entry named (G144).

MetaMorpheus's output formats are documented in the
[MetaMorpheus wiki](https://github.com/smith-chem-wisc/MetaMorpheus/wiki).

## What each status means

`pxreprise batch status question.toml` counts deposits by status. Most settled statuses are final: the batch does not
spend time on them again.

| Status | Meaning | Final? |
|---|---|---|
| `searched` | Done. Results are in the deposit's folder. | yes |
| `probing`, `fetched`, `searching` | In progress. | no |
| `assigned_to_worker` | Since 0.4.26, with a probing machine (`[workers]`): waiting for that machine's probe. | no |
| `probed_by_worker` | The probing machine passed it, or the search worker's assignment was taken back. It is fetched whole and searched here, after this machine's own duplicate screen, ahead of the deposits still to be probed here (since 0.4.29). | no |
| `worker_fallback` | Taken back from the probing machine: it went quiet, its package was refused, or it came from another version. Probed here. | no |
| `assigned_to_search_worker` | With a machine that runs whole searches (`[workers] search_window`, decision 0115): it passed its probe, and that machine fetches it whole and searches it. With several, `search_worker` names the one. Taken back, it becomes `probed_by_worker` and is searched here, or left to another. | no |
| `probe_assigned_to_search_worker` | A search worker with nothing to search probes it (decision 0157). A pass becomes `probed_by_worker` and is then left to a search worker like any other. Taken back, the deposit gets the status it had before. | no |
| `returned_by_search_worker` | The search worker's finished search is here and is being made this machine's: its paths, the next library version, then delivery as `searched`. A batch that stops meanwhile goes on with it at its next start. | no |
| `handed_off` | On the probing machine (`[worker]`): its package is on the share for the delivering machine. | yes |
| `assigned_for_search` | On a search worker (`[worker] role = "search"`, decision 0115): taken from its assignment, before its whole fetch. | no |
| `assignment_refused` | On a search worker: the assignment names a profile this build or the question does not have. Handed back unsearched. | yes |
| `requeued_transient_fetch` | Put back in the queue after a download problem. | no |
| `deferred_needs_design_selection` | More raw files than the profile allows (60 for `label-free-dda@2`, 120 from `@5`), or one file above its size cap. Not subsampled automatically: choosing which runs to keep is a scientific decision. Since 0.4.21 the machine file's `[deposit_limits]` can raise the caps. | yes |
| `deferred_large_files` | Files so large that PRIDE downloads tend to fail midway (median file above the gate). Since 0.4.21 the machine file's `[deposit_limits]` can raise the gate. | yes |
| `deferred_search_too_large` | Too many spectra for one search under this profile. Since 0.4.21 the machine file's `[deposit_limits]` can raise the cap. | yes |
| `skipped_acquisition`, `skipped_acquisition_full` | The files failed the quality gates (for example, MS2 read in the ion trap), in the probe or the full check. | yes |
| `skipped_selection_empty` | The question's `[exceptions]` file selection keeps no raw file. | yes |
| `skipped_organism` | The profile has no database for this organism. | yes |
| `waiting_species`, `waiting_mixed_species` | Under a probe search: a run's PSMs are mostly another species, or a mix. Listed in `decisions_needed.tsv`. | until the question answers |
| `waiting_alkylation_check` | Under a probe search: a whole proteome expected to be carbamidomethylated shows under 2% cysteine-containing peptides, so its cysteines were blocked some other way, or not at all. Listed in `decisions_needed.tsv`. | until the question answers |
| `waiting_no_identifications` | Under a probe search: no probe run reached 50 PSMs. Its peptides are not what the search looks for, such as a label the text did not make clear. Listed in `decisions_needed.tsv`. | until the question answers |
| `waiting_low_identifications` | Since 0.4.44, under every profile: the full search ran, but its PSMs at 1% are under 1% of its MS2 spectra, so it is kept on disk and not delivered. Its peptides may not be what the search looked for (a label or chemistry the text did not make clear), or the sample holds few peptides (a pulldown, a secretome). Listed in `decisions_needed.tsv`. The question's `min_identification_rate` for the deposit delivers it at the next `run`; `batch research` searches it again. | until the question answers |
| `waiting_other_organism` | PRIDE's project record names an organism outside the question's `organisms` beside the one the deposit is queued as, or names two species that are both in the question's `organisms` (human and mouse, say; two names of one species, such as `Mus musculus (mouse)` and `Mus musculus`, count once): runs of another species, a host and its pathogen, a xenograft, or a mislabel. Decided before any download, and listed in `decisions_needed.tsv`. The question's answer is an `[exceptions]` entry that selects the runs to search or names the `species`, or (since 0.4.43) a `[splits]` table that searches each species' runs on their own; the deposit then gets one more look by itself. | until the question answers |
| `waiting_massive_sdrf` | The deposit is hosted by MassIVE, and the question's `[designs]` folder has no SDRF for it. A MassIVE deposit is searched only with one. Decided before anything is read or downloaded; the SDRF's arrival gives the deposit one more look by itself. | until the SDRF is there |
| `waiting_massive_format` | The deposit is hosted by MassIVE and holds no single-file `.raw` run: another vendor's files, folder runs (Bruker `.d`) or peak lists only. The detail counts them by kind. Decided before any download. | yes |
| `waiting_jpost_sdrf`, `waiting_jpost_format` | The same two for a deposit jPOST hosts. | as above |
| `waiting_other_repository` | PRIDE has no record of the deposit, and ProteomeXchange names a host the batch cannot fetch from (iProX). | yes |
| `waiting_split_overlap` | Since 0.4.43: the question splits the deposit (`[splits]`), and two of its groups take the same raw file. A file is searched in one group only. Decided before any download, and listed in `decisions_needed.tsv`. Once a group's `include_files` or `exclude_files` changes, each group gets one more look by itself. | until the question answers |
| `deferred_mixed_labelling` | Some files' spectra carry isobaric reporter ions (TMT, iTRAQ) and some do not. Searching only part of the deposit is a design decision; the state entry's `isobaric_files` lists the labelled files. | yes |
| `search_interrupted` | The search was cut off by the environment, not by its data: the machine's .NET runtimes changed under it (searched again on a later pass, twice at most; set `dotnet_root` to prevent it), or the batch itself stopped mid-search (a reboot, a crash). In the second case the next `batch run` moves the partial output aside and searches the deposit again, up to three times. | no |
| `excluded_duplicate` | Every raw file (name and size) is in a deposit already searched, or in the one being searched at that moment; the state entry's `duplicate_of` names it. Decided from PRIDE's file list, before any download. A deposit the question's manifest excludes as this one's copy (`reason: duplicate_of: <this deposit>`) does not count. | yes |
| `waiting_dia_library` | A DIA deposit whose runs' collision energy fits none of the libraries in the machine file's `[dia_libraries]`. The detail says which energy it wants. | yes, by itself once the machine file names one |
| `waiting_*` | The deposit needs a capability no available profile has, named after the underscore: `waiting_dia`, `waiting_tmt_dda_1`, `waiting_crosslinking`, `waiting_o18_labelling`, `waiting_nonspecific_cleavage` (immunopeptidomes and peptidomes, whose peptides no protease made, and deposits digested with pepsin or proteinase K, which cut almost anywhere), `waiting_top_down` (intact proteins), `waiting_dileu_labelling`, `waiting_iodotmt_labelling` (since 0.4.44: iodoTMT, a TMT that tags cysteines instead of lysines and N-termini, named anywhere in the deposit's text even where PRIDE says plain TMT), and so on. Under a profile that reads each deposit's chemistry: `waiting_multi_protease` (several proteases, and the files cannot be told apart), `waiting_unknown_protease`, `waiting_unknown_modification`, `waiting_unknown_alkylant`, `waiting_unknown_label`, `waiting_<label>_labelling` (e.g. `waiting_tmt_labelling`, when PRIDE or the SDRF says the deposit is labelled and the question names no isobaric profile that takes it). `waiting_isobaric_enriched`: an enriched TMT deposit under `tmt-dda@2`. `waiting_isobaric_design` (since 0.4.46): an isobaric deposit whose files no SDRF assigns to plexes, fractions and technical replicates; it gets one more look when the question's design SDRF for it is added or changed. | until that profile exists |
| `fetch_unavailable`, `probe_fetch_unavailable` | PRIDE kept dropping the downloads through every retry. Tried again on a later pass, `fetch_passes` times in all (default 3). | no |
| `fetch_paused_disk` | Downloading the deposit would have taken the disk below `min_free_gb`. The driver stopped taking new deposits, and since 0.4.39 says so in `decisions_needed.tsv`. The next `batch run` checks the files already on disk and downloads the rest. | no |
| `fetch_failed`, `probe_fetch_failed` | The downloads failed on every pass, or failed in a way a retry cannot fix (for example a checksum mismatch). A whole deposit's (`fetch_failed`) is listed in `decisions_needed.tsv`, with a file to investigate it by (below). | yes |
| `probe_search_failed` | The probe search failed or ran out of time. The next `batch run` takes the deposit up again. | no |
| `search_failed` | MetaMorpheus failed; see `04_search/metamorpheus.log`. Listed in `decisions_needed.tsv`, with a file to investigate it by (below). | yes |
| `on_hold_user` | Held by the question's `[holds]`. | until removed |
| `requeued_user` | Put back in the queue by `pxreprise batch retry`; the entry's `requeued` list says who, when, why, and what it was before. | no |

**After a failure,** nothing of the deposit is deleted. `00_investigation/<time>-<status>.md` in its folder says what the batch knows, what to find
out, what could be done and what each way costs. Work through it, or give it to an AI agent, before you retry or delete anything.
`pxreprise batch status` lists the failures still open.

**After a reboot or a crash,** run the same `batch run` command again. It finishes what was cut off: a search is redone,
and a deposit whose delivery to the repository did not finish is delivered again. The state directory's `driver.last.json`
records the last batch's exact command, so a script or a scheduled task can restart it.

To see **why** a deposit has its status, search `batch.log` for its accession: each decision is logged with its reason. A status's `detail` belongs to that status; when a later status replaces it (a download that failed once and then succeeded), the old text moves to `earlier_detail`.

An enriched deposit (for example an affinity pulldown) is searched like any other, and its record carries an
`enrichment` field, because an enrichment is not a whole proteome and its intensities must not be pooled as one.

If every raw file's name says what kind of sample it is (for example `Lysate_`, `IP_`, `EV_`) and there is more than one kind, the
manifest entry gets the flag `possibly_mixed_enrichment` and a note, and `batch.log` says `POSSIBLY MIXED SAMPLES`. Nothing
else changes: which run is which enrichment is for you to curate (dataRepo's `run_enrichment`), not for file names to decide.
