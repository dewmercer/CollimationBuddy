// windows/CollimationBuddy.Cameras/IVideoDriver.cs
// Purpose:
//   What the capture needs from an ordinary USB camera; the real one calls Windows, tests use a fake.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

namespace CollimationBuddy.Cameras;

/// <summary>What a USB camera can do.</summary>
/// <param name="Name">Its name.</param>
/// <param name="FrameWidth">The width of its pictures in pixels.</param>
/// <param name="ExposureSteps">The exposures it can be set to, as powers of two in seconds; null when it chooses the exposure itself.</param>
/// <param name="Gain">Its gains, in its own unit; null when gain cannot be set.</param>
public sealed record VideoCameraInfo(
    string Name, int FrameWidth, (int Shortest, int Longest)? ExposureSteps, (int Lowest, int Highest)? Gain);

/// <summary>A picture from a USB camera, valid only during the call that hands it over.</summary>
/// <param name="luma">The brightness of each pixel, row by row.</param>
/// <param name="width">The width in pixels.</param>
/// <param name="height">The height in pixels.</param>
/// <param name="stride">The bytes from one row to the next.</param>
/// <param name="isVideoRange">Whether black is 16 and white 235, instead of 0 and 255.</param>
/// <param name="time">When it was taken, in seconds; rising.</param>
public readonly ref struct VideoFrame(ReadOnlySpan<byte> luma, int width, int height, int stride, bool isVideoRange, double time)
{
    /// <summary>The brightness of each pixel, row by row.</summary>
    public ReadOnlySpan<byte> Luma { get; } = luma;

    /// <summary>The width in pixels.</summary>
    public int Width { get; } = width;

    /// <summary>The height in pixels.</summary>
    public int Height { get; } = height;

    /// <summary>The bytes from one row to the next.</summary>
    public int Stride { get; } = stride;

    /// <summary>Whether black is 16 and white 235, instead of 0 and 255.</summary>
    public bool IsVideoRange { get; } = isVideoRange;

    /// <summary>When it was taken, in seconds; rising.</summary>
    public double Time { get; } = time;
}

/// <summary>Takes a picture.</summary>
/// <param name="frame">The picture; copy what is needed later.</param>
public delegate void VideoFrameHandler(VideoFrame frame);

/// <summary>A camera problem that looking again would not solve. A missing camera is a CameraMissingException instead.</summary>
/// <param name="message">What to tell the user.</param>
public sealed class VideoException(string message) : Exception(message);

/// <summary>An ordinary USB camera. Calls are never made at the same time; pictures arrive on other threads.</summary>
public interface IVideoDriver
{
    /// <summary>Opens the first camera plugged in by USB and starts its video.</summary>
    /// <param name="onFrame">Gets the pictures; may be called before this returns.</param>
    /// <param name="onFailure">Told once when the camera fails or is unplugged later.</param>
    /// <returns>What it can do.</returns>
    /// <exception cref="Core.CameraMissingException">When there is no camera, or it cannot be used right now.</exception>
    /// <exception cref="VideoException">When the camera cannot be used at all.</exception>
    Task<VideoCameraInfo> OpenAsync(VideoFrameHandler onFrame, Action<Exception> onFailure);

    /// <summary>Sets the exposure. A camera that refuses it keeps the old one.</summary>
    /// <param name="step">The exposure is 2^step seconds.</param>
    /// <returns>Whether the camera took it.</returns>
    bool SetExposure(int step);

    /// <summary>Sets the gain. A camera that refuses it keeps the old one.</summary>
    /// <param name="gain">The gain in the camera's unit.</param>
    /// <returns>Whether the camera took it.</returns>
    bool SetGain(int gain);

    /// <summary>Stops the video and lets the camera go; does nothing when it is closed. Never fails.</summary>
    /// <returns>A task.</returns>
    Task CloseAsync();
}
