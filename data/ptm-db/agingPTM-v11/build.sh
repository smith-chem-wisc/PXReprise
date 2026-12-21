#!/bin/bash
# agingPTM-v11 (PXReprise D29, D91, D131), cumulative as v10, on the same UniProt release, 2026_04 (the REST service still
# served 2026_04 on 2026-12-21), with the maintainer's v11 selection (smith #120) and decision 0134:
#   - Evidence: EvidenceCatalog.cs over the newest catalog, 390105ef13b8d951 (catalog version 18, builder 1.1.0), plus the
#     newest kept bundle of every deposit it no longer serves (62), minus data/ptm-db/evidence_dropped.tsv: 376 bundles.
#   - Enriched-for exclusions: the batch's own record today (EnrichedExclusions.cs) with 11-24's list kept: 62 deposits.
#   - Selection: no dimethyl-K, dimethyl-R, succinyl-, glutaryl-, crotonyl-, butyryl- or hydroxybutyryl-K; trimethyl-K only
#     on histones; hydroxy-P only before a collagen repeat's glycine (#120). New in v11 (0134): a site of a lysine
#     modification that blocks trypsin does not count a peptide cut at it (--blocked-cut-evidence drop).
#   - The previous proteome (D91's relocation): the plain 2026_03 XMLs v10 read are gone from the machine. The agingPTM-v9
#     XMLs on 2026_03 stand in: v9 was built from those exact files and the builder changes only <feature> lines, while
#     the relocation reads accession, sequence, gene name and Ensembl gene ids. v10's own code (bfd54ad) on v10's evidence
#     with v9 as the previous proteome rebuilt all three v10 XMLs byte for byte.
#   - The isoform overlays are annotated from aging's v6 union sources (aging 175), as v7's to v10's.
# Run from tools/ptm-db.
set -e
V=F:/pxreprise_ptmdb_v11
DB=F:/aging_data/db
LIVE=F:/aging_data/repo/catalogs/catalog-390105ef13b8d951.duckdb
CAT=$V/evidence_v11.duckdb
HERE=$(cd "$(dirname "$0")" && pwd)
X=$HERE/../enriched_ptm_exclusions_2026-12-21.tsv
ISO=F:/aging_data/db/isoform_db_staging/v6_union_2026-10-28
HU=$DB/UP000005640_all_genecentric_2026_04.xml
MO=$DB/UP000000589_all_genecentric_2026_04.xml
RA=$DB/UP000002494_all_genecentric_2026_04.xml
mkdir -p $V
cd "$HERE/../../../tools/ptm-db"
echo "$(date -u +%H:%M:%S) evidence"
[ -e "$CAT" ] || dotnet run EvidenceCatalog.cs -- --catalog $LIVE --out $CAT --drop "$HERE/../evidence_dropped.tsv" \
  --manifest F:/aging_data/batch/manifest.yaml
echo "$(date -u +%H:%M:%S) exclusions"
dotnet run EnrichedExclusions.cs -- --manifest F:/aging_data/batch/manifest.yaml --state F:/aging_data/batch/state.json \
  --also "$HERE/../enriched_ptm_exclusions_2026-11-24.tsv" --out "$X"
echo "$(date -u +%H:%M:%S) proteomes"
dotnet run BuildPtmDb.cs -- --catalog $CAT --out $V/out --tag agingPTM-v11 --sites-out $V/sites --exclude-enriched "$X" \
  --uniprot-sites regular --blocked-cut-evidence drop --xml human=$HU --xml mouse=$MO --xml rat=$RA \
  --previous-proteome human=$DB/UP000005640_all_genecentric_2026_03_agingPTM-v9.xml \
  --previous-proteome mouse=$DB/UP000000589_all_genecentric_2026_03_agingPTM-v9.xml \
  --previous-proteome rat=$DB/UP000002494_all_genecentric_2026_03_agingPTM-v9.xml
echo "$(date -u +%H:%M:%S) isoforms"
dotnet run BuildPtmDb.cs -- --mode isoforms --catalog $CAT --out $V/out_iso --tag agingPTM-v11 --sites-out $V/sites_iso --exclude-enriched "$X" \
  --blocked-cut-evidence drop \
  --xml human=$ISO/aging_isoforms_union_human.xml --xml mouse=$ISO/aging_isoforms_union_mouse.xml --xml rat=$ISO/aging_isoforms_union_rat.xml \
  --proteome human=$HU --proteome mouse=$MO --proteome rat=$RA
echo "$(date -u +%H:%M:%S) done"
