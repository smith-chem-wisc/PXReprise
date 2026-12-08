# ptmqtl-reference-v5

ptmQtl's reference case v5 (ptmQtl D96, 2026-12-08). Built by `tools/ptmqtl-reference`
(`dotnet run -c Release --project tools/ptmqtl-reference -- <dir>`) against the released mzLib 1.0.601, which writes every file of
`inputs/` and `expected/`. It applies `ptmQtl:DEF-PTM-PAIR v4` and `ptmQtl:DEF-SITE-TRAIT v2` through mzLib calls only. Synthetic
data; not an age effect. It replaces `ptmqtl-reference-v3`, which stays in ptmQtl as `results/reference_case_v3`. v4 is the
reference case of the open site-trait change (smith #65).

The ptmqtl.* engines must reproduce `expected/` from `inputs/`: numbers to 1e-12 relative, text exactly.
Never edit these files here; a new reference case is a new folder.
