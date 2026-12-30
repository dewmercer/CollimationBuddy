# CLAUDE.md

Collimation Buddy: an iOS/macOS app that guides SCT collimation from an iPhone at the eyepiece, with an iPad, Mac or second iPhone as a remote. See README.md for features, layout and tools.

## Build and test

- Package tests (fast, run these first): `cd Packages/CollimationKit && swift test`
- Apps: schemes `CollimationBuddy` (iOS) and `CollimationBuddyMac`. Build with `xcodebuild -project CollimationBuddy.xcodeproj -scheme <scheme> -destination 'generic/platform=iOS Simulator'` (or `'platform=macOS'`).
- UI tests: `xcodebuild test -scheme CollimationBuddy -destination 'platform=iOS Simulator,name=iPhone 17'`. They use a simulated star and mount (launch args `-uiTestReset -appRole scopeCamera -useSimulatedStar YES`). RemoteFlow and SidebarLayout skip themselves on iPhone; run the iPad Pro 11" simulator for those.
- `project.yml` is the source of truth: run `xcodegen generate` after changing it, never edit the `.xcodeproj` by hand. New files inside `Packages/CollimationKit` need no regeneration.
- Git hooks: `git config core.hooksPath .githooks` (`pre-commit` blocks secrets, big files, whitespace errors and SwiftLint errors; `commit-msg` enforces a short subject; `pre-push` runs the package tests before pushing `main`; `post-merge` and `post-checkout` remind you to run `xcodegen generate`). CI (`.github/workflows`) also fails when the committed `.xcodeproj` differs from what `xcodegen generate` produces.
- Workflows: `ci` (two macOS jobs, because macOS runners are scarce: package tests with the parity fixtures, and project sync with the iOS and macOS builds), `codeql`, `dependency-review`, `lint` (ShellCheck and SwiftLint; rules in `.swiftlint.yml`, errors fail, warnings don't; `brew install swiftlint` to run locally), `ui-tests` (weekly, on demand, or a PR labelled `ui-tests`), `windows` (blocking: builds and tests the .NET solution in `windows/` with `dotnet test`, and publishes the app as an artifact in a separate `app` job; the `ci` workflow also checks that the fixtures in `windows/Parity` are current).
- SourceKit often shows stale "no such module" or "no member" errors; trust the compiler output.

## Conventions

- Logic goes in `CollimationCore` / `CelestronAUX` with Swift Testing tests; views in `CollimationUI` are shared by iOS and macOS. Both `LocalSession` (iPhone) and `RemoteSession` implement `ControlSurface`, so a new piece of state is added to `ControlSurface`, `SessionState` (in `RemoteLink/Messages.swift`) and both sessions.
- New `SessionState` fields are optional or have defaults. Raise `RemoteLink.protocolVersion` when old and new builds can't talk to each other.
- Swift 6 traps at run time when a closure written in a `@MainActor` context is called on another queue. Create system callbacks (permission requests, Speech/AVAudio handlers, taps) in `nonisolated` functions and hop back with `Task { @MainActor in … }`.
- Mount tests run in virtual time (`VirtualMountClock`); don't add real sleeps.
- A change to a Swift `CollimationCore` or `CelestronAUX` file that has a C# port in `windows/CollimationBuddy.Core` needs the port and the regenerated fixtures in the same commit. Fixtures live in `windows/Parity/<area>`: analysis (`RingAnalyzer`, `AnalysisResult`, `CircleFit`, `LumaImage`, `Geometry`; `inputs`, `expected`, `cases.json`), `seeing`, `guidance` (`Guidance`, `RollingEstimator`), `orientation`, `profiles` (`SetupProfiles`, `ProfilePersistence`, `HistoryStore`, `SessionLog`), `recording` (`FrameRecording`, `RecordingReport`), `starrender` (`StarRenderer` with `SplitMix64`, `SyntheticFrameSource`), `sky` (`Sky`, `BrightStars`, `StarGuide`), `mount` (`AUXPacket`, `AUXMount` (`positionBytes`), `MountCoordinator` in `mount/search` and `mount/calibration`) and `sim` (`SimulatedMount`); the `seeing` and `orientation` areas hold `Seeing` and `ImageOrientation`. Ported files without fixtures (`CalibrationMonitor`, `ScrewPlacement`, `ObservingMode`, `CameraModels`, `FrameSource`, `FocusTracker`, `ExposureAssistant`, `Mount`, `GuidanceAnnouncer`, `VoiceCommandGate`, and the `CelestronAUX` files `MountClock`, `CelestronAUX`, the rest of `AUXMount` and the connection half of `MountCoordinator`) have C# tests; change them together too. The `mount/search` fixtures and the `mount` positions come from hand-kept copies of Swift's internal `MountCoordinator.searchPlaces` and `AUXMount.positionBytes` in the exporter (`AuxAutomationExport.swift`, `AuxExport.swift`): when Swift's change, update those copies by hand. Regenerate with `swift run --package-path windows/Parity/Export ParityExport export windows/Parity` (debug build; run twice, no diff); the exporter also deletes fixtures it no longer produces.
- `windows/CollimationBuddy.ViewModels` ports `LocalSession` (with `LocalSession+Stars`) as `ScopeSession`, the texts and button states of the `CollimationUI` panels as `Panels/*ViewModel`, the geometry of `ScrewMarksView.swift` as `Drawing/ScrewScene`, `HelpView.swift` as `HelpContent`, and `AboutContent.swift` as `AboutContent` (with the Windows app's own libraries). A change to one of those needs the C# port in the same commit, except for remotes, Bluetooth and voice, which Windows doesn't have.
- `windows/CollimationBuddy.Cameras` ports `ZWOFrameSource`, `ZWOFrames`, `UVCConversions` (in `UVC.swift`; the rest of that file is only for the Mac) and the Mac's `ASICameraDriver`, `MacCameraSource` and `VideoCaptureSource`; change them together (no fixtures, C# tests with fake drivers). The Windows calls for USB cameras are in `CollimationBuddy.App/Services/WindowsVideoDriver.cs`. A C `long` is 32 bits on Windows, so it is an `int` in `AsiNative`.
- `windows/CollimationBuddy.App` (WinUI 3) holds only XAML, drawing and Windows services; anything that can be calculated without a window goes in `CollimationBuddy.ViewModels` with tests. `dotnet build windows/CollimationBuddy.sln` leaves it out: build it with `dotnet build windows/CollimationBuddy.App -p:Platform=x64`. Try it with `--data-folder PATH` so it doesn't touch real settings. Colors come from `Themes/` (WinUI's "Light" theme slot holds the red night theme); never write a color in a view. Inside a `DataTemplate` use `{Binding}`, because `x:Bind` to our records breaks the XAML compiler, and show optional texts with `local:Show.Text` (in a template: `Show.RowText` on `Loaded`), because `x:Bind` skips functions when a value becomes null.
- `SharedCalibrations` is the format of the file that Dave's other apps read through the App Group (docs/SHARED_CALIBRATIONS.md). Those apps may be older or newer: only add optional fields, or raise `currentVersion`, and update that document. `SharedCalibrations.swift` must need only Foundation, so that it can be copied into them. It and `CalibrationSharing` have no C# port, because Windows has no App Groups.
- When camera support changes (a camera family added or removed, or one tested on real hardware), update the **Supported cameras** table in README.md.
- When a third-party library or data source is added, updated or removed, update the credits in `AboutContent.swift` and `AboutContent.cs`.
- When a feature changes what the user sees, update the matching topic in `CollimationUI/HelpView.swift`, in the same plain, instruction-like style.
- Commits: one feature per commit on a `feature/<slug>` branch, merged into `main` with `--no-ff -m "Merge feature/<slug>"`. Commit subjects are short imperative sentences ("Rate the seeing live").

## File headers, comments and attribution

* All files shall be commented in the languages standard comment style.

* All files, where appropriate, should start with the files path relative to the repo root.  For example:
```
// windows/AstroForecast.Core/Sky/Planets.cs
```

* All files, where appropriate, should then contain a Purpose comment stating the purpose of the files contained in the file.  For example:
```
// Purpose:
//   Planet positions and when each planet is up during a night.
```

* All files, where appropriate, should contain a license identifier in SPDX format as well as a copyright notice.  Sor example:
```
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT
```

* All static variables, constants, defines, etc. shall be commented and, where appropriate, should have their valid ranges specified.  For example:
```
// Specifies the debug level of the foo action. Valid range is 0 to 17
#define DEBUG_LEVEL=3

// File local state
static State localState = {};
```

* All methods and functions shall be documented with their purpose as well as their arguments and return values including valid ranges where appropriate. Exceptions thrown shall also be documented including the conditions underwhich they are thrown. For example, in c# this would look something like this:
```
/// Converts theFoo to a string
/// <param name="theFoo">The foo to convert.  Must be in the range 3 to 7.</param>
/// <returns>The value of <paramRef name="theFoo"> as a string.</returns>
/// <exception cref="ArgumentOutOfRangeException">When theFoo is less than 3 or greater than 7.</exception>
public string FooToString(Foo theFoo){//do something interesting};
```

* Exclude markdown files from the previously mentioned rules.

* When an application includes data pulled from a third party data source appropriate attribution shall be made in the app.
