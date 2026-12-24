# Using Collimation Buddy as a Camera or a Remote

Collimation Buddy usually runs on two devices. One is the **scope camera**: it sits at the telescope, watches the star and moves the mount. The other is a **remote**: it shows the same image and controls, so you can work from the front of the telescope, where the screws are.

This guide explains how to set up each role on an iPhone, an iPad and a Mac, and how to connect them. For the collimation itself (defocusing, calibrating the screws and following the instructions), see [How to Collimate](docs/HOWTO.md).

**Contents**

- [Which device does what](#which-device-does-what)
- [Choose your setup](#choose-your-setup)
- [Before the first night](#before-the-first-night)
- [Starting the app and choosing a role](#starting-the-app-and-choosing-a-role)
- [iPhone as the scope camera](#iphone-as-the-scope-camera)
- [Mac as the scope camera](#mac-as-the-scope-camera)
- [iPad as a remote](#ipad-as-a-remote)
- [iPhone as a remote](#iphone-as-a-remote)
- [Mac as a remote](#mac-as-a-remote)
- [Connecting a remote](#connecting-a-remote)
- [Working with a remote](#working-with-a-remote)
- [Day and Night](#day-and-night)
- [Moving the telescope](#moving-the-telescope)
- [A session from start to finish](#a-session-from-start-to-finish)
- [Troubleshooting](#troubleshooting)

---

## Which device does what

| Device | Scope camera | Remote | Needs |
|---|---|---|---|
| iPhone | Yes, with its own back camera | Yes | iOS 18 or later |
| iPad | No | Yes, always | iPadOS 18 or later |
| Mac | Yes, with an astronomy or USB camera plugged in | Yes | macOS 15 or later |

- **You need one scope camera.** It can work alone, without a remote.
- **A remote needs a scope camera.** It has no camera of its own and never talks to the telescope directly. Everything goes through the scope camera.
- **You can connect more than one remote.** They all show the same session, and any of them can control it.

A Windows PC can also be a scope camera, but it can't be used with a remote. See the [README](README.md#windows-in-progress).

## Choose your setup

| You have | Scope camera | Remote | Connect them with |
|---|---|---|---|
| An iPhone and an iPad, Mac or second iPhone, no SkyPortal | iPhone on the eyepiece | The other device | The same WiFi, the iPhone's Personal Hotspot, or Bluetooth |
| The same, with a SkyPortal WiFi module | iPhone on the eyepiece, joined to SkyPortal | The other device | The iPhone's Personal Hotspot, or Bluetooth |
| A Mac with an astronomy or USB camera, no SkyPortal | Mac | iPad, iPhone or another Mac | The same WiFi, or Bluetooth |
| The same, with a SkyPortal WiFi module | Mac, joined to SkyPortal | iPad, iPhone or another Mac | Bluetooth |
| Only an iPhone | iPhone on the eyepiece | None | Turn on **Speak Instructions** and listen instead |

SkyPortal changes the connection because it accepts only one device: the scope camera.

## Before the first night

Do this indoors, with the lights on:

1. **Install the same version of Collimation Buddy on every device.** The version is at the bottom of **Settings** in the app.
2. **Turn on the simulated star.** On the scope camera, open **Settings** and turn on **Simulated Star**. You get a computer-generated star and, when you tap **Connect** in the mount panel, a simulated mount. You need no telescope or camera.
3. **Connect and pair the remote**, as described in [Connecting a remote](#connecting-a-remote). You enter the PIN only once, and home is the safest place to do it.
4. **Try the connection you will use at the telescope.** If that is Bluetooth, turn it on now on both devices.
5. **Answer the permission questions** (see below), so they don't come up in the dark.
6. **Collimate the simulated star once.** An **Apply** button beside each instruction turns the simulated screw.
7. **Turn Simulated Star off again** before you use the telescope.

### Permissions

The app asks for each of these the first time it needs it:

| Permission | Device | What it is for |
|---|---|---|
| Camera | Scope camera (on a Mac, only for ordinary USB cameras) | Seeing the star |
| Local Network | Both | Connecting over WiFi, and SkyPortal |
| Bluetooth | Both, if you use Bluetooth | Connecting without WiFi |
| Location | Scope camera | Listing the stars that are up now |
| Microphone and Speech Recognition | The device where you turn on **Say "Done"** | Hearing "done" |

If you refused one by mistake, allow it in **Settings › Privacy & Security** (on a Mac, **System Settings › Privacy & Security**).

## Starting the app and choosing a role

- **On an iPhone or a Mac**, the app asks **Use this device as** every time it starts. Choose **Scope Camera** or **Remote Control**.
- **On an iPad**, it doesn't ask. An iPad is always a remote, and opens at the list of scope cameras.

To switch roles without restarting the app, tap **Change Role**. It is at the bottom of **Settings**, and on a remote that isn't connected yet it is also at the top of the window. Changing role on the scope camera stops the camera and the mount, and disconnects its remotes.

## iPhone as the scope camera

Use this when the iPhone looks through the eyepiece.

### Set it up

1. Put a medium-power eyepiece in the diagonal and attach the iPhone with an eyepiece adapter. Line up the iPhone's back camera with the eyepiece.
2. Open Collimation Buddy and choose **Scope Camera**.
3. Center a bright star and defocus it into a donut about a quarter of the screen across.
4. If the image is turned or mirrored, use **Rotate Image 90°**, **Flip Left to Right** or **Flip Top to Bottom** in **Settings › Display**. Remotes show the image the same way.
5. Open **Camera** and check the picture:
   - **Auto exposure** is best left on. It adjusts the exposure in Coarse mode only. In Fine mode, if the rings are too faint or too bright, turn it off and set **Exposure** and **ISO** yourself.
   - **Lens** (on iPhones that offer a telephoto) and **Zoom** make the star larger.
   - Leave **Camera focus** near 1.0 and focus with the telescope.

### Keep it running

- **Keep Collimation Buddy open on the screen.** If you switch to another app or lock the iPhone, the camera stops, remotes are disconnected and the mount is stopped and disconnected. When you come back, the camera starts again and remotes can reconnect, but you must connect the mount again.
- The app keeps the screen awake while it is open, which uses battery. Start with a full charge or attach a battery pack.
- Don't turn the iPhone on the eyepiece after you calibrate the screws. If it moves, calibrate again.

### Let remotes connect

Remotes on the same WiFi find the iPhone by themselves. For Bluetooth, turn on **Settings › Remote Control › Allow Bluetooth Remotes**.

While a remote is connected, a small device symbol and the number of remotes appear in the status panel at the top.

## Mac as the scope camera

Use this when an astronomy camera or a USB camera takes the place of the eyepiece.

> [!NOTE]
> The Mac's cameras have not been tested on real hardware yet. Try yours indoors first. The README's [Supported cameras](README.md#supported-cameras) table shows the status of each kind.

### Which camera

- **ZWO ASI** and **Player One** cameras work without extra software.
- **ToupTek** and **QHYCCD** cameras need their maker's software on the Mac. Install it as described in the app under **Settings › How to Collimate › Using a Camera on a Mac**, turn on **Use Installed Camera Software** in Settings, then quit and reopen the app.
- **Ordinary USB cameras** that work as a webcam can also be used, such as many planetary and guide cameras. Choose one whose exposure can be set. Otherwise the star will usually be too bright.

If several are plugged in, the app takes the first it finds in this order: ZWO, Player One, ToupTek, QHYCCD, USB camera. It never uses the Mac's built-in camera, or an iPhone as a webcam. To use an iPhone, run Collimation Buddy on it as the scope camera instead.

### Set it up

1. Take the diagonal off and put the camera in its place, at prime focus.
2. Plug the camera into the Mac by USB. Close other programs that use it.
3. Open Collimation Buddy and choose **Scope Camera**. If no camera is plugged in, the app says so and looks again every few seconds.
4. Check that **Simulated Star** is off in Settings.
5. Center a bright star and defocus it into a donut about a quarter of the image across.
6. If the image is turned or mirrored, correct it in **Settings › Display**.
7. Open the camera controls:
   - **Gain** takes the place of ISO. **Auto exposure** works as on the iPhone.
   - **Zoom** is 1× (the whole sensor) or 2× (its center, twice as large). Narrow USB cameras offer only 1×.
   - There are no lens or focus controls.

### Keep it running

- **Keep the window open.** Unlike on an iPhone, the camera keeps running when the window is hidden or another app is in front, so a remote can keep using it.
- **Don't let the Mac sleep.** Plug it in and leave the lid open. The app keeps the display awake only while it is in front. If the Mac does go to sleep, the app first stops a mount that it is moving and turns **Keep Centered** off.
- If the camera is unplugged, plug it back in and the app carries on. After any other camera problem, turn **Simulated Star** on and off in Settings to try again.

### Let remotes connect

Remotes on the same WiFi as the Mac find it by themselves. If the Mac is on the SkyPortal WiFi, turn on **Settings › Remote Control › Allow Bluetooth Remotes** and connect the remote over Bluetooth.

## iPad as a remote

![An iPad remote in landscape, with the controls in a sidebar](docs/images/ipad-sidebar.png)

1. Open Collimation Buddy. It goes straight to **Connect to Remote**, the list of scope cameras.
2. Tap your iPhone or Mac in the list, and enter its PIN the first time.

**Hold the iPad in landscape** if you can. When the window is wide enough, the controls sit in a sidebar beside the image, with **Mount**, **Camera** and **Settings** tabs. In portrait, or in a narrow window, buttons below the image open the same panels.

The large screen makes the iPad the best remote for judging the rings by eye. The zoomed star in the corner helps too.

## iPhone as a remote

1. On the second iPhone, open Collimation Buddy and choose **Remote Control**.
2. Tap the scope camera in the list, and enter its PIN the first time.

The screen looks like the one on the scope camera, with a **Disconnect** button added at the top. The buttons at the bottom open **Settings**, the mount panel and **Camera**.

An iPhone fits in a pocket, so it also works well for listening: turn on **Speak Instructions** and use AirPods.

## Mac as a remote

1. Open Collimation Buddy and choose **Remote Control**.
2. Click the scope camera in the list, and enter its PIN the first time.
3. Make the window wide to get the sidebar with **Mount**, **Camera** and **Settings**.

When the mount is connected, you can use the keyboard:

| Key | What it does |
|---|---|
| Arrow keys (hold) | Move the star; let go to stop |
| Space | Stop the mount |
| R | Recenter the star, once the mount is calibrated |

Click the image first if the keys do nothing. The same keys work when the Mac is the scope camera, and on an iPad with a keyboard.

## Connecting a remote

First open the app on the scope camera and choose **Scope Camera**. Then use one of these three ways.

### Over the same WiFi

Best at home, or wherever both devices can join one network.

1. Join both devices to the same WiFi.
2. On the remote, tap the scope camera in the list. It is marked **WiFi**.

Some guest and public networks stop devices from seeing each other. Use another way there.

### Over the iPhone's Personal Hotspot

Best at the telescope when the scope camera is an iPhone. It gives a larger, faster image than Bluetooth. The iPhone's mobile plan must allow Personal Hotspot.

1. On the scope-camera iPhone, turn on **Personal Hotspot** in the iPhone's Settings and allow others to join.
2. If you use SkyPortal, join the iPhone to the SkyPortal WiFi. It can use both at once.
3. On the remote, join the iPhone's hotspot in the WiFi settings.
4. Open Collimation Buddy on the remote and tap the iPhone in the list.

If the iPhone doesn't appear, use Bluetooth.

### Over Bluetooth

Works anywhere, without WiFi. Use it when the scope camera is a Mac on the SkyPortal WiFi.

1. On the scope camera, turn on **Settings › Remote Control › Allow Bluetooth Remotes**.
2. On the remote, turn on **Search over Bluetooth** below the list of scope cameras.
3. Tap the scope camera marked **Bluetooth**.

Don't pair the devices in the Bluetooth settings of iOS or macOS. The app does it all. Stay within about 10 m. The image is smaller and updates less often than over WiFi, but every control works.

Both choices are remembered for next time.

### Pairing with a PIN

The first time a remote connects, the scope camera shows a **Pairing Request** with a 6-digit PIN.

1. Check that the name in the request is your remote.
2. Type the PIN on the remote and tap **Pair**. You have 3 minutes.

After that, this remote connects without a PIN, over WiFi or Bluetooth. Each remote pairs once with each scope camera.

- After three wrong PINs, pairing pauses for half a minute, and longer each time it happens again.
- To unpair every remote, tap **Settings › Forget Paired Devices** on the scope camera.
- The connection is encrypted. Its one weak moment is the first pairing, so do that somewhere private.

### Reconnecting and disconnecting

- When you open a remote, it connects by itself to the scope camera it used last, as soon as it finds it.
- If the connection drops, the remote keeps trying until the scope camera is back. Tap **Stop** to give up.
- If the connection drops while you hold an arrow, the mount stops by itself.
- **Disconnect** on the remote ends the connection. The remote then stays disconnected until you tap a scope camera. The scope camera carries on.

## Working with a remote

A remote controls the session on the scope camera, so a change on one device shows on all of them. A few things belong to one device:

| Belongs to the session (the same on all devices) | Only on the scope camera | Separate on each device |
|---|---|---|
| Coarse or Fine, Day or Night | Rotating and flipping the image | **Zoomed Star** |
| Calibrating and following the screw instructions | **Allow Bluetooth Remotes** and **Forget Paired Devices** | **Speak Instructions** |
| Camera settings | **Use Installed Camera Software** (Mac) | **Say "Done"** |
| All mount controls and **Compensate for Backlash** | The collimated chime (you turn it on or off from any device) | |
| Tolerance, telescope profiles, history and recording | Saved recordings, profiles and history | |

### Hear the instructions

Turn these on in **Settings › Voice** on the device you can hear, and only there:

- **Speak Instructions** reads each screw instruction aloud. It works with AirPods, and speaks even when the device is set to silent.
- **Say "Done"** lets you say "done" after turning a screw during calibration, instead of tapping **Done**.

With both on, you can keep your hands at the front of the telescope.

## Day and Night

Tap the sun or moon button beside **Coarse** and **Fine** to switch, or use **Settings › Observing**. The button shows the mode it switches to. The change applies to the scope camera and all connected remotes.

- **Day** is for an artificial star. It uses normal colors and turns the mount's tracking off.
- **Night** is for a real star. It tints the session deep red to protect your night vision. Turn the screen brightness down as well.

The app starts in Day the first time. After that, the scope camera remembers your choice.

> [!IMPORTANT]
> For a real star, switch to **Night before you connect the mount**. Day mode turns the mount's tracking off, and going back to Night doesn't turn it on again. If that happens, turn tracking back on at the hand control.

## Moving the telescope

With a SkyPortal WiFi module, you can move the telescope from the scope camera or any remote.

1. Set SkyPortal to **Direct** mode.
2. Join the **scope camera** to the SkyPortal WiFi. Don't join the remote to it, because SkyPortal accepts only one device.
3. For a real star, switch to **Night**.
4. On either device, open the mount panel (the button with arrows, or the **Mount** tab) and tap **Connect**.
5. Hold an arrow to move the telescope, and let go to stop. The stop button in the middle stops everything.
6. With the star in view, tap **Calibrate Mount**. After that, each arrow moves the star that way on the screen, and **Recenter Star** and **Keep Centered** work.

If the mount's gears have a lot of slack (backlash), the motor turns for a moment after each change of direction before the telescope follows, and recentering takes many small moves. To correct for that:

1. Turn on **Settings › Compensate for Backlash**. It is off to start with, and you can change it from any device.
2. With the star in view, calibrate the mount again. The app measures the slack of each axis and shows it in the mount panel when it finishes.

The app then makes up for the slack when it recenters the star or searches for it. The arrows work as before. This has been tried only with a simulated mount so far.

**Find a Star to Collimate On** can also point the telescope at a star. Someone must stay with the telescope while it moves, even when you control it from a remote. See [Moving the telescope](docs/HOWTO.md#moving-the-telescope) in How to Collimate.

## A session from start to finish

This example uses an iPhone on the eyepiece, a SkyPortal module and an iPad.

1. Let the telescope cool for at least 30 minutes, and align it with the hand control.
2. Attach the iPhone to the eyepiece. Turn on its Personal Hotspot, then join it to the SkyPortal WiFi.
3. Open Collimation Buddy on the iPhone, choose **Scope Camera** and switch to **Night**.
4. Join the iPad to the iPhone's hotspot, open Collimation Buddy and tap the iPhone in the list.
5. From here on, use the iPad. Open **Mount** and tap **Connect**.
6. Center a bright star and defocus it into a donut. Tap **Calibrate Mount**.
7. Stand at the front of the telescope with the iPad in view. Tap **Calibrate** and tighten each screw as asked, tapping **Done** each time.
8. Follow the screw instructions until the app says **Collimated**.
9. Tap **Switch to Fine**, focus until only a few rings are left, and calibrate again. Follow the instructions until the app says you're done.
10. Disconnect the mount in the mount panel, then close the app on both devices.

With a Mac as the scope camera, plug the camera into the Mac in step 2 and join the Mac to the SkyPortal WiFi. Connect the iPad over Bluetooth in step 4.

## Troubleshooting

### The remote can't find the scope camera

1. Check that the scope camera shows the live image, not the role question. On an iPhone, the app must be open on the screen.
2. Over WiFi, check that both devices are on the same network or that the remote has joined the iPhone's hotspot.
3. If the scope camera is on the SkyPortal WiFi, use the hotspot (iPhone only) or Bluetooth.
4. Over Bluetooth, check that **Allow Bluetooth Remotes** is on at the scope camera, **Search over Bluetooth** is on at the remote, and the devices are within about 10 m.
5. Check **Privacy & Security › Local Network** and **Bluetooth** in the settings of both devices.

### Other problems

| You see | What to do |
|---|---|
| "Local network access is off", or macOS is blocking it | Turn Collimation Buddy on in **Privacy & Security › Local Network**. On a Mac, then quit and reopen the app. |
| "The scope camera runs a different version" | Update Collimation Buddy on both devices. |
| "Wrong PIN" or "Too many wrong PINs" | Wait, then tap the scope camera again to get a new PIN. The wait is half a minute at first and up to 5 minutes later. |
| "Could not verify the scope camera" | Tap **Forget Paired Devices** on the scope camera, then pair again. This unpairs all remotes. |
| The remote keeps disconnecting | Move closer, or use WiFi instead of Bluetooth. Check that the iPhone at the telescope hasn't been locked or switched to another app. |
| The image on the remote is slow or coarse | That is normal over Bluetooth. Use the same WiFi or the hotspot if you can. |
| "Another app is using the camera" (iPhone) | Close the other app. The camera comes back when it is done. |
| The iPhone is too hot | Let it cool down. The camera is off until then. |
| "No camera found" (Mac) | Check the USB cable, and that other programs aren't using the camera. For ToupTek and QHYCCD, check **Use Installed Camera Software**. |
| "Camera access is off" | Allow the camera in **Privacy & Security › Camera**. |
| "This camera sets its own exposure" (Mac) | The camera's exposure can't be set. Use another camera if the star is too bright. |
| Recentering takes many small moves, or stops with "Recentering is not converging" | The mount's gears may have a lot of slack. Turn on **Settings › Compensate for Backlash**, then calibrate the mount again. |
| The star drifts after you connect the mount | Day mode may have turned tracking off. Switch to **Night**, then turn tracking on at the hand control. |
| A chime plays at the telescope but not on the remote | The chime plays only on the scope camera. Turn on **Speak Instructions** on the remote to hear when it is collimated. |

For problems with the star or the measurements, see [Troubleshooting](docs/HOWTO.md#troubleshooting) in How to Collimate.
