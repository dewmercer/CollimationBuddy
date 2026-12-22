# Windows App (Plan 4b) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A Collimation Buddy app you can run on Windows: live picture, guidance, mount, camera, settings, history and Help, working with the simulated star and mount, and able to connect to a real SkyPortal.

**Architecture:** `CollimationBuddy.App` (WinUI 3) holds only XAML, drawing and Windows services over the 4a view models. Anything that can be calculated without a window (overlay shapes, star crop, night colours, key handling, closing) goes in `CollimationBuddy.ViewModels`, where it is tested.

**Tech Stack:** .NET 8, C# 12, Windows App SDK 1.8.260921001, CommunityToolkit.Mvvm 8.4.0, xUnit. No other packages.

**Spec:** `docs/superpowers/specs/2026-12-20-windows-port-design.md`, with `docs/superpowers/plans/2026-12-21-windows-app-handoff.md`.

## WinUI 3 check (done on this PC, 2026-12-21)

- An unpackaged, self-contained WinUI 3 app builds with `dotnet build` and runs. Copying a 1080p picture to the screen buffer takes 0.6 ms.
- Keeping the display awake works, and the window's closing event can be hooked. Location exists but was not requested; sound was not tried.
- The JPEG encoder refuses grayscale pixels, so pictures are converted to BGRA first.
- The published folder is about 208 MB before zipping, because it carries .NET and the Windows App SDK.
- This PC has only the .NET 10 SDK, while CI uses .NET 8. AstroForecast's CI already builds the same kind of app that way.

## Decisions to check

- **Cameras:** none until Plan 5. The app starts on the simulated star; turning it off says that this version has no camera support yet.
- **Night mode:** a red colour theme plus a red-tinted picture, not a filter over the window. Menus and dialogs open in their own layers, which a filter would miss.
- **Layout:** picture with a 380-pixel sidebar from 900 pixels wide; narrower windows open the panels as overlays, as on the Mac.
- **Delivery:** CI makes an unsigned portable zip as a build artifact. Windows may warn about it on first start. No installer or GitHub release yet.
- **One copy at a time:** a second start brings the first window forward, so two copies never fight over the settings or the mount.
- **Left out:** voice, spoken guidance, remotes, translations.

## Global Constraints

- Branch `feature/windows-app` from `main`; one commit per task; push, PR and merge only when the user asks.
- No changes under `Packages/`, the Apple apps or `windows/Parity`. Swift is the source of truth for looks and texts; "this iPhone" becomes "this PC".
- `net8.0-windows10.0.19041.0`, minimum 10.0.17763, x64, unpackaged, self-contained. `Core` and `ViewModels` stay free of Windows APIs.
- File headers, every member documented, no warnings in our own code. Only the app project may turn off warnings-as-errors, for generated XAML code.
- Never `.Wait()` or `.Result`; no `catch` swallows `OutOfMemoryException`; nothing throws out of an event handler or background task.
- Data in `%LOCALAPPDATA%\CollimationBuddy`; recordings in `Documents\Collimation Buddy`.
- Never `--no-verify`. Trailer: `Co-Authored-By: Claude Opus 5.6 <noreply@anthropic.com>`.

## Review Focus

- Closing the window, signing out or a crash in a handler while the mount moves: the motors stop, or the user is told they may not have (Task 2).
- An arrow button or key held while the window loses focus or a dialog opens: the jog ends (Task 5).
- Night mode with a dropdown, tooltip, dialog or title bar open: nothing white shows (Task 3).
- Display scaling of 150%, or a move to another monitor: overlays stay on the star (Task 4).
- Location or the network turned off in Windows: a message, never a crash (Tasks 2 and 6).

---

### Task 1: App project and CI

