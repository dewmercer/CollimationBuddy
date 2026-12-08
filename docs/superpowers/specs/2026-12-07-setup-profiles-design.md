# Telescope profiles — design

## Why

Calibrations, image orientation, camera settings and the mount calibration all belong to one
telescope. Today the app keeps a single global copy, so starting to use another scope means
throwing away (and later redoing) the first scope's setup. Profiles keep one named setup per
telescope. Switching is occasional — done in Settings when starting to use a different scope —
not something done mid-session.

## Goals

- Create a profile with a name the user chooses.
- Switch back to a previously defined profile, getting its setup back exactly.
- Delete a profile.
- Works from the scope-camera iPhone and from a remote (iPad, Mac, iPhone).

## Non-goals

- Renaming or duplicating profiles (can be added later).
- Quick switching from the main screen.
- Syncing profiles between devices (they live on the scope-camera iPhone, like the setup does today).

## Anti-goals

- Losing the existing setup on upgrade: the current setup must become the first profile.
- A switch that leaves a mix of two scopes' data.

## What a profile holds

| In a profile | Stays global |
|---|---|
| Screw calibrations (Coarse and Fine) | Tolerance, jog rate, sound cues, voice options |
| Image orientation (rotation, flips) | Observing mode, auto exposure, auto recenter |
| Real-camera settings (lens, zoom, exposure, ISO) | Simulated-star camera settings |
| Mount calibration | Bluetooth / pairing, star-guide altitudes |

## Approaches

1. **Profiles as one saved list (chosen).** A `SetupProfile` value type in `CollimationCore`
   (id, name, calibrations, orientation, camera settings, mount calibration) and a
   `ProfileStore` holding the list plus the active id, saved as one JSON blob. `LocalSession`
   reads from the active profile and writes every change back into it. Testable in the
   package; new per-scope fields are added in one place; a switch is a single write.
2. **Swap the existing per-key settings** in and out of named snapshots. Smaller diff, but every
   future setting must remember to join the swap, and an interrupted switch could mix scopes.
   Rejected for that reason.

## Design

### Core (`CollimationCore/SetupProfiles.swift`, Swift Testing tests)

- `SetupProfile: Codable, Identifiable, Equatable` — `id: UUID`, `name`, `calibrations:
  [ScrewCalibration]`, `orientation: ImageOrientation`, `cameraSettings: CameraSettings`,
  `mountCalibration: MountCalibration?` (all four types are already `Codable` in
  `CollimationCore`). New fields must be optional or have decode defaults.
- `ProfileStore: Codable, Equatable` — `profiles: [SetupProfile]`, `activeID: UUID`, and pure
  operations:
  - `create(name:) throws -> SetupProfile` — trims whitespace; rejects an empty name or one that
    matches an existing name ignoring case; the new profile starts fresh (no calibrations, no
    mount calibration, default orientation, default camera settings) and becomes active.
  - `select(id)` — makes it active (no-op for an unknown id).
  - `delete(id) throws` — refuses to delete the last profile; deleting the active profile makes
    the first remaining one active.
  - `active` (get/set) for reading and writing back the active profile.
- `ProfileSummary: Codable, Sendable, Equatable` — `id`, `name`, for the remote.

### Storage and migration (`LocalSession`)

- One UserDefaults key, `setupProfiles`, holding the encoded `ProfileStore`.
- First launch with profiles: build a profile named **"My Telescope"** from the existing
  calibrations, orientation, real-camera settings and mount calibration (after the existing
  first-launch rotation migration has run), save it, and remove the old per-scope keys
  (`screwCalibrations`, `imageRotation`, `imageFlipHorizontal`, `imageFlipVertical`,
  `cameraSettings`, `mountCalibration`).
- Every place that persisted one of those keys writes into the active profile instead.
  `simulatedCameraSettings` stays its own key.

### Switching (`LocalSession.selectProfile/createProfile/deleteProfile`)

On any change of active profile: cancel the screw-calibration wizard, stop mount motion and
automation (the connection stays), load the profile's calibrations, orientation and mount
calibration (`coordinator` gets the new calibration), apply its camera settings when the real
camera is in use, reset the estimator, collimated detector, focus and seeing, rebuild guidance,
and publish state.

### Remote

- `SessionState`: `profiles: [ProfileSummary] = []`, `activeProfileID: UUID? = nil`.
- `ClientMessage`: `selectProfile(UUID)`, `createProfile(String)`, `deleteProfile(UUID)`.
- `RemoteLink.protocolVersion` 7 → 8 (old hosts cannot decode the new commands).
- `ControlSurface` gains `profiles`, `activeProfileID` and the three functions; `RemoteSession`
  sends the commands. A rejected create on the iPhone shows in `statusMessage`.

### UI (`SettingsPanel`, shared iOS/macOS)

A **Telescope** section at the top of Settings:

```
Telescope
  Profile                      [ My Telescope ▾ ]
  New Profile…
  Delete "My Telescope"…       (hidden when only one profile)
  Calibrations, image orientation, camera and mount calibration
  are saved separately for each profile.
```

- **New Profile…** asks for a name in an alert with a text field; Create is disabled while the
  name is empty or already used.
- **Delete** asks for confirmation ("Its calibrations will be lost").
- `HelpView`: add a "Telescope profiles" topic in the existing instruction style.

### Tests

- Package: create/select/delete rules, name validation, last-profile guard, Codable round trip
  including decoding a profile missing future optional fields.
- UI test (iPhone, simulated star): create a profile, see calibration cleared, switch back,
  see it calibrated again, delete the new profile.

## Calls made by Claude (check these)

- Default name for the migrated profile: "My Telescope".
- New profiles start fresh rather than copying the current one.
- Duplicate names are rejected (ignoring case).
- Deleting the active profile is allowed and switches to the first remaining one.
- Switching keeps the mount connection but stops any motion.
- Protocol version bump to 8.
