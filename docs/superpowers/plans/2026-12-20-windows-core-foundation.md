# Windows Core Foundation Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A `windows/` .NET solution whose `CollimationBuddy.Core` library analyses a defocused-star frame (coarse and fine) and gives the same answers as the Swift `RingAnalyzer`, proven by parity fixtures, with Windows CI running its tests.

**Architecture:** A pure C# library (no Windows APIs) ports `LumaImage`, geometry, `CircleFit` and `RingAnalyzer` from `Packages/CollimationKit/Sources/CollimationCore`. A small Swift tool outside the existing package renders deterministic frames with the Swift `StarRenderer`, runs the Swift analyser and writes frames plus expected results as fixtures; xUnit tests load the same frames and assert the C# results match.

**Tech Stack:** .NET 8, C# (nullable, warnings as errors), xUnit, System.Text.Json; Swift (the exporter only); GitHub Actions on `windows-latest`.

**Spec:** `docs/superpowers/specs/2026-12-20-windows-port-design.md`

**This is plan 1 of 6.** The spec's whole port is too large for one plan. The later plans, each its own branch, are: (2) the rest of Core (guidance, focus, seeing, exposure, profiles, history, recording, synthetic sources); (3) Celestron AUX and the mount; (4) ViewModels and the WinUI app; (5) the UVC camera; (6) the ZWO camera. This plan ends with working, tested software: the analyser.

## Global Constraints

- Target `net8.0`; `<Nullable>enable</Nullable>`, `<ImplicitUsings>enable</ImplicitUsings>`, `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` (same `Directory.Build.props` as `/Users/dmercer/src/AstroForecast/windows`).
- Core has no UI and no Windows API; it must build and test on macOS and Linux too.
- Do not change the iOS/macOS apps or `Packages/CollimationKit`.
- Every new file (including `.cs`, `.csproj`, `.yml`, `.swift`) starts with its repo-relative path, a Purpose comment, `Copyright (c) 2026 David Mercer` and `SPDX-License-Identifier: MIT`; every type, method and constant is documented (purpose, arguments, return values with ranges, exceptions and when). Markdown files are exempt.
- Repo Actions are limited to GitHub-owned actions pinned to a commit SHA. Use `actions/checkout@3d3c42e5aac5ba805825da76410c181273ba90b1 # v7.0.1` and `actions/setup-dotnet@0f4a354dd5547a28c70b7853dbd95d5b67886e73 # v6.1.0`.
- Parity tolerance (the spec left it to the builder): integers, flags and enums match exactly; doubles match when `|a - b| <= 1e-6 + 1e-9 * |b|`.
- Commits: one feature per commit on branch `feature/windows-core-foundation`; short imperative subjects; end each commit message with `Co-Authored-By: Claude Sonnet 5.5 <noreply@anthropic.com>`; merge to `main` with `--no-ff -m "Merge feature/windows-core-foundation"`.
- C# names are the Swift names in PascalCase (`rayCount` → `RayCount`); the Swift file is the source of truth for every algorithm, so read it before porting. If porting exposes a Swift bug, record it in the commit message but port the behaviour as is.

## Review Focus

- A frame with no star (flat noise, or all black): `NoStar` quality, `IsUsable == false`, no exception, in both modes.
- A very small image (1×1, 3×3): analysis returns a result flagged `NoStar` and does not throw or index out of range (`Sample` uses `width - 2`).
- A fully saturated frame: `Saturated` flag set, no exception or division by zero.
- A star touching the frame edge: `NearEdge` flag set and the measurement still returned.
- `CircleFit` with fewer than 3 points, or all points collinear: returns null, never NaN or an exception.

## File structure

- `windows/Directory.Build.props`, `windows/CollimationBuddy.sln`
- `windows/CollimationBuddy.Core/` — `CollimationBuddy.Core.csproj`, `Geometry.cs` (Point2, Circle, `Angles`, `Stats`), `LumaImage.cs`, `CircleFit.cs`, `AnalysisResult.cs`, `RingAnalyzer.cs`
- `windows/CollimationBuddy.Core.Tests/` — `CollimationBuddy.Core.Tests.csproj`, `LumaImageTests.cs`, `CircleFitTests.cs`, `RingAnalyzerEdgeCaseTests.cs`, `ParityTests.cs`, `Pgm.cs`
- `windows/Parity/` — `README.md`, `cases.json`, `inputs/*.pgm`, `expected/*.json` (all generated), `Export/Package.swift`, `Export/Sources/ParityExport/main.swift`

