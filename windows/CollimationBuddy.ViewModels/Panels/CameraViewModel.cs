// windows/CollimationBuddy.ViewModels/Panels/CameraViewModel.cs
// Purpose:
//   The camera panel: exposure, gain or ISO, lens, zoom and focus.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Globalization;
using CollimationBuddy.Core;

namespace CollimationBuddy.ViewModels.Panels;

/// <summary>A lens to choose.</summary>
/// <param name="Lens">The lens.</param>
/// <param name="Title">Its name.</param>
public sealed record LensChoice(CameraLens Lens, string Title);

/// <summary>The camera panel. Which controls exist depends on the camera.</summary>
public sealed class CameraViewModel : PanelViewModel
{
    /// <summary>Shown in place of the exposure controls when <see cref="ShowsAutoExposure"/> is false.</summary>
    public const string AutoOnlyText = "This camera sets its own exposure. For a camera whose exposure can be set, see Help.";

    /// <summary>Shown below the focus slider.</summary>
    public const string FocusHint = "Leave near 1.0 (infinity) and focus with the telescope.";

    /// <summary>Backs <see cref="Lenses"/>.</summary>
    private IReadOnlyList<LensChoice> lenses = Array.Empty<LensChoice>();

    /// <summary>Creates the panel.</summary>
    /// <param name="session">The session.</param>
    public CameraViewModel(ScopeSession session)
        : base(session, nameof(ScopeSession.CameraSettings), nameof(ScopeSession.CameraCapabilities), nameof(ScopeSession.AutoExposure)) { }

    /// <summary>Whether auto exposure can be turned on and off.</summary>
    public bool ShowsAutoExposure => Capabilities?.ManualExposure != false;

    /// <summary>Whether the app keeps the exposure right.</summary>
    public bool AutoExposure
    {
        get => Session.AutoExposure;
        set => Session.SetAutoExposure(value);
    }

    /// <summary>Whether exposure and sensitivity are shown.</summary>
    public bool ShowsExposure => Capabilities?.ManualExposure == true;

    /// <summary>Whether they can be changed by hand.</summary>
    public bool CanSetExposure => ShowsExposure && !AutoExposure;

    /// <summary>The exposure time.</summary>
    public string ExposureText => Display.Exposure(Settings.ExposureDuration);

    /// <summary>Whether there is a range of exposures.</summary>
    public bool HasExposureSlider => ShowsExposure && ExposureMinimum < ExposureMaximum;

    /// <summary>The slider's lower end: the logarithm of the seconds.</summary>
    public double ExposureMinimum => Log(Capabilities?.ExposureRange.Lower ?? 1);

    /// <summary>The slider's upper end; at most 1 second.</summary>
    public double ExposureMaximum => Log(Math.Min(Capabilities?.ExposureRange.Upper ?? 1, 1));

    /// <summary>The slider's position: the logarithm of the seconds.</summary>
    public double Exposure
    {
        get => Log(Settings.ExposureDuration);
        set { if (CanSetExposure) Change(Exposure, value, s => s with { ExposureDuration = Math.Pow(10, value) }); }
    }

    /// <summary>"Gain" or "ISO", as the camera calls it.</summary>
    public string SensitivityTitle => UsesGain ? "Gain" : "ISO";

    /// <summary>The gain or ISO.</summary>
    public string SensitivityText => !double.IsFinite(Settings.Iso) ? Display.None
        : UsesGain ? ZWOGain.Gain(Settings.Iso).ToString(CultureInfo.InvariantCulture)
        : Display.Number(Math.Round(Settings.Iso, MidpointRounding.AwayFromZero), 0);

    /// <summary>Whether the camera has more than one sensitivity.</summary>
    public bool HasSensitivitySlider => ShowsExposure && SensitivityMinimum < SensitivityMaximum;

    /// <summary>The slider's lower end: the logarithm of the ISO.</summary>
    public double SensitivityMinimum => Log(Capabilities?.IsoRange.Lower ?? 1);

