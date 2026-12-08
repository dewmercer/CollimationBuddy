# Collimation History Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Log each collimation session per telescope profile (on-arrival reading, Collimated reading, before/after pictures) and show it in a History screen on the iPhone and remotes.

**Architecture:** A pure `SessionLogger` decides when a reading becomes an entry; a file-backed `HistoryStore` keeps entries and JPEG thumbnails; both live in `CollimationCore` and are unit-tested. `LocalSession` feeds the logger every frame and writes to the store. Remotes fetch the list and pictures with request commands; the host broadcasts the replies and each `RemoteSession` resumes only the request it is waiting for.

**Tech Stack:** Swift 6, SwiftUI, Swift Charts, Swift Testing, XCTest UI tests.

**Spec:** `docs/superpowers/specs/2026-12-07-session-history-design.md`

## Global Constraints

- Branch `feature/session-history`; one commit for the feature at the end (CLAUDE.md). Merge/push only when the user asks.
- Steady reading: `estimate.sampleCount >= 10 && estimate.confidence >= 0.35`.
- No logging when the simulated star is on, the screw-calibration wizard runs, or the mount is not idle.
- Storage: `Application Support/History/history.json`, `<id>-before.jpg`, `<id>-after.jpg`; thumbnails longer side 480 px, JPEG quality 0.7.
- `RemoteLink.protocolVersion` 8 → 9. `SessionState.historyRevision: Int = 0`.
- Remote request timeout 5 s (empty list / nil picture).
- Copy: row title `History`; empty state `No sessions yet. Each time you collimate this telescope, the app records how far off it was when you started.`; profile delete message `Its calibrations and history will be lost.`; row status `✓ <n> min` or `not collimated`.
- Chart: Coarse `before.error` by date, hidden with fewer than two Coarse entries.

## Review Focus

