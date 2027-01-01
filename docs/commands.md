---
title: Commands
nav_order: 7
---

# Commands

PXReprise is one program, `pxreprise`. You run it with a **command word** saying what to do, then the files it
needs:

```
pxreprise <command> <files> [--options]
```

For almost everything you need three commands, in this order:

| Step | Command | What it does | How long |
|---|---|---|---|
| 1 | `pxreprise validate question.toml` | Checks your question file for mistakes. | seconds |
| 2 | `pxreprise census question.toml --queue` | Searches PRIDE and decides, for every deposit, whether it would be searched and why. Writes the list the batch will work through. Downloads no data. | minutes |
| 3 | `pxreprise batch run question.toml --machine my-machine.toml` | Does everything: download, check, search and report, one deposit after another. | hours to days |

The other commands are single steps of the batch, useful for testing one deposit or one stage by hand.

## Output

Every command prints **one JSON object** to standard output, so scripts and agents can read it:

```json
{"ok": true, "data": { ... }}
{"ok": false, "error": {"type": "usage", "message": "..."}}
```

and exits with **0** (success), **1** (a handled failure; the error `type` says which) or **2** (the command was typed
wrong). An error of type `ServiceUnavailable` means PRIDE or UniProt could not be reached: try again later. Progress
messages go to standard error, for people.

## The main commands

### `validate`

```
pxreprise validate question.toml
```

Loads the question and every profile it names, and reports what it found. Nothing is downloaded.

### `census`

```
pxreprise census question.toml [--out folder] [--queue]
```

Searches PRIDE for each of the question's keywords, applies the relevance rules, and routes every deposit to a
profile, or records why not. Writes to `--out` (default: `census/<today>` beside the question):

| File | Contents |
|---|---|
| `census.tsv` | One row per deposit: relevance and the text that decided it, route, profile, reason, instrument, files, organisms, title, `watch` (why it is on the watch list, if it is) and `reference_group` (the words read as a reference group, for a disease-only deposit). Opens in Excel. `organisms` is what PRIDE's search listed, which can be wrong; `organisms_of_record` is what the project record says, and it is what the census acts on. `organism_source` says which one was used: `project`, `search`, or `search_fallback` (PRIDE had no record to give). |
| `review.md` | **Read this first.** The census made readable: how much each keyword and rule contributed, a sample of relevant deposits and of keyword hits no rule matched, and every exclusion, each quoting the text that decided it. See the [tutorial](tutorial.md). |
| `summary.json` | The counts: deposits found, relevant, searchable per profile, and what the rest wait on; `queued_by_keyword` (how many deposits each keyword would queue, after every screen) and `watched`. |
| `queue.json` | The deposits the batch would search, in order. |
| `gate.tsv` | Only when the question has a `[gate]` ([questions](questions.md)): every deposit routed to a search, with the gate's outcome (`queue`, `watch`, `not_queued`) and why, where its text came from, the keywords that found it, and every matched term with its field and the text around it. |
| `watch.tsv` | Only when the question has `disease_keywords`, `watch_keywords` or a `[gate]`: the deposits found and screened but never queued, with the reason (`watch_list`, `no_reference_group_found`, `gate_watch`). |
| `provenance.json` | When the census ran and with which versions. PRIDE changes daily, so a census is a dated snapshot. |

`--queue` also copies `queue.json` to the question's `[batch] queue` path, where `batch run` reads it. It refuses to
replace a queue that already exists, because a running batch may be using it. Delete or rename the old one first.

### `gate`

```
pxreprise gate question.toml --list accessions.txt [--out folder]
```

Since 0.4.46. Runs the question's `[gate]` over a list of deposits and writes the same `gate.tsv` rows as the census,
changing nothing: no queue is written or edited. The list is one accession a line (`#` starts a comment), or a
`queue.json`. Use it to see which deposits already queued or delivered the gate would have kept out. Each deposit's
text is PRIDE's project record, else ProteomeXchange's; with neither, its row says `none`.

### `rank`

```
pxreprise rank census-folder [--only accessions.tsv] [--out folder] [--max-files 60] [--large-gb 150]
```

