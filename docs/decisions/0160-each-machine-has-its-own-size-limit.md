---
title: "0160 Each machine has its own size limit"
parent: Decisions
nav_order: 160
status: accepted
date: 2026-12-28
decision-makers: the maintainer
---

# A deposit goes to a machine that can search it

## Context and Problem Statement

`[deposit_limits] max_est_ms2` ([decision 0009](0009-limits-belong-to-the-machine.md)) is one number for every machine of a batch, and a deposit goes to the
search worker with the most room, whatever its size. The machines differ: over about 200 label-free searches the peak memory was about 26 GB
plus 16 GB for each million MS2, so a machine with 128 GB takes about 5 million and one with 256 GB about 10 million. On 2026-12-28 a deposit of about
6.75 million went to the one with 128 GB. The one limit has to stay where the smallest machine is.

## Considered Options

* A limit for each search worker, and one for the delivering machine, in the delivering machine's file.
* Each worker states its own limit, or its memory, in its heartbeat.
* Order the workers, the largest last.

## Decision Outcome

Chosen option: the delivering machine's file. It decides who gets what, so what it decides by stands in one place and is logged at its start. A limit in the
heartbeat would need every worker's file edited to move one step, and a worker of an older release would state none. An order sends a large deposit to
a small machine as soon as the large one is full.

* `[workers.search_max_est_ms2]` gives a named search worker the largest search it is assigned, in estimated MS2. `[workers] here_max_est_ms2` is the
  delivering machine's own. Each is optional, and none changes anything for a machine that sets none.
* `[deposit_limits] max_est_ms2` still decides whether a deposit is searched at all.
* A deposit above `here_max_est_ms2` waits, as a pass, for a search worker that takes it, and the smaller ones go on meanwhile. It is never fetched here.
* The limit here does not hold a deposit that can go to no worker for another reason: a DIA deposit, one a worker did not manage in its time, or
  one downloaded here already. Holding it would lose it.
* The estimate is the probe's (`est_ms2` in `state.json`), now recorded for every deposit that is probed. One probed by an earlier release has none, and no limit holds it.

### Consequences

* Good, because the largest machine can be given larger deposits with no risk to the others.
* Bad, because a driver with such a deposit left does not end while the worker that takes it is away. It says so every half hour, and STOP ends it.
* Bad, because the estimate is of spectra. An isobaric search's memory hardly follows it.

### Confirmation

Tests cover the choice of worker, the wait and its end, a smaller deposit going on meanwhile, a deposit no machine takes, one a worker did not manage, and
settings that would hold nothing back.
