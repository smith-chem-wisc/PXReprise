# `datarepo mcp`

Serves **one** catalog to an AI agent over stdio, as an MCP server. This is layer 3 of the
[architecture](architecture.md) and step 3 of the FRAMEWORK roadmap — the first of the four "doors"
onto the catalog, and the only one blocked by nobody: no host, no proxy, no operator decision.

The server is part of the `datarepo` program; nothing else is installed.

```bash
datarepo mcp --catalog /path/to/catalog.duckdb --install   # register with Claude Code
datarepo mcp --catalog /path/to/catalog.duckdb --check     # open it and report, without serving
datarepo mcp --catalog /path/to/catalog.duckdb             # serve (the client runs this, not you)
datarepo mcp --list                                        # what is registered
datarepo doctor                                            # which servers are registered, and where
```

`--install` writes the Claude Code config so no JSON is hand-edited. The entry it writes starts
the program that ran `--install`, by its absolute path, with the catalog's absolute path:
`{"command": "/opt/pxreprise-1.0.0/datarepo/datarepo", "args": ["mcp", "--catalog", "/data/repo/catalog.duckdb"]}`.
So after moving or upgrading the program, run `--install --force` again from the new one. It refuses to repoint an entry
it did not write (`--force` overrides, `--name` registers a second catalog alongside), keeps the
rest of the file, and writes through a temporary file — that config is your whole Claude Code
state, not ours. Restart Claude Code afterwards.

**Other MCP clients.** The server speaks MCP over stdio, so any client that can start a command can
use it. Register this command, with the catalog's absolute path:

```json
{
  "mcpServers": {
    "datarepo": {
      "command": "/abs/path/to/datarepo/datarepo",
      "args": ["mcp", "--catalog", "/abs/path/to/catalog.duckdb"]
    }
  }
}
```

