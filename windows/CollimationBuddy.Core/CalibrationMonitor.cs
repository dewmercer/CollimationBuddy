// windows/CollimationBuddy.Core/CalibrationMonitor.cs
// Purpose:
//   Notices when a screw calibration may no longer fit, because the camera may have been moved or because
//   a turn made the reading worse (port of CalibrationMonitor.swift).
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text.Json.Serialization;

namespace CollimationBuddy.Core;

/// <summary>Why a screw calibration may no longer fit.</summary>
[JsonConverter(typeof(RawValueEnumConverter<CalibrationDoubt>))]
public enum CalibrationDoubt
{
    /// <summary>It was made earlier, and the camera may have been taken off or turned since.</summary>
    MayHaveMoved,

    /// <summary>The reading got worse after a turn.</summary>
    GotWorse,
}

/// <summary>
/// Decides whether to ask about a screw calibration before using it. A calibration is only right while the
/// camera stays as it was, which the app can't see. So one that wasn't made just now is doubted until the user
/// says that nothing moved, and any is doubted when the reading gets clearly worse.
/// A class here (a mutable struct in Swift); not thread-safe.
/// </summary>
public sealed class CalibrationMonitor
{
    /// <summary>Without a star for longer than this, the camera may have been taken off. Seconds.</summary>
    internal const double BreakSeconds = 600;

    /// <summary>A reading counts once it has stayed the same for this long. Seconds.</summary>
    internal const double SettleSeconds = 2;

    /// <summary>Samples a reading needs, as in the calibration.</summary>
    internal const int MinimumSamples = 10;

    /// <summary>Confidence a reading needs, 0 to 1, as in the calibration.</summary>
    internal const double MinimumConfidence = 0.35;

    /// <summary>
    /// An error this many times the earlier one is worse. Making the smaller of two turns first can raise it
    /// by 15 % with a perfect calibration.
    /// </summary>
    internal const double WorseFactor = 1.2;

    /// <summary>The modes whose calibration fits, as far as is known.</summary>
    private readonly HashSet<AnalysisMode> trusted = new();

    /// <summary>When a star was last measured, seconds; null before the first.</summary>
    private double? lastMeasured;

    /// <summary>The settled reading that later ones are compared with; null until there is one.</summary>
    private Point2? baseline;

    /// <summary>The newest reading, and since when it has stayed the same; null when there is none.</summary>
    private (Point2 Reading, double Since)? candidate;

    /// <summary>Whether the reading got worse after a turn.</summary>
    private bool gotWorse;

    /// <summary>How far apart two readings are that differ by more than noise.</summary>
    /// <param name="mode">The analysis mode.</param>
    /// <returns>The distance, in the units of the mode's error.</returns>
    private static double Noise(AnalysisMode mode) => mode == AnalysisMode.Coarse ? 0.004 : 0.02;

    /// <summary>Why the calibration of a mode may not fit.</summary>
    /// <param name="mode">The mode; it must have a calibration.</param>
    /// <returns>The reason, or null when there is none.</returns>
    public CalibrationDoubt? Doubt(AnalysisMode mode) =>
        !trusted.Contains(mode) ? CalibrationDoubt.MayHaveMoved : gotWorse ? CalibrationDoubt.GotWorse : null;

    /// <summary>Doubts every calibration: another telescope or camera is in use.</summary>
    public void DoubtAll()
    {
        trusted.Clear();
        Restart();
    }

    /// <summary>A mode has just been calibrated.</summary>
    /// <param name="mode">The mode.</param>
    public void Calibrated(AnalysisMode mode)
    {
        trusted.Add(mode);
        Restart();
    }

    /// <summary>
    /// The user wants to go on with a mode's calibration. If the camera hasn't moved since that one was made,
    /// the ones made after it fit too.
    /// </summary>
    /// <param name="mode">The mode.</param>
    /// <param name="calibrations">All calibrations of the telescope.</param>
    /// <exception cref="ArgumentNullException">When <paramref name="calibrations"/> is null.</exception>
    public void Keep(AnalysisMode mode, IEnumerable<ScrewCalibration> calibrations)
    {
        ArgumentNullException.ThrowIfNull(calibrations);
        ScrewCalibration[] all = calibrations.ToArray();
        if (all.FirstOrDefault(c => c.Mode == mode) is not { } kept) return;
        foreach (ScrewCalibration c in all)
            if (c.Date >= kept.Date) trusted.Add(c.Mode);
        gotWorse = false;
    }

    /// <summary>Forgets the readings, which can't be compared with the ones to come (another mode or orientation).</summary>
    public void Restart()
    {
        baseline = null;
        candidate = null;
        gotWorse = false;
    }

    /// <summary>Follows the reading. Call it after every frame, except while calibrating.</summary>
    /// <param name="estimate">The smoothed estimate; null when there is none.</param>
    /// <param name="measured">Whether the frame could be measured (its star was found).</param>
    /// <param name="isCalibrated">Whether the estimate's mode has a calibration.</param>
    /// <param name="isCollimated">Whether the telescope counts as collimated.</param>
    /// <param name="time">The time in seconds, on a clock that keeps running while the device sleeps.</param>
    public void Observe(RollingEstimator.Estimate? estimate, bool measured, bool isCalibrated, bool isCollimated, double time)
    {
        if (measured)
        {
            if (time - lastMeasured > BreakSeconds) DoubtAll();
            lastMeasured = time;
        }
        if (isCollimated || !isCalibrated)
        {
            Restart(); // no turn is expected
            return;
        }
        if (!measured || estimate is not { SampleCount: >= MinimumSamples, Confidence: >= MinimumConfidence } e)
        {
            candidate = null;
            return;
        }
        Point2 reading = GuidanceSolver.ErrorVector(e);
        double noise = Noise(e.Mode);
        if (candidate is not { } c || (reading - c.Reading).Length >= noise)
        {
            candidate = (reading, time);
            return;
        }
        if (time - c.Since < SettleSeconds) return;
        if (baseline is not { } before)
        {
            baseline = reading;
            return;
        }
        double rise = reading.Length - before.Length;
        if (rise >= 2 * noise && reading.Length > WorseFactor * before.Length)
        {
            gotWorse = true;
            baseline = reading;
        }
        else if (rise <= 0 || (reading - before).Length < noise)
        {
            baseline = reading;
        } // else a little worse: keep the earlier reading, so that small steps the wrong way add up
    }
}