    /// <summary>The slider's upper end.</summary>
    public double SensitivityMaximum => Log(Capabilities?.IsoRange.Upper ?? 1);

    /// <summary>The slider's position: the logarithm of the ISO.</summary>
    public double Sensitivity
    {
        get => Log(Settings.Iso);
        set { if (CanSetExposure) Change(Sensitivity, value, s => s with { Iso = Math.Pow(10, value) }); }
    }

    /// <summary>Whether lens, zoom and focus are shown.</summary>
    public bool ShowsOptics => Capabilities is not null;

    /// <summary>Whether there is a lens to choose.</summary>
    public bool ShowsLenses => Lenses.Count > 1;

    /// <summary>The lenses.</summary>
    public IReadOnlyList<LensChoice> Lenses =>
        Keep(ref lenses, (Capabilities?.Lenses ?? Array.Empty<CameraLens>()).Select(l => new LensChoice(l, l.Title())));

    /// <summary>The lens in use. Setting null, as a list being refilled does, changes nothing.</summary>
    public LensChoice? Lens
    {
        get => Lenses.FirstOrDefault(l => l.Lens == Settings.Lens);
        set { if (value is not null && value.Lens != Settings.Lens) Session.SetCameraSettings(Settings with { Lens = value.Lens }); }
    }

    /// <summary>
    /// Whether zoom is a choice of 1× and 2×: a camera with gain zooms by cropping, and only those keep the star's scale exact.
    /// </summary>
    public bool ShowsZoomChoice => UsesGain && ZoomMaximum >= 2;

    /// <summary>Whether zoom is a slider.</summary>
    public bool ShowsZoomSlider => ShowsOptics && !UsesGain;

    /// <summary>The smallest zoom.</summary>
    public double ZoomMinimum => Capabilities?.ZoomRange.Lower ?? 1;

    /// <summary>The largest zoom.</summary>
    public double ZoomMaximum => Capabilities?.ZoomRange.Upper ?? 1;

    /// <summary>The zoom.</summary>
    public double Zoom
    {
        get => Settings.Zoom;
        set => Change(Zoom, value, s => s with { Zoom = value });
    }

    /// <summary>"2.0×".</summary>
    public string ZoomText => Display.Number(Settings.Zoom, 1, "×");

    /// <summary>Whether the camera's own focus can be set.</summary>
    public bool ShowsFocus => Capabilities?.SupportsFocusLock == true;

    /// <summary>The camera's own focus, 0 to 1 (infinity).</summary>
    public double LensPosition
    {
        get => Settings.LensPosition;
        set => Change(LensPosition, value, s => s with { LensPosition = value });
    }

    /// <summary>"1.00".</summary>
    public string LensPositionText => Display.Number(Settings.LensPosition, 2);

    /// <summary>What the camera can do; null until it runs.</summary>
    private CameraCapabilities? Capabilities => Session.CameraCapabilities;

    /// <summary>The settings in use.</summary>
    private CameraSettings Settings => Session.CameraSettings;

    /// <summary>Whether the camera has gain rather than ISO.</summary>
    private bool UsesGain => Capabilities?.Sensitivity == Core.Sensitivity.Gain;

    /// <summary>A slider position for a value.</summary>
    /// <param name="value">The value.</param>
    /// <returns>Its logarithm, base 10.</returns>
    private static double Log(double value) => Math.Log10(Math.Max(value, 1e-6));

    /// <summary>Applies a slider's new position, unless it is not a number or only the slider repeating what it was given.</summary>
    /// <param name="old">The position now.</param>
    /// <param name="value">The new position.</param>
    /// <param name="change">Changes the settings.</param>
    private void Change(double old, double value, Func<CameraSettings, CameraSettings> change)
    {
        if (double.IsFinite(value) && Math.Abs(value - old) > 1e-9) Session.SetCameraSettings(change(Settings));
    }
}
