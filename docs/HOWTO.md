# How to Collimate with Collimation Buddy

Collimation Buddy watches a defocused star through your telescope's eyepiece with an iPhone camera. It tells you which secondary-mirror screw to turn, which way and by how much, until the star's rings are concentric. This guide covers the same ground as **Settings › How to Collimate** in the app, in more detail and with pictures.

It was written for Schmidt-Cassegrain telescopes (SCTs) and tested on a Celestron 8SE.

**Contents**

- [What you need](#what-you-need)
- [The main screen](#the-main-screen)
- [Before you start](#before-you-start)
- [1. Set up the scope camera](#1-set-up-the-scope-camera)
- [2. Center and defocus a star](#2-center-and-defocus-a-star)
- [3. Calibrate the screws](#3-calibrate-the-screws)
- [4. Follow the instructions](#4-follow-the-instructions)
- [5. Finish in Fine mode](#5-finish-in-fine-mode)
- [Reading the status panel](#reading-the-status-panel)
- [Moving the telescope](#moving-the-telescope)
- [Using a remote](#using-a-remote)
- [Night and Day](#night-and-day)
- [Settings](#settings)
- [Recording frames](#recording-frames)
- [Troubleshooting](#troubleshooting)

---

## What you need

- **An SCT.** Collimation Buddy expects the dark shadow of a secondary mirror in the middle of a defocused star.
- **An iPhone** on an eyepiece adapter, with a medium-power eyepiece (about 80×–170×; on an 8" SCT that's a 12–25 mm eyepiece).
- **A bright star**, or an **artificial star** for daytime: a pinhole light or a sunlit ball bearing at least 30 m (100 ft) away.
- **Optional:** a **SkyPortal WiFi module**, so the app can move the scope to keep the star centered.
- **Optional:** an **iPad, Mac or second iPhone** as a remote, so you can see the screen while you stand at the front of the telescope.

You can practise with no telescope at all: turn on **Settings › Simulated Star**. The screenshots in this guide use it.

## The main screen

<img src="images/main-screen.png" width="320" align="right" alt="The scope camera's main screen, with numbered parts">

1. **Status panel.** It shows the measurement (*Shadow offset* in Coarse, *Ring asymmetry* in Fine), the **Steadiness** bar and the **Seeing** rating, plus any warnings. See [Reading the status panel](#reading-the-status-panel).
2. **Zoomed star.** A close-up of the star, to judge the rings by eye.
3. **The star.** The green circle is the edge of the ring the app found and the blue circle is the shadow. The **arrow** points to the thin side of the ring in Coarse mode, or the bright side of the rings in Fine mode. It turns green when the scope is collimated.
4. **Mount arrows.** They appear when a SkyPortal mount is connected. Hold one to move the star that way.
5. **Guidance panel.** Calibration steps, screw instructions, and "Collimated".
6. **Coarse / Fine.** Choose which kind of measurement to make.
7. **Settings.**
8. **Scope Connection.** The mount controls.
9. **Camera.** Exposure, ISO, lens, zoom and focus.

On an iPad, or a Mac with a wide window, the panels sit in a sidebar instead of in sheets.

<br clear="right">

## Before you start

- **Let the telescope cool** for at least 30 minutes, longer in winter. A warm tube makes the star boil, much like bad seeing.
- **Pick a star high in the sky**, ideally above 50°, where the air is steadiest. A 1st or 2nd magnitude star is bright enough. Polaris is a good choice for a mount that doesn't track, because it barely moves. **Find a Star to Collimate On** in the Scope Connection panel lists suitable stars that are up now; see [Moving the telescope](#moving-the-telescope).
- **Use the setup you observe with.** Collimate with the diagonal you normally use, because a diagonal can be slightly off itself.
- **Choose Night or Day** with the moon or sun button: Night for a real star, Day for an artificial one.

## 1. Set up the scope camera

1. Put the eyepiece in the diagonal and clamp the iPhone to it with the adapter. Line the phone's camera up with the eyepiece, so that the whole field is a bright, even circle when you point at the daytime sky.
2. Open Collimation Buddy and choose **Scope Camera**.
3. If the image is upside down or mirrored compared with what you expect, use **Settings › Display**: **Rotate Image 90°**, **Flip Left to Right** and **Flip Top to Bottom**. This only changes how the image looks. The app learns the real directions during calibration.

The app keeps the screen awake while it's open. The scope-camera iPhone stays on the eyepiece from here on, so it's worth setting up a [remote](#using-a-remote) to watch.

## 2. Center and defocus a star

Center the star in the eyepiece, then **turn the focuser until the star becomes a donut** about a quarter of the screen across, with the dark shadow of the secondary in the middle.

![Too little, about right, and too much defocus](images/defocus.png)

- **Too little:** the shadow is small, and a few pixels of error are hard to measure.
- **Too much:** the ring is faint and the star doesn't fit in the view.

<img src="images/camera.png" width="260" align="right" alt="The Camera panel">

Open the **Camera** panel:

- **Auto exposure** (on by default) keeps the ring bright without saturating it. Turn it off to set **Exposure** and **ISO** yourself. The ring should be bright, and grey rather than pure white.
- **Lens** and **Zoom** make the star bigger in the frame. The app measures in pixels, so a bigger star gives a finer measurement. Recalibrate after a big zoom change.
- **Camera focus**: leave it near 1.0 (infinity) and focus with the telescope.

If the star drifts toward the edge, recenter it. A star off center shows coma, which skews the reading. With a SkyPortal mount the app can keep it centered for you.

<br clear="right">

## 3. Calibrate the screws

![The three secondary collimation screws, A, B and C, clockwise from the front](images/screws.png)

The phone, the diagonal and the eyepiece all rotate and mirror the view. So instead of guessing which way each screw moves the star, the app **learns it**. It has to do this once for each setup, and again whenever the setup changes.

<img src="images/calibrating.png" width="260" align="right" alt="Calibrating: Tighten screw A by 1/8 turn">

1. Pick any of the three secondary screws as **A**. Going clockwise as you face the front of the telescope, the next is **B**, then **C**. Remember which is which; a small piece of tape on A helps.
2. Tap **Calibrate** in the guidance panel.
3. **Hold steady** while the app measures the star's pattern.
4. When it asks, **tighten** the named screw by the amount shown: 1/8 turn in Coarse, 1/16 turn in Fine. Clockwise tightens, as you face the front. Keep your hand out of the light path, then tap **Done**.
5. Wait while it measures the effect, then do the same for the next screw. Recenter the star if the turn moved it.

**Hands-free:** turn on **Settings › Voice › Say "Done"** on the device you're near (the iPhone, with AirPods, or the remote), then just say **"done"** after each turn instead of tapping. The app listens only while a step is waiting for a turn, says "OK" when it hears you, and ignores its own voice when it reads the step aloud. The first time, allow the microphone and speech recognition. The words are recognized on the device itself.

After screw C, the app knows how each screw moves the pattern. If calibration fails, for example because the star moved out of view or clouds came over, tap **Try Again**.

**Recalibrate** after you rotate the phone on the eyepiece, change the diagonal or lens, or make a large zoom change. Coarse and Fine keep separate calibrations. **Settings › Clear Screw Calibration** forgets the one for the current mode.

**Has the phone or camera moved?** The app can't see this, so it asks before it uses an earlier calibration: when you start the app, change telescopes, or have had no star for 10 minutes. Tap **It Hasn't Moved** only if it is just as it was when you calibrated. Otherwise tap **Recalibrate**.

<br clear="right">

### Mark the screws on the picture

<img src="images/screw-placing.png" width="260" align="right" alt="Placing screw A: the picture with marks A, B and C around the star, and the question Where is screw A?">

The app can draw screws A, B and C around the star, in the directions they have on the real telescope. It needs your help once:

1. Choose **Settings › Mark Screws on the Picture**.
2. Defocus the star to a donut, and hold a finger in front of the telescope, reaching in from the tube's edge toward screw **A**. One side of the ring goes dark.
3. Tap that side of the ring. You can drag to adjust.
4. Set **Picture Is Mirrored**: on with a star diagonal, off without one. If you flipped the image in Settings, choose the other way around. When the screws are calibrated, the app knows this from the calibration, and shows it instead of asking.
5. Tap **Done**.

The marks belong to the telescope profile. If you turn the phone on the eyepiece, recalibrate, and the marks turn along. Place screw A again if you defocus to the other side of focus, because the shadows then change sides. While the app isn't sure that the phone is where it was, it hides the marks.

## 4. Follow the instructions

<img src="images/instructions.png" width="260" align="right" alt="Screw instructions: Screw B tighten 1/2 turn, Screw A tighten 7/16 turn">

After calibration, the guidance panel shows one or two screws and how far to turn each, for example **Screw B: tighten 1/2 turn**. The app prefers tightening, as Celestron recommends keeping the screws snug.

If you marked the screws on the picture, the screws to turn are pointed out there too, each with a curved arrow and how far to turn it ([example](images/screw-marks.png)).

1. **Make the first adjustment.** If the app says the correction is big, do about half of it, then check again.
2. **Recenter the star** if it moved.
3. **Wait for the reading to settle.** The Steadiness bar fills as the measurements agree. Then follow the next instruction.
4. Repeat. The turns get smaller as you get close.

If the app says **The reading got worse**, check that you turned the right screw the right way. If you did, the phone or camera has probably turned: tap **Recalibrate**. If you didn't, tap **Keep Going** and follow the new instruction.

The screw to turn is also marked on the image once you have [shown the app where the screws are](#mark-the-screws-on-the-picture): yellow to tighten, orange to loosen, with the amount beside it.

With the simulated star, an **Apply** button next to each instruction turns the simulated screw for you. With a real telescope you turn the screw yourself.

**Hearing the instructions.** Turn on **Settings › Voice › Speak Instructions** to hear them, so you can stay at the front of the telescope: "Screw B, tighten a quarter turn." It speaks on the device where it's turned on: the iPhone (with AirPods) or the remote. It also says "Collimated", and tells you when it has lost the star.

**What a miscollimated star looks like.** The app measures how far the shadow sits off center in the ring, as a percentage of the ring's radius:

![Out of collimation, nearly there, and collimated in Coarse mode](images/coarse-patterns.png)

<br clear="right">

<img src="images/collimated.png" width="260" align="right" alt="Collimated in Coarse mode">

When the offset stays below the tolerance for 3 seconds, the app says **Collimated**. The arrow turns green and, if **Sound When Collimated** is on, the app chimes.

Coarse mode gets you close. To finish, tap **Switch to Fine**.

<br clear="right">

## 5. Finish in Fine mode

Fine mode works close to focus. It looks at the bright core and the first few diffraction rings, and measures how much brighter the rings are on one side. That's much more sensitive than the shadow's position, but it needs steady air.

![Out of collimation and collimated in Fine mode](images/fine-patterns.png)

<img src="images/fine-focus.png" width="260" align="right" alt="Fine mode with the focus meter">

1. Switch to **Fine** and focus until only a few rings are left around a bright core. The **Focus** meter helps: turn the focuser until the star size is smallest, and the check mark shows you're at the best focus seen. Tap **Reset** to start the meter over, for example after the seeing has changed.
2. **Calibrate** again. Fine mode keeps its own calibration and uses smaller turns.
3. Follow the instructions as before, until the app says **"The rings are even. You're done."**

If the **Seeing** rating says **Poor** in Fine mode, the air is too unsteady to finish tonight. Coarse is as good as it gets, so come back on a steadier night.

<br clear="right">

## Reading the status panel

![The status panel: the measurement, Steadiness, Seeing, and a warning](images/status-panel.png)

- **Shadow offset** (Coarse) is how far the shadow is off center, as a percentage of the ring's radius. **Ring asymmetry** (Fine) is how much brighter the rings are on one side; 0 means even. Both turn green when they're under the tolerance.
- **Steadiness** fills as recent measurements agree with each other. Wait for it before judging an adjustment.
- **Seeing** rates how much the measurement wobbles from frame to frame, compared with the tolerance you chose:
  - **Good:** the reading settles quickly.
  - **Fair:** it settles, but slowly. Wait a little longer before each adjustment.
  - **Poor:** the wobble is bigger than the tolerance, so the app can't tell whether the scope is collimated that closely. In Coarse mode, wait for the air to calm or choose **Relaxed** tolerance. In Fine mode, finish in Coarse instead.

  The rating ignores turning a screw: it looks only at the fast wobble from the air. It starts over when you change mode or zoom.
- **fps** is how many frames per second the app is analyzing.
- **Warnings** (yellow or orange) explain why a frame couldn't be measured. See [Troubleshooting](#troubleshooting).

**Tolerance** (**Settings › Collimation**) sets how close counts as collimated. **Strict** asks for more. **Standard** is the default. **Relaxed** suits nights of poor seeing.

## Moving the telescope

<img src="images/mount.png" width="260" align="right" alt="The Scope Connection panel">

With a **SkyPortal WiFi module**, the app can move the scope.

1. Set SkyPortal to **Direct** mode and join the scope-camera iPhone to its WiFi network.
2. Open **Scope Connection** (the button with three arrows) and tap **Connect**.
3. Hold an arrow, on the image or in the panel, to move the scope; let go to stop. **Speed** sets how fast it moves.
4. Tap **Calibrate Mount**. The mount moves each axis briefly to learn which way the star moves. After that, each arrow moves the star that way on screen.

Once the mount is calibrated:

- **Recenter Star** brings the star back to the middle.
- **Keep Centered** recenters automatically when the star drifts, which helps when the mount isn't tracking. If the star leaves the view by an edge, the app waits a few seconds, then searches for it: first just past that edge, then in widening squares. If it doesn't find the star nearby, the scope goes back to where it started. A star that disappears from the middle of the view is more likely hidden by a cloud or a hand, so the app doesn't search for it.
- **Recenter While Collimating** (on by default) recenters before each calibration measurement and whenever the star wanders while you turn the screws.

If recentering takes many small moves, or stops with "Recentering is not converging", the mount's gears may have a lot of **backlash**: slack that the motor turns through after each change of direction before the scope follows. Turn on **Settings › Compensate for Backlash**, then calibrate the mount again with the star in view. The app measures the slack of each axis, shows it when calibration ends, and makes up for it when it recenters or searches for the star. The arrows work as before.

**Find a Star to Collimate On** lists bright single stars that are up now, between the lowest and highest altitudes you set (20° and 70° to start), from the iPhone's location. To let the app point the telescope:

1. Put one of the listed stars in the camera's view (the hand control's GOTO is quickest) and tap **Sync**.
2. Tap **Go** on any star. The mount slews there, then recenters or searches for the star if the mount is calibrated.
3. For more confidence, sync on a second star in another part of the sky. That confirms which way each motor turns.

Slewing assumes the telescope is aligned and level. Stay with it while it moves. The list is off while the Sun is up.

In **Day** mode the app turns the mount's tracking off, because an artificial star doesn't move across the sky. If the scope still drifts, turn tracking off on the hand control.

If a command fails, the **Protocol Log** at the bottom of the panel shows what was sent and received. If the connection drops, the app reconnects by itself.

<br clear="right">

## Using a remote

![An iPad remote in landscape, with the controls in a sidebar](images/ipad-sidebar.png)

The scope-camera iPhone is on the eyepiece, and its screen often faces away from you. A **remote** shows the same image and gives you every control.

- **Which devices:** on a second iPhone or a Mac, open Collimation Buddy and choose **Remote Control**; it asks each time the app starts. An iPad is always a remote and doesn't ask. To switch between the two roles later, tap **Settings › Change Role**.
- **Over WiFi:** at home, being on the same WiFi is enough. At the telescope, SkyPortal accepts only one device, so turn on the scope-camera iPhone's **Personal Hotspot** and join the remote to it. The iPhone stays on the SkyPortal WiFi while the remote uses the hotspot.
- **Over Bluetooth:** this needs no WiFi. Turn on **Allow Bluetooth Remotes** in Settings on the iPhone, and **Search over Bluetooth** on the remote. The image is smaller and updates less often, so WiFi is better when you have it. Stay within about 10 m.
- **Pairing:** the first time a remote connects, the iPhone shows a 6-digit PIN. Type it on the remote. After that they connect without a PIN. **Settings › Forget Paired Devices** on the iPhone unpairs them all.
- **Privacy:** the connection is encrypted, over WiFi and Bluetooth. The one weak moment is the first pairing, so pair your devices somewhere private, such as at home.
- **Reconnecting:** if the connection drops, the remote keeps trying to reconnect until it's back or you tap **Stop**.

Both devices must run the same version of Collimation Buddy.

## Night and Day

<img src="images/night-mode.png" width="260" align="right" alt="Night mode tints everything red">

**Night** mode tints the whole interface deep red, to protect your dark adaptation. Turn the screen brightness down as well.

**Day** mode is for an artificial star. It uses normal colors and turns off the mount's tracking when connecting.

Switch with the moon or sun button beside **Coarse** and **Fine**, or in **Settings › Observing**. The app starts in Day mode the first time, and then remembers your choice. After Night mode, the screen that asks for the role is red too.

For a real star, switch to Night before connecting the mount, so that its tracking stays on. If Day mode turned tracking off, turn it back on at the hand control.

<br clear="right">

## Settings

<img src="images/settings-night.png" width="260" align="right" alt="The Settings panel in Night mode">

- **Observing:** Night or Day.
- **Collimation:** **Tolerance** (Strict, Standard or Relaxed), **Calibrate Screws** or **Clear Screw Calibration**, and **Sound When Collimated**.
- **Mount:** **Compensate for Backlash** (off by default); see [Moving the telescope](#moving-the-telescope).
- **Voice:** **Speak Instructions** and **Say "Done"**, each on this device only. Speech plays even when the device is set to silent.
- **Recording:** **Record Frames**; see below.
- **Display:** **Zoomed Star** (the close-up in the corner), plus rotating and flipping the image.
- **Remote Control:** **Allow Bluetooth Remotes**, **Paired Devices** and **Forget Paired Devices**.
- **Simulated Star:** practise with a computer-generated star, and a simulated mount when you connect.
- **Change Role:** switch between Scope Camera and Remote Control.
- **How to Collimate:** the in-app version of this guide.
- **About Collimation Buddy:** the version, links to the user guide, privacy policy and source code, and credit for the software and data the app uses. It is also on the app's first screen.

<br clear="right">

## Recording frames

**Settings › Record Frames** saves what the camera sees, with the app's measurements, on the scope-camera iPhone in **Files › On My iPhone › Collimation Buddy › Recordings**. It records about 3 frames a second, up to 600 frames. While it's recording, the status panel shows **REC** and a frame count.

Recordings help tune when the app says Collimated. A minute of a real star in Coarse mode and in Fine mode, before and after collimating, is ideal. The README explains how to replay a recording on a Mac.

## Troubleshooting

| You see | What to do |
| --- | --- |
| **No star found.** | Center a bright star and defocus it. Check that the camera lines up with the eyepiece, and that the exposure isn't too short. |
| **Overexposed.** | Lower the exposure or ISO, or turn on Auto exposure. |
| **Star is near the edge.** | Recenter the star, by hand or with **Recenter Star**. |
| **No central shadow.** | Defocus further. If you're close to focus on purpose, switch to **Fine**. |
| **This doesn't look like a defocused SCT star.** | The ring and shadow sizes don't fit an SCT. Check that you're on a single star, and defocus more. |
| **Unsteady image (seeing or clouds).** | The ring's edges don't form a clean circle. Wait for steadier air, or for the cloud to pass. |
| **Seeing: Poor** | See [Reading the status panel](#reading-the-status-panel). |
| The instructions keep changing | Wait for the Steadiness bar to fill before each adjustment. Choose Relaxed tolerance on a poor night. |
| The instructions seem wrong, or don't converge | Recalibrate: the phone may have rotated on the eyepiece. Make sure A, B and C are the same screws you used when calibrating. |
| Calibration failed | The star moved, faded or left the view. Recenter it and tap **Try Again**. |
| A remote can't find the iPhone | Check that both are on the same WiFi or hotspot, or use Bluetooth. Make sure both run the same version. |
| "Local network access is off" | Turn Collimation Buddy on in **Settings › Privacy & Security › Local Network** on that device (on a Mac, in System Settings). |
