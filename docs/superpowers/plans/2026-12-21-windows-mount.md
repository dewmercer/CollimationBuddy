# Windows Mount (Celestron AUX) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Port `Packages/CollimationKit/Sources/CelestronAUX` (about 1,500 Swift lines: AUX packets, `AUXMount`, `SimulatedMount`, `MountClock`, `MountCoordinator`) to `windows/CollimationBuddy.Core`, held to the Swift behaviour by parity fixtures and the ported Swift tests.

**Architecture:** Same as plans 1 and 2: C# ports of the Swift files in `windows/CollimationBuddy.Core`, tested against fixtures the Swift code generates with the exporter in `windows/Parity/Export`. The data types (`MountAxis`, `MoveDirection`, `JogDirection`, `SlewRate`, `MountCalibration`, `RecenterPlanner`, `MountState`, `MountLogEntry`, ...) already exist in `Mount.cs`. Swift actors and `@MainActor` become classes with explicit serialisation; Swift `AsyncStream` becomes `IAsyncEnumerable` over a bounded drop-oldest channel.

**Tech Stack:** .NET 8, C#, xUnit, `System.Net.Sockets`, `System.Threading.Channels`; Swift only in the parity exporter.

**Spec:** `docs/superpowers/specs/2026-12-20-windows-port-design.md`. Builds on plans 1 and 2 (merged to `main`). Branch `feature/windows-mount` starts from `main`.

## Global Constraints

