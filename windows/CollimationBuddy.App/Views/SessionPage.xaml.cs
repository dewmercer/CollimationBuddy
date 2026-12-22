// windows/CollimationBuddy.App/Views/SessionPage.xaml.cs
// Purpose:
//   The whole screen: arranges the picture, the guidance and the panels for the width of the window.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;
using CollimationBuddy.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CollimationBuddy.App.Views;

/// <summary>The session's screen.</summary>
public sealed partial class SessionPage : UserControl
{
    /// <summary>From this width, in units of 1/96 inch, the panels stand beside the picture.</summary>
    private const double SidebarThreshold = 900;

    /// <summary>The session.</summary>
    private readonly ScopeSession session;

    /// <summary>Whether the panels stand beside the picture; null before the first layout.</summary>
    private bool? isWide;

    /// <summary>Creates the screen.</summary>
    /// <param name="session">The session it shows.</param>
    public SessionPage(ScopeSession session)
    {
        this.session = session;
        InitializeComponent();
        ShowMode();
        StatusPlace.Child = new StatusView(session);
        Live.Drawn += (bitmap, star) => Inset.ShowPart(bitmap, session.ShowStarInset ? star : null, isWide == true ? 200 : 130);
        Live.Follow(session);
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ScopeSession.AnalysisMode)) ShowMode();
        };
    }

    /// <summary>Marks the session's mode.</summary>
    private void ShowMode() => (session.AnalysisMode == AnalysisMode.Coarse ? Coarse : Fine).IsChecked = true;

    /// <summary>The user chose a mode.</summary>
    /// <param name="sender">The choice.</param>
    /// <param name="e">Unused.</param>
    private void OnMode(object sender, RoutedEventArgs e) => session.SetAnalysisMode(ReferenceEquals(sender, Fine) ? AnalysisMode.Fine : AnalysisMode.Coarse);

    /// <summary>Changes the arrangement when the width passes the threshold.</summary>
    /// <param name="sender">This page.</param>
    /// <param name="e">The new size.</param>
    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool wide = e.NewSize.Width >= SidebarThreshold;
        if (wide == isWide) return;
        isWide = wide;
        Move(Mode, wide ? WideMode : NarrowMode);
        Move(Guidance, wide ? WideGuidance : NarrowGuidance);
        SideTop.Visibility = Show.If(wide);
        Bottom.Visibility = Show.Unless(wide);
        CloseSide.Visibility = Show.Unless(wide);
        Side.Visibility = Show.If(wide);
        Grid.SetColumn(Side, wide ? 1 : 0);
    }

    /// <summary>Puts an element in another place.</summary>
    /// <param name="element">The element.</param>
    /// <param name="place">Its new place.</param>
    private static void Move(FrameworkElement element, Border place)
    {
        if (element.Parent is Border old) old.Child = null;
        place.Child = element;
    }

    /// <summary>Opens a panel over the picture, in a narrow window.</summary>
    /// <param name="sender">The button; its tag is the number of the tab.</param>
    /// <param name="e">Unused.</param>
    private void OnOpenPanel(object sender, RoutedEventArgs e)
    {
        Tabs.SelectedItem = Tabs.Items[int.Parse((string)((Button)sender).Tag, System.Globalization.CultureInfo.InvariantCulture)];
        Side.Visibility = Visibility.Visible;
        CloseSide.Focus(FocusState.Programmatic);
    }

    /// <summary>Closes the panel over the picture.</summary>
    /// <param name="sender">The button.</param>
    /// <param name="e">Unused.</param>
    private void OnCloseSide(object sender, RoutedEventArgs e) => Side.Visibility = Visibility.Collapsed;

    /// <summary>Shows the chosen panel.</summary>
    /// <param name="sender">The tabs.</param>
    /// <param name="args">Unused.</param>
    private void OnTab(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        int chosen = sender.Items.IndexOf(sender.SelectedItem);
        for (int i = 0; i < Panels.Children.Count; i++) Panels.Children[i].Visibility = Show.If(i == chosen);
    }
}
