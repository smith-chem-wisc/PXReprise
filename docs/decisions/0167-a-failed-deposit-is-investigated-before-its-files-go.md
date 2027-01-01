---
title: "0167 A failed deposit is investigated before its files go"
parent: Decisions
nav_order: 167
status: accepted
date: 2027-01-01
decision-makers: the maintainer
---

# A failed deposit keeps its files, and asks for its cause to be found

## Context and Problem Statement

A search worker deleted a deposit's folder as soon as the delivering machine had its package, however the search had ended, and also when the deposit was taken
back. On 2026-12-30 the quality check refused one raw file of 228: the repository's own copy was cut short. A minute after the hand-off the worker deleted the other 227
(63 GB), while the row in `decisions_needed.tsv` said they waited on disk. Leaving the one file out took a minute to decide and 1 h 45 min of downloading to carry out.

A failed search or download was not listed for a person at all. It was a line in the log and a status.

The maintainer: "maybe someone takes a moment to see what happens before we just toss everything in the bin", and the files that are kept "should be linked to some sort of prompt that
brings about an investigation of the failure and potential mitigations".

## Considered Options

* Keep the files of a failed deposit, and leave a file that asks a person or an AI agent to find the cause, with the facts and the ways out.
* Keep the files for a fixed time, then delete them.
* Keep the files, and say nothing more.
* Start an AI agent from the batch at each failure.

## Decision Outcome

Chosen option: keep the files, and ask for the cause. A fixed time deletes the files of whoever is away longest. Files kept with no question attached fill the disk and are deleted in
a hurry. An agent started by the batch would need its own login, cost and permissions on every machine, and most installations have none; the file works for an agent that already
looks after the batch, and for a person.

* **What counts as a failure:** the whole deposit's download failed (`fetch_failed`), its quality check refused files (`skipped_acquisition_full`), or its search failed (`search_failed`).
* **The file:** `00_investigation/<time>-<status>.md` in the deposit's folder. It says what the batch knows (for each refused file, its size against the repository's and the deposit's usual
  size; for a search, the end of its log), what to find out, what could be done and what each way costs, and what to tell the person who decides. It asks that nothing is deleted or
  retried until they have chosen. The failure's row in `decisions_needed.tsv` names it, and so does `batch.log`. `batch status` lists the failures nobody has dealt with.
* **Each failure is told.** The same failure after a retry is a new row, because the retry did not cure it.
* **A search worker deletes only what succeeded.** It keeps the folder of a whole search that ended any other way, or was taken back, and lists it on the share. It deletes the folder once the
  deposit is delivered from anywhere, or a person runs `batch release`. A release names one failure, so it never frees what a later one kept.
* **A retry goes to the machine that holds the files,** when it has room. The probe a retry begins with deletes none of them, and the fetch downloads only what is missing.
* Probe files are still deleted as they are handed off: they are three files, and a pass fetches them again.

### Consequences

* Good, because a mistake in the decision costs a minute, not a download.
* Good, because the next person, or agent, starts from the facts and not from the log.
* Bad, because kept folders take disk until somebody decides. They are listed with their sizes, and a worker that stops at its disk floor names them.
* Bad, because a retry may go to another machine when the one with the files is full of work, and downloads them again.

### Confirmation

Tests replay the incident on a worker: a failed deposit's raws outlive the hand-off, the retry's probe and a release of an earlier failure, and go at their own release. Others cover
the take-back, the choice of worker, delivery, and what the file says for each failure.
