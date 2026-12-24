// windows/CollimationBuddy.Core/MountCoordinator.Automation.cs
// Purpose:
//   The automation half of MountCoordinator (port of the second half of MountCoordinator.swift):
//   calibration, recentering, the keep-centered observer, the star search and the slew to a star, plus
//   AutomationError. Same threading contract as MountCoordinator.cs: everything here runs on the
//   coordinator's scheduler.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Globalization;

namespace CollimationBuddy.Core;

/// <summary>An automation failure whose message is shown to the user (port of Swift's internal <c>AutomationError</c>).</summary>
internal sealed class AutomationError : Exception
{
    /// <summary>Swift's <c>AutomationError.starLost</c> message.</summary>
    internal const string StarLostMessage = "Lost the star. Move it back into view and try again.";

    /// <summary>Creates the error.</summary>
    /// <param name="message">The text shown in <see cref="MountState.Message"/>.</param>
    public AutomationError(string message) : base(message) { }

    /// <summary>Swift's <c>AutomationError.starLost</c> (a new instance each time, so no stack trace is shared).</summary>
    /// <returns>The error.</returns>
    public static AutomationError StarLost() => new(StarLostMessage);
}

/// <summary>The automation half: calibration, recentering, keep-centered, search and slew.</summary>
public sealed partial class MountCoordinator
{
    #region Automation state

    /// <summary>Both axes in Swift's <c>allCases</c> order.</summary>
    private static readonly MountAxis[] AllAxes = { MountAxis.Azimuth, MountAxis.Altitude };

    /// <summary>The last place the star was seen, for searching; cleared once a search has used it.</summary>
    private StarFix? lastFix;

    /// <summary>When the star, last seen near an edge, was first missed (clock time), or null.</summary>
    private double? lostSince;

    #endregion

    #region Public automation

    /// <summary>Learns how each axis moves the star, then recenters. Does nothing but set the message when not connected.</summary>
    /// <returns>A task that completes once the calibration has started (it runs on in the background); it never faults.</returns>
    public Task Calibrate() => OnScheduler(() => Run(RunCalibrationAsync));

    /// <summary>Puts the star back in the middle (searching for it first when it is out of view and there is a clue).</summary>
    /// <returns>A task that completes once the recenter has started; it never faults.</returns>
    public Task Recenter() => OnScheduler(RecenterCore);

    /// <summary>
    /// Feed every analyzed frame; recenters when the star has drifted past the keep-centered threshold (when on)
    /// or <paramref name="recenterBeyond"/>, a fraction of the frame (e.g. while collimating). When the star has
    /// left by an edge and stays gone, recentering searches for it. A fix whose offset is not a finite number or
    /// whose frame has no size counts as no star (deviation: Swift would use it).
    /// </summary>
    /// <param name="fix">Where the star is, or null when it was not found.</param>
    /// <param name="recenterBeyond">A fraction of the frame's shorter side beyond which to recenter, or null.</param>
    /// <returns>A task that completes once the frame was taken into account; it never faults.</returns>
    public Task Observe(StarFix? fix, double? recenterBeyond = null) => OnScheduler(() => ObserveCore(Valid(fix), recenterBeyond));

    /// <summary>The axis positions now (fractions of a turn), or null when they cannot be read (the error goes to the message).</summary>
    /// <returns>Both axes' positions, or null when not connected, on failure, or when an axis is missing.</returns>
    public Task<IReadOnlyDictionary<MountAxis, double>?> AxisPositionsAsync() =>
        Task.Factory.StartNew(AxisPositionsCoreAsync, CancellationToken.None, TaskCreationOptions.DenyChildAttach, scheduler).Unwrap();

    /// <summary>
    /// Turns both axes to the positions (fractions of a turn), then puts the star in the middle with the camera:
    /// recentering when it is in view, searching when it is not (both need the mount calibration).
    /// </summary>
    /// <param name="positions">Target per axis, fractions of a turn; a missing axis is left alone. Copied. A NaN or
    /// infinite target refuses the whole slew before anything moves (deviation: Swift traps; AuxMount would send a
    /// non-finite target to position 0), with the message "Could not work out where NAME is."</param>
    /// <param name="name">The star's name, for the activity, log and message.</param>
    /// <returns>A task that completes once the slew has started; it never faults.</returns>
    /// <exception cref="ArgumentNullException">When an argument is null (thrown at once).</exception>
    public Task Slew(IReadOnlyDictionary<MountAxis, double> positions, string name)
    {
        ArgumentNullException.ThrowIfNull(positions);
        ArgumentNullException.ThrowIfNull(name);
        var copy = new Dictionary<MountAxis, double>(positions);
        return OnScheduler(() => Run(token => RunSlewAsync(copy, name, token)));
    }

