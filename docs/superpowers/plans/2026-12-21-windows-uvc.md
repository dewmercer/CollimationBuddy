# USB Cameras on Windows (Plan 5) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task.

**Goal:** Collimate with an ordinary USB (UVC) camera on Windows: a webcam-style planetary or guide camera, a modified webcam or a capture device.

**Architecture:** `CollimationBuddy.Cameras` gets the tested logic: conversions, a frame source behind an `IVideoDriver` interface, and the choice between ZWO and USB. The Windows calls (`MediaCapture` and `MediaFrameReader`) go in one thin class in the app, which already targets Windows.

**Spec:** `docs/superpowers/specs/2026-12-20-windows-port-design.md`. Swift sources: `VideoCaptureSource.swift`, `MacCameraSource.swift`, and `UVCConversions` in `UVC.swift`.

## Decisions to check

- **Exposure moves in steps of 2×** (1/64 s, 1/32 s, 1/16 s…), unlike on the Mac. Windows' standard camera control only accepts powers of two; finer steps would need a driver of our own. *Changed while building:* the app brightens the picture for the steps in between, not the camera's gain, whose unit is not defined.
- **A ZWO camera wins** when both are plugged in, as on the Mac. No camera picker.
- **Only cameras plugged in by USB.** A laptop's built-in camera, virtual cameras and a phone used as a webcam are skipped.
- **Largest picture size, then highest frame rate**, as on the Mac. Zoom 2× only when the picture is about 1440 pixels wide or more.
- **No manual exposure on the camera:** it sets its own, and the exposure controls are hidden (the panel already does this).
- **No new packages or drivers.** If Windows' privacy setting blocks the camera, the message says which setting to turn on.

## Global Constraints

- Branch `feature/windows-uvc` from `main` after PR #13 is merged; one commit per task; push, PR and merge only when you ask.
- No Swift changes. File headers, every member documented, no warnings, C# 12.

## Review Focus

- Unplugging while running, then replugging: a message, then the picture returns by itself.
- Another program (Teams, the Camera app) has the camera, or privacy settings block it: a clear message, never a crash.
- Auto exposure with 2× steps, especially without gain: it settles instead of jumping back and forth.
- Video-range brightness (16–235): stretched to 0–255, so an overexposed star is still recognized.
- Rows padded beyond the picture width, or an odd size: no skew. A missing ZWO library must not stop USB cameras.

## Tasks

- [x] **1. Conversions.** `UvcConversions`: port `crop`, `zoomRange`, `gain` and `isoEquivalent` with their Swift tests; add seconds to and from power-of-two steps, and luma with row padding and video range. Commit `Convert USB camera frames on Windows`.
- [x] **2. Capture.** `IVideoDriver` and `VideoFrameSource`, newest frame only, returning the exposure really used. Tests with a fake camera: start, settings, no manual exposure, unplugging, stop, restart, and auto exposure settling. Commit `Capture from a USB camera`.
- [x] **3. Choosing a camera.** `PcCameraSource`: ZWO, then USB, decided at every start; one "No camera found" message for both. Tests include a missing ZWO library. Commit `Choose between ZWO and USB cameras`.
- [x] **4. The app.** `WindowsVideoDriver` in `CollimationBuddy.App/Services`, used by `AppServices`. Check in the running app that the ZWO camera still works, then a USB camera if there is one. Commit `Use a USB camera in the Windows app`.
- [x] **5. Docs.** README (Supported cameras), Help, `CLAUDE.md` and the handoff; save this plan in `docs/superpowers/plans/`. Commit `Document USB cameras on Windows`.
- [x] **6. Whole-branch review** against Review Focus, one round of fixes, every test, and a check of the published app.

**Needs your hands:** Windows lists only the ZWO camera on this PC. Any USB webcam, plugged in before Task 4, lets me check real frames, exposure and unplugging. Without one, the README will say "Untested with a camera".
