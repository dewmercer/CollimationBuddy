// windows/CollimationBuddy.Core.Tests/StarGuideTests.cs
// Purpose:
//   Tests for SyncPoint, PointingModel and StarGuideState: the Swift PointingModelTests, plus value
//   semantics, JSON shape, rejection of null or missing required values, and NaN input.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text.Json;
using CollimationBuddy.Core;

namespace CollimationBuddy.Core.Tests;

/// <summary>Tests for <see cref="PointingModel"/>, <see cref="SyncPoint"/> and <see cref="StarGuideState"/>.</summary>
public class StarGuideTests
{
    /// <summary>A level mount whose azimuth motor counts the other way and whose zero points are arbitrary.</summary>
    /// <param name="name">Star name.</param>
    /// <param name="az">Sky azimuth.</param>
    /// <param name="alt">Sky altitude.</param>
    /// <param name="azSign">Direction the azimuth motor counts.</param>
    /// <param name="altSign">Direction the altitude motor counts.</param>
    /// <param name="azZero">Azimuth motor zero point.</param>
    /// <param name="altZero">Altitude motor zero point.</param>
    /// <returns>The sync point.</returns>
    internal static SyncPoint Sync(string name, double az, double alt, double azSign = -1, double altSign = 1,
        double azZero = 123.4, double altZero = 300) =>
        new(name, new Horizontal(az, alt), SkyMath.Normalized(azZero + azSign * az), SkyMath.Normalized(altZero + altSign * alt));

    /// <summary>One sync assumes the usual directions.</summary>
    [Fact]
    public void OneSyncAssumesTheUsualDirections()
    {
        var m = new PointingModel();
        Assert.Null(m.AxisPositions(new Horizontal(10, 10)));
        m.Add(Sync("Vega", 100, 50, azSign: 1));
        Assert.False(m.DirectionsConfirmed);
        var p = m.AxisPositions(new Horizontal(120, 40))!.Value;
        Assert.True(Math.Abs(p.Azimuth * 360 - SkyMath.Normalized(123.4 + 120)) < 1e-9);
        Assert.True(Math.Abs(p.Altitude * 360 - SkyMath.Normalized(300 + 40)) < 1e-9);
    }

    /// <summary>Two syncs learn which way each motor turns.</summary>
    [Fact]
    public void TwoSyncsLearnWhichWayEachMotorTurns()
    {
        var m = new PointingModel();
        m.Add(Sync("Vega", 290, 60));
        m.Add(Sync("Capella", 40, 30)); // across north: the azimuth difference wraps
        Assert.True(m.DirectionsConfirmed);
        Assert.True(m.AzimuthSign == -1 && m.AltitudeSign == 1);
        Assert.Null(m.Problem);
        var target = new Horizontal(200, 45);
        var p = m.AxisPositions(target)!.Value;
        var expected = Sync("x", 200, 45);
        Assert.True(Math.Abs(SkyMath.SignedDifference(p.Azimuth * 360 - expected.AzimuthAxis)) < 1e-6);
        Assert.True(Math.Abs(SkyMath.SignedDifference(p.Altitude * 360 - expected.AltitudeAxis)) < 1e-6);
    }

    /// <summary>Syncs too close together do not decide.</summary>
    [Fact]
    public void SyncsTooCloseTogetherDoNotDecide()
    {
        var m = new PointingModel();
        m.Add(Sync("A", 100, 50));
        m.Add(Sync("B", 102, 51));
        Assert.False(m.DirectionsConfirmed);
    }

    /// <summary>A mount that is not level is reported.</summary>
    [Fact]
    public void AMountThatIsNotLevelIsReported()
    {
        var m = new PointingModel();
        m.Add(new SyncPoint("A", new Horizontal(100, 30), 10, 10));
        m.Add(new SyncPoint("B", new Horizontal(160, 60), 40, 40));
        Assert.True(m.Problem?.Contains("azimuth motor turned 0.50°") == true, m.Problem);
        Assert.False(m.AzimuthConfirmed);
    }

