// windows/CollimationBuddy.Core.Tests/MountTypesTests.cs
// Purpose:
//   Tests for the mount data types (RecenterPlanner, MountCalibration, SlewRate, JogDirection, MountState and
//   the enums with payloads), including JSON literals produced by the Swift encoder.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text.Json;
using CollimationBuddy.Core;

namespace CollimationBuddy.Core.Tests;

/// <summary>Tests for the types in Mount.cs.</summary>
public class MountTypesTests
{
    /// <summary>The responses used by the Swift MountMathTests.</summary>
    /// <returns>The responses in pixels per second, by axis.</returns>
    private static Dictionary<MountAxis, Point2> Responses() => new()
    {
        [MountAxis.Azimuth] = new Point2(-28, -10),
        [MountAxis.Altitude] = new Point2(-12, 27),
    };

    /// <summary>Serialises with the Swift-compatible options.</summary>
    /// <typeparam name="T">The value type.</typeparam>
    /// <param name="value">The value.</param>
    /// <returns>The JSON.</returns>
    private static string Json<T>(T value) => JsonSerializer.Serialize(value, SwiftJson.Options);

    /// <summary>Deserialises with the Swift-compatible options.</summary>
    /// <typeparam name="T">The value type.</typeparam>
    /// <param name="json">The JSON.</param>
    /// <returns>The value.</returns>
    private static T? Parse<T>(string json) => JsonSerializer.Deserialize<T>(json, SwiftJson.Options);

    /// <summary>The planned pulses move the star back by the offset.</summary>
    [Fact]
    public void PlannerCancelsOffset()
    {
        var offset = new Point2(120, -45);
        var responses = Responses();
        var pulses = RecenterPlanner.Plan(offset, responses, 3, maxRate: 3, minPulse: 0.3, maxPulse: 10);
        var moved = Point2.Zero;
        foreach (var p in pulses)
        {
            double speed = SlewRate.Speed(p.Rate) / SlewRate.Speed(3);
            moved += responses[p.Axis] * (speed * p.Duration * (int)p.Direction);
        }
        Assert.True((moved + offset).Length < 0.5);
    }

    /// <summary>Small moves use a slower rate.</summary>
    [Fact]
    public void PlannerUsesSlowerRateForSmallMoves()
    {
        var pulses = RecenterPlanner.Plan(new Point2(4, 0), Responses(), 3, maxRate: 3, minPulse: 0.3);
        Assert.NotEmpty(pulses);
        Assert.All(pulses, p => Assert.True(p.Rate < 3));
    }

    /// <summary>Missing or parallel responses and tiny offsets give no pulses, never an exception.</summary>
    [Fact]
    public void PlannerReturnsNothingWhenItCannotPlan()
    {
        Assert.Empty(RecenterPlanner.Plan(new Point2(5, 5), new Dictionary<MountAxis, Point2>(), 3));
        var parallel = new Dictionary<MountAxis, Point2> { [MountAxis.Azimuth] = new Point2(1, 1), [MountAxis.Altitude] = new Point2(2, 2) };
        Assert.Empty(RecenterPlanner.Plan(new Point2(5, 5), parallel, 3));
        Assert.Empty(RecenterPlanner.Plan(new Point2(0, 0), Responses(), 3));
        Assert.Empty(RecenterPlanner.Plan(new Point2(double.NaN, 0), Responses(), 3));
    }

    /// <summary>Long moves are capped at maxPulse.</summary>
    [Fact]
    public void PlannerCapsThePulse()
    {
        var pulses = RecenterPlanner.Plan(new Point2(5000, 0), Responses(), 3, maxRate: 3);
        Assert.NotEmpty(pulses);
        Assert.All(pulses, p => Assert.True(p.Duration <= 2.0));
    }

    /// <summary>Jogging picks the axis that moves the star that way.</summary>
    [Fact]
    public void JogPicksAxisThatMovesStarThatWay()
    {
        var cal = new MountCalibration(Responses(), 3, 1, CameraLens.Wide);
        Assert.True(cal.IsUsable);
        var right = cal.AxisMove(JogDirection.Right.Vector());
        Assert.Equal((MountAxis.Azimuth, MoveDirection.Negative), right); // azimuth+ moves the star left
        var down = cal.AxisMove(JogDirection.Down.Vector());
        Assert.Equal((MountAxis.Altitude, MoveDirection.Positive), down);
    }

