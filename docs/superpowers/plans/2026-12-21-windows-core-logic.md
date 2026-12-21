# Windows Core Logic Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Port the rest of the platform-free `CollimationCore` Swift code (about 2,300 lines) to `windows/CollimationBuddy.Core`, held to the Swift results by parity fixtures, so the mount and app plans can build on it.

**Architecture:** Same as plan 1: C# ports of the Swift files, tested against fixtures the Swift code generates with the exporter in `windows/Parity/Export`. Types that cross the JSON boundary keep Swift's exact JSON shape, so files written by one app read in the other.

**Tech Stack:** .NET 8, C#, xUnit, System.Text.Json, `System.IO.Compression.ZLibStream` (PNG); Swift only in the parity exporter.

**Spec:** `docs/superpowers/specs/2026-12-20-windows-port-design.md`. Builds on plan 1 (`docs/superpowers/plans/2026-12-20-windows-core-foundation.md`, PR #3): branch `feature/windows-core-logic` starts from `feature/windows-core-foundation`.

## Global Constraints

- Everything in plan 1's Global Constraints still applies: net8.0, nullable, warnings as errors, no Windows API in Core, file headers (path, Purpose, copyright 2026 David Mercer, SPDX MIT), every member documented, parity tolerance (integers/flags/enums exact; doubles `|a-b| <= 1e-6 + 1e-9*|b|`), pinned-SHA GitHub-owned actions only, hooks on, never `--no-verify`, commit trailer `Co-Authored-By: Claude Sonnet 5.5 <noreply@anthropic.com>`.
- Do not change `Packages/CollimationKit` or the apps. Only `windows/`, `.github/`, `CLAUDE.md`, `README.md`, `docs/` change.
- **Port rule:** each C# type mirrors every public member of its Swift counterpart, PascalCased (`exposureDuration` → `ExposureDuration`, enum cases `.clockwise90` → `Clockwise90`). The Swift file is the source of truth; read it, and its tests in `Packages/CollimationKit/Tests/CollimationKitTests`, before porting. Port quirks as is and record them in the commit message.
- **Swift JSON shapes to reproduce** (verify each against real exporter output, never from memory): enums encode as their raw value (string or int); `Date` uses Swift's default (seconds since 2001-01-01 UTC as a number) unless the Swift file sets `.iso8601` (`FrameRecording` does); `UUID` as an uppercase string; a `Dictionary` whose key is not `String` or `Int` (for example `[ScrewID: Point2]`) encodes as a flat array `[k1, v1, k2, v2]`; an enum with associated values encodes as `{"caseName": {...}}` with labels or `_0`; `ClosedRange<Double>` encodes as `[lower, upper]`; `nil` optionals are omitted; missing optional keys decode to null.
- **Parity fixtures** for a task go in `windows/Parity/<area>/` (inputs and expected JSON), written by a new function in `windows/Parity/Export/Sources/ParityExport/main.swift` for that task and listed by an index file, with a C# test per area that fails when the index lists zero cases. The exporter stays deterministic (`git status` clean after a second run).
- **Image parity** (Task 8): C# renders must equal Swift's PGM bytes; on macOS exactly, and in CI on Windows with at most 0.1% of pixels differing by at most 1 level.
- Branch `feature/windows-core-logic`, one commit per task (plus fixes), merge to `main` with `--no-ff -m "Merge feature/windows-core-logic"` only when the user asks. The controller pushes the branch and dispatches CI by hand.

## Review Focus

- `Guidance` with no calibration, an unusable analysis, an empty or flat history, or a calibration whose responses are parallel (singular): a clear "not ready" result, never an exception or NaN.
- A corrupt, truncated, empty or newer-version profile store, history file or recording: loading returns a usable default or an error value, never an unhandled exception and never loses the good entries.
- The flat-array dictionary JSON (`[ScrewID: Point2]`) round-trips and reads Swift output, including an empty dictionary and an odd-length array (corrupt) which must fail cleanly.
- Dates: a session log entry written by Swift reads in C# with the same instant (within a millisecond), and the reverse.
- `RollingEstimator`, `FocusTracker` and `SeeingMonitor` fed zero samples, one sample, or NaN/infinite values: no exception, `null` estimate until enough data.

## File structure

New C# files in `windows/CollimationBuddy.Core/` (one per Swift file, same base name): `ObservingMode.cs`, `CameraModels.cs`, `FrameSource.cs`, `RollingEstimator.cs`, `FocusTracker.cs`, `ExposureAssistant.cs`, `Seeing.cs`, `Mount.cs`, `Guidance.cs`, `ImageOrientation.cs`, `GuidanceAnnouncer.cs`, `VoiceCommandGate.cs`, `SetupProfiles.cs`, `ProfilePersistence.cs` (uses `IKeyValueStore`), `HistoryStore.cs`, `SessionLog.cs`, `FrameRecording.cs` (with `Png.cs`), `RecordingReport.cs`, `StarRenderer.cs`, `SplitMix64.cs`, `SyntheticFrameSource.cs`, `Sky.cs`, `BrightStars.cs`, `StarGuide.cs`; a matching `*Tests.cs` per area in `windows/CollimationBuddy.Core.Tests/`; shared `Json` helpers in `SwiftJson.cs` (Task 1).

---

### Task 1: Camera types, frame source, estimators, exposure assistant

**Files:**
- Create: `ObservingMode.cs`, `CameraModels.cs`, `FrameSource.cs`, `RollingEstimator.cs`, `FocusTracker.cs`, `ExposureAssistant.cs`, `SwiftJson.cs`; tests `CameraModelsTests.cs`, `EstimatorTests.cs`, `ExposureAssistantTests.cs`
- Source: the same-named Swift files in `Packages/CollimationKit/Sources/CollimationCore` and their tests

**Interfaces:**
- Produces: `enum ObservingMode`, `CameraLens`, `Sensitivity` (all with Swift raw-value JSON via `SwiftJson`); `CameraSettings`, `CameraCapabilities` (with `Clamped(CameraSettings)`), `static class ZWOGain { double IsoEquivalent(int gain); int Gain(double isoEquivalent) }`; `record CapturedFrame(LumaImage Image, double Timestamp)`; `interface IFrameSource` (async start/apply/stop mirroring the Swift protocol using `IAsyncEnumerable<CapturedFrame>`) and `record FrameStreamStart`; `RollingEstimator` (+`Estimate`), `FocusTracker`, `FocusReading`, `ExposureAssistant.Suggest(...)`; `static class SwiftJson { JsonSerializerOptions Options }` (converters: raw-value enums, `[lower,upper]` closed ranges, Swift `Date`, uppercase UUID, flat-array dictionaries via `SwiftDictionaryConverter<TKey,TValue>`). `ClosedRange<double>` is a C# `record struct ClosedRange(double Lower, double Upper)` with `Contains`.

- [ ] **Step 1: Write failing tests.** Port every Swift test for these files. Add `SwiftJson_ReadsSwiftEncodedCameraSettings` using a literal captured from real Swift output (run a small throwaway Swift snippet or the exporter to get it), `ClosedRange_RoundTripsAsTwoElementArray`, `Dictionary_FlatArray_RoundTrips`, `Dictionary_OddLengthArray_Throws JsonException`, `Estimators_EmptyAndSingleSample_ReturnNull`, `Estimators_IgnoreNonFiniteSamples`.
- [ ] **Step 2: Run to verify failure:** `cd windows && dotnet test` → compile errors.
- [ ] **Step 3: Implement** the types per the port rule; `FocusTracker` and `RollingEstimator` keep Swift's window and summation order.
- [ ] **Step 4: Run:** `cd windows && dotnet test` → all pass.
- [ ] **Step 5: Commit:** `git add windows && git commit -m "Port the camera types and estimators"`.

---

### Task 2: Seeing and the mount data types

**Files:**
- Create: `Seeing.cs`, `Mount.cs`, tests `SeeingTests.cs`, `MountTypesTests.cs`; parity: exporter function `exportSeeing` and `windows/Parity/seeing/`
- Source: `Seeing.swift`, `Mount.swift` (MountAxis, MoveDirection, JogDirection, SlewRate, MountCalibration, MountPulse, RecenterPlanner, MountConnection, MountActivity, MountState, MountLogEntry)

**Interfaces:**
- Consumes: Task 1 `RollingEstimator`, `SwiftJson`; plan 1 `Point2`, `AnalysisMode`.
- Produces: `SeeingRating`, `SeeingReading`, `SeeingMonitor` (constants `GoodBelow` 0.5, `PoorAbove` 1.25, `Hysteresis` 0.15); `MountCalibration` (with `Transformed(VectorTransform)` added in Task 4), `RecenterPlanner`, `MountState` and the other Mount types, all with Swift JSON shape (enums with associated values as `{"case": ...}` through a small generic converter).

- [ ] **Step 1: Write failing tests:** port the Swift tests for both files; parity test `SeeingParityTests` feeding the recorded sample sequences in `Parity/seeing/*.json` to `SeeingMonitor` and comparing every reading (rating exact, doubles within tolerance); `MountState_ReadsSwiftJson` and round-trip for each enum-with-payload type using literals from the exporter.
- [ ] **Step 2: Run to verify failure.**
- [ ] **Step 3: Implement** both files; add the exporter function writing at least 4 seeing sequences (steady good, steady poor, oscillating around the hysteresis band, fewer than `MinimumSamples`) with the Swift readings.
- [ ] **Step 4: Run:** `swift run --package-path windows/Parity/Export ParityExport export windows/Parity` (twice, second leaves `git status` clean) then `cd windows && dotnet test` → pass.
- [ ] **Step 5: Commit:** `git add windows && git commit -m "Port seeing and the mount types"`.

---

### Task 3: Guidance (highest risk; Opus implementer and reviewer)

**Files:**
- Create: `Guidance.cs`, `GuidanceTests.cs`, `GuidanceParityTests.cs`; exporter function `exportGuidance`, `windows/Parity/guidance/`
- Source: `Guidance.swift` (CollimationThresholds, CollimationTolerance, ScrewID, ScrewCalibration, ScrewInstruction, CalibrationPhase and everything else public in the file) and `Tests/CollimationKitTests/GuidanceTests.swift`

**Interfaces:**
- Consumes: Task 1 `SwiftJson`; plan 1 `Point2`, `AnalysisResult`, `AnalysisMode`.
- Produces: `enum ScrewID` (comparable, `Label`, `Next`), `ScrewCalibration` (`Responses` as `IReadOnlyDictionary<ScrewID, Point2>`, flat-array JSON), `ScrewInstruction` (`FormatTurns`, `SpokenTurns`), `CalibrationPhase`, and the guidance engine type(s) the Swift file declares, with the same method names (the Swift file defines them; read it).

- [ ] **Step 1: Write failing tests:** port every case in `GuidanceTests.swift`; parity theory over `Parity/guidance/index.json` cases, each holding an input (`AnalysisResult` JSON from plan 1's fixtures, a calibration, tolerance, mode, history) and the Swift output (instructions, state, text); plus `Guidance_NoCalibration_IsNotReady`, `Guidance_UnusableAnalysis_IsNotReady`, `Guidance_ParallelResponses_DoNotProduceNaN` (calibration responses `(1,0)`, `(2,0)`, `(0.5,0)`), `Guidance_EmptyHistory_NoException`.
- [ ] **Step 2: Run to verify failure.**
- [ ] **Step 3: Implement** the port; the exporter function builds at least 12 cases from the plan 1 coarse and fine results (collimated, offset in each of 3 screw directions, each tolerance, mid-calibration phases, saturated, no star).
- [ ] **Step 4: Run exporter twice and `dotnet test` → pass.**
- [ ] **Step 5: Commit:** `git add windows && git commit -m "Port guidance"`.

---

### Task 4: Image orientation

**Files:**
- Create: `ImageOrientation.cs`, `ImageOrientationTests.cs`; parity: exporter function `exportOrientation`, `windows/Parity/orientation/`; modify `LumaImage.cs` only if rotate/flip helpers are not already there
- Source: `ImageOrientation.swift` and `Tests/.../ImageOrientationTests.swift`

**Interfaces:**
- Consumes: Task 2 `MountCalibration`, Task 3 `ScrewCalibration`, plan 1 `LumaImage`, `Point2`.
- Produces: `enum ImageRotation`, `record struct VectorTransform(int A, int B, int C, int D)` (`Identity`, `FlipHorizontal`, `FlipVertical`, `Apply`, `After`, `Inverse`), `ImageOrientation` (`Transform`, `Change(from)`), and the `LumaImage` extension methods `Rotated`, `Flipped`, `Oriented`, plus `ScrewCalibration.Transformed`, `.RotatedBy` and `MountCalibration.Transformed`.

- [ ] **Step 1: Write failing tests:** port the Swift tests; parity: every rotation × flip combination applied to a small asymmetric 5×3 image (pixels compared exactly) and to a test vector (doubles).
- [ ] **Step 2–4:** run to fail, implement, run exporter twice and tests to pass.
- [ ] **Step 5: Commit:** `git add windows && git commit -m "Port image orientation"`.

---

### Task 5: Guidance announcer and voice command gate

**Files:**
- Create: `GuidanceAnnouncer.cs`, `VoiceCommandGate.cs`, `AnnouncerTests.cs`, `VoiceCommandGateTests.cs`
- Source: `GuidanceAnnouncer.swift`, `VoiceCommandGate.swift` and their tests

**Interfaces:**
- Consumes: Task 3 types, Task 2 `SeeingReading`.
- Produces: `GuidanceAnnouncer` (with `Tuning`), `VoiceCommandGate` — pure state machines with an explicit `double now` argument as in Swift; no speech or audio.

- [ ] **Step 1–5:** port every Swift test (they run in virtual time, so no real sleeps), add `Announcer_NoInstructions_SaysNothing`, run to fail, implement, run to pass, commit `git commit -m "Port the guidance announcer"`.

---

### Task 6: Profiles, persistence, history store and session log

**Files:**
- Create: `SetupProfiles.cs`, `ProfilePersistence.cs`, `HistoryStore.cs`, `SessionLog.cs`, tests `ProfileTests.cs`, `HistoryStoreTests.cs`, `SessionLogTests.cs`; parity: exporter function `exportProfiles`, `windows/Parity/profiles/`
- Source: the same-named Swift files and tests

**Interfaces:**
- Consumes: Tasks 1–4 types, `SwiftJson`.
- Produces: `SetupProfile`, `ProfileSummary`, `ProfileError`, `ProfileStore`, `LoggedReading`, `SessionLogEntry`, `SessionLogger`; `interface IKeyValueStore { byte[]? Get(string key); void Set(string key, byte[] value); }` with `FileKeyValueStore(string directory)` (the Windows replacement for `UserDefaults`); `ProfilePersistence.Load(IKeyValueStore)` / `Save(ProfileStore, IKeyValueStore)` (the Swift `Legacy` migration is not ported: it migrates old Apple preferences); `HistoryStore(string directory)` mirroring the Swift file layout and file names so a directory is readable by both apps; `HistoryStore.Standard()` uses `%LOCALAPPDATA%\CollimationBuddy\History`.

- [ ] **Step 1: Write failing tests:** port the Swift tests; parity: JSON for a profile store with two profiles (calibrations, orientation, camera settings, mount calibration) and a session log entry written by Swift reads in C# and re-serialises to equal JSON (parse both and compare structurally); review-focus tests `Load_CorruptBytes_ReturnsDefaultStore`, `Load_Empty_ReturnsDefaultStore`, `Load_UnknownExtraKeys_Ignored`, `HistoryStore_OneCorruptFile_KeepsOtherEntries`, `HistoryStore_MissingDirectory_ReturnsEmpty`, `HistoryStore_Pictures_RoundTripBytes`.
- [ ] **Step 2–4:** run to fail, implement (writes are atomic: temp file then rename; HistoryStore is thread-safe with a lock), exporter twice, tests pass.
- [ ] **Step 5: Commit:** `git add windows && git commit -m "Port profiles, history and the session log"`.

---

### Task 7: Frame recording, PNG and the recording report

**Files:**
- Create: `Png.cs`, `FrameRecording.cs`, `RecordingReport.cs`, tests `PngTests.cs`, `FrameRecordingTests.cs`, `RecordingReportTests.cs`; parity: exporter function `exportRecording`, `windows/Parity/recording/` (a 3-frame recording folder written by Swift)
- Source: `FrameRecording.swift`, `RecordingReport.swift`, tests

**Interfaces:**
- Consumes: plan 1 `LumaImage`, `AnalysisResult`; Task 1 `CameraSettings`, `ObservingMode`; Task 2 `AnalysisMode`.
- Produces: `static class Png { byte[] EncodeGray8(LumaImage); LumaImage? DecodeGray8(byte[]) }` (8-bit grayscale only, using `ZLibStream`; decode also accepts what Swift's `encodePNG` writes — check which colour type that is and support it; returns null for anything else); `RecordedFrame`, `RecordingInfo` (ISO 8601 dates), `FrameRecording.Load(string folder)`, `FrameRecorder` (`MaxFrames` 600, `MaxFramesPerSecond` 3.0, same file names `recording.json`, `frames.jsonl`), `RecordingReport` (`Make`, `Text(bool perFrame)` — text output equal to Swift's for the same recording).

- [ ] **Step 1: Write failing tests:** port the Swift tests; `Png_RoundTrips_AllByteValues` (256×4 gradient), `Png_DecodesSwiftWrittenPng` (a PNG from the fixture folder), `Png_Garbage_ReturnsNull`, `Recording_LoadsSwiftFolder_AndReportMatchesSwiftText` (report text equals `expected/report.txt` exactly), `Recording_TruncatedFramesFile_LoadsGoodFrames`, `Recorder_StopsAtMaxFrames`.
- [ ] **Step 2–4:** run to fail, implement, exporter twice, tests pass.
- [ ] **Step 5: Commit:** `git add windows && git commit -m "Port frame recording"`.

---

### Task 8: Star renderer and synthetic frame source

**Files:**
- Create: `SplitMix64.cs`, `StarRenderer.cs`, `SyntheticFrameSource.cs`, tests `StarRendererTests.cs`, `SyntheticFrameSourceTests.cs`; modify `ParityTests.cs` only to add a render-parity theory
- Source: `StarRenderer.swift` (including `SplitMix64` and `nextGaussian`), `SyntheticFrameSource.swift`

**Interfaces:**
- Consumes: Task 1 `IFrameSource`, `CameraSettings`, `CameraCapabilities`; Task 3 `ScrewID`; plan 1 `LumaImage`.
- Produces: `StarRenderer.Defocused`, `StarRenderer.NearFocus` (settings records with Swift's defaults), `StarRenderer.Render(Defocused)` / `Render(NearFocus)` returning `LumaImage`; `SplitMix64` (`Next`, `NextGaussian`); `SyntheticFrameSource : IFrameSource` with `Scene`, `SetScene`, `MoveStar`, `MoveShadow`, `TurnScrew`.

- [ ] **Step 1: Write failing tests:** port the Swift tests; `Render_MatchesPlan1Fixtures` renders each of plan 1's 11 cases in C# with the same settings as the exporter and compares to `inputs/<id>.pgm` bytes under the Image parity constraint; `SplitMix64_FirstValues_MatchSwift` (first 5 `Next` and 5 `NextGaussian` for seed 1 from a fixture); `Synthetic_TurnScrew_MovesShadow`.
- [ ] **Step 2–4:** run to fail, implement (use `Math.Exp`, the same operation order; rounding with `MidpointRounding.AwayFromZero` where Swift uses `.rounded()`), exporter twice, tests pass.
- [ ] **Step 5: Commit:** `git add windows && git commit -m "Port the star renderer and synthetic source"`.

---

### Task 9: Sky, bright stars and star guide

**Files:**
- Create: `Sky.cs`, `BrightStars.cs`, `StarGuide.cs`, tests `SkyTests.cs`, `StarGuideTests.cs`; parity: exporter function `exportSky`, `windows/Parity/sky/`
- Source: `Sky.swift`, `BrightStars.swift`, `StarGuide.swift` and tests

**Interfaces:**
- Consumes: Task 1 `SwiftJson`, plan 1 `Point2`.
- Produces: `GeoLocation`, `Horizontal`, `static class SkyMath` (all public functions, `DateTimeOffset` for Swift's `Date`), `CatalogStar`, `BrightStars.All` and `Named`, `StarSuggestion`, `StarFinder`, `SyncPoint`, `PointingModel`, `StarGuideState`.

- [ ] **Step 1: Write failing tests:** port the Swift tests; parity: `SkyMath` outputs (julian date, sidereal time, precession, horizontal, refraction, sun position, separation) at 6 fixed dates and 3 locations incl. southern hemisphere and a polar night; `StarFinder.Suggestions` for 3 date/locations (names and order exact, positions in tolerance); `BrightStars.All` count and every name, RA, Dec equal to Swift's.
- [ ] **Step 2–4:** run to fail, implement, exporter twice, tests pass.
- [ ] **Step 5: Commit:** `git add windows && git commit -m "Port the sky maths and star guide"`.

---

### Task 10: Plan 1 leftovers, CI and docs

**Files:**
- Modify: `LumaImage.cs`, `LumaImageTests.cs`, `AnalysisResultTests.cs`, `RingAnalyzerEdgeCaseTests.cs`, `CircleFitTests.cs`, `CLAUDE.md`, `.github/workflows/ci.yml` (only if the fixtures job needs the new exporter paths), `windows/Parity/README.md`, `windows/Parity/Export/.../main.swift` (stale-file deletion)

**Interfaces:**
- Consumes: everything above. Produces: nothing new.

- [ ] **Step 1: Write failing tests:** `Downscaled_Factor1_ReturnsIndependentCopy`; `AnalysisResult_MissingOptionalKeys_AreNull`, `AnalysisResult_ExtraKeys_AreIgnored`, `AnalysisResult_FineSample_ReadsSectorProfile` (literal from a plan 1 fine fixture); `Analyze_FineMode_StarAtEdge_FlagsNearEdge` (a NearFocus frame with the star within 4 px of the border; take the settings from the Swift RingAnalyzer tests); `Robust_OneOrTwoPoints_ReturnsNull`; `Exporter_RemovesStaleFiles` (run twice with a case removed in a scratch copy — or, if not testable in xUnit, a documented manual check).
- [ ] **Step 2: Run to verify failure.** Then **Step 3: implement** (Downscaled returns `new LumaImage` copy for factor ≤ 1; exporter deletes files in `inputs/`, `expected/` and `Parity/<area>/` that are not in the current case list), tighten the Swift-exporter fixtures-job comment.
- [ ] **Step 4: Update `CLAUDE.md`:** extend the parity convention line to name every ported area, and list `windows/Parity/<area>` fixtures. Run the exporter twice, `cd windows && dotnet test -c Release`, `swift test` in `Packages/CollimationKit` is not needed (unchanged).
- [ ] **Step 5: Commit:** `git add -A && git commit -m "Finish the Windows core port and tidy the tests"`.
- [ ] **Step 6: Push the branch and dispatch CI** (controller): `git push -u origin feature/windows-core-logic`; `gh workflow run Windows --ref feature/windows-core-logic`, the same for `CI` and `Lint`; all three must pass. Open a PR against `feature/windows-core-foundation` (or `main` after plan 1 merges).

---

## Self-review

- **Spec coverage:** this plan finishes the Core part of the spec's order of work (Core and parity first). Not here, by design: the AUX mount protocol (plan 3), view models and WinUI (plan 4), UVC (plan 5), ZWO (plan 6). Voice recognition and speech output stay non-goals; only the gate and announcer logic is ported. UVC/ZWO frame conversions (`UVC.swift`, `ZWOFrames.swift`, `ZWOFrameSource.swift`, `SDKCameraConversions.swift`) are left to plans 5 and 6.
- **Types:** `SwiftJson` (Task 1) is used by Tasks 2–9; `ScrewCalibration`/`ScrewID` (Task 3) by Tasks 4–6, 8; `MountCalibration` (Task 2) by Tasks 4 and 6; `LumaImage` extensions (Task 4) by Task 8's tests only.
- **Review Focus:** guidance degenerate inputs (Task 3), corrupt stores (Task 6), flat-array dictionaries (Task 1), dates (Task 6 parity), estimators (Task 1).
- **Proportion:** ten tasks for about 2,300 Swift lines; signatures, tests and fixture contents only.
