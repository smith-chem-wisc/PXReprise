# ptmqtl.* reference case v5 (D96)

The ptmQtl engines in PXReprise (`src/PXReprise.Runner/PtmQtl*`) must reproduce `expected/` from `inputs/`. Built by PXReprise's
`tools/ptmqtl-reference` (2026-12-08) against the released mzLib 1.0.601. It applies `design/DEFINITIONS.md`
(`ptmQtl:DEF-PTM-PAIR v4`, `ptmQtl:DEF-SITE-TRAIT v2`) through mzLib calls only. Synthetic data, NOT AN AGE EFFECT.

    dotnet run -c Release --project tools/ptmqtl-reference -- <dir>

Compare numbers to 1e-12 relative. Text columns must match exactly.

## What changed from v3

Type A moved to `DEF-PTM-PAIR v4`: a site seen modified in fewer than 3 of a deposit's spectra is left out of its type A (D96).
- **`inputs/occupancy.tsv` has a new column,** `n_modified_psms`: the spectra that show the modification at that site in that run
  (`ptm_stoichiometry.n_modified_psms`). A site's are summed over the deposit.
- **Two new sites,** each seen modified in one spectrum of a few runs, and covered in the rest:
  - **P5 S23** has 2 spectra in D1, so it is in none of D1's type A pairs. It has 3 in D2, so it is in D2's.
  - **P6 S33** has 3 in D1, so it is in D1's. D2 does not have it.
- `DEF-SITE-TRAIT v2` does not apply D96. Both sites are `BelowSupport` in D1's fits.
- **D78:** D1 is still labelled depth-like (3 real calls; the null makes 0, 0 and 1, 11 %), and D2 is still not.

Everything else is as in v3 (`results/reference_case_v3/README.md` in ptmQtl): its sites, runs, inputs and rules are
unchanged, and so are the rhos and p-values of its pairs. Their q-values move, since each deposit tests more pairs.
