// windows/CollimationBuddy.Core.Tests/CameraModelsTests.cs
// Purpose:
//   Tests for the camera types, ZWO gain conversion and the Swift-compatible JSON helpers.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text.Json;
using CollimationBuddy.Core;
using Xunit;

namespace CollimationBuddy.Core.Tests;

/// <summary>Stand-in for the Swift ScrewID enum (raw values "a", "b", "c"), used to test flat-array dictionaries.</summary>
public enum TestScrew
{
    /// <summary>Screw A.</summary>
    A,

    /// <summary>Screw B.</summary>
    B,

    /// <summary>Screw C.</summary>
    C,
}

/// <summary>Tests for <see cref="CameraSettings"/>, <see cref="CameraCapabilities"/>, <see cref="ZWOGain"/> and <see cref="SwiftJson"/>.</summary>
public class CameraModelsTests
{
    /// <summary>Capabilities used by several tests.</summary>
    /// <param name="s">The sensitivity kind.</param>
    /// <returns>Capabilities with the given sensitivity.</returns>
    private static CameraCapabilities Caps(Sensitivity s) =>
        new(new[] { CameraLens.Wide }, new ClosedRange(0.001, 1), new ClosedRange(100, 1000), new ClosedRange(1, 1), false, s);

    /// <summary>Defaults match the Swift defaults.</summary>
    [Fact]
    public void CameraSettings_DefaultsMatchSwift()
    {
        var d = CameraSettings.Default;
        Assert.Equal(CameraLens.Wide, d.Lens);
        Assert.Equal(1.0 / 30, d.ExposureDuration);
        Assert.Equal(400, d.Iso);
        Assert.Equal(1, d.Zoom);
        Assert.Equal(1, d.LensPosition);
    }

    /// <summary>Gain 0 is ISO 100 and gain 200 is ISO 1000.</summary>
    [Fact]
    public void ZWOGain_IsoEquivalentValues()
    {
        Assert.Equal(100, ZWOGain.IsoEquivalent(0));
        Assert.True(Math.Abs(ZWOGain.IsoEquivalent(200) - 1000) < 1e-9);
    }

    /// <summary>Non-positive and non-finite ISO give gain 0.</summary>
    [Fact]
    public void ZWOGain_GainIsSafeForNonPositiveIso()
    {
        Assert.Equal(0, ZWOGain.Gain(0));
        Assert.Equal(0, ZWOGain.Gain(-50));
        Assert.Equal(0, ZWOGain.Gain(double.NaN));
        Assert.Equal(0, ZWOGain.Gain(double.PositiveInfinity));
    }

    /// <summary>Gain survives a round trip through ISO.</summary>
    [Fact]
    public void ZWOGain_GainRoundTrips()
    {
        foreach (int g in new[] { 0, 60, 255, 600 }) Assert.Equal(g, ZWOGain.Gain(ZWOGain.IsoEquivalent(g)));
    }

    /// <summary>Capabilities written without sensitivity or manualExposure decode to the defaults.</summary>
    [Fact]
    public void Capabilities_DecodeWithoutSensitivity()
    {
        string json = JsonSerializer.Serialize(Caps(Sensitivity.Gain), SwiftJson.Options);
        Assert.Contains("\"sensitivity\":\"gain\"", json);
        var obj = System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
        obj.Remove("sensitivity");
        obj.Remove("manualExposure");
        var decoded = JsonSerializer.Deserialize<CameraCapabilities>(obj.ToJsonString(), SwiftJson.Options)!;
        Assert.Equal(Sensitivity.Iso, decoded.Sensitivity);
        Assert.True(decoded.ManualExposure);
    }

    /// <summary>Capabilities round-trip and compare by value.</summary>
    [Fact]
    public void Capabilities_SensitivityRoundTrips()
    {
        var back = JsonSerializer.Deserialize<CameraCapabilities>(JsonSerializer.Serialize(Caps(Sensitivity.Gain), SwiftJson.Options), SwiftJson.Options)!;
        Assert.Equal(Sensitivity.Gain, back.Sensitivity);
        Assert.Equal(Caps(Sensitivity.Gain), back);
        Assert.NotEqual(Caps(Sensitivity.Iso), back);
    }

