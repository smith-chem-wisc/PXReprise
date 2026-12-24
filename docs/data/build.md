# `datarepo build`

Loads the immutable Parquet bundles an instance holds into **one DuckDB catalog**, so questions that
span datasets can be asked in SQL. This is layer 2 of the [architecture](architecture.md) and step 2
of the FRAMEWORK roadmap. Layer 1 — the bundles — stays the product; the catalog is derived from it
and can be deleted and rebuilt at any time without losing anything.

```bash
datarepo build   /path/to/instance/manifest.yaml            # every 'include' dataset
datarepo catalog /path/to/instance/catalog.duckdb           # what went into it
datarepo query   /path/to/instance/catalog.duckdb "SELECT * FROM dataset_overview"
```

The default output is `<store>/../catalog.duckdb`, which for the aging instance is
`F:/aging_data/repo/catalog.duckdb`. `--out` puts it anywhere, which is how a release freezes one
into `releases/<version>/` beside the frozen manifest.

## The manifest is still the contract

`build` reads the producing instance's `manifest.yaml`, exactly as `ingest` does (D9). It does not
walk the store looking for bundles to load. A dataset the producer has since marked `hold` or
`exclude` is refused **with their reason**, even though its bundle is still sitting on disk — a
withdrawn dataset must not reappear in a catalog through the back door.

## Choosing bundles, and refusing to guess

A dataset can have more than one bundle: re-ingesting changed inputs writes a new content hash
beside the old one instead of overwriting it. A catalog holds exactly one per dataset, so when there
is a choice, `build` makes you make it.

```bash
datarepo build manifest.yaml --latest                      # newest bundle per dataset
datarepo build manifest.yaml --bundle PXD036557=6fea2187   # this exact one (prefixes are fine)
```

With neither flag and more than one candidate, it stops and lists them.

**A release must pin.** `--release <version>` requires every dataset to carry a `--bundle` pin and
refuses `--latest` outright, rather than merely defaulting to pinning:

```bash
datarepo build manifest.yaml PXD036557 \
  --bundle PXD036557=84ca279df425c0a2 \
  --release v0.1 --out .../releases/v0.1/catalog.duckdb
```

A release that can silently pick up a later re-ingest is not a release (aging thread 011), and the
failure it would cause is invisible — the catalog builds cleanly and says something different from
what was cited. `--release` is also recorded in `catalog_meta.notes`.

## What it writes

One DuckDB file. Tables are **materialised, not views over Parquet**, so the catalog is one movable
artifact — copy it to a server, mount it in a container, hand it to an agent (D1).

**Every schema table exists**, even the ones no bundle filled, except `psms`. A bundle omits a table it has
no rows for, which is right for a file that is the product; a catalog that did the same would leave a caller
unable to tell "no such table" from "no such rows".

**PSMs stay in the bundles** (catalog format 13, D48 step 2; PXReprise's public-data contract, rule 3). They are
82% of a store's bytes, and nothing a catalog serves needs a row of them. Each dataset's PSM counts are in
`dataset_overview` (`n_psms_1pct`, `n_psms_all`), taken from the counts its bundle recorded at ingest. The PSMs
themselves are each bundle's `psms.parquet`, which DuckDB reads directly:

```sql
SELECT count(*) FROM read_parquet('<store>/PXD036557/84ca279df425c0a2/psms.parquet');
```

**Every row says where it came from.** Each table gains `dataset_id` and `bundle_id` in front of its
own columns. `dataset_id` is taken from the bundle rather than from the row, so the tables that have
no `dataset_id` of their own — `proteins`, `definitions` — get one too. Without it the same UniProt
accession from two datasets would be indistinguishable.

### Views that apply a 1% rule

| View | Rule |
|---|---|
| `peptidoforms_1pct` | target, and the search's own filter, as `datasets.confidence_rule` names it, at or below 0.01: `best_q_value` and `best_q_value_notch` (where there is one) under `q_value_and_notch`; `best_q_value_notch` (else `best_q_value`) under `q_value_notch`; `best_q_value` under `q_value`; `best_pep_q_value` under `pep_q_value`; the PEP q-value where it is in [0, 1], else the notch, under `pep_q_value_or_notch`; `peptide_q_value` under `dia_q_value` (a DIA search, catalog format 19); any other rule passes nothing (catalog format 17, D78) |
| `peptidoforms_1pct.n_psms_1pct` | beside `n_psms` (catalog format 20): the peptidoform's spectra that pass that filter themselves. `n_psms` counts every spectrum, failures included. A build is refused when a dataset's sum exceeds its `dataset_overview.n_psms_1pct` |
| `precursors_1pct` | a DIA search's target precursors: run and global q-value ≤ 0.01 (catalog format 19) |
| `precursors_1pct.co_elutes_with_unmodified` | the search's own warning that a modified precursor is probably its unmodified form's signal (catalog format 21); NULL when not assessed. It filters nothing |
| `protein_groups_1pct` | anything not a decoy — **contaminants count** — with `q_value` ≤ 0.01 |

A rule is not guessable, so it is applied once here rather than restated in every query.
`protein_groups_1pct` is MetaMorpheus's own rule, the one the ingester counts by when a bundle reconciles
itself against `results.txt`, and a test asserts the SQL and the ingester's count agree, so the two cannot
drift: 1,652 protein groups for PXD036557.

`peptidoforms_1pct` is each search's own identification filter, the one its results.txt names, read at
ingest and recorded in `datasets.confidence_rule` (D78; it replaced D55's choice by mzLib's `ChooseTier`
before any release carried it). Every MetaMorpheus up to 1.1.14 is on `q_value_and_notch`. It is the test the ingester applied when it kept
`peptidoform_ions`, and a test runs every combination of rule, status and value through the view's SQL and
through the ingester's test and asserts the same rows pass. It is **not** MetaMorpheus's own peptide count,
that count stays in `metrics`, and the reconciliation compares its own recount against it. `dataset_overview.confidence_rule`
names the rule beside `n_peptidoforms_1pct`, and the site says it beside the count. Up to catalog format 16
the view applied the q-value rule (`best_q_value` and `best_q_value_notch` at or below 0.01) to every search,
which is `q_value_and_notch`.

PSMs keep the q-value rule (target, `q_value` and `q_value_notch` at or below 0.01), with one more clause: a notch that resolved. A search that cannot settle on
one notch reports its candidates separated by `|`, and the producer excludes such a match from its
headline count even though both q-values pass. The ingester counts by it, and that count is
`dataset_overview.n_psms_1pct` (26,582 for PXD036557). In a bundle's `psms.parquet`, `notch` holds the
text and `notch_ambiguous` the conclusion. A catalog built before format 13 has the rule as a
`psms_1pct` view.

**MetaMorpheus's own counts are in `metrics`** (`psms_1pct`, `peptides`, `protein_groups`, `id_rate`, with `scope = 'dataset'`).
The build files one definition that no number cites (catalog format 21): `QuantProject:DEF-TMT-LAYOUT` for each isobaric dataset, and
`QuantProject:DEF-RUN-LAYOUT` for each label-free or DIA one. They say what a comparison may be used for when age follows the channel or the run order.

From MetaMorpheus 1.1.15 a search counts by its own identification filter, so its four numbers follow v2 of their definitions
and an earlier search's follow v1. `metrics.definition_version` says which. The ingest files v1's. The build files v2's (catalog
format 19), from the copies of results.txt and provenance.json in each bundle, so no bundle is ingested again. Compare two counts
only under one version and one filter (`dataset_overview.confidence_rule`).