- Everything in plans 1 and 2's Global Constraints still applies: net8.0, nullable, warnings as errors, no Windows API in Core, file headers (path, Purpose, copyright 2026 David Mercer, SPDX MIT), every member documented, parity tolerance (integers/flags/enums/strings exact; doubles `|a-b| <= 1e-6 + 1e-9*|b|`), pinned-SHA GitHub-owned actions only, hooks on, never `--no-verify`, commit trailer `Co-Authored-By: Claude Sonnet 5.5 <noreply@anthropic.com>`.
- Do not change `Packages/CollimationKit` or the apps. Only `windows/`, `.github/`, `CLAUDE.md`, `README.md` and `docs/` change.
- **Port rule:** each C# type mirrors every public member of its Swift counterpart, PascalCased. The Swift file is the source of truth; read it and its tests (`Packages/CollimationKit/Tests/CollimationKitTests/MountTests.swift`, 24 tests) first. Port quirks as is and record them in the commit message. Every Swift test is ported or listed in the task report as not ported with a reason.
- **Lessons from plans 1 and 2 that bind every task:** JSON null in a required reference field is rejected (throwing init accessor; `[JsonRequired]` does not enforce nullability on .NET 8); load and network boundaries return an error value and never throw out of a background task; no `catch` that swallows `OutOfMemoryException`; never alias state Swift would copy; no lock held across an await; tests use `VirtualMountClock`, never real sleeps (the in-process fake server tests may use short real timeouts, set explicitly and generously for slow runners).
- **Parity fixtures** in `windows/Parity/<area>/` written by a documented, deterministic exporter function in a NEW Swift file under `windows/Parity/Export/Sources/ParityExport/` (`main.swift` is already over SwiftLint's 800-line warning; it only gets a dispatch line), listed by an index, with a C# test per area that fails when the index lists zero cases. The exporter runs as a DEBUG build and `git status --porcelain windows/Parity` is clean after a second run. The exporter package gains a dependency on the `CelestronAUX` product (edit `windows/Parity/Export/Package.swift` only).
- Branch `feature/windows-mount`, one commit per task (plus fixes), merge to `main` with `--no-ff -m "Merge feature/windows-mount"` only when the user asks. The controller pushes the branch and dispatches CI by hand.

## Review Focus

- `AuxParser` fed garbage, a half packet, a length byte of 0 or 255, a wrong checksum, a lone `0x3B`, or a megabyte of `0x3B`: returns packets or nothing, never throws, never loops forever, and its buffer stays bounded.
- A mount that stops answering, answers late, answers twice, drops the socket mid-request, or sends our own packets back (echo): the right request gets the right reply, a timed-out request's late reply is dropped, `ConnectionLost` fires once, and no request waits forever.
- `Stop` and `StopAll` reach the mount even while a connect fails, a goto is cancelled, a jog dead-man timer fires, or the link drops; no jog is left running after `Disconnect`.
- `MountCoordinator` driven with no controller, a controller that throws on every call, a `MeasureStar` that returns null or throws, NaN/infinite star offsets, a zero-size frame, and calibration responses that are parallel: a clear message in `State.Message`, no exception out of a background task, no division by zero or NaN pulse.
- Reconnect: a drop during a calibration, during a goto, and during the reconnect itself; the generation guard stops stale reconnect tasks.

## File structure

New C# files in `windows/CollimationBuddy.Core/`: `AuxPacket.cs` (devices, commands, packet, parser, `CelestronAux` constants), `MountController.cs` (`IMountController`, `MountException`, `MountEventStream<T>`), `MountClock.cs`, `SimulatedMount.cs`, `AuxMount.cs`, `MountCoordinator.cs` (with `StarFix`). Matching `*Tests.cs` in `windows/CollimationBuddy.Core.Tests/`, plus `FakeSkyPortal.cs` (test helper). Exporter: `windows/Parity/Export/Sources/ParityExport/AuxExport.swift`.

---

### Task 1: AUX packets, parser and constants

**Files:** Create `AuxPacket.cs`, `AuxPacketTests.cs`, `AuxParityTests.cs`, `AuxExport.swift`; Modify `main.swift` (one dispatch line), `Export/Package.swift`, tests csproj (copy rule for `Parity/aux/**`), `windows/Parity/README.md`.

**Interfaces:**
- Produces: `enum AuxDevice : byte` (cases and values as Swift, `FromByte(byte)`, `Name()`, `FromAxis(MountAxis)`), `enum AuxCommand : byte` with `Name()`, `sealed record AuxPacket(byte Source, byte Destination, byte Command, byte[] Data)` with `Preamble = 0x3B`, `Bytes`, `Summary`, `static AuxPacket To(AuxDevice to, AuxCommand command, params byte[] data)` (from `App`), `internal static byte Checksum(...)`; `sealed class AuxParser { IReadOnlyList<AuxPacket> Feed(ReadOnlySpan<byte>) }` with the same resynchronisation rules, `LengthRange 3..24`; `static class CelestronAux { DefaultHost = "1.2.3.4"; DefaultPort = 2000 }`. Records holding arrays compare by content.

- [ ] **Step 1: Tests first, from the Swift tests** (`encodesMoveCommand`, `encodesGotoPositions`, `parsesAcrossChunksSkippingGarbage`) with the Swift byte literals, and the review-focus inputs (garbage, half packet, length 0 and 255, wrong checksum, lone and repeated `0x3B`, a stray `0x3B` before a valid packet that makes the parser wait, a megabyte of `0x3B` finishing in bounded time and memory, byte-by-byte feeding equals one-shot feeding).
- [ ] **Step 2: Run to verify failure.** Then **Step 3: implement** the file, porting `AUXParser.feed` operation for operation (including the skip-ahead for a stray preamble). Documentation must state the buffer bound.
- [ ] **Step 4: Parity.** `exportAux` writes `windows/Parity/aux/index.json` + cases: packets encoded (every command and device, empty and 1-3 byte data), `Summary` strings (known and unknown command, unknown device), parser runs (list of input chunks → expected packet list) for the Swift tests' stream plus corrupted, split and interleaved streams, and `positionBytes` values (see Task 4) for fractions including negative, above 1, 0, 0.5 and values that round up to `1<<24`. C# test compares exactly.
- [ ] **Step 5: Run the exporter twice, `cd windows && dotnet test -c Release`, commit** `Port the AUX packets`.

### Task 2: Controller interface, errors, clock and event streams

**Files:** Create `MountController.cs`, `MountClock.cs`, `MountControllerTests.cs`, `MountClockTests.cs`.

**Interfaces:**
- Produces: `sealed class MountException : Exception` with `MountErrorKind { NotConnected, ConnectionFailed, Timeout }`, `Detail`, and the Swift `errorDescription` texts as `Message` ("The mount is not connected.", "Could not connect to SkyPortal: …", "The mount did not answer (…)."); `interface IMountController` with: `IAsyncEnumerable<MountLogEntry> Log`, `IAsyncEnumerable<string> ConnectionLost`, `Task<string> ConnectAsync(CancellationToken)`, `Task DisconnectAsync()`, `Task MoveAsync(MountAxis, MoveDirection, int rate, CancellationToken)`, `Task StopAsync(MountAxis, CancellationToken)`, `Task StopAllAsync()` (never throws), `Task StopTrackingAsync(CancellationToken)`, `Task<IReadOnlyDictionary<MountAxis,double>> PositionsAsync(CancellationToken)`, `Task GotoAsync(MountAxis, double position, CancellationToken)`, `Task<bool> IsSlewDoneAsync(MountAxis, CancellationToken)`, `Task PingAsync(CancellationToken)`; `sealed class MountEventStream<T>` (bounded, drop-oldest, capacity given, `Publish(T)`, `Complete()`, one reader at a time, `IAsyncEnumerable<T>` with cancellation) used for `Log` (capacity 500) and `ConnectionLost` (capacity 4); `interface IMountClock { double Now; Task SleepAsync(double seconds, CancellationToken) }`, `SystemMountClock` (monotonic, negative sleep = 0), `VirtualMountClock` (`SleepAsync` advances time exactly, yields, honours cancellation before and after; `Advance(double)`; thread-safe).

- [ ] **Step 1: Failing tests:** error message texts; `MountEventStream` keeps only the newest N when nobody reads, delivers in order, completes, a cancelled reader stops without losing later items for the next reader; `VirtualMountClock` sleeps advance by the exact amount, negative and NaN sleep treated as 0 (Swift `max(0, x)`; NaN follows `SwiftMath.Max`), cancelled sleep throws `OperationCanceledException`, concurrent sleeps add up.
- [ ] **Step 2-3:** run to see failure; implement. **Step 4: Run tests, commit** `Port the mount controller and clock`.

### Task 3: Simulated mount

**Files:** Create `SimulatedMount.cs`, `SimulatedMountTests.cs`, extend `AuxExport.swift` (area `aux/sim`), parity test.

**Interfaces:**
- Consumes: Task 2 interfaces, `SyntheticFrameSource.MoveStar(Point2)` (signature from plan 2), `SlewRate`, `MountAxis`.
- Produces: `SimulatedMount : IMountController` with the Swift constructor parameters (`pixelsPerArcsec = 0.25`, `azimuthAngle = 200°`, `altitudeAngle = 115°`, `clock`, `tickInterval = 0.02` or null, `Func<Point2, Task> moveStar`), `SyncAsync()`, and the test hooks `SimulateConnectionLossAsync`, `SetAnswering`, `SetGotoSpeed`, `FailNextConnects`. Motion is integrated on the clock exactly as Swift (`sync`), the goto takes the short way round at `gotoSpeed`.

- [ ] **Step 1: Failing tests:** each Swift behaviour (move then stop moves the star by speed × time on a virtual clock, goto short way round and stops at the target, `IsSlewDone`, `Positions` wrap into [0,1), not-connected throws, `FailNextConnects`, silent mode makes `Ping` time out and `Connect` fail, connection loss yields once and stops the motors, concurrent commands serialised). No real sleeps.
- [ ] **Step 2-3:** implement; the class serialises its state with a `SemaphoreSlim` and never awaits `moveStar` while holding it unless Swift's actor ordering requires it (document which, and why this cannot deadlock if `moveStar` calls back into the mount).
- [ ] **Step 4: Parity:** `exportSim` runs a scripted session on `VirtualMountClock` with `tickInterval = nil` and a recording `moveStar`; fixture = the commands and the star offsets and positions after each. C# replays the script and compares.
- [ ] **Step 5: Commit** `Port the simulated mount`.

### Task 4: AUX mount over TCP (Opus)

**Files:** Create `AuxMount.cs`, `FakeSkyPortal.cs` (test helper), `AuxMountTests.cs`.

**Interfaces:**
- Consumes: Tasks 1 and 2.
- Produces: `AuxMount : IMountController` with `AuxMount(string host = CelestronAux.DefaultHost, int port = CelestronAux.DefaultPort, Func<string,int,CancellationToken,Task<Stream>>? connector = null, double requestTimeout = 1.5, double connectTimeout = 6)`; default connector is `TcpClient` with `NoDelay`. The Swift `requireWiFi` (no cellular fallback) is not ported: the Windows app supplies a connector that binds to the Wi-Fi interface (plan 4); document this. `static byte[] PositionBytes(double fraction)` (internal, tested). One request on the bus at a time (FIFO queue); the reply must come from the addressed device with the same command and destination `App`; our own echoed packets are logged as `echo` and skipped; a timed-out request records a stale-reply key and the next matching reply is dropped; `Disconnect` fails the pending request with `NotConnected`; a read ending by itself yields `ConnectionLost("The SkyPortal connection closed.")` once and only for the current connection; heartbeat requests (`Ping`, `IsSlewDone`) are `quiet` (only errors logged). Version text per Swift (`"?"`, `"a.b"`, `"a.b.c"`).

- [ ] **Step 1: Failing tests** against `FakeSkyPortal` (a `TcpListener` on port 0 that speaks the AUX protocol: replies to `GetVersion`, `GetPosition`, `MoveSwitchCheck`, echoes our packets like the real module). Port `talksToFakeSkyPortal` and `connectFailsWhenNothingListens`; add: silent mount times out with the right `MountException`; a late reply after a timeout is dropped and does not answer the next request; two concurrent requests are serialised and each gets its own reply; a reply split across TCP chunks; garbage between packets; server closes mid-request (request fails `NotConnected`, `ConnectionLost` once); `Disconnect` during a pending request; reconnect after a drop (new parser, no stale state); `StopAll` after a failed connect does not throw; a connector that throws or hangs hits `connectTimeout`; cancellation of `ConnectAsync` closes the socket; sockets and tasks are disposed (no leaked reader task after `Disconnect`).
- [ ] **Step 2-3:** implement: one reader loop per connection feeding `AuxParser`; state guarded by one lock (never held across an await); requests via a `SemaphoreSlim`-style FIFO. **Step 4: Run tests three times** (flake check), commit `Port the AUX mount`.

### Task 5: Mount coordinator, connection and jogging (Opus)

**Files:** Create `MountCoordinator.cs`, `MountCoordinatorTests.cs`.

**Interfaces:**
- Consumes: everything above; `MountCalibration`, `MountState`, `JogDirection`, `SlewRate`, `RecenterPlanner`.
- Produces: `StarFix(Point2 Offset, int FrameWidth, int FrameHeight)` with `MinDimension` and `EdgeFraction`; `MountCoordinator` with nested `Tuning` (same defaults as Swift), `State`, `Calibration`, `Log`, `OnChange` (event), `Tuning`, constructor `(MountCalibration? calibration, Func<Task<StarFix?>> measureStar, Func<(double Zoom, CameraLens Lens)> optics, IMountClock? clock = null, TaskScheduler? scheduler = null)`, and in this task: `ConnectAsync(controller, simulated, stopTracking)`, `DisconnectAsync`, heartbeat, reconnect with generation guard, `SetTrackingAsync`, `ProbeAsync`, `Stop`, `SetJogRate`, `Jog`, `AxisMove`, `RefreshCalibrationState`, `SetCalibration`, `ClearCalibration`, `TransformCalibration`, `SetKeepCentered`, `IsAutomating`, `CanRecenter`. Threading contract (documented): all state is touched on one serial context, a private exclusive scheduler by default or the app's UI scheduler when given; public methods may be called from any thread and marshal onto it; `OnChange` is raised on it.

- [ ] **Step 1: Failing tests:** port from `MountAutomationTests`: `setCalibrationReplacesAndRefreshes`, `reconnectsAfterADrop`, `aReconnectFollowsTheCurrentObservingMode`, `givesUpReconnectingEventually`, `heartbeatNoticesASilentDrop`, the jog parts of `calibratesRecentersAndJogs` (dead-man stop on `VirtualMountClock.Advance`), plus the review-focus cases for connection and jog (controller throws on everything; connect fails → state `Failed` and controller disposed; drop during reconnect; jog stop reaches the mount when the move failed). Tests use `SimulatedMount` with a virtual clock and a `WaitFor(condition)` helper that advances virtual time and yields, with a generous real-time cap.
- [ ] **Step 2-3:** implement the first half. **Step 4: Run tests three times, commit** `Port the mount coordinator connection and jog`.

### Task 6: Coordinator automation, search and slew; docs and CI

**Files:** Modify `MountCoordinator.cs`, `MountCoordinatorTests.cs`, `CLAUDE.md`, `README.md` (only if it lists Windows status), `windows/Parity/README.md`, `AuxExport.swift`.

**Interfaces:**
- Produces: `Calibrate`, `Recenter`, `Observe(StarFix?, double? recenterBeyond = null)`, `AxisPositionsAsync`, `Slew(positions, name)`, internal static `SearchPlaces(StarFix, step, rings, nearEdge)`, `AutomationError` messages identical to Swift, `ActivityLog` entries ("Found the star at search step N", "Arrived at NAME").

- [ ] **Step 1: Failing tests:** port the rest of `MountTests.swift`: `calibratesRecentersAndJogs`, `recentersBeyondACallerThreshold`, `StarSearchTests` (all five), `StarSlewTests` (all three), `plannerCancelsOffset` family already in plan 2; add review-focus cases (no controller; `MeasureStar` null at every point; NaN/infinite offsets; zero-size frame; parallel responses give the "nearly the same direction" message; a drop during calibration and during a goto leaves no motor running and state `Reconnecting`; `Stop` during each automation ends with both axes stopped).
- [ ] **Step 2-3:** implement. **Step 4: Parity:** `exportAuxSearch` records `SearchPlaces` for several `StarFix`/step/rings/nearEdge combinations; `exportAuxCalibration` runs a scripted calibration + recenter on `SimulatedMount` with a deterministic star model on the virtual clock and records the resulting `MountCalibration` and the ordered command log; C# replays and compares (doubles by tolerance, command log exact).
- [ ] **Step 5: Docs:** `CLAUDE.md` parity line gains `aux` (Swift files `AUXPacket`, `MountCoordinator`, `SimulatedMount`, `AUXMount`, `MountClock`); README Windows paragraph if present. Run the exporter twice, `cd windows && dotnet test -c Release` three times, commit `Finish the Windows mount port`.
- [ ] **Step 6: Push the branch and dispatch CI** (controller): `git push -u origin feature/windows-mount`; `gh workflow run Windows|CI|Lint --ref feature/windows-mount`; re-run any job cancelled with no steps (macOS runner capacity); all three must pass. Open a PR against `main`.

---

## Self-review

- **Spec coverage:** this plan is the spec's "then the mount" step for `CelestronAUX`. By design not here: view models and WinUI (plan 4), UVC (plan 5), ZWO (plan 6), the Windows Wi-Fi-bound connector (plan 4), and recorded real-SkyPortal sessions (no hardware; the fake server stands in).
- **Types:** `IMountController`/`MountException`/`MountEventStream` (Task 2) are used by Tasks 3-6; `AuxPacket`/`AuxParser`/`PositionBytes` (Tasks 1, 4) by Task 4; `StarFix` is defined in Task 5 and used by Task 6.
- **Review Focus:** parser and packets (Task 1), request/reply and drops (Task 4), stop paths (Tasks 3, 5, 6), coordinator degenerate inputs (Tasks 5, 6), reconnect (Task 5).
- **Proportion:** six tasks for about 1,500 Swift lines; signatures, tests and fixture contents only.