---

### Task 1: Solution, `LumaImage` and geometry

**Files:**
- Create: `windows/Directory.Build.props`, `windows/CollimationBuddy.sln`, `windows/CollimationBuddy.Core/CollimationBuddy.Core.csproj`, `windows/CollimationBuddy.Core/Geometry.cs`, `windows/CollimationBuddy.Core/LumaImage.cs`, `windows/CollimationBuddy.Core.Tests/CollimationBuddy.Core.Tests.csproj`, `windows/CollimationBuddy.Core.Tests/LumaImageTests.cs`
- Source to port: `Packages/CollimationKit/Sources/CollimationCore/LumaImage.swift`, `Geometry.swift`

**Interfaces:**
- Produces (namespace `CollimationBuddy.Core`):
  - `readonly record struct Point2(double X, double Y)` with `Length`, `Angle` (`Math.Atan2(Y, X)`), `Zero`, operators `+ - * /` (point±point, point×double, point÷double), `DistanceTo(Point2 p)`.
  - `record struct Circle(Point2 Center, double Radius)`.
  - `static class Angles { double Difference(double a, double b) }` (Swift `angleDifference`, result in (-π, π]).
  - `static class Stats { double Median(IReadOnlyList<double>); double Mad(IReadOnlyList<double>, double around) }` (internal visibility is enough; Swift `median`, `mad`).
  - `sealed class LumaImage`: `int Width`, `int Height`, `byte[] Pixels`; constructors `LumaImage(int width, int height, byte[] pixels)` and `LumaImage(int width, int height, byte fill = 0)`; `static LumaImage FromPadded(int width, int height, int bytesPerRow, ReadOnlySpan<byte> data)`; `byte this[int x, int y]` (get/set); `double? Sample(double x, double y)`; `int[] Histogram()`; `LumaImage Downscaled(int factor)`. Constructors throw `ArgumentException` when width or height is not positive or `pixels.Length != width * height`; `FromPadded` throws `ArgumentException` when `bytesPerRow < width` or `data` is too short.

