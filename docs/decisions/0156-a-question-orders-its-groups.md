---
title: "0156 A question orders its groups"
parent: Decisions
nav_order: 156
status: accepted
date: 2026-12-24
decision-makers: the maintainer
---

# A question says which group a comparison puts on top

## Context and Problem Statement

The differential stage compares every pair of a dataset's groups, and mzLib puts the later name in the alphabet on top. So `young` stands over
`old`, and `aged` under `young`. Every row names its two sides, so nothing published is wrong, but datasets cannot be read side by side: 1,359 of
the 2,052 comparisons in aging's catalog stand the other way round from the order a reader expects.

## Considered Options

* A reference level per dataset (mzLib's `FactorSpec.ReferenceLevel`).
* A list of pairs per dataset.
* An order of the groups per dataset, each compared over every group after it.

## Decision Outcome

Chosen option: an order, `[group_orders.<key>] numerator_first = [...]` in the question, passed to mzLib as the comparisons to run
(`DifferentialRequest.Contrasts`). A reference level would drop the comparisons that do not touch it (24 over 12 months, with 3 months the
reference). A list of pairs says the same as an order at greater length, and can contradict itself.

* A group the order does not name stops the stage with the names on both sides. It is never compared in a guessed direction. The search is kept, so
  the statistics can be run again once the order is right.
* A name with no group in the data is recorded (`group_order.not_in_the_data`): its samples were left out.
* With no order the direction stays alphabetical, and the log and the provenance say so.
* The engine does not check that an order is sensible. Reversed, it turns every sign round and nothing fails, so the question that writes the
  orders checks them against its own facts (aging's program compares them with the ages in the sample sheets).

### Confirmation

On three delivered datasets run again with aging's orders (PXD031782, PXD032202 and PXD011741-cortex), every row is there, the
p-values and q-values are the same, and only what belongs to a side has changed sides.