    /// <summary>Only the last eight syncs are kept and Clear returns to the start.</summary>
    [Fact]
    public void KeepsEightSyncsAndClearResets()
    {
        var m = new PointingModel();
        for (int i = 0; i < 12; i++) m.Add(Sync("S" + i, i * 30, 20 + i * 5));
        Assert.Equal(8, m.Syncs.Count);
        Assert.Equal("S4", m.Syncs[0].Name);
        Assert.Equal("S11", m.Syncs[^1].Name);
        Assert.True(m.IsUsable);
        m.Clear();
        Assert.Empty(m.Syncs);
        Assert.False(m.IsUsable);
        Assert.False(m.DirectionsConfirmed);
        Assert.Null(m.Problem);
        Assert.Equal(1, m.AzimuthSign);
        Assert.Null(m.AxisPositions(new Horizontal(1, 2)));
    }

    /// <summary>A clone is independent of the original, and the Syncs list is a snapshot (Swift copies values).</summary>
    [Fact]
    public void CloneAndSnapshotDoNotAlias()
    {
        var m = new PointingModel();
        m.Add(Sync("A", 100, 50));
        var copy = m.Clone();
        var snapshot = m.Syncs;
        m.Add(Sync("B", 160, 60));
        Assert.Single(copy.Syncs);
        Assert.Single(snapshot);
        Assert.Equal(2, m.Syncs.Count);
        Assert.NotEqual(copy, m);
        Assert.Equal(copy, copy.Clone());
    }

    /// <summary>NaN syncs and targets give NaN positions or nothing decided, never an exception.</summary>
    [Fact]
    public void NaNInputsDoNotThrow()
    {
        var m = new PointingModel();
        m.Add(new SyncPoint("A", new Horizontal(double.NaN, double.NaN), double.NaN, double.NaN));
        m.Add(new SyncPoint("B", new Horizontal(double.PositiveInfinity, 10), 5, double.NegativeInfinity));
        Assert.True(m.IsUsable);
        Assert.False(m.DirectionsConfirmed);
        Assert.Null(m.Problem);
        var p = m.AxisPositions(new Horizontal(double.NaN, 1));
        Assert.NotNull(p);
        Assert.True(double.IsNaN(p!.Value.Azimuth));
        // A ratio of NaN or infinity is reported as a problem without throwing.
        var odd = new PointingModel();
        odd.Add(new SyncPoint("A", new Horizontal(0, 0), 0, 0));
        odd.Add(new SyncPoint("B", new Horizontal(90, 90), double.NaN, double.NaN));
        Assert.NotNull(odd.Problem);
        Assert.Contains("nan°", odd.Problem);
        Assert.Throws<ArgumentNullException>(() => odd.Add(null!));
        Assert.Throws<ArgumentNullException>(() => new SyncPoint(null!, new Horizontal(0, 0), 0, 0));
    }

