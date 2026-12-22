// windows/CollimationBuddy.App/Views/CameraView.xaml.cs
// Purpose:
//   The exposure and the optics.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.ViewModels;
using CollimationBuddy.ViewModels.Panels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CollimationBuddy.App.Views;

/// <summary>
/// The camera panel. Its sliders are not bound: a slider corrects its value while its range is being set, and a
/// two-way binding would send that to the camera.
/// </summary>
public sealed partial class CameraView : UserControl
{
    /// <summary>True while the controls are being set, so their changes are not the user's.</summary>
    private bool isUpdating;

    /// <summary>Creates the panel.</summary>
    /// <param name="session">The session it shows.</param>
    public CameraView(ScopeSession session)
    {
        Camera = new CameraViewModel(session);
        InitializeComponent();
        Follow(Exposure, value => Camera.Exposure = value);
        Follow(Sensitivity, value => Camera.Sensitivity = value);
        Follow(Zoom, value => Camera.Zoom = value);
        Follow(FocusSlider, value => Camera.LensPosition = value);
        Camera.PropertyChanged += (_, _) => Update();
        Update();
    }

    /// <summary>What the panel shows.</summary>
    internal CameraViewModel Camera { get; }

    /// <summary>Sends the user's changes of a slider on.</summary>
    /// <param name="slider">The slider.</param>
    /// <param name="change">What a change does.</param>
    private void Follow(Slider slider, Action<double> change)
    {
        slider.StepFrequency = 0.01; // they are logarithms, or 0 to 1
        slider.SmallChange = 0.02;
        slider.LargeChange = 0.2;
        slider.IsThumbToolTipEnabled = false; // it would show the logarithm; the value is above the slider
        slider.ValueChanged += (_, e) => { if (!isUpdating) change(e.NewValue); };
    }

    /// <summary>Shows the camera's settings.</summary>
    private void Update()
    {
        isUpdating = true;
        try
        {
            Set(Exposure, Camera.ExposureMinimum, Camera.ExposureMaximum, Camera.Exposure, Camera.CanSetExposure, Camera.HasExposureSlider);
            Set(Sensitivity, Camera.SensitivityMinimum, Camera.SensitivityMaximum, Camera.Sensitivity, Camera.CanSetExposure, Camera.HasSensitivitySlider);
            Set(Zoom, Camera.ZoomMinimum, Camera.ZoomMaximum, Camera.Zoom, true, true);
            Set(FocusSlider, 0, 1, Camera.LensPosition, true, true);
            Zoom1.IsChecked = Camera.Zoom < 1.5;
            Zoom2.IsChecked = Camera.Zoom >= 1.5;
            if (Lens.ItemsSource != Camera.Lenses) Lens.ItemsSource = Camera.Lenses;
            Lens.SelectedItem = Camera.Lens;
        }
        finally { isUpdating = false; }
    }

    /// <summary>Sets a slider.</summary>
    /// <param name="slider">The slider.</param>
    /// <param name="minimum">The lowest value.</param>
    /// <param name="maximum">The highest value.</param>
    /// <param name="value">The value.</param>
    /// <param name="enabled">Whether the user can change it.</param>
    /// <param name="shown">Whether it is of use.</param>
    private static void Set(Slider slider, double minimum, double maximum, double value, bool enabled, bool shown)
    {
        slider.Visibility = Show.If(shown);
        slider.IsEnabled = enabled;
        if (!shown || !double.IsFinite(value)) return;
        slider.Maximum = Math.Max(maximum, slider.Minimum); // the range may not turn inside out on the way
        slider.Minimum = minimum;
        slider.Maximum = maximum;
        slider.Value = value;
    }

    /// <summary>The user chose a lens.</summary>
    /// <param name="sender">The list.</param>
    /// <param name="e">Unused.</param>
    private void OnLens(object sender, SelectionChangedEventArgs e)
    {
        if (!isUpdating) Camera.Lens = Lens.SelectedItem as LensChoice;
    }

    /// <summary>The user chose a zoom.</summary>
    /// <param name="sender">The choice.</param>
    /// <param name="e">Unused.</param>
    private void OnZoom(object sender, RoutedEventArgs e)
    {
        if (!isUpdating) Camera.Zoom = ReferenceEquals(sender, Zoom2) ? 2 : 1;
    }
}