    /// <summary>
    /// Where to look, as view positions relative to the starting view, in image pixels: first just past where the
    /// star was last seen (when it left by an edge), then a square spiral of rings around that.
    /// </summary>
    /// <param name="lastSeen">The last sighting.</param>
    /// <param name="step">Spacing of the places, pixels.</param>
    /// <param name="rings">Square rings around the first guess; 2 rings = 24 places.</param>
    /// <param name="nearEdge">Whether the star was last seen near an edge (adds the first guess just past it).</param>
    /// <returns>The places in the order to try.</returns>
    internal static IReadOnlyList<Point2> SearchPlaces(StarFix lastSeen, double step, int rings, bool nearEdge)
    {
        // Just past the last sighting puts a star that went out by that edge near the middle.
        Point2 first = nearEdge && lastSeen.Offset.Length > 0
            ? lastSeen.Offset + lastSeen.Offset * (0.25 * lastSeen.MinDimension / lastSeen.Offset.Length)
            : Point2.Zero;
        var places = nearEdge ? new List<Point2> { first } : new List<Point2>();
        // Square spiral: legs of 1, 1, 2, 2, 3, 3... steps, turning a quarter each time.
        Point2[] directions = { new(1, 0), new(0, 1), new(-1, 0), new(0, -1) };
        int total = (2 * rings + 1) * (2 * rings + 1) - 1;
        int cellX = 0, cellY = 0, leg = 1, turn = 0, cells = 0;
        while (cells < total)
        {
            for (int k = 0; k < 2; k++)
            {
                Point2 d = directions[turn % 4];
                for (int i = 0; i < leg && cells < total; i++)
                {
                    cellX += (int)d.X;
                    cellY += (int)d.Y;
                    places.Add(first + new Point2(cellX, cellY) * step);
                    cells++;
                }
                turn++;
            }
            leg++;
        }
        return places;
    }

    #endregion

    #region Running an automation

    /// <summary>Starts a recenter (also used by the keep-centered observer).</summary>
    private void RecenterCore() => Run(RunRecenterAsync);

    /// <summary>
    /// Starts an automation in the activity slot: ends a jog, cancels the previous automation and waits for it to
    /// send its last stop, then runs <paramref name="body"/>. Errors become the message (cancellation is silent);
    /// only the latest automation clears the slot and sets the activity idle.
    /// </summary>
    /// <param name="body">The automation; gets the token that Stop, Disconnect, a drop or a newer automation cancel.</param>
    private void Run(Func<CancellationToken, Task> body)
    {
        if (controller is null || !state.Connection.IsConnected)
        {
            Mutate(s => s with { Message = MountException.NotConnected().Message });
            return;
        }
        EndJog();
        Task? previous = activity, jogs = jogCommands;
        Cancel(ref activityCancel);
        activityId++;
        int id = activityId;
        Mutate(s => s with { Message = null });
        var cancel = new CancellationTokenSource();
        activityCancel = cancel;
        activity = RunActivityAsync(previous, jogs, body, id, cancel.Token);
    }

