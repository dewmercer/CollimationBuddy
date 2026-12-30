# Collimation Buddy

Collimation Buddy is an iOS app that aids in the collimation of SCT telescopes. It has been tested on a Celestron 8SE.

## Functionality

* Employs an iPhone looking through the eyepiece of the telescope at a defocused star to analyze the Airy disk of the defocused star and aid in collimation of the scope.
* The app can be remoted to an iPad or Mac to display the image and to provide all controls.
* If the telescope is fitted with a SkyPortal WiFi Module the app will allow you to move the scope to recenter the star in the image.
* The app will provide an indication of which way the secondary mirror needs to be moved as well as when collimation has been achieved.

### Windows (in progress)

A Windows port, where the PC acts as the scope camera, lives in `windows/`. The analysis core and the Celestron AUX mount control (`CollimationBuddy.Core`) are ported from Swift and tested against parity fixtures. The camera session and its panels (`CollimationBuddy.ViewModels`) are ported as tested view models, without voice commands and spoken guidance. The app itself (`CollimationBuddy.App`) is written in WinUI 3.

**ZWO ASI cameras work on Windows.** Install ZWO's camera driver first (from ZWO's website). Put the camera at prime focus and plug it in, on a USB 3 port with a USB 3 cable if it is a USB 3 camera: on USB 2 the picture updates only a few times a second. The app uses the first ZWO camera it finds. Close other programs that use the camera, such as ASIStudio or SharpCap, because two programs using it at once interrupt each other.

Without a ZWO camera, the app uses the first ordinary USB (UVC) camera: a webcam-style planetary or guide camera, a modified webcam or a capture device. It skips virtual cameras and those that Windows counts as part of the PC. If it picks a laptop's own webcam all the same, turn that webcam off in Device Manager. **This has not been tried with a real camera yet.** Windows sets such a camera's exposure only in steps of 2× (1/64 s, 1/32 s…), so the app brightens the picture for exposures in between. If the app says Windows doesn't let it use the camera, turn on camera access for desktop apps in Windows Settings › Privacy & security › Camera.

Without a camera, turn on **Simulated Star** in Settings to try everything on a simulated star and mount. The app can also connect to a SkyPortal WiFi module, but that has not been tried with a real one.

To get it, open the newest successful `windows` run under **Actions** on GitHub (you need to be signed in), download the `CollimationBuddy-win-x64` artifact and unzip it into a folder of its own. Then start `CollimationBuddy.exe`. It needs 64-bit Windows 10 (version 1809) or later and nothing else installed; it has only been run on Windows 11. The app is not signed, so Windows may warn you the first time: choose **More info**, then **Run anyway**.

To build it yourself, install the .NET SDK (8 or later) and run:

```
dotnet build windows/CollimationBuddy.App -p:Platform=x64
```

The app keeps its settings and history in `%LOCALAPPDATA%\CollimationBuddy` and saves recordings in `Documents\Collimation Buddy`. Start it with `--data-folder PATH` to keep everything in another folder, for example while testing.

## Supported cameras

The scope camera is an iPhone, or a Mac or Windows PC with a camera plugged in. An iPad is only ever a remote.

