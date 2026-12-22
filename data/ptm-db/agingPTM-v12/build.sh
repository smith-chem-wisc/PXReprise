#!/bin/bash
# agingPTM-v12 (PXReprise D147): agingPTM-v11 with one more rule, decision 0147: a GPTMD site needs a peptidoform at 1% that
# carries it (--peptidoform-1pct require). Everything else is v11's (../agingPTM-v11/build.sh says why each input is what it is):
# the same evidence catalog (evidence_v11.duckdb), the same enriched-for exclusions, UniProt 2026_04, the same previous proteome
# and isoform sources. So a v12 file differs from v11's only by the sites the rule drops.
# Usage, from anywhere: build.sh [control]     control: v11's options, tag agingPTM-v11, into control/: must equal v11's files.
set -e
V=F:/pxreprise_ptmdb_v12
DB=F:/aging_data/db
CAT=F:/pxreprise_ptmdb_v11/evidence_v11.duckdb
HERE=$(cd "$(dirname "$0")" && pwd -W 2>/dev/null || pwd)
X=$HERE/../enriched_ptm_exclusions_2026-12-21.tsv
ISO=$DB/isoform_db_staging/v6_union_2026-10-28
HU=$DB/UP000005640_all_genecentric_2026_04.xml
MO=$DB/UP000000589_all_genecentric_2026_04.xml
RA=$DB/UP000002494_all_genecentric_2026_04.xml
if [ "$1" = control ]; then V=$V/control; TAG=agingPTM-v11; RULE="--peptidoform-1pct ignore"; else TAG=agingPTM-v12; RULE="--peptidoform-1pct require"; fi
mkdir -p $V
cd "$HERE/../../../tools/ptm-db"
echo "$(date -u +%H:%M:%S) start $TAG $RULE"
dotnet run -c Release BuildPtmDb.cs -- --mode isoforms --catalog $CAT --out $V/out_iso --tag $TAG --sites-out $V/sites_iso --exclude-enriched "$X" \
  --blocked-cut-evidence drop $RULE \
  --xml human=$ISO/aging_isoforms_union_human.xml --xml mouse=$ISO/aging_isoforms_union_mouse.xml --xml rat=$ISO/aging_isoforms_union_rat.xml \
  --proteome human=$HU --proteome mouse=$MO --proteome rat=$RA
echo "$(date -u +%H:%M:%S) isoforms done"
dotnet run -c Release BuildPtmDb.cs -- --catalog $CAT --out $V/out --tag $TAG --sites-out $V/sites --exclude-enriched "$X" \
  --uniprot-sites regular --blocked-cut-evidence drop $RULE --xml human=$HU --xml mouse=$MO --xml rat=$RA \
  --previous-proteome human=$DB/UP000005640_all_genecentric_2026_03_agingPTM-v9.xml \
  --previous-proteome mouse=$DB/UP000000589_all_genecentric_2026_03_agingPTM-v9.xml \
  --previous-proteome rat=$DB/UP000002494_all_genecentric_2026_03_agingPTM-v9.xml
echo "$(date -u +%H:%M:%S) proteomes done"
