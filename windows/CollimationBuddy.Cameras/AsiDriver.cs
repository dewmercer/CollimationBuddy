// windows/CollimationBuddy.Cameras/AsiDriver.cs
// Purpose:
//   Talks to the first ZWO camera through ZWO's SDK. Port of ASICameraDriver.swift.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;

namespace CollimationBuddy.Cameras;

/// <summary>The first ZWO camera plugged into this PC.</summary>
public sealed class AsiDriver : IZwoDriver
{
    /// <summary>The share of the USB bandwidth to use, percent; the rest is for other devices.</summary>
    private const int BandwidthPercent = 80;

    /// <summary>After this many waits without a frame, the camera counts as gone.</summary>
    private const int MaxTimeouts = 3;

    /// <summary>The longest single wait in milliseconds, so that a stop is noticed soon.</summary>
    private const int Slice = 200;

    /// <summary>The open camera, or null.</summary>
    private int? camera;

    /// <summary>The region set last.</summary>
    private ZwoRegion region;

    /// <summary>Whether the video runs.</summary>
    private bool isRunning;

    /// <summary>Waits without a frame, one after the other.</summary>
    private int timeouts;

    /// <summary>Whether a ZWO camera is plugged in.</summary>
    /// <returns>True when ZWO's library finds one.</returns>
    /// <exception cref="ZwoException">When the library is missing or damaged.</exception>
    public static bool HasCamera() => Guarded(() => AsiNative.ASIGetNumOfConnectedCameras() > 0);

    /// <inheritdoc/>
    public ZwoCameraInfo Open() => Guarded(() =>
    {
        Close();
        if (AsiNative.ASIGetNumOfConnectedCameras() <= 0)
            throw new CameraMissingException(PcCameraSource.NoCamera);
        Check(AsiNative.ASIGetCameraProperty(out AsiNative.CameraInfo found, 0));
        int id = found.CameraId;
        Check(AsiNative.ASIOpenCamera(id));
        try
        {
            Check(AsiNative.ASIInitCamera(id));
            Dictionary<int, AsiNative.ControlCaps> controls = Controls(id);
            if (!controls.TryGetValue(AsiNative.Gain, out AsiNative.ControlCaps gain)
                || !controls.TryGetValue(AsiNative.Exposure, out AsiNative.ControlCaps exposure))
                throw new ZwoException("This camera's exposure and gain cannot be set.");
            if (controls.TryGetValue(AsiNative.Bandwidth, out AsiNative.ControlCaps usb) && usb.IsWritable != 0)
                Check(AsiNative.ASISetControlValue(id, AsiNative.Bandwidth, Math.Clamp(BandwidthPercent, usb.MinValue, usb.MaxValue), 0));
            if (controls.TryGetValue(AsiNative.HighSpeed, out AsiNative.ControlCaps speed) && speed.IsWritable != 0)
                Check(AsiNative.ASISetControlValue(id, AsiNative.HighSpeed, 0, 0));
            camera = id;
            double shortest = exposure.MinValue / 1e6;
            return new ZwoCameraInfo(found.Name, found.MaxWidth, found.MaxHeight,
                gain.MinValue, Math.Max(gain.MinValue, gain.MaxValue), shortest, Math.Max(shortest, exposure.MaxValue / 1e6));
        }
        catch
        {
            _ = AsiNative.ASICloseCamera(id);
            throw;
        }
    });

    /// <inheritdoc/>
    public void SetRegion(ZwoRegion region)
    {
        int id = OpenCamera();
        bool wasRunning = isRunning;
        if (wasRunning)
        {
            _ = AsiNative.ASIStopVideoCapture(id);
            isRunning = false;
        }
        Check(AsiNative.ASISetROIFormat(id, region.Width, region.Height, 1, AsiNative.Raw16));
        Check(AsiNative.ASISetStartPos(id, region.X, region.Y));
        this.region = region;
        timeouts = 0;
        if (wasRunning) StartVideo();
    }

