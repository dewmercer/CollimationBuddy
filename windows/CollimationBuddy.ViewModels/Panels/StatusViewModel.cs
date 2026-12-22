// windows/CollimationBuddy.ViewModels/Panels/StatusViewModel.cs
// Purpose:
//   The readout over the picture: the measurement, its steadiness, the seeing, warnings and the focus meter.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;
using CommunityToolkit.Mvvm.Input;

namespace CollimationBuddy.ViewModels.Panels;

/// <summary>The status panel and the focus meter.</summary>
public sealed class StatusViewModel : PanelViewModel
{
    /// <summary>Backs <see cref="Warnings"/>.</summary>
    private IReadOnlyList<string> warnings = Array.Empty<string>();

    /// <summary>Creates the panel.</summary>
    /// <param name="session">The session.</param>
    public StatusViewModel(ScopeSession session)
        : base(session, nameof(ScopeSession.Estimate), nameof(ScopeSession.LatestResult), nameof(ScopeSession.AnalysisMode),
            nameof(ScopeSession.FramesPerSecond), nameof(ScopeSession.StatusMessage), nameof(ScopeSession.RecordedFrames),
            nameof(ScopeSession.Seeing), nameof(ScopeSession.Guidance), nameof(ScopeSession.Focus), nameof(ScopeSession.Tolerance),
            nameof(ScopeSession.Mount), nameof(ScopeSession.UsesSimulatedStar)) =>
        ResetFocusCommand = Command(session.ResetFocus);

    /// <summary>True when there is a measurement for the mode on screen; otherwise <see cref="WaitingText"/> is shown.</summary>
    public bool HasReading => CurrentEstimate is not null;

    /// <summary>Shown while there is no measurement.</summary>
    public string WaitingText => Session.LatestResult is null ? "Waiting for frames…" : "Looking for a star…";

    /// <summary>What is measured.</summary>
    public string ReadingTitle => Session.AnalysisMode == AnalysisMode.Coarse ? "Shadow offset" : "Ring asymmetry";

    /// <summary>The measurement.</summary>
    public string Reading => CurrentEstimate is { } e ? Display.Reading(e.Mode, e.Error) : Display.None;

    /// <summary>True when the measurement counts as collimated (shown in green).</summary>
    public bool IsWithinTolerance => CurrentEstimate is { } e && e.Error < CollimationThresholds.Threshold(e.Mode, Session.Tolerance);

    /// <summary>"Collimated", or "Almost there…" until it has held; null when out of tolerance.</summary>
    public string? ReadingState => !IsWithinTolerance ? null : Session.Guidance.IsCollimated ? "Collimated" : "Almost there…";

    /// <summary>How far the measurements agree, 0 to 1.</summary>
    public double Steadiness => CurrentEstimate is { Confidence: var c } && double.IsFinite(c) ? Math.Clamp(c, 0, 1) : 0;

    /// <summary>True when the steadiness is good (green rather than orange).</summary>
    public bool IsSteady => Steadiness > 0.5;

    /// <summary>The seeing's rating, or null when it is not known for this mode.</summary>
    public SeeingRating? SeeingRating => CurrentSeeing?.Rating;

    /// <summary>"Seeing: Good", or null.</summary>
    public string? Seeing => CurrentSeeing is { } s ? $"Seeing: {s.Rating.Title()}" : null;

    /// <summary>What to do about the seeing, or null.</summary>
    public string? SeeingAdvice => CurrentSeeing?.Advice;

    /// <summary>"30 fps", or null while no frames arrive.</summary>
    public string? FramesPerSecond => Session.FramesPerSecond > 0 ? Display.Number(Session.FramesPerSecond, 0, " fps") : null;

    /// <summary>"REC 12", or null when not recording.</summary>
    public string? Recording => Session.RecordedFrames is { } n ? $"REC {n}" : null;

    /// <summary>An error or notice, or null.</summary>
    public string? Message => Session.StatusMessage;

