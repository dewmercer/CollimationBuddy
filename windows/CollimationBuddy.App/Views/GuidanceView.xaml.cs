// windows/CollimationBuddy.App/Views/GuidanceView.xaml.cs
// Purpose:
//   The guidance: which buttons and diagram belong to each step.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.ViewModels;
using CollimationBuddy.ViewModels.Panels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CollimationBuddy.App.Views;

/// <summary>The guidance panel.</summary>
public sealed partial class GuidanceView : UserControl
{
    /// <summary>Creates the panel.</summary>
    /// <param name="session">The session it shows.</param>
    public GuidanceView(ScopeSession session)
    {
        Guidance = new GuidanceViewModel(session);
        InitializeComponent();
        Guidance.PropertyChanged += (_, _) => Update();
        Update();
    }

    /// <summary>What the panel shows.</summary>
    internal GuidanceViewModel Guidance { get; }

    /// <summary>Shows the parts that belong to the step.</summary>
    private void Update()
    {
        bool calibrating = Guidance.Panel == GuidancePanel.Calibrating;
        Diagram.Visibility = Show.If(calibrating);
        if (calibrating) Diagram.ShowTurn(Guidance.Screw, tightens: true);
        Calibrate.Visibility = Show.If(Guidance.Panel is GuidancePanel.Uncalibrated or GuidancePanel.Doubtful || Guidance.HasFailed);
        Keep.Visibility = Show.If(Guidance.KeepCommand.CanExecute(null));
        Done.Visibility = Show.If(Guidance.DoneCommand.CanExecute(null));
        Fine.Visibility = Show.If(Guidance.SwitchToFineCommand.CanExecute(null));
        Cancel.Visibility = Show.If(calibrating);
        Heading.Style = (Style)Application.Current.Resources[Guidance.Panel == GuidancePanel.Collimated ? "GoodHeadlineText" : "HeadlineText"];
        Text.Style = (Style)Application.Current.Resources[Guidance.HasFailed ? "WarningText" : "BodyText"];
    }

    /// <summary>A step's diagram is on screen.</summary>
    /// <param name="sender">The diagram.</param>
    /// <param name="e">Unused.</param>
    private void OnStepLoaded(object sender, RoutedEventArgs e)
    {
        var diagram = (ScrewDiagram)sender;
        if (diagram.DataContext is not ScrewStep step) return;
        diagram.ShowTurn(step.Instruction.Screw, step.Instruction.Tighten);
        step.PropertyChanged += (_, _) => diagram.ShowTurn(step.Instruction.Screw, step.Instruction.Tighten); // both live as long as the row
    }

    /// <summary>A step's Apply button is on screen; it is for the simulated star only.</summary>
    /// <param name="sender">The button.</param>
    /// <param name="e">Unused.</param>
    private void OnApplyLoaded(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        button.Visibility = Show.If(Guidance.CanApply);
        if (button.DataContext is ScrewStep step)
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, $"Apply to {step.Title}");
    }

    /// <summary>Turns the simulated screw.</summary>
    /// <param name="sender">The button of a step.</param>
    /// <param name="e">Unused.</param>
    private void OnApply(object sender, RoutedEventArgs e) => Guidance.ApplyCommand.Execute(((Button)sender).DataContext as ScrewStep);
}
