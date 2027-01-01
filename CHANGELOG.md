# Changelog

Every release says four things before anything else: whether it needs a different MetaMorpheus, whether your machine
file needs a change, whether it is safe to update while a batch is part-way through a queue, and what adopting it costs
your repository (**Adopting:** a swap only, a swap and a catalog rebuild, or a full re-ingest). The release workflow
refuses a section whose lead does not say **Adopting:**. How to update: section 7, "Updating", of
[Getting started](https://smith-chem-wisc.github.io/PXReprise/getting-started.html).

One release holds the engine (`pxreprise`) and `datarepo`, under one version, for Windows, Linux and macOS
([decision 0073](docs/decisions/0073-one-release-for-the-engine-and-datarepo.md)). datarepo's own version line ended at
1.5.0; its changes up to then are in [docs/data/CHANGELOG.md](docs/data/CHANGELOG.md).

A new version of the engine never changes a finished result. Methods live in versioned profiles
(`label-free-dda@2`), and every result's `provenance.json` records the PXReprise version that made it.

## Unreleased

- **A dataset keeps its "no stated design" restriction while it is searched again.** `batch research` moves the old search folder aside, so the next start of the batch could not
  read how a TMT dataset had been searched and removed its `quantitation` restriction, while the catalog still served the old values. The entry now keeps the restriction
  until the new search is delivered. **Adopting:** a swap only.
- **Correction to 1.8.0:** a dataset stored without some UniProt modification masses gets them from `datarepo ingest --overwrite`. A plain `datarepo ingest` finds the stored
  bundle unchanged and writes nothing.
- **A large file already on disk is no longer mistaken for a stalled download.** `fetch_stall_minutes` watched only a download's `.partial` file grow. Checking a file that is
  already there writes no `.partial`, so a check longer than the limit (large files, or a busy disk) was cut off and started again, and a dataset downloaded ahead of its search
  could fail its fetch with every file in place. The check now counts the bytes it reads, so the limit means what it says for any size of file: that long with no data moving.
  A check that reads nothing for that long is tried again, and the file is kept. **If you raised `fetch_stall_minutes` to get round this, put it back to 5.**
- **A fetch reads each file once after it arrives, not twice, and a file already on disk once, not three times.** The SHA-256 in the manifest and the one in the provenance
  are the same read, and the check of a file on disk supplies it. The values recorded are unchanged.
- **A worker's heartbeat says how far it is.** `files_done` and `files` count the files fetched or checked, and the full quality check before a search is its own stage,
  `checking files`; it used to be reported as `searching`. **Adopting** (all three): a swap only.

- **A failed dataset keeps its files, and asks for the cause to be found before anything is deleted** ([decision 0167](docs/decisions/0167-a-failed-deposit-is-investigated-before-its-files-go.md)).
  A second search machine deleted a dataset's whole download as soon as it reported back, even when only one file was bad. It now deletes only after a successful search.
  A failed download, quality check or search leaves `00_investigation/<time>-<status>.md` in the dataset's folder: what happened, what to find out, the ways out with what each costs, and
  what to tell the person who decides. `decisions_needed.tsv` names the file, and now lists failed searches and downloads too, which were only a line in the log.
  `batch status` shows the failures still open and, with `--machine`, the files each search machine keeps. `batch release` frees them, and so does the dataset's delivery.
  A retry goes to the machine that already has the files when it has room. **Disk:** kept files stay until somebody decides. **Adopting:** a swap only; each search machine needs this release.

## 1.8.0 (2026-12-28)

A batch can keep its largest datasets for its largest machine, and UniProt modifications keep their masses under newer MetaMorpheus versions.

**MetaMorpheus:** no change. **Machine file:** no change needed; two optional settings in `[workers]`, on the delivering machine only. **Safe mid-batch?** Yes: stop, let the
search under way finish, and start on 1.8.0. Searches and probes the other machines have under way for 1.7.0 are still taken in.
**Adopting:** a swap only. The catalog format stays 22, and nothing is ingested again. A dataset stored without some UniProt modification masses gets them from `datarepo ingest --overwrite`.

- **A batch can keep its largest datasets for its largest machine** ([decision 0160](docs/decisions/0160-each-machine-has-its-own-size-limit.md)). `[workers.search_max_est_ms2]`
  gives a named search machine the largest search it is assigned, in estimated MS2 spectra, and `[workers] here_max_est_ms2` is the delivering machine's own: a larger dataset
  waits for a machine that takes it. Until now a dataset went to whichever search machine had the most room, so one limit had to suit the smallest. Leave both out and
  nothing changes. **Adopting:** a swap only; the settings go in the delivering machine's file and are read at its start.
- **UniProt modifications keep their masses under MetaMorpheus 1.1.14 and later.** datarepo reads which modifications carry a formal charge from
  `PSI-MOD.obo.xml`, which MetaMorpheus no longer ships since mzLib 1.0.597: it ships `PsiModFormalCharges.tsv`. Without the old file, every UniProt
  modification that cites PSI-MOD was stored with no mass, and `ptmqtl.site_pairs` stopped on some datasets with "mzLib gives ... no mass". datarepo now reads the new
  file, and the old one for older installs. Search results were not affected. **Adopting:** a swap only; a bundle gets its missing masses from `datarepo ingest --overwrite`.

## 1.7.0 (2026-12-27)

A question can queue a dataset that jPOST hosts and PRIDE has no record of.

**MetaMorpheus:** no change. **Machine file:** no change. **Safe mid-batch?** Yes: stop, let the search under way finish, and start on 1.7.0. Searches and probes
the other machines have under way for 1.6.1 are still taken in. Update every machine of the batch before you queue a jPOST dataset.
**Adopting:** a swap only. The catalog format stays 22, and nothing is ingested again.

- **The batch takes deposits jPOST hosts** ([decision 0159](docs/decisions/0159-the-batch-takes-deposits-jpost-hosts.md)). A queued deposit that PRIDE has no record of
  and jPOST hosts is screened, probed, fetched, searched and delivered as a MassIVE one is. It needs the question's own SDRF first (`waiting_jpost_sdrf` until then), and only
  its single `.raw` files are searched. jPOST gives no checksum, so each file is checked by its exact size. `pxreprise fetch --repository jpost` fetches one by hand.
  **Adopting:** a swap only, on every machine of the batch. No machine-file change. A jPOST deposit already settled as `waiting_other_repository` gets one more look by itself.

## 1.6.1 (2026-12-25)

A label-free dataset that was searched with no experimental design can get its comparisons later, from a corrected SDRF, with no new search.

**MetaMorpheus:** no change. **Machine file:** no change. **Safe mid-batch?** Yes: stop, let the search under way finish, and start on 1.6.1. Searches and probes
the other machines have under way for 1.6.0 are still taken in.
**Adopting:** a swap only. The catalog format stays 22, and nothing is ingested again.

- **A corrected SDRF gives a label-free search its groups** (`pxreprise differential --sdrf`; [decision 0158](docs/decisions/0158-a-corrected-sdrf-names-a-label-free-searchs-groups.md)).
  A deposit searched with no design has one group and so no comparison. When its groups become known, the statistics now run on the stored quantities, as they already
  did for TMT. The SDRF may only name groups, individuals and strata: one that joins or splits the samples the search quantified, or gives a file another
  fraction or technical replicate, is refused by name, since that needs a new quantification. A file of unknown group is left out and listed. When match-between-runs
  was on, a `transfers_scored_in_one_group` finding says that `mbr_kept` was scored without the groups; `msms_only` is not affected.
  **Adopting:** a swap only. Nothing changes until you give a dataset a corrected SDRF.

## 1.6.0 (2026-12-25)

A search machine with nothing to search probes a deposit itself, and the catalog says what was checked, how much of each pathway was measured, and what each
protein is called.

**MetaMorpheus:** no change. **Machine file:** no change. **Safe mid-batch?** Yes: stop, let the search under way finish, and start on 1.6.0. Searches and probes
the other machines have under way for 1.5.0 are still taken in. Update every machine of the batch, since only a worker on 1.6.0 can be given a probe.
**Adopting:** a swap and a catalog rebuild (catalog format 22), which the next publish does; the first one derives every deposit's rows once more. Nothing is
ingested again. Searching by protein name also needs one run of `datarepo run datarepo.protein_names`, whenever it suits; until then a search says names were never read.

- **A search worker with nothing to search probes a deposit itself.** A deposit goes to a search worker only once it has passed its probe, and probes ran one at a
  time on each of two machines, so a machine that searches faster stood idle beside a long queue. It is now given one untested deposit, those a person asked for
  first, and hands the probe back; a pass is screened by the delivering machine as before and assigned whole. A pass always goes before a probe. The probe's raw files
  stay on the worker and are deleted, so the whole search downloads them again (three files at most, as a rule)
  ([decision 0157](docs/decisions/0157-an-idle-search-worker-probes.md)).
  **Adopting:** a swap only, on every machine of the batch. No machine-file change: it is on wherever `[workers] search_window` is above 0.
- **Every dataset can say what was checked, and what was not** (catalog format 22). The operator registers checks in the manifest (`dataset_checks`) and names a
  file of results; the build writes `not_checked` for every dataset without one, and for every result made on an earlier bundle. `dataset_checks` holds the results,
  `dataset_fitness` the worst per dataset and check, and `dataset_overview.checks` the states. A `datarepo_sql` answer names the checks its datasets did not pass
  (`checks_not_passed`). Nothing restricts a dataset or stops a build ([operating.md](docs/data/operating.md)).
  **Adopting:** a swap and a catalog rebuild. Nothing is ingested again, and nothing changes in an answer until the manifest registers a check.
- **A pathway says how many proteins it has, and how many each dataset identified** (catalog format 22). `reactome_dataset_pathways` gives both for every pathway of the
  searched species, 0 included, so "not measured" is not read as "no change". Proteins seen only in shared groups have their own count. `reactome_pathway_sizes` and
  `reactome_pathway_size_range` give the size by database set and by pathway. The definitions are kegg's.
  **Adopting:** a swap and a catalog rebuild, the same one as above. A TMT or iTRAQ dataset has rows once `go.resolve_members` has run on it.
- **A protein is found by its name** (catalog format 22). `datarepo_search` matches every name the searched databases give: `tau` finds MAPT, `p62` finds SQSTM1. A new
  engine, `datarepo.protein_names`, reads them once per database file, and `protein_names` serves them, one row marked as each protein's full name.
  **Adopting:** a swap, one run of `datarepo run datarepo.protein_names` over the served datasets, and a catalog rebuild, the same one as above. Until it has run, a
  search says that names were never read.

## 1.5.0 (2026-12-24)

A question says which group a comparison puts on top, isobaric datasets can have GO and Reactome, and an update or a restart no longer repeats finished probes.

**MetaMorpheus:** no change. **Machine file:** no change. **Safe mid-batch?** Yes, but take in the probe worker's finished probes first, and update every
machine before the question gets a `[group_orders]` table (both below).
**Adopting:** a swap and a catalog rebuild (catalog format 21), which the next publish does; the first one derives every deposit's rows once more. Two
kinds of dataset are ingested again to show what is new for them: one searched with a protein of another species, and a DIA dataset searched by
MetaMorpheus 1.1.17 or later. Everything else in the store stays as it is.

- **A new release no longer throws away the probe worker's finished probes.** The controller refused every probe made by the release before its own, and
  the worker downloaded and searched the same files again. It now takes a probe made by any release, and under any copy of the question, that it ran
  while the deposit was assigned, as long as the question still says the same of that deposit. The screens of the new release are asked again, as for
  any pass. Three refusals, not three assignments, bring a deposit back to be probed here.
- **A restart no longer repeats a passed probe.** The pass was kept only in the deposit's status, which the download overwrote. It is now kept beside it,
  and holds until a person asks for the deposit again, or the question changes what it says of the deposit or no longer names the profile.
- **Adopting both:** a swap only. A probe assigned before the swap has no record of the release it was assigned under, so take in the worker's finished
  probes first.
- **A DIA dataset says which modified precursors are probably their unmodified form's signal** (catalog format 21). MetaMorpheus 1.1.17 and later
  list them, mostly deamidation. `precursors_1pct.co_elutes_with_unmodified` is the flag, NULL where nobody looked, and
  `dia_co_eluting_forms` holds the evidence. Nothing is removed: every table, view and count keeps its rows.
  **Adopting:** a swap and a catalog rebuild, whose first publish derives every deposit's rows once more. Only a DIA dataset searched by 1.1.17 or
  later gets a new bundle id, and it has the flag once it is ingested again.
- **A question can say which group a comparison puts on top.** `[group_orders.PXD012345]` with `numerator_first = ["old", "young"]` compares each
  group over every group after it: oldest first, and a control last. Until now the direction was the alphabet's, so `young` stood over `old` and `aged`
  under `young`: of the 2,052 comparisons in aging's catalog, 1,359 change direction. Nothing published is wrong, since every row names its two sides.
  A group the order does not name stops the statistics of that dataset, with both lists; the search is kept and they can be run again. `pxreprise
  validate` checks each order against the groups the dataset's statistics compared, where they are on this machine. With no order nothing changes, and
  the log and `provenance.json` (`group_order`) say the direction is only alphabetical.
- **`pxreprise differential --question question.toml --accession PXD012345`** gives a finished search the strata and the group order the batch would.
- **Adopting group orders:** a swap. Existing comparisons keep their direction until their statistics are run again from the finished searches. Update
  every machine of the batch before the question gets the table: an older version refuses a question that holds it.
- **An answer says which datasets were never annotated.** A query of the GO, compartment or Reactome tables got no rows for them and no reason, which
  reads as "no such protein". It now names each such dataset it is about (`datasets_not_annotated`), and counts the others.
- **The GO and Reactome engines say when a run folder was superseded.** They said only that the file was gone or changed. Where a folder named
  `<run folder>.superseded-*` holds the recorded file, the refusal gives its path.
  **Adopting both:** a swap. No rebuild, and nothing is ingested again.
- **Isobaric (TMT, iTRAQ) datasets can have GO, compartments and Reactome.** `go.resolve_members` refused them, because such a search writes no
  `AllQuantifiedProteinGroups.tsv`. It now reads their `AllProteinGroups.tsv` (go GO-D14). On aging's store that is 139 datasets.
  **Adopting:** a swap, `datarepo run go.resolve_members` on each isobaric dataset, and a publish. Nothing is ingested again, and what exists for
  other datasets stays valid. A DIA search is still refused.
- **A protein of another species is stored as its own.** `proteins.organism` was the dataset's organism for every UniProt protein, so a human
  transgene searched beside the mouse proteome (APOE4 in an Alzheimer's mouse) read as mouse. It is now the taxon that the protein's own
  database entry names.
  **Adopting:** a swap. Only a dataset that holds such a protein gets a new bundle id, so only that one is ingested again: PXD071775, on aging's store.
- **`datarepo_search` finds GO terms and Reactome pathways by name.** Two new kinds, `go_term` and `pathway`. A pathway is one hit with its id in each
  species annotated here, where Reactome lists the same name up to sixteen times.
- **A search no longer takes most of a minute.** The compartment part read every category once per dataset: 37 s and 45 s on aging's catalog, now 1 to 2 s.
  **Adopting both:** a swap. No rebuild, and nothing is ingested again.
- **Statistics that count individuals can be registered.** mzLib #1711 adds `n_individuals_numerator` and `n_individuals_denominator` to
  `DifferentialResults.tsv`, and `differential.register` refused any column it did not know. Both are served in `differential_results`: NULL
  means not known, never "as many as samples". This must be on the publishing machine before the engine takes that mzLib.
  **Adopting:** a swap and a catalog rebuild. Registered statistics stay valid, with NULL in both until they are run again with that mzLib.
- **The catalog explains the warnings about age and layout.** `definitions` gains QuantProject's `DEF-TMT-LAYOUT` (isobaric datasets) and
  `DEF-RUN-LAYOUT` (label-free and DIA), in QuantProject's words: what a comparison may be used for when age follows the TMT channel or the run order.
  **Adopting:** a swap and a catalog rebuild. Nothing is ingested again.

## 1.4.3 (2026-12-24)

The other machines of a batch are looked after whatever the delivering machine is doing, and an update no longer throws away their work.

**MetaMorpheus:** no change. **Machine file:** no change. **Safe mid-batch?** Yes, but let the search workers hand back what they have first (below).
**Adopting:** a swap and a catalog rebuild, which the next publish does. Nothing is ingested again.

- **Search workers get deposits, and hand them back, while the delivering machine probes or downloads one of its own.** That can last hours, and until
  now it did nothing else meanwhile: two workers stood idle beside six ready deposits through one probe.
- **A new release no longer throws away the searches the workers have under way.** A stopping driver now takes in every search handed back before it
  ends. The next driver takes in the rest, when each was made by the build and the question it was assigned under and the question still says the
  same of that deposit. A search assigned by 1.4.2 or older does not say what it was assigned under, so for this one update let the search workers finish first.
- **An AI reader is told of the restricted datasets its answer names, not of every one.** A question about one dataset used to come back with
  every restricted dataset in the catalog: on aging's store, 3,683 characters about datasets the question did not touch, and readers stopped reading them.
  Now `datarepo mcp` gives the reasons for the datasets that the query or its rows name, the widest ban first, and one sentence that counts the others and
  says how to list them. The same holds for excluded runs. Only the query tool changes: no rebuild is needed.
- **A peptidoform at 1% says how many of its spectra pass 1%** (`peptidoforms_1pct.n_psms_1pct`; catalog format 20). `n_psms` beside it counts
  every spectrum the search assigned to the peptidoform, failures included, and nothing said so: on aging's store it summed to more than the
  dataset's own count at 1% in 238 of 315 datasets. The new count uses the search's own rule, as `dataset_overview.n_psms_1pct` does, and a build is
  refused when the sum exceeds it. It can be 0: the peptide passed, and none of its spectra did.
- **`differential_results.genes` is filled.** mzLib was given no gene names, so every row was blank. A protein-group row now has its group's
  names from `protein_groups`; a name mzLib does write is kept.
- **Adopting the spectra count and the gene names:** a swap and a catalog rebuild. Nothing is ingested again and no bundle id moves. The first publish derives every deposit's
  rows once more, and a catalog folder grows by the accepted peptidoforms (about 1 GB on aging's 315 datasets). In return, a query over
  many of them reads the accepted rows alone: summing a column over 13 of aging's datasets took 0.06 s against 0.8 s.

## 1.4.2 (2026-12-23)

Search workers no longer stand idle beside deposits that are ready for them.

**MetaMorpheus:** no change. **Machine file:** no change. **Safe mid-batch?** Yes. **Adopting:** a swap only.

- **A deposit that passed its probe goes to a search worker with room before anything else is picked.** Deposits asked for with `batch retry` or
  `batch research` were taken first, and each had to be probed on the delivering machine, one at a time, while the ready ones waited.
- **Search workers are kept supplied while every search slot of the delivering machine is taken.** The driver waited for a slot and did nothing
  else, for hours when the searches were long. It now takes in their finished searches and gives them ready deposits, and probes the next
  deposit for a worker that has room. A deposit probed this way that no worker takes, such as a DIA one, waits as a pass and is not probed again.

## 1.4.1 (2026-12-23)

Two faults that stopped or slowed a batch in 1.4.0 are fixed: a site build refused after a re-search was queued, and a deposit held back by
a search that had already ended.

**MetaMorpheus:** no change. **Machine file:** no change. **Safe mid-batch?** Yes. **Adopting:** a swap only.

- **A release that moves mzLib no longer stops the catalog build on any engine's results.** 1.4.0 fixed this for ptmQtl's pools. The GO, Reactome,
  gene and other engines have the same rule now: of results with the same inputs and definition, the newest is served. Results that differ in
  either are still refused.
- **A deposit waiting for a re-search stays in ptmQtl's pool while the site still serves it.** The batch pooled only what its state called
  delivered, and queueing a re-search clears that. The next pool then lost those deposits, and the catalog build refused it beside the earlier
  one. The pool now takes every deposit the manifest includes whose newest bundle has pairs, and leaves out one that is no longer served.
- **A finished search no longer holds back other deposits of its species.** The driver prefers a species no running search has, and counted a
  finished one until its slot was needed.

## 1.4.0 (2026-12-23)

Several machines can run whole searches for one batch. A search whose sheet names ring-opened N-ethylmaleimide no longer fails, and
the first catalog build after a release that moves mzLib is no longer refused.

**MetaMorpheus:** no change. **Machine file:** two new optional keys, `[worker] name` and `[workers] search_workers`; without them nothing
changes. **Safe mid-batch?** Yes. **Adopting:** a swap only.

- **Several machines can run whole searches for one batch** ([decision 0115](docs/decisions/0115-a-search-worker-reads-a-frozen-library.md)).
  Until now there was room for one: a second would have read the first one's list and overwritten its heartbeat. Name each in its
  own `[worker] name` and list them in the delivering machine's `[workers] search_workers`. Each gets its own list, outbox
  (`search\workers\<name>\`) and heartbeat (`status\search-<name>.json`), and up to `search_window` deposits. When one goes quiet, only its
  deposits are taken back, and another with room may get them. Every search worker must run this release before it is named.
- **A cysteine modification that PXReprise's own modification file also defines is searched under the file's name.** MetaMorpheus keeps
  one modification per name, so once the file was installed, a sheet's ring-opened NEM (UNIMOD:320) was an "Unrecognized mod" and the search
  failed (PXD011740). The reagent probe asked for ring-opened NEM and NBF in the same way and went on without them, so its
  counts missed both; it now searches and counts them.
- **A release change no longer stops the catalog build on ptmQtl's pools.** `ptmqtl.pool_pairs` under a new mzLib writes the same pool under
  a new id, and `build` refused the two. Of pools with the same inputs, the newest now serves; pools that differ in any input are still refused.
- **A release no longer waits for GitHub's Mac machines.** The Windows and Linux archives are published when they pass; the two macOS
  archives are added to the same release when theirs do, so they can appear later.

## 1.3.0 (2026-12-23)

The batch searches DIA deposits, and takes deposits that MassIVE hosts. `dia@2` identifies peptides and proteins against a
predicted library; its amounts are provisional. A new `label-free-dda@20` has GPTMD also try each modification the database
already lists at the peptide's other residues. It and a new `tmt-dda@10` search the agingPTM-v12 databases, which leave out sites
that no peptide at 1% carries. The differential statistics no longer lose which samples come from one individual when
MetaMorpheus wrote no SDRF of its search.

**MetaMorpheus:** 1.1.18 for the three new profile versions (`label-free-dda@20`, `tmt-dda@10`, `dia@2`); 1.1.17 and earlier for the
others, as before. Add `"1.1.18"` to the machine file's `[metamorpheus]` table to use them.

**Machine file:** nothing has to change for the profiles you run now. To have the batch search DIA deposits, add `[dia_libraries.human]` (or another organism) with
each library's path under its collision energy. `prosit_weights` is a second new optional key, for `library dia` alone.

**Databases:** `label-free-dda@20` and `tmt-dda@10` need the agingPTM-v12 files in the machine's `database_dir` (UniProt 2026_04;
their record is `data/ptm-db/agingPTM-v12`). A question with isoform overlays names the v12 ones beside them.

**Safe mid-batch?** Yes. A question takes `label-free-dda@20` or `tmt-dda@10` by naming it; deposits already searched keep their version.

**Adopting:** a swap only. A finished `06_differential` is not run again by itself: "Statistics keep each sample's individual", below, says which to rerun.

- **`label-free-dda@20`: `@19` with MetaMorpheus's "Try database modifications at other residues"**
  (`AddAlternativeSitesForDatabaseMods`, MetaMorpheus #2913;
  [decision 0136](docs/decisions/0136-gptmd-tries-database-modifications-at-other-residues.md)). A match to a peptide
  carrying a database modification (a UniProt phosphoserine, say) leaves no precursor mass unexplained, so GPTMD never
  tried that modification anywhere else. Now it moves each one to the peptide's other residues where the same chemistry
  fits, scores and filters each move as any GPTMD candidate, and adds those that tie or beat the database's own
  placement. Measured with entrapment on a phospho-enriched deposit: 508 sites added on target proteins and 5 on shuffled
  partners (1.0%, against GPTMD's own 1.17%), and the search at 1% reports 64 more modification sites at the same false
  rate. On a deposit enriching nothing it barely acts (8 sites). Nothing else changes.
- **agingPTM-v12: a site the PTM database adds needs a peptidoform at 1% that carries it**
  ([decision 0147](docs/decisions/0147-a-ptm-database-site-needs-a-peptidoform-at-1-percent.md)). A site was added on its own q-value, and
  2,171 of the 18,215 sites agingPTM-v11 added had no peptide at 1% behind them. agingPTM-v12 is agingPTM-v11 without them.
  `label-free-dda@20` and the new `tmt-dda@10` (`@9` on these files, nothing else) search it; `@19` and `tmt-dda@9` keep v11.
  `BuildPtmDb.cs --peptidoform-1pct require` applies the rule. The default builds as before.
- **`dia@2`: `dia@1` on MetaMorpheus 1.1.18 and agingPTM-v12, with protein groups from the library's own protein names**
  (`ProteinGroupsFromLibrary`; [decision 0148](docs/decisions/0148-dia-protein-groups-come-from-the-library.md)). A DIA profile
  states its task's settings in the new `[metamorpheus_settings.dia_library_search]`.
- **The batch searches DIA deposits** when the question names `dia@2` ([decision 0151](docs/decisions/0151-the-batch-searches-dia-deposits.md)).
  It reads the runs' collision energy and takes the library that fits from the machine file's `[dia_libraries]`. With none, the
  deposit waits as `waiting_dia_library` until one is named. **Use what a DIA search identifies, not its amounts:** they failed our
  accuracy test, so no differential statistics are run and the delivery is flagged `dia_amounts_provisional`. A deposit an earlier
  release parked as `waiting_dia` needs `pxreprise batch retry`.
- **The batch takes deposits MassIVE hosts** ([decision 0150](docs/decisions/0150-the-batch-takes-deposits-massive-hosts.md)). Queue one by its
  ProteomeXchange accession and organism, with its SDRF in the question's `[designs]` folder; it is then screened, sized, fetched, searched
  and delivered like any other. Without the SDRF it waits as `waiting_massive_sdrf`; with no `.raw` run, as `waiting_massive_format`. A
  MassIVE deposit an earlier release settled as `waiting_other_repository` gets one more look by itself.
- **`library dia` now makes a library a DIA search can use:** each target with one permuted decoy, and every spectrum and time
  predicted on this computer ([decision 0149](docs/decisions/0149-dia-libraries-are-predicted-on-this-computer.md)). It asked
  Koina for times before, and made no decoys. It needs `--nce`, about 7 above the instrument's setting, and the machine file's
  `prosit_weights` ([docs/commands.md](docs/commands.md#library)). `--dissociation` is gone: the spectra are HCD.
- **Statistics keep each sample's individual when MetaMorpheus wrote no SDRF.** `pxreprise differential` reads
  `characteristics[individual]`, and the strata, from the search's `experiment.sdrf.tsv`. MetaMorpheus refuses to write it
  for a TMT search whose SDRF leaves out the kit's unused channels. The samples were then fitted as independent, so people
  measured before and after a treatment counted as twice as many people. Now the stage reads the SDRF the search was
  given, which every search keeps in `04_search/design` with its sha256. `individuals.source` says `design_sdrf`, and
  `datarepo` registers such a stage by the search record's inputs. A recorded SDRF that is gone or changed stops the stage.
  **Which to rerun:** a deposit whose `06_differential/provenance.json` says `the search wrote no SDRF` and whose SDRF gives
  one individual several samples.
- **MetaMorpheus 1.1.18 and mzLib 1.0.603.** On a label-free, a TMT and a DIA deposit, 1.1.18 gives the same tables as 1.1.17. Two fixes matter to a
  batch: a TMT search writes its SDRF when the input SDRF leaves out unused channels (MetaMorpheus #3088), and two searches started
  together no longer cost one of them matches (mzLib #1685). The engine and datarepo use mzLib 1.0.603 too.

## 1.2.0 (2026-12-21)

Three new profile versions run MetaMorpheus 1.1.17 with cleavage-blocking modifications respected in calibration, GPTMD
and search, trimethyl-lysine among them: `label-free-dda@19` and `tmt-dda@9`, on the agingPTM-v11 PTM databases (UniProt
2026_04), and `label-free-dda-lowres@13`. mzLib 1.0.602 corrects the differential statistics, whose p-values were too
small, and its mixed model no longer stalls on a protein as large as titin, so a batch can run statistics again.
ptmQtl's site pairs are `DEF-PTM-PAIR v4`, and its per-site trait fit, `DEF-SITE-TRAIT v3`, runs by default. The catalog
serves Reactome pathways and KEGG gene links (kegg's `DEF-REACTOME-MEMBERSHIP v2`, from Reactome release 96 or 97), a DIA
dataset's peptides and precursors (format 19), with or without its protein groups, each PTM site's modification category
and sequence window, and a site that was covered and never seen modified as a bound, not a measured zero (schema
0.0.19). A search worker can take whole searches from the batch. A question can split a deposit by cohort, give one
deposit its own protein databases, keep the differential stage off one deposit, and have its curated SDRF decide what a
deposit was enriched for; the differential stage takes a corrected SDRF that regroups a TMT search's plexes. Two fixes
matter to a running batch: a split set searched again no longer breaks the whole manifest (G211), and two searches at
once no longer share Chronologer's weights file (G214). aging's study layer moves to 0.8.0.

**MetaMorpheus:** 1.1.17 for the three new profile versions (below); 1.1.16 for the ones PXReprise 1.1.0 runs.

**Machine file:** new optional keys: `temp_dir`, and the search worker's `[worker] role` and `[workers] search_window`,
`search_quiet_hours` and `search_assignment_hours` (below). Nothing to change: by default temporary files go to a `temp`
folder under `work_root`, a worker probes, and no whole searches are assigned. One default moves: `[ptmqtl] site_traits` is
now on wherever `[ptmqtl]` names a `catalog`; set it to `false` to keep it off.

**Databases:** `label-free-dda@19` and `tmt-dda@9` need the agingPTM-v11 files in the machine's `database_dir` (UniProt
2026_04; their record is `data/ptm-db/agingPTM-v11`). `label-free-dda-lowres@13` reads agingPTM-v3, as before.

**Safe mid-batch?** Yes: swap the pin and its datarepo together, as usual. A question that splits by `cohort` loads only
on this release and ingests only with its datarepo: write such a block once both are live, since a question the running
pin cannot read stops the driver.

**Adopting:** a swap and a catalog rebuild, and **one step first for an instance that publishes a study layer: run
`datarepo study` again with this release before its first publish.** aging's layer moves to 0.8.0, and a build refuses a
study bundle of another layer. No stored bundle id moves and nothing is re-ingested: the build serves 0.0.17 and 0.0.18
bundles as written. The first publish derives every deposit's catalog rows once, since the catalog format moves to 19; a
deposit ingested or re-ingested on this release gets a new bundle id (schema 0.0.19, `cs-1.7.0`). An instance that
runs ptmQtl's engines runs `ptmqtl.site_pairs` and `ptmqtl.pool_pairs` again (`DEF-PTM-PAIR v4`, below), and
`ptmqtl.site_traits` (`DEF-SITE-TRAIT v3`) then runs at its publishes wherever `[ptmqtl]` names a catalog. An instance
that runs go's three engines runs them again over every dataset, since go's rows are now labelled v2 (below); on aging's
store that is 85 database files and about 330 searches, and aging's publish already runs them before each build. An
instance that wants Reactome served runs `kegg.reactome_release` once, on release 97's two files where any search used
UniProt 2026_04 databases (96 serves 2026_03 alone), and `kegg.reactome_membership` and `go.resolve_members` over its
datasets (below); without them the build serves the Reactome tables empty and says why.
**Differential statistics already stored are worth running again, once** (`pxreprise differential` over each delivered
search; no search is repeated): their p-values are too small (mzLib 1.0.602, below). The batch registers the new ones in
place of the old at its publishes.

- **GPTMD looks for ubiquitin's GG only where the protease leaves it: `label-free-dda@18`**
  ([decision 0110](docs/decisions/0110-protease-remnants-go-to-gptmd-by-protease.md)). Earlier versions offered GPTMD the
  trypsin remnant of ubiquitin (GG on K) for every deposit, so a Lys-C, Glu-C, Asp-N or chymotrypsin deposit could get GG
  sites that cannot be ubiquitin's. A profile's new `[protease_mods]` table maps a protease to the remnants it leaves, and
  a search adds them to GPTMD only for a deposit that protease cut (the union, for one cut file by file). @18 gives GG to
  trypsin, Arg-C, trypsin+Glu-C and trypsin+chymotrypsin, and the human SUMO-1 and SUMO-2/3 remnants to Asp-N; nothing
  else in it differs from @17. Every search's chemistry record now names the alkylating reagent in words
  (`alkylation_reagent`), and a GG offer on a deposit not known to use chloroacetamide carries a note: GG on K has the
  formula of two carbamidomethyls on one lysine, an iodoacetamide side reaction. A question takes it by naming
  `label-free-dda@18`; results already searched keep their version.
- **An enriched deposit whose MS2 is read in the ion trap is searched for what it was enriched for:
  `label-free-dda-lowres@12`** ([decision 0112](docs/decisions/0112-enriched-ion-trap-deposits-search-their-enriched-class.md)).
  The engine adds the enrichment modifications (phospho, GG, acetyl) as variable only in the probe search. An Orbitrap
  deposit's full search reaches them through GPTMD; the ion-trap profiles run no GPTMD, so their search placed the
  enriched modification only where the database annotates a site. Four enriched ion-trap deposits were searched so, their
  enrichment detected: PXD007035 (ubiquitin GG), PXD033430 and PXD057544 (acetyl-K) and PXD057502 (phospho). @12 is @11
  with `engine.enriched_variable`, the switch `tmt-dda@3` and later set: the classes a deposit enriches (phospho on S, T
  and Y, acetyl-K, succinyl-K, GG-K) are variable in its search, with up to 3 modifications a peptide, and provenance
  records them (`enriched_variable`). A deposit enriching nothing is searched exactly as under @11; nothing else in it
  differs. A question takes it by naming `label-free-dda-lowres@12`; results already searched keep their version.

- **mzLib 1.0.602** (from 1.0.601), in the engine and datarepo.
  - **Differential statistics are `diff-1.2`** (mzLib #1648). The p-values of 1.0.600 and 1.0.601 were too small: on
    label-free samples that do not differ, 10.6% of proteins had p < 0.05, and now 5.1% do. Each protein is summarized to
    one value per sample and those values are tested, as MSstats does. Effects move too, so never rank or pool `diff-1.0`
    and `diff-1.2` rows together. A protein with very many peptides no longer holds the stage for hours: PXD057307, whose
    titin had not finished after 39 hours, takes 7.4 minutes. No search is repeated.
  - **Protein tables of a MetaMorpheus built on 1.0.602 are read** (mzLib #1639): 1.0.601 could not parse some of their
    occupancy cells, and their sites were lost under the finding `occupancy_cells_unparsed`.
  - **Trimethyl-lysine counts as blocking trypsin** (mzLib #1647). ptmQtl's rule S2c takes mzLib's list, so `ptmqtl.site_pairs`
    now leaves out a trimethyl-lysine site read from a peptide that ends on it, unless the search itself respected
    cleavage-blocking modifications **on MetaMorpheus 1.1.17 or later** (ptmQtl D97; part of `DEF-PTM-PAIR v4`). A search that
    respected them on 1.1.13 to 1.1.16 ran on an mzLib that did not list trimethyl-lysine, so it could still end a peptide on
    one. Every other modification on mzLib's list keeps its lift from 1.1.13. The run record's `s2c_gate` says
    `trimethyl_lysine_lifted`. The searches themselves follow MetaMorpheus's own mzLib.
  - **An AI reader is warned about every TMT row made before `diff-1.2`,** not only those of the peptide model
    (`p_values_too_small`).
- **Three profile versions on MetaMorpheus 1.1.17: `label-free-dda@19`, `label-free-dda-lowres@13` and `tmt-dda@9`.** Each
  changes the release, which came out on 2026-12-21, and `@19` and `tmt-dda@9` also read the agingPTM-v11 PTM databases:
  - **agingPTM-v11** is cumulative, as v10, on the same UniProt release. It takes no GPTMD dimethyl-K, dimethyl-R or five
    lysine acylations, trimethyl-K only on histones, and hydroxyproline only before a collagen repeat's glycine (#120). A site
    on an acetyl-, GG- or trimethyl-lysine no longer counts a peptide cut at that lysine, which trypsin cannot do (285 sites;
    [decision 0134](docs/decisions/0134-a-site-on-a-blocked-lysine-does-not-count-a-peptide-cut-at-it.md)). Sites: human
    6,252, mouse 10,300, rat 1,663 (v10: 7,890, 13,186, 2,147).

  What 1.1.17 moves in their searches:
  - **the PEP q-value holds up on low-resolution data** (MetaMorpheus #3065): on PXD057544, nine mouse ion-trap files, 1.1.16
    keeps 105 target peptides at 1% and 1.1.17 keeps 4,718, where the q-value keeps 2,623. So `label-free-dda-lowres@13`
    keeps the PEP q-value filter;
  - **the PEP column prints an estimated error probability** (#3053). `PEP_QValue`, the q-values and every count are unchanged;
  - **GPTMD tests a modification on a fixed-modified residue in place of the fixed one**, as the search builds it (#3042).
    Until now carbamyl and nitrosyl on a carbamidomethylated Cys were scored on top of the carbamidomethyl, 57 Da off;
  - **every quantified search writes `QuantificationMethods.md`** beside its quantities (#3019).

  GPTMD keeps its one filter
  ([decision 0122](docs/decisions/0122-gptmd-keeps-the-improved-score-filter-alone.md)): also asking for fragment ions that
  pin each modification to its residue was measured, and it cost 11% to 31% of the modified peptidoforms, most of them real.
  A question takes the new versions by name; results already searched keep their version.
- **A question's curated SDRF decides what a deposit was enriched for** (G179). The screen reads the enrichment from the
  deposit's text, which describes the whole deposit, so each group of a split took the enrichment of any other: a total
  proteome beside a phospho arm was recorded as phospho-enriched, and a TMT profile searched it with phospho variable
  (PXD027540-leptotal and -meptotal, PXD054205-total).
  - Now an SDRF in `[designs]` whose `characteristics[enrichment process]` says one thing for every row wins: `no enrichment`
    is none, `enrichment of phosphorylated protein` is phospho, and an enrichment of no named kind (isolated granules) is
    `other`. A sheet that leaves a row open, or names two kinds, decides nothing, and the text stands as before.
  - A value curated in the manifest entry still wins over both, so a deposit already delivered keeps its value until its
    owner changes it. After a re-search the entry's note names the SDRF where the two differ.
  - `state.json`, the experiment record and the run labels name the source (`curated_sdrf`).
- **A question can keep the differential stage off one deposit** (`[exceptions.<acc>] differential = false`, or in one
  group of a split; G176, QuantProject 221 and aging REQ-QP-19). Until now only the machine file could turn the stage off,
  for every deposit. Such a deposit is searched and delivered as before, with no `06_differential`; its state entry
  records `differential_off` with the entry's reason, and its manifest note says `differential off`. A stage already on
  disk from before is never registered, at delivery or by the publish's catch-up. `differential = true` is refused, since
  it changes nothing. A question with this key loads only on this release.
- **A question can give one deposit its own protein databases** (`[exceptions.<acc>] extra_xml`, or in one group of a split; aging
  PXR-A237). Mice that carry a human gene were searched with no human sequence, so its peptides went to the mouse protein or were
  lost, and `[overlays.mouse]` would add the gene to every mouse search. The files are searched beside the profile's databases and
  the organism's overlays, for that deposit only, and provenance and the manifest note name each with its sha256. While a file is
  missing the deposit waits and downloads nothing. A question with this key loads only on this release.
- **A search run by hand can be told the cysteines were never alkylated** (`pxreprise search --alkylation none`; aging PXR-A294).
  The batch searches such a deposit with no cysteine modification under the question's `[exceptions]` `alkylation = "none"`,
  which `pxreprise search` cannot read, and an SDRF can name a reagent but not its absence. The option outranks the SDRF and
  the defaults, as the exception does, and provenance records the exception's source with the option as its evidence. Only
  `none` is taken, and only under a profile that reads each deposit's chemistry. Found on PXD035171: its reagent probe counted
  79.4% of 717 cysteines unmodified, while its protocol names chloroacetamide.
- **Statistics run again can replace the ones registered** (`datarepo run differential.register --replace`). A catalog serves
  one differential stage per bundle, so a stage run again over the same search was refused until the operator moved the old
  artefact out of the store by hand. With `--replace` it is registered, and no build serves the old one. Nothing is deleted:
  moving the new artefact out brings the old one back. With nothing registered yet, `--replace` changes nothing. The batch
  passes it, and before each publish registers every stage written after its registration, so statistics run again, by the
  batch or with `pxreprise differential`, reach the catalog with no hand step (at most 50 a publish). **Once a
  stage is replaced, 1.1.0 and earlier refuse to build that store.**
- **The catalog's descriptions fit statistics split by tissue and mzLib's `diff-1.2`.** `differential_results` says
  that each `stratum` has its own rows, and that rows of two `method_version`s are never ranked or pooled together.
- **`protein_genes` says why Ensembl does not back a gene link** (logs LOGS-X1). It carried only logs' first agreement column,
  `ensembl_xref_agrees`, where false has two meanings: Ensembl links the accession to another gene, or its xref has never seen
  the accession. The new column `ensembl_xref_agreement` (`agrees`, `silent` or `disagrees`, as `gene_resolutions` has it) tells
  them apart.
  - **Why:** logs' default view keeps `silent`, and a filter on the boolean drops it. On aging's catalog of 2026-12-10 that filter
    lost 2,727 accessions identified at 1%, in 238 datasets.
  - Filter on `ensembl_xref_agreement IN ('agrees', 'silent')`. The boolean is unchanged, and `describe()` now says what its
    false covers.
- **go's rows are labelled v2** (go 021, PXR-G16). Every release since PXReprise 1.0.0 builds on an mzLib from 1.0.598,
  which computes `go:DEF-ACCESSION-GO-ANNOTATION v2` and `go:DEF-GROUP-GO-ANNOTATION v2` (go D39: an entrapment entry
  carries no GO unless it comes from a foreign proteome), but go's three engines stamped their artefacts v1. They now
  write under v2, and the catalog's table descriptions say so. No row changes on a store whose databases give no
  entrapment entry GO; go knows of none in aging's. Run again on this release, each engine writes its artefacts under
  schema 0.0.19 and v2, and the build serves those and names the earlier ones in its `engine-coverage` note (`skipped,
  other schema`), as it does at any schema change, so nothing has to be moved out of the store by hand. The tests read
  go's fixture v2 (`go-view-v2-aad4426b`), whole and with its database split into two files, an isoform file apart from
  its entries as in aging's searches.
- **Reactome pathways and KEGG gene links, once per database file and per release, joined by the catalog** (catalog
  format 19; kegg's `kegg:DEF-REACTOME-MEMBERSHIP v2`, mzLib #1536, #1537 and #1576, and #1667 and #1670 in 1.0.602;
  GO's shape, kegg 010 to 014). No store holds Reactome yet: an instance that wants it runs the two engines below.
  - **New tables**, copied from kegg's two engines in both layouts, in every catalog and empty when nothing is served:
    `reactome_pathways`, `reactome_hierarchy` and `reactome_ancestors` (one Reactome release; `in_disease` marks Disease
    and everything under it), `reactome_membership` (each searched target database file's entries and the lowest-level
    pathways UniProt lists on them, isoform-scoped where UniProt says so, once per file), `reactome_species` (each file's
    species codes) and `kegg_gene_links` (KEGG GENES ids for link-outs only; no KEGG content).
  - **Derived at build, over every file a search read:** `protein_reactome` (each member of each search's non-decoy groups
    and each pathway it takes, or one row with its status: `no_reference`, `species_not_covered`, `no_entry`),
    `reactome_group_status` (every group once, on kegg's ladder `annotated > contaminant > no_entry >
    species_not_covered > no_reference`) and `reactome_group_pathways` (each group's pathways with `members_in_pathway`
    of `members`); a search's `annotation_sources` row is owned by `kegg`.
  - **The definition's two set-wide rules run at build** across a search's files: an organism's Reactome code, and an
    isoform's inheritance of its entry's pathways. Each membership artefact records what its file's species check
    dropped, per organism and per entry (mzLib #1667), so an isoform its file stripped of every reference inherits
    nothing, wherever its entry is, as mzLib over the whole set says. An entrapment entry other than a foreign-proteome
    one reads `shuffled_entrapment` in its file (mzLib #1670): it carries no pathway and no KEGG id and never inherits,
    and as a member it reads what an entry with no reference reads (`no_reference`, or `species_not_covered` where its
    organism has no reference; kegg D28). The build reproduces mzLib's hand-written expectation (mzLib #1675) row for
    row with the set as one file or split over three.
  - **The build fails** if a member of a served search has no status, a member's entry is not in its search's files, an
    organism has two Reactome codes (dataRepo KEGG-D6), or an organism's code one file read could be outvoted over the
    search's files (the one corner case per-file artefacts cannot see into; no UniProt proteome has it). A pathway id the
    release lacks reads `not_in_release` and is counted per file. A search without its artefacts is named in three
    `engine-coverage` notes and served no Reactome.
  - **kegg's two engines, new:** `kegg.reactome_release --input pathways=<ReactomePathways.txt> --input
    relation=<ReactomePathwaysRelation.txt>` (no accession; once per release, and only a release this datarepo lists by
    its two files' sha256s: release 96, the one UniProt 2026_03 cites, and release 97, the one UniProt 2026_04 cites
    (kegg 017); a catalog that serves searches on both uses 97) and `kegg.reactome_membership <PXD...>` (no
    `--input`; one artefact per searched target database file, as `go.annotate_databases`). Both run under
    `kegg:DEF-REACTOME-MEMBERSHIP v2`, write mzLib's own files, read them back with mzLib's readers as acceptance, record
    each file's sha256 and row count in `run.json`, and keep only the Parquet. The membership artefact's `engine_summary`
    also counts its entries under all four statuses and records the file's species codes, its dropped references per
    organism (`dropped_foreign_references_by_organism`), the entries the check left with none of their own
    (`accessions_with_all_references_dropped`) and UniProt's CC BY 4.0 attribution; the release artefact, Reactome's
    citation (CC0). Which entry each member takes is `go.resolve_members`', so Reactome needs that engine run too, even
    where no GO is served.
- **A corrected TMT SDRF may leave some channels' factor unknown** (`differential --sdrf`; PXR-T41, QuantProject 221).
  mzLib refused the whole design when any study channel's condition factor read `not available`, so PXD005953,
  PXD017786 and PXD032900-tmt could not be analysed. The stage now reads the SDRF with mzLib's
  `UnknownFactorIsOwnCondition`, and leaves each such channel out of every comparison: it stays a sample of the design
  and of the bundle, and is never compared. `samples_left_out` names each one with its `unknown_factors`, and
  `corrected_sdrf.unknown_factor_channels` counts them. A pooled reference's `not applicable` is a reference's, and is
  not counted. A search still refuses such an SDRF.
- **The differential stage analyses each stratum on its own** (GR-5; PXR-T40 and PXR-T43, QuantProject 221 and 227).
  Until now every sample of a deposit went into one analysis, so a deposit of two tissues or two subcellular fractions
  compared, say, old liver with young kidney in one model.
  - **The default strata:** an SDRF column named `organism part`, `cell type`, `preparation`, `fraction type`,
    `subcellular fraction` or `cellular component` (`characteristics[...]`, else `factor value[...]`). It is a stratum
    only where its known values differ among the samples analysed; a column with one value changes nothing.
  - **A stratum is never part of the condition.** A condition column that is a stratum (PXD025618's `factor
    value[subcellular fraction]`) is taken out, and each sample's condition is rebuilt from the others. The stage first
    checks that all of them give the condition the search wrote, and refuses the deposit (`strata_condition_mismatch`)
    if not.
  - **A sample whose stratum is `not available`** where others have a value is left out, and `samples_left_out` names it
    with its `unknown_strata`. It never becomes a stratum of its own.
  - **A question can name the strata** (`[exceptions.<acc>] strata = [...]`, or in one group of a split): SDRF columns, or
    `plex` for an isobaric deposit whose plexes hold the same animals (PXD059562). `[]` analyses every sample together.
    The question's list replaces the default one, and mzLib records it as `curated_marking`. `differential --strata`
    does the same by hand (`--strata none` for no strata). A question with this key loads only on this release.
  - **What changes for a delivered deposit:** its analysis, at G163's combined rerun, wherever its SDRF has two organism
    parts, cell types or fractions. No search is repeated. `provenance.json` records the strata in effect with their
    levels, those of the list that change nothing, the condition columns taken out, and the samples in each stratum.
- **A deposit can be split by cohort** (`[splits.<acc>] by = "cohort"`; aging PXR-A241, 2026-12-03). It is for a deposit
  that holds separate experiments on different animals or donors. Searched whole, its groups would be compared across the
  experiments.
  - PXD035171 is an ovariectomy study (eight mice at 14 months, ovariectomy or sham) and a young-against-old study (six
    mice, 4 or 24 months). It has one species, one tissue and one acquisition method, so none of the other reasons is
    true. One search would publish four comparisons across the two studies.
  - Each group names its raw files with `include_files`, as for any split, and gets its own search, statistics and bundle.
  - `cohort` is the engine's eighth reason (`SplitGroup.Reasons`) and datarepo's (`DatasetEntry.SplitReasons`).
  - The catalog's descriptions name it from that list.
  - A datarepo from 1.1.0 or earlier refuses `split_reason: cohort` at ingest.
- **A split set searched again no longer breaks the whole manifest** (G211). The engine writes a re-searched entry in place
  of the old one and keeps every key it does not write itself, since those are the owner's. `split_reason` was not on its
  list, so the old line stayed beside the new one. datarepo then refused the whole manifest as a duplicate key, and every
  later ingest and publish stopped, not only that deposit's. No split set had been searched again: on 1.1.0, take the line out
  of the entry by hand before `batch research` of a split set.
- **`pxreprise differential --sdrf` takes a corrected SDRF that regroups the plexes** (QuantProject PXR-T38, 2026-12-03).
  Until now it refused any change but `Sample Type`.
  - Keele 2023 (PXD034029) was searched with one plex per file: 240 files that are 20 plexes of 12 fractions. Its
    statistics come from the stored search with the corrected SDRF; no re-search.
  - **Why the stored search is enough:** the stage reads each PSM's reporter values per file and groups channels into
    plexes itself, and MetaMorpheus normalizes nothing by plex. So a (file, channel)'s values are the same whatever plex
    the design puts it in.
  - **Still refused:** a corrected SDRF that adds or leaves out a (file, channel), since the stored values would not cover
    it. Every other column may change: plex, sample name, condition, replicates, fraction and `Sample Type`.
  - **The stage analyses the corrected rows,** not the search's with the sample type copied in. Its `provenance.json`
    records, under `corrected_sdrf`, which columns changed in how many channels (`changed`) and the plexes before and
    after (`plexes`).
  - **The individuals come from the corrected SDRF** (`individuals.source` = `corrected_sdrf`), since it is the design
    analysed. A stage run before with `--sdrf`, whose search's SDRF named no individual but whose corrected SDRF does,
    took none; run again on this release, it fits the individual's random intercept.
  - **The conditions come from the corrected SDRF's own factors** when the search was designed by the engine's default,
    or when the corrected SDRF lacks the search's condition columns (AGING-D19, PXR-T39).
    - **Before:** the stage required the search's condition column of the corrected SDRF. A search the engine designed by
      default has the one column `factor value[group]`, every channel `all`. So the stage refused every curated design
      stating real factors (age, treatment), Keele's included.
    - **Now, a default-designed search:** its column never binds, even when the curated SDRF has a factor of that name
      among its own (PXD013172: group and age).
    - **Now, a curated design:** its columns are kept when the corrected SDRF has them all, so its correction keeps its
      conditions.
    - **Otherwise:** mzLib builds the condition from the corrected SDRF's factor value columns: the only one, or all of
      them in order.
    - **Recorded:** `corrected_sdrf.condition_columns` and `condition_columns_from` (`search` or `corrected_sdrf`) say
      which.
- **ptmQtl's site-trait fits are `ptmQtl:DEF-SITE-TRAIT v3`: runs seen in one form are kept, and the fit takes
  covariates** (ptmQtl G64's second half, D37, D90; PXR-P30, PXR-P31).
  - **One-form runs enter as counts.** `datarepo run ptmqtl.site_traits` read only runs with both forms quantified. It
    now reads the cells as type A does (bounds), and mzLib fits a ceiling, a floor, a count-only cell or a covered zero
    as "k of N covering peptidoforms carried the modification" (`BoundCellModel.Sampling`), with each sample's depth
    (log2 target PSMs, as type A's) in its detection link. A sample with no depth, or with no trait value, is left out
    of the fit, and counted.
  - **Peptidoform counts on every cell.** Every stored cell now takes the engine's covering and modified peptidoform
    counts for its run, not only count-only cells: a one-form cell enters as its count, and the detection link is fitted
    on every cell's counts. Type A reads them only on count-only cells, so its rows do not change. A one-form cell the
    engine does not see has no count, and is counted in `left_out`. So is a cell whose counts show another form, such as
    a ceiling (modified only) the engine counted as 0 of N: those counts are not taken (ptmQtl G68).
  - **Peptides several proteins share give a cell its counts where it has none** (ptmQtl D101). The engine counts peptides of one
    protein only, and MetaMorpheus's cell reads shared ones too, so 7 % of one-form cells were left out of the fit for want of
    counts. A form that is clear in everything but the protein (level 1 or 2D) is now placed in each protein it is listed under, by
    the sequence windows of that protein's stored sites. A cell with no counts of its own, or with counts of another form, takes the
    counts with these in, where they keep its form. No other cell changes, and type A does not read them. In the eight aging
    deposits with the most such cells, 34,065 without counts become 5,393; what is left is mostly ambiguous in its form, so it is
    unknown, not zero. The run record's `left_out` counts both.
  - **Covariates.** Every column of `--input traits` past `dataset`, `run`, `replicate`, `trait_id` and `value` is a
    categorical covariate named by its header (for example `sex`, `acquisition_batch`). The engine codes it as
    indicators against the level that sorts first, and names each term `<column>=<level>`. Every run needs a value, and
    a sample's runs must agree. A covariate with one level is not fitted. When the trait cannot be told apart from the
    covariates, no site is fitted. Every site's row has the status `CovariateConfounded` and no value (aging's
    `not_estimable:confounded`). Covariates that overlap one another and not the trait (each batch holds one sex) do not
    stop the fit: the redundant term is left out and named, and the trait's fit is the same whichever it is (ptmQtl D98).
    Which covariates to give is the consumer's rule (aging's DEF-AGE-EFFECT §3.3). Run depth is never one (§3.4).
  - **A site must be seen modified in three spectra** (ptmQtl D96, below), as for type A.
  - **One run per animal is fitted** (mzLib 1.0.602, #1629 and #1655). A site whose animals hold one run each used to be
    refused (`TooFewGroups`). It is now fitted without the animal term, and its run-to-run variance is moderated by the
    deposit's other sites. A call with fewer than three such sites gives them `NoScatterToBorrow`.
  - **`site_trait_fits.tsv` gains four columns:** `covariates` (the terms fitted, in the order of `covariate_effects`),
    `residual_variance_borrowed`, `counted_runs` and `replicate_term` (false when no animal holds two of the site's runs).
    The run record's `engine_summary` gains `covariates`, `covariates_not_fitted`, `covariate_terms_redundant`,
    `covariate_confounded` (which covariates, when the trait cannot be told apart from them) and `trait_depth`: the
    trait's Spearman correlation with depth over the samples fitted, shown as evidence and never used as a filter.
  - `trait_effects` keeps its columns. `definition_id` is `ptmQtl:DEF-SITE-TRAIT v3`, and so a new artefact id.
  - **Tests.** ptmQtl's reference case (now v7, `Fixtures/ptmqtl-reference-v7`) replaces v5. It adds D4, a deposit built for
    the fit (12 animals, 4 of them injected twice, 13 sites with one-form runs of every kind, age and sex crossed), and
    sex as a covariate of D1's and D4's fits. The pair rows of v5's deposits are unchanged.
  - **Cost:** with bounds the fit costs far more than without. On ptmQtl's timings (64 cores) the median deposit takes
    tens of seconds and their largest timed about 16 minutes per trait.
- **The batch runs ptmQtl's per-site trait fit by default.** `[ptmqtl] site_traits` was off until the pin carried
  DEF-SITE-TRAIT v3 (above). It now runs before each publish wherever `[ptmqtl]` names a `catalog` (the catalogs folder),
  and `site_traits = false` turns it off. With no catalog named, the log says it was not run.
- **A search with no per-file contaminant intensity share now records none, not 0** (dataRepo PXR-R97).
  - **Which searches:** every isobaric search, whose protein-group table has no label-free intensities, and a label-free
    search whose samples each span several files.
  - **Before:** `provenance.json`'s `contamination.intensity_share_median` and `intensity_share_max` read 0 beside an empty
    `intensity_share_per_file`. A reader took that 0 as a measurement: 88 of aging's deposits said no protein intensity
    was contaminant. `intensity_share_min` was already null there.
  - **Now:** all three are null when no file has a share. The `high_contamination` flag is raised only from real shares,
    as before.
  - **Stored searches keep their 0** until re-searched; datarepo reads a 0 beside an empty per-file map as not computed
    (dataRepo's side of PXR-R97).
- **The catalog serves a DIA dataset** (catalog format 19, dataRepo G158 (c)). No catalog has held one yet.
  - **Fixed: format 18 would serve a DIA dataset with no peptide accepted.** `peptidoforms_1pct` named no DIA rule, so it
    passed nothing, and so did everything read through it: the peptide index, the modifications placed, the site's counts.
    It now reads the peptide-level q-value, and a test fails on any rule the schema holds and the view does not name.
  - **Fixed: a DIA quantity was labelled `label_free_apex`.** Its `quant_scale` is `dia_fragment_area`, so a reader who
    never pools across scales never pools DIA with DDA.
  - New: `precursors_1pct`, `dataset_overview.n_precursors_1pct` (its PSM counts are NULL), and four `dia` checks that run
    where a DIA dataset is served. The site and the MCP tools say precursors where they say PSMs for DDA.
- **A DIA dataset can be served without its protein groups** (PXR-R98). MetaMorpheus writes them for every DIA search; a new
  manifest key says not to store them, and why:
  `leave_out: {protein_groups: <reason>}` ([operating.md](docs/data/operating.md)).
  - Its peptides, precursors, sites and quantities are unchanged. The reason is a finding, `protein_groups_left_out`.
  - **Not 0:** `dataset_overview.n_protein_groups_1pct` and `protein_datasets.n_protein_groups` are NULL, the site says "not
    included", and an MCP answer read from protein groups names the dataset. A DIA search that wrote no groups reads the same.
  - **The site's protein counts leave it out.** With no parsimony, a peptide counts for every accession it matches.
  - The key is in the bundle id. An entry without it keeps its id. Any other part, and any non-DIA entry, is refused.
    datarepo 1.1.0 and earlier ignore the key and store the groups, so ingest such a deposit on this release.
- **A DIA search that says what each quantity is can be ingested** (dataRepo G160). MetaMorpheus #3009, in no release yet, writes
  whether each precursor's quantity was measured, with the floor it was judged against, and an MS1 quantity. Until now the
  ingest refused such a file.
  - They are five new columns of `precursors`: `quantity_kind` (`Value`, `BelowFloor` or `NotLooked`), `quantity_floor`,
    `ms1_quantity`, `ms1_quantity_kind` and `ms1_quantity_floor`. They are NULL for a search by 1.1.16.
  - The MS1 quantity is not in `quant_values`, so no sum over a DIA dataset's quantities can mix it with the fragment areas.
  - A quantity that does not fit its kind is refused (QuantProject DEF-DIA-KIND), and a fifth `dia` check re-runs the rule
    on every catalog.
- **`datarepo prune` frees space in a store** (aging DATAREPO-93). It lists the bundles that a newer one replaced and the runs of
  an engine that no build serves, and deletes them with `--delete`. See
  [operating.md](docs/data/operating.md#freeing-space-in-the-store).
  - Whatever any catalog in the folders named reads is kept, as are a dataset that no catalog reads and a bundle ingested
    since the last publish.
  - Each deleted folder leaves its own record in `<store>/_pruned/`.
  - On aging's store it lists 458 bundles (69 GB) and 502 runs (31 GB).
- **`--study-latest` takes the newest delivery the build can load,** not the newest of all. A build refuses a delivery of another
  layer version, so a delivery from a newer datarepo stopped the older one's publish. It now loads its own newest, and prints a
  `note` naming the newer one it passed over. This helps from the release after this one: 1.1.0 still takes the newest of all.
- **An AI reader is told when a dataset is unfit for the use at hand.** The operator's `restrictions` and `excluded_runs` were in
  tables of their own, which a query of the numbers never met: aging restricts 91 datasets. Now a `datarepo_sql` answer that
  reads those numbers lists them, as `restricted_datasets` and `excluded_runs`, with each reason. No row is taken out.
- **An AI reader is told that the peptide model's p-values are too small** (QuantProject, DATAREPO-108). Label-free samples that do not
  differ get p < 0.05 for 10.6% of proteins, where 5% is right. An answer that reads `differential_results` now says so, in
  `p_values_too_small`. The statistics themselves are corrected when the method is, and run again.
- **A DIA search that lists its decoys is read right** (dataRepo G178; dia 016). MetaMorpheus #3028, in no release yet, makes
  the DIA task's three tables list the decoys that pass, labelled `D`, while results.txt still counts only targets and
  contaminants. The ingest now compares only those with results.txt, so such a search shows no count mismatch, and its
  bundle says how many decoy precursors it holds (`decoy_precursors`). The decoys are kept with their quantities, as a DDA
  search's decoy protein groups already are (about 5 million of aging's served quantities). `quant_values`' description now
  says so, and how to leave them out. Every 1% view, count and check is unchanged.
- **A search's own account of how it made its quantities is served** (QuantProject DATAREPO-M1). MetaMorpheus #3019, in no release
  yet, writes `QuantificationMethods.md` beside a search's quantities. The ingest keeps it in the bundle
  (`sources/QuantificationMethods.md`), and the catalog serves it as written in `quantification_methods`, one row per dataset
  (format 19). An answer that reads `quant_values`, and `describe` of it, names that table whenever it has a row. A search
  without the file gives the bundle it always did, so no stored bundle changes and nothing needs a re-ingest.
- **A DIA dataset's proteins take their gene and species names from the searched databases** where the protein-group table
  names none. Only the members of a protein group had them.
- **A PTM site's kind of modification** (PXR-R55, Alex's issue). `ptm_sites_by_chemistry` gains `mzlib_category`, the
  category MetaMorpheus wrote the modification under, the list `mzlib_categories`, and `sequence_window`. The build reads
  the category from what each bundle already holds, into `modification_categories`.
- **Statistics from mzLib 1.0.602 can be registered.** mzLib #1632 adds three columns to `DifferentialResults.tsv` that describe a
  slope's covariate (`n_covariate_values`, `covariate_min`, `covariate_max`), and `differential.register` refused any file but
  1.0.601's. It now reads both. `differential_results` has the three columns, NULL for a stage registered without them.
- **Fixed: a search on MetaMorpheus's PEP filter was flagged `unexplained`** in `catalog_reconciliation`, and named in
  `catalog_bundles.reconciliation_failed`, though its counts agree with its producer. The build recounted its PSMs on the
  q-value rule. All 18 such deposits on aging's catalog read so. They agree from the next rebuild.
- **An AI reader can read the catalog's first answer.** Asked what it holds, the MCP server listed every dataset and bundle: 171,000
  characters on aging's catalog, more than most AI clients let a tool return. A catalog of more than 25 datasets is now summarised
  in 17,000. Also, from what an outside reader met:
  - every table and column has a description, the catalog's own tables among them (`catalog_reconciliation`);
  - a definition that the catalog names and holds no text of can be looked up;
  - `low_core_use`, about the machine that ran the search, no longer counts in `dataset_overview.n_open_findings`;
  - a peptide's q-value is no longer described as a spectrum's (`peptidoforms.best_q_value`). `ptm_sites` reads spectra, so a site
    can pass 1% on a peptide that does not, and both descriptions now say so;
  - a search for `phosphorylation` also finds the sites that UniProt names `Phosphoserine`, which are most of them;
  - the `isobaric_channels_not_in_sdrf` finding names the channels it counts, not every channel;
  - the hint on a failed query is about what failed;
  - `differential_results.log2_effect` says which way it points: with young over aged, a protein that rises with age is below 0;
  - an answer from a working catalog no longer says both that its `catalog_id` is the whole citation and to cite a release;
  - a DIA dataset has a finding that says its quantities are of precursors alone (`dia_precursor_quantities_only`).
- **A file's PSMs, peptides and protein groups in the QC payload are counted under the search's own identification filter**
  (PXR-C15, qc's choice), where MetaMorpheus names one (1.1.15 and later). They were counted by the q-value and the notch
  together, which such a search does not use: on PXD053698 the files summed to 170,958 PSMs of the search's 208,222. The
  metrics and distributions describe the same PSMs. `definitions` names v2 of the three `pxreprise:DEF-*-1PCT-RUN`. Searches
  by earlier versions are unchanged.
- **A QC report names the filter its identifications passed:** the payload's `dataset.identification_filter`, e.g. `pep q-value` at
  0.01, as results.txt prints it. A search that names no filter (MetaMorpheus 1.1.14 and earlier) has none, and neither has a DIA
  search. **It needs qctemplates 0.5.0:** an earlier one refuses a payload with this field, so update it before the pin.
- **A file's contaminant share follows the search's own filter too** (`aging:DEF-CONTAM-PSM-RUN v3`, PXR-A276), where MetaMorpheus
  names one other than the notch. It was counted by the q-value and the notch together, so it described other PSMs than the counts
  beside it. Searches by MetaMorpheus 1.1.14 and earlier, and notch searches, keep v2.
- **Fixed: the QC payload of a search by MetaMorpheus 1.1.15 or later had no whole-search counts** (PXR-C16): no `dataset_psms`,
  `dataset_peptides` or `dataset_protein_groups`, so the report showed a dash for each. MetaMorpheus names the search's
  identification filter on those lines, and the builder knew only the older wording. It reads each wording now, and
  `definitions` names v2 of the three counts for such a search. A payload already stored keeps its gap until it is built again.
- **Fixed: a search by MetaMorpheus 1.1.15 or later had no PSM, peptide or protein-group count and no ID rate in `metrics`**
  (PXR-R84). Such a search counts by its own identification filter, which v1 of those definitions does not describe. The build now
  files the four numbers under v2, from the copies that each bundle keeps, so nothing is re-ingested. `metrics` gains
  `definition_version`, and an AI reader that asks for a definition whose versions differ is given each one. A dataset's page on the
  site shows its ID rate again.
- **Temporary files stay off the system drive** (machine file `temp_dir`). Any command given `--machine` now points `TEMP`,
  `TMP` and `TMPDIR` at the machine's temporary folder before it runs, for itself and every program it starts:
  MetaMorpheus, datarepo, FlashLFQ's PEP models, Chronologer. Before, they landed wherever the starting shell's `TEMP`
  pointed, usually the system drive, unless a start script set it. The default is a `temp` folder under `work_root`,
  created if missing. A machine file that does not load changes nothing, and the command reports it as before.
- **Two searches at once no longer share Chronologer's file** (G214; pep 005, 007). MetaMorpheus's PEP step writes
  Chronologer's weights to one fixed file name in the temporary folder. Two searches reaching PEP together overwrote each
  other's file, and one went on with SSRCalc3 instead, without an error: five of pep's 44 runs lost about 2% of their PSMs.
  Each MetaMorpheus run, probe or full search, now gets a folder of its own under the machine's `temp_dir`
  (`pxreprise-mm-<id>`), removed when the run ends. A folder still held by a file stays where `temp_dir` keeps it. It is
  needed until a MetaMorpheus release loads the weights from the assembly (mzLib #1685, open).
- **Fixed: a TMT dataset was flagged for its empty channels** (`isobaric_channels_not_in_sdrf`, a warning). It said that nothing is
  known about the sample in each one, when no sample was put in them. An ingest on `cs-1.7.0` counts only the channels that hold a sample,
  and the build leaves out a stored warning that counts only empty ones: 18 of the 21 on aging's catalog.
- **Fixed: a contaminant intensity share nobody computed was stored as 0** (`metrics`,
  `contamination_intensity_share_median` and `_max`). An ingest on `cs-1.7.0` stores none where no run has a share, and
  the build leaves out the 0 that a bundle written before holds: 88 of aging's 229, all 76 isobaric ones among them.
- **A search can read its spectral library without writing one: `search --library read`**
  ([decision 0115](docs/decisions/0115-a-search-worker-reads-a-frozen-library.md)). It reads the chain's current version,
  gives MetaMorpheus neither library switch, never opens `spectral_library_remote`, and builds or registers nothing after
  the search. Provenance records `mode: "read"` and the version read, and the library file is an input with its sha256. A
  chain with no version yet gives no library. This is how a search worker will search, and how the controller repeats a
  worker's search by hand for the equivalence test. Nothing changes for the batch.
- **A covered-zero occupancy is a bound** (QuantProject v3.44, OCCZERO-Q1). N PSMs covered the site and none carried the
  modification, so its occupancy is probably low. Four `ptm_stoichiometry` descriptions said it was a measured zero or
  let a reader take it for one. Schema 0.0.19 says it is censored from above: never averaged in as 0, never dropped as NA.
  No stored value changes. A new ingest (`cs-1.7.0`) copies v3.44's definition into its bundle.
- **The shared folder's layout and machine keys for a search worker** ([decision 0115](docs/decisions/0115-a-search-worker-reads-a-frozen-library.md);
  data only). `[worker] role = "search"` names a machine that searches whole the deposits it is assigned (its driver,
  below). `[workers]` gains `search_window` (default 0: no whole searches assigned), `search_quiet_hours` (2) and
  `search_assignment_hours` (72).
  The search worker has its own files on the share, beside the probe worker's: `search\assigned.tsv`,
  `search\assignments\<accession>\facts.json` (what only the controller knows: profile, chemistry, probe offsets),
  `search\out\<accession>\` (its packages, schema `pxreprise search package 1`, never with raw files) and
  `status\search.json`. Control, software, database sets, library sets and the question stay shared.
- **A pair says when it holds a modification that is often a wrong identification** (ptmQtl D99; `ptmQtl:DEF-PTM-PAIR v4`). Thirteen
  kinds of modification are often wrong when the search itself proposes them, and seeing them again does not help. On aging's
  catalog of 2026-12-19, 45,961 of 69,611 co-varying calls (66 %) hold one.
  - **Kept and labelled, never dropped.** `ptm_pairs` gains the flag `doubtful_modification` and the column `max_share_right`
    (schema 0.0.19): how many of that kind can be right, at most, the lower one where both sides are doubtful. It belongs to the
    kind of modification, measured over other datasets by where its peptides elute (predictSpectra); it is not the chance that one
    pair is right.
  - **Which:** citrulline (14 %), hydroxylysine (48 %), hydroxyproline (50 %) unless directly before a collagen repeat's glycine,
    methyl- and dimethylarginine (59 and 24 %), dimethyllysine (30 %), trimethyllysine (41 %) unless on a histone, and butyryl-,
    crotonyl-, glutaryl-, hydroxybutyryl-, malonyl- and succinyllysine (3 to 29 %). A site UniProt annotates is never one, and in a
    pooled pair one dataset that names it so is enough.
  - **Lead with the pairs without it.** Each run record's `calls` gives them first, then all. The MCP server says so in every
    answer that reads `ptm_pairs`.
  - **To adopt it,** nothing past the rerun `DEF-PTM-PAIR v4` needs anyway (below). A row written before is not labelled, and the
    server says those were never checked. A catalog of such rows alone still has the column.
  - **Tests.** ptmQtl's reference case v7 (`Fixtures/ptmqtl-reference-v7`) replaces v6, which was in no release. It keeps every
    value of v6 and adds two deposits for the label.
- **A modification must be seen in three spectra before ptmQtl tests it** (ptmQtl D96; `ptmQtl:DEF-PTM-PAIR v4`). A site that a
  deposit's whole-proteome runs show modified in fewer than 3 spectra is left out of its co-varying pairs (type A).
  - **Why:** a modification seen once is often a wrong identification. By decoys, over 186 deposits, 25 % of modified
    peptidoforms with one match are wrong, and 4 % of those with three or more (under the notch q-value).
  - The spectra are `ptm_stoichiometry.n_modified_psms`, summed over those runs. The sites left out are counted in the run
    record's `left_out`.
  - Site-trait fits leave out the same sites (`DEF-SITE-TRAIT v3`, above). Same-molecule pairs (type P) are unchanged.
  - **To adopt it, run `ptmqtl.site_pairs` again on every deposit it has run on, then `ptmqtl.pool_pairs`.** The batch's catch-up
    does not: it runs only deposits with no result recorded. Until then, `pool_pairs` refuses a pool that holds a v3 deposit,
    and a publish still goes on.
  - **Tests.** ptmQtl's reference case, now v7 (above), is reproduced row for row.
- **Library sets for a search worker: `worker libraries` and `worker release --library-set`**
  ([decision 0115](docs/decisions/0115-a-search-worker-reads-a-frozen-library.md)). `worker libraries` freezes this
  machine's spectral library chains into the share's `libraries\<time>\`: each chain's current version, a registry of only
  those (so a search planned on the copy reads exactly what this machine would read now), `set.json` and `SHA256SUMS`, put
  in place whole. A release names the set in `control\current.toml` (`library_set`, written only once a release names
  one), and `control\releases.tsv` gains a `library_set` column at its end, an older file's header with it. Name a set
  only once every worker runs this release: an older build refuses a `current.toml` key it does not know.
- **The search worker's driver** ([decision 0115](docs/decisions/0115-a-search-worker-reads-a-frozen-library.md)). A machine
  with `[worker] role = "search"` now runs: for each deposit in `search\assigned.tsv` it takes the controller's facts
  (`facts.json`: the profile, the probe's precursor offsets, a reagent the probe named, a label the probe's spectra decided,
  the enriched classes) into its own state, fetches the deposit whole from PRIDE, runs the full QC and the search the
  controller runs (the same code), reading the release's library set and writing no library, then deletes the raws and
  the per-file tables (cleanup and prune) and hands the search back in `search\out\<accession>\` with its logs and state,
  never with raw files. Any end is handed back, a failed search or a QC refusal included; a fetch PRIDE could not finish
  is tried again later. It starts only when `control\current.toml` names a database set and a library set and its copies
  match them, stops between deposits on STOP or a new release, searches again a search a restart cut off, and hands a
  package off again without searching again when the copy failed. It never ingests, publishes, runs the qc payload,
  differential or ptmQtl stages, or builds a library.
- **Fixed: a library PXReprise builds from a search's PSMs gave a neutral-loss ion its charge for an intensity**
  ([decision 0092](docs/decisions/0092-one-spectral-library-per-fragmentation-type.md), the ion-trap chains). mzLib 1.0.601 reads
  "(y11-97.98)+1:2094" so; mzLib #1644 fixes it, in no release yet, and this build reads the value itself. On a real Orbitrap
  search, the 71 spectra with such an ion now match MetaMorpheus's own library update (worst cosine 0.047 before,
  above 0.99999999 now). Versions already built keep their peaks until they are repaired. And where PEP was not trained for
  every PSM, no library is built, since the PSM table does not say which ones passed; the search says so in its flags.
- **The controller leaves whole searches to a search worker** ([decision 0115](docs/decisions/0115-a-search-worker-reads-a-frozen-library.md)).
  With `[workers] search_window` above 0, a deposit that passed its probe goes to the search worker while fewer than that
  many are out (status `assigned_to_search_worker`): its facts, then its row in `search\assigned.tsv`. No walk here takes it
  meanwhile, and a copy of it deposited under another accession is still screened out. It is taken back, and searched here
  with no second probe, when the worker is quiet (`search_quiet_hours`) or the assignment is too old
  (`search_assignment_hours`; not assigned again). DIA deposits, deposits already downloaded, and everything while STOP
  drains stay here. `search_window` is 0 by default, and then nothing changes.
- **The controller takes a returned search in** ([decision 0115](docs/decisions/0115-a-search-worker-reads-a-frozen-library.md)).
  A finished search from the search worker is checked, moved here, and finished and delivered as one run here.
  - **Its paths become this machine's.** Every database the search read, and its library, must be here with the same bytes, or
    the deposit is searched here instead. The worker's own record is kept.
  - **Its library version is built here,** from the search's PSMs, onto the chain's current version (one chain, one writer).
  - **A damaged package, or one from another release,** is assigned again, three times at most. A failed search or a QC refusal
    is recorded as if it had happened here.
  - A batch that stops half-way through taking one in goes on at its next start.
- **Fixed: a program reading `state.json`, `batch.log` or the manifest at the wrong moment could end the batch,** and the searches
  under way with it. Windows refuses a write to a file that another program has open, and the driver took the refusal as fatal.
  It now tries again for up to 30 s. A log line still refused then goes to stderr only.
- **Fixed: a search worker could not delete its copy of a delivered deposit,** since a search's written SDRF is read-only and
  Windows refuses to delete a folder that holds one.
- **aging's study layer 0.8.0** (aging DATAREPO-92, -104, -106; `DEF-AGE-EFFECT v4`, `-META v1.7`, `DEF-LIFE-COURSE v1`). See
  [study.md](docs/data/study.md).
  - A deposit's old-against-young difference is an age effect of its own kind (`effect_kind = stage_contrast`), beside the
    slopes and never pooled with them.
  - Each effect names its species' lifespan and life stages. The view `age_effects_by_lifespan` gives a slope per tenth of
    the species' lifespan.
  - A refusal is a status row in QuantProject's vocabulary, so a new reason never refuses a delivery.
  - Two rows for one effect are refused even where the key has empty cells, which a slope's always has.
  - A build refuses an age effect whose organism is not its dataset's own, or that counts more samples than the dataset has
    assays. Nothing checked either, so invented rows could be served.
  - A pooled effect counts its studies (`n_studies`, `study_ids`) apart from its datasets: several datasets of one study are one
    vote. `n_studies_shared` counts the studies whose number the protein shares with others in its group.

## 1.1.0 (2026-12-02)

The batch registers each deposit's differential stage in the store itself, so the catalog serves it with no operator's
step, and `differential.register` now binds a stage run with a corrected SDRF to the bundle's identical copy of that
SDRF (PXR-R95). `pxreprise fetch --repository massive` fetches a deposit that MassIVE hosts. A question can split a
deposit by acquisition, and give a split group its own `by`. And the engine has a DIA
search mode: the `dia@1` profile, on MetaMorpheus 1.1.16's DIA library search, which `pxreprise search` runs by hand;
the batch does not route DIA deposits to it yet. `pxreprise library dia` builds a DIA library's targets from a spectral
library chain; their decoys wait for a recipe that passes dia's benchmark. datarepo ingests a DIA library search (schema
0.0.18, ingest path `cs-1.6.0`), and still serves the 0.0.17 bundles that 1.0.0 to 1.0.3 wrote.

**MetaMorpheus:** unchanged. `dia@1` runs 1.1.16, the release the DDA profiles already run.

**Machine file:** no new key. `dia@1` uses the machine's `"1.1.16"` entry.

**Safe mid-batch?** Yes: swap the pin and its datarepo together, as usual. No DDA search changes, and `dia@1` is
pending, so the batch searches nothing under it. The ingest path moves to `cs-1.6.0`. A deposit ingested after the swap
gets a schema 0.0.18 bundle; those ingested before keep their 0.0.17 bundles, which the build serves beside them. A
question that splits by `acquisition`, or gives a group its own `by`, loads only on this release and ingests only with
its datarepo: write such a block once both are live, since a question the running pin cannot read stops the driver.

**Adopting:** a swap only. The publishes after the swap register every delivered deposit's stage not yet registered,
50 a publish, so no one-time `differential.register` pass is needed. That includes each stage 1.0.3 refused only
because it read a corrected SDRF the bundle holds as its `sdrf` source (PXR-R95; six on aging), since an operator's
refusal is not recorded in `state.json`. No stored bundle id moves, and nothing needs
re-ingesting: the build serves 0.0.17 bundles as written. A deposit ingested or re-ingested on this release gets a new
bundle id (schema 0.0.18, `cs-1.6.0`). On a search whose rule is not the plain q-value (a PEP or notch rule), that
re-ingest places sites by the search's own rule (PXR-R86), so its `ptm_sites` change. A notch-rule search (212 of the
220 served deposits) loses the sites that only PSMs rejected on their notch supported: its modified peptidoforms with a
site-placing PSM fall by 1.5% (dataRepo's count over the served PSMs, a bound on sites). A PEP search gains the sites of
the PSMs its rule accepts.

- **The batch registers each differential stage** (`datarepo run differential.register`, from 1.0.3's catalog format 18).
  - After a deposit's ingest succeeds, it registers the deposit's `06_differential` against the bundle that ingest wrote
    (`--bundle <PXD>=<id>`). A re-searched deposit has several bundles, and a stage binds only to the search it read.
    Where the ingest's reply names no bundle, it takes the newest one (`--latest`).
  - Before each publish builds the catalog, it registers up to 50 delivered deposits that have a stage on disk and no
    registration recorded, each against its newest bundle. These are the deposits delivered before this release, and
    stages written outside the batch. Registering a stage already in the store is "already done" and writes nothing.
  - A deposit with no stage (the machine turns the stage off, or it failed) has nothing to register.
  - The result is kept in `state.json` (`differential_register_rc`, `_artefact`, `_bundle`, `_out`, `_log`) and in
    batch.log (`DIFFERENTIAL registered`). A failure never fails a delivery or a publish, and a recorded result is not
    retried: a refusal says why, for an operator to decide.
- **`pxreprise fetch --repository massive`** fetches a deposit that MassIVE hosts, by its PXD or MSV accession.
  - Its files land in the same folders, with the same manifest and provenance as a PRIDE fetch, so `qc`, `search` and
    datarepo's ingest read them unchanged. Its single-file Thermo `.raw` runs are fetched; other runs are counted and
    flagged.
  - MassIVE gives no checksum, so each file is checked by size, and the fetch records its own SHA-256.
- **A DIA search mode** ([decision 0072](docs/decisions/0072-dia-search-mode.md)): the `dia@1` profile (status
  `pending`), keyed on the DIA task's own tables. No DDA reader takes a DIA folder, and no DIA reader a DDA table.
  - **The search:** MetaMorpheus 1.1.16's `DiaLibrarySearch` task alone, on its own default settings but the thread
    count; its q-value threshold is its `FilterThreshold`, 0.01. The protein databases are `label-free-dda@17`'s.
  - **The library:** `pxreprise search --profile dia@1 --dia-library <prepared .msl>`. A path holding "contaminant" or
    "crap" is refused: MetaMorpheus would flag it as a contaminant database. `04_search/provenance.json` lists it as an
    input with role `spectral_library`: its sha256, its target and decoy entries, its distinct target precursors, and its
    build record (the `.json` beside it) by path and sha256. The target counts are every non-decoy entry, the contaminant
    library's included (an `.msl` marks no contaminants; MetaMorpheus labels `C` from the protein databases), so they
    cover the same entries as `results.txt`'s target counts. The design step's `ExperimentalDesign.tsv` is listed with
    role `experimental_design`.
  - **The checks:** `AllDiaPrecursors.tsv`, `AllDiaPeptides.tsv` and `results.txt` are required. A missing
    `AllDiaProteinGroups.tsv` is a flag (`dia_protein_groups_missing`): 1.1.16 writes none when no decoy peptide names a
    decoy protein. A run MetaMorpheus skipped is a flag (`dia_runs_skipped`); a run `results.txt` does not name fails
    the search. MetaMorpheus keys a DIA run by its file name alone, so two spectra files of one name (in any case) are
    refused before the search, and a search folder with more than one DIA task folder is refused where it is read.
  - **The numbers:** the headline `All target precursors with q-value <= t: N`, parsed with its threshold, in
    `dia_precursors` with each run's count (`pxreprise:DEF-DIA-PRECURSOR-1PCT`, `-RUN`); the contaminant share of the
    precursor rows in `dia_contamination` (`pxreprise:DEF-DIA-CONTAM-PRECURSOR`), only under the table's
    `# contaminants: assessed`. No PSM count, identification rate or identification filter is recorded.
  - **The design check waits:** 1.1.16's DIA task reads no design and its protein-group table has no per-sample
    columns (`design_check` says so).
  - **Downstream:** the manifest entry writes `acquisition: DIA`, `quant_method: label-free`, the MetaMorpheus release and
    `search_results` as the `Task1DiaLibrarySearchTask` folder. The QC payload of a DIA search carries each run's MS2
    count and `calibration_ok` only, since its identification metrics are defined on PSMs. Pruning finds nothing to
    delete in a DIA folder, and `differential` refuses one until the DIA statistics are built.
  - The batch does not fetch from MassIVE yet. Until it does, a deposit hosted there still waits as
    `waiting_other_repository`.
- **`pxreprise library dia <chain>`** builds the targets of a DIA search's library from a spectral library chain and
  the searches that built it (`--machine`, `--databases`, `--out`; `--version` and `--dissociation` optional). It reads
  the chain and never writes it. It writes `<chain>.v<NNN>.dia-targets.msl` and a `.msl.json` record that holds every
  step inline, so a bundle that copies the one record names the whole build (dataRepo's PXR-R92).
  - **The searches:** every version a search wrote or updated, in order, less the deposits a repair took out. Each is
    read from the folder it ran in, which for a re-searched deposit is the first folder moved aside after the version.
    Where that folder is gone, the deposit's later search is read, and the record marks the version (`read: a later
    search`, `own_search: deleted`).
  - **The contaminant library:** MetaMorpheus writes no contaminant spectra into its libraries, so the searches'
    contaminant rows at 1% give them, the best per precursor, as the engine's own library update makes a spectrum. The
    chain's entry is kept for a precursor in both.
  - **The swap and the replay:** every time becomes Prosit 2025's predicted iRT (Koina), with Chronologer for
    unmodified peptides of 31 to 50 residues. Then each search's runs put their measured times on iRT through mzLib's
    `UpdateRetentionTimesAndSave`, each run once: a run is known by its raw file's sha256 from the search's provenance
    (by its file name where there is none), and each search lists the runs it did not feed and what fed them.
  - **The accessions:** the union of the 1% identifications' accessions for each base sequence, of the entry's own class.
    A target still without one takes every protein of `--databases` that contains its base sequence.
  - **No decoys yet.** The decoy recipe (mzLib #1631) failed dia's entrapment benchmark, so `dia@1` searches no targets
    built here until a recipe passes.
- **`datarepo run differential.register` refuses a second stage for a bundle.** Up to 1.0.3 it wrote one, and then
  every `build` over that bundle refused until the operator moved one out. Now the second registration is refused, and
  the refusal names the artefact already registered and the stage folder it came from. A stage re-run over the same
  search is the usual way to meet it. An artefact the build would skip does not count: one of a schema version it does
  not serve, or one of an older served version registered from the same inputs, which the new registration replaces.
  `build` still refuses two that it finds, such as one copied in by hand. A registration that is "already done" (the
  same folder again) is unchanged. No artefact or row changes.
- **`datarepo run differential.register` binds a stage's corrected SDRF to the bundle's copy of it** (PXR-R95). A stage
  run with `--sdrf` names that file `corrected_sdrf`, and the ingest keeps the same file as the bundle's `sdrf` source
  when the manifest names it as `operator_sdrf`. Up to 1.0.3 the roles never matched, so every such stage was refused,
  even over a bundle holding the identical file. It now binds when its file name and sha256 are both the bundle's `sdrf`
  source's. Any other SDRF is still refused, and the refusal names the bundle's. No bundle, artefact or row changes. The
  batch does not retry a refusal it recorded, so register those stages again once this release is live.
- **`datarepo build` can serve bundles of an older schema, under the minor rule** (dataRepo's D75, built for the DIA
  ingest). Schema 0.0.17 is listed, so a build serves the 0.0.17 bundles that PXReprise 1.0.0 to 1.0.3 wrote beside
  0.0.18's, with no re-ingest.
  - Only a version whose changes since are all additions (a table, a column that may be NULL, an enum value) can be
    listed. A test diffs its frozen copy against the working schema and fails on anything else.
  - A bundle of a listed version is served with no re-ingest. A column it lacks reads NULL, a table it lacks holds none
    of its rows, and `catalog_bundles.schema_version` keeps its version. A passing `catalog_checks` row of kind `schema`
    names each such bundle.
  - Engine artefacts of a listed version are served under the same rule when every core table they wrote is unchanged
    since. A re-run of the same engine on the same inputs under a newer schema replaces the older artefact.
  - The ptmQtl engines read a bundle of a listed version too.
- **Schema 0.0.18 and ingest path `cs-1.6.0`** (the DIA ingest, dataRepo's G158 (b)). Every change from 0.0.17 is an
  addition, so 0.0.17 is frozen in `schemas/datarepo/releases/` and its bundles are served (above). A bundle written
  now hashes 0.0.18 and `cs-1.6.0`, so its id is not the id 1.0.3 wrote for the same inputs.
  - **`datarepo ingest` reads a DIA library search** (`acquisition: DIA`, MetaMorpheus 1.1.16's `AllDia*` tables).
    The bundle has LFQ's shape:
    - a new `precursors` table, one row per run and precursor, with its run and global q-values and its retention
      times;
    - each filled `Precursor Quantity` in `quant_values` (`feature_type = precursor`, QuantProject's `DEF-DIA-PREC`
      v3.38), with `detection_type` NULL;
    - peptidoforms from both tables, with the new `peptide_q_value`;
    - protein groups and proteins as for DDA, and sites from the passing precursors, as the library placed them;
    - the library's name and sha256 on `datasets`, the search's rule `dia_q_value`, and the build record, calibration
      tables and design copied as sources.
  - **No PSMs, fragment ions or occupancy in a DIA bundle.** The search writes no PSMs, and occupancy comes only from
    MetaMorpheus's DIA writer.
  - **Refused:**
    - a DIA search cut at another threshold than 0.01;
    - a library build record that describes another file than the one searched;
    - a filled `Quantity State`, `Quantity Floor` or `MS1 Quantity` cell, since they have no column yet;
    - a run with rows that the provenance lists as skipped, or a run with none that it does not list;
    - a folder that disagrees with the entry's `acquisition`.
  - **A DDA PSM places sites when it passes the search's own rule** (PXR-R86), not the plain q-value. A notch-rule
    search's PSMs rejected on their notch no longer place sites, and a PEP search's accepted PSMs gain theirs.
  - **`runs.source_repository`** (PXR-R87) names the archive the files came from (PRIDE when the fetch manifest names
    none). A searched file's checksums are found by its name whatever PRIDE's category for it.
- **A split by `acquisition`, and a group's own `by`** (`[splits]`; aging's G162, for two MassIVE deposits).
  - `by = "acquisition"`: the deposit's runs differ in acquisition (DDA and DIA, or MS2 and SPS-MS3 reporter scans), each
    group searched on its own. PXD052072 acquired each TMT fraction twice, with SPS-MS3 and with MS2 reporter scans, which
    must never be quantified together. datarepo takes the same word as a manifest entry's `split_reason`; until now it
    refused it, and one unknown reason refuses the whole manifest.
  - A group may give its own `by`, one of the same words: it is that group's `split_reason`, so one deposit can give two.
    PXD070000 splits its DDA runs by region (`tissue`, the deposit's `by`) and its DIA runs off by `acquisition`. A
    group whose `by` is `species` names its own `species`, whatever the deposit's `by` is.
  - The catalog's descriptions of `split_reason` name the new word, as they read datarepo's list.

## 1.0.3 (2026-11-28)

datarepo's differential layer: `datarepo run differential.register` registers a deposit's `06_differential` stage
beside the bundle of the search it read, and `build` serves it in seven `differential_*` tables (catalog format 18).
Also, ptmQtl's pooling no longer refuses a whole species because one site is keyed two ways across deposits: it leaves
that site out and counts it.

**MetaMorpheus:** unchanged. The profiles and MetaMorpheus versions are 1.0.0's.

**Machine file:** no new key. `datarepo` must name this release's datarepo (the `datarepo` folder of its archive), as
for every release: a batch refuses any other at its start.

**Safe mid-batch?** Yes: swap the pin and its datarepo together, as usual. No search, ingest or bundle changes. The
pooling change applies from the next `ptmqtl.pool_pairs` run, at the next publish.

**Adopting:** a swap and a catalog rebuild, plus one `differential.register` per deposit whose run folder has a
`06_differential/` stage. There is no re-ingest. No bundle id moves, and the ingest path stays `cs-1.5.0`. The catalog
format moves from 17 to 18, so every catalog id moves at the rebuild. Each registration copies its stage into the store
(`_engine/differential.register/`), at about the stage folder's size. On real stages that was 1 MB for a stage that
analysed nothing, up to 342 MB for PXD011741-cortex's isobaric stage, most of it its 258 MB `isobaric/IsobaricPsms.tsv`.
No pooled ptmQtl artefact already written changes: a pool that held a site keyed two ways refused, so none exists.

- **`ptmqtl.pool_pairs` leaves out a site keyed two ways, and counts it** (ptmQtl's decision D92). Each deposit keys a
  modified site by the UNIMOD id its own `ptm_sites` gives the modification, or by the modification's name where it gives
  none. A site keyed both ways across the deposits being pooled (on aging: P46783 R158, symmetric dimethylarginine,
  `UNIMOD:36` in PXD027318 and by name in PXD032202) made the pool refuse, so nothing was written for the species.
  - Such a site is now left out in every deposit, with every pair that holds it.
  - It is counted as `S5 sites left out: two cross-dataset keys` and `S5 dataset pairs left out: two cross-dataset keys`,
    apart from `D35 dataset pairs left out`. Its windows no longer enter D35's tally, so it is not counted twice.
  - The run record's `engine_summary.two_key_sites` lists each such site with its keys.
  - Every other pair pools as before. `ptmQtl:DEF-PTM-PAIR` stays v3.

### datarepo

- **`differential.register`** (new engine). It takes `--input stage=<run>/<PXD>/06_differential` and one accession. It
  computes nothing. It refuses a stage unless every input the stage recorded is a source of the bundle, by sha256, or a
  file the bundle's own copy of its search record lists by sha256 (MetaMorpheus's written `experiment.sdrf.tsv`). Each
  input an analysis's metadata names by file must be the bundle's source of the same role. `observation_table`, which
  names no file, is recorded and not bound (PXR-R85, option A). Both tables must have exactly mzLib's `diff-1.0`
  header, and every cell must read as its column's type. The stage's counts must agree with its files. Every file of the
  stage is kept in the artefact. A stage that analysed nothing (`one_condition`) is registered too.
- **Catalog format 18:** `differential_stages`, `differential_analyses`, `differential_results`,
  `differential_decisions`, `differential_exclusions`, `differential_findings` and `differential_files`, in every
  catalog, empty when no stage is registered. Two stages for one bundle are refused.

## 1.0.2 (2026-11-27)

Three changes to the batch: a requeued deposit is delivered from its new search (G144), each probe file is searched on
its own (G143), and a deposit hosted at another repository settles by name. Also the v2 texts of the dataset 1% counts
and the ID rate, and `datarepo-host`, a separate program that serves a catalog's MCP tools over HTTP.

**MetaMorpheus:** unchanged. The profiles and MetaMorpheus versions are 1.0.0's.

**Machine file:** no new key. `datarepo` must name this release's datarepo (the `datarepo` folder of its archive), as
for every release: a batch refuses any other at its start.

**Safe mid-batch?** Yes: swap the pin and its datarepo together, as usual. No search changes, and a deposit already
delivered keeps its bundle. The probe changes apply from the next deposit probed.

**Adopting:** a swap only. No bundle id moves, and the ingest path stays `cs-1.5.0`. For a batch:
- a deposit PRIDE has no record of, hosted at another repository, settles as `waiting_other_repository` at its next pass,
  instead of being tried every pass;
- a probe searches each of its files on its own, each while the next file downloads, so a slow file no longer loses the
  other two;
- a requeued deposit whose manifest entry an earlier search wrote is delivered from its new search. A deposit that 1.0.1
  searched again this way, and delivered from its old search, is delivered from a new one when it is next searched (a
  requeue, or `batch research`).

Nothing for a store. `datarepo-host` is a separate program (`src/PXReprise.Host`), and the release archives do not carry
it yet: build it from the source.

- **A requeued deposit is delivered from its new search, not its old one** (G144).
  - **Before:** the manifest kept a deposit's existing entry unless the deposit had been re-searched with
    `batch research`. So a deposit requeued another way (`batch retry`, a requeue) was searched again, but its ingest read
    the outputs the old entry named.
    - The ingest reported `unchanged`, yet the log said `MANIFEST entry appended` and `delivery: delivered`.
    - On aging, 2026-11-27: PXD027318 and PXD036557, whose entries were the Python batch's (MetaMorpheus 1.1.11).
  - **Now:** an entry is kept only when it describes this search: the same run folder and search results, MetaMorpheus
    release and file count.
    - Any other entry is replaced, as a re-search replaces one. It keeps what its owner wrote (status, owner's fields,
      flags, enrichment) and quotes its old notes, under a `REPLACED:` note naming the search it described.
    - The log says `MANIFEST entry appended`, `replaced` or `kept`.
- **Each probe file is searched on its own** (G143; the user, 2026-11-27: "it could run three separate 1 file runs").
  - **Before:** a profile with a probe search searched its three probe files in one MetaMorpheus run. A run that ran
    out of time lost all three: PXD031710's ion-trap files did so at 240 min.
  - **Now:** each file has its own run, into `02c_probe_search\<file>`, one after another, each under the probe's time
    limit. The measures and the judge were already per run.
  - **A file whose search fails loses only itself.** The deposit is judged on the files that finished, and the state
    names the others (`probe_search_unfinished`). A later probe whose every file finishes clears it.
  - **A file that runs out of time ends the searching,** since the probe files are alike. A search killed for using no
    CPU (hung) is a failure, not a timeout.
  - **Only a probe in which no file finished is `probe_search_failed`.**
  - **The reagent probe reads the files whose search finished.**
  - **Each file's FDR is now its own,** not the three files' together.
  - **A file is searched while the next one downloads** ("the runs could begin as each file finishes its own
    download").
    - Once a probe file is verified, its own QC checks it, and it is searched under the profile and chemistry the probe
      had before the download. Searches run one at a time.
    - Every decision is still taken after the download, on all the probe files.
    - An early result is used only when the probe then searches under the same profile, chemistry and fragmentation.
      Otherwise it is set aside, and the file is searched again.
    - batch.log names these lines `PROBE SEARCH head start`. Its QC writes to `02b_qc_probe_early`.

- **A deposit hosted at another repository settles by name.** When PRIDE has no record of a deposit, the screen asks
  ProteomeXchange which repository hosts it (`hostingRepository`).
  - **Hosted elsewhere** (MassIVE, iProX, jPOST): the deposit settles as `waiting_other_repository`. The host is
    recorded in its state entry (`hosting_repository`) and named in its detail.
  - **Hosted by PRIDE** (not public yet), **unknown to ProteomeXchange**, or **ProteomeXchange unavailable:** the
    deposit is tried again next pass, as before.
  - Until now such a deposit stayed `probing` and was tried every pass for ever.
  - The batch's PRIDE wrapper (`DepositSearch`) now passes the ProteomeXchange call through. It used to answer it with
    the interface's default, nothing.
- **A failure mzLib marks as transient is retried.** That is `ServiceFailure.IsTransient`: mzLib gave up only because
  its retries ran out. Such a failure is now unavailability, whatever its shape (`Envelope.IsUnavailable`, and with it
  `FetchStage.IsTransient`).
  - MassIVE's FTP client throws a status-less `HttpRequestException` for a dropped transfer, a 4xx reply or an empty
    listing. Read by its shape alone, that settled a deposit at once.
  - For PRIDE, the one difference is EBI's 403 on its FTP host (its rate limit), which mzLib marks transient.
    `FetchStage.IsTransient` already retried it; now every caller of `Envelope.IsUnavailable` does too.

- **v2 of the dataset 1% counts and the ID rate** ([DEFINITIONS.md](DEFINITIONS.md)): `pxreprise:DEF-PSM-1PCT`,
  `DEF-PEPTIDE-1PCT`, `DEF-PROTEINGROUP-1PCT` and `DEF-ID-RATE`, for searches by MetaMorpheus 1.1.15 or later.
  - Each is the count at 1% under the search's own identification filter, as `results.txt` names it. The filter is part
    of the number. Each is the twin of aging's v2 (aging thread 353).
  - **These are texts only.** datarepo 1.0.x files no 1% count and no ID rate into `metrics` for such a search, under
    any filter. A later datarepo files them under v2 (dataRepo's thread 145).
  - Until then the counts stay in each search's provenance (`id_rate.filter`, `psms_filter_1pct`, `rate_filter`) and in
    its `results.txt`.
  - The per-run counts in the QC payload keep v1. The engine still computes them under v1's rule, whatever the
    search's filter, so v1 still describes them. Their v2, under the search's own filter, is a later engine change.

- **`datarepo-host`**: the three MCP tools over Streamable HTTP at `/mcp`, a separate program (`src/PXReprise.Host`).
  A bearer token from `DATAREPO_HOST_TOKEN` is required on any address that is not loopback, an `Origin` that is not
  named gets 403, each client address has a rate limit, and `GET /healthz` names the catalog. Ported from dataRepo's
  `feat/ai-contributions` branch, without its session record and save tool
  ([mcp.md](docs/data/mcp.md#over-http-datarepo-host)).

## 1.0.1 (2026-11-26)

One fix, in datarepo: it ingests an isobaric search's operator SDRF (G107), which 1.0.0 refused.

**MetaMorpheus:** unchanged. The profiles and MetaMorpheus versions are 1.0.0's.

**Machine file:** no new key. `datarepo` must name this release's datarepo (the `datarepo` folder of its archive), as
for every release: a batch refuses any other at its start.

**Safe mid-batch?** Yes: swap the pin and its datarepo together, as usual. No search changes.

**Adopting:** a swap only, plus a re-ingest of each isobaric deposit whose manifest entry names an `operator_sdrf`
(1.0.0 refused every one). No other bundle id moves, and the ingest path stays `cs-1.5.0`.

- **datarepo ingests an isobaric search's `operator_sdrf`** (G107). 1.0.0 checked an operator SDRF only against a
  label-free `ExperimentalDesign.tsv`, so every TMT or iTRAQ search that named one was refused ("there is no
  ExperimentalDesign.tsv ... to check it against"). The check now reads the search's `TmtDesign.txt`: every channel the
  design does not mark `empty` must be named by exactly one SDRF row, by its data file and `comment[label]`. PRIDE's
  `TMT131` names TMT10's 131N, as it already did when placing assays. A channel that no row names, or that two rows
  name, is refused by name. Before this, a second row would have been dropped silently, and an unnamed channel would
  have fallen back to the design's own sample. On aging's store this lets in ten TMT deposits whose operator SDRFs carry
  aging's reference groups.

## 1.0.0 (2026-11-26)

The first release to hold the engine and datarepo as one program under one version (decision 0073). Its headline
changes are three. The profiles run MetaMorpheus 1.1.16 with the PEP q-value at 1% (decision 0099). The reagent probe
names a deposit's cysteine reagent from its spectra when its cysteines look suspicious (decision 0100). And ptmQtl's
engines run in the batch (decision 0096).

**MetaMorpheus:** 1.1.16 for `label-free-dda@17`, `label-free-dda-lowres@11` and `tmt-dda@8`, the versions this release
runs. 1.1.15 for the six before them: `label-free-dda@15` and `@16`, `label-free-dda-lowres@9` and `@10`, and
`tmt-dda@6` and `@7`. Every other profile keeps its own.

**Databases:** `label-free-dda@16` and `@17`, and `tmt-dda@7` and `@8`, need the agingPTM-v10 files in the machine's
`database_dir` (UniProt 2026_04; their record is `data/ptm-db/agingPTM-v10`).

**Machine file:** `"1.1.16"` under `[metamorpheus]` (and `"1.1.15"` for the six), each naming the `CMD.dll` of that
MetaMorpheus release's CommandLine zip; each zip's sha256 is in `tests/metamorpheus-output/releases.tsv`. And
`datarepo` must name the datarepo of this release (the `datarepo` folder of its archive): a batch refuses any other at
its start.

**Safe mid-batch?** Yes: swap the pin and its datarepo together, as usual. Nothing searched under another profile
changes.

**Adopting:** a swap and a full re-ingest. This release's datarepo writes bundle schema 0.0.17 on ingest path
`cs-1.5.0`, and a catalog never mixes schemas, so every stored deposit is ingested again before the next catalog build.
For a store of aging's size that took 6 h 14 min of ingest, three at a time, on dataRepo's 1.5.0 trial, and about 7 h
with the first build. Move every pin that names a datarepo at once.

A question takes the MetaMorpheus 1.1.16 profiles (or the 1.1.15 ones) by naming them before their earlier versions in
its `profiles`. Deposits already searched keep their profile, and whether to search them again is a separate choice. A
question that wants TMT names `tmt-dda@5` before `tmt-dda@4`, and each deposit QC refused for ion-trap HCD gets a
`batch retry`. So does each deposit refused for `no_isobaric_reporters` whose record text says TMT while PRIDE's
quantification names label-free too (below). A probe whose cysteines look suspicious now runs the reagent probe, so
that deposit's probe takes longer: about 2.4 times on Orbitrap.

- **Three profile versions on MetaMorpheus 1.1.16 and the PEP q-value filter: `label-free-dda@17`,
  `label-free-dda-lowres@11` and `tmt-dda@8`** (@16, @10 and @7 with only the MetaMorpheus release and the identification
  filter changed; the guard test checks them line by line).
  - **Each peptide is judged by its best-scoring match, the one PEP trains on** (MetaMorpheus #2983): the peptide
    table's row, the peptide q-values, protein FDR and the peptides FlashLFQ quantifies all follow that match. 1.1.15
    re-picked each peptide's lowest-PEP match, so FlashLFQ's list held peptides the peptide table fails at 1% (2,645 on
    PXD000279, 445 on PXD031782).
  - **GPTMD may put carbamyl-K on the residue the protease cut after** (MetaMorpheus #2995).
  - **The identification filter is the PEP q-value at 1% in every task**, in place of the q-value notch decision 0087
    set for 1.1.15 (the user, 2026-11-26: "yes. move to the pep filter"). Under that filter #2983 ranks protein groups
    by their best peptide's PEP q-value, then by score. That ends 1.1.15's protein FDR collapse: a build of #2983 gave
    4,720 protein groups at 1% on PXD019690-astro (114 on 1.1.15) and 6,005 on PXD031710 (907), decoys 1.0% of targets.
    `results.txt` counts by it ("All target PSMs with pep q-value <= 0.01"), and datarepo reads its counts by the
    same rule.
  - **Databases unchanged:** agingPTM-v10 (`lowres@11` agingPTM-v3). Nothing was delivered after v10 was built.

- **The reagent probe names a deposit's cysteine reagent from its spectra** (decisions 0095 and 0100), when the probe's
  pooled share of peptides with C is under 10%.
  - **How:** it searches the probe's files again with no fixed cysteine modification and ten candidate reagents
    variable. It names the reagent family holding at least 60% of the modified cysteines, and reports the unmodified
    share apart.
  - **What the call sets:** a named reagent is the alkylation the full search declares (source `probe_spectra`),
    variable unless one form covers 95% of the cysteines. It outranks the deposit's words; only a question's "never
    alkylated" exception outranks it.
  - **Where it runs:** wherever the probe runs. The worker's call reaches the controller in its package's state.
  - **The `labels` verb** reports such a search's cysteine chemistry as `matches`.
  - **The other calls:** "mixed" and "unknown" change nothing. "None" removes the cysteine modification only where the
    deposit named no reagent.
  - **Cost:** 8 to 38 min on three Orbitrap probe files; ion trap searches one file.
  - **Evidence:** calibrated on 13 deposits of known chemistry (it found PXD057499 and PXD057490's iodoethanol, which
    the words left as carbamidomethyl).

- **The batch runs ptmQtl's engines** (decision 0096), when the machine file has a `[ptmqtl]` table naming ptmQtl's
  three lists (`enrichment`, optional `capture_runs`, `cysteine`). `ptmqtl.site_pairs` runs on each label-free deposit
  as it is delivered, on its newest bundle. Before each publish, a catch-up pairs deposits delivered before the engines
  ran (`catch_up_per_publish` of them, 20 by default), then `ptmqtl.pool_pairs` pools every paired deposit (one result
  per species). Each run's result, artefact and whole output are in the deposit's state (`ptmqtl_site_pairs_*`) and the
  publish record (`ptmqtl_pool_*`). A failed run never stops a delivery or a publish, and isobaric deposits are never
  run. **datarepo's catalog:** a pooled artefact whose members all sit in a larger pool of the same species is that
  pool's earlier version, and gives way to it. Before, the second pool of a species stopped the catalog build.

- **The batch can run ptmQtl's per-site trait fit (`site_traits`), and writes its traits files** (decision 0096). It
  is off by default (`[ptmqtl] site_traits = true` and `catalog`, the catalogs folder). It needs ptmQtl's engine change
  and the mzLib release it comes with, so leave it off until the pin carries both.
  - **A question says where each trait comes from** in a new `[traits.<id>]` table, using its curated tables' names,
    never code:
    - `design_factor` and/or `sample_value` (`table.column`); the sample's value wins, and any disagreement is said;
    - `scale` (0.1 turns years into decades) and `trait_id` (`age_decades`, so the unit travels with the trait);
    - `sample_exclude_when`, flags such as a range or a lower bound, whose samples are left out and counted;
    - `covariates` and `covariate_factor_role`: with the latter, every other design factor of that role is a covariate
      too;
    - `stratum_factor_role`: a factor of that role (a tissue) is never pooled. Its levels are fitted apart, so until
      that fit is built, a deposit where one varies is left out.
  - **Before each publish,** for each such trait, the batch reads the latest catalog (`datarepo query`) and writes one
    traits file per delivered label-free deposit. It then runs `site_traits` on each deposit by itself, one at a time,
    so one refused bundle stops nothing else.
  - **A covariate is written only where it can be fitted:** complete, at least two levels, and each level held by at
    least two individuals (counted by animal, not by run). A second covariate that splits the samples exactly as an
    earlier one does is dropped. A covariate in `never_drop` (a batch) is written whenever it has two levels, however
    thin, and the engine judges whether the trait is still estimable. A deposit where one is incomplete is left out.
  - **A deposit is left out whole if any run lacks a curated individual,** so an injection is never counted as an
    animal. So is one whose trait has one value once exclusions are applied, since it has no slope. Every deposit left
    out is logged with its reason.
  - **Which deposits are fitted is the engine's rule.** It refuses a capture, and the log then says "file written, no
    fit", with its reason.
  - Each result is recorded in the deposit's state (`ptmqtl_site_traits_<trait>_*`). A failure never stops the publish.
    A deposit whose file, datarepo and delivery are unchanged since its last run is not asked again, so an engine's
    refusal (a capture) is not repeated at every publish; a swap or a re-ingest asks again.

- **New `labels` verb: each run's sample type and each search's cysteine chemistry** (decision 0094), for ptmQtl to
  read in place of its hand lists. `pxreprise labels <deposit folder>... [--decisions FILE] [--out DIR]` reads what a
  deposit's folder records (its search's spectra files, chemistry and cysteine-peptide share; the screen's
  enrichment; the probe's per-run phospho, GG and acetyl-K shares) and writes `07_labels/labels.json`. A run is
  `whole_proteome`, `ptm_capture`, `protein_pulldown` or `unknown`; a search's cysteine chemistry `matches`, is a
  `mismatch` or is `unknown`. Each label carries its source, its evidence and a reason; where the text and the data
  disagree it is `unknown`. A person's decisions (a TSV: dataset, run, label, value, target, by, date, reason)
  outrank both. Nothing else changes: the batch does not run it yet, and no bundle carries the labels yet.

- **mzLib 1.0.601** (from 1.0.600), the mzLib of the MetaMorpheus release after 1.1.15. One answer changes: on an
  isobaric differential table, `n_peptides` now counts distinct peptides, as mzLib documents it (mzLib #1622). 1.0.600
  counted model levels, one per peptide ion per plex run, so the number falls wherever a peptide was seen at more than
  one charge or in more than one plex run. No estimate, standard error or p-value changes, and neither do the
  `analysis_id` or `method_version`. The differential record's `tools.mzlib` tells the two versions apart. Label-free
  tables do not change. mzLib now refuses a normalization setting it does not know (#1622), but the differential stage
  passes none and gets the default, which is unchanged. The release's new capabilities (the glycoproteases, PRIDE
  zip-entry reads, DIA precursors in the statistics) are not used yet.

- **Three more profile versions: `label-free-dda@16`, `label-free-dda-lowres@10` and `tmt-dda@7`** (@15, @9 and @6
  with only these changes; the guard test checks them line by line).
  - **agingPTM-v10 databases** in `@16` and `tmt-dda@7` (decision 0091): UniProt release 2026_04, and the first
    cumulative build, whose sites come from every delivered deposit with a kept bundle, not only those the question's
    catalog serves today (`tools/ptm-db/EvidenceCatalog.cs`), less `data/ptm-db/evidence_dropped.tsv`'s seven quality
    problems. Sites on an accession 2026_04 replaced move to the gene's new entry (`BuildPtmDb.cs --previous-proteome`,
    226 sites). Human 7,890, mouse 13,186, rat 2,147 GPTMD sites (v9: 6,398, 11,670, 2,049). `lowres@10` stays on
    agingPTM-v3 (D44).
  - **Ion-trap spectral libraries** in `tmt-dda@7` and `lowres@10` (`engine.ion_trap_library`, decision 0092): a search
    of ion-trap MS2 reads its own chain and PXReprise builds the next version from its PSMs. `lowres@10` also turns its
    spectral library on (`lowres@9` had none). Measured once with a one-deposit library: peptides -1.9%, protein groups
    +5.3%.

- **Three profile versions on MetaMorpheus 1.1.15: `label-free-dda@15`, `label-free-dda-lowres@9` and `tmt-dda@6`**
  (@14, @8 and @5 on the new release). The guard test allows each only the changes below, line by line.
  - **One identification filter, the q-value notch at 1%, in every task** (decision 0087, which replaces 0082):
    `IdentificationFilter = "QValueNotch"` and `FilterThreshold = 0.01`, set in the profile, never MetaMorpheus 1.1.15's
    default (the PEP q-value for bottom-up searches). Under the PEP q-value, 1.1.15's protein FDR collapsed on some
    deposits (an isobaric ion-trap one kept 106 target protein groups at 1%, against 4,590 under the notch). The probe
    search takes its profile's filter, and its measures read only what that filter passed.
  - **Match-between-runs transfers kept below a q-value of 5%** in the two label-free versions (decision 0089):
    `MbrFdrThreshold = 0.05`, mzLib FlashLFQ's own default (MetaMorpheus sets 0.01). At 1%, FlashLFQ refuses a whole
    file's transfers when its decoys run just over 1 in 100; on a 143-file deposit, 27 files kept none at 1% and 2 at
    5%. About 1 kept transfer in 20 is then estimated wrong, against 1 in 100. The provenance's `mbr` block and the QC
    payload count kept transfers at the search's own threshold.
  - **agingPTM-v9 databases** (decision 0029; built on aging's catalog of 215 deposits). `label-free-dda-lowres@9` stays
    on agingPTM-v3: v9 lost 1.5% of an ion-trap deposit's PSMs, mostly hydroxylation.
  - **The design's curated SDRF passed to the search** (`engine.input_sdrf = true`, MetaMorpheus's `InputSdrfPath`), so
    the SDRF the search writes carries the sample facts it states.
  - **The QC's MS2 floor at 2,500 spectra a file** (`[qc] min_ms2`; 5,000 in every earlier version), so thin but real
    files such as a fractionated deposit's late fractions pass.
  - **No per-file mzIdentML** (`WriteMzId = false`): MetaMorpheus wrote one per raw file even with individual-file
    tables off, and nothing read them.

- **One spectral library per fragmentation type** (decision 0092). QC's per-file fragmentation call becomes part of the
  chain key: Orbitrap HCD keeps today's chains (all of which hold Orbitrap HCD only), and Orbitrap CID, ETD and EThcD
  get chains of their own (`human_cid`, ...), written by their first search and updated by the next. A search whose
  files differ in fragmentation gets no library, and says so in its provenance notes. Ion-trap MS2 still gets none from
  MetaMorpheus (v0.4.34). The provenance's `spectral_library` record gains `fragmentation`.

- **Ion-trap MS2 gets its own libraries, built by PXReprise** (decision 0092; a profile's new `engine.ion_trap_library`,
  which needs `engine.spectral_library`). The search reads its chain (`lowcid` or `ithcd`) with neither library switch
  set, so MetaMorpheus never matches fragments at every charge, and PXReprise then builds the next version from the
  search's `AllPSMs.psmtsv` by MetaMorpheus's own update rule (`LibraryFromPsms`: 1% PSMs of the filter `results.txt`
  names, targets, unambiguous, the best per precursor; a stored spectrum kept when it holds more fragments than the new
  score). The provenance's `spectral_library` record gains `metamorpheus_mode` (`read`) and `built_from_psms`. No
  shipped profile sets it yet; every existing profile version keeps no library for ion-trap MS2.

- **`pxreprise library repair <chain> --remove-deposits PXD1,PXD2`** takes out of a spectral library what those
  deposits' searches put in it, for a deposit with a stated quality problem. Each version a deposit's search registered
  is compared with its parent. Where the current library still holds a spectrum that search added or replaced, it goes
  back to the spectrum its name held before, or is left out when the name held none. A spectrum a later search replaced
  stays. Spectra are compared by name, retention time and peaks, not by precursor lines or peak annotations (whose
  spelling changed between MetaMorpheus versions). The new version records what was removed and restored.

- **ptmQtl's site-trait fits are `ptmQtl:DEF-SITE-TRAIT v2`: effects in log2 odds** (ptmQtl D33, G64).
  - `datarepo run ptmqtl.site_traits` fitted the natural-log odds of occupancy (v1). It now fits the log2 odds, as
    ptmQtl reports them. A site-trait effect then shares QuantProject's `DEF-DIFF` base (`occupancy_log2_odds_*`).
    - Every effect and standard error is v1's divided by ln 2 (about 0.693), and the variances by (ln 2)².
    - df, p and q do not change, and neither does the model: mzLib's `SiteTraitEffects` with
      `SiteTraitOptions.Scale = Log2Odds`.
  - `trait_effects.response` is `log2_odds_occupancy` (v1 wrote `logit_occupancy`), so a v1 row is never read as v2.
    `definition_id` is `ptmQtl:DEF-SITE-TRAIT v2`, and so a new artefact id.
  - Still without bounds: the fit reads quantified cells only, as v1 did. A cell seen in one form (a ceiling, a
    covered-zero) is left out of it, unlike type A's.
  - **Tests.** The site-trait rows of ptmQtl's reference case v3 (`Fixtures/ptmqtl-reference-v3`) are reproduced row for
    row. The v1 fixture, which only the site-trait test still read, is removed.
  - No ptmQtl row is stored yet, so nothing stored changes.

- **ptmQtl's observations (its S7) are the PSMs the search's own identification filter kept** (ptmQtl D82, PXR-P23;
  replaces ptmQtl D36).
  - `datarepo run`'s ptmQtl engines (`site_pairs`, `site_traits`) took one quantified-PSM tier per search (mzLib's
    `QuantifiedPsmRule.ChooseTier`: the PEP q-value wherever PEP trained) and cut strictly below 0.01. MetaMorpheus
    quantifies, and builds the occupancy cells the engines read, from the PSMs its own filter keeps, so a site could
    count as covered by PSMs it never quantified.
  - Now a bundle's filter is the one its `results.txt` names, read as the ingest reads it (`Identifications.FilterOf`),
    and the cut is the search's, `<= 0.01`. Up to 1.1.14 that is the q-value and the notch, with the notch resolved
    (`psms_1pct`'s rule); from 1.1.15 it is the filter the search names. A search from 1.1.15 on whose results.txt names
    no filter is refused, never read on a guess.
  - The run record's `quantified_psm_tier` (one tier per search) becomes `identification_filter` (the bundle's filter).
  - Every served search is 1.1.14 or earlier, so S7 keeps about 19 % fewer target PSMs than under D36: 105.3 M against
    129.3 M over aging's 215 served bundles, from 0.38 to 1.63 times per bundle (dataRepo's measure, 2026-11-23, before
    S7's ambiguity-level-1 cut). No ptmQtl row is stored yet, so nothing stored changes.

- **ptmQtl's co-varying pairs (type A) are `ptmQtl:DEF-PTM-PAIR v3`: one-form cells as bounds, correlated given depth,
  with a depth null per deposit** (ptmQtl D37, D40, D42-D44, D78, D83). This is ptmQtl's reported method (their v5).
  - **Bounds.** A run where a site was seen in one form is no longer dropped. A covered-zero or a floor is tied lowest
    in the site's ranks; a ceiling, or a count-only cell with only the modified form, is tied highest.
    - Covered-zeros are MetaMorpheus's own from 1.1.13 on (`covered_zero`, which the engines now read).
    - Up to 1.1.12, MetaMorpheus wrote none, so the engine reads them from the observations' coverage. The two are
      never mixed.
  - **Depth.** The correlation is partial, given each sample's depth: log2 of the target PSMs that S7's filter keeps,
    over all of the sample's runs. A sample with none is left out of every pair.
  - **The depth null.** Per deposit, each site's cells are permuted within blocks of 3 samples of similar depth, 3
    times. A deposit whose null calls reach 10 % of its real calls is depth-like.
    - Its type A rows, and pooled rows with it behind them, carry the new `PairFlag` value `depth_like` (schema
      0.0.17). The rows are kept.
    - The null's counts are in the `site_pairs` run record, beside each run's `target_psms`.
  - **Python parity.** `SchemaContract.AddedEnumValues` hides enum values added since Python's schema 0.0.13 inside a
    parity scope, as `AddedColumns` hides columns, so the MCP parity answers stand.
  - **Tests.** ptmQtl's reference case v3 (`tests/PXReprise.Data.Tests/Fixtures/ptmqtl-reference-v3`) is reproduced
    row for row. The site-trait fit is unchanged (`DEF-SITE-TRAIT v1`), and is still checked against v1's fixture.
  - **The reference builder moved here:** `tools/ptmqtl-reference`, from ptmQtl's `tools/ReferenceCase`. It applies
    ptmQtl's definitions through mzLib calls only, not through `PXReprise.Runner`, and regenerates the v3 fixture.
  - **Cost.** The null takes type A three more times per deposit. ptmQtl's v5 pairs took 37 min for 121 deposits on 64
    cores, so expect about four times that. No ptmQtl row is stored yet.

- **A bundle's 1% rule is the search's own identification filter too** (dataRepo D78, PXR-R81; ingest path `cs-1.5.0`).
  - datarepo 1.5.0's plan (D55, never released) had `peptidoforms_1pct` and `peptidoform_ions` read the tier mzLib's
    `ChooseTier` picks, the PEP q-value wherever PEP trained, cut strictly below 0.01. Our maintainer ruled one filter,
    set in the search and nowhere else.
  - Now `datasets.confidence_rule` is the filter the search's results.txt names, cut at or below 0.01 as the search
    cuts:
    - `q_value_and_notch` for every MetaMorpheus up to 1.1.14 (a new value), which is exactly the rule datarepo 1.4.5's
      `peptidoforms_1pct` read, so the 1% peptidoforms aging serves do not move;
    - from 1.1.15, `q_value_notch`, `q_value` or `pep_q_value`;
    - `pep_q_value_or_notch` where a PEP filter trained for only some peptides, with a finding saying so.
  - One predicate serves all three readers: `Identifications.PassesRuleSql` for `peptidoforms_1pct`,
    `Identifications.PassesRule` for `peptidoform_ions`, and `Identifications.PsmPassesSql` (that predicate with the PSM
    notch clause) for ptmQtl's S7.
  - D55's two findings, `confidence_rule_fallback` and `confidence_rule_fewer_peptides`, are gone. A search from 1.1.15
    whose results.txt names no filter is refused, as S7 refuses it.

- **One release for the engine and datarepo, under one version** (decision 0073).
  - **The problem.** The two programs were released apart. The engine's `v<version>` tags published notes only, and
    datarepo's own `datarepo-v<version>` tags made draft releases of its programs. Nothing tied a machine's two programs
    together: an engine release's notes said which datarepo it needed, and a batch ran with any.
  - **One tag, one version, both programs.** A `v<version>` tag now publishes "PXReprise <version>" with one archive per
    platform, `pxreprise-<version>-<rid>` (`.zip` for win-x64; `.tar.gz`, which keeps the executable bit, for linux-x64,
    osx-arm64 and osx-x64). Each holds a `pxreprise/` and a `datarepo/` folder, both self-contained. Before anything is
    published, each platform's programs run with no .NET on `PATH`: the engine's `version` must report the release,
    `datarepo --version` must print `datarepo <version>`, and datarepo runs the fixture instance end to end, from its
    folder and again from the unpacked archive.
  - **The version is the csproj's `<Version>`;** datarepo has none of its own (`src/Data.Build.props` keeps `0.0.0-dev`
    for every build that is not a release). The `datarepo-v*` tags end. datarepo's last own numbers were 1.4.5 and 1.5.0,
    and its version restarts at the joint 1.0.0.
  - **A batch refuses a datarepo from another release.** At its start a batch reads `datarepo --version`; any version but
    the engine's own (its `+commit` aside) stops it before any deposit, naming both versions ("use the datarepo from the
    same PXReprise release"). `batch status --machine` makes the same check and shows the datarepo's version, so check a
    new install with it before stopping a running batch. A datarepo that cannot be started at all is left to its ingest,
    as before. A datarepo of the engine's own release is read through its `--json` envelope, a pair the binaries
    workflow stamps `0.0.0-dev` included: before, only datarepo 1.0 or later was, so a developer's pair read only the
    exit code.
  - **Every release says what adopting it costs:** a swap only, a swap and a catalog rebuild, or a full re-ingest, in its
    lead (above). The catalog id hashes datarepo's version, which is now every release's, so adopting any release, even
    one that changes only the engine, costs at least a swap and a catalog rebuild.
  - The push-time `datarepo-binaries` workflow now checks both programs on every platform, with the release's own steps
    (`.github/workflows/binaries.yml`).
  - **datarepo's tutorial follows** (`docs/data/getting-started.md`). It clones PXReprise at the release's tag, downloads
    the release's archive, and copies the example instance from `tests/datarepo-instance`. It had pointed at dataRepo's
    own 1.5.0 release and its `tests/data`. Its test now fails on a page that names another repository, archive or
    instance folder.

- **A new question's manifest now names the machine's `work_root`, not the question's run root** (dataRepo's seam test).
  - **The problem.** When a question's `[publish] manifest` did not exist yet, the batch wrote it with `work_root` set to
    the question's `run_root`. But every `provenance.json` names its inputs relative to the machine's `work_root`: the
    searched databases, the fetch and QC records, and (by default) MetaMorpheus's settings folder. datarepo reads all of
    them against the manifest's `work_root`, so it found none of them. Each bundle then had no databases, left
    Carbamidomethyl and other modifications unresolved, and kept only the search's own provenance record, and
    `datarepo ingest` still exited 0. Measured on a replayed real search: 0 database rows instead of 2, 26 PTM sites
    instead of 36, no stoichiometry instead of 4 rows.
  - **Now the manifest names the machine's `work_root`,** relative to the manifest where one folder holds the other and
    absolute otherwise, and each entry's `run` is relative to that root (`runs/PXD000210`).
  - **An existing manifest is never rewritten.** One the batch wrote under an earlier version needs its `work_root` set
    to the machine's by hand, and each entry's `run` changed to match. A hand-written manifest whose `work_root` is
    already the machine's (aging's) is not affected.

- **datarepo names a searched database or settings folder that is not on disk** (ingest path `cs-1.4.0`).
  - **The problem.** A protein database the search provenance names, or the MetaMorpheus settings folder, could be
    missing where the manifest's `work_root` puts it, and the ingest still exited 0. A missing database was named
    only at the end of the `unplaced_ptm_sites` finding, which is about sites. A missing settings folder only showed as
    a longer `unresolved_modifications` list. The manifest the batch wrote before the fix above lost both for every
    deposit.
  - **Now each is a warning of its own.** `search_database_missing` gives each missing path and the sha256 the search
    recorded, and says what the bundle lacks without it. `search_settings_missing` names the folder, and whether it
    came from `--mm-settings` or the default `<work_root>/mm_settings/<release>`.
  - **The ingest path moves to `cs-1.4.0`,** which also covers 1.1.15's reconciliation counts (#38, #42). So a
    re-ingest writes a new bundle id for every deposit. A bundle written at `cs-1.3.0` (schema 0.0.17) is still served
    as it is; a store on datarepo 1.4.x re-ingests once anyway, as the lead above says.

- **The spectra now decide when the record text, not PRIDE's list, chose the TMT profile** (PXD032900-lfq, 2026-11-20).
  - **The problem.** Since 0.4.45, a deposit routed to the isobaric profile by PRIDE's words goes back to its label-free
    profile when those words name label-free too and no probe file carries reporter ions (D34: spectra beat text). But the
    probe kept a profile to go back to only when the chemistry step (PRIDE's quantification list) had routed the deposit.
    When the record text itself said TMT, the screen routed it first, and the rule was never asked. PXD032900-lfq, the
    case the rule was written for, has "TMT-based quantification" in its record, so it was refused under 0.4.45 anyway:
    KMS_1Y, KMS_4Ag and KMS_6Ag, all `no_isobaric_reporters`.
  - **Now the screen keeps the profile a label-free reading would have had** (`routed_isobaric: screen` in the state), so
    the same rule applies to it. A label the spectra decided on an earlier pass takes that profile at once, before any
    download. A deposit PRIDE files as TMT alone, or with a kit in any probe file, is still not second-guessed by the
    spectra.
  - **A question's curated SDRF that names every file `label free sample` now decides the label** (PXD015728, PXD019690's
    Purkinje runs). Before, a label-free cell decided nothing, in any SDRF, and the text's TMT stood. A curated SDRF is a
    person's statement for the deposit, so it now outranks PRIDE's list and the text. When the text had chosen the TMT
    profile, the deposit goes back to the label-free profile before anything is downloaded. A deposited SDRF saying the
    same still decides nothing: community SDRFs have called whole TMT deposits label-free (PXD019316, PXD024356).
  - **A question's curated SDRF that names a protease for every file now outranks the screen's reading of non-specific
    cleavage** (PXD033714). The record of a tryptic plasma-membrane screen also named an immunopeptidome, so the screen read
    non-specific cleavage and parked the deposit (`waiting_nonspecific_cleavage`) before any SDRF was read. Now such a curated
    SDRF lets the screen route it as digested, and the chemistry step reads the protease from that SDRF.
  - **A deposit refused or parked this way does not reopen by itself:** run `batch retry` on it once its curated SDRF
    is in place.

- **A deposit can be split by plex** (`[splits.<acc>] by = "plex"`; aging PXR-A214, 2026-11-20). It is for a deposit of
  many isobaric plexes of one design, too large to search whole, searched one plex (or set of plexes) at a time: PXD011967
  is twenty TMT6 sets, 1.9 TB. `tissue` would pass and be untrue. Groups name their raw files with `include_files`, as for
  any split. Delivering such a group needs a datarepo that reads `split_reason: plex` (1.5.0 here); 1.4.5 refuses it at
  ingest.

- **Ahead of MetaMorpheus 1.1.15: a bare `q-value` count is the 1% definition's only up to 1.1.14, and the search
  provenance says whether PEP was trained** (dataRepo PXR-R80).
  - Up to 1.1.14 a results.txt line "All target PSMs with q-value <= 0.01" counts by the q-value and the notch together,
    the rule `DEF-PSM-1PCT v1` describes; from 1.1.15 the same words mean the q-value alone. The search's `id_rate`
    files the count under the definition (`psms_1pct`, `rate`) only where the line means the older rule, decided as
    datarepo decides it: by the FDR engine's own line ("PSMs within 1% FDR" up to 1.1.14, "PSMs with <filter> <= t" from
    1.1.15), else by the release. Otherwise it stays under `psms_filter_1pct` and `rate_filter`, beside `filter`.
  - `identification_filter.pep_trained`: under the PEP q-value filter, `true` when PEP was trained for every target PSM,
    or one entry per digestion agent results.txt names as untrained (`{"trypsin": false}`); null under any other filter.
  - A search under MetaMorpheus 1.1.14 or earlier records the same counts as before.

- **A new TMT profile, `tmt-dda@5`: `tmt-dda@4` plus MS2 fragmented by HCD and read in the ion trap,** searched as
  MetaMorpheus's LowCID.
  - **The problem.** Many SPS-MS3 TMT methods on an Orbitrap Fusion, Lumos or Ascend fragment by HCD and read the MS2 in
    the ion trap, while the reporters are read in the Orbitrap MS3. `tmt-dda@4` accepts ion-trap MS2 only when it is CID,
    so QC refused these files (`unsupported_fragmentation`) and their deposits waited.
  - **Why LowCID, not HCD at the low-resolution tolerance.** On one file each of two such deposits (TMT6 and TMT10, both
    Fusion Lumos), LowCID found more on every count: target PSMs at 1% +14% and +9%, peptides +12% and +18%, protein
    groups +13% and +11%, at about half the peak memory. In 78 of 80 sampled PSMs the reporter intensities equal the peaks
    of the linked Orbitrap MS3.
  - **What stays the same.** It uses no new engine code: the two settings (`ion_trap_hcd`, `ion_trap_hcd_lowcid`) have been
    in the engine since 0.4.28, for the label-free ion-trap profiles. The call is made per file from its MS2 headers, so
    files with Orbitrap MS2 or ion-trap CID are searched exactly as under `@4`. A search with any low-resolution MS2 uses
    no spectral library, as under `@4`. MetaMorpheus and the databases are `@4`'s, so no PTM database is rebuilt.

- **A deposit's own MS2 floor: `min_ms2` in `[exceptions]` and in each group of a split.**
  - **The problem.** QC refuses a file with fewer MS2 spectra than its profile's `[qc] min_ms2` (5,000) as `too_few_ms2`.
    PXD016039's 19 high-pH fractions hold 2,790 to 4,978 MS2 each, against medians of 5,919 and 5,471 in the same plexes:
    real fractions, not blanks. Refused, they were more than a tenth of the deposit, so the whole deposit waited.
  - **The change.** A question can now lower (or raise) the floor for one deposit, for example `min_ms2 = 2500`. The probe's
    QC and the full QC both judge by it. The QC's `provenance.json` records the floor it used, with a note when it is the
    deposit's own, and the delivery's manifest note quotes the exception, as for every exception key. It must be at least
    1, so a file with no MS2 at all is still a blank.
  - **Adopting:** a swap only. A deposit already refused at full QC (`skipped_acquisition_full`) needs a `batch retry`
    once the block is in its question; the exception alone does not reopen it.

- **Differential abundance for each finished search: the `differential` command and the batch's stage `06_differential`**
  (D84; QuantProject 155).
  - **The problem.** The pipeline delivered per-sample peptide and protein intensities, but no comparison between a
    deposit's conditions. mzLib 1.0.600 carries QuantProject's runner (`DifferentialAnalysis.Run`, mzLib #1591), and
    nothing called it.
  - **The change.** After each search, the batch runs mzLib's analysis on the tables the search wrote, with
    QuantProject's defaults: every pair of the design's conditions, one model per protein group. `pxreprise differential
    --search <04_search> --out <06_differential>` runs it by hand, also on a search delivered before this version.
    - Label-free: the peptide table, once per basis (`msms_only`, and `mbr_kept` when the search ran match-between-runs).
    - TMT: the PSMs MetaMorpheus quantified.
    - Each analysis writes mzLib's `DifferentialResults.tsv`, `DifferentialResults.metadata.json`, `DifferentialDecisions.tsv`
      and `StatisticalReport.md` with its figures, and QuantProject's `DifferentialAssumptions.md`.
    - A sample whose condition is `not available` is left out and listed. The individual comes from the SDRF the search
      wrote.
    - A search that cannot be analysed, such as one condition, no replicates or a design the runner refuses, is recorded
      in the stage's `provenance.json`, and the deposit is delivered as before.
  - **A file that lost every match-between-runs transfer** while its sibling files kept theirs is named in the stage's
    provenance. The batch also writes it to the run's `notices.tsv` and to `batch.log` as a `NOTICE (lost_transfers)`, to be
    told to QuantProject (their PXR-T19).
  - **The release notes say:** "Differential abundance by QuantProject's `DEF-DIFF v1` (mzLib 1.0.600): a peptide-level
    model per protein group, one comparison per pair of conditions. A peptide with no value in a sample is treated as
    missing at random; a value below detection is not modelled, so where absence means low abundance the size of a change
    can be understated. Rows with match-between-runs values are reported separately (`quant_basis`), and a file that lost
    every transfer is named in the deposit's provenance."
  - **A TMT design whose SDRF marks a pooled reference channel can now be searched.** mzLib writes its own `Sample Type`
    column for such a design. The engine refused the design at set-up, so a curated SDRF that wrote `pooled` could not be
    used. `--sdrf` gives the differential step such a corrected SDRF for a search already made. Its design must match the
    search's in every column but `Sample Type`.
  - **Machine file:** optional `differential = false` turns the stage off; it is on by default.
  - **Not yet in the bundle:** datarepo does not ingest these files yet (dataRepo's part). Until it does, they stay in the
    run folder.

## 0.4.50 (2026-11-17)

**MetaMorpheus** unchanged (1.1.14). **Machine file:** no change needed. **Safe mid-batch?** Yes: swap the pin as usual. A
search that names neither of PXReprise's combined proteases runs exactly as before, and a MetaMorpheus settings folder that
already holds `trypsin+chymotrypsin` is left as it is.

- **A second protease of PXReprise's own: `trypsin+Glu-C`,** for one digest by Lys-C, trypsin and Glu-C together (first
  PXD031782, whose 12 files all come from such a digest).
  - **It cuts after K, R and E,** with no proline rule. Glu-C cuts after E only in ammonium bicarbonate, the deposit's
    buffer (mzLib's `Glu-C`, not `Glu-C (with asp)`); Lys-C adds nothing to trypsin.
  - **A question names it** in its SDRF as `NT=trypsin+Glu-C`, or by naming trypsin and Glu-C (with or without Lys-C) in
    one file's `comment[cleavage agent details]` columns, as it already names `trypsin+chymotrypsin`. With such an SDRF the
    deposit is no longer parked `waiting_multi_protease`: one digest by three enzymes is one protease.
  - **The list is now `profiles/lists/PXReprise_custom_proteases_v2.tsv`:** v1's entry byte for byte, then the new one
    (entries are never edited in place). Its `PROVENANCE.md` gives the protocol behind the motif.
  - Before, such a deposit could only be searched as trypsin, which cannot match the roughly three peptides in five with an
    end after E.

## 0.4.49 (2026-11-15)

**MetaMorpheus** unchanged (1.1.14, which runs as its own process on its own mzLib, 1.0.597). **Machine file:** no change
needed. **Safe mid-batch?** Yes: swap the pin as usual. MetaMorpheus searches as before; what changes is the engine's own
use of mzLib: its reading of SDRFs and its downloads (below).

- **The engine moves to mzLib 1.0.598** (from 1.0.596), one ahead of MetaMorpheus 1.1.14's 1.0.597 and the version
  datarepo's projects here already use. Nothing in the engine's code had to change. What it changes for the engine:
  - **SDRF designs** (`SdrfIsobaricDesign`, `SdrfLabelFreeDesign`) accept pooled references and several factor columns, so
    an SDRF refused for those before can now give a design.
  - **A checked PRIDE download** stops at the first sight of EBI's error text and starts again from byte 0, within its
    retries (#1517), instead of downloading the rest of a doomed file. A file whose bytes hold that text is refused even when
    its MD5 matches. The fetch still turns a refusal into a refetch, as before.
  - **`RetrieveProteome`** no longer saves UniProt's error page as a downloaded proteome; it writes nothing.
  - Provenance's `tools.mzlib` reads 1.0.598.
  - The rest of mzLib 1.0.597's and 1.0.598's notes touch code the engine does not call. The offline tests pass
    unchanged, and every delivered aging search, re-read through mzLib 1.0.598's readers, gives the same derived blocks.

## 0.4.48 (2026-11-15)

**MetaMorpheus** unchanged. **Machine file:** no change needed (`spectral_library_remote` is new; unset means no sync, as
before). **Safe mid-batch?** Yes: swap the pin as usual, while no remote is named. Naming one on a machine whose chains were
built before needs the chains seeded or pulled first (below). A probe worker takes the new release (`worker release`). After
the swap, `batch research` a TMTpro deposit that was read as TMT and parked for low identifications. A split by tissue is
delivered only by a datarepo that reads `split_reason: tissue` (1.5.0, whose code is here); a machine still on datarepo 1.4.5
refuses it at ingest, so add none to its questions yet.

- **A deposit can be split by tissue** (`[splits.<acc>] by = "tissue"`; aging PXR-A182 and PXR-A188, the user,
  2026-11-15: "split them the same way"). Groups still name their own raw files with `include_files`; a group may also be
  one sex, one TMT plex each, as the Corylin lab's PXD067637, PXD067643 and PXD067647 are. Delivering such a group needs
  a datarepo that reads `split_reason: tissue` (1.5.0 here); 1.4.5 refuses it at ingest.

- **Spectral library chains can be shared through the cloud** (Alex and the user, 2026-11-11; thread diabetes 004,
  PXR-D3 and PXR-D4), so every machine searches with the same library.
  - The machine file's `spectral_library_remote` names a folder (a share) or `s3://bucket/prefix` (credentials from
    `AWS_PROFILE`). Write `s3://$PXR_S3_BUCKET/libraries` to keep the bucket's name out of a committed machine file: it
    is read from this machine's `PXR_S3_BUCKET`, and refused when that is unset. The cloud copy is add-only: per chain, each library named by its sha256 and one record per version
    (`v<NNN>.json`), each written once. Claiming a version number is writing its record; S3 refuses a second writer.
  - Before a search, newer versions are fetched and the newest becomes current. When the search registers, a chain another
    machine moved meanwhile is no longer refused: the search's own changes (entries it added, or changed relative to the
    version it read) go onto the newest version, and an entry both changed keeps the newest version's spectrum. The record
    says `merged_onto`, with counts, and provenance notes it. Routed class chains append onto their newest version.
  - `pxreprise library seed <chain>` starts the cloud's copy from this machine (every version's record, the current
    library only); `pxreprise library pull <chain>` fetches. A local chain that differs from the cloud's is refused, never
    overwritten. `library repair` claims its version too; `library rollback` is refused on a synced chain.
  - The store layer is its own project, `src/PXReprise.Storage` (write-once to a folder or S3), shared with
    `datarepo push` / `pull`.
  - Not yet: `.msl` libraries (MSL 003-007).
- **dataRepo moves into this repository** (diabetes 004; dataRepo D62), from smith-chem-wisc/dataRepo `d8978d5` (its
  v1.4.5 code). Its C# only: the frozen Python, its tests and tools stay in dataRepo. Its projects are PXReprise
  projects now:
  - `src/PXReprise.Bundle`, `.Ingest`, `.Catalog`, `.Study`, `.Site`, `.Runner`, `.Mcp` and `.SchemaGen` (namespaces
    `PXReprise.*`, were `DataRepo.*`); the command line is `src/PXReprise.DataCli` and still builds `datarepo`;
    `src/Data.Build.props` holds their version line.
  - Tests: `tests/PXReprise.Data.Tests`, and the fixture instance `tests/datarepo-instance`. Schema and examples:
    `schemas/datarepo/`. Docs: `docs/data/` (dataRepo's README as `datarepo.md`, its CHANGELOG beside it).
  - `PXReprise.slnx` builds and tests everything. The machine file's `datarepo` still names a released datarepo
    install, so nothing a machine delivers changes until a pin names a datarepo built here.
  - **datarepo 1.5.0's code is in** (dataRepo `feat/1.5.0`, `91901d0`, replayed commit by commit; not yet released by
    dataRepo). A `datarepo` built here is 1.5.0: ingest path `cs-1.3.0`, schema 0.0.17, mzLib 1.0.598,
    `peptidoform_ions`, per-search confidence rules, `table_sha256` and `datarepo verify`, `datarepo pride`, TMT channel
    tables, and a multiplex search by MetaMorpheus 1.1.13 or earlier refused. **Every bundle id moves at a re-ingest
    with it**, and a catalog refuses to mix 0.0.16 and 0.0.17 bundles: the store moves to it whole, at the swap dataRepo
    116 describes.
  - `datarepo push <store> --store <local>` and `datarepo pull` (dataRepo's draft, `feat/storage-push-pull`) copy bundles,
    engine outputs and study deliveries between a local store and a shared one, write-once, each folder's record file
    last, every file checked against `bundle.json` first. Not for real bundles before the 1.5.0 re-ingest.
- **A TMTpro deposit that uses no channel above 131C is no longer searched as TMT6, TMT10 or TMT11** (gap G108; found on
  PXD075949, 2026-11-15). TMTpro's reporters 126 to 131C have exactly TMT's m/z, so the reporters alone read such a file
  as the smallest TMT kit holding its channels, and the search used the wrong label (PXD075949: 19 PSMs at 1% of 120,934
  MS2). QC now also reads the y1 ion of a peptide ending in a labelled lysine in the file's high-resolution MS2: 376.276
  under TMT, 451.320 under TMTpro. When TMTpro's is in at least 10% of the spectra and ten times as common as TMT's, the
  kit is TMT18 (TMTpro 16 is searched under TMT18's label). `qc_report.json` records the evidence per file as
  `isobaric_tag` (`spectra_checked`, `y1_tmt`, `y1_tmtpro`, `reagent`). Ion-trap MS2 is not read, so an SPS-MS3 file
  keeps its reporters' kit. Safe mid-batch: only a TMTpro file read as TMT changes, and such a search identified almost
  nothing.

## 0.4.47 (2026-11-13)

**MetaMorpheus** unchanged. **Machine file:** no change needed. **Safe mid-batch?** Yes: swap the pin as usual. A probe worker
takes the new release (`worker release`) so that its packages carry the driver's version. A TMT or iTRAQ deposit searched under
v0.4.46 whose SDRF left a channel of the kit unused was refused at ingest; `batch research` it after the swap.

- **A TMT or iTRAQ design made from an SDRF has a row for every channel of the kit** (2026-11-13). An SDRF names only the
  channels that hold the study's samples, but MetaMorpheus writes a quantity column for every channel of the kit, and datarepo
  refuses a column that no design row labels. So every SDRF design that left a channel unused was searched and then refused at
  ingest: PXD060120 (12 of TMTpro's 18 channels) from 2026-11-12, PXD035689 (one TMT10 plex without 131) on 2026-11-13. Each
  file's design now gives such a channel a row of its own, with no sample, no condition and `Sample Type` `empty`, as v0.4.41
  did for the default design that v0.4.46 retired. The search record lists them (`channels_without_sample`). A design that names
  every channel is written as before. Deposits searched under v0.4.46 with such a gap need `batch research`.
- **The search no longer says "does not use designs" for a TMT or iTRAQ deposit with a question design.** An isobaric search
  always takes its channel design from the SDRF; the note was meant for label-free profiles only.
- **A TMT or iTRAQ search's QC payload counts each run's protein groups** (dataRepo 110, PXR-R60). The `qc-payload/2`
  per-run `protein_groups` were read only from `AllQuantifiedProteinGroups.tsv`, which an isobaric search does not write,
  so 43 of the 68 `/2` payloads aging serves had none, with a note that wrongly blamed missing columns. The payload now
  reads `AllProteinGroups.tsv` when there is no quantified table (it has the same `Unique Peptides` and `Shared Peptides`
  columns), records it as an input, and says "the search wrote no protein-group table" when there is neither. Label-free
  payloads are unchanged.

## 0.4.46 (2026-11-12)

**MetaMorpheus** unchanged. **Machine file:** no change needed (`output_sdrf_read_only` is new, default `true`). **Safe
mid-batch?** Yes: swap the pin as usual. A probe worker takes the new release (`worker release`): the isobaric design rule
is the probe's.

- **A question can gate its deposits on their own text: `[gate]`, and `pxreprise gate`** (aging PXR-A179, 2026-11-11).
  - The census finds deposits with PRIDE's text search, which matches anywhere in a record, a lab's name included. Aging
    checked their queue and catalog on 2026-11-09 and found 87 deposits that should never have been queued or served. 19 of
    40 queued ones had the word "ageing" only in their lab's institute.
  - A question may now name a `[gate]`: `strong` and `weak` terms, terms used in another sense, cancer-model terms, and
    later-disease terms. Every deposit the census would queue passes it first. Only the deposit's own text is read: title,
    description, sample protocol, keywords, PRIDE's organism parts and diseases, and its references' titles. Submitters,
    lab heads, affiliations and countries are never read, and neither are reference authors.
  - The outcome is `queue`, `watch` (to the watch list, for a person) or `not_queued`. Every decision goes to the census's
    `gate.tsv`, with each matched term, its field and the text around it.
  - When PRIDE's project record cannot be had, the text comes from ProteomeXchange's record, else PRIDE's search index.
  - `pxreprise gate <question> --list <file>` writes the same rows for any list of deposits (a queue, a catalog) and
    changes nothing.
  - The terms are the question's (a question is data). A question without `[gate]` is unchanged.
  - A deposit the question's decisions file includes has been read by a person, so it is queued without the gate, and its
    `gate.tsv` row says so (aging PXR-A180). A word in passing, such as a cancer named as an age-related disease, cannot then
    send a hand-approved deposit to the watch list.
- **The SDRF a search writes is read-only** (the user, 2026-11-11: "make the output sdrf read-only by default"; dataRepo
  PXR-R58).
  - Every current profile writes the search's own SDRF beside its results. That file states the facts the search's
    quantities came from: which file is which sample, the fractions and conditions, the enzyme and the labels.
  - A sample fact that is corrected later is never edited into a search's files. The correction is a new search, with
    its own input and output SDRF, delivered as a new bundle; the old bundle stays as it was.
  - The search now marks its output SDRF read-only (not the copies under `Individual File Results`, which the prune stage
    deletes), and its provenance says so. `output_sdrf_read_only = false` in the machine file turns this off.
  - Deleting a search folder by hand now needs `Remove-Item -Recurse -Force` (or clearing the flag first); a plain
    recursive delete stops at the read-only file.
- **The batch writes each manifest entry's `restrictions`, and a question declares its own in `[restrictions]`** (aging
  PXR-A51, DATAREPO-74; the user, 2026-11-11).
  - Since datarepo 1.3.4 the catalog shows, for each dataset, the uses it is unfit for (`dataset_restrictions`), read from
    the manifest's `restrictions`. None was ever written: aging's list of 41 from 2026-10-07 waited to be typed in, and a
    month later 15 of its rows no longer held (those deposits had been re-searched with their own cysteine reagent), and it
    missed every deposit delivered since.
  - Now the batch writes them, from two sources only. Its rule: an entry whose `enrichment` or `run_enrichment` names
    anything but `none` is restricted for `occupancy`. And the question's `[restrictions.<key>]`, for the judgments no
    recorded fact shows (an immunopeptidome searched as tryptic, too few PSMs for protein statistics). Uses and reasons
    are checked when the question is loaded, against dataRepo's list.
  - They are written at delivery, in the same write as the entry, and brought up to date at every start of the batch.
    The first start of this release writes them for every entry delivered before it: on aging's manifest, 74 entries (47
    of them served), every one for `occupancy`. A restriction written into the manifest by hand is replaced.
  - `pxreprise batch restrictions <question>` shows what a start would write; `--manifest` and `--write` write a copy.
  - The repository needs a rebuild only; no bundle id moves.
- **No default isobaric design: a TMT or iTRAQ deposit is searched only with an SDRF that states its plexes, fractions and
  technical replicates** (the user, 2026-11-11; G69; QuantProject 120).
  - Since 0.4.34, a deposit no SDRF described was searched with each file its own plex and each channel its own sample,
    and flagged `no_channel_design`. A fraction or a repeat injection of one plex then became a new plex, and its channels
    new samples. PXD034564, one TMT10 plex run as 32 files, came out as 32 plexes and 320 samples. All 47 isobaric
    deposits in aging's manifest were searched that way. The user: "These are definitely not plexes ... These fractions
    also must correctly be collapsed ... I think this must be in SDRF."
  - Now such a deposit waits after its probe, before the whole download, as `waiting_isobaric_design`. It is a capability
    wait, so no decisions row is written: its SDRF is made for it. It gets one more look when the question's design SDRF
    for it is added or changed. A deposit that reaches its search without a design (fetched before this release) waits the
    same way, with its raw files kept.
  - A deposit the probe worker passed before this release meets the same rule before its whole download, read from the
    probe QC report in the worker's package. At this release 71 TMT passes waited on aging's delivering machine; without
    this each would have been downloaded whole and refused only by its search.
  - The 47 already delivered are restricted for `quantitation` in the catalog, from each search's provenance. The note
    says what QuantProject asked: a sample there is one file's channel, not a biological sample, so the reporter values
    compare only within a file. On aging's manifest that makes 119 restricted entries (74 for `occupancy`, 47 for
    `quantitation`, two for both); datarepo 1.4.5 reads them all. Each comes off when the deposit is re-searched with an
    SDRF that states its design.
  - Every PSM's reporter values are the same under any grouping (QuantProject 120); only the grouping was wrong.

## 0.4.45 (2026-11-11)

**MetaMorpheus** unchanged. **Machine file:** no change needed. **Safe mid-batch?** Yes: swap the pin as usual. A probe worker
takes the new release (`worker release`): it probes too, and the change is in the probe.

- **A deposit's spectra decide its label when PRIDE names label-free beside a label** (PXD032900, 2026-11-10).
  - PRIDE's quantification methods for PXD032900 are "Label free; TMT": a label-free and a TMT experiment in one deposit.
    Aging split it by file name (`[splits.PXD032900] by = "label"`). A split group takes no label of its own, so both
    groups read TMT from PRIDE's list and were routed to the TMT profile. The label-free group's probe files (KMS_1Y,
    KMS_4Ag, KMS_6Ag) carry no reporter ions, so it was refused as `skipped_acquisition` (`no_isobaric_reporters`).
  - Now, when PRIDE's words alone routed a deposit to the isobaric profile, those words name label-free too, and not one
    probe file carries reporter ions, the deposit goes back to the profile it had. Its label is recorded as `label_free`
    from `probe_spectra` (D34: spectra beat text), and the probe QC runs again under that profile, whose own routes
    (ion-trap MS2, reporters after all) apply as for any deposit.
  - A probe with reporters in some files and not others is refused as before: that is a mix, to be split. A deposit PRIDE
    files as TMT alone is not second-guessed.
  - The decision is kept in the state (`label_from_spectra`), so a restart before the search or a `batch retry` keeps it.
    A worker's package carries it to the controller.
- **A probe worker's pass gets this release's chemistry screen before its whole download** (PXD025746, 2026-11-11).
  - A deposit the worker passes waits here for its whole download and search, and that wait can span a release. PXD025746
    (mouse, one raw file) was passed on 11-09 under v0.4.43, the day before v0.4.44 made iodoTMT wait for its own profile.
    A worker's pass got only this machine's duplicate screen, so it was downloaded and searched as ordinary TMT on every
    lysine and peptide end. iodoTMT tags cysteines: 18 PSMs of 44,828 MS2. The failed search, made while it was adding
    to a spectral library, also turned the library off for every later search of that driver.
  - Now the pass is screened for its chemistry here too, as the deposit's own probe would be. A chemistry no profile of
    this release searches (iodoTMT, SILAC, a chemistry park) waits as the screen makes it wait, before anything is
    downloaded. Under the release that made the pass, the screen gives the pass's own answer again.
- **The thin late fractions of an isobaric deposit pass with it** (PXD027464, PXD030407, 2026-11-11).
  - Under an isobaric profile, QC refuses a file when fewer than 25% of its spectra carry reporter ions
    (`no_isobaric_reporters`). The late fractions of a fractionated plex hold few peptides. PXD027464's F36 and F37 carry
    reporters in 24% and 23% of their spectra, with all ten TMT10 channels. PXD030407's IMAC_21, 22 and 24 carry them in
    20%, 8.6% and 15%, with the same twelve TMTpro channels as its other files. Both deposits were refused whole.
  - Now QC reads a file's kit down to 5% of spectra with reporters. Such a file still fails on its own, but it passes with
    its deposit when nothing else failed it, its kit is the deposit's (the kit of the files that pass), and it shows every
    channel those files share. QC's `provenance.json` lists the files passed this way, with their shares
    (`thin_fractions_passed`).
  - Label-free runs carry no reporters: in three of them (25,000 to 41,000 MS2 each) the share was 0. The 5% floor keeps them
    refused, and a file with a kit other than the deposit's, or missing a channel, stays refused too.
  - A deposit refused this way before v0.4.45 does not reopen by itself: run `batch retry` on it.
- **A raw file an interrupted search already calibrated is neither downloaded nor calibrated again** (PXD028799, 2026-11-11).
  - Since v0.4.35 each raw file is deleted once MetaMorpheus has calibrated it. Windows Update restarted the machine
    during PXD028799's search, after 34 of its 48 raws were calibrated and deleted. The next driver set that search aside
    as interrupted, and its re-search would have downloaded all 34 again (about 14 GB) and calibrated every file afresh.
  - MetaMorpheus calibrates each file from its own data alone, so a file calibrated in an earlier run is the file this run
    would write (the user: "once a file is calibrated, we don't need to calibrate it again ... they can split").
  - Now, before anything is downloaded, the finished calibrations of a search set aside as interrupted become calibrated
    stand-ins in `02_fetch/spectra/calibrated/`, each with a record of the settings it was made under: profile, organism,
    MetaMorpheus and its mzLib, databases, and the Calibration task file. Only complete files count (both files written, the
    mzML closed). A failed search that someone retried is never used: a retry usually follows a change.
  - The fetch skips a raw that has a stand-in and writes its earlier manifest entry again (SHA-256 included); full QC keeps
    that raw's earlier verdict.
  - The search then runs MetaMorpheus twice: Calibration on the raws still on disk, then the later tasks on every
    calibrated file. Each run numbers its own task folders, so the search folder is `Task2SearchTask` under a
    Calibration, GPTMD, Search profile and `Task1SearchTask` under TMT, and the manifest's `search_results` names the
    folder on disk. `provenance.json` records `calibration_carried_over` and `calibration_run`, and the calibration run's
    log is `metamorpheus.calibration.log`.
  - A stand-in made under other settings is never searched. If its raw is still on disk, the raw is calibrated again. If
    the raw is gone, the search does not start: the stand-in is discarded and the raw is fetched on a later pass.
- **A search that fails while adding to a spectral library switches off that library only** (PXD025746, 2026-11-11).
  - A failure while a search reads and extends a library may be the library's fault, so the batch stops using it until
    someone looks (G46). It stopped using every library: after PXD025746 failed on the mouse TMT6 library, PXD027232
    (human) and PXD034029 (mouse TMT11, 240 files) were searched without theirs.
  - Now only the library chain that search read is off, for the rest of that driver; `batch.log` names it, and so does
    the search's provenance when it skips one. As before, a timeout never switches a library off, and a new driver
    starts with every library on.
- **A raw file with no MS2 at all is set aside as a failed injection** (PXD023647, 2026-11-10).
  - PXD023647 has 11 TMTpro files of about 800 MB and one of 1 MB, `..._90C_10B_12.raw`: a re-injection that recorded no
    scans (the 90C sample's real run is `90C_10`). A blank or failed injection (`too_few_ms2`) may be excluded with a record,
    but this file also failed every check that judges MS2: a 0.0 share of Orbitrap HCD, no reporter ions, no fragmentation
    to read. So it did not count as a blank, and the whole deposit was refused (`skipped_acquisition_full`).
  - Now a file that was read and holds no MS2 is judged on `too_few_ms2` alone, within the same limit (at most a tenth of the
    files). A file that could not be read stays a decision for a person. The QC report still lists every check it failed.
- **`pxreprise search` runs a profile that reads each deposit's chemistry** (aging PXR-A181, a MassIVE pilot, 2026-11-10).
  - Every current profile reads the deposit's protease, cysteine chemistry and label (G19). The batch reads them from
    PRIDE's record and the SDRFs; `pxreprise search` on local files had no way to give them, so it refused every such
    profile ("none was given for this search"). A deposit PRIDE does not host could not be searched under the current
    profile at all.
  - Now `search` reads them from the SDRF given with `--design` (PXReprise writes every deposit's, D65). A fact the SDRF
    does not state takes the default (trypsin, carbamidomethyl fixed, label-free). Each fact's source goes to provenance,
    as in the batch. PRIDE is never asked.

## 0.4.44 (2026-11-10)

**MetaMorpheus** unchanged. **Machine file:** no change needed. **Safe mid-batch?** Yes: swap the pin as usual. Payloads
already written keep their numbers until they are rebuilt. A probe worker takes the new release (`worker release`); its
packages probed under 0.4.43 are refused once and probed again.

- **The QC payload counts a deposit's protein groups correctly when its design has samples spanning several runs** (qc 016,
  PXR-C11).
  - With a design, MetaMorpheus labels the protein-group columns by sample. A sample spanning several runs (fractions,
    re-injections) has no run of its own.
  - Since 0.4.0, `protein_groups_quantified` and `runs_per_protein_group` were counted over the single-run columns alone,
    as if those were the whole table. PXD051203 (39 runs, 19 samples spanning several) read 236 groups, every one in 1
    run (`{"1": 236}`); it has 921 at 1%.
  - Now a group counts as quantified when any sample has it.
  - `runs_per_protein_group` is empty, meaning not measurable, once any sample spans several runs, and the payload's
    note says why.
  - Deposits whose every sample spans several runs used to report no quantified count, and now report one.
  - Three of the aging batch's 217 payloads carried the wrong numbers: PXD051203, PXD047293 and PXD051644.
- **The two fields now name their definitions** in `/2` payloads (qc 019, PXR-C13):
  `pxreprise:DEF-PROTEINGROUP-1PCT-MSMS v1` and `pxreprise:DEF-PROTEINGROUP-RUNS-MSMS v1`, in DEFINITIONS.md.
  - Both count groups seen by MS/MS (a spectral count above 0), not groups with an intensity. The name
    `protein_groups_quantified` comes from aging's builder, which never defined it.
- **A full search that identifies almost nothing is held, not delivered.** Every profile now checks the full search
  before delivery: if its PSMs at 1% are under 1% of its MS2 spectra, the search is kept on disk, the deposit waits as
  `waiting_low_identifications`, and a row in `decisions_needed.tsv` asks a person.
  - Why: TMT deposits run no probe search, so nothing caught a wrong label. On 2026-11-09/10, PXD002479 (110 PSMs, 0.07%)
    and PXD022888 (0.42%) were delivered: both are labelled with iodoTMT, a cysteine tag, and were searched as TMT on
    lysines and N-termini. Of 234 delivered searches, 8 were under 1%. The median is 40% label-free, 23% TMT.
  - A sample that really holds few peptides (a pulldown, a secretome) is delivered once the question sets the deposit's
    own floor: `[exceptions.PXD...] min_identification_rate = 0`, with the reason. The delivery's note quotes it.
- **iodoTMT is read as its own label and waits for a profile** (`waiting_iodotmt_labelling`), instead of being searched as
  TMT on lysines and N-termini. iodoTMT tags cysteines. PRIDE files such deposits as plain TMT (PXD002479's quantification
  and even its PTM list; PXD022888's "TMT intensity 126..."), so the deposit's own words win over every source but a curated
  SDRF: "iodoTMT", "iodo-TMT", "iodoacetyl tandem mass tag".
- **The screen reads two more pulldowns as enrichment:** a click reaction to biotin, a biotin azide or alkyne, or an
  isoprenoid analog is `chemical_probe` (PXD037896, prenylated proteins on an alkyne isoprenoid analog), and an anti-TMT
  resin or antibody is `affinity_purification` (PXD002479). Both had been screened as whole proteomes.
- **`batch retry` can put a deposit that has not started yet first.** Until now it refused any deposit missing from
  `state.json`. A queued deposit could then wait without end behind a probe worker's passes, which go ahead of every
  deposit still to be probed on the main machine while the worker keeps refilling its window. PXD034029 was queue entry 1
  for ten hours and never started. A retried deposit goes ahead of the worker's passes, and its `requeued` record says
  `not_started`.

## 0.4.43 (2026-11-09)

**MetaMorpheus** unchanged. **Machine file:** no change needed. A new optional key, `deliver_split_deposits` (default
false), lets split searches be delivered. **Safe mid-batch?** Yes: swap the pin as usual. Nothing changes for a question with no
`[splits]`.

- **A deposit can be split: one search per species (or per enrichment, label or chemistry), each delivered on its own.** This is
  D33 (design/PLAN_split-deposits.md). The user asked for it on 2026-11-08: "These dual species repos should be split and that
  should be an option for the human".
  - The question names the groups in `[splits.PXD012345]` (`reason`, `by`), with one sub-table per group that takes the keys of
    `[exceptions]`. Each group says which raw files are its own, and under `by = "species"` which species it is.
  - Each group is its own search, keyed `<accession>-<group>` (`PXD076192-mouse`), with its own folder, state entry, probe,
    provenance and manifest entry, which carries `split_reason`. PRIDE is still asked about the deposit itself: its record, file
    list and checksums, and the ProteomeXchange accession MetaMorpheus writes.
  - Once split, a deposit is no longer queued, retried or caught up whole. Its earlier whole search stays on disk and does not make
    its own groups look like copies of it. Its manifest entry is retired (`status: superseded`, `reason: split into ...`) in the
    same write that adds the first group, as dataRepo asked (093).
  - A raw file belongs to one group only. This is checked against PRIDE's file list before any download. Two groups that take one
    file park as `waiting_split_overlap`, with a decisions row.
  - **Delivery waits for the store:** dataRepo's catalog does not yet roll a split up by accession (PXR-R32), so a served split
    would get a wrong PRIDE link and count as two deposits. Until the machine file sets `deliver_split_deposits = true`, split
    searches are searched and held (`DELIVERY HELD` in batch.log). The next batch start after it is set delivers them.
  - The decisions row for `waiting_other_organism` now offers the split first.
- **A deposit whose PRIDE record names two of the question's own species now waits for a person.** Until now, only an organism
  outside the question held a deposit back (v0.4.19). A record naming human and mouse, both in the question, was searched whole as
  the one the census queued first. PXD076192 has 4 mouse and 2 human raw files and was queued as human, so its mouse runs would
  have been searched against the human database. A TMT profile runs no probe search, so nothing later would have noticed. Such a
  deposit now parks as `waiting_other_organism` before any download, with a row in `decisions_needed.tsv`. The answers are the
  ones that status already takes: an `[exceptions]` entry that selects the runs to search, or one that names the `species`. Two
  names of one species (`Mus musculus (mouse)` and `Mus musculus`) count once.
  - In aging's batch, this holds back two delivered deposits at their next catch-up re-search: PXD027526 and PXD035412 (human and
    mouse, no exception). Their served results stay served. Four deposits deferred for size (PXD006921, PXD009792, PXD022723,
    PXD031456) would park if they are looked at again. Four more already carry an exception that answers it and go on as before.
- **A TMT 6-plex file is read as TMT6 again, not TMT18.** The kit reader decides which channels a file used by comparing each channel
  with the typical one. The typical one was the median of every channel with any reporter peak, and a channel the deposit never used
  still gets a chance peak within 3 mDa in a few of a file's thousands of spectra. In a file with six real channels, ten such channels
  outnumbered the real ones: the median fell into the noise, and any channel in four spectra counted. PXD007229 (six TMT 6-plex
  sets, 2016) read TMT18 in 32 of its 60 files, TMT10 in 5 and TMT6 in 23, and its search was refused for mixing reagents. Now
  the typical channel is judged only among channels present in at least a tenth as many spectra as the most common one. Files
  with nine or more real channels per file were never affected. Every isobaric raw file on disk was re-read with the fix: PXD007229
  and PXD016199 now read TMT6 in every file, PXD012552 the TMT reagent instead of TMTpro, and two files lose a channel that was
  never a sample (PXD014929's 128N in 5% of spectra, PXD023435's 130N in 20%). The QC reports of delivered deposits show no channel
  that only chance peaks could put there.

## 0.4.42 (2026-11-08)

**MetaMorpheus** unchanged (`lowres@8` runs 1.1.13, as `lowres@7`). **Machine file:** no change. **Safe mid-batch?** Yes: swap the
pin as usual. The new profile runs only for a question that names it.

- **New profile `label-free-dda-lowres@8`: the ion-trap method can search an NBF-Cl deposit.** A deposit's chemistry is read
  under the question's Orbitrap profile, and a probe that finds its MS2 read in the ion trap sends it to the ion-trap profile.
  `lowres@7` ships no custom modification, so a deposit whose cysteines carry NBF failed its probe search there at every driver
  start ("ships no custom modifications": PXD048079 and PXD045806). `lowres@8` is `lowres@7` plus the modification file and the
  NBF-Cl mapping that `label-free-dda@14` ships, and a test holds it to that. NBF on C is searched variable, as under `@14`.
  `@14`'s GPTMD-only side reactions stay out, because the ion-trap profiles run no GPTMD. Any other deposit is searched exactly as
  under `lowres@7`. A second test holds the newest ion-trap profile to every thiol reagent the newest Orbitrap profile models.

## 0.4.41 (2026-11-07)

**MetaMorpheus** 1.1.14 for the new `tmt-dda@4`; every other profile unchanged (the label-free ones stay on 1.1.13). **Machine
file:** add `"1.1.14"` under `[metamorpheus]` to run `tmt-dda@4`. A new installation now needs `"1.1.13"` in place of `"1.1.11"`
(the guide installs `label-free-dda-uniprot@1`). **Safe mid-batch?** Yes: swap the pin as usual.

- **New profile `tmt-dda@4`: the TMT method on MetaMorpheus 1.1.14.** It is `tmt-dda@3` on 1.1.14 and the agingPTM-v8 databases,
  nothing else, and a test holds it to that. 1.1.14 fixes a calibration failure (MetaMorpheus #2939). On PXD034564 (TMT10,
  SPS-MS3, 32 files, `tmt-dda@3`'s settings) 1.1.13 calibrated 16 files and 1.1.14 all 32: target PSMs at 1% 59,443 to 68,948
  (+16.0%), peptides +15.5%, protein groups +4.8%, and 99.2% of 1.1.13's peptidoforms found again. datarepo 1.4.3 ingests the output.
  The label-free profiles stay on 1.1.13: their identifications are identical under 1.1.14, but match-between-runs moves (mzLib
  1.0.597 draws its decoys differently), and whether the refused transfers are right is not yet measured.
- **agingPTM-v8**, the rebuild a new MetaMorpheus version calls for: v7's build on the catalog of 2026-11-07 (197 deposits), with
  one more enriched deposit excluded (42). Human's proteome and the human and rat isoform files are byte-identical to v7's; mouse
  gains 282 sites (12,063 to 12,345) and 10 isoform sites; rat keeps 76 more of UniProt's own sites. No GO id is missing from
  go.obo. Checksums in `data/ptm-db/agingPTM-v8`.
- **The guide now installs `label-free-dda-uniprot@1`.** Getting started, the README, the example questions and the machine
  template name it and MetaMorpheus 1.1.13 in place of `label-free-dda@2` and 1.1.11, and a test holds every example to a profile
  whose databases download and whose MetaMorpheus the template names. A first run now downloads three proteomes, about 1.7 GB,
  in place of mouse's 0.5 GB. `pxreprise search` alone still takes only a profile with fixed chemistry, such as `@2`.
- **The guide names dataRepo 1.4.4.** It fixes a security bug in `datarepo mcp`, which a client could use to write into a
  repository's folder. Ingest, catalog and website are unchanged, and nothing needs ingesting again.
- **New profile `label-free-dda-uniprot@1`: today's label-free method on databases the engine downloads.** It is
  `label-free-dda@14` with only its databases changed, and a test holds it to that: `uniprot = "UP..."` for human, mouse and rat
  in place of the ageing project's unpublished files. So a new installation or a new question can run the current method, on
  MetaMorpheus 1.1.13, with nothing but a download.
  - **Reviewed entries only:** human 20,414, mouse 17,279, rat 8,235 on 2026-11-06, against 20,652, 21,872 and 21,416 in the
    one-protein-per-gene sets. mzLib's gene-centric download is broken until mzLib #1554 merges; a later version can move to it.
  - **The probe searches all three species, so a first probe downloads all three,** into `<database_dir>/uniprot`.
  - **Results are not pooled with `@14` as one method:** no ageing-project sites are added, and UniProt's own sites are all kept.
  - **A downloaded database is identified by its checksum, not the profile key.** Two machines can hold different downloads under
    this one profile. Each search records the file's date and SHA-256.
- **A TMT10 file is no longer read as TMTpro because of an isotope peak.** Every reporter's m/z is the channel two below it plus
  one carbon-13, so a strong channel's isotope lands exactly on the next kit's channel, and the brighter the file the more spectra
  show it. Under v0.4.36's rule, 131N's isotope on 132N made 9 of PXD034564's 32 TMT10 files read as TMTpro, and the search refused
  the deposit for mixing kits. A deposit misread whole would have been searched with the wrong reagent. A channel now counts only
  if it is at least 15% as tall as the channel one carbon-13 below it: on four deposits isotopes measured 0.03 to 0.08, and real
  channels 0.37 to 1.39. One delivered deposit was misread this way: PXD051031 is TMT10, delivered as TMT11 because 130C's isotope
  crossed the old threshold in one of its 24 files (131C is 0.045 of 130C in all of them). A re-search corrects it.
- **A channel holding no sample is no longer delivered as one.** With no SDRF to say which sample is in which channel, the default
  design called every channel of the kit a study sample, so a channel left unused went out holding only its neighbour's isotope, or
  nothing. Three of the four TMT deposits delivered so far carry such channels: PXD051031 131C, PXD027548 130C, PXD043296 six of 18.
  The default design now marks a channel QC saw no sample in, file by file, as `Sample Type` `empty`, and the provenance counts them
  (`channels_without_sample`). File by file, because a default design makes each file its own plex: PXD035577 has samples 1 to 8 and
  9 to 16 on different channels of one kit, and across the deposit every channel looks used. The row stays because MetaMorpheus writes a column for every channel of the kit
  and dataRepo refuses a column no row labels. An SDRF, curated or deposited, is left as it is. Those three deposits change only if
  they are searched again.
- **A whole deposit set aside by QC now tells someone.** QC refusing a file of a fully downloaded deposit used to log one line and move on.
  It now writes a `decisions_needed.tsv` row with the file and the reader's own words. PXD005035's 142 files and 280 GB waited on one raw file
  flagged "still being acquired", and no row said so.
- **An SPS-MS3 file's reporters are judged in its MS3 alone.** Its ion-trap MS2 cannot carry them, and counting them halved the share: two of
  PXD035577's real fractions failed as `no_isobaric_reporters`.
- **A profile with a probe search downloads every species' UniProt database before any raw file.** The probe reads them all, so a
  stall on another species used to happen inside it: its raw files were wasted and the deposit parked as `probe_search_failed`. It
  now waits for its next pass, as a stall on the deposit's own species always has. Profiles naming prepared files are unaffected.
- **A batch's wait can no longer hang or crash at its very end.** `BatchRunner.WaitAsync` checked the clock, then worked out
  the time left. If the deadline passed in between, the time left was negative, and `Task.Delay` rounds toward zero: 1 to 2 ms
  late meant "wait forever", with no message and no STOP check, and 2 ms or more late threw `ArgumentOutOfRangeException` and
  ended the driver. It affects the wait between download passes and a probe worker's polling. It was seen once, on CI, and
  never in the aging batch's log, but a heavily loaded machine makes it likelier. The wait now ends when its deadline has passed.
- **The log no longer sends a reader to the wrong service when UniProt is what is down.** A queue ending on a UniProt outage said
  "still waiting on PRIDE"; it now says "PRIDE or UniProt". And a database download no longer promises "takes minutes": on
  2026-11-07 UniProt's REST service gave about 3 kB/s, while its file server gave this machine 9.6 MB/s. A slow transfer is not a
  stall (mzLib gives up only after 2 minutes with no data at all), so it can run far longer than that.

## 0.4.40 (2026-11-05)

**MetaMorpheus** unchanged (1.1.13). **Machine file:** unchanged. **Safe mid-batch?** Yes: swap the pin as usual.

- **New profile `tmt-dda@3`: an enriched TMT deposit is searched with its enriched PTM classes as variable
  modifications.** It is `tmt-dda@2` with two changes:
  - `engine.enriched_variable = true`;
  - the agingPTM-v7 databases, as `label-free-dda@13` uses.
  
  The enriched classes are the ones the library routing uses: the curated manifest enrichment over the screen's, plus
  the probe's measurement. Each class is variable in every task, Calibration and Search, with `MaxModsForPeptide = 3`:
  phospho on S, T and Y; acetyl on K; succinyl on K; GG on K. Under `tmt-dda@2` a TMT phospho deposit is searched with
  phospho only at the database's annotated sites. A trial on four TMT10 phospho files found 39% more PSMs with phospho
  variable, at about 15 times the search time. `tmt-dda@3` holds no enriched deposit (`waiting_isobaric_enriched` is
  `tmt-dda@2`'s); a deposit already held needs `batch retry` once the question names `tmt-dda@3`. Provenance records
  `enriched_variable` (classes, mods, `max_mods_for_peptide`). `MaxModsForPeptide` joins the task-file keys the engine
  owns, so `[metamorpheus_settings]` may not set it.
- **New profiles `label-free-dda@14` and `label-free-dda-lowres@7`: no individual-file tables.** Each is its predecessor
  (`@13`, `lowres@6`) with `WriteIndividualFiles = false`, MetaMorpheus 1.1.13's own default. `tmt-dda@3` changes the
  same way before its release.
  - The per-file PSM, peptide, protein-group and peak tables are no longer written, and FDR is no longer re-run file
    by file for them. On PXD025315 the peak tables alone were 126 copies of a 1.49 GB file (MetaMorpheus #2954).
  - Identifications, quantification and every whole-search count are unchanged.
  - A question names `label-free-dda@14` just ahead of `@13`, and `lowres@7` ahead of `lowres@6`, keeping the old ones.
- **The QC payload takes a file's `ms2_scans` from the spectra QC when `results.txt` has no per-file line.** It is the
  same count, the scans with MS order 2: equal on all 858 files of the 24 deposits searched from 2026-10-29 to
  2026-11-05. A per-file line, where a search wrote one, still wins.
- **What the new profiles cost for now:** `results.txt` writes each file's `MS2 Scans` and `Precursors` lines only with
  the tables, until a MetaMorpheus release writes them without (MetaMorpheus #2955).
  dataRepo reads its per-run `ms2_scans` and `precursors` from those lines, so a deposit searched under the new
  profiles before that release has neither per run. Dataset totals are unchanged.
- **`pxreprise search --enriched phospho,GG`** names the PTM classes a deposit enriches for a search run by hand. The
  batch reads them itself: the library routing, and the variable mods of `tmt-dda@3`.
- **`pxreprise worker release` refuses a MetaMorpheus or .NET folder on the share that has no `SHA256SUMS`.** The worker
  never runs software it cannot check. A MetaMorpheus folder copied to the share without its sums once stopped a
  worker generation at install. `pxreprise worker sums <dir>` writes the file.

## 0.4.39 (2026-11-04)

**MetaMorpheus** unchanged (1.1.13). **Machine file:** unchanged. **Safe mid-batch?** Yes: swap the pin as usual.

- **A question can replace a deposit's raw file with a local copy** (`[exceptions.PXD...replace_files."<file>"]`:
  `path`, `pride_sha1`, `sha256`, `note`). This is for a file damaged at the source and repaired by hand, such as
  PXD025315's six files with one range written twice.
  - The file is never downloaded.
  - PRIDE must still list the SHA-1 the copy was made for. If PRIDE has changed the file or lists none, the fetch
    stops for a person.
  - The copy must have the SHA-256 the question gives.
  - A later pass keeps a replacement already in place.
  - The fetch provenance (`replaced_files`, flag `replaced_by_question`) and the delivery's manifest note (`REPLACED RAW
    FILES`) name each replaced file, with both checksums and the reason.
- **An enriched deposit is not searched under an isobaric (TMT) profile.** It waits as `waiting_isobaric_enriched`.
  No isobaric profile yet searches the enriched PTM class as a variable modification, so its phospho sites would reach
  the catalog forced onto the database's annotated positions. The enriched classes are the library routing's: the
  curated manifest enrichment over the screen's, plus the probe's measurement. A TMT phospho trial gave 39% more PSMs
  with phospho searched as variable.
- **A stop at the disk floor is announced.** When a deposit's download would take the disk below `min_free_gb`, the
  batch stops starting new deposits, as before, and now also writes a row to `decisions_needed.tsv` and a `DECISION
  NEEDED` line to batch.log. The choices: free space, lower the floor, or set the deposit aside. Unannounced, this stop
  once left a batch idle for about 13 hours.

## 0.4.38 (2026-11-04)

**MetaMorpheus** unchanged (1.1.13). **Machine file:** unchanged. **Safe mid-batch?** Yes: swap the pin as usual.
A question names `label-free-dda@13` only once this release runs its batch: an older engine refuses the profile.

- **New profile `label-free-dda@13`: `@12` on regular databases, with two GPTMD list changes.**
  - **Regular databases (agingPTM-v7).** UniProt's own PTM sites are kept only where a deposit not enriched for the
    site's class identifies them: human 14,683 of 56,212, mouse 17,029 of 50,544, rat 4,987 of 27,325. UniProt's
    annotations include sites found only by enrichment studies, and a database's PTMs should mimic the sample's.
    Measured against entrapment on three deposits (results/regular-db-trial_2026-11-04): peptides -0.6% to +0.9%,
    FDP equal or lower, 1-3% of the peptides on UniProt sites lost.
  - **GPTMD offers Formylation on S and on T, and no longer Malonylation on K.** Formic acid formylates S and T. Without
    S and T on offer the mass was placed as formyl on K, often at a trypsin cut (results/acyl-gptmd_2026-11-03).
    Malonylation on K had 10% of its GPTMD sites on entrapment partners.
  - Every other setting is `@12`'s. Deposits searched under `@12` are not re-searched.
- **`tools/ptm-db/BuildPtmDb.cs --uniprot-sites regular`** writes such a database. Each UniProt site and its verdict
  (the deposits that vouch for it) go to `uniprot_sites_<organism>.tsv`.
- **A profile can take modifications out of GPTMD's list** (`engine.gptmd_drop_mods`, the mirror of
  `gptmd_extra_mods`). MetaMorpheus's default list is every Common Biological, Common Artifact and Metal entry of its
  Mods.txt, so until now a class the data refuse could not leave it. An entry the list does not hold is refused when the
  task is written, never skipped. `label-free-dda@13` is the first to use it (Malonylation on K).
- **An enriched deposit no longer adds its enriched-for PTM class to the organism's spectral library.** Such spectra
  now go to a chain of that class's own (`mouse_phospho`, `mouse_acetylk`, `mouse_succinylk`, `mouse_gg`), and every
  other spectrum registers as before.
  - **Per class:** a ubiquitin enrichment's phospho stays in the regular library. A protein pulldown (affinity
    purification, IP, proximity labelling) enriches no PTM class.
  - **Already in the regular library:** where the regular library already holds a spectrum's name, the regular
    library's own spectrum is kept, so an enriched run cannot replace it either.
  - **How classes are judged:** by the modification's mass and residue. UniProt's and GPTMD's names for the same
    chemistry count as one, and N-terminal acetylation is not acetyl-K.
  - **Which classes a deposit enriches:** its manifest entry's own `enrichment` and `run_enrichment` keys (else the
    screen's call), plus the probe's measurement. The rule is per deposit, because a library entry does not say
    which run it came from.
  - **Why:** these libraries are meant for label-free library-based DIA, where every library entry is a candidate.
    71-79% of the regular libraries' phospho spectra had been seen only in phospho-enriched deposits
    (results/enrichment-split_2026-11-04).
  - **Not yet:** searches read the regular chain only, and the spectra already in the regular libraries stay until
    they are cleaned.

## 0.4.37 (2026-11-03)

**MetaMorpheus** unchanged (1.1.13). **Machine file:** unchanged. **Safe mid-batch?** Yes: swap the pin as usual.

- **An isobaric search's manifest entry names the reagent and its plex.** datarepo 1.4.1 names reporter channels by
  them and refuses an isobaric search whose entry says `labelling: none`, as the first two `tmt-dda@2` deliveries were.
  The entry now says `quant_method: TMT`, `labelling: TMT` and `labelling_plex: <n>` (or `iTRAQ`), from the kit the
  search used. An entry written by 0.4.35 or 0.4.36 needs the two keys added by hand before its ingest is retried.
- **Files of one TMT reagent that read different kits are searched together.** A channel weak in some files is not
  seen there, so one TMT10/TMT11 experiment can read TMT10 in some files and TMT11 in others, and the search refused
  it. TMT6, TMT10 and TMT11 are one reagent: the deposit is now searched with the largest kit read, which holds every
  file's channels. Different reagents (TMT11 and TMTpro, or the two iTRAQ kits), or a file with no kit, still refuse.

## 0.4.36 (2026-11-03)

**MetaMorpheus** unchanged (1.1.13). **Machine file:** unchanged. **Safe mid-batch?** Yes: swap the pin as usual.

- **A TMT deposit that left a channel unused is no longer refused as unlabelled.** QC under an isobaric profile reads
  the kit from the spectra. It wanted every channel of a kit seen as often as the others, so a TMT10 experiment with
  one channel nearly empty matched no kit (TMT6 holds the same channels) and failed `no_isobaric_reporters`. Now the
  kit is the smallest one holding every channel seen; how often each channel is seen is still recorded. Found on
  PXD027548: every file of its TMT10 proteome and phosphoproteome failed QC under 0.4.35 and is TMT10 now.

## 0.4.35 (2026-11-02)

**MetaMorpheus** unchanged (1.1.13 for `@12`, `lowres@6` and `tmt-dda@2`). **Machine file:** `datarepo` must name
datarepo 1.4.1 or newer before a question names `tmt-dda@2` (1.4.0 refuses isobaric searches); a new optional key
`delete_raw_after_calibration` (default true). **Safe mid-batch?** Yes: swap the pin as usual.

- **`tmt-dda@2` is available.** It was `pending` in 0.4.34 while delivery was open; datarepo 1.4.1 now ingests isobaric
  searches (one assay per file and channel). A question that names it routes TMT and iTRAQ deposits to it. Deposits
  an earlier version parked as labelled are not looked at again by themselves: `batch retry` each.
- **A TMT or iTRAQ deposit the screen's words missed still reaches the isobaric profile.** Before, under a profile that
  reads the deposit's chemistry, a label named only in PRIDE's quantification methods or the SDRF parked the deposit
  (`waiting_tmt_labelling`), and reporter ions in every probe file parked it (`waiting_tmt_dda_2`), even when the
  question named an isobaric profile. Now, when the question names an available isobaric profile that takes the deposit,
  the deposit is routed there (`routed_isobaric`: `chemistry` or `spectra` in the state entry) and probed under it. A
  question with no such profile parks as before.

- **A raw file is deleted as soon as MetaMorpheus has calibrated it**, while the search runs, not hours later at cleanup.
  Calibration is per file, and GPTMD and the search read only the calibrated `-calib.mzML`. The search checks each
  minute and once at its end; a file counts as calibrated when its `<name>-calib.mzML` is non-empty AND its
  `<name>-calib.toml` exists (MetaMorpheus writes the toml after the file). A file whose calibration failed keeps its
  raw. The search's `provenance.json` lists the deleted files (`raw_deleted_after_calibration`). A profile without a
  Calibration task deletes nothing early. The cost: a search that must be redone fetches its raws again (as after
  cleanup today). On PXD048877 (30 files) the calibrated files were 0.70x the raws' size, so a search's peak disk use
  drops by about the raws' size. `delete_raw_after_calibration = false` keeps them.

## 0.4.34 (2026-11-01)

**MetaMorpheus** unchanged (1.1.13 for `@12` and `lowres@6`). **Machine file:** no change. **Safe mid-batch?** Yes: swap
the pin as usual.

- **New profile `tmt-dda@2` (pending): isobaric searches on MetaMorpheus 1.1.13** (design/PLAN_tmt-dda-2.md), built from
  a TMT trial (results/tmt-trial_2026-10-29: PXD034564, SPS-MS3 TMT10, 60,528 PSMs and 6,508 protein groups, every
  channel quantified).
  - **Kit:** QC reads each file's kit from its spectra (`isobaric_kit`: TMT6/10/11/16/18, iTRAQ). It accepts SPS-MS3
    (`sps_ms3`: ion-trap MS2, reporters in MS3), searched as LowCID at the low-res product tolerance.
  - **Search:** the kit is fixed on K and the N-terminus in every task, and named (`MultiplexModId`). Reporter-ion
    quantification; Calibration -> Search; a new `precursor_window = "wide"` (±20 ppm in every task).
  - **Library:** a chain of its own per kit (`mouse_tmt10`), starting blank, for Orbitrap MS2 only.
  - **Design:** the search writes TmtDesign.txt from the question's curated SDRF, else the deposit's (mzLib
    `SdrfIsobaricDesign`, against the kit QC read). The plex is a column the SDRF states, else one plex, which mzLib
    accepts only if every file carries the same channels. With no such SDRF the search runs on PXReprise's own default
    design and is flagged `no_channel_design` (QuantProject 079's recommendation, as D31 for label-free): each file
    its own plex, each channel its own sample, so nothing is claimed that the deposit did not say. The probe logs which
    design a deposit will get. A curated SDRF that is refused stops the search. The search fails when the reporter
    table lacks a design sample. A TmtDesign.txt PXReprise wrote is marked (`TmtDesign.txt.pxreprise`) and removed on
    the next attempt; one put there by hand still stops the search. MetaMorpheus's own TMT SDRF from the trial reads
    back to the trial's design, row for row. An isobaric search no longer carries the label-free `no_design_file` flag.
    Every SDRF is first restricted to the search's files by mzLib's `SdrfSearchScope.Restrict` (QuantProject 085). Read
    directly, an SDRF an earlier search wrote was refused for each calibrated file (`X-calib.mzML` in `comment[searched
    data file]`). What the scope could not join is recorded under `scope`.
  - **Pending:** no deposit routes to it until delivery is settled (QuantProject 078, dataRepo).
- **A deposit you put back with `batch retry` or `batch research` goes ahead of the queue order**, oldest request
  first (a deposit downloaded already still goes before it). Both used to leave the deposit at its place in the queue:
  a re-search asked for on 2026-10-29 waited three days as entry 235 of 295, behind every new deposit. batch.log says
  `<PXD> taken next: a person asked for it`.
- **A search with low-resolution MS2 writes and reads no spectral library**, whatever the profile says. MetaMorpheus's
  library mode matches every fragment charge, and at the ion trap's ±0.5 Da decoys score as targets do: the TMT trial
  found 0 PSMs with it and 59,028 without. The lowres profiles never had one.
- **A search that respects cleavage-blocking modifications no longer has its library checked for them** (cleavageRules
  009). Since v0.4.32 every new library version drops a spectrum whose last residue carries a modification that blocks
  trypsin at every place it occurs (PXR-V8). A search run with `RespectCleavageBlockingModifications = true` (`@12`,
  `lowres@6`, `tmt-dda@2`) writes no such spectrum, and its parent version is already clean: PXD061654's `@12` library
  (mouse v113, 1,225,187 spectra) had 0. The rule still applies to a search under any other profile. Dropping
  GPTMD hydroxy-P/K sites is unchanged (750 on that same library). The library record says which rules were applied
  (`blocked_cterm_rule`).
- **A calibrating profile puts its one fragmentation call into every task.** Calibration's per-file settings files
  drop a per-file `DissociationType`. A deposit whose files disagree is refused under such a profile.
- **A stalled Aspera transfer is given up.** An `ascp` session whose download receives no data for
  `fetch_stall_minutes` (default 5) is killed and the file retried, as an HTTPS download already was. On 2026-10-29 one
  session received nothing for 9.3 h without exiting, and a draining driver waited on it the whole time.
- **HTTPS downloads are checked by mzLib as they arrive** (pride PXR-W6). A file PRIDE lists an MD5 for is fetched
  through mzLib's checksum overload (#1427, #1449), which checks its size and MD5 while writing. A copy that fails
  never reaches the file's name and is fetched again, and a stopped transfer resumes (#1481, mzLib 1.0.596). The
  engine no longer reads such a file a second time. PRIDE's MD5 is now taken first, and its SHA-1 only where no MD5 is
  listed. Aspera copies and SHA-1-only files keep the engine's own check.
- **A design with a numbering gap is refused up front under MetaMorpheus 1.1.12 or older.** Since mzLib 1.0.596 a design
  keeps the SDRF's own replicate and fraction numbers, gaps included. 1.1.13 quantifies a gap with a warning; older
  releases refuse the design, and that was caught only after the whole search. The search set-up now names the gaps.
- **Search provenance records the mzLib MetaMorpheus runs on** (`metamorpheus_mzlib_version`, read from the release's
  `CMD.deps.json`), beside the engine's own `mzlib`. The two can differ.
- **A search fails if MetaMorpheus searched other bytes than it was given.** MetaMorpheus 1.1.13 states each loaded
  database's path and SHA-256, and a GPTMD database's parents. Each is checked against the files the search passed, and
  recorded as `metamorpheus_databases`. Releases before 1.1.13 state none of this, and nothing is checked.
- **Search provenance records the identification filter MetaMorpheus states** (`identification_filter`: the filter and
  threshold of each count line, plus any "PEP filtering was requested, but ..." sentence), and the design-numbering gaps
  it quantified with a warning (`design_gaps`).

## 0.4.33 (2026-10-29)

**MetaMorpheus 1.1.13** (released 2026-10-29) for the new profiles. **Machine file:** add `"1.1.13" = "<folder>\CMD.exe"`
under `[metamorpheus]` (the release's `MetaMorpheus_CommandLine.zip`, sha256 `95f0838f...9110`), and point `datarepo` at
a release that ingests MetaMorpheus 1.1.13's output (below). **Safe mid-batch?** Yes: swap the pin as usual, and
clean each organism's library in the gap (`library repair`, as for 0.4.32). A question takes the new profiles by naming them.

- **New profiles `label-free-dda@12` and `label-free-dda-lowres@6`: MetaMorpheus 1.1.13.** Trial on two mouse deposits
  against 1.1.12 with the same settings: identical PSMs, peptides and protein
  groups at 1%, intensities r = 1.000. Both also set:
  - `RespectCleavageBlockingModifications = true` in every task: no peptide ends at a cut on a modification that blocks
    the protease (citrulline, acyl-K, GG-K after trypsin), and GPTMD no longer places one there (MetaMorpheus #2925,
    #2915; mzLib #1119). On the trial deposits every such peptide was gone (55 citrullines on one); PSMs +0.1-0.4%.
  - `WriteIndividualFiles = true`: MetaMorpheus 1.1.13 turned its default off (#2914), and the QC payload's per-file
    lines come from those tables.
  - `@12` searches **agingPTM-v6** (below); `lowres@6` keeps agingPTM-v3, as every ion-trap profile has.
- **Deliveries need a datarepo that reads MetaMorpheus 1.1.13's output.** 1.1.13 quantifies a PSM that is ambiguous only
  in where its modifications sit under a `|`-joined sequence (#2917). datarepo 1.3.6 refuses such a bundle ("quant_values
  ... 290 value(s) with no matching row"); dataRepo's release carrying DATAREPO-D7 ingests it.
- **The engine is on mzLib 1.0.596.** An SDRF's own replicate and fraction numbers are now kept, gaps included (mzLib
  #1426). MetaMorpheus 1.1.13 quantifies a gap with a warning (#2928); 1.1.12 refuses it. **Do not search a 1.1.12
  profile with this version**: name `@12` and `lowres@6` ahead of every 1.1.12 profile.
- **Profiles can set any MetaMorpheus task setting:** `[metamorpheus_settings.<all|calibration|gptmd|search>]`
  `Key = value`, written over that key's line in the generated task file. A key the pinned MetaMorpheus does not write
  fails the search set-up; keys the engine writes itself (threads, protease, modification lists, tolerances, library
  switches) are refused at load. Recorded in provenance as `metamorpheus_settings`.
- **agingPTM-v6**: the canonical proteomes with the sites of aging's catalog of 2026-10-27
  (178 datasets): human 7,889, mouse 11,538, rat 2,048 (v5: 7,050, 9,400, 1,634). Enriched-for PTMs left out for 38
  deposits plus every run measured as enriched; no GPTMD Hydroxylation on P or K. The database builder now
  measures enrichment from each bundle's `psms.parquet` when the catalog has no `psms_1pct` (catalog version 13).

## 0.4.32 (2026-10-27)

No MetaMorpheus change. **Machine file:** no change. **Safe mid-batch?** Yes: swap the pin as usual, and run
`library repair` for each organism in the gap (below). A question takes the new profile by naming it.

- **Spectral libraries are cleaned, and stay clean.** Every library version the engine registers, and every
  `pxreprise library repair <organism> --databases a.xml,b.xml`, leaves out two kinds of spectrum:
  - **blocked at a cut C-terminus:** the modification on the last residue blocks trypsin (citrulline, acyl-K, GG-K),
    and mzLib's `CleavageBlockingPolicy` rules out every place the sequence occurs in the organism's target proteins.
    A spectrum is kept when any occurrence is a protein C-terminus, and when the sequence occurs nowhere. This is
    cleavageRules' rule (PXR-V8), so the libraries agree with the search once a MetaMorpheus release runs with
    `RespectCleavageBlockingModifications`. Library-based DIA takes its candidates from the library itself, so these
    spectra must leave the file, not merely go unscored.
  - **a GPTMD hydroxylation on P or K:** the classes agingPTM-v5 removes (below). UniProt's own stay.
  - The version's registry record says what was dropped, by modification (`cleaning`). On rat v037: 3,344 blocked
    and 5,292 hydroxylated of 265,699 spectra.
  - **Why:** the user, 2026-10-27: "clean the libraries now and keep them clean until clean libraries are produced. i
    rather this than starting from no library".
- **New profile `label-free-dda@11`: `@10` on agingPTM-v5.** v5 is v4 without its GPTMD-added Hydroxylation on P and
  K sites (human 3,442, mouse 6,468, rat 1,033), every other byte the same; `aging_isoforms_<org>_agingPTM-v5.xml`
  are the overlays' v5 forms. 19-21% of those sites had Trp or Met within two residues, against 10-13% for every P or K
  of the same proteins: oxidised Met or Trp placed on the wrong residue. `BuildPtmDb.cs` no longer selects either
  class, so later databases stay clean until a GPTMD change makes those sites trustworthy.
- **mzLib 1.0.595** in the engine (MetaMorpheus 1.1.12 keeps 1.0.594 in its own process), for the cleaning rule.

## 0.4.31 (2026-10-27)

No MetaMorpheus change. **Machine file:** no change. **Safe mid-batch?** Yes: swap the pin as usual. A question takes
the new profile by naming it. 0.4.30 was released but never run as a batch, so this swap also brings in its
`qc-payload/2`.

- **New profile `label-free-dda@10`: GPTMD adds a site only where it improves the match's score.** It is `@9` with
  MetaMorpheus's `ImprovedScoreFilter` on the GPTMD task. Every other setting, including GPTMD's modification list,
  is `@9`'s.
  - **Why:** without a filter, GPTMD adds every placement that fits a mass difference. An entrapment test (GPTMD over
    the proteome plus a shuffled copy, where any site on the copy is false) found 12.9%, 4.2% and 7.9% of GPTMD's
    sites false on a mouse, a human and a rat deposit. With the filter: 4.3%, 1.0% and 1.5%, for 0.6%, 0.9% and 3.6%
    fewer peptides.
  - **Not done here:** modifications that block the protease at a peptide's cut C-terminus (citrulline, acyl-K) are
    to be refused by GPTMD and the search themselves, in MetaMorpheus, not by leaving classes out of the list.
- **A profile can name GPTMD's filters** (`[engine] gptmd_filters`), written into the GPTMD task's `GptmdFilters`
  and recorded in the search's provenance. MetaMorpheus ignores a filter name it does not know without a warning, so
  a profile naming one is refused when it loads.

## 0.4.30 (2026-10-25)

No MetaMorpheus change. **Machine file:** no change. **Safe mid-batch?** Yes: swap the pin as usual. Payloads already
written keep their schema.

- **The QC payload is now `qc-payload/2`** (qc's D13; qctemplates 0.3.0 renders it).
  - **The per-file `psms`, `peptides` and `protein_groups` are the whole search's 1% set restricted to the file:**
    `pxreprise:DEF-PSM-1PCT-RUN`, `DEF-PEPTIDE-1PCT-RUN` and `DEF-PROTEINGROUP-1PCT-RUN`, v1. One cutoff for every
    run, so the PSM counts sum to the dataset's.
  - Under `/1` they were MetaMorpheus's per-file lines, each from an FDR recomputed on that file alone. Those lines
    exist only when MetaMorpheus writes its individual-file results, which MetaMorpheus #2914 turns off by default
    from its next release.
  - `ms2_scans` is still MetaMorpheus's per-file line.
  - **The payload lists the databases the search read** (`dataset.search_databases`: file, sha256, kind,
    UniProt release), from the search's provenance.
  - A `/1` payload can still be built (`Build(..., schema: QcPayloadBuilder.SchemaV1)`), the proven port of aging's
    builder.
  - **On PXD051203** the 39 runs' `/2` PSM counts sum to the dataset's 34,103. The per-run medians are 644 PSMs, 345
    peptides and 177 protein groups, against 619, 393 and 216 under `/1`.

## 0.4.29 (2026-10-25)

No MetaMorpheus change. **Machine file:** optional new key `[workers] gap` (default 5). **Safe mid-batch?** Yes: swap
the pin as usual, then publish the build to the probing machine (a build-only release). A question takes the new
profiles by naming them.

- **New profile `label-free-dda@9`: two side reactions of a deposit's own chemistry are offered to GPTMD.** They are
  never searched as variable: a variable modification is for one on most peptides, as oxidised methionine is.
  - **Ring-opened NEM** (`Nethylmaleimide+water on C`, +143.058 Da, UniMod 320) where NEM blocks the cysteines.
  - **Propionamide** (`Propionamide on C`, +71.037 Da, UniMod 24) where the protocol names a gel (SDS-PAGE, in-gel
    digestion, gel bands or slices, "gel-digested").
  - Both are typed `Common Artifact` in a new `profiles/lists/PXReprise_custom_modifications_v2.txt`, with v1's NBF
    entry unchanged. GPTMD may place one where the search already holds another modification on that cysteine, so
    each sits beside variable NEM or fixed carbamidomethyl.
  - **Tested on two raw files of each kind, `@8` against `@9`.** Ring-opened NEM was on 137 matches, 7% of the
    NEM-modified cysteine matches, and 5% more cysteine-peptide matches passed. Propionamide was on 13 matches, 0.25% of
    the cysteine matches, and took over 9 of 65 methyl-on-K artifacts. PSMs were flat to +0.7%, peptides -0.2%,
    protein groups unchanged.
  - **A deposit with neither side reaction is searched exactly as under `@8`.** New profile table
    `[chemistry_artifacts]` (needs `chemistry = "deposit"` and a GPTMD task). The side reactions read are recorded in
    the chemistry record and the experiment notes under any profile.

- **New profile `label-free-dda-lowres@5`, and `lowres@4` is not recommended.** `lowres@4` (0.4.28) searched MS2
  fragmented by HCD and read in the ion trap as MetaMorpheus's LowCID. Its evidence was measured under the probe
  search's settings only.
  - **In the full search LowCID lost PSMs on every deposit searched both ways:** 41,562 to 37,052 (-11%, 19 of 22 files
    lower), 759,981 to 637,306 (-16%, all 44 files lower) and 121,034 to 119,928 (-1%). One file had 3,300 PSMs as HCD
    under the probe's settings, 15,939 in the `lowres@2` full search, and 13,043 as LowCID in the `lowres@4` one.
  - **`lowres@5` is `lowres@3` with ion-trap HCD taken as LowCID in the probe search only.** A deposit of rapid ion-trap
    HCD scans can identify nothing as HCD under the probe's settings and park as identifying nothing; as LowCID it
    passes. Its full search is `lowres@3`'s: HCD at the low-resolution tolerance, and a file mixing ion-trap CID and
    ion-trap HCD is refused again.
  - **On that deposit the full search does as well as HCD:** three of its files under the full search's settings gave
    8,627 PSMs as HCD and 8,420 as LowCID. One of them had 107 PSMs as HCD under the probe's settings and 4,862 under
    the full search's.
  - Profile key `ion_trap_hcd_probe_lowcid` (needs `ion_trap_hcd` and `probe_search`; not with `ion_trap_hcd_lowcid`).
    `lowres@4` is unchanged, since a profile version never changes; its notes here and in the docs are corrected.
- **Fixed: catch-up re-searches of deposits the queue still lists never started.** When it walked the queue, the
  batch marked every searched deposit as taken, and the catch-up then skipped all of them. Only deposits no longer in
  the queue were caught up. On 2026-10-22 the queue ran out with 81 re-searches due under profiles the question no
  longer names. Present since 0.4.1.
- **The probing machine works further down the queue (the user: "keep the worker stocked with probe sets that are five
  or 10 spots down the line").** Before, it was assigned the very next deposits, the same ones the delivering machine
  reached first. When it went quiet, the delivering machine took them back and probed them, and on 2026-10-20 one
  deposit was probed on both machines.
  - **The delivering machine keeps its next `gap` deposits to probe (default 5) for itself.** The prober's window is
    filled from the ones after them, at every look, while its heartbeat is fresh. The order is the queue's, then the
    catch-up re-searches due.
  - **A deposit the prober passed goes ahead of the queue** on the delivering machine (the user: "when it finishes a
    probe, then move that repo up the queue on the local box"). It needs no probe there, so it is fetched next, after
    any deposit already downloaded.
  - **The delivering machine no longer waits for room in the prober's window:** it probes its own deposits. It passes
    over a deposit assigned to the prober, and waits only when the prober's deposits are all that is left.
- **A take-back rewrites `accessions\assigned.tsv` at once.** Before, the file was rewritten only at the next look, so
  a prober coming back could probe a deposit the delivering machine already had.
- **A deposit whose probe failed on the prober is probed on the delivering machine,** not assigned again. PXD006815's
  probe failed there for want of memory and was assigned straight back.
- **A deposit with raw files on the delivering machine is probed there,** even when only some of them have arrived (a
  download cut by STOP, for example). Before, only a deposit with all its files counted.

## 0.4.28 (2026-10-20)

No MetaMorpheus change. **Machine file:** no change. **Safe mid-batch?** Yes: swap the pin as usual, then publish the
build to the probing machine (a build-only release). A question takes the new profile by naming it.

- **New profile `label-free-dda-lowres@4`:** `lowres@3`, with MS2 fragmented by HCD and read in the ion trap searched as
  MetaMorpheus's LowCID.
  - **Why:** `lowres@2` and `@3` searched it as HCD at the low-res tolerance. For every type but LowCID, MetaMorpheus
    deconvolutes each MS2 spectrum into fragment masses first, and a low-resolution spectrum defeats that. On one file
    each, with the same settings and only the type changed: 107 PSMs at 1% as HCD and 2,442 as LowCID (a deposit
    `lowres@3` had parked as identifying nothing); 3,300 and 9,173 on a deposit identified at 39%.
  - A file that mixes ion-trap CID and ion-trap HCD is now one type, LowCID, and is searched instead of refused.
  - Profile key `ion_trap_hcd_lowcid` (needs `ion_trap_hcd`). Earlier profiles are unchanged.
- **PXReprise's own proteases:** `profiles/lists/PXReprise_custom_proteases_v1.tsv`, in mzLib's columns, merged into
  mzLib's protease list when the profiles load. Before a search or probe that uses one, it is added to
  `proteases_custom.tsv` in MetaMorpheus's settings folder, and the search's provenance records the file.
  - **The first is `trypsin+chymotrypsin`:** cuts after K and R, and after F, W, Y and L except before P. It is for
    the chymotrypsin fraction of a MED-FASP digest: on one such run, 651 PSMs as chymotrypsin and 7,028 with it.
  - **A question names it** in its SDRF as `NT=trypsin+chymotrypsin`, or by naming trypsin and chymotrypsin for one
    file. Before, such a file waited as `waiting_multi_protease`.

## 0.4.27 (2026-10-19)

No MetaMorpheus change. **Machine file:** no change. **Safe mid-batch?** Yes: swap the pin as usual, then publish the
build to the probing machine (`pxreprise worker release`; a build-only release, which its supervisor takes by itself).
No profile change.

- **The probing machine now gets every probe, not only fresh deposits.** A re-search under a newer profile, a retry and
  a deferred deposit's second look go to it too, while its heartbeat is fresh.
  - **Why:** 0.4.26 assigned only deposits that had never been probed. On 2026-10-19 the ageing project's queue held one
    such deposit of about 295, so the prober sat idle while this machine probed re-searches itself.
  - A deposit whose raw files are all on this machine already (downloaded ahead) is still probed here.
  - **When the prober's window is full,** this machine waits while it has a search running, and probes the next
    deposit itself when nothing is searching. batch.log says `probed here: the probe worker has its N deposit(s) and
    nothing is searching here`.
  - An assignment is keyed on its `assigned_utc`, so a deposit handed off before is probed again when it is assigned
    again. Its attempt number goes on from the last one.
- **A search keeps a copy of the SDRF its design came from:** `04_search/design/<name>.sdrf.tsv`.
  - The provenance's `experimental_design.sdrf` now names that copy.
  - `sdrf_origin` names the file it was copied from: the question's curated SDRF, the deposit's own, or PXReprise's
    default.
  - **Why:** a question's SDRF can be edited after its search. Seven of the ageing project's were, so the bytes those
    searches used survived only in that project's git history (dataRepo's request).
  - `sdrf_sha256` is unchanged, and the copy matches it.

## 0.4.26 (2026-10-19)

No MetaMorpheus change. **Machine file:** no change, unless you add the new `[workers]` or `[worker]` table. **Safe
mid-batch?** Yes: swap the pin as usual. Without either table the batch runs exactly as in 0.4.25. No profile change.

- **A second machine can run the probes.**
  - **How it works:** the machine with `[worker]` probes the deposits the delivering machine (`[workers]`) assigns it,
    and hands each one back through a shared folder.
  - **Every full search, ingest and publish stays on the delivering machine,** so every result still comes from one
    machine, one software set and one spectral library.
  - **A probe is three raw files,** so a machine with little memory can do it.
- **The delivering machine checks every probe before using it:**
  - every file against the package's `READY.json` (size and SHA-256);
  - the PXReprise version that probed it, the profile it passed under, and the database set;
  - then it runs its own duplicate screen, which the prober cannot run.

  A damaged package, or one probed under another version, another copy of the question or another database set, is
  assigned again. After three refused packages, that deposit is probed on the delivering machine.
- **Both machines probe by the same question.** At each start the delivering machine's batch publishes the question it
  loaded (with its decisions file and designs folder) to the share. The prober runs that copy, names its own run root
  and state directory in `[worker]`, and stops between deposits when the copy changes.
- **The delivering machine never waits forever.** It probes for itself when the prober has had no heartbeat for
  `quiet_hours`, when the heartbeat says the prober stopped, or when one deposit has waited `assignment_hours`.
- **Version changes are acted on at once:**
  - `pxreprise worker release` publishes a build to the prober and raises the generation in `control\current.toml`.
  - The prober checks its own version and its databases against the release before it starts.
  - It stops between deposits as soon as the generation changes.
  - The delivering machine logs a warning at start when the release is not its own version.
- **The prober keeps no probe files.** It deletes them as soon as it has handed them off. It deletes a deposit's whole
  folder once the delivering machine has taken it, or has taken the deposit back.
- **New statuses:**
  - on the delivering machine: `assigned_to_worker`, `probed_by_worker` and `worker_fallback`;
  - on the prober: `handed_off`.
- **New command `pxreprise worker sums|check|release`** ([Commands](docs/commands.md)).
- **A profile may name a MetaMorpheus build by commit, not only by release:** `metamorpheus = "master@3a6a76632"`.
  - A release is checked by its banner, as before. A commit build (MetaMorpheus's CI zip for every push to master)
    prints "Not a release version." there, so it is checked by the commit its `--help` names instead.
  - The pin's name keys the machine file's `[metamorpheus]` table, the settings folder and the spectral library
    registry.
  - Provenance records no release for a commit build.
  - The probe checks the build too.
  - No shipped profile changes: every one names a release.
- **The manifest note names each extra database with its sha256 prefix,** for example
  `aging_isoforms_mouse.xml (sha 01e972ef51ed)`, taken from the search's own recorded inputs. A question's overlay can
  keep its name while its content changes, and the prefix tells the versions apart (the ageing project's request).
  Notes are not part of a bundle, so no bundle id moves.

## 0.4.25 (2026-10-19)

No MetaMorpheus change. **Machine file:** no change. **Safe mid-batch?** Yes: swap the pin as usual. No profile change.

- **An SDRF label that names no label no longer decides a deposit's label.**
  - **The bug:** two community-annotated SDRFs said `NT=isotope labeling;AC=PRIDE:0000310` on every row, a term that
    names no label, while PRIDE's own record said label-free (MS1 intensity, spectrum counting). 0.4.24 took the cell
    as the label and parked both deposits under a status spelled from the cell's text, with no row in
    `decisions_needed.tsv`.
  - **The fix:** a label cell naming no label we know yields to a curated SDRF, then PRIDE's quantification methods (a
    label, or label-free), PRIDE's identified PTMs and the text. With none of them, the deposit waits as
    `waiting_unknown_label`, and `decisions_needed.tsv` asks a person what the label is.
  - A label the SDRF does name (TMT, SILAC, dimethyl, ...) decides as before.
- **To give such a deposit its look:** `pxreprise batch retry <question.toml> <PXD> --reason "..."`; a `waiting_`
  status is otherwise settled.

## 0.4.24 (2026-10-18)

No MetaMorpheus change. **Machine file:** no change. **Safe mid-batch?** Yes: swap the pin as usual. No profile change.

- **A re-search now keeps what the manifest entry's owner wrote, whatever the manifest's line ends.**
  - **The bug:** with a manifest saved with Windows line ends (CRLF), 0.4.23 and earlier read no `status`, `flags`
    or `enrichment` from the old entry. A re-search then dropped the owner's flags. The ageing project's manifest is
    CRLF, and one re-search lost its `enriched` flag. The notes and the owner's own keys were kept, as before.
  - **The fix:** every reader of a manifest now parses it with LF line ends, and a write keeps the file's own line
    ends.
- **A re-search keeps the entry's `enrichment`.** It used to take the screen's reading of the deposit's text, which a
  re-search does not change, over a value the owner had curated: isolated mitochondria (`other`) became `none`. When
  the two differ, the entry keeps its value and its notes say what the screen reads (`ENRICHMENT KEPT`), so the owner
  can change it.

## 0.4.23 (2026-10-17)

No MetaMorpheus change. **Machine file:** no change. **Safe mid-batch?** Yes: swap the pin as usual. One new profile,
`label-free-dda@8`; nothing changes for a question until it names it. Its databases must be in your `database_dir`.

- **New profile `label-free-dda@8`: `@7` on the ageing project's fourth database release, agingPTM-v4.**
  - **What it is:** the same UniProt 2026_03 canonical proteomes as before, with the biological PTM sites rebuilt
    from the ageing catalog of 2026-10-17 (163 datasets). agingPTM-v3 carried the sites of the catalog of 2026-10-06
    (97 datasets).
  - **The rule is unchanged:**
    - each site is a target, at q <= 0.01 and ambiguity level 1, with at least 5 PSMs summed over the organism's
      datasets;
    - only the 21 biological modifications are taken, never deamidation or citrullination;
    - a site UniProt already annotates with the same chemistry is not added.
  - **Sites:** human 10,492 (was 6,602), mouse 15,868 (was 6,309), rat 2,667 (was 1,442).
  - **The isoform files are rebuilt with them.** The compartment isoforms now carry sites too.
  - **Measured on one run each (MetaMorpheus 1.1.12's Search task):**
    - a high-resolution mouse run found 31,536 PSMs (31,459 before), and 901 carried a biological modification
      (785 before);
    - an ion-trap run lost 4% of its PSMs to the larger search space, so the ion-trap profile stays on agingPTM-v3.
- **A site is never counted from a deposit that enriches its modification**, as before. The list of such deposits is
  now built from the batch's own record: the manifest's enrichment, the probe's measured enrichment, and a
  polyubiquitin capture named in the deposit's text. The database build adds the deposits whose runs measure phospho
  or GG enriched. 41 exclusions were used.
- Each search's `provenance.json` names its databases and their sha256, as before.

## 0.4.22 (2026-10-17)

No MetaMorpheus change. **Machine file:** no change. **Safe mid-batch?** Yes: swap the pin as usual. One new profile,
`label-free-dda-lowres@3`; nothing changes for a question until it names it.

- **New profile `label-free-dda-lowres@3`: an ion-trap search's mass windows now fit the instrument's offset.**
  - **The problem:** the `lowres` profiles run no calibration, yet `lowres@2` kept MetaMorpheus's ±5 ppm precursor
    window and FlashLFQ's 5 ppm. Both assume calibrated masses.
  - **What it cost:** on a deposit whose precursors were 8.7 ppm off, `lowres@2` identified 0.37% of the spectra. In one
    of its runs it found 292 PSMs at 1% FDR; within ±14 ppm the same run gives 19,120 PSMs, 10,212 peptides and 2,312
    protein groups, and FlashLFQ quantifies 10,935 peptides instead of 123. Seven more of the 23 `lowres@2` deposits
    in the aging batch lost identifications the same way, four of them many.
  - **Why not one wide window:** a fixed ±20 ppm costs a deposit with no offset. One run with a 0.0 ppm offset lost 21%
    of its PSMs and 17% of its peptides.
  - **What `lowres@3` does instead:** it runs the probe search, which takes precursors within ±20 ppm and measures
    each probe run's median offset. The search then sets the precursor window and FlashLFQ's to 5 ppm beyond the
    largest offset, rounded up, at most ±20 ppm. When no offset exceeds 2 ppm, MetaMorpheus's own windows are kept.
  - **What else changes:** the probe search's checks now apply to ion-trap deposits too: species, alkylation, no
    identifications, an unstated enrichment.
  - **What is recorded:** each search's `provenance.json` (`precursor_window`) records the offsets and the window,
    and `batch.log` names them after the probe.
- **A profile can set this with `[engine] precursor_window = "probe"`.** It needs `probe_search = true`, and a profile
  with a Calibration task cannot set it, because calibration sets its own windows.
- **To re-search a deposit already searched under `lowres@2`:** name `lowres@3` in the question ahead of `lowres@2`
  (a deposit goes to the first ion-trap profile in the question's order), then `batch research` it. If you remove
  `lowres@2` from the question instead, the catch-up re-searches all of them.

## 0.4.21 (2026-10-17)

No MetaMorpheus change. **Machine file:** no change needed; two optional settings are new. **Safe mid-batch?** Yes:
swap the pin as usual. No profile version changes. A deposit is searched again only by the catch-up below, which your
machine file already turns on or off with `catch_up_every`.

- **Your machine file can set how big a deposit is searched whole.** A new `[deposit_limits]` table takes the
  profiles' four size gates: `max_files`, `max_file_mb`, `max_est_ms2` and `defer_if_median_file_mb`. Each key you set
  replaces the profile's value, and a question's `[exceptions]` still wins for its own deposit. These gates choose
  which deposits are searched, never how, so changing one needs no new profile version. Like `search_timeout_h`, they
  describe what the machine and its network can take. See `machines/example.toml`.
- **A running batch takes up changed limits without stopping.** The driver reads `[deposit_limits]` and
  `probe_search_minutes` from its machine file again, at most every 30 seconds, and `batch.log` says `limits changed`.
  A file that no longer loads leaves the limits as they were, and the log says that too. Every other setting is still
  read once, at start.
- **A deferred deposit gets one more look when the limits change.** A deposit deferred by a size gate is looked at
  again, once, when the machine's limits change and now fit what its deferral measured: the median file, the estimated
  MS2 scans or the file count. If it still does not fit, it settles again. A raised gate takes up exactly the deposits
  it now covers, with no `batch retry`.
- **`probe_search_minutes` in the machine file** replaces the profile's limit for the short probe search, which takes
  longer on larger files.
- **The catch-up re-searches go on when the queue runs out.** Before, a deposit searched under a profile the question
  no longer names was re-searched only at every `catch_up_every`-th start. When no new deposit was left, the driver
  exited with re-searches still due: 91 of them on 2026-10-17. Now every start is a catch-up re-search until none is due.
- Each search's `provenance.json` records the machine's `deposit_limits` when it sets any, and `batch.log` names them
  at start.
- **The probe search takes precursors within ±20 ppm, not MetaMorpheus's default ±5 ppm.** The probe runs no
  calibration. On an instrument whose precursor masses were off by +7.6 ppm, it found 12 to 31 PSMs a run and parked the
  deposit as `waiting_no_identifications`, while the calibrated search of the same files had found 24,449. The probe only
  decides whether and how a deposit is searched; the search itself is unchanged. A deposit the probe parked that way can be
  taken up again with `batch retry`.

## 0.4.20 (2026-10-16)

No MetaMorpheus change. **Machine file:** no change. **Safe mid-batch?** Yes: swap the pin as usual. No profile version
changes and nothing is searched again. If a search under 0.4.19 or earlier added a spectrum like the ones below to a
spectral library, run `pxreprise library repair <organism>` with no batch running before the next batch starts.

- **A spectral library no longer takes in spectra that mzLib cannot read back.** mzLib's library reader takes any
  spectrum whose name holds a count in parentheses for a crosslink. Unimod names an isotope label that way:
  `NEM:2H(5)`, `Label:13C(6)`, `Dimethyl:2H(4)`. MetaMorpheus wrote such spectra into the libraries it updated, but
  reading that library back then fails. The next search that used the mouse library failed after almost 2 hours with
  "Bad spectral library formatting or indexing", and the batch switched the library off for the rest of its run.
  Those spectra are now left out of the version the batch registers, and the registry records how many
  (`dropped_unreadable`). MetaMorpheus's own file stays whole in the search's folder.
- **`pxreprise library list` and `pxreprise library repair <organism>`.** `repair` writes a new current version
  without such spectra (mode `repair`), keeps every earlier version, and changes nothing when there are none. `list`
  shows each organism's current version. See the Commands page.

## 0.4.19 (2026-10-15)

No MetaMorpheus change. **Machine file:** no change. **Safe mid-batch?** Yes: swap the pin as usual. No profile version
changes and nothing is searched again. Add a `species` exception to a question only once its batch runs 0.4.19: 0.4.18
refuses the key, and a batch that cannot read its question does not start.

- **A deposit digested with pepsin or proteinase K waits instead of being searched for nothing.** The chemistry reader
  maps both to MetaMorpheus's `non-specific` protease. A Classic search with that protease makes no peptide as long as
  the profile's minimum, so the probe search of a pepsin deposit found nothing in 25 seconds, and the deposit was
  parked `waiting_no_identifications`, as if a person had to work out what it was. It now waits
  `waiting_nonspecific_cleavage` before any download, as an immunopeptidome does, until a profile searches
  non-specific cleavage. A deposit parked the old way is moved by `batch retry`.
- **A deposit whose PRIDE record names an organism outside the question waits for a person.** A record named mouse
  and the killifish *Nothobranchius furzeri*; the queue took mouse, and 34 killifish runs were searched as mouse beside
  20 mouse runs. Before any download, the record's organisms are now compared with the question's `organisms`. One
  outside the list parks the deposit `waiting_other_organism`, listed in `decisions_needed.tsv`. An `[exceptions]`
  entry that selects the runs (`include_files` / `exclude_files`) or names the `species` is the answer, and the deposit
  then gets one more look by itself. A question with no `organisms` list is not checked. Deposits already searched are
  checked when they are searched again.
- **`[exceptions] species`: the organism a deposit is searched as.** A deposit filed under the wrong organism in PRIDE
  (rat filed as mouse) is searched as the organism the question names: a database key of its profiles, such as
  `"rat"`. The database, the species the probe expects, the spectral library and the delivered taxon all follow it,
  and the experiment record says where it came from. `validate` and `batch run` refuse a key that no profile of the
  question has a database for.
- **The question file's `[exceptions]` table is now documented** (Questions page).

## 0.4.18 (2026-10-15)

No MetaMorpheus change. **Machine file:** no change; `min_free_gb` now also governs every download. **Safe mid-batch?**
Yes: swap the pin as usual. No profile version changes and nothing is searched again. Searches delivered before 0.4.18
keep their per-file outputs; delete those by hand if you need the space.

- **Downloads stop at the disk floor.** The floor (`min_free_gb`) was checked only before a deposit started. A 98-file
  deposit (95 GB) began downloading with 125 GB free while another deposit's search and a publish were writing to the
  same disk, and the disk filled: the search failed while writing its results and the publish failed while building the
  catalog. A fetch now checks first that all its files fit above the floor, and checks again as each file starts. A
  deposit that does not fit is left `fetch_paused_disk` with the files it already has. The driver starts no further
  deposit and stops once the searches under way finish. The next driver checks the files already on disk against
  PRIDE's checksums, so they are not downloaded again.
- **After delivery, search outputs that nothing reads are deleted.** MetaMorpheus writes every result table a second
  time per raw file ("Individual File Results": PSMs, peptides, protein groups, quantified peaks, mzIdentML), about 7 GB
  per deposit. The engine also kept the Percolator input table and its own copy of the spectral library it had just
  registered. Once a deposit's ingest succeeds, these are deleted and each path is recorded in `09b_prune`. The library
  copy is deleted only when its bytes match the version in the library registry. The combined tables, `results.txt`,
  the protein groups, logs and provenance are kept: they are what ingest, the QC payload and store corrections read.
  MetaMorpheus still writes the per-file outputs during the search: `results.txt` has its per-file counts only when it
  does, and the QC payload reads them.
- **A failed search that never reached `state.json` is recorded, and `batch retry` takes a failed search.** When the
  disk filled, a search failed and the same full disk refused the driver's record of it. The deposit read `searching`
  next to a failed search on disk, and no later pass would take it up. A new driver now records such a deposit as
  `search_failed`. `batch retry` on a deposit whose search failed moves `04_search` aside (`04_search.failed-<time>`, never
  deleted) and requeues it. Its raw files stay, and they are checked rather than downloaded again. A successful search is
  still refused: use `batch research` for that.

## 0.4.17 (2026-10-14)

No MetaMorpheus change. **Machine file:** no change. **Safe mid-batch?** Yes: swap the pin as usual. A deposit already
delivered keeps the enrichment it was screened with; correct one in the manifest by hand. A deposit parked
`probe_search_failed` by a leftover design is taken up again by the next driver on its own.

- **A probe search no longer reads a design left beside the spectra.** Every full search writes
  `ExperimentalDesign.tsv` beside the spectra, naming all of its files, and MetaMorpheus reads a design there on every
  run, whether it quantifies or not. When a reboot cut off a 61-file search, the deposit's re-probe of 3 files read that
  design and MetaMorpheus stopped (`Condition "all" biorep 2 is missing!`). A retry or re-search of a searched deposit
  could meet the same leftover. The probe now removes a leftover design before it runs; the full search writes its own afresh,
  as before. An interrupted search's design is moved aside with its output. A `TmtDesign.txt` there stops the probe or
  a search with a design: PXReprise writes none, so one was put there by hand.
- **"Lectin" inside another word no longer makes a deposit glyco-enriched.** A FLAG/HA immunoprecipitation was screened
  as glyco because its protocol said "collecting the FLAG peptide eluate", and glyco is checked before
  immunoprecipitation. "Selecting" and "reflecting" did the same. Lectin now counts only as a word ("lectin affinity
  enrichment", "lectins").
- **An enriched deposit's log line and manifest note quote the words that made it enriched.** They quoted the text
  behind the acquisition and labelling calls instead, which is empty for nearly every enriched deposit, so the note read
  "the deposit's own text says '......'". The screen now keeps the enrichment's own words (`enrichment_evidence` in the
  batch state, and the `enrichment` fact of the experiment record).

## 0.4.16 (2026-10-13)

No MetaMorpheus change. **Machine file:** no change. **Safe mid-batch?** Yes: swap the pin as usual. A deposit settled
`excluded_duplicate` stays settled until someone runs `batch retry` on it. A deposit already searched as label-free is
not screened again; hold it back by hand if its label is found later.

- **A dimethyl label stated only in PRIDE's list of identified modifications is read.** A deposit whose description
  names no label and whose protocols are "Not available" listed "4x(2)H labeled dimethylated residue" among its
  modifications. It was searched as label-free and identified 0.2% of its spectra. Its profile ran no probe search
  that could have caught it. An isotope-labelled dimethyl in that list is now a label, and the deposit waits on a
  labelling capability. A plain "dimethylated residue" is the natural modification and is not a label.
- **A copy the question's manifest excludes is no longer an original for the deposit it copies.** One deposit had been
  searched, then deposited again under a second accession, and the copy was searched too before the duplicate screen
  existed. The manifest excludes the copy (`status: exclude`, `reason: duplicate_of: <original>`). A later re-search of
  the original was refused as a duplicate of its own copy. The screen now leaves out such copies and logs that it did.

## 0.4.15 (2026-10-13)

No MetaMorpheus change. **Machine file:** no change. **Safe mid-batch?** Yes: swap the pin as usual. A question that
uses the new `alkylation` key cannot be read by an older version: add it just before the swap. A deposit parked
`waiting_species` or `waiting_alkylation_check` stays parked until someone runs `batch retry` on it.

- **A probe run's species is judged only from 500 species-specific PSMs (was 50).** In a gel band with little protein,
  human skin proteins from handling that the contaminant panel lacks can outnumber the sample's own: one mouse band
  had 55 human PSMs, mostly epidermal proteins, against 49 mouse, and parked its deposit while the other probe runs
  had thousands of mouse PSMs. A weaker run is now noted in the experiment record and not judged. Every run of the
  probe's calibration set has at least 983, so its calls are unchanged, the deposit whose runs really were another
  species included.
- **A question can state that a deposit's cysteines were never alkylated.** `alkylation = "none"` in the deposit's
  `[exceptions]` block searches it with no cysteine modification, whatever its text or PRIDE's list says. It is the
  only value the key takes; another alkylant is named in a curated SDRF. The chemistry record gives the source as
  `question_exception`, and when such a search is flagged `cysteine_poor`, the manifest note says the low share is
  expected: only free cysteines can be identified.

## 0.4.14 (2026-10-13)

No MetaMorpheus change. **Machine file:** no change. **Safe mid-batch?** Yes: swap the pin as usual. A deposit already
searched is not looked at again, except by a catch-up re-search (D39), which screens it anew.

- **Dimethyl labelling is recognised in more of its wordings.** The screen matched only "dimethyl label", and the
  chemistry reader two wordings more. A deposit saying "labeled using dimethyl isotope labeling" passed as label-free,
  and its probe found no peptides at all, since every peptide carries the label. "Dimethyl isotope", "dimethylation"
  and "isotope dimethyl" wordings now count, and such a deposit waits on a labelling capability, as SILAC does.
- **A probe search that identifies nothing parks the deposit.** Before, a probe run with no PSMs was not judged, and
  the deposit went on to its whole download and search on no evidence. Now, when no probe run reaches 50 PSMs at 1% FDR,
  the deposit waits (`waiting_no_identifications`), and the decision is listed in `decisions_needed.tsv`.

## 0.4.13 (2026-10-13)

No MetaMorpheus change. **Machine file:** no change. **Safe mid-batch?** Yes: swap the pin as usual (STOP, let it drain,
start the new pin). A deposit that 0.4.12 parked `waiting_species` stays parked until someone runs `batch retry` on it.

- **Contaminants no longer decide a run's species.** The probe search counts each run's PSMs specific to one species. A
  protein that is both in the contaminant panel and in a species database, such as a human skin keratin, is kept as that
  species' protein. So keratins from handling counted as human. In gel bands of a mouse deposit with little protein,
  they outnumbered the mouse PSMs, and the deposit waited as another species. A PSM matching any panel protein now
  counts for no species. The experiment record gives each run's count of them (`contaminant_panel_psms`). On that
  deposit's own probe search, every run is mouse once they are left out.

## 0.4.12 (2026-10-13)

No MetaMorpheus change. **Machine file:** no change. **Safe mid-batch?** Yes: swap the pin as usual (STOP, let it drain,
start the new pin). A deposit whose probe search timed out under 0.4.11 is taken up again by the new driver by itself.

- **The probe reads its own files only.** The probe's QC and its search (`label-free-dda@7`) took every raw file in the
  deposit's download folder, which holds only the probe files, except when 0.4.10 had downloaded the whole deposit
  ahead under STOP. Then the probe checked and searched the whole deposit and hit its 60-minute limit. That happened
  to the first such deposit, 20 files and about 1.2 million MS2. They now read the three files the probe chose, and
  the log says how many more are on disk.
- **A deposit already downloaded is searched first,** as 0.4.10 said it would be. The driver took the queue in order,
  so after a pin swap it downloaded the next deposit (about 2 hours for 57 files of 2.2 GB) while three downloaded
  deposits waited and both search slots stood idle. A deposit whose selected files are all on disk now goes ahead of
  the queue order, another species before one already searching.

## 0.4.11 (2026-10-12)

No MetaMorpheus change. **Machine file:** no change. **Safe mid-batch?** Yes: swap the pin as usual (STOP, let it drain,
start the new pin). To use the probe search, the question names `label-free-dda@7` in place of `@6`; deposits already
searched keep the profile that searched them.

- **New profile `label-free-dda@7`: `@6` with the probe search on.** The probe search was built in 0.4.0 but no
  shipped profile turned it on, so no deposit was ever checked by it. Before the whole deposit is downloaded, its probe
  files are now searched briefly (3-19 minutes each in our trial) against every species database the profile has.
  A run of another species, a run of mixed species, and a whole proteome expected to be carbamidomethylated with under
  2% cysteine-containing peptides each wait for a person (`waiting_species`, `waiting_mixed_species`,
  `waiting_alkylation_check`) instead of being searched. A measured enrichment the text did not state is recorded and
  flagged. Two deposits searched under `@6` had 0.5% and 1.2% cysteine peptides (alkylated lysates run 11-28%); their
  manifest entries carry the after-search `cysteine_poor` flag, but nothing stopped them.
- **Iodoethanol is a known alkylant.** A deposit whose protocol, SDRF or PRIDE record names iodoethanol (S-hydroxyethyl
  cysteine, UniMod 278 `Ethanolyl`) is searched with it in place of carbamidomethyl. This applies under every profile
  that reads each deposit's chemistry (`@3` onward), from this version on. One deposit searched with
  carbamidomethyl had 0.5% cysteine peptides for this reason.

## 0.4.10 (2026-10-12)

No MetaMorpheus change. **Machine file:** no change. **Safe mid-batch?** Yes: swap the pin as usual (STOP, let it drain,
start the new pin). The new drain applies from the first STOP the new version itself receives.

- **STOP no longer stops the downloads.** A STOP lets the searches under way finish, as before, but the driver now goes
  on downloading the next deposits in the queue meanwhile (screen, probe and whole fetch, as usual) and leaves them
  `fetched`. The next driver checks those files against PRIDE's checksums instead of downloading them again, and
  searches them first. When the last search ends, the download in flight is cut (the next driver takes that deposit up
  again) and the driver exits, so a drain lasts no longer than before. Before, a pin swap left the downloads idle for
  the whole drain: about 6 h on 2026-10-12.
- **A deposit that finishes downloading after STOP is no longer searched by the stopping driver.** It is left `fetched`
  for the next one. On 2026-10-12 a deposit finished downloading 85 minutes after STOP, and its 6 h search held the pin
  swap until it ended.
- **Correction to 0.4.9: the Globus host damages copies too.** In pride's later rounds it returned 2 damaged copies of
  15, against 6 of 10 from `ftp.pride.ebi.ac.uk`. It stays the HTTPS host (damaged less often, and about twice as fast),
  but it is not a fix: checking every file is the defence. Damage grew with how long a copy took (every copy slower than
  about 0.2 MB/s was damaged), so on a slow line a lower `parallel_downloads` may help.

## 0.4.9 (2026-10-12)

No MetaMorpheus change. **Machine file:** two optional keys, `aspera_attempts` and `pride_https` (below); without them
you get the new download routes. **Safe mid-batch?** Yes: swap the pin as usual (STOP, let it drain, start the new pin).
Deposits already delivered are not re-screened.

- **Raw files over HTTPS now come from EMBL-EBI's Globus host, and a damaged Aspera copy switches to it at once.**
  EBI's helpdesk answered our report of damaged downloads with "try Globus". In a side-by-side trial on 2026-10-12, the
  same five files came back damaged 2 of 5 times from `ftp.pride.ebi.ac.uk` and 0 of 5 from the Globus host (0 of 15
  over all its runs), while Aspera had damaged 24% of transfers since 2026-10-08.
  - HTTPS downloads use `https://g-a8b222.dd271.03c0.data.globus.org/pride/data/archive/...`, the same paths as PRIDE's
    FTP site: anonymous, with no Globus software or login. mzLib needs no change.
  - Aspera stays first (about twice as fast per file when clean), but the first damaged Aspera copy sends that file's
    remaining attempts to HTTPS; before, three Aspera attempts came first whatever happened.
  - A Globus attempt that fails to deliver is followed by one from `ftp.pride.ebi.ac.uk`, then Globus again.
  - Every transfer is logged with its route, size and time (`... arrived over Globus HTTPS (attempt 2): 1315 MB in 840
    s`), so the routes can be compared from batch.log.
  - The Globus host cannot resume a dropped download; it restarts from byte 0. Every file is still checked.
  - `aspera_attempts` (default 3) sets how many attempts go to Aspera; 0 sends every attempt to HTTPS. `pride_https`
    is `"globus"` (default) or `"ftp"`, the old host.
- **Acetyl-lysine and succinyl-lysine captures are recognised as enrichments.** Two deposits holding anti-acetyl-lysine
  captures beside their whole-proteome runs were stored as unenriched (PXD038328, PXD061654), because the screen had no
  acetyl or succinyl terms although dataRepo's vocabulary has both.
  - **Text:** phrases that name the capture ("acetyl-lysine enrichment", "enriched for acetylated peptides",
    "anti-acetyllysine", "acetylome") now give `acetyl`, and their succinyl forms `succinyl`. "Acetyl (Protein N-term)"
    as a variable modification, or a GO enrichment of acetylated proteins, does not.
  - **File names:** `acetylom(e)`, `succinylom(e)`, `phosphoproteom(e)` and `proteom` now count, so a deposit of
    `_acetylom_` and `_proteom_` runs is flagged `possibly_mixed_enrichment`.
  - **Probe search:** acetyl-K is a variable modification of the probe, counted as MetaMorpheus's `Acetylation on K` or
    a UniProt `N6-acetyllysine` site. A probe run at 5% or more is a measured enrichment (whole proteomes run 0.1-0.5%,
    these captures 18-51%).
  - **Manifest:** a measured enrichment the text did not state used to stop at state.json. The entry now says so in a
    note and flags `possibly_mixed_enrichment`, so the enrichment is curated before pooling.

## 0.4.8 (2026-10-12)

No MetaMorpheus change. **Machine file:** nothing. **Safe mid-batch?** Yes: state.json, the manifest and the machine
file need no change. Swap the pin as usual (STOP, let it drain, start the new pin). A deposit that stopped as
`fetch_failed` on leftover files needs `batch retry` once.

- **A file left out of the search no longer makes qc reject the QC report.** The payload marked such a file
  `"excluded": true`; qc's schema wants the reason, a non-empty string (qc QC-Q20). Each excluded file now carries the
  QC report's own reason (`"qc: too_few_ms2"`), or else the search's `excluded_files.reason`. PXD014274 (2026-10-12),
  the first deposit with excluded files since the payload began marking them, was delivered with its QC report
  rejected and unrendered; its data were unaffected.
- **A deposit fetched again under a new file selection no longer fails on the files the old one left.** QC and the
  search read every raw file in `02_fetch/spectra`. PXD057407 had five phospho runs from an earlier attempt beside the
  ten global runs its question now selects, so the fetch counted "15 of 10" and stopped as `fetch_failed`; had the
  count matched, the extra runs would have been searched too.
  - A whole-deposit fetch now moves every raw file its selection does not name, with its `.partial` files, into
    `02_fetch/not_selected/`, and says so in batch.log and state.json (`set_aside`).
  - Cleanup deletes those files after the search, and now also any stale `.raw.partial` left beside the raw files.

## 0.4.7 (2026-10-11)

No MetaMorpheus change (1.1.12 and 1.1.11, as in 0.4.6). **Machine file:** nothing. **Safe mid-batch?** No: stop the
batch, let it drain, update, then start it again. **Question file:** two optional `[publish]` keys, below; a question
without them gets the new defaults.

- **Publishing is scheduled, no longer run after each ingest.** A large catalog takes long to build: on 2026-10-11 the
  ageing project's took about an hour, and the fixed 1-hour limit killed four publishes in a row, so nothing new was
  served for six hours.
  - The question's `[publish]` command now runs at most every `every_h` hours (default 6), only when something was
    delivered since the last successful publish. The first one after a start runs at once, and a driver that runs out of
    queue publishes what waits before it exits. `every_h = 0` restores a publish after each ingest.
  - `timeout_h` (default 4) is how long a publish may run before it is killed; it was a fixed hour.
  - One publish serves every deposit delivered since the last success. Each one's `publish_rc` is written when it is
    served; after a failure they all wait for the next publish. state.json's new `publish` record keeps the last start,
    end, exit code and log.
  - A driver stopped by STOP lets a publish under way finish, starts no new one, and says how many deposits wait for the
    next driver.
- **A killed process keeps what it wrote.** A publish or ingest killed at its limit used to leave only "TIMEOUT after
  N s"; its output up to the kill is now in its log (G38's file) too.

## 0.4.6 (2026-10-11)

**Upgrading from 0.3.11, the last public release.** 0.4.0 to 0.4.5 were not released on their own; this release carries
all of them, and their sections below say what each added. Taken together:
- **MetaMorpheus 1.1.12** (mzLib 1.0.594) for `label-free-dda@4`, `@5`, `@6` and both `label-free-dda-lowres` profiles;
  1.1.11 stays for `@1` to `@3`. In the machine file:
  - add `"1.1.12" = "<path to 1.1.12's CMD.exe>"` under `[metamorpheus]`;
  - before the first ingest of a 1.1.12 search, give `metamorpheus_settings_root` a `1.1.12` folder (a copy of the
    install), or datarepo resolves no modification;
  - keep `fetch_stall_minutes` at 5 or more (0.4.0).
- **Machine file, optional keys:** `search_slots` and `catch_up_every` (0.4.1); `aspera_ascp` and `aspera_key`, together
  (0.4.4). Recommended: datarepo 1.3.2 (below).
- **Databases:** `@5`, `@6` and the `lowres` profiles name UniProt's canonical proteomes with the ageing project's sites
  (`*_all_genecentric_2026_03_agingPTM-v3.xml`) under `database_dir` (0.4.2).
- **Safe mid-batch?** No: stop the batch, let it drain, update, then start it again.

**From 0.4.5:** no MetaMorpheus change (1.1.12). **Machine file:** nothing required. Recommended: point `datarepo` at
datarepo 1.3.2, whose catalog build no longer crashes while something reads the catalog; no re-ingest, and the aging
box moves to it with this release. **Safe mid-batch?** No: stop the batch, let it drain, update, then start it again.
**New profiles:** `label-free-dda@6` and `label-free-dda-lowres@2`. Nothing changes for a question until it names them;
profiles already named keep searching exactly as before.

- **Profile `label-free-dda-lowres@2`: MS2 fragmented by HCD and read in the ion trap is searched** (a Fusion, Lumos or
  Eclipse "HCD-IT" method; PXD057407).
  - `@1` refuses such a file as "not a fragmentation MetaMorpheus can be told per file". `@2` searches it as HCD at the
    profile's low-resolution product tolerance (±0.5 Da), written into the file's own settings, as `@1` does for ion-trap
    CID.
  - A file that mixes ion-trap and Orbitrap MS2, or ion-trap CID and ion-trap HCD, is still refused: a file gets one
    fragmentation.
  - The new profile key behind it is `engine.ion_trap_hcd`, which needs `fragmentation = "per_file"`.
- **Profile `label-free-dda@6`: a thiol reagent with no UniMod entry can be searched with a modification the profile
  ships.** The first is NBF-Cl (4-chloro-7-nitrobenzofurazan; PXD058611).
  - **Before:** such a deposit waited as `waiting_unknown_alkylant`. Under `@6` it is searched with "NBF on C"
    (C6HN3O3, +163.00179 Da) as a VARIABLE modification and no fixed cysteine modification.
  - **Why variable:** a probe search found NBF on 76-86% of the identified cysteines, and the rest unmodified
    (`results/nbf-probe_2026-10-11`).
  - **Two new profile keys:**
    - `engine.custom_modifications` names a MetaMorpheus modification file shipped under `profiles/lists/`, here
      `PXReprise_custom_modifications_v1.txt`. It is read at load with mzLib's own reader, so a malformed entry stops
      the profile from loading.
    - `[thiol_reagents]` maps a reagent the chemistry reads to one of that file's modifications on C.
  - **Before a search or probe search that uses one, PXReprise copies the file into the MetaMorpheus settings folder
    the run reads** (`metamorpheus_settings_root`, `Mods`).
    - When that folder does not exist yet, MetaMorpheus is asked to create it first (`-g --mmsettings`). It is never
      created by hand.
    - A different file already there under the same name is refused, never replaced: a changed list ships under a new
      name.
  - **Everything else in `@6` is `@5`:** the same databases, tasks and settings. A deposit that names no such reagent is
    searched exactly as under `@5`.
  - **In provenance,** a custom modification has `"unimod": null` and its MetaMorpheus id (`PXReprise\tNBF on C`), and
    the installed file is recorded as an input.
- **Every ingest's and publish's whole output is kept.** It goes to `<state dir>/outputs/<accession>_<step>_<time>.log`.
  `batch.log` and `state.json` keep the 1,200-character tail, as before, plus the file's path (`ingest_log`,
  `publish_log`). The tail alone lost a .NET exception's type and message twice (PXR-R14).
- **A search whose label-free quantification MetaMorpheus skipped is still never delivered.** MetaMorpheus 1.1.12 can
  drop quantification with only a warning: in Calibrate, GPTMD, Search, when a file fails calibration and its name is
  inside another file's (A1 and A10; QuantProject 049, fix MetaMorpheus #2784, not merged).
  - PXReprise already fails such a search: its "Skipping quantification" warning, or a missing
    `AllQuantifiedPeptides.tsv`, makes the search unsuccessful (D48). A test now pins this exact case.
  - None of the 117 searches on the aging box was affected (checked 2026-10-11).
- **datarepo 1.3.2's exit code 70** (an unexpected error) is handled like any failed ingest: not delivered, ingested
  again at the next start. Its last-line message is now kept in full (G38).
- **Docs:** the profile table in Concepts lists every shipped profile (it stopped at `@3`), with the note that all but
  `@2` need the ageing project's databases. It also says which profiles take an experimental design, and how a profile
  models a thiol reagent.
- **Checked live before release (2026-10-11),** through the engine's own search code on scratch folders:
  - `@6` on PXD058611 run 199: the settings folder was seeded and the file installed; NBF variable in all three tasks;
    no "Unrecognized mod"; 12,989 target PSMs at 1%; NBF on 86% of cysteine PSMs.
  - `lowres@2` on PXD052631's `..._SL_F8_...raw` (389 MB, every MS2 ion-trap HCD): QC decided "HCD, low resolution"; the
    file's own settings were HCD at ±0.5 Da; no warnings; 1,431 target PSMs at 1% of 16,051 MS2. Matched fragment errors
    reached 0.499 Da (median 0.07), so the low-resolution tolerance was in force. (PXD057407's 4 GB files never arrived
    whole from EBI that day: 6 of 6 copies carried its error text.)

## 0.4.5 (not released on its own; in 0.4.6)

**Updating:** no MetaMorpheus change, no machine-file change. **Safe mid-batch?** No: stop the batch, let it drain,
update, then start it again.

- **Deposits searched under `label-free-dda-lowres@1` now ingest.** That profile runs MetaMorpheus's Search task alone,
  so its results are in `Task1SearchTask`. The manifest entry always named `Task3SearchTask`, so `datarepo ingest`
  refused every deposit searched under it (PXD059520, 2026-10-08). The entry now names the folder from the Search
  task's place in the profile's task list. Three-task profiles still give `Task3SearchTask`.
  - **An entry written before 0.4.5 is not rewritten:** the batch never edits an existing entry. Change its
    `search_results` to `04_search/mm/Task1SearchTask` by hand. The next start re-ingests it with no new search.

## 0.4.4 (not released on its own; in 0.4.6)

**Updating:** no MetaMorpheus change. **Machine file:** two optional keys, `aspera_ascp` and `aspera_key`, go together.
- `aspera_ascp`: the path of IBM Aspera's `ascp.exe`, version 4.4.4 or newer. IBM Aspera for Desktop installs one at
  `C:\Program Files\IBM Aspera\transferd\bin\ascp.exe`; Aspera Connect's 4.4.3 is too old.
- `aspera_key`: EBI's public key, published in EMBL-EBI KB0011565.

With neither, nothing changes. **Not for mid-batch.**

- **Raw files arrive over IBM Aspera first, HTTPS after.**
  - **Speed:** EBI serves PRIDE over Aspera at about five times the HTTPS rate measured on the aging box (4 sessions
    about 10 MB/s, HTTPS about 2 MB/s).
  - **Retries:** a file gets 3 Aspera attempts. Each is a fresh download into a private folder, never resumed, because a
    resume gave corrupted files. Sessions start 10 seconds apart. After 3 failures, HTTPS takes over.
  - **Checks:** every file is checked as in 0.4.3, whichever way it came.
- **PRIDE's MD5 is used where it has no SHA-1.** Newer deposits leave the file list's SHA-1 empty; their MD5s come from
  PRIDE's `files/checksum/{accession}`. A file is checked against whichever PRIDE gives, and always for EBI's error text.

## 0.4.3 (not released on its own; in 0.4.6)

**Updating:** no MetaMorpheus change, no machine-file change. **Safe mid-batch?** No: stop the batch, let it drain,
update, then start it again.

- **Every downloaded raw file is checked against PRIDE before it is searched.** On 2026-10-08, EBI's storage wrote its own
  error response (`<Error><Code>ConnectionClosedException…`, about 200 bytes) into the data of files it served, over HTTPS
  and over Aspera alike, and each file kept exactly PRIDE's size. 8 of about 25 PXD012307 transfers carried it. One of
  them was a file the batch had already fetched and would have searched.
  - The fetch now hashes each file (SHA-1) against PRIDE's own checksum, read from PRIDE's v3 file list, and scans it
    for that error text.
  - A file that fails is deleted and fetched again, as a dropped transfer is. Files already on disk from an earlier
    fetch are checked the same way.
  - The check also runs where PRIDE gives no checksum; the error text alone condemns a file then.
- **Deposits searched before 0.4.3 were checked by size only.** Their raw files were deleted after searching, so they
  cannot be checked now. The catch-up re-searches (D39) fetch them again, with this check.

## 0.4.2 (not released on its own; in 0.4.6)

**Updating:** no MetaMorpheus change (1.1.12). **Machine file:** nothing required. The aging box turns on
`catch_up_every = 4` (D39). **Databases:** profile `label-free-dda@5` names three new files under `database_dir`:
`UP000005640_all_genecentric_2026_03_agingPTM-v3.xml`, `UP000000589_...` and `UP000002494_...`. They are built by
`tools/ptm-db/BuildPtmDb.cs` from UniProt's canonical proteomes (see `data/ptm-db/agingPTM-v3/`).

**Not for mid-batch:** stop the batch, let it drain, update, then start it again.

- **A new profile, `label-free-dda@5`:** `@4` on UniProt's **canonical** reference proteomes (D38). That is one protein
  per gene, Swiss-Prot plus TrEMBL for genes Swiss-Prot lacks: human 20,652, mouse 21,860, rat 21,471 entries, against
  20,416, 17,277 and 8,228 reviewed. agingPTM-v3 carries v2's sites. The deposit caps rise to 120 raw files and 3,000,000
  estimated MS2 (were 60 and 1,500,000), because MetaMorpheus 1.1.12 and two search slots search much faster.
- **A new profile for MS2 read in the ion trap, `label-free-dda-lowres@1`.** It runs the Search task only: no
  calibration until low-res calibration is merged in MetaMorpheus, and no GPTMD (the user). It searches against the same
  canonical agingPTM-v3 XML, with fragmentation written per file (ion-trap CID as LowCID, product tolerance
  ±0.5000 Absolute), and keeps no spectral library. The screen never routes a deposit to it. A probe whose files fail
  only `low_res_ms2` under the question's earlier profile is re-checked under it, when the question names it. 34 aging
  deposits were skipped as `low_res_ms2` before this profile existed.
- **`BuildPtmDb.cs` reads either UniProt namespace.** It used to read only `http://uniprot.org/uniprot`, which UniProt's
  REST files use; UniProt's FTP files declare `https://` and were read as empty. It now refuses to write a database
  that matches fewer than half of the sites, instead of writing it with zero sites.

## 0.4.1 (superseded by 0.4.2 before it ran; in 0.4.6)

**Updating:** no MetaMorpheus change (1.1.12 as in 0.4.0). **Machine file:** two optional keys, both off by default:
- `search_slots` (default 1): how many searches run at once;
- `catch_up_every` (default 0 = off): every Nth search started is a re-search of a deposit searched under a profile
  the question no longer names (D39).

**Not for mid-batch:** stop the batch, let it drain, update, then start it again.

- **Searches run side by side** (`search_slots = 2` on the aging box; the user: "start a second search immediately
  following any complete download"). A deposit starts searching as soon as it is downloaded and a slot is free, and the
  next one is screened and fetched meanwhile. One slot keeps the old rhythm.
  - **Another species goes first:** while a search runs, the next deposit is the first queued one of another species,
    if any. Two searches of one species cannot both extend its spectral library: the second to finish is refused
    registration (no spectrum is lost; that run's library stays in its folder) and the search itself still succeeds.
  - **Shared steps stay one at a time:** delivery (manifest, ingest, publish) and spectral-library registration.
- **Catch-up re-searches** (D39, off until the canonical-proteome profile): every Nth start re-searches an old deposit.
  The earlier search is moved aside as `batch research` does. Order by gain: rat first, then deposits the question has
  a curated design for, then the oldest, preferring a species no running search has.
- **Every database GPTMD wrote is recorded** with its sha256 (G33). Before, only the first one found was recorded,
  which was the contaminant file, never the proteome the final search loaded.

## 0.4.0 (not released on its own; in 0.4.6)

**Updating:** **MetaMorpheus 1.1.12** (mzLib 1.0.594) for the new profile `label-free-dda@4`; 1.1.11 stays for the
older profiles. **Machine file changes:**
- add `"1.1.12" = "<path to 1.1.12's CMD.exe>"` under `[metamorpheus]`;
- before the first ingest of a 1.1.12 search, `metamorpheus_settings_root` must hold a `1.1.12` folder (a copy of the
  install), or datarepo resolves no modification and says so only in its findings;
- keep `fetch_stall_minutes` at 5 or more (below).

**Not for mid-batch:** stop the batch, let it drain, update, then start it again. Results already searched keep the
version that made them.

- **A new profile, `label-free-dda@4`:** `@3` (each deposit's own chemistry) on MetaMorpheus 1.1.12, with three more
  changes:
  - **an experimental design from SDRF** (`[quant] design = "sdrf"`). The question's curated SDRF comes first, then the
    deposit's own, through mzLib's `SdrfLabelFreeDesign`. With neither, PXReprise writes its own default SDRF
    (`pxreprise_sdrf/<PXD>.pxreprise_default.sdrf.tsv`: one condition, `all`, and each file its own biological
    replicate) and builds the design from that, so no search runs without one. MetaMorpheus quantifies with MBR from the
    design. A fractionated deposit needs a curated SDRF: under the default, each fraction counts as a sample;
  - **the search writes its own SDRF**, `experiment.sdrf.tsv`, stamped with the deposit's ProteomeXchange accession
    (`[engine] write_sdrf = true`; MetaMorpheus #2816, #2870);
  - **new PTM-annotated databases**, `*_agingPTM-v2.xml`;
  - **Run-level QC and contamination read protein-group columns through the design.** With a design, FlashLFQ names
    protein-group columns by sample (`aged_1`), not by file. Each label is now mapped to its one file through the
    search's `ExperimentalDesign.tsv`. A sample spanning several files (fractions, re-injections) gets no run-level value,
    and the payload's notes say so. Before this, the 1.1.12 trial reported `pg_missing_frac_msms = 1` for every run and
    lost `contaminant_intensity_frac`.
  - **Fragmentation per file, from the MS2 headers (new profile option, unused by any shipped profile):** with
    `[engine] fragmentation = "per_file"`:
    - QC decides each file's `DissociationType` from its own scans: HCD, CID, ETD or EThcD; LowCID for CID read in an
      ion trap; Autodetect only for a high-resolution mix of supported types;
    - QC fails an unsupported or mixed-analyzer file (`unsupported_fragmentation`);
    - the search writes the type into the file's `<raw>.toml`, beside its protease.
  - **A probe search before the full download (new profile option, unused by any shipped profile):** with
    `[engine] probe_search = true`:
    - the probe files are searched briefly against every species database the profile has, with variable phospho and
      GG;
    - each run's species, cysteine-peptide share and phospho/GG shares are measured and kept in the experiment record;
    - a run of another species parks `waiting_species`; a run mixing species parks `waiting_mixed_species`; a deposit
      expected to be carbamidomethylated but with almost no cysteine peptides parks `waiting_alkylation_check`. Each
      park is announced;
    - a measured enrichment is recorded beside the screen's call.
  - **Every deposit gets an experiment record, and every park that needs a person is announced.**
    - At the probe stage each deposit gets `01_experiment/experiment.json` and `experiment_notes.md`: every fact with
      its source and evidence, guesses marked, each probe run's measured fragmentation and reporter ions.
    - A park that needs a person's decision is listed once in the run root's `decisions_needed.tsv`, with the
      evidence and the choices: an unknown protease, modification or alkylant; several proteases; mixed labelling;
      too many files for a whole search; unsupported fragmentation.
  - **An unmodelled thiol reagent parks the deposit.** NBF-Cl named in a protocol, with no modelled alkylant beside it,
    now waits as `waiting_unknown_alkylant` instead of being searched as carbamidomethyl.
  - **MetaMorpheus's contaminant panel without the UPS spike-in standard**, used as it is
    (`MetaMorpheusContaminants_NoUPS.xml`, 216 entries; MetaMorpheus #2858). It ships under `profiles/lists/` because
    the MetaMorpheus 1.1.12 install does not have it yet. All 48 UPS proteins are out, including the 7 human ones
    (albumin, transferrins, lactalbumin, lysozyme, haemoglobins) that the older `contaminant_panel_exclude_v1.tsv`
    kept. In mouse and rat searches, fewer native proteins are therefore labelled contaminant. A profile now names a
    shipped panel with `[contaminants] file = "..."`, or MetaMorpheus's own with `panel = "..."`.

  Known result changes from 1.1.11 to 1.1.12, so do not pool or diff across the boundary:
  - protein N-terminal occupancy now counts Met-removed forms (mzLib #1337);
  - PEP is trained iteratively (MetaMorpheus #2844);
  - four modifications gain Unimod accessions;
  - PEP is faster (#2841).
- **PTM databases are rebuilt for every new pipeline build** (`tools/ptm-db/BuildPtmDb.cs`):
  - from a copy of the live catalog, never the file a publish may be writing;
  - **a site is never added from a deposit that enriches that PTM**, whether the enrichment is declared or measured
    (any run with at least 5% phospho or 2% GG among its 1% target PSMs);
  - the builder now reads the catalog with DuckDB 1.5.5, the version dataRepo writes with.
- **Per-deposit exceptions, as question data** (`[exceptions.PXD…]`):
  - a deposit can have its own `max_files`, `max_file_mb`, `max_est_ms2` and `defer_if_median_file_mb`;
  - it can choose its own runs with `include_files` / `exclude_files` (case-insensitive regular expressions on raw file
    names);
  - a reason is required;
  - a deposit deferred earlier gets one more look when an exception is added;
  - every use is logged, kept in fetch provenance (`subset_by_question`) and noted in the manifest
    (`question_exception`).
- **A search fails when MetaMorpheus ignores its design.** MetaMorpheus can drop an invalid design after one warning
  and quantify without it. The protein table must now carry one sample column per design sample.
- **New flags:**
  - `cysteine_poor`: under 5% of 1% target peptides contain cysteine (whole proteomes run 12-26%), which usually means
    the lab used an alkylant the search did not. Written to the manifest for non-enriched deposits only;
  - `output_sdrf_failed`: MetaMorpheus's SDRF writer crashed; the results stand.
- **Chemistry:**
  - NEM named as the only alkylant, even in a lysis buffer, is searched as variable NEM on C;
  - MMTS blocking is read as Methylthio;
  - two resolutions of one UNIMOD id must agree on mass, or the deposit waits (`waiting_unknown_modification`).
- **Fetch (mzLib 1.0.594: retry and resume inside PRIDE's client):**
  - an empty FTP listing, which mzLib now throws, is retried as before;
  - SDRF downloads are retried and size-checked like raw files;
  - an SDRF present only in PRIDE's FTP tree is flagged `sdrf_ftp_only`;
  - provenance says why `pride_checksum` is empty (PRIDE's REST list never fills it).
- **Census:** a `factor value[biological replicate]` column is no longer read as an experimental factor.
- **Manifest:**
  - `no_design_file` and `no_output_sdrf` now come from what the search did;
  - a re-search keeps every key it does not write (an owner's `excluded_runs`, `restrictions`, ...).
- **QC payload:** a file left out of the search is listed with `"excluded": true` (qctemplates 0.2.0).
- **`pxreprise batch research <question.toml> <PXD> --reason "..." [--profile key@n]`** searches a finished deposit again under another
  profile. The earlier output is moved aside, and the manifest entry is replaced once, keeping what its owner wrote.

## 0.3.11 (2026-10-05)

**Updating:** MetaMorpheus unchanged (1.1.11). Machine file unchanged. Safe mid-batch: stop the batch, update, run it
again. The existing profiles search exactly as before; the new chemistry handling is a new profile a question opts into.

- **A new profile, `label-free-dda@3`, searches each deposit with its own chemistry.** See
  [Concepts](https://smith-chem-wisc.github.io/PXReprise/concepts.html).
  - **What it reads, before any download:** the protease, the cysteine alkylation and any label, from the question's
    SDRF, the deposit's SDRF, PRIDE's identified modifications and quantification method, and the protocol text.
  - **What it searches with:**
    - another protease than trypsin;
    - a different protease per raw file, through MetaMorpheus's per-file settings;
    - another alkylant than iodoacetamide;
    - a light/heavy pair such as d0/d5-NEM, as two variable modifications.
  - **Where names come from:** protease names and modification names come from mzLib, so they match what MetaMorpheus
    reads.
  - **What it records:** each choice and its source go into the search's `provenance.json`. A choice read only from
    protocol text is flagged `chemistry_guessed` in the manifest.
  - **When a deposit waits:** if it cannot be searched as read (`waiting_multi_protease`, `waiting_unknown_protease`,
    `waiting_unknown_modification`, `waiting_<label>_labelling`).
  - Otherwise `@3` is `@1`.
- **A search fails when MetaMorpheus ignores a setting.** MetaMorpheus only warns about a modification it does not know
  ("Unrecognized mod") or a per-file settings file it cannot read, then searches on without it. Either now fails the
  search. No search made so far logged either warning.
- **Top-down and DiLeu deposits wait** (`waiting_top_down`, `waiting_dileu_labelling`) instead of being searched as
  label-free bottom-up.
  - Top-down is read from the title, description and protocols only, because PRIDE's "Top-down proteomics" keyword is
    often set on bottom-up deposits.
  - DiLeu is never sent to the isobaric profile, which searches TMT masses.
- **Two new kinds of discovery keyword in a question's `[discover]`.** See
  [Writing a question](https://smith-chem-wisc.github.io/PXReprise/questions.html).
  - `disease_keywords`: a deposit found only by these is queued only if its PRIDE text names a reference group.
  - `watch_keywords`: deposits are found and screened, never queued.
  - The census writes `watch.tsv` and counts how many deposits each keyword would queue.
- **`pxreprise rank`** orders a census's deposits biggest first, within a file-count and size limit, from PRIDE file
  listings; no spectra are downloaded.
- **`pxreprise chemistry`** reports each deposit's protease, alkylation and label with their sources, and where they
  differ from MetaMorpheus's defaults.

## 0.3.10 (2026-10-05)

**Updating:** MetaMorpheus unchanged (1.1.11). Machine file unchanged. Safe mid-batch: stop the batch, update, run it
again. No shipped profile changes, so no search result changes.

- **Immunopeptidomes and peptidomes are no longer searched as tryptic.** Their peptides are not made by a protease, so
  a tryptic search finds almost nothing (two aging deposits: an identification rate of about 0.0015).
  - **What the screen reads:** the PRIDE record's text (immunopeptidome, ligandome, peptidomics, MHC or HLA peptides or
    ligands, an unspecified or absent enzyme) and its project tags (hupo-hipp).
  - **Where such a deposit goes:** it waits as `waiting_nonspecific_cleavage` until a profile that searches it exists.
    A profile opts in with `nonspecific_cleavage = true` under `[accepts]`; none does yet.
- **QC-excluded raw files are recorded for dataRepo again.** The search's `provenance.json` carries `excluded_files`
  (`files` and `reason`), which dataRepo reads to leave a blank or failed injection out of the deposit's runs. Since
  the move to C#, such a file was ingested as a run.
- **dataRepo 1.0.0's JSON result is read.** At batch start PXReprise runs `datarepo --version`. From 1.0.0 on it calls
  `ingest --json`, and a deposit counts as delivered only when the exit code is 0 and its status is `ingested` or
  `unchanged`. The state records the status, bundle id and dataRepo's reasons. An older dataRepo is judged by its exit
  code, as before.
- **`pxreprise validate` checks `[designs]`.** It refuses a `dir` that does not exist and lists the deposits it holds
  a design for.

## 0.3.9 (2026-10-05)

**Updating:** MetaMorpheus unchanged (1.1.11). Machine file unchanged. Safe mid-batch: stop the batch, update, run it
again. No shipped profile changes, so no search result changes.

- **Each raw file's acquisition start time and instrument are recorded.** `qc_report.json` gains `start_time`,
  `instrument_model`, `instrument_model_accession` and `instrument_serial` for each file. These facts exist only in
  the raw file, which is deleted after the search.
  - Each key is written only when the reader gives the value, and is never an empty string.
  - A Thermo RAW start time is the instrument's local clock with no time zone. It is written as read, never converted.
  - Reading these values never fails a file's QC.
- The release notes now keep nested list items on their own lines.

## 0.3.8 (2026-10-05)

**Updating:** MetaMorpheus unchanged (1.1.11). Machine file unchanged. Safe mid-batch: stop the batch, update, run it
again. No shipped profile changes, so no result changes.

- **A batch survives a reboot or a crash.** Run the same `batch run` again and it finishes what was cut off:
  - **A search cut off part-way is searched again.** Before, its half-written output made the next start mark it
    `search_failed` and never try again. The partial output is moved aside, and the deposit is `search_interrupted`.
    A fourth cut-off on one deposit settles it.
  - **A delivery cut off part-way is delivered again.** Before, an ingest that never finished looked delivered.
  - **A stale `driver.pid` no longer blocks the start.** After a reboot its number can belong to another program;
    the driver's start time now tells them apart.
- **`driver.last.json`** in the state directory records the running batch's command line, working directory, pid and
  start time, so a script or scheduled task can start the batch again after a reboot.
- **`batch run` no longer deletes the STOP file of a batch that is still running.** A second start is refused, as
  before, but it used to remove STOP first.
- **The manifest is never seen half-written.** Each new entry is written to a file beside it, which then replaces it.

## 0.3.7 (2026-10-04)

**Updating:** MetaMorpheus unchanged (1.1.11). Machine file unchanged. Safe mid-batch: stop the batch, update, run it
again. No shipped profile changes, so no result changes.

- **A duplicate of the deposit being searched is now caught.** The batch fetches the next deposit while the current one
  searches, and the duplicate check compared only with deposits whose search had finished. PXD042302 (PXD042301
  deposited again: same title, same paper, 30 of 31 raw files byte-identical) was checked 7 seconds after PXD042301's
  search began, and was fetched and searched in full. The deposit being searched now counts too, and the log says
  `..., being searched now`.
- **Possibly mixed samples are flagged.** When every raw file's name says what kind of sample it is (`Lysate_`, `IP_`,
  `EV_`, `phospho`, ...) and there is more than one kind, the manifest entry gets the flag `possibly_mixed_enrichment`
  and a note, and `batch.log` says `POSSIBLY MIXED SAMPLES`. Which run is which enrichment stays yours to curate; the
  flag does not change the ingest. On the 96 searched aging deposits it flags one, PXD077298 (lysate, IP and
  extracellular vesicles).
- **A state entry's `detail` belongs to its status.** When a later status replaces it (a download that failed once,
  then succeeded), the old text moves to `earlier_detail`. Before, a searched deposit could still show the error of an
  earlier pass.
- **Experimental designs (not used by any shipped profile yet).** A profile can set `[quant] design = "sdrf"`. Before
  the search, PXReprise writes MetaMorpheus's `ExperimentalDesign.tsv` from the question's own SDRF for the deposit
  (`[designs]` in `question.toml`), or else from the deposit's, after mzLib checks it the way MetaMorpheus reads it. A
  question's design that fails the check stops that deposit's search, with the reasons. `pxreprise search` takes
  `--design` and `--condition-columns`. See [Writing a question](https://smith-chem-wisc.github.io/PXReprise/questions.html).
- Every stage's `provenance.json` now says `"definitions": "pxreprise"`, so dataRepo can cite PXReprise's own
  definitions of its numbers (`DEFINITIONS.md`). dataRepo 0.32.0 ignores the field.

## 0.3.6 (2026-10-04)

**Updating:** MetaMorpheus unchanged (1.1.11). Machine file: new optional `fetch_stall_minutes`. Safe mid-batch: stop
the batch, update, run it again.

From a first-run report on a slow, unreliable link (one 4.5 GB deposit over two days):

- **A stalled download can no longer hang the batch.** Two downloads sat on frozen `.partial` files for 6 hours with no
  error and no log line. The batch now watches each download's file. When it receives no data for
  `fetch_stall_minutes` (default 5), the download is abandoned and retried, even if the network read does not respond
  to cancellation. It counts as a dropped transfer: retried, then left for a later pass.
- **A file is complete only at PRIDE's listed size.** A file already in `spectra/` at the wrong size (cut short by a
  crash, or downloaded by hand) is deleted and downloaded again, and a download that arrives short is retried. Before,
  any file present by name was taken as complete. Across 2,222 aging downloads, PRIDE's size and the downloaded size
  never differed.
- **Downloads are logged as they happen:** `FETCH 7 of 15 done: <file> 305 MB in 212 s`, and each retry with its error
  type, for example `FETCH retry <file> attempt 2 of 8: TimeoutException: ...`. Before, a fetch was silent for hours.
- **Failures name the exception type** in `batch.log` and in the state entry's `detail`.
- **New `pxreprise batch retry <question.toml> <PXD> --reason "..."`** puts a settled deposit back in the queue, so
  undoing a `fetch_failed` no longer means editing `state.json`. It keeps the old status, time, user and reason, and
  refuses while a batch is running.
- The TLS drop in that report ("Received an unexpected EOF or 0 bytes from the transport stream") was already fixed in
  0.3.3. That run used 0.3.1.

## 0.3.5 (2026-10-04)

**Updating:** MetaMorpheus unchanged (1.1.11). Machine file unchanged. Safe mid-batch: stop the batch, update, run it
again.

- **mzLib 1.0.593.** PXReprise now uses mzLib 1.0.593, one release ahead of the 1.0.592 inside MetaMorpheus 1.1.11.
  That is safe because MetaMorpheus runs as its own process. Searches are unchanged: MetaMorpheus does them with its
  own mzLib.
- What changes for PXReprise: PRIDE now reports every dropped or timed-out download as `HttpRequestException`, the
  error the batch already retries, so dropped transfers no longer depend on PXReprise's own workaround from 0.3.3
  (kept as a safety net). Download error messages name the file and host, never the full URL.
- Every record's `tools.mzlib` now reads `1.0.593+…`.

## 0.3.4 (2026-10-02)

**Updating:** MetaMorpheus unchanged (1.1.11). Machine file: new optional `dotnet_root` (a private .NET for
MetaMorpheus). Safe mid-batch: stop the batch, update, run it again.

- **TMT and iTRAQ are recognised from the spectra.** Some deposits never mention their labels in the text, so the
  text screen cannot see them (one TMT six-plex was searched as label-free). QC now looks for reporter ions in every
  MS2 and MS3 spectrum. It uses mzLib's reporter masses for TMT, iTRAQ and DiLeu, matched within 3 mDa. A file
  counts as labelled when at least a quarter of its spectra carry three or more reporters of one kit. On real data,
  label-free files show 0 to 0.01% and TMT files 50 to 79%.
- If every file is labelled, the deposit waits for the isobaric profile (`waiting_tmt_dda_1`), as if the text had said
  so. If only some files are, it becomes `deferred_mixed_labelling`: searching only the label-free files is a design
  decision, not one to make automatically. Only a profile that does not take isobaric labels looks for reporters.
- **A search that fails because .NET changed under it is searched again.** An automatic .NET update replaced the
  runtime that a running MetaMorpheus was using, and the search failed 2 h 21 m in. The batch now records the
  installed runtimes before each search. If a search fails and that set has changed, the deposit becomes
  `search_interrupted` and is searched again on a later pass, at most twice. Every search's provenance records the
  runtime it used.
- **Optional `dotnet_root` in the machine file** runs MetaMorpheus on a private copy of .NET that no updater manages,
  through `DOTNET_ROOT`. `machines/example.toml` says how to make one.

## 0.3.3 (2026-10-02)

**Updating:** MetaMorpheus unchanged (1.1.11). Machine file unchanged. Safe mid-batch: stop the batch, update, run it
again. Deposits already settled keep their status; the new screens apply to deposits not yet probed.

- **A dropped TLS connection is retried, not fatal.** When EBI closes a connection mid-download, .NET can throw a plain
  `IOException` ("Received an unexpected EOF or 0 bytes from the transport stream") instead of an `HttpIOException`.
  The batch treated it as permanent and dropped the deposit after one failure. It is now retried like any other
  dropped transfer. A local disk error still fails at once.
- **Duplicate deposits are refused before any download.** If every raw file of a deposit (by name and size, from
  PRIDE's file list) is already in a searched deposit, the deposit gets the status `excluded_duplicate`, and its state
  entry's `duplicate_of` names the original. A deposit that shares only some files is searched, and the shared files
  are logged. On the aging corpus, the only duplicate among 78 searched deposits is PXD012985, which repeats PXD011740.
- **Crosslinking (XL-MS) deposits are screened out** as `waiting_crosslinking`. The screen looks for names that mean
  only crosslinking MS (`XL-MS`, `iqPIR`, `DSSO`, `DSBU`, `BS3`, "cross-linking mass spectrometry"). `DSS` and `PIR`
  count only beside a crosslinking word: DSS also names a colitis model, and PIR a protein database. "Crosslinked"
  alone never counts, because hydrogels and ChIP samples are crosslinked too. A profile can opt in with
  `crosslinking = true` under `[accepts]`; none does.
- **18O-labelled deposits are screened out** as `waiting_o18_labelling`, found by `18O`, `O18`, `16O/18O` and similar
  terms.
- Over the 259 queued aging deposits with a PRIDE record, the two new screens flag PXD062841 and PXD028282, the two
  that were searched by mistake, plus two that other screens had already excluded.

## 0.3.2 (2026-09-30)

**Updating:** MetaMorpheus unchanged (1.1.11). Machine file unchanged. Safe mid-batch: yes. Only `census` changes;
a running batch reads the queue it already has.

- **The census takes organisms from PRIDE's project record, not its search index.** PRIDE's search index sometimes
  stores SDRF column headers as metadata terms. For example, `Characteristics[organism]` appears as an organism, and in
  one deposit it was the first organism listed. For every relevant deposit, the census now reads the project record.
  It uses that record's organisms both for the `[discover] organisms` filter and to choose the queue's database.
  The search index is still used to find deposits.
- `census.tsv` gains `organisms_of_record` and `organism_source` (`project`, `search`, or `search_fallback`), and
  `queue.json` entries gain `organism_source`. If PRIDE cannot serve a record, the deposit is kept. It uses the search
  index's organisms with the SDRF headers removed, and it is marked `search_fallback`.
- A census now fetches one project record per relevant deposit, so it takes longer.

## 0.3.1 (2026-09-30)

**Updating:** MetaMorpheus unchanged (1.1.11). Machine file unchanged. Safe mid-batch: stop the batch, update, run it
again. On that restart, any deposit whose ingest had failed is ingested again.

- **A failed ingest is retried at the next start.** The batch writes a deposit's manifest entry just before it runs
  `datarepo ingest`, and it treated "in the manifest" as delivered. So a deposit that dataRepo refused was never
  ingested again, even after dataRepo was fixed. A deposit now counts as delivered only when its recorded ingest
  succeeded. When the batch starts again, it re-runs ingest and publish from the finished search, so nothing is
  downloaded or searched again.
## 0.3.0 (2026-09-29)

**Updating:** MetaMorpheus unchanged (1.1.11). Machine file: recommended new line `datarepo` (the dataRepo download);
new optional `search_timeout_h`, `search_stall_minutes`. Safe mid-batch: stop the batch, update, run it again.

- **The whole pipeline, with no Python.** Each searched deposit now goes into a [dataRepo](https://github.com/smith-chem-wisc/dataRepo)
  repository and a website, using dataRepo's ready-to-run download (0.31.0; Windows, Linux, macOS). `examples/first-run`
  ends with `work/site/index.html`. Getting started, step 3b, installs it.
- **A new question's manifest is created for it,** with roots relative to the manifest; an entry's `run` is taken
  against the manifest's own `work_root`. A `[publish]` command may use `{datarepo}` and `{manifest_dir}`.
- **A busy machine no longer kills searches.** A search's time limit was the profile's `timeout_h` (6 h), so
  MetaMorpheus 1.1.11's long, silent PEP step could be killed on a loaded box while still working. The limits now live
  in the machine file: `search_timeout_h` (default 48 h) is a ceiling, and `search_stall_minutes` (default 90) kills a
  search only when MetaMorpheus has used no CPU for that long, i.e. when it is hung. Profiles' `timeout_h` is read but
  no longer used. Provenance records the limits used, and says which one killed a search.
- **Provenance points at the public repository.** Each stage's `provenance.json` now names
  `https://github.com/smith-chem-wisc/PXReprise` as `pipeline.repo`, instead of a development repository no reader
  could open.
- **The census record is renamed** from `pxreprise-provenance/1` to `pxreprise-run/1`. `pxreprise-provenance/1` is
  reserved for the per-stage record dataRepo ingests.

## 0.2.0 (2026-09-29)

**Updating:** MetaMorpheus unchanged (1.1.11). Machine file unchanged; two optional settings are new. Safe mid-batch:
stop the batch, update, run it again.

- **A PRIDE outage no longer loses deposits.** A deposit whose downloads fail through every retry was settled for good
  as `fetch_failed`. It is now `fetch_unavailable`, not settled. The batch finishes the queue, waits, and tries it
  again, up to three passes in all, before settling it. A checksum mismatch or a missing file still settles at once.
- **New optional machine settings:** `fetch_passes` (default 3) and `pass_wait_minutes` (default 30).
- **A server timeout counts as an outage.** An HTTP timeout from PRIDE used to escape the retry handling; it is now
  retried like any other outage.
- **Docs:** how to update an installation (Getting started, section 7; `AGENTS.md`, "Updating").

## 0.1.0 (2026-09-29)

First public release. The batch, census and question tooling; profiles `label-free-dda@1` and `@2` (MetaMorpheus
1.1.11); the `first-run`, `t2d` and `muscle-ageing` examples; the documentation site and tutorial.
