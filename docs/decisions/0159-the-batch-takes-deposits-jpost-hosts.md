---
title: "0159 The batch takes deposits jPOST hosts"
parent: Decisions
nav_order: 159
status: accepted
date: 2026-12-26
decision-makers: the maintainer
---

# The batch takes deposits jPOST hosts

## Context and Problem Statement

A queued deposit that jPOST hosts was parked as `waiting_other_repository`. A question now wants one (45 mouse kidney runs of
PXD058684). MassIVE's deposits already have a way through the batch ([0150](0150-the-batch-takes-deposits-massive-hosts.md)).

## Considered Options

* jPOST takes MassIVE's path, with its own listing, record and download
* A person downloads the files, and the search is run by hand
* A jPOST client in mzLib first, then the engine

## Decision Outcome

Chosen option: jPOST takes MassIVE's path. Everything decision 0150 says of a MassIVE deposit holds for a jPOST one: the queue is
the way in, the question's SDRF comes first (`waiting_jpost_sdrf`), species are compared by taxon, only single `.raw` files are
searched (`waiting_jpost_format` with none), and a file replacement is refused. What differs was measured on JPST003472 on
2026-12-26:

* **The record is ProteomeXchange's XML.** It gives the jPOST accession, title, description, species, instruments and
  modifications. jPOST has no public record service.
* **The listing is one FTP request.** It gives exact sizes, 737 files in 2 seconds. jPOST's HTTPS index rounds sizes ("2G"), and
  asking for each file's size took 61 seconds. A listing that does not end with the server's "transfer complete" is an outage,
  never a shorter listing.
* **The files come over HTTPS** from `storage.jpostdb.org`, through mzLib's resumable downloader.
* **Every record names jPOST**: the manifest's `repository`, `jpost_accession`, `jpost_path` and `jpost_size_bytes`, and the
  sources `jpost_record_text`, `jpost_declared_modifications` and `jpost_dataset_record`.

### Consequences

* Good, because a jPOST deposit needs only an SDRF and a queue entry, and MassIVE and jPOST share one path.
* Bad, because jPOST gives no checksum, as MassIVE gives none. A file is checked by its size, so one damaged at jPOST is found by QC.
* Neutral, because the client is the engine's, not mzLib's. It can move there without changing any record.
* iProX deposits still wait as `waiting_other_repository`.
