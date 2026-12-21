# Changelog

All notable changes to the dataRepo **software and schema**. Data releases are versioned separately by
each instance. Format: [Keep a Changelog](https://keepachangelog.com/en/1.1.0/). Versions follow
[Semantic Versioning](https://semver.org/). Until 1.0, minor versions may break the schema.

## [1.5.0] - 2026-11-26, released as part of PXReprise 1.0.0

datarepo's own version line ends here (decision 0073): this section shipped in PXReprise 1.0.0, under that version, with
schema 0.0.17 and ingest path `cs-1.5.0`. Its items were written while it was unreleased, and 0.0.17's content moved
after the 2026-11-12 re-ingest trial measured below: the 1% rule became the search's own identification filter, at or
below 0.01 (`cs-1.5.0`, PXReprise's CHANGELOG). So that trial's counts and timing describe an earlier 0.0.17, and a
bundle written by such a pre-release build must not be mixed into a 1.0.0 store: it carries the same schema number. Later
changes are in PXReprise's CHANGELOG.

**One new ingest path, `cs-1.3.0`, and schema 0.0.17, so an instance re-ingests once.** Fragment ions are in every
bundle, each search's own confidence rule decides what passes 1%, and PRIDE's records are served beside the bundles. Built
against mzLib 1.0.598. The catalog format is 17 and the aging study layer 0.7.0. A catalog refuses to mix 0.0.16 and
0.0.17 bundles or engine artefacts, so an instance keeps serving its last 1.4.x catalog until the whole store is
re-ingested and every engine run again. On aging's store that is **6 h 14 min of ingest** at three at a time (192 of 197
deposits; the other five are refused, below), about 7 h with the engines and the first build, and every difference from
the 1.4.5 catalog is explained (`results/reingest_150_2026-11-12/`). No re-search is needed, except for a multiplex
search by MetaMorpheus 1.1.13 or earlier.

### Added (ingest, `cs-1.3.0`)
- **`split_reason: tissue`** (PXReprise, 2026-11-15): a deposit whose runs come from different tissues, each searched on
  its own (a group may also be one sex: one TMT plex per tissue and sex, as in PXD067637 and its two sisters). The fifth
  reason; any other value is still refused. Not content, so no bundle id moves.
- **`split_reason: plex`** (PXReprise, 2026-11-20, aging PXR-A214): a deposit of many isobaric plexes of one design,
  searched one plex (or set of plexes) at a time because it is too large to search whole (PXD011967: twenty TMT6 sets,
  1.9 TB). Calling it `tissue` would be untrue. The sixth reason; not content, so no bundle id moves.
- **`peptidoform_ions`**: the six `Matched Ion *` columns of the best PSM of each peptidoform, verbatim, with
  `selected_by`, for the peptidoforms that pass the search's confidence rule (below). Contaminants are left out, as
  `peptidoforms_1pct` leaves them, and an ambiguous row is kept under its first option, whose ions MetaMorpheus writes. A
  bundle with no passing peptidoform writes none and still builds. On aging's store: 8,407,167 rows, 2.7 GB.
- **Each search's confidence rule, recorded at ingest.** `datasets.confidence_rule` is `pep_q_value` where the search
  computed PEP and `q_value_notch` where it did not (mzLib's `QuantifiedPsmRule`, decided from target PSMs), and
  `peptidoforms.best_pep_q_value` is new. A value passes when strictly below 0.01. Two findings: `confidence_rule_fallback`
  (no PEP trained) and `confidence_rule_fewer_peptides` (the rule passes fewer peptidoforms than the q-value would).
- **Per-run counts from PXReprise's QC payload.** `metrics` rows `psms`, `peptides` and `protein_groups` per run, as
  `*_1pct_whole_search` with `source = 'qc_payload.json'`, read only from a payload stage whose record names the bundle's
  search by sha256. results.txt's own per-run rows now cite `aging:DEF-*-1PCT-RUN`. An info finding,
  `run_counts_missing`, names any per-run count results.txt did not write and where it is; four `qc_payload_*` findings
  name what a payload left out.
- **TMT and iTRAQ channels.** `assays.plex`, `assays.design_sample_type` (the design's `Sample Type`, verbatim) and
  `runs.reporter_level` (from the QC report's `sps_ms3`). **An `empty` channel is an assay with its values and no sample**,
  so `assays.sample_id` can be NULL. Isobaric reader 4.
- **`table_sha256` in `bundle.json`**, one sha256 per table file, and **`datarepo verify`**, which re-hashes a bundle's
  tables and copied sources on demand and names each changed, missing or extra file. A bundle with no table checksums is
  reported not verified, never passed.

### Changed (ingest, `cs-1.3.0`)
- **mzLib 1.0.598 moves some peptidoform keys.** A modification UniProt names, which mzLib now links to Unimod
  (#1416, #1524), is keyed by its Unimod accession in place of a mass tag: 69 of 64,731 keys in PXD011740, 967 of
  360,551 in PXD034564. Where a search wrote one peptide both ways, the two keys merge (one key each in four of aging's
  deposits). `unresolved_modifications` no longer fires on 15 of aging's MetaMorpheus 1.1.14 deposits.
- **A multiplex search by MetaMorpheus 1.1.13 or earlier, or of unknown release, is refused** (MetaMorpheus #2941, fixed
  in 1.1.14): re-search it. This replaces the `isobaric_peptide_q_psm_level` warning and the build's #2941 exception.
- `samples.condition` is described as what it holds (the disease's name from `characteristics[disease]`, nothing else),
  `sample_characteristics.source` is described anew, and `runs.fraction_source` lists `community sdrf`.

### Removed
- `psms.matched_ion_series` and `psms.matched_ion_count`. They were never filled; the ions are in `peptidoform_ions`.

### Added (catalog, format 17)
- **`peptidoforms_1pct` follows each search's recorded rule**, with `dataset_overview.confidence_rule` beside
  `n_peptidoforms_1pct`. A NULL value or a rule the view does not name passes nothing. It is not the producer's peptide
  count. The reconciliation and `metrics` stay on the q-value rule. On aging's store: 6,714,143 rows become 8,407,134.
- **PRIDE records.** `datarepo pride --store <store> [PXD...]` keeps each deposit's PRIDE record beside the bundles
  (`<store>/_companion/pride/`), add-only. `build` reads the newest per deposit and fetches nothing. Tables
  `deposit_records`, `deposit_contacts` (PRIDE's fields as published, e-mail included) and `deposit_references`, and the
  view `shared_raw_files` (runs whose raw file appears more than once). Each record's sha256 is in the catalog id. `build`
  prints a `pride` line counting the deposits with a record.
- **`isobaric_channels`** (each channel's plex, sample and role) and **`dataset_overview.quant_scale`**
  (`label_free_apex`, `reporter_ms2`, `reporter_ms3`; `reporter_level_mixed` or `reporter_level_not_recorded`, never a
  guess).
- **aging study layer 0.7.0:** `method_scope` in `age_effect_meta`'s key, `method_term_ids`, and
  `age_effect_method_terms`, one row per (isobaric dataset, response). A study bundle written at 0.6.0 is refused by the
  build until `datarepo study` writes it again.
- **Orthology in the catalog: "every ortholog of protein X" is one query.** The registered orthology snapshot is copied,
  through its own `views.sql`, into `orthology_species`, `orthology_genes`, `gene_orthologs` (every ortholog row of every
  species pair, in both directions; paralogs never) and `gene_ortholog_status` (each gene's one status in each other
  species), in both layouts. `protein_orthologs` joins every target accession with a gene resolution to its orthologs
  in each other species and to the accessions resolving to them, with a `status` on every row, so an accession with no
  ortholog says why (`no_gene`, `no_edge_in_shared_tree`, `tree_lacks_target_species`, `not_in_any_tree`). `no_gene` is
  decided per accession: a gene only Ensembl's xref links answers it (logs 023). Each row carries the view columns of
  `logs:DEF-GENE-RESOLUTION` for the accession and for its partner (`resolution_source`, `resolution_xref_agreement`,
  `resolution_xref_agrees`, `partner_resolution_source`, `partner_xref_agreement`, `partner_xref_agrees`), so a reader
  applies the search database's view or v2's default one, and `gene_resolution_definition_id` beside
  `orthology_definition_id`. The five tables are in every catalog, empty without a snapshot. The build fails if the
  status counts differ from the registration's, an accession lacks a row for some species or is both `no_gene` and
  answered through a gene, a resolved gene is not in the snapshot's gene set, or a snapshot file does not hash to what
  the registration recorded. On aging's 192 re-ingested deposits (human, mouse and rat): 200,649 genes, 171,792 ortholog
  rows, 401,298 statuses and 180,930 `protein_orthologs` rows for 64,198 accessions, about 9 s of a folder build; one
  protein's orthologs answer in about 0.1 s.
- **GO is no longer stored per bundle: once per database file and per release, joined by the catalog** (go's agreed
  shape: go 012, dataRepo 028, mzLib #1497). New tables, copied from go's three engines (below) in both layouts and empty
  when nothing is served: `go_terms` and `go_closure` (the go.obo's terms and `is_a`/`part_of` closure),
  `go_term_categories` (the map's categories over every term), `go_accession_terms` (each searched target database
  file's entries and their direct GO terms, all aspects, once per file) and `go_group_members` (which database entry each
  member of a search's groups takes). `protein_localizations`, `organelle_term_categories` and `annotation_sources` keep
  their columns and their rows and are derived at build (`catalog_tables.kind` `derived`): go's
  `go:DEF-GROUP-GO-ANNOTATION v1`, computed from the stored tables, so the definition keeps its id. The build reproduces
  go's fixture `go-view-v1-a83d1c63` row for row and `go.annotate_groups`' rows for a search, and gives an isoform with no
  GO of its own its entry's terms when the two are in different database files, as the annotator over all a search's
  files did. New `go_group_status`: every non-decoy group once with go's status (`annotated`, `contaminant`, `no_entry`,
  `no_go_terms`), so a group with no localization says why; go's five header counters are counts there at
  `q_value <= 0.01`. The build fails if a member of a served search has no `go_group_members` row (dataRepo 028), a
  member's entry is not in the search's databases, a database term is not in the release, or an artefact used another
  go.obo (GO-D9). A search without its artefacts is named in three `engine-coverage` notes and served no GO.
- **Reactome pathways and KEGG gene links, once per database file and per release, joined by the catalog** (kegg's
  `kegg:DEF-REACTOME-MEMBERSHIP v1`, mzLib #1536, #1537 and #1576, in 1.0.598; GO's shape, kegg 010). New tables, copied
  from kegg's two engines (below) in both layouts and empty when nothing is served: `reactome_pathways`,
  `reactome_hierarchy` and `reactome_ancestors` (one Reactome release; `in_disease` marks Disease and everything under
  it), `reactome_membership` (each searched target database file's entries and the lowest-level pathways UniProt lists on
  them, isoform-scoped where UniProt says so, once per file), `reactome_species` (each file's species codes) and
  `kegg_gene_links` (KEGG GENES ids for link-outs only; no KEGG content). Derived at build, over every file a search read:
  `protein_reactome` (each member of each search's non-decoy groups and each pathway it takes, or one row with its status:
  `no_reference`, `species_not_covered`, `no_entry`), `reactome_group_status` (every group once, on kegg's ladder
  `annotated > contaminant > no_entry > species_not_covered > no_reference`) and `reactome_group_pathways` (each group's
  pathways with `members_in_pathway` of `members`); a search's `annotation_sources` row is owned by `kegg`. The
  definition's two set-wide rules, an organism's Reactome code and an isoform's inheritance of its entry's pathways, are
  applied at build across the search's files, so the rows are mzLib's over the whole set: the build reproduces mzLib's
  hand-written expectation row for row with the set as one file or split over three. The build fails if a member of a
  served search has no status, a member's entry is not in its search's files, an organism has two Reactome codes (dataRepo
  KEGG-D6), or the per-file artefacts cannot give a search's rows exactly (two corner cases no UniProt proteome has); a
  pathway id the release lacks reads `not_in_release` and is counted per file. A search without its artefacts is named in
  three `engine-coverage` notes and served no Reactome.

### Changed (engines)
- **`logs.resolve_genes` writes `logs:DEF-GENE-RESOLUTION v2`**, on every row, in `run.json` and in the artefact id,
  with the new column `gene_resolutions.ensembl_xref_agreement` (`agrees`, `silent` or `disagrees`, from mzLib's
  resolver). A resolver that writes no such column is refused.
- **go's three engines replace `go.annotate_groups`,** which `datarepo run` now refuses, naming them; the catalog never
  serves its artefacts. `go.categorize_terms --input ontology=... --input category_map=...` (no accession; once per
  go.obo and map), `go.annotate_databases <PXD...> --input ontology=...` (one artefact per searched target database
  file, `go:DEF-ACCESSION-GO-ANNOTATION v1`) and `go.resolve_members <PXD...>` (one per search; no GO). Each writes
  mzLib's own file, reads it back with mzLib's reader as acceptance, and records its sha256 and row count in `run.json`
  (`files`); as `go_annotation.tsv` was (G110), the file is then dropped, all but the small `go_category.tsv`, which
  `go.annotate_groups` kept too. On six of aging's deposits that leaves 7.1 MB of artefacts where the files would have
  added 89 MB (a human proteome's database artefact: 0.84 MB, where its file alone was 13.6 MB). A new go.obo re-runs the first two, a new map only the
  first, a new dataset only what its files lack.
- **kegg's two engines, new:** `kegg.reactome_release --input pathways=<ReactomePathways.txt> --input
  relation=<ReactomePathwaysRelation.txt>` (no accession; once per release, and only a release this datarepo lists by
  its two files' sha256s: release 96, the one UniProt 2026_03 cites) and `kegg.reactome_membership <PXD...>` (no
  `--input`; one artefact per searched target database file, as `go.annotate_databases`). Both run under
  `kegg:DEF-REACTOME-MEMBERSHIP v1`, write mzLib's own files, read them back with mzLib's readers as acceptance, record
  each file's sha256 and row count in `run.json`, and keep only the Parquet. The membership artefact also records the
  file's species codes and how many references its species check dropped, which the build's exactness check reads, and
  UniProt's CC BY 4.0 attribution; the release artefact, Reactome's citation (CC0). Which entry each member takes is
  `go.resolve_members`', so Reactome needs that engine run too, even where no GO is served.

### Upgrading
- Re-ingest every dataset. Then run every engine again over every re-ingested dataset: `logs.register_orthology`,
  `logs.resolve_genes` for each species over all of that species' datasets, and go's three (`go.categorize_terms`
  once, `go.annotate_databases` and `go.resolve_members` over every dataset), in place of `go.annotate_groups`; to serve
  Reactome, `kegg.reactome_release` once and `kegg.reactome_membership` over every dataset. Neither needs a re-ingest of
  its own: the engines read each bundle's recorded files. Run `datarepo pride` for the PRIDE tables and
  `datarepo study` for an aging study bundle. Then build. The old `go.annotate_groups` artefacts may be removed from
  `<store>/_engine/`; the build counts any left and never serves them.
- **Read the build's `note` lines before serving the catalog.** On aging's store, a replay of each old gene artefact for
  the datasets it was first requested for left two databases unresolved, and six deposits lost almost all their gene
  names. The build passed every check and said so only in a `logs.resolve_genes coverage` note.

### Known limits
- **Sample sheets are not in this release.** Keeping every SDRF made for a deposit beside its bundle, and the search's own
  SDRF in it, ships in the next release.
- **go's annotation still skips isobaric deposits.** `go.resolve_members` reads only `AllQuantifiedProteinGroups.tsv`;
  reading an isobaric search's `AllProteinGroups.tsv` waits on go's definition and follows in a later release.
- **GO's derived tables are materialised in a folder catalog too,** as the orthology tables are; on aging's store
  `protein_localizations` was 16.8 million rows in 1.4.5. Per-deposit derived files for them, as `protein_datasets` has,
  would follow if the catalog file grows too large.

## [1.4.5] - 2026-11-09

**No row moves and no bundle id moves.** The ingest path stays `cs-1.2.0` and the schema 0.0.16; the catalog format goes
to 16, so every catalog id moves and a catalog folder derives each deposit's rows once more. Nothing needs re-ingesting:
swap the binary and build. From PXReprise's PXR-R32 (our 093) and their 105.

### Added (catalog): split deposits
A deposit searched in parts has one dataset per part, keyed `<accession>-<group>` (G95, schema 0.0.16). Such a key
already ingested and built; 1.4.5 serves it as one deposit.
- **`split_reason`**, a manifest field: `species`, `enrichment`, `label` or `chemistry`. Any other value is refused, and
  so is one on a key with no group. It is not content, so no bundle id moves. It reaches `dataset_annotations` and the
  catalog id at build.
- **`dataset_overview.accession`, `split_group` and `split_reason`.** `accession` is the deposit each dataset was searched
  from: the id itself, or the part before the `-`.
- **`deposits`**, one row per accession: its datasets, groups, reasons and runs.
- **`protein_index.n_datasets`, `n_datasets_1pct`, `n_datasets_contaminant` and `peptide_index.n_datasets` count
  deposits.** The parts of one split count once; `dataset_ids` still lists each part. Nothing is split today, so no value
  changes.
- **The census is matched by accession.** A deposit served in parts is held, with one `dataset_candidates` row per part.
- **`build` refuses a deposit served both whole and in parts** (a `split` check, before anything is staged). It passes
  with the number of split deposits served.
- **The site** links PRIDE by the accession, counts deposits on the front page, `llms.txt` and the figures of merit,
  writes `datasets/<accession>.html` for a split deposit (the address it had while searched whole), and has each part's
  page name its deposit and its other parts. `datasets.json` gains `split_deposits`. With no split every page reads as it
  did; each dataset's JSON, and its `datasets.json` entry, gains `accession`, `split_group` and `split_reason`.
- **The MCP server's `describe`** names each dataset's deposit when the catalog serves a split.

## [1.4.4] - 2026-11-07

**No row moves and no bundle id moves.** The ingest path stays `cs-1.2.0`, the schema 0.0.16 and the catalog format 15.
Nothing needs re-ingesting: swap the binary, and restart anything serving a catalog through `datarepo mcp`.

### Security (MCP server)
- **A client of a catalog folder could write files under the store, from 1.3.5 on.** `allowed_directories` lets DuckDB write
  where it lets it read, and the sandbox judged a statement by its kind. An independent review of `feat/ai-contributions`
  found the first route, and sweeping DuckDB's functions found the rest. All were measured on 1.4.3 against a scratch store:
  - `EXPLAIN ANALYZE` runs what it wraps. Its kind is EXPLAIN, and wrapping a `COPY` replaced a served table. The catalog id
    did not move, and a rebuild passed every check.
  - `SELECT * FROM enable_profiling(...)` overwrote a bundle's `bundle.json`, and the next `datarepo build` crashed.
    `enable_logging` wrote log files to a folder the client chose.
- **A client could put invented rows in front of a served table, on any catalog.** `EXPLAIN ANALYZE CREATE TEMP TABLE` made a
  table of a served table's name, and `tables_touched` then certified the real table's row count beside those rows (D20).
- **`lock_configuration` does not stop a `PRAGMA` changing the session** (`PRAGMA disable_optimizer` ran).
- **The fix is an allow-list.** An `EXPLAIN` takes one `SELECT`. A table function, table macro or `PRAGMA` runs only if it is
  on a list of those that read, and `write_log` is refused. `query()` takes one plain string, which is checked as a statement
  of its own. A statement that cannot be read is refused. A test fails on any function DuckDB adds until it is put on a list.
- **What it costs a reader:** `EXPLAIN (option list)`, `EXPLAIN VERBOSE` and a comment before `EXPLAIN` or `ANALYZE` are
  refused, with a sentence saying what to send, and so is `query()` given anything but one plain string. Every other way of
  asking still answers, and the parity tests against 0.32.0's answers pass unchanged.
- **The sandbox is still not a boundary for a public, no-login endpoint.** `docs/mcp.md` keeps that as stage two.

### Fixed (docs)
- `docs/build.md` said DuckDB refuses a write from `datarepo query`. It refuses a change to the catalog; with `--limit 0` a
  `COPY ... TO` runs. That command is the operator's own shell, not a sandbox.

## [1.4.3] - 2026-11-05

**No row moves and no bundle id moves.** The ingest path stays `cs-1.2.0`, the schema 0.0.16 and the catalog format 15.
Nothing needs re-ingesting: swap the binary, and a deposit that failed for this reason can now be delivered.

### Fixed (ingest)
- **A table of any size can be read** (PXReprise PXR-R48). `ReadTsv` read a whole file into one array and decoded it into
  one string, so a table past .NET's longest string (1,073,741,791 characters) failed with `OutOfMemoryException` whatever
  memory was free. PXD025315's 1.49 GB `AllQuantifiedPeaks.tsv` was the first to cross. `TsvReader` now reads one row at a
  time; `ReadTsv` is built on it, so every table read that way loses the limit, and the peak table is never held whole.
- Measured on real peak tables, the old reader against the new: PXD034590 (864 MB) 67 s and 7.5 GB against 10 s and 0.8 GB,
  with the same index; PXD025315 (1.49 GB) out of memory against 13 s and 1.2 GB.
- Proven identical, so no version moves (D26). PXD017944, PXD018999 and PXD034590, re-ingested into a scratch store, gave
  their served bundle ids and byte-identical tables. A test holds the old reader as the oracle against the new one on every
  kind of input, 5,000 random tables among them. PXD025315 ingests as `3d76e6ec83ecc5a1`.

## [1.4.2] - 2026-11-03

**Only isobaric bundles move.** The ingest path stays `cs-1.2.0`, the schema 0.0.16 and the catalog format 15. The
isobaric reader goes to version 3, which is declared into isobaric bundles alone, so every label-free bundle keeps its
id (measured: the tutorial's `004f8de1881cec43`, PXD017944's `3cd52dd1b39472d8`). From QuantProject 071 (their answers
to DATAREPO-D12 and D13) and 073 (v3.22's correction). Version 2 was pushed on this branch and never released.

### Changed (ingest, isobaric only)
- **`DEF-TMT-PEP` and `DEF-TMT-PROT` are copied at QuantProject's v3.22** (DATA-DEFINITIONS.md at `9478315`): v3.10's
  text, with v3.19's "which spectral matches enter" (the TMT-only rule of MetaMorpheus #2940; #1463's one peptide per
  sequence, settled) and v3.14's `DEF-TMT-*` amendment (#1463, #2929, #1504), whose last bullet is replaced by v3.22's:
  only the combined `AllPeptides.psmtsv` is PSM-level; each per-file `_Peptides.psmtsv` is peptide-level, per file.
- **New finding `isobaric_peptide_q_psm_level`** on a multiplex search by MetaMorpheus up to 1.1.13 (or of unknown
  release). Such a search writes its combined `AllPeptides.psmtsv` with each peptide's best PSM's PSM-level q-values
  (MetaMorpheus #2941, open), so `peptidoforms.best_q_value` and `best_q_value_notch` are PSM-level there and
  `peptidoforms_1pct` is a PSM-level filter. The values are stored as written; the two columns' descriptions say so.
- Measured on the three isobaric deposits aging serves (re-ingested into a scratch store from aging's search folders):
  PXD034564 `b0cab7e13c179b64` -> `ff841cc55ccccb31`, PXD043296 `85d48996d238fe25` -> `eb5e98c7e6ccd75c`, PXD051031
  `8804bb3780600f01` -> `fccf50e5513f38f7`. Only the `isobaric_reader` declaration differs among the sources, and every
  table is equal but `definitions` (the two texts) and `findings` (the new one).

### Fixed (schema descriptions; no row moves)
- **`psms.matched_ion_series` and `matched_ion_count` say they are not filled.** Their descriptions claimed the
  producer's fragment list, verbatim, and every bundle has them null (630,113,342 PSMs in aging's 513 bundles; PXReprise
  082, PXR-R44). Storing fragment ions is planned separately.

### Changed (build)
- **The isobaric peptide count check is explained by MetaMorpheus #2941** (QuantProject 071, DATAREPO-D12). For an
  isobaric search by MetaMorpheus up to 1.1.13, `peptidoforms_target_1pct` compares a PSM-level count with
  `results.txt`'s peptide-level one, so a difference is `explained` with no bound, and `basis` names #2941. A later
  release is judged as before. This holds for isobaric bundles written by 1.4.1 too, with no re-ingest.

## [1.4.1] - 2026-11-01

**No whole-store re-ingest.** The ingest path stays `cs-1.2.0` and the schema 0.0.16; the catalog format is 15. Two
kinds of bundle are new: those written from a search folder moved after it ran (eleven of aging's, under Fixed below),
and TMT and iTRAQ searches, which ingest as isobaric for the first time. Every other bundle keeps its id. The first
folder publish recomputes each deposit's derived rows once.

### Added (ingest)
- **TMT and iTRAQ searches ingest** (G105; QuantProject DATAREPO-D8, `DEF-TMT-*`; PXReprise PXR-R42). For a search that
  wrote MetaMorpheus 1.1.13's `PeptideQuantification.tsv` / `ProteinGroupQuantification.tsv`:
  - one assay per (file, channel) of the search's `TmtDesign.txt`, `<run_id>:TMT126`, on the SDRF sample that names that
    file and label, or else on the design's own sample (PRIDE's `TMT131` is TMT10's `131N`; QuantProject 068, D11);
  - `quant_values` under `QuantProject:DEF-TMT-PEP` and `DEF-TMT-PROT` (v3.10, copied), each column placed by its
    `{sample name}_{file}_{channel}` label and never by position, `-calib`/`-averaged` stripped to reach the run, a 0
    stored as no row;
  - protein groups from `AllProteinGroups.tsv`, with their q-values, so `protein_groups_1pct` is the 1% view;
  - `RawQuantification.tsv` copied verbatim into `sources/`, with no rows (DATAREPO-D9);
  - findings for unlabelled peptides (QuantProject 066 rule 4), files searched uncalibrated, reference channels, and
    every row left out; `bundle.json` gains an `isobaric` block.
  - The entry must say `labelling: TMT` (or `iTRAQ`) and `labelling_plex`; otherwise the ingest is refused.
  - An isobaric bundle declares the isobaric reader's version into its id (`isobaric_reader`), so a later change to it
    moves isobaric bundles alone.
  - Measured on PXReprise's trial of PXD034564 (TMT10, 32 files, `tmt-dda@2`): 320 assays, 7,327 groups (6,466 at 1%,
    equal to `results.txt`), every non-zero cell stored (528,137 peptide and 374,320 protein values; 8,000 cells checked
    against the file, none differ). Its peptidoform count at 1% is still 923 above `results.txt` (DATAREPO-D10, open).

### Added (build)
- **`dataset_overview.unique_peptides_scope`** (aging AGING-R1, QuantProject 064): what `protein_groups.unique_peptides`
  and `shared_peptides` count in that dataset. `database` for a search by MetaMorpheus before 1.1.13 (no other protein
  in the searched databases has the peptide), `protein_group` from 1.1.13 (no other protein group has it; MetaMorpheus
  #2899/#2916, QuantProject DEF-PROT-UNIQUE). NULL for another engine or an unreadable version. Derived from
  `datasets.search_engine_version`, so no re-ingest. The two columns' descriptions say so. **Never compare, pool or
  threshold the counts across datasets of different scope.** aging's store has served `protein_group` datasets since
  2026-10-29 (PXD045861 first, then PXD061654), beside `database` ones.

### Fixed (ingest)
- **A search folder moved after it ran keeps its task files.** The ingest finds the MetaMorpheus task files at the
  paths the search's provenance recorded. PXReprise keeps a replaced search as `<accession>.superseded-<stamp>`, where
  those paths no longer exist, and the files were skipped without a word. Eleven of aging's served bundles (re-ingested
  from such folders in the 1.4.0 swap) kept no task file, so they had no `search_modifications_declared` rows and no
  target/contaminant rule. Now a missing task file is looked for under the entry's own search folder (`tasks/<name>`)
  and taken only when its sha256 is the recorded one. One still not found gives a `task_files_missing` finding.
  - **Only those bundles move.** The found files become hashed sources, so their bundle ids change, and every other
    bundle's id stays (measured: PXD017944 `3cd52dd1b39472d8` unchanged).
  - **On PXD032040:** 63 declared modifications where there were none. With the search's target/contaminant rule
    known, 14 proteins (P01008, keratins) are no longer labelled contaminant, 40 occupancy entries are placed (3 more
    sites, 20 more occupancy rows), and the `contaminant_label_unresolved` finding goes. The ingest path stays
    `cs-1.2.0`: rows change only where the hashed inputs do.

### Changed (engines, ptmQtl)
- **One site under several accessions is one site** (ptmQtl DEFINITIONS S5, their D70; our DATAREPO-P36). Within a
  deposit, sites with the same modification and identical cells in every run (state, modified and covering intensity,
  fraction), at least one with a modified intensity, are merged under the ordinal-first key, as ptmQtl's runner does.
  `run.json` counts them. Both `site_pairs` and `site_traits` read the merged sites. On PXD017944: 465 type A pairs
  where 496 counted the shared sites apart.
- **S2c's gate** (ptmQtl D60). S2c is defined only for a protease that cuts after K or R (trypsin, trypsin|P,
  StcE-trypsin: K and R; Lys-C|P: K; Arg-C: R), on a residue it cuts after, in a fully specific search. Elsewhere the
  deposit is refused, never guessed. It lifts, leaving only the five acyl amides mzLib's list misses, for MetaMorpheus
  1.1.13 or later with `RespectCleavageBlockingModifications = true` in every task. All read from the bundle's own task
  files. `run.json`'s rules record `s2c_gate`. On aging's 179 served bundles: 167 trypsin and fully specific (applies),
  1 lifted (PXD045861), and 11 with no task file (refused until re-ingested with the fix above).

### Changed (runner)
- **A `go.annotate_groups` artefact no longer keeps `go_annotation.tsv`** (G110). The engine still writes it through
  mzLib and reads it back as acceptance; its sha256 stays in `run.json` (`annotation_file_sha256`). Nothing read the
  copy (~128 MB a run; aging's 269 copies, 34.2 GB, were deleted on 2026-10-25 with every catalog table equal). The rows
  are unchanged, so `RunnerVersion` stays 1: an existing artefact keeps its id and is not re-run, and a new one is
  simply smaller.

### Changed (build)
- **Reconciliation is judged at build** (aging DATAREPO-86, option a). Each check of each bundle is compared with the
  bound the producer's own file format leaves, computed from the bundle's stored rows. A difference inside the bound
  is `explained`, not failed. New catalog table `catalog_reconciliation` (observed, expected, the ingest's recorded
  numbers, the bound, its basis, a status). `catalog_bundles.reconciliation_failed` names only unexplained checks, and
  the new `reconciliation_explained` names the rest. On aging's store all 140 PSM and 20 peptidoform differences
  are inside the bound (`results/reconciliation_bound_2026-10-30/`). The peptidoform bound is an estimate, wider than
  the exact one, because the bundle keeps no peptide file. A protein-group count one short of the producer's, where the
  ingest dropped an exact duplicate group row, is explained the same way (PXD027971, aging 122 c: MetaMorpheus 1.1.11
  wrote `A0A0G2JZW2|D4A2S8` twice and counted both; #2923 in 1.1.13 stops it).
- **The PSM count is recounted from `psms.parquet`**, which reads an entrapment target (`ET`, `T|ET`) as a target
  (aging DATAREPO-87). The ingest's own count tested the label for equality with `T`; no stored bundle has an
  entrapment label, and the recount equals the ingest's count on all 179 of aging's bundles.
- A folder catalog keeps each deposit's reconciliation terms in its derived directory, so the derivation id moves and
  every deposit's derived rows are computed once more on the first 1.4.1 publish.

## [1.4.0] - 2026-10-28

**One new ingest path, `cs-1.2.0`, and schema 0.0.16, so an instance re-ingests once; and ptmQtl's engines.** Built
against mzLib 1.0.595, which carries #1430 and #1446. The catalog format is 14. A catalog refuses to mix `cs-1.1.0`
(schema 0.0.15) and `cs-1.2.0` (0.0.16) bundles, so an instance keeps serving its last 1.3.x catalog until the whole
store is re-ingested. On aging's store that is **5.0 h of wall time** at three ingests at a time (168 of 171 deposits,
every row difference explained: `results/reingest_140_2026-10-20/`). No re-search is needed.

**The first release that ingests a search from MetaMorpheus 1.1.13 or later.** From MetaMorpheus #2917 (in 1.1.13),
`AllQuantifiedPeptides.tsv` can hold `|`-joined rows. datarepo 1.3.6 refuses such a bundle (`quant_values.feature_id
(peptidoform) -> peptidoforms.peptidoform_id: ... no matching row`, PXReprise 066); 1.4.0 ingests it (DATAREPO-D7,
below).

### Added (ingest, `cs-1.2.0`)
- **Pooled assays** (PXR-R23, QuantProject DATAREPO-D4/D6). A design sample of several files whose files are exactly
  one SDRF sample's becomes an assay of `assay_kind = 'design_sample'` (`<dataset_id>:design:<label>`, NULL `run_id`).
  New table `assay_runs` lists the files it pools, with the design's fraction and technical replicate. Its protein-group
  values and its occupancy are stored against it; 1.3.x withheld them (on aging's store, 908,303 protein-group values
  and 49,893 occupancy rows in 9 deposits). Peptide and PSM values stay per file. Otherwise the sample's values are not
  stored, and a `sample_quant_not_stored` finding says why. **Count runs with `assay_kind = 'run'`.**
- **`assays.design_label`**: MetaMorpheus's `{condition}_{biorep}` label for every assay placed through the design.
- **`ptm_sites.sequence_window`** (ptmQtl DATAREPO-P30): 15 residues centred on the site, from the accession's own
  searched sequence, `_` past either end. Two sites are the same place across accessions or deposits only where their
  windows agree.
- **Split-search keys** (G95): a deposit searched in several parts has one dataset per search, `<accession>-<group>`.
  A USI still names the bare accession.
- **`operator_sdrf`** in a manifest entry (G107, PXR-R22): the instance owner's curated SDRF, read for characteristics
  only, in place of any other. Its source names must group the searched files exactly as the search's design does, or
  the ingest is refused. Its bytes are in the bundle id and its path is not. `dataset_annotations` carries it.
- **`proteins.source_db`** names a non-UniProt target entry's source (`ensembl` for aging's Ensembl-only isoforms,
  DATAREPO-84), with its own taxon. Bundles before 1.4.0 say `uniprot` for every target.
- **`massive dataset record`** is a source word sdrf writes (G104 a; schema description only).

### Changed (ingest, `cs-1.2.0`)
- **Modification accessions and masses come from mzLib's own loaders** (G26), loading the searching install's
  `Mods/`, `ptmlist.txt` (with PSI-MOD formal charges) and `unimod.xml` in MetaMorpheus's order, by exact token. No
  accession is lost. **Ten modification tokens change their ProForma**, so their peptidoform keys move (12,551 keys on
  PXD011740): `Nethylmaleimide on C`, `NEM:2H(5)` and `Nethylmaleimide+water` gain UNIMOD accessions; Hydroxybutyrylation
  on K, GG on K (1.1.11's install), S-(2,3-dicarboxypropyl)cysteine and NBF go from `[Info:...]` to a mass;
  O-(2-cholinephosphoryl)serine and N,N,N-trimethylserine lose UniProt's extra proton. Details in `docs/ingest.md`.
- **The SDRF read is the one the search used** (PXR-R22): `operator_sdrf` when named; else the SDRF the search's design
  came from, only if its sha256 is the one the search recorded (an edited file is refused by name); else the deposit's
  own, as before. `bundle.json` says which under `sdrf`.
- **SDRF rows that disagree within one source name give no value** and an `sdrf_conflicting_rows` finding, never the
  first row's (G106; PXD012307).
- **Sites and occupancy are placed only against the copy of an accession the search kept** (G101), by its
  `TCAmbiguity`. The contaminant panel's older keratins O76011 and P19013 are no longer placed twice (375 fewer
  `ptm_sites` rows in 28 deposits on aging's store); where nothing says which copy was searched, the pairs count as
  `ambiguous_sequence` in `unplaced_ptm_sites`.
- **A UniProt XML is read in any namespace**, as mzLib's loader reads it, and a database that reads as empty is refused
  (PXR-R12).
- **mzLib 1.0.593 -> 1.0.595.** Moves no ingested row (measured on PXD022180 and PXD011740).

### Added (engines and catalog)
- **`datarepo run ptmqtl.site_pairs | ptmqtl.pool_pairs | ptmqtl.site_traits`** (ptmQtl 025; our 026, 031). These
  apply `ptmQtl:DEF-PTM-PAIR v2` and `ptmQtl:DEF-SITE-TRAIT v1` through mzLib only. They follow ptmQtl's DEFINITIONS.md
  as of 2026-10-20 (G99, `design/PTMQTL_ENGINE.md`):
  - S7's quantified-PSM rule (mzLib `QuantifiedPsmRule`);
  - S2c, S2d and S2e's artefact sites, listed in each artefact's `excluded_sites.tsv`. S2c's blocking modifications are
    mzLib's own (`Modification.BlocksCleavage`, #1119) plus five lysine acyl amides of ptmQtl's (their D59). S2e
    leaves out a methyl-K/R site whose PSMs mostly also carry a carbamyl (carbamidomethyl written as two; their D58);
  - S3b's sample types;
  - pooled fraction samples (DATAREPO-P32);
  - the sequence-window check in pooling (D35).
  Each rule reproduces ptmQtl's own exclusion lists site for site on re-ingested bundles.
  - `site_pairs` gives same-molecule and co-varying pairs per search.
  - `pool_pairs` pools them per species, from the stored artefacts, whole proteomes only.
  - `site_traits` gives site-trait fits per search and trait.
  - Inputs, each hashed into every artefact:
    - `--input enrichment=<tsv>`: ptmQtl's capture list, `dataset`, `class`;
    - `--input capture_runs=<tsv>`: needed for a `capture_runs` deposit;
    - `--input cysteine=<tsv>`: S2d's deposits, `dataset`, `class` = `nem` / `cysteine_poor`, `reason`;
    - for `site_traits`, `--input traits=<tsv>`.
  - Each artefact records whether its search predates mzLib 1.0.592: such a search lacks protein N-termini after
    Met removal.
- **`build` loads them** into `ptm_pairs` and `trait_effects`.
  - Every ptmQtl row carries a new catalog column, `artefact_id`.
  - Pooled rows have NULL `dataset_id` and `bundle_id`.
  - One enrichment list per catalog; two artefacts for one slot are refused.
  - Every catalog gains one coverage check row.

### Changed
- **A localization-ambiguous peptide row is left out, not stored under its first site** (QuantProject DATAREPO-D7).
  MetaMorpheus #2917, in no release yet, writes such a row's `Sequence` as several full sequences joined by `|`. 0.32.0
  and `cs-1.1.0` keyed it on the first, which places the value on a site the search never decided. `cs-1.2.0` leaves
  it out and writes a `peptide_rows_localization_ambiguous` finding. No search ingested to date writes one (0 of
  5,605,461 peptide rows in aging's 172 searches), so no stored row moves. A MetaMorpheus 1.1.13 search does: 366
  such rows on PXD020688 (PXReprise's trial), which 1.3.6 refuses and 1.4.0 ingests with the finding.

### Known limits
- **The ptmQtl engines follow ptmQtl's DEFINITIONS as of 2026-10-20.** Two later rulings are not in them yet:
  - S2c's gates (ptmQtl D60): S2c is defined only for a protease that cuts after K or R and a fully specific search,
    and lifts for a post-1.1.12 search with cleavage blocking on. Every served deposit today is trypsin, fully
    specific, on 1.1.11 or 1.1.12, so no row differs yet.
  - S5's merge of one site written under several accessions (ptmQtl D70, DATAREPO-P36): `site_pairs` pairs per
    accession, so such a site pairs with itself and its partners are counted once per accession.

## [1.3.6] - 2026-10-19

**PSMs stay in the bundles, and a catalog folder computes each deposit's derived rows once** (D48 step 2, PXReprise's
public-data contract rules 3 and 5). The ingest path stays `cs-1.1.0` and the schema 0.0.15, so **no re-ingest**. The
catalog format moves to 13. On aging's store a folder publish takes 61 s, against 573 s with 1.3.5. A patch number, as
for 1.3.4 and 1.3.5: 1.4.0 names the coming re-ingest release.

### Changed
- **No `psms` table or `psms_1pct` view in a catalog**, in either layout. PSMs are 82% of a store's bytes and nothing a
  catalog serves needs a row of them. Each bundle keeps its `psms.parquet`, which DuckDB reads directly
  (`catalog_bundles.path` is the bundle's folder). A Python 0.32.0 parity build keeps them.
  - `dataset_overview.n_psms_1pct` and `n_psms_all` are the counts each bundle recorded at ingest (its reconciliation's
    `psms_target_1pct` and its `psms` row count). On aging's 170 bundles they equal what 1.3.5 counted from the PSMs.
  - The MCP server says where the PSMs are when a query or `describe` names `psms` or `psms_1pct`, and its `sql` tool
    text no longer offers `psms_1pct`.
- **The row counts are checked from each Parquet file's footer** when the table is a view (a folder catalog's bundle,
  engine and go tables) or is left in the bundles (the PSMs). A copied table is still counted in the catalog.
- **Measured on aging's store** (170 deposits, pinned to aging's folder catalog `32c632fd8bc361d4`): a folder build
  takes **144 s, against 573 s** with 1.3.5's code. The bundle checks went from 432 s to 0.6 s, the engine and go
  checks from 72 s to 2.7 s. Every table both catalogs hold has the same rows, and the site regenerated from it is
  identical apart from `llms.txt`'s sentence about PSM counts.

- **A catalog folder computes each deposit's derived rows once** (D48 step 2b, the contract's rule 5).
  - `dataset_overview`, `protein_datasets` and `search_modifications_placed`, and the partial rows `protein_index` and
    `peptide_index` aggregate, are written per deposit under `<folder>/derived/<derivation id>/`. It is the same SQL a
    one-file catalog runs over the corpus, run over the deposit's own files.
  - A later build reuses them while the bundle and the derivation id (the SQL, the catalog format, the schema and
    DuckDB's version) are the same. A deposit whose files no longer hold their recorded rows is derived again.
  - `protein_datasets` and `search_modifications_placed` become views over those files; `catalog_meta` gains
    `derived_root`, which the folder sandbox also allows.
  - **On aging's store:** the first build derives all 170 deposits once (155 s in all); a rebuild reuses them and takes
    **61 s**. The directory is 155 MB and the catalog file 132 MB, against 298 MB.

### Added
- **`build` and `publish` print how long each phase took** (`timing   tables 4.6 s, derived: overview 5.8 s, ...`), and
  for a folder how many deposits' derived rows were computed and how many reused.

## [1.3.5] - 2026-10-19

**A catalog folder: views over the store instead of copies** (D48 step 1, PXReprise's public-data contract). The ingest
path stays `cs-1.1.0` and the schema 0.0.15, so **no re-ingest**. The catalog format moves to 12. `--out <name>.duckdb`
builds the same one-file catalog as before. The release adds features with a patch number on purpose: 1.4.0 names the
coming re-ingest release.

### Added
- **`build --out <folder>`** writes `catalog-<catalog id>.duckdb` and then a `latest.json` pointer naming it. No file a
  reader holds is ever replaced, so a running MCP server or script keeps the catalog it opened.
  - The bundle tables (except `samples`) and the engine tables are views over the store's Parquet. The derived, study,
    manifest and metadata tables are copied, and they are small.
  - **Measured on aging's store** (169 deposits, 192 million PSMs, pinned to the serving catalog's bundles):
    - the build took 8.4 minutes; today's one-file build takes 1 to 3 hours;
    - the catalog is 298 MB against 62.4 GiB;
    - every one of the 47 tables and views both catalogs hold has the same rows (counts, plus checksums below
      10 million rows);
    - the site regenerated from it is byte-identical to aging's live site, apart from the finding order below.
  - `--keep N` deletes older catalog files, never the current one or one built for a release.
- **`release_id` beside `catalog_id`.** It hashes the schema and the bundles, study deliveries and engine artefacts, so
  a folder and a one-file catalog of the same data share it (D48 rule 9). `catalog_meta` gains `release_id`, `layout`
  and `data_root`.
- **Every reader takes a folder or its `latest.json`:** `query`, `catalog`, `site`, `publish` and `mcp`.
  - A server on a folder keeps the catalog it opened, and says when the pointer names a newer one.
  - Its sandbox allows the store's directory and nothing else (`allowed_directories`, then
    `enable_external_access=false`, then `lock_configuration=true`). A file outside the store, a `..` escape, `ATTACH`
    and `SET` are all refused.
- **PXR-R26:** "a folder is a bundle exactly when it holds `bundle.json`, written last" is stated in `docs/ingest.md`,
  with a test.

### Changed
- **A folder build does not re-run ingest's uniqueness and reference checks over every table.** Each bundle passed them
  when it was written, and identifiers are namespaced by dataset; one `catalog_checks` row says so. Row counts are still
  checked against `bundle.json`.
- **The site orders a dataset's findings by `finding_id` after their code.** Two findings with one code
  (`count_mismatch` on PSMs and on peptides) came out in scan order, which views do not keep. On aging's site 22 dataset
  pages reorder those two lines once.

## [1.3.4] - 2026-10-19

**A dataset's restrictions are served** (aging DATAREPO-74), and **the aging layer carries aging's curated design**
(DATAREPO-79, amended by DATAREPO-82; layer 0.6.0). The ingest path stays `cs-1.1.0` and the schema 0.0.15, so **no
re-ingest**: every bundle keeps its id. The catalog format moves to 11. **An aging study bundle written before 1.3.4
is layer 0.5.0, and a 1.3.4 build refuses it: run `datarepo study` again before the first 1.3.4 publish.** The
release adds features with a patch number on purpose: 1.4.0 names the coming re-ingest release.

### Added
- **`restrictions` in a manifest entry** (DATAREPO-74, aging 101): `{use: reason}` for a use the whole dataset is
  unfit for. The uses are a fixed list (`protein_statistics`, `quantitation`, `age_analysis`, `any_analysis`,
  `occupancy`, `cysteine`). Loading a manifest refuses any other key, and a use with no reason. The build writes them to
  the new `dataset_restrictions` table and to a new `dataset_overview.restrictions` column. That column is empty when
  the entry restricts nothing and NULL when the manifest has no entry for the dataset. The restrictions are hashed into
  the catalog id, so a changed one needs only a rebuild. `datarepo manifest` lists them.
- **`curated_run_design` and `curated_design_factors`** (DATAREPO-79): how aging curated each run's individual,
  injection, fraction, pool size and batch, and each run's design factors. A factor's `role` is `condition` or
  `stratum`, and an ordered factor carries `level_value` / `level_unit`. `is_reference` and `is_primary` are flags. A
  number's reserved word goes in its `_reserved` companion, and `individual_reserved` is computed.
  - `datarepo study` refuses a delivery that breaks a rule, naming it:
    - a condition needs a reference level and another level, and no level may be both;
    - a stratum needs two or more levels and no reference;
    - `level` is never a reserved word (a run a factor does not concern has no row);
    - `level_unit` is set exactly when `level_value` is;
    - a factor keeps one role per dataset;
    - every factor run is in `curated_run_design`.
  - `build` refuses a run the catalog does not hold, and two runs of one sample with different factor rows.

### Changed
- `curated_sample_characteristics.name` is described as taking any SDRF header, `comment[...]` included
  (DATAREPO-80). Nothing checked its form before either.
- A Python 0.32.0 parity scope pins the study layers at Python's versions too (aging 0.5.0, without the new tables),
  so parity catalogs and study bundles stay reproducible.

## [1.3.3] - 2026-10-19

**A search whose modification names hold `:` ingests** (PXReprise PXR-R21), and **`build` removes what killed
builds left behind** (aging DATAREPO-83 a). The ingest path stays `cs-1.1.0` and the schema 0.0.15, so **no
re-ingest**: only inputs 1.3.2 refused change, so every bundle 1.3.2 writes keeps its id (D47). The catalog format
stays 10. A catalog id hashes the program's version, so a rebuild on 1.3.3 gets a new id from the same bundles.

### Fixed
- **Unimod's isotope labels no longer refuse an ingest** (PXR-R21). Unimod names every isotope label with a `:`
  (`NEM:2H(5)`, `Label:13C(6)`, `Dimethyl:2H(4)`), and 1.3.2 refused any modification name holding one, as if only an
  unparsed token could. That held back PXReprise's NEM-labelled deposits PXD011740 and PXD010091. The name is the last
  part of `ptm_site_id`, so a `:` in it leaves the key unambiguous. Now only a token that does not parse as
  `Category:Name on X` is refused. Measured on both searches (scratch store): PXD011740 `fc49ca1c4a3f078c`, 647
  `NEM:2H(5) on C` sites with 1,943 occupancy rows; PXD010091 `ed3e2de3811bb5d5`, 506 sites with 3,478. Their
  `modification` (the UNIMOD accession) is NULL, because the registry does not yet read mzLib's Unimod names (G26).
  `ptm_site_id`'s description says to take a site's parts from its columns, never by splitting the key.
- **A killed build's staged catalog is removed by the next build** (DATAREPO-83 a). A build now records its process
  beside the staged `.building` file. Every build first removes the staged files whose builder is no longer running,
  and prints `removed` with the size. A file staged by 1.3.2 or earlier has no record: on Windows it is removed when
  nothing holds it open, and elsewhere it is named in a `note` and left alone. A second build of the same catalog
  while one runs is refused instead of deleting the first one's file under it.
- **A catalog shorter than its own header says is caught** (aging 107). A build checks the written file's length
  before moving it into place, and the MCP server checks it when it opens a catalog and refuses a short one by name.
  Before, DuckDB opened such a file and failed only when a query reached the missing tail ("Reached the end of the
  file").

## [1.3.2] - 2026-10-11

**On Windows, `build` replaces a catalog that something is reading** (aging DATAREPO-78 and DATAREPO-81, PXReprise
PXR-R14). Only `build` and the CLI's handling of unexpected errors change. The ingest path stays `cs-1.1.0` and the schema 0.0.15, so **no re-ingest**: 1.3.2 writes every
bundle 1.3.1 writes, under the same id. The catalog format stays 10. A catalog id hashes the program's version, so a
rebuild on 1.3.2 gets a new id from the same bundles.

### Fixed
- **On Windows, a reader of the catalog no longer breaks `datarepo build`** (aging DATAREPO-78, PXReprise PXR-R14).
  On Windows a file that another process holds open cannot be replaced, though it can be deleted when the holder
  allows that, as DuckDB does. Python 0.32.0 deleted the old catalog and then renamed the new one into place. The C#
  port replaced it in one step, so any reader (a datarepo MCP server, an analysis script) made the build's last step
  fail. The failure was an unhandled exception (exit 0xE0434352), and it left the finished catalog behind as a hidden
  `.catalog.duckdb.<id>.building` file, about 30 GB on aging's instance. Now:
  - when a reader blocks the replace, the old file is deleted under it and the new one moved into place. The reader
    keeps answering from the catalog it opened, and the MCP server flags `catalog_file_changed`, as on Linux and macOS;
  - a holder that refuses deletion too (antivirus, the indexer, a backup, a copy) gets retries with a growing wait, for
    up to ten minutes;
  - if it still holds the file, the build refuses with exit 1. The message names the catalog and the holding process
    (from Windows' Restart Manager). The previous catalog is left in place and the new file is deleted.
- **An unexpected error ends with its message on the last line** (aging DATAREPO-81 d). Any command that hits a
  defect of ours now prints the stack, then one line naming the exception and its message, and exits 70. Before, the
  .NET runtime printed the message first, and a log that kept only the tail lost it.

## [1.3.1] - 2026-10-08

**A search with an experimental design ingests again** (PXReprise PXR-R9). 1.3.0 refused every one, and since
2026-10-07 every search in the aging batch has a design. The ingest path stays `cs-1.1.0` and the schema 0.0.15, so
**no re-ingest**: every bundle 1.3.0 could write gets the same rows under the same id. The catalog format stays 10.

### Fixed
- **Protein-group columns labelled by sample.** With a design, MetaMorpheus names the `AllQuantifiedProteinGroups.tsv`
  columns `{Condition}_{Biorep}` (`Intensity_all_1`), one per sample over its fractions and technical replicates. 1.3.0
  read each label as a run name, so the quantities pointed at assays that do not exist and the bundle check refused the
  whole deposit. Now:
  - **Every column that holds a value names a searched run:** the table is read exactly as before, and the design is
    not opened.
  - **Otherwise:** the search's own `ExperimentalDesign.tsv` places each column:
    - a sample of one file goes to that run's assay, with the values a per-file table would have written;
    - a sample of several files belongs to no run. Its protein-group quantities and occupancy are not stored, never
      split onto runs, and the new `sample_quant_not_stored` warning names it (G92, U19).
  - The design is then hashed into the bundle id and copied into `sources/`.
  - A label that names neither a run nor a design sample refuses the ingest by name, and so does a sample-labelled
    table with no design. Before, the refusal named an assay key and not the cause.
- PTM site occupancy (`ptm_stoichiometry`) is placed the same way. `sample_label` keeps MetaMorpheus's label verbatim.

## [1.3.0] - 2026-10-06

**An orthology snapshot can be registered and cited.** The ingest path stays `cs-1.1.0` and the schema 0.0.15, so
there is **no re-ingest**, and the catalog format stays 10.

### Added
- **`datarepo run logs.register_orthology`** (logs DATAREPO-75). It takes no accession, only
  `--input snapshot_tar=<compara-N.tar>` and `--input snapshot_manifest=<compara-N.manifest.json>` from logs'
  release.
  - It checks the snapshot against `logs:DEF-ORTHOLOGY v1`'s file contract and refuses on any failure:
    - the tar and the manifest must be a release logs published (by sha256);
    - the format must be `ensembl-orthology-snapshot`, version 1 and no other;
    - every listed file must match its sha256, bytes and rows, and no unlisted file may be present;
    - `views.sql` must load, and `pair_status` must give every gene exactly one status in every direction.
  - **No rows are copied.** The snapshot is read in place from the artefact's `snapshot/` directory, through its own
    `views.sql`.
  - Its record carries the release tag, both sha256s, `snapshot_id`, the format, the species, the gene-set sha256s
    and logs' attribution.
- **`build` cites the registered snapshot** in `catalog_engine_artefacts` and the catalog id.
  - Two registered snapshots are refused.
  - The build fails if the loaded `gene_resolutions` used a gene set the snapshot was not built from.
  - Every catalog gains one check row for this, whether or not a snapshot is registered.

### Changed
- `datarepo run` takes zero or more accessions (none for `logs.register_orthology`; at least one for the others).

## [1.2.0] - 2026-10-06

**The go engine runs.** go published its definition, `go:DEF-GROUP-GO-ANNOTATION v1` (go 023, go D40), and
`datarepo run go.annotate_groups` now runs under it. The ingest path stays `cs-1.1.0` and the schema 0.0.15, so
**no re-ingest**: bundle ids do not move. Install 1.2.0, annotate the stored bundles, and rebuild. The catalog
format stays 10. Every catalog id moves, as with any release.

### Changed
- **`protein_localizations` qualifiers are per accession** (go GO-D7). Each row's `inherited`, `propagated` and
  `evidence` describe its own accession, taken from go's per-member columns:
  - `inherited`: the accession is in `accession_inherited`;
  - `propagated`: the accession is not in `accession_direct`;
  - `evidence`: the accession's own codes from `evidence_by_member`.

  Before, go's pooled group flags were copied onto every member, so in a multi-member group one member's direct
  IDA annotation was stated on another's row. No catalog ever held such rows: the engine refused until this release.
  `protein_group`, `q_value`, `n_members` and `n_with` stay group-level.
- A go row whose per-member columns contradict it refuses the run.

### Added
- **A catalog serves one go.obo and one category map** (go GO-D9). A build whose go artefacts used two of either
  (by sha256) is refused and names which datasets used which, so a category means the same thing in every
  dataset. To change either file, re-annotate every dataset with it; re-annotation needs no re-search.

## [1.1.0] - 2026-10-05

**Each run's start time and instrument, the 0.32.0 defects fixed, and four things that reach the catalog
without a re-ingest.** The core schema moves 0.0.14 -> 0.0.15 and the ingest path is `cs-1.1.0`, so **an instance
re-ingests once**. A store written by 1.0.0 is re-ingested too, and an instance still on the Python package goes
straight to 1.1.0. The catalog format is 10.

### Added
- **Each run's start time and instrument** (G87, PXReprise DATAREPO-72), read per run from the producer's
  `qc_report.json`.
  - A raw file's start time has no zone: it is the instrument's local clock. It is kept verbatim in the new
    `runs.acquisition_start_local`, zone unknown, and is safe for ordering only within one deposit and one format.
  - `runs.acquisition_datetime` is filled only from a value carrying `Z` or an offset, converted to UTC.
  - New columns: `runs.instrument_serial`, `runs.instrument_model_accession` (PSI-MS) and
    `runs.instrument_model_source` (`qc_report` or `sdrf`). The model comes from the run's own header when the QC
    report gives one, and the model and its term always come from one source.
  - A malformed `start_time` refuses the ingest.
  - Deposits searched before the producer wrote these keys keep NULL times: their raw files are gone.
- **`dataset_annotations`** (G84). `datarepo build` takes each dataset's notes, flags, status, reason,
  `provenance_schema` and `sdrf` from the manifest it is given, and hashes them into `catalog_id`. A reworded note
  reaches the catalog at the next build, with no re-ingest. Until now, notes never reached a catalog at all.
- **`excluded_runs: {run: reason}`** (G85). This manifest field lists runs left out of analysis but kept in the
  bundle.
  - `datarepo manifest` checks the names (exit 1). `datarepo build` writes them to the new `run_exclusions` table
    and refuses a name that is not a run.
  - Changing an exclusion moves the catalog id, never a bundle id.
  - A run the search never read is not an exclusion: its bundle already records it as an `excluded_from_search`
    finding.
- **The producer's discovery census.** With the manifest key `candidates: <tsv>`, `build` fills `dataset_candidates`
  and hashes the file into the catalog id. `catalog_checks` (kind `census`) names any included accession the catalog
  holds no dataset for, and any dataset the census does not include. `datarepo manifest` checks the file.
- **The go engine, `datarepo run go.annotate_groups`** (G86). It annotates each stored search's protein groups with
  GO through mzLib 1.0.593's `GoGroupAnnotator`, using a `go.obo` and the instance's organelle category map.
  - Its output is an artefact beside the bundle, which the catalog loads into `protein_localizations`,
    `organelle_term_categories` and `annotation_sources`.
  - Contaminant databases are never passed to it.
  - **It refuses to run until go publishes a definition id** (go GO-D4); an artefact without one could not be
    cited.

### Fixed
- **The 0.32.0 behaviours the 1.0.0 port copied for exact parity** (G83). None of these changes a row on aging's
  corpus today; each closes a class of defect.
  - The modification lookup no longer guesses when no entry targets the residue, and checks a token against its
    residue.
  - Stray TG/MM/DR lines no longer leak into the next modification.
  - An unclosed bracket keeps its last character.
  - A multiplexed SDRF no longer keeps the last channel's run facts.
  - Database sequences are sanitised as mzLib sanitises them (B/Z/J to X).
  - Duplicate run stems are folded into one run or refused by name.
  - Every run sharing a base name gets its enrichment.
  - No MBR metric row is written for a null value.
  - A modification name without " on " no longer becomes its own residue.
  - TC ambiguity is chosen by task type.
  - A FASTA byte-order mark no longer drops the first protein.
  - A superscript replicate digit no longer crashes the ingest.
- **`provenance_records.provenance_schema` is optional.** A record that states no schema is NULL. It was stored as
  the text `None`, a value the record never wrote.
- **Site:** a protein shard's size now counts its header. 0.32.0 and 1.0.0 measured the entries alone, so a shard
  just under the 150,000-byte cap was written over it (150,703 bytes on aging's catalog of 2026-10-05).

### Changed
- **A manifest with a repeated YAML key is refused.** The 1.0.0 reader already did this, and its comment said
  otherwise; PyYAML kept the last value.

## [1.0.0] - 2026-10-05

**dataRepo is now a C# program (D41).** Every command of 0.32.0 is here, in one self-contained executable per
platform that needs neither Python nor .NET installed. Each part was checked against what the Python 0.32.0
release actually wrote on aging's real data before anything new was added. All 85 datasets of the live corpus
ingest to identical rows, catalogs hold identical rows (27M checked), the public site is byte-identical, and
1,161 MCP tool calls return the same bytes. The Python package is frozen at 0.32.0.

**Every bundle id changes, so an instance re-ingests once.** The ingest path is `cs-1.0.0`, and the core schema
moves 0.0.13 -> 0.0.14. A catalog refuses bundles from another schema, as before.

### Changed
- **`peptidoforms.is_unique` now means "maps to one gene", computed from the SEARCHED sequences** (G76, D40).
  It was parsimony-unique: one accession in MetaMorpheus's list, which was `true` for a fibronectin peptide shared
  by four isoforms (aging 075).
  - The new values come from mzLib's `PeptideUniquenessClassifier`. A peptide belongs to every protein whose
    sequence contains it, whatever the protease. I and L count as one residue. Decoys are ignored. Contaminants
    count.
  - `is_unique` is `true` for Unique and SharedWithinGene, `false` for SharedAcrossGenes, and NULL when no
    searched sequence holds the peptide.
  - Genes are grouped as mzLib groups them. 46 of 937 within-gene groupings measured rest on a shared Ensembl id
    alone and can join paralogs (DATAREPO-70).
- **`peptidoforms.is_isoform_specific` is filled** (G76, D40): `true` when exactly one searched protein sequence
  contains the peptide. Until now it was NULL on every row.
- **The site's "Unique peptides at 1% FDR" tile** counts gene-unique sequences in a 0.0.14 catalog, and says
  so. Its words follow the catalog's schema.
- **`pep:DEF-PEP`'s version key gains `; iterative on|off|not recorded`** (G81, pep 005). Iterative PEP is a
  MetaMorpheus setting that changes PEP values, so two searches that differ in it must not share a key.
- **Definitions follow each stage's namespace** (D37). A stage whose `provenance.json` declares
  `"definitions": "pxreprise"` has its pipeline counts cite PXReprise's ten definitions. A stage that declares
  none cites aging's, as before.
- **Distribution:** a GitHub release now carries `datarepo-<version>-<platform>` archives for win-x64,
  linux-x64, osx-arm64 and osx-x64. Each is built, run end to end with no .NET on PATH, and checked to report its
  version. `pip install` is no longer the way in.

### Added
- **`OccupancyState.covered_zero`** (QuantProject 009, DEF-OCC-COVERED-ZERO). A count entry with numerator 0
  (`0.00(0/N)`) is a covered, unmodified site: a MEASURED zero.
  - It is stored as this fifth state, with `intensity_is_floor = false`, never as a censored floor. Its
    intensity entry prints exactly like a floor's.
  - Bundles carry QuantProject's occupancy text at v3.6.
  - Only output from an mzLib carrying #1411 and a MetaMorpheus that opts in has such entries.
- **`datarepo ingest --json`** (PXReprise 009). It prints one envelope on stdout: per dataset, the status
  (`ingested`, `unchanged`, `excluded`, `refused` or `error`), the bundle id, row counts, checks, findings and
  reasons. The human report goes to stderr. Exit codes are unchanged: 0 ok, 1 refused, 2 usage.
- **`datarepo manifest` checks `run_enrichment` maps by ingest's rules** (PXReprise 009). These are vocabulary,
  unknown runs, coverage, values declared in `enrichment`, and the `mixed_enrichment` flag. The runs are read
  where ingest reads them. The command lists every problem in ingest's own words and exits 1 on any.

### Removed
- Reading through pyMzLib's bridge. mzLib is called directly, which also removes the bridge's size cap on one
  read.

## [0.32.0] - 2026-09-30

**A run named with a spectra extension inside its stem now ingests (aging 081, REQ-DATAREPO-7), and
the site's front page gains three figures.** `INGESTER_VERSION` 0.21.0 -> 0.22.0; schema 0.0.13
unchanged. Stored bundles still build, so **no re-ingest** except for a dataset that failed on this
defect (aging's PXD075372).

### Fixed
- **Run names that mzLib's PSM reader mangles.** PRIDE names PXD075372's files `X.raw.thermo.raw`.
  mzLib's `SpectrumMatchFromTsv` deletes every known spectra extension (`.raw`, `.mzML`, `.mgf`, `.d`,
  `ms1.msalign`, `ms2.msalign`) ANYWHERE in `File Name`, not only a final one, so the search's
  `X.raw.thermo-calib` reached us as `X.thermo-calib`, matched no run, and the bundle refused to write.
  `usi.RunNameMap` now also compares against each deposited name as mzLib would report it
  (`usi.mzlib_tsv_file_name`), used only when that name is unambiguous: two deposited runs that mzLib
  reports alike resolve to neither.

### Added
- **Site, "Unique peptides at 1% FDR"**: distinct peptide sequences at 1% FDR that parsimony assigns
  to a single protein in every dataset that found them, decoys and contaminants excluded, beside the
  count of all sequences. Parsimony-unique, not sequence-unique (G76).
- **Site, "Proteins identified"**: the "in N or more datasets" cutoff is chosen at each build so that
  count stays nearest `site.SHARED_PROTEINS_TARGET` (10,000). A fixed 3 read 14,442 at 62 datasets and
  would keep growing; on that catalog N is 5 (9,639).
- **Site, "PTM sites"**: phosphorylation (UNIMOD:21) and acetylation (UNIMOD:1) sites on target
  proteins, by accession over `ptm_sites_by_chemistry`, so a residue reached under two names counts once.

## [0.31.0] - 2026-09-29

**Self-contained executables (D36, PXReprise PXR-D1), built and verified in CI, not yet published.**
Package version only: `INGESTER_VERSION` stays 0.21.0, schema 0.0.13, and nothing that reaches a row
changes. No re-ingest.

### Added
- **`tools/build_binary.py`** freezes datarepo, with DuckDB, pyarrow, pyMzLib and its mzLib bridge,
  into `dist/datarepo-<version>-<platform>.zip`, which needs no Python to run. A build stamp
  (`_build_info.json`: commit, version, platform) is its identity. From a tree with uncommitted
  changes the stamp carries no commit.
- **`.github/workflows/binaries.yml`**: one build per pyMzLib wheel platform (Windows x64, Linux x64,
  macOS arm64 and x64). Each is verified by `tools/packaging/smoke_test.py`, which runs the
  getting-started tutorial with the executable on a PATH holding no Python and requires the same
  bundle and catalog ids as the Python install. A `v*` tag attaches the zips to a **draft** release,
  and nothing is public until a person publishes it.
- **Verified on all four platforms in CI** (run 36597055213, commit `0d145ab`): every executable gives
  bundle `3b56a967d6968d39` and catalog `a90e1b47c81f28d5` on the tutorial, the same as the Python
  install, so Windows, Linux and both macOS builds write identical rows. On Windows its MCP server was
  also driven over real stdio.
- Linux and macOS ship `.tar.gz`, not `.zip`. The first CI run failed on all three Unix builds with
  `Permission denied` on pyMzLib's mzLib bridge: zip does not reliably carry the executable bit. The
  smoke test caught it, which is why it unpacks without `chmod`.
- `tests/test_getting_started.py` runs the tutorial's commands and fails when the version, bundle id
  or catalog id printed on the page differs from what the program produces. A catalog id moves with
  every release, so without it the page went stale silently.

### Changed
- **The repository moved to `smith-chem-wisc/dataRepo`** (the user's decision, PXReprise 003). Links,
  the badge, `CITATION.cff` and the site's "built by" link name it; the old URL redirects.
- `runner.install_identity` accepts a frozen executable by its build stamp (`source: binary`), and
  refuses one that names no commit.
- `datarepo mcp --install` from an executable registers the executable itself, not `python -m`.
- `datarepo doctor` prints an executable's build commit, or says it is unidentified.

## [0.30.0] - 2026-09-29

**`datarepo publish`, question-neutral output, and the documentation rebuilt (PXReprise 001:
PXR-D2, PXR-D4).** `INGESTER_VERSION` 0.20.0 -> **0.21.0**, because four strings written into bundles
lose their thread citations. Core schema stays **0.0.13** and the aging layer **0.5.0**. aging had not
started its re-ingest, so **re-ingest on 0.30.0 instead of 0.29.0**: it is the same single re-ingest.

### Added
- **`datarepo publish <manifest> --site DIR`**: `build` then `site` for an operator with no script of
  their own (PXR-D4). With no accessions named it loads every `include` dataset that has a bundle and
  names each one that has none, where `build` refuses. An unchanged catalog is kept, so an unchanged
  store republishes a byte-identical site. It runs no engine, loads no study delivery unless named
  (`--study-latest`), and uploads nothing.
- **`site --purpose TEXT` and `--keyword WORD`** (also on `publish`): the question an instance
  serves, and extra schema.org keywords. **Without `--purpose` no page claims one.** The generator used
  to print aging's question ("how organelle proteomes change with age") and the keyword `aging` on
  every site. aging's publish step should now pass `--purpose "how organelle proteomes change with
  age" --keyword aging` to keep its pages as they are.
- **`pxreprise-provenance/1`** is read, with the same field layout as `aging-provenance/3`
  (PXR-D2). Acceptance is now a table of (schema family, version) -> layout
  (`sources/provenance.LAYOUTS`). A schema not in it is refused, never read under a guessed layout.
- **Documentation:** a tested ten-minute tutorial (`docs/getting-started.md`), an operator's guide
  (`docs/operating.md`), a command reference generated from the parser (`docs/cli.md`,
  `tools/build_cli_docs.py`, checked by `tests/test_cli_docs.py`), a glossary, and a rewritten README.
  `tests/test_docs_links.py` checks that every relative link and heading anchor in the docs resolves.

### Changed
- Finding `source`, the reconciliation label and the reader log no longer carry thread citations
  (`aging thread 015`, `aging 043`, `aging 006`). The reconciliation label names the definition from
  `definitions.py` instead of restating it.
- The MCP `describe` tool's example definition id is `pep:DEF-PEP`, not an aging one.

### Fixed
- `docs/schema/study-aging.md` linked every core type (`Sample`, `Dataset`, `FeatureType`) to a heading
  on its own page, which it does not have. They now link to `core.md`. Found by the new link test.

## [0.29.0] - 2026-09-29

**Curated sample characteristics (aging 078, REQ-DATAREPO-6).** aging study layer 0.4.0 ->
**0.5.0**, `STUDY_INGESTER_VERSION` 0.5.0 -> **0.6.0**. Core schema stays **0.0.13** and
`INGESTER_VERSION` stays **0.20.0**, so **no search bundle moves and no re-ingest is needed for this**.
A study delivery declares layer 0.5.0; aging had not re-delivered under 0.4.0, so this costs nothing.

### Added
- **`curated_sample_characteristics`** in the aging layer: `sample_id`, `name` (SDRF header form),
  `value`, `value_reserved`, `term`, `source_reference` (required), `evidence`, `confidence`,
  `curation_version` (required). Key (`sample_id`, `name`); `sample_id` must be a sample the catalog
  holds. A reserved word (`not applicable`, `not available`) is kept, and `value_reserved` is computed
  from it with the core's list, because "looked, not found" and "not curated" are different answers. The core `samples` columns stay what the SDRF wrote.
- **`datarepo_sql` says when a sample query has curated study rows beside it**
  (`study_tables_on_these_samples`), because a NULL `samples.cell_line` is otherwise read as unknown.

## [0.28.1] - 2026-09-27

**Descriptions only (aging 075, REQ-DATAREPO-5 (a) and (b)).** No row, schema version or
`INGESTER_VERSION` changes, so a re-ingest on 0.28.0 is not affected.
- `psms.protein_accessions`, `peptidoforms.protein_accessions` and `protein_groups.protein_accessions`
  are MetaMorpheus's PARSIMONY assignment, not "all protein accessions the peptide maps to".
- `peptidoforms.is_unique` is described as parsimony-unique. It is `len(protein_accessions) == 1`,
  so it reads `true` for a peptide that occurs in several proteins whenever parsimony assigned it to
  one of them.
- `peptidoforms.is_isoform_specific` says it is not populated (NULL on every row) and must not be
  filtered on. Computing both columns from the searched sequences is G76.

## [0.28.0] - 2026-09-27

**SDRF provenance cells are kept as written (G75).** `INGESTER_VERSION` 0.19.0 -> **0.20.0**; schema
stays **0.0.13** (descriptions only, no column changed). It follows 0.27.0, which nobody has ingested
yet, so **one re-ingest on 0.28.0 covers 0.26.0, 0.27.0 and this**.

### Fixed
- **A reserved word in a provenance column no longer becomes NULL, or someone else's word.**
  `sample_characteristics.source` / `source_reference` / `source_method` and
  `runs.fraction_source` / `technical_replicate_source` went through the VALUE filter, which turns
  `not available`, `not applicable` and the rest into NULL. There were two effects:
  - a row default of `not applicable` became NULL, which the schema defines as "the SDRF records no
    source";
  - worse, a column's own `not applicable` fell through to the row default. On sdrf's drafted
    PXD016662, 65 biological-replicate cells whose own source is `not applicable` were stored as
    `publication`.

  Only an empty cell is NULL now. Found by running sdrf's three drafts (G62), not by review. The
  test covers every reserved word in all five columns. No stored bundle changes: no deposited SDRF
  in aging's corpus carries a source column.

### Changed
- `ptm_pairs.value` states ptmQtl's meaning of a NULL type-P value (ptmQtl 012, P13). It means the
  doubly marked peptidoform was identified in `n` runs but never quantified, never zero
  co-occupancy.

## [0.27.0] - 2026-09-26

**`sample_characteristics.source_method`** (sdrf 019): how a `publication` value was read, from the
SDRF's `comment[<name> source method]`: `rules`, `curator` or `model`, verbatim. sdrf had already built
the column when our DR11 answer asked for it. Schema 0.0.12 -> **0.0.13**, `INGESTER_VERSION` 0.18.0 ->
**0.19.0**. It follows 0.26.0 the same day, so **one re-ingest on 0.27.0 covers both**; 0.26.0 was
never ingested by anyone. Tested against sdrf's stated grammar; no drafted file carrying the column
has reached an ingest yet.

## [0.26.0] - 2026-09-26

**SDRF provenance, the data-file gate, and "not available" kept (G62, G42).** Schema 0.0.11 ->
**0.0.12** and `INGESTER_VERSION` 0.17.0 -> **0.18.0**: **every dataset must be re-ingested** before a
0.26.0 build will load it. `CATALOG_VERSION` stays 8.

### Added
- **`sample_characteristics.source`** and **`source_reference`** (G62, sdrf D31 / SDRF-DR11): where each
  value came from, per the SDRF's own `comment[<name> source]` or its row default
  `comment[characteristics source]`, and the locator from `comment[<name> source reference]`. sdrf's
  words, verbatim (deposited, pride project record, config, curated, inferred, default, publication);
  not an enum, so a new word cannot fail an ingest. NULL when the SDRF records no source, which is
  every deposited SDRF today: never assumed to be `deposited`.
- **`runs.fraction_source`** and **`technical_replicate_source`** (SDRF-DR10), from
  `comment[fraction identifier source]` / `comment[technical replicate source]`. NULL until sdrf's
  drafter writes them; `runs.fraction`'s description says a drafted 1 may be a default.
- **`sample_characteristics.value_reserved`** (G42): a `not available` / `not applicable` cell is now
  KEPT as a row, flagged. It used to be dropped, so "asked, and not available" looked exactly like
  "never asked". Count values with `NOT value_reserved`.
- **`SdrfStatus.partial`** and **`unmatched`**, and findings `sdrf_partial` / `sdrf_unmatched`: the
  data-file gate. An SDRF naming a file the search did not use left an assay pointing at no run, and
  the integrity check refused the WHOLE bundle as an ingester bug, while any SDRF present was reported
  `trusted`. Now the rows for searched runs are used, every searched run the SDRF misses gets a
  synthetic sample, and the finding names both lists. An SDRF matching nothing is not used at all.

### Changed
- The catalog's `samples.<column>_name` descriptions (0.25.0) now say how to tell "asked, not
  available" from "never asked".

## [0.25.0] - 2026-09-26

**A tissue the SDRF names without an ontology term is no longer NULL (G74).** `CATALOG_VERSION`
7 -> 8. No re-ingest: `INGESTER_VERSION` stays 0.17.0 and schema 0.0.11. A catalog rebuild picks it up.

### Added
- **`samples.sex_name`, `organism_part_name`, `cell_type_name` and `disease_name`**, added by
  `datarepo build` beside each term-only column. `organism_part` holds an UBERON term and nothing
  else, so the 51 samples whose SDRF says `heart`, `Urine`, `Blood` or `Blood serum` (PXD026608,
  PXD034432, PXD011314, PXD010115) read NULL, and "which datasets are heart?" came back empty. The
  names come from `sample_characteristics`, which already kept every verbatim cell, parsed by the
  ingester's own `sdrf._name`; `characteristics[...]` is preferred to `factor value[...]`, and two
  names under one header are both kept. Names are never mapped to terms here. On aging's 34 datasets:
  exactly those 51 samples are filled.
- `search(kind='sample')` lists and matches the `_name` columns; `describe('samples')` documents them.

### Not done
- **G42 stays open:** a `not available` cell leaves no row in `sample_characteristics`, so a NULL
  still cannot say "asked, not available" apart from "never asked". That needs an ingest change and a
  re-ingest, and waits for the next schema change that forces one.

## [0.24.1] - 2026-09-26

The rest of aging 070's DATAREPO-57, in words only: no version but the package's moves.

- **57i:** `describe()` with no target now opens with `read_first`: `target_decoy`'s three values, the
  per-dataset contaminant label, organism as the searched database's, sorted group accessions, and
  run-relative `pep`.
- **57h:** `protein_groups.protein_group_id` says its accessions are sorted, so its first is no leader.
- **57j:** `sample_characteristics.name` and `gene_resolutions.entry_accession` say what they join to
  and that there is no `characteristic` column. The columns are not renamed: a rename breaks every
  query already written against them, and the join is one line once it is written down.

## [0.24.0] - 2026-09-26

**The public site, from aging's agent test drive (aging 069 section 3, 070).** Only `datarepo site`
changed, plus two descriptions. No re-ingest: `INGESTER_VERSION` stays 0.17.0, schema 0.0.11,
`CATALOG_VERSION` 7. The site now refuses a catalog older than format 7, because counting proteins
from one would use the corpus-wide contaminant flag that dropped albumin.

### Changed
- **`datasets.json` is a small index** (55a / 57a): one entry per dataset with its counts, summary,
  finding counts by severity and finding types, and links. Every fact on a page is in
  `datasets/<id>.json`. The single file with everything was cut off by agent fetch tools after
  about 19 of 26 entries, and the agent could not tell.
- **Absolute URLs** (`page_url`, `json_url`, `catalog.base_url`) beside the relative paths whenever
  `--base-url` is given (55b).
- **Every modification is published per dataset** (55c), on the page and in its JSON. The top-10 list
  made the eleventh read as zero.
- **Findings are summarised by severity and type** at the top of each page and in the index (55d, 57d),
  instead of one bare count. Whether a dataset is usable for a question is left to the question: a
  verdict is a definition, and it would be the producer's to publish.
- **The corpus at a glance**: datasets by organism x enrichment on the front page, and a
  "Proteins, whole-proteome datasets" figure beside "Proteins identified" (57d).
- **Organism is labelled as the searched database's** on every page, in the JSON and in
  `datasets.organisms`' description (57g).
- **The public pipeline commit is linked when the producer records one** (55e): the site reads
  `pipeline.public_repo` / `pipeline.public_commit` from the bundle's own copy of the provenance,
  matched by the private commit. No schema change and no re-ingest: a producer adds the two fields
  and the next ingest carries them.

### Added
- **Protein-level JSON** (DATAREPO-56): `proteins/index.json` lists every shard by accession prefix,
  and each shard gives, per accession with accepted evidence, the datasets where a protein group or a
  peptidoform passed, with the contaminant label as that dataset has it. `genes/<letter>.json` maps a
  gene symbol to its accessions. Shards are split until none exceeds 150 KB: a fixed two-character
  prefix put 3.6 MB in `Q9.json` on aging's 34 datasets.
- `llms.txt` points at both, and says that contaminant is per dataset, that organism is the searched
  database's, and that `pep` does not compare across datasets.

## [0.23.0] - 2026-09-26

**aging 069-071: the MCP, catalog, study-layer and ingest asks.** `INGESTER_VERSION` 0.16.0 -> 0.17.0
(a finding's text and the SDRF run key), `CATALOG_VERSION` 6 -> 7 (the contaminant label is per
dataset), aging study layer 0.3.0 -> 0.4.0 and `STUDY_INGESTER_VERSION` 0.4.0 -> 0.5.0
(`sample_ages.age_source`). Core schema stays 0.0.11 (descriptions only). **A study delivery written
for layer 0.3.0 must be re-delivered with `age_source`**; a catalog rebuild picks up the rest.

### Changed
- **The contaminant label is per dataset in the catalog** (aging 070, 57f). `protein_index.is_contaminant`
  was `bool_or` over datasets, so human albumin read `true` while a target in every human search, and
  an agent concluded it was excluded. It is replaced by `protein_index.n_datasets_contaminant`, and
  `protein_datasets.is_contaminant` carries the label per dataset. `search` says the label is per dataset
  when a hit has one. The site's "Proteins identified" count had the same fault (it dropped albumin
  from the human count) and now counts an accession in a dataset where it was accepted and was not a
  contaminant.
- **Every MCP answer carries compact provenance** (aging 070, DATAREPO-58): `catalog_id`, the versions,
  `n_bundles`, the catalog kind. The full bundle list is in `describe()` with no target. Nothing is
  lost: `catalog_id` is the hash of exactly that list.
- **A dropped occupancy duplicate says whether it matched the row kept** (aging 069, DATAREPO-53).
  `occupancy_not_stored` now counts duplicates as identical or DIFFERENT, and from the same protein
  group or another; `bundle.json` lists up to ten differing ones. On PXD024803 all 546 are identical
  and from the same group (MetaMorpheus writing one group twice, aging's S34).
- **The SDRF reader strips `-calib` / `-averaged` / `-calibrated` from `comment[data file]`**
  (aging 069, DATAREPO-54), the same rule the USI path uses. An SDRF MetaMorpheus writes names the file
  it searched, and without this the run silently got no sample, instrument or fraction.
- `sex`, `organism_part`, `cell_type` and `disease` say that they hold ontology TERMS only, so a
  named value with no term ("heart") is NULL there and verbatim in `sample_characteristics` (G74).
- `docs/limitations.md` is re-measured on aging's 34-dataset catalog `deddfb23a567c7c7` (aging 070, 57b).

### Added
- **`sample_ages.age_source`** (`sdrf` | `curated`) and `age_source_reference` (aging 071, DATAREPO-59).
  `normalizer_version` names software and is now nullable: NULL when no normalizer ran, never a
  curation label.
- **The MCP server says when its catalog file has been replaced** (`catalog_file_changed` in every
  answer's provenance; aging 070, 57k). It keeps answering from the catalog it opened, on purpose.

## [0.22.0] - 2026-09-26

**`pep` is marked run-relative, in the `sql` envelope and in the bundle (G70, pep 002).
`INGESTER_VERSION` 0.15.0 -> 0.16.0, because every bundle with PSMs gains one `definitions` row.**
Schema stays 0.0.11 (descriptions only) and `CATALOG_VERSION` stays 6. No re-ingest is needed for
the guard: it lives in the server and works on any catalog. Re-ingest when convenient to carry the
definition.

### Added
- **`datarepo_sql` says when a query reads `pep`, `best_pep` or `pep_q_value`** (`run_relative_columns`,
  `run_relative_means`). MetaMorpheus trains its PEP model afresh on every search, so two datasets'
  `pep` come from two models even on one release. The note says to rank or threshold within a
  dataset and to compare counts at a threshold across datasets. It warns and does not refuse: a
  within-dataset ranking is a correct use, and the query text cannot tell the two apart. It sees the
  column through aliases, filters, CTEs and `*` over a table that holds it. A star can over-report
  (`count(*) FROM (SELECT * FROM psms)`), and that side was chosen on purpose.
- **`pep:DEF-PEP`**, pep's text, carried in every bundle with PSMs. Its version is
  `MetaMorpheus <release>; regime <standard|top-down|crosslink>`. No PEP method id exists, so the
  release and the regime stand in for one. The regime is read from the task files by MetaMorpheus's
  own rule (`FdrAnalysisEngine.cs:410-416`), and it is `not recorded` when the rule is not certain
  (glyco, RNA, disagreeing tasks). All 204 stored bundles read `standard`.
- `Sandbox.referenced_columns`: the column names a statement names, from DuckDB's parse.

### Changed
- The descriptions of `psms.pep`, `psms.pep_q_value`, `peptidoforms.best_pep` and `psms.q_value` say
  what compares and what does not. `q_value` does not depend on PEP and is the stable column across
  releases.

## [0.21.0] - 2026-09-25

**PTM site occupancy is stored (D29). Schema 0.0.10 -> 0.0.11 and `INGESTER_VERSION` 0.14.0 -> 0.15.0,
so every bundle re-ids.** This is the re-ingest to do: it includes 0.19.1's and 0.20.0's changes.
`CATALOG_VERSION` stays 6. Engine artefacts written by 0.20.0 are schema 0.0.10 and are skipped
by a 0.21.0 catalog (reported in `catalog_checks`), so re-run `datarepo run` after re-ingesting.

### Added
- **`ptm_stoichiometry` is filled for every label-free dataset from MetaMorpheus's own occupancy**:
  the `CountOccupancy_` / `IntensityOccupancy_` cells, read with pyMzLib `read_occupancy`, under
  `QuantProject:DEF-OCC-CELL v3.2`. It held 0 rows. Every row keeps:
  - both bases, count and intensity;
  - each basis's numerator and denominator, and each fraction as written. The count integers are
    exact; for intensity, the 4-decimal fraction is exact and the pair is rounded (DEF-OCC-CELL v3.2);
  - `denominator_grouping` (run or sample group, DEF-OCC-GROUPING);
  - `occupancy_state`: `quantified`, `floor`, `count_only`, or `intensity_unassigned` (below);
  - floor and ceiling flags on both bases;
  - MetaMorpheus's own label, position and modification name, so a row round-trips to the file.

  Rows are keyed on `ptm_sites`. MetaMorpheus's position 0 becomes our position 1
  `@protein_n_term`, and Length + 1 becomes Length `@protein_c_term` (DEF-OCC-KEY). A cell's `|`
  segments are assigned to accessions by checking each entry's residue against the searched sequence,
  never by position (DEF-OCC-ACCESSION; this is the fourth `|` list in MetaMorpheus's output that
  cannot be zipped). An assignment that is not unique is reported, not guessed.

  Nothing is dropped silently:
  - entries not stored are counted by reason, in bundle.json `occupancy` and in the findings
    `occupancy_not_stored`, `occupancy_decoy_groups` and `occupancy_cells_truncated` /
    `occupancy_cells_unparsed`;
  - a TMT or SILAC dataset gets `occupancy_not_ingested`.
- **`OccupancyState.intensity_unassigned`**: the run's intensity cell exists but its protein could
  not be told from the sequences. The first version called this `count_only`, which claims nothing
  was quantified; the test fixture caught it.
- **`ptm_pairs` takes ptmQtl's site grain and per-species pooling** (D31):
  - `feature_type`, with the new `FeatureType.ptm_site_canonical` for pooled cross-dataset site keys;
  - `scope` may be `meta:<species>`;
  - pooled rows carry `datasets`, `n_datasets` and `n_datasets_agreeing`;
  - `n` always counts runs and is NULL where unknown, never a dataset count;
  - `value` is nullable: ptmQtl writes 1,065 type-P rows with no co-occupancy value.

  Nothing is served into it yet: ptmQtl's engine is unreleased (D30).

### Verified on real data (scratch ingest of four datasets, not served)
| dataset | rows | quantified / floor / count-only | entries not stored |
|---|---:|---|---|
| PXD036557 | 1,654 | 1,528 / 69 / 57 | 9, all decoy groups |
| PXD051644 | 5,691 | 4,724 / 837 / 130 | 8, all decoy groups |
| PXD027318 | 16,737 | 12,293 / 3,243 / 1,201 | 263, all decoy groups |
| PXD032202 | 18,764 | 14,251 / 3,430 / 1,083 | 293, all decoy groups |

- PXD036557's 1,528 / 69 / 57 is exactly what aging counted by hand in that search (QuantProject v3.2).
- Every non-decoy entry landed on an existing `ptm_sites` key, and no cell needed realigning.
- Against ptmQtl's recomputation (their bundle, test data only), wherever both have an intensity
  value they agree to 4 decimals for 3,089 of 3,162 sites (PXD027318), 4,766 of 4,806 (PXD032202) and
  208 of 208 (PXD036557).
- ptmQtl's 70,578 pair rows fit the new `ptm_pairs` shape, with 0 duplicate keys. 3 of them break
  their own `a < b` order, which is reported to them.

## [0.20.0] - 2026-09-25

**The runner (G64, D27/D28). Schema 0.0.9 -> 0.0.10 and `CATALOG_VERSION` 5 -> 6, so every bundle
and every catalog re-ids; `INGESTER_VERSION` stays 0.14.0, because no ingested row changed.** A
0.19.x bundle cannot join a 0.20.0 catalog (the catalog refuses mixed schema versions), so this is one
re-ingest. An operator who has not yet re-ingested for 0.19.1 can skip it and do only this one: the
only 0.19.1 row change (PXD051644's runs) is carried forward.

### Added
- **`datarepo run <engine> <PXD...> --store <store> --input ROLE=PATH ...`**: the instance
  operator runs a RELEASED engine on stored data. Its output is an **engine artefact** at
  `<store>/_engine/<engine>/<artefact id>/` (`run.json` plus one Parquet per table), written beside
  the bundles and never inside one. The artefact id is a sha256 over the engine, its release, every
  input's role and sha256, the definition id, `runner.RUNNER_VERSION` and the schema version, so the
  same run twice is "already done". The runner refuses:
  - an editable datarepo, or one installed from a directory that is not a clean git clone (aging 063).
    It records the install's commit (or wheel sha256) in every artefact;
  - a pyMzLib that is not a released package;
  - an input that does not hash to its record, including a searched database that no longer hashes to
    what the bundle recorded.
- **The first engine, `logs.resolve_genes`** (pyMzLib `proteins.resolve_genes`, under
  `logs:DEF-GENE-RESOLUTION v1`). It makes one artefact per searched **target** database, so every
  dataset that searched that database shares one resolution. The contaminant database is never
  resolved. Inputs: `gene_set`, `xref` (required; without it the run is not v1) and `logs_manifest`,
  which is used to check the run and is not hashed. The rows are refused unless every one carries the
  manifest's gene set, xref and release.
- **Core table `gene_resolutions`** (schema 0.0.10): logs' rows as mzLib writes them, plus
  `definition_id`, with enum `GeneResolutionOutcome`.
- **go's per-row evidence on `protein_localizations`** (the same schema change, as D28 decided):
  `protein_group`, `q_value`, `n_members`, `n_with`, `inherited`, `propagated`. The go reader fills
  them. `annotation_status` is not stored, because every stored row is `annotated`.
- **Catalog:** `build` loads each engine artefact run on a database a catalog bundle searched, and
  hashes them into `catalog_id`. It refuses two artefacts for one database rather than choosing
  between them. A database with no artefact is reported in `catalog_checks` (kind
  `engine-coverage`) and does not fail the build. New tables:
  - `catalog_engine_artefacts`;
  - `dataset_databases`: every database each search read. `datasets.search_database` names only
    the proteome;
  - `protein_genes`: target proteins joined to their gene rows through a database their dataset
    searched. Contaminants are excluded, and so is a protein whose `is_contaminant` is NULL.

### Verified on real data (scratch run, not served)
PXD036557 (human) and PXD051644 (rat) were re-ingested on this code, and the engine was run with logs'
e116 inputs:
- the human proteome gave 20,899 rows, the number logs' reference and our LOGS-D1 (logs 019) have;
- the rat proteome gave 9,048 rows, with the outcomes logs 020 reports;
- the rat isoform database got its own artefact (17 rows);
- the gene_resolutions key has 0 duplicates, and a second run wrote nothing.

`protein_genes` covers 3,774 of 3,774 human and 5,025 of 5,025 rat target proteins. Joining through
`datasets.search_database_sha256` instead would have missed the rat's 11 isoform-database proteins.

### Fixed
- `examples/minimal_bundle.yaml` lacked `enrichment_mixed`, which schema 0.0.9 made required, so CI's
  "Valid examples validate" step had failed on every push since 0.18.0.

## [0.19.1] - 2026-09-25

**`INGESTER_VERSION` 0.13.0 -> 0.14.0, so every bundle re-ids. Rows change only in a dataset whose
search excluded files. Schema (0.0.9) and `CATALOG_VERSION` (5) are unchanged**, so 0.19.0 and 0.19.1
bundles can share a catalog, and a producer can move one dataset at a time. Answers DATAREPO-51.

### Fixed
- **A file the search excluded became a run** (DATAREPO-51, aging 064, their D52). aging now leaves a
  blank or failed injection out of the search and records it in the search `provenance.json` under
  `excluded_files`. The QC report still lists it, truthfully, and runs were built from the fetch
  manifest and the QC report, so the file got a run row and run metrics while having no PSMs or
  quantities. Now a file named in `excluded_files` gets no run, no run metrics and no SDRF assay. A
  run-enrichment map entry for it is dropped too, where before it would have refused the ingest.
  Each excluded file is recorded as an `excluded_from_search` finding (severity `info`), which gives
  the producer's reason and the deposited sha256.

  On PXD051644 (the first such dataset), `runs` goes from 24 to 23 and agrees with the producer. The
  `ms2_spectra` check then disagrees: 381,822 in the bundle, 381,923 from the producer. aging's
  `id_rate.ms2` still counts the excluded file's 101 MS2 scans, while MetaMorpheus's `results.txt`
  says 381,822 were searched. The finding is correct and is reported to aging.

## [0.19.0] - 2026-09-24

**`INGESTER_VERSION` 0.12.0 -> 0.13.0, so every bundle re-ids. Schema (0.0.9) and `CATALOG_VERSION`
(5) are unchanged, so 0.18 and 0.19 bundles can share a catalog**, and a producer can move one
dataset at a time. aging had already re-ingested all 24 datasets on 0.18.1 when this was released
(their 061), so this is a second re-ingest for them. Two ingest defects, both found while measuring
something else. Closes G66.

### Fixed
- **A protein's contaminant flag came from the PSM row it shared, not from the protein** (G66).
  MetaMorpheus writes `Decoy/Contaminant/Target` once per peptide-protein match, not de-duplicated,
  and `Accession` de-duplicated (`PsmTsvWriter.cs:229, 258` at `6e152da70`), so the two cannot be
  zipped: the third `|`-joined column in the file to break that way. We gave every accession on a
  row the row's worst letter. A human albumin sharing a peptide with bovine albumin was therefore a
  contaminant, while MetaMorpheus, whose default `TCAmbiguity = RemoveContaminant` drops the
  contaminant copy of any accession also in the target database, called its group `T`. Now:
  - a one-letter cell holds for every accession on the row, because MetaMorpheus collapses it only
    when every match agrees;
  - a mixed cell is decided per accession, from the searched database it was read from (MetaMorpheus's
    own rule: a path containing "contaminant" or "CRAP") and, for an accession in both, the search's
    `TCAmbiguity`;
  - anything still undecided keeps the old rule, under a `contaminant_label_unresolved` finding.

  On the 24-dataset corpus, 494 protein rows move from contaminant to target (278 human, 127 mouse,
  89 rat) and 67 the other way, with none undecided. The `proteins` flag now agrees with
  MetaMorpheus's own single-protein group label in every case: 64,115 target and 897 contaminant.
  Before, it disagreed 76 times.
- **An upstream provenance file overwritten after the search was read as the search's own.** A
  search records each upstream stage's `provenance.json` with its sha256, and the ingester never
  checked it. aging's `db/provenance.json` is one shared file that every database preparation
  overwrites:
  - in 33 of the 38 searches on their disk, it was no longer the file the search recorded;
  - a mouse dataset's bundle carried the record of a human isoform database prepared days after its
    search;
  - re-ingesting unchanged search output moved the bundle id.

  Now a mismatched file is left out, and an `upstream_provenance_changed` finding names both
  sha256s. **All 24 datasets aging serves are affected**: each loses its `db_prepare` record (96 to 72
  provenance records) and gains the finding. Nothing else moved, and the catalog passes 399 checks. The test fixture's placeholder upstream sha256s are now the files' real ones.

## [0.18.1] - 2026-09-24

**No bundle or catalog id moves**: `INGESTER_VERSION` (0.12.0), schema (0.0.9) and `CATALOG_VERSION`
(5) are unchanged, because nothing calls the new reader from `ingest` yet.

### Added
- **`datarepo.sources.go`: the reader for go's two output files** (G53, go 010). It reads an
  annotation file and a category file and refuses either one when it fails a check:
  - it was written by an unreleased mzLib (`#!mzlib_release none`; the refusal names the commit);
  - its five header counters do not recount from the rows at `counter_q_value_max` (go D26, D29);
  - a row disagrees with the header's release or sha256s;
  - a term sits on a group not marked `annotated` (D19), or `n_with` is not the size of
    `accession_used` (D22);
  - an accession sits in two groups;
  - a category file is not the pair of its annotation file: a different release, or a term the
    annotation lacks (coverage, go 009 section 4).

  It emits `protein_localizations` rows (cellular_component only, over `accession_used`),
  `organelle_term_categories` rows and an `annotation_sources` row, and it counts every row it does
  not store.
- **Tested on go's pre-release files.** Both are refused by default. With the pre-release allowed:
  - both pass every check;
  - PXD036557 gives 24,997 localization rows over 781 accessions and 230 category rows;
  - 64,228 biological-process and molecular-function rows are counted as not stored.

  go's six-row fixture is in `tests/data/go`.
- **Not built:** where go's output is stored. That waits on the runner (G64), together with go's
  per-row evidence columns, which need a schema change.

## [0.18.0] - 2026-09-24

**Core schema 0.0.8 -> 0.0.9, `INGESTER_VERSION` 0.11.0 -> 0.12.0 and `CATALOG_VERSION` 4 -> 5, so
every bundle re-ids and a re-ingest is owed; `build` refuses a catalog that mixes 0.0.8 and 0.0.9
bundles.** Three changes that each needed a bump, released together so the corpus re-ingests once.
Answers DATAREPO-39 (aging) and DATAREPO-44 (aging 058); closes G63's manifest path and G15; makes
the three schema fixes promised to go (009 section 4).

Measured before release on all 24 datasets aging serves, re-ingested to a scratch store and
compared with their 0.11.0 bundles: every table other than `quant_values` has the same row count;
every non-zero quantity is unchanged in number and now carries QuantProject's id (checked on 23 of
them against their 0.11.0 bundles); 1,295,912 zero
spectral counts are new rows (below); PXD058611's runs 178-198 read `chemical_probe` and 199-213
`none`, exactly aging's assignment. The scratch catalog builds and passes all 399 checks.

### Fixed
- **The `quant_values` description said "never 0"**, which after the fix below would have led a
  reader to count every spectral-count row as a detection (an agent did: 18 of 18 runs instead of
  15 and 3). It now says a stored 0 is a measured zero, appears only for a count, and that
  detections are counted with `value > 0`.
- **A spectral count of 0 was stored as missing.** Both columns of a protein-group block went
  through the intensity rule, where 0 means "not measured" and becomes no row. QuantProject's
  `DEF-PROT-SPC` says the opposite for a count: *"0 is a real zero here: no qualifying PSM in that
  sample group. Unlike an intensity cell, it is a measurement."* Found by filling in their
  definition text. On the 24-dataset corpus this adds **1,295,912** rows with value 0 (70% of
  spectral-count cells). **A query that counts spectral-count rows as detections now counts every run**; test
  `value > 0` instead. Intensities are unchanged: a 0 or blank intensity is still no row.

### Added
- **Enrichment per run** (G63, aging DATAREPO-39/DATAREPO-44). `runs.enrichment` and
  `runs.enrichment_source`, and `datasets.enrichment_mixed` (also in `dataset_overview`).
  `datasets.enrichment` stays the producer's declaration. A dataset not flagged `mixed_enrichment`
  gives every run its declaration; a mixed one gives NULL unless the manifest's new
  `run_enrichment` names every run. The map is refused if it leaves a run out, names a non-run or a
  run twice, uses a value outside the vocabulary, assigns an undeclared value, or contradicts the
  flag. `run_enrichment` and the `mixed_enrichment` flag are manifest content fields; no other flag
  is. See `docs/ingest.md`. **Not built:** reading `comment[enrichment process]` from an SDRF, which
  would take precedence over the manifest; it waits for a real SDRF that carries it.
- **A `mixed_enrichment` finding** on every dataset whose runs differ, stating the split (PXD058611:
  21 runs `[chemical_probe]`, 15 `[none]`). A filter on `datasets.enrichment` alone gets a mixed
  deposit wrong both ways, and a finding reaches every answer that cites the dataset (D19); the
  column alone was found to be the only clue by an agent given the tools and not the source.
- **An `sdrf_uncoded` finding replaces `sdrf_skeleton` where the SDRF has text but no ontology
  term.** `sdrf_skeleton` said organism part, cell type, disease and individual were "all absent"
  for PXD010115 and PXD034432, whose SDRFs say `Blood serum` and `Urine` without a UBERON term. The
  new finding names the text values and says where they are (`sample_characteristics`).
- The site says when a dataset's runs differ in enrichment, in the summary, the facts and the index.

### Changed
- **The three quant values carry QuantProject's definitions** (G15, QuantProject 003 section 1):
  `QuantProject:DEF-PEP-INT`, `QuantProject:DEF-PROT-INT` and `QuantProject:DEF-PROT-SPC` replace
  `PROVISIONAL:PEPTIDE-INTENSITY`, `PROVISIONAL:PROTEIN-INTENSITY` and
  `PROVISIONAL:PROTEIN-SPECTRAL-COUNT`. The texts are theirs, verbatim, from definitions v3.5
  (`f4bb910`), with their grain-and-unit row appended. No `PROVISIONAL:` definition remains.
- **`protein_localizations` drops `organelle_map_version`** (go 009 section 4). Under go D28 an
  annotation row names no map, so a `required` column there had no true value. It joins to
  categories on (`compartment`, `go_release`).
- **`organelle_term_categories` gains `category_map_name`**, in its natural key: go writes one
  category file per consumer map, and two consumers' maps can share a version. Its description now
  states the coverage check that replaces the lapsed per-row cross-check. Both tables are still
  empty; no reader exists yet (G53).
- MCP `search --kind localization` returns the map name and version with each category.

## [0.16.0] - 2026-09-23

**Core schema 0.0.7 -> 0.0.8 and `INGESTER_VERSION` 0.10.0 -> 0.11.0, so every bundle re-ids and
a re-ingest is owed.** It is timed to ride aging's own manifest correction (enrichment and fractions
for seven datasets, aging 045 section 3), which moves the same ids once. Answers DATAREPO-33
(aging 045), DATAREPO-34 (aging 046), DATAREPO-29/30 (go 004) and DATAREPO-P1/P2/P3 (ptmQtl 002).
Closes G51.

### Fixed
- **A C-terminal modification was stored one past the protein's end, on residue `-`** (G51,
  DATAREPO-33). MetaMorpheus writes it as `KPVADYFL-[mod]`; the ProForma parser appended the `-`
  to the base sequence. It is now the terminus marker. The site is keyed on the peptide's last
  residue at its own position, typed `protein_c_term` when that residue ends the searched protein
  and `peptide_c_term` otherwise, as aging ruled. The ProForma string, and so the peptidoform id,
  is unchanged. On PXD050351 the corpus's one such site becomes
  `PXD050351:P60510:L307:Leucine methyl ester on L@protein_c_term`, and the site check passes.
  A C-terminal site on a protein with no sequence is not typed; it is counted under
  `c_term_no_sequence` in the `unplaced_ptm_sites` finding.

### Added
- **`Enrichment`: `immunoprecipitation`, `proximity_labelling`, `affinity_purification`,
  `chemical_probe`** (DATAREPO-34). Seven of aging's first ten datasets are capture enrichments,
  and `other` could not tell a lysosome TurboID from a kinobead. Values come from the manifest.
- **`peptidoforms.engine_full_sequences`**: the producer's own notation, verbatim, as a set
  (DATAREPO-P3). `peptidoform` is UNIMOD ProForma, which cannot say whether `S[UNIMOD:21]` was
  `UniProt:Phosphoserine` or `Common Biological:Phosphorylation on S`; this column can.
- **`organelle_term_categories`** (go's producer; empty until go's first file): a term's organelle
  category, stored once per (compartment, `organelle_map_version`, `go_release`) instead of on
  every protein row (DATAREPO-29/30).
- **`trait_effects` and `ptm_pairs`** (ptmQtl's producer; shape only, nothing writes them yet): a
  generic per-feature trait effect (two-part hurdle, `estimable_*` flags instead of NULL answers)
  and a two-peptidoform relationship table. aging's `age_effects` is unchanged.
- Natural keys for all three new tables, declared while they are empty.

### Changed
- **`protein_localizations` drops `organelle_label`** and gains `organelle_map_version` and
  `go_release`, the key into `organelle_term_categories`. Its description now cites go's own
  rulings, not the superseded REQ-GO-2..10. The MCP `search` joins the category in.

## [0.15.0] - 2026-09-22

**`INGESTER_VERSION` 0.9.0 -> 0.10.0, so every bundle re-ids and a re-ingest is owed.** aging
study layer 0.2.0 -> 0.3.0, `STUDY_INGESTER_VERSION` 0.3.0 -> 0.4.0. Core schema (0.0.7) is
unchanged. Answers DATAREPO-32 (aging 043) and closes G44.

### Fixed
- **`ptm_sites` put a shared peptide's modifications at the wrong protein positions.**
  `ptm_site_rows` paired the psmtsv's `Start and End Residues In Full Sequence` with its
  `Accession` list by index, falling back to the first span. MetaMorpheus writes that column
  **de-duplicated** -- `P60709|P63261|Q6S8J3` beside `[216 to 238]|[916 to 938]` -- and once per
  occurrence of a repeated peptide, so no index pairing is right, including when the two lists
  happen to be the same length. aging measured the result on their ten-dataset catalog: 2,266 sites
  at positions no alignment supports, 2,166 real sites missing, 1,452 naming a residue not at that
  position, 297 beyond the protein's length (gamma-actin carrying POTE-E's numbering). **All at
  ambiguity levels carrying protein ambiguity, none at level 1**, which is why the level filter hid
  it and why release v0.1 (cut under that filter) is unaffected. Sites are now placed by finding
  the peptide in each member protein of the searched database and emitting every occurrence, as
  MetaMorpheus's occupancy code does. `site_type`'s initiator-methionine test reads the residue
  before the peptide from the same sequence, because `Previous Residue` is collapsed the same way.
- **Decoy `Protein.organism_name` is NULL** (G44). MetaMorpheus wrote a species for some reversed
  decoys and not others: 11,804 of 11,804 decoys had none in PXD024803, but only 149 of 7,157 in
  PXD023381, so the rest carried a species name.

### Added
- The ingest reads **every protein database in the search provenance's `inputs`**
  (`sources/protein_db.py`; UniProt XML and FASTA, accession and sequence only), checks each
  against the sha256 the search recorded, and **stops on a mismatch**. They are hashed into the
  bundle id under `protein_database:<file name>` and never copied into the bundle.
- Finding **`unplaced_ptm_sites`**, with counts in `bundle.json` under `protein_databases`: pairs
  that could not be placed are counted rather than guessed.
- **Every ingest checks its own sites**: each written site's residue against its position in the searched sequence, recorded in `bundle.json` as `protein_databases.site_residue_check`, with a `ptm_site_residue_mismatch` finding on any failure. The check aging ran from outside to find this now runs on the path that cannot be skipped.
- **`tools/verify_ptm_sites.py`**: the same check from the written Parquet, for a bundle you did not build. `--db` checks bundles built before 0.15.0, and it fails on aging's current 0.9.0 bundles (PXD036557: 29 wrong residues, 4 beyond length).
- **`docs/ingest.md` "Reproducing a bundle"**: the inputs that must be byte-identical, now including both searched databases, and what happens when one is missing.
- `lxml` in the `readers` extra; the standard-library fallback is tested to read identically.
- **`age_effect_refusals.organism`** (NCBITaxon, required, denormalised, outside the key), as on
  `age_effects` (aging 042 section 2).
- The test fixture carries two small databases cut from the real ones, so the suite exercises
  alignment end to end.

### Verified, on all ten of aging's datasets (scratch store, not aging's)
Every target site checked against the searched sequence by `tools/verify_ptm_sites.py`:

| | 0.9.0 (aging's current bundles) | 0.15.0 |
|---|---|---|
| residue at its position | 103,551 | **105,482** |
| wrong residue | 1,674 | **0** |
| position beyond the protein | 344 | **1** (see below) |

Residue-level target site keys: 89,300 agree, 1,711 only in 0.9.0 (misplaced), 1,847 only in
0.15.0 (recovered). 7,510 (PSM, protein) pairs are unplaced, and in the three datasets classified
(PXD036557, PXD050351, PXD067622) **every one** is a level 4/5 PSM whose protein carries a
different candidate peptide from the stored one. Row counts in every other table are unchanged,
and every reconciliation check gives the same result as on 0.9.0.

**The one remaining failure is not this defect.** It is the corpus's first **C-terminal**
modification, `KPVADYFL-[UNIMOD:34]` in PXD050351: the ProForma parse leaves the `-` in
`base_sequence` (3 PSMs, 2 peptidoforms) and the site is written with residue `-` at the
protein's length + 1. aging's DATAREPO-26 answer called this hole latent; it is now real, the
0.9.0 bundle carries it too, and the new self-check is what surfaced it (G51).

### Changed
- An ingest now takes about 20 seconds longer: parsing a 1 GB UniProt XML takes 15 s with `lxml`, or
  47 s with the standard library if `lxml` is not installed.

## [0.14.0] - 2026-09-22

**aging study layer 0.1.0 -> 0.2.0, `STUDY_INGESTER_VERSION` 0.2.0 -> 0.3.0.** Core schema
(0.0.7) and `INGESTER_VERSION` (0.9.0) are unchanged, so **no search bundle re-ids and no
re-ingest is owed**. Closes G40, on aging's rulings in their 039 and 040.

### Added
- **`age_effects.organism`** (NCBITaxon, required) and **`age_effects.age_centre_years`** (float,
  required, no n/a). `organism` is denormalised from `dataset_id` on purpose: the pooling guard
  has to be checkable without a join. `age_centre_years` replaces the literal 50 that sat in the
  model formula as a human constant; it moves the intercept and spline/breakpoint knots, never
  `beta`.
- **`age_effect_meta.organism`**, required and the **first component of the key**
  (`aging:DEF-AGE-EFFECT-META v1.2` section 6.4). A human and a mouse effect on one feature id are
  two rows. Nothing stopped them pooling before.

### Changed
- `beta` is documented as **per decade of chronological age, within one organism**, on
  `(age_years - age_centre_years) / 10`, never lifespan-normalised and never with a per-organism
  denominator (aging 040 corrected their own 039, which had said per year).
- `age_mappings` is documented as aging's (their R4): an analysis choice, not sample metadata.
- Both tables hold 0 rows in every catalog, so this costs no migration.

## [0.13.0] - 2026-09-22

**`INGESTER_VERSION` 0.8.0 -> 0.9.0, so every bundle re-ids and a re-ingest is owed.** No schema
change. One defect, found while checking a claim before making it publicly.

### Fixed
- **A collapsed producer column was zipped positionally, and every accession after the first lost
  its value.** MetaMorpheus writes ONE entry when all proteins on a row share it:

  ```
  Accession     = P60709|P63261
  Organism Name = Homo sapiens        <- one entry for two proteins, not a missing one
  ```

  `protein_rows` read `organism_parts[j]`, so `P63261` got an empty string. On aging's four-dataset
  catalog that cost **2,678 uniprot proteins, 4,523 decoys and 9 contaminants** their species --
  in 0.11.0, the release whose entire purpose was handling species correctly. `Gene Name` collapses
  the same way and was affected too (62 rows in 60,000, against 2,062 for organism).
- The same assumption in `add_group_proteins`, where a short gene list could put one protein's gene
  symbol on another.

### The rule, for the case that stays ambiguous
`_per_accession` takes three branches. Counts match -> zip positionally. One entry, many
accessions -> broadcast, because the producer collapsed it *precisely because they agree*.
**Anything else (3 accessions, 2 genes) -> NULL for all of them**, never a positional guess: the
alignment is genuinely unknown, and a real gene symbol on the wrong protein reads as a fact where
a null reads as "not recorded". Where the choice is a guess or a null, only the null cannot be
quoted back as evidence.

### How it was found, which is the part worth keeping
Not by a test and not by the two rounds of agent review, which both missed it. It surfaced because
a thread to aging was about to assert *"MetaMorpheus wrote no species for these seven
accessions"* -- a claim about **another project's output** -- and a claim like that should not be
made without reading their file. Their file had the species. A GitHub issue against MetaMorpheus
was one step from being filed for a defect introduced here the day before.

**A claim about someone else's output is a claim to verify at the source, not from your own
parse of it.**

### Verified
- 346 tests (3 new, each on a real collapsed row from aging's data).
- The seven "speciesless" contaminants resolve: `A2I7N2` is *Bos taurus*, `Q9Z2K1` is
  *Mus musculus*, the amylases are *Homo sapiens*.

## [0.12.0] - 2026-09-22

**No schema change, no `INGESTER_VERSION` change -- no bundle moves and no re-ingest is owed.**
A second pair of agents was run against 0.11.0, one answering aging's benchmark with the source
withheld and one red-teaming it with the source in hand. The benchmark improved (**0 wrong, 9
answered, 9 correct 'no data'** over 20 questions, against 5/5 over 17). The red team broke three
of the five claims, **two of them through fields 0.11.0 had added to prevent exactly that.**

### Removed: per-answer provenance narrowing
The important change is a deletion. Provenance used to narrow to "the bundles named in the rows",
read out of the result's own `bundle_id` / `dataset_id` columns -- and a query can put anything in
a column with those names:

```sql
SELECT max(dataset_id) AS dataset_id, count(*) FROM ptm_sites
-- catalog-wide 38,045 rows, stamped with one dataset's bundle, in the same words a correct
-- narrowing uses. PXD036557's real figure is 2,095. Nobody had to be trying.
```

0.11.0 had "fixed" this by rejecting bundle ids the catalog does not hold. That closed the
reproduction and not the class: a **real** id in a computed column narrows just as effectively.

**Two questions were being answered as one.** *Which frozen data does this server hold?* is a fact
about the server, fixed when it opened the file, that no question can change. *Which slice did this
answer touch?* is a guess read off the query's own output. The first is provenance; the second was
a convenience mislabelled as provenance, which is what made it forgeable.

**And the narrowing was never needed.** `catalog_id` is a hash of the exact (dataset, bundle) set,
so naming it already states precisely which frozen copy of every dataset was available -- the whole
citation, in one field, immune to the entire class. Provenance is now identical on every answer,
inferred from nothing, and says whether the catalog is a **release** (archived, durable) or a
**working build** (rebuilt in place, cite a release instead).

### Fixed
- **A CTE named after a real table was promoted to evidence.** `WITH protein_groups_1pct AS
  (SELECT 'PXD036557' AS dataset_id, 99999 AS n) SELECT *` read **zero catalog bytes** and came
  back with `tables_touched: [{protein_groups_1pct, rows: 8055}]` and a real bundle id attached.
  The true answer is 1,652. Naming a working table after the thing it relates to is an ordinary
  thing to write. CTE names are now subtracted from the parse, ordinary and `RECURSIVE` alike.
- **Opaque table functions read real tables while the envelope named none.**
  `SELECT count(*) FROM query_table('ptm_stoichiometry')` returned `rows: [[0]]` with
  `tables_touched: []` -- the "there is none / we never looked" failure with the guard switched
  off. `referenced_tables` now returns **None for "cannot tell"**, which the envelope reports as
  `tables_touched_undetermined` rather than as an empty list. Its own docstring had warned that an
  empty list means "not determined"; its only caller ignored that.
- **`tables_touched` is a hint, not evidence,** and says so. It reads the query, not the engine.
- **`search` truncated silently.** `search("KRT")` returned `total_hits: 25` beside `rows: 38002`
  when 232 matched, with nothing saying there were more -- while `SEARCH_LIMIT`'s own comment
  claimed it was "how many hits one kind returns before it says there are more". It now reads one
  past the limit and reports `truncated_kinds`, the discipline `sql` already had.
- **The `n_datasets_1pct` caveat fired only when every hit was zero,** so never on the case that
  matters. `EIF1AY` comes back `n_datasets_1pct: 2` and sits in **zero** accepted protein groups;
  585 accessions carry a non-zero count beside a NULL `best_q_value`. It now fires on every
  protein hit, in `search`, which is the tool an agent is told to call first.
- **`empty_tables_mean` asserted a cause it had not established** -- "this result is empty because
  there is nothing to query... say the data has not been delivered" fired on a query that returned
  nothing because the filter matched nothing. It now states the fact and stops. A warning that
  asserts an unchecked reason is the failure it was written to prevent, pointed the other way.
- **Descriptions could describe a newer schema than the catalog being served.** From 0.0.7 code
  over a 0.0.5 catalog, `describe('proteins')` narrated the contaminant-organism fix in the past
  tense and directed the reader to `organism_name`, a column that catalog does not have, while
  `describe('protein_index')` stated `organism` is "NULL for contaminant and decoy entries" and
  printed "[38,002 non-null]" on the same line. **An agent that did the diligent thing and called
  `describe` first came away more confident and more wrong.** Every result carrying a description
  now carries `schema_drift` when the two versions differ, saying the catalog is right.

### Held, under attack
The sandbox again, completely: every escape refused, the watchdog fired, both caps flagged
including the single-oversized-row edge. `tables_touched` was verified correct through UNION ALL,
correlated and LATERAL subqueries, RECURSIVE CTEs, SEMI JOIN USING, derived tables, quoted and
qualified identifiers, SUMMARIZE, QUALIFY, COLUMNS(), FROM-first syntax and unnest -- and a table
name inside a string literal is correctly not a reference. The empty-table and all-NULL guards, the
decoy marking, and the study-layer NO_TABLE/EMPTY_TABLE distinction all held.

### Verified
- 343 tests (6 rewritten against the new contract, 7 new), all passing.
- End-to-end over real stdio against aging's **re-ingested** four-dataset catalog
  `71e48aa46a7c9900`, schema 0.0.7, every bundle written by 0.11.0.

## [0.11.0] - 2026-09-22

**Schema 0.0.6 -> 0.0.7 and `INGESTER_VERSION` 0.7.0 -> 0.8.0, so every bundle must be
re-ingested.** Two ingest defects and one round of MCP fixes, all of them found by pointing two
agents at the 0.10.0 server -- one answering aging's benchmark questions under the no-source-
reading constraint, one trying to break it.

### The measurement that prompted all of it
On aging's top 10 plus seven simpler questions: **5 answered, 5 correctly refused as "no data",
7 near-misses, 0 outright wrong.** The agent never emitted a falsehood, but seven questions had a
live path to one and it avoided them only by reading `describe` carefully first. **D15's bar was
not met**, and is not claimed met now -- it will be re-run.

### Fixed (ingest -- these reach written rows)
- **`producer_counts` applied the PSM notch-resolution rule to peptidoforms, and MetaMorpheus
  does not.** aging's 008 scoped that clause to PSMs; we generalised it, and the docstring
  asserted it "costs nothing on peptidoforms" -- measured on PXD036557 alone, where it is 0. On
  both larger datasets it costs exactly 3, which made **PXD032202's `count_mismatch` finding
  entirely spurious** (21,771 accepted against the producer's 21,771) and gave PXD027318's the
  wrong magnitude and direction. The catalog's `peptidoforms_1pct` view never had the clause, so
  the two paths disagreed -- which D10 says they cannot. The test asserting it checked PSMs only.
  Now `require_resolved_notch` is explicit at both call sites, and the agreement test covers
  peptidoforms. Asked of aging as DATAREPO-27.
- **Every contaminant protein was labelled *Homo sapiens*.** All 339 in aging's catalog read
  `NCBITaxon:9606`: porcine trypsin, bovine albumin (identified at q = 0 in all three datasets),
  horse cytochrome c, E. coli lacZ. The dataset's organism was written first and MetaMorpheus's
  per-accession `organism_name` consulted only as a fallback -- which, for a manifest that names
  an organism, is never. "No non-human proteins were identified" was a falsehood the tools
  supported. `Protein.organism` is now the taxon of the database the entry came FROM (NULL for
  contaminant and decoy entries), and new `Protein.organism_name` carries the producer's species
  string verbatim. **No name-to-taxon mapping happens here** (D1): that is a reference resource
  this project does not own, logged as G36.
- `Protein.organism` was `required: true`, and that is what made it wrong. **A required column
  with no true value gets a false one.** It is now optional.

### Fixed (the MCP server)
- **`datarepo_sql` now returns `tables_touched`, and `empty_tables` when any of them is empty.**
  Six of the seven near-misses reduce to this: every "this table is empty, do not answer from it"
  guard lived in `describe` and `search`, the two tools an agent may skip, and was absent from the
  one `describe`'s own `next` block points at. A join over two empty tables returned `rows: []`
  with an empty envelope. Tables are parsed out of DuckDB's own serialization of the statement, so
  aliases, CTEs and subqueries are seen through and a name in a string literal is not a table.
  **A fourth tool would have to be chosen; an envelope field cannot be skipped** -- which is the
  benchmark agent's argument, and the answer to D12's open question: **no fourth tool.**
- **Provenance is validated against `catalog_bundles` instead of trusted from a column name.**
  `SELECT 'deadbeefdeadbeef' AS bundle_id, count(*) FROM protein_groups_1pct` had a bundle id that
  exists in no catalog returned as the provenance of 8,055 real rows. Unknown ids now fall back to
  the whole catalog and are listed as unrecognised. A *real* id aliased into a result cannot be
  caught by validation, so the wording no longer overstates: it says the ids **appear in the rows**
  and points at `tables_touched`.
- **`search` provenance no longer under-accounts.** It took `dataset_ids_1pct` in preference to
  `dataset_ids`, so a hit reading `n_datasets: 3` came back naming two bundles. Both lists now.
- **Per-column non-null counts**, in both detail modes (60 ms for 31 columns over 1.2M rows).
  `searched_but_empty` fires on `rows == 0`, so a table with rows and a 100%-NULL column was
  invisible to it -- and that is the common case here: aging's `samples` holds 57 rows with
  `organism_part`, `cell_type`, `disease`, `condition` and `cell_line` entirely NULL, and
  `peptidoforms.is_isoform_specific` is NULL on all 394,255 rows while `describe` advertises it as
  the column that answers isoform questions.
- **`search` names the columns it matched**, and flags the ones that are all NULL. `rows: 57,
  hits: 0` read as a considered negative; it is not one when the five columns matched against hold
  nothing.
- **A protein NAME query now says names are not searchable.** There is no name or description
  column in the schema, so `cytochrome c oxidase` returned `rows: 38002, hits: 0` with no caveat
  while COX4I1 and COX19 sat in the table.
- **The derived layer is documented** (`catalog.DERIVED_DOCS`, beside the SQL that builds it).
  `describe('protein_index')` returned `one_row_is: null` and zero column meanings -- in the
  tables `search` answers from. An undocumented column gets read as whatever its name suggests,
  which is how `n_datasets_1pct` became "identified at 1% FDR": it counts peptide-OR-protein-level
  acceptance, and 879 of 9,130 pairs it counts are absent from `protein_groups_1pct`. A test fails
  if a derived table or view has no entry -- the `manifest.CONTENT_FIELDS` shape.
- The `_1pct` views now state the rule they apply, which the `sql` tool description had been
  promising and nothing printed.
- **A study layer with no delivery is reported as present and empty**, not absent. `study_layers:
  []` read as "there is no study layer" and contradicted `describe('tables')`, which marked the
  same eight tables `kind: study:aging`.
- `quant_values.value`'s description now says it holds **several incommensurable quantities**
  separable only by `definition_id` -- intensities (median 1.2e6) and spectral counts (median 3)
  in one column. An agent took a median across it and reported a spurious million-fold LMNA
  difference between two of aging's datasets. The grain rule (U8) broken inside a single column.

### Verified
- 337 tests (18 new), all passing; end-to-end over real stdio unchanged.
- Every fix above has a test named for the wrong answer it prevents.

### Held, under attack
The sandbox. `ATTACH`, `read_csv_auto`, `glob`, multi-statement, `CREATE`, `COPY TO` and
`INSTALL` all refused; the watchdog fired and the connection survived; both caps flagged. **No row
of non-catalog data reached a result.** The red team's verdict on it was HOLDS, and the remaining
risk was entirely in the derived layer rather than in SQL or the sandbox.

## [0.10.0] - 2026-09-22

FRAMEWORK step 3: the local MCP server (D12-D15). **No schema change and no `INGESTER_VERSION`
change, so no bundle moves and no re-ingest is owed.**

**But every catalog re-ids, and nothing in this release touches a catalog.** `catalog_id` hashes
`__version__` alongside `CATALOG_VERSION`, so a release that only adds a server gives the same
bundles a new catalog id. That is the G29 shape one level out -- one version doing two jobs -- and
it is logged as **G34** rather than fixed here, because changing what `catalog_id` covers is a
change to the identity aging cites and belongs in a thread, not in a release that was about
something else. Rebuilding a catalog is cheap and loses nothing (D10), so the cost today is a
rebuild, not a citation.

### Added
- **`datarepo mcp --catalog <path>`**, a stdio MCP server over ONE catalog named by explicit path
  and never auto-discovered (D13). Three tools and no more (D12): `datarepo_describe`,
  `datarepo_search`, `datarepo_sql`. A fourth is added only where aging's benchmark shows a
  specific wrong answer.
- **`--install`** writes the Claude Code config rather than asking for hand-edited JSON, refuses to
  repoint an entry it did not write without `--force`, keeps the rest of the file, and writes
  through a temporary file because that config is the user's whole Claude Code state.
  **`--check`** opens the catalog and answers through the tools without the transport, so a
  failure is the catalog or the tools and never the stdio plumbing. `datarepo doctor` now reports
  the SDK and any registered server, and neither line can make it fail: a machine that ingests but
  does not serve is a normal machine (D8).
- **`sandbox.py`** -- D14 stage one. Measured, not assumed, on DuckDB 1.5.5, and every measurement
  is a test so it cannot quietly stop being true.
- **`_schema_docs.py`**, generated from the LinkML schema by `tools/build_tables.py` beside the
  Arrow schemas, so the column meaning an agent is given is the schema's own sentence and cannot
  drift from the column. CI's `--check` now covers both files.
- The `[mcp]` extra. Optional for the same reason `[readers]` is: the core keeps three
  dependencies, and `ingest`/`build`/`query` never touch the SDK. `serve()` accepts both the 1.x
  `FastMCP` and the 2.x `MCPServer` it was renamed to.

### Measured (the sandbox, and three assumptions that were wrong)
- **`read_only=True` alone is not a sandbox**, restated as a passing test: a read-only connection
  reads any CSV on disk. `enable_external_access=false` closes that and cannot be undone from
  inside the session.
- **It does not close `ATTACH`.** With external access off, `ATTACH 'other.duckdb' (READ_ONLY)`
  still succeeded -- so a query could answer from rows that are not in this catalog, under a
  result labelled with this catalog's `catalog_id`. **That is a D13 violation before it is a
  security one**, and it is the reason `SET disabled_filesystems='LocalFileSystem'` is issued
  immediately after connecting. It is itself one-way, and the already-open catalog serves
  unchanged with it set.
- **D14's own timeout probe had stopped demonstrating anything.** DuckDB 1.5 answers
  `SELECT count(*) FROM range(3000000000)` from metadata in half a second. The watchdog is real --
  a cross join is interrupted at 2.01 s of a 2 s deadline and the connection survives -- but the
  probe that was supposed to prove it had been overtaken by an optimiser and would have passed
  silently. The test now uses a query DuckDB cannot fold.
- `disabled_filesystems` belongs to the database INSTANCE, not the connection: a second connection
  to the same file in the same process inherits it, `current_setting` reads back `''` while it is
  in force, and DuckDB refuses a second connection with a different config outright. So
  `catalog.run_query` cannot open a catalog a `Sandbox` already holds -- irrelevant to the server,
  which is its own process, and a trap for anything that opens a catalog twice.

### The bar (D15)
Not a percentage. Three things exist only so that "no data" is available instead of an invention:
- `search` returns **what it searched**, each source with its row count. `protein_localizations`
  holds 0 rows in every catalog built so far -- the organelle map is `go`'s (D1) and has not been
  delivered -- so "mitochondria" comes back naming the empty table rather than as a considered no.
- An absence is scoped to the datasets actually held, not to proteomics.
- Truncation, decoys and empty tables are labelled in the result: `protein_index` is the search's
  protein LIST, so `LMNA` and `DECOY_LMNA` both match, and unmarked they would read as two
  proteins -- a wrong answer produced entirely by presentation.

### Verified
- 84 new tests (57 tools, 27 sandbox); 319 pass.
- End-to-end over real stdio against the live three-dataset catalog with the mcp 2.2.0 SDK: tools
  listed with their schemas, `search`/`sql`/`describe` answered, every result carrying
  `catalog_id` `f360f3370ff03069`, and `DROP TABLE psms` returned as a structured refusal with a
  hint rather than a stack trace.

### Not done
- **The sqlglot AST allow-list stays deferred** (D14 stage two). It is for the public no-login
  endpoint, which does not exist. What ships bounds blast radius and provenance; it is not
  claimed as a security boundary, because locally the agent already has the filesystem.
- **No fourth tool.** `datarepo_dataset`, `datarepo_protein_profile`, `datarepo_age_effects` and
  the rest of FRAMEWORK section 4's menu are not built: most are thin wrappers over SQL, and
  several answer questions no measurement has asked. One gets built when aging's benchmark shows
  the agent getting a specific answer wrong -- that is D12, and it needs their run, not our guess.
- **The benchmark has not been run.** The harness is ours and the questions are aging's, read from
  their master and never copied (D6/G5). Asked of them as thread 031.

## [0.9.0] - 2026-09-21

Answers aging 027. **Schema 0.0.5 -> 0.0.6, `INGESTER_VERSION` 0.6.0 -> 0.7.0, `CATALOG_VERSION`
3 -> 4.** Released immediately after 0.8.0 and before aging re-ingest, so the two releases cost
them **one** pass rather than two -- see the note at the end.

### Changed
- **`search_modifications` is now `search_modifications_declared`** (G28 / G31, aging 024 §6 and
  027 §4). The old name said "every modification the search considered" and meant "declared". The
  gap is measurable and was found twice independently: all three datasets declare 33 UNIMOD
  accessions while their peptidoforms carry 16, 46 and 57, and `UNIMOD:45` / `UNIMOD:422` are
  placed in all three while appearing in no declaration at all. Both halves are now named
  explicitly, so neither holds the bare name and the difference survives the naming.

### Added
- **`search_modifications_placed`**, derived from the **peptidoforms**, not from `ptm_sites`.
  aging answered the question we asked rather than guessed, and the reason is the one the question
  implied: `ptm_sites` is per *resolved protein position*, so it drops the 210 occupancy sites at
  `pos0`, the 264 with no determinate position, and -- before 0.8.0 -- all 2,091 terminal sites. **A placed view built on it would have reported that N-terminal acetylation was never
  placed in any of the three datasets while 3,085 peptidoforms carried it**: S39 reproduced in a new
  table, in the one view whose whole job is to be trusted about absence. A view trusted about
  absence must draw from the table that loses nothing.
- The view's grain is **accession-or-mass**, stated in its own description rather than left to be
  discovered: a ProForma tag carries a UNIMOD accession or a mass, never an `IdWithMotif`, so
  `_declared` and `_placed` are **not comparable row for row**. For a J8-style mass-silent check
  that is the right grain, because the question is about masses.
- Each tag is classified as exactly one of accession / mass shift / unresolved name, with a test
  asserting the three readings are mutually exclusive.

### Verified
- On the fixture: 4 declared, 5 placed, and **2 placed that were never declared** -- G28's whole
  point, now a query instead of a paragraph.

### Note for the producing instance
- **Re-ingest on 0.9.0, not 0.8.0.** aging committed to a 0.8.0 re-ingest before this shipped; one
  pass on 0.9.0 covers S39, `permitted_responses`, the definition register, the
  `ptm_stoichiometry` correction *and* this rename. Told to them directly in thread 028.

### Not done
- **C-terminal site classification stays out** (DATAREPO-26), and aging measured why it can wait:
  across all three datasets **0 peptidoforms use C-terminal ProForma notation, 0 stored sites carry
  a C-terminal chemistry, and 0 C-terminal chemistries were ever declared to the engine**. The hole
  is **latent, not absent** -- the day a search declares one (amidation being the obvious
  candidate) the same defect appears, and it will be *worse* than S39 because a C-terminal
  placement is written identically to a last-residue one and so produces no signal at all. Their
  recommendation -- raise a `finding` when an ingest meets a declared C-terminal modification, so a
  silent future hole becomes a loud one on the day it first matters -- is accepted and is tracked
  as **G33**. It waits on the `PP` lookup coming from mzLib's loader through pyMzLib rather than
  from anyone's file parser: aging tried three parsing approaches and two were confidently wrong
  (one silently gave `Acetylation on K` the *protein-N-terminal* rule of `Acetylation on X`), which
  is dataRepo 021 §5 reproduced against them.

## [0.8.0] - 2026-09-21

Answers aging thread 024. **Schema 0.0.4 -> 0.0.5 and `INGESTER_VERSION` 0.5.0 -> 0.6.0, so every
bundle must be re-ingested** -- once, for all of the below, rather than once per change.

### Fixed
- **2,091 terminal PTM sites at q<=0.01 were never written, and nothing said so** (aging 024 §4,
  their S39; the count is aging's post-fix corpus measurement in their 028 -- their pre-fix estimate
  of 1,367 was retracted in 029 as having been taken at the wrong grain). A single `continue` skipped every modification placed at a peptide N-terminus, so
  `ptm_sites` held **zero** rows for 3,085 peptidoforms and 18,566 PSMs that `peptidoforms` held in
  full. Six chemistries, led by `UNIMOD:1` acetylation with 12,448 PSMs. The 239 `UNIMOD:1` rows
  that *were* written are all `on K`, so a reader querying `ptm_sites` for acetylation got a
  lysine-only answer with nothing marking the absence. N-terminal acetylation is co-translational,
  among the most abundant marks in any proteome, and governs the N-degron pathway -- protein
  turnover, which is proteostasis, which is a hallmark this repository exists to measure. A
  projection gap, not a data-loss gap: nothing was ever missing from the bundle.

### Added
- **`PtmSite.site_type`** and the `SiteType` enum (`residue`, `protein_n_term`, `protein_c_term`,
  `peptide_n_term`, `peptide_c_term`), ruled by aging 024 §4 -- the same ruling they gave
  QuantProject, so it costs no new concept. A `site_type` rather than a positional convention
  because **a protein N-terminal acetylation and an N6-acetyllysine on residue 1 are different
  chemistries at the same coordinate**, and a key that cannot separate them will eventually merge
  them. A terminal site is keyed on the residue it actually sits on, never on a sentinel position
  or the string `N-term`.
- **`Dataset.permitted_responses`** (aging 024 §7): an **allow-list** of what a dataset may be used
  for, empty meaning unrestricted. Positive rather than a bar because a deny-list fails open -- a
  response type added later would be silently permitted on a dataset nobody re-examined. A real
  column rather than a `flags` string, because a restriction a query cannot honour without parsing
  prose is not a restriction. It is in `manifest.CONTENT_FIELDS`: two bundles over the same rows,
  one usable for site localization and one not, are **not the same object**, so changing a
  restriction re-identifies the bundle. That is the exact opposite of the `reason` case and the
  same one-sentence test applied honestly -- *does this change what the rows mean*.
- **A study delivery declares its own definition register** (aging 024 §2a). They asked for the
  `definition_id` check we offered, and corrected its target: their definitions are not produced by
  a search and have no business in a search bundle, so the core `definitions` table is the wrong
  register. `study.yaml` gains `definitions:`, and an id not among them refuses the write. A
  delivery declaring none is not checked, so a producer who has not adopted the register is not
  silently held to a stricter contract; declaring one opts fully in.

### Changed
- `PtmSite.residue` is now **nullable**, and for a terminal site holds the residue the modification
  sits on rather than the string `N-term`.
- `bundle.INGESTER_VERSION` 0.5.0 -> **0.6.0** (the ingest path now derives and writes different
  rows) and `SCHEMA_VERSION` 0.0.4 -> **0.0.5**. Both are in the changelog because both force a
  re-ingest, which is the rule given to aging in 022 §4.
- `study.STUDY_INGESTER_VERSION` 0.1.0 -> **0.2.0** (the study path now reads and enforces a
  register).

### Verified
- **No existing `ptm_site_id` moved.** aging attached that condition to the ruling, and it is met
  structurally: the site type joins the key **only** when it is not `residue`. Re-ingesting the
  fixture across the change: **33 -> 36 sites, 0 ids lost, 0 carried-over rows changed any value**,
  3 gained and all three terminal.
- **The initiator-methionine case is handled, and it is the common one, not an edge case.**
  Co-translational N-terminal acetylation follows Met excision, so the modified residue is
  **residue 2** and the peptide's previous residue is the excised `M`. A rule of "peptide starts at
  residue 1" would label the most abundant terminal chemistry in the proteome `peptide_n_term`.
  Both fixture acetylations are of this shape and are classified `protein_n_term`; the fixture's
  `Ammonia loss on C` at span `[52 to 81]` stays `peptide_n_term`, which is the counter-case that
  stops the rule degenerating into "everything terminal is a protein terminus".

- **`ptm_stoichiometry` now matches the shape accepted in thread 012** (aging 026), corrected while
  the table still held 0 rows. Five changes were accepted in 0.4.0's cycle and then missed by three
  releases -- a dropped commitment rather than a decision, and each one is a change to what an
  existing number MEANS rather than an addition beside it, so it stops being free the moment a
  bundle carries a row. `n_modified_psms` / `n_covering_psms` replace the peptidoform counts (an
  ambiguous PSM counts in the denominator of every position it covers, so the old columns were a
  different population *and* a different unit, with no arithmetic connecting them);
  `modified_fraction` splits into `modified_fraction_count` and `modified_fraction_intensity`;
  `intensity_is_floor` arrives; `uncertainty` is dropped because neither estimator produces one and
  a numeric column gets filled anyway; `assay_id` is documented as the sample group, which is the
  grain occupancy is actually computed at. **The split is the one that was not cosmetic:** 0.6.0
  gave `age_effects` an `estimator` enum *because count- and intensity-based occupancy differ
  threefold and must never be averaged*, while the core table it draws from still had one column
  forcing exactly that average. The rule was enforced one layer up and broken one layer down. Four
  tests now fail if the shape drifts back.

### Not done, and why
- **C-terminal placements stay `residue`.** A modification on a peptide's last residue and one on
  its C-terminus render identically in a MetaMorpheus full sequence (`...K[mod]`), and the mod
  file's `PP` line -- the only thing that could separate them -- is not parsed by `modlist`.
  Guessing would move existing ids on no evidence. Raised as **DATAREPO-26**.
- **`search_modifications` is not yet split** into `_declared` and `_placed` (aging 024 §6, our
  G28). The rename is agreed; what is not settled is which table the "placed" view derives from --
  `ptm_sites` is per-protein-position while aging's own measurement came from peptidoform ProForma,
  and the two differ for a placement with no resolved protein position. Tracked as **G31** and
  asked in 025 rather than guessed in a release that already moves every bundle id.

## [0.7.0] - 2026-09-21

### Added
- **`datarepo study`: how a study layer's rows actually reach the repository** (DATAREPO-20(a)).
  An `age_effect` is the output of a modelling stage that runs long after a search, so it cannot
  arrive the way a PSM does. It now arrives as its own **study bundle** -- separately
  content-addressed, under `<store>/_study/<layer>/<bundle-id>/` -- written from a `study.yaml`
  delivery manifest that names one file per table. `.parquet`, `.tsv` and `.csv`, with the delimiter
  taken from the extension rather than sniffed, and list columns split on `;` in text formats.
  Reference: **[docs/study.md](study.md)**; a worked, tested delivery is in
  `examples/study_delivery/`.
- **`datarepo build --study <layer>=<id>` / `--study-latest <layer>`** loads a delivery beside the
  search bundles. Study bundles are **opt-in**: a build that names no layer gets the empty tables it
  has had since 0.6.0, and now says which deliveries were on offer. `--study-latest` is refused with
  `--release`, for the reason D11 refuses `--latest` for datasets.
- Every study row carries `study_layer` and `study_bundle_id`. Deliberately not the core's
  `dataset_id` / `bundle_id`: a study bundle spans datasets, and an `age_effect_meta` row is pooled
  across several by construction, so stating one would be false.
- `catalog_study_bundles`, and two new check kinds refused at build time: `study-unique` (no table
  repeats its declared key) and `study-reference` (`age_effects.dataset_id` and
  `age_effect_refusals.dataset_id` name datasets the catalog holds, `sample_ages.sample_id` a sample
  it holds, `clock_features.clock_id` a clock it holds). An age effect for a dataset the catalog
  lacks is **refused, not dropped** -- section D's answer would otherwise come back smaller than the
  delivery supports, with nothing to say why.
- `integrity.STUDY_REFERENCES`, and `study.STUDY_CONTENT_FIELDS` / `STUDY_NON_CONTENT_FIELDS` with a
  test that fails on an unclassified manifest field -- the same discipline as
  `manifest.CONTENT_FIELDS`, one object over.
- `datarepo inspect` summarises a study bundle as well as a search bundle.

### Changed
- `CATALOG_VERSION` 2 -> **3**, and `catalog_id` now hashes the loaded study bundle ids. A catalog
  built with a delivery of age effects and one built without it answer 46 of aging's benchmark
  questions differently; sharing an id would make them indistinguishable to anyone citing one.
- `bundle.table_from_rows` is now a thin wrapper over `bundle.rows_to_table`, so a study layer's
  rows go through **exactly** the core's coercion and its two refusals. That is what makes
  `DEF-AGE-EFFECT v1`'s rules enforced rather than documented: a `beta` with no `se` is a write
  error, and a refused fit has nowhere to put a null `beta` because it has a table of its own.
- `study.STUDY_INGESTER_VERSION` (0.1.0) is the only version in a study bundle's content hash --
  a third instance of the same rule, separate from `bundle.INGESTER_VERSION` and `__version__`
  because the three paths move independently.

### Unchanged on purpose
- **`bundle.INGESTER_VERSION` stays 0.5.0 and no search bundle id moves.** Nothing in the ingest
  path reads, parses, derives or writes anything differently, and the whole reason a study bundle is
  a separate object is that delivering a model result must never force a re-ingest. A test asserts
  it byte for byte; verified end to end on the fixture dataset, whose bundle id is unchanged.
- **Two columns are deliberately unchecked, and their absence is the point.** `feature_id` resolves
  against nothing (DATAREPO-20(c) asks what a feature's cross-dataset identity even is, and a
  foreign key written now would freeze a guess with the authority of a constraint), and
  `definition_id` is not resolved against `definitions` (whether a study layer's definitions land in
  a search bundle is unsettled).

### Fixed
- **The packaged version had been wrong for four releases.** `pyproject.toml` restated
  `version = "0.3.1"` while the package said 0.7.0, and what was actually installed reported
  `0.1.0` -- three answers to one question. `__version__` is in every `catalog_id`, so an operator
  reconciling "what did I install" against a catalog was reading two different numbers. The version
  is now `dynamic` and read from `datarepo.__version__`, with a test asserting the installed
  distribution and the package agree.

### Note
- **This is the default from thread 022 section 2a, built while the question is still open** (D7).
  aging has not replied. If they want a different hand-over, the reader changes; the bundle and
  catalog contracts do not.

## [0.6.0] - 2026-09-20

### Added
- **The study layer is instantiated** (G19). `schema/study/aging.yaml` goes from a stub to eight
  real tables, generated into `STUDY_TABLES` by `tools/build_tables.py` exactly as the core's are,
  and created by `datarepo build`. `age_effects`, `age_effect_refusals` and `age_effect_meta` are
  transcribed column-for-column from `aging:DEF-AGE-EFFECT v1` and `-META v1`; `sample_ages`,
  `organelle_age_summaries`, `clock_models`, `clock_features` and `age_mappings` carry their
  not-yet-definition-backed status in their own descriptions.
- Enums `AgeResponse`, `AgeEstimator`, `QuantBasis`, `ModelForm` and `FitRefusal`, each carrying in
  its description the benchmark question that forces it to exist.
- `integrity.STUDY_COMPOSITE_IDENTIFIERS`: every study table's natural key, declared while the
  tables are empty, with a test that fails on a study table having no key. `quant_values` shipped
  with none and a duplicated source row wrote one measurement three times.
- Catalog tables are listed with `kind = 'study:<layer>'`, so a caller can tell a layer's tables
  from the core's.

### Changed
- `CATALOG_VERSION` 1 → **2**, and `catalog_id` now hashes each study layer's version. A change to
  what `build` writes must re-id catalogs and must **not** re-id bundles that hold byte-identical
  rows from an unchanged ingest path. Same principle as `manifest.CONTENT_FIELDS`, one level up.
- **`bundle_id` is hashed on `bundle.INGESTER_VERSION`, not on `__version__`.** The package version
  moves for reasons a bundle cannot see -- 0.6.0 is entirely a `build` change -- and hashing it
  would have re-identified every bundle in every store for rows that are byte-identical. The new
  constant is bumped in the same commit as any change to what an ingest reads, parses, derives or
  writes, and it lags `__version__` on purpose. Verified: the three real datasets re-ingest to the
  same bundle ids they had on 0.5.0, and two tests pin both directions. `bundle.json` records both
  versions, because they answer different questions.

### Note
- **Every study table is empty and will stay empty until a producer delivers rows.** Nothing in the
  ingest path writes them; how they arrive is DATAREPO-20. Creating them anyway is the deliverable:
  aging's benchmark distinguishes `NO_TABLE` from `EMPTY_TABLE`, and the 46 questions that need an
  age effect scored the first. Section D's own query -- do organelles age at different rates --
  now parses, joins `protein_localizations` and returns nothing.

## [0.5.0] - 2026-09-20

### Changed
- **`ptm_site_id` is keyed on the search engine's own name for the modification, not its UNIMOD
  accession** (`<dataset_id>:<accession>:<residue><position>:<modification_name>`). A key ending in
  the accession could not be formed for a modification that has none, so those sites were not
  written as nulls -- they were not written at all, and a query for them returned an empty answer
  indistinguishable from "never identified". Across the three ingested datasets that cost **42 sites
  over 10 chemistries** (195 PSMs), of which only one chemistry was ever named in a finding; the
  other nine resolved to a mass but not an accession and left no trace anywhere. `GG (Ubiquitination
  Site) on K` -- the diGly remnant -- has no cross-reference in mzLib 1.0.591, so on a diGly dataset
  the deletion would have been the subject of the experiment (aging threads 019 §3 and 020).
  `PtmSite.modification` is now nullable and `PtmSite.modification_name` is required.
- The bundle content hash covers **the manifest fields that shape content**, not the raw manifest
  entry. Rewording a `reason` used to move the bundle id while every row stayed identical, so two
  sites ingesting byte-identical search output got different ids (aging 019 §1).
  `manifest.CONTENT_FIELDS` / `NON_CONTENT_FIELDS` classify every field with its reason, and a test
  fails on a `DatasetEntry` field that is in neither.
- Schema version 0.0.3 → **0.0.4**; ingester 0.4.0 → **0.5.0**. Both are in the bundle hash, so every
  dataset re-ingests to a new bundle id.

### Added
- Catalog view **`ptm_sites_by_chemistry`**, which restates `ptm_sites` at chemistry grain. The name
  key is one row finer than an accession key where a chemistry arrives under two names (5 sites in
  35,615); this view groups them back, and doing so reproduces the accession-keyed table exactly --
  `n_psms` summing, `best_q_value` taking the minimum -- on all 35,568 groups, zero mismatches. A
  site with no UNIMOD term groups on its name, so two unmapped chemistries on one residue stay two
  rows.
- `_site_key_name` refuses a modification name containing ':', which is the key separator. Every
  name MetaMorpheus writes is `<id> on <residue>` and carries none; a colon means the mod token did
  not parse, and there is then nothing honest to write.

## [0.4.0] - 2026-09-20

### Added
- **Lossless duplicate collapse** (AGING-Q2). Rows sharing an identifier and identical in every
  column collapse to one, recorded in `bundle.json` under `collapsed_duplicates` and as a
  `collapsed_duplicate_rows` finding (severity info). Rows sharing an identifier and differing
  anywhere still refuse the bundle. PXD027318 ingests: 7,463 protein groups from the file's 7,465,
  and `protein_groups_1pct` 4,478 matches the producer exactly.
- A natural key for `quant_values` -- `(assay_id, feature_type, feature_id, definition_id)`. The
  table had no identifier at all, so three identical group rows wrote three identical spectral-count
  rows and a caller summing intensities would have read the group as three times as abundant.
  Verified 0 duplicates in PXD036557's 50,085 and PXD032202's 141,327 rows before it became a rule.
  `psms` and `findings` are deliberately not collapsible: a row there is an event and the row count
  is itself a reported number.
- `reconcile.metric_conflicts` and the `metric_conflict` finding: `psms_1pct` reaches a bundle from
  provenance *and* from `results.txt` under one definition, and nothing was comparing them.
- Contamination as metrics, not only a finding: `contamination_psm_share` at dataset scope
  (`aging:DEF-CONTAM-PSM v1`) and `contamination_intensity_share` **per run**
  (`QuantProject:DEF-QC-9 v2`), one row per file, keyed on the deposited `run_id`. On PXD036557: 18
  per-run rows spanning 0.0264-0.1892 against a 7.0% dataset figure.

### Changed
- The five provisional definition IDs carry aging's published ones with their text verbatim:
  `aging:DEF-PEPTIDE-1PCT`, `DEF-PROTEINGROUP-1PCT`, `DEF-MS2`, `DEF-RUN-MINUTES`, `DEF-PRECURSORS`.
  The three QuantProject quantities stay `PROVISIONAL:` -- an ID implying a ruling that has not
  happened is worse than a placeholder.

## [0.3.0] - 2026-09-19

### Changed
- `ptm_sites` drops the ambiguity-level and target-only filters, because the producer's occupancy
  population applies neither: 1,370 → **1,997** sites on PXD036557, and uncovered occupancy sites
  217 → 29. `PtmSite.best_ambiguity_level` and `PtmSite.target_decoy` keep the old derivation
  available as a `WHERE` clause.
- `datarepo build --release` requires a `--bundle` pin for every dataset and refuses `--latest`
  (D11). A release that can silently pick up a later re-ingest is not a release.
- Schema version 0.0.2 → **0.0.3**.

## [0.2.0] - 2026-09-19

### Added
- **`datarepo build`** (`src/datarepo/catalog.py`): an instance's Parquet bundles into one DuckDB
  catalog. The manifest is the contract here as it is for ingest, so a withdrawn dataset is refused
  with the producer's reason and a dataset with several bundles is pinned (`--bundle`) or taken
  newest (`--latest`) rather than guessed. Tables are materialised so the catalog is one movable
  file; every schema table exists even when empty; every row carries `dataset_id` and `bundle_id`.
- Catalog views `psms_1pct`, `peptidoforms_1pct` and `protein_groups_1pct`, which apply the
  producing search engine's acceptance rule once so the catalog's headline numbers are the numbers
  the bundle reconciled. A test asserts the SQL and the ingester's Python agree.
- Cross-dataset tables `dataset_overview`, `protein_index`, `protein_datasets` and `peptide_index`,
  plus point-lookup indexes. `protein_index` reports both `n_datasets` and `n_datasets_1pct`,
  because `proteins` is the search's protein list rather than its answer.
- Catalogs are content-addressed on their bundles, the schema version and the builder version, so
  rebuilding from the same bundles is a no-op. Row counts, uniqueness and references are re-checked
  against the bundle manifests before anything is served, and the build stages to a temporary file
  so a failure leaves the previous catalog serving.
- `datarepo catalog` and `datarepo query` (read-only SQL, `table`/`tsv`/`json`).
- Catalog reference (`docs/build.md`).
- `Psm.notch` and `Psm.notch_ambiguous`. A search that cannot resolve a match's notch writes its
  candidates separated by `|`, and the producer excludes such a match from its headline count even
  though both q-values pass (aging thread 008, `DEF-PSM-1PCT v1`).

### Changed
- **`*.sdrf.tsv` is now read by pyMzLib**, not by dataRepo. The in-house read existed because
  pyMzLib's generic projection joined header and cells with `;`, which SDRF values contain
  themselves; `pymzlib.sdrf.read` (0.1.1) fixes that and agrees with the deleted code cell for cell
  on real data. SDRF characteristics are copied by position, so a repeated column name is kept
  rather than overwritten.
- The reconciliation predicate applies the notch clause, which closes the last count mismatch:
  PXD036557 now reconciles on all five checks (26,582 PSMs, 5,541 peptidoforms, 1,652 protein
  groups, 18 runs, 266,402 MS2).
- The `readers` extra installs **`mzlib`**, the distribution pyMzLib actually publishes. It was
  declared as `pymzlib`, which is the import name and does not exist on PyPI, so the extra could
  never resolve. Released wheels carry the mzLib bridge, so `PYMZLIB_BRIDGE` is needed only against
  a source checkout; CI installs the wheel and runs the `.psmtsv` tests instead of skipping them.
- Schema version 0.0.1 → **0.0.2** (the two `Psm` notch columns). A catalog refuses bundles from a
  different schema version, so bundles written at 0.0.1 must be re-ingested to be loaded.

### Added (0.1.0 groundwork)
- **`datarepo ingest`** (`src/datarepo/`): one dataset's pipeline output to one immutable Parquet
  bundle. Reads the producing instance's `manifest.yaml` as its contract and refuses any dataset the
  producer did not mark `include`. Parses `.psmtsv` through pyMzLib, translates MetaMorpheus
  modification notation to ProForma 2 with UNIMOD accessions, mints a USI for every PSM against the
  deposited file names, melts FlashLFQ's wide tables to long, and writes 16 tables plus the
  producer's own metadata files and a `bundle.json` naming every input by hash.
- Bundle directories are content-addressed, so re-ingesting unchanged inputs is a no-op and a
  changed input can never overwrite a bundle somebody already cited.
- Reconciliation: every bundle recounts itself against the producer's `results.txt` and provenance,
  using the producer's own acceptance rule, and raises a `count_mismatch` finding for any
  disagreement rather than hiding it.
- Referential integrity is checked before anything is written; a dangling reference stops the write.
- `datarepo doctor`, `datarepo manifest`, `datarepo inspect`.
- Arrow schema generator (`tools/build_tables.py`) so Parquet columns come from the LinkML schema
  rather than a second, drifting list. CI fails on drift.
- Real ingester output checked in as `examples/ingested_bundle.yaml` and validated by CI, generated
  by `tools/build_example_bundle.py`.
- Ingester reference (`docs/ingest.md`) and a test suite with a miniature producing instance.
- Core LinkML schema v0 (`schema/datarepo.yaml`): 27 tables covering catalog, design, PSMs with USIs,
  peptidoforms, protein groups, PTM sites and stoichiometry, glycopeptides, inferred proteoforms,
  long-format quantities, stored annotations, definitions, metrics, provenance and findings.
- Aging study layer stub (`schema/study/aging.yaml`): SampleAge, AgeEffect (with `response`),
  OrganelleAgeSummary, ClockModel, ClockFeature, AgeMapping.
- Schema reference generator (`tools/build_docs.py`) and generated docs (`docs/schema/`).
- Example bundle and a must-fail example (`examples/`).
- CI: schema lint, example validation, a negative test, and a docs-drift check.
- Coverage map of the 168-question benchmark against the schema (`design/SCHEMA_COVERAGE.md`).

### Changed
- `Psm.q_value_notch`, `Peptidoform.best_q_value_notch`, `Peptidoform.target_decoy` and
  `ProteinGroup.target_decoy` added to the core schema. Without them a bundle could not exclude
  decoys from its own peptidoform and protein-group tables, nor reproduce the producer's headline
  counts, which accept a match on both q-values.
- `SearchModification.modification` is no longer required. Metal adducts and engine-specific entries
  have no UNIMOD accession; `name` always identifies the modification.
