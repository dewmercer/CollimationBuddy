# Reading Collimation Buddy's calibrations in another app

Collimation Buddy keeps a copy of its telescope calibrations in an App Group, a folder that only apps signed by the same developer team can open. Another app on the same iPhone, iPad or Mac can read it. The sharing goes one way: Collimation Buddy writes the file and never reads it back, so other apps must not change it.

The file is on the device that is the **scope camera**. Remotes don't have it, and it isn't synced between devices.

## Setting up the other app

1. Sign the app with the same team, and add the **App Groups** capability with `group.org.davemercer.telescope`. On a Mac, also set the build setting `REGISTER_APP_GROUPS` to `YES`.
2. Copy [`SharedCalibrations.swift`](../Packages/CollimationKit/Sources/CollimationCore/SharedCalibrations.swift) into the app. It needs only Foundation.
3. Read the file:

```swift
if let file = SharedCalibrations.file(), FileManager.default.fileExists(atPath: file.path) {
    let shared = try SharedCalibrations.read(from: file)
    let telescope = shared.telescopes.first { $0.id == shared.activeTelescope }
    let backlash = telescope?.mount?.azimuth.backlashArcseconds
}
```

There is no file until Collimation Buddy has run as the scope camera once. The file is replaced whenever a calibration changes, so read it again when your app comes to the front.

## The file

`Library/Application Support/TelescopeCalibrations.json` in the group's folder. Dates are ISO 8601 in UTC. Vectors are in the image as Collimation Buddy shows it: x to the right, y down.

```json
{
  "version": 1,
  "device": "iPhone",
  "activeTelescope": "6F9619FF-8B86-D011-B42D-00C04FC964FF",
  "telescopes": [
    {
      "id": "6F9619FF-8B86-D011-B42D-00C04FC964FF",
      "name": "C8",
      "image": { "rotation": 90, "flipHorizontal": false, "flipVertical": false },
      "screws": [
        {
          "mode": "coarse",
          "measuredAt": "2026-12-23T04:26:40Z",
          "a": { "x": 0.5, "y": 0 },
          "b": { "x": 0, "y": 0.25 },
          "c": { "x": -0.5, "y": -0.25 }
        }
      ],
      "mount": {
        "measuredAt": "2026-12-23T04:36:40Z",
        "rate": 3,
        "arcsecondsPerSecond": 120,
        "zoom": 2,
        "lens": "telephoto",
        "azimuth": { "pixelsPerSecond": { "x": 5, "y": 0 }, "backlashArcseconds": 40 },
        "altitude": { "pixelsPerSecond": { "x": 0, "y": -5 } }
      }
    }
  ]
}
```

| Field | Meaning |
|---|---|
| `device` | What it was measured with: `iPhone`, `iPad` or `Mac`. |
| `activeTelescope` | The `id` of the telescope in use. |
| `image` | How the camera's image was turned (clockwise, in degrees) and then mirrored. |
| `screws` | One entry per mode, `coarse` or `fine`; empty when not calibrated. `a`, `b` and `c` are how far one full turn of tightening moves the error. In `coarse` the error is the shadow's offset divided by the ring's radius; in `fine` it is the asymmetry of the rings' brightness. |
| `mount` | Missing when not calibrated. |
| `rate`, `arcsecondsPerSecond` | The hand-control rate (1 to 9) and its nominal speed. |
| `zoom`, `lens` | The camera's settings while the mount was calibrated. |
| `pixelsPerSecond` | How fast the star moves when the axis turns in the positive direction, in pixels of Collimation Buddy's image. |
| `backlashArcseconds` | The slack in the axis's gears; 0 is too little to matter. Missing when not measured: that needs **Compensate for Backlash** in Settings, and then a new mount calibration. |

## What can be reused

- **Backlash** belongs to the mount, so any app that drives that mount can use it. It is worked out from nominal speeds and has not been checked on a real mount yet.
- **Screw calibrations** hold only while the camera sits in the telescope exactly as it did. Once it has been taken out or turned, they are wrong.
- **Mount directions and speeds** also depend on the camera, lens and zoom.

Calibrations made with the simulated star are left out. Those made with a version of Collimation Buddy from before it shared calibrations can't be told apart, so one of those may be in the file until the telescope is calibrated again.

## Changing the format

New optional fields can be added without a new `version`; readers ignore what they don't know. Anything that an older reader would misunderstand needs a higher `version`, which older readers refuse with `ReadError.newerVersion`.