1. App killed mid-session: the entry with only "before" must already be on disk → Task 2 test `entryWithoutAfterSurvivesReload`.
2. A second remote (or the iPhone's own screen) receiving a history reply it did not ask for must ignore it → Task 3 test `ignoresRepliesForOtherRequests`.
3. Collimated reached in the very frame that first becomes steady → both before and after recorded once → Task 1 test `steadyAndCollimatedInOneFrame`.
4. Deleting a profile removes its entries and pictures but not other profiles' → Task 2 test `deleteAllForProfileKeepsOthers`.
5. Switching profile mid-session: the next entry belongs to the new profile and the old entry gets no "after" from the new scope → Task 1 test `newSessionAfterProfileChange`.

---

### Task 1: SessionLogger and entry types

**Files:**
- Create: `Packages/CollimationKit/Sources/CollimationCore/SessionLog.swift`
- Test: `Packages/CollimationKit/Tests/CollimationKitTests/SessionLoggerTests.swift`

**Interfaces:**
- Produces:
  - `public struct LoggedReading: Codable, Sendable, Equatable` — `mode: AnalysisMode`, `error: Double`, `seeing: SeeingRating?`; memberwise public init.
  - `public struct SessionLogEntry: Codable, Sendable, Equatable, Identifiable` — fields exactly as the spec table (`id`, `profileID`, `started`, `before`, `after`, `collimatedAt`, `hasBeforePicture`, `hasAfterPicture`); public init with `id: UUID = UUID()`, `after = nil`, `collimatedAt = nil`, picture flags `false`.
  - `public struct SessionLogger: Sendable` with
    - `public enum Action: Equatable { case began(SessionLogEntry), collimated(SessionLogEntry) }`
    - `public mutating func startSession(profileID: UUID)`
    - `public mutating func endSession()`
    - `public mutating func observe(estimate: RollingEstimator.Estimate?, seeing: SeeingRating?, becameCollimated: Bool, canLog: Bool, now: Date) -> [Action]`
    - Rules: no actions without a started session or when `!canLog`; `.began` once per session on the first steady estimate; `.collimated` once per session, only after `.began` (in the same call is allowed, `.began` first), with `after = LoggedReading(estimate…, seeing)` and `collimatedAt = now`.

- [ ] **Step 1: Tests** (`struct SessionLoggerTests`; helper `est(error:samples:confidence:mode:)` building an `Estimate` with `vector: Point2(0,0)`, `radius: 80`):
  - `noEntryWithoutSteadyReading`: samples 9 or confidence 0.3 → `[]`.
  - `beginsOnceOnFirstSteadyReading`: first steady call → one `.began` with `before.error == 0.095`, `before.seeing == .fair`, `profileID` as started, `started == now`; second steady call → `[]`.
  - `skipsWhenCannotLog`: `canLog: false` with steady estimate → `[]`; then `canLog: true` → `.began`.
  - `collimatedOnlyOnceAfterBegin`: `becameCollimated: true` before any steady reading with an unsteady estimate → `[]`; after `.began`, `becameCollimated: true` → `.collimated` whose entry has same `id`, `after?.error` equal to that estimate's, `collimatedAt == now`; again → `[]`.
  - `steadyAndCollimatedInOneFrame`: fresh session, steady + `becameCollimated: true` → `[.began(e), .collimated(e2)]` with `e.id == e2.id`.
  - `newSessionAfterProfileChange`: began in profile A; `startSession(B)`; `becameCollimated: true` with unsteady estimate → `[]`; steady → `.began` with `profileID == B`.
  - `nothingAfterEndSession`: `endSession()` then steady → `[]`.
- [ ] **Step 2: Run** `cd Packages/CollimationKit && swift test --filter SessionLoggerTests` → compile failure (types missing).
- [ ] **Step 3: Implement** `SessionLog.swift`.
- [ ] **Step 4: Run** → pass.

### Task 2: HistoryStore

**Files:**
- Create: `Packages/CollimationKit/Sources/CollimationCore/HistoryStore.swift`
- Test: `Packages/CollimationKit/Tests/CollimationKitTests/HistoryStoreTests.swift`

**Interfaces:**
- Consumes: `SessionLogEntry` (Task 1).
- Produces: `public final class HistoryStore: @unchecked Sendable` (used only on the main actor by `LocalSession`)
  - `public init(directory: URL)` — creates the directory if needed, loads `history.json` if present.
  - `public static func standard() -> HistoryStore` — `Application Support/History`.
  - `public func entries(for profileID: UUID) -> [SessionLogEntry]` — newest `started` first.
  - `public func save(_ entry: SessionLogEntry)` — insert or replace by id; writes `history.json`.
  - `public func setPicture(_ jpeg: Data, for id: UUID, after: Bool)` — writes `<id>-before.jpg`/`<id>-after.jpg`, sets the matching flag, saves.
  - `public func picture(for id: UUID, after: Bool) -> Data?`
  - `public func delete(_ id: UUID)` — entry and both pictures.
  - `public func deleteAll(profileID: UUID)`

- [ ] **Step 1: Tests** (temp directory per test under `FileManager.default.temporaryDirectory`):
  - `savesAndReloadsNewestFirst`: two entries (older, newer) → a new `HistoryStore` on the same directory returns `[newer, older]`.
  - `entryWithoutAfterSurvivesReload`: save an entry with `after == nil` → reload equal.
  - `picturesSetFlagsAndReadBack`: `setPicture(Data([1,2,3]), after: false)` → `picture(... after: false) == Data([1,2,3])`, entry `hasBeforePicture`, `picture(after: true) == nil`.
  - `deleteRemovesPictures`: after delete, entries empty and the `.jpg` file no longer exists.
  - `deleteAllForProfileKeepsOthers`: entries for A and B → `deleteAll(profileID: A)` → A empty, B unchanged.
- [ ] **Step 2: Run** `swift test --filter HistoryStoreTests` → compile failure.
- [ ] **Step 3: Implement.** JSON with `.iso8601` date strategy not required; default `JSONEncoder` is fine as long as reload round-trips.
- [ ] **Step 4: Run** → pass.

### Task 3: Remote link and ControlSurface

**Files:**
- Modify: `Packages/CollimationKit/Sources/RemoteLink/Messages.swift` — `SessionState.historyRevision: Int` (init param `historyRevision: Int = 0`); `RemoteCommand` cases `requestHistory(profileID: UUID)`, `requestHistoryPicture(entryID: UUID, after: Bool)`, `deleteHistoryEntry(UUID)`; `HostMessage` cases `history(profileID: UUID, entries: [SessionLogEntry])`, `historyPicture(entryID: UUID, after: Bool, jpeg: Data?)`.
- Modify: `Packages/CollimationKit/Sources/RemoteLink/RemoteLink.swift` — `protocolVersion = 9`.
- Modify: `Packages/CollimationKit/Sources/RemoteLink/RemoteHost.swift` — `public func broadcast(_ message: HostMessage)` to every greeted peer (reuse `send(_:to:)`).
- Modify: `Packages/CollimationKit/Sources/RemoteLink/RemoteClient.swift` — `Event` cases `history(UUID, [SessionLogEntry])`, `historyPicture(UUID, Bool, Data?)`, yielded from the new host messages.
- Modify: `Packages/CollimationKit/Sources/CollimationUI/ControlSurface.swift` — new `// MARK: History`: `var historyRevision: Int { get }`, `func history(for profileID: UUID) async -> [SessionLogEntry]`, `func historyPicture(_ entryID: UUID, after: Bool) async -> Data?`, `func deleteHistoryEntry(_ id: UUID)`.
- Modify: `Packages/CollimationKit/Sources/CollimationUI/RemoteSession.swift`; extract the waiting logic into `Packages/CollimationKit/Sources/CollimationUI/PendingReplies.swift`.
- Test: `RemoteLinkTests.swift`, new `PendingRepliesTests.swift`.

**Interfaces:**
- Produces: `@MainActor final class PendingReplies<Key: Hashable, Value>` — `func wait(for key: Key, timeout: Duration, default: Value) async -> Value`; `func resolve(_ key: Key, with value: Value)` (no-op when nobody waits for `key`). `RemoteSession` uses one for history (key `UUID` profile id) and one for pictures (key `PictureKey(entryID: UUID, after: Bool)`, Hashable).
- `ControlSurface.perform` maps `requestHistory`/`requestHistoryPicture` to nothing (the host answers them in `LocalSession`, Task 4) and `deleteHistoryEntry` to `deleteHistoryEntry(_:)`. `sessionState` passes `historyRevision`.

- [ ] **Step 1: Tests**
  - RemoteLinkTests `historyMessagesRoundTrip`: the three commands, both host messages (one entry with before and after, a picture with `Data([1,2])` and one with `nil`), and a `SessionState` with `historyRevision: 3` round-trip through JSON.
  - PendingRepliesTests (`@MainActor`):
    - `resolvesTheMatchingWait`: start `wait(for: a, timeout: .seconds(5), default: 0)` in a Task, `resolve(a, with: 7)` → 7.
    - `ignoresRepliesForOtherRequests`: waiting on `a`, `resolve(b, with: 7)` then `resolve(a, with: 8)` → 8.
    - `timesOutToDefault`: `wait(for: a, timeout: .milliseconds(50), default: -1)` with no resolve → -1. (Real 50 ms wait; this is not a mount test, so `VirtualMountClock` does not apply.)
- [ ] **Step 2: Run** `swift test --filter 'historyMessagesRoundTrip|PendingRepliesTests'` → compile failure.
- [ ] **Step 3: Implement** messages, version, host broadcast, client events, `PendingReplies`, `ControlSurface` members, `RemoteSession` (mirror `historyRevision`; `history(for:)` sends `.requestHistory` then waits; `historyPicture` likewise; `deleteHistoryEntry` sends the command; client events resolve the waits).
- [ ] **Step 4: Run** `swift test` → all pass.

### Task 4: Logging in LocalSession

**Files:**
- Modify: `CollimationBuddy/Session/LocalSession.swift`

**Interfaces:**
- Consumes: Tasks 1–3.

- [ ] **Step 1: Wire it** (no unit tests exist for `LocalSession`; behaviour is covered by Task 1/2 tests and checked by hand in Step 3):
  - Properties: `@ObservationIgnored private let history = HistoryStore.standard()`, `@ObservationIgnored private var logger = SessionLogger()`, `private(set) var historyRevision = 0`.
  - `activate()` → `logger.startSession(profileID: profileStore.activeID)`; `deactivate()` → `logger.endSession()`; `loadActiveProfile()` → `logger.startSession(profileID: profileStore.activeID)`.
  - In `updateGuidance()`, after `detector.update` (capture its `became`; pass `false` while calibrating): `logger.observe(estimate: estimate, seeing: seeing?.rating, becameCollimated: became, canLog: !usesSimulatedStar && calibrator == nil && mount.activity == .idle, now: Date())`. For each action: `history.save(entry)`; picture from `latestImage` via `ImageCodec.encodeJPEG(image, quality: 0.7, maxDimension: 480)` → `history.setPicture(_, for:, after:)` (`after: false` for `.began`, `true` for `.collimated`); `historyRevision += 1`.
  - Note: `seeing` is updated in `process` before `updateGuidance()` runs, so the rating is current.
  - `history(for:)`, `historyPicture(_:after:)` read the store; `deleteHistoryEntry` deletes and bumps the revision; `deleteProfile` also calls `history.deleteAll(profileID:)` for the deleted id and bumps the revision.
  - Host requests: in the remote event loop, before `perform(command)`, handle `.requestHistory(let id)` → `remoteHost?.broadcast(.history(profileID: id, entries: history.entries(for: id)))` and `.requestHistoryPicture(let id, let after)` → `broadcast(.historyPicture(entryID: id, after: after, jpeg: history.picture(for: id, after: after)))`.
  - `publishState()` path: `sessionState` already passes `historyRevision` (Task 3).
- [ ] **Step 2: Build** iOS (`generic/platform=iOS Simulator`) and Mac (`platform=macOS`) → `** BUILD SUCCEEDED **` for both.
- [ ] **Step 3: Check by hand on the simulator is impossible (simulated star isn't logged)**; instead confirm in the device install after Task 5 (noted in the final message).

### Task 5: History screen, help, UI test

**Files:**
- Create: `Packages/CollimationKit/Sources/CollimationUI/HistoryView.swift` (`HistoryView(profileID:profileName:)` list + chart, `HistoryEntryView` detail)
- Modify: `Packages/CollimationKit/Sources/CollimationUI/SettingsPanel.swift` (History row in the Telescope section; delete-confirmation message copy)
- Modify: `Packages/CollimationKit/Sources/CollimationUI/HelpView.swift` (topic "History" after "Telescope Profiles")
- Test: `CollimationBuddyUITests/HistoryUITests.swift`

**Interfaces:**
- Consumes: `ControlSurface` history members (Task 3).

- [ ] **Step 1: UI test** `testHistoryShowsEmptyState` (launch args as ProfilesUITests): open Settings, tap `History`, expect a static text beginning `No sessions yet.`; navigation bar titled `History`.
- [ ] **Step 2: Run** `xcodegen generate` then `xcodebuild test … -only-testing:CollimationBuddyUITests/HistoryUITests` → fails (no History row).
- [ ] **Step 3: Implement.**
  - Row: `NavigationLink { HistoryView(...) } label: { Label("History", systemImage: "clock.arrow.circlepath") }` under the Profile picker. Check first that every place `SettingsPanel` is shown sits in a `NavigationStack` (iPhone sheet, remote sheet, iPad/Mac sidebar); where one does not, wrap it — a NavigationLink outside a stack does nothing.
  - `HistoryView`: `.task(id: surface.historyRevision)` reloads `await surface.history(for:)`; `List` with the chart section (Swift Charts `LineMark` + `PointMark`, x = `started`, y = `before.error * 100`, y axis label `%`) and rows per Global Constraints copy (date `.abbreviated` date style; errors `String(format: "%.1f%%", error * 100)`; mode `Coarse`/`Fine`; seeing `Seeing <rating rawValue>`); `.onDelete` → `deleteHistoryEntry`; empty state text from Global Constraints; title `History`.
  - `HistoryEntryView`: loads each picture with `await surface.historyPicture`, decodes with `UIImage(data:)` / `NSImage(data:)` (platform `#if`), shows them side by side labelled `Before` / `After` with the readings beneath.
- [ ] **Step 4: Help topic** `HelpTopic(title: "History", systemImage: "clock.arrow.circlepath", paragraphs: [...])`: the app records how far off the telescope was when you started (first steady reading) and the reading when it reached Collimated, with a picture of each; open it in Settings › Telescope › History; the chart shows how the starting error changes between sessions, so you can see how fast the telescope drifts; compare entries with similar seeing; swipe to delete a bad entry; the simulated star is not recorded.
- [ ] **Step 5: Verify**
  - `cd Packages/CollimationKit && swift test` → all pass.
  - `xcodebuild test -project CollimationBuddy.xcodeproj -scheme CollimationBuddy -destination 'platform=iOS Simulator,name=iPhone 17'` (whole UI suite; HistoryUITests, ProfilesUITests and SettingsUITests touch the Telescope section) → `** TEST SUCCEEDED **`.
  - Mac build succeeds.
- [ ] **Step 6: Commit** on `feature/session-history` (`xcodegen generate` first): `git commit -m "Keep a history of collimation sessions"` + Co-Authored-By line.
