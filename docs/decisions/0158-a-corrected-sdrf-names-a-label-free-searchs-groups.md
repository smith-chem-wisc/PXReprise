---
title: "0158 A corrected SDRF may name a label-free search's groups, and change nothing else"
parent: Decisions
nav_order: 158
status: accepted
date: 2026-12-25
decision-makers: the maintainer
---

# A corrected SDRF may name a label-free search's groups, and change nothing else

## Context and Problem Statement

A deposit with no usable SDRF is searched on the engine's default design: every file is its own sample of one group. The
differential stage then has nothing to compare. Often the groups are found later, in a paper's supplement or from its
authors. For an isobaric search, `differential --sdrf` already takes the corrected SDRF and works from the stored
reporter values. For a label-free one it refused, so the only way to a comparison was to search again.

Which parts of a corrected design do the stored label-free quantities already cover?

## Considered Options

* Take only the group names (with individuals and strata) from the SDRF, and refuse any other difference
* Take any design, and combine the stored per-file intensities anew
* Search again

## Decision Outcome

Chosen option: take only the names. FlashLFQ reads the files, the samples they belong to, and their fractions and
technical replicates while it quantifies, so those must stay as they were. The condition's name enters in two places
(mzLib 1.0.603):

* normalisation, which the engine's profiles leave off;
* match-between-runs, which scores a transfer between two conditions on the fold change between the files, and one within a
  condition on the acceptor's own intensities.

So the `msms_only` basis is what a search with these groups gives. `mbr_kept` may hold other transfers than such a search
would, and the stage records that as a finding, `transfers_scored_in_one_group`.

### Consequences

* Good, because a deposit whose groups are found later gets its comparisons in seconds, not after another search.
* Good, because the refusal names the samples that differ, so a deposit that does need a new quantification is known at once.
* Bad, because a deposit whose fractions were read as samples still needs that quantification.

### Confirmation

`DifferentialStageTests`: a one-group search with a corrected SDRF gives the same effects as the same quantities under a
design that names the groups; joined samples, split samples, another fraction and a missing file are each refused.
