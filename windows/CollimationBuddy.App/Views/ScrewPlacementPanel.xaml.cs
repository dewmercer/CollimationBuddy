// windows/CollimationBuddy.App/Views/ScrewPlacementPanel.xaml.cs
// Purpose:
//   The panel shown while the user shows where the screws are on the picture.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.ViewModels;
using CollimationBuddy.ViewModels.Panels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CollimationBuddy.App.Views;

/// <summary>Showing where the screws are.</summary>
public sealed partial class ScrewPlacementPanel : UserControl
{
    /// <summary>Creates the panel.</summary>
    /// <param name="session">The session it changes.</param>
    public ScrewPlacementPanel(ScopeSession session)
    {
        Placement = new ScrewPlacementViewModel(session);
        InitializeComponent();
    }

    /// <summary>Raised when the user is done.</summary>
    internal event Action? Finished;

    /// <summary>What the panel shows.</summary>
    internal ScrewPlacementViewModel Placement { get; }

    /// <summary>The user is done.</summary>
    /// <param name="sender">The button.</param>
    /// <param name="e">Unused.</param>
    private void OnDone(object sender, RoutedEventArgs e) => Finished?.Invoke();
}
