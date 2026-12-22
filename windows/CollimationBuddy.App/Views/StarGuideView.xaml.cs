// windows/CollimationBuddy.App/Views/StarGuideView.xaml.cs
// Purpose:
//   Bright stars to collimate on, and slewing to them.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.ViewModels;
using CollimationBuddy.ViewModels.Panels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace CollimationBuddy.App.Views;

/// <summary>The star guide, shown in a dialog.</summary>
public sealed partial class StarGuideView : UserControl
{
    /// <summary>Creates the guide.</summary>
    /// <param name="session">The session it shows.</param>
    public StarGuideView(ScopeSession session)
    {
        Guide = new StarGuideViewModel(session);
        InitializeComponent();
        Lowest.Changed += value => Guide.MinAltitude = value;
        Highest.Changed += value => Guide.MaxAltitude = value;
        Guide.PropertyChanged += (_, _) => Update();
        Update();
        // Space stops the scope here as it does in the window.
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Space || !Guide.IsSlewing) return;
            Guide.StopCommand.Execute(null);
            e.Handled = true;
        };
    }

    /// <summary>What the guide shows.</summary>
    internal StarGuideViewModel Guide { get; }

    /// <summary>Shows the altitudes.</summary>
    private void Update()
    {
        Lowest.Set(Guide.MinAltitude, 0, Guide.HighestMinimum);
        Highest.Set(Guide.MaxAltitude, Guide.LowestMaximum, 90);
    }

    /// <summary>Hides a star's note when it has none.</summary>
    /// <param name="sender">The element.</param>
    /// <param name="e">Unused.</param>
    private void OnNoteLoaded(object sender, RoutedEventArgs e) => Show.RowText(sender, (((FrameworkElement)sender).DataContext as StarRow)?.Note);

    /// <summary>A star's Sync button is on screen.</summary>
    /// <param name="sender">The button.</param>
    /// <param name="e">Unused.</param>
    private void OnSyncLoaded(object sender, RoutedEventArgs e) => Use((Button)sender, Guide.SyncCommand, "Sync on");

    /// <summary>A star's Go button is on screen.</summary>
    /// <param name="sender">The button.</param>
    /// <param name="e">Unused.</param>
    private void OnGoLoaded(object sender, RoutedEventArgs e) => Use((Button)sender, Guide.GoCommand, "Slew to");

    /// <summary>Connects a button of a star.</summary>
    /// <param name="button">The button.</param>
    /// <param name="command">What it does.</param>
    /// <param name="what">What a screen reader says before the star's name.</param>
    private static void Use(Button button, System.Windows.Input.ICommand command, string what)
    {
        if (button.DataContext is not StarRow star) return;
        button.CommandParameter = star.Name;
        button.Command = command;
        AutomationProperties.SetName(button, $"{what} {star.Name}");
    }
}