Orders a census's queueable deposits, biggest first within limits. Deposits rarely state their design well enough to
rank on, so size decides. It makes one PRIDE file listing per deposit, plus the deposit's SDRF if it has one, and
downloads no spectra.
- **Tier 1:** at most `--max-files` raw files and `--large-gb` GB, most raw files first, then the smaller download.
- **Tier 2:** larger than either.
- **The design, for information only:** the groups and replicates read from a deposited SDRF, or guessed from the
  file names, are written beside the ranking.
- **`--only`:** ranks just the accessions in its first column.

Writes `ranked.tsv` and `provenance.json` to `--out` (default: `rank` inside the census folder).

### `chemistry`

```
pxreprise chemistry --accessions accessions.txt [--designs folder] [--out folder]
```

Reads each deposit's protease, cysteine alkylation and label, without downloading spectra, in the order a
`chemistry = "deposit"` profile reads them. See [Concepts](concepts.md).
- **The sources:** the question's own SDRF (from `--designs`), the deposit's SDRF, PRIDE's identified modifications and
  quantification method, and the protocol text.
- **What it writes:** `chemistry.tsv`, every fact with its source and the words it was read from.
- **`differs_from_v1`:** says where a deposit differs from MetaMorpheus's defaults (trypsin, fixed carbamidomethyl,
  no label). Use it to see which deposits searched under those defaults were searched with the wrong chemistry.

### `batch`

```
pxreprise batch run    question.toml --machine my-machine.toml
pxreprise batch status question.toml [--machine my-machine.toml]
pxreprise batch stop   question.toml
pxreprise batch retry  question.toml PXD000000 --reason "why"
pxreprise batch research question.toml PXD000000 --reason "why" [--profile label-free-dda@14]
pxreprise batch release question.toml PXD000000 --machine my-machine.toml --reason "what was decided"
pxreprise batch restrictions question.toml [--manifest copy.yaml] [--write]
```

- `run` works through the queue, one deposit at a time, until the queue is done, the disk is full, or it is stopped.
  Run it again at any time: deposits already settled are skipped, and it carries on where it stopped. Each downloaded
  file is logged as it finishes, and each retry with its error. A machine file whose `datarepo` is from another
  PXReprise release than the engine stops it at its start, before any deposit, with both versions named: one release
  holds both programs, under one version.
- `status` counts the deposits by status (see [Reading the results](results.md)) and shows whether a batch is running.
  With `--machine` it also makes the start's datarepo check, and refuses as the start would, so a new install can be
  checked before a running batch is stopped. `to_investigate` lists the failed deposits nobody has dealt with, each with the
  file that asks for its cause ([decision 0167](decisions/0167-a-failed-deposit-is-investigated-before-its-files-go.md)). With
  `--machine`, `kept_on_workers` lists the files the search workers keep for them, with their sizes.
- `release` lets a search worker delete the files it kept of a failed or taken-back deposit. Run it on the delivering machine, once
  a person has chosen and no retry will use the files. It may run beside a batch. A delivered deposit's files are released by themselves.
- `stop` asks a running batch to start no new search, finish the searches under way, then exit. Meanwhile it keeps
  downloading the next deposits; the next `run` checks those files instead of downloading them again, and searches
  them first. A download still under way when the last search ends is cut and taken up again by the next `run`.
- `retry` puts one settled deposit (for example `fetch_failed`) back in the queue for the next `run`. The reason is
  required; it is kept in `state.json` with the old status, the time and the user, and logged. Refused while a batch is
  running and for a deposit whose search finished. A deposit a person retries goes ahead of the queue order, and ahead of
  deposits a probe worker passed. It also takes a deposit in the queue that has not started yet (old status
  `not_started`), so you can put one first.
- `research` searches a finished deposit again, for example under a newer profile. Its folder is moved aside whole
  (`PXD000000.superseded-<time>`), never deleted, and the next `run` downloads and searches it like a new deposit, under
  `--profile` when given (one of the question's own profiles), else as routing chooses. The delivery already in the
  repository stays served until the new search is ingested. Refused while a batch is running, for a deposit with no
  finished search (use `retry`), and for one the manifest does not `include`.
- `restrictions` (since 0.4.46) shows what the next `run` writes into each manifest entry's `restrictions`: the
  `occupancy` rule for enriched entries and the question's `[restrictions]` (see [Writing a question](questions.md)). It
  changes nothing unless `--write` is given, which is refused on the question's own manifest while a batch is running (the
  batch writes it at its next start anyway). `--manifest` points it at another file, such as a copy to check first.

