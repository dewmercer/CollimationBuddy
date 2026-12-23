# Windows port: handoff to the Windows machine

Written 2026-12-21 on the Mac. From here the Windows port continues on a Windows machine, with one Claude instance doing everything. This note is the only memory it gets, so read it with `CLAUDE.md` and the spec.

## Read first
- `CLAUDE.md`: build and test commands, conventions, and the parity-fixture rule.
- `docs/superpowers/specs/2026-12-20-windows-port-design.md`: the design. The PC is the camera. Windows is not a remote and is not remoteable. The Swift code is the source of truth.
- The three finished plans in `docs/superpowers/plans/`: `windows-core-foundation`, `windows-core-logic`, `windows-mount`. They show the plan format and the task size that worked.
- Global rules in `~/.claude/CLAUDE.md` (the user's own): file headers with the repo-relative path, a Purpose comment, copyright and SPDX; every member documented; attribution for third-party data.

## What is done (merged to `main`)
- Plan 1 (PR #3): the analysis core.
- Plan 2 (PR #4): the rest of the platform-free core, 555 tests.
- Plan 3 (PR #5): the AUX mount: packets and parser, `IMountController`, `SimulatedMount`, `AuxMount` (TCP), `MountCoordinator`. 785 tests.
- Fixtures live in `windows/Parity/<area>` (`analysis`, `seeing`, `guidance`, `orientation`, `profiles`, `recording`, `starrender`, `sky`, `mount`, `sim`). The C# tests replay them. The `aux` folder was renamed `mount` because `aux` is a reserved Windows name: never use `aux`, `con`, `prn`, `nul`, `com1-9` or `lpt1-9` as a path component.

- Plan 5 (branch `feature/windows-uvc`): ordinary USB cameras, not yet tried with a real one: check the picture, exposure, gain (`UvcGainProperty`), brightness range and unplugging first. See `2026-12-21-windows-uvc.md`.
- Plan 6 (branch `feature/windows-zwo`): `CollimationBuddy.Cameras` with ZWO cameras, done before Plan 5 because that is the camera at hand. See `2026-12-21-windows-zwo.md`.
- Plan 4b (branch `feature/windows-app`): `CollimationBuddy.App`, the WinUI 3 app. See `2026-12-21-windows-app.md`.
- Plan 4a (PR #7): `CollimationBuddy.ViewModels`, everything short of drawing. See `2026-12-21-windows-viewmodels.md`.

## What is next
Plan 4 is done (4a and 4b). Plans 5 and 6, the cameras, are done too.

### Plan 4a: `CollimationBuddy.ViewModels` (done)
Voice commands and spoken guidance were left out by decision; see Later. The outline below is the original one.

Platform-free net8.0, xUnit, no UI. A port of the Swift `LocalSession` and `ControlSurface` logic.
- A session object that runs frame source, analyser, guidance, focus, seeing, exposure assistant, recording and history.
- Mount panel state over `MountCoordinator`, with the Wi-Fi-bound connector and the "iPhone" connect-timeout wording fixed.
- Settings, profiles, spoken guidance and voice command gating as view models.
- Commands as `CommunityToolkit.Mvvm` relay commands; all state changes marshalled to one UI context.
- Window close and app exit call `Stop` and `DisconnectAsync`, so no jog is left running.
- The coordinator fires `OnChange` per log line, so view models coalesce updates.

Rough tasks:
1. Project, solution entries, CI and a UI-context abstraction.
2. Session state and the analysis pipeline over `SyntheticFrameSource`.
3. Guidance, focus, seeing and exposure view models.
4. Mount view models, connector binding and shutdown safety.
5. Settings, profiles, history and recording view models.
6. Spoken guidance and voice commands, plus Help text parity and docs.

Review focus:
- Shutdown with a live mount; frames arriving after stop; NaN measurements reaching the UI.
- A UI thread that blocks on session calls (the coordinator deadlocks on `.Wait()`).

### Plan 4b: `CollimationBuddy.App` (WinUI 3, done)
Not checked yet: display scaling other than 100%, a second monitor, Windows 10, a real SkyPortal and signing out while the mount moves. The outline below is the original one.

- The `CollimationUI` views, about 3,600 Swift lines in `Packages/CollimationKit/Sources/CollimationUI`: live image with overlays, guidance, focus meter, mount, camera, settings, history and Help.
- Unpackaged, shipped as a portable zip. CI builds the app and runs the view-model tests; no screenshot tests.

What 4a leaves for 4b:
- Implement `IFeedback` (sounds), `IJpegEncoder` and `ILocationProvider`, and give `SessionServices` the folders, the version and `CreateCamera`. Until Plan 5, `CreateCamera` can give a source that fails with `CameraMissingException`, with `SimulatedByDefault` on.
- Create the `UiContext` on the UI thread, then `ScopeSession.CreateAsync`, then `Activate` when the window shows.
- On window close: cancel the close, await `ShutdownAsync` (at most 5 seconds), then close. Do the same on session end. It returns what went wrong (`ShutdownProblems`): on `Mount`, tell the user before closing that the mount may still be moving, and to stop it with the hand control or its power switch; on `Saving`, that the last changes were not saved.
- Panels raise `PropertyChanged` with an empty name, which means "read everything again". Two-way bindings can write straight to their properties.
- Arrow buttons call `BeginJog` on press and `EndJog` on release, on lost pointer capture and when the window is deactivated.
- Still to port: overlay drawing, star inset, sparkline and night tint. Help text uses `**bold**` as its only markup.
- The Wi-Fi binding (`WifiConnector`) has not been tried with a real SkyPortal.

### Later
- Voice commands and spoken guidance (`GuidanceAnnouncer` and `VoiceCommandGate` are already in Core).
- Plan 5: UVC camera (done). Plan 6: ZWO camera (done).
- Order of work from the spec: simulated session with the UI, then the mount (done), then UVC, then ZWO. Each is its own feature branch.

## Decisions already made
- Packaging: unpackaged WinUI 3, shipped as a portable zip. MSIX can be added later without app changes.
- Coordinator threading: it runs on one serial scheduler (its own by default; pass the app's UI scheduler to run on the UI thread). Public calls may come from any thread. Never block on a coordinator call from the UI thread (`.Wait()` deadlocks); await it or fire and forget.
- The Wi-Fi network check (`requireWiFi` in Swift) is not ported. `AuxMount` takes a `connector` function; the app must supply one that binds the socket to the Wi-Fi interface, because SkyPortal is a Wi-Fi access point without internet.
- Swift `AsyncStream` became a bounded drop-oldest `MountEventStream<T>`. The controller's `Log` and `ConnectionLost` streams have one consumer: the coordinator. The UI reads `MountCoordinator.Log`.
- `MountCoordinator.Tuning` is `TuningOptions` in C# (a name clash with the property).
- The connect-timeout text says "this PC" (fixed in 4a). The app must call `Stop` and `DisconnectAsync` on window close and app exit: the coordinator cannot stop a running AUX move once the link is gone.
- `OnChange` fires once per log line, so the view models must coalesce UI updates.

## Fixed Swift bug (issue #6)
`AUXMount`'s stale-reply slot used to be re-armed by every timeout, so after one silent spell every later request with the same motor and command timed out until a reconnect. Fixed in Swift and C# together: a request whose wait already dropped a late reply as stale no longer re-arms the marker, so a mount that goes quiet and comes back loses at most one reply. Pinned by `AUXMountTests.recoversAfterTheMountGoesQuietAndComesBack` and `AuxMountTests.RecoversAfterTheMountGoesQuietAndComesBack`.

## Deviations from Swift worth knowing (all in the PR #5 description)
- Non-finite slew targets, NaN or negative pulse times and non-finite or zero-size star fixes are refused.
- A failed pulse move is followed by a stop-all.
- A connection loss that arrives while connecting is replayed after the connect succeeds.
- Cancellation is honoured where Swift ignores it. A cancelled event-stream reader leaves the stream open for the next reader.
- Kept Swift quirks: a version timeout during connect leaves the socket open (the coordinator always disconnects).

## Deferred minors (not blockers)
- `AuxMount`: stale key set for a write that never reached the wire; `Connection.Cancel` is not disposed; DNS-name hosts untested.
- `SimulatedMount`: ticker holds the mount strongly; methods throw synchronously where `AuxMount` faults the task; a few small timing windows.
- `MountCoordinator`: no bounded wait on a hung `StopAll` of a third-party controller; a late jog stop can leave "not connected" in `State.Message`.
- Core from plan 2: `ProfilePersistence.Load` cannot tell an unsaved default from a loaded store; `ScrewInstruction`, `CameraCapabilities` and `MountLogEntry` accept missing keys; `SyntheticFrameSource` has no dispose; the PNG decoder can allocate about 128 MB from a small header; `AtomicFile` does not fsync; history and profile file I/O is synchronous and must stay off the UI thread.
- Exporter `main.swift` is over SwiftLint's 800-line warning; new exporter code goes in new files.
- The random failures of the Swift test `aReconnectFollowsTheCurrentObservingMode` are fixed: it now waits for the reconnect to finish, like the C# port.

## Lessons that bind every task
- JSON null in a required reference field must be rejected (throwing init accessors); `[JsonRequired]` does not enforce nullability on .NET 8.
- Load and network boundaries return an error value; nothing throws out of a background task. No `catch` may swallow `OutOfMemoryException`.
- Swift mutating structs become C# classes with `Clone()` or immutable records; never alias state Swift copies.
- No lock held across an await. Tests use `VirtualMountClock`, not real sleeps; fake-server tests may use short, explicit, generous real timeouts.
- Parity tolerances: integers, flags, enums and strings exact; doubles `|a-b| <= 1e-6 + 1e-9*|b|`. Run the exporter as a debug build.
- Never `--no-verify`. Commit subjects are short imperative sentences with no trailing full stop; the trailer is `Co-Authored-By: Claude Sonnet 5.5 <noreply@anthropic.com>` (or the model in use). Merge feature branches into `main` with `--no-ff -m "Merge feature/<slug>"` only when the user asks.

## Process that worked
Plans in `docs/superpowers/plans/`, executed subagent-driven (the `superpowers:subagent-driven-development` skill): one implementer per task, a task review after each, a final whole-branch review, one fix wave. Use Opus for concurrency-heavy tasks and the final review, Sonnet otherwise. Install the superpowers plugin on the Windows machine to use the same workflow.

## Setting up the Windows machine
- Install Git for Windows (the hooks in `.githooks` are bash scripts), the .NET 8 SDK, and Visual Studio 2022 with the .NET desktop and Windows App SDK (WinUI 3) workloads.
- `git config core.hooksPath .githooks`.
- `cd windows && dotnet test -c Release` should pass 785 tests.
- CI: the `windows` workflow builds and tests on `windows-latest` and is blocking. Pinned action SHAs and GitHub-owned actions only (repo policy). macOS jobs on the runner sometimes cancel with no steps run; re-run them with `gh run rerun <id> --failed`.
- GitHub account: `dewmercer`.