    /// <summary>What the mount is doing, or that the star is simulated; null when there is a message or nothing to say.</summary>
    public string? Note => Message is null ? NoteFor(Session.Mount.Activity, Session.UsesSimulatedStar) : null;

    /// <summary>What is wrong with the picture.</summary>
    public IReadOnlyList<string> Warnings => Keep(ref warnings, WarningsFor(Session.LatestResult?.Quality ?? AnalysisQuality.None));

    /// <summary>True when the focus meter is shown.</summary>
    public bool HasFocus => CurrentFocus is not null;

    /// <summary>The star's size now.</summary>
    public string FocusSize => CurrentFocus is { } f ? Display.Number(f.Current, 1, " px") : Display.None;

    /// <summary>The smallest size seen.</summary>
    public string FocusBest => CurrentFocus is { } f ? $"best {Display.Number(f.Best, 1)}" : Display.None;

    /// <summary>True when the star is as small as it has been.</summary>
    public bool IsAtBestFocus => CurrentFocus is { Quality: >= 0.95 };

    /// <summary>Recent sizes for the little graph, oldest first.</summary>
    public IReadOnlyList<double> FocusHistory => CurrentFocus?.History ?? Array.Empty<double>();

    /// <summary>The smallest size as a number, for the graph's guide line; 0 without a reading.</summary>
    public double FocusBestValue => CurrentFocus?.Best ?? 0;

    /// <summary>Forgets the best focus.</summary>
    public IRelayCommand ResetFocusCommand { get; }

    /// <summary>The measurement for the mode on screen.</summary>
    private RollingEstimator.Estimate? CurrentEstimate => Session.Estimate is { } e && e.Mode == Session.AnalysisMode ? e : null;

    /// <summary>The seeing for the mode on screen.</summary>
    private SeeingReading? CurrentSeeing => SeeingFor(Session.AnalysisMode, Session.Seeing);

    /// <summary>The focus, shown only in Fine mode.</summary>
    private FocusReading? CurrentFocus => Session.AnalysisMode == AnalysisMode.Fine ? Session.Focus : null;

    /// <summary>The text for an activity.</summary>
    /// <param name="activity">What the mount is doing.</param>
    /// <param name="simulated">Whether the star is simulated.</param>
    /// <returns>The text, or null.</returns>
    internal static string? NoteFor(MountActivity activity, bool simulated) => activity.Kind switch
    {
        MountActivityKind.Calibrating => "Calibrating mount…",
        MountActivityKind.Recentering => "Recentering…",
        MountActivityKind.Searching => "Searching for the star…",
        MountActivityKind.Slewing => MountViewModel.TextOf(activity),
        _ => simulated ? "Simulated star" : null,
    };

    /// <summary>Seeing that belongs to a mode.</summary>
    /// <param name="mode">The mode on screen.</param>
    /// <param name="seeing">The latest reading.</param>
    /// <returns>The reading, or null when it is for the other mode.</returns>
    internal static SeeingReading? SeeingFor(AnalysisMode mode, SeeingReading? seeing) => seeing?.Mode == mode ? seeing : null;

    /// <summary>Explains the flags of an analysis.</summary>
    /// <param name="quality">The flags.</param>
    /// <returns>One line per problem.</returns>
    private static IEnumerable<string> WarningsFor(AnalysisQuality quality)
    {
        if (quality.HasFlag(AnalysisQuality.NoStar)) yield return "No star found. Center a bright star and defocus it.";
        if (quality.HasFlag(AnalysisQuality.Saturated)) yield return "Overexposed. Lower the exposure or ISO.";
        if (quality.HasFlag(AnalysisQuality.NearEdge)) yield return "Star is near the edge. Recenter it.";
        if (quality.HasFlag(AnalysisQuality.NoShadow)) yield return "No central shadow. Defocus further, or use Fine mode near focus.";
        if (quality.HasFlag(AnalysisQuality.RatioImplausible)) yield return "This doesn't look like a defocused SCT star.";
        if (quality.HasFlag(AnalysisQuality.PoorFit)) yield return "Unsteady image (seeing or clouds).";
    }
}
