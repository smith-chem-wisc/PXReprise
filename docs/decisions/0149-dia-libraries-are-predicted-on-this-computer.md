---
title: "0149 A DIA library is predicted on this computer"
parent: Decisions
nav_order: 149
status: accepted
date: 2026-12-22
decision-makers: the maintainer
---

# A DIA library is predicted on this computer, with one permuted decoy per target

## Context and Problem Statement

A DIA search ([0072](0072-dia-search-mode.md)) needs a spectral library with decoys. `library dia` built the targets from the measured
spectra of a DDA chain, put their times on the iRT scale through Koina, a public prediction server, and made no decoys. The
decoys first planned carried their target's measured intensities. They failed the entrapment benchmark: a search could tell
them from a false target, so its error rate was wrong. How should the library be made?

## Considered Options

* Predict every target and decoy alike, on this computer
* Keep the targets' measured spectra and predict the decoys only
* Predict through Koina

## Decision Outcome

Chosen option: "Predict every target and decoy alike, on this computer", because a decoy must differ from a false target in
nothing a search can see.

* **The targets** are the chain's identifications and its searches' contaminants, as before. Their measured spectra and times
  choose them and are then dropped.
* **The decoy** of a target is a permutation of its sequence that keeps trypsin's K and R in place and is no library sequence.
* **The models** are Chronologer, for times, and Prosit2026MetaMorpheusPTM, for spectra. Both run inside mzLib. The spectrum
  model's weights are published separately, and the build refuses any file but the benchmarked one.
* **One library per collision energy.** A spectrum depends on the energy, so each deposit is searched with the library of its own.
* **The entries are the benchmark's.** The benchmark judged targets whose decoy and two further permutations could all be
  predicted. The same rule applies here, though the two further permutations are not written.
* **Peptides of up to 40 residues,** the longest the benchmark judged.

### Consequences

* Good, because no peptide list leaves the machine, and a build does not depend on a server being up.
* Good, because the same chain, weights and energy give the same library.
* Bad, because about 13% of the targets cannot be predicted, mostly for a modification a model does not know, and a DIA search
  cannot find them.
* Bad, because a machine that builds libraries needs a 14 MB file that no package installs.
