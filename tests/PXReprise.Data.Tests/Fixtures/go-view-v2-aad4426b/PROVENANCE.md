# go's view fixture, v2 (`GoCatalogTests`)

go's own fixture for the catalog's GO join, copied byte for byte from go's repository (`data/fixtures/go-view-v2-aad4426b/`,
go commit `de0fd9e`, 2026-12-13). It replaces `go-view-v1-a83d1c63`: go's DEFINITIONS.md names it as the test of
`DEF-GROUP-GO-ANNOTATION v2` computed from the stored tables. The join of the four tables must give
`expected_go_annotation.tsv`, mzLib's `GoGroupAnnotator` output, row for row.

| file | what | sha256 | rows |
|---|---|---|---:|
| `go_accession_terms.tsv` | (a): the database's direct terms per entry (`go_accession_terms_format 1`) | `3a7b435abea9cad9decf6602c1409e8fd578f30042b18698ae321cba0362d606` | 18 |
| `member_resolution.tsv` | (c): each group member's entry (`member_resolution_format 1`) | `b8f2dc963f36aea5c9ddcad4996dc30c3b600ba51f0bbbea2a0c0dca760fef31` | 21 |
| `go_terms.tsv` | the release's terms (`go_terms_format 1`) | `b9db7a271c77831f8e32ae53ff4b83971aa7ab24aa560e10e57d5795c6f5f34f` | 29 |
| `go_closure.tsv` | the release's is_a + part_of closure (`go_closure_format 1`) | `b989175e1e37a9e2ec0e083c4dede4381907c4d3893e0818c75a029515b7a178` | 152 |
| `protein_groups.tsv` | the 18 groups: name, `;`-joined members, contaminant mark, q-value (v1's file) | `eb97d0fa61fec0724c1fd3c7ad319db0fe160495339ab39ddeed3f983d69f569` | 18 |
| `expected_go_annotation.tsv` | the annotator's 163 rows (`go_annotation_format 1`) | `8281ebe65831a5aa6efd7ce1409d770b48f74c06d565f7ce4aea6261eafa0a46` | 163 |
| `per_file/a_file1.tsv` | (a) of the same database without its two isoforms (`annotation_db_sha256 1111aaaa`) | `cc8f63e70a70d43a71391abf8e1bd7eac4c6e34fb1f9c9e6fbffc4afbb86dccf` | 15 |
| `per_file/a_file2_alone.tsv` | (a) of the isoforms `P04406-2` and `Q13148-3` alone (`2222bbbb`): `P04406-2` term-less | `3f00a685a577f63f21e8b3f6a0a2648a1cf00279e68449954e8be2c743b1947e` | 2 |
| `per_file/a_file2_with_file1.tsv` | the isoforms' rows annotated with file 1 present (`0123abcd`), for comparison only | `d283571eef6713a00dd97320c5a48813b1f08f859fdff639161bacb63fe9dd81` | 3 |

All were written by mzLib at the 1.0.598 tag (`aad4426be`) from a local build, so they carry `#!mzlib_release none`:
synthetic rows, for tests, not for ingest. The inputs are v1's. v2 differs from v1 only at `X11111`, an entry the database
marks entrapment under a plain accession: from mzLib 1.0.598 (go D39) it carries no GO, so its group loses the two terms only
it carried. The ontology is `../go-engine/go-trimmed.obo` (the same file as go's copy, sha256 `01c11e95...`).

**`per_file/` (go's "way 1", go 021 section 3):** the same database split into two files. The catalog's view over
`a_file1.tsv` and `a_file2_alone.tsv`, with the search's `annotation_db_sha256` `0123abcd` and `isoform_of` from mzLib's
accession parser (`P04406-2` to `P04406`, `Q13148-3` to `Q13148`), must equal `expected_go_annotation.tsv` row for row.
