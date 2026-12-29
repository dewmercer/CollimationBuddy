// windows/CollimationBuddy.ViewModels/ScopeSession.Screws.cs
// Purpose:
//   Where the session marks the screws on the picture.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;

namespace CollimationBuddy.ViewModels;

/// <content>The screws on the picture.</content>
public sealed partial class ScopeSession
{
    /// <summary>Backs <see cref="ScrewPlacement"/>.</summary>
    private ScrewPlacement? screwPlacement;

    /// <summary>Where the screws are on the picture; null until the user has shown it.</summary>
    public ScrewPlacement? ScrewPlacement { get => screwPlacement; private set => SetProperty(ref screwPlacement, value); }

    /// <summary>Marks the screws on the picture and remembers where they are, except for the simulated star.</summary>
    /// <param name="placement">Where they are, or null to stop marking them.</param>
    public void SetScrewPlacement(ScrewPlacement? placement)
    {
        services.Ui.VerifyAccess();
        foreach (AnalysisMode mode in Enum.GetValues<AnalysisMode>())
            if (TrustedCalibration(mode) is { } calibration) placement = placement?.Learn(calibration);
        KeepScrewPlacement(placement);
    }

    /// <summary>Moves the marks to where a new calibration shows the screws.</summary>
    /// <param name="calibration">The calibration.</param>
    private void MoveScrews(ScrewCalibration calibration)
    {
        if (ScrewPlacement is { } placement) KeepScrewPlacement(placement.Follow(calibration));
    }

    /// <summary>Shows the placement of the star in use: the profile's, or the simulated star's own.</summary>
    private void LoadScrewPlacement() =>
        ScrewPlacement = UsesSimulatedStar ? Core.ScrewPlacement.Simulated(ImageOrientation) : profileStore.Active.ScrewPlacement;

    /// <summary>Takes over a placement, and saves it unless it is the simulated star's.</summary>
    /// <param name="placement">The placement, or null.</param>
    private void KeepScrewPlacement(ScrewPlacement? placement)
    {
        ScrewPlacement = placement;
        if (!UsesSimulatedStar) UpdateActiveProfile(p => p with { ScrewPlacement = placement });
    }

    /// <summary>The calibration of a mode, if it fits as far as is known.</summary>
    /// <param name="mode">The mode.</param>
    /// <returns>The calibration, or null.</returns>
    private ScrewCalibration? TrustedCalibration(AnalysisMode mode) =>
        calibrationMonitor.Doubt(mode) is null ? calibrations.GetValueOrDefault(mode) : null;
}
