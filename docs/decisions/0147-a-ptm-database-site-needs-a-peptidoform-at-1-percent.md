---
title: "0147 A PTM database site needs a peptidoform at 1% that carries it"
parent: Decisions
nav_order: 147
status: accepted
date: 2026-12-22
decision-makers: the maintainer
---

# A PTM database site needs a peptidoform at 1% that carries it

## Context and Problem Statement

Each agingPTM database adds to a UniProt proteome the biological PTM sites that GPTMD found in the deposits PXReprise
searched. A site goes in when the deposits that identify it at a site q-value of 1% sum to at least 5 PSMs. That q-value is
the site's own. The builder never asked whether any peptide that carries the site passes 1% itself, and some sites pass while
every one of their peptidoforms misses. Decision 0134 left this open.

Of the 18,215 sites agingPTM-v11 added, 2,171 (11.9%) have no peptidoform at 1% that carries them. A site in the
database is searched in every later deposit, so a wrong one costs a little in each.

## Considered Options

* Require one peptidoform at 1%, and rebuild now
* Require it from the next build on, which would come with the next evidence
* Keep the site's q-value alone

## Decision Outcome

Chosen option: "Require one peptidoform at 1%, and rebuild now", as agingPTM-v12. `BuildPtmDb.cs --peptidoform-1pct require`:

* **The rule.** A site stays only if at least one target peptidoform in the catalog's `peptidoforms_1pct`, from the site's own
  deposits, carries it: the site's accession is among the peptidoform's, the modification matches by its Unimod number and
  residue, and the residues around it equal the site's `sequence_window`.
* **Protein N-terminal acetylation** is matched on the peptidoform's N-terminal tag.
* **A peptidoform cut at a blocked lysine does not count** (decision 0134).
* **Order.** The check comes after every other rule, so every other drop reason keeps its count. A site moved to its gene's
  current entry is judged on the accession its evidence names.
* **What it leaves alone:** UniProt's own sites, in both the proteomes and the isoform overlays.
* **Earlier builds still rebuild.** The default, `ignore`, is the behaviour of agingPTM-v11 and earlier.

agingPTM-v12 uses agingPTM-v11's evidence, UniProt release and exclusions, so the rule is the only difference between them.
Profiles: `label-free-dda@20`, not yet released, takes agingPTM-v12, and `tmt-dda@10` is `tmt-dda@9` on it.
`label-free-dda-lowres@13` stays on agingPTM-v3.

### Consequences

* agingPTM-v12 drops 2,171 proteome sites (human 816, mouse 1,145, rat 210) and 60 isoform sites. 16,044 of the proteome sites
  remain. The dropped-site tables list two more mouse rows: two old entries moved to one current site, and one site stays because a
  second entry's evidence supports it.
* Good, because every site the builder adds now rests on at least one peptide that passes the same 1% a result must pass.
* Neutral, because GPTMD can still find a dropped site again in a deposit where it is real.
* Bad, because deposits searched on agingPTM-v11 and on v12 are not searched against the same database. Provenance names the
  database of each.
* Not measured: the effect on a search. The two databases differ by 2,171 of the 18,215 sites the builder adds.
* The rule needs the catalog's peptidoforms, so it cannot run from a saved site list (`--from-sites`).

### Confirmation

The build record is `data/ptm-db/agingPTM-v12/`. The new builder with `ignore` rebuilds all six agingPTM-v11 files byte for byte.
With `require`, each file loses the dropped features and gains no line. Every dropped site has a peptidoform above 1%, which
shows that the match found its evidence. Guard tests hold both profiles to their previous version line by line.
