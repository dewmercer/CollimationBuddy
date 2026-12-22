// windows/CollimationBuddy.Cameras.Tests/UvcConversionTests.cs
// Purpose:
//   Exposure steps, gain, cropping and brightness of USB cameras, as in UVCTests.swift where it has them.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;

namespace CollimationBuddy.Cameras.Tests;

/// <summary>The conversions for USB cameras.</summary>
public class UvcConversionTests
{
    /// <summary>The longest step that is not longer than the exposure, and what is missing as a factor.</summary>
    /// <param name="seconds">The exposure asked for.</param>
    /// <param name="step">The step expected.</param>
    /// <param name="brighten">The factor expected.</param>
    [Theory]
    [InlineData(1.0 / 64, -6, 1)]
    [InlineData(1.5 / 64, -6, 1.5)]
    [InlineData(1.0 / 32, -5, 1)]
    [InlineData(1.0, 0, 1)]
    [InlineData(10, 2, 2)]
    [InlineData(0.00001, -11, 1)]
    [InlineData(0, -11, 1)]
    [InlineData(-1, -11, 1)]
    [InlineData(double.NaN, -11, 1)]
    [InlineData(double.PositiveInfinity, 2, 1)]
    public void ExposureSteps(double seconds, int step, double brighten)
    {
        (int Step, double Brighten) got = UvcConversions.ExposureStep(seconds, -11, 2);
        Assert.Equal(step, got.Step);
        Assert.Equal(brighten, got.Brighten, 9);
    }

    /// <summary>Every step gives itself back.</summary>
    [Fact]
    public void StepsRoundTrip()
    {
        Assert.Equal(1.0 / 128, UvcConversions.Seconds(-7));
        for (int step = -13; step <= 2; step++) Assert.Equal((step, 1.0), UvcConversions.ExposureStep(UvcConversions.Seconds(step), -13, 2));
    }

    /// <summary>The lowest gain is ISO 100, whatever its number is.</summary>
    [Fact]
    public void GainCountsFromTheCameraMinimum()
    {
        Assert.Equal(100, UvcConversions.IsoEquivalent(16, 16, 255));
        foreach (int gain in new[] { 16, 40, 128, 255 })
            Assert.Equal(gain, UvcConversions.Gain(UvcConversions.IsoEquivalent(gain, 16, 255), 16, 255));
    }

    /// <summary>Some cameras report a gain of up to 65535; the ISO equivalent must stay a number that can be saved.</summary>
    /// <param name="gain">The camera's highest gain.</param>
    [Theory]
    [InlineData(61_000)]
    [InlineData(65_535)]
    [InlineData(int.MaxValue)]
    public void VeryHighGainsStayFinite(int gain) => Assert.True(double.IsFinite(UvcConversions.IsoEquivalent(gain, 0, gain)));

    /// <summary>Gain stays within the camera's range.</summary>
    [Fact]
    public void GainIsClampedToTheRange()
    {
        Assert.Equal(100, UvcConversions.Gain(1e12, 0, 100));
        Assert.Equal(0, UvcConversions.Gain(0, 0, 100));
        Assert.Equal(UvcConversions.IsoEquivalent(100, 0, 100), UvcConversions.IsoEquivalent(500, 0, 100));
    }

    /// <summary>A full HD picture becomes 960 pixels wide at both zooms.</summary>
    [Fact]
    public void FullHDCropsToAbout960Wide()
    {
        Assert.Equal(new ZwoRegion(0, 0, 1920, 1080, 2), UvcConversions.Crop(1920, 1080, 1));
        Assert.Equal(new ZwoRegion(480, 270, 960, 540, 1), UvcConversions.Crop(1920, 1080, 2));
        Assert.Equal(new ClosedRange(1, 2), UvcConversions.ZoomRange(1920));
    }

    /// <summary>Zoom 2 doubles the star exactly.</summary>
    /// <param name="width">The picture's width.</param>
    /// <param name="height">The picture's height.</param>
    [Theory]
    [InlineData(1920, 1080)]
    [InlineData(3840, 2160)]
    [InlineData(2592, 1944)]
    [InlineData(1600, 1200)]
    public void ZoomDoublesTheStarScaleExactly(int width, int height) =>
        Assert.Equal(UvcConversions.Crop(width, height, 1).Downscale, 2 * UvcConversions.Crop(width, height, 2).Downscale);

    /// <summary>A narrow picture has no zoom.</summary>
    [Fact]
    public void NarrowCamerasOnlyOfferOneTimes()
    {
        Assert.Equal(new ClosedRange(1, 1), UvcConversions.ZoomRange(1280));
        Assert.Equal(new ClosedRange(1, 1), UvcConversions.ZoomRange(640));
        Assert.Equal(new ZwoRegion(0, 0, 640, 480, 1), UvcConversions.Crop(640, 480, 2));
    }

    /// <summary>Padding at the end of the rows is skipped, and the crop is taken from the right place.</summary>
    [Fact]
    public void RowPadding()
    {
        // 6 x 4 pixels in rows of 9 bytes; a pixel is 10 * row + column, padding is 255.
        var plane = new byte[9 * 4];
        Array.Fill(plane, (byte)255);
        for (int y = 0; y < 4; y++) for (int x = 0; x < 6; x++) plane[y * 9 + x] = (byte)(10 * y + x);
        LumaImage part = UvcConversions.Luma(plane, 9, new ZwoRegion(2, 2, 3, 2, 1), isVideoRange: false, brighten: 1);
        Assert.Equal((3, 2), (part.Width, part.Height));
        Assert.Equal(new byte[] { 22, 23, 24, 32, 33, 34 }, part.Pixels);
        LumaImage half = UvcConversions.Luma(plane, 9, new ZwoRegion(0, 0, 5, 3, 2), isVideoRange: false, brighten: 1);
        Assert.Equal((2, 1), (half.Width, half.Height)); // an odd row and column are left out
        Assert.Equal(new byte[] { 5, 7 }, half.Pixels); // 5.5 and 7.5
        Assert.Throws<ArgumentException>(() => UvcConversions.Luma(plane.AsSpan(0, 32), 9, new ZwoRegion(0, 0, 6, 4, 1), false, 1));
    }

