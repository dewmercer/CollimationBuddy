// windows/CollimationBuddy.Cameras/AsiNative.cs
// Purpose:
//   The functions of ZWO's ASI Camera SDK 1.42 (Vendor/ZWO/include/ASICamera2.h) that the app uses.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Runtime.InteropServices;

// ZWO's library is loaded only from the app's own folder, not from wherever Windows would look next.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]

namespace CollimationBuddy.Cameras;

/// <summary>ZWO's ASI Camera SDK. A C <c>long</c> has 32 bits on Windows, so it is an <c>int</c> here. Functions return an error code; 0 is success.</summary>
internal static class AsiNative
{
    /// <summary>The library's name, without ".dll".</summary>
    private const string Library = "ASICamera2";

    /// <summary>ASI_ERROR_CAMERA_REMOVED.</summary>
    public const int CameraRemoved = 5;

    /// <summary>ASI_ERROR_TIMEOUT.</summary>
    public const int Timeout = 11;

    /// <summary>ASI_IMG_RAW16.</summary>
    public const int Raw16 = 2;

    /// <summary>ASI_GAIN, in 0.1 dB.</summary>
    public const int Gain = 0;

    /// <summary>ASI_EXPOSURE, in microseconds.</summary>
    public const int Exposure = 1;

    /// <summary>ASI_BANDWIDTHOVERLOAD: the share of the USB bandwidth, percent.</summary>
    public const int Bandwidth = 6;

    /// <summary>ASI_HIGH_SPEED_MODE: faster with fewer bits.</summary>
    public const int HighSpeed = 14;

    /// <summary>The number of ZWO cameras plugged in.</summary>
    /// <returns>The number.</returns>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int ASIGetNumOfConnectedCameras();

    /// <summary>Describes a camera; it need not be open.</summary>
    /// <param name="info">Receives the description.</param>
    /// <param name="index">Which camera, from 0.</param>
    /// <returns>An error code.</returns>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int ASIGetCameraProperty(out CameraInfo info, int index);

    /// <summary>Opens a camera.</summary>
    /// <param name="id">The camera.</param>
    /// <returns>An error code.</returns>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int ASIOpenCamera(int id);

    /// <summary>Prepares an open camera.</summary>
    /// <param name="id">The camera.</param>
    /// <returns>An error code.</returns>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int ASIInitCamera(int id);

    /// <summary>Closes a camera.</summary>
    /// <param name="id">The camera.</param>
    /// <returns>An error code.</returns>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int ASICloseCamera(int id);

    /// <summary>The number of controls a camera has.</summary>
    /// <param name="id">The camera.</param>
    /// <param name="count">Receives the number.</param>
    /// <returns>An error code.</returns>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int ASIGetNumOfControls(int id, out int count);

    /// <summary>Describes a control.</summary>
    /// <param name="id">The camera.</param>
    /// <param name="index">Which control, from 0.</param>
    /// <param name="caps">Receives the description.</param>
    /// <returns>An error code.</returns>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int ASIGetControlCaps(int id, int index, out ControlCaps caps);

    /// <summary>Changes a control.</summary>
    /// <param name="id">The camera.</param>
    /// <param name="control">The control.</param>
    /// <param name="value">The value.</param>
    /// <param name="auto">1 lets the camera choose, 0 does not.</param>
    /// <returns>An error code.</returns>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int ASISetControlValue(int id, int control, int value, int auto);

    /// <summary>Sets the size and format of the frames; the video must be stopped.</summary>
    /// <param name="id">The camera.</param>
    /// <param name="width">The width, a multiple of 8.</param>
    /// <param name="height">The height, a multiple of 2.</param>
    /// <param name="bin">The binning, 1 for none.</param>
    /// <param name="format">The pixel format.</param>
    /// <returns>An error code.</returns>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int ASISetROIFormat(int id, int width, int height, int bin, int format);

    /// <summary>Sets the corner of the region.</summary>
    /// <param name="id">The camera.</param>
    /// <param name="x">The left edge.</param>
    /// <param name="y">The top edge.</param>
    /// <returns>An error code.</returns>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int ASISetStartPos(int id, int x, int y);

    /// <summary>Starts the video.</summary>
    /// <param name="id">The camera.</param>
    /// <returns>An error code.</returns>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int ASIStartVideoCapture(int id);

    /// <summary>Stops the video.</summary>
    /// <param name="id">The camera.</param>
    /// <returns>An error code.</returns>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int ASIStopVideoCapture(int id);

    /// <summary>Waits for a frame.</summary>
    /// <param name="id">The camera.</param>
    /// <param name="buffer">Receives the pixels.</param>
    /// <param name="bytes">The size of a frame in bytes.</param>
    /// <param name="wait">The longest wait in milliseconds.</param>
    /// <returns>An error code.</returns>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int ASIGetVideoData(int id, [Out] ushort[] buffer, int bytes, int wait);

    /// <summary>ASI_CAMERA_INFO.</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    public struct CameraInfo
    {
        /// <summary>The camera's name.</summary>
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string Name;

        /// <summary>What the other functions call it.</summary>
        public int CameraId;

        /// <summary>The sensor's height.</summary>
        public int MaxHeight;

        /// <summary>The sensor's width.</summary>
        public int MaxWidth;

        /// <summary>1 for a color camera.</summary>
        public int IsColor;

        /// <summary>The color pattern.</summary>
        public int BayerPattern;

        /// <summary>The binnings it has, ended by 0.</summary>
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public int[] Bins;

        /// <summary>The formats it has, ended by -1.</summary>
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
        public int[] Formats;

        /// <summary>The size of a pixel in micrometers.</summary>
        public double PixelSize;

        /// <summary>1 with a mechanical shutter.</summary>
        public int MechanicalShutter;

        /// <summary>1 with a guide port.</summary>
        public int St4Port;

        /// <summary>1 with a cooler.</summary>
        public int IsCooled;

        /// <summary>1 on a USB 3 port.</summary>
        public int IsUsb3Host;

        /// <summary>1 for a USB 3 camera.</summary>
        public int IsUsb3Camera;

        /// <summary>Electrons for each step.</summary>
        public float ElectronsPerStep;

        /// <summary>Bits of the converter.</summary>
        public int BitDepth;

        /// <summary>1 with a trigger.</summary>
        public int IsTriggered;

        /// <summary>Reserved.</summary>
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] Unused;
    }

    /// <summary>ASI_CONTROL_CAPS.</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    public struct ControlCaps
    {
        /// <summary>The control's name.</summary>
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string Name;

        /// <summary>What it does.</summary>
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Description;

        /// <summary>The highest value.</summary>
        public int MaxValue;

        /// <summary>The lowest value.</summary>
        public int MinValue;

        /// <summary>The value it starts with.</summary>
        public int DefaultValue;

        /// <summary>1 if the camera can choose it.</summary>
        public int IsAutoSupported;

        /// <summary>1 if it can be changed.</summary>
        public int IsWritable;

        /// <summary>Which control it is.</summary>
        public int ControlType;

        /// <summary>Reserved.</summary>
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] Unused;
    }
}
