// Packages/CollimationKit/Sources/CollimationUI/HelpView.swift
//
// Purpose:
//   The help: its topics and the view that shows them.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import SwiftUI

/// How to use the app, by topic.
struct HelpView: View {
    var body: some View {
        List(HelpTopic.all) { topic in
            NavigationLink {
                HelpTopicView(topic: topic)
            } label: {
                Label(topic.title, systemImage: topic.systemImage)
            }
        }
        .navigationTitle("How to Collimate")
    }
}

struct HelpTopicView: View {
    let topic: HelpTopic

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 14) {
                ForEach(Array(topic.paragraphs.enumerated()), id: \.offset) { _, p in
                    Text(LocalizedStringKey(p))
                        .fixedSize(horizontal: false, vertical: true)
                }
            }
            .padding()
            .frame(maxWidth: 640, alignment: .leading)
            .frame(maxWidth: .infinity)
        }
        .navigationTitle(topic.title)
    }
}

struct HelpTopic: Identifiable {
    let title: String
    let systemImage: String
    /// Markdown paragraphs.
    let paragraphs: [String]

    var id: String { title }

    /// The topics in the order they are listed.
    static let all: [HelpTopic] = [
        HelpTopic(title: "Getting Started", systemImage: "play.circle", paragraphs: [
            "Collimating an SCT means tilting the **secondary mirror** (the three screws in the center of the corrector plate) until a defocused star's rings are perfectly concentric. Only ever adjust the secondary screws.",
            "1. Let the telescope cool for at least 30 minutes. Pick a bright star high in the sky, or an artificial star at least 30 m (100 ft) away for Day mode.",
            "2. Use a medium-power eyepiece and attach the iPhone with an eyepiece adapter. Open Collimation Buddy and choose **Scope Camera**.",
            "3. Center the star, then turn the focuser until the star becomes a donut about a quarter of the screen across, with the dark shadow of the secondary in the middle.",
            "4. Check **Camera**: Auto Exposure keeps the ring bright without saturating it. Tap **Calibrate** to teach the app your screws, then follow its instructions.",
        ]),
        HelpTopic(title: "Coarse and Fine", systemImage: "circle.circle", paragraphs: [
            "**Coarse** works on a well-defocused star. It measures how far the shadow of the secondary sits off center in the bright ring, as a percentage of the ring's radius.",
            "**Fine** works close to focus, where you see a bright core with a few thin rings around it. It measures how much brighter the rings are on one side. Fine needs steady air; on a night of poor seeing, Coarse is the better guide.",
            "When Coarse says **Collimated**, focus until only a few rings are left, switch to **Fine**, and calibrate again (Fine keeps its own calibration).",
        ]),
        HelpTopic(title: "Calibrating the Screws", systemImage: "scope", paragraphs: [
            "The phone and the star diagonal rotate and mirror the view, so the app learns how each screw moves the pattern instead of guessing.",
            "During calibration the app measures the pattern, then asks you to tighten each screw by a small amount (1/8 turn in Coarse, 1/16 in Fine). Turn it, keep your hand clear of the light path, tap **Done**, and wait while it measures. Recenter the star if it moved.",
            "To keep your hands on the screws, turn on **Say \u{201C}Done\u{201D}** in Settings on the device you're near (the iPhone with AirPods, or the remote) and say \u{201C}done\u{201D} instead of tapping Done. It listens only while a step waits for a turn, answers \u{201C}OK\u{201D}, and ignores its own voice. The first time, allow the microphone and speech recognition.",
            "Recalibrate after rotating the phone on the eyepiece, changing the diagonal, the lens, or a large zoom change.",
            "The app can't see whether the phone or camera has moved, so it asks before it uses an earlier calibration: when you start the app, change telescopes, or have had no star for 10 minutes. Tap **It Hasn\u{2019}t Moved** only if it is just as it was when you calibrated; otherwise tap **Recalibrate**.",
            "If the app says **The reading got worse**, check that you turned the right screw the right way. If you did, tap **Recalibrate**. If you didn't, tap **Keep Going** and follow the new instruction.",
            "To see the screws on the picture, choose **Mark Screws on the Picture** in Settings. Then hold a finger in front of the telescope, reaching in from the tube\u{2019}s edge toward screw A, and tap the side of the ring that goes dark. **Picture Is Mirrored** tells the app how the optics flip the view: on with a star diagonal, off without one. A calibration checks this, and corrects it if needed.",
            "The marks stay right when you turn the phone and recalibrate. Place screw A again if you go to the other side of focus, because the shadows then change sides. The marks are hidden while the app doesn\u{2019}t know whether the phone has moved.",
        ]),
        HelpTopic(title: "Telescope Profiles", systemImage: "binoculars", paragraphs: [
            "Each telescope keeps its own profile: the screw calibrations, image orientation, camera settings and mount calibration. Your first setup is in **My Telescope**.",
            "When you start using another telescope, open Settings and tap **New Profile…** under Telescope. Name it, and the app switches to it, uncalibrated. Set the orientation and camera, then calibrate the screws and the mount.",
            "To go back to a telescope, choose it in **Profile**. Everything you set up for it comes back.",
            "To remove a telescope, choose it in Profile and tap **Delete**. Its calibrations are lost. The last profile can't be deleted.",
        ]),
        HelpTopic(title: "History", systemImage: "clock.arrow.circlepath", paragraphs: [
            "Each time you collimate, the app records how far off the telescope was when you started (its first steady reading) and the reading when it reached **Collimated**, with a picture of the star at each.",
            "Open it in Settings › Telescope › **History**. The chart shows the error on arrival from one session to the next, so you can see how fast the telescope drifts. Compare sessions with similar seeing: poor seeing makes a scope look worse than it is.",
            "Tap a session to see its before and after pictures. Swipe left to delete one, for example a reading taken on a star too low in the sky.",
            "Each telescope profile keeps its own history. The simulated star is not recorded.",
        ]),
        HelpTopic(title: "Following the Instructions", systemImage: "arrow.triangle.turn.up.right.circle", paragraphs: [
            "After calibration the app names one or two screws and how far to turn them, for example \"Screw B: tighten 1/4 turn\". It prefers tightening, as Celestron recommends keeping the screws snug.",
            "Make the first adjustment, recenter the star if needed, and wait for the reading to settle (the steadiness bar). Then follow the next instruction. Turns shrink as you get close.",
            "Turn on **Speak Instructions** in Settings to hear each instruction, so you can stay at the front of the telescope. It speaks on the device where it is on: the iPhone (with AirPods) or the iPad.",
            "The screw to turn is also marked on the image, with how far and which way: yellow to tighten, orange to loosen. Clockwise is as you face the front of the telescope.",
            "The yellow arrow on the image points toward the thin side of the ring. It turns green, and the app chimes, when the scope stays collimated for 3 seconds.",
            "**Tolerance** in Settings sets how close counts as collimated. Strict asks for more; Relaxed suits nights of poor seeing.",
        ]),
        HelpTopic(title: "Seeing", systemImage: "wind", paragraphs: [
            "Unsteady air makes the star's pattern shimmer, so each frame's measurement wobbles. Next to the steadiness bar, **Seeing** rates that wobble against the tolerance you chose: **Good**, **Fair** or **Poor**. It takes a few seconds to appear, and starts over when you change mode or zoom.",
            "**Good**: the reading settles quickly. **Fair**: it settles, but slowly; wait a little longer before each adjustment. **Poor**: the wobble is bigger than the tolerance, so the reading can't tell whether the scope is collimated that closely.",
            "In Fine mode, poor seeing means Fine won't settle tonight: finish in Coarse, or come back on a steadier night. In Coarse mode, wait for the air to calm, or choose Relaxed tolerance.",
            "Turning a screw doesn't count as bad seeing: the rating looks only at the fast frame-to-frame wobble. Seeing is usually better later in the night, with the star high in the sky, and once the telescope has cooled; a tube that is still cooling also makes the pattern shimmer.",
        ]),
        HelpTopic(title: "Moving the Telescope", systemImage: "move.3d", paragraphs: [
            "With a **SkyPortal WiFi module**, the app can move the scope. Set SkyPortal to Direct mode, join the scope camera (iPhone or Mac) to its WiFi, and tap the arrows button, then **Connect**.",
            "Hold an arrow, on the image or in the Mount panel, to move the scope; let go to stop. **Calibrate Mount** moves each axis briefly to learn which way the star moves, so afterwards each arrow moves the star that way on screen, and **Recenter** brings the star back to the middle.",
            "If recentering takes many small moves, or stops with **Recentering is not converging**, the mount's gears may have a lot of backlash: slack that the motor turns through after each change of direction before the scope follows. Turn on **Compensate for Backlash** in Settings, then calibrate the mount again with the star in view. The app measures the slack of each axis, shows it when calibration ends, and makes up for it when it recenters or searches for the star. The arrows work as before.",
            "**Keep Centered** recenters automatically when the star drifts, which helps when the mount isn't tracking. If the scope camera is a Mac and it goes to sleep, the app stops the mount first and turns Keep Centered off. On a Mac, closing the window quits the app, which also stops the mount.",
            "If the star drifts out of view by an edge, Keep Centered waits a few seconds, then looks for it: first just past that edge, then in widening squares around it. **Recenter** does the same when the star isn't in view. If it isn't found nearby, the scope goes back to where it started. A star that disappears from the middle of the view is more likely hidden by a cloud or a hand, so the app doesn't go looking for it.",
            "**Find a Star to Collimate On** in the Mount panel lists bright single stars that are up now, between the lowest and highest altitudes you set (20° and 70° to start), from the scope camera's location. To let the app point the telescope, first sync: put one of the stars in the camera's view (the hand control's GOTO is quickest) and tap **Sync**. Then tap **Go** on any star. The mount slews, and if it is calibrated, recenters or searches for the star. Sync on a second star in another part of the sky to confirm which way each motor turns. Slewing assumes the telescope is aligned and level; stay with it while it moves. It is off while the Sun is up.",
            "If a command fails, the **Protocol Log** in the Mount panel shows what was sent and received.",
        ]),
        HelpTopic(title: "Using a Remote", systemImage: "ipad.and.iphone", paragraphs: [
            "Use an iPad, a Mac or a second iPhone as the remote to see the image and use every control while the scope camera stays on the telescope. An iPad is always a remote: it opens straight to the list of scope cameras. A Mac or an iPhone asks each time the app starts: choose **Remote Control**. To switch between the two roles later, tap **Change Role** in Settings.",
            "At home, being on the same WiFi is enough. At the telescope, SkyPortal accepts only one device, the scope camera. If the scope camera is an iPhone, turn on its **Personal Hotspot** and join the remote to it, or use Bluetooth. If it is a Mac, use Bluetooth.",
            "**Bluetooth** needs no WiFi: turn on **Allow Bluetooth Remotes** in Settings on the scope camera and **Search over Bluetooth** on the remote. The image is smaller and updates less often, so WiFi is better when you have it. Stay within about 10 m.",
            "The first time a remote connects, the scope camera shows a 6-digit PIN. Type it on the remote to pair them. After that they connect without a PIN. After three wrong PINs, pairing pauses for half a minute, and longer each time it happens again. To unpair them all, tap **Forget Paired Devices** in Settings on the scope camera.",
            "The connection is encrypted, over WiFi and Bluetooth, so nearby devices can't see the image or send commands. The one weak moment is the first pairing, when someone actively interfering with the link could get in, so pair your devices somewhere private, such as at home.",
            "Both devices must run the same version of Collimation Buddy.",
        ]),
        HelpTopic(title: "Using a Camera on a Mac", systemImage: "camera.aperture", paragraphs: [
            "A ZWO ASI, Player One, ToupTek or QHYCCD camera, or an ordinary USB camera (one that works as a webcam, such as many planetary and guide cameras), plugged into a Mac can be the scope camera. Take the diagonal off and put the camera in its place at prime focus, then plug it into the Mac by USB.",
            "In the Mac app, choose **Scope Camera**, and leave **Simulated Star** off. The app uses a ZWO camera if one is plugged in, then Player One, ToupTek and QHYCCD cameras, otherwise the first USB camera. It uses only cameras plugged in by USB, never the Mac's built-in camera or an iPhone. If no camera is plugged in it says so and looks again every few seconds; if you unplug the camera, plug it back in and it carries on. If the camera reports any other problem, the app shows it and stops; to try again, turn **Simulated Star** on and off in Settings.",
            "The first time it uses a USB camera, the Mac asks for permission to use the camera. Allow it.",
            "ToupTek and QHYCCD cameras need their maker's software on the Mac, which Collimation Buddy does not include. For QHYCCD, install QHYCCD's macOS SDK, which puts libqhyccd.dylib in /usr/local/lib. For ToupTek, copy libtoupcam.dylib from ToupTek's SDK into /usr/local/lib. Then turn on **Use Installed Camera Software** in Settings, and quit and reopen Collimation Buddy. Leave it off if you have no such camera.",
            "A USB camera works best when its exposure can be set: most planetary cameras allow this. If the Camera panel says **This camera sets its own exposure**, the camera adjusts itself and will usually make the star too bright; use a camera whose exposure can be set if you can.",
            "The camera keeps running while the app's window is open, even when it is hidden or another app is in front, so a remote can keep using it.",
            "In the Camera panel, **Gain** takes the place of ISO. Auto Exposure works as usual. **Zoom** is 1× (the whole sensor) or 2× (its centre, twice as large); on a ZWO camera 2× also makes frames arrive faster. USB cameras narrower than about 1440 pixels offer only 1×. There are no lens or focus controls.",
            "The image starts unrotated. If it is turned the wrong way, use **Rotate** or **Flip** in Settings. Calibrating the screws learns the orientation either way.",
            "To move the scope, join the Mac to the SkyPortal WiFi and connect as described in Moving the Telescope.",
            "An iPad or iPhone can be the remote: choose **Remote Control** on it, as described in Using a Remote. While the Mac is on the SkyPortal WiFi, connect the remote over Bluetooth: turn on **Allow Bluetooth Remotes** in Settings on the Mac.",
        ]),
        HelpTopic(title: "Day Mode and Artificial Stars", systemImage: "sun.max", paragraphs: [
            "**Day** mode is for an artificial star: a tiny point of light (a pinhole or a sunlit ball bearing) far enough away to focus on. It uses normal colors, and turns off the mount's tracking when connecting, since the star doesn't move across the sky.",
            "**Night** mode tints everything deep red to protect your dark adaptation. Turn the screen brightness down as well.",
            "Switch with the moon or sun button beside **Coarse** and **Fine**, or in Settings. The app starts in Day mode the first time, and then remembers your choice. After Night mode, the screen that asks for the role is red too.",
            "For a real star, switch to Night before connecting the mount, so that its tracking stays on. If Day mode turned tracking off, turn it back on at the hand control.",
        ]),
        HelpTopic(title: "Recording Frames", systemImage: "record.circle", paragraphs: [
            "**Record Frames** in Settings saves what the camera sees (about 3 frames a second, up to 600) along with the app's measurements, on the scope camera. On an iPhone they are in **Files › On My iPhone › Collimation Buddy › Recordings**. On a Mac they are in **~/Library/Containers/org.davemercer.CollimationBuddy/Data/Documents/Recordings** (in Finder, choose Go › Go to Folder and paste that path).",
            "Recordings are used to tune when the app says Collimated. A minute of a real star in Coarse and in Fine mode, before and after collimating, is ideal.",
        ]),
    ]
}
