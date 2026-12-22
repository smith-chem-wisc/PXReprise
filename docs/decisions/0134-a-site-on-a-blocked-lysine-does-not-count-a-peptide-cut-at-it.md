---
title: "0134 A PTM database site on a blocked lysine does not count a peptide cut at it"
parent: Decisions
nav_order: 134
status: accepted
date: 2026-12-21
decision-makers: the maintainer
---

# A PTM database site on a blocked lysine does not count a peptide cut at it

## Context and Problem Statement

Each agingPTM database adds to a UniProt proteome the biological PTM sites that GPTMD found in the deposits PXReprise
searched (decision 0029), cumulatively (decision 0091). A site goes in when the deposits that identify it at 1% FDR,
unambiguously localized, sum to at least 5 PSMs. The builder counts the catalog's `ptm_sites` rows, one per site and
deposit, and never looks at the peptides behind them.

Acetylation, the ubiquitin remnant (GG) and trimethylation on a lysine stop trypsin cutting after it (mzLib's
cleavage-blocking modifications, mzLib #1119 and #1647). Since `label-free-dda@12` every profile searches with
`RespectCleavageBlockingModifications`, so a search no longer reports a peptide that ends on such a lysine where trypsin would
have had to cut. Searches before it (MetaMorpheus 1.1.12 and earlier) did, and their sites are in the evidence. The spectral
libraries already leave those spectra out (`LibraryCleaning`).

Measured on agingPTM-v11's evidence (376 bundles): of 3,872 such lysine sites, 161 rested only on peptides that end on the
modified lysine with the protein going on after it. 123 more fell under the 5-PSM floor without them. That is 7.3%: acetyl-K
197 of 3,042, GG-K 86 of 810, trimethyl-K 1 of 20.

## Considered Options

* Drop such evidence: a site counts only the peptides that carry its modified lysine inside, or at a protein's end
* Drop only the sites that rest entirely on such peptides, and keep those that would fall under the floor
* Keep every peptide, and wait for re-searches to replace the old evidence

## Decision Outcome

Chosen option: "Drop such evidence". `BuildPtmDb.cs --blocked-cut-evidence drop`, from agingPTM-v11 on:

* **What is matched.** For each selected site of acetyl-, GG- or trimethyl-K, the catalog's target peptidoforms from the site's
  own deposits that carry it: the site's accession among the peptidoform's, the modification's Unimod id on a K, and the
  residues around that K equal to the site's 15-residue `sequence_window`.
* **At the cut** means the K is the peptide's last residue and the protein goes on after it.
* **The rule.** A site with any peptidoform at the cut, and fewer than the PSM floor among the others, is dropped as
  `evidence_only_from_peptides_cut_at_the_blocked_lysine`.
* **Order.** The check comes after every other rule, so every other drop reason keeps its count.
* **Moved sites.** A site moved to its gene's current entry (decision 0091) is judged on the accession its evidence names.
* **Both modes.** The rule applies to the proteome XMLs and to the isoform overlays. The dropped sites are listed in
  `blocked_cut_sites_<organism>.tsv` and `blocked_cut_isoform_sites.tsv`, and the rule and its counts in the provenance.
* **Earlier builds still rebuild.** The default, `count`, is the behaviour of agingPTM-v10 and earlier.

The second option keeps sites whose only remaining evidence is under the floor every other site must pass. The third keeps
them until every old deposit is searched again, and the build is cumulative, so that may never happen.

### Consequences

* agingPTM-v11 drops 285 proteome sites (human 167, mouse 96, rat 22) and 7 isoform sites. That is the 284 measured above
  plus one moved site the measurement could not match. With `count`, the new builder rebuilds the earlier v11 XMLs byte
  for byte. With `drop`, they lose exactly those features and gain nothing.
* A kept bad site would have done little harm in today's searches: with blocking respected, its only form is internal. But an
  internal blocked lysine counts as no missed cleavage, so each kept bad site let in peptides the missed-cleavage limit would
  otherwise have kept out.
* The rule needs the catalog's peptidoforms, so it cannot run from a saved site list (`--from-sites`).

### Confirmation

The build record `data/ptm-db/agingPTM-v11/`, with its build script, its log and the dropped-site tables.

## More Information

* A separate weakness, not addressed here: some sites pass at q <= 0.01 in `ptm_sites` while every peptidoform that carries
  them misses 1% at the peptidoform level (536 on v11's evidence). Left for a later build:
  [decision 0147](0147-a-ptm-database-site-needs-a-peptidoform-at-1-percent.md), agingPTM-v12.