**A DIA dataset has no PSMs** (catalog format 19). Its `n_psms_1pct` and `n_psms_all` are NULL, and `n_precursors_1pct`
counts its target precursors, each once however many runs found it. Its `quant_scale` is `dia_fragment_area`: a DIA
quantity is a sum of MS2 fragment areas, and is never pooled with a DDA intensity. Where a DIA dataset is served, the
build runs five `dia` checks, and refuses the catalog if one fails:
- a DIA acquisition is read by the DIA rule, and no other is;
- every DIA dataset has precursors;
- every precursor passes both q-values;
- every precursor quantity is in a run that identified the precursor;
- no precursor has a quantity in a run where the search says that it measured none.

**A DIA dataset may have no protein groups:** its operator left them out, or its search wrote none. Then
`dataset_overview.n_protein_groups_1pct` and its `protein_datasets.n_protein_groups` are NULL. A 0 would say that no protein
was found.

Format 18 (PXReprise 1.0.3 and 1.1.0) named no DIA rule in `peptidoforms_1pct`, so it would serve a DIA dataset as one in
which no peptide passed. It called a DIA quantity `label_free_apex` too.

### A view that coarsens a grain, rather than applying a rule

| View | Grain | Rows (3 datasets) |
|---|---|---|
| `ptm_sites_by_chemistry` | one row per (protein, position, residue, chemistry) | 35,610 over 35,615 stored |

`ptm_sites` is keyed on the search engine's own name for a modification, because that is the only
key every site can form -- a chemistry with no UNIMOD cross-reference has no accession to key on,
and keying on one deleted those sites outright. One chemistry can arrive under two names, though
(`Phosphorylation on S` from the search's variable-mod list, `Phosphoserine on S` from a UniProt
annotation), so the stored table is one row finer than a chemistry-level table at 5 sites in 35,615.

This view is where they come back together, and it is the only place that merge happens. Grouping
this way reproduces the accession-keyed table exactly -- `n_psms` summing, `best_q_value` taking the
minimum -- on all 35,568 groups, zero mismatches. A site with no UNIMOD term groups on its name
instead, so two different unmapped chemistries on one residue stay two rows.

From catalog format 19 the view also carries each site's `sequence_window`, its `mzlib_category` and the list
`mzlib_categories`: the category MetaMorpheus wrote the modification under (`Common Biological`, `UniProt`, `Common Artifact`, `Metal` and others;
PXR-R55). The build reads the category from `peptidoforms.engine_full_sequences` into `modification_categories`, one row
per dataset and name, so no bundle is ingested again for it. A row whose names disagree has a NULL `mzlib_category`, never one picked, and all of
them in the list. A
name one dataset writes under two categories has none, and a `modification_category` check names it. On aging's 229
bundles no name did, and 151 of 11,454,027 sites have a name no stored peptidoform carries, so no category.

The direction matters and it is the grain rule doing its work: store at the grain the measurement
was made at, and coarsen in a view. The reverse -- storing the merged row and hoping nobody needed
the split -- is not recoverable.

### The study layer

A **study layer** adds tables keyed on core identifiers and never alters a core table (U5). The core
schema knows nothing about aging, so another reanalysis project could use it unchanged; the
aging-specific tables live in `schemas/datarepo/study/aging.yaml` and are generated into `Tables.Study`
separately from `Tables.Core` (`src/PXReprise.Bundle/Generated/Tables.g.cs`).

| Table | Grain | Definition |
|---|---|---|
| `age_effects` | (dataset, feature, response, estimator, quant_basis, model_form, stratum, effect_kind), and for a stage contrast its stage pair and two levels | `aging:DEF-AGE-EFFECT v4` |
| `age_effect_refusals` | one row per fit **not** performed, with its status | `aging:DEF-AGE-EFFECT v4` §5 |
| `age_effect_meta` | (organism, feature, response, estimator, quant_basis, stratum, tissue, acquisition, method_scope, effect_kind, stage_pair) | `aging:DEF-AGE-EFFECT-META v1.7` |
| `age_effects_by_lifespan` | a view: each slope of `age_effects`, with its change per tenth of the species' lifespan (catalog format 19) | `aging:DEF-AGE-EFFECT-META v1.5` §6.4 |
| `sample_ages` | one row per sample | not yet definition-backed |
| `curated_sample_characteristics` | (sample, characteristic) | aging's curation, versioned by `curation_version` (aging 078) |
| `organelle_age_summaries`, `clock_models`, `clock_features`, `age_mappings` | — | not yet definition-backed |

