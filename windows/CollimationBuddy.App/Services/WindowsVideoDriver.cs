// windows/CollimationBuddy.App/Services/WindowsVideoDriver.cs
// Purpose:
//   An ordinary USB camera through Windows' camera classes: finds it, reads its pictures, sets exposure and gain.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Diagnostics;
using System.Runtime.InteropServices;
using CollimationBuddy.Cameras;
using CollimationBuddy.Core;
using Windows.Devices.Enumeration;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.Devices;
using Windows.Media.MediaProperties;
using WinRT;

namespace CollimationBuddy.App.Services;

/// <summary>The first USB camera, read through MediaCapture.</summary>
internal sealed class WindowsVideoDriver : IVideoDriver
{
    /// <summary>Shown when Windows does not allow it.</summary>
    private const string Refused =
        "Windows does not let this app use your camera. Turn on camera access, also for desktop apps, in Windows Settings > Privacy & security > Camera.";

    /// <summary>Shown when the camera stops by itself.</summary>
    private const string Gone = "The camera was unplugged, or another program is using it.";

    /// <summary>MF_MT_VIDEO_NOMINAL_RANGE: which values are black and white.</summary>
    private static readonly Guid NominalRange = new("C21B8EE5-B956-4071-8DAF-325EDF5CAB11");

    /// <summary>MFNominalRange_0_255.</summary>
    private const uint FullRange = 1;

    /// <summary>The open camera, or null.</summary>
    private MediaCapture? capture;

    /// <summary>Its pictures, or null.</summary>
    private MediaFrameReader? reader;

    /// <summary>Gets the pictures.</summary>
    private VideoFrameHandler? onFrame;

    /// <summary>Told when the camera fails.</summary>
    private Action<Exception>? onFailure;

    /// <summary>Whether black is 16; known from the first picture on.</summary>
    private bool? isVideoRange;

    /// <inheritdoc/>
    public async Task<VideoCameraInfo> OpenAsync(VideoFrameHandler onFrame, Action<Exception> onFailure)
    {
        await CloseAsync().ConfigureAwait(false);
        try
        {
            DeviceInformation device = await FindAsync().ConfigureAwait(false) ?? throw new CameraMissingException(PcCameraSource.NoCamera);
            (this.onFrame, this.onFailure, isVideoRange) = (onFrame, onFailure, null);
            capture = new MediaCapture();
            capture.Failed += CaptureFailed;
            await capture.InitializeAsync(new MediaCaptureInitializationSettings
            {
                VideoDeviceId = device.Id,
                StreamingCaptureMode = StreamingCaptureMode.Video,
                SharingMode = MediaCaptureSharingMode.ExclusiveControl, // needed to change the size and exposure
                MemoryPreference = MediaCaptureMemoryPreference.Cpu,
            }).AsTask().ConfigureAwait(false);
            MediaFrameSource source = SourceOf(capture) ?? throw new VideoException("This USB camera has no picture the app can use.");
            MediaFrameFormat format = LargestOf(source) ?? throw new VideoException("This USB camera has no picture the app can use.");
            await source.SetFormatAsync(format).AsTask().ConfigureAwait(false);
            bool isGray = string.Equals(format.Subtype, MediaEncodingSubtypes.L8, StringComparison.OrdinalIgnoreCase);
            reader = await capture.CreateFrameReaderAsync(source, isGray ? MediaEncodingSubtypes.L8 : MediaEncodingSubtypes.Nv12)
                .AsTask().ConfigureAwait(false);
            reader.AcquisitionMode = MediaFrameReaderAcquisitionMode.Realtime;
            reader.FrameArrived += FrameArrived;
            MediaFrameReaderStartStatus status = await reader.StartAsync().AsTask().ConfigureAwait(false);
            if (status != MediaFrameReaderStartStatus.Success) throw new CameraMissingException($"The USB camera did not start ({status}). Close other programs that use it.");
            // Only now: some cameras say what they can do, and keep their settings, only while the video runs.
            VideoDeviceController controls = capture.VideoDeviceController;
            return new VideoCameraInfo(device.Name, (int)format.VideoFormat.Width, ManualExposure(controls), GainRange(controls));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            await CloseAsync().ConfigureAwait(false);
            throw e switch
            {
                CameraMissingException or VideoException => e,
                UnauthorizedAccessException => new CameraMissingException(Refused),
                _ => new CameraMissingException($"The USB camera cannot be used now. Close other programs that use it, or plug it in again (0x{e.HResult:X8})."),
            };
        }
    }

