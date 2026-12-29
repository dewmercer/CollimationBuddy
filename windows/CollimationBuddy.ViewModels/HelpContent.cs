// windows/CollimationBuddy.ViewModels/HelpContent.cs
// Purpose:
//   How to use the app, by topic (port of HelpView.swift, worded for a PC).
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

namespace CollimationBuddy.ViewModels;

/// <summary>One help topic.</summary>
/// <param name="Title">Its title.</param>
/// <param name="Paragraphs">Its text. The only markup is <c>**bold**</c>.</param>
public sealed record HelpTopic(string Title, IReadOnlyList<string> Paragraphs);

/// <summary>The help text.</summary>
public static class HelpContent
{
    /// <summary>The topics, in the order shown.</summary>
    public static IReadOnlyList<HelpTopic> Topics { get; } = new HelpTopic[]
    {
        new("Getting Started", new[]
        {
            "Collimating an SCT means tilting the **secondary mirror** (the three screws in the center of the corrector plate) until a defocused star's rings are perfectly concentric. Only ever adjust the secondary screws.",
            "1. Let the telescope cool for at least 30 minutes. Pick a bright star high in the sky, or an artificial star at least 30 m (100 ft) away for Day mode.",
            "2. Take the diagonal off, put the camera in its place at prime focus, and plug it into the PC by USB. Open Collimation Buddy. ZWO cameras work once ZWO's driver is installed; use a USB 3 port and cable if the camera has USB 3. Without a ZWO camera, the app uses the first ordinary USB camera (one that works as a webcam), but not one that is part of the PC. If it picks the PC's own webcam all the same, turn that webcam off in Device Manager. If Windows blocks it, turn on camera access for desktop apps in Windows Settings > Privacy & security > Camera. Close other programs that use the camera. To try the app without a camera, turn on **Simulated Star** in Settings.",
            "3. Center the star, then turn the focuser until the star becomes a donut about a quarter of the screen across, with the dark shadow of the secondary in the middle.",
            "4. Check **Camera**: Auto Exposure keeps the ring bright without saturating it. Tap **Calibrate** to teach the app your screws, then follow its instructions.",
            "If the Camera panel says **This camera sets its own exposure**, the camera adjusts itself and will usually make the star too bright; use a camera whose exposure can be set if you can.",
        }),
        new("Coarse and Fine", new[]
        {
            "**Coarse** works on a well-defocused star. It measures how far the shadow of the secondary sits off center in the bright ring, as a percentage of the ring's radius.",
            "**Fine** works close to focus, where you see a bright core with a few thin rings around it. It measures how much brighter the rings are on one side. Fine needs steady air; on a night of poor seeing, Coarse is the better guide.",
            "When Coarse says **Collimated**, focus until only a few rings are left, switch to **Fine**, and calibrate again (Fine keeps its own calibration).",
        }),
        new("Calibrating the Screws", new[]
        {
            "The camera and a star diagonal rotate and mirror the view, so the app learns how each screw moves the pattern instead of guessing.",
            "During calibration the app measures the pattern, then asks you to tighten each screw by a small amount (1/8 turn in Coarse, 1/16 in Fine). Turn it, keep your hand clear of the light path, tap **Done**, and wait while it measures. Recenter the star if it moved.",
            "Recalibrate after rotating the camera in the telescope, changing the diagonal, the lens, or a large zoom change.",
            "The app can't see whether the camera has moved, so it asks before it uses an earlier calibration: when you start the app, change telescopes, or have had no star for 10 minutes. Tap **It Hasn't Moved** only if it is just as it was when you calibrated; otherwise tap **Recalibrate**.",
            "If the app says **The reading got worse**, check that you turned the right screw the right way. If you did, tap **Recalibrate**. If you didn't, tap **Keep Going** and follow the new instruction.",
            "To see the screws on the picture, choose **Mark Screws on the Picture** in Settings. Then hold a finger in front of the telescope, reaching in from the tube's edge toward screw A, and click the side of the ring that goes dark. **Picture Is Mirrored** tells the app how the optics flip the view: on with a star diagonal, off without one. A calibration checks this, and corrects it if needed.",
            "The marks stay right when you turn the camera and recalibrate. Place screw A again if you go to the other side of focus, because the shadows then change sides. The marks are hidden while the app doesn't know whether the camera has moved.",
        }),
        new("Telescope Profiles", new[]
        {
            "Each telescope keeps its own profile: the screw calibrations, image orientation, camera settings and mount calibration. Your first setup is in **My Telescope**.",
            "When you start using another telescope, open Settings and tap **New Profile…** under Telescope. Name it, and the app switches to it, uncalibrated. Set the orientation and camera, then calibrate the screws and the mount.",
            "To go back to a telescope, choose it in **Profile**. Everything you set up for it comes back.",
            "To remove a telescope, choose it in Profile and tap **Delete**. Its calibrations are lost. The last profile can't be deleted.",
        }),
        new("History", new[]
        {
            "Each time you collimate, the app records how far off the telescope was when you started (its first steady reading) and the reading when it reached **Collimated**, with a picture of the star at each.",
            "Open it in Settings › Telescope › **History**. The chart shows the error on arrival from one session to the next, so you can see how fast the telescope drifts. Compare sessions with similar seeing: poor seeing makes a scope look worse than it is.",
            "Choose a session to see its before and after pictures. Delete one that misleads, for example a reading taken on a star too low in the sky.",
            "Each telescope profile keeps its own history. The simulated star is not recorded.",
        }),
        new("Following the Instructions", new[]
        {
            "After calibration the app names one or two screws and how far to turn them, for example \"Screw B: tighten 1/4 turn\". It prefers tightening, as Celestron recommends keeping the screws snug.",
            "Make the first adjustment, recenter the star if needed, and wait for the reading to settle (the steadiness bar). Then follow the next instruction. Turns shrink as you get close.",
            "The screw to turn is also marked on the image, with how far and which way: yellow to tighten, orange to loosen. Clockwise is as you face the front of the telescope.",
            "The yellow arrow on the image points toward the thin side of the ring. It turns green, and the app chimes, when the scope stays collimated for 3 seconds.",
            "**Tolerance** in Settings sets how close counts as collimated. Strict asks for more; Relaxed suits nights of poor seeing.",
        }),
        new("Seeing", new[]
        {
            "Unsteady air makes the star's pattern shimmer, so each frame's measurement wobbles. Next to the steadiness bar, **Seeing** rates that wobble against the tolerance you chose: **Good**, **Fair** or **Poor**. It takes a few seconds to appear, and starts over when you change mode or zoom.",
            "**Good**: the reading settles quickly. **Fair**: it settles, but slowly; wait a little longer before each adjustment. **Poor**: the wobble is bigger than the tolerance, so the reading can't tell whether the scope is collimated that closely.",
            "In Fine mode, poor seeing means Fine won't settle tonight: finish in Coarse, or come back on a steadier night. In Coarse mode, wait for the air to calm, or choose Relaxed tolerance.",
            "Turning a screw doesn't count as bad seeing: the rating looks only at the fast frame-to-frame wobble. Seeing is usually better later in the night, with the star high in the sky, and once the telescope has cooled; a tube that is still cooling also makes the pattern shimmer.",
        }),
        new("Moving the Telescope", new[]
        {
            "With a **SkyPortal WiFi module**, the app can move the scope. Set SkyPortal to Direct mode, join this PC to its WiFi, open **Mount**, then tap **Connect**.",
            "Hold an arrow, on the image or in the Mount panel, to move the scope; let go to stop. On the keyboard, hold an arrow key to move, press Space to stop and R to recenter. **Calibrate Mount** moves each axis briefly to learn which way the star moves, so afterwards each arrow moves the star that way on screen, and **Recenter** brings the star back to the middle.",
            "If recentering takes many small moves, or stops with **Recentering is not converging**, the mount's gears may have a lot of backlash: slack that the motor turns through after each change of direction before the scope follows. Turn on **Compensate for Backlash** in Settings, then calibrate the mount again with the star in view. The app measures the slack of each axis, shows it when calibration ends, and makes up for it when it recenters or searches for the star. The arrows work as before.",
            "**Keep Centered** recenters automatically when the star drifts, which helps when the mount isn't tracking. If the PC goes to sleep, the app stops the mount first and turns Keep Centered off.",
            "If the star drifts out of view by an edge, Keep Centered waits a few seconds, then looks for it: first just past that edge, then in widening squares around it. **Recenter** does the same when the star isn't in view. If it isn't found nearby, the scope goes back to where it started. A star that disappears from the middle of the view is more likely hidden by a cloud or a hand, so the app doesn't go looking for it.",
            "**Find a Star to Collimate On** in the Mount panel lists bright single stars that are up now, between the lowest and highest altitudes you set (20° and 70° to start), from this PC's location and clock, which are shown at the bottom. To let the app point the telescope, first sync: put one of the stars in the camera's view (the hand control's GOTO is quickest) and tap **Sync**. Then tap **Go** on any star. The mount slews, and if it is calibrated, recenters or searches for the star. Sync on a second star in another part of the sky to confirm which way each motor turns. Slewing assumes the telescope is aligned and level; stay with it while it moves. It is off while the Sun is up.",
            "If a command fails, the **Protocol Log** in the Mount panel shows what was sent and received.",
        }),
        new("Day Mode and Artificial Stars", new[]
        {
            "**Day** mode is for an artificial star: a tiny point of light (a pinhole or a sunlit ball bearing) far enough away to focus on. It uses normal colors, and turns off the mount's tracking when connecting, since the star doesn't move across the sky.",
            "**Night** mode tints everything deep red to protect your dark adaptation. Turn the screen brightness down as well.",
            "Switch with the moon or sun button beside **Coarse** and **Fine**, or in Settings. The app starts in Day mode the first time, and then remembers your choice.",
            "For a real star, switch to Night before connecting the mount, so that its tracking stays on. If Day mode turned tracking off, turn it back on at the hand control.",
        }),
        new("Recording Frames", new[]
        {
            "**Record Frames** in Settings saves what the camera sees (about 3 frames a second, up to 600) along with the app's measurements. The folder is shown below the switch.",
            "Recordings are used to tune when the app says Collimated. A minute of a real star in Coarse and in Fine mode, before and after collimating, is ideal.",
        }),
    };
}
