# `datarepo study`

Writes the rows a **study layer** contributes as an immutable, content-addressed **study bundle**,
so `datarepo build` can load them beside the search bundles.

```bash
datarepo study   /path/to/stage7/study.yaml                 # write the delivery
datarepo inspect /path/to/store/_study/aging/<bundle-id>    # what did it write?
datarepo build   /path/to/instance/manifest.yaml --study aging=<bundle-id>
```

## Why this is a separate command

An `age_effect` is the output of a modelling stage that runs long after a search — aging's stage 7.
It is not in the folder `datarepo ingest` reads, and it is not a different view of the same
measurements: it is a different kind of object produced at a different time. So it cannot arrive the
way a PSM does, and giving it its own path was
[DATAREPO-20(a)](https://github.com/smith-chem-wisc/dataRepo/blob/master/design/OPEN_QUESTIONS.md).

The path had to keep three promises.

**Delivering a model result never forces a re-ingest.** A study bundle is separately
content-addressed. Writing one does not read, touch or re-identify a single search bundle, so a
re-fit cannot move the id of a bundle somebody has cited. The Python release asserted exactly that,
byte for byte, in the first test of its study suite, because it is the reason the object exists; the
C# `StudyWriter` reproduces that release's study bundles id for id.

**A study layer adds tables and never alters a core one** (U5). True of the files as well as the
schema: the bundle holds only its layer's tables, and `build` unions it in beside the core.

**The producer declares what they are handing over**, exactly as D9 makes them declare a search.

## The delivery manifest

`study.yaml` is deliberately the dumbest contract that works — one file per table, columns named as
the schema names them:

```yaml
study_manifest_version: 1
layer: aging
instance: ncems-aging
delivery: stage7-2026-10-02          # a label; prose, and not in the content hash
store: F:/aging_data/repo/store      # the same store the search bundles live in
definitions:                         # the register every definition_id must resolve against
  - aging:DEF-AGE-EFFECT
  - aging:DEF-AGE-EFFECT-META
tables:
  age_effects: age_effects.tsv
  age_effect_refusals: refusals.tsv
  age_effect_meta: meta.parquet
  sample_ages: sample_ages.tsv
```

Relative paths resolve against the manifest's own directory, so a delivery folder can be moved or
copied whole.

dataRepo does not know what shape a modelling stage writes internally and does not guess. The one
thing it insists on is that the rows land in the schema the definition was transcribed into.

### File formats

`.parquet`, `.tsv` and `.csv`. The delimiter comes from the extension and is never sniffed — a guess
turns one column of `A;B` into two on somebody else's machine.

In a **text** file, a list-valued column is split on `;`. Parquet carries real lists and is left
alone. `age_effect_meta.dataset_ids` is the column that makes this matter: C3 and D1 need *which*
datasets a pooled estimate came from, not how many.

An empty cell is a null, never `0` and never `""` — the same coercion the core ingest uses, because
it is literally the same function.

## What it refuses

The definition's rules are enforced **here**, on the way in, not documented beside the column:

- **A `beta` without an `se` is not an age effect.** `beta`, `se`, `effect_kind`, `age_span_years`, `covariates`,
  `normalization`, `method` and `method_version` are NOT NULL, so a missing one is a write error.
- **A refused fit has nowhere to write a null `beta`**, because `age_effect_refusals` has no `beta`
  column at all. That is `DEF-AGE-EFFECT` §5 — no row, not a row with a null — enforced by shape.
- **A column the layer does not have** stops the write, naming it. A typo'd header is not silently
  dropped.
- **A `definition_id` the delivery does not declare** stops the write. `study.yaml` carries a
  `definitions:` register, and an id not among them refuses. aging asked for this check and
  corrected its target: their definitions are not produced by a search and have no business in a
  search bundle, so the core `definitions` table is the wrong register (their 024 §2a). A delivery
  declaring no register is not checked -- a producer who has not adopted it is not silently held to
  a stricter contract than the one they agreed to, and declaring one definition opts fully in.
- **Two rows for one fit** stop the write. The keys in `integrity.STUDY_COMPOSITE_IDENTIFIERS` were
  declared in 0.6.0 while the tables were still empty, precisely so this check existed the moment
  something filled them. Which of two answers is right is the producer's call, not the ingester's. An empty
  key cell is a value of the key: a slope has no `stage_pair`, and two slopes for one fit are still refused.

## Content addressing

`<store>/_study/<layer>/<bundle-id>/`, one Parquet file per delivered table plus `study.json`.

The id covers the delivered files by SHA-256, which table each one fills, the layer and its version,
the schema version and `StudyWriter.StudyIngesterVersion`. It does **not** cover `instance`, `delivery`
or `notes`: rewording a label must not re-identify rows that are byte-identical. That is the
over-hashing that has already bitten twice, and `StudyWriter.StudyContentFields` /
`StudyNonContentFields` classify every manifest field with its reason, with a test that fails on
an unclassified one.

`StudyIngesterVersion` is separate from `BundleWriter.IngesterVersion` and from the program's version, for the
same reason those are separate from each other: **bump it in the same commit as any change to what
this module reads, parses, coerces or writes.** A change to how a `.psmtsv` is parsed says nothing
about a delivered age effect, and neither says anything about the package version.

Re-running an unchanged delivery is a no-op that says so. A changed row gives a new bundle **beside**
the old one, so a catalog that cited the previous fit still resolves.

## Loading it: `build --study`

```bash
datarepo build manifest.yaml --study aging=5c44672424   # pin one delivery
datarepo build manifest.yaml --study-latest aging       # take the newest it can load
```

**Study bundles are opt-in.** A build that names no layer gets the empty study tables it has had
since 0.6.0. A catalog that silently picked up whichever model results happened to be in the store
would answer a benchmark question differently from one built an hour earlier, with nothing in either
to say why. When a delivery is on offer and none was loaded, `build` says so and prints the flag
that would include it.

**A build loads only deliveries of the layer version it carries.** A newer release of datarepo can carry a newer version, and then
`datarepo study` must be run again with it. `--study-latest` takes the newest delivery of the build's own version, and says when it
passed over a newer one, so a program and its successor can publish from one store.

`--study-latest` is refused with `--release`, for the reason D11 refuses `--latest` for datasets: a
release that can pick up a later re-fit is not a release.

### What changes in the catalog

- The layer's tables hold rows, and every row carries `study_layer` and `study_bundle_id`. Those two
  are deliberately **not** the core's `dataset_id` / `bundle_id`: a study bundle spans datasets, and
  an `age_effect_meta` row is pooled across several by construction, so stating one dataset would be
  false. Study tables that *are* per dataset keep their own `dataset_id`, which is a fact about the
  row rather than about the bundle.
- `catalog_study_bundles` records which delivery was loaded, its layer version and where it came
  from. `catalog_tables` already labelled these tables `study:<layer>`.
- **The catalog id moves.** A catalog built with a delivery of age effects and one built without it
  answer 46 of aging's benchmark questions differently, so they cannot share an id.

### Checks it adds

Run on the union and reported in `catalog_checks`, and a failure refuses the build:

| Kind | What it asserts |
|---|---|
| `study-unique` | no table repeats its own declared key |
| `study-reference` | `age_effects.dataset_id` and `age_effect_refusals.dataset_id` are datasets the catalog holds; `sample_ages.sample_id` and `curated_sample_characteristics.sample_id` are samples it holds; `curated_run_design.run_id` and `curated_design_factors.run_id` are runs it holds, and every run of `curated_design_factors` is in `curated_run_design`; `clock_features.clock_id` is a clock it holds |
| `study-design` | every run of one sample (through `assays`) carries the same `curated_design_factors` rows |
| `study-effect` | each `organism` in `age_effects`, `age_effect_refusals` and `age_effect_meta` is one that its datasets' samples have; no `age_effects.n_samples` is more than the dataset's assays |

An age effect naming a dataset the catalog does not hold is **refused, not dropped**. Section D's
answer would otherwise come back smaller than the delivery supports, with nothing to say why.

Unlike the core's, these reference checks are not scoped by `dataset_id`. A study layer's rows are
not namespaced per dataset by us — the producer chose their identifiers — and `age_effect_meta` is
cross-dataset by construction.

### One thing still deliberately unchecked

- **`feature_id` resolves against nothing yet.** DATAREPO-20(c) asked what a feature's cross-dataset
  identity even *is*, and aging answered: **the UniProt accession**, with the join
  going through **membership in `protein_accessions`**, not through the id string. They measured it
  — a membership join pools 2,608 accessions across ≥2 datasets against 2,497 for any id-based one,
  and the 111 lost "are not a random tail, they are the paralogue families" (CALM1, VAMP2, RAB6A,
  GLUD2, TEAD3). So the check is now buildable; it is not built yet, and that is tracked as G32
  rather than claimed here.
- **`definition_id` ~~is not resolved~~ now resolves against the delivery's own register.** aging
  asked for the check and moved its target rather than accepting ours: their definitions are not
  produced by a search, so the core `definitions` table was the wrong place to look (024 §2a). See
  *What it refuses*, above.

## Curated sample characteristics (layer 0.5.0)

`curated_sample_characteristics` takes a study owner's curated tissue, cell type, cell line, disease
and the rest, one row per (sample, characteristic), with `name` written the way an SDRF header is
(`characteristics[organism part]`). It exists because aging curated 52 datasets from PRIDE records,
deposit files and papers, and the only route into `samples` was an SDRF.

- **A curated value never enters the core.** `samples` and `sample_characteristics` hold what an SDRF
  wrote; this table holds what the study owner read elsewhere. Being here is the mark that a value is
  the curator's, the same rule as `sample_ages.age_source = curated`.
- **`source_reference` and `curation_version` are required.** A curated value whose source cannot be
  named is not delivered, as for a curated age. `curation_version` is a curation label such as
  `aging-curation/1`, never software, so it is not `normalizer_version`.
- **A reserved word is kept and flagged.** `not applicable` (a cell line has no tissue) and
  `not available` (the sources were read and do not say) are answers; no row means "not curated".
  `value_reserved` is computed from `value` with the core's SDRF list, so filter on it before counting.
- **Per sample, so per run where the deposit has one sample per run.** A dataset-level value is one
  row per sample; a per-run condition (control and progeria in one deposit) needs nothing extra.
- `datarepo_sql` points at the table whenever a query reads `samples` and it holds rows
  (`study_tables_on_these_samples`).
- **`name` takes any SDRF header verbatim**, `comment[...]` included, so protocol fields such as
  `comment[alkylation reagent]` load as rows.

## Curated design (layer 0.6.0)

Two tables carry how aging curated each deposit's design,
keyed per **run** because fractions and technical replicates are runs of one
sample:

- **`curated_run_design`**, one row per run: `individual`, `injection`, `fraction`, `pool_size`,
  `acquisition_batch`, with the curation's `source_reference`, `evidence`, `confidence` and
  `curation_version`. A pool's `individual` is the pool's own label, and `pool_size` > 1 says it is a
  pool. A reserved word is an answer: in `individual` it stays, and `individual_reserved` (computed)
  marks it; in a number column the number is empty and the word is in its `_reserved` companion.
- **`curated_design_factors`**, one row per (run, factor): `role` (`condition` or `stratum`), `level`
  as written, `level_value` and `level_unit` for an ordered factor (an `age group` in years,
  UO:0000036), `is_reference`, `is_primary` and `term`. A run the factor does not concern has **no
  row**, so `level` is never a reserved word.

`datarepo study` refuses a delivery that breaks any of these rules, naming the rule:
- a `_reserved` companion holds only a reserved word, and never beside its number; numbers are at
  least 1;
- every factor row's run is in `curated_run_design`, delivered with it;
- `role` is `condition` or `stratum`, the same on every row of one factor in one dataset;
- `level` is never a reserved word, and `level_unit` is set exactly when `level_value` is;
- a **condition** has a reference level and another level, and no level is both;
- a **stratum** has at least two levels and no reference level (`is_reference` empty).

The build adds the two checks that need the catalog (above): every run is a run it holds, and the runs
of one sample carry the same factor rows. An aging study bundle written before 1.3.4 is layer 0.5.0,
and a 1.3.4 build refuses it, so run `datarepo study` again before the first 1.3.4 publish.

## Label-free and TMT effects with a method term (layer 0.7.0)

From datarepo 1.5.0 (`aging:DEF-AGE-EFFECT-META v1.4`): **never pool values across
`dataset_overview.quant_scale`; effects may be combined under `aging:DEF-AGE-EFFECT-META` v1.4, TMT read at MS3
only, with one method term per dataset.**

- `age_effect_meta` is keyed by `method_scope` (`all`, `label_free`, `isobaric`) in place of `quant_method`, and
  carries `n_datasets_label_free`, `n_datasets_isobaric` and `method_term_ids` (a list: in a text file, split on `;`).
  An `all` row is on the label-free scale.
- `age_effect_method_terms`: one row per (isobaric dataset, response), the key: the term's value and 90% interval,
  its estimator (QuantProject's `DEF-METHOD-TERM`), the label-free datasets it was estimated against, how many
  features they share, and a status carried as aging writes it.
- `age_effect_refusals.fit_refused` gains `no_channel_design` and `method_term_not_estimable`.
- Nothing converts: the three age-effect tables held no rows when the layer moved. A 0.6.0 study bundle is refused
  by a 1.5.0 build, so deliver again with `datarepo study`.

## Stage contrasts, lifespans and refusals (layer 0.8.0)

`aging:DEF-AGE-EFFECT v4`, `-META v1.7` and `DEF-LIFE-COURSE v1` (aging DATAREPO-92, DATAREPO-104 and DATAREPO-106).

- **Two kinds of age effect, in one table.** `effect_kind` says what `beta` is. A `slope` is the change per decade of age.
  A `stage_contrast` is an older group minus a younger one. A deposit with two age groups gives contrasts alone, and one with
  three or more gives them beside its slope. The two kinds are never averaged or pooled together.
  - A contrast fills `stage_pair` (the younger stage first, `young_adult|old`), `numerator` (the older level) and
    `denominator` (the younger). `beta` is always the numerator minus the denominator. Those three are in the key, since
    two contrasts of one dataset can share a stage pair.
  - A contrast leaves `model_form` and `age_centre_years` empty, since it fits no shape and centres nothing. A slope fills
    both, and leaves the contrast's three empty. `datarepo study` refuses a row that does otherwise.
- **`reference_lifespan_years`, `life_course_version`, `stage_min` and `stage_max`** are required on every age effect.
- **A refusal is a status row.** `status` and `status_detail` replace `fit_refused` and its closed list. They hold
  QuantProject's `DEF-DIFF-STATUS` words and aging's own, as written, so a new reason never refuses a delivery. A status
  that starts with `fitted` is refused: that row is an age effect.
- **`age_effect_meta`** is keyed by `effect_kind` and `stage_pair` as well.
- **One study, one vote.** `age_effect_meta` requires `n_studies` and `study_ids` (a list: in a text file, split on `;`). Datasets
  from one deposit, one paper or the same individuals are one study, and aging decides which. `n_datasets` and `dataset_ids` still
  give every dataset behind the votes, so `n_datasets` can be the larger. `datarepo study` refuses a row whose `n_studies` is
  not the number of its `study_ids`, or is above `n_datasets`.
- **A shared measurement is said.** The proteins of one group have one measured effect between them. `n_studies_shared`, required
  and from 0 to `n_studies`, counts the studies whose number came from a group of several proteins. When it equals `n_studies`,
  the row may repeat another protein's.
- **`age_effects_by_lifespan`**, a catalog view, scales each slope to a tenth of its species' lifespan
  (`beta * reference_lifespan_years / 100`, and `se`, `ci_low` and `ci_high` alike). It holds no contrast, which has no rate.
- Nothing converts: the three tables held no rows when the layer moved. A 0.7.0 study bundle is refused by a build of this
  layer, so run `datarepo study` again before the first publish.

## Not in the study path yet

- **`sample_ages` has no producer.** The three ingested SDRFs carry no age column, and parsing an age
  string is sdrf/mzLib's job (D1). The table takes `age_raw` verbatim beside the normalized
  `age_years` so that a normalizer correction can be re-run against the source rather than against a
  previous normalization.
- **`organelle_age_summaries` stays not-definition-backed.** Rolling per-feature effects up to a
  compartment is an operation nobody has defined, and how a protein annotated to two compartments is
  counted is the part that would bite.
- **The path is now an agreed contract, not a recorded default.** aging replied in their 024 §2:
  "you built ahead of us and the shape is right; the delay was ours." They will copy
  `examples/study_delivery/`. Their two changes are both in: the definition register, and `delivery`
  being advisory rather than identifying — which was already true, and
  `test_the_producers_prose_does_not_move_the_id` already proved it.