    /// <inheritdoc/>
    public void SetExposure(double seconds, int gain)
    {
        int id = OpenCamera();
        Check(AsiNative.ASISetControlValue(id, AsiNative.Exposure, (int)Math.Clamp(Math.Round(seconds * 1e6), 1, int.MaxValue), 0));
        Check(AsiNative.ASISetControlValue(id, AsiNative.Gain, gain, 0));
        timeouts = 0;
    }

    /// <inheritdoc/>
    public void StartVideo()
    {
        int id = OpenCamera();
        if (isRunning) return;
        Check(AsiNative.ASIStartVideoCapture(id));
        isRunning = true;
    }

    /// <inheritdoc/>
    public bool ReadFrame(ushort[] buffer, double timeout, CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        int id = OpenCamera(), pixels = region.Width * region.Height;
        if (pixels == 0 || buffer.Length < pixels) throw new ZwoException("The frame buffer does not match the camera's region.");
        long end = Environment.TickCount64 + (long)(timeout * 1000);
        while (!stop.IsCancellationRequested)
        {
            int wait = (int)Math.Clamp(end - Environment.TickCount64, 1, Slice);
            int result = AsiNative.ASIGetVideoData(id, buffer, pixels * sizeof(ushort), wait);
            if (result != AsiNative.Timeout)
            {
                if (result != 0 && AsiNative.ASIGetNumOfConnectedCameras() <= 0) result = AsiNative.CameraRemoved; // whatever it says
                Check(result);
                timeouts = 0;
                return true;
            }
            if (Environment.TickCount64 < end) continue;
            if (AsiNative.ASIGetNumOfConnectedCameras() <= 0 || ++timeouts >= MaxTimeouts) throw ErrorFor(AsiNative.CameraRemoved);
            return false;
        }
        return false;
    }

    /// <inheritdoc/>
    public void Close()
    {
        if (camera is not { } id) return;
        _ = AsiNative.ASIStopVideoCapture(id);
        _ = AsiNative.ASICloseCamera(id);
        (camera, region, isRunning, timeouts) = (null, default, false, 0);
    }

    /// <summary>The error for a code of the SDK.</summary>
    /// <param name="code">The code, not 0.</param>
    /// <returns>The error.</returns>
    internal static Exception ErrorFor(int code) => code == AsiNative.CameraRemoved
        ? new CameraMissingException("The camera was unplugged, or another program is using it.")
        : new ZwoException($"The ZWO camera reported error {code}.");

    /// <summary>Runs something that may be the first use of ZWO's library.</summary>
    /// <typeparam name="T">The type of its result.</typeparam>
    /// <param name="action">What to run.</param>
    /// <returns>Its result.</returns>
    /// <exception cref="ZwoException">When the library is missing or damaged.</exception>
    internal static T Guarded<T>(Func<T> action)
    {
        try { return action(); }
        catch (Exception e) when (e is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            throw new ZwoException("ZWO's camera library, ASICamera2.dll, is missing or damaged. Unzip the app again into an empty folder.");
        }
    }

    /// <summary>Throws unless a call succeeded.</summary>
    /// <param name="code">What it returned.</param>
    /// <exception cref="CameraMissingException">When the camera was unplugged.</exception>
    /// <exception cref="ZwoException">When the call failed for another reason.</exception>
    private static void Check(int code)
    {
        if (code != 0) throw ErrorFor(code);
    }

    /// <summary>The camera's controls by type.</summary>
    /// <param name="id">The camera.</param>
    /// <returns>The controls.</returns>
    /// <exception cref="CameraMissingException">When the camera was unplugged.</exception>
    /// <exception cref="ZwoException">When the camera does not answer.</exception>
    private static Dictionary<int, AsiNative.ControlCaps> Controls(int id)
    {
        Check(AsiNative.ASIGetNumOfControls(id, out int count));
        var controls = new Dictionary<int, AsiNative.ControlCaps>();
        for (int i = 0; i < count; i++)
        {
            Check(AsiNative.ASIGetControlCaps(id, i, out AsiNative.ControlCaps caps));
            controls[caps.ControlType] = caps;
        }
        return controls;
    }

    /// <summary>The open camera.</summary>
    /// <returns>Its number.</returns>
    /// <exception cref="ZwoException">When no camera is open.</exception>
    private int OpenCamera() => camera ?? throw new ZwoException("The camera is not open.");
}
