# Telescope Profiles Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Named telescope profiles, each holding its own screw calibrations, image orientation, real-camera settings and mount calibration; create, switch and delete them from Settings on the iPhone or a remote.

**Architecture:** A pure `ProfileStore` in `CollimationCore` owns the list and its rules. `LocalSession` keeps it in one UserDefaults key, migrates the old per-scope keys into a first profile, and writes every per-scope change into the active profile. Profiles reach remotes through `SessionState` / `RemoteCommand` like every other control.

**Tech Stack:** Swift 6, SwiftUI (iOS 18 / macOS 15), Swift Testing, XCTest UI tests, XcodeGen.

**Spec:** `docs/superpowers/specs/2026-12-07-setup-profiles-design.md`

## Global Constraints

- Branch `feature/telescope-profiles`; one commit for the feature at the end (CLAUDE.md: one feature per commit). Merge into `main` (`--no-ff -m "Merge feature/telescope-profiles"`) only when the user asks. Intermediate steps say "checkpoint" instead of committing.
- Migrated profile name: `My Telescope`. UserDefaults key: `setupProfiles`.
- Old keys removed after migration: `screwCalibrations`, `imageRotation`, `imageFlipHorizontal`, `imageFlipVertical`, `cameraSettings`, `mountCalibration`. `simulatedCameraSettings` stays.
- New `SessionState` fields have defaults; `RemoteLink.protocolVersion` goes 7 → 8.
- UI copy: section header `Telescope`, picker `Profile`, buttons `New Profile…` and `Delete "<name>"…`, footer `Calibrations, image orientation, camera and mount calibration are saved separately for each profile.`
- No real sleeps in package tests; mount tests use `VirtualMountClock`.

## Review Focus

1. Upgrading with existing calibrations, a rotated/flipped image and a mount calibration: everything appears unchanged in "My Telescope" → Task 3 test `migratesLegacyKeys`; an upgrade from a build older than image rotation (no `imageRotation` key) → Task 3 test `migratesPreRotationInstall`.
2. A name that is only spaces, or differs from an existing one only by case → rejected (Task 1 tests).
3. Switching while the simulated star is on: simulated camera settings stay untouched, only real-camera settings live in the profile → Task 3 Step 4 rule; checked by hand in Task 4 Step 4 (the UI test runs on the simulated star, so it would catch a leak only indirectly).
4. Deleting the active profile → first remaining becomes active and its setup loads (Task 1 test; Task 4 UI test deletes the active one).
5. Rotating the image after switching changes only the active profile's orientation and calibrations → Task 1 `activeSetterWritesBack` (store) and Task 4's UI test (rotation kept per profile).

---

### Task 1: ProfileStore in CollimationCore

**Files:**
- Create: `Packages/CollimationKit/Sources/CollimationCore/SetupProfiles.swift`
- Test: `Packages/CollimationKit/Tests/CollimationKitTests/SetupProfileTests.swift`

**Interfaces:**
- Produces:
  - `public struct SetupProfile: Codable, Sendable, Equatable, Identifiable` — `id: UUID`, `name: String`, `calibrations: [ScrewCalibration]`, `orientation: ImageOrientation`, `cameraSettings: CameraSettings`, `mountCalibration: MountCalibration?`; `init(id: UUID = UUID(), name: String, calibrations: [ScrewCalibration] = [], orientation: ImageOrientation = ImageOrientation(), cameraSettings: CameraSettings = .default, mountCalibration: MountCalibration? = nil)`.
  - `public struct ProfileSummary: Codable, Sendable, Equatable, Identifiable` — `id: UUID`, `name: String`.
  - `public enum ProfileError: Error, Equatable { case emptyName, duplicateName, lastProfile }` with `LocalizedError` messages: "Enter a name for the profile.", "A profile with that name already exists.", "The last profile can't be deleted."
  - `public struct ProfileStore: Codable, Sendable, Equatable` — `profiles: [SetupProfile]` (private(set)), `activeID: UUID` (private(set)); `init(first: SetupProfile)`; `var active: SetupProfile { get set }` (set replaces the profile with the active id); `var summaries: [ProfileSummary]`; `@discardableResult mutating func create(name: String) throws -> SetupProfile`; `mutating func select(_ id: UUID)`; `mutating func delete(_ id: UUID) throws`.