    /// <summary>Clamped pulls every field into range and replaces an unsupported lens.</summary>
    [Fact]
    public void Capabilities_ClampedForcesRanges()
    {
        var caps = new CameraCapabilities(new[] { CameraLens.Telephoto }, new ClosedRange(0.001, 1), new ClosedRange(50, 3200), new ClosedRange(1, 5), true);
        var c = caps.Clamped(new CameraSettings { Lens = CameraLens.Wide, ExposureDuration = 9, Iso = 1, Zoom = 10, LensPosition = -3 });
        Assert.Equal(CameraLens.Telephoto, c.Lens);
        Assert.Equal(1, c.ExposureDuration);
        Assert.Equal(50, c.Iso);
        Assert.Equal(5, c.Zoom);
        Assert.Equal(0, c.LensPosition);
    }

    /// <summary>Literal captured from real Swift JSONEncoder output.</summary>
    [Fact]
    public void SwiftJson_ReadsSwiftEncodedCameraSettings()
    {
        // Camera settings as Swift writes them.
        const string json = "{\"iso\":800,\"lensPosition\":0.5,\"exposureDuration\":0.25,\"lens\":\"telephoto\",\"zoom\":2.5}";
        var s = JsonSerializer.Deserialize<CameraSettings>(json, SwiftJson.Options)!;
        Assert.Equal(new CameraSettings { Lens = CameraLens.Telephoto, ExposureDuration = 0.25, Iso = 800, Zoom = 2.5, LensPosition = 0.5 }, s);
        Assert.Equal(1.0 / 30, JsonSerializer.Deserialize<CameraSettings>(
            "{\"iso\":400,\"lensPosition\":1,\"exposureDuration\":0.03333333333333333,\"lens\":\"wide\",\"zoom\":1}", SwiftJson.Options)!.ExposureDuration);
    }

