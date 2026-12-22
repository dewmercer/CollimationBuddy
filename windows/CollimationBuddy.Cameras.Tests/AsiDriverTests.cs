// windows/CollimationBuddy.Cameras.Tests/AsiDriverTests.cs
// Purpose:
//   The bindings to ZWO's SDK: memory layout, loading, and error texts.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Runtime.InteropServices;
using CollimationBuddy.Core;

namespace CollimationBuddy.Cameras.Tests;

/// <summary>The bindings to ZWO's SDK. Works with and without a camera plugged in.</summary>
public class AsiDriverTests
{
    /// <summary>The structs have the layout of ASICamera2.h, where a C long has 32 bits on Windows.</summary>
    [Fact]
    public void Layout()
    {
        Assert.Equal(240, Marshal.SizeOf<AsiNative.CameraInfo>());
        Assert.Equal(64, (int)Marshal.OffsetOf<AsiNative.CameraInfo>(nameof(AsiNative.CameraInfo.CameraId)));
        Assert.Equal(184, (int)Marshal.OffsetOf<AsiNative.CameraInfo>(nameof(AsiNative.CameraInfo.PixelSize)));
        Assert.Equal(248, Marshal.SizeOf<AsiNative.ControlCaps>());
        Assert.Equal(192, (int)Marshal.OffsetOf<AsiNative.ControlCaps>(nameof(AsiNative.ControlCaps.MaxValue)));
        Assert.Equal(212, (int)Marshal.OffsetOf<AsiNative.ControlCaps>(nameof(AsiNative.ControlCaps.ControlType)));
    }

    /// <summary>ZWO's library is next to the program and answers.</summary>
    [Fact]
    public void TheLibraryLoads() => Assert.InRange(AsiNative.ASIGetNumOfConnectedCameras(), 0, 16);

    /// <summary>A driver that is not open says so instead of calling the SDK, and can be closed.</summary>
    [Fact]
    public void ClosedDriver()
    {
        var driver = new AsiDriver();
        Assert.Throws<ZwoException>(driver.StartVideo);
        Assert.Throws<ZwoException>(() => driver.SetExposure(0.1, 0));
        Assert.Throws<ZwoException>(() => driver.SetRegion(ZwoRegion.Centered(640, 480, 1)));
        Assert.Throws<ZwoException>(() => driver.ReadFrame(new ushort[1], 0.1, CancellationToken.None));
        driver.Close();
    }

    /// <summary>A missing camera is worth looking for again; other errors keep the SDK's number.</summary>
    [Fact]
    public void Errors()
    {
        Exception gone = Assert.IsType<CameraMissingException>(AsiDriver.ErrorFor(5));
        Assert.Contains("another program", gone.Message); // Windows gives the camera to the last program that opens it
        Assert.Contains("17", Assert.IsType<ZwoException>(AsiDriver.ErrorFor(17)).Message);
    }

    /// <summary>A library that is missing or broken gives a message.</summary>
    [Fact]
    public void ABrokenLibraryGivesAMessage()
    {
        foreach (Exception e in new Exception[] { new DllNotFoundException(), new BadImageFormatException(), new EntryPointNotFoundException() })
            Assert.Contains("ASICamera2.dll", Assert.Throws<ZwoException>(() => AsiDriver.Guarded<int>(() => throw e)).Message);
    }
}
