---
title: "0122 GPTMD keeps the ImprovedScore filter alone; the Flanking filter is not added"
parent: Decisions
nav_order: 122
status: proposed
date: 2026-12-15
decision-makers: the maintainer
---

# GPTMD keeps the ImprovedScore filter alone; the Flanking filter is not added

## Context and Problem Statement

GPTMD proposes modification sites from precursor masses and writes the accepted ones into the database the search then
reads. A wrong site there becomes a wrong modified peptide in the catalog and in the spectral libraries. MetaMorpheus can
filter the proposals:

- **`ImprovedScoreFilter`:** the modification must improve the match's score. Every label-free profile since
  `label-free-dda@10` sets it.
- **`FlankingIonCoverageFilter`:** fragment ions on both sides must pin the modification to its residue. Until MetaMorpheus
  #3016 no modification could pass on a peptide's first or last residue; since then the one side that exists is enough.

Should the first profile on a MetaMorpheus with #3016 also set the second?

## Considered Options

* ImprovedScore alone, as now
* Both

## Decision Outcome

Chosen option: ImprovedScore alone, because adding Flanking removes many more real modified peptides than false ones.

Measured on MetaMorpheus master with #3016, on six files from each of three deposits, with a shuffled partner for every
protein, so that a site or a match on a partner is false by construction. Identifications at a PEP q-value of 1%:

| ImprovedScore, then both | mouse | human | rat |
|---|---|---|---|
| GPTMD's false sites | 4.3% to 2.0% | 1.0% to 0.6% | 1.4% to 0.7% |
| distinct peptides | -1.4% | -0.4% | -1.4% |
| modified peptidoforms | 937 to 789 (-16%) | 4,484 to 4,004 (-11%) | 11,703 to 8,085 (-31%) |
| those on a partner | 15 to 7 | 19 to 9 | 26 to 12 |
| modified spectra with no match left at 1% | 10% | 8% | 18% |

### Consequences

* Good, because modified peptides that are well identified stay, deamidation above all. A known reaction, ammonia loss on an
  N-terminal carbamidomethylated cysteine, would have nearly gone: 259 rat peptides to 1, none of them on a partner.
* Good, because the new profile's method is the previous one's, and only the MetaMorpheus release changes.
* Bad, because the false sites Flanking would have removed stay. In the mouse deposit 44 of 47 are hydroxylation on P, K or
  N, and about 5% of the accepted peptides with hydroxylation on P are false. The PTM databases built from the searches
  already leave GPTMD's hydroxylation on K out, and take it on P only before a collagen repeat's glycine.
* Bad, because ImprovedScore does not prove which residue carries a modification, and this measurement does not see a right
  peptide with its modification on the wrong residue. On rat, 6% of the modified spectra moved it to another residue
  under both filters.

### Confirmation

A guard test holds `label-free-dda@19` to `@18` line by line, its release apart.

**Amended 2026-12-21:** `label-free-dda@19` and `tmt-dda@9`, both unreleased, also read the agingPTM-v11 PTM databases
(decision 0134). The guard test now allows the release line and each organism's proteome line, and nothing else.
`label-free-dda-lowres@13` changes only its release, as before. GPTMD's filters are as decided here.

## More Information

A Flanking filter that applies only to named modifications, hydroxylation first, would take the gain without most of the
cost. It needs a change in MetaMorpheus.