    /// <summary>The scaled responses follow the zoom; a lens change gives null.</summary>
    [Fact]
    public void CalibrationScalesWithZoomAndRejectsLensChange()
    {
        var cal = new MountCalibration(Responses(), 3, 1, CameraLens.Wide);
        Assert.Equal(new Point2(-56, -20), cal.ScaledResponses(2, CameraLens.Wide)![MountAxis.Azimuth]);
        Assert.Null(cal.ScaledResponses(1, CameraLens.Telephoto));
        Assert.Null(new MountCalibration(Responses(), 3, 0, CameraLens.Wide).ScaledResponses(1, CameraLens.Wide));
    }

    /// <summary>Parallel, zero and missing responses are not usable.</summary>
    [Fact]
    public void CalibrationUsability()
    {
        Assert.False(new MountCalibration(new() { [MountAxis.Azimuth] = new Point2(1, 1), [MountAxis.Altitude] = new Point2(-2, -2) }, 3, 1, CameraLens.Wide).IsUsable);
        Assert.False(new MountCalibration(new() { [MountAxis.Azimuth] = new Point2(0, 0), [MountAxis.Altitude] = new Point2(0, 1) }, 3, 1, CameraLens.Wide).IsUsable);
        Assert.False(new MountCalibration(new() { [MountAxis.Azimuth] = new Point2(1, 0) }, 3, 1, CameraLens.Wide).IsUsable);
        Assert.False(new MountCalibration(new(), 3, 1, CameraLens.Wide).IsUsable);
        Assert.Equal((MountAxis.Azimuth, MoveDirection.Positive), new MountCalibration(new(), 3, 1, CameraLens.Wide).AxisMove(new Point2(1, 0)));
    }

