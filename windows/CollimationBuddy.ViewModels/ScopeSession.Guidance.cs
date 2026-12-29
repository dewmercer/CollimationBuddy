// windows/CollimationBuddy.ViewModels/ScopeSession.Guidance.cs
// Purpose:
//   The session's guidance: the screw-calibration wizard, instructions, the collimated state, focus and seeing.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;

namespace CollimationBuddy.ViewModels;

/// <content>What the measurements mean and what to do about them.</content>
public sealed partial class ScopeSession
{
    /// <summary>Smoothed samples needed for one screw-calibration measurement.</summary>
    private const int CalibrationSamples = 10;

    /// <summary>Confidence needed for one screw-calibration measurement, 0 to 1.</summary>
    private const double CalibrationConfidence = 0.35;

    /// <summary>Decides when the scope is collimated.</summary>
    private readonly CollimationDetector detector = new();

    /// <summary>Notices when a screw calibration may no longer fit.</summary>
    private readonly CalibrationMonitor calibrationMonitor = new();

    /// <summary>Follows the star's size.</summary>
    private readonly FocusTracker focusTracker = new();

    /// <summary>Rates how steady the air is.</summary>
    private readonly SeeingMonitor seeingMonitor = new();

    /// <summary>The active profile's screw calibrations.</summary>
    private Dictionary<AnalysisMode, ScrewCalibration> calibrations = new();

    /// <summary>The wizard while it runs, or null.</summary>
    private ScrewCalibrator? calibrator;

    /// <summary>Backs <see cref="Guidance"/>.</summary>
    private GuidanceState guidance = new();

    /// <summary>Backs <see cref="Focus"/>.</summary>
    private FocusReading? focus;

    /// <summary>Backs <see cref="Seeing"/>.</summary>
    private SeeingReading? seeing;

    /// <summary>The wizard's step, the screw instructions, or the collimated state.</summary>
    public GuidanceState Guidance { get => guidance; private set => SetProperty(ref guidance, value); }

    /// <summary>Fine mode: the star's size now and the best seen; null until measured.</summary>
    public FocusReading? Focus { get => focus; private set => SetProperty(ref focus, value); }

    /// <summary>How steady the air is, against the current tolerance; null until measured.</summary>
    public SeeingReading? Seeing { get => seeing; private set => SetProperty(ref seeing, value); }

    /// <summary>How close counts as collimated.</summary>
    public CollimationTolerance Tolerance => preferences.Tolerance;

    /// <summary>Play a sound when the scope becomes collimated.</summary>
    public bool SoundCues => preferences.SoundCues;

    /// <summary>With a calibrated mount, recenter around screw steps and while collimating.</summary>
    public bool AutoRecenter => preferences.AutoRecenter;

    /// <summary>Calibrating the mount measures its backlash, and the app's own moves make up for it on each reversal.</summary>
    public bool CompensatesBacklash => preferences.CompensatesBacklash;

    /// <summary>The error that counts as collimated now.</summary>
    private double Threshold => CollimationThresholds.Threshold(AnalysisMode, Tolerance);

    /// <summary>Switches between Coarse and Fine; every measurement starts over.</summary>
    /// <param name="mode">The mode.</param>
    public void SetAnalysisMode(AnalysisMode mode)
    {
        services.Ui.VerifyAccess();
        if (mode == AnalysisMode) return;
        AnalysisMode = mode;
        calibrator = null; // calibrations are per mode
        calibrationMonitor.Restart();
        ResetMeasurements();
    }

    /// <summary>Starts the wizard that learns what each screw does.</summary>
    public void StartScrewCalibration()
    {
        services.Ui.VerifyAccess();
        calibrator = new ScrewCalibrator(AnalysisMode);
        ResetEstimate();
        detector.Reset();
        RefreshGuidance();
        RecenterForScrewStep(); // measure the baseline with the star centred
    }

