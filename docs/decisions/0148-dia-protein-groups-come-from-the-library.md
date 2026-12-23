---
title: "0148 DIA protein groups come from the library's own protein names"
parent: Decisions
nav_order: 148
status: accepted
date: 2026-12-22
decision-makers: the maintainer
---

# DIA protein groups come from the library's own protein names

## Context and Problem Statement

`dia@1` ([0072](0072-dia-search-mode.md)) runs MetaMorpheus 1.1.16's DIA library search on its own settings alone. 1.1.16 finds a
precursor's proteins by digesting the protein databases in silico. A spectral library holds peptides from searches of many
deposits, and its decoys are permuted sequences that no database holds, so a digest can miss both. MetaMorpheus 1.1.17 adds
`ProteinGroupsFromLibrary`: a precursor's proteins are the ones its library entry names. It is off by default, and a DIA
profile could not turn it on, since every `[metamorpheus_settings]` was refused there.

## Considered Options

* A new profile version, `dia@2`, that states the setting
* MetaMorpheus's default, the digest

## Decision Outcome

Chosen option: "A new profile version, `dia@2`, that states the setting".

* **`dia@2`** is `dia@1` on MetaMorpheus 1.1.17 and agingPTM-v12, with `ProteinGroupsFromLibrary = true`. It also writes out two of
  1.1.17's defaults, `WriteDecoys = true` and `FilterThreshold = 0.01`, so that a later default cannot move them.
* **A settings scope of its own.** `[metamorpheus_settings.dia_library_search]` sets keys of the DIA task. The DDA scopes and `all`
  are still refused in a DIA profile, and a DIA setting never reaches a DDA task. A key the pinned MetaMorpheus does not write
  stops the search when it is set up.
* **Amounts are provisional.** The accuracy test of 2026-11-30 failed: known changes were off by up to 1.2 log2, against a limit
  of 0.2. `dia@2` can be used for what was identified. Its amounts wait for a fragment rule that passes.
* **It stays pending.** The batch routes no DIA deposit to it yet.

### Consequences

* Good, because target and decoy proteins are named in one way, by the library.
* Bad, because a library entry without an accession joins no protein group. The library build counts those in its record.

Amended 2026-12-23, before its release: `dia@2` runs MetaMorpheus 1.1.18, whose DIA task writes the same default settings as 1.1.17.
