---
title: "0112 An enriched deposit whose MS2 is read in the ion trap is searched with its enriched PTM classes variable"
parent: Decisions
nav_order: 112
status: accepted
date: 2026-12-10
decision-makers: the maintainer
---

# An enriched deposit whose MS2 is read in the ion trap is searched with its enriched PTM classes variable

## Context and Problem Statement

A deposit enriched for a modification (phosphopeptides, ubiquitin's GG remnant, acetyl-lysine) is a study of that
modification. Its search must look for it on any residue, not only where the database already annotates a site.

- **The engine adds the enrichment modifications as variable in the probe search only** (`ProbeSearch.EnrichmentMods`:
  phospho on S, T and Y, GG on K, acetyl on K). The probe measures the enrichment on a few files; it is not the
  deposit's search.
- **An Orbitrap deposit's full search reaches them through GPTMD**, whose candidates include them, so its sites are found
  and added before the Search task.
- **The ion-trap profiles run no GPTMD** (`label-free-dda-lowres`, the Search task alone: no calibration of low-resolution
  data). So an enriched deposit sent there by its probe was searched with the enriched modification only at the sites
  agingPTM-v3 annotates.
- **The switch already exists.** `engine.enriched_variable` (v0.4.40) makes the classes a deposit enriches variable in
  every task, with MaxModsForPeptide 3. Only `tmt-dda@3` and later set it: TMT runs no GPTMD either, and on a TMT
  phospho trial the variable search found 39% more target PSMs, at about 15 times the search time.

An audit of the corpus's ubiquitin-remnant calls found four enriched ion-trap deposits searched without the modification
they were enriched for, though their enrichment was detected and recorded: PXD007035 (ubiquitin GG), PXD033430 and
PXD057544 (acetyl-K), and PXD057502 (phospho).

## Considered Options

* A new ion-trap profile version, `label-free-dda-lowres@12`, that sets `engine.enriched_variable`
* A GPTMD step in the ion-trap profile

## Decision Outcome

Chosen option: a new ion-trap profile version that sets `engine.enriched_variable` (the maintainer, 2026-12-10), because
it uses the switch the TMT profiles already run, changes nothing for a deposit that enriches no PTM class, and needs no
new engine behaviour. A GPTMD step would change every ion-trap deposit's search, enriched or not, and has not been
measured on ion-trap data.

- **`label-free-dda-lowres@12`** is `lowres@11` with `enriched_variable = true` and nothing else. The classes a deposit
  enriches, read as the spectral library routes them (the curated manifest enrichment over the screen's, plus the probe's
  measurement), are variable in its Search task with up to 3 modifications a peptide: phospho on S, T and Y, acetyl-K,
  succinyl-K, GG-K. Provenance records them (`enriched_variable`). A protein pulldown enriches no PTM class.
- **The Orbitrap profiles are unchanged:** GPTMD carries the enriched classes there.

### Consequences

* Good, because an enriched ion-trap deposit is searched for its enriched modification on any residue, as an Orbitrap or
  TMT deposit is.
* Good, because a deposit enriching nothing is searched exactly as under `lowres@11`, so no other result moves.
* Bad, because an enriched deposit's search space and search time grow, as under `tmt-dda@3`. The cost was not measured
  on ion-trap data.
* Neutral: the four deposits are searched again under `lowres@12` once it is released; until then they keep their
  `lowres@11` (or earlier) results.

## More Information

The project's D112. Results already searched keep the profile version that produced them; a question takes the change by
naming `label-free-dda-lowres@12`.
