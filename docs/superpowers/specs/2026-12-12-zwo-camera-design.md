# ZWO USB camera on the Mac — design

## Intent

The user is buying a ZWO ASI678MC for their SCT. Instead of an iPhone at the eyepiece, the
camera sits at prime focus and plugs into a Mac laptop over USB; the Mac runs the whole
collimation session. Kept on `feature/zwo-camera`; the user decides later whether to merge.

## Goals

- The Mac app can act as the **Scope Camera** (frames → analysis → guidance → mount), not only
  as a remote.
- Frames come from a ZWO ASI camera through ZWO's ASI SDK.
- An iPad or iPhone can still remote into the Mac scope camera.
- Works without the camera present: a simulated star on the Mac for development and tests.

## Non-goals

- ZWO cameras on iPhone/iPad (would need a DriverKit driver).
- Other camera brands, colour imaging, or saving FITS/astro images.
- Windows/Linux.

## Approaches

1. **Bundle ZWO's ASI SDK (`libASICamera2.dylib`) — chosen.** Official, supports exposure,
   gain, ROI, binning; ZWO allows redistribution with apps using their cameras.
2. Talk to the camera with libusb directly — would mean reverse-engineering ZWO's protocol.
3. Load a user-installed SDK at run time — blocked by the sandbox / library validation.

## Design

- **Mac role picker.** `CollimationBuddyMac` gains the same Scope Camera / Remote Control choice as
  iOS. As Scope Camera it runs `LocalSession` and still hosts remotes.
- **Shared scope-camera session.** `LocalSession` (and its star-guide extension, feedback player)
  becomes buildable for macOS; `UIDevice` uses are replaced by a small platform helper.
- **`ZWOCameraSource: FrameSource`** (Mac only), on a serial queue, polling `ASIGetVideoData`:
  - RAW16 capture; each 2×2 Bayer block is summed to one luminance pixel (3840×2160 → 1920×1080),
    then box-downscaled to analysis size like the iPhone camera (≈960×540), normalised to the
    app's `LumaImage` range.
  - Exposure maps to exposure; **gain** occupies the ISO slot (capabilities' `isoRange` is the
    camera's gain range); the UI labels it "Gain" when the source says so.
  - Lens and focus lock hidden (one lens, `supportsFocusLock = false`). **Zoom** becomes a centred
    ROI on the sensor (zoom 2× → half-width/height ROI), which also raises frame rate.
  - The pure parts (Bayer→luma, zoom→ROI, settings↔controls) live in `CollimationCore` with Swift
    Testing tests; SDK calls are behind a small protocol so a fake SDK drives tests.
- **Camera choice on the Mac:** ZWO camera or simulated star. Default image orientation 0° for the
  ZWO camera (90° stays the iPhone default).
- **Entitlement:** `com.apple.security.device.usb` on the Mac target; the dylib is vendored under
  `Vendor/ZWO`, embedded and signed with the app.
- **Help:** a "Using a ZWO camera on a Mac" topic in `HelpView.swift`; README note.

## Left to the builder

- Exact capability fields to add (e.g. a `gainLabel`/`isGain` flag) — new `SessionState`/
  `CameraCapabilities` fields optional with defaults, so older remotes still decode.
- How the SDK is exposed to Swift (C module map vs. bridging) and arm64/x86_64 slices.
- Error messages for "no camera found" / "camera disconnected".
