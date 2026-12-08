# Collimation history — design

## Why

To see how a telescope drifts out of collimation over time. The number that matters is how far
off the scope was **on arrival**, before any screw was turned, read alongside the seeing (bad air
makes a scope look worse). How the session ended is secondary; before/after pictures are a visual
record of each entry, not something to export.

## Goals

- Every collimation session on a real telescope leaves an entry, with no extra taps.
- Entries are per telescope profile and listed newest first, with a simple chart of the
  on-arrival error over time.
- Each entry has a "before" and (if reached) "after" picture of the star.
- The history can be read, and bad entries deleted, on the iPhone and on a remote.

## Non-goals

- Exporting or sharing entries or pictures.
- Editing entries, notes, or logging the screws turned.
- Syncing history between devices other than through the remote link.

## Anti-goals

- Making the state the iPhone sends many times a second bigger by more than a counter.
- Logging the simulated star.

## Approaches

1. **Own store on the iPhone; remotes fetch on demand (chosen).** A JSON log plus JPEG
   thumbnails in Application Support on the scope-camera iPhone. Remotes request the list when
   the History screen opens and pictures when an entry opens; the live state only carries a
   revision number so an open History screen refreshes.
2. **iPhone only.** Simpler, no protocol change, but the history couldn't be read on the iPad or
   Mac where it is comfortable to read. Rejected.
3. **Inside each profile, sent with the live state.** Rejected: every camera-setting save and
   every state update would carry the whole history.

## What an entry records

`SessionLogEntry` (CollimationCore, Codable):

| Field | Meaning |
|---|---|
| `id: UUID` | |
| `profileID: UUID` | telescope profile it belongs to |
| `started: Date` | time of the "before" reading |
| `before: LoggedReading` | mode, error (fraction, as shown: 0.095 = 9.5%), seeing rating (optional) |
| `after: LoggedReading?` | reading when Collimated was reached; nil if never reached |
| `collimatedAt: Date?` | when Collimated was reached |
| `hasBeforePicture`, `hasAfterPicture: Bool` | thumbnails on disk |

`LoggedReading` = `mode: AnalysisMode`, `error: Double`, `seeing: SeeingRating?`.

## Capture rules (LocalSession, via a pure `SessionLogger` in CollimationCore)

- **A session** starts when the scope camera starts (activate) or the active profile changes, and
  ends when the scope camera stops (deactivate, background) or the profile changes.
- Nothing is logged while the simulated star is on, while the screw-calibration wizard runs, or
  while the mount is moving.
- **Before:** the first *steady* reading of the session: an estimate with at least 10 samples and
  confidence ≥ 0.35 (the same bar calibration uses). Its error, mode and the current seeing rating
  become `before`; the current (oriented) frame becomes the before picture. The entry is saved at
  once, so it survives a crash or the app being closed.
- **After:** the first time the scope becomes Collimated in that session, the current reading
  becomes `after`, `collimatedAt` is set and the after picture is saved. Later Collimated events
  in the same session don't change it.
- A session that never gets a steady reading leaves no entry.

## Storage

- `Application Support/History/history.json` — `[SessionLogEntry]`, written whole on each change.
- `Application Support/History/<id>-before.jpg`, `<id>-after.jpg` — the frame scaled so its longer
  side is 480 px, JPEG quality 0.7 (~20–40 KB).
- Deleting an entry deletes its pictures. Deleting a profile deletes its entries; the profile
  delete confirmation says "Its calibrations and history will be lost."
- No retention limit (one entry per night is tiny).

## Remote link (protocol 8 → 9)

- `SessionState.historyRevision: Int = 0` — bumped on every history change.
- `RemoteCommand.requestHistory(profileID: UUID)` → `HostMessage.history(profileID: UUID, entries: [SessionLogEntry])`.
- `RemoteCommand.requestHistoryPicture(entryID: UUID, after: Bool)` →
  `HostMessage.historyPicture(entryID: UUID, after: Bool, jpeg: Data?)`.
- `RemoteCommand.deleteHistoryEntry(UUID)`.
- `ControlSurface`: `historyRevision`, `func history(for profileID: UUID) async -> [SessionLogEntry]`,
  `func historyPicture(_ entryID: UUID, after: Bool) async -> Data?`,
  `func deleteHistoryEntry(_ id: UUID)`. LocalSession answers from disk; RemoteSession sends the
  request and resumes when the matching reply arrives (nil / empty after 5 s).

## UI (CollimationUI, shared)

Settings › Telescope gets a **History** row (navigation link) under the Profile picker.

```
History — Edge HD
  [chart: on-arrival error, Coarse readings, by date]
  7 Dec 2026   Coarse 9.5% → 0.8%   Seeing fair   ✓ 12 min
  2 Nov 2026   Coarse 3.1%          Seeing good   not collimated
  (swipe to delete)
```

- Rows: date, `before` mode and error, `→ after` error when present, seeing, and either
  "✓ <minutes>" (started → collimatedAt) or "not collimated".
- The chart (Swift Charts) plots `before.error` for Coarse entries only (Fine errors are on a
  different scale); hidden with fewer than two Coarse entries.
- Tapping a row opens a detail view: the two pictures side by side (or one), with the readings.
- Empty state: "No sessions yet. Each time you collimate this telescope, the app records how far
  off it was when you started."
- HelpView: a "History" topic in the existing style.

## Tests

- `SessionLogger` (pure): before only after a steady reading; skipped for simulated star, during
  calibration and mount motion; after only on the first Collimated; new session after profile
  change; no entry without a steady reading.
- History store: save/load round trip, delete removes pictures, delete-by-profile.
- Messages round trip; protocol version 9.
- UI test (iPhone, simulated star cannot log): History screen opens, shows the empty state.
  Logging itself is covered by the `SessionLogger` tests, because the simulated star is excluded.

## Calls made by Claude (check these)

- The "steady" bar reuses calibration's (10 samples, confidence 0.35).
- Simulated-star sessions are not logged, which also means the UI test can only see the empty state.
- Chart shows Coarse readings only.
- Deleting a profile deletes its history.
- Thumbnails 480 px; no retention limit.
- The before picture is the whole (oriented) frame, not a crop around the star.
