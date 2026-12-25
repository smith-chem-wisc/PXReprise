---
title: "0157 An idle search worker probes"
parent: Decisions
nav_order: 157
status: accepted
date: 2026-12-24
decision-makers: the maintainer
---

# A search worker with nothing to search probes a deposit

## Context and Problem Statement

A search worker is given only deposits that passed their probe ([decision 0115](0115-a-search-worker-reads-a-frozen-library.md)). A probe takes one to
three hours, and only the delivering machine and the probe worker make them, one at a time each. Two search workers finish faster than that: on
2026-12-24 one stood idle for an hour with 66 deposits waiting for their probe. The maintainer: "Anything we can do to keep all the boxes busy all
the time is really important."

## Considered Options

* An idle search worker probes one deposit and hands the probe back; the controller screens the pass and assigns the whole search.
* It probes and goes straight on to the whole search.
* The controller probes several deposits at once.

## Decision Outcome

Chosen option: it hands the probe back. The controller's duplicate screen, its chemistry screen and the choice of what is assigned stay in one place, and
the package is the probe worker's, checked by the same code. Going straight on would skip those screens or need them twice. More probes on the
controller would slow the ones under way, and the machine that is idle would stay idle.

* One probe at a time for each search worker, and only when nothing else is assigned to it and no pass is waiting. A probe takes no place in `search_window`,
  so a pass that turns up meanwhile is assigned beside it and is searched next.
* A deposit a person asked for goes first. One asked for under a named profile is probed by the controller, since a worker is not told that profile.
* The deposit has its own status, `probe_assigned_to_search_worker`: it is no pass, so nothing that reads a whole search's assignment may read it. A take-back
  puts it back where it was, a person's request at its own place.
* The row of `assigned.tsv` says what is asked (`task` = `probe`), not `facts.json`: a row is replaced whole, so a worker never reads a new row with old facts.

### Consequences

* Good, because a search worker waits for work only when no deposit is left to probe.
* Bad, because the probe's raw files (three, as a rule) are downloaded again for the whole search. The worker could keep them, but the search may go to
  another machine, and its rule that nothing stays once the controller has the package is what keeps its disk clean.
* Bad, because a worker that has begun a probe finishes it before it takes up a pass.

### Confirmation

Tests cover the assignment, one at a time and a pass first; the pass assigned whole after its probe; refusals; a take-back; a driver of another release; and STOP.
