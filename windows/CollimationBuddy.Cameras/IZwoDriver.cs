// windows/CollimationBuddy.Cameras/IZwoDriver.cs
// Purpose:
//   What the capture needs from a ZWO camera; the real one calls ZWO's SDK, tests use a fake.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

namespace CollimationBuddy.Cameras;

/// <summary>What a ZWO camera can do.</summary>
/// <param name="Name">Its name, such as "ZWO ASI678MC".</param>
/// <param name="SensorWidth">The sensor's width in pixels.</param>
/// <param name="SensorHeight">The sensor's height in pixels.</param>
/// <param name="MinGain">The lowest gain, in 0.1 dB.</param>
/// <param name="MaxGain">The highest gain, in 0.1 dB.</param>
/// <param name="MinExposure">The shortest exposure in seconds.</param>
/// <param name="MaxExposure">The longest exposure in seconds.</param>
public sealed record ZwoCameraInfo(
    string Name, int SensorWidth, int SensorHeight, int MinGain, int MaxGain, double MinExposure, double MaxExposure);

/// <summary>A camera problem that looking again would not solve. A missing camera is a CameraMissingException instead.</summary>
/// <param name="message">What to tell the user.</param>
public sealed class ZwoException(string message) : Exception(message);

/// <summary>A ZWO camera. Calls block, and are never made at the same time.</summary>
public interface IZwoDriver
{
    /// <summary>Opens the first camera with manual exposure.</summary>
    /// <returns>What it can do.</returns>
    ZwoCameraInfo Open();

    /// <summary>Chooses the part of the sensor to read; also while the video runs.</summary>
    /// <param name="region">The part.</param>
    void SetRegion(ZwoRegion region);

    /// <summary>Sets exposure and gain.</summary>
    /// <param name="seconds">The exposure in seconds.</param>
    /// <param name="gain">The gain in 0.1 dB.</param>
    void SetExposure(double seconds, int gain);

    /// <summary>Starts the video.</summary>
    void StartVideo();

    /// <summary>Waits for a frame.</summary>
    /// <param name="buffer">Receives the 16-bit pixels; at least as large as the region.</param>
    /// <param name="timeout">How long to wait, in seconds.</param>
    /// <param name="stop">Ends the wait early.</param>
    /// <returns>True with a frame, false when there was none in time.</returns>
    bool ReadFrame(ushort[] buffer, double timeout, CancellationToken stop);

    /// <summary>Closes the camera; does nothing when it is closed. Never throws.</summary>
    void Close();
}
