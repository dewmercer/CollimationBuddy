// windows/CollimationBuddy.App/Views/MountView.xaml.cs
// Purpose:
//   Connecting to the mount, moving it and centering the star.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;
using CollimationBuddy.ViewModels;
using CollimationBuddy.ViewModels.Panels;
using Microsoft.UI.Xaml.Controls;

namespace CollimationBuddy.App.Views;

/// <summary>The mount panel.</summary>
public sealed partial class MountView : UserControl
{
    /// <summary>The log lines on screen.</summary>
    private IReadOnlyList<MountLogEntry>? shownLog;

    /// <summary>Creates the panel.</summary>
    /// <param name="mount">What it shows.</param>
    public MountView(MountViewModel mount)
    {
        Mount = mount;
        InitializeComponent();
        Pad.Use(mount);
        Speed.Changed += rate => Mount.JogRate = (int)rate;
        Mount.PropertyChanged += (_, _) => Update();
        Update();
    }

    /// <summary>The user wants the star guide.</summary>
    internal event Action? FindStarAsked;

    /// <summary>What the panel shows.</summary>
    internal MountViewModel Mount { get; }

    /// <summary>Ends a move.</summary>
    internal void EndJog() => Pad.End();

    /// <summary>Shows what the bindings cannot.</summary>
    private void Update()
    {
        ConnectButton.Visibility = Show.If(Mount.ConnectCommand.CanExecute(null));
        DisconnectButton.Visibility = Show.If(Mount.DisconnectCommand.CanExecute(null));
        Speed.Set(Mount.JogRate, SlewRate.Min, SlewRate.Max);
        if (Log.IsExpanded) ShowLog();
    }

    /// <summary>Opens the star guide.</summary>
    /// <param name="sender">The button.</param>
    /// <param name="e">Unused.</param>
    private void OnFindStar(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) => FindStarAsked?.Invoke();

    /// <summary>The log is opening.</summary>
    /// <param name="sender">The expander.</param>
    /// <param name="args">Unused.</param>
    private void OnLogOpening(Expander sender, ExpanderExpandingEventArgs args) => ShowLog();

    /// <summary>Writes the log lines, unless they are on screen already.</summary>
    private void ShowLog()
    {
        IReadOnlyList<MountLogEntry> lines = Mount.LogLines;
        if (lines == shownLog) return;
        shownLog = lines;
        LogText.Text = string.Join("\n", lines.Select(Display.LogLine));
    }
}
