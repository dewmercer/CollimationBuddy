# Parity fixtures

Frames and expected results that prove the C# `CollimationBuddy.Core` analyser matches the Swift `RingAnalyzer`.

- `cases.json` lists each case (`id`, `mode`).
- `inputs/<id>.pgm` is the frame (binary PGM), rendered by the Swift `StarRenderer`.
- `expected/<id>.json` is the Swift `AnalysisResult` for that frame (sorted keys, pretty printed).
- `seeing/` holds the `SeeingMonitor` sequences (`index.json` lists them).
- `guidance/` holds the guidance cases (`index.json` lists them): frame pipelines through the estimator, detector and solver, calibration wizard runs, detector sequences, solver grids and turn texts. Each file has a `kind`, its inputs and the Swift outputs.
- `orientation/` holds the image orientation cases (`index.json` lists them): the 16 rotation and flip combinations applied to a 5x3 image and a vector, the rotation helpers, every orientation change and transformed calibrations.
- `profiles/` holds the profile and history cases (`index.json` lists them): a profile store with two profiles, session log entries, and `history.json`, which describes the history directory `profiles/history/` that the Swift `HistoryStore` wrote (with `history.json` key-sorted for stable output). Flat-array `responses` are written in key order so the fixtures do not change between runs.
- `recording/` holds the frame recording cases (`index.json` lists them; each case folder has a `case.json` with its `kind`): `three-frames` and `collimated-run` each hold a recording folder written with the Swift encoders (`folder/`, PNGs from ImageIO) and the Swift report (`expected/report.txt`, `report-frames.txt`, `report.json`, and the pixels Swift decoded as PGM); `gradient-png` holds two ImageIO PNGs whose pixels are given by formulas in its `case.json`. Frame times are fixed (the Swift recorder stamps the wall clock).
- `starrender/` holds the star renderer cases (`index.json` lists them; each `<id>.json` has a `kind`): `splitmix` cases give the first `next()` values (as decimal strings), uniform doubles and Gaussians of `SplitMix64` for a seed; `defocused` and `nearFocus` cases give every renderer setting and the frame Swift rendered (`<id>.pgm`); `synthetic` cases give a `SyntheticFrameSource` scene, the requested and applied camera settings, and each frame in order (`<id>-<n>.pgm`, timestamp, and the screw turns or moves done after it). The exporter reads each synthetic frame from the real frame stream (a new stream per frame, so the actions land before the next frame) and fails if a frame is skipped. The C# frames must equal these bytes on macOS; elsewhere at most 0.1% of pixels may differ, by one level (libm rounding).
- `sky/` holds the sky and star guide cases (`index.json` lists them; each file has a `kind`): `time` (Julian date, sidereal time, Sun and precession for 11 dates from 1900 to 2500), `positions` (Sun, probes and four catalogue stars for 9 places, including the poles, the equator, the southern hemisphere and the date line, on 6 dates), `misc` (angle wrapping, refraction, separation, compass points, location text, `sunIsUp`), `catalog` (every `BrightStars.all` row), `finder` (`StarFinder.suggestions` for 15 situations, including empty results, and `position(of:)`), `pointing-*` (`PointingModel` after each sync, with its Codable JSON) and `state` (encoded `StarGuideState`). Dates are seconds since 2001-01-01 UTC.

All of these files are generated. Regenerate them from the repo root with:

    swift run --package-path windows/Parity/Export ParityExport export windows/Parity

The export is deterministic: running it twice changes nothing. Use the default debug build: a release build (`-c release`) changes the last digit of a few doubles.

The exporter deletes files that it no longer produces: after a run, `inputs/`, `expected/` and every area directory hold only the current cases. It never touches files directly in `windows/Parity` (this README, `.gitattributes`, `cases.json`) or the `Export` package. This is checked by hand, because the exporter is Swift and not covered by the xUnit tests: add a stray file to `inputs/`, `expected/` and each area (for example `echo x > windows/Parity/seeing/stale.json`), run the exporter, and confirm that the stray files are gone and `git status --porcelain windows/Parity` shows nothing.

PNG fixtures (`recording/`) are written by Apple's ImageIO, whose bytes can differ between macOS images. The exporter therefore decodes the PNG already on disk and keeps it when it has the same size and pixels as the one just rendered; the CI job that regenerates the fixtures only fails when pixels change, never because of encoder bytes.

A change to any Swift file that has a C# port (see the list in `CLAUDE.md`) needs the C# port and these fixtures changed in the same commit.