- [ ] **Step 1: Write the failing tests** in `SetupProfileTests.swift` (`struct SetupProfileTests`, `@testable import CollimationCore`):
  - `createTrimsNameStartsFreshAndBecomesActive`: store from a profile with a calibration and `ImageOrientation(rotation: .upsideDown)`; `create(name: "  Edge HD  ")` → `active.name == "Edge HD"`, `active.calibrations.isEmpty`, `active.orientation == ImageOrientation()`, `active.cameraSettings == .default`, `active.mountCalibration == nil`, `profiles.count == 2`.
  - `rejectsEmptyAndDuplicateNames`: `#expect(throws: ProfileError.emptyName) { try store.create(name: "   ") }`; with "My Telescope" present, `create(name: "my telescope")` throws `.duplicateName`; `profiles.count` unchanged.
  - `selectSwitchesAndIgnoresUnknownIDs`: create B, `select(a.id)` → `active.id == a.id`; `select(UUID())` → still `a.id`.
  - `deleteActiveFallsBackToFirstRemaining`: A, B, C; select C; `delete(C.id)` → `activeID == A.id`, count 2. Deleting non-active B keeps active.
  - `refusesToDeleteLastProfile`: single profile → throws `.lastProfile`.
  - `activeSetterWritesBack`: `store.active.orientation.flipVertical = true` → `profiles.first { $0.id == store.activeID }!.orientation.flipVertical`.
  - `roundTripsThroughJSON`: encode/decode a two-profile store → equal.

- [ ] **Step 2: Run** `cd Packages/CollimationKit && swift test --filter SetupProfileTests` — expect build failure (types missing).

- [ ] **Step 3: Implement** `SetupProfiles.swift` per the Interfaces block. Name comparison: trimmed, `caseInsensitiveCompare == .orderedSame`.

- [ ] **Step 4: Run** the same command — all pass.

- [ ] **Step 5: Checkpoint** (no commit).

### Task 2: Mount coordinator accepts a calibration

**Files:**
- Modify: `Packages/CollimationKit/Sources/CelestronAUX/MountCoordinator.swift` (next to `clearCalibration()`, ~line 395)
- Test: `Packages/CollimationKit/Tests/CollimationKitTests/MountTests.swift`

**Interfaces:**
- Produces: `public func setCalibration(_ calibration: MountCalibration?)` — stops any automation (`stop()`), replaces `calibration`, `refreshCalibrationState()`, `onChange?()`.

- [ ] **Step 1: Test** `setCalibrationReplacesAndRefreshes` in the existing mount test struct: coordinator built the way neighbouring tests build one; `setCalibration(c)` with a usable calibration for the current optics → `state.isCalibrated`, `calibration == c`, `onChange` called; `setCalibration(nil)` → `!state.isCalibrated`.
- [ ] **Step 2: Run** `swift test --filter MountTests` — fails (no member).
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** — passes.

### Task 3: Profiles in LocalSession, ControlSurface and the remote link

**Files:**
- Modify: `Packages/CollimationKit/Sources/RemoteLink/Messages.swift` (SessionState fields + init params `profiles: [ProfileSummary] = []`, `activeProfileID: UUID? = nil`; RemoteCommand cases `selectProfile(UUID)`, `createProfile(String)`, `deleteProfile(UUID)`)
- Modify: `Packages/CollimationKit/Sources/RemoteLink/RemoteLink.swift:16` (`protocolVersion = 8`)
- Modify: `Packages/CollimationKit/Sources/CollimationUI/ControlSurface.swift` (new `// MARK: Profiles`: `var profiles: [ProfileSummary] { get }`, `var activeProfileID: UUID? { get }`, `func selectProfile(_ id: UUID)`, `func createProfile(named name: String)`, `func deleteProfile(_ id: UUID)`)
- Modify: `Packages/CollimationKit/Sources/CollimationUI/RemoteSession.swift` (mirror the two values from state; the three functions send the commands; `perform` and `sessionState` map them)
- Create: `Packages/CollimationKit/Sources/CollimationCore/ProfilePersistence.swift` — loading, migration, saving
- Test: `Packages/CollimationKit/Tests/CollimationKitTests/ProfilePersistenceTests.swift`
- Modify: `CollimationBuddy/Session/LocalSession.swift` (init, `persistCalibrations`, `setImageOrientation`, `persistSettings`/`savedSettings`, `mountChanged`, new profile functions)
- Test: `Packages/CollimationKit/Tests/CollimationKitTests/RemoteLinkTests.swift`

