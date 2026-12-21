# Parity fixtures

Frames and expected results that prove the C# `CollimationBuddy.Core` analyser matches the Swift `RingAnalyzer`.

- `cases.json` lists each case (`id`, `mode`).
- `inputs/<id>.pgm` is the frame (binary PGM), rendered by the Swift `StarRenderer`.
- `expected/<id>.json` is the Swift `AnalysisResult` for that frame (sorted keys, pretty printed).

All of these files are generated. Regenerate them from the repo root with:

    swift run --package-path windows/Parity/Export ParityExport export windows/Parity

The export is deterministic: running it twice changes nothing.

A change to the Swift analyser needs the C# port and these fixtures changed in the same commit.
