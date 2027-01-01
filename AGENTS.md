# PXReprise: instructions for an AI agent

You are an AI coding agent (Claude Code, Codex, Cursor, or similar) and a person has asked you to install PXReprise
and run it for them. Follow this file top to bottom. It is written to be executed, not skimmed: every step says what
to run, what success looks like, and what to do when it fails.

**What PXReprise is.** A command-line program that re-analyses public proteomics data. It searches PRIDE (the public
archive of mass-spectrometry experiments) for deposits relevant to a biological question, downloads their raw files,
checks their quality, searches them with MetaMorpheus, and writes the results with a full record of how they were made.
The question is a small text file (`question.toml`); nothing in the program is specific to one question.

**Ground rules for you, the agent.**

- Ask the person before: accepting the Thermo licence (step 4), starting a long batch (step 7), or deleting anything.
- Never edit files under `profiles/`. A profile is a versioned scientific method; changing one silently changes
  results. If a profile does not fit, tell the person.
- If the person asks you to change PXReprise itself, read `docs/decisions/` first: each record says why the engine works
  as it does. A change that reverses a record needs a new record that supersedes it (`docs/decisions/index.md` says how).
- Every `pxreprise` command prints ONE JSON object on stdout: `{"ok":true,"data":...}` or
  `{"ok":false,"error":{"type":...,"message":...}}`. Exit code 0 = success, 1 = handled failure, 2 = the command
  was typed wrong. Read the JSON; do not scrape the text on stderr (that is a progress log for humans).
- An error whose type is `ServiceUnavailable` means PRIDE or UniProt is down or slow: wait and retry. Any other error
  type is real: stop and report it.
- Use `label-free-dda@2` unless the person says they hold the ageing project's databases. It is the one profile whose
  databases download by themselves. Newer profiles exist, up to `label-free-dda@14`, but each names databases that are
  not published, and it cannot search without them. Tell the person this if they ask for the newest method.

---

## 1. Check the prerequisites

| Need | Check | If missing |
|---|---|---|
| .NET 10 SDK | `dotnet --list-sdks` shows a `10.` line | Install from https://dotnet.microsoft.com/download/dotnet/10.0 (the SDK, not only the runtime) |
| git | `git --version` | Install git |
| Disk | at least 100 GB free where the work will go | Ask the person where to put the work folder |
| Network | `https://www.ebi.ac.uk/pride/` reachable | Nothing works offline; stop |

Windows is the tested platform. Linux and macOS should work (everything runs on .NET) but are untested: say so to
the person if they are on one.

Python is **not** needed.

## 2. Get PXReprise and build it

```
git clone https://github.com/smith-chem-wisc/PXReprise.git
cd PXReprise
dotnet build -c Release
dotnet test -c Release --filter "Category!=ExternalService&Category!=LocalCorpus"
```

