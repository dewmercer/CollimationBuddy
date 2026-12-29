// windows/CollimationBuddy.ViewModels/Panels/ScrewPlacementViewModel.cs
// Purpose:
//   The panel in which the user shows where the screws are on the picture (port of ScrewPlacementPanel in ScrewMarksView.swift).
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;
using CommunityToolkit.Mvvm.Input;

namespace CollimationBuddy.ViewModels.Panels;

/// <summary>Showing where the screws are.</summary>
public sealed class ScrewPlacementViewModel : PanelViewModel
{
    /// <summary>The panel's title.</summary>
    public const string Title = "Where is screw A?";

    /// <summary>What to do.</summary>
    public const string Text = "Hold a finger in front of the telescope, reaching in from the tube’s edge toward screw A. Click the side of the ring that goes dark.";

    /// <summary>The choice until the screws are placed. A camera on a PC usually takes the place of the diagonal.</summary>
    private bool mirrored;

    /// <summary>Creates the panel.</summary>
    /// <param name="session">The session.</param>
    public ScrewPlacementViewModel(ScopeSession session)
        : base(session, nameof(ScopeSession.ScrewPlacement), nameof(ScopeSession.Guidance))
    {
        RemoveCommand = Command(() => session.SetScrewPlacement(null), () => session.ScrewPlacement is not null);
    }

    /// <summary>Whether the user can say how the picture is flipped; false when the calibration shows it.</summary>
    public bool CanChooseMirrored => Session.Guidance.PictureIsMirrored is null;

    /// <summary>Whether the picture is mirrored. Setting it leaves screw A where it is.</summary>
    public bool IsMirrored
    {
        get => Session.Guidance.PictureIsMirrored ?? Session.ScrewPlacement?.IsMirrored ?? mirrored;
        set
        {
            if (value == IsMirrored || !CanChooseMirrored) return;
            mirrored = value;
            if (Session.ScrewPlacement is { } p) Session.SetScrewPlacement(new ScrewPlacement(p.Angle, value));
            Refresh();
        }
    }

    /// <summary>Explains the choice, or says what the calibration shows.</summary>
    public string MirroredText => Session.Guidance.PictureIsMirrored switch
    {
        true => "The calibration shows that the picture is mirrored.",
        false => "The calibration shows that the picture is not mirrored.",
        null => "On with a star diagonal, off without one. If you flipped the image in Settings, the other way around. Calibrating the screws checks this.",
    };

    /// <summary>Stops marking the screws.</summary>
    public IRelayCommand RemoveCommand { get; }

    /// <summary>Puts screw A somewhere.</summary>
    /// <param name="angle">Its direction from the star's middle in radians, clockwise from the right.</param>
    public void Place(double angle) => Session.SetScrewPlacement(new ScrewPlacement(angle, IsMirrored));
}