    /// <inheritdoc/>
    public bool SetExposure(int step) => Try(() => capture?.VideoDeviceController.Exposure.TrySetValue(step) == true);

    /// <inheritdoc/>
    public bool SetGain(int gain) => Try(() => capture is { } c && SendGain(c.VideoDeviceController, gain));

    /// <inheritdoc/>
    public async Task CloseAsync()
    {
        (MediaCapture? oldCapture, MediaFrameReader? oldReader) = (capture, reader);
        (capture, reader) = (null, null);
        if (oldReader is not null)
        {
            oldReader.FrameArrived -= FrameArrived;
            try { await oldReader.StopAsync().AsTask().ConfigureAwait(false); }
            catch (Exception e) when (e is not OutOfMemoryException) { } // it was unplugged; there is nothing left to stop
            Try(() => { oldReader.Dispose(); return true; });
        }
        if (oldCapture is not null)
        {
            oldCapture.Failed -= CaptureFailed;
            Try(() => oldCapture.VideoDeviceController.Exposure.TrySetAuto(true)); // or it stays dark in the next program
            Try(() => { oldCapture.Dispose(); return true; });
        }
    }

    /// <summary>The first camera plugged in by USB.</summary>
    /// <returns>The camera, or null.</returns>
    internal static async Task<DeviceInformation?> FindAsync()
    {
        // The property that names the physical device a camera belongs to.
        const string container = "System.Devices.ContainerId";
        DeviceInformationCollection all = await DeviceInformation.FindAllAsync(MediaDevice.GetVideoCaptureSelector(), new[] { container })
            .AsTask().ConfigureAwait(false);
        // The rest of the location is no help: for a plugged-in camera it is the place of the USB port.
        return all.FirstOrDefault(d => d.IsEnabled && UvcConversions.IsExternalUsb(d.Id,
            d.Properties.TryGetValue(container, out object? value) ? value as Guid? : null, d.EnclosureLocation is { InLid: true }));
    }

    /// <summary>Hands a bitmap's brightness over.</summary>
    /// <param name="bitmap">An Nv12 or Gray8 bitmap.</param>
    /// <param name="isVideoRange">Whether black is 16.</param>
    /// <param name="time">When it was taken, in seconds.</param>
    /// <param name="handler">Gets it.</param>
    internal static unsafe void Hand(SoftwareBitmap bitmap, bool isVideoRange, double time, VideoFrameHandler handler)
    {
        using BitmapBuffer buffer = bitmap.LockBuffer(BitmapBufferAccessMode.Read);
        using Windows.Foundation.IMemoryBufferReference reference = buffer.CreateReference();
        reference.As<IMemoryBufferByteAccess>().GetBuffer(out byte* bytes, out uint size);
        BitmapPlaneDescription plane = buffer.GetPlaneDescription(0); // brightness; the colors follow in plane 1
        handler(new VideoFrame(new ReadOnlySpan<byte>(bytes, checked((int)size))[plane.StartIndex..],
            plane.Width, plane.Height, plane.Stride, isVideoRange, time));
    }

    /// <summary>The camera's color or gray video.</summary>
    /// <param name="capture">The camera.</param>
    /// <returns>The video, or null.</returns>
    private static MediaFrameSource? SourceOf(MediaCapture capture) => capture.FrameSources.Values
        .Where(s => s.Info.SourceKind == MediaFrameSourceKind.Color
            && s.Info.MediaStreamType is MediaStreamType.VideoRecord or MediaStreamType.VideoPreview)
        .OrderBy(s => s.Info.MediaStreamType == MediaStreamType.VideoRecord ? 0 : 1).FirstOrDefault();

    /// <summary>The format with the most pixels, and among those the fastest.</summary>
    /// <param name="source">The video.</param>
    /// <returns>The format, or null when there is none.</returns>
    private static MediaFrameFormat? LargestOf(MediaFrameSource source) => source.SupportedFormats
        .Where(f => f.VideoFormat is { Width: > 0, Height: > 0 })
        .OrderByDescending(f => (long)f.VideoFormat.Width * f.VideoFormat.Height)
        .ThenByDescending(f => f.FrameRate.Denominator == 0 ? 0 : (double)f.FrameRate.Numerator / f.FrameRate.Denominator).FirstOrDefault();