    /// <summary>The user finished turning the screw the wizard asked for; ignored at any other time.</summary>
    public void ConfirmScrewTurned()
    {
        services.Ui.VerifyAccess();
        if (calibrator is not { Phase: { Kind: CalibrationPhaseKind.AwaitingTurn, Screw: { } screw } } wizard) return;
        (source as SyntheticFrameSource)?.TurnScrew(screw, wizard.Step);
        wizard.ConfirmTurn();
        ResetEstimate(); // measure only frames taken after the turn
        RefreshGuidance();
        RecenterForScrewStep(); // a turn moves the star
    }

    /// <summary>Leaves the wizard without changing the calibration.</summary>
    public void CancelScrewCalibration()
    {
        services.Ui.VerifyAccess();
        calibrator = null;
        RefreshGuidance();
    }

    /// <summary>Goes on with the calibration that <see cref="GuidanceState.CalibrationDoubt"/> is about.</summary>
    public void KeepScrewCalibration()
    {
        services.Ui.VerifyAccess();
        calibrationMonitor.Keep(AnalysisMode, calibrations.Values);
        RefreshGuidance();
    }

    /// <summary>Forgets the screw calibration for the current mode.</summary>
    public void ClearScrewCalibration()
    {
        services.Ui.VerifyAccess();
        calibrations.Remove(AnalysisMode);
        PersistCalibrations();
        RefreshGuidance();
    }

    /// <summary>Simulated star only: turns a simulated screw.</summary>
    /// <param name="instruction">The screw and how far.</param>
    public void SimulateScrewTurn(ScrewInstruction instruction)
    {
        services.Ui.VerifyAccess();
        if (source is not SyntheticFrameSource star) return;
        star.TurnScrew(instruction.Screw, instruction.Turns);
        ResetEstimate(); // the pattern just changed
    }

    /// <summary>Sets how close counts as collimated, and judges again.</summary>
    /// <param name="tolerance">The tolerance.</param>
    public void SetTolerance(CollimationTolerance tolerance)
    {
        services.Ui.VerifyAccess();
        UpdatePreferences(p => p with { Tolerance = tolerance });
        OnPropertyChanged(nameof(Tolerance));
        detector.Reset();
        RefreshGuidance();
    }

    /// <summary>Turns the collimated sound on or off.</summary>
    /// <param name="enabled">Whether to play it.</param>
    public void SetSoundCues(bool enabled)
    {
        services.Ui.VerifyAccess();
        UpdatePreferences(p => p with { SoundCues = enabled });
        OnPropertyChanged(nameof(SoundCues));
    }

    /// <summary>Turns recentering while collimating on or off.</summary>
    /// <param name="enabled">Whether to recenter.</param>
    public void SetAutoRecenter(bool enabled)
    {
        services.Ui.VerifyAccess();
        UpdatePreferences(p => p with { AutoRecenter = enabled });
        OnPropertyChanged(nameof(AutoRecenter));
    }

    /// <summary>Turns measuring the mount's backlash and making up for it on or off.</summary>
    /// <param name="enabled">Whether it is on.</param>
    public void SetCompensatesBacklash(bool enabled)
    {
        services.Ui.VerifyAccess();
        UpdatePreferences(p => p with { CompensatesBacklash = enabled });
        coordinator.CompensatesBacklash = enabled;
        OnPropertyChanged(nameof(CompensatesBacklash));
    }

    /// <summary>Forgets the best focus, for example after the seeing changed.</summary>
    public void ResetFocus()
    {
        services.Ui.VerifyAccess();
        focusTracker.Reset();
        Focus = null;
    }

    /// <summary>Takes the active profile's screw calibrations into use.</summary>
    private void LoadCalibrations()
    {
        calibrations = new Dictionary<AnalysisMode, ScrewCalibration>();
        foreach (ScrewCalibration c in profileStore.Active.Calibrations) calibrations[c.Mode] = c; // the last of a mode wins
    }

