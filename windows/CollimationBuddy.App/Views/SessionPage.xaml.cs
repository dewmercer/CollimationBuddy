// windows/CollimationBuddy.App/Views/SessionPage.xaml.cs
// Purpose:
//   The whole screen: arranges the picture, the guidance and the panels for the width of the window.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.App.Services;
using CollimationBuddy.Core;
using CollimationBuddy.ViewModels;
using CollimationBuddy.ViewModels.Panels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace CollimationBuddy.App.Views;

/// <summary>The session's screen.</summary>
public sealed partial class SessionPage : UserControl
{
    /// <summary>From this width, in units of 1/96 inch, the panels stand beside the picture.</summary>
    private const double SidebarThreshold = 900;

    /// <summary>The session.</summary>
    private readonly ScopeSession session;

    /// <summary>The mount, shown by the panel and by the arrows around the picture.</summary>
    private readonly MountViewModel mount;

    /// <summary>The mount panel.</summary>
    private readonly MountView mountView;

    /// <summary>The arrows around the picture.</summary>
    private readonly JogOverlay arrows;

    /// <summary>Moves the scope with the keyboard.</summary>
    private readonly KeyboardJog keyboard;

    /// <summary>Whether the panels stand beside the picture; null before the first layout.</summary>
    private bool? isWide;

