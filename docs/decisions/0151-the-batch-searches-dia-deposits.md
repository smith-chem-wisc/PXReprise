---
title: "0151 The batch searches DIA deposits"
parent: Decisions
nav_order: 151
status: accepted
date: 2026-12-22
decision-makers: the maintainer
---

# The batch searches DIA deposits against the library their collision energy fits

## Context and Problem Statement

`dia@2` searches a DIA deposit by hand, with a library a person picks. The batch parked every DIA deposit as `waiting_dia`. A
library's spectra are predicted at one collision energy, so the batch has to know a deposit's energy to pick one.

MetaMorpheus's DIA amounts failed our accuracy test of 2026-11-30. What it identifies stands. The maintainer wants the identifications now
and a second search for the amounts later.

## Considered Options

* The batch reads the energy from the raws and picks from the libraries the machine file names
* The question names a library for each DIA deposit
* The batch builds a library for each deposit

## Decision Outcome

Chosen option: "The batch reads the energy from the raws and picks from the libraries the machine file names". The energy is in every scan
filter, so nobody has to look it up. A library takes hours to build and serves many deposits.

* **The machine file lists the libraries** in `[dia_libraries.<organism>]`, each under its energy.
* **The rule.** The wanted energy is the runs' setting plus 7. The nearest library is taken when it lies within 2 of that. A stepped
  energy counts as the mean its scan filter states. So libraries at 32 and 35 serve runs set to 23 to 30.
* **No library fits:** the deposit waits as `waiting_dia_library`, and its record says which energy it wants. A library named later
  gives it another look by itself. A deposit whose runs want different libraries waits too: one search reads one library.
* **It is asked twice,** after the probe, before the whole download, and again on every run before the search.
* **No differential statistics** are run on a DIA search, whatever the question says, and the manifest entry carries the flag
  `dia_amounts_provisional`.

### Consequences

* Good, because a question gets DIA deposits by naming `dia@2`.
* Bad, because the plus-7 rule rests on two instruments' runs (a QE HF and an HF-X), and no run stepped as widely as 10 either side was
  tested.
* Bad, because each deposit has to be searched again for its amounts.
