---
title: "0115 A search worker runs full searches for its controller, and reads a frozen copy of the spectral library chain"
parent: Decisions
nav_order: 115
status: accepted
date: 2026-12-12
decision-makers: the maintainer
---

# A search worker runs full searches for its controller, and reads a frozen copy of the spectral library chain

## Context and Problem Statement

A batch searches one deposit after another on one machine. A second machine can already probe deposits for it: a probe
worker, which takes assignments from the controller through a shared folder and hands back probe packages
(`[worker]` and `[workers]` in the machine file, `WorkerShare`). Searching is what takes the time, so the controller
should be able to hand whole deposits to a second machine too: the worker fetches the raws from PRIDE itself, searches
with the release and databases the controller names, and hands the search back.

The controller stays the only writer of the store, the manifests and the spectral library chains: it checks each
returned search, delivers it as if searched there, and publishes. One part had no answer yet. Each search reads its
organism's spectral library chain and, under MetaMorpheus's own update, writes the chain's next version. Two machines
searching at once would both write it.

## Considered Options

* The worker reads a frozen copy of each chain, as of its software generation, and never writes one; the controller
  builds the next version from the returned search's PSMs
* Both machines write one chain through the shared library remote (`spectral_library_remote`)
* The worker searches without a spectral library

## Decision Outcome

Chosen option: the worker reads a frozen copy and never writes one (the maintainer, 2026-12-12), because it keeps one
chain with one writer. The controller already builds a library version from a search's PSM table for the ion-trap chains
([decision 0092](0092-one-spectral-library-per-fragmentation-type.md), `LibraryFromPsms`), and does the same for a
returned search, onto the chain's current version, not the frozen one the worker read. A worker's provenance records the
library version it read.

Since [decision 0157](0157-an-idle-search-worker-probes.md) a search worker with nothing to search also probes, one deposit at a time.

### Consequences

* Good, because nothing but the controller ever writes a chain, so a chain's history stays one line that `Rollback` and
  the library repair can walk.
* Good, because the worker needs no write access to anything of the controller's except its own outbox.
* Bad, because a worker's search reads an older library version than the controller would at that moment. How often the
  frozen copy is refreshed (at each release, or on a schedule) is still to be set.
* Good, because any number of search workers can read the same frozen copy. Several are told apart by name
  (`[worker] name`, `[workers] search_workers`, 2026-12-23), each with its own assignments, outbox and heartbeat; the
  controller stays the one writer, and finishes their returned searches one at a time.
* Neutral: `LibraryFromPsms` was written for ion-trap chains. Before a returned Orbitrap search grows a chain, a trial
  checks that it rebuilds a version as MetaMorpheus's own update does. If it does not, the controller either adds no
  spectra from worker searches, or takes MetaMorpheus's update file from the worker and merges it.

### Confirmation

The search role is built as a series of pull requests: temporary files from the machine file, a read-only library mode for
a search, library sets on the shared folder, the role's layout and keys, the worker's driver, assignment on the
controller, and the controller taking a returned search in. Tests check that a read-only search leaves the registry
unchanged, and that a returned search grows the chain on its current version. Before the first assignment, both machines
search one small deposit with the same library set and the results are compared.
