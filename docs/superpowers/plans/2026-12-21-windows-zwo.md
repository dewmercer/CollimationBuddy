# ZWO Cameras on Windows (Plan 6) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task.

**Goal:** Plug a ZWO ASI camera into the PC and collimate on a real star with the Windows app.

**Architecture:** A new project, `windows/CollimationBuddy.Cameras`, ports `ZWOFrameSource.swift`, `ZWOFrames.swift` and the Mac's `ASICameraDriver.swift`. A driver interface separates the capture logic, tested with a fake camera, from the calls into ZWO's `ASICamera2.dll`.

**Spec:** `docs/superpowers/specs/2026-12-20-windows-port-design.md`. It put USB video cameras (Plan 5) first; you chose ZWO first.

## Decisions to check

- **ZWO's DLL goes in the repo**, under `Vendor/ZWO/win-x64`, as the Mac library already does. The licence is MIT-style. I would download ZWO's SDK zip (about 1.42) from ZWO's site and check it against the checksum already recorded in `Vendor/ZWO/README.md`. If it no longer matches, I stop and ask you.
- **The app starts on the real camera**, no longer on the simulated star. Without a camera it says so, keeps looking every 3 seconds, and points to Simulated Star. A choice you already made in Settings is kept.
- **First camera only**, as on the Mac: no camera picker.
- **ZWO's Windows driver** must be installed by the user. Help and the README say so; the app does not install it.
- **Same behavior as the Mac:** 16-bit frames, zoom 1× or 2×, gain instead of ISO, exposure up to 5 s.

## Global Constraints

- Branch `feature/windows-zwo` from `main` after PR #12 is merged; one commit per task; push, PR and merge only when you ask.
- No changes to Swift code. File headers, every member documented, no warnings.
- C's `long` is 32 bits on Windows, not 64 as on the Mac: every such field and argument is an `int`.

## Review Focus

- Unplugging the camera while it runs, then plugging it back in: a message, then the picture returns by itself.
- Closing the app or switching to Simulated Star during a 5 s exposure: no hang, and the camera is released.
- The camera is in use by another program (SharpCap, ASIStudio): a message that says so, not a bare error number.
- The DLL is missing or cannot load: a message, never a crash.
- A color camera, or a sensor size not divisible by 8: a correct picture without skew.

## Tasks

- [x] **1. Regions and frame conversion.** `ZwoRegion`, `ZwoFrameConverter` in the new project, with a test project in the solution and CI. Port the Swift tests: centering, zoom snapping, 4× and 2× downscaling, clamping. Commit `Convert ZWO frames on Windows`.
- [x] **2. Capture.** `IZwoDriver`, `ZwoFrameSource` on its own thread, newest frame only. Port the Swift tests with a fake camera: start, settings, unplugging, stop, restart while a read is running. Commit `Capture from a ZWO camera`.
- [x] **3. The DLL and its bindings.** Add the DLL and its README entry; `AsiDriver` with the calls the Mac uses. Tests check struct sizes against `ASICamera2.h`, that the DLL loads, and that it reports no camera on a PC without one. Check whether it needs Microsoft's C++ runtime, and include that if so. Commit `Talk to ZWO cameras`.
- [x] **4. The app.** Replace `NoCamera`, change the default, and show Gain in the Camera panel. Check in the running app without a camera, and that the published app contains the DLL. Commit `Use a ZWO camera in the Windows app`.
- [x] **5. Docs.** README (Supported cameras, driver, "no camera works yet" removed), Help, `CLAUDE.md` and handoff; save this plan in `docs/superpowers/plans/`. Commit `Document ZWO cameras on Windows`.
- [x] **6. Whole-branch review** against Review Focus, then one round of fixes.

**Not proven without your camera:** real frames, real gain and exposure, and unplugging. If you have one, plug it in before Task 4 and I'll check these in the running app; otherwise the README says "Untested with a camera".