**Interfaces:**
- Consumes: Task 1 types, Task 2 `setCalibration`.
- Produces: `public enum ProfilePersistence` in `CollimationCore`:
  - `public static func load(from defaults: UserDefaults) -> ProfileStore` — returns the stored `setupProfiles` store; otherwise builds "My Telescope" from the legacy keys (calibrations JSON array, rotation/flip values, `cameraSettings` JSON, `mountCalibration` JSON), saves it, removes the six legacy keys. When the legacy `imageRotation` key is absent it uses `ImageRotation.default` and turns the legacy calibrations and mount calibration with `rotated(by:)`, as `LocalSession.swift:130-139` does today.
  - `public static func save(_ store: ProfileStore, to defaults: UserDefaults)`.
  - Legacy key strings live here; `LocalSession.Keys` drops them.

- [ ] **Step 1: Tests**
  - RemoteLinkTests `profileStateAndCommandsRoundTrip`: SessionState with two summaries and `activeProfileID` round-trips JSON; each of the three commands round-trips.
  - `ProfilePersistenceTests` (new file): use `UserDefaults(suiteName: "test-\(UUID())")!`.
    - `migratesLegacyKeys`: legacy keys set (one calibration, rotation raw value of `.upsideDown`, flipHorizontal true, camera settings with `zoom: 2`, a mount calibration) → `load` gives one profile named "My Telescope" with those values; the six legacy keys are nil afterwards; `setupProfiles` is set.
    - `migratesPreRotationInstall`: legacy calibration and mount calibration but no `imageRotation` key → profile orientation is `ImageOrientation(rotation: .default)` and its calibration equals the legacy one `.rotated(by: .default)`.
    - `freshInstallGetsDefaultProfile`: empty defaults → one "My Telescope" with default orientation `ImageOrientation(rotation: .default)`, no calibrations.
    - `loadsSavedStoreUnchanged`: save a two-profile store, load → equal.
- [ ] **Step 2: Run** `swift test` — new tests fail to compile.
- [ ] **Step 3: Implement messages, protocol version, ControlSurface, RemoteSession, `ProfilePersistence`.** Run `swift test` — all pass.
- [ ] **Step 4: Wire LocalSession.**
  - Add `private(set) var profileStore: ProfileStore`; `profiles` = `profileStore.summaries`, `activeProfileID` = `profileStore.activeID`.
  - `init`: replace `LocalSession.swift:122-140` with `profileStore = ProfilePersistence.load(from: .standard)` and read calibrations, orientation and mount calibration from `profileStore.active`. Real-camera settings come from the profile, simulated ones from `simulatedCameraSettings` (`savedSettings(simulated:)` changes accordingly).
  - Every write of a per-scope value goes through one helper `private func updateActiveProfile(_ change: (inout SetupProfile) -> Void)` that mutates `profileStore.active` and calls `ProfilePersistence.save`. Used by `persistCalibrations`, `setImageOrientation`, `persistSettings` (only when `!usesSimulatedStar`; simulated still writes its own key), `mountChanged`.
  - `func selectProfile(_ id:)` / `createProfile(named:)` / `deleteProfile(_:)`: perform the store operation (catch `ProfileError` → `statusMessage = error.localizedDescription`); if `activeID` changed, call `private func loadActiveProfile()`: `calibrator = nil`; `coordinator.stop()`; `calibrations` from profile; `imageOrientation` from profile; `coordinator.setCalibration(profile.mountCalibration)`; `lastSavedMountCalibration` = same; if `!usesSimulatedStar` `setCameraSettings(profile.cameraSettings)`; reset estimator/estimate/detector/focus/seeing; `guidance = makeGuidance()`; `publishState()`. Save after.
  - `sessionState` in `RemoteSession.swift`'s `ControlSurface` extension passes `profiles` and `activeProfileID`.
  - LocalSession has no unit tests in this project; it is exercised by Task 4's UI test.