- [ ] **Step 1: Scaffold.** Create the solution with `dotnet new sln -n CollimationBuddy` in `windows/`, the two projects (Core classlib, Tests xunit with a reference to Core), and `Directory.Build.props` copied from AstroForecast's. Check: `cd windows && dotnet build` succeeds with no sources.
- [ ] **Step 2: Write the failing tests** in `LumaImageTests.cs`: `Constructor_RejectsWrongPixelCount` (`ArgumentException` for 3×2 with 5 pixels), `Sample_ReturnsNullOutside` (`Sample(-0.1, 0)` and `Sample(3.1, 0)` on a 4×4 image are null), `Sample_InterpolatesBilinearly` (2×2 image `[0,100,100,200]`: `Sample(0.5, 0.5) == 100`, `Sample(1, 0) == 100`), `Downscaled_AveragesBoxes` (4×2 image downscaled by 2 gives `[avg of each 2×2]` with integer division as Swift), `FromPadded_DropsRowPadding` (width 2, stride 4), `Histogram_CountsEveryPixel` (sum equals pixel count), `Angle_Difference_WrapsToHalfOpenRange` (`Difference(3.0, -3.0)` ≈ `6.0 - 2π`; `Difference(π, -π) == π`; `Difference(0.1, 0.2) ≈ -0.1`), `Point2_AngleIsClockwiseOnScreen` (`new Point2(0, 1).Angle == π/2`).
- [ ] **Step 3: Run to verify failure:** `cd windows && dotnet test` → compile errors for missing types.
- [ ] **Step 4: Implement** `Geometry.cs` and `LumaImage.cs` with the signatures above, porting the Swift bodies (the `Sample` edge handling for images of width or height 1 must match Swift's `min(Int(x), width - 2 < 0 ? 0 : width - 2)`).
- [ ] **Step 5: Run:** `cd windows && dotnet test` → all pass.
- [ ] **Step 6: Commit:** `git add windows && git commit -m "Add the Windows solution with LumaImage and geometry"`.

---

### Task 2: `CircleFit`

**Files:**
- Create: `windows/CollimationBuddy.Core/CircleFit.cs`, `windows/CollimationBuddy.Core.Tests/CircleFitTests.cs`
- Source to port: `Sources/CollimationCore/CircleFit.swift`; mirror the cases in `Tests/CollimationKitTests/CircleFitTests.swift`

**Interfaces:**
- Consumes: `Point2`, `Circle`, `Stats` (Task 1).
- Produces: `record struct CircleFitResult(Circle Circle, double RmsResidual, int InlierCount)` — read the Swift struct for the exact field list and mirror it; `static class CircleFit` with `Circle? Kasa(IReadOnlyList<Point2> points)`, `Circle Refine(Circle initial, IReadOnlyList<Point2> points, int iterations = 5)`, `CircleFitResult? Robust(IReadOnlyList<Point2> points, double rejectSigma = 3.0, int passes = 2)`, and `internal static double[]? Solve3(double[][] a, double[] b)`.

- [ ] **Step 1: Write the failing tests** in `CircleFitTests.cs`: port every case in the Swift `CircleFitTests.swift` (same points, same expected values), plus `Kasa_ReturnsNullForTwoPoints`, `Kasa_ReturnsNullForCollinearPoints` (points `(0,0) (1,1) (2,2) (3,3)`), `Robust_ReturnsNullForEmptyInput`, and `Robust_RejectsOutliers` (20 points on a circle of radius 50 centred `(100, 80)` plus 2 points 40 px off: centre within 0.5 px, `InlierCount == 20`).
- [ ] **Step 2: Run to verify failure:** `cd windows && dotnet test --filter CircleFitTests` → compile errors.
- [ ] **Step 3: Implement** `CircleFit` as a straight port; `Kasa` returns null when the 3×3 system is singular (`Solve3` returns null) or there are fewer than 3 points, and never returns a circle with NaN fields.
- [ ] **Step 4: Run:** `cd windows && dotnet test` → all pass.
- [ ] **Step 5: Commit:** `git add windows && git commit -m "Port CircleFit to C#"`.

---

### Task 3: Analysis result types

**Files:**
- Create: `windows/CollimationBuddy.Core/AnalysisResult.cs`, `windows/CollimationBuddy.Core.Tests/AnalysisResultTests.cs`
- Source to port: `Sources/CollimationCore/AnalysisResult.swift`

**Interfaces:**
- Consumes: `Point2`, `Circle`.
- Produces: `enum AnalysisMode { Coarse, Fine }`; `[Flags] enum AnalysisQuality { None = 0, NoStar = 1, Saturated = 2, NearEdge = 4, RatioImplausible = 8, PoorFit = 16, NoShadow = 32 }` with `static class AnalysisQualityExtensions { const AnalysisQuality Blocking = NoStar | RatioImplausible | PoorFit | NoShadow }`; `sealed record CoarseMeasurement(Circle Outer, Circle Inner, Point2 Offset, double NormalizedError, double ThinnestAngle, double OuterRms, double InnerRms)`; `sealed record FineMeasurement(Point2 CoreCenter, double CoreRadius, double AnnulusInner, double AnnulusOuter, double Asymmetry, double AsymmetryAngle, IReadOnlyList<double> SectorProfile)`; `sealed record AnalysisResult` with the Swift fields (`Mode`, `Quality`, `ImageWidth`, `ImageHeight`, `Background`, `Peak`, `StarCenter` (`Point2?`), `StarRadius` (`double?`), `SaturatedFraction`, `Coarse`, `Fine`, `HalfFluxRadius` (`double?`)) and members `bool IsUsable`, `Point2? StarOffsetFromFrameCenter`.
- JSON contract (the parity fixtures use it): `System.Text.Json` reads the Swift encoder's output into `AnalysisResult` via `AnalysisResultJson.Options` (`static class AnalysisResultJson`, `JsonSerializerOptions Options`): property names are camelCase of the Swift names (`outerRMS` is the Swift name for `OuterRms`/`InnerRms` → `outerRMS`, `innerRMS`; map them with `[JsonPropertyName]`), `quality` is the integer raw value, `mode` is the lowercase string, missing optional keys are null.

- [ ] **Step 1: Write the failing tests** in `AnalysisResultTests.cs`: `IsUsable_FalseWhenBlockingFlagSet`, `IsUsable_FalseWhenCoarseMissing`, `IsUsable_TrueForCleanCoarse`, `IsUsable_UsesFineInFineMode`, `StarOffsetFromFrameCenter_IsRelativeToImageCentre` (640×480 image, star `(319.5, 239.5)` → offset `(0, 0)`), and `Json_ParsesSwiftEncoding` using this literal: `{"mode":"coarse","quality":2,"imageWidth":320,"imageHeight":240,"background":12.5,"peak":200,"saturatedFraction":0.01,"coarse":{"outer":{"center":{"x":160,"y":120},"radius":60},"inner":{"center":{"x":161,"y":120},"radius":22},"offset":{"x":1,"y":0},"normalizedError":0.0166,"thinnestAngle":0,"outerRMS":0.4,"innerRMS":0.5}}` → `Mode == Coarse`, `Quality == Saturated`, `Coarse!.Offset.X == 1`, `Coarse.OuterRms == 0.4`, `StarCenter == null`.
- [ ] **Step 2: Run to verify failure:** `cd windows && dotnet test --filter AnalysisResultTests`.
- [ ] **Step 3: Implement** the types and `AnalysisResultJson.Options` (enum for `mode` through a lowercase `JsonStringEnumConverter` policy; a small converter reads `quality` as an integer into the flags enum).
- [ ] **Step 4: Run:** `cd windows && dotnet test` → all pass.
- [ ] **Step 5: Commit:** `git add windows && git commit -m "Add the analysis result types"`.

---

### Task 4: Swift parity exporter and fixtures

**Files:**
- Create: `windows/Parity/Export/Package.swift`, `windows/Parity/Export/Sources/ParityExport/main.swift`, `windows/Parity/README.md`, generated: `windows/Parity/cases.json`, `windows/Parity/inputs/<id>.pgm`, `windows/Parity/expected/<id>.json`

**Interfaces:**
- Consumes: Swift `StarRenderer.render(_:)`, `RingAnalyzer.analyze(_:mode:)`, `AnalysisResult` (Codable) from `CollimationCore` via the local path dependency `../../../Packages/CollimationKit` (do not modify that package).
- Produces: command `swift run --package-path windows/Parity/Export ParityExport export windows/Parity` that rewrites all generated files deterministically (running it twice changes nothing). `cases.json` is `[{"id": "<case id>", "mode": "coarse"|"fine"}]`. `inputs/<id>.pgm` is binary PGM (`P5\n<w> <h>\n255\n` then `w*h` bytes). `expected/<id>.json` is the `JSONEncoder` output of `AnalysisResult` with `.sortedKeys` and `.prettyPrinted`.

- [ ] **Step 1: Write the exporter.** `Package.swift` (swift-tools-version 6.0, platforms `.macOS(.v15)`, executable target `ParityExport` depending on product `CollimationCore` of the path package). `main.swift` builds these cases (all frames at most 320×240; set `width`, `height`, `center`, `outerRadius`, `innerRadius` accordingly, e.g. 320×240, centre `(159.5, 119.5)`, radii 60 and 22; seed 1 unless stated) and writes the files:
  - `coarse-collimated` (shadowOffset zero), `coarse-offset-right` (shadowOffset `(5, 0)`), `coarse-offset-diagonal` (shadowOffset `(-4, 4)`, `thinSideBrightening` 0.3), `coarse-noisy` (noise 12, seed 7), `coarse-downscaled` (the 640×480 default render downscaled by 2), `coarse-saturated` (background 12, brightness 255, noise 20), `coarse-no-star` (outerRadius 0 is not allowed; use brightness 0), `coarse-near-edge` (centre `(40, 119.5)`);
  - `fine-symmetric` (NearFocus 320×240-or-smaller default), `fine-asymmetric` (`asymmetry` 0.4, `asymmetryAngle` 1.0), `fine-no-star` (`coreBrightness` 0, `ringBrightness` 0).
- [ ] **Step 2: Run it:** `swift run --package-path windows/Parity/Export ParityExport export windows/Parity`. Expected: 11 `.pgm` and 11 `.json` files plus `cases.json`. Check `git status` shows only new files, and re-running leaves `git status` unchanged.
- [ ] **Step 3: Read the output and sanity check** that `coarse-collimated.json` has `quality` 0 and `normalizedError` below 0.02, `coarse-offset-right.json` has `thinnestAngle` near 0, and the three no-star/saturated/near-edge cases carry their flag (`quality` has bit 1, 2, 4 respectively). If a case does not produce the flag its name promises, adjust the render settings until it does.
- [ ] **Step 4: Write `windows/Parity/README.md`** (what the fixtures are, the regenerate command above, and that a change to the Swift analyser needs the C# port and fixtures changed in the same commit).
- [ ] **Step 5: Commit:** `git add windows/Parity && git commit -m "Add Swift parity exporter and fixtures"`.

---

### Task 5: Port `RingAnalyzer`, held to the parity fixtures

**Files:**
- Create: `windows/CollimationBuddy.Core/RingAnalyzer.cs`, `windows/CollimationBuddy.Core.Tests/Pgm.cs`, `windows/CollimationBuddy.Core.Tests/ParityTests.cs`, `windows/CollimationBuddy.Core.Tests/RingAnalyzerEdgeCaseTests.cs`
- Modify: `windows/CollimationBuddy.Core.Tests/CollimationBuddy.Core.Tests.csproj` (copy `../Parity/**` to the output directory, or locate it by walking up to the `windows` folder; pick one and say which in a comment)
- Source to port: `Sources/CollimationCore/RingAnalyzer.swift` (all 479 lines; every `static func`, including the private helpers)

**Interfaces:**
- Consumes: `LumaImage`, `Point2`, `Circle`, `CircleFit`, `Stats`, `Angles`, `AnalysisResult` and friends, `AnalysisResultJson.Options`.
- Produces: `static class RingAnalyzer` with `AnalysisResult Analyze(LumaImage image, AnalysisMode mode = AnalysisMode.Coarse, RingAnalyzerConfiguration? configuration = null)`; `sealed record RingAnalyzerConfiguration` with the Swift defaults (`MinContrast` 25, `MinArea` 80, `RayCount` 180, `RayStep` 0.5, `SaturationLevel` 250 (byte), `MaxSaturatedFraction` 0.02, `RadiusRatioMin` 0.2 and `RadiusRatioMax` 0.6, `MaxRmsFraction` 0.04, `EdgeMarginRadii` 1.1, `FineAnnulusMin` 2.4 and `FineAnnulusMax` 8.0, `FineSectors` 36). Test helper `static class Pgm { LumaImage Load(string path) }` (throws `InvalidDataException` for anything but binary P5 with maxval 255).

- [ ] **Step 1: Write the failing parity test** in `ParityTests.cs`: a `[Theory]` over the ids in `Parity/cases.json` that loads `inputs/<id>.pgm`, runs `RingAnalyzer.Analyze(image, mode)`, deserialises `expected/<id>.json` with `AnalysisResultJson.Options`, and asserts equality field by field with the tolerance in Global Constraints (exact for `Mode`, `Quality`, `ImageWidth`, `ImageHeight`, counts, and null-versus-present for every optional; `SectorProfile` element-wise). The failure message names the case id and the field.
- [ ] **Step 2: Write the failing edge-case tests** in `RingAnalyzerEdgeCaseTests.cs`: `FlatFrame_IsNoStar_BothModes` (64×64 all 12 → `NoStar` set, `IsUsable` false), `AllBlackFrame_IsNoStar`, `TinyImages_DoNotThrow` (1×1, 3×3, 5×2; both modes; `NoStar` set), `FullySaturatedFrame_FlagsSaturated` (64×64 all 255; `Saturated` set, no exception), `StarAtEdge_FlagsNearEdge` (use the `coarse-near-edge` fixture and assert bit `NearEdge` and `Coarse != null`).
- [ ] **Step 3: Run to verify failure:** `cd windows && dotnet test --filter "ParityTests|RingAnalyzerEdgeCaseTests"` → compile errors.
- [ ] **Step 4: Implement** `RingAnalyzer` and `RingAnalyzerConfiguration` by porting `RingAnalyzer.swift` function for function (`Levels`, `Percentile`, `Threshold`, `LargestComponent`, `FilledRegion`, `Profile`, `AnalyzeCoarse`, `EdgePoints`, `OuterCrossing`, `InnerCrossing`, `HalfFluxRadius`, `AnalyzeFine`). Use an explicit stack for the connected-component search (no recursion). Keep Swift's iteration order and arithmetic order so doubles agree; if a fixture differs beyond tolerance, compare intermediate values (the Swift helpers are `static`, call them from the exporter temporarily) rather than loosening the tolerance.
- [ ] **Step 5: Run:** `cd windows && dotnet test` → all pass, including all 11 parity cases.
- [ ] **Step 6: Commit:** `git add windows && git commit -m "Port RingAnalyzer to C# with parity tests"`.

---

### Task 6: Windows CI, fixture freshness and docs

**Files:**
- Modify: `.github/workflows/windows.yml` (replace the Swift-on-Windows job), `.github/workflows/ci.yml` (add a fixtures-current job), `CLAUDE.md`, `README.md`
- Create: nothing

**Interfaces:**
- Consumes: the solution and exporter from Tasks 1–5.
- Produces: workflow `Windows` with job `core-tests` (blocking, `windows-latest`): checkout, `actions/setup-dotnet` (`dotnet-version: "8.0.x"`), `dotnet test windows/CollimationBuddy.sln -c Release`; CI job `Parity fixtures are current` (`macos-latest`): checkout, select Xcode (`.github/scripts/select-xcode.sh`), run the export command from Task 4, then `git diff --exit-code -- windows/Parity` and `test -z "$(git status --porcelain windows/Parity)"`.

- [ ] **Step 1: Rewrite `windows.yml`** to trigger on push to `main`, `pull_request`, `workflow_dispatch`, with `permissions: contents: read`, a `concurrency` group, and the single blocking `core-tests` job; remove the winget Swift install and `continue-on-error`. Update the header Purpose comment.
- [ ] **Step 2: Add the fixtures job to `ci.yml`**, and extend its header comment.
- [ ] **Step 3: Validate:** `ruby -ryaml -e 'YAML.load_file(ARGV[0])' .github/workflows/windows.yml` and the same for `ci.yml` print nothing and exit 0; `cd windows && dotnet test -c Release` passes locally.
- [ ] **Step 4: Update docs.** `CLAUDE.md`: replace the `windows` workflow line with one describing the .NET solution in `windows/` and its blocking tests, and add a convention line: a change to the Swift analyser needs the C# port and `windows/Parity` regenerated in the same commit. `README.md`: add a short "Windows (in progress)" note under Functionality saying the analysis core is ported and tested and there is no app yet.
- [ ] **Step 5: Commit, push the branch, check CI:** `git add -A && git commit -m "Run the Windows core tests in CI"`; `git push -u origin feature/windows-core-foundation`; `gh run list --branch feature/windows-core-foundation` — the `Windows` and `CI` runs for the branch must succeed. (The `pre-push` hook only runs for `main`.)
- [ ] **Step 6: Merge:** `git checkout main && git merge --no-ff -m "Merge feature/windows-core-foundation" feature/windows-core-foundation`; push `main` only when the user says so.

---

## Self-review

- **Spec coverage:** this plan implements the spec's first step (Core analysis with parity) and the Windows CI change. Not covered here, by design, and assigned to later plans: guidance, focus, seeing, exposure, profiles, history, recording and synthetic sources (plan 2); Celestron AUX and mount (3); ViewModels and WinUI (4); UVC (5); ZWO (6). Non-goals (remote, other cameras, voice) have no tasks.
- **Types:** `Point2`, `Circle`, `Stats`, `Angles`, `LumaImage` (Task 1) are used with the same names in Tasks 2, 3 and 5; `AnalysisResultJson.Options` (Task 3) is used in Task 5; the exporter's JSON (Task 4) is read by Task 3's contract.
- **Proportion:** six tasks for a four-file port plus tooling; code appears only as signatures, test names and one JSON literal.
