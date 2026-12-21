# Windows View Models (Plan 4a) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Everything the Windows app does short of drawing it: the scope-camera session and its panels as tested view models, running on the simulated star and mount.

**Architecture:** `ScopeSession` ports Swift `LocalSession` (`CollimationBuddy/Session/LocalSession.swift` and `LocalSession+Stars.swift`) as one class in partial files. It lives on one UI context; analysis and file I/O run elsewhere. Thin panel view models over it hold the texts, enabled states and commands now in the SwiftUI views.

**Tech Stack:** .NET 8, C# 12, CommunityToolkit.Mvvm 8.4.0, xUnit; `Microsoft.Extensions.TimeProvider.Testing` 8.10.0 in tests only.

**Spec:** `docs/superpowers/specs/2026-12-20-windows-port-design.md`, with `docs/superpowers/plans/2026-12-21-windows-app-handoff.md`.

## Decisions to check

- **Left out:** voice commands and spoken guidance (your decision, and the spec's), plus everything about remotes, pairing and Bluetooth. The sound when collimated stays.
- **First start:** no camera driver exists until Plan 5, so the app can ask for the simulated star by default. Plan 5 turns that off.
- **No camera:** as on the Mac, the message stays up and the session retries every 3 seconds.
- **Wi-Fi:** the mount socket binds to the Wi-Fi adapter's own address. Only a real SkyPortal can prove this.
- **Wording:** the connect-timeout text differs from Swift on purpose: "timed out. Is this PC joined to the SkyPortal WiFi?"
- **Left for 4b:** overlay drawing, star inset, sparkline, night tint, JPEG encoder, sounds and Windows location. 4a defines the interfaces.

## Global Constraints

- Branch `feature/windows-viewmodels` from `main`; one commit per task; push, PR and merge only when the user asks.
- No changes under `Packages/`, the Apple apps or `windows/Parity`; no fixture needs regenerating.
- `CollimationBuddy.ViewModels` targets `net8.0` with no Windows-only API. Both new projects set `LangVersion` 12.0: CI has the .NET 8 SDK, this PC has .NET 10.
- Use `[ObservableProperty]` on fields; partial properties need a newer compiler.
- File headers (path, Purpose, copyright 2026 David Mercer, SPDX MIT); every member documented; warnings are errors.
- Never `.Wait()` or `.Result`; no lock across an await; no `catch` may swallow `OutOfMemoryException`; nothing throws out of a background task.
- Tests use fake or virtual time. Only end-to-end tests may use real time, with explicit, generous limits.
- Swift is the source of truth for behaviour and user-facing text; replace "this iPhone" with "this PC". Record deviations in the commit message.
- Never `--no-verify`. Trailer: `Co-Authored-By: Claude Opus 5.6 <noreply@anthropic.com>`.

## Review Focus

- Closing the app during a jog, calibration or reconnect: the motors stop and shutdown ends within 5 seconds (Task 5).
- Switching telescope while a mount change is in flight: one profile's calibration is never saved into another (Task 5).
- A frame, setting or error arriving from a source already stopped or switched: ignored (Task 2).
- Profiles file locked at startup: the real file is never overwritten by the stand-in profile (Task 1).
- NaN or infinite measurements: the UI shows "–", never "NaN", and nothing throws (Task 7).

## File structure

- `windows/CollimationBuddy.ViewModels/`: `UiContext`, `SessionServices`, `SessionPreferences`, `BackgroundSaver`, `WifiConnector`, `HelpContent`, `Display`; `ScopeSession.cs` with partials `.Camera`, `.Guidance`, `.Profiles`, `.History`, `.Recording`, `.Mount`, `.Stars`; `Panels/` with one file per panel view model.
- `windows/CollimationBuddy.ViewModels.Tests/`: matching `*Tests.cs`, plus helpers `UiThread`, `ScriptedFrameSource`, `MemoryStore`, `SessionFixture`.
- `windows/CollimationBuddy.Core/`: new `CameraErrors.cs`; one string changed in `AuxMount.cs`.

---

### Task 1: Projects, UI context, preferences and saving

**Files:** Create both projects and add them to the solution; `UiContext.cs`, `SessionPreferences.cs`, `BackgroundSaver.cs`; test helpers `UiThread.cs`, `MemoryStore.cs`.

**Interfaces (produces):**
- `UiContext(SynchronizationContext)`: `TaskScheduler Scheduler`, `bool IsCurrent`, `void Post(Action)`, `void VerifyAccess()` (throws `InvalidOperationException`).
- `sealed record SessionPreferences`: `AutoExposure = true`, `bool? UsesSimulatedStar`, `ObservingMode = Night`, `SoundCues = true`, `JogRate = 3`, `Tolerance = Standard`, `AutoRecenter = true`, `SimulatedCamera = CameraSettings.Default`, `StarMinAltitude = 20`, `StarMaxAltitude = 70`, `GeoLocation? Location`, `ShowStarInset = true`; `static Load(IKeyValueStore)`; `bool Save(IKeyValueStore)`; key `"preferences"`.
- `BackgroundSaver`: `void Enqueue(string key, Action write)` (a newer write replaces a waiting one with the same key), `Task<T> RunAsync<T>(Func<T>)`, `Task FlushAsync()`; one worker, in order.
- `static (ProfileStore Profiles, bool CanSave) ProfileLoader.Load(IKeyValueStore)`, unrotated default orientation.
- Test helper `UiThread.RunAsync(Func<UiContext, Task>)`: runs the body on one pumped thread; an unobserved exception fails the test.

- [ ] **Step 1: Failing tests.** `UiThread` continuations stay on one thread. Preferences round-trip; missing, corrupt or JSON-null data gives defaults; jog rate 99 becomes 9, and NaN or reversed altitudes become 20 and 70. The saver keeps order, coalesces by key, survives a throwing write, and `FlushAsync` waits for everything. `LockedProfilesAreNotOverwritten`: a store whose `Get` throws `IOException` gives `CanSave == false`.
- [ ] **Step 2:** Run `dotnet test windows/CollimationBuddy.ViewModels.Tests -c Release`; expect failures. **Step 3:** Implement. **Step 4:** Rerun; expect all to pass.
- [ ] **Step 5: Commit** `Add the Windows view model project`.

### Task 2: Session and camera pipeline (Opus)

**Files:** Create `SessionServices.cs`, `ScopeSession.cs`, `ScopeSession.Camera.cs`, `Core/CameraErrors.cs`, `ScriptedFrameSource.cs`, `SessionFixture.cs`, `SessionCameraTests.cs`.

**Interfaces (produces):**
- Core: `class CameraMissingException(string message) : Exception(message)`; Plans 5 and 6 throw it, and it is what makes the session retry.
- `SessionServices` (init properties): `UiContext Ui`, `IKeyValueStore Store`, `string HistoryDirectory`, `string RecordingsDirectory`, `string AppVersion`, `Func<IFrameSource> CreateCamera`, `Func<IFrameSource> CreateSimulatedStar`, `bool SimulatedByDefault`, `TimeProvider Time`, `IMountClock MountClock`, `Func<IMountController> CreateMount`, `IFeedback Feedback`, `IJpegEncoder Jpeg`, `ILocationProvider Location`.
- `IFeedback { void Step(); void CalibrationFinished(); void Collimated(bool withSound); }`; `IJpegEncoder { byte[]? Encode(LumaImage image, double quality, int maxDimension); }`; `ILocationProvider { Task<(GeoLocation? Location, string? Problem)> RequestAsync(CancellationToken); }`.
- `ScopeSession : ObservableObject`: `static Task<ScopeSession> CreateAsync(SessionServices)` (loads files off the UI thread), `Activate()`, `Start()`, `Stop()`, `SetCameraSettings`, `SetUsesSimulatedStar`, `SetAutoExposure`; properties `LatestImage`, `LatestResult`, `Estimate`, `AnalysisMode`, `CameraSettings`, `CameraCapabilities`, `AutoExposure`, `UsesSimulatedStar`, `FramesPerSecond`, `StatusMessage`.

- [ ] **Step 1: Failing tests.** Frames reach `LatestResult`, and every `PropertyChanged` is on the UI context. Stop clears what Swift `stop()` clears. A frame still being analysed at stop is dropped. Stop then start reaches the source in that order. `OldSourceSettingsDoNotReachTheNewSource`: an apply finishing after a switch changes nothing (Swift does not guard this). Rapid settings: only the newest pending one is applied. A missing camera retries after 3 fake seconds; other errors do not and add Swift's "To try again" text. An analysis exception becomes `StatusMessage`. Auto exposure: Coarse only, at most every 0.7 seconds, never while applying. Simulated settings never leak into the profile. Locked profiles show "Your telescope profiles could not be read, so changes will not be saved. Close other copies of the app and start it again."
- [ ] **Step 2:** See them fail. **Step 3:** Implement: a generation counter as in Swift; analysis in `Task.Run`; saves through `BackgroundSaver` with a cloned `ProfileStore`.
- [ ] **Step 4:** Add one end-to-end test with `SyntheticFrameSource` (10-second limit); run three times. **Step 5: Commit** `Port the session and camera pipeline`.

### Task 3: Guidance, focus and seeing

**Files:** Create `ScopeSession.Guidance.cs`, `SessionGuidanceTests.cs`.

**Interfaces (produces):** `Guidance`, `Focus`, `Seeing`, `Tolerance`, `SoundCues`, `AutoRecenter`; `SetAnalysisMode`, `StartScrewCalibration`, `ConfirmScrewTurned`, `CancelScrewCalibration`, `ClearScrewCalibration`, `SimulateScrewTurn(ScrewInstruction)`, `SetTolerance`, `SetSoundCues`, `SetAutoRecenter`, `ResetFocus`.

- [ ] **Step 1: Failing tests.** The wizard runs A, B, C to a saved calibration, using 10 samples at confidence 0.35 or more per measurement. Instructions need 5 samples and a calibration for the current mode. Collimated fires feedback once after 3 seconds. A mode change resets estimate, wizard, detector, focus and seeing. A tolerance change judges again. Focus updates only in Fine mode. Clearing removes only the current mode.
- [ ] **Step 2:** See them fail. **Step 3:** Implement, passing `Time` to the detector as elapsed seconds. **Step 4:** Run; commit `Port the session guidance`.

### Task 4: Profiles, orientation, history and recording

**Files:** Create `ScopeSession.Profiles.cs`, `.History.cs`, `.Recording.cs` and their tests.

**Interfaces (produces):** `Profiles`, `ActiveProfileId`, `SelectProfile(Guid)`, `CreateProfile(string)`, `DeleteProfile(Guid)`; `ImageOrientation`, `RotateImage()`, `SetFlipHorizontal(bool)`, `SetFlipVertical(bool)`; `HistoryRevision`, `Task<IReadOnlyList<SessionLogEntry>> HistoryAsync(Guid)`, `Task<byte[]?> HistoryPictureAsync(Guid, bool after)`, `DeleteHistoryEntry(Guid)`; `int? RecordedFrames`, `Task SetRecordingAsync(bool)`.

- [ ] **Step 1: Failing tests.** Selecting a profile loads its calibrations, orientation and camera settings (not the camera while simulated) and starts a new history entry. Duplicate, empty and last-profile errors show the Core text. Deleting a profile deletes its history. Rotating turns the screw calibrations and resets the measurements. History logs nothing for the simulated star or during the wizard; pictures use quality 0.7 and 480 pixels; a null or throwing encoder still leaves the entry; deleting the session in progress does not log it again. Recording stops when full, skips frames while the mount moves, and a folder error reads "Could not start recording: …". Turning recording off while it is opening leaves it off.
- [ ] **Step 2:** See them fail. **Step 3:** Implement; all history and picture work goes through `BackgroundSaver.RunAsync`. **Step 4:** Run; commit `Port profiles, history and recording`.

### Task 5: Mount, Wi-Fi and safe shutdown (Opus)

**Files:** Create `ScopeSession.Mount.cs`, `WifiConnector.cs`, `SessionMountTests.cs`, `WifiConnectorTests.cs`; modify `AuxMount.cs` and the two expectations in `AuxMountTests.cs`.

**Interfaces (produces):**
- `Mount`, `MountLog`; `ConnectMount`, `DisconnectMount`, `Jog(JogDirection?)`, `SetJogRate`, `StopMount`, `CalibrateMount`, `ClearMountCalibration`, `Recenter`, `SetKeepCentered`, `ProbeMount`, `SetObservingMode`; `Task<ShutdownProblems> ShutdownAsync()` (`None` when clean).
- `WifiConnector(Func<IReadOnlyList<(IPAddress Address, int PrefixLength)>>? addresses = null)` with `Task<Stream> ConnectAsync(string host, int port, CancellationToken)`; the default lists IPv4 addresses of `Wireless80211` adapters that are up.

- [ ] **Step 1: Failing session tests.** Simulated connect, calibrate, recenter and jog on `VirtualMountClock`. `measureStar` waits for the third new frame and gives null after `3 + 4 × exposure` seconds. Samples during a move are dropped, and moving to idle resets the estimate even when updates are coalesced. 1,000 log lines cause at most one `MountLog` change per 100 ms. Day mode stops tracking. Auto-recenter uses 0.06 while collimating.
- [ ] **Step 2: Failing profile test.** `SwitchingProfilesKeepsEachMountCalibration`: C# coordinator calls finish later than Swift's, so hold `OnChange` saves until `SetCalibration` completes, then check both saved profiles.
- [ ] **Step 3: Failing shutdown tests.** During a jog, calibration, slew, reconnect and connect: both axes stopped, `Stop` before `DisconnectAsync`, camera stopped, recording finished, saves flushed. A controller that never answers: returns false after 5 fake seconds. A second call returns the same task. No property changes afterwards.
- [ ] **Step 4: Failing connector tests.** Binds to the given address (loopback listener). Prefers the adapter whose subnet holds the host, then tries the others. With none: "Wi-Fi is off or not connected. Join the SkyPortal WiFi, then connect again." Cancelling closes the socket.
- [ ] **Step 5:** Implement, giving the coordinator `Ui.Scheduler`. Handle state changes at once; coalesce only the log. **Step 6:** Run both test projects three times; commit `Port the session mount control`.

### Task 6: Star guide

**Files:** Create `ScopeSession.Stars.cs`, `SessionStarsTests.cs`.

**Interfaces (produces):** `StarGuide` (a fresh clone on each change), `SetStarAltitudes(double min, double max)`, `SyncOnStarAsync(string)`, `SlewToStar(string)`, `ClearStarSyncs()`, `UpdateLocationAsync()`.

- [ ] **Step 1: Failing tests.** Suggestions refresh every 30 seconds. Every Swift refusal keeps its text: not connected, no location, not synced, outside the altitude limits. `RealMountNeverSlewsWithTheSunUp`, with the Sun's altitude recomputed at the moment of the slew. Connecting or disconnecting forgets the syncs. A location failure keeps the last location and shows the problem.
- [ ] **Step 2:** See them fail. **Step 3:** Implement. **Step 4:** Run; commit `Port the star guide`.

### Task 7: Panel view models

**Files:** Create `Display.cs` and, in `Panels/`, `StatusViewModel`, `GuidanceViewModel`, `CameraViewModel`, `MountViewModel`, `StarGuideViewModel`, `SettingsViewModel`, `HistoryViewModel`, with tests.

**Interfaces (produces):** each takes a `ScopeSession`, exposes display properties and `RelayCommand`s, and is `IDisposable` (unsubscribes). `Display` has `Percent`, `Exposure`, `LogLine`, `Minutes`, all giving "–" for non-finite input. `MountViewModel` has `BeginJog(JogDirection)` and `EndJog()`.

- [ ] **Step 1: Failing tests, texts verbatim from the Swift views.** Status: readout, "Almost there…", all six quality warnings, seeing advice only for the current mode, NaN and infinity. Guidance: the four panel states and the "about half" advice above 0.5 turn. Camera: log-scale sliders, gain or ISO, 1× and 2× zoom, auto-only cameras. Mount: every connection and activity text, and which commands are enabled. Jog repeats every 250 ms until `EndJog`; a second `BeginJog` replaces the first; dispose ends it. Settings: a profile name must be non-empty and unique ignoring case. History: rows, status, chart points from Coarse only, reload on `HistoryRevision`.
- [ ] **Step 2:** See them fail. **Step 3:** Implement; numbers use the invariant culture, dates the user's. **Step 4:** Run; commit `Add the panel view models`.

### Task 8: Help text, docs and final check

**Files:** Create `HelpContent.cs`, `HelpContentTests.cs`; modify `CLAUDE.md`, `README.md` and the handoff; save this plan as `docs/superpowers/plans/2026-12-21-windows-viewmodels.md`.

- [ ] **Step 1: Failing tests.** `HelpContent.Topics` has Swift's topics in order, without "Using a Remote" and "Using a Camera on a Mac". No topic mentions iPhone, iPad, AirPods, Bluetooth, Speak Instructions or voice commands.
- [ ] **Step 2:** Implement, rewriting only the sentences that do not apply on a PC. Acknowledgements lists only what the Windows app ships.
- [ ] **Step 3: Docs.** `CLAUDE.md`: a change to `LocalSession`, the panel texts or `HelpView.swift` also updates the C# port. README: view models exist, the app does not yet. Handoff: 4a done, voice moved to later.
- [ ] **Step 4:** Run both test projects at the same time (`--no-build` after one solution build); expect the 785 Core tests and all new ones to pass. Commit `Document the Windows view models`.
- [ ] **Step 5:** Whole-branch review against Review Focus, then one round of fixes. CI needs no change: the `windows` workflow already tests the whole solution.