    /// <summary>Switches the camera to manual exposure.</summary>
    /// <param name="controls">The camera's controls.</param>
    /// <returns>Its steps, or null when it cannot be done.</returns>
    private static (int Shortest, int Longest)? ManualExposure(VideoDeviceController controls)
    {
        (int, int)? steps = null;
        Try(() =>
        {
            MediaDeviceControl exposure = controls.Exposure;
            MediaDeviceControlCapabilities can = exposure.Capabilities;
            if (!can.Supported || !(can.Max >= can.Min)) return false;
            exposure.TrySetAuto(false); // false when the camera has no automatic exposure to turn off
            if (!exposure.TryGetValue(out double now) || !exposure.TrySetValue(Math.Clamp(now, can.Min, can.Max))) return false;
            steps = ((int)Math.Ceiling(can.Min), (int)Math.Floor(can.Max));
            return true;
        });
        return steps;
    }

    /// <summary>Asks for the camera's gains, and tries the lowest.</summary>
    /// <param name="controls">The camera's controls.</param>
    /// <returns>The range, or null when gain cannot be set.</returns>
    private static (int Lowest, int Highest)? GainRange(VideoDeviceController controls)
    {
        (int Lowest, int Highest)? range = null;
        Try(() =>
        {
            VideoDeviceControllerGetDevicePropertyResult got =
                controls.GetDevicePropertyByExtendedId(UvcGainProperty.Request(UvcGainProperty.Kind.Range), UvcGainProperty.RangeSize);
            if (got.Status != VideoDeviceControllerGetDevicePropertyStatus.Success) return false;
            range = UvcGainProperty.ParseRange(got.Value as byte[]);
            if (range is { } r && !SendGain(controls, r.Lowest)) range = null;
            return true;
        });
        return range;
    }

    /// <summary>Sends a gain.</summary>
    /// <param name="controls">The camera's controls.</param>
    /// <param name="gain">The gain.</param>
    /// <returns>Whether the camera took it.</returns>
    private static bool SendGain(VideoDeviceController controls, int gain)
    {
        byte[] request = UvcGainProperty.Request(UvcGainProperty.Kind.Set, gain);
        return controls.SetDevicePropertyByExtendedId(request, request) == VideoDeviceControllerSetDevicePropertyStatus.Success;
    }

    /// <summary>Tries something the camera may refuse, or that fails because it was just unplugged.</summary>
    /// <param name="action">The attempt.</param>
    /// <returns>Whether it worked.</returns>
    private static bool Try(Func<bool> action)
    {
        try { return action(); }
        catch (Exception e) when (e is not OutOfMemoryException) { return false; } // the camera keeps what it had
    }

    /// <summary>The camera failed, was unplugged, or was taken by another program.</summary>
    /// <param name="sender">The camera.</param>
    /// <param name="args">The reason; its text is Windows' own and not helpful.</param>
    private void CaptureFailed(MediaCapture sender, MediaCaptureFailedEventArgs args) => onFailure?.Invoke(new CameraMissingException(Gone));

    /// <summary>Hands a new picture over. Windows calls this on a thread of its own, so nothing may escape.</summary>
    /// <param name="sender">The reader.</param>
    /// <param name="args">Not used.</param>
    private void FrameArrived(MediaFrameReader sender, MediaFrameArrivedEventArgs args)
    {
        try
        {
            using MediaFrameReference? frame = sender.TryAcquireLatestFrame();
            using SoftwareBitmap? bitmap = frame?.VideoMediaFrame?.SoftwareBitmap;
            if (bitmap is null || onFrame is not { } handler) return;
            isVideoRange ??= bitmap.BitmapPixelFormat != BitmapPixelFormat.Gray8
                && !(frame!.Format.Properties.TryGetValue(NominalRange, out object? range) && range is FullRange);
            double time = frame!.SystemRelativeTime?.TotalSeconds ?? Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
            Hand(bitmap, isVideoRange.Value, time, handler);
        }
        catch (ObjectDisposedException) { } // closed meanwhile
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (ReferenceEquals(sender, reader)) onFailure?.Invoke(new CameraMissingException(Gone));
        }
    }

    /// <summary>Gives the address of a bitmap's memory (windows.foundation's memorybuffer.h).</summary>
    [ComImport, Guid("5B0D3235-4DBA-4D44-865E-8F1D0E4FD04D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private unsafe interface IMemoryBufferByteAccess
    {
        /// <summary>Gets the memory.</summary>
        /// <param name="buffer">Its address.</param>
        /// <param name="capacity">Its size in bytes.</param>
        void GetBuffer(out byte* buffer, out uint capacity);
    }
}