**They are empty unless a delivery is loaded, and the catalog creates them either way.** Nothing in
the *ingest* path writes them: an age effect is the output of a modelling stage that runs long after
a search, so it arrives by its own route -- `datarepo study`, which writes a separate study bundle
that `build --study` loads (see **[docs/study.md](study.md)**, DATAREPO-20(a)).

Creating the tables regardless of whether anything filled them is the point -- `NO_TABLE` and
`EMPTY_TABLE` are different answers, and only the second one says *this repository can hold that,
and holds none of it*. The query section D asks -- do organelles age at different rates -- parses
and joins whether or not a delivery is loaded:

```sql
SELECT pl.compartment, count(*) AS n, median(ae.beta) AS median_beta
FROM age_effects ae
JOIN protein_localizations pl ON pl.protein_accession = ae.feature_id
WHERE ae.effect_kind = 'slope' AND ae.response = 'abundance' AND ae.q_value <= 0.05 AND ae.stratum = 'all'
GROUP BY 1 ORDER BY median_beta;
```

**Loading a delivery is opt-in, and it moves the catalog id.** `--study aging=<bundle-id>` pins one;
`--study-latest aging` takes the newest of the layer version this build carries, and is refused with `--release`. A build that names no layer
gets the empty tables, and says which deliveries were on offer. A catalog built with age effects and
one built without them answer 46 benchmark questions differently, so they cannot share an id.
Loading one also adds `study-unique` and `study-reference` checks, and records the delivery in
`catalog_study_bundles`. Full reference: **[docs/study.md](study.md)**.

**A study layer's version is part of the catalog's identity, and not part of a bundle's.** Adding a
column to `age_effects` must give a different catalog id, because the catalog holds something
different; it must *not* give a different bundle id, because the bundles hold byte-identical rows
from an unchanged ingest path. `CatalogBuilder.CatalogVersion` and `Tables.StudyVersions` are in
`catalog_id` and not in `BundleWriter.BundleId`, which is why adding this whole layer re-identified every catalog and not
one bundle.

### Cross-dataset tables

A bundle can answer "what is in this dataset". Only the catalog can answer "which datasets have this
protein", which is the question the repository exists for.

