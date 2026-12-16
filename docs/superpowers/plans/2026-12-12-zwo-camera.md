# ZWO Camera on the Mac Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Let the Mac app run as the Scope Camera, taking frames from a ZWO ASI camera (ASI678MC) over USB.

**Architecture:** The camera logic that can be tested (RAW16 → luma, centred ROI, gain ↔ ISO-equivalent, a `ZWOFrameSource` driving an abstract `ZWOCameraDriver`) lives in `CollimationCore`. The Mac app supplies the real driver on top of ZWO's C SDK. The iOS scope-camera session files (`LocalSession`, `ScopeCameraView`, `ContentView`) are also compiled into the Mac target, with small `#if os(...)` shims.

**Tech Stack:** Swift 6, SwiftUI, Swift Testing, XcodeGen, ZWO ASI SDK (`libASICamera2.dylib`, C).

**Spec:** `docs/superpowers/specs/2026-12-12-zwo-camera-design.md`

## Global Constraints

- Branch `feature/zwo-camera`. Don't merge to `main`: the user decides. CLAUDE.md asks for one feature per commit, so make a single commit at the end (Task 6) with the subject "Use a ZWO camera on a Mac".
- `project.yml` is the source of truth: run `xcodegen generate` after changing it.
- New `CameraCapabilities` / `SessionState` fields must decode when missing (older peers). No `protocolVersion` bump.
- Swift 6 isolation: SDK callbacks and capture loops stay off the main actor. Hop back with `Task { @MainActor in … }`.
- Analysis frames are about 960×540 at zoom 1×, the same as the iPhone.
- Help text: plain and instruction-like, in `CollimationUI/HelpView.swift`.

## Review Focus

1. **RAW16 bit alignment:** if the SDK packs 12-bit data low rather than high, the image is nearly black. The converter takes `significantBits`, and a test pins both.
2. **ROI on odd offsets** swaps the Bayer phase or breaks SDK limits. The region must have an even x/y, a width that is a multiple of 8, and a height that is a multiple of 2, at every zoom. The test sweeps zoom from 1 to 4.
3. **Camera unplugged mid-session:** the stream must end and the user must see "The camera stopped sending frames." There is a source test, and LocalSession sets the message.
4. **Mixed builds:** a new remote must decode an old host's capabilities that have no `sensitivity` key. A Codable test covers this.
5. **Zoom changed while capturing:** the next read must use the new region's buffer size, with no crash and no stale-size image. A source test covers this.

---

### Task 1: Gain as the camera's sensitivity

**Files:**
- Modify: `Packages/CollimationKit/Sources/CollimationCore/CameraModels.swift`
- Modify: `Packages/CollimationKit/Sources/CollimationUI/CameraControlsView.swift:22-25`
- Test: `Packages/CollimationKit/Tests/CollimationKitTests/ZWOTests.swift` (new)

**Interfaces:**
- Produces: `public enum Sensitivity: String, Codable, Sendable { case iso, gain }`. `CameraCapabilities.sensitivity: Sensitivity` (default `.iso`, with a new init parameter `sensitivity: Sensitivity = .iso`, and a custom `init(from:)` that uses `decodeIfPresent`). `public enum ZWOGain { static func isoEquivalent(gain: Int) -> Double; static func gain(isoEquivalent: Double) -> Int }`, where ISO-equivalent = `100 × 10^(gain/200)` (ZWO gain is in 0.1 dB steps).

- [ ] **Step 1: Write failing tests** in `struct ZWOGainTests`:
  - `isoEquivalent(gain: 0) == 100`
  - `isoEquivalent(gain: 200) ≈ 1000`
  - `gain(isoEquivalent: isoEquivalent(gain: g)) == g` for g in [0, 60, 255, 600]
  - In `capabilitiesDecodeWithoutSensitivity`, JSON encoded from caps with the `sensitivity` key removed decodes with `.iso`.
  - A round-trip keeps `.gain`.