    /// <summary>Video range is stretched to 0 to 255, then brightened; nothing wraps around.</summary>
    /// <param name="value">The camera's pixel.</param>
    /// <param name="isVideoRange">Whether 16 to 235 is black to white.</param>
    /// <param name="brighten">The factor.</param>
    /// <param name="expected">The picture's pixel.</param>
    [Theory]
    [InlineData(16, true, 1, 0)]
    [InlineData(235, true, 1, 255)]
    [InlineData(255, true, 1, 255)]
    [InlineData(3, true, 2, 0)]
    [InlineData(89, true, 1, 85)]
    [InlineData(89, true, 1.5, 127)]
    [InlineData(200, false, 1, 200)]
    [InlineData(100, false, 1.5, 150)]
    [InlineData(200, false, 1.9, 255)]
    public void Brightness(byte value, bool isVideoRange, double brighten, byte expected) =>
        Assert.Equal(expected, UvcConversions.Luma(new[] { value }, 1, new ZwoRegion(0, 0, 1, 1, 1), isVideoRange, brighten).Pixels[0]);

    /// <summary>
    /// Only cameras plugged in by USB count. A built-in one belongs to the PC's own container; where it is says little,
    /// because Windows gives a plugged-in camera the place of its USB port.
    /// </summary>
    /// <param name="id">The device's id.</param>
    /// <param name="container">The container it belongs to, or null when Windows does not say.</param>
    /// <param name="isInLid">Whether it is in the lid.</param>
    /// <param name="expected">Whether it counts.</param>
    [Theory]
    [InlineData(@"\\?\USB#VID_046D&PID_0825&MI_00#6&1&0&0000#{e5323777-f976-4f5b-9b55-b94699c46e44}\GLOBAL", "5a0b4b1c-6f0e-5d4e-8b1a-0123456789ab", false, true)]
    [InlineData(@"\\?\usb#vid_046d&pid_0825#6&1#{e5323777-f976-4f5b-9b55-b94699c46e44}\global", null, false, true)]
    [InlineData(@"\\?\USB#VID_04F2&PID_B6D9&MI_00#6&1&0&0000#{e5323777-f976-4f5b-9b55-b94699c46e44}\GLOBAL", "00000000-0000-0000-ffff-ffffffffffff", false, false)]
    [InlineData(@"\\?\USB#VID_04F2&PID_B6D9&MI_00#6&1&0&0000#{e5323777-f976-4f5b-9b55-b94699c46e44}\GLOBAL", "5a0b4b1c-6f0e-5d4e-8b1a-0123456789ab", true, false)]
    [InlineData(@"\\?\SWD#VCAMDEVAPI#1#{e5323777-f976-4f5b-9b55-b94699c46e44}", null, false, false)]
    [InlineData(@"\\?\ROOT#CAMERA#0000#{e5323777-f976-4f5b-9b55-b94699c46e44}", "00000000-0000-0000-ffff-ffffffffffff", false, false)]
    [InlineData("", null, false, false)]
    public void ExternalCameras(string id, string? container, bool isInLid, bool expected) =>
        Assert.Equal(expected, UvcConversions.IsExternalUsb(id, container is null ? null : Guid.Parse(container), isInLid));

    /// <summary>The request for the gain has Windows' layout: property set, number, kind of request, then value and "manual".</summary>
    [Fact]
    public void GainRequest()
    {
        byte[] request = UvcGainProperty.Request(UvcGainProperty.Kind.Set, 300);
        Assert.Equal(36, request.Length);
        Assert.Equal(new Guid("C6E13360-30AC-11D0-A18C-00A0C9118956"), new Guid(request.AsSpan(0, 16)));
        Assert.Equal(new[] { 9, 2, 300, 2, 0 }, Enumerable.Range(0, 5).Select(i => BitConverter.ToInt32(request, 16 + 4 * i)));
        Assert.Equal(0x200, BitConverter.ToInt32(UvcGainProperty.Request(UvcGainProperty.Kind.Range), 20));
    }

    /// <summary>The range is read from the driver's answer, and a useless answer means there is no gain.</summary>
    [Fact]
    public void GainRange()
    {
        // A driver's answer with the given kind of range, number of ranges, lowest and highest value.
        byte[] Answer(int kind, int count, int min, int max)
        {
            var bytes = new byte[72];
            foreach ((int at, int value) in new[] { (4, 72), (32, 1), (40, kind), (44, 16), (48, count), (56, 1), (64, min), (68, max) })
                BitConverter.TryWriteBytes(bytes.AsSpan(at), value);
            return bytes;
        }

        Assert.Equal((-4, 255), UvcGainProperty.ParseRange(Answer(2, 1, -4, 255)));
        Assert.Null(UvcGainProperty.ParseRange(Answer(2, 1, 7, 7)));
        Assert.Null(UvcGainProperty.ParseRange(Answer(2, 0, 0, 255)));
        Assert.Null(UvcGainProperty.ParseRange(Answer(3, 1, 0, 255)));
        Assert.Null(UvcGainProperty.ParseRange(Answer(2, 1, 0, 255)[..71]));
        Assert.Null(UvcGainProperty.ParseRange(null));
    }
}