    /// <summary>Saves the screw calibrations in the active profile.</summary>
    private void PersistCalibrations()
    {
        ScrewCalibration[] values = calibrations.Values.OrderBy(c => c.Mode).ToArray();
        UpdateActiveProfile(p => p with { Calibrations = values });
    }

    /// <summary>Updates the focus meter and the seeing from a frame.</summary>
    /// <param name="result">The analysis.</param>
    /// <param name="timestamp">When the frame was taken, seconds.</param>
    private void MeasureFocusAndSeeing(AnalysisResult result, double timestamp)
    {
        if (result.Mode == AnalysisMode.Fine && result.HalfFluxRadius is { } size)
        {
            focusTracker.Add(size);
            Focus = focusTracker.Reading;
        }
        seeingMonitor.Add(result, timestamp);
        Seeing = seeingMonitor.Reading(Threshold);
    }

    /// <summary>Advances the wizard and the collimated state after each frame.</summary>
    /// <param name="measured">Whether the frame could be measured (its star was found).</param>
    private void UpdateGuidance(bool measured)
    {
        if (calibrator is { Phase.IsMeasuring: true } wizard
            && Estimate is { SampleCount: >= CalibrationSamples, Confidence: >= CalibrationConfidence } e)
        {
            wizard.Record(GuidanceSolver.ErrorVector(e));
            ResetEstimate();
            if (wizard.Result is { } result)
            {
                calibrations[result.Mode] = result;
                PersistCalibrations();
                calibrator = null;
                calibrationMonitor.Calibrated(result.Mode);
                MoveScrews(result);
                services.Feedback.CalibrationFinished();
            }
            else services.Feedback.Step();
        }
        if (calibrator is null)
        {
            if (detector.Update(Estimate, Threshold, Elapsed, measured)) services.Feedback.Collimated(SoundCues);
            calibrationMonitor.Observe(Estimate, measured, calibrations.ContainsKey(AnalysisMode), detector.IsCollimated,
                services.Time.GetUtcNow().ToUnixTimeMilliseconds() / 1000.0);
        }
        LogHistory();
        RefreshGuidance();
    }

    /// <summary>Rebuilds <see cref="Guidance"/> from the state behind it.</summary>
    private void RefreshGuidance()
    {
        ScrewCalibration? calibration = calibrations.GetValueOrDefault(AnalysisMode);
        var g = new GuidanceState
        {
            Mode = AnalysisMode,
            IsCalibrated = calibration is not null,
            CalibrationStep = ScrewCalibrator.StepFor(AnalysisMode),
        };
        if (calibrator is not null)
        {
            Guidance = g with
            {
                CalibrationPhase = calibrator.Phase,
                MeasurementProgress = Math.Min(1, (double)(Estimate?.SampleCount ?? 0) / CalibrationSamples),
            };
            return;
        }
        g = g with
        {
            IsCollimated = detector.IsCollimated,
            PictureIsMirrored = TrustedCalibration(AnalysisMode) is { } trusted ? Core.ScrewPlacement.IsMirroredIn(trusted) : null,
        };
        if (!g.IsCollimated && calibration is not null) g = g with { CalibrationDoubt = calibrationMonitor.Doubt(AnalysisMode) };
        if (!g.IsCollimated && g.CalibrationDoubt is null && calibration is not null && Estimate is { SampleCount: >= 5 } e && e.Mode == AnalysisMode)
            g = g with { Instructions = GuidanceSolver.Solve(GuidanceSolver.ErrorVector(e), calibration) };
        Guidance = g;
    }

    /// <summary>Forgets everything measured from frames: the estimate, the collimated state, focus and seeing.</summary>
    private void ResetMeasurements()
    {
        ResetEstimate();
        detector.Reset();
        ResetFocusAndSeeing();
        RefreshGuidance();
    }

    /// <summary>Forgets the focus and the seeing.</summary>
    private void ResetFocusAndSeeing()
    {
        ResetFocus();
        seeingMonitor.Reset();
        Seeing = null;
    }
}