- [ ] **Step 2:** `swift test --filter ZWOGainTests`. Expected: FAIL (no `ZWOGain`).
- [ ] **Step 3:** Implement as listed in Interfaces. In `CameraControlsView`, when `caps.sensitivity == .gain`, label the row "Gain" and show `ZWOGain.gain(isoEquivalent: iso)`. The slider stays log-ISO.
- [ ] **Step 4:** `swift test`. Expected: all pass.

### Task 2: RAW16 frames and centred regions

**Files:**
- Create: `Packages/CollimationKit/Sources/CollimationCore/ZWOFrames.swift`
- Test: `ZWOTests.swift`

**Interfaces:**
- Produces:
  - `public struct ZWORegion: Equatable, Sendable { x, y, width, height, downscale: Int }`
  - `static func centered(sensorWidth: Int, sensorHeight: Int, zoom: Double) -> ZWORegion`: `downscale = zoom < 1.5 ? 4 : 2`; width is `sensorWidth/zoom` rounded down to a multiple of 8; height is rounded down to a multiple of 4; x and y are centred and rounded down to even values.
  - `public enum ZWOFrameConverter { static func luma(raw16: UnsafeBufferPointer<UInt16>, width: Int, height: Int, downscale: Int, significantBits: Int = 16) -> LumaImage }`: averages each `downscale×downscale` block (an even block always covers whole RGGB cells, so its average is luminance), shifts right by `significantBits - 8`, and clamps to 255.

- [ ] **Step 1: Write failing tests:**
  - `centered(3840, 2160, zoom: 1)` = `(0, 0, 3840, 2160, 4)`.
  - Zoom 2 gives 1920×1080 at (960, 540) with downscale 2.
  - Sweeping zoom from 1 to 4 in steps of 0.1: `x % 2 == 0 && y % 2 == 0 && width % 8 == 0 && height % 2 == 0`, and the region stays inside the sensor.
  - Converter: an 8×4 frame of 0x8000 with downscale 4 gives 2×1 pixels of value 128.
  - The same frame values `0x0800` with `significantBits: 12` gives 128.
  - A block mixing 0xFFFF and 0 averages to 127.
  - A 3840×2160 frame with downscale 4 gives 960×540.
- [ ] **Step 2:** Run; expect FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** `swift test`. Expected: pass.

### Task 3: `ZWOFrameSource`

**Files:**
- Create: `Packages/CollimationKit/Sources/CollimationCore/ZWOFrameSource.swift`
- Test: `ZWOTests.swift` (fake driver)

**Interfaces:**
- Consumes: Tasks 1 and 2.
- Produces:
  ```swift
  public struct ZWOCameraInfo: Sendable { name: String; sensorWidth, sensorHeight: Int; gainRange: ClosedRange<Int>; exposureRange: ClosedRange<Double> /* seconds */ }
  public enum ZWOCameraError: LocalizedError { case noCamera, sdk(String) }
  // noCamera: "No ZWO camera found. Plug it into this Mac and try again."
  public protocol ZWOCameraDriver: AnyObject, Sendable {
      func open() throws -> ZWOCameraInfo           // first camera found
      func setRegion(_ r: ZWORegion) throws          // stops/restarts video as needed; RAW16, bin 1
      func setExposure(seconds: Double, gain: Int) throws
      func startVideo() throws
      /// Fills `buffer` (region width×height); false on timeout; throws when the camera is gone.
      func readFrame(into buffer: UnsafeMutableBufferPointer<UInt16>, timeout: Double) throws -> Bool
      func close()
  }
  public final class ZWOFrameSource: FrameSource, @unchecked Sendable { public init(driver: any ZWOCameraDriver) }
  ```
- Behaviour: the capabilities are `lenses [.wide]`, `exposureRange` = the camera's range capped at 5 s, `isoRange` = the ISO-equivalents of `gainRange`, `zoomRange 1...4`, `supportsFocusLock false`, `sensitivity .gain`.
  - A capture loop runs on its own `Thread`. A `Mutex` protects the current region, buffer and continuation.
  - The read timeout is `exposure × 2 + 0.5` s.
  - A thrown read finishes the stream. `apply` changes the region only when the zoom changes.
  - `stop()` ends the loop and closes the driver.
  - Frames use `significantBits: 16`.