| Table | Grain | For |
|---|---|---|
| `dataset_overview` | 1/dataset | axes, run and sample counts, accepted identification counts, open findings; from 1.4.5 the deposit each dataset was searched from (`accession`, and for a split's part `split_group` and `split_reason`); from 1.5.0 `confidence_rule` beside `n_peptidoforms_1pct`, and `quant_scale` (`label_free_apex`, `reporter_ms2`, `reporter_ms3`, `reporter_level_mixed`, `reporter_level_not_recorded`): never pool values across it |
| `deposits` | 1/deposit | each ProteomeXchange accession's datasets: one for a deposit searched whole, one per part for a split (1.4.5) |
| `protein_index` | 1/accession | gene, organism, how many deposits have it, and how many have **accepted** evidence for it |
| `protein_datasets` | 1/accession/dataset | accepted protein groups and peptidoforms, best group q-value |
| `peptide_index` | 1/base sequence | how many deposits it appears in |
| `dataset_annotations` | 1/dataset | the producer's notes, flags, status and reason, its declared `sdrf`, the `operator_sdrf` the ingest read in place of any other SDRF (G107) and a split's `split_reason`, from the manifest `build` was given |
| `run_exclusions` | 1/excluded run | runs the manifest's `excluded_runs` leaves out of analysis, with the reason; `run_id` joins `runs` |
| `dataset_restrictions` | 1/dataset/use | uses the manifest's `restrictions` says the whole dataset is unfit for, with the reason; the same uses are listed on `dataset_overview.restrictions` (NULL when the manifest has no entry for the dataset) |
| `dataset_checks` | 1/dataset/check/result | the results of the checks the manifest registers in `dataset_checks` (catalog format 22), and one `not_checked` row, `made_by` `datarepo build`, for each dataset and check with none; a result made on another bundle of the dataset is not served |
| `dataset_fitness` (view) | 1/dataset/check | the worst of those results, with their sentences; `dataset_overview.checks` lists each dataset's states |
| `quantification_methods` | 1/dataset | the search's own `QuantificationMethods.md` (MetaMorpheus #3019), as it wrote it, read from the bundle's copy (`sources/QuantificationMethods.md`), with the sha256 the bundle recorded; no row when the search wrote none (every MetaMorpheus up to 1.1.16). A `datarepo_sql` answer that reads `quant_values` names it, and so does `describe` of `quant_values` |
| `dia_co_eluting_forms` | 1/run/flagged precursor | a DIA search's `AllDiaCoElutingModifiedForms.tsv` (MetaMorpheus #3017, from 1.1.17), read from the bundle's copy (catalog format 21): the modified precursors that are probably their unmodified form's signal, with the evidence |
| `deposit_records` | 1/deposit fetched | from 1.5.0: whether PRIDE had a record (`found`), when it was fetched, its sha256 and the mzLib that read it; no row means never fetched |
| `deposit_contacts` | 1/person/role | PRIDE's lab heads and submitters, every value as PRIDE wrote it, e-mail included (an empty string is NULL) |
| `deposit_references` | 1/paper | PRIDE's citation line, PubMed id (NULL for PRIDE's 0) and DOI |
| `isobaric_channels` (view) | 1/run/channel | from 1.5.0: each isobaric search's design: plex, run, channel, sample (NULL for an `empty` channel), the design's `Sample Type` verbatim, and the run's `reporter_level` (DATAREPO-88 a) |
| `shared_raw_files` (view) | 1/run | runs whose raw file is served more than once, found by `runs.sha256`, never by name: how many copies, which runs, and whether a copy is in the same deposit or another |
| `orthology_species` | 1/snapshot species | from 1.5.0: the registered orthology snapshot's species (Ensembl production names) and the gene set each was built from (`gene_set_sha256`, the value `gene_resolutions` carries) |
| `orthology_genes` | 1/gene/species | every gene of each species' primary-assembly gene set, all biotypes, from the snapshot's `genes/` files |
| `gene_orthologs` | 1/ortholog relationship/direction | every ortholog row Ensembl Compara asserts between two snapshot species, in both directions (`species`, `gene`, `partner_species`, `partner_gene`, `relationship_type`, identities, `is_high_confidence`); paralogs never |
| `gene_ortholog_status` | 1/gene/other species | each gene's one status in each other species: `has_ortholog`, `no_edge_in_shared_tree`, `tree_lacks_target_species` or `not_in_any_tree` |
| `protein_orthologs` | 1/accession link/other species/ortholog/partner link | every target accession with a gene resolution, against every other snapshot species: each gene linked to it, its `status` there, and for `has_ortholog` each ortholog gene and each accession resolving to it, with `partner_n_datasets_1pct` and the view columns of both links (`resolution_source`, `resolution_xref_agreement`, `partner_resolution_source`, ...). Refusals are rows: at least one per accession and species |
| `go_terms` | 1/GO term | from 1.5.0: every term of the served go.obo (`go_name`, `aspect`, `obsolete`, `go_release`) |
| `go_closure` | 1/term/ancestor | each term and every ancestor over `is_a` and `part_of`, the term itself included: join a direct term to `go_id` to propagate it |
| `go_term_categories` | 1/term/category/subcategory | the served category map over every term of the release (`category_map_name`, `category_map_version`) |
| `go_accession_terms` | 1/database file/entry/direct term | every entry of each searched target database file, with its direct GO terms (all aspects) and its own evidence; one term-less row for an entry with none; stored once per file, shared by every search that read it |
| `go_group_members` | 1/search/member accession | each member of a search's non-decoy groups, and the database entry it takes (`annotated_as`; `resolution` `self`, `inherited` or `no_entry`; `entrapment`). No GO |
| `go_group_status` | 1/search/protein group | every non-decoy group once, with go's `annotation_status` (`annotated`, `contaminant`, `no_entry`, `no_go_terms`), `n_terms`, `n_cc_terms`, `entrapment_members`: where a group with no `protein_localizations` row says why |
| `reactome_pathways` | 1/pathway | from catalog format 19: every pathway of the served Reactome release, every species (`name`, `species_name`, `human_equivalent_id`, `in_disease`, `reactome_release`) |
| `reactome_hierarchy` | 1/parent/child | the release's parent-child pairs (a DAG) |
| `reactome_ancestors` | 1/pathway/ancestor | each pathway and every pathway above it, itself included: join a direct pathway to `pathway_id` to roll it up |
| `reactome_membership` | 1/database file/entry/pathway | every entry of each searched target database file, with the Reactome pathways UniProt lists on it, isoform-scoped where UniProt says so; one pathway-less row with its `status` for an entry with none (`shuffled_entrapment` for an entrapment entry other than a foreign-proteome one, which owns none of its references); stored once per file |
| `reactome_species` | 1/database file/organism | the Reactome species code each file's references were checked against (`HSA`), or none and how many references were kept unfiltered |
| `kegg_gene_links` | 1/database file/entry/KEGG id | the KEGG GENES ids UniProt lists, with `kegg_url`: link-outs only, no KEGG content; none for an entrapment entry other than a foreign-proteome one |
| `protein_reactome` | 1/search/member/pathway | each member of a search's non-decoy groups and each pathway it takes, over all the search's files, or one row with its `reactome_status` (`no_reference`, `species_not_covered`, `no_entry`); `release_status` for drift |
| `reactome_group_status` | 1/search/protein group | every non-decoy group once, with kegg's status (`annotated`, `contaminant`, `no_entry`, `species_not_covered`, `no_reference`), `n_pathways`, `entrapment_members` |
| `reactome_group_pathways` | 1/search/protein group/pathway | each pathway a group's members take, with `members`, `members_in_pathway` and `carriers` |
| `reactome_pathway_sizes` | 1/database set/pathway | how many proteins (UniProt entries) the searched databases list in the pathway or below it, 0 included, for each species the set covers (catalog format 22; `kegg:DEF-REACTOME-PATHWAY-SIZE v1`) |
| `reactome_dataset_pathways` | 1/search/pathway | of those, how many the search identified at 1% (`n_identified`), and how many only in groups shared with another protein (`n_identified_shared`); a pathway with none is a row with 0 (`kegg:DEF-REACTOME-PATHWAY-IDENTIFIED v1`) |
| `reactome_pathway_size_range` (view) | 1/pathway | the smallest and largest size over this catalog's database sets, and the human equivalent's |
| `protein_names` | 1/entry/name/kind | every name the searched databases give a protein (`name_kind`), merged over the databases (`n_databases`); `is_main` marks its one full name (catalog format 22; `datarepo.protein_names`) |