    /// <summary>Creates the screen.</summary>
    /// <param name="session">The session it shows.</param>
    public SessionPage(ScopeSession session)
    {
        this.session = session;
        mount = new MountViewModel(session);
        keyboard = new KeyboardJog(mount);
        InitializeComponent();
        mountView = new MountView(mount);
        arrows = new JogOverlay(mount);
        JogPlace.Child = arrows;
        Guidance.Children.Add(new GuidanceView(session));
        Panels.Children.Add(mountView);
        Panels.Children.Add(new CameraView(session));
        var settings = new SettingsView(session);
        settings.PlaceScrewsAsked += PlaceScrews;
        Panels.Children.Add(settings);
        var placing = new ScrewPlacementPanel(session);
        placing.Finished += EndPlacingScrews;
        Live.AngleChosen += placing.Placement.Place;
        PlacingPlace.Child = placing;
        mountView.FindStarAsked += ShowStarGuide;
        ShowTab();
        Live.LayoutChanged += PlaceArrows;
        StatusPlace.SizeChanged += (_, _) => PlaceArrows();
        Dialogs.Opening += EndJog;
        ShowMode();
        ShowObservingMode();
        StatusPlace.Child = new StatusView(session);
        Live.Drawn += (bitmap, star) => Inset.ShowPart(bitmap, session.ShowStarInset ? star : null, isWide == true ? 200 : 130);
        Live.Follow(session);
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ScopeSession.AnalysisMode)) ShowMode();
            if (e.PropertyName == nameof(ScopeSession.ObservingMode)) ShowObservingMode();
        };
    }

    /// <summary>Shows the star guide; only now is the location asked for.</summary>
    private async void ShowStarGuide()
    {
        var view = new StarGuideView(session);
        _ = view.Guide.OpenAsync();
        try { await Dialogs.ShowPanelAsync("Stars", view, this); }
        finally { view.Guide.Dispose(); }
    }

    /// <summary>Lets the user show where the screws are. The arrows would be in the way, unless the mount is moving.</summary>
    private void PlaceScrews()
    {
        if (isWide != true) Side.Visibility = Visibility.Collapsed;
        EndJog();
        Live.IsPlacingScrews = true;
        PlacingPlace.Visibility = Visibility.Visible;
        JogPlace.Visibility = Show.Unless(session.Mount.Activity.Kind == MountActivityKind.Idle);
    }

    /// <summary>The user is done placing the screws.</summary>
    private void EndPlacingScrews()
    {
        Live.IsPlacingScrews = false;
        PlacingPlace.Visibility = Visibility.Collapsed;
        JogPlace.Visibility = Visibility.Visible;
    }

    /// <summary>Marks the session's mode.</summary>
    private void ShowMode() => (session.AnalysisMode == AnalysisMode.Coarse ? Coarse : Fine).IsChecked = true;

    /// <summary>The user chose a mode.</summary>
    /// <param name="sender">The choice.</param>
    /// <param name="e">Unused.</param>
    private void OnMode(object sender, RoutedEventArgs e) => session.SetAnalysisMode(ReferenceEquals(sender, Fine) ? AnalysisMode.Fine : AnalysisMode.Coarse);

    /// <summary>Shows on the day/night button the mode it switches to: a moon by day, a sun at night.</summary>
    private void ShowObservingMode()
    {
        DayNightIcon.Glyph = session.ObservingMode.Other() == ObservingMode.Night ? "\uE708" : "\uE706";
        AutomationProperties.SetName(DayNight, session.ObservingMode.SwitchTitle());
    }

    /// <summary>Switches between day and night mode.</summary>
    /// <param name="sender">The button.</param>
    /// <param name="e">Unused.</param>
    private void OnDayNight(object sender, RoutedEventArgs e) => session.SetObservingMode(session.ObservingMode.Other());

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
        ShowTab();
    }

    /// <summary>Shows the panel of the chosen tab.</summary>
    private void ShowTab()
    {
        int chosen = Tabs.Items.IndexOf(Tabs.SelectedItem);
        for (int i = 0; i < Panels.Children.Count; i++) Panels.Children[i].Visibility = Show.If(i == chosen);
    }

    /// <summary>Puts the arrows around the picture, below the status panel where it is in the way.</summary>
    private void PlaceArrows()
    {
        if (Live.PictureLayout is not { } picture) return;
        double middle = picture.X + picture.Width / 2 - 28; // the left edge of the up arrow
        bool covered = StatusPlace.Margin.Left + StatusPlace.ActualWidth > middle;
        arrows.Arrange(picture, Live.ActualWidth, Live.ActualHeight, covered ? StatusPlace.Margin.Top + StatusPlace.ActualHeight : 0);
    }

    /// <summary>Ends every move the user is holding, because its end may not be seen: the window loses the focus or a dialog opens.</summary>
    internal void EndJog()
    {
        keyboard.Release();
        mountView.EndJog();
        arrows.End();
    }

    /// <summary>A key went down, before the focused control gets it.</summary>
    /// <param name="sender">This page.</param>
    /// <param name="e">The key.</param>
    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (KeyOf(e.Key) is { } key && keyboard.KeyDown(key, UseOf(FocusManager.GetFocusedElement(XamlRoot)), e.KeyStatus.WasKeyDown)) e.Handled = true;
    }

    /// <summary>A key went up.</summary>
    /// <param name="sender">This page.</param>
    /// <param name="e">The key.</param>
    private void OnKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (KeyOf(e.Key) is { } key && keyboard.KeyUp(key)) e.Handled = true;
    }

    /// <summary>The meaning of a key.</summary>
    /// <param name="key">The key.</param>
    /// <returns>What it does here, or null.</returns>
    private static JogKey? KeyOf(VirtualKey key) => key switch
    {
        VirtualKey.Up => JogKey.Up,
        VirtualKey.Down => JogKey.Down,
        VirtualKey.Left => JogKey.Left,
        VirtualKey.Right => JogKey.Right,
        VirtualKey.Space => JogKey.Space,
        VirtualKey.R => JogKey.R,
        _ => null,
    };

    /// <summary>What a control does with keys.</summary>
    /// <param name="focused">The control with the focus, or null.</param>
    /// <returns>The keys it needs.</returns>
    private static KeyUse UseOf(object? focused) => focused switch
    {
        TextBox or PasswordBox or RichEditBox => KeyUse.Text,
        Slider or Selector or SelectorItem or RadioButton or SelectorBarItem or ItemContainer or MenuFlyoutItemBase or ScrollViewer => KeyUse.Arrows,
        _ => KeyUse.None,
    };
}
