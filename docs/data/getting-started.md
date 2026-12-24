# Getting started

In about ten minutes this page takes you from a download to a working repository: one dataset
ingested, a catalog built, a public site written, and an agent able to ask it questions. It uses the
small example instance that ships in this repository (`tests/datarepo-instance/`), so you need no real
data and no search run of your own.

Every command and every line of output below was run on this example with datarepo 1.3.0. Long
paths are shortened to `…`, and long lines are wrapped. On Windows the paths print with `\`. The ids
are content hashes, so on 1.3.0 you should get the same ones; on another version they will differ (a
later section says why).

**Words used here.**
- A **producer** is the pipeline that searched the data, here MetaMorpheus.
- An **instance** is one project's collection of reanalysed datasets. It is described by a
  `manifest.yaml`.
- A **bundle** is one dataset's results, as Parquet tables.
- A **catalog** is one DuckDB file built from many bundles.
- A **PSM** (peptide-spectrum match) is one spectrum matched to one peptide.
- **1% FDR** means a list of matches accepted at a 1% false discovery rate, which is the search
  engine's own threshold.

The [glossary](README.md#glossary) has the rest.

## 1. Install

datarepo is part of PXReprise: one PXReprise release holds two self-contained programs, the engine
(`pxreprise`) and `datarepo`, under one version. Neither needs .NET, Python or anything else
installed, and this tutorial uses only `datarepo`. You also need git, to fetch the example instance.

Work in a new, empty folder. First fetch the repository at the release's tag. It is cloned as
`PXReprise-src` because the release unpacks to a folder named `pxreprise`, and on Windows and macOS
those two names are the same folder. `core.longpaths` lets Windows check out the repository's longest
test file paths (without it the checkout can fail with "Filename too long"); it changes nothing
elsewhere:

```bash
git clone -c core.longpaths=true --depth 1 --branch v1.3.0 https://github.com/smith-chem-wisc/PXReprise.git PXReprise-src
```

Then download the release for your machine from the
[v1.3.0 release](https://github.com/smith-chem-wisc/PXReprise/releases/tag/v1.3.0), unpack it, and
put its `datarepo` folder on your `PATH` for this session. The archive holds two folders,
`pxreprise` and `datarepo`:

| Machine | Commands |
|---|---|
| Linux x64 | `curl -LO https://github.com/smith-chem-wisc/PXReprise/releases/download/v1.3.0/pxreprise-1.3.0-linux-x64.tar.gz`<br>`tar -xzf pxreprise-1.3.0-linux-x64.tar.gz`<br>`export PATH="$PWD/datarepo:$PATH"` |
| macOS, Apple silicon | as Linux, with `pxreprise-1.3.0-osx-arm64.tar.gz` |
| macOS, Intel | as Linux, with `pxreprise-1.3.0-osx-x64.tar.gz` |
| Windows, PowerShell | `Invoke-WebRequest https://github.com/smith-chem-wisc/PXReprise/releases/download/v1.3.0/pxreprise-1.3.0-win-x64.zip -OutFile pxreprise-1.3.0-win-x64.zip`<br>`Expand-Archive pxreprise-1.3.0-win-x64.zip -DestinationPath .`<br>`$env:Path = "$PWD\datarepo;" + $env:Path` |
| Windows, Git Bash | `curl -LO` the `win-x64.zip` as above, `unzip pxreprise-1.3.0-win-x64.zip`, then `export PATH="$PWD/datarepo:$PATH"` |

Unpack a `.tar.gz` with `tar`, which keeps the programs' executable bit. On macOS, an archive
downloaded with a browser is quarantined and the program is refused as unverified; `curl` does not
quarantine it, or run `xattr -dr com.apple.quarantine datarepo` on the unpacked folder. You can also
skip the `PATH` step and call the program by its path (`./datarepo/datarepo`, or
`.\datarepo\datarepo.exe` on Windows).

Then check it:

```bash
datarepo doctor
```