The five orthology tables are copied from the snapshot `datarepo run logs.register_orthology` registered
([operating.md](operating.md#4-optional-engines-and-study-results)), through the snapshot's own `views.sql`, in
both layouts: they are small (on aging's store, human, mouse and rat: 200,649 genes, 171,792 ortholog rows, 401,298
statuses and 180,930 `protein_orthologs` rows, built in about 9 s), so neither layout reads the snapshot at query time.
Before reading it, `build` checks the snapshot's files against the registration (`manifest.json` against
`inputs.snapshot_manifest`, every file against its sha256 in the manifest) and fails on a mismatch. The tables are in
every catalog of format 17, empty when no snapshot is registered. `catalog_tables.kind` is
`engine:logs.register_orthology` for the four copied from the snapshot and `derived` for `protein_orthologs`.
`protein_orthologs` answers for the accessions of `protein_genes` (target proteins a search held, no decoy or
contaminant): accession to gene through `gene_resolutions` (each gene of a `multi_gene` accession, and a gene only
Ensembl's xref links), gene to ortholog gene directly for each species pair (never chained), ortholog gene back to the
accessions that resolve to it. Its rows are every link logs wrote; `resolution_source` and the xref agreement columns
let a reader apply the search database's view or v2's default one. A status other than `has_ortholog` says why there is
none (`no_gene`, the bridge's own and given only when no gene is linked to the accession at all, or one of
`gene_ortholog_status`'s three), so an empty join never reads as "not detected". `catalog_checks` rows of kind
`engine-consistency` fail the build if the status counts differ from the ones the registration recorded, if an
accession lacks a row for some species or is both `no_gene` and answered through a gene, or if a resolved gene is not
in the snapshot's gene set. [querying.md](querying.md) has the query for "every ortholog of protein X, with its
peptides and PTM sites".

**GO is reference data from 1.5.0, stored once per database file and per release, never per bundle.** Up to 1.4.5,
`go.annotate_groups` wrote every search's group-by-term rows into an artefact of its own, so a database searched by 34
deposits had its terms restated 34 times; `build` no longer serves those artefacts. Three engines replace it
([operating.md](operating.md#4-optional-engines-and-study-results)), and `build` copies their rows, in both layouts,
into five tables of kind `engine:<engine>`, `artefact_id` on every row, typed and empty when nothing is served:
`go_terms`, `go_closure` and `go_term_categories` from the one `go.categorize_terms` artefact a catalog serves (one
go.obo and one category map, go GO-D9: two are refused); `go_accession_terms` from one `go.annotate_databases`
artefact per target database file the bundles searched; and `go_group_members` from each bundle's
`go.resolve_members` artefact.

**`protein_localizations`, `organelle_term_categories` and `annotation_sources` keep their columns and their rows, and
are now derived at build** (`catalog_tables.kind` `derived`; they stay core schema tables, which no bundle holds). For
each served search, `build` joins each member of its non-decoy `protein_groups` (whatever the q-value) to the entry it
takes (`go_group_members.annotated_as`), the entry to its direct terms over every database file the search read, and
each direct term through `go_closure`, then expands each CC term over the members that carry it, with that member's own
`inherited`, `propagated` and evidence and the group's `q_value`, `n_members` and `n_with`. That is go's definition
`go:DEF-GROUP-GO-ANNOTATION v2` (v1 up to mzLib 1.0.597), computed from the stored tables (go's DEFINITIONS.md), so its
rows and its id are go's: `build` reproduces go's own fixture (`go-view-v2-aad4426b`) row for row, whole and with its
database split into two files, and `go.annotate_groups`' rows for a search. An isoform with no GO of its own takes its
entry's terms (go D37) even when the two are in different database files, through `go_accession_terms.isoform_of`.
`protein_group` is the group's accessions `|`-joined in the bundle's order. `organelle_term_categories` holds, per
dataset, the map's rows for every term the search's groups carry, and `annotation_sources` one row per search, which
every one of its rows cites. `go_group_status` gives every group go's status, so a group with no localization says why,
and go's five header counters (D26) are counts there at `q_value <= 0.01`.

A search is served GO when it has its `go.resolve_members` artefact and each of its target files has its
`go.annotate_databases` artefact; otherwise three `catalog_checks` rows of kind `engine-coverage`, which always pass,
name what is missing, and also count any retired `go.annotate_groups` artefacts left in the store. An isobaric search
writes no `AllQuantifiedProteinGroups.tsv`, so its groups are read from `AllProteinGroups.tsv` (go GO-D14). `catalog_checks` fail the build if a member of
a served search's groups has no `go_group_members` row (dataRepo 028), if an entry a member takes is not in the
search's database tables, if a database term is not a term of the release, if an artefact used another go.obo, or if
an artefact's rows are not all copied. [querying.md](querying.md) has the queries for "the GO terms of a protein" and
"the proteins of a GO term, across datasets".

**Reactome is reference data from catalog format 19 too, in GO's shape** (kegg's `kegg:DEF-REACTOME-MEMBERSHIP v2`, built
by mzLib 1.0.602). Two engines ([operating.md](operating.md#4-optional-engines-and-study-results)) write it, and `build` copies
their rows, in both layouts, into six tables of kind `engine:<engine>`, `artefact_id` on every row, typed and empty when
nothing is served: `reactome_pathways`, `reactome_hierarchy` and `reactome_ancestors` from the one `kegg.reactome_release`
artefact a catalog serves (two are refused); `reactome_membership`, `reactome_species` and `kegg_gene_links` from one
`kegg.reactome_membership` artefact per target database file the bundles searched. `reactome_pathways.in_disease` marks
Disease (`R-HSA-1643685`) and everything under it, from the release's own closure. Which entry each member of a group
takes is go's `go.resolve_members` artefact, read for Reactome as for GO, so a search is served Reactome when it has that
artefact, the release, and a membership artefact for each of its target files; three `catalog_checks` rows of kind
`engine-coverage`, which always pass, name what is missing.

**The membership is stored per file, as GO's is, and the definition's two set-wide rules run at build** over every file
a search read. An organism's Reactome code (the prefix a strict majority of at least 10 of its references carry) is the
code a file of the search read, or, where no file could, the code read over the union of the files' references; a file's
rows with another prefix are then left out. A UniProt isoform with no reference of its own in any of the files takes its
entry's whole-entry pathways (`inherited`), wherever the entry is. An isoform a file's species check left with none of its
own references had one, so it inherits nothing: each membership artefact's run record lists those entries
(`accessions_with_all_references_dropped`, mzLib #1667). An entrapment entry other than a foreign-proteome one (a shuffled
partner, or an entry only the database marks entrapment) reads `shuffled_entrapment` in its file: it owns none of the
references it holds, since a generator may have copied its target's, so it carries no pathway and never inherits (mzLib
#1670). Every entry's status is read again over the union, so an isoform-only file does not make its entries
`species_not_covered`. Then `protein_reactome` gives each member of the search's non-decoy groups (whatever the q-value)
its entry's whole-entry pathways and the isoform-scoped ones of its own sequence, DISTINCT, or one row saying why it has
none: `no_entry`, or its entry's status (`no_reference`, or `species_not_covered`), an entry whose references are all
scoped to other isoforms giving `no_reference` (kegg D20), and a shuffled entrapment entry giving what an entry with no
reference gives: `no_reference` when an entry of its organism has a reference of its own, else `species_not_covered`
(kegg D28).
`reactome_group_status` gives every group the highest of `annotated` > `contaminant` > `no_entry` > `species_not_covered`
> `no_reference` over one member set, and `reactome_group_pathways` each pathway with `members_in_pathway` of `members`.
Entrapment is a label (`entrapment`, `entrapment_members`), never a change to a count. Pathways are the lowest-level ones
UniProt cites; roll them up through `reactome_ancestors`. `build` reproduces mzLib's hand-written expectation for the
definition row for row, whether the search's set is one file or split over several (`ReactomeCatalogTests`).

`catalog_checks` fail the build if a member of a served search has no status, if an entry a member takes is not in its
search's files, if an artefact's rows are not all copied, if one organism has two Reactome codes (dataRepo KEGG-D6), or
if the per-file artefacts cannot give a search's rows exactly. That last refusal covers the one case a file alone cannot
see into: an organism whose code one file read while another file's references of other prefixes, with those the code's
files dropped for that organism (`dropped_foreign_references_by_organism` in their run records), could outvote it. It
does not arise in a UniProt proteome. A pathway id a file cites that the release lacks reads `release_status = 'not_in_release'`,
and a passing `engine-coverage` row counts them per file (release drift). [querying.md](querying.md) has the queries for
"the pathways of a protein" and "the proteins of a pathway".

The three `deposit_*` tables are read at **build** from the records `datarepo pride` kept beside the bundles
([operating.md](operating.md#4-optional-engines-and-study-results)); `build` itself fetches nothing. They are
keyed by the bare accession, so a split deposit's parts share them. Each record's sha256 goes into the catalog id
but not the release id: like the manifest's prose, a record describes the deposit, not the search, and PRIDE edits
it after deposit. A record whose `record.json` no longer hashes to what its fetch recorded is refused.

`dataset_annotations` is taken from the manifest at **build**, not from the bundle. These fields are not
identity (rewording a note must not re-id a bundle), so they never reach a bundle at all; a reworded
note reaches the catalog at the next `build`, with no re-ingest, and moves the catalog id. A dataset the
manifest does not list keeps NULLs and a `catalog_checks` row of kind `manifest` names it.
`run_exclusions` is built the same way. Its runs are still in `runs` and `quant_values`, in the bundles'
PSMs and in every count, so an analysis anti-joins it (`run_id NOT IN (SELECT run_id FROM run_exclusions)`). `build`
refuses an exclusion that names no run of the dataset's bundle.

`dataset_candidates`, the core table that answers "why is PXDn not here?", is also filled at build from
the manifest: its top-level `candidates` key names the producer's discovery census, a TSV with one row
per screened accession (format in [operating.md](operating.md#3-ingest-each-dataset)). It is a fact
about the instance, not about any dataset, so no bundle carries it. The census file's sha256 goes into
the catalog id, and `catalog_meta.notes.candidates` records its path, sha256 and row count.
`catalog_tables.kind` is `manifest` for the table when a census was loaded. `dataset_id` and
`bundle_id` are the catalog's own for the accession, or NULL when the catalog holds none. Two
`catalog_checks` rows of kind `census` always pass and name the gaps: accessions the census includes
that the catalog holds no dataset for (a census may run ahead of ingest), and catalog datasets the
census omits or lists as not included. A manifest without `candidates` leaves the table empty, and
the catalog id is the same as before.

`protein_index` carries both `n_datasets` and `n_datasets_1pct` on purpose. `proteins` is the
search's protein *list*, decoys and sub-threshold matches included, not its answer. An agent asking
"which datasets have this protein" almost always means the second column, so both are there with
names that say which is which. From 1.4.5 both count **deposits** (`dataset_overview.accession`), as
`peptide_index.n_datasets` does: the parts of a split deposit count once, while `dataset_ids` lists each
part.

In a one-file catalog, point-lookup indexes are built on the columns those questions land on —
`peptidoforms.base_sequence`, `quant_values.feature_id`, `proteins.gene` and the rest. List-valued
columns such as `protein_accessions` cannot carry a DuckDB index; the derived tables cover them.

### The differential layer

From catalog format 18, `build` serves each differential stage registered for a served bundle
(`datarepo run differential.register`, [operating.md](operating.md#4-optional-engines-and-study-results)): PXReprise's
differential abundance of one delivered search, under QuantProject's `DEF-DIFF-ABUNDANCE`, computed by mzLib. It sits
beside the bundle, never in it, so re-running the stage costs a registration and a rebuild, never a re-ingest.

| table | one row is | from |
|---|---|---|
| `differential_stages` | 1/registered stage | the stage's `provenance.json`: method, quant style, the design it read, the search's filter, `analysed`, the kinds of its findings |
| `differential_analyses` | 1/analysis | each analysis folder (`mbr_kept`, `msms_only`) and its `DifferentialResults.metadata.json`: counts, design warnings, `settings_json` verbatim, the inputs bound to the bundle |
| `differential_results` | 1/feature/contrast | `DifferentialResults.tsv`, row for row, mzLib's 60 columns typed (an older file's 57, and NULL in the other three); a row with no number says why in `status` |
| `differential_decisions` | 1/ruling | `DifferentialDecisions.tsv`, row for row |
| `differential_exclusions` | 1/sample or file left out | the record's `samples_left_out` and `lost_transfer_files` |
| `differential_findings` | 1/stage finding | the record's `findings`, e.g. `one_condition` for a stage that analysed nothing |
| `differential_files` | 1/file of the stage | every file, kept verbatim in the artefact under `files/<path>`, with its role and sha256 |

Every row carries `dataset_id`, `bundle_id` and `artefact_id`. A results row joins its search's protein group on
`protein_groups.bundle_id = bundle_id AND protein_groups.protein_group_id = dataset_id || ':' || feature_accessions`.
The tables are in every catalog of format 18, empty when no stage is registered; `catalog_tables.kind` is
`engine:differential.register`, and the `engine-coverage` check names the datasets with no stage. Two stages for one
bundle are refused, never one picked, unless one was registered to replace the other (`--replace`). The layer needs no
core schema change, so no bundle id moves.

### The catalog's account of itself

| Table | Holds |
|---|---|
| `catalog_meta` | catalog id, schema and QPX versions, builder version, when, which instance |
| `catalog_bundles` | every bundle loaded: its id, path, when it was written, and whether **its own** reconciliation passed |
| `catalog_reconciliation` | every reconciliation check of every bundle, judged at build: observed, expected, the explained bound and its basis, and a status (format 15) |
| `catalog_tables` | every table with its row count, marked `bundle` / `derived` / `view` |
| `catalog_checks` | every check the build ran, and its result |

`catalog_bundles.reconciliation_ok` carries a bundle's known mismatches forward rather than hiding
them: a bundle whose own counts disagreed with its producer is flagged here, `datarepo catalog`
names the check that failed, and a catalog therefore never looks cleaner than the data it was built
from. PXD036557 was flagged this way until its 12-PSM difference was explained and closed.

From catalog format 15 (datarepo 1.4.1, aging DATAREPO-86) the build judges each check against the
bound the producer's own file format leaves, computed from the bundle's stored rows, so no bundle is
ingested again. `catalog_reconciliation.status` is one of:

| status | meaning |
|---|---|
| `agrees` | the two numbers are equal |
| `explained` | they differ, and the producer's number lies inside the bound |
| `unexplained` | they differ beyond the bound, or the check has no bound |
| `not_compared` | one side has no number |

- **PSMs** (`psms_target_1pct`): the observed count is recounted from `psms.parquet` with the
  ingest's rule, so an entrapment target (`ET`, `T|ET`) counts as a target (DATAREPO-87). The bound is
  [count - counted rows whose q or notch q is exactly the threshold, count + passing rows whose
  notch never resolved]. MetaMorpheus holds the unrounded q-value of a row printed `0.010000`, and
  counts some unresolved-notch rows. Both terms are exact.
- **Peptidoforms** (`peptidoforms_target_1pct`): the count is the ingest's, from the peptide file,
  which the bundle does not keep. The bound is [count - estimated unresolved-notch rows - rows at the
  threshold, count]. The estimate counts each passing peptidoform whose best-scoring PSM's notch did
  not resolve, which is wider than the exact term. `basis` says so.
  - **An isobaric search by MetaMorpheus up to 1.1.13** had its difference `explained` by #2941, with
    no bound, from 1.4.2 to 1.4.5. From 1.5.0 the ingest refuses such a search (it is re-searched on
    1.1.14 or later), so an isobaric bundle is judged as a label-free one is.
- **Protein groups** (`protein_groups_1pct`): when the ingest dropped exact duplicate group rows
  (`bundle.json` `collapsed_duplicates`), the bound is [count, count + those rows]. MetaMorpheus
  before 1.1.13 (#2923) could write one group twice and count it twice (PXD027971: 1,184 against 1,185).
- **Every other check** has no bound. It agrees, or it is unexplained.

`reconciliation_ok` is false, and `reconciliation_failed` names a check, only when the check is
unexplained. `reconciliation_explained` names the explained ones. The site says "differs within the
known file-side limit" for those. Observed and expected numbers are never changed: both stay in
`catalog_reconciliation`, beside the ingest's recorded ones.

## Checks, and what a failure means

Everything is built into a temporary file beside the target and moved into place only once it
passes, so **a failed build leaves the previous catalog serving**.

- **Row counts.** Every table must hold exactly the rows its `bundle.json` recorded. This is the one
  thing a content hash cannot catch: Parquet that was truncated or edited after the manifest was
  written.
- **Identifiers are unique** within a dataset, and **references resolve** within a dataset — driven
  by the same lists in `Integrity` (`PXReprise.Bundle`) that the ingester checks a bundle against, so there is one
  statement of what points at what.
- **Schema version.** A bundle written against a different schema version is refused with the
  version it carries, rather than unioned into columns that no longer mean the same thing.

A failure here is a bug or a damaged store, not a property of the data, so it stops the build. That
is the same line the ingester draws: a Finding is for something true about the dataset, and this
would be something false about the catalog.

## A catalog folder: views over the store, versioned files, a pointer

`--out` decides the layout. A name ending `.duckdb` writes one movable file holding a copy of every row, as before.
Any other path is a **catalog folder** (D48 step 1, PXReprise's public-data contract):

```
catalogs/
  catalog-7af21bbdd37814ef.duckdb    one versioned catalog per build, never replaced
  catalog-511e89f90d259bf9.duckdb    an older one, kept until --keep prunes it
  latest.json                        names the current file, with its catalog_id and release_id
  derived/2b6d2776916b293a/          each deposit's derived rows, computed once (step 2b)
```

- **The bundle and engine tables are views** over the store's Parquet (`quant_values`, `peptidoforms`, `proteins`, ...), with
  `dataset_id` and `bundle_id` written into each view per file, so a filter on one dataset reads that dataset's files
  only. `samples`, `metrics`, `definitions` and `findings` are still copied, because the build changes them. The derived
  tables, the study tables, the manifest's tables and the catalog's own tables are copied too: they are small. A
  catalog folder is megabytes, not tens of gigabytes, and a build copies only its smallest tables.
- **Each deposit's derived rows are computed once** (D48 step 2b) and kept in the folder, under
  `derived/<derivation id>/<dataset>/<bundle>/`: its `dataset_overview` row, its `protein_datasets` and
  `search_modifications_placed` rows, and the partial rows `protein_index` and `peptide_index` are aggregated from. They
  are the same SQL a one-file catalog runs over the whole corpus, run over that deposit's own files. A later build
  reuses them while the bundle and the derivation id are the same. The id hashes that SQL, the catalog format, the
  schema and DuckDB's version, so a change to any of them derives every deposit again, once. `protein_datasets` and
  `search_modifications_placed` are views over those files; `dataset_overview` and the two indexes are copied. A
  deposit's directory is written beside its final name and moved into place whole, `derived.json` (each file's row
  count) last, and one whose files no longer hold those rows is derived again. On aging's store (170 deposits) the
  directory is 155 MB, about 0.9 MB a deposit; `build` prints how many deposits it computed and how many it reused.
- **A build writes a new file and then the pointer.** No file a reader holds is ever replaced: an MCP server or a
  script keeps the catalog it opened, and the next one opened gets the new file. `latest.json` is written beside
  itself and moved into place, so a reader never sees half of one. An unchanged rebuild writes nothing and points
  `latest.json` at the existing file again.
- **`--keep N`** deletes the folder's catalog files beyond the newest N, never the current one and never one built
  for a release (`--release`).
- **Two ids.** `catalog_id` names one catalog file, and hashes the builder, the layout and (for a folder) the store's
  path. `release_id` names the data: the schema and the bundles, study deliveries and engine artefacts. A folder and a
  one-file catalog of the same bundles share their `release_id`. Both are in `catalog_meta`, with `layout` (`views` or
  `copies`), `data_root` and `derived_root`. The MCP sandbox for a folder allows those two directories and nothing else.
- **Checks.** The row counts are checked against every bundle's `bundle.json` in both layouts: a copied table is
  counted in the catalog, and a view's files (and the PSMs) from each Parquet file's footer. A folder build does not
  re-run ingest's uniqueness and reference checks over every table: each bundle passed them when it was written, and
  every identifier is namespaced by its dataset. `catalog_checks` has one `integrity` row saying so.
- **The views read the store where the build found it.** Moving the store means rebuilding the folder catalog. The
  store must be one folder, holding the bundles, `_study/` and `_engine/`; the build refuses otherwise.

Every reader takes the folder or its `latest.json` in place of a file: `query`, `catalog`, `site`, `publish` and
`mcp`.

## Rebuilding is cheap and idempotent

The catalog is content-addressed on the bundle ids, the schema version and the builder version, like
a bundle is on its inputs. Building again from the same bundles prints `unchanged` and does nothing;
`--overwrite` forces it. Changing any bundle, the schema or the builder gives a new catalog id.

A build writes the new catalog beside the output as `.<name>.<catalog id>.building` and moves it into
place only at the end, after checking that the file is as long as DuckDB's own header says. Beside the
staged file it records which process is building it (`.building.owner`). A killed build cannot clean up
after itself, so every build first removes the staged files whose builder is no longer running, and
prints `removed` for each (DATAREPO-83). A staged file from 1.3.2 or earlier has no such record. On
Windows it is removed when nothing holds it open. Elsewhere it is left alone and named in a `note`. A
second build of the same catalog while one is running is refused.

A catalog that has lost its tail since it was built still opens and answers until a query reaches the
missing part. The MCP server checks the file's length when it opens a catalog, and refuses a short one
by name.

## Querying it

```bash
datarepo query catalog.duckdb "SELECT * FROM dataset_overview" --format tsv
datarepo query catalog.duckdb "
  SELECT i.gene, d.dataset_id, d.n_peptidoforms
  FROM protein_index i JOIN protein_datasets d USING (protein_accession)
  WHERE i.gene = 'LMNA'"
```

The connection is opened read-only, so a statement that tries to change the catalog is refused by DuckDB itself. It is
not a sandbox: this is your own shell, and with `--limit 0` a `COPY ... TO` writes its file. The sandbox is
[`datarepo mcp`](mcp.md)'s.
`--limit` caps the rows (50 by default, `0` for none) and `--format` is `table`, `tsv` or `json`.

Any DuckDB client works just as well — this is one ordinary `.duckdb` file. The MCP tools
([mcp.md](mcp.md)) read the same catalog rather than a second code path.

**One trap worth knowing.** `quant_values` is long (D5): a protein group in a run has **two** rows,
an intensity and a spectral count, told apart by `definition_id`. A query that forgets to filter on
it gets both, and they are not comparable. Every number in the catalog carries the definition ID of
the project that defines it; `definitions` holds the text, and the ones named `PROVISIONAL:*` say in
their own text that they are not published yet (G15).

## Not in the catalog yet

- **Releases.** `releases` and `release_changes` are defined in the schema but no bundle fills them:
  they are instance tables the producer writes (D8). `--release` records the version in
  `catalog_meta`; freezing the manifest and minting the DOI is aging's step.
- **Study layers.** `age_effect` and `organelle_age_summary` (owned by aging) exist as empty tables until their
  producers deliver rows. `protein_localizations` (go's) is filled once go's three engines have run (above).
- **QPX view names.** Column names are written against an unpinned QPX (G13), so the catalog exposes
  no QPX-compatible views yet.