- [ ] **Step 5: Build** `xcodebuild -project CollimationBuddy.xcodeproj -scheme CollimationBuddy -destination 'generic/platform=iOS Simulator' build` and the same for `CollimationBuddyMac` with `'platform=macOS'` — both `** BUILD SUCCEEDED **`.

### Task 4: Settings UI, help, UI test

**Files:**
- Modify: `Packages/CollimationKit/Sources/CollimationUI/SettingsPanel.swift` (new first `Section`)
- Modify: `Packages/CollimationKit/Sources/CollimationUI/HelpView.swift` (new topic after "Calibrating the Screws")
- Test: `CollimationBuddyUITests/ProfilesUITests.swift`

**Interfaces:**
- Consumes: Task 3 `ControlSurface` profile members.

- [ ] **Step 1: UI test** `testCreateSwitchAndDeleteProfiles` (launch args as SettingsUITests plus `-appRole scopeCamera`): open Settings; `Picker` "Profile" shows "My Telescope"; tap `Rotate` (the existing orientation row) once and note its value; tap `New Profile…`, type "Edge HD", tap `Create` → picker shows "Edge HD" and the rotation value is back to the default; select "My Telescope" in the picker → rotation value is the noted one; select "Edge HD", tap `Delete "Edge HD"…`, confirm `Delete` → picker shows "My Telescope" and no Delete button is present. Check the existing orientation row's accessibility label in `SettingsPanel.swift:196-203` and query it the same way.
- [ ] **Step 2: Implement the section** with the copy from Global Constraints: a `Picker("Profile", selection:)` over `surface.profiles` bound through `selectProfile`; `New Profile…` presents `.alert("New Profile", isPresented:)` with a `TextField("Name", …)`, `Cancel`, and `Create` (disabled when the trimmed name is empty or matches an existing name ignoring case) calling `createProfile(named:)`; `Delete "\(active name)"…` shown when `profiles.count > 1`, role `.destructive`, through `.confirmationDialog` with message "Its calibrations will be lost." and a destructive `Delete` button.
- [ ] **Step 3: Help topic** `HelpTopic(title: "Telescope Profiles", systemImage: "binoculars", paragraphs: [...])`, in the existing instruction style: when to make a profile (starting to use a different telescope), how (Settings › Telescope › New Profile…, then calibrate), switching back with the Profile picker, deleting, and that calibrations, orientation, camera and mount calibration are kept per profile.
- [ ] **Step 4: Verify**
  - `cd Packages/CollimationKit && swift test` — all pass.
  - `xcodebuild test -project CollimationBuddy.xcodeproj -scheme CollimationBuddy -destination 'platform=iOS Simulator,name=iPhone 17' -only-testing:CollimationBuddyUITests/ProfilesUITests -only-testing:CollimationBuddyUITests/SettingsUITests -only-testing:CollimationBuddyUITests/GuidanceFlowUITests` — `** TEST SUCCEEDED **`.
  - Mac build succeeds.
  - By hand in the Simulator: with the simulated star on, change exposure, create and switch profiles → the simulated exposure is unchanged.
- [ ] **Step 5: Commit** (on `feature/telescope-profiles`; run `xcodegen generate` first so `ProfilesUITests.swift` is in the project)

```bash
git add -A Packages CollimationBuddy CollimationBuddyUITests CollimationBuddy.xcodeproj docs/superpowers
git commit -m "Keep a setup profile for each telescope"   # + Co-Authored-By line
```
