# Collimation Buddy Privacy Policy

_Effective 25 December 2026_

Collimation Buddy helps you collimate a Schmidt-Cassegrain telescope with an iPhone at the
eyepiece and, optionally, an iPad, Mac or second iPhone as a remote. This policy explains what
the app does with information on your devices.

## The short version

- **The developer collects no data.** Collimation Buddy has no accounts, no analytics, no
  advertising, no crash-reporting service and no third-party code that collects data.
- **The app does not connect to any server.** It talks only to your telescope's SkyPortal WiFi
  module and to your own devices running Collimation Buddy.
- **Everything the app keeps stays on your device**, and is deleted when you delete the app.

## What the app uses and why

### Camera (iPhone)

The app analyzes the camera image of a defocused star to measure collimation. Frames are
analyzed on the iPhone and are not saved, except:

- **Collimation history:** a small picture of the star at the start and end of each
  collimation session, kept with that session's readings.
- **Record Frames:** when you turn this on in Settings, frames are saved to the app's folder in
  the Files app (On My iPhone › Collimation Buddy › Recordings) until you delete them.

When a remote is connected, the live image is sent to that remote (see *Connecting your devices*).

### Location (iPhone)

With your permission, the app reads your approximate location (to about a kilometer) to work out
which stars are above your horizon, suggest stars to collimate on and point the telescope at them.
The last location is saved on the iPhone so suggestions work before a new fix arrives, and is
shown on a connected remote. It is never sent anywhere else. You can turn off location access in
iOS Settings at any time; the rest of the app keeps working.

### Microphone and speech recognition (optional)

Only if you turn on **Say "Done"** in Settings, the app listens while a calibration step waits
for you to turn a screw, so you can say "done" instead of tapping. It listens for that word only,
and does not record or save audio. Speech is recognized on your device whenever your device
supports on-device recognition. On devices that don't, Apple's speech recognition service
processes the audio under [Apple's privacy policy](https://www.apple.com/legal/privacy/); the
developer never receives it.

### Local network and Bluetooth

The app uses your local network to talk to the telescope's SkyPortal WiFi module and, with
Bluetooth or the local network, to connect your remote devices. Nothing is sent over the internet.

### Connecting your devices

A remote connects to the iPhone at the telescope only after you enter the PIN shown on that
iPhone. The connection between them is encrypted. The remote receives the live camera image,
the measurements, the settings, your collimation history and the iPhone's approximate location,
so it can show and control everything the iPhone does. The remote keeps none of it; it stores only its
pairing with the iPhone and its own display preferences.

## What is stored on your devices

On the iPhone at the telescope: your settings, telescope profiles (calibrations, camera and image
settings), collimation history with its pictures, the last approximate location, pairings with
your remotes, and any frames you recorded. On a remote: its pairings and display preferences.
Pairings are kept in the Keychain, or with the settings on a Mac that gives the app no Keychain
of its own. iOS can keep Keychain items after an app is deleted; if you install the app again, it
erases them and starts unpaired.

Other apps by the same developer, installed on the same device, can read your telescopes' names,
calibrations and image orientation, so that you don't have to calibrate again in each app. No other
app can, and nothing leaves the device.

Delete individual history sessions, recordings or profiles in the app or the Files app, or delete
everything by deleting the app. The calibrations shared with the developer's other apps go with the last
of those apps on an iPhone; on a Mac, delete the folder
`~/Library/Group Containers/group.org.davemercer.telescope`.

## Children

The app does not collect personal information from anyone, including children.

## Changes

If this policy changes, the new version will be published here with a new effective date.

## Contact

Questions about this policy: open an issue at
<https://github.com/dewmercer/CollimationBuddy/issues>.