A deposit put back with `retry` or `research` goes ahead of the queue order, oldest request first. A deposit already
downloaded still goes before it.

`run` takes `--run-date YYYY-MM-DD`, which stamps the batch's records with a fixed date instead of today's.

The batch reads the question and the machine file when it starts. A change to either takes effect at the next `run`, except
the machine's `[deposit_limits]` and `probe_search_minutes`, which a running batch reads again.

Only one batch runs per question at a time; a second `run` is refused while the first is alive.

### `library`

```
pxreprise library list   --machine my-machine.toml
pxreprise library repair mouse --machine my-machine.toml --reason "why" [--databases a.xml,b.xml]
pxreprise library dia human --machine my-machine.toml --databases a.xml,b.xml --nce 35 --out <folder> [--version N]
```

- `list` shows each organism's current spectral library: its version, how many spectra it holds, and how many versions
  its chain has. Since 0.4.38 it also lists the class chains (`mouse_phospho`, ...). An enriched deposit's spectra of
  the PTM class it enriches go there, not into the organism's library; a search still reads only the organism's
  library.
- `repair` writes a new current version without the spectra mzLib cannot read back, and changes nothing when there
  are none. Those are spectra whose modification name holds a count in parentheses, such as Unimod's `NEM:2H(5)`:
  mzLib's reader takes them for crosslinks, and a search using that library then fails. Since 0.4.20 they are left
  out whenever a search adds to a library, so only a library from an earlier version can need this. With `--databases`
  (since 0.4.32) it also cleans the library against the organism's target databases, as every new version now is
  ([Spectral libraries](concepts.md#profiles)). Run it while no batch is running.
- `dia` builds a DIA search's library from a chain and the searches that built it: each target with one decoy, and every
  spectrum and retention time predicted on this computer ([decision 0149](decisions/0149-dia-libraries-are-predicted-on-this-computer.md)).
  It reads the chain and its searches and never writes them, so it can run while a batch runs. For each collision energy in
  `--nce` (`27`, or `27,30`) it writes `<chain>.v<NNN>.dia-nce<NN>.msl` in `--out`, and beside it a `.msl.json` record that
  holds every step:
  - **the searches:** every version a search wrote or updated, in order, less the deposits a repair took out, each read
    from the folder it ran in (where that is gone, the later search, marked in the record);
  - **the contaminant library:** the searches' contaminant identifications at 1%, the best per precursor (MetaMorpheus
    writes none into its libraries);
  - **the accessions:** from the identifications, then, for a target still without one, from `--databases`;
  - **the decoys and the prediction:** each target of up to 40 residues gets one decoy, a permutation of its sequence.
    Chronologer predicts the times and Prosit2026MetaMorpheusPTM the spectra. A target is left out when it, its decoy or
    one of the benchmark's two further permutations cannot be predicted. The record counts each reason.

  Build at about 7 above the instrument's setting: runs set to 27 to 30 are predicted best at about 35
  ([decision 0151](decisions/0151-the-batch-searches-dia-deposits.md)). For the batch, name the library in the machine file under
  that energy. The permutations and times are made once, however many energies are
  named. The spectrum model's weights ship with neither PXReprise nor mzLib: download `Prosit2026MetaMorpheusPTM.dat` (14 MB, CC BY
  4.0) from [Zenodo](https://doi.org/10.5281/zenodo.25064622) and name it in the machine file's `prosit_weights`. Another
  file's sha256 is refused. `--version` builds an earlier version. A path holding "contaminant" or "crap" is refused, and an
  existing library is never written over.

### `worker`

Since 0.4.26, a second machine can run the probes for the batch, while this one runs every full search and delivery.
The two share one folder. The machine that delivers names it in its machine file's `[workers]` table, the probing
machine in its `[worker]` table (see `machines/example.toml`).

A worker with `role = "search"` in its `[worker]` table ([decision 0115](decisions/0115-a-search-worker-reads-a-frozen-library.md))
searches whole the deposits assigned to it in `search\assigned.tsv` instead. For each one it reads
`search\assignments\<accession>\facts.json`, fetches the deposit from PRIDE, runs the full QC and the search the delivering
machine runs, reading the library set the release names and writing no library, then hands the search back in
`search\out\<accession>\` without raw files. It starts only when `control\current.toml` names a database set and a
library set (`worker release --database-set`, `--library-set`) and its own copies match them. It never ingests,
publishes, runs the differential stage or builds a library.

**Several machines can run whole searches for one delivering machine.** Give each a name: `name = "labadmin"` in its `[worker]`
table, and `search_workers = ["labadmin", "beefyboy"]` in the delivering machine's `[workers]`. A name is lower-case letters, digits
and inner hyphens, and no two machines may share one. A named worker has its own `assigned.tsv`, `assignments\` and `out\` in
`search\workers\<name>\` and its own heartbeat, `status\search-<name>.json` (its stage, and how many files that stage is through). The release, databases, library sets, question and
`control\STOP` are shared. A single search worker needs no name and uses `search\` itself.

The delivering machine leaves it deposits when `[workers] search_window` is above 0 (the default, 0, leaves it none):

- **What it is assigned:** a deposit that passed its probe, on either machine, while fewer than `search_window` are out. With several
  search workers the window is each one's, and the one with the most room gets the next deposit (the first named, when equal).
  The delivering machine writes `facts.json`, then the deposit's row in `assigned.tsv`, and fetches nothing more of it.
- **How large** ([decision 0160](decisions/0160-each-machine-has-its-own-size-limit.md)): with no limit set, any deposit goes to any search worker. To keep large
  ones off a small machine, give its limit in estimated MS2, and the delivering machine its own:

  ```toml
  [workers]
  search_workers = ["labadmin", "beefyboy"]
  here_max_est_ms2 = 5_000_000        # a larger one waits for a search worker that takes it
  [workers.search_max_est_ms2]
  beefyboy = 5_000_000                # labadmin has no limit of its own
  ```

  `[deposit_limits] max_est_ms2` still decides whether a deposit is searched at all. These two are read at the driver's start. While the worker that takes a large
  deposit is away, the driver waits for it and does not end; STOP ends it.
- **When:** before the delivering machine picks a deposit for itself, so one that passed its probe goes ahead of those asked for with
  `batch retry` or `batch research`. While it probes or downloads a deposit of its own, or all its search slots are taken, it goes on
  taking in finished searches and leaving ready deposits. With its slots taken it also probes the next one for a worker with room.
- **A probe, when it has nothing to search** ([decision 0157](decisions/0157-an-idle-search-worker-probes.md)): with nothing assigned to it and no
  pass waiting, a search worker is given one deposit to probe, those asked for first. The row in `assigned.tsv` says `probe` under
  `task`. It hands back a probe package in the same `out\` folder, without raw files, and a pass is then screened and assigned like any other.
  A probe taken back (after `search_quiet_hours`, or `assignment_hours` on one deposit) puts the deposit back at its place.
- **What stays on the delivering machine:** a deposit under a DIA profile, one whose raw files beyond the probe's are there
  already, every deposit while the worker is quiet or the share's release is not the delivering machine's build, and
  every deposit while STOP drains.
- **Taken back:** every assigned deposit when the worker's heartbeat is older than `search_quiet_hours` (2) or says it
  stopped, and one assigned longer ago than `search_assignment_hours` (72). It is fetched and searched here with no second
  probe. One whose time ran out is not assigned again. With several search workers, a quiet one loses only its own
  deposits, and another with room may get them. A worker taken out of `search_workers` loses its deposits too, so name a
  worker that had no name only when nothing is assigned to it.
- **Taken in:** a finished search in `search\out\` is checked (every file by its SHA-256, the build, question, database set,
  MetaMorpheus and raw files), moved into the deposit's folder, and finished like one run here: the library chain's next
  version from its PSMs, the QC payload, the differential stage, delivery. Its `provenance.json` names this machine's files,
  with the worker's paths under `worker`; the worker's own record is kept in `00_worker/search_provenance.json`.
- **Not used:** a damaged package, or one from another release, is set aside (`<accession>.rejected-<time>`) and the deposit
  assigned again, three times at most. A search this machine cannot use, because it ran on files that are not here, is set
  aside and the deposit searched here.
- **Across a stop and a new release:** a stopping driver takes in what is handed back until it ends. A search still out then is taken
  in by the next driver, of a newer release or on a changed question too, when it was made by the build and the question it was
  assigned under, the question still says the same of that deposit, and the database set is the same.
- **Layout the worker needs:** its `database_dir` and its `run_root` under its `work_root`, at the delivering machine's
  relative paths, so that a path below the work root names the same file on both machines.
- While only assigned deposits are left, the batch waits for them.
- **Files kept after a failure** ([decision 0167](decisions/0167-a-failed-deposit-is-investigated-before-its-files-go.md)): a search worker deletes a deposit's folder only after a
  successful search. It keeps one whose search or download failed, whose files the quality check refused, or that was taken back, and lists it in
  `kept.json` beside its `assigned.tsv`. The folder goes when the deposit is delivered, or at `batch release` (`released.tsv`). A retry is left to
  the worker that has the files, when it has room, and downloads only what is missing.

```
pxreprise worker sums    <folder>
pxreprise worker check   <folder> [--sums SHA256SUMS]
pxreprise worker release <share> --reason "why" [--metamorpheus NAME] [--dotnet NAME] [--database-set NAME] [--library-set NAME]
pxreprise worker libraries <share> --machine m.toml --reason "why"
```

- `sums` writes `SHA256SUMS` for every file in a folder: a database set under the share's `db\`, or a software folder.
- `check` checks a folder's files against a `SHA256SUMS`, and fails (exit 1) on any file that is missing or differs.
  Files the list does not name are allowed.
- `release` publishes the build that runs it to the probing machine. It copies itself into the share's `software\`,
  writes `control\current.toml` with the next generation, and adds a line to `control\releases.tsv`. A value you leave
  out keeps the current release's. Run it with the new build each time the delivering machine changes version.
- `libraries` freezes this machine's spectral library chains for a machine that runs whole searches
  ([decision 0115](decisions/0115-a-search-worker-reads-a-frozen-library.md)). It copies each chain's current version, with a
  registry of only those, into the share's `libraries\<time>\`, with `set.json` (why, when, the chains) and `SHA256SUMS`.
  `release --library-set <time>` then names it. Name a library set only once every machine on the share runs a build that
  knows `library_set`: an older build refuses a `current.toml` key it does not know.

**How the two machines work together:**

- **What the prober is assigned (since 0.4.29).** The delivering machine keeps its next `gap` deposits to probe
  (default 5) for itself. It assigns the prober up to `window` of the ones after them (`accessions\assigned.tsv`),
  refilled at every look: fresh deposits, re-searches, retries and second looks alike, in queue order, then the
  catch-up re-searches due. So the two machines seldom reach one deposit at once.
- **What stays on the delivering machine:** its own next `gap`, a deposit with raw files there already, and a deposit
  whose probe failed on the prober. It passes over a deposit assigned to the prober, and waits only when those are all
  that is left.
- **A deposit the prober passed goes ahead of the queue** on the delivering machine, after any deposit already
  downloaded. It needs no probe there, so it is fetched and searched next.
- The prober probes each assigned deposit, then hands back a package in `deposits\<accession>\`, with `READY.json`
  written last. A deposit that passes carries its probe files; a park carries its reason and its
  `decisions_needed.tsv` rows.
- The delivering machine checks every file of a package against `READY.json` before it takes the package. It also
  checks that the probe ran on its own PXReprise version and on the release's database set. It then runs its own
  duplicate screen, fetches the rest of the deposit, and searches it.
- **A package that fails its check** is set aside without its raw files, and the deposit is assigned again (three
  attempts).
- **A package from another version** is not used: that deposit is probed on the delivering machine.
- **When the prober goes quiet,** the delivering machine probes for itself. Quiet means no heartbeat
  (`status\status.json`) for `quiet_hours`, a heartbeat that says it stopped, or a deposit assigned for longer than
  `assignment_hours` with no package. The prober speeds the batch up; it never stops it.
- **The prober runs only the release `control\current.toml` names.**
  - It checks its databases against the release's set before it probes anything.
  - It stops between deposits as soon as the generation changes, and its status says why.
- **It runs the delivering machine's question.** At each start the delivering machine's batch publishes the question
  it loaded, with its decisions file and designs folder, to `control\question\`. The prober runs that copy
  (`batch run <share>\control\question\question.toml`). It stops between deposits when the copy changes, so a new
  exception or hold reaches its probes at its next start. Every package names the copy it was probed under, and the
  delivering machine assigns a package again when it was probed under a copy, or by a release, that it never ran while the
  deposit was assigned, or when the question has since changed what it says of that deposit.
- **The prober keeps no probe files.** It deletes them once it has handed them off. It deletes a deposit's whole folder
  once the delivering machine has taken the package, or has taken the deposit back.
- `control\STOP` stops the prober the way `batch stop` stops a batch: it finishes the probe under way and starts no
  new one.

## Single steps

For testing a stage by hand. The batch runs all of these for you.

| Command | Does |
|---|---|
| `pxreprise fetch PXD012345 --out folder --machine m.toml` | Downloads one deposit's raw files, verified. `--pick` (`all`, `probe_spread`, `median_size` or `first_by_name`), `--max-files`, `--max-file-mb`, `--parallel` and `--attempts` adjust it. `--include` and `--exclude` choose the files to download as a question's `include_files` and `exclude_files` do (case-insensitive regular expressions on the file name); files left out are never downloaded, and the fetch provenance records the selection. `--repository massive` fetches a deposit MassIVE hosts (a PXD or its MSV), into the same folders and records: its single-file Thermo `.raw` runs only, each checked by size, since MassIVE gives no checksum; a raw file name in two of its folders refuses the deposit. `--repository jpost` does the same for a deposit jPOST hosts (a PXD or its JPST). The default is `pride`. |
| `pxreprise qc --spectra folder --out folder --profile label-free-dda-uniprot@1 --machine m.toml` | Checks raw files against the profile's quality gates. |
| `pxreprise search --spectra folder --qc folder --out folder --organism human --profile label-free-dda@2 --machine m.toml` | Runs the MetaMorpheus search on checked files. It takes only a profile with fixed chemistry: one that reads each deposit's chemistry, such as `label-free-dda-uniprot@1`, runs through `batch run`, which reads it first. With a profile that takes a design (`[quant] design = "sdrf"`), `--design PXD012345.sdrf.tsv` gives the SDRF to use, and `--condition-columns` the factor columns its condition is built from when it has several. `--enriched phospho,GG` names the PTM classes the deposit enriches (`phospho`, `acetylK`, `succinylK`, `GG`), as the batch reads them: their library spectra go to class chains, and a profile with `engine.enriched_variable` (`tmt-dda@3`) searches them as variable modifications. `--probe-offsets offsets.json` gives a probe's measured precursor offsets (`{"run": 9.4}`, in ppm, the shape of a batch state entry's `probe_precursor_offsets_ppm`), so a profile whose window comes from the probe (`precursor_window = "probe"`, the ion-trap profiles) gets the window the batch would give it; without it, MetaMorpheus's own windows apply. A DIA profile (`dia@1`, [decision 0072](decisions/0072-dia-search-mode.md)) needs `--dia-library library.msl`, the prepared spectral library it searches; a path holding "contaminant" or "crap" is refused, since MetaMorpheus would flag it as a contaminant database. `--library read` searches as a search worker does ([decision 0115](decisions/0115-a-search-worker-reads-a-frozen-library.md)): it reads the organism's spectral library chain at its current version and writes no new version, here or in `spectral_library_remote`. `--alkylation none` says the cysteines were never alkylated, as a question's `[exceptions]` `alkylation = "none"` does in the batch: no cysteine modification is searched, whatever the SDRF or the defaults say, and provenance records it as a person's word (`question_exception`). It needs a profile that reads each deposit's chemistry, and `none` is its only value, since a reagent is named in the SDRF. |
| `pxreprise qc-payload <search folder> <qc folder> <out folder> --accession PXD012345` | Builds the QC report from a finished search. |
| `pxreprise differential --search <04_search folder> --out <06_differential folder>` | The differential abundance of a finished search: mzLib's analysis (QuantProject's `DEF-DIFF v1`) of every pair of the design's conditions. Each stratum (GR-5: an SDRF column named `organism part`, `cell type`, `preparation`, `fraction type`, `subcellular fraction` or `cellular component` whose values differ among the samples) is analysed on its own, and is never part of the condition; `--strata "characteristics[organism part],plex"` names them instead, as a question's `[exceptions]` `strata` does, and `--strata none` analyses every sample together. `--question question.toml --accession PXD012345` takes the strata and the `[group_orders]` the question gives that dataset, as the batch does; `group_order` in `provenance.json` says which groups were compared and whether the question or the alphabet chose the direction. It runs on the tables the search wrote, so it also works on a search delivered before this version. A label-free search gets one analysis per match-between-runs basis (`msms_only`, and `mbr_kept` when the search transferred values); a TMT search gets one on the PSMs MetaMorpheus quantified. Each writes `DifferentialResults.tsv`, `DifferentialResults.metadata.json`, `DifferentialDecisions.tsv`, `StatisticalReport.md` and `DifferentialAssumptions.md`. Repeated samples of one individual are fitted as such: `characteristics[individual]` is read from the SDRF MetaMorpheus wrote of the search or, when it wrote none, from the SDRF the search was given (`individuals.source`). Samples whose condition is `not available`, and files that lost every transfer, are listed in its `provenance.json`. A search it cannot analyse (one condition, no replicates, a design the runner refuses) is recorded there, not an error. `--sdrf corrected.sdrf.tsv` gives a label-free search the groups its design lacked: it may name conditions, individuals and strata, and must keep the search's samples, fractions and technical replicates (any other SDRF is refused, exit code 2). It gives a TMT search a corrected SDRF: one that marks a pooled standard `pooled`, or (from 1.2.0) one that regroups a search designed with one plex per file into the deposit's plexes of fractions. It must name exactly the search's files and channels; every other column (plex, sample name, condition, replicates, fraction, `Sample Type`) may change, and `provenance.json` records which did, in how many channels, and the plexes before and after. The conditions are built from the search's condition columns when the search had a curated design and the corrected SDRF has them all; otherwise, and always for a search the engine's default designed (`factor value[group]` = `all`), from the corrected SDRF's own factor value columns. `corrected_sdrf.condition_columns_from` says which. The individuals then come from its `characteristics[individual]`. `--threads N` limits the threads. The batch runs this as stage `06_differential` after each search, unless the machine file says `differential = false`. |
| `pxreprise labels <deposit folder>... [--decisions decisions.tsv] [--out folder]` | Labels a searched deposit for ptmQtl (decision 0094), from what its folder records; it reads no spectra. Each run's sample type is `whole_proteome`, `ptm_capture`, `protein_pulldown` or `unknown`, from the screen's reading of the record's text checked against the probe search's phospho, GG and acetyl-K shares. The search's cysteine chemistry is `matches`, `mismatch` or `unknown`, from the reagent named, what the search assumed on C and the share of its 1% target peptides that contain C. Each label carries its sources, its evidence and a reason; where the text and the data disagree it is `unknown`. `--decisions` gives a person's decisions, a TSV with the columns `dataset`, `run` (a run, or `*` for every run), `label` (`sample_type` or `cysteine`), `value`, `target`, `by`, `date` and `reason`; they outrank the text and the data. Writes `labels.json` (schema `pxreprise-labels/1`) and its `provenance.json` to `07_labels` in the deposit's folder, or to `--out` (one folder per dataset when several deposits are given). With several deposits, one that has no search yet is listed under `failed`. The batch does not run it yet. |

## Information

| Command | Does |
|---|---|
| `pxreprise version` | Versions of PXReprise, mzLib and .NET, and the list of commands. |
| `pxreprise profiles` | The search methods this installation ships, with what each accepts. |

Options shared by several commands: `--profiles <folder>` uses a different profiles folder (for developing a new
profile); `--run-date YYYY-MM-DD` stamps a batch's records with a fixed date.