    /// <summary>The body of an automation task; never throws.</summary>
    /// <param name="previous">The cancelled automation, awaited first, or null.</param>
    /// <param name="jogs">The arrow commands sent before, awaited too, or null.</param>
    /// <param name="body">The automation.</param>
    /// <param name="id">This automation's id.</param>
    /// <param name="token">Its cancellation token.</param>
    /// <returns>A task that never faults.</returns>
    private async Task RunActivityAsync(Task? previous, Task? jogs, Func<CancellationToken, Task> body, int id, CancellationToken token)
    {
        try
        {
            // Start asynchronously, as Swift's Task does, so that the slot is set before the body can finish.
            await Task.Yield();
            // Let the cancelled activity send its last stop first: otherwise that stop can reach the mount
            // after this activity's first move and cut it short.
            if (previous is not null) await previous;
            // The same goes for an activity cancelled by Stop or an arrow, and for the arrow's own stop.
            if (automationMotion is { } motion) await motion;
            if (jogs is not null) await jogs;
            try
            {
                token.ThrowIfCancellationRequested();
                await body(token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // Stopped by the user (or a disconnect, a drop or a newer automation).
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                if (activityId == id) Mutate(s => s with { Message = e.Message });
            }
            if (activityId != id) return;
            activity = null;
            activityCancel = null;
            Mutate(s => s with { Activity = MountActivity.Idle });
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // A background task must not throw out.
        }
    }

    /// <summary>Shows what the automation is doing, unless it was cancelled meanwhile (deviation: Swift could write a stale activity).</summary>
    /// <param name="a">The activity.</param>
    /// <param name="token">The automation's token.</param>
    /// <exception cref="OperationCanceledException">When the automation was cancelled.</exception>
    private void SetActivity(MountActivity a, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Mutate(s => s with { Activity = a });
    }

    /// <summary>
    /// Measures the star. A fix whose offset is not a finite number or whose frame has no size counts as not
    /// found (deviation: Swift would use it). Checks cancellation afterwards, since the measurement itself cannot
    /// be cancelled.
    /// </summary>
    /// <param name="token">The automation's token.</param>
    /// <returns>The fix, or null when not found.</returns>
    /// <exception cref="OperationCanceledException">When the automation was cancelled meanwhile.</exception>
    /// <exception cref="Exception">Whatever the measureStar delegate throws (it becomes the message).</exception>
    private async Task<StarFix?> MeasureAsync(CancellationToken token)
    {
        StarFix? fix = await measureStar();
        token.ThrowIfCancellationRequested();
        return Valid(fix);
    }

    /// <summary>Filters out fixes that cannot be used.</summary>
    /// <param name="fix">The fix, or null.</param>
    /// <returns>The fix when its offset is finite and its frame has a size, else null.</returns>
    private static StarFix? Valid(StarFix? fix) =>
        fix is { } f && double.IsFinite(f.Offset.X) && double.IsFinite(f.Offset.Y) && f.FrameWidth > 0 && f.FrameHeight > 0 ? f : null;

    /// <summary>Swift's <c>observe(_:recenterBeyond:)</c>, on the scheduler.</summary>
    /// <param name="fix">A valid fix, or null.</param>
    /// <param name="recenterBeyond">The caller's threshold, or null.</param>
    private void ObserveCore(StarFix? fix, double? recenterBeyond)
    {
        if (fix is not null)
        {
            lastFix = fix;
            lostSince = null;
        }
        TuningOptions t = tuning;
        double? threshold = null;
        foreach (double? candidate in new[] { state.KeepCentered ? t.DriftThreshold : (double?)null, recenterBeyond })
        {
            if (candidate is double v && (threshold is not double m || v < m)) threshold = v;
        }
        if (threshold is not double limit || !CanRecenter)
        {
            driftSince = null;
            lostSince = null;
            return;
        }
        if (fix is not StarFix seen)
        {
            driftSince = null;
            if (lastFix is not StarFix last || !(last.EdgeFraction >= t.SearchEdge))
            {
                lostSince = null;
                return;
            }
            double now = clock.Now;
            if (lostSince is double since)
            {
                if (now - since > t.SearchAfter)
                {
                    lostSince = null;
                    RecenterCore(); // searches, from where the star was last seen
                }
            }
            else
            {
                lostSince = now;
            }
            return;
        }
        if (seen.Offset.Length > limit * seen.MinDimension)
        {
            double now = clock.Now;
            if (driftSince is double since)
            {
                if (now - since > t.DriftHold)
                {
                    driftSince = null;
                    RecenterCore();
                }
            }
            else
            {
                driftSince = now;
            }
        }
        else
        {
            driftSince = null;
        }
    }

    #endregion

    #region Calibration and recentering

    /// <summary>Swift's <c>runCalibration()</c>: calibrates both axes, stores the result, then recenters.</summary>
    /// <param name="token">The automation's token.</param>
    /// <returns>A task.</returns>
    /// <exception cref="AutomationError">When the star is lost, does not move, or the axes are parallel.</exception>
    /// <exception cref="OperationCanceledException">When cancelled.</exception>
    private async Task RunCalibrationAsync(CancellationToken token)
    {
        var responses = new Dictionary<MountAxis, Point2>();
        var backlash = new Dictionary<MountAxis, double>();
        bool measuresBacklash = compensatesBacklash;
        foreach (MountAxis axis in AllAxes)
        {
            SetActivity(MountActivity.Calibrating($"Moving {AxisName(axis)}\u2026"), token);
            (responses[axis], double? slack) = await CalibrateAxisAsync(axis, measuresBacklash, token);
            if (slack is double s) backlash[axis] = s;
        }
        (double zoom, CameraLens lens) = optics();
        var result = new MountCalibration(responses, tuning.CalibrationRate, zoom, lens) { Backlash = measuresBacklash ? backlash : null };
        if (!result.IsUsable)
            throw new AutomationError("The two axes moved the star in nearly the same direction. Check the star stays in view and try again.");
        token.ThrowIfCancellationRequested();
        calibration = result;
        ResetGears();
        foreach (GearPlay g in gears.Values) g.Engage(MoveDirection.Negative); // each axis ended with the star moving back
        RefreshCalibrationStateCore();
        RaiseChange();
        await RunRecenterAsync(token);
        token.ThrowIfCancellationRequested();
        Mutate(s => s with { Message = "Mount calibrated." + (measuresBacklash ? " " + BacklashText(backlash) : "") });
    }

    /// <summary>The measured backlash, for the user.</summary>
    /// <param name="backlash">Arcseconds for each axis that could be measured.</param>
    /// <returns>A sentence such as "Backlash: azimuth 5.0 arcmin, altitude none."</returns>
    internal static string BacklashText(IReadOnlyDictionary<MountAxis, double> backlash)
    {
        IEnumerable<string> parts = AllAxes.Select(axis =>
        {
            string amount = !backlash.TryGetValue(axis, out double arcsec) ? "not measured"
                : arcsec > 0 ? string.Create(CultureInfo.InvariantCulture, $"{arcsec / 60:F1} arcmin") : "none";
            return $"{AxisName(axis)} {amount}";
        });
        return $"Backlash: {string.Join(", ", parts)}.";
    }

    /// <summary>Pixels per second (at the calibration rate) that <paramref name="axis"/> moves the star.</summary>
    /// <param name="axis">The axis.</param>
    /// <param name="measuresBacklash">Whether to measure the slack in its gears on the way back.</param>
    /// <param name="token">The automation's token.</param>
    /// <returns>The response, and the slack in arcseconds (null when not measured).</returns>
    /// <exception cref="AutomationError">When the star is lost or does not move.</exception>
    /// <exception cref="OperationCanceledException">When cancelled.</exception>
    private async Task<(Point2 Response, double? Backlash)> CalibrateAxisAsync(MountAxis axis, bool measuresBacklash, CancellationToken token)
    {
        int rate = tuning.CalibrationRate;
        StarFix last = await MeasureAsync(token) ?? throw AutomationError.StarLost();
        // First move: takes up backlash and gives a rough speed.
        double duration = 0.8;
        Point2 rough = Point2.Zero;
        for (int i = 0; i < 3; i++)
        {
            await PulseAsync(axis, MoveDirection.Positive, rate, duration, token);
            StarFix fix = await MeasureAsync(token) ?? throw AutomationError.StarLost();
            rough = fix.Offset - last.Offset;
            last = fix;
            if (rough.Length >= 0.02 * fix.MinDimension) break;
            duration *= 3;
        }
        if (!(rough.Length >= 0.02 * last.MinDimension))
            throw new AutomationError($"The star did not move when the {AxisName(axis)} motor ran. Is the mount powered and the clutch locked?");
        // Second move in the same direction (no backlash) measures the speed.
        double target = tuning.CalibrationMove * last.MinDimension;
        double t2 = SwiftMath.Min(SwiftMath.Max(duration * target / rough.Length, 0.3), 4);
        await PulseAsync(axis, MoveDirection.Positive, rate, t2, token);
        StarFix second = await MeasureAsync(token) ?? throw AutomationError.StarLost();
        Point2 response = (second.Offset - last.Offset) * (1 / t2);
        // Return roughly to where we started.
        double back = (second.Offset - last.Offset).Length + rough.Length;
        double tBack = SwiftMath.Min(back / SwiftMath.Max(response.Length, 1e-6), 8);
        if (measuresBacklash) return (response, await MeasureBacklashAsync(axis, response, second, tBack, token));
        await PulseAsync(axis, MoveDirection.Negative, rate, tBack, token);
        return (response, null);
    }

    /// <summary>Moves an axis back until the star clearly follows. The time the star lagged behind is the slack.</summary>
    /// <param name="axis">The axis, whose last move was positive and moved the star.</param>
    /// <param name="response">The star's speed for a positive move at the calibration rate, pixels per second.</param>
    /// <param name="start">Where the star is now.</param>
    /// <param name="seconds">How long each move takes; more than 0.</param>
    /// <param name="token">The automation's token.</param>
    /// <returns>The slack in arcseconds, 0 when too small to matter, or null when the star was lost or never followed.</returns>
    /// <exception cref="OperationCanceledException">When cancelled.</exception>
    private async Task<double?> MeasureBacklashAsync(MountAxis axis, Point2 response, StarFix start, double seconds, CancellationToken token)
    {
        TuningOptions t = tuning;
        double speed = response.Length;
        double total = 0;
        for (int i = 0; i < t.BacklashTries; i++)
        {
            await PulseAsync(axis, MoveDirection.Negative, t.CalibrationRate, seconds, token);
            total += seconds;
            if (await MeasureAsync(token) is not StarFix fix) return null;
            Point2 moved = start.Offset - fix.Offset;
            double back = (moved.X * response.X + moved.Y * response.Y) / speed;
            if (!(back >= t.BacklashMove * fix.MinDimension)) continue;
            double late = total - back / speed;
            return late * speed >= t.SmallestBacklash * fix.MinDimension ? late * SlewRate.Speed(t.CalibrationRate) : 0;
        }
        return null;
    }

    /// <summary>Swift's <c>runRecenter()</c>: measures and pulses until the star is centered (searching once if it is gone).</summary>
    /// <param name="token">The automation's token.</param>
    /// <returns>A task.</returns>
    /// <exception cref="AutomationError">When there is no usable calibration, the star is lost, or it does not converge.</exception>
    /// <exception cref="OperationCanceledException">When cancelled.</exception>
    private async Task RunRecenterAsync(CancellationToken token)
    {
        MountCalibration cal = calibration ?? throw new AutomationError("Calibrate the mount first, so it knows which way to move.");
        (double zoom, CameraLens lens) = optics();
        Dictionary<MountAxis, Point2> responses = cal.ScaledResponses(zoom, lens)
            ?? throw new AutomationError("The lens changed since the mount was calibrated. Calibrate the mount again.");
        TuningOptions t = tuning;
        var errors = new List<double>();
        bool searched = false;
        for (int iteration = 1; iteration <= t.MaxIterations; iteration++)
        {
            SetActivity(MountActivity.Recentering(iteration), token);
            StarFix? found = await MeasureAsync(token);
            if (found is null && !searched)
            {
                searched = true;
                found = await SearchAsync(responses, cal.Rate, token);
                SetActivity(MountActivity.Recentering(iteration), token);
            }
            StarFix fix = found ?? throw AutomationError.StarLost();
            lastFix = fix;
            double error = fix.Offset.Length;
            if (error <= t.CenteredTolerance * fix.MinDimension) return;
            // While the gears may still be crossing their slack, a star that stays put says nothing.
            bool crossing = compensatesBacklash && gears.Values.Any(g => g.IsUncertain);
            if (!crossing) errors.Add(error);
            if (errors.Count >= 4 && error > 0.8 * errors[errors.Count - 3])
                throw new AutomationError("Recentering is not converging. Calibrate the mount again.");
            IReadOnlyList<MountPulse> pulses = RecenterPlanner.Plan(fix.Offset, responses, cal.Rate, cal.Rate, 0.3, 4);
            if (pulses.Count == 0) return;
            foreach (MountPulse p in pulses) await CorrectAsync(p, cal.Rate, token);
        }
        throw new AutomationError($"Could not center the star in {t.MaxIterations} moves.");
    }

    #endregion

    #region Slewing to a star

    /// <summary>Swift's <c>axisPositions()</c>, on the scheduler.</summary>
    /// <returns>Both axes' positions, or null.</returns>
    private async Task<IReadOnlyDictionary<MountAxis, double>?> AxisPositionsCoreAsync()
    {
        IMountController? c = controller;
        if (c is null || !state.Connection.IsConnected) return null;
        try
        {
            IReadOnlyDictionary<MountAxis, double> p = await c.PositionsAsync(CancellationToken.None);
            return AllAxes.All(p.ContainsKey) ? new Dictionary<MountAxis, double>(p) : null;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Mutate(s => s with { Message = e.Message });
            return null;
        }
    }

    /// <summary>Swift's <c>runSlew(_:name:)</c>: goto on both axes, poll until done (or time out), then recenter.</summary>
    /// <param name="positions">Targets per axis.</param>
    /// <param name="name">The star's name.</param>
    /// <param name="token">The automation's token.</param>
    /// <returns>A task.</returns>
    /// <exception cref="MountException">NotConnected when there is no controller, or a controller error.</exception>
    /// <exception cref="AutomationError">When a target is not a finite number (before anything moves), or the slew times out (after stopping both axes).</exception>
    /// <exception cref="OperationCanceledException">When cancelled (after stopping both axes).</exception>
    private async Task RunSlewAsync(Dictionary<MountAxis, double> positions, string name, CancellationToken token)
    {
        IMountController c = controller ?? throw MountException.NotConnected();
        // Deviation: never send a goto for a NaN or infinite target (AuxMount turns it into position 0).
        if (positions.Values.Any(p => !double.IsFinite(p))) throw new AutomationError($"Could not work out where {name} is.");
        SetActivity(MountActivity.Slewing(name), token);
        await InMotionAsync(() => GoToAsync(c, positions, name, token));
        token.ThrowIfCancellationRequested();
        Append(new MountLogEntry(0, MountLogEntry.LineKind.Info, $"Arrived at {name}"));
        await clock.SleepAsync(tuning.Settle, token);
        // The old sighting says nothing about the new star; search around where we arrived.
        if (lastFix is StarFix f) lastFix = new StarFix(Point2.Zero, f.FrameWidth, f.FrameHeight);
        if (state.IsCalibrated && lastFix is not null) await RunRecenterAsync(token);
        token.ThrowIfCancellationRequested();
        Mutate(s => s with { Message = $"Arrived at {name}." });
    }

    /// <summary>Turns both axes to their positions and waits until they are there; stops them when that fails or is cancelled.</summary>
    /// <param name="c">The controller.</param>
    /// <param name="positions">Targets by axis, as fractions of a turn; an axis that is absent is not moved.</param>
    /// <param name="name">The star's name, for the error.</param>
    /// <param name="token">Cancels the slew.</param>
    /// <returns>A task that completes when both axes have arrived.</returns>
    /// <exception cref="AutomationError">When the axes have not arrived within the slew timeout.</exception>
    /// <exception cref="OperationCanceledException">When <paramref name="token"/> is cancelled.</exception>
    private async Task GoToAsync(IMountController c, Dictionary<MountAxis, double> positions, string name, CancellationToken token)
    {
        try
        {
            foreach (MountAxis axis in AllAxes)
            {
                token.ThrowIfCancellationRequested(); // a Stop during the first goto must not start the second axis
                if (positions.TryGetValue(axis, out double p)) await c.GotoAsync(axis, p, CancellationToken.None);
            }
            double start = clock.Now;
            while (true)
            {
                await clock.SleepAsync(0.5, token);
                bool done = true;
                // Both axes are asked every time, as in Swift.
                foreach (MountAxis axis in AllAxes)
                {
                    if (!await c.IsSlewDoneAsync(axis, CancellationToken.None)) done = false;
                }
                if (done) break;
                if (clock.Now - start > tuning.SlewTimeout)
                    throw new AutomationError($"The mount did not reach {name}. Check nothing is in its way.");
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            await SafeStopAllAsync(c); // a goto keeps going on its own unless stopped
            throw;
        }
        finally
        {
            ResetGears(); // a goto ends with moves of its own
        }
    }

    /// <summary>
    /// Runs a movement that ends with its own stop, and keeps it as <see cref="automationMotion"/> so that whatever moves
    /// the mount next can wait for that stop.
    /// </summary>
    /// <param name="move">The movement.</param>
    /// <returns>A task that ends as the movement does.</returns>
    private async Task InMotionAsync(Func<Task> move)
    {
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        automationMotion = ended.Task;
        try { await move(); }
        finally { ended.SetResult(); }
    }

    #endregion

    #region Search

    /// <summary>
    /// Points the view at a series of nearby places until the star shows up: first just past where it was last
    /// seen (it usually left by that edge), then square rings around that. Gives up after the last ring and
    /// returns to where it started.
    /// </summary>
    /// <param name="responses">Pixels per second per axis at <paramref name="rate"/>.</param>
    /// <param name="rate">The calibration rate.</param>
    /// <param name="token">The automation's token.</param>
    /// <returns>The star where it was found.</returns>
    /// <exception cref="AutomationError">When there is no sighting to go on, or the star is not found.</exception>
    /// <exception cref="OperationCanceledException">When cancelled.</exception>
    private async Task<StarFix> SearchAsync(Dictionary<MountAxis, Point2> responses, int rate, CancellationToken token)
    {
        StarFix last = lastFix ?? throw AutomationError.StarLost(); // nothing to go on (or tried already)
        lastFix = null; // one search per sighting: a failed search is not repeated automatically
        TuningOptions t = tuning;
        double size = last.MinDimension;
        IReadOnlyList<Point2> places = SearchPlaces(last, t.SearchStep * size, t.SearchRings, last.EdgeFraction >= t.SearchEdge);
        Point2 view = Point2.Zero; // where the view points now, in the image coordinates at the start
        for (int k = 0; k < places.Count; k++)
        {
            SetActivity(MountActivity.Searching(k + 1, places.Count), token);
            view += await MoveViewAsync(places[k] - view, responses, rate, token);
            if (await MeasureAsync(token) is StarFix fix)
            {
                Append(new MountLogEntry(0, MountLogEntry.LineKind.Info, $"Found the star at search step {k + 1}"));
                return fix;
            }
        }
        await MoveViewAsync(Point2.Zero - view, responses, rate, token);
        throw new AutomationError("Could not find the star nearby. Move it back into view and try again.");
    }

    /// <summary>Moves the view by <paramref name="delta"/> image pixels (the star moves by minus delta).</summary>
    /// <param name="delta">The view move, pixels.</param>
    /// <param name="responses">Pixels per second per axis at <paramref name="rate"/>.</param>
    /// <param name="rate">The reference rate.</param>
    /// <param name="token">The automation's token.</param>
    /// <returns>How far the view went, by the responses.</returns>
    /// <exception cref="OperationCanceledException">When cancelled.</exception>
    private async Task<Point2> MoveViewAsync(Point2 delta, Dictionary<MountAxis, Point2> responses, int rate, CancellationToken token)
    {
        IReadOnlyList<MountPulse> pulses = RecenterPlanner.Plan(delta, responses, rate, Math.Min(rate + 2, 9), 0.3, 30);
        Point2 moved = Point2.Zero;
        foreach (MountPulse p in pulses)
        {
            await CorrectAsync(p, rate, token);
            double speed = SlewRate.Speed(p.Rate) / SlewRate.Speed(rate);
            Point2 r = responses.TryGetValue(p.Axis, out Point2 v) ? v : Point2.Zero;
            moved -= r * (p.Duration * speed * (int)p.Direction);
        }
        return moved;
    }

    /// <summary>Forgets where the gears stand, for example after moves that the app did not time itself.</summary>
    private void ResetGears() =>
        gears = calibration?.Backlash?.ToDictionary(kv => kv.Key, kv => new GearPlay(kv.Value, clock.Now)) ?? new();

    /// <summary>Notes that an axis started moving or stopped, to know where its gears stand.</summary>
    /// <param name="axis">The axis.</param>
    /// <param name="direction">Which way it moves, or null when it stopped.</param>
    /// <param name="rate">The rate, 1 to 9; ignored for a stop.</param>
    private void NoteDrive(MountAxis axis, MoveDirection? direction, int rate = 0)
    {
        double speed = direction is MoveDirection d ? SlewRate.Speed(rate) * (int)d : 0;
        if (gears.TryGetValue(axis, out GearPlay? g)) g.Drive(speed, clock.Now, tracking: !wantsTrackingOff);
    }

    /// <summary>Makes a planned move; when the axis reverses and backlash is compensated, turns through the slack first.</summary>
    /// <param name="p">The move.</param>
    /// <param name="slackRate">The rate for turning through the slack, 1 to 9.</param>
    /// <param name="token">The automation's token.</param>
    /// <returns>A task.</returns>
    /// <exception cref="OperationCanceledException">When cancelled.</exception>
    private async Task CorrectAsync(MountPulse p, int slackRate, CancellationToken token)
    {
        if (compensatesBacklash)
        {
            NoteDrive(p.Axis, null); // up to date with the tracking since the last move
            double seconds = (gears.TryGetValue(p.Axis, out GearPlay? g) ? g.Slack(p.Direction) : 0) / SlewRate.Speed(slackRate);
            if (seconds >= 0.05) await PulseAsync(p.Axis, p.Direction, slackRate, seconds, token, settles: false);
        }
        await PulseAsync(p.Axis, p.Direction, p.Rate, p.Duration, token);
    }

    /// <summary>
    /// Moves an axis for a time, always ending with a stop (also when cancelled), then waits for the mount to
    /// settle. Stops use <see cref="CancellationToken.None"/>. Deviations: a NaN, infinite or negative time is
    /// refused before anything moves (Swift would sleep for it); a move that fails is followed by a stop-all,
    /// since a move that timed out may still have reached the motor.
    /// </summary>
    /// <param name="axis">The axis.</param>
    /// <param name="direction">The direction.</param>
    /// <param name="rate">The rate, 1 to 9.</param>
    /// <param name="seconds">How long; finite and 0 or more.</param>
    /// <param name="token">The automation's token.</param>
    /// <param name="settles">Whether to wait afterwards; false when another move of the axis follows at once.</param>
    /// <returns>A task.</returns>
    /// <exception cref="MountException">NotConnected when there is no controller, or a controller error.</exception>
    /// <exception cref="AutomationError">When <paramref name="seconds"/> is not a usable time.</exception>
    /// <exception cref="OperationCanceledException">When cancelled (after the stop).</exception>
    private async Task PulseAsync(MountAxis axis, MoveDirection direction, int rate, double seconds, CancellationToken token, bool settles = true)
    {
        IMountController c = controller ?? throw MountException.NotConnected();
        token.ThrowIfCancellationRequested();
        if (!double.IsFinite(seconds) || seconds < 0)
            throw new AutomationError("Could not work out how long to move the mount. Calibrate the mount again.");
        await InMotionAsync(() => MoveForAsync(c, axis, direction, rate, seconds, token));
        if (settles) await clock.SleepAsync(tuning.Settle, token);
    }

    /// <summary>Moves an axis for a time and stops it, also when that fails or is cancelled.</summary>
    /// <param name="c">The controller.</param>
    /// <param name="axis">The axis.</param>
    /// <param name="direction">The direction.</param>
    /// <param name="rate">The slew rate, 1 to 9.</param>
    /// <param name="seconds">How long; 0 or more.</param>
    /// <param name="token">Cancels the wait.</param>
    /// <returns>A task that completes when the axis has stopped.</returns>
    private async Task MoveForAsync(IMountController c, MountAxis axis, MoveDirection direction, int rate, double seconds, CancellationToken token)
    {
        try
        {
            await c.MoveAsync(axis, direction, rate, CancellationToken.None);
            NoteDrive(axis, direction, rate);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            ResetGears();
            await SafeStopAllAsync(c);
            throw;
        }
        try
        {
            await clock.SleepAsync(seconds, token);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            try
            {
                await c.StopAsync(axis, CancellationToken.None);
                NoteDrive(axis, null);
            }
            catch (Exception stopError) when (stopError is not OutOfMemoryException)
            {
                ResetGears();
                // Swift's try?: the original error is the one reported.
            }
            throw;
        }
        try
        {
            await c.StopAsync(axis, CancellationToken.None);
            NoteDrive(axis, null);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            ResetGears();
            await SafeStopAllAsync(c);
            throw;
        }
    }

    /// <summary>The axis name used in messages.</summary>
    /// <param name="axis">The axis.</param>
    /// <returns>"azimuth" or "altitude".</returns>
    private static string AxisName(MountAxis axis) => axis == MountAxis.Azimuth ? "azimuth" : "altitude";

    #endregion
}