- [ ] **Step 1: Write failing tests** against `FakeZWODriver`, which fills the buffer with a constant, records calls, and can be told to throw:
  - `startThrowsWhenNoCamera`
  - `startReportsGainCapabilities` (sensitivity `.gain`; `isoRange.lowerBound == 100`)
  - `emitsFramesAtAnalysisSize` (a 3840×2160 sensor gives a 960×540 first frame)
  - `zoomChangeResizesNextFrame` (after `apply` with zoom 2, a frame is 960×540 and the driver recorded the 1920×1080 region)
  - `applyConvertsISOToGain` (ISO 1000 sets gain 200)
  - `streamEndsWhenCameraDisconnects` (the fake throws on its 3rd read; the `for await` loop ends)
  - `stopClosesDriver`
- [ ] **Step 2:** Run; expect FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** `swift test`. Expected: pass, with no real sleeps beyond the fake's immediate returns.

### Task 4: Mac app as Scope Camera (simulated star)

**Files:**
- Modify: `project.yml`. In the Mac target, add the sources `CollimationBuddy/ContentView.swift` and `CollimationBuddy/Session`, the `CelestronAUX` dependency, `NSLocationUsageDescription`, and `com.apple.security.personal-information.location: true`. Update the Mac local-network and Bluetooth strings so they don't say "iPhone" only.
- Modify: `CollimationBuddy/ContentView.swift`. Under `#if os(macOS)`, `deviceDefault` is `.remote` and the toolbar placement is `.navigation`. The summaries read "Connect a ZWO camera to this Mac…" on macOS.
- Modify: `CollimationBuddyMac/CollimationBuddyMacApp.swift` to show `ContentView()` (and to honour `-uiTestReset` the way the iOS app does).
- Modify: `CollimationBuddy/Session/LocalSession.swift`:
  - Add `static var deviceName` / `deviceModel` (`UIDevice` on iOS; `Host.current().localizedName ?? "Mac"` and `"Mac"` on macOS).
  - `makeSource` on macOS returns `SyntheticFrameSource()` for now.
  - After the `for await` loop ends with the generation unchanged, set `statusMessage = "The camera stopped sending frames."`.
- Modify: `CollimationBuddy/Session/FeedbackPlayer.swift`. The iOS code goes under `#if os(iOS)`. On macOS: `step` does nothing, and `collimated` plays `NSSound(named: "Glass")` when `withSound` is set.
- Modify: `CollimationBuddy/Session/ScopeCameraView.swift`. Replace the `UIApplication` idle timer with `.keepsDisplayAwake()`, and make that modifier `public` in `CollimationUI/KeepAwake.swift`.
- Modify: `ProfilePersistence.load(from:defaultOrientation:)` (default `ImageOrientation()`). The Mac passes `ImageOrientation(rotation: .none)`. Add a test for a fresh store with `.none`.

- [ ] **Step 1:** Write the failing `ProfilePersistence` test, and run `swift test` (expect FAIL). Implement it, then run again (expect PASS).
- [ ] **Step 2:** Make the app changes. Run `xcodegen generate`.
- [ ] **Step 3:** Build both apps:
  - `xcodebuild -project CollimationBuddy.xcodeproj -scheme CollimationBuddyMac -destination 'platform=macOS' build`
  - The same with `-scheme CollimationBuddy -destination 'generic/platform=iOS Simulator'`

  Expected: `BUILD SUCCEEDED` for both.
- [ ] **Step 4:** Run the iPhone UI tests (`xcodebuild test -scheme CollimationBuddy -destination 'platform=iOS Simulator,name=iPhone 17'`). Expected: pass.
- [ ] **Step 5:** Launch the Mac app with `-appRole scopeCamera -useSimulatedStar YES` and screenshot it. Expected: the simulated star and guidance appear.

### Task 5: The real ZWO driver

