---
title: "0136 GPTMD also tries each database modification at the peptide's other residues"
parent: Decisions
nav_order: 136
status: accepted
date: 2026-12-21
decision-makers: the maintainer
---

# GPTMD also tries each database modification at the peptide's other residues

## Context and Problem Statement

GPTMD looks for precursor mass that a matched peptide leaves unexplained, and tries modifications that would explain it.
A match to a peptide that already carries a modification the database lists (a UniProt phosphoserine, say) leaves no mass
unexplained, so GPTMD never tries that modification at any other residue, and the search can only report the annotated
one.

MetaMorpheus #2913 (in every release since 1.1.13) adds a GPTMD setting for this, `AddAlternativeSitesForDatabaseMods`,
"Try database modifications at other residues" in its GPTMD window, off by default. With it on, each database
modification on a matched peptide is moved to every other residue of the peptide where a GPTMD modification of the same
chemistry fits. Each move is scored and filtered (here by `ImprovedScoreFilter`) as an ordinary GPTMD candidate, and the
moves that tie or beat the best placement the database already offers are added; a move to another amino acid must beat
it. A move to the same amino acid is written under the database's own name, a move to another under GPTMD's.

`label-free-dda@12` to `@19` left it off, after a trial without entrapment ("+0.1% peptidoforms, nothing measured").
Should the GPTMD of new searches turn it on? The maintainer, 2026-12-21: "the gptmd phase of new searches for pxreprise
should check also 'Try database modifications at other residues'".

## Considered Options

* Off, MetaMorpheus's default, as `@12` to `@19`
* On, in a new profile version

## Decision Outcome

Chosen option: on, in `label-free-dda@20` (`@19` plus `[metamorpheus_settings.gptmd] AddAlternativeSitesForDatabaseMods =
true`), because the maintainer asked for it and entrapment shows it adds sites on wrong proteins at no more than GPTMD's
own rate.

Measured with MetaMorpheus 1.1.17 and `@19`'s task files, the two arms differing only in this key, on the mouse 2026_04
proteome with a shuffled partner for every protein, so that a site on a partner is false by construction. The partners
carry the same database phosphosites as the targets, so a match to a wrong protein can move one as readily as a match to a
right one.

| | phospho-enriched (2 files) | not enriched (6 files) |
|---|---|---|
| sites the setting adds, on targets | 508, over 333 proteins | 8 (collagen hydroxyproline) |
| on partners | 5 (1.0%; GPTMD's own sites: 1.17%) | 1 |
| modification sites at a PEP q-value of 1%, targets / partners | 11,526 / 46 to 11,590 / 48 | 1,739 / 14 to 1,750 / 9 |
| target peptides at 1% | 9,276 to 9,275 | 8,966 to 8,890 |
| GPTMD's time | unchanged | unchanged |

### Consequences

* Good, because a deposit enriched for a modification UniProt annotates gets that modification tried where the spectrum
  puts it, not only where the annotation does.
* Good, because the sites it adds go on wrong proteins no more often than GPTMD's own.
* Neutral, because a deposit enriching nothing barely changes: few of its matched peptides carry a database modification.
* Bad, because entrapment measures only sites put on wrong proteins. It does not say whether a moved site is on the right
  residue of the right peptide, and this decision does not claim that it is.
* Bad, because the counts are small: two deposits, two and six files.

### Confirmation

A guard test holds `label-free-dda@20` to `@19` line by line, the new table's two lines apart, and checks that the key
reaches MetaMorpheus's GPTMD task file, turned on, and no other task's.

## More Information

Earlier versions keep the setting off (a profile never changes). A question adopts it by naming `label-free-dda@20`.
