# ptmqtl-reference-v7

Built here by `tools/ptmqtl-reference` (`dotnet run -c Release --project tools/ptmqtl-reference -- <dir>`), 2026-12-21,
against the released mzLib 1.0.602: `inputs/` and `expected/` as the program writes them. `README.md` is ours. ptmQtl
keeps a pointer to it as `results/reference_case_v7`. It applies `ptmQtl:DEF-PTM-PAIR v4` and `ptmQtl:DEF-SITE-TRAIT v3`
through mzLib calls only. Synthetic data; not an age effect.

The ptmqtl.* engines must reproduce `expected/` from `inputs/`: numbers to 1e-12 relative (1e-8 for a site-trait row
with counted runs, an optimizer's output; see README.md), text exactly. It replaces v6 (`ptmqtl-reference-v6`), whose
every value it keeps. Never edit these files here; a new reference case is a new folder, and a rebuild on a new mzLib is
recorded in this file.