On Windows the command is the path of `datarepo.exe` (`C:\path\to\datarepo\datarepo.exe`; in JSON each `\` is written `\\`). `--install --config <file>` writes that
entry into another client's JSON config instead of Claude Code's; the `CLAUDE_CONFIG_PATH`
environment variable moves the default.

**Removing an entry.** `claude mcp remove datarepo` (or the name you gave with `--name`), or delete
the entry from the config file. Nothing else was written anywhere.

## Over HTTP: `datarepo-host`

`datarepo-host` serves the same three tools, with the same sandbox and provenance, over MCP's Streamable HTTP transport
at `/mcp`. It is a separate program (`src/PXReprise.Host`), so the `datarepo` command line carries no web framework.

```bash
export DATAREPO_HOST_TOKEN="$(openssl rand -hex 32)"     # the bearer token; never on the command line
datarepo-host --catalog /path/to/catalog.duckdb --urls http://0.0.0.0:8080
```

| Option | Default | |
|---|---|---|
| `--catalog` | required | a catalog file or a catalog folder, as for `datarepo mcp` |
| `--urls` | `http://127.0.0.1:8080` | where to listen |
| `--rate` | 120 | requests per minute for each client address; more get HTTP 429 |
| `--allowed-origins` | none | web origins a browser may call from; a request with another `Origin` gets 403 |
| `--name` | `datarepo` | the server name a client sees |

**A token is required on any address that is not loopback.** Each `/mcp` request must carry
`Authorization: Bearer <token>`, or it gets 401. The host refuses to start on `0.0.0.0` (or any other address that is
not loopback) when `DATAREPO_HOST_TOKEN` is not set. Without a token, listen on `127.0.0.1` and reach the host through
a tunnel. `GET /healthz` needs no token, so a load balancer can call it; it gives only the catalog id and the version.

The checks run in this sequence before a request reaches the catalog: the `Origin` header (the MCP specification
requires it, against DNS rebinding; an agent sends none), the rate limit, the token.

To register the host with Claude Code:

```bash
claude mcp add --transport http datarepo https://<host>/mcp --header "Authorization: Bearer <token>"
```

One host serves one catalog, one call at a time, for all sessions. The session record and the save tool of dataRepo's
`feat/ai-contributions` branch are not in this host yet.

## One catalog, by explicit path

The path is required and the catalog is **never auto-discovered**. A server that went looking for a
catalog would answer today from a working build and tomorrow from a release, with nothing in either
answer saying which — and the same question answered twice, differently, with no way to tell what
each saw, is the failure this whole repository keeps writing threads about.

Exploration is **not** restricted to release catalogs, because that would make new data unqueryable
until a release is cut. Any answer can be pinned after the fact instead, since a release already
names its exact bundles (`build --release`).

To serve a release and a working catalog at once, register both:

```bash
datarepo mcp --catalog .../releases/v0.1/catalog.duckdb --name datarepo-v0.1 --install
datarepo mcp --catalog .../catalog.duckdb                --name datarepo      --install
```

## Three tools

Three, and a fourth only when a benchmark shows the agent getting a specific answer wrong. The
eight curated tools in FRAMEWORK section 4 are a menu, not a build list: most are thin wrappers
over SQL the agent would write anyway, and several answer questions no measurement has asked yet.

### `datarepo_describe(target=None, detail="concise")`

- **no target** — the catalog: its datasets with their counts, every table with its row count,
  which tables are present but **empty**, and the open findings. A catalog of more than 25 datasets
  groups them, by organism, acquisition, quantification and label, with their ids: a row for each of
  aging's 229 made this answer 171,000 characters, more than most clients let a tool return. It is now 17,000.
- **a table or view name** — its columns, each with the catalog's own type and the schema's own
  sentence about what it means. `detail="detailed"` returns the same facts as objects rather than
  one line per column.
- **an enum name** (`Acquisition`, `QuantMethod`, …) — its permissible values.
- **a definition id** (`aging:DEF-PSM-1PCT`, `PROVISIONAL:…`) — the published text behind a stored
  number, and which metrics cite it. Where versions of it differ, each version's text, with how many
  datasets follow it.
  A definition that the catalog only names (aging's, say) is answered with the tables and columns that name it.
- **`"tables"`** — every table with its kind and the first sentence on what it holds.

The column meanings are generated from `schemas/datarepo/datarepo.yaml` into
`src/PXReprise.Bundle/Generated/SchemaDocs.g.cs` by the same tool that generates the table
definitions (`PXReprise.SchemaGen`), and CI fails on drift. A description an agent
reads therefore cannot fall out of step with the column it describes.

### `datarepo_search(query, kind=None, limit=25)`

Finds the **ids** behind a name: a dataset accession, a UniProt accession, a gene symbol, a protein name, a peptide
sequence, a modification, a tissue, a cell type, a raw file, a definition, a GO term, a Reactome pathway. `kind` restricts it;
omitted, every kind is searched, so a query never has to be classified before it can be answered.

It returns the hits **and `searched`** — every source it looked in, with the rows that source holds
and the hits it gave. That list is the point:

```
searched: [ {source: "protein_localizations", rows: 0, hits: 0}, ... ]
```

`protein_localizations` holds 0 rows in a catalog that serves no GO — the organelle map belongs to
`go`, and from 1.5.0 the catalog joins it from go's reference tables only when go's engines have run
([build.md](build.md#cross-dataset-tables)) — so a search for `mitochondria` that returned a bare "no hits"
would let an agent conclude that no protein is mitochondrial. Instead the result names the empty
table and says in as many words that an undelivered table is not a negative answer. An absence is
also scoped to the datasets actually held, never to proteomics.

Decoys are **marked, not hidden**. `protein_index` is built from the search's protein *list*, so
`LMNA` and `DECOY_LMNA` both match a search for `LMNA`; unmarked they would read as two proteins.

A **GO term** (`go_term`) or a **Reactome pathway** (`pathway`) is found by its name or id. Reactome numbers a pathway once per species, so a pathway is
one hit, with its ids in the species whose proteins this catalog annotates. Use the id of your dataset's species.

A **protein** is found by its accession, its gene symbol or any name its searched database gives it: full, short and alternative names, gene synonyms, and the names
of peptides cut from it. `tau` finds MAPT and `p62` finds SQSTM1. Each hit gives the protein's full name (`protein_name`) and the name that matched (`matched_name`).
A whole name comes first, then names that hold every word of the query, then words that start with them; the middle of a word never matches. Names are not unique,
so several proteins can share one. This needs `datarepo.protein_names` ([operating.md](operating.md#4-optional-engines-and-study-results)); without it the
answer says that names were never searched.

### `datarepo_sql(query, max_rows=None)`

One read-only DuckDB statement. Results carry `columns`, `rows`, `row_count`, `truncated`, the
limits in force, and **`tables_touched`** — every catalog table the statement referenced, with its
row count, parsed out of DuckDB's own serialization so aliases, CTEs and subqueries are seen
through and a table name inside a string literal is not counted.

When any of those tables is empty, the result also carries **`empty_tables`** and a sentence
saying what that means. This is the most important field in the envelope. A join over two empty
tables returns `rows: []`, and an agent that reads that as a negative finding has just answered
*"organelles do not age at measurably different rates"* from two tables nobody has delivered yet.
The guard cannot be skipped, which is why it is a field and not a fourth tool.

When the statement reads `samples` or `sample_characteristics` and a study layer has delivered rows
keyed on samples (`sample_ages`, `curated_sample_characteristics`), the result also carries
**`study_tables_on_these_samples`**. A curated tissue or cell line never enters `samples`, so a
NULL there is not "unknown" (aging 078).

When the statement reads `protein_groups` or `protein_groups_1pct` and a DIA dataset's protein groups are not in the catalog,
the result also carries **`datasets_without_protein_groups`**, which names it. No row there is not "no protein".

When the statement reads a table of a search's GO, compartments or Reactome (`go_group_status`, `go_group_members`, `protein_localizations`,
`reactome_group_status`, `reactome_group_pathways`, `protein_reactome`) and some datasets were never annotated, the result names those that
the statement or its rows name in **`datasets_not_annotated`**, and counts the rest in **`other_datasets_not_annotated`** with the statement that
lists them. Zero rows for such a dataset is not a finding. `describe` of each of these tables gives the count too.

When the statement reads statistics whose p-values are known to be too small (`differential_results`' peptide model, as
QuantProject measured, and every TMT row made before `diff-1.2`), the result says so in **`p_values_too_small`**.

When the statement reads `quant_values` and the catalog serves any search's own account of how it made its quantities, the
result names the table that holds them in **`quantification_methods`** (the search's `QuantificationMethods.md`, as it wrote it,
one row per dataset). `describe('quant_values')` names it too. A dataset with no row there has no such file.

When the statement reads numbers that the instance's operator has ruled on, the result also carries **`restricted_datasets`** (each
use a whole dataset is unfit for, with the reason and the datasets) or **`excluded_runs`**. Neither takes a row out of the
answer: leave the dataset or the run out yourself. Only a ruling that bears on what was read is listed, so a query of
`quant_values` is not told which datasets have no usable occupancy. And only the datasets that the statement or its rows name are
listed, the widest ban first. The others are counted in one sentence, **`other_restricted_datasets`** or **`other_excluded_runs`**,
with the statement that lists them: an average over every dataset names none, and still took them in.

From catalog format 22 the result also carries **`checks_not_passed`**: each check that a use of the tables read needs, and that a dataset the answer names
did not pass, or was never given (`not_checked`). It gives the question, the state, the reason and the datasets. The others are counted in **`other_checks_not_passed`**.
A dataset that passed is not mentioned, and neither is anything when the operator registers no check.

Prefer the acceptance views — `peptidoforms_1pct`, `protein_groups_1pct`, and for a DIA dataset `precursors_1pct` — which apply
a 1% rule once so no caller restates it. Each one states the rule it applies in its own `describe`.
From catalog format 17, `peptidoforms_1pct` reads each search's own identification filter
(`dataset_overview.confidence_rule`), so its counts are not the search engine's own peptide count. PSMs are not in the catalog (format 13): `dataset_overview` has each
dataset's PSM counts, and a query or `describe` that names `psms` or `psms_1pct` is told so.

## Every answer carries its provenance — and it is a fact about the server

Every result from every tool carries the same `provenance` block: the `catalog_id`, the schema and
catalog versions, who built it and when, the instance, the release if there is one, the version of
`datarepo` serving it, and **every bundle this catalog holds**.

It is identical on every answer and **inferred from nothing**. It does not narrow to what a
particular result touched, and that is deliberate.

It used to. The bundle list was read out of the result's own `bundle_id` and `dataset_id` columns —
and a query can put anything in a column with those names:

```sql
SELECT max(dataset_id) AS dataset_id, count(*) FROM ptm_sites
-- returns the catalog-wide 38,045 stamped with one dataset's bundle,
-- in the same words a correct narrowing uses. That dataset's real figure is 2,095.
```

Nobody has to be trying. Rejecting ids the catalog does not hold closed one reproduction and not
the class, because a *real* id in a computed column narrows just as well.

**Two different questions were being answered as one.** *Which frozen data does this server hold?*
is a fact about the server, fixed when it opened the file, that no question can change. *Which
slice of it did this answer touch?* is a guess read off the query's own output. The first is
provenance. The second was a convenience, and labelling it as provenance is what made it forgeable.

**The narrowing was never needed anyway.** `catalog_id` is a hash of the exact (dataset, bundle)
set, so naming it already states, precisely and immutably, which frozen copy of every dataset was
available. That is the whole citation, in one field, immune to the entire class:

```
catalog_id 71e48aa46a7c9900
  PXD023381  bundle 64ea541b11d57f4d
  PXD027318  bundle 93fc318582114dae
  PXD032202  bundle 96ff4ffe7fb65cea
  PXD036557  bundle 1f3a324f5b923f1a
```

`catalog_kind` says whether you are holding a **release** — archived at a fixed path, never changes,
the thing a paper cites — or a **working build**, which is rebuilt in place, so its id is exact
today but the file at that path may be replaced.

### `tables_touched` is a hint, not evidence

`sql` reports which catalog tables a statement names, parsed from DuckDB's serialization of the
query. It sees through aliases, subqueries, set operations and CTEs, and a table name inside a
string literal is correctly not a reference.

**It reads the query, not the engine, so it is a pointer to where to look and never proof of where
an answer came from.** While it was presented as the latter, two things went wrong:

- A **CTE named after a real table** was promoted to evidence. `WITH protein_groups_1pct AS
  (SELECT 99999)` read no catalog bytes and came back reporting that view's 8,055 rows. Naming a
  working table after the thing it relates to needs no adversary. CTE names are now subtracted.
- A **table function taking its target as a string** — `query_table('psms')`, `read_parquet(...)` —
  hides the reference entirely. That now returns `tables_touched: null` plus
  `tables_touched_undetermined`, never an empty list. **Empty means "none"; null means "cannot
  tell".** Conflating those two is the silently-wrong shape exactly.

## Empty is not negative, and neither is NULL

Roughly half of aging's benchmark questions cannot be answered from the current data — the
organelle map belongs to `go`, the age effects to aging, and neither has been delivered. The tools
are built so that "no data" stays distinguishable from "no", in four places:

| Where | What it says |
|---|---|
| `describe()` | `tables_empty` — every table present with zero rows |
| `describe(table)` | per-column non-null counts, and `all_null` on a column that holds nothing |
| `search()` | `searched` with each source's row count, `searched_but_empty`, the columns matched and which of them are entirely NULL |
| `sql()` | `tables_touched`, `empty_tables` when any is empty, `study_tables_on_these_samples` when a sample table has curated study rows beside it, `checks_not_passed` and `other_checks_not_passed` when a dataset did not pass a check, `datasets_not_annotated` or `other_datasets_not_annotated` when it reads GO, compartments or Reactome, `datasets_without_protein_groups` when it reads protein groups that a DIA dataset has none of, and `restricted_datasets` and `excluded_runs` when it reads numbers the operator has ruled on and names the dataset (`other_restricted_datasets` and `other_excluded_runs` count those it does not name), and `quantification_methods` when it reads `quant_values` and that table has a row |

The column-level half matters as much as the table-level half. `samples` holds 57 rows with
`organism_part`, `cell_type`, `disease`, `condition` and `cell_line` NULL on every one, so a search
for `plasma` returning `rows: 57, hits: 0` reads as a considered negative unless something says the
columns are empty. On a catalog of bundles written before 1.0.0, `peptidoforms.is_isoform_specific`
is NULL on every row (394,255 in the catalog measured) while its description names the exact
question class it answers — the natural query returns a clean, confident false negative. From 1.0.0
it is filled from the searched sequences
([limitations.md](limitations.md#6--unique-means-one-gene-in-the-searched-sequences)).

Two more presentation traps are handled rather than hidden. `protein_index` is built from the
search's protein **database**, so `LMNA` and `DECOY_LMNA` both match a search for LMNA: decoys are
marked `is_decoy` and sorted last. And `protein_index.n_datasets_1pct` counts peptide-**or**
protein-level acceptance, which is looser than "identified at 1% protein FDR" — 879 of 9,130 pairs
it counts are absent from `protein_groups_1pct` — so its description says so in as many words.

## What the sandbox does, and what it does not

`datarepo_sql` runs inside the sandbox (`Sandbox` in `PXReprise.Mcp`), which is **stage one** of a two-stage design. What
ships now bounds **blast radius and provenance**; it is not claimed as a security boundary, because
locally the agent already has your filesystem through Claude Code. The sqlglot AST allow-list in
FRAMEWORK section 4 is stage two, for the day a public no-login endpoint exists and the thing being
bounded is an attacker.

| | |
|---|---|
| Connection | read-only (`ACCESS_MODE=READ_ONLY`) **and** `enable_external_access=false` |
| Filesystem | `disabled_filesystems='LocalFileSystem'`, set immediately after connecting. **A catalog folder** (its tables are views over the store) gets instead: `allowed_directories` set to the store and the folder's own per-deposit derived rows (`catalog_meta.data_root` and `derived_root`), then `enable_external_access=false`, then `lock_configuration=true`, in that order, so those files read and nothing else does |
| Statements | one per call; `SELECT`, `EXPLAIN`, `PRAGMA`, `SHOW` only — refused **by name, before running**, with a message saying what to send instead. An `EXPLAIN` takes one `SELECT`, written `EXPLAIN SELECT ...` or `EXPLAIN ANALYZE SELECT ...`, with no option list |
| Calls | a table function, table macro or `PRAGMA` runs only if it is on an allow-list of those that read (`Sandbox.ReadingTableFunctions`, `ReadingPragmas`). `query()` takes its statement as one plain string, which is checked as a statement of its own |
| Rows | 1,000, with a `truncated` flag and a sentence saying the answer is not whole |
| Characters | 50,000, dropping **whole rows** — never half a peptidoform |
| Time | 30 s, enforced by a watchdog timer that interrupts the connection |

Four things there were measured rather than assumed, on DuckDB 1.5.5, and each is now a test:

- **A statement's kind does not say it only reads, and `allowed_directories` allows writing as well as reading.**
  Until 1.4.4 a client of a catalog folder could write files under the store: `EXPLAIN ANALYZE` runs what it wraps,
  and a `SELECT` can call a table function that writes. Each new function in a DuckDB upgrade now fails a test until
  somebody decides which list it goes on.
- **Read-only alone is not a sandbox.** A read-only connection reads any CSV on disk.
- **`enable_external_access=false` does not close `ATTACH`.** Another DuckDB file could still be
  attached and queried — returning rows that are not in this catalog, under a result labelled with
  this catalog's `catalog_id`. That is a provenance failure before it is a security one, and it is
  why the filesystem is disabled too. Both settings are one-way once the database is running.
- **The obvious timeout probe no longer proves anything.** DuckDB 1.5 answers
  `SELECT count(*) FROM range(3000000000)` from metadata in half a second.

**Serving a catalog folder.** `--catalog` may name a catalog folder (or its `latest.json`), and the server opens the
file the pointer names. It keeps that file for its whole life, on purpose, so one conversation is answered from one
catalog. When a newer build has moved the pointer, every answer carries `catalog_file_changed`, naming the newer file:
restart the server to serve it. In the folder sandbox, a file outside the store and a `..` escape out of it are refused,
and so are `ATTACH`, `COPY` and `SET` (by name, as for any catalog).

One consequence worth knowing: `disabled_filesystems` belongs to the database *instance*, not the
connection, and DuckDB refuses a second connection to an open file with a different config. So
`datarepo query` cannot open a catalog a server in the **same process** already holds. The server
is its own process, so this costs nothing in practice.

## The bar: zero silently-wrong answers

Not a percentage. `design/SCHEMA_COVERAGE.md` says 94 of aging's 168 benchmark questions wait on a
producer, so a score would mostly measure aging's data: it would jump when they deliver age effects
with nothing about the server having changed.

The bar instead: on an answerable question, right; on an unanswerable one, **"no data" rather than
an invention**. Either kind of wrong is a failure. The percentage gets reported, never targeted.

The harness is ours, so iteration is fast. The **questions are aging's**, read from their master
and never copied, and the score goes to them in a thread rather than being claimed here.