    /// <summary>Equality compares the responses by content and ignores their order.</summary>
    [Fact]
    public void CalibrationEqualityIsByValue()
    {
        var date = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var a = new MountCalibration(Responses(), 3, 1, CameraLens.Wide, date);
        var reordered = new Dictionary<MountAxis, Point2>
        {
            [MountAxis.Altitude] = new Point2(-12, 27),
            [MountAxis.Azimuth] = new Point2(-28, -10),
        };
        var b = new MountCalibration(reordered, 3, 1, CameraLens.Wide, date);
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, a with { Rate = 4 });
    }

    /// <summary>Slew rates map to the Swift speeds and clamp.</summary>
    [Fact]
    public void SlewRateSpeeds()
    {
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 }, SlewRate.Range);
        Assert.Equal(0, SlewRate.Speed(0));
        Assert.Equal(120, SlewRate.Speed(3));
        Assert.Equal(14400, SlewRate.Speed(9));
        Assert.Equal(14400, SlewRate.Speed(50));
        Assert.Equal(0, SlewRate.Speed(-4));
    }

    /// <summary>Jog directions, axes and names match Swift.</summary>
    [Fact]
    public void SmallEnumsMatchSwift()
    {
        Assert.Equal(new Point2(0, -1), JogDirection.Up.Vector());
        Assert.Equal((MountAxis.Azimuth, MoveDirection.Negative), JogDirection.Left.RawAxisMove());
        Assert.Equal((MountAxis.Altitude, MoveDirection.Negative), JogDirection.Down.RawAxisMove());
        Assert.Equal("AZ", MountAxis.Azimuth.ShortName());
        Assert.Equal("ALT", MountAxis.Altitude.ShortName());
        Assert.Equal(MoveDirection.Negative, MoveDirection.Positive.Opposite());
        Assert.Equal(MoveDirection.Positive, MoveDirection.Negative.Opposite());
    }

    /// <summary>Raw-value enums read and write as Swift does (strings, and the integers 1 and -1).</summary>
    [Fact]
    public void RawValueEnumsUseSwiftValues()
    {
        Assert.Equal("\"altitude\"", Json(MountAxis.Altitude));
        Assert.Equal("\"left\"", Json(JogDirection.Left));
        Assert.Equal("-1", Json(MoveDirection.Negative));
        Assert.Equal("1", Json(MoveDirection.Positive));
        Assert.Equal(MoveDirection.Negative, Parse<MoveDirection>("-1"));
        Assert.Throws<JsonException>(() => Parse<MoveDirection>("2"));
        Assert.Throws<JsonException>(() => Parse<MoveDirection>("\"positive\""));
    }

    /// <summary>MountConnection reads literals from the Swift encoder and writes them back identically.</summary>
    /// <param name="json">The Swift JSON.</param>
    /// <param name="kind">The expected case.</param>
    /// <param name="text">The expected payload.</param>
    [Theory]
    [InlineData("{\"disconnected\":{}}", MountConnectionKind.Disconnected, null)]
    [InlineData("{\"connecting\":{}}", MountConnectionKind.Connecting, null)]
    [InlineData("{\"connected\":{\"_0\":\"fw 1.2\"}}", MountConnectionKind.Connected, "fw 1.2")]
    [InlineData("{\"reconnecting\":{\"_0\":\"x\"}}", MountConnectionKind.Reconnecting, "x")]
    [InlineData("{\"failed\":{\"_0\":\"bad\"}}", MountConnectionKind.Failed, "bad")]
    public void MountConnection_ReadsSwiftJsonAndRoundTrips(string json, MountConnectionKind kind, string? text)
    {
        var c = Parse<MountConnection>(json)!;
        Assert.Equal(kind, c.Kind);
        Assert.Equal(text, c.Text);
        Assert.Equal(kind == MountConnectionKind.Connected, c.IsConnected);
        Assert.Equal(json, Json(c));
    }

    /// <summary>MountActivity reads literals from the Swift encoder and writes them back identically.</summary>
    [Fact]
    public void MountActivity_ReadsSwiftJsonAndRoundTrips()
    {
        var cases = new (string Json, MountActivity Value)[]
        {
            ("{\"idle\":{}}", MountActivity.Idle),
            ("{\"jogging\":{}}", MountActivity.Jogging),
            ("{\"calibrating\":{\"_0\":\"az\"}}", MountActivity.Calibrating("az")),
            ("{\"recentering\":{\"iteration\":3}}", MountActivity.Recentering(3)),
            ("{\"searching\":{\"step\":2,\"of\":9}}", MountActivity.Searching(2, 9)),
            ("{\"slewing\":{\"_0\":\"Vega\"}}", MountActivity.Slewing("Vega")),
        };
        foreach (var (json, value) in cases)
        {
            Assert.Equal(value, Parse<MountActivity>(json));
            Assert.Equal(json, Json(value));
        }
        // Swift writes keys in dictionary order, so the reverse order must read too.
        Assert.Equal(MountActivity.Searching(2, 9), Parse<MountActivity>("{\"searching\":{\"of\":9,\"step\":2}}"));
    }

    /// <summary>Malformed payload enums fail cleanly with JsonException.</summary>
    /// <param name="json">Bad JSON.</param>
    [Theory]
    [InlineData("\"idle\"")]
    [InlineData("{}")]
    [InlineData("{\"idle\":{},\"jogging\":{}}")]
    [InlineData("{\"nope\":{}}")]
    [InlineData("{\"connected\":{}}")]
    [InlineData("{\"connected\":{\"_0\":4}}")]
    [InlineData("{\"recentering\":{\"iteration\":\"x\"}}")]
    [InlineData("{\"searching\":{\"step\":1}}")]
    public void PayloadEnumsRejectMalformedJson(string json)
    {
        Assert.Throws<JsonException>(() => Parse<MountConnection>(json));
        Assert.Throws<JsonException>(() => Parse<MountActivity>(json));
    }

    /// <summary>A default MountState writes and reads the Swift JSON.</summary>
    [Fact]
    public void MountState_ReadsSwiftJson()
    {
        // A default state as Swift writes it.
        const string defaults = "{\"activity\":{\"idle\":{}},\"connection\":{\"disconnected\":{}},\"isCalibrated\":false,\"isSimulated\":false,\"jogRate\":3,\"keepCentered\":false}";
        var s = Parse<MountState>(defaults)!;
        Assert.Equal(new MountState(), s);
        Assert.Equal(MountConnection.Disconnected, s.Connection);
        Assert.Equal(3, s.JogRate);
        Assert.Null(s.Message);

        // A connected mount that is recentering, as Swift writes it.
        const string busy = "{\"activity\":{\"recentering\":{\"iteration\":2}},\"connection\":{\"connected\":{\"_0\":\"fw\"}},\"isCalibrated\":true,\"isSimulated\":false,\"jogRate\":3,\"keepCentered\":false,\"message\":\"hi\"}";
        var b = Parse<MountState>(busy)!;
        Assert.Equal(MountConnection.Connected("fw"), b.Connection);
        Assert.Equal(MountActivity.Recentering(2), b.Activity);
        Assert.True(b.IsCalibrated);
        Assert.Equal("hi", b.Message);
        Assert.Equal(b, Parse<MountState>(Json(b)));
        Assert.DoesNotContain("message", Json(new MountState()));
    }

    /// <summary>A calibration reads the Swift JSON (flat-array responses, Swift date) and round-trips.</summary>
    [Fact]
    public void MountCalibration_ReadsSwiftJson()
    {
        // A mount calibration as Swift writes it.
        const string json = "{\"date\":800000000.5,\"lens\":\"wide\",\"rate\":3,\"responses\":[\"azimuth\",{\"x\":-28,\"y\":-10},\"altitude\",{\"x\":-12,\"y\":27}],\"zoom\":1}";
        var cal = Parse<MountCalibration>(json)!;
        Assert.Equal(new Point2(-12, 27), cal.Responses[MountAxis.Altitude]);
        Assert.Equal(CameraLens.Wide, cal.Lens);
        Assert.Equal(SwiftDateJsonConverter.ReferenceDate.AddSeconds(800000000.5), cal.Date);
        Assert.Equal(cal, Parse<MountCalibration>(Json(cal)));
        // Either order of the flat array reads, as Swift's dictionary order is unspecified.
        var swapped = "{\"date\":0,\"lens\":\"telephoto\",\"rate\":3,\"responses\":[\"altitude\",{\"x\":-12,\"y\":27},\"azimuth\",{\"x\":-28,\"y\":-10}],\"zoom\":1}";
        Assert.Equal(Responses(), Parse<MountCalibration>(swapped)!.Responses);
        // A calibration without responses.
        const string empty = "{\"date\":0,\"lens\":\"telephoto\",\"rate\":3,\"responses\":[],\"zoom\":1}";
        Assert.Empty(Parse<MountCalibration>(empty)!.Responses);
        // An odd-length array is corrupt and must fail cleanly.
        // A calibration whose flat array has a key without a value.
        const string odd = "{\"date\":0,\"lens\":\"wide\",\"rate\":3,\"responses\":[\"azimuth\"],\"zoom\":1}";
        Assert.Throws<JsonException>(() => Parse<MountCalibration>(odd));
    }

    /// <summary>A log line reads the Swift JSON and keeps the instant within a millisecond.</summary>
    [Fact]
    public void MountLogEntry_ReadsSwiftJsonAndRoundTrips()
    {
        // A log line as Swift writes it.
        const string json = "{\"id\":4,\"kind\":\"received\",\"text\":\"x\",\"time\":800000000.25}";
        var e = Parse<MountLogEntry>(json)!;
        Assert.Equal(4, e.Id);
        Assert.Equal(MountLogEntry.LineKind.Received, e.Kind);
        Assert.Equal("x", e.Text);
        Assert.True(Math.Abs((e.Time - SwiftDateJsonConverter.ReferenceDate.AddSeconds(800000000.25)).TotalMilliseconds) < 1);
        Assert.Equal(e, Parse<MountLogEntry>(Json(e)));
        Assert.Contains("\"kind\":\"received\"", Json(e));
        var now = new MountLogEntry(1, MountLogEntry.LineKind.Info, "hello");
        Assert.True(Math.Abs((DateTimeOffset.UtcNow - now.Time).TotalSeconds) < 5);
    }

    /// <summary>A damaged calibration (missing keys, nulls) is rejected when read instead of loading half-empty.</summary>
    /// <param name="json">The JSON.</param>
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"responses\":null,\"rate\":3,\"zoom\":1,\"lens\":\"wide\",\"date\":0}")]
    [InlineData("{\"rate\":3,\"zoom\":1,\"lens\":\"wide\",\"date\":0}")]
    [InlineData("{\"responses\":[],\"zoom\":1,\"lens\":\"wide\",\"date\":0}")]
    [InlineData("{\"responses\":[],\"rate\":3,\"lens\":\"wide\",\"date\":0}")]
    [InlineData("{\"responses\":[],\"rate\":3,\"zoom\":1,\"date\":0}")]
    [InlineData("{\"responses\":[],\"rate\":3,\"zoom\":1,\"lens\":\"wide\"}")]
    public void MountCalibration_DamagedJson_IsRejected(string json) =>
        Assert.ThrowsAny<Exception>(() => Parse<MountCalibration>(json));

    /// <summary>The constructor copies the responses, and null is refused.</summary>
    [Fact]
    public void MountCalibration_CopiesResponses()
    {
        var source = Responses();
        var cal = new MountCalibration(source, 3, 1, CameraLens.Wide);
        source[MountAxis.Azimuth] = new Point2(99, 99);
        source.Remove(MountAxis.Altitude);
        Assert.Equal(Responses(), cal.Responses);
        Assert.Throws<ArgumentNullException>(() => new MountCalibration(null!, 3, 1, CameraLens.Wide));
        Assert.IsNotType<Dictionary<MountAxis, Point2>>(cal.Responses);
    }
}
