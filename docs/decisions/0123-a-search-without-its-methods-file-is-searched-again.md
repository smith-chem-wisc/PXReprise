---
title: "0123 A search that wrote no QuantificationMethods.md is searched again at once"
parent: Decisions
nav_order: 123
status: accepted
date: 2026-12-15
decision-makers: the maintainer
---

# A search that wrote no QuantificationMethods.md is searched again at once

## Context and Problem Statement

From the release after 1.1.16, MetaMorpheus writes `QuantificationMethods.md` beside a search's quantities: how they were
made, from the settings that search really used (MetaMorpheus #3019). datarepo keeps it in the bundle, and the catalog serves
it. A search without it would be delivered with nothing that says how its quantities were made.

MetaMorpheus writes the file for every search asked to quantify, one that could not quantify included. So a missing file means
something went wrong, and it should be rare. What should the batch do then?

## Considered Options

* Deliver the search without it
* Hold the search until a person looks
* Write the file from the saved settings
* Search again at once, and ask for a person only if the file is missing again

## Decision Outcome

Chosen option: search again at once. A held search waits for someone who has to run it again anyway.

- **When:** the search passed every other check, its MetaMorpheus is a release after 1.1.16, and it is not a DIA search, whose
  task writes no such file.
- **How:** the search is set aside whole (`04_search.interrupted-<utc>`), and the next one runs in the same slot, not on a later
  pass. It uses the files already calibrated, so only the tasks after Calibration run again.
- **Once.** If the file is missing again, the deposit settles as `search_failed`, is not delivered, and is listed in the run's
  `notices.tsv` as `no_quantification_methods`. Its spectral library chain stays on, since the library is not at fault.
- **STOP:** a driver told to stop does not start the second search. The next driver does.

Writing the file from the saved settings was rejected: it would say what should have happened, not what the search did.

### Consequences

* Good, because every quantified search delivered from that release on says how its quantities were made.
* Good, because the first search's spectral library is never registered, so its spectra are not added twice.
* Bad, because a search's later tasks run twice for one small file. MetaMorpheus writes it among its last steps, so this
  should almost never happen.
* Neutral: a search run by hand (`pxreprise search`) fails with the reason, and whoever ran it runs it again.

### Confirmation

Tests: a search without the file fails for that alone and registers no library; the batch searches again at once, from the
finished calibrations, and only once; a STOP leaves it to the next driver.