**Files:**
- Create: `Vendor/ZWO/include/ASICamera2.h`, `Vendor/ZWO/lib/libASICamera2.dylib` (from ZWO's macOS SDK; set the install name with `install_name_tool -id @rpath/libASICamera2.dylib`), and `Vendor/ZWO/README.md` (SDK version, source URL, licence note).
- Create: `CollimationBuddyMac/Camera/ZWO-Bridging-Header.h` and `CollimationBuddyMac/Camera/ASICameraDriver.swift` (`final class ASICameraDriver: ZWOCameraDriver`).
- Modify: `project.yml`:
  - Mac target: add `SWIFT_OBJC_BRIDGING_HEADER`, `HEADER_SEARCH_PATHS: Vendor/ZWO/include`, and the dependency `framework: Vendor/ZWO/lib/libASICamera2.dylib, embed: true, codeSign: true`.
  - Add the entitlement `com.apple.security.device.usb: true`.
  - Exclude `CollimationBuddy/Camera` from the Mac sources if it gets picked up.
- Modify: `LocalSession.makeSource`. On macOS, `simulated ? SyntheticFrameSource() : ZWOFrameSource(driver: ASICameraDriver())`.

The driver maps to these SDK calls:
- `open`: `ASIGetNumOfConnectedCameras` (0 means `noCamera`), then `ASIGetCameraProperty(0)`, `ASIOpenCamera`, `ASIInitCamera`, and `ASIGetControlCaps` for `ASI_GAIN` and `ASI_EXPOSURE` (µs → s).
- `setRegion`: `ASIStopVideoCapture`, then `ASISetROIFormat(w, h, 1, ASI_IMG_RAW16)` and `ASISetStartPos`.
- `setExposure`: `ASISetControlValue` for `ASI_EXPOSURE` and `ASI_GAIN`, with auto off.
- `readFrame`: `ASIGetVideoData(id, buf, bytes, waitMs)`. `ASI_ERROR_TIMEOUT` returns false. Any other error throws `.sdk("ASI error N")`.
- `close`: `ASIStopVideoCapture` then `ASICloseCamera`.

- [ ] **Step 1:** Download the SDK from ZWO's developer page. Check `lipo -info` for an arm64 slice and `otool -L` for its libusb dependency (it must be static or bundled). Vendor it.
- [ ] **Step 2:** Write the driver and the project changes, then run `xcodegen generate`.
- [ ] **Step 3:** Build the Mac app. Expected: `BUILD SUCCEEDED`. Run `codesign -dv --entitlements - <app>` and expect the USB entitlement to be listed.
- [ ] **Step 4:** Launch with no camera plugged in and simulated star off. Expected: "No ZWO camera found…" is shown and the app doesn't crash.
- [ ] **Step 5:** `swift test`, and build iOS. Expected: both green.

### Task 6: Help, README, commit

**Files:**
- Modify: `Packages/CollimationKit/Sources/CollimationUI/HelpView.swift`. Add a topic "Using a ZWO Camera on a Mac" (`systemImage: "camera.aperture"`) covering:
  - Put the camera in place of the diagonal at prime focus and plug it into the Mac.
  - In the Mac app, choose Scope Camera.
  - Gain replaces ISO.
  - Zoom crops the sensor and speeds up frames.
  - Turn the image with Rotate if needed; calibration learns the screws either way.
  - Join the Mac to SkyPortal's WiFi to move the scope.
  - An iPad or iPhone can be the remote.
- Modify: `README.md`. Add a "ZWO camera on a Mac" paragraph and note the vendored SDK in Development.

- [ ] **Step 1:** Write the docs.
- [ ] **Step 2:** Run `swift test` and both app builds. Expected: green.
- [ ] **Step 3:** Commit everything (spec, plan, code, vendored SDK) on `feature/zwo-camera` with the subject "Use a ZWO camera on a Mac". Don't merge.

**Needs the real camera (after it arrives):** RAW16 bit alignment, whether the frame-rate/USB bandwidth defaults are right, and the image's brightness under auto exposure.