| Camera | Device | How it is driven | Exposure and gain | Status |
|---|---|---|---|---|
| iPhone back camera (wide; telephoto where the iPhone has one) | iPhone, iOS 18 or later | AVFoundation | Manual exposure and ISO, locked focus, zoom | Tested on a Celestron 8SE |
| ZWO ASI cameras (any model ZWO's ASI Camera SDK 1.42 supports) | Mac, macOS 15 or later | ZWO ASI SDK (`Vendor/ZWO`) | Manual exposure and gain, zoom 1× or 2× | Untested with a camera |
| ZWO ASI cameras (any model ZWO's ASI Camera SDK 1.42 supports) | Windows PC with ZWO's driver | ZWO ASI SDK (`Vendor/ZWO/win-x64`) | Manual exposure and gain, zoom 1× or 2× | Works with an ASI678MC on Windows 11, indoors; not yet tried on a telescope |
| USB video (UVC) cameras | Windows PC | Windows' camera classes (`MediaCapture`) | Manual exposure in steps of 2×, and gain, when the camera offers them; otherwise the camera's own auto exposure | Untested with a camera |
| Player One Astronomy cameras (any model Player One's Camera SDK 3.11.0 supports: Mars, Neptune, Saturn, Apollo, Uranus, Xena, Ares, Poseidon) | Mac, macOS 15 or later | Player One Camera SDK (`Vendor/PlayerOne`) | Manual exposure and gain, zoom 1× or 2× | Untested with a camera |
| ToupTek-branded cameras | Mac, macOS 15 or later | ToupTek's SDK, **not shipped**: loaded from `libtoupcam.dylib` in `/usr/local/lib` or `/opt/homebrew/lib` if the user installed it and turned on **Use Installed Camera Software** in Settings | Manual exposure and gain (percent gain mapped to 0.1 dB steps), zoom 1× or 2× | Untested with a camera |
| QHYCCD cameras | Mac, macOS 15 or later | QHY's SDK, **not shipped**: loaded from `libqhyccd.dylib` in `/usr/local/lib` (where QHY's macOS SDK installer puts it) or `/opt/homebrew/lib`, with the same setting | Manual exposure and gain, zoom 1× or 2× | Untested with a camera |
| USB video (UVC) cameras: webcam-style planetary and guide cameras, modified webcams, capture devices | Mac, macOS 15 or later | AVFoundation for video, UVC requests through IOKit for exposure and gain | Manual exposure and gain when the camera offers UVC exposure-time and gain controls; otherwise the camera's own auto exposure | Untested with a camera |

Not supported:

- The Mac's built-in camera and Continuity Camera (an iPhone used as a Mac webcam). To use an iPhone, run Collimation Buddy on it as the scope camera instead.
- ToupTek and QHYCCD cameras when their maker's SDK is not installed on the Mac.
- Brands built on ToupTek's hardware (Altair, Omegon, Risingcam, Bresser, Meade): each ships its own renamed copy of ToupTek's SDK that only sees its own cameras, and the app loads only ToupTek's.
- Other cameras that need their maker's own SDK and are not UVC devices, such as SVBony models that are not UVC.
- ASCOM Alpaca and INDI network cameras.
- DSLRs and mirrorless cameras, unless the camera itself can work as a USB webcam. A maker's webcam utility makes a virtual camera, which the app does not use.

If several cameras are plugged into a Mac, it uses a ZWO camera first, then Player One, ToupTek and QHYCCD cameras, then the first USB camera. A Windows PC uses a ZWO camera first, then the first USB camera.

ToupTek's and QHYCCD's SDKs come without a licence that allows redistributing them, so the app does not include them. `CollimationBuddyMac/Camera/InstalledLibrary.swift` loads them with `dlopen` at run time, only when **Use Installed Camera Software** is on (off by default: anything can write to Homebrew's folders, and a loaded library gets the app's permissions), and checks that every function the driver calls is there; if a library is missing or incomplete, that camera family is skipped. The few functions used are declared in the drivers from the makers' documented C APIs, without copying their headers. In debug builds only, a launch argument names a library to try first: `-toupcamLibraryPath <path>` or `-qhyccdLibraryPath <path>`. The sandbox still limits it to the folders below, so it is for trying another copy there, not one in `~/Downloads`. Loading the SDKs needs the `com.apple.security.cs.disable-library-validation` entitlement and sandbox read-only exceptions for `/usr/local/lib/`, `/usr/local/Cellar/`, `/usr/local/opt/` and the same three under `/opt/homebrew/` (Homebrew's `lib` folders hold symlinks into `Cellar` and `opt`).

## Using it

1. Attach the iPhone to a medium-power eyepiece, open Collimation Buddy and choose **Scope Camera**.
2. Center a bright star (or an artificial star in **Day** mode) and defocus it into a donut about a quarter of the screen across.
3. Tap **Calibrate** and tighten each secondary screw by the small amount asked, so the app learns how your screws move the pattern.
4. To see the screws on the picture, choose **Mark Screws on the Picture** in Settings and tap where the shadow of a finger at screw A falls. The app then marks the screw to turn, and which way.
5. Follow the screw instructions until the app says **Collimated**, then switch to **Fine**, focus until the **Focus** meter's star size is smallest, calibrate again and repeat for the final touch.

The zoomed view of the star in the corner of the image helps judge the rings by eye (**Settings › Display › Zoomed Star** turns it off on that device).

**How to Collimate** in Settings explains each step in the app. [docs/HOWTO.md](docs/HOWTO.md) is a fuller guide with pictures. [USING.md](USING.md) explains how to use an iPhone, iPad or Mac as the scope camera or a remote, and how to connect them.

### Remote control

Open the app on an iPad (always a remote; only an iPhone or a Mac can be the scope camera), or choose **Remote Control** on a Mac or a second iPhone, to see the image and use every control. A Mac or an iPhone asks for its role each time the app starts. On a wide screen (iPad in landscape, a wide Mac window) the mount, camera and settings panels sit in a sidebar beside the image instead of in sheets. If the connection drops, the remote keeps trying to reconnect to the same scope camera until it is back or you tap **Stop**. SkyPortal accepts only one device, the scope camera, so at the telescope either turn on the scope-camera iPhone's Personal Hotspot and join the remote to it, or use Bluetooth (**Allow Bluetooth Remotes** on the scope camera, **Search over Bluetooth** on the remote). A Mac scope camera on SkyPortal's WiFi can only take remotes over Bluetooth.

### ZWO or USB camera on a Mac

A ZWO ASI USB camera can replace the iPhone as the scope camera. Put the camera in place of the diagonal at prime focus, plug it into the Mac, run the Mac app and choose **Scope Camera** (with **Simulated Star** off). Gain replaces ISO. Zoom is 1× (the whole sensor, downscaled 4×) or 2× (the centre half, downscaled 2×), so frames stay a quarter of the sensor's size (960×540 for a 3840×2160 sensor) and the image scale doubles at 2×. Join the Mac to the SkyPortal WiFi to move the scope; an iPad or iPhone can be the remote over Bluetooth. The camera keeps running while the window is open, even in the background. Recordings go to `~/Library/Containers/org.davemercer.CollimationBuddy/Data/Documents/Recordings`. The camera needs hardware to test, so RAW16 alignment and USB bandwidth defaults are still unverified.

Without a ZWO camera, the Mac uses the first external USB (UVC) camera: a webcam-style planetary or guide camera, a modified webcam or a capture device (never the built-in camera, a virtual one or a Continuity Camera). AVFoundation streams the video. AVFoundation can't set exposure on macOS, so the app sends UVC exposure-time and gain requests to the camera itself through IOKit (`CollimationBuddyMac/Camera/UVCDevice.c`, `UVCCameraControl.swift`). A camera without those controls keeps its own auto exposure, and the exposure controls are hidden. Frames are cropped for zoom and downscaled to about 960 pixels wide (`UVCConversions.crop`). This path is also untested with real cameras.

### SkyPortal

With SkyPortal in Direct mode and the scope camera (iPhone or Mac) on its WiFi, the arrows button connects to the mount (`1.2.3.4:2000`, Celestron AUX protocol). Hold the arrows to move the scope; **Calibrate Mount** learns how each axis moves the star, after which **Recenter** and **Keep Centered** keep the star in the middle. **Recenter While Collimating** (on by default) recenters before each screw-calibration measurement and whenever the star wanders off center while you adjust the screws, since an off-center star shows coma that skews the reading. **Compensate for Backlash** in Settings (off by default) measures the slack in the mount's gears during calibration and makes up for it when the app's own moves reverse; calibrate the mount again after turning it on. It has been tried only with the simulated mount. If the SkyPortal connection drops (or the mount stops answering), the app reconnects by itself and turns tracking off and Keep Centered back on as before. When a Mac that is the scope camera goes to sleep, the app first stops a mount that it is moving and turns Keep Centered off. Closing the Mac app's window quits the app, which also stops the mount. The Mount panel's protocol log shows every command sent and received.

### Night and Day

**Night** mode tints the whole interface deep red. **Day** mode is for an artificial star and turns the mount's tracking off. A button beside Coarse and Fine switches between them. The app starts in Day mode the first time, and then remembers your choice.

## Tuning with recordings

The thresholds for "Collimated" are first estimates. **Settings › Record Frames** saves what the camera sees (about 3 frames a second, PNG plus the app's measurements) on the scope camera: an iPhone keeps them in *Files › On My iPhone › Collimation Buddy › Recordings* (copy a recording to a Mac), a Mac in `~/Library/Containers/org.davemercer.CollimationBuddy/Data/Documents/Recordings`. Then run:

```sh
cd Packages/CollimationKit
swift run -c release collimation-replay "<recording folder>" [--frames]
```

It re-analyzes every frame and reports the measurement spread (seeing) and whether each tolerance (Strict, Standard, Relaxed) would have declared the scope collimated.

## Development

* `project.yml` is the source of truth for the Xcode project (XcodeGen): run `xcodegen generate` after changing it.
* `Packages/CollimationKit` holds the shared code:
  * `CollimationCore`: image analysis, guidance, calibration, recordings.
  * `CelestronAUX`: SkyPortal/AUX protocol and mount automation.
  * `RemoteLink`: Bonjour/TCP protocol between the scope camera and remotes.
  * `CollimationUI`: SwiftUI views shared by iOS and macOS.

  Run its tests with `swift test`.
* `CollimationBuddyUITests` drive the app in the Simulator with a simulated star and mount (`xcodebuild test -scheme CollimationBuddy`). `RemoteFlowUITests` runs only when a scope camera is running in another Simulator; see the comment in that file.
* Other apps by the same developer can read the calibrations through an App Group: [docs/SHARED_CALIBRATIONS.md](docs/SHARED_CALIBRATIONS.md) describes the file and how to read it.
* Mount automation tests run in virtual time (`VirtualMountClock`), so timed moves are exact and the tests are fast and do not depend on machine load.
* `Vendor/ZWO` (ZWO ASI camera SDK, MIT), `Vendor/PlayerOne` (Player One Camera SDK, permissive with notice) and `Vendor/libusb` (libusb, LGPL-2.1, dynamically linked and unmodified, used by both SDKs) are vendored for the Mac app's camera support, and ZWO's Windows library for the Windows app; `Tools/vendor-zwo-sdk.sh` and `Tools/vendor-playerone-sdk.sh` rebuild them. Their licence texts are bundled in the Mac app and credited in Settings › About Collimation Buddy. That About box, also on the app's first screen, links to this project, the user guide and the privacy policy too.
* `Tools/render-app-icon.sh` regenerates the Airy disk app icons.
* `Tools/testflight.sh [ios|mac|all]` archives the apps and uploads them to App Store Connect for TestFlight (the build number is the date and time; `ARCHIVE_ONLY=1` skips the upload). The privacy policy for the App Store listing is [PRIVACY.md](PRIVACY.md).
* Git hooks live in `.githooks`; enable them once per clone with `git config core.hooksPath .githooks`. `pre-commit` stops commits that contain signing material or secrets, large files outside `Vendor/`, or conflict markers. `pre-push` runs the package tests before a push to `main` (skip them with `SKIP_TESTS=1 git push`).
* GitHub Actions: **CI** runs the package tests, checks the Xcode project matches `project.yml`, and builds both apps; **CodeQL** scans the Swift code, the C# code and the workflows (weekly as well); **Dependency review** checks pull requests. **Claude** answers when the owner mentions `@claude` in an issue or pull request (it needs the Claude GitHub App and the `CLAUDE_CODE_OAUTH_TOKEN` secret). Dependabot keeps the SHA-pinned actions up to date. Report vulnerabilities as described in [SECURITY.md](SECURITY.md).