    /// <summary>The model round-trips through the Swift JSON shape, with every stored property written.</summary>
    [Fact]
    public void PointingModelJsonRoundTrips()
    {
        var m = new PointingModel();
        m.Add(Sync("Vega", 290, 60));
        m.Add(Sync("Capella", 40, 30));
        string json = JsonSerializer.Serialize(m, SwiftJson.Options);
        using var doc = JsonDocument.Parse(json);
        var names = doc.RootElement.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "altitudeConfirmed", "altitudeSign", "azimuthConfirmed", "azimuthSign", "syncs" }, names);
        var back = JsonSerializer.Deserialize<PointingModel>(json, SwiftJson.Options)!;
        Assert.Equal(m, back);
        Assert.Equal(json, JsonSerializer.Serialize(back, SwiftJson.Options));
    }

    /// <summary>Null or missing required values in the model JSON are rejected.</summary>
    [Fact]
    public void PointingModelJsonRejectsNullAndMissing()
    {
        string good = JsonSerializer.Serialize(new PointingModel(), SwiftJson.Options);
        Assert.NotNull(JsonSerializer.Deserialize<PointingModel>(good, SwiftJson.Options));
        foreach (var key in new[] { "syncs", "azimuthSign", "altitudeSign", "azimuthConfirmed", "altitudeConfirmed" })
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(good)!.AsObject();
            node[key] = null;
            Assert.ThrowsAny<Exception>(() => JsonSerializer.Deserialize<PointingModel>(node.ToJsonString(), SwiftJson.Options));
            node.Remove(key);
            Assert.ThrowsAny<Exception>(() => JsonSerializer.Deserialize<PointingModel>(node.ToJsonString(), SwiftJson.Options));
        }
        Assert.ThrowsAny<Exception>(() => JsonSerializer.Deserialize<PointingModel>(good.Replace("\"syncs\":[]", "\"syncs\":[null]"), SwiftJson.Options));
    }

    /// <summary>A sync point reads and writes the Swift JSON shape and rejects null or missing values.</summary>
    [Fact]
    public void SyncPointJson()
    {
        var s = Sync("Vega", 100, 50);
        string json = JsonSerializer.Serialize(s, SwiftJson.Options);
        Assert.Equal(s, JsonSerializer.Deserialize<SyncPoint>(json, SwiftJson.Options));
        Assert.ThrowsAny<Exception>(() => JsonSerializer.Deserialize<SyncPoint>(json.Replace("\"Vega\"", "null"), SwiftJson.Options));
        Assert.ThrowsAny<Exception>(() => JsonSerializer.Deserialize<SyncPoint>(json.Replace("\"azimuthAxis\"", "\"x\""), SwiftJson.Options));
    }

    /// <summary>The state has Swift's defaults, derives sunIsUp, and clones deeply.</summary>
    [Fact]
    public void StateDefaultsSunLimitAndClone()
    {
        var s = new StarGuideState();
        Assert.Equal(20, s.MinAltitude);
        Assert.Equal(70, s.MaxAltitude);
        Assert.Null(s.Location);
        Assert.Empty(s.Suggestions);
        Assert.Empty(s.SyncedStars);
        Assert.False(s.DirectionsConfirmed);
        Assert.False(s.SunIsUp); // no altitude counts as -90
        Assert.Equal(-6, StarGuideState.SunLimit);
        s.SunAltitude = -6;
        Assert.False(s.SunIsUp);
        s.SunAltitude = -5.99;
        Assert.True(s.SunIsUp);
        s.SunAltitude = double.NaN;
        Assert.False(s.SunIsUp);
        s.SyncedStars = new List<string> { "Vega" };
        s.Suggestions = new List<StarSuggestion> { new("Vega", "Lyra", 0, new Horizontal(1, 2)) };
        var copy = s.Clone();
        s.SyncedStars.Add("Capella");
        s.Suggestions.Clear();
        Assert.Equal(new[] { "Vega" }, copy.SyncedStars);
        Assert.Single(copy.Suggestions);
        Assert.NotEqual(copy, s);
        // Assigning a list copies it.
        var names = new List<string> { "A" };
        copy.SyncedStars = names;
        names.Add("B");
        Assert.Single(copy.SyncedStars);
        Assert.Throws<ArgumentNullException>(() => copy.SyncedStars = null!);
        Assert.Throws<ArgumentNullException>(() => copy.Suggestions = null!);
        Assert.Throws<ArgumentNullException>(() => copy.Suggestions = new List<StarSuggestion> { null! });
        Assert.Throws<ArgumentNullException>(() => copy.SyncedStars = new List<string> { null! });
    }

    /// <summary>The state round-trips through JSON, omits nil optionals and rejects null or missing required values.</summary>
    [Fact]
    public void StateJson()
    {
        var s = new StarGuideState { Location = new GeoLocation(51.5, -0.1), Message = "Synced on Vega.", SunAltitude = -12.5 };
        string json = JsonSerializer.Serialize(s, SwiftJson.Options);
        using (var doc = JsonDocument.Parse(json))
        {
            var names = doc.RootElement.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
            Assert.Equal(new[] { "directionsConfirmed", "location", "maxAltitude", "message", "minAltitude", "suggestions", "sunAltitude", "syncedStars" }, names);
        }
        Assert.Equal(s, JsonSerializer.Deserialize<StarGuideState>(json, SwiftJson.Options));
        foreach (var key in new[] { "minAltitude", "maxAltitude", "suggestions", "syncedStars", "directionsConfirmed" })
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
            node[key] = null;
            Assert.ThrowsAny<Exception>(() => JsonSerializer.Deserialize<StarGuideState>(node.ToJsonString(), SwiftJson.Options));
            node.Remove(key);
            Assert.ThrowsAny<Exception>(() => JsonSerializer.Deserialize<StarGuideState>(node.ToJsonString(), SwiftJson.Options));
        }
        Assert.ThrowsAny<Exception>(() => JsonSerializer.Deserialize<StarGuideState>(json.Replace("\"syncedStars\":[]", "\"syncedStars\":[null]"), SwiftJson.Options));
        Assert.ThrowsAny<Exception>(() => JsonSerializer.Deserialize<StarGuideState>(json.Replace("\"suggestions\":[]", "\"suggestions\":[null]"), SwiftJson.Options));
    }
}
