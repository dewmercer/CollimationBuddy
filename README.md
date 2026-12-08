# Collimation Buddy

Collimation Buddy is an iOS app that aids in the collimation of SCT telescopes. It has been tested on a Celestron 8SE.

## Functionality

* Employs an iPhone looking through the eyepiece of the telescope at a defocused star to analyze the Airy disk of the defocused star and aid in collimation of the scope.
* The app can be remoted to an iPad or Mac to display the image and to provide all controls.
* If the telescope is fitted with a SkyPortal WiFi Module the app will allow you to move the scope to recenter the star in the image.
* The app will provide an indication of which way the secondary mirror needs to be moved as well as when collimation has been achieved.

## Using it

1. Attach the iPhone to a medium-power eyepiece, open Collimation Buddy and choose **Scope Camera**.
2. Center a bright star (or an artificial star in **Day** mode) and defocus it into a donut about a quarter of the screen across.
3. Tap **Calibrate** and tighten each secondary screw by the small amount asked, so the app learns how your screws move the pattern.
4. Follow the screw instructions until the app says **Collimated**, then switch to **Fine**, focus until the **Focus** meter's star size is smallest, calibrate again and repeat for the final touch.

The zoomed view of the star in the corner of the image helps judge the rings by eye (**Settings › Display › Zoomed Star** turns it off on that device).

**How to Collimate** in Settings explains each step in the app. [docs/HOWTO.md](docs/HOWTO.md) is a fuller guide with pictures.

### Remote control

Choose **Remote Control** on an iPad (or run the Mac app) to see the image and use every control. On a wide screen (iPad in landscape, a wide Mac window) the mount, camera and settings panels sit in a sidebar beside the image instead of in sheets. If the connection drops, the remote keeps trying to reconnect to the same scope camera until it is back or you tap **Stop**. SkyPortal accepts only one device, so at the telescope turn on the iPhone's Personal Hotspot and join the iPad or Mac to it.

### SkyPortal

With SkyPortal in Direct mode and the scope-camera iPhone on its WiFi, the arrows button connects to the mount (`1.2.3.4:2000`, Celestron AUX protocol). Hold the arrows to move the scope; **Calibrate Mount** learns how each axis moves the star, after which **Recenter** and **Keep Centered** keep the star in the middle. **Recenter While Collimating** (on by default) recenters before each screw-calibration measurement and whenever the star wanders off center while you adjust the screws, since an off-center star shows coma that skews the reading. If the SkyPortal connection drops (or the mount stops answering), the app reconnects by itself and turns tracking off and Keep Centered back on as before. The Mount panel's protocol log shows every command sent and received.

### Night and Day

**Night** mode tints the whole interface deep red. **Day** mode is for an artificial star and turns the mount's tracking off.

## Tuning with recordings

The thresholds for "Collimated" are first estimates. **Settings › Record Frames** saves what the camera sees (about 3 frames a second, PNG plus the app's measurements) on the iPhone in *Files › On My iPhone › Collimation Buddy › Recordings*. Copy a recording to a Mac and run:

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
* Mount automation tests run in virtual time (`VirtualMountClock`), so timed moves are exact and the tests are fast and do not depend on machine load.
* `Tools/render-app-icon.sh` regenerates the Airy disk app icons.
* `Tools/testflight.sh [ios|mac|all]` archives the apps and uploads them to App Store Connect for TestFlight (the build number is the date and time; `ARCHIVE_ONLY=1` skips the upload). The privacy policy for the App Store listing is [PRIVACY.md](PRIVACY.md).
