# ptmqtl.* reference case v7 (G64, G73; D37, D87, D88, D90, D94, D96, D99)

The ptmQtl engines in PXReprise (`src/PXReprise.Runner/PtmQtl*`) must reproduce `expected/` from `inputs/`. Built by
`tools/ptmqtl-reference` (2026-12-21) against the released mzLib 1.0.602. It applies ptmQtl's `design/DEFINITIONS.md`
(`ptmQtl:DEF-PTM-PAIR v4`, `ptmQtl:DEF-SITE-TRAIT v3`) through mzLib calls only. Synthetic data, NOT AN AGE EFFECT.

    dotnet run -c Release --project tools/ptmqtl-reference -- <dir>

Compare numbers to 1e-12 relative, except a site-trait row with counted runs: the logit-normal model's optimizer gives
it, and its result differs across platforms near the 10th digit (Linux against a Windows build: 1.4e-10 relative on a
replicate variance), so compare those rows to 1e-8. Text columns must match exactly.

## What changed from v6

**S9's label (D99).** A doubtful modification is kept and labelled. Every pair row has `max_share_right`, the lower share of its two
sites that can be right, and the flag `doubtful_modification` where it is set. Every value of v6 is unchanged: its rows only gain
the column, which is empty in all of them. Two deposits are new, rat, with a pool of their own (`meta:rat`):
- **D5 and D6** are MetaMorpheus 1.1.17 whole proteomes of 12 runs. Their sites follow a level each run shares, so some pairs are
  calls (seed 20261222).
- **T1 R23** is citrulline: the search's own in D5 (doubtful), UniProt's in D6. So it is known in the pool. **T6 R23** is UniProt's.
- **T2 K23 and T3 K23** are trimethyl-lysine, on a histone (`H3c1`, not doubtful) and not (`Eef1a1`). T3 K23 and S25 are seen on one
  molecule, a type P pair, which is labelled too.
- **T4 P23** is a hydroxyproline directly before a collagen repeat's glycine, so not doubtful. **T5 P23** is on a collagen gene and is
  not before one, so it is: the sequence decides, never the gene's name.
- **New inputs:** `genes.tsv`, and `windows.tsv` (the residue and 7 on each side) for these sites. No other site of the case has a
  window, and none needs one.

## What v6 changed from v5

Type A is unchanged: every pair row and depth-null count of D1-D3 is v5's, byte for byte. The site-trait fit moved from
`DEF-SITE-TRAIT v2` to `v3` (v4, never merged, was the first draft of this case):
- **Bounds as counts (D37).** The fit reads type A's cells. A ceiling, a floor, a count-only cell or a covered zero
  enters as "k of N covering peptidoforms carried the modification" (mzLib's `BoundCellModel.Sampling`). Each sample's
  depth (log2 target PSMs, as type A's) is in the detection link, so a sample with no depth is left out of the fit.
- **Peptidoform counts on every cell.** Every stored cell takes the engine's covering and modified peptidoform counts
  for its run, not only count-only cells. The detection link is fitted on every cell's counts. Type A reads them only on
  count-only cells, so its rows do not move.
- **Three spectra (D96).** The fit leaves out the sites type A does. P5 S23 is seen modified in 2 spectra of D1, so it has
  no row in D1's fits; P6 S33, seen in 3, has one.
- **A covariate.** `runs.tsv` gains `sex`. D1's and D4's fits take it, coded against the level that sorts first
  (`sex=M`).
- **D4, new:** a deposit built for the fit.
- `expected/trait_effects.tsv` gains `covariates`, `covariate_effects`, `residual_variance_borrowed`, `counted_runs` and
  `replicate_term`.

## D4

A MetaMorpheus 1.1.13 whole proteome of 12 animals:
- A1-A4 were injected twice and A5-A12 once, 16 runs.
- Age is 3, 12 or 24 months by k % 3, and sex is F or M by k % 2, so each age and sex pair holds two animals.
- Thirteen phospho sites, one peptide each (`LGS<x>R`), two per protein R1-R7. There are enough cells for the detection
  link (mzLib's `MinLinkCells`, 100), which D1's five sites do not have.
- Each site's log odds per run is its own level, plus:
  - an age slope (sites 0-2: R1 S12, R1 S32, R2 S12);
  - a sex shift;
  - the animal's offset;
  - run noise (seed 20261125; sites 10-12, new in v6, 20261221).
- One-form runs of every kind occur: a ceiling (unmodified form absent), a covered zero (modified form absent; stored
  by MetaMorpheus), a floor (modified form identified without intensity), and a count-only cell.
- **Site 9 (R5 S32)** is seen only modified in the second injections, so no animal is measured twice. That is D87's case.
- **Sites 8 and 10-12 (R5 S12, R6 S12, R6 S32, R7 S12)** are never seen in a second injection, so no animal holds two of
  their runs, as in a deposit that injected each animal once. That is D88's case, and D94's, which needs three such sites.
  Site 12 is measured in three runs only, so its measured runs leave no spread of their own.

## What the expected rows show

- **D4:** all 13 sites are `Fitted`, each with counted runs.
  - Sites 0-2 rise with age (about +0.11 log2 odds per month, p < 0.001), as built (0.9 natural-log odds per year). The
    others were built with an eighteenth of that slope.
  - Site 9 borrows the run-to-run variance (D87; `residual_variance_borrowed`).
  - Sites 8 and 10-12 have `replicate_term` False and no `replicate_variance`. Their variance is moderated by the prior
    their spreads give (D94); here those spreads agree, so the prior is all of it and the four share one value. Site 12
    has no spread to moderate, so it takes the prior's (`residual_variance_borrowed`).
  - R6 S32's p of 0.005 is a chance draw: it was built with the small slope.
- **D1:** S14_2 has no depth, so it is left out. Every animal then has one run (`replicate_term` False on every row).
  - P1 K17 has no counted run, and is fitted by least squares (D88).
  - The four sites with counted runs are `NoDetectionLink`: D1 has too few cells to fit the link from.

## Inputs

As in v5 (`observations.tsv`, `occupancy.tsv` with `n_modified_psms`, `runs.tsv`, `depth.tsv`, `datasets.tsv`,
`enrichment.tsv`, `unimod.tsv`). `runs.tsv` gains `sex`; D4's, D5's and D6's rows join every file but `enrichment.tsv` and `unimod.tsv`.
