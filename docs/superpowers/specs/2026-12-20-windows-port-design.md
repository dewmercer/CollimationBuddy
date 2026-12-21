# Windows port: Collimation Buddy as a scope camera

## Intent and why

A Windows laptop at the telescope does what the Mac app does today as the **scope camera**: a USB
camera looks at a defocused star, the app analyses the rings, says which secondary screw to turn
and when the scope is collimated, and can move the mount through SkyPortal (Celestron AUX over
WiFi). The author wants a Windows machine usable in place of the Mac.

## Goals

- A Windows app with the Mac scope-camera feature set: live image, ring analysis, guidance
  (screw instructions, Collimated), focus meter, exposure and gain controls, zoom 1x/2x, Night
  and Day modes, mount control (move, calibrate, recenter, keep centered), recording frames,
  setup profiles, history, Help.
- Cameras first: **ZWO ASI** (ZWO's Windows SDK DLL) and **USB video (UVC)** cameras. A simulated
  star and mount work with no hardware, so every screen is testable on any machine.
- The analysis gives the same answers as the Swift code on the same frames.

## Non-goals

- Windows as a **remote**, or accepting remotes. No RemoteLink, Bluetooth, pairing or
  `ControlSurface`/`SessionState` protocol on Windows.
- Player One, ToupTek and QHY cameras in this first release (later, one at a time, the same way).
- Voice commands and spoken guidance (later).
- Windows on ARM, Windows 10 before 1809, a Microsoft Store listing.

## Anti-goals

- A port that drifts from the Swift analysis so the two apps disagree about whether a scope is
  collimated.
- Changing the iOS or macOS apps, or their package, to suit Windows.

## Constraints

- The Swift core imports CoreGraphics and ImageIO, and the UI is SwiftUI, so none of it runs on
  Windows. The port is a rewrite in C#, not a build of the Swift code.
- The repo allows only GitHub-owned actions (and two named ones), all pinned to a commit SHA.
- Every new file follows the user's global rules: path header, Purpose, SPDX and copyright,
  documented members.
- Existing Windows precedent: `AstroForecast/windows` is .NET 8, WinUI 3 (Windows App SDK),
  CommunityToolkit.Mvvm, xUnit, with Core, ViewModels, App and Tests projects and a `Parity` folder.

## Approaches considered

1. **C# rewrite with WinUI 3 (chosen).** Native Windows UI, one language and toolchain, the
   author already runs this stack in AstroForecast. Costs a rewrite of about 5,800 lines of logic,
   which parity tests keep honest.
2. **Swift core on Windows plus a native UI.** Keeps one copy of the logic, but the core must first
   stop importing Apple frameworks, Swift on Windows and its interop with a UI toolkit are young,
   and it would change the shared package. Rejected: it risks the existing apps.
3. **Cross-platform UI (Avalonia, MAUI) on .NET.** Could later reach Linux, but ZWO and UVC
   capture are Windows-specific anyway and the author's existing stack is WinUI 3. Rejected.

## The design

A new `windows/` folder in this repo, laid out like AstroForecast:

- `CollimationBuddy.Core`: ring analysis, circle fit, guidance, focus tracking, seeing, exposure
  assistant, setup profiles, history, frame recording, and the Celestron AUX packet, mount and
  coordinator code, with a simulated mount and a synthetic star source. No UI or Windows API.
- `CollimationBuddy.Cameras`: a camera interface and its drivers: ZWO (P/Invoke into
  `ASICamera2.dll`) and UVC (Media Foundation capture, UVC exposure and gain through the
  camera's property/extension-unit interfaces). Frames are converted to the analyser's 8-bit
  luma image.
- `CollimationBuddy.ViewModels`: the session state and commands (MVVM), testable without a UI.
- `CollimationBuddy.App`: the WinUI 3 app: the image with overlays, the guidance, mount, camera
  and settings panels, Help.
- `*.Tests` projects (xUnit), and `windows/Parity`: frames and expected measurements produced by
  the Swift code (`collimation-replay`), which the C# analyser must reproduce within a stated
  tolerance.
- CI: a `windows` job builds and tests the solution on `windows-latest`. The Swift-on-Windows
  job is removed. Cameras are not exercised in CI (no hardware); the simulated sources are.

Order of work: Core and parity first, then the simulated session with the UI, then the mount,
then the UVC camera, then the ZWO camera. Each is its own feature branch.

## Left to the builder

Exact parity tolerance; the UVC exposure-control mechanism on Windows (DirectShow camera
control versus Media Foundation); installer or portable zip; how the WinUI app is built and
tested on the CI runner (unpackaged or MSIX).

## Open items (the author's to settle later)

Real hardware testing: neither camera path can be verified without a camera, the same as the
Mac app today (README lists them untested).