    /// <summary>Settings written by C# use the Swift key names and raw values.</summary>
    [Fact]
    public void SwiftJson_WritesCameraSettingsLikeSwift()
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(CameraSettings.Default, SwiftJson.Options))!.AsObject();
        Assert.Equal(new[] { "exposureDuration", "iso", "lens", "lensPosition", "zoom" }, node.Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal("wide", (string)node["lens"]!);
    }

    /// <summary>Literal captured from real Swift output, ranges as two-element arrays.</summary>
    [Fact]
    public void SwiftJson_ReadsSwiftEncodedCapabilities()
    {
        // Camera capabilities as Swift writes them.
        const string json = "{\"zoomRange\":[1,5],\"isoRange\":[50,3200],\"lenses\":[\"wide\",\"telephoto\"],\"exposureRange\":[0.001,1],\"supportsFocusLock\":true,\"manualExposure\":false,\"sensitivity\":\"gain\"}";
        var c = JsonSerializer.Deserialize<CameraCapabilities>(json, SwiftJson.Options)!;
        var expected = new CameraCapabilities(new[] { CameraLens.Wide, CameraLens.Telephoto }, new ClosedRange(0.001, 1),
            new ClosedRange(50, 3200), new ClosedRange(1, 5), true, Sensitivity.Gain, false);
        Assert.Equal(expected, c);
    }

    /// <summary>Ranges write and read as [lower, upper].</summary>
    [Fact]
    public void ClosedRange_RoundTripsAsTwoElementArray()
    {
        string json = JsonSerializer.Serialize(new ClosedRange(0.5, 2), SwiftJson.Options);
        Assert.Equal("[0.5,2]", json);
        Assert.Equal(new ClosedRange(0.5, 2), JsonSerializer.Deserialize<ClosedRange>(json, SwiftJson.Options));
        Assert.Equal(new ClosedRange(1, 2), JsonSerializer.Deserialize<ClosedRange>("[1,2,3]", SwiftJson.Options));
    }

    /// <summary>Swift rejects reversed or short ranges; so do we.</summary>
    /// <param name="json">The range as JSON.</param>
    [Theory]
    [InlineData("[5,1]")]
    [InlineData("[1]")]
    [InlineData("{}")]
    public void ClosedRange_RejectsBadInput(string json) =>
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ClosedRange>(json, SwiftJson.Options));

    /// <summary>Contains is inclusive at both ends.</summary>
    [Fact]
    public void ClosedRange_ContainsIsInclusive()
    {
        var r = new ClosedRange(1, 2);
        Assert.True(r.Contains(1));
        Assert.True(r.Contains(2));
        Assert.False(r.Contains(2.01));
        Assert.False(r.Contains(double.NaN));
    }

    /// <summary>A dictionary with a non-string key is a flat array; literal from real Swift output.</summary>
    [Fact]
    public void Dictionary_FlatArray_RoundTrips()
    {
        // A dictionary as Swift writes it: keys and values in turn.
        const string swift = "[\"a\",{\"x\":1,\"y\":2},\"c\",{\"x\":3,\"y\":4}]";
        var d = JsonSerializer.Deserialize<Dictionary<TestScrew, Point2>>(swift, SwiftJson.Options)!;
        Assert.Equal(2, d.Count);
        Assert.Equal(new Point2(1, 2), d[TestScrew.A]);
        Assert.Equal(new Point2(3, 4), d[TestScrew.C]);
        var back = JsonSerializer.Deserialize<Dictionary<TestScrew, Point2>>(JsonSerializer.Serialize(d, SwiftJson.Options), SwiftJson.Options)!;
        Assert.Equal(d.OrderBy(p => p.Key), back.OrderBy(p => p.Key));
    }

    /// <summary>The empty dictionary is the empty array, as in Swift.</summary>
    [Fact]
    public void Dictionary_Empty_IsEmptyArray()
    {
        Assert.Equal("[]", JsonSerializer.Serialize(new Dictionary<TestScrew, Point2>(), SwiftJson.Options));
        Assert.Empty(JsonSerializer.Deserialize<Dictionary<TestScrew, Point2>>("[]", SwiftJson.Options)!);
    }

    /// <summary>An odd-length array is corrupt and must throw JsonException.</summary>
    [Fact]
    public void Dictionary_OddLengthArray_ThrowsJsonException() =>
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Dictionary<TestScrew, Point2>>("[\"a\",{\"x\":1,\"y\":2},\"b\"]", SwiftJson.Options));

    /// <summary>A non-array token is rejected.</summary>
    [Fact]
    public void Dictionary_NotAnArray_ThrowsJsonException() =>
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Dictionary<TestScrew, Point2>>("{\"a\":1}", SwiftJson.Options));

    /// <summary>A repeated key keeps the last value, as Swift does.</summary>
    [Fact]
    public void Dictionary_DuplicateKey_LastWins()
    {
        var d = JsonSerializer.Deserialize<Dictionary<TestScrew, Point2>>("[\"a\",{\"x\":1,\"y\":2},\"a\",{\"x\":3,\"y\":4}]", SwiftJson.Options)!;
        Assert.Equal(new Point2(3, 4), d[TestScrew.A]);
    }

    /// <summary>Dates are seconds since 2001-01-01 UTC; UUIDs are uppercase. Literal from real Swift output.</summary>
    [Fact]
    public void SwiftJson_DateAndGuidMatchSwift()
    {
        // A date and a UUID as Swift writes them.
        const string swift = "{\"d\":12345.5,\"u\":\"0A1B2C3D-0000-4000-8000-0123456789AB\"}";
        var w = JsonSerializer.Deserialize<DateAndId>(swift, SwiftJson.Options)!;
        Assert.Equal(new DateTimeOffset(2001, 1, 1, 0, 0, 0, TimeSpan.Zero).AddSeconds(12345.5), w.D);
        Assert.Equal(Guid.Parse("0a1b2c3d-0000-4000-8000-0123456789ab"), w.U);
        Assert.Equal(swift, JsonSerializer.Serialize(w, SwiftJson.Options));
    }

    /// <summary>A record with a date and an id.</summary>
    /// <param name="D">The date.</param>
    /// <param name="U">The id.</param>
    private sealed record DateAndId(DateTimeOffset D, Guid U);

    /// <summary>Observing modes use Swift raw values and texts.</summary>
    [Fact]
    public void ObservingMode_RawValuesAndTexts()
    {
        Assert.Equal("\"night\"", JsonSerializer.Serialize(ObservingMode.Night, SwiftJson.Options));
        Assert.Equal(ObservingMode.Day, JsonSerializer.Deserialize<ObservingMode>("\"day\"", SwiftJson.Options));
        Assert.Equal("Night", ObservingMode.Night.Title());
        Assert.Equal("moon.stars", ObservingMode.Night.SystemImage());
        Assert.Equal("day", ObservingMode.Day.Id());
        Assert.StartsWith("Artificial star", ObservingMode.Day.Summary());
        Assert.Equal(ObservingMode.Day, ObservingMode.Night.Other());
        Assert.Equal(ObservingMode.Night, ObservingMode.Day.Other());
        Assert.Equal("Switch to Day", ObservingMode.Night.SwitchTitle());
        Assert.Equal("Switch to Night", ObservingMode.Day.SwitchTitle());
        Assert.Equal("Wide (1\u00D7)", CameraLens.Wide.Title());
        Assert.Equal("Telephoto", CameraLens.Telephoto.Title());
    }
}
