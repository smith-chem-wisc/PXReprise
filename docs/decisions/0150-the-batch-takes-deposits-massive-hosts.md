---
title: "0150 The batch takes deposits MassIVE hosts"
parent: Decisions
nav_order: 150
status: accepted
date: 2026-12-22
decision-makers: the maintainer
---

# The batch takes deposits MassIVE hosts

## Context and Problem Statement

`pxreprise fetch --repository massive` fetches a deposit from MassIVE by hand, and a trial took one through every stage. The batch
could not: a queued deposit PRIDE has no record of was parked as `waiting_other_repository`. Each MassIVE deposit was then a
day of hand work.

## Considered Options

* The batch asks MassIVE instead of PRIDE for a deposit MassIVE hosts, on the same path
* A separate batch, or a separate stage, for MassIVE

## Decision Outcome

Chosen option: "The batch asks MassIVE instead of PRIDE for a deposit MassIVE hosts, on the same path". Every gate, profile and
later stage is then the one PRIDE's deposits have.

* **The way in is the queue.** An entry with the ProteomeXchange accession and the organism is enough. PRIDE is asked first; when
  it has no record and ProteomeXchange names MassIVE, the state entry records `hosting_repository`, and every later question
  (record, file list, SDRF, files) goes to MassIVE. The census does not search MassIVE.
* **An SDRF comes first.** MassIVE's record says little about the samples. Without the question's own SDRF the deposit waits as
  `waiting_massive_sdrf`, before MassIVE is asked anything.
* **Species by NCBI taxon.** MassIVE gives taxon numbers. A record that names any species but the queued one stops the deposit as
  `waiting_other_organism`. That is stricter than for PRIDE, whose queue entries come from its own project record.
* **Single `.raw` files only.** With none, the deposit waits as `waiting_massive_format`. With some, they are searched and the rest are
  counted in the log.
* **Records name their source.** A fact read from MassIVE's record is filed as `massive_record_text`, and the manifest entry names MassIVE
  and its accession as the source of the raw files.

### Consequences

* Good, because a MassIVE deposit needs only an SDRF and a queue entry.
* Bad, because MassIVE publishes no checksum. A file is checked by its size only, so one damaged at MassIVE is found by QC, and
  the deposit then waits for a person.
* Neutral, because a file replacement stays refused for MassIVE: it is matched to PRIDE's checksum.