Success: the build reports `0 Error(s)` and the tests report `Failed: 0`. Some tests say "Skipped"; that is expected
(they need data that exists only on the developers' machine).

Then publish the program to a folder of its own, so the batch runs from a fixed build:

```
dotnet publish src/PXReprise -c Release -o <TOOLS>/pxreprise
```

`<TOOLS>` is any folder the person chooses. From here on, `pxreprise` means `<TOOLS>/pxreprise/pxreprise.exe`
on Windows or `<TOOLS>/pxreprise/pxreprise` elsewhere. Check it:

```
pxreprise version
```

Success: `"ok": true` and a list of verbs.

## 3. Get MetaMorpheus

The search engine is MetaMorpheus, a separate program. The profile says which release it needs: `1.1.11` for
`label-free-dda@2`. Download that release even though newer ones exist.

1. Download `MetaMorpheus_CommandLine.zip` from https://github.com/smith-chem-wisc/MetaMorpheus/releases/tag/1.1.11
2. Unzip it to `<TOOLS>/MetaMorpheus-1.1.11/`.
3. Check: `dotnet <TOOLS>/MetaMorpheus-1.1.11/CMD.dll --help` prints MetaMorpheus's help text.

### 3b. Get datarepo

datarepo turns search results into a queryable repository and a website. It is part of PXReprise: one release holds
the engine and datarepo under one version, ready to run, with no .NET or Python (from 1.0.0; earlier releases carried
neither program). **A batch delivers only with the datarepo of its engine's own release**, and refuses any other at its
start.

1. Run `pxreprise version`. `<VERSION>` is its `pxreprise` value up to the `+` (what follows is the commit).
2. From https://github.com/smith-chem-wisc/PXReprise/releases/tag/v<VERSION> download the file for this computer:
   `pxreprise-<VERSION>-win-x64.zip`, `pxreprise-<VERSION>-linux-x64.tar.gz`, `pxreprise-<VERSION>-osx-arm64.tar.gz`
   (Apple silicon) or `pxreprise-<VERSION>-osx-x64.tar.gz` (Intel). If that release has no such file (it is older than
   1.0.0), stop and tell the person: this engine cannot deliver to a repository.
3. Unpack it into `<TOOLS>/pxreprise-<VERSION>/`: `tar -xzf` on Linux and macOS (it keeps the executable bit), unzip on
   Windows. It holds `pxreprise/` and `datarepo/`.
4. On macOS only, if the program is blocked: `xattr -dr com.apple.quarantine <TOOLS>/pxreprise-<VERSION>`.
5. Check: `<TOOLS>/pxreprise-<VERSION>/datarepo/datarepo --version` (`datarepo.exe` on Windows) prints
   `datarepo <VERSION>`, and `<TOOLS>/pxreprise-<VERSION>/datarepo/datarepo doctor` ends with `ready`.

## 4. Write the machine file

A machine file says where things live on this computer. Copy the template and edit it:

```
cp machines/example.toml machines/my-machine.toml
```

In `machines/my-machine.toml`:

- `work_root`: an absolute path with room (step 1), e.g. `D:/pxreprise`. Use forward slashes, even on Windows.
- `[metamorpheus]`, `"1.1.11"`: the absolute path to `CMD.dll` from step 3.
- `accept_thermo_licence`: Thermo `.raw` files can only be read under Thermo's RawFileReader licence
  (https://github.com/thermofisherlsms/RawFileReader). **Ask the person** whether they accept it. Set it to `true`
  only if they say yes. If they say no, PXReprise cannot process `.raw` data; stop and tell them.
- `datarepo`: the absolute path to the datarepo program from step 3b, e.g.
  `<TOOLS>/pxreprise-<VERSION>/datarepo/datarepo.exe`. Leave it out if step 3b stopped.
- Leave `qc_python` out. It is an optional integration with another project's tool.

`machines/my-*.toml` is ignored by git, so the person's paths never get committed.

## 5. Prove the installation (about one hour)

`examples/first-run` sends one small public deposit (PXD058082: mouse, 15 files, 4.5 GB) through the whole pipeline.
Its queue is already written, so it needs no census.

```
pxreprise validate examples/first-run/question.toml
pxreprise batch run examples/first-run/question.toml --machine machines/my-machine.toml
```

`batch run` runs until the queue is done, then prints `{"ok":true,"data":{"finished":true}}`. Progress goes to
`examples/first-run/work/state/batch.log`; read it to report progress. In order you should see: `database: downloading UniProt UP000000589`
(first run only; the mouse proteome takes a few minutes), `database: ...`, `PROBE qc ok`, `FETCH raw_files=15 of 15`, `SEARCH starting`, `SEARCH rc=0 success=True`,
`QC-PAYLOAD`, `CLEANUP`, `MANIFEST entry appended`, `INGEST rc=0`, `PRUNE`, `queue exhausted`, then `PUBLISH rc=0`. The
ingest and publish take a few minutes more. On a busy machine or with few threads the search takes longer: nearly two hours
on 8 threads beside other work.

Then check the outcome:

```
pxreprise batch status examples/first-run/question.toml
```

Success: `"by_status": {"searched": 1}`. The results are in `examples/first-run/work/runs/PXD058082/` (see
"Reading the results" below), the repository in `examples/first-run/work/store/`, and a website in
`examples/first-run/work/site/`: tell the person to open `work/site/index.html` in a browser. Tell them the number of PSMs
from the `SEARCH rc=0` line of the log. `INGEST` may print `MISMATCH psms_target_1pct` with two numbers a few PSMs
apart: that is expected (dataRepo and MetaMorpheus count slightly differently), not a failure.

If it fails, see "When something goes wrong".

## 6. Design the person's question with them

The question decides which public data the person's conclusions rest on, so it is **their** scientific choice. Your
job is to turn their words into rules, show them the consequences, and let them decide. They should never have to
write a regular expression. The method is the one in the tutorial,
https://smith-chem-wisc.github.io/PXReprise/tutorial.html. Read it first; its finished example is
`examples/muscle-ageing/`.

**6a. Interview.** Ask these, in plain words, one or two at a time. Do not ask about regular expressions.

1. What are you studying? One sentence. (This becomes `description`.)
2. Which words would a paper or dataset about it use? Include synonyms, and the disease or model names.
   (These become `keywords`, and the basis of `require_any`.)
3. Which organisms? (Human, mouse and rat can be searched; others are counted only.)
4. Which tissues or sample types count, and which do not? (For example: skeletal muscle yes, heart muscle no.)
5. What looks similar but should NOT count? (For example: heart muscle in a skeletal muscle question; cancer cachexia in
   an ageing one.) (These become `exclude_if_any`.)
6. Is there anything that should count even when it looks excluded? (These become `unless_any`, kept narrow.)
7. Do you already know any datasets that must be in, or must be out? Accession numbers if they have them.
   (These become `decisions.tsv` entries, each with the person's reason, and a check that the rules agree.)

**6b. Draft.** Write `question.toml` in a folder the person chooses, outside the PXReprise clone. Start broad.
- `profiles = ["label-free-dda@2", "tmt-dda@1"]` (TMT deposits are then counted, not searched).
- `[discover] organisms`: exact PRIDE spellings, and PRIDE has more than one per species: `"Homo sapiens (human)"`,
  `"Mus musculus (mouse)"`, `"Mus musculus"`, `"Rattus norvegicus (rat)"`, `"Rattus norvegicus"`.
- Every rule: case-insensitive; `\b` around words (in TOML `\\b`) so `old` cannot match `fold`; match topic words,
  not incidental ones ("3 months old" is an age, not ageing); proximity windows of about 150 characters
  (`A.{0,150}B` and `B.{0,150}A`), not 60.
- `[batch]`: `run_root = "work/runs"`, `state_dir = "work/state"`, `queue = "work/queue.json"`.

Then `pxreprise validate <path>/question.toml`.

**6c. Loop: census, read, show, fix.** Repeat until the person is satisfied (usually 3 to 5 rounds, a minute or two each):

```
pxreprise census <path>/question.toml --out <path>/census/round-N
```

Read `<out>/review.md` (not `census.tsv`: it is summarised for you). Then:

- **Show the person** the outcome counts, and 5 to 10 rows from each of these sections, with the quoted evidence:
  *Relevant: are these right?*, *Excluded* (all of them if there are few: each is a deposit lost), and
  *Found by a keyword, but no rule matched*. Ask: which are wrong? Which are missing?
- **Look for yourself** at what the samples may miss: filter `census.tsv` for `relevance` = `not_relevant` whose
  `title` contains the topic's words, and show any that look relevant.
- **Fix, and say what you changed and why**, in terms of the person's answers:
  - a relevant deposit that is wrong because of how a word was matched: tighten that rule (`\b`, topic words);
  - a class of wrong deposits: add to `exclude_if_any`;
  - a good deposit lost to an exclusion: narrow the exclusion, or add to `unless_any`;
  - a good deposit no rule matched: add its phrasing to `require_any`, or widen a window;
  - a handful of specific cases no rule should decide: `decisions.tsv` entries (tab-separated
    `accession	verdict	reason`, verdict `include` or `exclude`, the reason in the person's words). If the call
    depends on what was measured, open `https://www.ebi.ac.uk/pride/archive/projects/<accession>` and check first.
- Use the review's **Keywords** table to judge keywords by their *relevant* column, not their *found* column, and
  the **Rules** table to spot a rule that matches nothing, or an `unless_any` that rescues too much.

Keep every round's census folder: `review.md` samples are chosen by accession, so rounds can be compared row by row.

## 7. Write the queue, and report what the batch would do

When the person is happy with the last round:

```
pxreprise census <path>/question.toml --queue
```

`--queue` installs the queue at the question's `[batch] queue` path (it refuses to replace an existing one). Report
from `summary.json`: how many deposits are in scope, how many will be searched (`routes.search`, and `queued`), and
what the rest wait on (`waiting_on`, e.g. `dia`, `timstof`, `tmt-dda@1`): capabilities a future profile would add.

**Ask the person before step 8.** A batch runs for hours to days and downloads hundreds of GB over its life (each
deposit's raw files are deleted after its search).

## 8. Run the batch

```
pxreprise batch run <path>/question.toml --machine machines/my-machine.toml
```

Run it in the background; it can take days. It processes the queue one deposit at a time: screen, probe (download 3
files and check their quality), fetch the whole deposit, check every file, search, write QC, delete the raw files. It
downloads the next deposit while the current one is searching.

- Progress: `<state_dir>/batch.log`, and `pxreprise batch status <question.toml>`.
- Decisions: read `decisions_needed.tsv` in the question's `run_root`. Each row is a deposit waiting on a person, with the
  evidence and the choices. Show the person every new row. Their answer goes in the question file, and the batch reads
  that file only when it starts.
- **A row that says `investigate first` is work for you.** A download, a quality check or a search failed, and nothing was deleted. Open the
  file it names (under `run_root`), find the cause, and take the person the choices, what each costs, and the one you recommend. **Delete nothing
  and retry nothing until they have chosen.** `pxreprise batch status` lists the ones still open under `to_investigate`.
- Stop cleanly: `pxreprise batch stop <question.toml>` (the searches under way finish first, which can take hours). Never
  kill a batch.
- Restart: run `batch run` again. It skips everything already settled and resumes where it stopped.
- Search a finished deposit again, when the person asks: stop the batch, then
  `pxreprise batch research <question.toml> <PXD> --reason "..."`. Its old folder is moved aside, never deleted.

## Updating an existing installation

Do this when the person asks to update, or when `pxreprise version` is older than the newest release at
https://github.com/smith-chem-wisc/PXReprise/releases.

1. Read the new releases' entries in `CHANGELOG.md` (or on the releases page). Each says whether it needs a different
   MetaMorpheus, whether the machine file needs a change, whether it is safe mid-batch, and what adopting it costs the
   repository (a swap only, a swap and a catalog rebuild, or a full re-ingest). Tell the person what it says before
   going on.
2. If a batch is running, **ask the person** before stopping it. Then run `pxreprise batch stop <question.toml>` and wait
   until `<state_dir>/driver.pid` is gone. On Windows the program cannot be replaced while it runs.
3. In the clone, run `git pull`, `dotnet build -c Release`, then
   `dotnet test -c Release --filter "Category!=ExternalService&Category!=LocalCorpus"`.
   - Success: `Failed: 0`.
   - On any failure, stop and report it. The installed program is untouched and still works.
4. `dotnet publish src/PXReprise -c Release -o <TOOLS>/pxreprise`, then `pxreprise version`. Success: the version shown
   is the new one.
5. Do what the release notes ask: a new MetaMorpheus (step 3), or a machine-file line (step 4). Never edit `profiles/`.
6. If the machine file names `datarepo`, get the new release's (step 3b) and point `datarepo` at it: a batch refuses a
   datarepo from another release. Then check: `pxreprise batch status <question.toml> --machine machines/my-machine.toml`
   must say `"ok": true` (it makes the start's check and changes nothing).
7. If a batch was stopped, **ask the person**, then start it again with `batch run`. It resumes where it stopped.

The person's machine file (`machines/my-*.toml`), questions, `state.json` and results are never touched by an update.

## Reading the results

Each deposit gets `<run_root>/<PXD accession>/`:

| Folder | What is in it |
|---|---|
| `02_fetch/` | the download record (`fetch_manifest.json`: every file, its size and SHA-256); the raw files themselves are deleted after the search |
| `02b_qc/` | per-file quality checks (`qc_report.json`) |
| `04_search/mm/Task3SearchTask/` | MetaMorpheus's results: `AllPSMs.psmtsv`, `AllPeptides.psmtsv`, `AllQuantifiedProteinGroups.tsv`, `AllQuantifiedPeptides.tsv`, `results.txt`. The number is the search task's place in the profile's tasks, so find the folder on disk rather than assume `Task3` |
| `05_qc/` | the QC data (`qc_payload.json`). A report for people (`report.html`) is written only where the machine file names the optional `qc_python` |
| every folder | `provenance.json`: exact inputs, commands, tool versions and checksums |

Per-deposit status lives in `<state_dir>/state.json`. The statuses a person will ask about:

| Status | Meaning |
|---|---|
| `searched` | done; results in the run folder |
| `deferred_needs_design_selection` | more than 60 raw files; not subsampled automatically, because choosing runs is a scientific decision |
| `deferred_large_files`, `deferred_search_too_large` | too big for this profile's limits |
| `skipped_acquisition` | the files are not what the profile accepts (e.g. MS2 read in the ion trap) |
| `waiting_*` | the deposit needs a capability the question's profiles lack (DIA, TMT, timsTOF, ...), or a person's decision, in which case it has a row in `decisions_needed.tsv` |
| `fetch_unavailable`, `probe_fetch_unavailable` | PRIDE dropped the downloads through every retry; tried again on a later pass (`fetch_passes`, default 3), not settled |
| `fetch_failed`, `probe_fetch_failed` | downloads failed on every pass, or broke in a way a retry cannot fix (e.g. a checksum mismatch) |
| `search_failed` | MetaMorpheus failed; see `04_search/metamorpheus.log` |

Every status is explained in https://smith-chem-wisc.github.io/PXReprise/results.html. A manifest entry does not mean
delivered: only `INGEST rc=0` in `batch.log` does.

## When something goes wrong

| Symptom | Cause and fix |
|---|---|
| `"type":"usage"`, exit 2 | The command was typed wrong; the message says how. |
| `"type":"ServiceUnavailable"` | PRIDE or UniProt is down. Wait, then rerun; the batch also retries on its next pass. |
| `names no MetaMorpheus 1.1.11` | The machine file's `[metamorpheus]` table does not name that release (step 4). |
| `contaminant database missing` | `[metamorpheus]` points somewhere other than the unzipped release folder (step 3). |
| `use the datarepo from the same PXReprise release` | The machine file's `datarepo` is from another release than the engine; the batch did not start. Point it at the `datarepo/` folder of the engine's release (step 3b). |
| log says `free space ... below ... floor: stopping` | The work disk is fuller than `min_free_gb`; free space or lower it. |
| `failed on availability, pass 1 of 3: retry next pass` | PRIDE dropped the downloads through every attempt. The batch waits `pass_wait_minutes` (default 30) and tries again; nothing to do. |
| `failed on availability, pass 3 of 3: settled` | PRIDE failed the deposit on every pass; it is settled as `fetch_failed`. Report it; do not edit `state.json` by hand. To try it again, **ask the person**, stop the batch, then `pxreprise batch retry <question.toml> <PXD> --reason "..."`. |
| `FETCH retry <file> attempt 2 of 8: ...` | One download dropped or stalled and is being retried; nothing to do. A file with no new data for `fetch_stall_minutes` (default 5) is abandoned and retried; the check of a file already on disk counts as data while it reads. |
| A deposit you expected is missing | Look it up in the census's `census.tsv`: the `route` and `route_reason` columns say why. |
| log says `INVESTIGATE FIRST: <file>` | A deposit failed and its files are kept. Work through that file before anything else (step 8, Decisions). |
| A search fails and `04_search/metamorpheus.log` mentions the Thermo licence | `accept_thermo_licence` is not `true` (step 4). |

When reporting a problem to the developers, include the command, its JSON output, the last 50 lines of `batch.log`,
and the output of `pxreprise version`.

## Reference

- Full documentation: https://smith-chem-wisc.github.io/PXReprise/
- Every command: `docs/commands.md`
- Writing a question: `docs/questions.md`; the tutorial: `docs/tutorial.md`
