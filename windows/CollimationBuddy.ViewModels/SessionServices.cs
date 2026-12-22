// windows/CollimationBuddy.ViewModels/SessionServices.cs
// Purpose:
//   What the session needs from the app: the UI thread, storage, cameras, the mount, sounds and location.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;

namespace CollimationBuddy.ViewModels;

/// <summary>Sounds and other cues. Called on the UI thread; must return at once.</summary>
public interface IFeedback
{
    /// <summary>A screw-calibration measurement was taken.</summary>
    void Step();

    /// <summary>The screw calibration is complete.</summary>
    void CalibrationFinished();

    /// <summary>The scope became collimated.</summary>
    /// <param name="withSound">Whether the user wants a sound.</param>
    void Collimated(bool withSound);
}

/// <summary>Makes the small pictures kept with the history. Called off the UI thread.</summary>
public interface IJpegEncoder
{
    /// <summary>Encodes a picture as JPEG.</summary>
    /// <param name="image">The picture.</param>
    /// <param name="quality">0 to 1.</param>
    /// <param name="maxDimension">The longer side is reduced to this many pixels.</param>
    /// <returns>The file's bytes, or null when it cannot be encoded.</returns>
    byte[]? Encode(LumaImage image, double quality, int maxDimension);
}

/// <summary>Finds where the telescope is; a kilometre is close enough for the star positions.</summary>
public interface ILocationProvider
{
    /// <summary>Asks for the location once.</summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The location, or null with the problem in words for the user.</returns>
    Task<(GeoLocation? Location, string? Problem)> RequestAsync(CancellationToken cancellationToken);
}

/// <summary>Everything <see cref="ScopeSession"/> gets from the app.</summary>
public sealed class SessionServices
{
    /// <summary>The UI thread, which the session lives on.</summary>
    public required UiContext Ui { get; init; }

    /// <summary>Where the profiles and preferences are kept.</summary>
    public required IKeyValueStore Store { get; init; }

    /// <summary>The folder for the collimation history.</summary>
    public required string HistoryDirectory { get; init; }

    /// <summary>The folder recordings are created in.</summary>
    public required string RecordingsDirectory { get; init; }

    /// <summary>The app's version, saved in recordings.</summary>
    public required string AppVersion { get; init; }

    /// <summary>
    /// Makes the source for real cameras. It chooses the camera each time it is started, and throws
    /// <see cref="CameraMissingException"/> from its start when there is none.
    /// </summary>
    public required Func<IFrameSource> CreateCamera { get; init; }

    /// <summary>Makes the simulated star.</summary>
    public Func<IFrameSource> CreateSimulatedStar { get; init; } = static () => new SyntheticFrameSource();

    /// <summary>Whether to show the simulated star until the user chooses.</summary>
    public bool SimulatedByDefault { get; init; }

    /// <summary>The time of day, delays and measured intervals.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>The mount's time source.</summary>
    public IMountClock MountClock { get; init; } = new SystemMountClock();

    /// <summary>Makes the controller for a real mount; called for each connect. SkyPortal over Wi-Fi unless changed.</summary>
    public Func<IMountController> CreateMount { get; init; } = static () => new AuxMount(connector: new WifiConnector().ConnectAsync);

    /// <summary>Sounds and other cues.</summary>
    public required IFeedback Feedback { get; init; }

    /// <summary>Makes the history pictures.</summary>
    public required IJpegEncoder Jpeg { get; init; }

    /// <summary>Finds the telescope's location.</summary>
    public required ILocationProvider Location { get; init; }

    /// <summary>Turns and analyses a frame, off the UI thread; null means the real analysis. For tests.</summary>
    internal Func<LumaImage, ImageOrientation, AnalysisMode, (LumaImage Image, AnalysisResult Result)>? Analyze { get; init; }
}