```
datarepo 1.3.0  schema 0.0.19
  runtime          .NET 10.0.10
  mzLib            1.0.603.0
  parquet          ParquetSharp 24.0.0.0
  mcp SDK          ModelContextProtocol 2.2.0.0
  mcp registered   no (`datarepo mcp --catalog <path> --install`)
                   config would be …/.claude.json
ready
```

Check that the first line says `datarepo 1.3.0`. If it names another version, another `datarepo`
(an older install, such as a dataRepo 1.x release or the Python package) is earlier on your `PATH`
and answering instead, and
every id below will differ; repeat the `PATH` step, or call the program by its path.

`doctor` names what is inside the program: the .NET runtime it carries, mzLib (which reads
MetaMorpheus output), the Parquet writer and the MCP server that agents talk to. The `runtime` line
may name a later .NET patch release. The last two lines say whether a catalog is registered with
Claude Code yet; section 6 does that.

## 2. Copy the example instance

The example is a miniature producing instance: a manifest, plus the work folder a pipeline would
have written (`work_root/`). The `go/` folder beside them holds inputs for an optional engine that
this tutorial does not use. Copy it all out, so nothing you make lands inside the repository:

```bash
cp -r PXReprise-src/tests/datarepo-instance example-instance      # PowerShell: Copy-Item -Recurse PXReprise-src\tests\datarepo-instance example-instance
cd example-instance
datarepo manifest manifest.yaml
```

```
instance   test (manifest v1)
work root  …/example-instance/work_root
store      …/example-instance/store
licence    CC-BY-4.0 - Test Working Group

 + PXD999999    include  NCBITaxon:9606 DDA label-free
     run    run_test/PXD999999  (2 files, MetaMorpheus 1.1.11)
     flags  low_id_rate, no_design_file
 - PXD000000    exclude
     run    run_test/PXD000000  (? files, MetaMorpheus ?)
     reason A fixture for the refusal path: the producer judged this run unfit, …
 - PXD111111    hold
     run    run_test/PXD111111  (? files, MetaMorpheus ?)
     reason Not yet reviewed by the producer.
```

The manifest is the contract between whoever ran the searches and datarepo. It says which datasets
may be loaded (`include`), which may not (`exclude`, or `hold` while undecided), and why. datarepo
never makes that call itself. A `?` means the manifest does not state that fact for the dataset.
Nothing is needed for a dataset that will not be loaded.

## 3. Ingest a dataset

```bash
datarepo ingest manifest.yaml PXD999999
```

```
PXD999999
  bundle   …/store/PXD999999/98380314d8cfde9c
  tables   datasets 1, samples 2, sample_characteristics 8, runs 2, assays 2, psms 60, peptidoforms 40,
           peptidoform_ions 40, protein_groups 5, proteins 62, ptm_sites 36, ptm_stoichiometry 4,
           quant_values 37, definitions 14, provenance_records 3, findings 7, metrics 18,
           search_modifications_declared 4
  WARN     3 unresolved modification(s): UniProt:N-acetylalanine on A, …
  findings 5 open warning(s): low_id_rate, no_design_file, occupancy_not_stored, sdrf_skeleton,
           unresolved_modifications
```

Three things happened:

- **The search output became tables.** Every PSM, peptidoform, protein group, PTM site and
  quantity now has a row. Each PSM carries a
  [Universal Spectrum Identifier](https://www.psidev.info/usi), an address for its spectrum in PRIDE.
- **The counts were reconciled.** The ingester recounted what it wrote and compared it with the
  search engine's own totals. A disagreement is printed and recorded, never smoothed over.
- **What is wrong was written down.** `findings 7` are seven recorded facts about this dataset.
  Five are warnings: an unusually low identification rate, no experimental design, a sample sheet
  with no biology in it, and so on. Two are informational. They travel with the data, so nobody
  reads a count without its caveats.

The bundle's name, `98380314d8cfde9c`, is a hash of its input files, the schema version and the
ingester version. Run the command again and it says the bundle is unchanged. Change one byte of
input and you get a second bundle beside the first, so a result someone cited never changes under
them.

A pipeline that calls `ingest` can add `--json`: standard output is then one JSON object (each
dataset's status, bundle id, row counts and checks) and the report above goes to standard error.

Now try the dataset the producer excluded:

```bash
datarepo ingest manifest.yaml PXD000000
```

```
PXD000000
  refused  PXD000000 has status 'exclude' in manifest.yaml and will not be loaded. The producer's
           reason: A fixture for the refusal path: …
```

It is refused with the producer's own reason, and the command exits with status `1`. A `hold`
dataset (PXD111111 here) is refused the same way.

## 4. Publish: build the catalog and the site

```bash
datarepo publish manifest.yaml --site site --title "Example repository" --purpose "how a tutorial fixture behaves"
```

```
catalog  …/example-instance/catalog.duckdb
  id       d9088285e64810fa
  dataset  PXD999999    bundle 98380314d8cfde9c
  pride    0 of 1 deposit(s) have a fetched PRIDE record; `datarepo pride --store …/example-instance/store` fetches the rest
  note     logs.resolve_genes coverage (databases with an artefact): 0 of 1; no artefact for 89fb8c7a1140 (PXD999999)
  note     go.categorize_terms (ontology and category map served): 0 of 1; no artefact, so no GO is served
  note     go.annotate_databases coverage (target databases with an artefact): 0 of 1; none served without an ontology; no artefact for 89fb8c7a1140 (PXD999999)
  note     go.resolve_members coverage (bundles served GO): 0 of 1; not served: PXD999999 (98380314d8cfde9c): no go.resolve_members artefact
  note     kegg.reactome_release (Reactome release served): 0 of 1; no artefact, so no Reactome is served
  note     kegg.reactome_membership coverage (target databases with an artefact): 0 of 1; none served without a release; no artefact for 89fb8c7a1140 (PXD999999)
  note     kegg.reactome_membership served (bundles served Reactome): 0 of 1; not served: PXD999999 (98380314d8cfde9c): no kegg.reactome_release artefact
  note     datarepo.protein_names coverage (target databases with an artefact): 0 of 1; no protein names for 89fb8c7a1140 (PXD999999)
  note     logs.register_orthology (snapshots registered): 0 of 1; no snapshot registered
  note     ptmqtl.site_pairs coverage (bundles with an artefact): 0 of 1; no artefact for PXD999999
  note     differential.register coverage (bundles with a registered stage): 0 of 1; no stage registered for PXD999999
  tables   assays 2, datasets 1, definitions 14, findings 7, gene_resolutions 0, …
  indexes  26
  checks   75 run, all passed
  timing   tables 0.4 s, derived: sample names 0.0 s, …
site     site
  catalog  d9088285e64810fa
  wrote    36 files, 1 dataset page
  skipped  croissant.json: no --data-url: a Croissant file describes downloadable files, …
  skipped  robots.txt: no --base-url: both need the site's absolute address
  skipped  sitemap.xml: no --base-url: both need the site's absolute address
```

`publish` does two things:

- **It builds the catalog** (catalog format 19). That is one DuckDB file holding every ingested dataset, with 74
  integrity checks run on the result. Any failed check would have stopped it.
- **It writes the site.** That is a static website with one page per dataset, an `llms.txt` for
  agents, and JSON for programs. Beside the 36 files is a hidden `.datarepo-site.json`, the marker
  that lists them, so a later run deletes only files it wrote.

Open `site/index.html` in a browser. Every number on it comes from the catalog whose id is in its
footer. `--purpose` is the question your repository serves, and the pages say it; leave it out and
they claim none.

The `note` line says that no **gene resolution** has been run for this dataset's protein database.
That is an optional engine that maps proteins to genes (see [operating.md](operating.md)). Nothing
is wrong.

The `pride` line says the catalog holds no PRIDE record for the deposit. On a real instance,
`datarepo pride` fetches each deposit's record from PRIDE (its contacts and references). This
example's accession is made up, so skip it here.

Run the same command again. The catalog is reported `unchanged` and the site comes out
byte-identical, so a published copy can always be diffed against a regenerated one. When you host
the site, add `--base-url` (for the sitemap) and `--data-url` (for download links and a
[Croissant](https://mlcommons.org/croissant/) file, which machine-learning tools load). See
[site.md](site.md).

**Why the ids are what they are.** A bundle id hashes the version of the *ingest path* (`cs-1.7.0`),
so it moves only when ingestion itself changes. A catalog id also hashes the *program's* version, so
any new release of PXReprise gives a new catalog id from the same bundles. Rebuilding a catalog is
cheap; re-ingesting is not.

## 5. Ask it something

From the command line, in SQL:

```bash
datarepo query catalog.duckdb "SELECT dataset_id, n_psms_1pct, n_protein_groups_1pct, n_open_findings FROM dataset_overview"
```

```
dataset_id  n_psms_1pct  n_protein_groups_1pct  n_open_findings
----------  -----------  ---------------------  ---------------
PXD999999   58           3                      5
```

58 of the 60 PSMs pass 1% FDR. The other two are kept, not deleted: the bundle's `psms.parquet` holds
every match (PSMs stay in the bundle, not in the catalog), and views such as `peptidoforms_1pct` apply a
1% threshold for you.

Before you trust a number, read its dataset's findings, most serious first:

```bash
datarepo query catalog.duckdb "SELECT code, severity FROM findings ORDER BY CASE severity WHEN 'error' THEN 0 WHEN 'warning' THEN 1 ELSE 2 END, code"
```

```
code                      severity
------------------------  --------
low_id_rate               warning
no_design_file            warning
occupancy_not_stored      warning
sdrf_skeleton             warning
unresolved_modifications  warning
occupancy_decoy_groups    info
run_counts_missing        info
```

Add `message` to the column list to read each one in full. The [query cookbook](querying.md) has
real questions with the SQL that answers them, and a section on queries that look right and are
wrong.

## 6. Hand it to an agent

First check that the catalog opens:

```bash
datarepo mcp --catalog catalog.duckdb --check
```

```
catalog  catalog.duckdb
  id       d9088285e64810fa
  built    … by datarepo 1.3.0
  dataset  PXD999999           58 PSMs at 1%
  tools    datarepo_describe, datarepo_search, datarepo_sql
  empty    68 table(s) present with no rows
```

`68 table(s) present with no rows` is expected here. The schema has tables for data this small
example does not have (glycopeptides, age effects, GO annotation, Reactome pathways and KEGG gene links, orthology,
PRIDE records, TMT channels, DIA precursors, a search's account of its quantities, runs excluded from analysis,
differential abundance). They exist and are empty, and an agent is told so. An empty table is never a negative answer.

To register the catalog with [Claude Code](https://claude.com/claude-code):

```bash
datarepo mcp --catalog catalog.duckdb --install
```

```
added  datarepo in …/.claude.json
  command  …/datarepo/datarepo mcp --catalog …/example-instance/catalog.duckdb
  tools    datarepo_describe, datarepo_search, datarepo_sql
  restart Claude Code to pick it up
```

This records the `datarepo` program's path and the catalog's **absolute** path in your Claude Code
user configuration, under the server name `datarepo`. That file is `~/.claude.json`
(`C:\Users\<you>\.claude.json` on Windows), the path `doctor` printed.
Restart Claude Code to pick it up. Because the program's path is recorded, keep the unpacked
`datarepo` folder where it is, or run `--install --force` again after moving it. `--list` shows what
is registered, and [mcp.md](mcp.md) covers other clients and removing an entry.

The agent gets three tools:
- `describe`: what is here, and what each column means;
- `search`: find a protein, gene or dataset;
- `sql`: read-only SQL.

Every answer carries the `catalog_id` it came from. When a query reads an empty table, the answer
says so, so "nothing was delivered" is never mistaken for "the answer is no".

## Where next

| You want to | Read |
|---|---|
| load your own MetaMorpheus searches | [operating.md](operating.md), then [ingest.md](ingest.md) |
| deliver model results (age effects, curated sample metadata) | [study.md](study.md) |
| know every command and flag | [cli.md](cli.md) |
| query well, and avoid confident wrong answers | [querying.md](querying.md), [limitations.md](limitations.md) |
| understand the design | [architecture.md](architecture.md), [schema/core.md](schema/core.md) |
