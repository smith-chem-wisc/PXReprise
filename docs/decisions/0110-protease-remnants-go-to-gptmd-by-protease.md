---
title: "0110 GPTMD is offered a protease's own remnant modifications only where the deposit's protease leaves them"
parent: Decisions
nav_order: 110
status: accepted
date: 2026-12-09
decision-makers: the maintainer
---

# GPTMD is offered a protease's own remnant modifications only where the deposit's protease leaves them

## Context and Problem Statement

A ubiquitinated lysine reaches the mass spectrometer as a remnant of ubiquitin: whatever the protease leaves of its
C-terminus on the lysine. After trypsin that is Gly-Gly (GG, +114.043 Da), because trypsin cuts after ubiquitin's Arg74.
Lys-C, Glu-C and chymotrypsin leave longer remnants, and Asp-N leaves the SUMO remnants that MetaMorpheus names. So the
modification that marks the biology depends on the protease.

- **label-free-dda@1 to @17 offered GG to every deposit.** `gptmd_extra_mods` named `Trypsin Digested / GG
  (Ubiquitination Site) on K`, so GPTMD could place GG on a Lys-C, Glu-C, Asp-N or chymotrypsin deposit too, where a
  +114.04 on a lysine cannot be ubiquitin's. agingPTM-v10 holds 279 human, 413 mouse and 22 rat GG sites.
- **MetaMorpheus does not gate them.** mzLib's `Mods.txt` (MetaMorpheus 1.1.16's) has four protease-specific entries, in
  categories named for the protease: `Trypsin Digested` (GG on K; yeast SUMO EQIGG on K) and `AspN Digested` (human SUMO-1
  DVIEVYQEQTGG and SUMO-2/3 DVFQQQTGG, both on K).
- **GG on K has exactly the formula of two carbamidomethyl groups on one lysine** (C4H6N2O2, 114.0429), an iodoacetamide
  side reaction known to mimic ubiquitination (Nielsen et al., Nat Methods 2008). Chloroacetamide makes far less of it.
  The chemistry step records "Carbamidomethyl" for both reagents.

The maintainer (2026-12-09): "add the protease specific mods to the gptmd step so that we can see uquitination. That is
when it is appropriate (i.e. matches the protease)".

## Considered Options

* Gate by protease: a profile maps each protease to the remnants it leaves
* Gate by protease, and add new modification entries for the Lys-C, Glu-C and chymotrypsin ubiquitin remnants (to mzLib's
  `Mods.txt` first)
* Gate by protease, and give the TMT profile a GPTMD step for these modifications only
* For GG on an iodoacetamide deposit: offer it and record the reagent; offer it only where the reagent is not
  iodoacetamide; or offer it as before

## Decision Outcome

Chosen option: gate by protease, and offer GG on iodoacetamide deposits with the reagent recorded (the maintainer's two
choices, 2026-12-09).

- **A profile table `[protease_mods]`** maps a protease the chemistry reads to the remnants it leaves, as
  `[chemistry_artifacts]` maps a side reaction (v0.4.29). The search adds them to the GPTMD task's list only for a deposit
  that protease cut. A deposit cut by several proteases, file by file, gets the union: GPTMD's list is one per search.
  Never variable.
- **label-free-dda@18** is @17 with GG moved from `gptmd_extra_mods` into the table:
  - GG for trypsin, Arg-C, and our trypsin+Glu-C and trypsin+chymotrypsin (each cuts after Arg74);
  - the human SUMO-1 and SUMO-2/3 remnants for Asp-N;
  - none for Lys-C, Glu-C or chymotrypsin (MetaMorpheus has no entry for their remnants), and none for yeast SUMO (no
    profile organism is yeast).
- **The loader refuses a table that could never work:** without per-deposit chemistry or a GPTMD task, a protease the
  chemistry never writes, an entry without its category, or an entry another GPTMD list already decides.
- **The reagent:** every search's chemistry record (state, `chemistry.json`, provenance) gains `alkylation_reagent`, the
  reagent in words (iodoacetamide, chloroacetamide, or "iodoacetamide or chloroacetamide" where the record does not say;
  `DepositLabeller.Reagent`). A search that offers GG on a carbamidomethylated deposit not known to use chloroacetamide
  carries a note saying a GG site there may be the double adduct.
- GG and the SUMO remnants are cleavage-blocking modifications in mzLib (`CleavageBlockingModifications`), which the
  label-free profiles already respect in every task, so a GG lysine sits inside its peptide as a missed cleavage.

### Consequences

* Good, because a GG site now means the trypsin remnant of ubiquitin, and an Asp-N deposit is searched for its SUMO
  remnants.
* Good, because each search records which remnants it was offered and why (`protease_mods` in provenance, the profile's
  table in `params.json`).
* Bad, because a Lys-C, Glu-C or chymotrypsin deposit is searched for no ubiquitin remnant at all until MetaMorpheus has
  entries for theirs.
* Bad, because the GG sites earlier builds took from non-matching deposits stay in the cumulative PTM databases
  ([0091](0091-ptm-databases-are-cumulative.md)) until a per-class drop removes them (the project's G188).
* Neutral: an iodoacetamide deposit's GG site is still offered; the reagent beside it is what a reader weighs.

## More Information

The project's D110. Results already searched keep the profile version that produced them; a question takes the gate by
naming label-free-dda@18.
