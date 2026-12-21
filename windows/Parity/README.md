# Parity fixtures

Frames and expected results that prove the C# `CollimationBuddy.Core` analyser matches the Swift `RingAnalyzer`.

- `cases.json` lists each case (`id`, `mode`).
- `inputs/<id>.pgm` is the frame (binary PGM), rendered by the Swift `StarRenderer`.
- `expected/<id>.json` is the Swift `AnalysisResult` for that frame (sorted keys, pretty printed).
- `seeing/` holds the `SeeingMonitor` sequences (`index.json` lists them).
- `guidance/` holds the guidance cases (`index.json` lists them): frame pipelines through the estimator, detector and solver, calibration wizard runs, detector sequences, solver grids and turn texts. Each file has a `kind`, its inputs and the Swift outputs.
- `orientation/` holds the image orientation cases (`index.json` lists them): the 16 rotation and flip combinations applied to a 5x3 image and a vector, the rotation helpers, every orientation change and transformed calibrations.

All of these files are generated. Regenerate them from the repo root with:

    swift run --package-path windows/Parity/Export ParityExport export windows/Parity

The export is deterministic: running it twice changes nothing. Use the default debug build: a release build (`-c release`) changes the last digit of a few doubles.

A change to the Swift analyser needs the C# port and these fixtures changed in the same commit.