**Files:** Create `windows/CollimationBuddy.App/` (`.csproj`, `app.manifest`, `App.xaml`, `MainWindow.xaml`, `Program.cs`, icon made from the Mac app's PNGs); modify the solution and `.github/workflows/windows.yml`.

- [ ] Empty window titled "Collimation Buddy", minimum 720 × 480; single instance through `AppInstance`.
- [ ] CI: a separate `app` job publishes the app, checks that the XAML and `.pri` files are in the output, and uploads the zip with a pinned GitHub-owned action. The existing test job must take no longer than now.
- [ ] Verify: solution builds and all 959 tests pass; the published app starts from another folder. Commit `Add the Windows app project`.

### Task 2: Windows services and safe closing (Opus)

**Files:** Create in App `Services/` `SoundFeedback`, `JpegEncoder`, `WindowsLocation`, `DisplayAwake`, `NoCamera`, `AppServices`; in ViewModels `ClosingGuard.cs` with tests.

**Interfaces (produces):** `ClosingGuard(Func<Task<ShutdownProblems>> shutdown, Func<string, Task> tell)` with `Task CloseAsync()`; text from `ClosingGuard.TextFor(ShutdownProblems)`, null when nothing needs saying.

- [ ] Failing tests: `Mount` says "The mount may still be moving. Stop it with the hand control or switch off its power."; `Saving` says the last changes were not saved; closing twice shuts down once; a shutdown that throws still closes.
- [ ] Closing the window: cancel the close, shut down, show the message, then close. On sign-out, ask Windows to wait and shut down without a dialog. An unhandled exception tries to stop the mount before the app ends.
- [ ] `NoCamera` throws `CameraMissingException`; startup failures show a readable message. Commit `Start and close the session safely`.

### Task 3: Theme and layout

**Files:** Create ViewModels `NightPalette.cs` with tests; App `Themes/Day.xaml`, `Themes/Night.xaml`, `SessionPage.xaml`.

- [ ] Failing tests: the night palette has no blue or green above 12% of red, as in Swift's tint (1, 0.12, 0.12), and turns white into the brightest red.
- [ ] Switching mode changes the whole window at once, including title bar, dropdowns, tooltips and dialogs. Night buttons are outlined.
- [ ] Sidebar from 900 pixels, with Mount, Camera and Settings tabs; below that, a control bar and overlays. Commit `Add the window layout and night theme`.

### Task 4: Live picture and overlays (Opus)

**Files:** Create ViewModels `Drawing/PictureLayout.cs`, `OverlayScene.cs`, `StarCrop.cs`, `Sparkline.cs`, `PicturePixels.cs` with tests; App `LivePicture.xaml`, `StarInset.xaml`, `StatusView.xaml`.

**Interfaces (produces):** `OverlayScene.Build(AnalysisResult?, Estimate?, CollimationTolerance, PictureLayout)` gives a list of circles, lines and dashed circles with colours; `StarCrop.Rect(AnalysisResult)` gives a pixel rectangle or null.

- [ ] Failing tests from `LiveStarView` and `FocusMeter`: pixel centres map with the 0.5 offset; arrow is 8 times the offset, hidden at 3 pixels or less, green within tolerance and yellow otherwise; crop margins 1.25, 3 and 1.6, clipped to the picture; NaN draws nothing.
- [ ] Reuse one bitmap, and draw only the newest frame when the screen falls behind. Commit `Show the live picture`.

### Task 5: Guidance, mount and camera panels

**Files:** Create App `Views/GuidanceView`, `MountView`, `CameraView`, `JogPad`; ViewModels `Panels/KeyboardJog.cs` with tests.

- [ ] Failing tests: holding an arrow key jogs and key repeat does not restart it; releasing, losing focus or opening a dialog ends it; Space stops; R recenters only when calibrated and idle; keys do nothing while a text box or slider has the focus.
- [ ] Jog buttons act on press and end on release, lost capture and window deactivation. Commit `Add the guidance, mount and camera panels`.

### Task 6: Star guide, settings, history and Help

**Files:** Create App `Views/StarGuideView`, `SettingsView`, `HistoryView`, `HelpView`; ViewModels `HelpMarkup.cs` with tests.

- [ ] Failing tests: `**bold**` splits into runs; an unclosed `**` stays as text.
- [ ] Location is asked for only when the star guide is opened; refusal shows how to turn it on. Deleting a profile or entry asks first. The history chart is drawn without a chart library. A button opens the recordings folder. Commit `Add the star guide, settings, history and help`.

### Task 7: Check the running app, and docs

- [ ] Drive the real app on the simulated star, with screenshots by day and night at 100% and 150% scaling: calibrate the screws, reach Collimated, calibrate the mount, jog, record, switch profile, close during a jog, reopen.
- [ ] Every control has an accessible name and can be reached with the keyboard.
- [ ] README: how to get and start the app, and that no camera works yet. Update `CLAUDE.md` and the handoff; save this plan as `docs/superpowers/plans/2026-12-21-windows-app.md`. Commit `Document the Windows app`.
- [ ] Whole-branch review against Review Focus, then one round of fixes.

**Not proven by this plan:** a real SkyPortal, a real camera, and Windows 10 (this PC runs Windows 11).
